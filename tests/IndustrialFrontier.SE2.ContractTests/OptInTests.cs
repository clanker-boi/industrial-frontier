using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Game.RuntimeSystems.GameSessions;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.Replication;
using Keen.Game2.Simulation.RuntimeSystems;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Services.GameSessions;
using Keen.VRage.Core.Worlds;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Filesystem.StorageManagers;
using Keen.VRage.Library.Serialization.Generic;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// R00.5 phase 4 per-world opt-in, against the ACTUAL product sources and original doubles: a fresh world gets
/// no component, a saved entry always gets it, the Enable arm is one-shot, and the Enable flow saves, reloads
/// the same save and finishes with an initialized, saved ledger. Proves logic only, not retail load order.
/// </summary>
[Collection("Isolated ledger runtime")]
public sealed class OptInTests : IDisposable
{
    private readonly List<string> log = [];

    public OptInTests()
    {
        LedgerRuntime.Disable();
        LedgerEnable.Reset();
        LedgerRuntime.SetReport(log.Add);
    }

    public void Dispose()
    {
        LedgerEnable.Reset();
        LedgerRuntime.Disable();
        LedgerRuntime.SetReport(null);
        VRageCore.HasValue = false;
        GameFeatureConfig.MultiplayerEnabled = false;
    }

    private static SessionBuilder Configure(bool server = true)
    {
        var builder = new SessionBuilder { IsServer = server };
        new LedgerSessionIndexer().ConfigureSession(builder);
        return builder;
    }

    [Fact]
    public void AFreshWorldGetsNothingAndASavedEntryAlwaysGetsTheComponentOnce()
    {
        Assert.False(LedgerRuntime.Enabled);
        var fresh = Configure();
        Assert.Empty(fresh.SessionComponents.Types); // never declared on a world without an entry
        LedgerRuntime.ServerSessionStarted();

        var saved = Configure();
        Assert.Empty(saved.SessionComponents.Types);
        Assert.Equal("payload", LedgerPluginSourceTests.ReadSavedEntry("payload")!.Payload);
        Assert.NotNull(LedgerPluginSourceTests.ReadSavedEntry("payload")); // a second read never declares twice
        Assert.Equal(typeof(LedgerSessionComponent), Assert.Single(saved.SessionComponents.Types));
        Assert.IsType<IndustrialFrontierLedgerObjectBuilder>(Assert.Single(saved.SessionComponents.ObjectBuilders));
        Assert.Empty(fresh.SessionComponents.Types);

        // Once the session exists, a later snapshot read in this process cannot declare onto the old builder.
        LedgerRuntime.ServerSessionStarted();
        Assert.NotNull(LedgerPluginSourceTests.ReadSavedEntry("late"));
        Assert.Single(saved.SessionComponents.Types);
        Assert.Equal(new[] { "Saved ledger entry read: Declared.", "Saved ledger entry read: AlreadyDeclared.", "Saved ledger entry read: NoBuilder." },
            log.Where(l => l.StartsWith("Saved ledger entry", StringComparison.Ordinal)).ToArray());
    }

    [Fact]
    public void AGenericSavedEntryReadAlsoDeclares()
    {
        var saved = Configure();
        IndustrialFrontierLedgerObjectBuilder? value = null;
        var generic = new GenericObjectDeserializationContext("payload");
        IndustrialFrontierLedgerObjectBuilderSerializer.Instance.DeserializeInto(ref generic, ref value);
        Assert.Equal("payload", value!.Payload);
        Assert.Equal(typeof(LedgerSessionComponent), Assert.Single(saved.SessionComponents.Types));
    }

    [Fact]
    public void AnEmptySavedEntryStillDeclaresSoANeverInitializedWorldKeepsItsComponent()
    {
        var saved = Configure();
        Assert.NotNull(LedgerPluginSourceTests.ReadSavedEntry(string.Empty));
        Assert.Single(saved.SessionComponents.Types);
    }

    [Fact]
    public void ClientSessionsAreNeverRememberedOrDeclared()
    {
        var client = Configure(server: false);
        Assert.NotNull(LedgerPluginSourceTests.ReadSavedEntry("payload"));
        Assert.Empty(client.SessionComponents.Types);
        Assert.Contains("Saved ledger entry read: NoBuilder.", log);
    }

    [Fact]
    public void TheEnableArmIsConsumedByTheNextServerConfigureOnly()
    {
        Assert.True(LedgerRuntime.ArmEnable());
        Assert.False(LedgerRuntime.ArmEnable()); // one arm at a time
        Assert.Empty(Configure(server: false).SessionComponents.Types);
        Assert.True(LedgerRuntime.EnableArmed); // a client configure does not consume it

        var enabled = Configure();
        Assert.Equal(typeof(LedgerSessionComponent), Assert.Single(enabled.SessionComponents.Types));
        Assert.False(LedgerRuntime.EnableArmed);
        Assert.Contains("Ledger component declared at configure (enable).", log);
        // The reloaded world's own saved entry (if any) does not declare a second time.
        Assert.NotNull(LedgerPluginSourceTests.ReadSavedEntry("payload"));
        Assert.Single(enabled.SessionComponents.Types);
        LedgerRuntime.ServerSessionStarted();

        Assert.Empty(Configure().SessionComponents.Types); // the next world is not affected
        Assert.True(LedgerRuntime.ArmEnable());
        Assert.True(LedgerRuntime.DisarmEnable());
        Assert.False(LedgerRuntime.DisarmEnable());
        Assert.Empty(Configure().SessionComponents.Types);
    }

    [Fact]
    public void ThePlayerBuildDeclareMarkerIsSetForBothFlavors()
    {
        var props = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.Plugin", "PluginSources.props"));
        var marker = "<AssemblyMetadata Include=\"IF.PlayerLedgerDeclare\" Value=\"on-saved-entry\" />";
        Assert.Contains(marker, props);
        var devGroup = props.IndexOf("Condition=\"'$(Configuration)' == 'Dev'\"", StringComparison.Ordinal);
        Assert.True(props.IndexOf(marker, StringComparison.Ordinal) < devGroup, "The marker belongs to the shared (Player and Dev) group.");
        var source = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.Plugin", "IndustrialFrontierLedgerObjectBuilder.cs"));
        Assert.Contains("private static void SavedEntryRead() => LedgerRuntime.DeclareOnSavedEntry();", source);
    }

    internal static string Repo()
    {
        var directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Plugin")))
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException();
        return directory;
    }
}

public sealed class LedgerEnableFlowTests
{
    [Fact]
    public void TheHappyPathSavesReloadsTheSameSaveAndFinishes()
    {
        var flow = new LedgerEnableFlow();
        Assert.True(flow.TryStart());
        Assert.False(flow.TryStart());
        Assert.Equal(LedgerEnableStage.Saving, flow.Stage);
        flow.SaveCompleted(true, "save-1");
        Assert.Equal(LedgerEnableStage.Reloading, flow.Stage);
        Assert.Equal("save-1", flow.Target);
        flow.WorldAttached("save-1", hasLedger: true);
        Assert.Equal(LedgerEnableStage.Finishing, flow.Stage);
        flow.Finished(saved: true, initialized: true);
        Assert.Equal(LedgerEnableStage.Completed, flow.Stage);
        Assert.Contains("enabled for this world", flow.Message);
        Assert.True(flow.TryStart()); // may run again for another world
    }

    [Theory]
    [InlineData(false, "save-1")]
    [InlineData(true, null)]
    public void AFailedFirstSaveStopsWithTheWorldUnchanged(bool succeeded, string? target)
    {
        var flow = new LedgerEnableFlow();
        flow.TryStart();
        flow.SaveCompleted(succeeded, target, "Failure");
        Assert.Equal(LedgerEnableStage.Failed, flow.Stage);
        Assert.Contains("Nothing was changed", flow.Message);
    }

    [Fact]
    public void AReloadOfAnotherWorldOrWithoutTheLedgerFails()
    {
        var other = Reloading();
        other.WorldAttached("save-2", hasLedger: true);
        Assert.Equal(LedgerEnableStage.Failed, other.Stage);
        Assert.Contains("different world", other.Message);
        Assert.Contains("Do not save it", other.Message);

        var missing = Reloading();
        missing.WorldAttached("save-1", hasLedger: false);
        Assert.Equal(LedgerEnableStage.Failed, missing.Stage);

        var cancelled = Reloading();
        cancelled.ReloadFailed("the load was cancelled");
        Assert.Equal(LedgerEnableStage.Failed, cancelled.Stage);
        Assert.Contains("unchanged", cancelled.Message);
    }

    [Fact]
    public void AFailedFinalSaveTellsThePlayerToSaveAndPausedCommandsAreNamed()
    {
        var failed = Reloading();
        failed.WorldAttached("save-1", true);
        failed.Finished(saved: false, initialized: true, "FailureSaveInProgress");
        Assert.Equal(LedgerEnableStage.Failed, failed.Stage);
        Assert.Contains("Save the game yourself", failed.Message);

        var paused = Reloading();
        paused.WorldAttached("save-1", true);
        paused.Finished(saved: true, initialized: false);
        Assert.Equal(LedgerEnableStage.Completed, paused.Stage);
        Assert.Contains("Initialize the ledger when commands are available", paused.Message);
    }

    [Fact]
    public void OutOfOrderEventsAreIgnoredAndAbandonOnlyStopsActiveSteps()
    {
        var flow = new LedgerEnableFlow();
        flow.WorldAttached("save-1", true);
        flow.Finished(true, true);
        Assert.Equal(LedgerEnableStage.Idle, flow.Stage);
        var reloading = Reloading();
        reloading.Abandoned(); // the old world unloading is part of the reload
        Assert.Equal(LedgerEnableStage.Reloading, reloading.Stage);
        var saving = new LedgerEnableFlow();
        saving.TryStart();
        saving.Abandoned();
        Assert.Equal(LedgerEnableStage.Failed, saving.Stage);
        Assert.Contains("need Industrial Frontier", LedgerEnableFlow.ConfirmText);
        Assert.Contains("copy", LedgerEnableFlow.ConfirmText);
    }

    private static LedgerEnableFlow Reloading()
    {
        var flow = new LedgerEnableFlow();
        flow.TryStart();
        flow.SaveCompleted(true, "save-1");
        return flow;
    }
}

/// <summary>The Enable flow's engine glue (LedgerEnable) end to end against the doubles.</summary>
[Collection("Isolated ledger runtime")]
public sealed class LedgerEnableEngineTests : IDisposable
{
    private sealed record Provider(ClientId LocalClientId) : IInProcessClientProvider;

    private sealed class Shortcut(WorldSessionComponent world, ContainerId saveAs) : IGameServer, SaveSessionComponent.ISaveShortcut
    {
        public List<string?> Names { get; } = [];
        public SaveResults Result { get; set; } = SaveResults.Success;
        public Keen.VRage.Library.Threading.Task<SaveResults> SaveGameImplementation(string? name)
        {
            Names.Add(name);
            if (Result == SaveResults.Success) world.SaveContainerId = saveAs; // a content world gets a save id on its first save
            return Keen.VRage.Library.Threading.Task<SaveResults>.FromResult(Result);
        }
        public Keen.VRage.Library.Threading.Task<bool> DoesSaveExistImplementation(ContainerId id) =>
            Keen.VRage.Library.Threading.Task<bool>.FromResult(true);
    }

    private sealed class App(LedgerEnableEngineTests owner) : Component, IGameApp
    {
        public List<WorldLoadArgs> Loads { get; } = [];
        public bool BuildWorld { get; set; } = true;
        public ContainerId? LoadedId { get; set; }
        public void Unload() { }
        public void Disconnect() { }
        public void ExitGame() { }
        public System.Threading.Tasks.Task LoadGameAsync(WorldLoadArgs args)
        {
            Loads.Add(args);
            if (!BuildWorld) return System.Threading.Tasks.Task.CompletedTask; // e.g. the player cancelled a prompt
            var builder = new SessionBuilder { IsServer = true };
            new LedgerSessionIndexer().ConfigureSession(builder); // the reloaded world's server configure
            owner.Attach(LoadedId ?? args.SaveId, builder.SessionComponents.Types.Contains(typeof(LedgerSessionComponent)));
            return System.Threading.Tasks.Task.CompletedTask;
        }
    }

    private readonly VRageCore engine = new();
    private readonly GameCoreScene scene = new();
    private readonly App app;
    private readonly List<string> log = [];
    private readonly ContainerId saveId = new("IF-enable-test");
    private Session server = null!;
    private Shortcut shortcut = null!;

    public LedgerEnableEngineTests()
    {
        LedgerRuntime.Disable();
        LedgerEnable.Reset();
        ResetSettings();
        GameFeatureConfig.MultiplayerEnabled = false;
        Singleton<VRageCore>.Instance = engine;
        VRageCore.HasValue = true;
        app = new App(this);
        scene.Engine = new Entity { Components = [app] };
        engine.Engine = new Entity { Scene = new Scene { UserObject = scene } };
        var client = new Session();
        client.SetService<IInProcessClientProvider>(new Provider(new ClientId(44)));
        scene.GameClient = new Entity { Primary = new WorldSessionComponent { OwnedSession = client } };
        Attach(null, hasLedger: false);
    }

    public void Dispose()
    {
        LedgerEnable.Reset();
        LedgerRuntime.Disable();
        VRageCore.HasValue = false;
        ResetSettings();
    }

    // The process-wide settings and their file (in the test temp folder, see ContractTestDefaults).
    private static void ResetSettings()
    {
        PlayerDiagnostics.QueueSettingsChange(() => { }, _ => { }).Wait();
        PlayerDiagnostics.Settings = PlayerSettings.Defaults;
        if (File.Exists(PlayerDiagnostics.Paths!.Settings)) File.Delete(PlayerDiagnostics.Paths.Settings);
    }

    private static PlayerSettings Stored()
    {
        PlayerDiagnostics.QueueSettingsChange(() => { }, _ => { }).Wait();
        return PlayerSettings.LoadForLaunch(PhysicalDiagnosticsFileSystem.Instance, PlayerDiagnostics.Paths!);
    }

    private Guid World() => Ledger()!.Capture().Ledger!.WorldBindingId;

    [Fact]
    public void AFreshEnableTurnsTradingOnForThatWorldOnlyAndAcrossARestart()
    {
        Assert.False(PlayerDiagnostics.ExchangeTrading);
        Assert.True(LedgerEnable.TryStart(scene, log.Add));
        Frames();

        var stored = Stored(); // waits for the queued settings write
        Assert.True(PlayerDiagnostics.ExchangeTrading); // the loaded world
        Assert.Null(stored.ExchangeTradingChoice); // no choice is invented for the player
        Assert.Equal([World()], stored.TradingDefaultWorlds);
        Assert.True(stored.ExchangeTradingFor(World()));
        Assert.False(stored.ExchangeTradingFor(Guid.NewGuid())); // any other world, enabled before R02
        Assert.False(stored.ExchangeTradingFor(Guid.Empty));
    }

    [Fact]
    public void AWorldEnabledBeforeR02StaysOffWhenTheSettingWasNeverWritten()
    {
        // An earlier version's world: the ledger is already saved and initialized, and no Enable runs now. Another
        // world already received the R02 default.
        Assert.True(PlayerDiagnostics.DefaultExchangeTradingOn(Guid.NewGuid()));
        Attach(saveId, hasLedger: true);
        var host = LedgerHostCommands.FindHost(scene, out _)!;
        LedgerHostCommands.Queue(host, LedgerHostAction.Initialize, host.State.Capture().Revision, () => true, _ => { }, log.Add);
        Frames();
        Assert.Equal(LedgerSessionMode.Active, Ledger()!.Mode);

        Assert.Equal("Industrial Frontier is already enabled for this world.", LedgerEnable.Unavailable(scene));
        Assert.False(LedgerEnable.TryStart(scene, log.Add));
        Assert.Equal(World(), LedgerRuntime.LiveWorld);
        Assert.False(PlayerDiagnostics.ExchangeTrading);
        Assert.DoesNotContain(World(), Stored().TradingDefaultWorlds);
    }

    [Fact]
    public void AnUnreadableSettingsFileKeepsTradingOffAfterAFreshEnable()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PlayerDiagnostics.Paths!.Settings)!);
        File.WriteAllText(PlayerDiagnostics.Paths.Settings, "{ hand edit");
        Assert.True(LedgerEnable.TryStart(scene, log.Add));
        Frames();
        Stored(); // waits for the queued settings write

        Assert.False(PlayerDiagnostics.ExchangeTrading);
        Assert.Equal("{ hand edit", File.ReadAllText(PlayerDiagnostics.Paths.Settings));
    }

    [Theory]
    [InlineData("""{"IFExchangeTrading":false}""", false)]
    [InlineData("""{"IFExchangeTrading":true}""", true)]
    [InlineData("""{"IFExchangeTradingWorlds":["11111111-1111-1111-1111-111111111111"]}""", true)]
    public void AFileUnreadableAtLaunchIsReadAgainBeforeAWorldIsListed(string repaired, bool expected)
    {
        var file = PlayerDiagnostics.Paths!.Settings;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{ hand edit");
        PlayerDiagnostics.Settings = PlayerSettings.LoadForLaunch(PhysicalDiagnosticsFileSystem.Instance, PlayerDiagnostics.Paths);
        File.WriteAllText(file, repaired); // fixed by hand during the session
        Assert.True(LedgerEnable.TryStart(scene, log.Add));
        Frames();

        var stored = Stored();
        Assert.Equal(expected, PlayerDiagnostics.ExchangeTrading);
        Assert.Equal(expected, stored.ExchangeTradingFor(World()));
        Assert.Contains(World(), stored.TradingDefaultWorlds);
        if (repaired.Contains("11111111")) // the file's earlier entry is kept, not replaced by the launch's empty list
            Assert.Contains(new Guid("11111111-1111-1111-1111-111111111111"), stored.TradingDefaultWorlds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASavedTradingChoiceSurvivesAFreshEnable(bool choice)
    {
        Assert.True(PlayerDiagnostics.SetExchangeTrading(choice));
        Assert.True(LedgerEnable.TryStart(scene, log.Add));
        Frames();

        Assert.Equal(LedgerEnableStage.Completed, LedgerEnable.Status.Stage);
        Assert.Equal(choice, Stored().ExchangeTradingChoice);
        Assert.Equal(choice, PlayerDiagnostics.ExchangeTrading);
    }

    private void Attach(ContainerId? id, bool hasLedger)
    {
        server = new Session();
        var identities = new IdentitiesSessionComponent { LocalIdentity = 71 };
        identities.Clients.Add(identities.LocalIdentity, new ClientId(44));
        server.SetService<IInProcessClientProvider>(new Provider(new ClientId(44)));
        server.SetService<IHostedGameSessionProvider>(new GameSessionHostComponent());
        server.SetService(identities);
        var world = new WorldSessionComponent { OwnedSession = server, SaveContainerId = id };
        shortcut = new Shortcut(world, saveId);
        server.SetSaveService(shortcut);
        if (hasLedger)
        {
            var ledger = new LedgerSessionComponent { AssignedSession = server };
            server.SessionComponents.Components = [ledger];
            typeof(LedgerSessionComponent).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Single(m => m.GetCustomAttribute<InitAttribute>() is not null)
                .Invoke(ledger, [new IndustrialFrontierLedgerObjectBuilder()]);
            ledger.MarkReadyForSimulation();
        }
        scene.GameServer = new Entity
        {
            Primary = world,
            Tagged = { [LedgerHostCommands.HostedProviderTag] = new GameSessionHostComponent() }
        };
    }

    private void Frames(int count = 6)
    {
        for (var i = 0; i < count; i++)
        {
            engine.UpdateQueue.Drain();
            server.Scene.Pump();
            engine.UpdateQueue.Drain();
            LedgerEnable.Probe(scene, log.Add);
        }
    }

    private LedgerSessionState? Ledger() => server.SessionComponents.TryGet<LedgerSessionComponent>()?.ReadyState;

    [Fact]
    public void EnableSavesInPlaceReloadsThatSaveAndFinishesActiveAndSaved()
    {
        Assert.Null(LedgerEnable.Unavailable(scene));
        var original = server;
        var firstSave = shortcut;
        Assert.True(LedgerEnable.TryStart(scene, log.Add));
        Assert.False(LedgerEnable.TryStart(scene, log.Add));
        Frames();

        Assert.Equal(new string?[] { null }, firstSave.Names); // saved in place, like a quicksave
        var load = Assert.Single(app.Loads);
        Assert.Equal(saveId, load.SaveId); // the save it just wrote
        Assert.NotSame(original, server);
        Assert.False(LedgerRuntime.EnableArmed); // consumed by the reloaded world's configure
        Assert.Equal(LedgerSessionMode.Active, Ledger()!.Mode);
        Assert.Equal(new string?[] { null }, shortcut.Names); // the finishing save, with the ledger
        Assert.Equal(LedgerEnableStage.Completed, LedgerEnable.Status.Stage);
        Assert.Equal("Industrial Frontier is already enabled for this world.", LedgerEnable.Unavailable(scene));
    }

    [Fact]
    public void PausedCommandsStillSaveTheComponentButLeaveTheLedgerUninitialized()
    {
        LedgerRuntime.AllowUntestedBuild = false;
        using var _ = new PausedScope();
        Assert.True(LedgerEnable.TryStart(scene, log.Add));
        Frames();
        Assert.Equal(LedgerEnableStage.Completed, LedgerEnable.Status.Stage);
        Assert.Equal(LedgerSessionMode.Uninitialized, Ledger()!.Mode);
        Assert.Contains("Initialize the ledger when commands are available", LedgerEnable.Status.Message);
        Assert.Empty(Stored().TradingDefaultWorlds); // no ledger was initialized: nothing defaults on
    }

    [Fact]
    public void ACancelledReloadDisarmsSoNoOtherWorldGetsTheComponent()
    {
        app.BuildWorld = false;
        Assert.True(LedgerEnable.TryStart(scene, log.Add));
        Frames();
        Assert.Single(app.Loads);
        Assert.False(LedgerRuntime.EnableArmed);
        Assert.Equal(LedgerEnableStage.Failed, LedgerEnable.Status.Stage);
        Assert.Empty(new SessionBuilderProbe().Configure().SessionComponents.Types);
    }

    [Fact]
    public void AReloadOfAnotherSaveFailsTheFlow()
    {
        app.LoadedId = new ContainerId("some-other-save");
        Assert.True(LedgerEnable.TryStart(scene, log.Add));
        Frames();
        Assert.Equal(LedgerEnableStage.Failed, LedgerEnable.Status.Stage);
        Assert.Contains("different world", LedgerEnable.Status.Message);
    }

    [Fact]
    public void AFailedFirstSaveNeverArmsOrReloads()
    {
        shortcut.Result = SaveResults.Failure;
        Assert.True(LedgerEnable.TryStart(scene, log.Add));
        Frames();
        Assert.Empty(app.Loads);
        Assert.False(LedgerRuntime.EnableArmed);
        Assert.Equal(LedgerEnableStage.Failed, LedgerEnable.Status.Stage);
    }

    [Fact]
    public void EnableIsRefusedInMultiplayer()
    {
        GameFeatureConfig.MultiplayerEnabled = true;
        try
        {
            Assert.Equal("Industrial Frontier is single player only.", LedgerEnable.Unavailable(scene));
            Assert.False(LedgerEnable.TryStart(scene, log.Add));
            Assert.Equal(LedgerEnableStage.Idle, LedgerEnable.Status.Stage);
        }
        finally { GameFeatureConfig.MultiplayerEnabled = false; }
    }

    private sealed class SessionBuilderProbe
    {
        public SessionBuilder Configure()
        {
            var builder = new SessionBuilder { IsServer = true };
            new LedgerSessionIndexer().ConfigureSession(builder);
            return builder;
        }
    }

    // The contract-test assembly declares itself tested (IF.BuiltAgainstGame = its own version), so commands run.
    // This scope forces the untested-build pause by replacing the cached compatibility verdict.
    private sealed class PausedScope : IDisposable
    {
        private static readonly FieldInfo Field = typeof(LedgerRuntime).GetField("compatibility", BindingFlags.Static | BindingFlags.NonPublic)!;
        private readonly object? previous = Field.GetValue(null);

        public PausedScope() => Field.SetValue(null, GameCompatibilityCheck.Evaluate("0.1.0", "4.0.0.1", null, new Version(4, 1, 0, 9999)));

        public void Dispose() => Field.SetValue(null, previous);
    }
}

public sealed class PanelHotkeyTests
{
    [Theory]
    [InlineData("Ctrl+Shift+I", true, true, false, "I", "Ctrl+Shift+I")]
    [InlineData(" control + shift + home ", true, true, false, "Home", "Ctrl+Shift+Home")]
    [InlineData("alt+F5", false, false, true, "F5", "Alt+F5")]
    [InlineData("Ctrl+7", true, false, false, "D7", "Ctrl+7")]
    [InlineData("Ctrl+Alt+pageup", true, false, true, "PageUp", "Ctrl+Alt+PageUp")]
    public void ValidChordsParseAndRoundTrip(string text, bool control, bool shift, bool alt, string key, string shown)
    {
        Assert.True(PanelHotkey.TryParse(text, out var hotkey));
        Assert.Equal(new PanelHotkey(control, shift, alt, key), hotkey);
        Assert.Equal(shown, hotkey.ToString());
        Assert.True(PanelHotkey.TryParse(hotkey.ToString(), out var again));
        Assert.Equal(hotkey, again);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("I")]
    [InlineData("Shift+I")]
    [InlineData("Ctrl+Shift")]
    [InlineData("Ctrl+I+J")]
    [InlineData("Ctrl+Ctrl+I")]
    [InlineData("Ctrl++I")]
    [InlineData("Ctrl+F0")]
    [InlineData("Ctrl+F25")]
    [InlineData("Ctrl+F05")]
    [InlineData("Ctrl+Escape")]
    [InlineData("Ctrl+Mouse::Left")]
    public void InvalidChordsAreRefused(string? text) => Assert.False(PanelHotkey.TryParse(text, out _));

    [Fact]
    public void TheSettingsSectionGivesTheDefaultForMissingOrInvalidValues()
    {
        Assert.Equal(PanelHotkey.Default, PanelHotkey.FromSection(null, out var custom, out var invalid));
        Assert.False(custom || invalid);
        Assert.Equal(PanelHotkey.Default, PanelHotkey.FromSection(new JsonObject { ["togglePanel"] = "Shift+I" }, out _, out invalid));
        Assert.True(invalid);
        Assert.Equal(PanelHotkey.Default, PanelHotkey.FromSection(new JsonObject { ["togglePanel"] = 5 }, out _, out invalid));
        Assert.True(invalid);
        var parsed = PanelHotkey.FromSection(new JsonObject { ["togglePanel"] = "Ctrl+Alt+P" }, out custom, out invalid);
        Assert.Equal(new PanelHotkey(true, false, true, "P"), parsed);
        Assert.True(custom);
        Assert.False(invalid);
        Assert.Equal("Ctrl+Alt+P", (string?)parsed.ToSection()["togglePanel"]);
    }

    [Fact]
    public void TheChordIsDownOnlyWithExactlyItsModifiersAndFiresOncePerPress()
    {
        var down = new HashSet<string>();
        bool IsDown(string name) => down.Contains(name);
        var chord = PanelHotkey.Default;
        down.UnionWith(["Control", "Shift", "I"]);
        Assert.True(chord.IsDown(IsDown));
        down.Add("Alt");
        Assert.False(chord.IsDown(IsDown)); // Ctrl+Shift+Alt+I is a different chord
        down.Remove("Alt");
        down.Remove("Shift");
        Assert.False(chord.IsDown(IsDown));

        var edge = new PanelHotkeyEdge();
        Assert.Equal(new[] { false, true, false, false, true }, new[] { false, true, true, false, true }.Select(edge.Update).ToArray());
    }

    [Fact]
    public void GameControlsAreClassifiedAgainstTheChord()
    {
        var chord = PanelHotkey.Default;
        Assert.Equal(HotkeyConflict.Conflict, chord.Classify(["Keyboard::Control", "Keyboard::Shift", "Keyboard::I"]));
        Assert.Equal(HotkeyConflict.Conflict, chord.Classify(["Control", "I"])); // Ctrl+I also fires on Ctrl+Shift+I
        Assert.Equal(HotkeyConflict.SharesKey, chord.Classify(["Keyboard::I"]));
        Assert.Equal(HotkeyConflict.None, chord.Classify(["Keyboard::Alt", "Keyboard::I"]));
        Assert.Equal(HotkeyConflict.None, chord.Classify(["Keyboard::Control", "Keyboard::Shift"]));
        Assert.Equal(HotkeyConflict.None, chord.Classify(["Keyboard::Control", "Keyboard::I", null]));
        Assert.Equal(HotkeyConflict.None, chord.Classify(["Mouse::Left", "Keyboard::I"]));
    }

    [Fact]
    public void AConflictFallsBackToCtrlShiftHomeAndKeepsTheConfiguredChordIfBothConflict()
    {
        Assert.Equal(PanelHotkey.Default, PanelHotkey.Choose(PanelHotkey.Default, _ => false).Chosen);
        var fallback = PanelHotkey.Choose(PanelHotkey.Default, h => h == PanelHotkey.Default);
        Assert.Equal(PanelHotkey.Fallback, fallback.Chosen);
        Assert.Contains("Ctrl+Shift+Home", fallback.Reason);
        Assert.Equal(PanelHotkey.Default, PanelHotkey.Choose(PanelHotkey.Default, _ => true).Chosen);
    }
}

public sealed class PlayerSettingsTests
{
    private readonly DiagnosticsPaths paths = new(Path.Combine(Path.GetTempPath(), "if-fake-" + Guid.NewGuid().ToString("N"), "IndustrialFrontier"));

    [Fact]
    public void AllSectionsLoadAndAMissingFileGivesDefaults()
    {
        var empty = new FakeDiagnosticsFileSystem();
        Assert.Equal(PlayerSettings.Defaults, PlayerSettings.LoadForLaunch(empty, paths));
        Assert.Empty(empty.Writes);

        var files = new FakeDiagnosticsFileSystem();
        files.Seed(paths.Settings, """
            {"diagnostics":{"verboseLogging":true,"keepVerboseOn":true},
             "compatibility":{"allowUntestedBuild":true},
             "hotkey":{"togglePanel":"Ctrl+Alt+P"}}
            """);
        var loaded = PlayerSettings.LoadForLaunch(files, paths);
        Assert.Equal(new DiagnosticsSettings(true, true), loaded.Diagnostics);
        Assert.True(loaded.Compatibility.AllowUntestedBuild);
        Assert.Equal(new PanelHotkey(true, false, true, "P"), loaded.Hotkey);
        Assert.True(loaded.HotkeyIsCustom);
        Assert.True(loaded.FileWasReadable);
        Assert.Empty(files.Writes);
    }

    [Fact]
    public void AllowOnUntestedBuildIsOnOnlyForALiteralTrue()
    {
        foreach (var value in new[] { "\"true\"", "1", "null", "false" })
        {
            var files = new FakeDiagnosticsFileSystem();
            files.Seed(paths.Settings, "{\"compatibility\":{\"allowUntestedBuild\":" + value + "}}");
            Assert.False(PlayerSettings.LoadForLaunch(files, paths).Compatibility.AllowUntestedBuild);
        }
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("\"true\"", false)]
    [InlineData("1", false)]
    [InlineData("null", false)]
    public void ExchangeTradingRequiresLiteralTrueAndSurvivesOtherSettingsEdits(string value, bool expected)
    {
        var files = new FakeDiagnosticsFileSystem();
        files.Seed(paths.Settings, "{\"IFExchangeTrading\":" + value + "}");
        Assert.False(PlayerSettings.Defaults.IFExchangeTrading);
        Assert.Equal(expected, PlayerSettings.LoadForLaunch(files, paths).IFExchangeTrading);
        Assert.True(PlayerSettings.SaveCompatibility(files, paths, new CompatibilitySettings(true)));
        Assert.Equal(expected, PlayerSettings.LoadForLaunch(files, paths).IFExchangeTrading);
    }

    [Fact]
    public void ThePanelsExchangeTradingToggleStoresTheTopLevelFlagAndKeepsEverythingElse()
    {
        // v0.2.0: Settings > Frontier Exchange writes "IFExchangeTrading" (a literal bool) through the same atomic writer.
        var files = new FakeDiagnosticsFileSystem();
        files.Seed(paths.Settings, """{"hotkey":{"togglePanel":"Ctrl+Alt+P"},"compatibility":{"allowUntestedBuild":true}}""");
        Assert.True(PlayerSettings.SaveExchangeTrading(files, paths, true));
        var stored = JsonNode.Parse(files.Text(paths.Settings))!;
        Assert.Equal(JsonValueKind.True, stored[PlayerSettings.ExchangeTradingKey]!.GetValueKind());
        Assert.Equal("Ctrl+Alt+P", (string?)stored["hotkey"]!["togglePanel"]);
        Assert.True((bool)stored["compatibility"]!["allowUntestedBuild"]!);
        var loaded = PlayerSettings.LoadForLaunch(files, paths);
        Assert.True(loaded.IFExchangeTrading);
        Assert.True(loaded.Compatibility.AllowUntestedBuild);
        Assert.True(PlayerSettings.SaveExchangeTrading(files, paths, false));
        Assert.False(PlayerSettings.LoadForLaunch(files, paths).IFExchangeTrading);
        Assert.DoesNotContain(files.AllFiles, f => f.Contains(SettingsFile.TempMarker, StringComparison.Ordinal));

        // A missing file gets only the flag; an unreadable one is never overwritten.
        var fresh = new FakeDiagnosticsFileSystem();
        Assert.True(PlayerSettings.SaveExchangeTrading(fresh, paths, true));
        Assert.Equal("""{"IFExchangeTrading":true}""", JsonNode.Parse(fresh.Text(paths.Settings))!.ToJsonString());
        var broken = new FakeDiagnosticsFileSystem();
        broken.Seed(paths.Settings, "{ hand edit");
        Assert.False(PlayerSettings.SaveExchangeTrading(broken, paths, true));
        Assert.Equal("{ hand edit", broken.Text(paths.Settings));
    }

    [Fact]
    public void TheTradingDefaultListNeverOverridesASavedOrUnreadableChoice()
    {
        var world = Guid.NewGuid();
        var files = new FakeDiagnosticsFileSystem();
        Assert.True(PlayerSettings.SaveTradingDefaultWorlds(files, paths, [world]));
        var fresh = PlayerSettings.LoadForLaunch(files, paths);
        Assert.Null(fresh.ExchangeTradingChoice);
        Assert.True(fresh.ExchangeTradingFor(world));
        Assert.False(fresh.ExchangeTradingFor(Guid.NewGuid()));

        Assert.True(PlayerSettings.SaveExchangeTrading(files, paths, false));
        Assert.False(PlayerSettings.LoadForLaunch(files, paths).ExchangeTradingFor(world));
        Assert.Equal([world], PlayerSettings.LoadForLaunch(files, paths).TradingDefaultWorlds);

        var id = world.ToString("N");
        foreach (var text in new[] { "{ hand edit", $$"""{"IFExchangeTrading":"yes","IFExchangeTradingWorlds":["{{id}}"]}""",
                     $$"""{"IFExchangeTrading":null,"IFExchangeTradingWorlds":["{{id}}"]}""" })
        {
            var bad = new FakeDiagnosticsFileSystem();
            bad.Seed(paths.Settings, text);
            Assert.False(PlayerSettings.LoadForLaunch(bad, paths).ExchangeTradingFor(world));
        }
        var junk = new FakeDiagnosticsFileSystem();
        junk.Seed(paths.Settings, """{"IFExchangeTradingWorlds":["x",5,null,"00000000000000000000000000000000"]}""");
        Assert.Empty(PlayerSettings.LoadForLaunch(junk, paths).TradingDefaultWorlds);
    }

    [Fact]
    public void TheTradingDefaultListKeepsTheNewestWorlds()
    {
        var settings = PlayerSettings.Defaults;
        var first = Guid.NewGuid();
        settings = settings.WithTradingDefaultWorld(first).WithTradingDefaultWorld(first);
        Assert.Single(settings.TradingDefaultWorlds);
        for (var i = 0; i < PlayerSettings.MaxTradingDefaultWorlds; i++) settings = settings.WithTradingDefaultWorld(Guid.NewGuid());
        Assert.Equal(PlayerSettings.MaxTradingDefaultWorlds, settings.TradingDefaultWorlds.Count);
        Assert.False(settings.ExchangeTradingFor(first));
    }

    [Fact]
    public void ThePanelAutoOpenWaitsForTheGameUiAndGivesUp()
    {
        var open = new PanelAutoOpen();
        Assert.False(open.TryTake(ready: true)); // never armed
        open.Arm();
        Assert.False(open.TryTake(ready: false));
        Assert.True(open.TryTake(ready: true));
        Assert.False(open.TryTake(ready: true)); // once
        open.Arm();
        open.Cancel();
        Assert.False(open.TryTake(ready: true));
        open.Arm();
        for (var i = 0; i < PanelAutoOpen.MaxProbes; i++) Assert.False(open.TryTake(ready: false));
        Assert.False(open.TryTake(ready: true)); // the HUD toast remains
    }

    [Fact]
    public void SavingOneSectionIsAtomicAndKeepsTheOthers()
    {
        var files = new FakeDiagnosticsFileSystem();
        files.Seed(paths.Settings, """{"hotkey":{"togglePanel":"Ctrl+Alt+P"},"custom":{"x":1}}""");
        Assert.True(PlayerSettings.SaveCompatibility(files, paths, new CompatibilitySettings(true)));
        var stored = JsonNode.Parse(files.Text(paths.Settings))!;
        Assert.True((bool)stored["compatibility"]!["allowUntestedBuild"]!);
        Assert.Equal("Ctrl+Alt+P", (string?)stored["hotkey"]!["togglePanel"]);
        Assert.Equal(1, (int)stored["custom"]!["x"]!);
        var temp = Assert.Single(files.Writes);
        Assert.StartsWith(paths.Settings + SettingsFile.TempMarker, temp);
        Assert.Equal((temp, Path.GetFullPath(paths.Settings)), Assert.Single(files.Moves));
        Assert.DoesNotContain(files.AllFiles, f => f.Contains(SettingsFile.TempMarker, StringComparison.Ordinal));
    }

    [Fact]
    public void AFailedReplaceLeavesTheOldFileAndNoTempBehind()
    {
        var files = new FakeDiagnosticsFileSystem();
        const string original = """{"compatibility":{"allowUntestedBuild":false}}""";
        files.Seed(paths.Settings, original);
        files.FailNextMove = true;
        Assert.False(PlayerSettings.SaveCompatibility(files, paths, new CompatibilitySettings(true)));
        Assert.Equal(original, files.Text(paths.Settings));
        Assert.DoesNotContain(files.AllFiles, f => f.Contains(SettingsFile.TempMarker, StringComparison.Ordinal));
        Assert.Single(files.Deletes);
    }

    [Fact]
    public void AnUnreadableFileIsNeverOverwritten()
    {
        var files = new FakeDiagnosticsFileSystem();
        files.Seed(paths.Settings, "{ hand edit");
        Assert.False(PlayerSettings.SaveCompatibility(files, paths, new CompatibilitySettings(true)));
        Assert.Equal("{ hand edit", files.Text(paths.Settings));
        Assert.Empty(files.Writes);
        Assert.Equal(PlayerSettings.Defaults with { FileWasReadable = false }, PlayerSettings.LoadForLaunch(files, paths));
    }

    [Theory]
    [InlineData("""{"compatibility":{"allowUntestedBuild":true},"compatibility":{"allowUntestedBuild":false}}""")]
    [InlineData("""{"hotkey":{"togglePanel":"Ctrl+Alt+P","togglePanel":"F8"}}""")]
    [InlineData("""{"custom":[{"a":1,"a":2}],"diagnostics":{"verboseLogging":true}}""")]
    public void ARepeatedKeyAnywhereGivesDefaultsAndTheFileIsNeverOverwritten(string text)
    {
        var files = new FakeDiagnosticsFileSystem();
        files.Seed(paths.Settings, text);
        Assert.Null(SettingsFile.TryRead(files, paths));
        Assert.Equal(PlayerSettings.Defaults, PlayerSettings.LoadForLaunch(files, paths));
        Assert.Equal(DiagnosticsSettings.Default, DiagnosticsSettings.LoadForLaunch(files, paths).Settings);
        Assert.False(PlayerSettings.SaveCompatibility(files, paths, new CompatibilitySettings(true)));
        Assert.False(new DiagnosticsSettings(true).Save(files, paths));
        Assert.Equal(text, files.Text(paths.Settings));
        Assert.Empty(files.Writes);
    }

    [Fact]
    public void CommentsAndTrailingCommasInAHandEditAreAccepted()
    {
        var files = new FakeDiagnosticsFileSystem();
        files.Seed(paths.Settings, """
            {
              // the player's note
              "compatibility": { "allowUntestedBuild": true, },
              /* block */ "hotkey": { "togglePanel": "Ctrl+Alt+P" },
            }
            """);
        var loaded = PlayerSettings.LoadForLaunch(files, paths);
        Assert.True(loaded.FileWasReadable);
        Assert.True(loaded.Compatibility.AllowUntestedBuild);
        Assert.Equal(new PanelHotkey(true, false, true, "P"), loaded.Hotkey);
        Assert.True(PlayerSettings.SaveCompatibility(files, paths, new CompatibilitySettings(false)));
        var stored = JsonNode.Parse(files.Text(paths.Settings))!;
        Assert.False((bool)stored["compatibility"]!["allowUntestedBuild"]!);
        Assert.Equal("Ctrl+Alt+P", (string?)stored["hotkey"]!["togglePanel"]);
    }

    [Fact]
    public void LaunchDeletesOnlyStaleSettingsTempFiles()
    {
        var files = new FakeDiagnosticsFileSystem();
        var stale = paths.Settings + SettingsFile.TempMarker + Guid.NewGuid().ToString("N");
        var other = Path.Combine(paths.Root, "notes.tmp-1");
        files.Seed(paths.Settings, "{}");
        files.Seed(stale, "{\"half");
        files.Seed(other, "keep");
        PlayerSettings.LoadForLaunch(files, paths);
        Assert.False(files.FileExists(stale));
        Assert.True(files.FileExists(other));
        Assert.True(files.FileExists(paths.Settings));
        Assert.Equal(Path.GetFullPath(stale), Assert.Single(files.Deletes));
    }

    [Fact]
    public void ConcurrentSectionSavesAreSerializedAndNoneIsLost()
    {
        var files = new FakeDiagnosticsFileSystem();
        files.Seed(paths.Settings, "{}");
        var results = new bool[200];
        Parallel.For(0, results.Length, i => results[i] = i % 2 == 0
            ? new DiagnosticsSettings(true, true).Save(files, paths)
            : PlayerSettings.SaveCompatibility(files, paths, new CompatibilitySettings(true)));
        Assert.All(results, Assert.True);
        var loaded = PlayerSettings.LoadForLaunch(files, paths);
        Assert.Equal(new DiagnosticsSettings(true, true), loaded.Diagnostics);
        Assert.True(loaded.Compatibility.AllowUntestedBuild);
        Assert.DoesNotContain(files.AllFiles, f => f.Contains(SettingsFile.TempMarker, StringComparison.Ordinal));
    }

    [Fact]
    public async Task QueuedSettingsChangesRunOneAtATimeInOrderAndFailuresAreReported()
    {
        var order = new List<int>();
        var reports = new List<string>();
        var running = 0;
        var overlapped = false;
        Task last = Task.CompletedTask;
        for (var i = 0; i < 50; i++)
        {
            var n = i;
            last = PlayerDiagnostics.QueueSettingsChange(() =>
            {
                if (Interlocked.Increment(ref running) != 1) overlapped = true;
                Thread.Sleep(n % 3);
                lock (order) order.Add(n);
                Interlocked.Decrement(ref running);
                if (n == 10) throw new IOException("disk");
            }, r => { lock (reports) reports.Add(r); });
        }
        await last.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(overlapped);
        Assert.Equal(Enumerable.Range(0, 50), order);
        Assert.Equal("Settings change failed (IOException).", Assert.Single(reports));
    }

    [Fact]
    public void TheModFolderFollowsTheGamesAppDataArgument()
    {
        var appData = Path.Combine(Path.GetTempPath(), "roaming");
        var isolated = Path.Combine(Path.GetTempPath(), "if-run", "appdata");
        Assert.Equal(Path.Combine(appData, "SpaceEngineers2"), PlayerDiagnostics.GameDataFolder(["game.exe"], appData));
        Assert.Equal(Path.GetFullPath(isolated), PlayerDiagnostics.GameDataFolder(["game.exe", "-appData:" + isolated], appData));
        Assert.Equal(Path.Combine(appData, "SpaceEngineers2"), PlayerDiagnostics.GameDataFolder(["-appData:relative\\path"], appData));
        Assert.Equal(Path.Combine(appData, "SpaceEngineers2"), PlayerDiagnostics.GameDataFolder(["-appData:"], appData));
    }

    [Fact]
    public void ALogsOverrideMovesOnlyTheSessionLogs()
    {
        var root = Path.Combine(Path.GetTempPath(), "mod");
        var dev = new DiagnosticsPaths(root, Path.Combine(Path.GetTempPath(), "plugin-logs"));
        Assert.Equal(Path.Combine(Path.GetTempPath(), "plugin-logs"), dev.Logs);
        Assert.Equal(Path.Combine(root, "settings.json"), dev.Settings);
        Assert.Equal(Path.Combine(root, "logs"), new DiagnosticsPaths(root).Logs);
    }
}

public sealed class StoredSchemaVersionTests
{
    private static string Current() => Encoding.UTF8.GetString(WorldLedgerCodec.Encode(WorldLedger.Create(5, FrontierState.Fixture())));

    [Fact]
    public void AVersionOneWorldShowsItsStoredVersionNotTheCodecs()
    {
        var v1 = Current().Replace($"\"Version\":{WorldLedgerCodec.Version},", "\"Version\":1,");
        var session = new LedgerSessionState(true, WorldLedgerCodec.MaxPayloadBytes, LedgerAuthorityEnvironment.SinglePlayer);
        session.Init(v1);
        session.MarkReady();
        Assert.Equal(WorldLedgerCodec.Version, session.Capture().Ledger!.Version); // migrated in memory
        var ledger = BugReportLedger.From(session.Capture());
        Assert.Equal(1, ledger.SchemaVersion);
        Assert.StartsWith($"1 (this build reads up to {WorldLedgerCodec.Version})", LedgerDiagnosticsView.Format(ledger).Schema);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("not json", null)]
    [InlineData("[1,2]", null)]
    [InlineData("{\"Kind\":\"x\",\"Version\":\"2\"}", null)]
    [InlineData("{\"Kind\":{\"Version\":9},\"Version\":3}", 3)]
    [InlineData("{\"Kind\":\"x\"}", null)]
    public void TheStoredVersionIsReadFromTheTopLevelOnly(string payload, int? expected) =>
        Assert.Equal(expected, BugReportLedger.StoredSchemaVersion(Encoding.UTF8.GetBytes(payload)));
}
