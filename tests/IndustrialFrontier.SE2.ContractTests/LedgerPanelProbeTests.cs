using System.Reflection;
using System.Text.Json;
using IndustrialFrontier.SE2.LedgerDriver;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Client.Debugging;
using Keen.Game2.Game.RuntimeSystems.GameSessions;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.DebugMenu;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Services.GameSessions;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// EDGE-016 (h): the test-only panel probe drives the ACTUAL production LedgerDebugMenu/LedgerDebugEntry
/// through the registry and the entry's own button metadata, against original doubles. It proves the
/// probe's logic only; retail rendering, focus and mouse input are not represented here.
/// </summary>
[Collection("Isolated ledger runtime")]
public sealed class LedgerPanelProbeTests : IDisposable
{
    private sealed record Provider(ClientId LocalClientId) : IInProcessClientProvider;
    private readonly string report = Path.Combine(Path.GetTempPath(), "if-panel-" + Guid.NewGuid().ToString("N") + ".jsonl");
    private readonly Session server = new();
    private readonly Session client = new();
    private readonly VRageCore engine = new();
    private readonly DebugMenuManager registry = new();
    private readonly LedgerSessionComponent ledger;

    public LedgerPanelProbeTests()
    {
        GameFeatureConfig.MultiplayerEnabled = false;
        Singleton<VRageCore>.Instance = engine;
        Singleton<DebugMenuManager>.Instance = registry;
        VRageCore.HasValue = true;
        var identities = new IdentitiesSessionComponent { LocalIdentity = 71 };
        var local = new ClientId(44);
        identities.Clients.Add(identities.LocalIdentity, local);
        server.SetService<IInProcessClientProvider>(new Provider(local));
        server.SetService<IHostedGameSessionProvider>(new GameSessionHostComponent());
        client.SetService<IInProcessClientProvider>(new Provider(local));
        server.SetService(identities);
        ledger = new() { AssignedSession = server };
        server.SessionComponents.Components = [ledger];
        typeof(LedgerSessionComponent).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Single(m => m.GetCustomAttribute<InitAttribute>() is not null)
            .Invoke(ledger, [new IndustrialFrontierLedgerObjectBuilder()]);
        ledger.MarkReadyForSimulation();
        client.SessionComponents.Components = [new DebugMenuSessionComponent()];
        var scene = new GameCoreScene
        {
            GameServer = new Entity
            {
                Primary = new WorldSessionComponent { OwnedSession = server },
                // Retail tags: the host component is reachable only under its provider tags.
                Tagged = { [LedgerHostCommands.HostedProviderTag] = new GameSessionHostComponent() }
            },
            GameClient = new Entity { Primary = new WorldSessionComponent { OwnedSession = client } }
        };
        engine.Engine = new Entity { Scene = new Scene { UserObject = scene } };
        Assert.True(LedgerRuntime.TryEnable(null));
    }

    public void Dispose()
    {
        engine.UpdateQueue.Drain();
        LedgerRuntime.Disable();
        VRageCore.HasValue = false;
        GameFeatureConfig.MultiplayerEnabled = false;
        try { File.Delete(report); } catch (IOException) { }
    }

    private LedgerPanelProbe Probe(string panel) =>
        new(LedgerDriverConfig.ForContract(report, 0, initialize: false, panel: panel));

    private List<JsonElement> Events() => File.Exists(report)
        ? File.ReadAllLines(report).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList()
        : [];

    private static string Phase(JsonElement e) => e.GetProperty("phase").GetString()!;

    private Dictionary<string, string?> Values(string stage)
    {
        var e = Assert.Single(Events(), x => Phase(x) == "panelValues" && x.GetProperty("stage").GetString() == stage);
        return e.GetProperty("values").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString());
    }

    // One engine frame: probe step, production probe, then the engine and server-scene queues.
    private void Frame(LedgerPanelProbe probe, LifecyclePlugin? plugin)
    {
        probe.Tick();
        plugin?.QueueProbe();
        engine.UpdateQueue.Drain();
        server.Scene.Pump();
        engine.UpdateQueue.Drain();
    }

    [Fact]
    public void ExerciseClicksTheRegisteredEntrysOwnButtonsAndRecordsDisplayedValues()
    {
        var plugin = new LifecyclePlugin(_ => { }, startTimer: false, ledgerDebugEnabled: true);
        using var probe = Probe(LedgerDriverConfig.PanelExercise);
        for (var i = 0; i < 40 && !probe.Finished; i++) Frame(probe, plugin);
        Assert.True(probe.Finished, string.Join(Environment.NewLine, Events()));

        var initial = Values("initial");
        Assert.Equal("Uninitialized", initial["Mode"]);
        Assert.Equal("—", initial["Revision"]);
        Assert.Contains("Select Initialize", initial["World data"]);
        var buttons = Assert.Single(Events(), e => Phase(e) == "panelValues" && e.GetProperty("stage").GetString() == "initial")
            .GetProperty("buttons").EnumerateArray().Select(b => b.GetString()!).ToArray();
        Assert.Equal([LedgerPanelProbe.AdvanceButton, LedgerPanelProbe.InitializeButton], buttons);

        var refused = Values("advanceBeforeInitialize");
        Assert.Equal("Uninitialized", refused["Mode"]);
        Assert.StartsWith("Command refused.", refused["Last action"]);
        var initialized = Values("initialize");
        Assert.Equal("Active", initialized["Mode"]);
        Assert.Equal("0", initialized["Revision"]);
        Assert.Equal("World ledger initialized.", initialized["Last action"]);
        var advanced = Values("advance");
        Assert.Equal("1", advanced["Revision"]);
        Assert.Equal("Advanced one simulation tick.", advanced["Last action"]);
        Assert.Equal(1, ledger.ReadyState!.Capture().Revision);

        var done = Assert.Single(Events(), e => Phase(e) == "panelDone");
        Assert.Equal(0, done.GetProperty("registeredBeforeObserve").GetInt32());
        Assert.Equal(1, done.GetProperty("registrations").GetInt32());
        Assert.Equal(1, done.GetProperty("maxCount").GetInt32());
        Assert.Equal(3, Events().Count(e => Phase(e) == "panelInvoke"));

        plugin.Dispose();
        engine.UpdateQueue.Drain();
        var removed = Assert.Single(Events(), e => Phase(e) == "panelUnregistered");
        Assert.True(removed.GetProperty("sameInstance").GetBoolean());
        probe.Dispose();
        var disposed = Assert.Single(Events(), e => Phase(e) == "panelDisposed");
        Assert.Equal(0, disposed.GetProperty("countAtDispose").GetInt32());
        Assert.DoesNotContain(Events(), e => Phase(e) == "panelFailed");
    }

    [Fact]
    public void AbsentObservesNoEntryWithoutTheDebugFlag()
    {
        using var plugin = new LifecyclePlugin(_ => { }, startTimer: false);
        using var probe = Probe(LedgerDriverConfig.PanelAbsent);
        for (var i = 0; i < LedgerPanelProbe.AbsentTicks + 5 && !probe.Finished; i++) Frame(probe, plugin);
        var done = Assert.Single(Events(), e => Phase(e) == "panelDone");
        Assert.Equal(0, done.GetProperty("maxCount").GetInt32());
        Assert.Equal(0, done.GetProperty("registrations").GetInt32());
        Assert.DoesNotContain(Events(), e => Phase(e) is "panelInvoke" or "panelValues");
        Assert.Equal("Uninitialized", ledger.ReadyState!.Mode.ToString());
    }

    [Fact]
    public void ExerciseFailsVisiblyWhenNothingRegisters()
    {
        using var probe = Probe(LedgerDriverConfig.PanelExercise);
        for (var i = 0; i <= LedgerPanelProbe.RegisterTicks + 1; i++) Frame(probe, null);
        var failed = Assert.Single(Events(), e => Phase(e) == "panelFailed");
        Assert.Equal("NotRegistered", failed.GetProperty("errorType").GetString());
        Assert.Matches("Failed$", Phase(failed)); // the launcher's per-launch failedPhase gate catches it
    }

    [Fact]
    public void ADuplicateRegistrationIsCountedNotHidden()
    {
        var plugin = new LifecyclePlugin(_ => { }, startTimer: false, ledgerDebugEnabled: true);
        using var probe = Probe(LedgerDriverConfig.PanelExercise);
        Frame(probe, plugin);
        Frame(probe, plugin);
        plugin.Dispose();
        engine.UpdateQueue.Drain();
        using var again = new LifecyclePlugin(_ => { }, startTimer: false, ledgerDebugEnabled: true);
        Frame(probe, again);
        Assert.Equal(2, Events().Count(e => Phase(e) == "panelRegistered"));
        Assert.Equal(1, Events().Count(e => Phase(e) == "panelUnregistered"));
    }

    [Fact]
    public void PanelConfigLeavesTheLedgerToThePanel()
    {
        var driver = new LedgerScriptDriver(LedgerDriverConfig.ForContract(report, 0, initialize: false,
            panel: LedgerDriverConfig.PanelAbsent));
        driver.LedgerReady(ledger.ReadyState!, server);
        driver.Dispose();
        Assert.Contains(Events(), e => Phase(e) == "ledgerReady");
        Assert.DoesNotContain(Events(), e => Phase(e) is "initialized" or "commandApplied" or "commandRefused" or "saveRequested");
        Assert.Single(Events(), e => Phase(e) == "panelDisposed");
    }

    private sealed class RecordingUiProbe : ILedgerUiProbe
    {
        public int Started;
        public int Disposed;
        public void Start() => Started++;
        public void Dispose() => Disposed++;
    }

    [Fact]
    public void UiConfigLeavesTheLedgerToTheMenuButtons()
    {
        var probe = new RecordingUiProbe();
        LedgerSessionState? seen = null;
        LedgerUiProbes.Factory = (cfg, state) =>
        {
            Assert.Equal(LedgerDriverConfig.UiProbe, cfg.Ui);
            seen = state;
            return probe;
        };
        try
        {
            var driver = new LedgerScriptDriver(LedgerDriverConfig.ForContract(report, 0, initialize: false,
                ui: LedgerDriverConfig.UiProbe));
            driver.LedgerReady(ledger.ReadyState!, server);
            driver.LedgerReady(ledger.ReadyState!, server);
            Assert.Same(ledger.ReadyState, seen);
            Assert.Equal((1, 0), (probe.Started, probe.Disposed));
            driver.Dispose();
            Assert.Equal((1, 1), (probe.Started, probe.Disposed));
            Assert.Equal(LedgerSessionMode.Uninitialized, ledger.ReadyState!.Mode);
            Assert.Contains(Events(), e => Phase(e) == "ledgerReady");
            Assert.DoesNotContain(Events(), e => Phase(e) is "initialized" or "commandApplied" or "commandRefused" or "saveRequested" or "panelObserve");

            LedgerUiProbes.Factory = (_, _) => null;
            var unavailable = new LedgerScriptDriver(LedgerDriverConfig.ForContract(report, 0, initialize: false,
                ui: LedgerDriverConfig.UiProbe));
            unavailable.LedgerReady(ledger.ReadyState!, server);
            unavailable.Dispose();
            Assert.Single(Events(), e => Phase(e) == "uiFailed" && e.GetProperty("errorType").GetString() == "UiProbeUnavailable");
        }
        finally { LedgerUiProbes.Factory = (_, _) => null; }
    }

    [Fact]
    public void PanelGuardNeedsTheMatchingFlagAndAQuietEmptyWorld()
    {
        var appData = Path.Combine(Path.GetTempPath(), "appdata");
        var own = "IF-R00-" + Guid.NewGuid().ToString("N");
        string[] Args(string start, params string[] extra) =>
            ["-allowMultiple", "-hiddenWindow", "-forceDisableCrashReporting", start, "-appData:" + appData, .. extra];
        var empty = Args("-startContent:EmptyWorld");
        Assert.True(LedgerDriverConfig.IsValidPanel(empty, null, null, 5, true, true, own, null));
        Assert.True(LedgerDriverConfig.IsValidPanel(empty, "Exercise", "1", 0, false, false, null, null));
        Assert.True(LedgerDriverConfig.IsValidPanel(empty, "Absent", null, 0, false, false, null, null));
        Assert.False(LedgerDriverConfig.IsValidPanel(empty, "Exercise", null, 0, false, false, null, null));
        Assert.False(LedgerDriverConfig.IsValidPanel(empty, "Exercise", "true", 0, false, false, null, null));
        Assert.False(LedgerDriverConfig.IsValidPanel(empty, "Absent", "1", 0, false, false, null, null));
        Assert.False(LedgerDriverConfig.IsValidPanel(empty, "exercise", "1", 0, false, false, null, null));
        Assert.False(LedgerDriverConfig.IsValidPanel(empty, "Exercise", "1", 1, false, false, null, null));
        Assert.False(LedgerDriverConfig.IsValidPanel(empty, "Exercise", "1", 0, true, false, null, null));
        Assert.False(LedgerDriverConfig.IsValidPanel(empty, "Exercise", "1", 0, false, true, null, null));
        Assert.False(LedgerDriverConfig.IsValidPanel(empty, "Exercise", "1", 0, false, false, own, null));
        Assert.False(LedgerDriverConfig.IsValidPanel(empty, "Exercise", "1", 0, false, false, null, "Oversize"));
        Assert.False(LedgerDriverConfig.IsValidPanel(Args("-start:" + own), "Exercise", "1", 0, false, false, null, null));
        Assert.False(LedgerDriverConfig.IsValidPanel(Args("-startContent:EmptyWorld", "-enableMultiplayer"), "Exercise", "1", 0, false, false, null, null));

        var run = Guid.NewGuid();
        var parsed = LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Panel\":\"Exercise\"}}", report);
        Assert.Equal("Exercise", parsed!.Panel);
        Assert.Null(LedgerDriverConfig.ParseForContract($"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false}}", report)!.Panel);
        Assert.ThrowsAny<JsonException>(() => LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Click\":true}}", report));
    }
}
