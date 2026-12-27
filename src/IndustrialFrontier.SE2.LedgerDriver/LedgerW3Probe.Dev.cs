using System.Diagnostics;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.GameSystems.GridPrefabs;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.VRage.Core;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Utils;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.EngineComponents;
using Keen.VRage.Render.Utils;
using Keen.VRage.Voxels.Components;

namespace IndustrialFrontier.SE2.LedgerDriver;

// DEV/TEST ONLY (R01 W3 acceptance window). Test-only ledger driver, never shipped, never linked into the contract tests.
// Like the W2 probe it drives the PRODUCT Exchange path, hidden: its own ExchangeHost over the Dev retail provider
// (LifecyclePlugin.DevExchangeProvider), so every set-up, bind and trade passes ExchangeHost's gates, the ledger command and
// the N1c port adapter's one write.
//
// W3Survey (a fresh, disposable SurvivalNOFTUE world, ledger initialized by the driver): spawns the W3 fixtures (an isolated
//   Cargo150 port; a port linked through a conveyor sorter that the probe switches OFF; a port that is bound first and then
//   gets a connector and a docked ship; a second connector port with a docked dynamic ship), sets up the Exchange, binds the
//   quarry to the isolated port, checks the switched-off and docked ports (reads, bind refusals, a trade at the bound docked
//   port that must move nothing), buys, times the bound-port reads (PortFor, Observe, MeasurePresence) at the fixtures and
//   again after it has added a lattice of one-block grids and a large many-block base, kills the character and samples
//   presence while dead and after the client's respawn, and saves.
// W3Perf (this run's own save, never saved): times the bound-port reads, then measures frames in ABA windows with
//   IFExchangeTrading on and off (in memory only), the panel host's ~1 Hz port reads being the only difference.
// W3Kill (this run's own save, never saved): after the settle window, buys with a fixed nonce and reports w3KillReady once
//   the trade is Applied; the runner then stops the process (no save may follow).
// W3Reload (this run's own save, never saved): checks that the save still holds the survey's state, repeats the killed
//   order (same id: it must apply once, then replay), trips the buy limit, provokes an Uncertain trade through a host over a
//   provider wrapper whose second read lies (the ledger must quarantine), checks the quarantine refusal and the Uncertain
//   replay, acknowledges, and trades again.
//
// Every world write of the probe itself (spawns, ore seeds, the sorter switch, the connector attach and lock, teleports,
// the death and respawn requests) sits in the SURVEY WRITES region and goes through LedgerSpikeNative or
// DevCharacterPlacement. Ledger and port writes happen only through the product host (and, as stated Dev levers, two direct
// BindPort calls whose facts the probe states). The quarantine wrapper passes the host's ONE Apply through unchanged and
// only adds a phantom stack to the read after it. No Harmony, no patching, no reflection. Observations go to
// ledger-observations.jsonl only.

/// <summary>
/// Every 2 s it queues ONE engine-queue read (the panel's CapturePorts) and then ONE server-scene continuation, like the W2
/// probe. Host submissions complete asynchronously; the timeline waits for each before the next step.
/// </summary>
internal sealed class LedgerW3Probe(LedgerDriverConfig cfg, LedgerSessionState state, Session server, Action done) : ILedgerUiProbe
{
    internal const string Prefix = "IF-W3-";
    internal const string IsoGrid = Prefix + "Iso";
    internal const string IsoPort = Prefix + "IsoP";
    internal const string OffGrid = Prefix + "Off";
    internal const string OffPort = Prefix + "OffA";
    internal const string OffSorter = Prefix + "OffS";
    internal const string DockGrid = Prefix + "Dock";
    internal const string DockPort = Prefix + "DockP";
    internal const string DockConnector = Prefix + "DockC";
    internal const string ShipGrid = Prefix + "Ship";
    internal const string ShipConnector = Prefix + "ShipC";
    internal const string ShipCargo = Prefix + "ShipK";
    internal const string Dock2Grid = Prefix + "Dock2";
    internal const string Dock2Port = Prefix + "Dock2P";
    internal const string Dock2Connector = Prefix + "Dock2C";
    internal const string Ship2Grid = Prefix + "Ship2";
    internal const string Ship2Connector = Prefix + "Ship2C";
    internal const string Ship2Cargo = Prefix + "Ship2K";
    // The load fixtures use other prefixes, so the fixture lookups (Ports) never walk them.
    internal const string LoadPrefix = "IF-W3L-";
    internal const string BaseGrid = "IF-W3B-Base";
    internal const string BasePort = "IF-W3B-BaseP";
    internal const string Quarry = "quarry";
    internal const string Foundry = "foundry";
    private static readonly Guid IronOre = LedgerSpikeProbe.IronOre;
    private static readonly Guid Cargo150ServerPrefab = LedgerSpikeProbe.Cargo150ServerPrefab;
    private static readonly Guid Sorter150ServerPrefab = new("c73c7530-ebf7-463b-9d0d-f14f826f2225");
    private static readonly Guid Connector150ServerPrefab = new("c5d67afb-8335-4699-a14f-f40d1a2fe557");
    // W3Perf ticks every second (the panel's own cadence: LedgerPanel composes, and so calls CapturePorts, once a second);
    // the other modes every 2 s, like the W2 probe.
    private TimeSpan Interval => TimeSpan.FromSeconds(TickSeconds);
    private int TickSeconds => Perf ? 1 : 2;
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan MinSettle = TimeSpan.FromSeconds(10);
    private const double SettleMeters = 0.05;
    private const int SettleTicks = 3;
    private const double RayAbove = 10;
    private const double RayLength = 30;
    // Cells (0.25 m): the Cargo150 and the Sorter150 span six cells (-2..3) on every axis. The Connector150 spans -2..3 on X
    // and Y but only -1..2 on Z (its connecting face is -Z, its large conveyor port +Z), so a connector at cell z = -5 has
    // its back face on a cargo's front face at cell 0.
    private const int Spacing = 6;
    private const int ConnectorZ = -5;
    private const decimal SeedOre = 10m;
    private const long BuyUnits = 5;
    internal const long KillUnits = 5;
    // The killed order and its repeat after the reload use this nonce at the same revision, so they carry the same order id.
    internal const ulong KillNonce = 0x5733_4B49_4C4C;
    private const int SettleSeconds = 60;
    private const int SettleGiveUpTicks = 50;
    private const int PendingTimeoutTicks = 8;
    private const int ConnectTries = 5;
    private const int RespawnWaitTicks = 25;
    internal const int SurveyMaxTicks = 140;
    internal const int PerfMaxTicks = 220;
    internal const int KillMaxTicks = 70;
    internal const int ReloadMaxTicks = 80;
    private const double TeleportBeyondIso = 3;
    private const double TeleportUp = 1.5;
    private const int MaxGrids = 512;
    private const int MaxScanBlocks = 40_000;
    private const int MaxCountedGrids = 4096;
    private const double SearchRadius = 300;
    private const int MaxSamples = 64;
    private const int LinkReachCap = 16;
    // Read timing: ReadSamples per bound port and call in each of ReadTicks ticks.
    private const int ReadSamples = 10;
    private const int ReadTicks = 3;
    // The load fixtures: at most LatticeTarget one-block static grids (LatticePerTick a tick) LatticeUp metres above the
    // isolated port, never past GridBudget grids in the world (the adapter's scan stops at 512), and one static base of
    // BaseX x BaseY x BaseZ face-to-face Cargo150 blocks.
    private const int LatticeTarget = 300;
    private const int LatticePerTick = 100;
    private const double LatticeSpacing = 4;
    private const double LatticeUp = 60;
    private const int GridBudget = 480;
    private const int BaseX = 16, BaseY = 8, BaseZ = 16;
    // Frame windows (W3Perf), PERF-001's method: 3 s settle, 10 s window, ABA order.
    private static readonly TimeSpan WindowSettle = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
    private static readonly bool[] WindowTrading = [true, false, true, false, true, false];

    private sealed record FixtureGrid(string Name, double X, double Z);

    private static readonly FixtureGrid[] Fixtures =
    [
        new(IsoGrid, -8, 0),
        new(OffGrid, 8, 0),
        new(DockGrid, 0, 8),
        new(Dock2Grid, 0, -8)
    ];

    private readonly Stopwatch wall = new();
    private readonly object gate = new();
    private readonly IExchangePortProvider provider = LifecyclePlugin.DevExchangeProvider;
    // Raw link facts for the report (read members only), on a clock of its own so it never moves the provider's window.
    private readonly ExchangePortNative raw = new(server, new SessionAgeClock(() => Environment.TickCount64));
    private ExchangeHost? host;
    private Timer? timer;
    private int disposed;
    private int queued;
    private int finished;
    private int ticks;
    private int readyTick = -1;
    private Vector3D? lastCharacter;
    private int stableTicks;
    private int rayState; // 0 not requested, 1 requested, 2 done
    private (double X, double Y, double Z) frameUp = (0, 1, 0);
    private (double X, double Y, double Z)[] frameForwards = [];
    private Vector3D frameCharacter;
    private List<Dictionary<string, object?>>? rayRows;
    private int chosenFrame = -1;
    private readonly Dictionary<string, Vector3D> surfaces = new(StringComparer.Ordinal);
    private string? rayError;
    private IReadOnlyList<ExchangePortObservation> capturedPorts = [];
    private int captureCalls;
    // Captures that returned at least one port (the host had measured facts to show).
    private int nonEmptyCaptures;
    // Timeline.
    private int stage;
    private int stageTick;
    private string? pending;
    private int pendingTick;
    private ulong nonce = (ulong)Random.Shared.NextInt64(1, long.MaxValue);
    private int providerFirstTick = -1;
    private readonly Dictionary<string, string?> previewRefusals = new(StringComparer.Ordinal);
    private int isoIsolatedTick = -1;
    private ExchangeConfirmation? buyConfirmation;
    private ExchangeConfirmation? killConfirmation;
    private ExchangeConfirmation? uncertainConfirmation;
    private string? isoKey;
    private string? offKey;
    private string? dockKey;
    private string? dock2Key;
    private string? baseKey;
    private int connectTries;
    private int latticeSpawned;
    private bool latticeDone;
    private int deathTick = -1;
    private int respawnTick = -1;
    private Entity? deadCharacter;
    private string? respawnReport;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> completedOffScene = new();
    private readonly Dictionary<string, Dictionary<string, object?>> results = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, object?>> checks = new(StringComparer.Ordinal);
    private readonly List<Dictionary<string, object?>> presenceSamples = [];
    private readonly List<Dictionary<string, object?>> surveyTimes = [];
    private readonly Dictionary<string, List<double>> readTimes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, object?>> readCost = new(StringComparer.Ordinal);
    private readonly List<Dictionary<string, object?>> perfWindows = [];
    private readonly List<string> hostReports = [];
    private Dictionary<string, object?>? firstRead;
    private Dictionary<string, object?>? atSave;
    private Dictionary<string, object?>? load;
    // Sticky: a fixture lookup (Ports, FindBlock) stopped at MaxGrids or MaxScanBlocks, so a missing fixture may be unseen.
    private bool fixtureScanTruncated;
    // Frame windows (W3Perf).
    private FrameRecorder? frames;
    private int windowIndex = -1;
    private bool windowSampling;
    private int windowCaptures;
    private int windowNonEmpty;
    private TimeSpan windowStageStart;
    private bool tradingRestored = true;

    private bool Survey => cfg.Spike == LedgerDriverConfig.SpikeW3Survey;
    private bool Perf => cfg.Spike == LedgerDriverConfig.SpikeW3Perf;
    private bool Kill => cfg.Spike == LedgerDriverConfig.SpikeW3Kill;
    private bool Reload => cfg.Spike == LedgerDriverConfig.SpikeW3Reload;
    private int MaxTicks => Survey ? SurveyMaxTicks : Perf ? PerfMaxTicks : Kill ? KillMaxTicks : ReloadMaxTicks;

    public void Start()
    {
        host = ExchangeHost.ForProvider(provider, Report);
        cfg.WriteEvent("spikeStart", null, new Dictionary<string, object?>
        {
            ["mode"] = cfg.Spike,
            ["hostBuilt"] = host is not null,
            ["tradingOptIn"] = PlayerDiagnostics.Settings.IFExchangeTrading,
            ["commandsPaused"] = LedgerRuntime.CommandsPaused
        });
        wall.Start();
        timer = new Timer(_ => Queue(), null, Interval, Interval);
    }

    private void Report(string message)
    {
        lock (hostReports) if (hostReports.Count < MaxSamples) hostReports.Add(message);
        cfg.WriteEvent("w3HostReport", null, new Dictionary<string, object?> { ["message"] = Trim(message) });
    }

    private void Queue()
    {
        if (Volatile.Read(ref disposed) != 0 || Volatile.Read(ref finished) != 0 ||
            Interlocked.CompareExchange(ref queued, 1, 0) != 0) return;
        var submitted = false;
        try
        {
            if (!VRageCore.HasValue) return;
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                try
                {
                    CaptureLikeThePanel();
                    server.Scene.MoveToDCS().OnCompleted(() =>
                    {
                        try { lock (gate) Tick(); }
                        catch (Exception ex) { Fail(ex, "tick"); }
                        finally { Interlocked.Exchange(ref queued, 0); }
                    });
                }
                catch (Exception ex)
                {
                    Fail(ex, "queue");
                    Interlocked.Exchange(ref queued, 0);
                }
            });
            submitted = true;
        }
        catch (Exception ex) { Fail(ex, "enqueue"); }
        finally { if (!submitted) Interlocked.Exchange(ref queued, 0); }
    }

    /// <summary>Engine queue: the panel's port read. It only returns facts an earlier server-scene refresh measured.</summary>
    private void CaptureLikeThePanel()
    {
        if (host is null || Volatile.Read(ref readyTick) < 0 ||
            state.Capture().Ledger is not { Exchange: not null } ledger) return;
        Interlocked.Increment(ref captureCalls);
        var captured = host.CapturePorts(ledger, state.SessionGeneration);
        if (captured.Count > 0) Interlocked.Increment(ref nonEmptyCaptures);
        Volatile.Write(ref capturedPorts, captured);
    }

    /// <summary>Server scene thread, under gate.</summary>
    private void Tick()
    {
        if (Volatile.Read(ref disposed) != 0 || Volatile.Read(ref finished) != 0) return;
        if (!server.Scene.IsCurrentThreadDCS()) { Finish("spikeFailed", StorageInspector.NotOnServerSceneThread); return; }
        if (server.IsUnloading) { Finish("spikeFailed", StorageInspector.SessionUnloading); return; }
        ticks++;
        if (readyTick < 0)
        {
            var character = FindLocalCharacter();
            var timedOut = wall.Elapsed > ReadyTimeout;
            if (Survey)
            {
                TrackSettle(character);
                var settled = character is not null && stableTicks >= SettleTicks && wall.Elapsed >= MinSettle;
                if (!timedOut && !settled) return;
                if (Volatile.Read(ref rayState) == 0 && Frame(character)) { RequestRays(); return; }
                if (Volatile.Read(ref rayState) == 1 && !timedOut) return;
            }
            else if (!timedOut && (character is null || FindPort(IsoPort) is null)) return;
            readyTick = ticks;
            stageTick = ticks;
            cfg.WriteEvent("w3Ready", null, new Dictionary<string, object?>
            {
                ["mode"] = cfg.Spike,
                ["ticks"] = ticks,
                ["elapsedMs"] = wall.ElapsedMilliseconds,
                ["characterFound"] = character is not null,
                ["timedOut"] = timedOut,
                ["ledgerMode"] = state.Mode.ToString(),
                ["revision"] = state.Capture().Revision,
                ["exchange"] = state.Capture().Ledger?.Exchange is not null
            });
        }
        else if (pending is not null && ticks - pendingTick > PendingTimeoutTicks)
        {
            results[pending] = new Dictionary<string, object?> { ["label"] = pending, ["outcome"] = "noCompletion" };
            cfg.WriteEvent("w3Result", "NoCompletion", results[pending]);
            pending = null;
        }
        if (Survey) SurveyTimeline();
        else if (Perf) PerfTimeline();
        else if (Kill) KillTimeline();
        else ReloadTimeline();
        if (Volatile.Read(ref finished) == 0 && ticks - readyTick >= MaxTicks)
        {
            cfg.WriteEvent("w3Timeline", "WindowEnded", new Dictionary<string, object?> { ["stage"] = stage, ["pending"] = pending });
            Complete();
        }
    }

    private void Step(string what, Action run)
    {
        try { run(); }
        catch (Exception ex)
        {
            cfg.WriteEvent("spikeStepError", ex.GetType().Name, new Dictionary<string, object?> { ["spike"] = "W3-" + what, ["message"] = Trim(ex.Message) });
        }
    }

    private void Next(int next)
    {
        stage = next;
        stageTick = ticks;
    }

    private int InStage => ticks - stageTick;

    /// <summary>True once the provider's settle window has passed and the isolated port reads Isolated (or gave up).</summary>
    private bool WaitForSettle(string where)
    {
        if (providerFirstTick < 0) providerFirstTick = ticks;
        var settled = (ticks - providerFirstTick) * TickSeconds >= SettleSeconds && IsoIsolatedNow();
        SettleSample(where);
        if (settled) return true;
        if (InStage * TickSeconds <= SettleGiveUpTicks * 2) return false;
        cfg.WriteEvent("w3Timeline", "IsoNeverIsolated", new Dictionary<string, object?> { ["where"] = where });
        return true;
    }

    // ---- Perf timeline (reads and frame windows only; no write, no trade) -------------------------------------------
    private void PerfTimeline()
    {
        if (!Perf || pending is not null || Volatile.Read(ref finished) != 0) return;
        switch (stage)
        {
            case 0:
                Step("firstRead", () => FirstRead("perf"));
                Next(1);
                break;
            case 1:
                if (WaitForSettle("perf")) Next(2);
                break;
            case 2:
                Step("readCost", () => TimeReads("perf"));
                if (InStage >= ReadTicks) { SummarizeReads("perf"); Next(3); }
                break;
            case 3:
                Step("windows", Windows);
                break;
        }
    }

    /// <summary>ABA frame windows: IFExchangeTrading flipped in memory (never saved), the stats recorders sampling only
    /// inside each window. The probe makes no read of its own during the windows.</summary>
    private void Windows()
    {
        if (frames is null)
        {
            frames = new FrameRecorder();
            if (!frames.Register()) { cfg.WriteEvent("w3Timeline", "NoStatsRecorder", null); frames = null; Complete(); return; }
            tradingRestored = false;
            StartWindow(0);
            return;
        }
        var since = wall.Elapsed - windowStageStart;
        if (!windowSampling)
        {
            if (since < WindowSettle) return;
            frames.Begin();
            windowCaptures = Volatile.Read(ref captureCalls);
            windowNonEmpty = Volatile.Read(ref nonEmptyCaptures);
            windowSampling = true;
            windowStageStart = wall.Elapsed;
            return;
        }
        if (since < Window) return;
        var window = frames.End(windowIndex, WindowTrading[windowIndex], since.TotalSeconds);
        window["captureCalls"] = Volatile.Read(ref captureCalls) - windowCaptures;
        window["nonEmptyCaptures"] = Volatile.Read(ref nonEmptyCaptures) - windowNonEmpty;
        perfWindows.Add(window);
        cfg.WriteEvent("w3PerfWindow", null, perfWindows[^1]);
        if (windowIndex + 1 < WindowTrading.Length) { StartWindow(windowIndex + 1); return; }
        RestoreTrading();
        Complete();
    }

    private void StartWindow(int index)
    {
        windowIndex = index;
        windowSampling = false;
        windowStageStart = wall.Elapsed;
        SetTrading(WindowTrading[index]);
    }

    private static void SetTrading(bool on) => PlayerDiagnostics.Settings = PlayerDiagnostics.Settings with { IFExchangeTrading = on };

    private void RestoreTrading()
    {
        if (tradingRestored) return;
        SetTrading(true);
        tradingRestored = true;
        frames?.Unregister();
    }

    // ---- Kill timeline (one trade through the host; the runner stops the process after it) ---------------------------
    private void KillTimeline()
    {
        if (!Kill || pending is not null || Volatile.Read(ref finished) != 0) return;
        switch (stage)
        {
            case 0:
                Step("firstRead", () => FirstRead("kill"));
                Next(1);
                break;
            case 1:
                if (WaitForSettle("kill")) Next(2);
                break;
            case 2:
                Step("killBuy", () => killConfirmation = Trade("killBuy", Quarry, TradeSide.Buy, KillUnits, fixedNonce: KillNonce));
                if (killConfirmation is null) { Complete(); break; }
                Next(3);
                break;
            case 3:
                // The result is in; an Applied trade is reported and the probe then waits idle for the runner's stop.
                if (Field(Result("killBuy"), "outcome") is "Applied")
                {
                    var detail = new Dictionary<string, object?>(Result("killBuy")!)
                    {
                        ["orderId"] = killConfirmation!.Order.OrderId.ToString("N"),
                        ["limitTotal"] = killConfirmation.Order.LimitTotal,
                        ["expectedRevision"] = killConfirmation.Order.ExpectedRevision,
                        ["revisionAfter"] = state.Capture().Revision,
                        ["receiptsAfter"] = Exchange?.Receipts?.Length
                    };
                    cfg.WriteEvent("w3KillReady", null, detail);
                    Next(4);
                }
                else Complete();
                break;
            case 4:
                break; // idle until the runner stops the process (or the window ends: then spikeDone, which the runner fails)
        }
    }

    // ---- Reload timeline (trades through the product hosts only; no probe world write) -------------------------------
    private void ReloadTimeline()
    {
        if (!Reload || pending is not null || Volatile.Read(ref finished) != 0) return;
        switch (stage)
        {
            case 0:
                Step("firstRead", () => FirstRead("reload"));
                Next(1);
                break;
            case 1:
                if (WaitForSettle("reload")) Next(2);
                break;
            case 2:
                // The killed order, rebuilt: same revision, same nonce, same port facts, so the same order id.
                Step("repeatKilled", () => killConfirmation = Trade("reloadBuy", Quarry, TradeSide.Buy, KillUnits, fixedNonce: KillNonce));
                Next(3);
                break;
            case 3:
                if (killConfirmation is { } again) Step("replay", () => SubmitTrade("reloadBuyRetry", again, "retry", host!));
                Next(4);
                break;
            case 4:
                Step("limit", () => Trade("limitTrip", Quarry, TradeSide.Buy, 1, limitShortfall: 0.01m));
                Next(5);
                break;
            case 5:
                Step("uncertain", Uncertain);
                Next(6);
                break;
            case 6:
                // The panel's Preview refuses while quarantined (no confirmation); the probe then builds the order from the
                // port's last known units so the host's own quarantine gate is exercised too (must refuse, no native call).
                Step("quarantined", () => Trade("buyWhileQuarantined", Quarry, TradeSide.Buy, 1,
                    knownUnits: Field(Result("uncertainTrade"), "oreAfter") is { } ore ? Convert.ToDecimal(ore) : null));
                Next(7);
                break;
            case 7:
                if (uncertainConfirmation is { } witness)
                    Step("uncertainReplay", () => SubmitTrade("uncertainReplay", witness, "uncertainOrder", host!));
                Next(8);
                break;
            case 8:
                Step("acknowledge", Acknowledge);
                Next(9);
                break;
            case 9:
                Step("buyAfterAcknowledge", () => Trade("buyAfterAcknowledge", Quarry, TradeSide.Buy, 1));
                Next(10);
                break;
            case 10:
                Step("final", () => AtSave("reloadEnd"));
                Complete();
                break;
        }
    }

    /// <summary>A trade through a second product host over a provider whose read after the Apply adds a phantom stack: the
    /// one native move happens, verification fails, and the ledger must record Uncertain and quarantine.</summary>
    private void Uncertain()
    {
        var liar = ExchangeHost.ForProvider(new VerificationLiar(provider), Report);
        if (liar is null) { results["uncertainTrade"] = new() { ["label"] = "uncertainTrade", ["outcome"] = "noHost" }; return; }
        uncertainConfirmation = Trade("uncertainTrade", Quarry, TradeSide.Buy, 1, through: liar);
    }

    private void Acknowledge()
    {
        var witness = uncertainConfirmation;
        if (host is null || witness is null) { results["acknowledge"] = new() { ["label"] = "acknowledge", ["outcome"] = "prerequisite" }; return; }
        Pending("acknowledge");
        var before = state.Mode.ToString();
        host.Acknowledge(new ExchangeAcknowledgement(state.SessionGeneration, state.Capture().Revision, witness.Order.StationId, witness.Order.OrderId),
            () => true, result => OnServerScene("acknowledge", () => Completed("acknowledge", new Dictionary<string, object?>
            {
                ["outcome"] = result is null ? "unknown" : result.Accepted ? "accepted" : "refused",
                ["refusal"] = result?.Refusal.ToString(),
                ["error"] = result?.Error,
                ["resumed"] = result?.Resumed,
                ["replayed"] = result?.Replayed,
                ["modeBefore"] = before,
                ["modeAfter"] = state.Mode.ToString()
            }, result is { Accepted: false } ? result.Refusal.ToString() : null)));
    }

    // ---- reads ------------------------------------------------------------------------------------------------------
    private readonly record struct PortHit(Entity Grid, CubeBlockComponent Block, InventoryComponent Inventory, string? Key);

    /// <summary>Every named W3 container (by block debug name) within SearchRadius of the isolated port or the character,
    /// with its port key computed the way the product does.</summary>
    private Dictionary<string, PortHit> Ports()
    {
        var hits = new Dictionary<string, PortHit>(StringComparer.Ordinal);
        var center = surfaces.TryGetValue(IsoGrid, out var iso) ? iso : Position(FindLocalCharacter());
        if (center is not { } c) return hits;
        int grids = 0, blocks = 0;
        foreach (Entity grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++grids > MaxGrids || blocks > MaxScanBlocks) { fixtureScanTruncated = true; break; }
            if (grid.DebugName is not { } name || !name.StartsWith(Prefix, StringComparison.Ordinal)) continue;
            if (Position(grid) is not { } g || Distance(g, c) > SearchRadius) continue;
            grid.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
            {
                if (++blocks > MaxScanBlocks || block.Entity.DebugName is not { } blockName) return;
                var slot = 0;
                foreach (var component in block.Entity.Components)
                {
                    if (component is not InventoryComponent inventory) continue;
                    var min = block.AABB.Min;
                    if (slot == 0)
                        hits[blockName] = new PortHit(grid, block, inventory,
                            PortKey.TryFormat(g.X, g.Y, g.Z, min.X, min.Y, min.Z, block.Definition.Guid, slot));
                    slot++;
                }
            }, includeSubgrids: false);
        }
        if (blocks > MaxScanBlocks) fixtureScanTruncated = true;
        return hits;
    }

    private PortHit? FindPort(string blockName) => Ports().TryGetValue(blockName, out var hit) ? hit : null;

    private PortHit? FindPortByKey(string key) => Ports().Values.Where(p => p.Key == key).Select(p => (PortHit?)p).FirstOrDefault();

    /// <summary>Read only: a named grid (any prefix), by debug name.</summary>
    private Entity? FindGrid(string gridName)
    {
        var seen = 0;
        foreach (Entity grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++seen > MaxGrids) { fixtureScanTruncated = true; break; }
            if (string.Equals(grid.DebugName, gridName, StringComparison.Ordinal)) return grid;
        }
        return null;
    }

    /// <summary>Read only: a named block of a named grid.</summary>
    private CubeBlockComponent? FindBlock(string gridName, string blockName)
    {
        CubeBlockComponent? found = null;
        FindGrid(gridName)?.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<CubeBlockComponent>(b =>
        {
            if (found is null && string.Equals(b.Entity.DebugName, blockName, StringComparison.Ordinal)) found = b;
        }, includeSubgrids: false);
        return found;
    }

    private static T? Part<T>(CubeBlockComponent? block) where T : class
    {
        if (block is null) return null;
        foreach (var component in block.Entity.Components)
            if (component is T part) return part;
        return null;
    }

    private WorldExchange? Exchange => state.Capture().Ledger?.Exchange;

    private static decimal? Ore(PortHit? port) =>
        port?.Inventory is { } inventory && Item(IronOre) is { } ore ? (decimal)inventory.CountItem(ore) : null;

    /// <summary>One provider read of a port, as the host makes it: the writers verdict and the failure, if any.</summary>
    private (string? Writers, string? Failure, bool Resolved) Observe(string? key)
    {
        if (key is null || Exchange is not { } exchange) return (null, "noKeyOrExchange", false);
        if (providerFirstTick < 0) providerFirstTick = ticks;
        var port = provider.PortFor(server, key);
        if (port is null) return (null, "notResolved", false);
        var read = port.Observe(key, exchange.ItemDefinitionId);
        return (read.Observation?.Writers.ToString(), read.Failure, true);
    }

    /// <summary>
    /// Settle-window evidence (reads only): the Iso port's provider read, the probe's own session-age clock (started at
    /// its first sample), the game time the provider's clock uses and the wall clock, so a window that never closes
    /// shows which clock held it.
    /// </summary>
    private void SettleSample(string where)
    {
        var key = isoKey ?? Exchange?.Ports.FirstOrDefault(p => p.StationId == Quarry)?.PortKey ?? FindPort(IsoPort)?.Key;
        var (writers, failure, resolved) = Observe(key);
        TimeSpan? rawAge = null, frameTime = null;
        try { rawAge = raw.SessionAge(); frameTime = server.TryGet<IGameTime>()?.FrameTime; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { failure ??= ex.GetType().Name; }
        cfg.WriteEvent("w3SettleSample", null, new Dictionary<string, object?>
        {
            ["where"] = where,
            ["inStage"] = InStage,
            ["sinceProviderFirst"] = (ticks - providerFirstTick) * TickSeconds,
            ["wallSeconds"] = Math.Round(wall.Elapsed.TotalSeconds, 2),
            ["rawAgeSeconds"] = rawAge is { } a ? Math.Round(a.TotalSeconds, 2) : null,
            ["frameTimeSeconds"] = frameTime is { } f ? Math.Round(f.TotalSeconds, 2) : null,
            ["writers"] = writers,
            ["failure"] = failure,
            ["resolved"] = resolved
        });
    }

    private bool IsoIsolatedNow()
    {
        var key = isoKey ??= Exchange?.Ports.FirstOrDefault(p => p.StationId == Quarry)?.PortKey ?? FindPort(IsoPort)?.Key;
        var isolated = Observe(key).Writers == nameof(PortWriters.Isolated);
        if (isolated && isoIsolatedTick < 0) isoIsolatedTick = ticks;
        return isolated;
    }

    /// <summary>The raw link facts of one port (read members only): conveyor reach (up to LinkReachCap) and the physical test.</summary>
    private Dictionary<string, object?> Links(PortHit? hit)
    {
        int? reach = null; bool? linked = null; string? error = null;
        if (hit is { } port)
        {
            try { reach = raw.ReachableInventories(port.Inventory, LinkReachCap); linked = raw.PhysicallyLinked(port.Inventory); }
            catch (Exception ex) { error = ex.GetType().Name; }
        }
        return new Dictionary<string, object?> { ["found"] = hit is not null, ["reach"] = reach, ["linked"] = linked, ["error"] = error };
    }

    private void Check(string name, Dictionary<string, object?> detail)
    {
        detail["check"] = name;
        detail["since"] = ticks - readyTick;
        checks[name] = detail;
        cfg.WriteEvent("w3Check", null, detail);
    }

    private readonly record struct CharacterFacts(int Owned, int Alive, int Dead, int LifeUnknown, Entity? FirstAlive, Entity? FirstDead, Entity? First);

    /// <summary>The characters owned by the local identity, split by CharacterLifeComponent.IsAlive.</summary>
    private CharacterFacts Characters()
    {
        var identities = server.TryGet<IdentitiesSessionComponent>() ?? server.SessionComponents.TryGet<IdentitiesSessionComponent>();
        var local = identities?.LocalIdentity;
        int owned = 0, alive = 0, dead = 0, unknown = 0, seen = 0;
        Entity? firstAlive = null, firstDead = null, first = null;
        foreach (Entity entity in server.GetEntitiesOfType<CharacterComponent>())
        {
            if (++seen > 256) break;
            if (entity.TryGetOwner() is not { } owner || local is not { } l || !owner.Equals(l)) continue;
            owned++;
            first ??= entity;
            switch (entity.TryGet<CharacterLifeComponent>()?.IsAlive)
            {
                case true: alive++; firstAlive ??= entity; break;
                case false: dead++; firstDead ??= entity; break;
                default: unknown++; break;
            }
        }
        return new CharacterFacts(owned, alive, dead, unknown, firstAlive, firstDead, first);
    }

    private Entity? FindLocalCharacter()
    {
        var facts = Characters();
        return facts.FirstAlive ?? facts.First;
    }

    /// <summary>Presence as the product measures it for the isolated port, beside the facts it depends on.</summary>
    private void Presence(string when)
    {
        var key = isoKey ?? FindPort(IsoPort)?.Key;
        var measured = key is null ? null : provider.MeasurePresence(server, key);
        var facts = Characters();
        var port = FindPort(IsoPort);
        var block = port?.Block.Grid?.GetWorldTransform(port.Value.Block.AABB.Min).Position;
        double? To(Entity? character) => Position(character) is { } c && block is { } b ? Math.Round(Distance(c, b), 3) : null;
        var row = new Dictionary<string, object?>
        {
            ["when"] = when,
            ["since"] = ticks - readyTick,
            ["key"] = key,
            ["measuredMeters"] = measured is null ? null : Math.Round(measured.DistanceMeters, 3),
            ["measuredKeyMatches"] = measured?.PortKey == key,
            ["owned"] = facts.Owned,
            ["alive"] = facts.Alive,
            ["dead"] = facts.Dead,
            ["lifeUnknown"] = facts.LifeUnknown,
            ["aliveToBlockMeters"] = To(facts.FirstAlive),
            ["deadToBlockMeters"] = To(facts.FirstDead),
            ["seated"] = facts.FirstAlive?.TryGet<SeatableComponent>()?.CurrentSeat is not null
        };
        presenceSamples.Add(row);
        cfg.WriteEvent("w3Presence", null, row);
    }

    /// <summary>Times the three bound-port reads the host's refresh makes per binding (PortFor, Observe, MeasurePresence),
    /// ReadSamples times each, on the server scene. Cost per refresh is their sum over the bindings.</summary>
    private void TimeReads(string where)
    {
        if (Exchange is not { } exchange) return;
        if (providerFirstTick < 0) providerFirstTick = ticks;
        foreach (var binding in exchange.Ports)
        {
            var key = binding.PortKey;
            for (var i = 0; i < ReadSamples; i++)
            {
                var clock = Stopwatch.StartNew();
                var port = provider.PortFor(server, key);
                var portFor = clock.Elapsed.TotalMilliseconds;
                clock.Restart();
                var read = port?.Observe(key, exchange.ItemDefinitionId);
                var observe = clock.Elapsed.TotalMilliseconds;
                clock.Restart();
                var presence = provider.MeasurePresence(server, key);
                var measure = clock.Elapsed.TotalMilliseconds;
                Add(where + ":" + binding.StationId + ":portFor", portFor);
                Add(where + ":" + binding.StationId + ":observe", observe);
                Add(where + ":" + binding.StationId + ":presence", measure);
                Add(where + ":" + binding.StationId + ":refresh", portFor + observe + measure);
                if (i == 0)
                {
                    var tag = where + ":" + binding.StationId;
                    readCost[tag] = new Dictionary<string, object?>
                    {
                        ["where"] = where,
                        ["station"] = binding.StationId,
                        ["resolved"] = port is not null,
                        ["writers"] = read?.Observation?.Writers.ToString(),
                        ["presence"] = presence is null ? null : Math.Round(presence.DistanceMeters, 2)
                    };
                }
            }
        }
        void Add(string name, double ms)
        {
            if (!readTimes.TryGetValue(name, out var list)) readTimes[name] = list = [];
            list.Add(ms);
        }
    }

    private void SummarizeReads(string where)
    {
        var world = CountWorld();
        var summary = new Dictionary<string, object?> { ["where"] = where, ["grids"] = world.Grids, ["blocks"] = world.Blocks, ["countTruncated"] = world.Truncated };
        var perRefresh = 0.0;
        foreach (var (name, list) in readTimes.Where(t => t.Key.StartsWith(where + ":", StringComparison.Ordinal)).OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            var sorted = list.Order().ToArray();
            var stats = new Dictionary<string, object?>
            {
                ["count"] = sorted.Length,
                ["median"] = Math.Round(sorted[sorted.Length / 2], 4),
                ["p95"] = Math.Round(sorted[Math.Max(0, (int)Math.Ceiling(sorted.Length * 0.95) - 1)], 4),
                ["max"] = Math.Round(sorted[^1], 4)
            };
            summary[name[(where.Length + 1)..]] = stats;
            if (name.EndsWith(":refresh", StringComparison.Ordinal)) perRefresh += sorted[sorted.Length / 2];
        }
        summary["medianPerRefreshAllBindingsMs"] = Math.Round(perRefresh, 4);
        summary["facts"] = readCost.Where(r => r.Key.StartsWith(where + ":", StringComparison.Ordinal)).Select(r => r.Value).ToArray();
        readCost["summary:" + where] = summary;
        cfg.WriteEvent("w3ReadCost", null, summary);
    }

    private (int Grids, long Blocks, bool Truncated) CountWorld()
    {
        int grids = 0; long blocks = 0;
        foreach (Entity grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++grids > MaxCountedGrids) return (grids - 1, blocks, true);
            blocks += grid.TryGet<CubeGridComponent>()?.CubeBlockStorage.CubeBlockCount ?? 0;
        }
        return (grids, blocks, false);
    }

    /// <summary>Times ONE provider survey on the server scene.</summary>
    private void TimeSurvey(string where)
    {
        if (Exchange is not { } exchange) return;
        var clock = Stopwatch.StartNew();
        var survey = provider.SurveyBindCandidates(server, exchange);
        clock.Stop();
        if (surveyTimes.Count < MaxSamples)
            surveyTimes.Add(new Dictionary<string, object?>
            {
                ["where"] = where,
                ["ms"] = Math.Round(clock.Elapsed.TotalMilliseconds, 3),
                ["surveyNull"] = survey is null,
                ["candidates"] = survey?.Candidates.Count
            });
    }

    /// <summary>The first read of a launch on the run's own save: what the save holds.</summary>
    private void FirstRead(string when)
    {
        var ledger = state.Capture().Ledger;
        isoKey = ledger?.Exchange?.Ports.FirstOrDefault(p => p.StationId == Quarry)?.PortKey;
        var port = FindPort(IsoPort);
        firstRead = new Dictionary<string, object?>
        {
            ["when"] = when,
            ["mode"] = state.Mode.ToString(),
            ["revision"] = state.Capture().Revision,
            ["bindings"] = ledger?.Exchange?.Ports.Length,
            ["isoBoundKey"] = isoKey,
            ["isoKeyMatches"] = isoKey is not null && port?.Key == isoKey,
            ["receipts"] = ledger?.Exchange?.Receipts?.Length,
            ["credits"] = ledger?.State.Credits,
            ["isoOre"] = Ore(port)
        };
        cfg.WriteEvent("w3FirstRead", null, firstRead);
        Step("presence", () => Presence(when + "Start"));
    }

    private void AtSave(string when)
    {
        var ledger = state.Capture().Ledger;
        atSave = new Dictionary<string, object?>
        {
            ["when"] = when,
            ["mode"] = state.Mode.ToString(),
            ["revision"] = state.Capture().Revision,
            ["bindings"] = ledger?.Exchange?.Ports.Length,
            ["receipts"] = ledger?.Exchange?.Receipts?.Length,
            ["credits"] = ledger?.State.Credits,
            ["isoOre"] = Ore(FindPort(IsoPort))
        };
        cfg.WriteEvent("w3AtEnd", null, atSave);
    }

    // ---- host submissions -------------------------------------------------------------------------------------------
    private void Pending(string label)
    {
        pending = label;
        pendingTick = ticks;
    }

    /// <summary>Host completions run on the server scene, except an early refusal, which completes synchronously on the
    /// engine queue: hop it to the server scene.</summary>
    private void OnServerScene(string label, Action run)
    {
        void Guarded()
        {
            try { run(); }
            catch (Exception ex)
            {
                cfg.WriteEvent("spikeStepError", ex.GetType().Name, new Dictionary<string, object?> { ["spike"] = "W3-completion-" + label, ["message"] = Trim(ex.Message) });
            }
        }
        if (server.Scene.IsCurrentThreadDCS()) Guarded();
        else
        {
            completedOffScene.Enqueue(label);
            server.Scene.MoveToDCS().OnCompleted(Guarded);
        }
    }

    private void Completed(string label, Dictionary<string, object?> detail, string? error)
    {
        lock (gate)
        {
            detail["label"] = label;
            detail["sinceCompleted"] = readyTick < 0 ? null : ticks - readyTick;
            detail["onServerScene"] = server.Scene.IsCurrentThreadDCS();
            results[label] = detail;
            cfg.WriteEvent("w3Result", error, detail);
            if (pending == label) pending = null;
        }
    }

    private void SetUp()
    {
        if (host is null) { results["setUp"] = new() { ["outcome"] = "noHost" }; return; }
        Pending("setUp");
        host.SubmitSetUp(new ExchangeSetUpRequest(state.SessionGeneration, state.Capture().Revision), () => true, result => OnServerScene("setUp", () =>
            Completed("setUp", new Dictionary<string, object?>
            {
                ["outcome"] = result is null ? "unknown" : result.Accepted ? "accepted" : "refused",
                ["refusal"] = result?.Refusal.ToString(),
                ["error"] = result?.Error
            }, result is { Accepted: false } ? result.Refusal.ToString() : null)));
    }

    /// <summary>A real bind (replaces null) or rebind (replaces the station's current port) through the product host.</summary>
    private void Bind(string label, string stationId, string? portKey, string? replaces = null)
    {
        if (host is null || portKey is null || Exchange is not { } exchange)
        {
            results[label] = new() { ["label"] = label, ["outcome"] = "prerequisite", ["key"] = portKey };
            return;
        }
        var survey = provider.SurveyBindCandidates(server, exchange)?.Find(portKey);
        var facts = new Dictionary<string, object?>
        {
            ["key"] = portKey,
            ["rebind"] = replaces is not null,
            ["candidateListed"] = survey is not null,
            ["candidateStatic"] = survey?.IsStatic,
            ["candidateConveyor"] = survey?.ConveyorConnected,
            ["candidateDistance"] = survey is null ? null : Math.Round(survey.DistanceMeters, 2)
        };
        Pending(label);
        host.SubmitBind(new PortBindRequest(state.SessionGeneration, state.Capture().Revision, stationId, portKey, replaces), () => true, result => OnServerScene(label, () =>
        {
            facts["outcome"] = result is null ? "unknown" : result.Accepted ? "accepted" : "refused";
            facts["refusal"] = result?.Refusal.ToString();
            facts["bindRefusal"] = result?.BindRefusal.ToString();
            facts["error"] = result?.Error;
            facts["bound"] = result?.Binding?.PortKey;
            Completed(label, facts, result is { Accepted: false } ? result.Refusal.ToString() : null);
        }));
    }

    /// <summary>
    /// Dev lever, stated in the report: binds the foundry to a port with the facts written here (static, isolated, 5 m away,
    /// 2.5 km from the other bound port, current port empty), through the ledger's BindPort (no port I/O), so a TRADE at a
    /// port the bind rules would refuse (or that is changed after its bind) can be measured.
    /// </summary>
    private void ForcedBind(string label, string stationId, string? portKey)
    {
        var snapshot = state.Capture();
        if (portKey is null || snapshot.Ledger?.Exchange is not { } exchange)
        {
            results[label] = new() { ["label"] = label, ["outcome"] = "prerequisite" };
            return;
        }
        var others = exchange.Ports.Where(p => p.StationId != stationId).ToDictionary(p => p.PortKey, _ => (double?)2_500);
        var current = exchange.Ports.FirstOrDefault(p => p.StationId == stationId);
        var facts = new PortBindFacts(portKey, true, PortWriters.Isolated, 5, others, current?.PortKey, CurrentPortState.Empty);
        var context = new LedgerCommandContext(LedgerCaller.AuthenticatedServer, state.SessionGeneration, snapshot.Revision);
        var result = state.BindPort(context, stationId, portKey, facts);
        var detail = new Dictionary<string, object?>
        {
            ["label"] = label,
            ["key"] = portKey,
            ["outcome"] = result.Accepted ? "accepted" : "refused",
            ["refusal"] = result.Refusal.ToString(),
            ["error"] = result.Error,
            ["forcedFacts"] = true
        };
        results[label] = detail;
        cfg.WriteEvent("w3Result", result.Accepted ? null : result.Refusal.ToString(), detail);
    }

    /// <summary>
    /// A trade as the panel builds it: one provider read of the bound port on the server scene, ExchangePanelView.Preview,
    /// then Submit through <paramref name="through"/> (the probe's host by default). A fixed nonce rebuilds the same order id
    /// at the same revision; a limit shortfall lowers the buy limit below the quote; known units build the order from the
    /// probe's seed when the port cannot be read (the host then decides).
    /// </summary>
    private ExchangeConfirmation? Trade(string label, string stationId, TradeSide side, long units, decimal? knownUnits = null,
        ulong? fixedNonce = null, decimal limitShortfall = 0, ExchangeHost? through = null)
    {
        var target = through ?? host;
        var ledger = state.Capture().Ledger;
        var exchange = ledger?.Exchange;
        var binding = exchange?.Ports.FirstOrDefault(p => p.StationId == stationId);
        if (target is null || ledger is null || exchange is null || binding is null)
        {
            results[label] = new() { ["label"] = label, ["outcome"] = "prerequisite", ["bound"] = binding is not null };
            return null;
        }
        var source = "direct";
        ExchangePortView? view = null;
        if (providerFirstTick < 0) providerFirstTick = ticks;
        var read = provider.PortFor(server, binding.PortKey)?.Observe(binding.PortKey, exchange.ItemDefinitionId);
        if (read?.Observation is { } observation)
            view = ExchangePortView.FromObservation(stationId, exchange.ItemDefinitionId, observation, null);
        var quote = ExchangePanelView.Preview(ledger, stationId, side, units, view, state.SessionGeneration, fixedNonce ?? nonce++);
        var confirmation = quote.Confirmation;
        if (confirmation is null && knownUnits is { } known)
        {
            source = "probeOrder";
            var total = FrontierMarket.Quote(ledger.State, stationId, side, units);
            if (total.Error is null)
                confirmation = new ExchangeConfirmation(state.SessionGeneration, new StationOrder(StationExchange.NewOrderId(ledger.Revision, fixedNonce ?? nonce++),
                    stationId, side, units, total.Total, binding.PortKey, exchange.ItemDefinitionId, (long)known, ledger.Revision));
        }
        if (confirmation is null)
        {
            results[label] = new() { ["label"] = label, ["outcome"] = "noConfirmation", ["previewRefusal"] = quote.Refusal, ["source"] = source };
            cfg.WriteEvent("w3Result", "NoConfirmation", results[label]);
            return null;
        }
        if (limitShortfall != 0)
        {
            source += ":limitBelowQuote";
            confirmation = confirmation with { Order = confirmation.Order with { LimitTotal = confirmation.Order.LimitTotal - limitShortfall } };
        }
        if (quote.Confirmation is null) previewRefusals[label] = quote.Refusal;
        SubmitTrade(label, confirmation, source, target);
        return confirmation;
    }

    private void SubmitTrade(string label, ExchangeConfirmation confirmation, string source, ExchangeHost through)
    {
        var port = FindPortByKey(confirmation.Order.PortKey);
        var ship = label == "sellDock" ? FindPort(ShipCargo) : null;
        var before = Ore(port);
        var shipBefore = Ore(ship);
        var creditsBefore = state.Capture().Ledger?.State.Credits;
        var modeBefore = state.Mode.ToString();
        Pending(label);
        through.Submit(confirmation, () => true, result => OnServerScene(label, () =>
        {
            var after = Ore(port);
            var shipAfter = Ore(ship);
            Completed(label, new Dictionary<string, object?>
            {
                ["source"] = source,
                ["station"] = confirmation.Order.StationId,
                ["side"] = confirmation.Order.Side.ToString(),
                ["units"] = confirmation.Order.Units,
                ["key"] = confirmation.Order.PortKey,
                ["orderId"] = confirmation.Order.OrderId.ToString("N"),
                ["limitTotal"] = confirmation.Order.LimitTotal,
                ["outcome"] = result is null ? "unknown" : result.Receipt?.Outcome.ToString() ?? (result.Replayed ? "replayed" : "refused"),
                ["refusal"] = result?.Refusal.ToString(),
                ["portRefusal"] = result?.PortRefusal.ToString(),
                ["error"] = result?.Error,
                ["replayed"] = result?.Replayed,
                ["nativeInvoked"] = result?.NativeInvoked,
                ["verificationFailures"] = result?.VerificationFailures.ToArray(),
                ["receiptOutcome"] = result?.Receipt?.Outcome.ToString(),
                ["oreBefore"] = before,
                ["oreAfter"] = after,
                ["oreDelta"] = before is { } b && after is { } a ? a - b : null,
                ["shipOreBefore"] = shipBefore,
                ["shipOreAfter"] = shipAfter,
                ["creditsBefore"] = creditsBefore,
                ["creditsAfter"] = result?.Snapshot?.Ledger?.State.Credits,
                ["modeBefore"] = modeBefore,
                ["modeAfter"] = state.Mode.ToString()
            }, result is null ? "Unknown" : result.Receipt is null && !result.Replayed ? result.Refusal.ToString() : null);
        }));
    }

    // ---- frame and surface rays (Survey) ----------------------------------------------------------------------------
    private void TrackSettle(Entity? character)
    {
        var position = Position(character);
        stableTicks = position is { } p && lastCharacter is { } last && Distance(last, p) < SettleMeters ? stableTicks + 1 : 0;
        lastCharacter = position;
    }

    private bool Frame(Entity? character)
    {
        if (Transform(character) is not { } t) return false;
        var up = Unit(t.Orientation.GetUp());
        var rejected = Reject(t.Orientation.GetForward(), up);
        if (Length(rejected) < 1e-3) rejected = Reject(Math.Abs(up.X) < 0.9 ? new Vector3(1, 0, 0) : new Vector3(0, 0, 1), up);
        var forward = Unit(rejected);
        var right = Unit(Cross(forward, up));
        frameUp = up;
        frameForwards = [forward, right, Neg(forward), Neg(right)];
        frameCharacter = t.Position;
        return true;
    }

    /// <summary>A grid-local axis in the world for a rotation built like GridBuilder.SetRotation(forward, up).</summary>
    private static (double X, double Y, double Z) GridAxis((double X, double Y, double Z) forward, (double X, double Y, double Z) up, Vector3 local) =>
        Unit(Quaternion.CreateFromForwardUp(F(forward), F(up)) * local);

    private void RequestRays()
    {
        Volatile.Write(ref rayState, 1);
        var physics = server.TryGet<IPhysics>();
        if (physics is null) { rayError = "NoPhysics"; Volatile.Write(ref rayState, 2); return; }
        server.Scene.MoveToDCS<global::Keen.Game2.Simulation.Physics>().OnCompleted(() =>
        {
            try { if (Volatile.Read(ref finished) == 0 && Volatile.Read(ref disposed) == 0) CastRays(physics); }
            catch (Exception ex) { rayError = ex.GetType().Name + ": " + Trim(ex.Message); }
            finally { Volatile.Write(ref rayState, 2); }
        });
    }

    /// <summary>Physics DCS. The first frame whose Iso, Off and Dock rays all hit a voxel first gives the surface points.</summary>
    private void CastRays(IPhysics physics)
    {
        var rows = new List<Dictionary<string, object?>>();
        for (var i = 0; i < frameForwards.Length && chosenFrame < 0; i++)
        {
            var x = GridAxis(frameForwards[i], frameUp, new Vector3(1, 0, 0));
            var z = GridAxis(frameForwards[i], frameUp, new Vector3(0, 0, 1));
            var hits = new Dictionary<string, Vector3D>(StringComparer.Ordinal);
            foreach (var fixture in Fixtures)
            {
                var top = Offset(Offset(frameCharacter, x, fixture.X, frameUp, RayAbove), z, fixture.Z, frameUp, 0);
                if (Ray(physics, top, i, fixture.Name, rows) is { } hit) hits[fixture.Name] = hit;
            }
            if (!hits.ContainsKey(IsoGrid) || !hits.ContainsKey(OffGrid) || !hits.ContainsKey(DockGrid)) continue;
            chosenFrame = i;
            foreach (var (name, hit) in hits) surfaces[name] = hit;
        }
        rayRows = rows;
    }

    private Vector3D? Ray(IPhysics physics, Vector3D top, int frame, string role, List<Dictionary<string, object?>> rows)
    {
        var row = new Dictionary<string, object?> { ["frame"] = frame, ["role"] = role };
        rows.Add(row);
        try
        {
            using Buffer<SweepQueryHit> hits = default;
            var args = new RayCastArgs { Position = top, Direction = F(Neg(frameUp)) * (float)RayLength };
            physics.CastRay(hits, in args, CollisionPreset.Closest);
            row["hit"] = hits.Count > 0;
            if (hits.Count == 0) return null;
            var hit = hits[0];
            var voxel = VoxelStorageComponentBase.IsEntityVoxel(Entity.TryGetFromDataEntity((server.Scene, hit.Body)));
            row["voxel"] = voxel;
            return voxel ? hit.Position : null;
        }
        catch (Exception ex)
        {
            row["error"] = ex.GetType().Name;
            return null;
        }
    }

    // ---- survey checks (reads only) ---------------------------------------------------------------------------------
    /// <summary>The switched-off sorter: its Enabled read-back, the port's raw link facts, the provider's verdict and the
    /// survey's conveyor flag.</summary>
    private void OffCheck()
    {
        var sorter = Part<PowerableBlockComponent>(FindBlock(OffGrid, OffSorter));
        var port = FindPort(OffPort);
        offKey = port?.Key;
        var observed = Observe(offKey);
        var candidate = Exchange is { } exchange && offKey is not null ? provider.SurveyBindCandidates(server, exchange)?.Find(offKey) : null;
        Check("off", new Dictionary<string, object?>
        {
            ["sorterFound"] = sorter is not null,
            ["sorterEnabled"] = sorter?.Enabled,
            ["key"] = offKey,
            ["links"] = Links(port),
            ["writers"] = observed.Writers,
            ["readFailure"] = observed.Failure,
            ["surveyConveyor"] = candidate?.ConveyorConnected
        });
    }

    /// <summary>The dock port before its connector: it must read Isolated (so its forced bind states true facts).</summary>
    private void DockBefore()
    {
        var port = FindPort(DockPort);
        dockKey = port?.Key;
        var observed = Observe(dockKey);
        Check("dockBefore", new Dictionary<string, object?>
        {
            ["key"] = dockKey,
            ["links"] = Links(port),
            ["writers"] = observed.Writers,
            ["readFailure"] = observed.Failure,
            ["ore"] = Ore(port)
        });
    }

    /// <summary>A docked port: the connector lock, the port's raw facts (reach counts the ship's inventories), the
    /// provider's verdict, the host's captured verdict for the bound station, and whether its key survived the attach.</summary>
    private void DockCheck(string name, string connectorGrid, string connectorName, string shipGrid, string shipConnector, string portName,
        string? boundKey, string? station)
    {
        var connector = Part<MechanicalBlockComponent>(FindBlock(connectorGrid, connectorName));
        var shipSide = Part<MechanicalBlockComponent>(FindBlock(shipGrid, shipConnector));
        var port = FindPort(portName);
        var observed = Observe(port?.Key);
        var captured = station is null ? null : Volatile.Read(ref capturedPorts).FirstOrDefault(o => o.StationId == station);
        Check(name, new Dictionary<string, object?>
        {
            ["connectorFound"] = connector is not null,
            ["shipConnectorFound"] = shipSide is not null,
            ["connected"] = connector?.IsConnected,
            ["shipConnected"] = shipSide?.IsConnected,
            ["key"] = port?.Key,
            ["keyEqualsBound"] = boundKey is null ? null : port?.Key == boundKey,
            ["links"] = Links(port),
            ["writers"] = observed.Writers,
            ["readFailure"] = observed.Failure,
            ["capturedWriters"] = captured?.Observation.Writers.ToString(),
            ["ore"] = Ore(port),
            ["shipOre"] = Ore(FindPort(shipGrid == ShipGrid ? ShipCargo : Ship2Cargo))
        });
    }

    /// <summary>The connector pair's pivots in the world and their gap (the lock needs at most 0.1 m and 5 degrees).</summary>
    private Dictionary<string, object?> PivotGap(MechanicalBlockComponent? a, MechanicalBlockComponent? b)
    {
        if (a is null || b is null) return new() { ["found"] = false };
        var pa = a.WorldSpacePivotTransform;
        var pb = b.WorldSpacePivotTransform;
        var fa = pa.Orientation.GetForward();
        var fb = pb.Orientation.GetForward();
        var dot = fa.X * fb.X + fa.Y * fb.Y + fa.Z * fb.Z;
        return new()
        {
            ["found"] = true,
            ["gapMeters"] = Math.Round(Distance(pa.Position, pb.Position), 4),
            ["forwardDot"] = Math.Round(dot, 4),
            ["readyA"] = !a.IsConnected,
            ["readyB"] = !b.IsConnected
        };
    }

    private Dictionary<string, object?> BaseFacts()
    {
        var grid = FindGrid(BaseGrid);
        var storage = grid?.TryGet<CubeGridComponent>()?.CubeBlockStorage;
        var block = storage?.TryGetCubeBlock(Vector3I.Zero);
        string? key = null;
        if (block is not null && Position(grid) is { } g)
        {
            var min = block.AABB.Min;
            key = PortKey.TryFormat(g.X, g.Y, g.Z, min.X, min.Y, min.Z, block.Definition.Guid, 0);
        }
        baseKey = key;
        return new()
        {
            ["found"] = grid is not null,
            ["blocks"] = storage?.CubeBlockCount,
            ["portBlock"] = block?.Entity.DebugName,
            ["key"] = key
        };
    }

    // ==== SURVEY WRITES ==============================================================================================
    // Every world write of the probe itself is in this region, each method starts with the Survey guard, and the region is
    // entered only through SurveyTimeline (called only in Survey). The contract test LedgerW3GuardTests pins this. The
    // product host's set-up, bind and trade submissions are not probe writes: they pass the host's own gates.

    private void SurveyTimeline()
    {
        if (!Survey) return;
        if (pending is not null || Volatile.Read(ref finished) != 0) return;
        switch (stage)
        {
            case 0:
                Step("spawn", Spawn);
                Next(1);
                break;
            case 1:
                Step("seed", Seed);
                Step("switchOff", SwitchOff);
                Step("teleport", TeleportNearIso);
                Step("presence", () => Presence("afterTeleport"));
                Step("setUp", SetUp);
                Next(2);
                break;
            case 2:
                if (Exchange is null)
                {
                    if (InStage > 12) { cfg.WriteEvent("w3Timeline", "ExchangeNotSetUp", null); Complete(); }
                    break;
                }
                isoKey = FindPort(IsoPort)?.Key;
                Next(3);
                break;
            case 3:
                if (WaitForSettle("survey")) Next(4);
                break;
            case 4:
                isoKey = FindPort(IsoPort)?.Key;
                Step("bind", () => Bind("bind", Quarry, isoKey));
                Next(5);
                break;
            case 5:
                // Switched-off conveyor: the port must read Shared, and a first bind of it refuses on the 2 km rule (the
                // quarry's port is beside it), not on the conveyor (ADR-010 amendment 9).
                Step("off", OffCheck);
                Step("bindOff", () => Bind("bindOff", Foundry, offKey));
                Next(6);
                break;
            case 6:
                // The dock port is bound (Dev lever) while it is still a lone, isolated container.
                Step("dockBefore", DockBefore);
                Step("forcedDock", () => ForcedBind("forcedBindDock", Foundry, dockKey));
                Next(7);
                break;
            case 7:
                Step("dockBound", () => DockCheck("dockBound", DockGrid, DockConnector, ShipGrid, ShipConnector, DockPort, dockKey, Foundry));
                Step("attachConnector", AttachDockConnector);
                Next(8);
                break;
            case 8:
                Step("ship", () => SpawnShip("ship", DockGrid, DockConnector, ShipGrid, ShipConnector, ShipCargo, BodyArgs.Motion.Static, connectNow: false));
                Next(9);
                break;
            case 9:
                if (connectTries == 0) Step("seedShip", SeedShip);
                Step("connect", () => ConnectShip("connect", DockGrid, DockConnector, ShipGrid, ShipConnector));
                if (Part<MechanicalBlockComponent>(FindBlock(DockGrid, DockConnector))?.IsConnected == true || ++connectTries >= ConnectTries) Next(10);
                break;
            case 10:
                // Docked: the bound port must read Shared or Unknown, and a sell there must refuse with nothing moved.
                Step("docked", () => DockCheck("docked", DockGrid, DockConnector, ShipGrid, ShipConnector, DockPort, dockKey, Foundry));
                Step("sellDock", () => Trade("sellDock", Foundry, TradeSide.Sell, 1, knownUnits: SeedOre));
                Next(11);
                break;
            case 11:
                Step("ship2", () => SpawnShip("ship2", Dock2Grid, Dock2Connector, Ship2Grid, Ship2Connector, Ship2Cargo, BodyArgs.Motion.Dynamic, connectNow: true));
                Next(12);
                break;
            case 12:
                // A second docked port, never bound: a rebind of the foundry to it refuses on the 2 km rule.
                Step("docked2", () => DockCheck("docked2", Dock2Grid, Dock2Connector, Ship2Grid, Ship2Connector, Dock2Port, null, null));
                dock2Key = FindPort(Dock2Port)?.Key;
                Step("rebindDock2", () => Bind("rebindDock2", Foundry, dock2Key, replaces: Exchange?.Ports.FirstOrDefault(p => p.StationId == Foundry)?.PortKey));
                Next(13);
                break;
            case 13:
                Step("buy", () => buyConfirmation = Trade("buy", Quarry, TradeSide.Buy, BuyUnits));
                Next(14);
                break;
            case 14:
                if (buyConfirmation is { } retry) Step("replay", () => SubmitTrade("buyRetry", retry, "retry", host!));
                Next(15);
                break;
            case 15:
                Step("readCost", () => TimeReads("fixtures"));
                Step("surveyCost", () => TimeSurvey("fixtures"));
                if (InStage >= ReadTicks) { SummarizeReads("fixtures"); Next(16); }
                break;
            case 16:
                Step("lattice", SpawnLoad);
                if (latticeDone || InStage >= LatticeTarget / LatticePerTick + 2) Next(17);
                break;
            case 17:
                Step("base", SpawnBase);
                Next(18);
                break;
            case 18:
                load = new Dictionary<string, object?>(BaseFacts()) { ["world"] = CountWorld().Grids };
                cfg.WriteEvent("w3Load", null, load);
                Step("forcedBase", () => ForcedBind("forcedBindBase", Foundry, baseKey));
                Next(19);
                break;
            case 19:
                Step("readCost", () => TimeReads("largeWorld"));
                Step("surveyCost", () => TimeSurvey("largeWorld"));
                if (InStage >= ReadTicks) { SummarizeReads("largeWorld"); Next(20); }
                break;
            case 20:
                Step("presence", () => Presence("beforeDeath"));
                Step("death", Die);
                Next(21);
                break;
            case 21:
                Step("presence", () => Presence("dead" + InStage));
                // One buy while dead: as soon as a dead owned character is seen (or after 3 ticks, whatever the state).
                if (!results.ContainsKey("buyWhileDead") && (Characters().Dead > 0 || InStage >= 3))
                {
                    Step("buyWhileDead", () => Trade("buyWhileDead", Quarry, TradeSide.Buy, 1));
                    break;
                }
                if (InStage < 4) break;
                Step("respawn", Respawn);
                Next(22);
                break;
            case 22:
            {
                var facts = Characters();
                Step("presence", () => Presence("respawning" + InStage));
                var respawned = facts.FirstAlive is { } alive && !ReferenceEquals(alive, deadCharacter);
                if (!respawned && InStage < RespawnWaitTicks) break;
                if (!respawned) cfg.WriteEvent("w3Timeline", "NoRespawn", new Dictionary<string, object?> { ["report"] = respawnReport });
                Next(23);
                break;
            }
            case 23:
                Step("teleport", TeleportNearIso);
                Next(24);
                break;
            case 24:
                Step("presence", () => Presence("afterRespawn"));
                Step("buyAfterRespawn", () => Trade("buyAfterRespawn", Quarry, TradeSide.Buy, 1));
                Next(25);
                break;
            case 25:
                Step("presence", () => Presence("final"));
                Step("atSave", () => AtSave("survey"));
                Complete();
                break;
        }
    }

    /// <summary>The W3 fixtures, each on its own static grid at its surface hit.</summary>
    private void Spawn()
    {
        if (!Survey) return;
        var detail = new Dictionary<string, object?>();
        try
        {
            var prefabs = server.TryGet<IGridPrefabProvider>();
            var (cargo, sorter, connector) = (Prefab(Cargo150ServerPrefab), Prefab(Sorter150ServerPrefab), Prefab(Connector150ServerPrefab));
            detail["cargoPrefabFound"] = cargo is not null;
            detail["sorterPrefabFound"] = sorter is not null;
            detail["connectorPrefabFound"] = connector is not null;
            detail["rayState"] = Volatile.Read(ref rayState);
            if (Volatile.Read(ref rayState) != 2 || prefabs?.GridPrefab is null || cargo is null || sorter is null || connector is null || chosenFrame < 0)
            {
                detail["prerequisite"] = false;
                return;
            }
            detail["rayError"] = rayError;
            detail["rays"] = rayRows;
            detail["chosenFrame"] = chosenFrame;
            detail["surfaces"] = surfaces.Keys.Order(StringComparer.Ordinal).ToArray();
            var forward = frameForwards[chosenFrame];
            var spawned = new List<string>();
            foreach (var fixture in Fixtures)
            {
                if (!surfaces.TryGetValue(fixture.Name, out var surface)) continue;
                var blocks = BlocksFor(fixture.Name, cargo, sorter, connector);
                if (blocks is null) continue;
                var grid = LedgerSpikeNative.SpawnBlocks(server, prefabs.GridPrefab, Nudge(surface), F(forward), F(frameUp), fixture.Name,
                    BodyArgs.Motion.Static, blocks);
                spawned.Add(fixture.Name + (server.IsEntityInScene(grid) ? "" : "(notInScene)"));
            }
            detail["spawned"] = spawned;
        }
        finally { cfg.WriteEvent("w3Spawn", null, detail); }
    }

    /// <summary>The blocks of one fixture grid (cells in 0.25 m units), each port at cell 0. The sorter link lies along grid
    /// Z (both blocks' conveyor ports); the dock connectors sit at z = ConnectorZ, facing -Z, their back port on the cargo.</summary>
    private IReadOnlyList<LedgerSpikeNative.SpawnBlock>? BlocksFor(string grid, PrefabDefinition cargo, PrefabDefinition sorter, PrefabDefinition connector)
    {
        if (!Survey) return null;
        return grid switch
        {
            IsoGrid => [new(Vector3I.Zero, cargo, IsoPort)],
            OffGrid => [new(Vector3I.Zero, cargo, OffPort), new(new Vector3I(0, 0, Spacing), sorter, OffSorter), new(new Vector3I(0, 0, 2 * Spacing), cargo, Prefix + "OffB")],
            DockGrid => [new(Vector3I.Zero, cargo, DockPort)],
            Dock2Grid => [new(Vector3I.Zero, cargo, Dock2Port), new(new Vector3I(0, 0, ConnectorZ), connector, Dock2Connector)],
            ShipGrid => [new(Vector3I.Zero, cargo, ShipCargo), new(new Vector3I(0, 0, ConnectorZ), connector, ShipConnector)],
            Ship2Grid => [new(Vector3I.Zero, cargo, Ship2Cargo), new(new Vector3I(0, 0, ConnectorZ), connector, Ship2Connector)],
            _ => null
        };
    }

    /// <summary>One tick after the spawn: the dock port gets SeedOre, so a sell there is a valid order the host must refuse.</summary>
    private void Seed()
    {
        if (!Survey) return;
        var ore = Item(IronOre);
        var ports = Ports();
        var detail = new Dictionary<string, object?>
        {
            ["seed:" + DockPort] = ore is not null && ports.TryGetValue(DockPort, out var hit) ? LedgerSpikeNative.Deposit(hit.Inventory, ore, SeedOre) : "missing",
            ["ports"] = ports.Keys.Order(StringComparer.Ordinal).ToArray()
        };
        cfg.WriteEvent("w3Seed", null, detail);
    }

    /// <summary>The ship's cargo gets SeedOre, so a move into or out of it would show.</summary>
    private void SeedShip()
    {
        if (!Survey) return;
        var ore = Item(IronOre);
        var ports = Ports();
        cfg.WriteEvent("w3Seed", null, new Dictionary<string, object?>
        {
            ["seed:" + ShipCargo] = ore is not null && ports.TryGetValue(ShipCargo, out var hit) ? LedgerSpikeNative.Deposit(hit.Inventory, ore, SeedOre) : "missing"
        });
    }

    /// <summary>Switches the Off fixture's sorter off (Enabled = false) and records the read-back.</summary>
    private void SwitchOff()
    {
        if (!Survey) return;
        var sorter = Part<PowerableBlockComponent>(FindBlock(OffGrid, OffSorter));
        if (sorter is not null) LedgerSpikeNative.SetEnabled(sorter, false);
        cfg.WriteEvent("w3SwitchOff", sorter is null ? "SorterMissing" : null, new Dictionary<string, object?> { ["found"] = sorter is not null, ["enabled"] = sorter?.Enabled });
    }

    /// <summary>Attaches a connector to the (already bound) dock grid, its back port on the dock port's front face.</summary>
    private void AttachDockConnector()
    {
        if (!Survey) return;
        var grid = FindGrid(DockGrid);
        var connector = Prefab(Connector150ServerPrefab);
        if (grid is not null && connector is not null) LedgerSpikeNative.AttachPort(grid, new Vector3I(0, 0, ConnectorZ), connector, DockConnector);
        cfg.WriteEvent("w3Attach", grid is null || connector is null ? "Prerequisite" : null, new Dictionary<string, object?> { ["grid"] = grid is not null });
    }

    /// <summary>
    /// A ship grid with the dock grid's layout (cargo at 0, connector at ConnectorZ), turned 180 degrees about the dock's up
    /// axis and placed so its connector pivot meets the dock connector's (the same grid-space pivot on both grids). A dynamic
    /// ship is locked in the same continuation, before it can fall.
    /// </summary>
    private void SpawnShip(string label, string dockGrid, string dockConnector, string shipGrid, string shipConnector, string shipCargo,
        BodyArgs.Motion motion, bool connectNow)
    {
        if (!Survey) return;
        var detail = new Dictionary<string, object?> { ["label"] = label, ["motion"] = motion.ToString() };
        try
        {
            var prefabs = server.TryGet<IGridPrefabProvider>();
            var (cargo, sorter, connector) = (Prefab(Cargo150ServerPrefab), Prefab(Sorter150ServerPrefab), Prefab(Connector150ServerPrefab));
            var dock = FindGrid(dockGrid);
            var dockSide = Part<MechanicalBlockComponent>(FindBlock(dockGrid, dockConnector));
            if (prefabs?.GridPrefab is null || cargo is null || sorter is null || connector is null || Transform(dock) is not { } dockPose || dockSide is null)
            {
                detail["prerequisite"] = false;
                return;
            }
            var dockForward = dockPose.Orientation.GetForward();
            var dockUp = dockPose.Orientation.GetUp();
            var shipForward = new Vector3(-dockForward.X, -dockForward.Y, -dockForward.Z);
            var pivot = dockSide.WorldSpacePivotTransform.Position;
            var local = dockSide.GridSpacePivot.Translation;
            var turned = Quaternion.CreateFromForwardUp(shipForward, dockUp) * local;
            var position = new Vector3D(pivot.X - turned.X, pivot.Y - turned.Y, pivot.Z - turned.Z);
            detail["localPivot"] = new[] { Math.Round(local.X, 4), Math.Round(local.Y, 4), Math.Round(local.Z, 4) };
            var blocks = BlocksFor(shipGrid, cargo, sorter, connector)!;
            var grid = LedgerSpikeNative.SpawnBlocks(server, prefabs.GridPrefab, position, shipForward, dockUp, shipGrid, motion, blocks);
            detail["inScene"] = server.IsEntityInScene(grid);
            if (connectNow)
            {
                MechanicalBlockComponent? shipSide = null;
                grid.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<CubeBlockComponent>(b =>
                {
                    if (shipSide is null && string.Equals(b.Entity.DebugName, shipConnector, StringComparison.Ordinal)) shipSide = Part<MechanicalBlockComponent>(b);
                }, includeSubgrids: false);
                detail["shipConnectorFoundSameTick"] = shipSide is not null;
                detail["pivot"] = PivotGap(dockSide, shipSide);
                detail["connected"] = shipSide is not null && LedgerSpikeNative.Connect(dockSide, shipSide);
            }
        }
        finally { cfg.WriteEvent("w3Ship", null, detail); }
    }

    /// <summary>Locks a dock connector to its ship's connector (retried by the timeline while the engine says not yet).</summary>
    private void ConnectShip(string label, string dockGrid, string dockConnector, string shipGrid, string shipConnector)
    {
        if (!Survey) return;
        var dockSide = Part<MechanicalBlockComponent>(FindBlock(dockGrid, dockConnector));
        var shipSide = Part<MechanicalBlockComponent>(FindBlock(shipGrid, shipConnector));
        var detail = new Dictionary<string, object?> { ["label"] = label, ["try"] = connectTries + 1, ["pivot"] = PivotGap(dockSide, shipSide) };
        if (dockSide is not null && shipSide is not null && !dockSide.IsConnected) detail["accepted"] = LedgerSpikeNative.Connect(dockSide, shipSide);
        detail["connected"] = dockSide?.IsConnected;
        cfg.WriteEvent("w3Connect", null, detail);
    }

    /// <summary>The load fixtures, part one: LatticePerTick one-block static grids a tick, up to LatticeTarget, never past
    /// GridBudget grids in the world.</summary>
    private void SpawnLoad()
    {
        if (!Survey) return;
        var prefabs = server.TryGet<IGridPrefabProvider>();
        var cargo = Prefab(Cargo150ServerPrefab);
        var world = CountWorld();
        var spawnedBefore = latticeSpawned;
        var count = Math.Min(LatticePerTick, Math.Min(LatticeTarget - spawnedBefore, GridBudget - world.Grids - 1));
        if (prefabs?.GridPrefab is null || cargo is null || chosenFrame < 0 || !surfaces.TryGetValue(IsoGrid, out var iso) || count <= 0)
        {
            latticeDone = true;
            cfg.WriteEvent("w3Lattice", count <= 0 ? null : "Prerequisite", new Dictionary<string, object?> { ["worldGrids"] = world.Grids, ["count"] = count, ["through"] = spawnedBefore });
            return;
        }
        var forward = frameForwards[chosenFrame];
        var x = GridAxis(forward, frameUp, new Vector3(1, 0, 0));
        var z = GridAxis(forward, frameUp, new Vector3(0, 0, 1));
        for (var i = 0; i < count; i++)
        {
            var n = spawnedBefore + i;
            var (ix, iy, iz) = (n % 10, n / 100, n / 10 % 10);
            var position = Offset(Offset(iso, x, (ix - 4.5) * LatticeSpacing, frameUp, LatticeUp + iy * LatticeSpacing), z, (iz - 4.5) * LatticeSpacing, frameUp, 0);
            LedgerSpikeNative.SpawnOrientedPort(server, prefabs.GridPrefab, cargo, position, F(forward), F(frameUp), LoadPrefix + n);
        }
        latticeSpawned += count;
        latticeDone = latticeSpawned >= LatticeTarget;
        cfg.WriteEvent("w3Lattice", null, new Dictionary<string, object?> { ["worldGridsBefore"] = world.Grids, ["spawned"] = count, ["through"] = latticeSpawned });
    }

    /// <summary>The load fixtures, part two: one static base of BaseX x BaseY x BaseZ face-to-face Cargo150 blocks, 20 m from
    /// the isolated port and 15 m up, its port block (named BasePort) at cell 0.</summary>
    private void SpawnBase()
    {
        if (!Survey) return;
        var prefabs = server.TryGet<IGridPrefabProvider>();
        var cargo = Prefab(Cargo150ServerPrefab);
        if (prefabs?.GridPrefab is null || cargo is null || chosenFrame < 0 || !surfaces.TryGetValue(IsoGrid, out var iso))
        {
            cfg.WriteEvent("w3Base", "Prerequisite", null);
            return;
        }
        var forward = frameForwards[chosenFrame];
        var x = GridAxis(forward, frameUp, new Vector3(1, 0, 0));
        var blocks = new List<LedgerSpikeNative.SpawnBlock>(BaseX * BaseY * BaseZ);
        for (var i = 0; i < BaseX; i++)
            for (var j = 0; j < BaseY; j++)
                for (var k = 0; k < BaseZ; k++)
                    blocks.Add(new(new Vector3I(-i * Spacing, j * Spacing, k * Spacing), cargo, i == 0 && j == 0 && k == 0 ? BasePort : "IF-W3B-K"));
        var clock = Stopwatch.StartNew();
        var grid = LedgerSpikeNative.SpawnBlocks(server, prefabs.GridPrefab, Nudge(Offset(iso, x, -20, frameUp, 15)), F(forward), F(frameUp), BaseGrid,
            BodyArgs.Motion.Static, blocks);
        cfg.WriteEvent("w3Base", null, new Dictionary<string, object?>
        {
            ["blocks"] = blocks.Count,
            ["spawnMs"] = Math.Round(clock.Elapsed.TotalMilliseconds, 1),
            ["inScene"] = server.IsEntityInScene(grid)
        });
    }

    /// <summary>Moves the local (live) character TeleportBeyondIso metres past the isolated port.</summary>
    private void TeleportNearIso()
    {
        if (!Survey) return;
        var character = Characters().FirstAlive;
        if (character is null || Transform(character) is not { } before || !surfaces.TryGetValue(IsoGrid, out var iso) || chosenFrame < 0)
        {
            cfg.WriteEvent("w3Teleport", "Prerequisite", null);
            return;
        }
        var x = GridAxis(frameForwards[chosenFrame], frameUp, new Vector3(1, 0, 0));
        var target = Offset(iso, x, -TeleportBeyondIso, frameUp, TeleportUp);
        var from = Math.Round(Distance(before.Position, iso), 2);
        DevCharacterPlacement.Teleport(character, target, before.Orientation);
        var after = Position(character);
        cfg.WriteEvent("w3Teleport", null, new Dictionary<string, object?>
        {
            ["fromIsoMeters"] = from,
            ["afterFromTargetMeters"] = after is { } a ? Math.Round(Distance(a, target), 3) : null,
            ["afterToIsoMeters"] = after is { } b ? Math.Round(Distance(b, iso), 3) : null
        });
    }

    /// <summary>Asks the local character to die (the game's own death request).</summary>
    private void Die()
    {
        if (!Survey) return;
        var character = Characters().FirstAlive;
        deadCharacter = character;
        deathTick = ticks;
        var requested = character is not null && DevCharacterPlacement.RequestDeath(character);
        cfg.WriteEvent("w3Death", requested ? null : "NotRequested", new Dictionary<string, object?> { ["found"] = character is not null });
    }

    /// <summary>Asks the client to respawn the local player (the respawn screen's own request).</summary>
    private void Respawn()
    {
        if (!Survey) return;
        respawnTick = ticks;
        DevCharacterPlacement.RequestRespawn(report =>
        {
            Volatile.Write(ref respawnReport, report);
            cfg.WriteEvent("w3Respawn", report == "Requested" ? null : report, new Dictionary<string, object?> { ["report"] = report });
        });
    }

    // ==== END SURVEY WRITES ==========================================================================================

    // ---- completion -------------------------------------------------------------------------------------------------
    private void Complete()
    {
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        timer?.Dispose();
        RestoreTrading();
        try { Summary(); }
        catch (Exception ex) { cfg.WriteEvent("spikeStepError", ex.GetType().Name, new Dictionary<string, object?> { ["spike"] = "W3-summary", ["message"] = Trim(ex.Message) }); }
        cfg.WriteEvent("spikeDone", null, new Dictionary<string, object?> { ["mode"] = cfg.Spike, ["ticks"] = ticks, ["stage"] = stage });
        done();
    }

    private Dictionary<string, object?>? Result(string label) => results.TryGetValue(label, out var r) ? r : null;

    private Dictionary<string, object?>? CheckOf(string name) => checks.TryGetValue(name, out var c) ? c : null;

    private static object? Field(Dictionary<string, object?>? row, string key) => row is not null && row.TryGetValue(key, out var v) ? v : null;

    private static object? Sub(Dictionary<string, object?>? row, string key, string inner) => Field(row, key) is Dictionary<string, object?> d ? Field(d, inner) : null;

    private static object? Stat(Dictionary<string, object?>? summary, string name, string stat) =>
        Field(summary, name) is Dictionary<string, object?> d ? Field(d, stat) : null;

    private void Summary()
    {
        var ledger = state.Capture().Ledger;
        var summary = new Dictionary<string, object?>
        {
            ["mode"] = cfg.Spike,
            ["stage"] = stage,
            ["tradingOptIn"] = PlayerDiagnostics.Settings.IFExchangeTrading,
            ["commandsPaused"] = LedgerRuntime.CommandsPaused,
            ["hostBuilt"] = host is not null,
            ["captureCalls"] = Volatile.Read(ref captureCalls),
            ["nonEmptyCaptures"] = Volatile.Read(ref nonEmptyCaptures),
            ["hostReports"] = hostReports.Count,
            ["isoIsolatedAfterSeconds"] = isoIsolatedTick < 0 || providerFirstTick < 0 ? null : (isoIsolatedTick - providerFirstTick) * TickSeconds,
            ["isoKey"] = isoKey,
            ["ledgerMode"] = state.Mode.ToString(),
            ["revision"] = state.Capture().Revision,
            ["receipts"] = ledger?.Exchange?.Receipts?.Length,
            ["credits"] = ledger?.State.Credits,
            ["bindings"] = ledger?.Exchange?.Ports.Select(p => p.StationId + "=" + p.PortKey).ToArray(),
            ["results"] = results.Values.ToArray(),
            ["checks"] = checks.Values.ToArray(),
            ["presence"] = presenceSamples,
            ["readCost"] = readCost.Where(r => r.Key.StartsWith("summary:", StringComparison.Ordinal)).Select(r => r.Value).ToArray(),
            ["surveyTimes"] = surveyTimes,
            ["perfWindows"] = perfWindows,
            ["firstReadDetail"] = firstRead,
            ["atEndDetail"] = atSave,
            ["load"] = load,
            ["completedOffScene"] = completedOffScene.ToArray()
        };
        // Short verdict fields the runner records and checks (Get-SE2W3OutcomeFailures); the doc entry reads the detail above.
        foreach (var label in new[] { "setUp", "bind", "bindOff", "forcedBindDock", "sellDock", "rebindDock2", "buy", "buyRetry", "forcedBindBase",
                     "buyWhileDead", "buyAfterRespawn", "killBuy", "reloadBuy", "reloadBuyRetry", "limitTrip", "uncertainTrade",
                     "buyWhileQuarantined", "uncertainReplay", "acknowledge", "buyAfterAcknowledge" })
        {
            if (Result(label) is not { } r) continue;
            foreach (var field in new[] { "outcome", "refusal", "bindRefusal", "portRefusal", "nativeInvoked", "replayed", "oreDelta", "oreBefore",
                         "oreAfter", "shipOreBefore", "shipOreAfter", "orderId", "resumed", "modeAfter", "source" })
                if (r.TryGetValue(field, out var value) && (value is null or string or ValueType)) summary[label + "_" + field] = value;
        }
        // The panel-layer refusal of an order the probe then built itself (the host decided after it).
        foreach (var (label, refusal) in previewRefusals) summary[label + "_previewRefusal"] = refusal;
        summary["offSorterEnabled"] = Field(CheckOf("off"), "sorterEnabled");
        summary["offWriters"] = Field(CheckOf("off"), "writers");
        summary["offReach"] = Sub(CheckOf("off"), "links", "reach");
        summary["offLinked"] = Sub(CheckOf("off"), "links", "linked");
        summary["offSurveyConveyor"] = Field(CheckOf("off"), "surveyConveyor");
        summary["dockBeforeWriters"] = Field(CheckOf("dockBefore"), "writers");
        summary["dockBoundCapturedWriters"] = Field(CheckOf("dockBound"), "capturedWriters");
        summary["dockConnected"] = Field(CheckOf("docked"), "connected");
        summary["dockWriters"] = Field(CheckOf("docked"), "writers");
        summary["dockReach"] = Sub(CheckOf("docked"), "links", "reach");
        summary["dockKeyEqualsBound"] = Field(CheckOf("docked"), "keyEqualsBound");
        summary["dock2Connected"] = Field(CheckOf("docked2"), "connected");
        summary["dock2Writers"] = Field(CheckOf("docked2"), "writers");
        summary["dock2Reach"] = Sub(CheckOf("docked2"), "links", "reach");
        var whileDead = presenceSamples.Where(p => Field(p, "when") is string w && w.StartsWith("dead", StringComparison.Ordinal)).ToArray();
        // Dead = no live owned character at all (the game may respawn on its own within one tick of the death; a sample
        // with a live character is that new character, and presence must then measure it, never the corpse).
        var dead = whileDead.Where(p => Field(p, "dead") is > 0 && Field(p, "alive") is 0).ToArray();
        summary["presenceNotLiveCharacter"] = presenceSamples.Count(p => Field(p, "measuredMeters") is { } m &&
            !(Field(p, "aliveToBlockMeters") is { } a && Math.Abs(Convert.ToDouble(m) - Convert.ToDouble(a)) < 0.01));
        summary["deadWindowSamples"] = whileDead.Length;
        summary["deadWindowPresenceReadings"] = whileDead.Count(p => Field(p, "measuredMeters") is not null);
        summary["deadSamples"] = dead.Length;
        summary["deadPresenceReadings"] = dead.Count(p => Field(p, "measuredMeters") is not null);
        summary["deadAliveCharacters"] = dead.Select(p => Field(p, "alive")).OfType<int>().DefaultIfEmpty(-1).Max();
        var after = presenceSamples.LastOrDefault(p => Field(p, "when") is "afterRespawn");
        summary["respawnReport"] = respawnReport;
        summary["respawned"] = after is not null && Field(after, "alive") is > 0 && Field(after, "measuredMeters") is not null
            || presenceSamples.Any(p => Field(p, "when") is string w && w.StartsWith("respawning", StringComparison.Ordinal) && Field(p, "alive") is > 0);
        summary["afterRespawnOwned"] = Field(after, "owned");
        summary["afterRespawnAlive"] = Field(after, "alive");
        summary["afterRespawnDead"] = Field(after, "dead");
        summary["afterRespawnPresence"] = Field(after, "measuredMeters");
        summary["afterRespawnAliveToBlock"] = Field(after, "aliveToBlockMeters");
        foreach (var where in new[] { "fixtures", "largeWorld", "perf" })
        {
            if (!readCost.TryGetValue("summary:" + where, out var cost)) continue;
            summary[where + "_grids"] = Field(cost, "grids");
            summary[where + "_blocks"] = Field(cost, "blocks");
            summary[where + "_perRefreshMs"] = Field(cost, "medianPerRefreshAllBindingsMs");
            if (Field(cost, "facts") is Dictionary<string, object?>[] facts)
                foreach (var fact in facts)
                    if (Field(fact, "station") is string station)
                    {
                        summary[where + "_" + station + "_resolved"] = Field(fact, "resolved");
                        summary[where + "_" + station + "_writers"] = Field(fact, "writers");
                    }
            foreach (var station in new[] { Quarry, Foundry })
                foreach (var call in new[] { "portFor", "observe", "presence", "refresh" })
                    if (Stat(cost, station + ":" + call, "median") is { } median)
                    {
                        summary[where + "_" + station + "_" + call + "_median"] = median;
                        summary[where + "_" + station + "_" + call + "_p95"] = Stat(cost, station + ":" + call, "p95");
                        summary[where + "_" + station + "_" + call + "_count"] = Stat(cost, station + ":" + call, "count");
                    }
        }
        summary["perfWindows"] = perfWindows.Count;
        summary["baseBlocks"] = Field(load, "blocks");
        summary["baseKeyFound"] = Field(load, "key") is not null;
        foreach (var (name, row) in new[] { ("first", firstRead), ("end", atSave) })
            if (row is not null)
                foreach (var field in new[] { "mode", "revision", "bindings", "receipts", "credits", "isoOre", "isoKeyMatches" })
                    if (row.TryGetValue(field, out var value)) summary[name + "_" + field] = value;
        summary["fixtureScanTruncated"] = fixtureScanTruncated;
        cfg.WriteEvent("w3Summary", null, summary);
    }

    private void Fail(Exception error, string where)
    {
        if (Volatile.Read(ref finished) != 0) return;
        cfg.WriteEvent("spikeError", error.GetType().Name, new Dictionary<string, object?> { ["where"] = where, ["message"] = Trim(error.Message) });
        Finish("spikeFailed", error.GetType().Name);
    }

    private void Finish(string phase, string? error)
    {
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        timer?.Dispose();
        RestoreTrading();
        cfg.WriteEvent(phase, error, new Dictionary<string, object?> { ["ticks"] = ticks, ["stage"] = stage });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        timer?.Dispose();
        lock (gate) RestoreTrading();
    }

    // ---- the quarantine wrapper (W3Reload) --------------------------------------------------------------------------
    /// <summary>
    /// The Dev provider, unchanged, except that a port's read AFTER its Apply reports one phantom extra unit. The host's one
    /// Apply is passed through unchanged (the real move happens once); only the verification read lies, so the ledger must
    /// record the trade Uncertain and quarantine.
    /// </summary>
    private sealed class VerificationLiar(IExchangePortProvider inner) : IExchangePortProvider
    {
        public bool IsAvailable => inner.IsAvailable;

        public string? CommodityDefinitionId(Session server) => inner.CommodityDefinitionId(server);

        public IPortInventory? PortFor(Session server, string portKey) => inner.PortFor(server, portKey) is { } port ? new LyingPort(port) : null;

        public StationPresence? MeasurePresence(Session server, string portKey) => inner.MeasurePresence(server, portKey);

        public PortBindSurvey? SurveyBindCandidates(Session server, WorldExchange exchange) => inner.SurveyBindCandidates(server, exchange);

        private sealed class LyingPort(IPortInventory port) : IPortInventory
        {
            private bool applied;

            public PortRead Observe(string portKey, string itemDefinitionId)
            {
                var read = port.Observe(portKey, itemDefinitionId);
                return applied && read.Observation is { } observation
                    ? read with { Observation = observation with { Stacks = [.. observation.Stacks, new PortStack(itemDefinitionId, 1, false)] } }
                    : read;
            }

            public decimal Apply(PortMove move)
            {
                var moved = port.Apply(move);
                applied = true;
                return moved;
            }
        }
    }

    // ---- frame windows (W3Perf) -------------------------------------------------------------------------------------
    /// <summary>PERF-001's native recorders: the update interval (IVRageStatsRecorder) and the render frame's present and
    /// render-thread work (IVRageRenderStatsRecorder), sampled only between Begin and End.</summary>
    private sealed class FrameRecorder : IVRageStatsRecorder, IVRageRenderStatsRecorder
    {
        private readonly object samplesGate = new();
        private readonly List<double> updates = [];
        private readonly List<double> presents = [];
        private readonly List<double> renderWork = [];
        private StatsRecorderEngineComponent? recorder;
        private bool sampling;
        private long lastStamp;
        private ulong firstFrame;

        public bool IsRecording { get { lock (samplesGate) return sampling; } }

        public bool Register()
        {
            recorder = EngineComponent.TryGet<StatsRecorderEngineComponent>();
            if (recorder is null) return false;
            recorder.RegisterStatsRecorder(this);
            recorder.RegisterRenderStatsRecorder(this);
            return true;
        }

        public void Unregister()
        {
            lock (samplesGate) sampling = false;
            if (recorder is null) return;
            recorder.UnregisterRenderStatsRecorder(this);
            recorder.UnregisterStatsRecorder(this);
            recorder = null;
        }

        public void Begin()
        {
            lock (samplesGate)
            {
                updates.Clear();
                presents.Clear();
                renderWork.Clear();
                lastStamp = 0;
                firstFrame = Singleton<VRageCore>.Instance.FrameCounter;
                sampling = true;
            }
        }

        public void Record()
        {
            var now = Stopwatch.GetTimestamp();
            lock (samplesGate)
            {
                if (!sampling) return;
                if (lastStamp != 0 && updates.Count < 20_000) updates.Add(Stopwatch.GetElapsedTime(lastStamp, now).TotalMilliseconds);
                lastStamp = now;
            }
        }

        public void RecordRenderFrame(in RenderFrameStatistics.FrameStatistics frame)
        {
            lock (samplesGate)
            {
                if (!sampling || presents.Count >= 20_000) return;
                presents.Add(frame.PresentTimeDelta.TotalMilliseconds);
                renderWork.Add(frame.RenderThreadWorkDelta.TotalMilliseconds);
            }
        }

        public Dictionary<string, object?> End(int index, bool trading, double seconds)
        {
            lock (samplesGate)
            {
                sampling = false;
                var frames = Singleton<VRageCore>.Instance.FrameCounter - firstFrame;
                return new Dictionary<string, object?>
                {
                    ["index"] = index,
                    ["trading"] = trading,
                    ["tradingSetting"] = PlayerDiagnostics.Settings.IFExchangeTrading,
                    ["seconds"] = Math.Round(seconds, 3),
                    ["updateFrameDelta"] = frames,
                    ["updateFramesPerSecond"] = Math.Round(frames / seconds, 2),
                    ["updateMs"] = Stats(updates),
                    ["presentMs"] = Stats(presents),
                    ["renderWorkMs"] = Stats(renderWork)
                };
            }
        }

        private static Dictionary<string, object?> Stats(List<double> values)
        {
            var sorted = values.Where(v => v > 0 && double.IsFinite(v)).Order().ToArray();
            var ok = sorted.Length >= 10;
            return new()
            {
                ["count"] = sorted.Length,
                ["p50"] = ok ? Math.Round(sorted[(int)Math.Ceiling(sorted.Length * 0.50) - 1], 3) : null,
                ["p95"] = ok ? Math.Round(sorted[(int)Math.Ceiling(sorted.Length * 0.95) - 1], 3) : null,
                ["p99"] = ok ? Math.Round(sorted[(int)Math.Ceiling(sorted.Length * 0.99) - 1], 3) : null,
                ["max"] = ok ? Math.Round(sorted[^1], 3) : null,
                ["over20ms"] = sorted.Count(v => v > 20)
            };
        }
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------
    private static PrefabDefinition? Prefab(Guid id)
    {
        var definitions = Singleton<DefinitionManager>.Instance;
        return definitions is not null && definitions.TryGetDefinition<PrefabDefinition>(id, out var prefab) ? prefab : null;
    }

    /// <summary>No grid coordinate within 0.05 m of a half metre (PortKey refuses those): nudge along up by at most 0.3 m.</summary>
    private Vector3D Nudge(Vector3D position)
    {
        foreach (var nudge in new[] { 0.0, 0.1, -0.1, 0.2, -0.2, 0.3, -0.3 })
        {
            var candidate = Offset(position, frameUp, nudge, frameUp, 0);
            if (FarFromHalf(candidate.X) && FarFromHalf(candidate.Y) && FarFromHalf(candidate.Z)) return candidate;
        }
        return position;
    }

    private static bool FarFromHalf(double value)
    {
        var frac = value - Math.Floor(value);
        return Math.Abs(frac - 0.5) > 0.05;
    }

    private static ItemDefinition? Item(Guid id)
    {
        var definitions = Singleton<DefinitionManager>.Instance;
        return definitions is not null && definitions.TryGetDefinition<ItemDefinition>(id, out var item) ? item : null;
    }

    private static WorldTransform? Transform(Entity? entity)
    {
        if (entity is null) return null;
        foreach (var component in entity.Components)
            if (component is WorldTransformComponent transform) return transform.WorldTransform;
        return null;
    }

    private static Vector3D? Position(Entity? entity) => Transform(entity)?.Position;

    private static (double X, double Y, double Z) Unit(Vector3 v) => Unit((v.X, v.Y, v.Z));

    private static (double X, double Y, double Z) Unit((double X, double Y, double Z) v)
    {
        var length = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
        return length < 1e-9 ? (0, 1, 0) : (v.X / length, v.Y / length, v.Z / length);
    }

    private static (double X, double Y, double Z) Reject(Vector3 v, (double X, double Y, double Z) unit)
    {
        var dot = v.X * unit.X + v.Y * unit.Y + v.Z * unit.Z;
        return (v.X - dot * unit.X, v.Y - dot * unit.Y, v.Z - dot * unit.Z);
    }

    private static Vector3D Offset(Vector3D origin, (double X, double Y, double Z) a, double am, (double X, double Y, double Z) b, double bm) =>
        new(origin.X + a.X * am + b.X * bm, origin.Y + a.Y * am + b.Y * bm, origin.Z + a.Z * am + b.Z * bm);

    private static double Length((double X, double Y, double Z) v) => Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

    private static (double X, double Y, double Z) Cross((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
        (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    private static (double X, double Y, double Z) Neg((double X, double Y, double Z) v) => (-v.X, -v.Y, -v.Z);

    private static Vector3 F((double X, double Y, double Z) v) => new((float)v.X, (float)v.Y, (float)v.Z);

    private static double Distance(Vector3D a, Vector3D b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static string Trim(string? text) => text is null ? "" : text.Length <= 200 ? text : text[..200];
}
