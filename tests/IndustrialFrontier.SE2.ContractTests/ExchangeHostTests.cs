using System.Reflection;
using System.Text;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Game.RuntimeSystems.GameSessions;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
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
/// R01 N1d: ExchangeHost, the host behind the Exchange tab's IExchangePanelHost and IExchangeBindHost seams, compiled
/// from the production sources against the original doubles with a fake port provider. Proves the project wiring:
/// engine-queue dispatch, then the session's server scene, the gates, the context, the economy wake and completion.
/// Not that the retail scene runs these continuations on the server scene thread, nor any native port fact (N1c, W2).
/// </summary>
[Collection("Isolated ledger runtime")]
public sealed class ExchangeHostTests : IDisposable
{
    private const string Item = FakePort.Item;
    private sealed record Provider(ClientId LocalClientId) : IInProcessClientProvider;

    private sealed class GameTime : Keen.VRage.Core.Game.GameSystems.GameTimes.IGameTime
    {
        public DateTime CurrentGameTime => DateTime.UnixEpoch + FrameTime;
        public TimeSpan DeltaTime => TimeSpan.FromMilliseconds(16);
        public TimeSpan FrameTime { get; set; } = TimeSpan.FromMilliseconds(688_814_122);
    }

    private readonly Session server = new();
    private readonly GameTime gameTime = new();
    private readonly Session client = new();
    private readonly VRageCore engine = new();
    private readonly IdentitiesSessionComponent identities = new() { LocalIdentity = 71 };
    private readonly PlayerSettings settings = PlayerDiagnostics.Settings;
    private readonly FakeProvider provider;
    private readonly List<string> log = [];
    private LedgerSessionComponent ledger = null!;
    private GameCoreScene scene = null!;
    private bool trading = true;
    private bool paused;
    private int wakes;
    private ulong nonce = 1;
    private long now = 10_000_000; // the host's monotonic clock, in milliseconds

    public ExchangeHostTests()
    {
        GameFeatureConfig.MultiplayerEnabled = false;
        Singleton<VRageCore>.Instance = engine;
        VRageCore.HasValue = true;
        var local = new ClientId(44);
        identities.Clients.Add(identities.LocalIdentity, local);
        server.SetService<IInProcessClientProvider>(new Provider(local));
        server.SetService<IHostedGameSessionProvider>(new GameSessionHostComponent());
        client.SetService<IInProcessClientProvider>(new Provider(local));
        server.SetService(identities);
        server.SetService<Keen.VRage.Core.Game.GameSystems.GameTimes.IGameTime>(gameTime);
        provider = new FakeProvider(server);
        Load(Bound());
    }

    public void Dispose()
    {
        PlayerDiagnostics.Settings = settings;
        ContractTestDefaults.RestorePeriodicSource();
        VRageCore.HasValue = false;
        LedgerRuntime.Disable();
    }

    // ---- fixtures -------------------------------------------------------------------------------------------------

    private static WorldExchange Bound(bool paused = false) => WorldExchange.Create(Item) with
    {
        Ports = [new("quarry", FakePort.QuarryPort, 1), new("foundry", FakePort.FoundryPort, 1)],
        Paused = paused
    };

    // A ledger component on the server session, loaded from a saved payload (or Missing when exchange is "none").
    private void Load(WorldExchange? exchange, bool withLedger = true)
    {
        var payload = withLedger
            ? Encoding.UTF8.GetString(WorldLedgerCodec.Encode(WorldLedger.Create(3, FrontierState.Fixture(), exchange: exchange)))
            : null;
        ledger = new LedgerSessionComponent { AssignedSession = server };
        server.SessionComponents.Components = [ledger];
        var init = typeof(LedgerSessionComponent).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Single(m => m.GetCustomAttribute<InitAttribute>() is not null);
        init.Invoke(ledger, [new IndustrialFrontierLedgerObjectBuilder { Payload = payload }]);
        ledger.MarkReadyForSimulation();
        scene = new GameCoreScene
        {
            GameServer = new Entity
            {
                Primary = new WorldSessionComponent { OwnedSession = server },
                Tagged = { [LedgerHostCommands.HostedProviderTag] = new GameSessionHostComponent() }
            },
            GameClient = new Entity { Primary = new WorldSessionComponent { OwnedSession = client } }
        };
        engine.Engine = new Entity { Scene = new Scene { UserObject = scene } };
    }

    private LedgerSessionState State => ledger.ReadyState!;

    private ExchangeHost Host() => new(provider, log.Add, () => trading, () => paused, () => wakes++, () => now);

    private StationOrder Order(string station, TradeSide side, long units, long before)
    {
        var revision = State.Capture().Revision;
        return new(StationExchange.NewOrderId(revision, nonce++), station, side, units, side == TradeSide.Buy ? 500m : 0.01m,
            station == "quarry" ? FakePort.QuarryPort : FakePort.FoundryPort, Item, before, revision);
    }

    private ExchangeConfirmation Confirm(StationOrder order) => new(State.SessionGeneration, order);

    /// <summary>Captures every completion and the thread state it ran on.</summary>
    private sealed class Completions<T> where T : class
    {
        private readonly Session server;
        public Completions(Session server) => this.server = server;
        public List<T?> Results { get; } = [];
        public List<bool> OnServerScene { get; } = [];
        public void Add(T? result)
        {
            Results.Add(result);
            OnServerScene.Add(server.Scene.IsCurrentThreadDCS());
        }
        public T Single => Assert.Single(Results)!;
    }

    // Engine queue, then the session's server scene: the route every submission must take.
    private void Pump()
    {
        engine.UpdateQueue.Drain();
        server.Scene.Pump();
        engine.UpdateQueue.Drain();
    }

    /// <summary>The fake N1c provider: FakePort per key. Records whether each session call ran on the server scene.</summary>
    private sealed class FakeProvider(Session server) : IExchangePortProvider
    {
        public bool IsAvailable { get; set; } = true;
        public Dictionary<string, FakePort> Ports { get; } = new()
        {
            [FakePort.QuarryPort] = new FakePort(FakePort.QuarryPort),
            [FakePort.FoundryPort] = new FakePort(FakePort.FoundryPort)
        };
        public string? Commodity { get; set; } = Item;
        public double? Distance { get; set; } = 12;
        public PortBindSurvey? Survey { get; set; }
        public bool ThrowOnPort { get; set; }
        /// <summary>Runs inside a port read, after the refresh passed its gate (to interleave a stop with it).</summary>
        public Action? OnPort { get; set; }
        public List<string> Calls { get; } = [];
        public List<bool> OnServerScene { get; } = [];

        private void Call(string what)
        {
            Calls.Add(what);
            OnServerScene.Add(server.Scene.IsCurrentThreadDCS());
        }

        public string? CommodityDefinitionId(Session session) { Call("commodity"); return Commodity; }

        public IPortInventory? PortFor(Session session, string portKey)
        {
            Call("port " + portKey);
            OnPort?.Invoke();
            if (ThrowOnPort) throw new InvalidOperationException("native");
            return Ports.GetValueOrDefault(portKey);
        }

        public StationPresence? MeasurePresence(Session session, string portKey)
        {
            Call("presence " + portKey);
            return Distance is { } meters ? new StationPresence(portKey, meters) : null;
        }

        public PortBindSurvey? SurveyBindCandidates(Session session, WorldExchange exchange)
        {
            Call("survey");
            return Survey;
        }
    }

    // ---- production default -----------------------------------------------------------------------------------------

    [Fact]
    public void TheFallbackProviderIsUnavailableAndBothBuildsSelectTheRetailProviderBehindTheHostGates()
    {
        Assert.False(ExchangeHost.FallbackProvider.IsAvailable);
        Assert.IsType<UnavailableExchangePortProvider>(ExchangeHost.FallbackProvider);
        Assert.Null(ExchangeHost.ForProvider(ExchangeHost.FallbackProvider, log.Add));
        provider.IsAvailable = false;
        Assert.Null(ExchangeHost.ForProvider(provider, log.Add));
        provider.IsAvailable = true;
        Assert.NotNull(ExchangeHost.ForProvider(provider, log.Add));

        // Its members fail closed even if something reached them.
        var stub = UnavailableExchangePortProvider.Instance;
        Assert.Null(stub.CommodityDefinitionId(server));
        Assert.Null(stub.PortFor(server, FakePort.QuarryPort));
        Assert.Null(stub.MeasurePresence(server, FakePort.QuarryPort));
        Assert.Null(stub.SurveyBindCandidates(server, Bound()));

        // v0.2.0: LifecyclePlugin starts from the fallback and the retail reader's partial (ExchangePortNative.cs, in the
        // Player source list) swaps in the retail provider. The host's gates (world opt-in, IFExchangeTrading, the
        // untested-build pause) decide whether anything is read or submitted, not the provider.
        var root = Repo();
        var plugin = Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin");
        var lifecycle = File.ReadAllText(Path.Combine(plugin, "LifecyclePlugin.LedgerPanel.cs"));
        Assert.Contains("var provider = ExchangeHost.FallbackProvider;", lifecycle);
        Assert.Contains("SelectRetailExchangeProvider(ref provider);", lifecycle);
        Assert.Contains("ExchangeHost.ForProvider(provider, Log)", lifecycle);
        Assert.Contains("partial void SelectRetailExchangeProvider(ref IExchangePortProvider provider);", lifecycle);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(lifecycle, @"ExchangeHost\.ForProvider\("));
        Assert.DoesNotContain("RetailExchangePortProvider", lifecycle);
        var native = File.ReadAllText(Path.Combine(plugin, "ExchangePortNative.cs"));
        Assert.Contains("partial void SelectRetailExchangeProvider(ref IExchangePortProvider provider) => provider = RetailExchangePortProvider.Instance;", native);
        var selectors = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => File.ReadAllText(f).Contains("RetailExchangePortProvider.Instance", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f)).Order().ToArray();
        Assert.Equal(["ExchangePortNative.cs", "LifecyclePlugin.LedgerPanel.Dev.cs"], selectors);
        var sources = File.ReadAllText(Path.Combine(plugin, "PluginSources.props"));
        var devGroupStart = sources.IndexOf("<ItemGroup Condition=\"'$(Configuration)' == 'Dev'\">", StringComparison.Ordinal);
        Assert.True(devGroupStart > 0, "PluginSources.props has its Dev-only item group.");
        Assert.Contains("<Compile Include=\"$(IFPluginDir)ExchangePortNative.cs\" />", sources[..devGroupStart]);
        Assert.DoesNotContain("ExchangePortNative", sources[devGroupStart..]);
        Assert.DoesNotContain("$(IFPluginDir)LifecyclePlugin.LedgerPanel.Dev.cs", sources[..devGroupStart]);
        Assert.Contains("<Compile Include=\"$(IFPluginDir)LifecyclePlugin.LedgerPanel.Dev.cs\" />", sources[devGroupStart..]);
        var hostSource = File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin", "ExchangeHost.cs"));
        Assert.Contains("FallbackProvider => UnavailableExchangePortProvider.Instance;", hostSource);
        // The default opt-in is off, so the available host refuses until the player turns IFExchangeTrading on.
        Assert.False(PlayerSettings.Defaults.IFExchangeTrading);
    }

    [Fact]
    public void TheDefaultGatesAreTheOptInAndTheUntestedBuildPause()
    {
        PlayerDiagnostics.Settings = settings with { IFExchangeTrading = false };
        var host = new ExchangeHost(provider, log.Add, wake: () => wakes++);
        var done = new Completions<StationTradeResult>(server);
        host.Submit(Confirm(Order("quarry", TradeSide.Buy, 5, 0)), () => true, done.Add);
        Pump();
        Assert.Equal(LedgerCommandRefusal.NotReady, done.Single.Refusal);
        Assert.Empty(host.CapturePorts(State.Capture().Ledger!, State.SessionGeneration));
        Assert.Empty(provider.Calls);

        PlayerDiagnostics.Settings = settings with { IFExchangeTrading = true };
        var accepted = new Completions<StationTradeResult>(server);
        host.Submit(Confirm(Order("quarry", TradeSide.Buy, 5, 0)), () => true, accepted.Add);
        Pump();
        Assert.True(accepted.Single.Accepted, accepted.Single.Error);
    }

    // ---- trades -----------------------------------------------------------------------------------------------------

    [Fact]
    public void ABuyRunsOnTheServerSceneWithThePanelsGenerationAndRevisionAndRefreshesThePortFirst()
    {
        var host = Host();
        var before = State.Capture();
        var order = Order("quarry", TradeSide.Buy, 5, 0);
        var done = new Completions<StationTradeResult>(server);
        host.Submit(Confirm(order), () => true, done.Add);

        // Nothing runs off the queue: the engine queue first, then exactly one server-scene continuation.
        Assert.Empty(done.Results);
        engine.UpdateQueue.Drain();
        Assert.Empty(done.Results);
        Assert.Equal(1, server.Scene.Pending);
        Assert.Same(before, State.Capture());
        server.Scene.Pump();

        var result = done.Single;
        Assert.True(result.Accepted, result.Error);
        Assert.False(result.Replayed);
        Assert.True(result.NativeInvoked);
        Assert.Equal([true], done.OnServerScene); // completed on the server scene, after the publish
        Assert.Equal(before.Revision + 1, State.Capture().Revision);
        Assert.Equal(5m, provider.Ports[FakePort.QuarryPort].Units);
        Assert.Equal(1, provider.Ports[FakePort.QuarryPort].Applies);
        Assert.Equal(order.OrderId, result.Receipt!.Order.OrderId);
        Assert.All(provider.OnServerScene, Assert.True);
        Assert.Equal(0, wakes); // a trade changes nothing the tick's gate cannot see

        // The port facts were refreshed before completion: the panel's next read already shows the bought units.
        var observed = host.CapturePorts(State.Capture().Ledger!, State.SessionGeneration);
        var quarry = Assert.Single(observed, o => o.StationId == "quarry");
        Assert.Equal(5m, quarry.Observation.Amount(Item));
        Assert.Equal(12, quarry.DistanceMeters);

        // An identical retry after a lost response replays the receipt with no port I/O, at the later revision.
        var applies = provider.Ports[FakePort.QuarryPort].Applies;
        var retry = new Completions<StationTradeResult>(server);
        host.Submit(Confirm(order), () => true, retry.Add);
        Pump();
        Assert.True(retry.Single.Replayed);
        Assert.Equal(applies, provider.Ports[FakePort.QuarryPort].Applies);
    }

    [Fact]
    public void ASellTakesTheUnitsOutOfThePortAtTheBid()
    {
        provider.Ports[FakePort.FoundryPort].With((Item, 8m));
        var host = Host();
        var credits = State.Capture().Ledger!.State.Credits;
        var done = new Completions<StationTradeResult>(server);
        host.Submit(Confirm(Order("foundry", TradeSide.Sell, 5, 8)), () => true, done.Add);
        Pump();
        Assert.True(done.Single.Accepted, done.Single.Error);
        Assert.Equal(3m, provider.Ports[FakePort.FoundryPort].Units);
        Assert.Equal(credits + done.Single.Receipt!.Total, State.Capture().Ledger!.State.Credits);
        Assert.Equal(0, wakes);
    }

    [Fact]
    public void AMissingPortPresenceOrThrowingProviderRefusesBeforeAnyEffect()
    {
        var host = Host();
        provider.Distance = null;
        var before = State.Capture();
        var done = new Completions<StationTradeResult>(server);
        host.Submit(Confirm(Order("quarry", TradeSide.Buy, 5, 0)), () => true, done.Add);
        Pump();
        Assert.Equal(LedgerCommandRefusal.PresenceUnknown, done.Single.Refusal);
        Assert.Same(before, State.Capture());

        provider.Distance = 12;
        provider.ThrowOnPort = true;
        var thrown = new Completions<StationTradeResult>(server);
        host.Submit(Confirm(Order("quarry", TradeSide.Buy, 5, 0)), () => true, thrown.Add);
        Pump();
        Assert.False(thrown.Single.Accepted);
        Assert.Equal(LedgerCommandRefusal.PortUnavailable, thrown.Single.Refusal);
        Assert.False(thrown.Single.NativeInvoked);
        Assert.Same(before, State.Capture());
        Assert.Equal(0, provider.Ports[FakePort.QuarryPort].Applies);
        Assert.Contains(log, line => line.Contains("Exchange port unavailable (InvalidOperationException)"));
    }

    // ---- acknowledge ------------------------------------------------------------------------------------------------

    [Fact]
    public void AcknowledgeResumesTheQuarantinedStationAndWakesTheTickOnlyWhenTheLedgerIsActive()
    {
        var host = Host();
        var port = provider.Ports[FakePort.QuarryPort];
        port.Fault = _ => { port.Move(6); return 6; }; // a partial-looking effect: Uncertain
        var order = Order("quarry", TradeSide.Buy, 5, 0);
        var trade = new Completions<StationTradeResult>(server);
        host.Submit(Confirm(order), () => true, trade.Add);
        Pump();
        Assert.Equal(LedgerSessionMode.Quarantined, State.Mode);
        Assert.Equal(0, wakes);

        var revision = State.Capture().Revision;
        var acknowledgement = new ExchangeAcknowledgement(State.SessionGeneration, revision, "quarry", order.OrderId);
        var done = new Completions<StationAcknowledgeResult>(server);
        host.Acknowledge(acknowledgement, () => true, done.Add);
        engine.UpdateQueue.Drain();
        Assert.Equal(1, server.Scene.Pending);
        server.Scene.Pump();
        var result = done.Single;
        Assert.True(result.Accepted, result.Error);
        Assert.True(result.Resumed);
        Assert.False(result.Replayed);
        Assert.Equal(LedgerSessionMode.Active, State.Mode);
        Assert.Equal(revision + 1, State.Capture().Revision);
        Assert.Equal(1, wakes);
        Assert.Equal([true], done.OnServerScene);
        Assert.DoesNotContain("commodity", provider.Calls);

        // A retry after a lost response is a replay: nothing is published, and the tick is woken again in case the first
        // response (and so its wake) was lost; a wake is idempotent.
        var retry = new Completions<StationAcknowledgeResult>(server);
        host.Acknowledge(acknowledgement, () => true, retry.Add);
        Pump();
        Assert.True(retry.Single.Replayed);
        Assert.True(retry.Single.Resumed);
        Assert.Equal(revision + 1, State.Capture().Revision);
        Assert.Equal(2, wakes);

        // A stale acknowledgement is refused and wakes nothing.
        var stale = new Completions<StationAcknowledgeResult>(server);
        host.Acknowledge(acknowledgement with { OrderId = Guid.NewGuid() }, () => true, stale.Add);
        Pump();
        Assert.False(stale.Single.Accepted);
        Assert.Equal(2, wakes);
    }

    // ---- set up and bind --------------------------------------------------------------------------------------------

    [Fact]
    public void SetUpUsesTheProvidersCommodityAndWakesTheTickExactlyOnce()
    {
        Load(null);
        var host = Host();
        var revision = State.Capture().Revision;
        var done = new Completions<LedgerCommandResult>(server);
        host.SubmitSetUp(new ExchangeSetUpRequest(State.SessionGeneration, revision), () => true, done.Add);
        engine.UpdateQueue.Drain();
        Assert.Equal(0, wakes);
        server.Scene.Pump();
        Assert.True(done.Single.Accepted, done.Single.Error);
        Assert.Equal(Item, State.Capture().Ledger!.Exchange!.ItemDefinitionId);
        Assert.Equal(revision + 1, State.Capture().Revision);
        // ADR-010 amendment 7: the economy clock is anchored at the FrameTime read on the server scene.
        Assert.Equal(688_814_122 / EconomyClock.Default.PeriodMilliseconds, State.Capture().Ledger!.State.Tick);
        Assert.Equal(1, wakes);
        Assert.Equal(["commodity"], provider.Calls.Take(1));
        Assert.All(provider.OnServerScene, Assert.True);

        // A second set-up is refused by the ledger and does not wake the tick.
        var again = new Completions<LedgerCommandResult>(server);
        host.SubmitSetUp(new ExchangeSetUpRequest(State.SessionGeneration, revision + 1), () => true, again.Add);
        Pump();
        Assert.False(again.Single.Accepted);
        Assert.Equal(1, wakes);
    }

    [Fact]
    public void SetUpRefusesWhenTheGameClockCannotBeRead()
    {
        Load(null);
        gameTime.FrameTime = TimeSpan.FromMilliseconds(-1);
        var host = Host();
        var before = State.Capture();
        var done = new Completions<LedgerCommandResult>(server);
        host.SubmitSetUp(new ExchangeSetUpRequest(State.SessionGeneration, before.Revision), () => true, done.Add);
        Pump();
        Assert.Equal(LedgerCommandRefusal.NotReady, done.Single.Refusal);
        Assert.Equal("The game clock could not be read.", done.Single.Error);
        Assert.Same(before, State.Capture());
        Assert.Equal(0, wakes);
    }

    [Fact]
    public void SetUpRefusesWhenTheCommodityCannotBeRead()
    {
        Load(null);
        provider.Commodity = null;
        var host = Host();
        var before = State.Capture();
        var done = new Completions<LedgerCommandResult>(server);
        host.SubmitSetUp(new ExchangeSetUpRequest(State.SessionGeneration, before.Revision), () => true, done.Add);
        Pump();
        Assert.Equal(LedgerCommandRefusal.NotReady, done.Single.Refusal);
        Assert.Same(before, State.Capture());
        Assert.Equal(0, wakes);
    }

    [Fact]
    public void BindTakesAFreshSurveyOnTheServerSceneAndDoesNotWakeTheTick()
    {
        Load(WorldExchange.Create(Item) with { Ports = [new("foundry", FakePort.FoundryPort, 1)] });
        var host = Host();
        var revision = State.Capture().Revision;
        var request = new PortBindRequest(State.SessionGeneration, revision, "quarry", "port-quarry-2", null);

        // The survey the panel saw is not used: at submission the provider reports nothing, so the bind refuses.
        provider.Survey = null;
        var refused = new Completions<PortBindResult>(server);
        host.SubmitBind(request, () => true, refused.Add);
        Pump();
        Assert.False(refused.Single.Accepted);
        Assert.Equal(revision, State.Capture().Revision);

        provider.Survey = ExchangeBindingTests.Survey(ExchangeBindingTests.Candidate("port-quarry-2", (FakePort.FoundryPort, 3_000)));
        var done = new Completions<PortBindResult>(server);
        host.SubmitBind(request, () => true, done.Add);
        Pump();
        Assert.True(done.Single.Accepted, done.Single.Error);
        Assert.Contains(new PortBinding("quarry", "port-quarry-2", revision + 1), State.Capture().Ledger!.Exchange!.Ports);
        Assert.Equal(0, wakes);
        Assert.Equal(2, provider.Calls.Count(call => call == "survey"));
        Assert.All(provider.OnServerScene, Assert.True);
    }

    [Fact]
    public void TheFirstBindSetsUpOnTheServerSceneAndWakesTheTickOnce()
    {
        Load(null);
        var host = Host();
        var revision = State.Capture().Revision;
        provider.Survey = ExchangeBindingTests.Survey(ExchangeBindingTests.Candidate("port-quarry-2"));
        var request = new PortBindRequest(State.SessionGeneration, revision, "quarry", "port-quarry-2", null);

        var done = new Completions<PortBindResult>(server);
        host.SubmitBind(request, () => true, done.Add);
        Pump();
        Assert.True(done.Single.Accepted, done.Single.Error);
        Assert.True(done.Single.SetUp);
        Assert.Equal(revision + 1, State.Capture().Revision);
        Assert.Equal(Item, State.Capture().Ledger!.Exchange!.ItemDefinitionId);
        Assert.Equal(688_814_122 / EconomyClock.Default.PeriodMilliseconds, State.Capture().Ledger!.State.Tick);
        Assert.Equal(1, wakes);
        Assert.Contains("survey", provider.Calls); // surveyed before any Exchange existed

        // The repeat is stale: nothing published, no second wake.
        var again = new Completions<PortBindResult>(server);
        host.SubmitBind(request, () => true, again.Add);
        Pump();
        Assert.False(again.Single.Accepted);
        Assert.Equal(revision + 1, State.Capture().Revision);
        Assert.Equal(1, wakes);
    }

    [Fact]
    public void AFirstBindWithAnUnreadableClockSetsNothingUp()
    {
        Load(null);
        gameTime.FrameTime = TimeSpan.FromMilliseconds(-1);
        var host = Host();
        var before = State.Capture();
        var done = new Completions<PortBindResult>(server);
        host.SubmitBind(new(State.SessionGeneration, before.Revision, "quarry", "port-quarry-2", null), () => true, done.Add);
        Pump();
        Assert.Equal(LedgerCommandRefusal.NotReady, done.Single.Refusal);
        Assert.Equal("The game clock could not be read.", done.Single.Error);
        Assert.Same(before, State.Capture());
        Assert.Equal(0, wakes);
    }

    // ---- gates ------------------------------------------------------------------------------------------------------

    public static TheoryData<string, string> GateCases()
    {
        var data = new TheoryData<string, string>();
        foreach (var command in new[] { "trade", "acknowledge", "setup", "bind" })
            foreach (var gate in new[] { "optOut", "maySubmit", "untested", "unavailable" })
                data.Add(command, gate);
        return data;
    }

    [Theory]
    [MemberData(nameof(GateCases))]
    public void EveryCommandRefusesOnTheEngineQueueWhileAGateIsClosed(string command, string gate)
    {
        if (command == "setup") Load(null);
        var host = Host();
        var mayMay = true;
        switch (gate)
        {
            case "optOut": trading = false; break;
            case "maySubmit": mayMay = false; break;
            case "untested": paused = true; break;
            case "unavailable": provider.IsAvailable = false; break;
        }
        var before = State.Capture();
        var refusal = Submit(host, command, () => mayMay);
        engine.UpdateQueue.Drain();
        Assert.Equal(0, server.Scene.Pending); // never reaches the server scene
        Assert.Equal(gate == "untested" ? LedgerCommandRefusal.UntestedGameBuild : LedgerCommandRefusal.NotReady, refusal());
        Assert.Same(before, State.Capture());
        Assert.Empty(provider.Calls);
        Assert.Equal(0, wakes);
        Assert.False(host.IsTradingAvailable && gate == "unavailable");
    }

    [Theory]
    [MemberData(nameof(GateCases))]
    public void AGateThatClosesBeforeTheServerSceneRunsStillRefuses(string command, string gate)
    {
        if (command == "setup") Load(null);
        var host = Host();
        var mayMay = true;
        var before = State.Capture();
        var refusal = Submit(host, command, () => mayMay);
        engine.UpdateQueue.Drain();
        Assert.Equal(1, server.Scene.Pending);
        switch (gate)
        {
            case "optOut": trading = false; break;
            case "maySubmit": mayMay = false; break;
            case "untested": paused = true; break;
            case "unavailable": provider.IsAvailable = false; break;
        }
        server.Scene.Pump();
        Assert.Equal(gate == "untested" ? LedgerCommandRefusal.UntestedGameBuild : LedgerCommandRefusal.NotReady, refusal());
        Assert.Same(before, State.Capture());
        Assert.Empty(provider.Calls);
        Assert.Equal(0, wakes);
    }

    // Submits one command of each kind at the current revision; returns a reader for its single refusal.
    private Func<LedgerCommandRefusal> Submit(ExchangeHost host, string command, Func<bool> maySubmit)
    {
        var generation = State.SessionGeneration;
        var revision = State.Capture().Revision;
        switch (command)
        {
            case "trade":
                var trade = new Completions<StationTradeResult>(server);
                host.Submit(Confirm(Order("quarry", TradeSide.Buy, 5, 0)), maySubmit, trade.Add);
                return () => trade.Single.Refusal;
            case "acknowledge":
                var ack = new Completions<StationAcknowledgeResult>(server);
                host.Acknowledge(new(generation, revision, "quarry", Guid.NewGuid()), maySubmit, ack.Add);
                return () => ack.Single.Refusal;
            case "setup":
                var setUp = new Completions<LedgerCommandResult>(server);
                host.SubmitSetUp(new(generation, revision), maySubmit, setUp.Add);
                return () => setUp.Single.Refusal;
            default:
                var bind = new Completions<PortBindResult>(server);
                host.SubmitBind(new(generation, revision, "quarry", "port-quarry-2", FakePort.QuarryPort), maySubmit, bind.Add);
                return () => bind.Single.Refusal;
        }
    }

    // ---- generation, scene and dispatch -----------------------------------------------------------------------------

    [Fact]
    public void AStaleGenerationIsRefusedOnTheEngineQueue()
    {
        var host = Host();
        var done = new Completions<StationTradeResult>(server);
        host.Submit(new ExchangeConfirmation(Guid.NewGuid(), Order("quarry", TradeSide.Buy, 5, 0)), () => true, done.Add);
        engine.UpdateQueue.Drain();
        Assert.Equal(0, server.Scene.Pending);
        Assert.Equal(LedgerCommandRefusal.StaleSessionGeneration, done.Single.Refusal);
        Assert.Empty(provider.Calls);
    }

    [Fact]
    public void AGenerationThatEndsMidFlightIsRefusedWithoutAnyPortEffect()
    {
        var host = Host();
        var before = State.Capture();
        var state = State;
        var done = new Completions<StationTradeResult>(server);
        host.Submit(Confirm(Order("quarry", TradeSide.Buy, 5, 0)), () => true, done.Add);
        engine.UpdateQueue.Drain();
        Assert.Equal(1, server.Scene.Pending);
        // The world unloads between the engine queue and the server scene: the ledger session ends.
        ledger.BeforeUnload();
        server.Scene.Pump();
        Assert.Equal(LedgerCommandRefusal.StaleSessionGeneration, done.Single.Refusal);
        Assert.Same(before, state.Capture());
        Assert.Equal(0, provider.Ports[FakePort.QuarryPort].Applies);
    }

    [Fact]
    public void AReloadMidFlightIsRefusedAgainstTheNewSession()
    {
        var host = Host();
        var oldState = State;
        var before = oldState.Capture();
        var done = new Completions<LedgerCommandResult>(server);
        host.SubmitSetUp(new ExchangeSetUpRequest(oldState.SessionGeneration, before.Revision), () => true, done.Add);
        Load(null); // a new component and generation on the same server session before the engine queue runs
        Pump();
        Assert.Equal(LedgerCommandRefusal.StaleSessionGeneration, done.Single.Refusal);
        Assert.Null(State.Capture().Ledger!.Exchange);
        Assert.Equal(0, wakes);
    }

    [Fact]
    public void AnUnloadingServerOrAContinuationOffTheServerSceneIsRefused()
    {
        var host = Host();
        var before = State.Capture();
        var offScene = new Completions<StationTradeResult>(server);
        host.Submit(Confirm(Order("quarry", TradeSide.Buy, 5, 0)), () => true, offScene.Add);
        engine.UpdateQueue.Drain();
        server.Scene.PumpUnsynchronized();
        Assert.Equal(LedgerCommandRefusal.NotReady, offScene.Single.Refusal);

        var unloading = new Completions<StationTradeResult>(server);
        host.Submit(Confirm(Order("quarry", TradeSide.Buy, 5, 0)), () => true, unloading.Add);
        engine.UpdateQueue.Drain();
        server.IsUnloading = true;
        server.Scene.Pump();
        server.IsUnloading = false;
        Assert.Equal(LedgerCommandRefusal.StaleSessionGeneration, unloading.Single.Refusal);
        Assert.Same(before, State.Capture());
        Assert.Empty(provider.Calls);
    }

    [Fact]
    public void ADispatchThatCannotBeQueuedCompletesOnceWithAnUnknownOutcome()
    {
        var host = Host();
        VRageCore.HasValue = false;
        var done = new Completions<StationTradeResult>(server);
        host.Submit(Confirm(Order("quarry", TradeSide.Buy, 5, 0)), () => true, done.Add);
        Assert.Equal([null], done.Results);
        VRageCore.HasValue = true;
        Pump();
        Assert.Single(done.Results);
    }

    [Fact]
    public void MultiplayerIsRefusedBeforeTheServerScene()
    {
        var host = Host();
        GameFeatureConfig.MultiplayerEnabled = true;
        try
        {
            var done = new Completions<StationTradeResult>(server);
            host.Submit(Confirm(Order("quarry", TradeSide.Buy, 5, 0)), () => true, done.Add);
            engine.UpdateQueue.Drain();
            Assert.Equal(0, server.Scene.Pending);
            Assert.Equal(LedgerCommandRefusal.MultiplayerUnsupported, done.Single.Refusal);
        }
        finally { GameFeatureConfig.MultiplayerEnabled = false; }
    }

    // ---- reads ------------------------------------------------------------------------------------------------------

    [Fact]
    public void PortFactsComeOnlyFromOneServerSceneRefreshForTheSameGenerationAndBindings()
    {
        provider.Ports[FakePort.QuarryPort].With((Item, 7m));
        var host = Host();
        var snapshot = State.Capture().Ledger!;
        var generation = State.SessionGeneration;

        // The first read has nothing measured yet and queues exactly one refresh, however often it is asked.
        Assert.Empty(host.CapturePorts(snapshot, generation));
        Assert.Empty(host.CapturePorts(snapshot, generation));
        Assert.Equal(1, server.Scene.Pending);
        Assert.Empty(provider.Calls); // nothing native on the engine queue
        server.Scene.Pump();
        Assert.All(provider.OnServerScene, Assert.True);

        var observed = host.CapturePorts(snapshot, generation);
        Assert.Equal(["quarry", "foundry"], observed.Select(o => o.StationId));
        Assert.Equal(7m, observed[0].Observation.Amount(Item));
        Assert.Equal(1, server.Scene.Pending); // the next refresh, for the next panel tick
        server.Scene.Pump();

        // Another generation, other bindings, the opt-in off or the build paused: nothing.
        Assert.Empty(host.CapturePorts(snapshot, Guid.NewGuid()));
        Assert.Empty(host.CapturePorts(snapshot with { Exchange = snapshot.Exchange! with { Ports = [snapshot.Exchange.Ports[0]] } }, generation));
        server.Scene.Pump();
        trading = false;
        Assert.Empty(host.CapturePorts(snapshot, generation));
        trading = true;
        paused = true;
        Assert.Empty(host.CapturePorts(snapshot, generation));
        Assert.Null(host.CaptureBindCandidates(snapshot, generation));
        Assert.Equal(0, server.Scene.Pending);
    }

    [Theory]
    [InlineData("optOut")]
    [InlineData("untested")]
    public void TurningTradingOffDropsThePortFactsAndTurningItBackOnShowsOnlyFreshOnes(string gate)
    {
        provider.Ports[FakePort.QuarryPort].With((Item, 7m));
        provider.Survey = ExchangeBindingTests.Survey(ExchangeBindingTests.Candidate("port-quarry-2"));
        var host = Host();
        host.SetBindViewOpen(true);
        var snapshot = State.Capture().Ledger!;
        var generation = State.SessionGeneration;
        Tick(host);
        now += 1_000;
        Tick(host);
        Assert.Equal(7m, host.CapturePorts(snapshot, generation)[0].Observation.Amount(Item));
        Assert.NotNull(host.CaptureBindCandidates(snapshot, generation));
        server.Scene.Pump();

        // Off: nothing is shown, nothing is queued, nothing is read.
        if (gate == "optOut") trading = false; else paused = true;
        var calls = provider.Calls.Count;
        Assert.Empty(host.CapturePorts(snapshot, generation));
        Assert.Null(host.CaptureBindCandidates(snapshot, generation));
        Assert.Equal(0, server.Scene.Pending);
        Assert.Equal(calls, provider.Calls.Count);

        // The port changes while trading is off. Back on: the old 7 is never shown, only what the next refresh measures.
        provider.Ports[FakePort.QuarryPort] = new FakePort(FakePort.QuarryPort).With((Item, 2m));
        if (gate == "optOut") trading = true; else paused = false;
        Assert.Empty(host.CapturePorts(snapshot, generation));
        Assert.Null(host.CaptureBindCandidates(snapshot, generation));
        server.Scene.Pump();
        var fresh = host.CapturePorts(snapshot, generation);
        Assert.Equal(["quarry", "foundry"], fresh.Select(o => o.StationId));
        Assert.Equal(2m, fresh[0].Observation.Amount(Item));
    }

    [Fact]
    public void ARefreshThatPassedItsGateBeforeAStopNeverRepopulatesTheCaches()
    {
        provider.Ports[FakePort.QuarryPort].With((Item, 7m));
        var host = Host();
        var snapshot = State.Capture().Ledger!;
        var generation = State.SessionGeneration;
        Assert.Empty(host.CapturePorts(snapshot, generation)); // queues the refresh
        Assert.Equal(1, server.Scene.Pending);

        // Inside the refresh, after ReadsAllowed() passed: the player turns trading off (the panel's next tick clears)
        // and straight back on, all before the refresh writes what it measured.
        var interleaved = false;
        provider.OnPort = () =>
        {
            if (interleaved) return;
            interleaved = true;
            trading = false;
            Assert.Empty(host.CapturePorts(snapshot, generation));
            trading = true;
        };
        server.Scene.Pump();
        Assert.True(interleaved);
        provider.OnPort = null;

        // What that refresh measured belongs to the stopped epoch: not shown, and not logged either.
        Assert.Empty(host.CapturePorts(snapshot, generation));
        Assert.DoesNotContain(log, line => line.StartsWith("Exchange ports read:", StringComparison.Ordinal));
        server.Scene.Pump();
        Assert.Equal(7m, host.CapturePorts(snapshot, generation)[0].Observation.Amount(Item));
        Assert.Single(log, line => line == "Exchange ports read: 2 of 2 bound; writers Isolated,Isolated.");
    }

    [Fact]
    public void ThePortSummaryIsLoggedOnChangeAtMostOncePerInterval()
    {
        var host = Host();
        var interval = (long)ExchangeHost.PortSummaryInterval.TotalMilliseconds;
        Assert.Equal(30_000, interval);
        string[] Summaries() => log.Where(line => line.StartsWith("Exchange ports read:", StringComparison.Ordinal)).ToArray();

        // Unchanged reads every second: one line.
        for (var second = 0; second < 90; second++, now += 1_000) Tick(host, askForSurvey: false);
        Assert.Equal(["Exchange ports read: 2 of 2 bound; writers Isolated,Isolated."], Summaries());

        // A port goes missing and comes back inside the interval, then goes missing again: each change waits out the
        // interval and only a state that still holds is logged.
        provider.Ports.Remove(FakePort.FoundryPort, out var foundry);
        Tick(host, askForSurvey: false); // 90 s after the first line: logged at once
        Assert.Equal(2, Summaries().Length);
        now += 1_000;
        provider.Ports[FakePort.FoundryPort] = foundry!;
        for (var second = 0; second < 10; second++, now += 1_000) Tick(host, askForSurvey: false);
        Assert.Equal(2, Summaries().Length); // back to 2 of 2 inside 30 s: held
        for (var second = 0; second < 25; second++, now += 1_000) Tick(host, askForSurvey: false);
        Assert.Equal(["Exchange ports read: 2 of 2 bound; writers Isolated,Isolated.",
            "Exchange ports read: 1 of 2 bound; writers Isolated.",
            "Exchange ports read: 2 of 2 bound; writers Isolated,Isolated."], Summaries());
    }

    [Fact]
    public void ABindSurveyIsMeasuredOnlyAfterThePanelAsksForOne()
    {
        provider.Survey = ExchangeBindingTests.Survey(ExchangeBindingTests.Candidate("port-quarry-2"));
        var host = Host();
        host.SetBindViewOpen(true);
        var snapshot = State.Capture().Ledger!;
        var generation = State.SessionGeneration;
        host.CapturePorts(snapshot, generation);
        server.Scene.Pump();
        Assert.DoesNotContain("survey", provider.Calls);

        Assert.Null(host.CaptureBindCandidates(snapshot, generation));
        server.Scene.Pump();
        Assert.Same(provider.Survey, host.CaptureBindCandidates(snapshot, generation)!.Survey);
        Assert.Null(host.CaptureBindCandidates(snapshot, Guid.NewGuid()));
        Assert.Single(provider.Calls, call => call == "survey");
    }

    // ---- survey cadence (W2 item 10: one survey costs 5 to 9 ms next to a 4,150-block base) ---------------------

    private int Surveys => provider.Calls.Count(call => call == "survey");

    /// <summary>One panel tick as LedgerPanel.Compose makes it, then the server scene runs the refresh it queued.</summary>
    private PortBindSurveyRead? Tick(ExchangeHost host, bool askForSurvey = true)
    {
        var snapshot = State.Capture().Ledger!;
        host.CapturePorts(snapshot, State.SessionGeneration);
        var read = askForSurvey ? host.CaptureBindCandidates(snapshot, State.SessionGeneration) : null;
        server.Scene.Pump();
        return read;
    }

    [Fact]
    public void ARemovedCrateLeavesTheCardAfterASecondMeasurementOfUnchangedFacts()
    {
        var removed = ExchangeBindingTests.Candidate("port-quarry-2") with { DistanceMeters = 5 };
        var other = ExchangeBindingTests.Candidate("port-quarry-3") with { DistanceMeters = 9 };
        provider.Survey = ExchangeBindingTests.Survey(removed, other);
        Load(WorldExchange.Create(Item)); // no port yet
        var host = Host();
        host.SetBindViewOpen(true);
        var model = new ExchangeBindModel(() => now);
        PortBindSurvey? previous = null;
        // As LedgerPanel composes: the host's read, keeping the previous survey object while the facts are unchanged.
        void Compose()
        {
            var read = Tick(host)?.Reusing(previous);
            previous = read?.Survey;
            model.Apply(new(State.Capture().Ledger, State.SessionGeneration, read, true, true, LedgerCommandRefusal.None));
            now += 1_000;
        }

        Compose();
        Compose();
        Assert.Equal("port-quarry-2", model.Card!.PortKey);

        provider.Survey = ExchangeBindingTests.Survey(other);
        host.RequestBindSurvey();
        Compose();
        Compose();
        var first = previous;
        Assert.Equal("port-quarry-2", model.Card!.PortKey); // one measurement without it
        Assert.Contains("Waiting for the next one.", model.CardText);

        host.RequestBindSurvey(); // "Refresh list", standing still: the same facts
        Compose();
        Compose();
        Assert.Same(first, previous);
        Assert.Equal("port-quarry-3", model.Card!.PortKey);
        Assert.StartsWith("Cargo port-quarry-2 can no longer be picked.", model.Status);
    }

    [Fact]
    public void NoSurveyRunsWhileTheBindViewIsClosed()
    {
        provider.Survey = ExchangeBindingTests.Survey(ExchangeBindingTests.Candidate("port-quarry-2"));
        var host = Host();

        // A loaded world with the opt-in on and the panel composing every second, but the view never opened.
        for (var second = 0; second < 30; second++, now += 1_000) Assert.Null(Tick(host));
        Assert.Equal(0, Surveys);
        // The bound ports are still read every refresh: two key resolves, not a scan.
        Assert.Equal(30, provider.Calls.Count(call => call == "port " + FakePort.QuarryPort));

        // Opened and closed again before its refresh ran: nothing measured.
        host.SetBindViewOpen(true);
        var snapshot = State.Capture().Ledger!;
        host.CaptureBindCandidates(snapshot, State.SessionGeneration);
        host.SetBindViewOpen(false);
        server.Scene.Pump();
        Assert.Equal(0, Surveys);

        // A refresh request while closed is ignored.
        host.RequestBindSurvey();
        for (var second = 0; second < 10; second++, now += 1_000) Assert.Null(Tick(host));
        Assert.Equal(0, Surveys);

        // Open: one survey. Closed: nothing more, and the last one is not shown after a reopen.
        host.SetBindViewOpen(true);
        Tick(host);
        now += 1_000;
        Assert.NotNull(Tick(host));
        Assert.Equal(1, Surveys);
        host.SetBindViewOpen(false);
        for (var second = 0; second < 30; second++, now += 1_000) Assert.Null(Tick(host));
        Assert.Equal(1, Surveys);
        host.SetBindViewOpen(true);
        Assert.Null(host.CaptureBindCandidates(snapshot, State.SessionGeneration)); // pending: the old one is gone
        Assert.All(provider.OnServerScene, Assert.True);
    }

    [Fact]
    public void WhileTheViewIsOpenSurveysAreThrottledAndTheLastOneIsShownWithItsAge()
    {
        provider.Survey = ExchangeBindingTests.Survey(ExchangeBindingTests.Candidate("port-quarry-2"));
        var host = Host();
        host.SetBindViewOpen(true);
        var interval = (long)ExchangeHost.SurveyInterval.TotalMilliseconds;
        Assert.Equal(5_000, interval);

        var ages = new List<int?>();
        for (var second = 0; second < 21; second++, now += 1_000) ages.Add(Tick(host)?.AgeSeconds);
        // Measured at 0, 5, 10, 15 and 20 s: one per interval, against 21 panel refreshes.
        Assert.Equal(5, Surveys);
        Assert.Equal([null, 1, 2, 3, 4, 5, 1, 2, 3, 4, 5, 1, 2, 3, 4, 5, 1, 2, 3, 4, 5], ages);
        Assert.Equal(21, provider.Calls.Count(call => call == "port " + FakePort.QuarryPort));

        // The panel stops asking (a missed close): surveys stop once the last ask is SurveyWantedFor old.
        for (var second = 0; second < 30; second++, now += 1_000) Tick(host, askForSurvey: false);
        Assert.Equal(5, Surveys);
        Assert.All(provider.OnServerScene, Assert.True);
    }

    [Fact]
    public void OpeningTheViewOrPressingRefreshMeasuresOneAtOnce()
    {
        provider.Survey = ExchangeBindingTests.Survey(ExchangeBindingTests.Candidate("port-quarry-2"));
        var host = Host();
        host.SetBindViewOpen(true);
        Tick(host);
        Assert.Equal(1, Surveys);
        now += 1_000;
        Assert.Equal(1, Tick(host)!.AgeSeconds);
        Assert.Equal(1, Surveys);

        // Refresh: the next refresh measures one, inside the interval.
        now += 1_000;
        host.RequestBindSurvey();
        Tick(host);
        Assert.Equal(2, Surveys);
        now += 1_000;
        Assert.Equal(1, Tick(host)!.AgeSeconds);
        Assert.Equal(2, Surveys);
        // A second request is one more survey, not one per tick.
        host.RequestBindSurvey();
        host.RequestBindSurvey();
        now += 1_000;
        Tick(host);
        now += 1_000;
        Tick(host);
        Assert.Equal(3, Surveys);

        // Reopening: one at once, even inside the interval.
        host.SetBindViewOpen(false);
        host.SetBindViewOpen(true);
        now += 1_000;
        Assert.Null(Tick(host));
        Assert.Equal(4, Surveys);
        now += 1_000;
        Assert.Equal(1, Tick(host)!.AgeSeconds);
        Assert.Equal(4, Surveys);
        Assert.All(provider.OnServerScene, Assert.True);
    }

    [Fact]
    public void ABindMeasuresOneFreshSurveyAndTheRefreshAfterItAddsNone()
    {
        provider.Survey = ExchangeBindingTests.Survey(ExchangeBindingTests.Candidate("port-quarry-2"));
        var host = Host();
        host.SetBindViewOpen(true);
        Tick(host);
        Assert.Equal(1, Surveys);
        now += 1_000;
        var done = new Completions<PortBindResult>(server);
        host.SubmitBind(new(State.SessionGeneration, State.Capture().Revision, "quarry", "port-quarry-2", FakePort.QuarryPort),
            () => true, done.Add);
        Pump();
        Assert.NotNull(done.Single);
        Assert.Equal(2, Surveys); // the Bind's own, on the server scene; no second scan in the same continuation
        Assert.All(provider.OnServerScene, Assert.True);
    }

    private static string Repo()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "IndustrialFrontier.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
