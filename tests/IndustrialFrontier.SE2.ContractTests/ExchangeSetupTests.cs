using System.Text;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// R01 N1a: SetUpExchange, BindPort and SetExchangePaused (LedgerSessionState.Exchange.cs). Every refusal leaves the
/// published snapshot unchanged (the same object), and the codec refuses a receipt whose PortKey is not its station's
/// binding at the receipt's revision.
/// </summary>
public sealed class ExchangeSetupTests
{
    private const string Item = FakePort.Item;
    private const string NewKey = "port-quarry-2";

    private static LedgerSessionState Session(WorldLedger ledger, Func<bool>? paused = null,
        LedgerAuthorityEnvironment environment = LedgerAuthorityEnvironment.SinglePlayer)
    {
        var session = new LedgerSessionState(true, WorldLedgerCodec.MaxPayloadBytes, () => environment) { CommandsPaused = paused };
        session.Init(Encoding.UTF8.GetString(WorldLedgerCodec.Encode(ledger)));
        session.MarkReady();
        return session;
    }

    private static WorldExchange Exchange(params PortBinding[] ports) => WorldExchange.Create(Item) with { Ports = ports };

    private static LedgerSessionState Active(WorldExchange? exchange, long revision = 3)
    {
        var session = Session(WorldLedger.Create(revision, FrontierState.Fixture(), exchange: exchange));
        Assert.Equal(LedgerSessionMode.Active, session.Mode);
        return session;
    }

    private static LedgerCommandContext Context(LedgerSessionState session, long? revision = null, LedgerCaller? caller = null) =>
        new(caller ?? LedgerCaller.AuthenticatedServer, session.SessionGeneration, revision ?? session.Capture().Revision);

    // A fact set that passes every check for a first bind with no other station bound. other: the distance to the port
    // bound to otherKey (no entry when null); currentKey: the current port the host measured for a rebind.
    private static PortBindFacts Good(string key = FakePort.QuarryPort, double? other = null,
        CurrentPortState current = CurrentPortState.Empty, string otherKey = FakePort.FoundryPort,
        string currentKey = FakePort.QuarryPort) =>
        new(key, true, PortWriters.Isolated, 12.5,
            other is null ? null : new Dictionary<string, double?> { [otherKey] = other }, currentKey, current);

    private static PortBindFacts WithOther(PortBindFacts facts, double? meters, string otherKey = FakePort.FoundryPort) =>
        facts with { OtherPortDistances = new Dictionary<string, double?> { [otherKey] = meters } };

    private static void Unchanged(LedgerSessionState session, LedgerSnapshot before, LedgerCommandResult result,
        LedgerCommandRefusal expected)
    {
        Assert.Equal(expected, result.Refusal);
        Assert.False(result.Accepted);
        Assert.Same(before, session.Capture());
        Assert.Same(before, result.Snapshot);
        Assert.Null(result.Receipt);
    }

    // ---- SetUpExchange --------------------------------------------------------------------------------------

    [Fact]
    public void SetUpExchangePublishesAFreshExchangeAtTheNextRevision()
    {
        var session = Active(null);
        var result = session.SetUpExchange(Context(session), Item, 0);
        Assert.True(result.Accepted, result.Error);
        var ledger = session.Capture().Ledger!;
        Assert.Equal(4, ledger.Revision);
        Assert.Equal(WorldExchange.Create(Item) with { Ports = ledger.Exchange!.Ports }, ledger.Exchange);
        Assert.Empty(ledger.Exchange.Ports);
        Assert.Null(ledger.Exchange.Receipts);
        Assert.False(ledger.Exchange.Paused);
        // It round-trips through the codec as written.
        Assert.Equal(WorldLedgerDecodeStatus.Valid, WorldLedgerCodec.Decode(session.Capture().Payload!.Value.ToArray()).Status);
    }

    [Fact]
    public void SetUpExchangeRefusesASecondSetUpAndAnInvalidItemWithoutChange()
    {
        var set = Active(Exchange());
        var before = set.Capture();
        Unchanged(set, before, set.SetUpExchange(Context(set), Item, 0), LedgerCommandRefusal.ExchangeAlreadySetUp);
        Unchanged(set, before, set.SetUpExchange(Context(set), FakePort.Other, 0), LedgerCommandRefusal.ExchangeAlreadySetUp);

        var fresh = Active(null);
        var none = fresh.Capture();
        foreach (var item in new[] { null!, "", "not-a-guid", Guid.Empty.ToString("D"), Item.ToUpperInvariant(), "{" + Item + "}" })
            Unchanged(fresh, none, fresh.SetUpExchange(Context(fresh), item, 0), LedgerCommandRefusal.DomainRejected);
    }

    // ---- SetExchangePaused ----------------------------------------------------------------------------------

    [Fact]
    public void SetExchangePausedTogglesAtTheNextRevisionAndASameValueIsANoOp()
    {
        var session = Active(Exchange());
        var paused = session.SetExchangePaused(Context(session), true);
        Assert.True(paused.Accepted, paused.Error);
        Assert.True(session.Capture().Ledger!.Exchange!.Paused);
        Assert.Equal(4, session.Capture().Revision);

        var before = session.Capture();
        var again = session.SetExchangePaused(Context(session), true);
        Assert.True(again.Accepted);
        Assert.Same(before, session.Capture());
        Assert.Same(before, again.Snapshot);

        Assert.True(session.SetExchangePaused(Context(session), false).Accepted);
        Assert.False(session.Capture().Ledger!.Exchange!.Paused);
        Assert.Equal(5, session.Capture().Revision);
    }

    [Fact]
    public void SetExchangePausedRefusesWithoutAnExchange()
    {
        var session = Active(null);
        var before = session.Capture();
        Unchanged(session, before, session.SetExchangePaused(Context(session), true), LedgerCommandRefusal.ExchangeNotSetUp);
    }

    // ---- BindPort: accepted -----------------------------------------------------------------------------------

    [Fact]
    public void AFirstBindWithNoOtherStationBoundRecordsTheNextRevision()
    {
        var session = Active(Exchange());
        var result = session.BindPort(Context(session), "quarry", FakePort.QuarryPort, Good());
        Assert.True(result.Accepted, result.Error);
        var ledger = session.Capture().Ledger!;
        Assert.Equal(4, ledger.Revision);
        Assert.Equal([new PortBinding("quarry", FakePort.QuarryPort, 4)], ledger.Exchange!.Ports);
    }

    [Theory]
    [InlineData(PortBindFacts.MinPortSeparationMeters)]
    [InlineData(1e7)]
    public void ASecondStationBindsAtLeastTwoKilometresFromTheFirst(double separation)
    {
        var session = Active(Exchange(new PortBinding("quarry", FakePort.QuarryPort, 1)));
        var result = session.BindPort(Context(session), "foundry", FakePort.FoundryPort, Good(FakePort.FoundryPort, separation, otherKey: FakePort.QuarryPort));
        Assert.True(result.Accepted, result.Error);
        Assert.Equal(new PortBinding("foundry", FakePort.FoundryPort, 4), session.Capture().Ledger!.Exchange!.Ports[1]);
    }

    [Fact]
    public void ThePlayerMayBeExactlyFiftyMetresAway()
    {
        var session = Active(Exchange());
        var result = session.BindPort(Context(session), "quarry", FakePort.QuarryPort, Good() with { PlayerDistanceMeters = 50 });
        Assert.True(result.Accepted, result.Error);
    }

    [Theory]
    [InlineData(CurrentPortState.Empty)]
    [InlineData(CurrentPortState.Missing)]
    public void ARebindIsAllowedWhenTheCurrentPortIsEmptyOrMissingAndRecordsTheNewRevision(CurrentPortState state)
    {
        var session = Active(Exchange(new PortBinding("quarry", FakePort.QuarryPort, 1), new PortBinding("foundry", FakePort.FoundryPort, 2)));
        var result = session.BindPort(Context(session), "quarry", NewKey, Good(NewKey, 5_000, state));
        Assert.True(result.Accepted, result.Error);
        var ports = session.Capture().Ledger!.Exchange!.Ports;
        // Replaced in place: one binding per station, the other station untouched.
        Assert.Equal([new PortBinding("quarry", NewKey, 4), new PortBinding("foundry", FakePort.FoundryPort, 2)], ports);
    }

    [Fact]
    public void ARebindOfTheOnlyBoundStationNeedsNoSeparationFact()
    {
        var session = Active(Exchange(new PortBinding("quarry", FakePort.QuarryPort, 1)));
        var result = session.BindPort(Context(session), "quarry", NewKey, Good(NewKey, null, CurrentPortState.Missing));
        Assert.True(result.Accepted, result.Error);
        Assert.Equal([new PortBinding("quarry", NewKey, 4)], session.Capture().Ledger!.Exchange!.Ports);
    }

    [Fact]
    public void BindingIsAllowedWhileTheExchangeIsPaused()
    {
        var session = Active(Exchange() with { Paused = true });
        Assert.True(session.BindPort(Context(session), "quarry", FakePort.QuarryPort, Good()).Accepted);
    }

    // ADR-010 amendment 9: a port that is not Isolated binds (paused); the trade checks isolation itself.
    [Theory]
    [InlineData(PortWriters.Shared)]
    [InlineData(PortWriters.Unknown)]
    public void APortThatIsNotIsolatedBindsAndTheLedgerStoresNothingAboutIt(PortWriters writers)
    {
        var session = Active(Exchange());
        var isolated = Active(Exchange());
        Assert.True(session.BindPort(Context(session), "quarry", FakePort.QuarryPort, Good() with { Writers = writers }).Accepted);
        Assert.True(isolated.BindPort(Context(isolated), "quarry", FakePort.QuarryPort, Good()).Accepted);
        Assert.Equal(isolated.Capture().Ledger!.Exchange!.Ports, session.Capture().Ledger!.Exchange!.Ports);
    }

    // ---- BindPort: every refusal, no change -------------------------------------------------------------------

    public static TheoryData<string, LedgerCommandRefusal> Refusals => new()
    {
        { "not-static", LedgerCommandRefusal.PortNotStatic },
        { "too-far", LedgerCommandRefusal.PortTooFar },
        { "far-away", LedgerCommandRefusal.PortTooFar },
        { "too-close", LedgerCommandRefusal.PortTooClose },
        { "same-place", LedgerCommandRefusal.PortTooClose },
        { "other-missing", LedgerCommandRefusal.OtherPortMissing },
        { "rebind-occupied", LedgerCommandRefusal.PortNotEmpty },
        { "rebind-unknown", LedgerCommandRefusal.PortNotEmpty },
        { "own-key", LedgerCommandRefusal.PortAlreadyBound },
        { "other-station-key", LedgerCommandRefusal.PortAlreadyBound },
        { "no-facts", LedgerCommandRefusal.PortFactsUnknown },
        { "facts-for-another-port", LedgerCommandRefusal.PortFactsUnknown },
        { "player-nan", LedgerCommandRefusal.PortFactsUnknown },
        { "player-negative", LedgerCommandRefusal.PortFactsUnknown },
        { "player-infinite", LedgerCommandRefusal.PortFactsUnknown },
        { "other-nan", LedgerCommandRefusal.PortFactsUnknown },
        { "other-negative", LedgerCommandRefusal.PortFactsUnknown },
        { "rebind-other-current-key", LedgerCommandRefusal.PortFactsUnknown },
        { "rebind-no-current-key", LedgerCommandRefusal.PortFactsUnknown },
        { "other-entry-null", LedgerCommandRefusal.OtherPortMissing },
        { "other-entry-for-another-key", LedgerCommandRefusal.OtherPortMissing },
        { "writers-undefined", LedgerCommandRefusal.PortFactsUnknown },
        { "current-undefined", LedgerCommandRefusal.PortFactsUnknown },
        { "unknown-station", LedgerCommandRefusal.DomainRejected },
        { "empty-key", LedgerCommandRefusal.DomainRejected },
        { "key-with-space", LedgerCommandRefusal.DomainRejected },
        { "key-too-long", LedgerCommandRefusal.DomainRejected },
        { "no-exchange", LedgerCommandRefusal.ExchangeNotSetUp },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void EveryBindRefusalLeavesTheLedgerUnchanged(string name, LedgerCommandRefusal expected)
    {
        // The foundry is bound, so a quarry bind faces the 2 km rule; "rebind-*" rebinds the foundry itself.
        var quarry = FakePort.QuarryPort;
        var exchange = name == "no-exchange" ? null : Exchange(new PortBinding("foundry", FakePort.FoundryPort, 2));
        var session = Active(exchange);
        var rebind = name.StartsWith("rebind-", StringComparison.Ordinal);
        var station = name switch { "unknown-station" => "nowhere", _ when rebind => "foundry", _ => "quarry" };
        var key = name switch
        {
            "own-key" => FakePort.FoundryPort, "other-station-key" => FakePort.FoundryPort, "empty-key" => "",
            "key-with-space" => "port quarry", "key-too-long" => new string('k', StationExchange.MaxKeyLength + 1),
            _ when rebind => NewKey, _ => quarry
        };
        if (name == "own-key") station = "foundry";
        var facts = (rebind ? Good(key, currentKey: FakePort.FoundryPort) : Good(key, 5_000)) switch
        {
            var f when name == "not-static" => f with { IsStatic = false },
            var f when name == "too-far" => f with { PlayerDistanceMeters = 50.000001 },
            var f when name == "far-away" => f with { PlayerDistanceMeters = 1e9 },
            var f when name == "too-close" => WithOther(f, 1_999.999),
            var f when name == "same-place" => WithOther(f, 0),
            var f when name == "other-missing" => f with { OtherPortDistances = null },
            var f when name == "other-entry-null" => WithOther(f, null),
            var f when name == "other-entry-for-another-key" => WithOther(f, 5_000, NewKey),
            var f when name == "rebind-occupied" => f with { CurrentPort = CurrentPortState.Occupied },
            var f when name == "rebind-unknown" => f with { CurrentPort = CurrentPortState.Unknown },
            var f when name == "rebind-other-current-key" => f with { CurrentPortKey = FakePort.QuarryPort },
            var f when name == "rebind-no-current-key" => f with { CurrentPortKey = null },
            var f when name == "facts-for-another-port" => f with { PortKey = NewKey },
            var f when name == "player-nan" => f with { PlayerDistanceMeters = double.NaN },
            var f when name == "player-negative" => f with { PlayerDistanceMeters = -0.5 },
            var f when name == "player-infinite" => f with { PlayerDistanceMeters = double.PositiveInfinity },
            var f when name == "other-nan" => WithOther(f, double.NaN),
            var f when name == "other-negative" => WithOther(f, -1),
            var f when name == "writers-undefined" => f with { Writers = (PortWriters)42 },
            var f when name == "current-undefined" => f with { CurrentPort = (CurrentPortState)42 },
            var f => f
        };
        var before = session.Capture();
        var result = session.BindPort(Context(session), station, key, name == "no-facts" ? null : facts);
        Unchanged(session, before, result, expected);
    }

    [Fact]
    public void AnAlreadyIsolatedStaticNearbyPortIsStillRefusedWhenTheOnlyProblemIsTheRebind()
    {
        // Control for the rebind rule: everything else passes, only the current port's state decides.
        var session = Active(Exchange(new PortBinding("quarry", FakePort.QuarryPort, 1)));
        var before = session.Capture();
        Unchanged(session, before, session.BindPort(Context(session), "quarry", NewKey, Good(NewKey, null, CurrentPortState.Occupied)),
            LedgerCommandRefusal.PortNotEmpty);
        Assert.True(session.BindPort(Context(session), "quarry", NewKey, Good(NewKey, null, CurrentPortState.Empty)).Accepted);
    }

    [Fact]
    public void WithThreeStationsEveryOtherBoundPortMustBeFoundAndTwoKilometresAway()
    {
        var fixture = FrontierState.Fixture();
        var state = fixture with { Stations = [.. fixture.Stations, fixture.Stations[0] with { Id = "depot", Name = "Depot Exchange" }] };
        var exchange = Exchange(new PortBinding("quarry", FakePort.QuarryPort, 1), new PortBinding("foundry", FakePort.FoundryPort, 2));
        var session = Session(WorldLedger.Create(3, state, exchange: exchange));
        var before = session.Capture();
        PortBindFacts Facts(double? toQuarry, double? toFoundry) => new("port-depot", true, PortWriters.Isolated, 10,
            new Dictionary<string, double?> { [FakePort.QuarryPort] = toQuarry, [FakePort.FoundryPort] = toFoundry }, null,
            CurrentPortState.Unknown);
        // One port found far away does not cover another that is missing or too close.
        Unchanged(session, before, session.BindPort(Context(session), "depot", "port-depot", Facts(9_000, null)),
            LedgerCommandRefusal.OtherPortMissing);
        Unchanged(session, before, session.BindPort(Context(session), "depot", "port-depot", Facts(9_000, 1_500)),
            LedgerCommandRefusal.PortTooClose);
        Unchanged(session, before, session.BindPort(Context(session), "depot", "port-depot", Facts(1_500, 9_000)),
            LedgerCommandRefusal.PortTooClose);
        var bound = session.BindPort(Context(session), "depot", "port-depot", Facts(2_000, 9_000));
        Assert.True(bound.Accepted, bound.Error);
        Assert.Equal(new PortBinding("depot", "port-depot", 4), session.Capture().Ledger!.Exchange!.Ports[2]);
    }

    [Fact]
    public void ExchangeCommandsAreRefusedWhileAStationTradesNativeEffectRuns()
    {
        var session = Active(Exchange(new PortBinding("quarry", FakePort.QuarryPort, 1)));
        var revision = session.Capture().Revision;
        var inside = new List<LedgerCommandResult>();
        var port = new FakePort();
        // An engine callback during the trade's port reads reaches the Exchange commands re-entrantly (same thread).
        port.OnObserve = _ =>
        {
            var context = Context(session, revision);
            inside.Add(session.BindPort(context, "foundry", FakePort.FoundryPort,
                Good(FakePort.FoundryPort, 5_000, otherKey: FakePort.QuarryPort)));
            inside.Add(session.SetExchangePaused(context, true));
            inside.Add(session.SetUpExchange(context, Item, 0));
            inside.Add(Wrap(session.BindStationPort(context, "foundry", FakePort.FoundryPort, null,
                ExchangeBindingTests.Survey(ExchangeBindingTests.Candidate(FakePort.FoundryPort, (FakePort.QuarryPort, 5_000))))));
        };
        var order = new StationOrder(StationExchange.NewOrderId(revision, 0x5eed), "quarry", TradeSide.Buy, 5, 500m,
            FakePort.QuarryPort, Item, 0, revision);
        var trade = session.ApplyStationTrade(Context(session), order, new(FakePort.QuarryPort, 10), port);
        Assert.True(trade.Accepted, trade.Error);
        Assert.Equal(8, inside.Count); // two reads, four commands each
        Assert.All(inside, r => Assert.Equal(LedgerCommandRefusal.NativeEffectInProgress, r.Refusal));
        var ledger = session.Capture().Ledger!;
        Assert.Equal(revision + 1, ledger.Revision);
        Assert.False(ledger.Exchange!.Paused);
        Assert.Equal([new PortBinding("quarry", FakePort.QuarryPort, 1)], ledger.Exchange.Ports);
    }

    // ---- The gate: quarantine, untested build, stale revision, authority ------------------------------------------

    public static TheoryData<string> Commands => new() { "setup", "bind", "pause", "bindStation" };

    private static LedgerCommandResult Run(string command, LedgerSessionState session, LedgerCommandContext context) => command switch
    {
        "setup" => session.SetUpExchange(context, Item, 0),
        "bind" => session.BindPort(context, "quarry", FakePort.QuarryPort, Good()),
        // R01 N1 binding: the player's Bind through the bind-time rules keeps the same gate.
        "bindStation" => Wrap(session.BindStationPort(context, "quarry", FakePort.QuarryPort, null,
            ExchangeBindingTests.Survey(ExchangeBindingTests.Candidate(FakePort.QuarryPort)))),
        _ => session.SetExchangePaused(context, true)
    };

    private static LedgerCommandResult Wrap(PortBindResult result)
    {
        Assert.Equal(PortBindRefusal.None, result.BindRefusal);
        if (!result.Accepted) Assert.Null(result.Binding);
        return new(result.Refusal, result.Error, result.Snapshot, null);
    }

    // "setup" needs a world without an Exchange to pass its own check, the others one with an Exchange.
    private static WorldLedger Ledger(string command, long revision = 3, WorldLedgerMode mode = WorldLedgerMode.Active) =>
        WorldLedger.Create(revision, FrontierState.Fixture(), mode: mode, exchange: command == "setup" ? null : Exchange());

    [Theory]
    [MemberData(nameof(Commands))]
    public void EveryExchangeCommandRefusesUnderQuarantine(string command)
    {
        var session = Session(Ledger(command, mode: WorldLedgerMode.Quarantined));
        Assert.Equal(LedgerSessionMode.Quarantined, session.Mode);
        var before = session.Capture();
        Unchanged(session, before, Run(command, session, Context(session)), LedgerCommandRefusal.Quarantined);
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public void EveryExchangeCommandRefusesOnAnUntestedBuildAndRunsOnceAllowed(string command)
    {
        var untested = true;
        var session = Session(Ledger(command), () => untested);
        var before = session.Capture();
        Unchanged(session, before, Run(command, session, Context(session)), LedgerCommandRefusal.UntestedGameBuild);
        untested = false;
        Assert.True(Run(command, session, Context(session)).Accepted);
    }

    // R01 D2 ("unknown means refuse"): with "Allow on untested build" on, CommandsPaused is false but the Exchange pause
    // still refuses every trading command; pausing the Exchange itself stays allowed, and so do other ledger commands.
    [Theory]
    [MemberData(nameof(Commands))]
    public void AllowOnUntestedBuildDoesNotLiftTheExchangePause(string command)
    {
        var untested = true;
        var session = new LedgerSessionState(true, WorldLedgerCodec.MaxPayloadBytes, () => LedgerAuthorityEnvironment.SinglePlayer)
        {
            CommandsPaused = () => false, // the player's override is on
            ExchangePaused = () => untested
        };
        session.Init(Encoding.UTF8.GetString(WorldLedgerCodec.Encode(Ledger(command))));
        session.MarkReady();
        var before = session.Capture();
        if (command == "pause")
        {
            Assert.True(Run(command, session, Context(session)).Accepted);
            return;
        }
        Unchanged(session, before, Run(command, session, Context(session)), LedgerCommandRefusal.UntestedGameBuild);
        var advance = session.Advance(Context(session), 1);
        Assert.True(advance.Accepted, advance.Error); // other ledger commands follow the override
        untested = false;
        Assert.True(Run(command, session, Context(session)).Accepted);
    }

    [Fact]
    public void OnlyATestedBuildLiftsTheExchangePause()
    {
        var tested = GameCompatibilityCheck.Evaluate("0.2.0", "4.0.0.3169", null, new Version(4, 0, 0, 3169));
        Assert.False(tested.ExchangePaused);
        foreach (var running in new Version?[] { new(4, 1, 0, 1), new(4, 0, 0, 3000), null })
        {
            var untested = GameCompatibilityCheck.Evaluate("0.2.0", "4.0.0.3169", null, running);
            Assert.NotEqual(GameCompatibilityState.Tested, untested.State);
            Assert.False(untested.CommandsPaused(allowUntestedBuild: true));
            Assert.True(untested.ExchangePaused);
            Assert.Contains("Frontier Exchange trading stays off on an untested build", untested.Banner(true));
        }
        var root = ExchangeBindingTests.Repo();
        var component = File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin", "LedgerSessionComponent.cs"));
        Assert.Contains("public static bool ExchangePaused => Compatibility.ExchangePaused;", component);
        Assert.Contains("ExchangePaused = () => LedgerRuntime.ExchangePaused", component);
        var host = File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin", "ExchangeHost.cs"));
        Assert.Contains("this.exchangePaused = () => LedgerRuntime.ExchangePaused;", host);
        Assert.DoesNotContain("LedgerRuntime.CommandsPaused", host);
        Assert.Equal("Trading is off on this untested game build, even with \"Allow on untested build\" on. Update Industrial Frontier for this game build.",
            ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.UntestedGameBuild));
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public void EveryExchangeCommandRefusesAStaleRevision(string command)
    {
        var session = Session(Ledger(command));
        var before = session.Capture();
        Unchanged(session, before, Run(command, session, Context(session, revision: 2)), LedgerCommandRefusal.StaleRevision);
        Unchanged(session, before, Run(command, session, Context(session, revision: 4)), LedgerCommandRefusal.StaleRevision);
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public void EveryExchangeCommandKeepsTheAuthorityGate(string command)
    {
        var remote = Session(Ledger(command));
        var before = remote.Capture();
        Unchanged(remote, before, Run(command, remote, Context(remote, caller: new(LedgerCallerSource.RemoteClient, true, RemoteClientId: 7))),
            LedgerCommandRefusal.RemoteCallerUnsupported);
        Unchanged(remote, before, Run(command, remote, Context(remote, caller: new(LedgerCallerSource.Server, false))),
            LedgerCommandRefusal.UnauthenticatedCaller);
        Unchanged(remote, before, Run(command, remote, new(LedgerCaller.AuthenticatedServer, Guid.NewGuid(), 3)),
            LedgerCommandRefusal.StaleSessionGeneration);

        var multiplayer = Session(Ledger(command), environment: LedgerAuthorityEnvironment.Multiplayer);
        var mp = multiplayer.Capture();
        Unchanged(multiplayer, mp, Run(command, multiplayer, Context(multiplayer)), LedgerCommandRefusal.MultiplayerUnsupported);

        var client = new LedgerSessionState(false, WorldLedgerCodec.MaxPayloadBytes, () => LedgerAuthorityEnvironment.SinglePlayer);
        client.Init(Encoding.UTF8.GetString(WorldLedgerCodec.Encode(Ledger(command))));
        client.MarkReady();
        var c = client.Capture();
        Unchanged(client, c, Run(command, client, Context(client)), LedgerCommandRefusal.NotServer);
    }

    [Fact]
    public void EveryExchangeCommandRefusesAtTheLastRevision()
    {
        foreach (var command in new[] { "setup", "bind", "pause", "bindStation" })
        {
            var session = Session(Ledger(command, revision: long.MaxValue));
            var before = session.Capture();
            Unchanged(session, before, Run(command, session, Context(session)), LedgerCommandRefusal.RevisionExhausted);
        }
    }

    // ---- Codec: a receipt's PortKey is its station's binding at that revision ------------------------------------

    private static (LedgerSessionState Session, StationReceipt Receipt) Traded()
    {
        var session = Active(Exchange(new PortBinding("quarry", FakePort.QuarryPort, 1), new PortBinding("foundry", FakePort.FoundryPort, 2)));
        var revision = session.Capture().Revision;
        var order = new StationOrder(StationExchange.NewOrderId(revision, 0x5eed), "quarry", TradeSide.Buy, 5, 500m,
            FakePort.QuarryPort, Item, 0, revision);
        var trade = session.ApplyStationTrade(Context(session), order, new(FakePort.QuarryPort, 10), new FakePort());
        Assert.True(trade.Accepted, trade.Error);
        return (session, trade.Receipt!);
    }

    private static string Text(LedgerSessionState session) => session.Capture().Text!;

    private static WorldLedgerDecodeStatus Status(string text) => WorldLedgerCodec.Decode(Encoding.UTF8.GetBytes(text)).Status;

    [Fact]
    public void DecodingRefusesAReceiptWhosePortKeyIsNotItsStationsBinding()
    {
        var (session, receipt) = Traded();
        var text = Text(session);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, Status(text));
        // The order's PortKey is followed by its ItemDefinitionId; the binding's by BoundAtRevision.
        var orderKey = $"\"PortKey\":\"{FakePort.QuarryPort}\",\"ItemDefinitionId\"";
        Assert.Single(text.Split(orderKey)[1..]);
        // Another key, the other station's key, and a key differing only in case are all tampering.
        foreach (var tampered in new[] { "port-elsewhere", FakePort.FoundryPort, FakePort.QuarryPort.ToUpperInvariant() })
            Assert.Equal(WorldLedgerDecodeStatus.Corrupt,
                Status(text.Replace(orderKey, $"\"PortKey\":\"{tampered}\",\"ItemDefinitionId\"")));
        // Moving the receipt to the other station without changing its key is tampering too.
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(text.Replace(
            $"\"StationId\":\"quarry\",\"Side\"", $"\"StationId\":\"foundry\",\"Side\"")));
        // The model check refuses the same ledger without any JSON.
        var ledger = session.Capture().Ledger!;
        var forged = ledger with
        {
            Exchange = ledger.Exchange! with { Receipts = [receipt with { Order = receipt.Order with { PortKey = "port-elsewhere" } }] }
        };
        Assert.Throws<InvalidDataException>(() => WorldLedgerCodec.Validate(forged));
    }

    [Fact]
    public void AReceiptFromBeforeARebindKeepsItsOldKeyAndALaterRebindRevisionCannotBeForgedBelowIt()
    {
        var (session, receipt) = Traded();
        Assert.Equal(4, receipt.Revision);
        // Sold out (the port is empty again in the host's view) and rebound: the old receipt names the old key.
        var rebound = session.BindPort(Context(session), "quarry", NewKey, Good(NewKey, 5_000, CurrentPortState.Empty));
        Assert.True(rebound.Accepted, rebound.Error);
        var ledger = session.Capture().Ledger!;
        Assert.Equal(new PortBinding("quarry", NewKey, 5), ledger.Exchange!.Ports[0]);
        Assert.Equal(FakePort.QuarryPort, Assert.Single(ledger.Exchange.Receipts!).Order.PortKey);
        var text = Text(session);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, Status(text));
        // Forging the binding's revision down to the receipt's (or earlier) makes the old key a mismatch.
        foreach (var forged in new[] { 4, 3 })
            Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(text.Replace(
                $"\"PortKey\":\"{NewKey}\",\"BoundAtRevision\":5", $"\"PortKey\":\"{NewKey}\",\"BoundAtRevision\":{forged}")));
        // The old key no longer trades: the order must name the current binding.
        var revision = session.Capture().Revision;
        var stale = new StationOrder(StationExchange.NewOrderId(revision, 0xbeef), "quarry", TradeSide.Buy, 1, 500m,
            FakePort.QuarryPort, Item, 0, revision);
        Assert.Equal(LedgerCommandRefusal.PortNotBound,
            session.ApplyStationTrade(Context(session), stale, new(FakePort.QuarryPort, 10), new FakePort()).Refusal);
    }
}
