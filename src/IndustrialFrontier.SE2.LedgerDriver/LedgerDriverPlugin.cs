using IndustrialFrontier.Core;
using IndustrialFrontier.SE2;
using IndustrialFrontier.SE2.Plugin;
using IndustrialFrontier.SE2.SessionMarker;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Plugins;
using Keen.VRage.Library.Utils;

namespace IndustrialFrontier.SE2.LedgerDriver;

/// <summary>
/// SEPARATE, opt-in, isolated test IPlugin loaded beside the production plugin. Without an exact
/// private-run match it does nothing, and the production ledger stays default-off. With one, it
/// enables the ledger and drives it through <see cref="LedgerScriptDriver"/>. No Harmony, no patching.
/// </summary>
public sealed class LedgerDriverPlugin : IPlugin, IDisposable
{
    public LedgerDriverPlugin(PluginHost host)
    {
        var cfg = LedgerDriverConfig.TryLoadGuarded(
            Environment.GetEnvironmentVariable("IF_R00_LEDGER_CONFIG"), Environment.GetCommandLineArgs(),
            Environment.GetEnvironmentVariable("IF_R00_LEDGER_DEBUG"),
            Environment.GetEnvironmentVariable("IF_R00_LEDGER_PANEL"),
            Environment.GetEnvironmentVariable("IF_R00_LEDGER_VISIBLE"));
        if (cfg is null) return;
        LedgerDriverRuntime.TryActivate(cfg);
    }

    public void Dispose() => LedgerDriverRuntime.Deactivate();
}

/// <summary>Process-wide opt-in state; at most one driver per process.</summary>
internal static class LedgerDriverRuntime
{
    private static readonly object Gate = new();
    private static LedgerScriptDriver? active;

    public static bool TryActivate(LedgerDriverConfig cfg)
    {
        lock (Gate)
        {
            if (active is not null) return false;
            var driver = new LedgerScriptDriver(cfg);
            if (cfg.Declare is not null) return TryActivateWithheld(cfg, driver);
            var enabled = LedgerRuntime.TryEnable(driver);
            cfg.WriteEvent("pluginLoaded", enabled ? null : "LedgerAlreadyEnabled", new Dictionary<string, object?>
            {
                ["ledgerEnabled"] = enabled,
                ["steps"] = cfg.Steps,
                ["fill"] = cfg.Fill,
                ["initialize"] = cfg.Initialize,
                ["saveName"] = cfg.SaveName,
                ["plant"] = cfg.Plant,
                ["panel"] = cfg.Panel,
                ["ui"] = cfg.Ui,
                ["perf"] = cfg.Perf,
                ["fixture"] = cfg.Fixture is not null,
                ["fixtureAllowWrites"] = cfg.Fixture?.AllowWrites,
                ["frameHistory"] = cfg.FrameHistory,
                ["spike"] = cfg.Spike,
                ["economy"] = cfg.Economy
            });
            if (!enabled) return false;
            active = driver;
            driver.StartFrameHistory();
            // ADR-008: the default-off write grant is requested only on the explicit opt-in, for the one exact key.
            if (cfg.Fixture is { AllowWrites: true } fixture)
            {
                var granted = LedgerRuntime.TryGrantFixtureWrites(fixture.Key);
                cfg.WriteEvent("fixtureGrant", granted ? null : "GrantRefused", new Dictionary<string, object?> { ["granted"] = granted });
            }
            return true;
        }
    }

    // Opt-in spike (Declare): the ledger is never enabled. Withhold records the load and, with a SaveName, saves the
    // loaded world once; OnSavedEntry arms the Dev-only late declaration and observes the late-declared component
    // like an enabled one. Called under Gate.
    private static bool TryActivateWithheld(LedgerDriverConfig cfg, LedgerScriptDriver driver)
    {
        // Phase 4: declare-on-saved-entry is product behaviour. OnSavedEntry observes it; Withhold suppresses it.
        var armed = cfg.Declare switch
        {
            LedgerDriverConfig.DeclareOnSavedEntry => LedgerRuntime.TryArmDeclareOnSavedEntry(driver),
            LedgerDriverConfig.DeclareEnableFlow => LedgerRuntime.TryObserve(driver),
            _ => LedgerRuntime.TryWithholdDeclareOnSavedEntry()
        };
        var ok = !LedgerRuntime.Enabled && armed;
        cfg.WriteEvent("pluginLoaded", ok ? null : "DeclareNotArmed", new Dictionary<string, object?>
        {
            ["ledgerEnabled"] = LedgerRuntime.Enabled,
            ["declare"] = cfg.Declare,
            ["armed"] = armed && cfg.Declare == LedgerDriverConfig.DeclareOnSavedEntry,
            ["withheld"] = armed && cfg.Declare == LedgerDriverConfig.DeclareWithhold,
            ["observing"] = armed && cfg.Declare == LedgerDriverConfig.DeclareEnableFlow,
            ["steps"] = cfg.Steps,
            ["saveName"] = cfg.SaveName,
            ["frameHistory"] = cfg.FrameHistory
        });
        if (!ok) return false;
        active = driver;
        driver.StartFrameHistory();
        if (cfg.Declare == LedgerDriverConfig.DeclareWithhold) driver.StartWithheldSave();
        if (cfg.Declare == LedgerDriverConfig.DeclareEnableFlow) driver.StartEnableFlow();
        return true;
    }

    public static void Deactivate()
    {
        LedgerScriptDriver? driver;
        lock (Gate)
        {
            driver = active;
            active = null;
        }
        if (driver is null) return;
        LedgerRuntime.Disable();
        driver.Dispose();
    }
}

/// <summary>
/// Observations (ledger-observations.jsonl): planted (fixture runs only), ledgerInit, userMessage,
/// ledgerReady, initialized, commandApplied / commandRefused, captureCalled, ledgerFailed, then the
/// linked save trigger's saveRequested and saveCompleted / saveFailed. ledgerInit, planted and
/// captureCalled carry the SHA-256 and byte length of the exact payload. Messages go to this file
/// only, never the engine log. A Panel config (EDGE-016) also starts one LedgerPanelProbe at ledgerReady.
/// </summary>
internal sealed class LedgerScriptDriver(LedgerDriverConfig cfg) : ILedgerSessionObserver, ILedgerFixturePlanter,
    ILedgerLateDeclareObserver, IDisposable
{
    private readonly object gate = new();
    private SessionMarkerSaveTrigger? saveTrigger;
    private Timer? serverWait;
    private int serverQueued;
    private LedgerPanelProbe? panelProbe;
    private ILedgerUiProbe? uiProbe;
    private ILedgerUiProbe? fixtureProbe;
    private ILedgerUiProbe? frameHistory;
    private ILedgerUiProbe? spikeProbe;
    private ILedgerUiProbe? economyProbe;
    private int ready;
    private int planted;

    /// <summary>Only reached for a Missing payload; plants at most once per process.</summary>
    public string? PlantForMissingLedger()
    {
        if (cfg.Plant is null || Interlocked.Exchange(ref planted, 1) != 0) return null;
        var text = LedgerDriverPlants.Build(cfg.Plant, cfg.RunId);
        var (sha, bytes) = LedgerDriverPlants.Digest(null, text);
        cfg.WriteEvent("planted", null, new Dictionary<string, object?>
        {
            ["plant"] = cfg.Plant,
            ["sha256"] = sha,
            ["bytes"] = bytes,
            ["chars"] = text.Length
        });
        return text;
    }

    public void LedgerInitialized(LedgerSessionState state, WorldLedgerDecodeStatus status)
    {
        var snapshot = state.Capture();
        var (sha, bytes) = LedgerDriverPlants.Digest(snapshot.Payload, snapshot.Text);
        cfg.WriteEvent("ledgerInit", null, new Dictionary<string, object?>
        {
            ["status"] = status.ToString(),
            ["mode"] = snapshot.Mode.ToString(),
            ["revision"] = snapshot.Revision,
            ["bytes"] = bytes,
            ["chars"] = snapshot.Text?.Length,
            ["sha256"] = sha,
            ["worldId"] = snapshot.Ledger?.WorldBindingId.ToString("N"),
            ["tick"] = snapshot.Ledger?.State.Tick
        });
        if (LedgerMessages.For(snapshot) is { } message)
            cfg.WriteEvent("userMessage", null, new Dictionary<string, object?>
            {
                ["mode"] = snapshot.Mode.ToString(),
                ["message"] = message
            });
    }

    public void LedgerReady(LedgerSessionState state, Session? server)
    {
        // OnSessionLoaded may repeat; drive the ledger once per process.
        if (Interlocked.Exchange(ref ready, 1) != 0) return;
        cfg.WriteEvent("ledgerReady", null, new Dictionary<string, object?>
        {
            ["mode"] = state.Mode.ToString(),
            ["revision"] = state.Capture().Revision,
            // R02 existing-world acceptance: whether Exchange trading is on in this world, and whether that is saved.
            ["exchangeTrading"] = PlayerDiagnostics.ExchangeTrading,
            ["tradingChoiceSaved"] = PlayerDiagnostics.Settings.ExchangeTradingChoice is not null
        });
        // EnableFlow: the product flow initializes and saves; the driver only observes.
        if (cfg.Declare == LedgerDriverConfig.DeclareEnableFlow) return;
        if (cfg.Perf)
        {
            ILedgerUiProbe? probe;
            lock (gate) probe = uiProbe ??= LedgerPerformanceProbes.Create(cfg, state, server);
            if (probe is null) cfg.WriteEvent("perfFailed", "Unavailable");
            else probe.Start();
            return;
        }
        if (cfg.Ui is not null)
        {
            // The UI probe drives the ledger only through the actual buttons, and owns any post-close save.
            ILedgerUiProbe? probe;
            lock (gate) probe = uiProbe ??= LedgerUiProbes.Create(cfg, state, server);
            if (probe is null) cfg.WriteEvent("uiFailed", "UiProbeUnavailable");
            else probe.Start();
            return;
        }
        if (cfg.Panel is not null)
        {
            // The guard already forbids Steps, Initialize and a save alongside a panel probe.
            LedgerPanelProbe probe;
            lock (gate) probe = panelProbe ??= new LedgerPanelProbe(cfg);
            probe.Start();
            return;
        }
        if (state.Mode == LedgerSessionMode.Uninitialized && cfg.Initialize)
        {
            var worldId = Guid.NewGuid();
            var context = new LedgerCommandContext(LedgerCaller.AuthenticatedServer, state.SessionGeneration, state.Capture().Revision);
            // W4 asserts consumption (the foundry bid recovering, amendment 7's stock at defaults): it starts from the real
            // fixture market, and so does the visible check's seed (its Foundry bid must recover after the delivery). Every
            // other spike keeps the scripted seed with consumption zeroed.
            var seed = LedgerDriverConfig.IsW4Spike(cfg.Spike) || LedgerDriverConfig.IsVisibleSpike(cfg.Spike) ||
                LedgerDriverConfig.IsScenarioSpike(cfg.Spike)
                ? FrontierState.Fixture(worldId) : LedgerDriverScript.Seed(worldId, cfg.Fill);
            var result = state.InitializeForWorld(context, worldId, seed);
            cfg.WriteEvent("initialized", result.Accepted ? null : result.Refusal.ToString(), new Dictionary<string, object?>
            {
                ["accepted"] = result.Accepted,
                ["worldId"] = worldId.ToString("N"),
                ["fill"] = cfg.Fill,
                ["revision"] = state.Capture().Revision,
                ["bytes"] = state.Capture().Payload?.Length
            });
        }
        if (cfg.Economy is not null)
        {
            // R01 N2a: the guard makes the economy probe run alone and command-free; it only samples the product tick.
            // Fresh saves after economyDone.
            ILedgerUiProbe? probe;
            lock (gate) probe = economyProbe ??= LedgerEconomyProbes.Create(cfg, state, server, () => StartSave(server));
            if (probe is null) cfg.WriteEvent("economyFailed", "Unavailable");
            else probe.Start();
            return;
        }
        if (cfg.Spike is not null)
        {
            // R01 W1: the guard makes the spike probe run alone; any save happens after spikeDone. R01 W2 drives the product
            // ExchangeHost, so its probe also gets the ledger state (initialized above in W2Survey).
            // R01 W3 drives the same host on its own fixtures (LedgerW3Probe); only W3Survey saves.
            // R01 W4 (the two-station loop, LedgerW4Probe) likewise; only W4Survey saves.
            // The R01 visible check (LedgerVisibleProbe) gets the state to READ: VisibleSeed places and saves, Visible publishes
            // the state for the external driver and never saves; neither builds a host or issues a ledger command.
            // The generic scenario builder (LedgerScenarioProbe) places the run folder's plan and saves (Scenario), or re-reads
            // a copy of that save and never saves (ScenarioCheck); it drives the product host only for the plan's set-up and binds.
            ILedgerUiProbe? probe;
            if (LedgerDriverConfig.IsScenarioSpike(cfg.Spike))
                lock (gate) probe = spikeProbe ??= LedgerScenarioProbes.Create(cfg, state, server, () => StartSave(server));
            else if (LedgerDriverConfig.IsVisibleSpike(cfg.Spike))
                lock (gate) probe = spikeProbe ??= LedgerVisibleProbes.Create(cfg, state, server, () => StartSave(server));
            else if (LedgerDriverConfig.IsW4Spike(cfg.Spike))
                lock (gate) probe = spikeProbe ??= LedgerW4Probes.Create(cfg, state, server, () => StartSave(server));
            else if (LedgerDriverConfig.IsW3Spike(cfg.Spike))
                lock (gate) probe = spikeProbe ??= LedgerW3Probes.Create(cfg, state, server, () => StartSave(server));
            else
                lock (gate) probe = spikeProbe ??= LedgerDriverConfig.IsW2Spike(cfg.Spike)
                ? LedgerW2Probes.Create(cfg, state, server, () => StartSave(server))
                : LedgerSpikeProbes.Create(cfg, server, () => StartSave(server));
            if (probe is null) cfg.WriteEvent("spikeFailed", "Unavailable");
            else probe.Start();
            return;
        }
        if (cfg.Fixture is not null)
        {
            // The guard forbids Steps alongside a fixture script; any save happens after fixtureDone.
            ILedgerUiProbe? probe;
            lock (gate) probe = fixtureProbe ??= LedgerFixtureProbes.Create(cfg, state, server, () => StartSave(server));
            if (probe is null) cfg.WriteEvent("fixtureFailed", "Unavailable");
            else probe.Start();
            return;
        }
        for (var step = 0; step < cfg.Steps; step++)
        {
            var (command, result) = LedgerDriverScript.Run(state, step);
            var detail = new Dictionary<string, object?>
            {
                ["step"] = step,
                ["command"] = command,
                ["revision"] = state.Capture().Revision
            };
            if (result.Accepted) cfg.WriteEvent("commandApplied", null, detail);
            else
            {
                detail["error"] = result.Error;
                cfg.WriteEvent("commandRefused", result.Refusal.ToString(), detail);
            }
        }
        StartSave(server);
    }

    private void StartSave(Session? server)
    {
        if (cfg.SaveName is null) return;
        if (server is null)
        {
            cfg.WriteEvent("saveFailed", "NoServerSession");
            return;
        }
        lock (gate) saveTrigger ??= SessionMarkerSaveTrigger.Start(cfg.WriteEvent, cfg.SaveName, server);
    }

    public void LedgerCaptured(LedgerSnapshot snapshot, LedgerCaptureThread thread)
    {
        var (sha, bytes) = LedgerDriverPlants.Digest(snapshot.Payload, snapshot.Text);
        cfg.WriteEvent("captureCalled", null, new Dictionary<string, object?>
        {
            ["revision"] = snapshot.Revision,
            ["mode"] = snapshot.Mode.ToString(),
            ["bytes"] = bytes ?? -1,
            ["chars"] = snapshot.Text?.Length ?? -1,
            ["sha256"] = sha,
            ["worldId"] = snapshot.Ledger?.WorldBindingId.ToString("N"),
            ["tick"] = snapshot.Ledger?.State.Tick,
            ["fixtureReceipts"] = snapshot.Ledger?.FixtureReceipts?.Length ?? 0,
            ["threadName"] = thread.Name,
            ["managedThreadId"] = thread.ManagedThreadId,
            ["onServerSceneThread"] = thread.OnServerSceneThread
        });
        // ADR-008: a fixture run whose capture is off the server scene thread has no goods/receipt coupling.
        if (cfg.Fixture is not null && !thread.OnServerSceneThread)
            cfg.WriteEvent("captureThreadFailed", "NotOnServerSceneThread", new Dictionary<string, object?>
            {
                ["managedThreadId"] = thread.ManagedThreadId,
                ["threadName"] = thread.Name
            });
    }

    /// <summary>Opt-in (FrameHistory): records the renderer's frame history from world load; dumps GIFs on request.</summary>
    public void StartFrameHistory()
    {
        if (!cfg.FrameHistory) return;
        ILedgerUiProbe? recorder;
        lock (gate) recorder = frameHistory ??= LedgerFrameHistories.Create(cfg);
        if (recorder is null) cfg.WriteEvent("frameHistoryError", "Unavailable");
        else recorder.Start();
    }

    /// <summary>
    /// Declare Withhold with a SaveName only. No component means no ledgerReady, so the loaded server session is
    /// found the way the EDGE-003 Cycle driver finds it (the core scene's GameServer entity) and saved once.
    /// </summary>
    public void StartWithheldSave()
    {
        if (cfg.SaveName is null) return;
        lock (gate) serverWait ??= new Timer(_ => QueueFindServer(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    private void QueueFindServer()
    {
        if (Interlocked.CompareExchange(ref serverQueued, 1, 0) != 0) return;
        try
        {
            if (!VRageCore.HasValue) { Interlocked.Exchange(ref serverQueued, 0); return; }
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                try
                {
                    if (Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject is GameCoreScene scene &&
                        scene.GameServer?.TryGet<WorldSessionComponent>()?.OwnedSession is { } server)
                    {
                        StopServerWait();
                        StartSave(server);
                        return; // serverQueued stays set: found once.
                    }
                }
                catch (Exception ex)
                {
                    StopServerWait();
                    cfg.WriteEvent("saveFailed", ex.GetType().Name);
                    return;
                }
                Interlocked.Exchange(ref serverQueued, 0);
            });
        }
        catch (Exception ex)
        {
            StopServerWait();
            cfg.WriteEvent("saveFailed", ex.GetType().Name);
        }
    }

    private void StopServerWait()
    {
        Timer? wait;
        lock (gate)
        {
            wait = serverWait;
            serverWait = null;
        }
        wait?.Dispose();
    }

    // ---- EnableFlow (phase 4): wait for the loaded world to settle, start the product flow once, record it. -------
    private const int EnableSettleTicks = 10;
    private Timer? enableWait;
    private int enableQueued;
    private int enableTicks;
    private int panelTicks;
    private const int PanelWaitTicks = 20;
    private bool enableStarted;
    private LedgerEnableStage enableStage = LedgerEnableStage.Idle;

    public void StartEnableFlow()
    {
        lock (gate) enableWait ??= new Timer(_ => QueueEnableTick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    private void QueueEnableTick()
    {
        if (Interlocked.CompareExchange(ref enableQueued, 1, 0) != 0) return;
        try
        {
            if (!VRageCore.HasValue) { Interlocked.Exchange(ref enableQueued, 0); return; }
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                try { EnableTick(); }
                catch (Exception ex)
                {
                    StopEnableWait();
                    cfg.WriteEvent("enableFinished", ex.GetType().Name);
                }
                finally { Interlocked.Exchange(ref enableQueued, 0); }
            });
        }
        catch (Exception ex)
        {
            StopEnableWait();
            cfg.WriteEvent("enableFinished", ex.GetType().Name);
        }
    }

    // Engine queue.
    private void EnableTick()
    {
        var scene = Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject as GameCoreScene;
        if (!enableStarted)
        {
            if (LedgerEnable.Unavailable(scene) is not null) { enableTicks = 0; return; }
            if (++enableTicks < EnableSettleTicks) return;
            enableStarted = true;
            var accepted = LedgerEnable.TryStart(scene, line => cfg.WriteEvent("enableLog", null,
                new Dictionary<string, object?> { ["message"] = line }));
            cfg.WriteEvent("enableStarted", accepted ? null : "Refused", new Dictionary<string, object?> { ["accepted"] = accepted });
            if (!accepted) StopEnableWait();
            return;
        }
        var status = LedgerEnable.Status;
        if (status.Stage != enableStage)
        {
            enableStage = status.Stage;
            cfg.WriteEvent("enableStage", null, new Dictionary<string, object?> { ["stage"] = status.Stage.ToString() });
        }
        if (status.Stage is not (LedgerEnableStage.Completed or LedgerEnableStage.Failed)) return;
        // R02: the panel opens by itself on a later probe; give it a bounded wait before recording.
        var panel = LedgerEnable.PanelState?.Invoke() ?? (Open: false, ExchangeTab: false);
        if (status.Stage == LedgerEnableStage.Completed && !panel.Open && ++panelTicks < PanelWaitTicks) return;
        StopEnableWait();
        var host = LedgerHostCommands.FindHost(scene, out var hostGate);
        var snapshot = (host?.State ?? LedgerHostCommands.FindState(scene))?.Capture();
        cfg.WriteEvent("enableFinished", status.Stage == LedgerEnableStage.Completed ? null : "EnableFailed", new Dictionary<string, object?>
        {
            ["stage"] = status.Stage.ToString(),
            ["panelOpen"] = panel.Open,
            ["panelExchangeTab"] = panel.ExchangeTab,
            ["exchangeTrading"] = PlayerDiagnostics.ExchangeTrading,
            ["portBindings"] = snapshot?.Ledger?.Exchange?.Ports.Length ?? 0,
            ["message"] = status.Message,
            ["gate"] = hostGate.ToString(),
            ["mode"] = snapshot?.Mode.ToString(),
            ["revision"] = snapshot?.Revision,
            ["worldId"] = snapshot?.Ledger?.WorldBindingId.ToString("N"),
            ["saveId"] = scene?.GameServer?.TryGet<WorldSessionComponent>()?.SaveContainerId?.ToString()
        });
    }

    private void StopEnableWait()
    {
        Timer? wait;
        lock (gate)
        {
            wait = enableWait;
            enableWait = null;
        }
        wait?.Dispose();
    }

    public void LedgerSavedEntryRead(string outcome) =>
        cfg.WriteEvent("savedEntryRead", outcome.StartsWith("Failed", StringComparison.Ordinal) ? outcome : null,
            new Dictionary<string, object?> { ["outcome"] = outcome });

    public void LedgerFailed(string phase, Exception error) =>
        cfg.WriteEvent("ledgerFailed", error.GetType().Name, new Dictionary<string, object?> { ["failedPhase"] = phase });

    public void Dispose()
    {
        SessionMarkerSaveTrigger? trigger;
        ILedgerUiProbe? ui;
        ILedgerUiProbe? fixture;
        ILedgerUiProbe? recorder;
        ILedgerUiProbe? spike;
        ILedgerUiProbe? economy;
        LedgerPanelProbe? probe;
        lock (gate)
        {
            recorder = frameHistory;
            frameHistory = null;
            fixture = fixtureProbe;
            fixtureProbe = null;
            spike = spikeProbe;
            spikeProbe = null;
            economy = economyProbe;
            economyProbe = null;
            trigger = saveTrigger;
            saveTrigger = null;
            probe = panelProbe;
            panelProbe = null;
            ui = uiProbe;
            uiProbe = null;
        }
        StopServerWait();
        StopEnableWait();
        trigger?.Dispose();
        probe?.Dispose();
        ui?.Dispose();
        fixture?.Dispose();
        recorder?.Dispose();
        spike?.Dispose();
        economy?.Dispose();
    }
}

/// <summary>EDGE-017 (i): the retail Debug Menu UI probe, started at ledgerReady for a "Ui" config.</summary>
internal interface ILedgerUiProbe : IDisposable
{
    void Start();
}

/// <summary>The retail frame-history recorder needs the render API, so the contract tests compile a replaceable factory.</summary>
internal static class LedgerFrameHistories
{
#if IF_CONTRACT_TESTS
    public static Func<LedgerDriverConfig, ILedgerUiProbe?> Factory { get; set; } = _ => null;

    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg) => Factory(cfg);
#else
    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg) => new LedgerFrameHistory(cfg);
#endif
}

internal static class LedgerPerformanceProbes
{
    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, LedgerSessionState state, Session? server)
    {
#if IF_CONTRACT_TESTS
        return null;
#else
        return server is null ? null : new LedgerPerformanceProbe(cfg, state, server);
#endif
    }
}

/// <summary>
/// ADR-008: the retail fixture probe and its native inventory adapter are never linked into the contract
/// tests; they compile a replaceable factory instead.
/// </summary>
internal static class LedgerFixtureProbes
{
#if IF_CONTRACT_TESTS
    public static Func<LedgerDriverConfig, LedgerSessionState, Action, ILedgerUiProbe?> Factory { get; set; } = (_, _, _) => null;

    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, LedgerSessionState state, Session? server, Action done) =>
        Factory(cfg, state, done);
#else
    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, LedgerSessionState state, Session? server, Action done) =>
        server is null ? null : new LedgerFixtureProbe(cfg, state, server, done);
#endif
}

/// <summary>
/// R01 N2a: the retail economy-tick probe is never linked into the contract tests; they compile a replaceable factory.
/// </summary>
internal static class LedgerEconomyProbes
{
#if IF_CONTRACT_TESTS
    public static Func<LedgerDriverConfig, LedgerSessionState, Action, ILedgerUiProbe?> Factory { get; set; } = (_, _, _) => null;

    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, LedgerSessionState state, Session? server, Action done) =>
        Factory(cfg, state, done);
#else
    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, LedgerSessionState state, Session? server, Action done) =>
        server is null ? null : new LedgerEconomyProbe(cfg, state, server, done);
#endif
}

/// <summary>
/// R01 W1: the retail spike probe and its native helpers are never linked into the contract tests; they compile a
/// replaceable factory instead.
/// </summary>
internal static class LedgerSpikeProbes
{
#if IF_CONTRACT_TESTS
    public static Func<LedgerDriverConfig, Action, ILedgerUiProbe?> Factory { get; set; } = (_, _) => null;

    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, Session? server, Action done) => Factory(cfg, done);
#else
    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, Session? server, Action done) =>
        server is null ? null
            : LedgerDriverConfig.IsAnchorSpike(cfg.Spike) ? new LedgerAnchorProbe(cfg, server, done)
            : LedgerDriverConfig.IsW1bSpike(cfg.Spike) ? new LedgerW1bProbe(cfg, server, done)
            : new LedgerSpikeProbe(cfg, server, done);
#endif
}

/// <summary>
/// R01 W2: the retail Exchange integration probe is never linked into the contract tests; they compile a replaceable factory.
/// </summary>
internal static class LedgerW2Probes
{
#if IF_CONTRACT_TESTS
    public static Func<LedgerDriverConfig, LedgerSessionState, Action, ILedgerUiProbe?> Factory { get; set; } = (_, _, _) => null;

    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, LedgerSessionState state, Session? server, Action done) =>
        Factory(cfg, state, done);
#else
    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, LedgerSessionState state, Session? server, Action done) =>
        server is null ? null : new LedgerW2Probe(cfg, state, server, done);
#endif
}

/// <summary>
/// R01 W3: the acceptance-window probe is never linked into the contract tests; they compile a replaceable factory.
/// </summary>
internal static class LedgerW3Probes
{
#if IF_CONTRACT_TESTS
    public static Func<LedgerDriverConfig, LedgerSessionState, Action, ILedgerUiProbe?> Factory { get; set; } = (_, _, _) => null;

    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, LedgerSessionState state, Session? server, Action done) =>
        Factory(cfg, state, done);
#else
    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, LedgerSessionState state, Session? server, Action done) =>
        server is null ? null : new LedgerW3Probe(cfg, state, server, done);
#endif
}

/// <summary>
/// R01 W4: the two-station-loop probe is never linked into the contract tests; they compile a replaceable factory.
/// </summary>
internal static class LedgerW4Probes
{
#if IF_CONTRACT_TESTS
    public static Func<LedgerDriverConfig, LedgerSessionState, Action, ILedgerUiProbe?> Factory { get; set; } = (_, _, _) => null;

    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, LedgerSessionState state, Session? server, Action done) =>
        Factory(cfg, state, done);
#else
    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, LedgerSessionState state, Session? server, Action done) =>
        server is null ? null : new LedgerW4Probe(cfg, state, server, done);
#endif
}

/// <summary>
/// R01 visible check: the seed and visible-state probe is never linked into the contract tests; they compile a replaceable
/// factory.
/// </summary>
internal static class LedgerVisibleProbes
{
#if IF_CONTRACT_TESTS
    public static Func<LedgerDriverConfig, LedgerSessionState, Action, ILedgerUiProbe?> Factory { get; set; } = (_, _, _) => null;

    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, LedgerSessionState state, Session? server, Action done) =>
        Factory(cfg, state, done);
#else
    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, LedgerSessionState state, Session? server, Action done) =>
        server is null ? null : new LedgerVisibleProbe(cfg, state, server, done);
#endif
}

/// <summary>
/// The generic scenario builder is never linked into the contract tests; they compile a replaceable factory.
/// </summary>
internal static class LedgerScenarioProbes
{
#if IF_CONTRACT_TESTS
    public static Func<LedgerDriverConfig, LedgerSessionState, Action, ILedgerUiProbe?> Factory { get; set; } = (_, _, _) => null;

    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, LedgerSessionState state, Session? server, Action done) =>
        Factory(cfg, state, done);
#else
    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, LedgerSessionState state, Session? server, Action done) =>
        server is null ? null : new LedgerScenarioProbe(cfg, state, server, done);
#endif
}

/// <summary>
/// The UI probe needs the retail Avalonia and render assemblies, so the contract tests compile a
/// replaceable factory instead of linking LedgerUiProbe.
/// </summary>
internal static class LedgerUiProbes
{
#if IF_CONTRACT_TESTS
    public static Func<LedgerDriverConfig, LedgerSessionState, ILedgerUiProbe?> Factory { get; set; } = (_, _) => null;

    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, LedgerSessionState state, Session? server) => Factory(cfg, state);
#else
    public static ILedgerUiProbe? Create(LedgerDriverConfig cfg, LedgerSessionState state, Session? server) =>
        cfg.Ui == LedgerDriverConfig.UiVisual ? new LedgerVisualProbe(cfg, state)
        : cfg.Ui == LedgerDriverConfig.UiInput ? new LedgerInputProbe(cfg, state)
        : new LedgerUiProbe(cfg, state, server);
#endif
}
