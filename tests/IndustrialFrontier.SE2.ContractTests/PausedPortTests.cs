using IndustrialFrontier.Core;
using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// R02 slice 3, "lenient bind, strict trade" (ADR-010 amendment 9). A crate with conveyor links, or one whose links cannot
/// be read yet, binds; it is then a PAUSED port. These tests use the real adapter (ExchangePorts) over a fake world and the
/// real ledger, and prove that a bound port that does not read Isolated refuses every trade path with the ledger, its
/// receipts and the crate unchanged, and that binding never moves an item.
/// </summary>
public sealed class PausedPortTests
{
    private const string Ore = ExchangePorts.IronOreDefinitionId;
    private const string Quarry = "quarry";
    private static readonly TimeSpan Early = TimeSpan.FromSeconds(10);
    private ulong nonce = 0xb1d;

    /// <summary>Every way a crate can be bound without being Isolated, and the status it must show.</summary>
    public static TheoryData<string, PortStatusKind, PortRefusal> NotIsolated => new()
    {
        { "linked", PortStatusKind.Paused, PortRefusal.NotIsolated },              // a conveyor reaches another inventory
        { "dead-link", PortStatusKind.Paused, PortRefusal.NotIsolated },           // unbuilt, damaged or switched off, still linked
        { "docked-ship", PortStatusKind.Paused, PortRefusal.NotIsolated },         // the ship's cargo is reachable
        { "docked-elsewhere", PortStatusKind.Paused, PortRefusal.WritersUnknown }, // joined to another grid, nothing reachable
        { "rotor", PortStatusKind.Paused, PortRefusal.WritersUnknown },            // a rotor, piston or hinge head is another grid
        { "rotor-with-cargo", PortStatusKind.Paused, PortRefusal.NotIsolated },    // and the head carries an inventory
        { "unreadable", PortStatusKind.Unknown, PortRefusal.WritersUnknown },
        { "settling", PortStatusKind.Checking, PortRefusal.WritersUnknown },
    };

    private static void Make(string state, FakePortWorld world, FakeContainer crate)
    {
        (crate.Reach, crate.Linked, crate.Facts) = (0, false, null);
        world.Age = TimeSpan.FromMinutes(5);
        switch (state)
        {
            case "isolated": break;
            case "linked": crate.Reach = 1; crate.Facts = new(true, true, 0, false, 1, true); break;
            case "dead-link": crate.Linked = true; crate.Facts = new(true, true, 0, false, 0, true); break;
            case "docked-ship": crate.Reach = 6; crate.Facts = new(true, true, 1, true, 6, true); break;
            // The native reader turns "none reachable, but joined to another grid" into an unreadable count (null).
            case "docked-elsewhere": case "rotor": crate.Reach = null; crate.Facts = new(true, true, 1, true, null, false); break;
            case "rotor-with-cargo": crate.Reach = 1; crate.Facts = new(true, true, 1, true, 1, true); break;
            case "unreadable": crate.Reach = null; crate.Facts = new(true, false, null, null, null, null); break;
            case "settling": world.Age = Early; break;
            default: throw new ArgumentOutOfRangeException(nameof(state));
        }
    }

    private static (FakePortWorld World, FakeContainer Crate) World(long ore = 10)
    {
        var world = new FakePortWorld { Player = new PortPoint(0, 0, 0) };
        return (world, Crate(world, 20, ore));
    }

    private static FakeContainer Crate(FakePortWorld world, double x, long ore)
    {
        var crate = world.AddContainer(new PortPoint(x, 0, 0), blockAt: new PortPoint(x, 4, 3));
        if (ore > 0) crate.Stacks.Add(new PortStack(Ore, ore, false));
        crate.MassCurrent = ore;
        return crate;
    }

    private static LedgerSessionState Load(string text)
    {
        var session = new LedgerSessionState(true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        session.Init(text);
        session.MarkReady();
        Assert.Equal(LedgerSessionMode.Active, session.Mode);
        return session;
    }

    private static LedgerSessionState Fresh() => Load(System.Text.Encoding.UTF8.GetString(WorldLedgerCodec.Encode(
        WorldLedger.Create(1, FrontierState.Fixture(), exchange: WorldExchange.Create(Ore)))));

    private static LedgerCommandContext Context(LedgerSessionState session) =>
        new(LedgerCaller.AuthenticatedServer, session.SessionGeneration, session.Capture().Revision);

    // As the host does it: a fresh survey on the server scene, then the ledger command.
    private static PortBindResult Bind(LedgerSessionState session, FakePortWorld world, string key, string? replaces = null) =>
        session.BindStationPort(Context(session), Quarry, key, replaces,
            ExchangePorts.SurveyBindCandidates(world, session.Capture().Ledger!.Exchange!));

    private StationOrder Order(LedgerSessionState session, string key, TradeSide side, long before, long units = 4) =>
        new(StationExchange.NewOrderId(session.Capture().Revision, nonce++), Quarry, side, units,
            side == TradeSide.Buy ? 1_000m : 0.01m, key, Ore, before, session.Capture().Revision);

    private static StationTradeResult Trade(LedgerSessionState session, FakePortWorld world, StationOrder order) =>
        session.ApplyStationTrade(Context(session), order, new StationPresence(order.PortKey, 5), ExchangePorts.PortFor(world, order.PortKey)!);

    private void EveryNewTradeRefuses(LedgerSessionState session, FakePortWorld world, FakeContainer crate, PortRefusal expected)
    {
        var before = session.Capture();
        var stacks = crate.Stacks.ToArray();
        var mass = crate.MassCurrent;
        var writes = world.Writes.Count;
        var held = (long)crate.Stacks.Sum(s => s.Amount);
        foreach (var side in new[] { TradeSide.Buy, TradeSide.Sell })
        {
            var order = Order(session, crate.Key, side, held);
            for (var attempt = 0; attempt < 2; attempt++) // the same order again: nothing was recorded, so it refuses again
            {
                var result = Trade(session, world, order);
                Assert.Equal((LedgerCommandRefusal.PortRejected, expected), (result.Refusal, result.PortRefusal));
                Assert.False(result.NativeInvoked);
                Assert.False(result.Replayed);
                Assert.Null(result.Receipt);
            }
        }
        Assert.Same(before, session.Capture()); // the ledger, its revision, credits, stock and receipts
        Assert.Equal(stacks, crate.Stacks);
        Assert.Equal(mass, crate.MassCurrent);
        Assert.Equal(writes, world.Writes.Count);
    }

    [Theory]
    [MemberData(nameof(NotIsolated))]
    public void ACrateThatIsNotIsolatedBindsShowsItsStatusAndNeverTrades(string state, PortStatusKind status, PortRefusal refusal)
    {
        var (world, crate) = World();
        Make(state, world, crate);
        var session = Fresh();
        var stacks = crate.Stacks.ToArray();

        // No bind in the session's first minute, whatever the links say: static and loot readings are not trusted yet.
        var fresh = session.Capture();
        foreach (var age in new TimeSpan?[] { TimeSpan.Zero, Early, ExchangePorts.SettleWindow - TimeSpan.FromSeconds(1), null })
        {
            world.Age = age;
            Assert.Equal(PortBindRefusal.NotSettled, Bind(session, world, crate.Key).BindRefusal);
            Assert.Same(fresh, session.Capture());
        }
        world.Age = ExchangePorts.SettleWindow; // the window's end is enough, linked or not
        var bound = Bind(session, world, crate.Key);
        Assert.True(bound.Accepted, bound.Error);
        Assert.Equal(new PortBinding(Quarry, crate.Key, 2), bound.Binding);
        Assert.Empty(world.Writes); // G4: a bind moves nothing
        Assert.Equal(stacks, crate.Stacks);
        Make(state, world, crate); // "settling": the bound port after a reload
        var shown = ExchangePorts.StatusFor(world, crate.Key)!;
        Assert.Equal(status, shown.Kind);
        if (state is "docked-ship" or "docked-elsewhere" or "rotor" or "rotor-with-cargo")
            Assert.Equal(PortStatusReason.ConnectedGrid, shown.Reason); // the panel does not claim a ship

        EveryNewTradeRefuses(session, world, crate, refusal);

        // Save and reload: the binding comes back, the verdict does not (nothing about it is stored).
        var reloaded = Load(session.Capture().Text!);
        Assert.Equal(crate.Key, Assert.Single(reloaded.Capture().Ledger!.Exchange!.Ports).PortKey);
        EveryNewTradeRefuses(reloaded, world, crate, refusal);
        // And inside the settle window of the new session it still refuses.
        world.Age = Early;
        EveryNewTradeRefuses(reloaded, world, crate, refusal);
    }

    [Theory]
    [MemberData(nameof(NotIsolated))]
    public void APortThatPausesAfterATradeOnlyAnswersThatTradesReplay(string state, PortStatusKind status, PortRefusal refusal)
    {
        var (world, crate) = World();
        var session = Fresh();
        Assert.True(Bind(session, world, crate.Key).Accepted);
        var order = Order(session, crate.Key, TradeSide.Buy, 10);
        var applied = Trade(session, world, order);
        Assert.True(applied.Accepted, applied.Error);
        Assert.Equal(14m, Assert.Single(crate.Stacks).Amount);

        Make(state, world, crate);
        Assert.Equal(status, ExchangePorts.StatusFor(world, crate.Key)!.Kind);
        foreach (var s in new[] { session, Load(session.Capture().Text!) })
        {
            // A replay reports the recorded receipt from the journal: no port I/O, nothing published, nothing moved.
            var before = s.Capture();
            var scans = world.CellScans;
            var replay = s.ApplyStationTrade(Context(s), order, null, new ExchangePorts.BoundPort(world, crate.Key));
            Assert.True(replay is { Accepted: true, Replayed: true, NativeInvoked: false });
            Assert.Equal(applied.Receipt, replay.Receipt);
            Assert.Same(before, s.Capture());
            Assert.Equal(scans, world.CellScans);
            EveryNewTradeRefuses(s, world, crate, refusal);
        }
        Assert.Single(world.Writes);
    }

    [Theory]
    [MemberData(nameof(NotIsolated))]
    public void ARebindToOrFromAPausedPortKeepsD4AndNeverTrades(string state, PortStatusKind status, PortRefusal refusal)
    {
        var (world, old) = World(ore: 10);
        var next = Crate(world, 23, ore: 0);
        var session = Fresh();
        Assert.True(Bind(session, world, old.Key).Accepted);

        // The old port still holds ore: no rebind, whatever the links say.
        Make(state, world, old);
        var before = session.Capture();
        if (state == "settling")
        {
            // Nothing is decided in the first minute, from an occupied or an empty old port.
            Assert.Equal(PortBindRefusal.NotSettled, Bind(session, world, next.Key, old.Key).BindRefusal);
            old.Stacks.Clear();
            Assert.Equal(PortBindRefusal.NotSettled, Bind(session, world, next.Key, old.Key).BindRefusal);
            Assert.Same(before, session.Capture());
            return;
        }
        var occupied = Bind(session, world, next.Key, old.Key);
        Assert.Equal((LedgerCommandRefusal.PortIneligible, PortBindRefusal.CurrentPortNotEmpty), (occupied.Refusal, occupied.BindRefusal));
        Assert.Same(before, session.Capture());

        old.Stacks.Clear();
        old.MassCurrent = 0;
        // The new crate is in the same state.
        Make(state, world, next);
        var rebound = Bind(session, world, next.Key, old.Key);
        Assert.True(rebound.Accepted, rebound.Error);
        Assert.True(rebound.Rebound);
        Assert.Equal(status, ExchangePorts.StatusFor(world, next.Key)!.Kind);
        EveryNewTradeRefuses(session, world, next, refusal);

        // The old port's key no longer trades either, even now that it is isolated.
        Make("isolated", world, old);
        var stale = session.Capture();
        Assert.Equal(LedgerCommandRefusal.PortNotBound, Trade(session, world, Order(session, old.Key, TradeSide.Buy, 0)).Refusal);
        Assert.Same(stale, session.Capture());
        Assert.Empty(world.Writes);
    }

    [Fact]
    public void ARebindIsRefusedUntilTheSessionHasSettledEvenToACrateKnownToBeLinked()
    {
        // The settle clock: "linked" is trusted at once, so without the gate this rebind would be decided from an empty
        // read taken seconds after a load.
        var (world, old) = World(ore: 0);
        var next = Crate(world, 23, ore: 0);
        next.Reach = 1;
        var session = Fresh();
        Assert.True(Bind(session, world, old.Key).Accepted);
        var before = session.Capture();
        foreach (var age in new TimeSpan?[] { TimeSpan.Zero, ExchangePorts.SettleWindow - TimeSpan.FromSeconds(1), null })
        {
            world.Age = age;
            Assert.Equal(PortBindRefusal.NotSettled, Bind(session, world, next.Key, old.Key).BindRefusal);
            // The survey does not claim the old port is empty either.
            Assert.Equal(CurrentPortState.Unknown, ExchangePorts.SurveyBindCandidates(world, session.Capture().Ledger!.Exchange!)!.BoundPorts![old.Key]);
            Assert.Same(before, session.Capture());
        }
        world.Age = ExchangePorts.SettleWindow;
        old.Stacks.Add(new PortStack(Ore, 1m, false));
        Assert.Equal(PortBindRefusal.CurrentPortNotEmpty, Bind(session, world, next.Key, old.Key).BindRefusal);
        old.Stacks.Clear();
        Assert.True(Bind(session, world, next.Key, old.Key).Accepted);
    }

    [Theory]
    [InlineData("linked")]
    [InlineData("docked-ship")]
    [InlineData("rotor")]
    public void RemovingTheLinkMakesThePortReadyAtOnceAndATradeMovesExactlyItsUnits(string state)
    {
        var (world, crate) = World();
        Make(state, world, crate);
        var session = Fresh();
        Assert.True(Bind(session, world, crate.Key).Accepted);
        EveryNewTradeRefuses(session, world, crate, state == "rotor" ? PortRefusal.WritersUnknown : PortRefusal.NotIsolated);

        Make("isolated", world, crate); // undocked or ground off; the session clock did not restart
        Assert.Equal(PortStatusKind.Ready, ExchangePorts.StatusFor(world, crate.Key)!.Kind);
        var credits = session.Capture().Ledger!.State.Credits;
        var result = Trade(session, world, Order(session, crate.Key, TradeSide.Sell, 10));
        Assert.True(result.Accepted, result.Error);
        Assert.Equal(6m, Assert.Single(crate.Stacks).Amount);
        Assert.Equal([(false, 4L)], world.Writes);
        Assert.True(session.Capture().Ledger!.State.Credits > credits);
        Assert.Single(session.Capture().Ledger!.Exchange!.Receipts!);
    }

    /// <summary>Runs a hook around the one native effect: a ship docks between two reads of the same trade.</summary>
    private sealed class Interrupted(IPortInventory port, Action? beforeApply, Action? afterApply) : IPortInventory
    {
        public PortRead Observe(string portKey, string itemDefinitionId) => port.Observe(portKey, itemDefinitionId);

        public decimal Apply(PortMove move)
        {
            beforeApply?.Invoke();
            var moved = port.Apply(move);
            afterApply?.Invoke();
            return moved;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALinkThatAppearsDuringATradeStillQuarantines(bool beforeTheMove)
    {
        var (world, crate) = World();
        Make("docked-ship", world, crate);
        var session = Fresh();
        Assert.True(Bind(session, world, crate.Key).Accepted); // bound while docked, then undocked
        Make("isolated", world, crate);
        void Dock() => Make("docked-ship", world, crate);
        var order = Order(session, crate.Key, TradeSide.Buy, 10);
        var result = session.ApplyStationTrade(Context(session), order, new StationPresence(crate.Key, 5),
            new Interrupted(ExchangePorts.PortFor(world, crate.Key)!, beforeTheMove ? Dock : null, beforeTheMove ? null : Dock));
        Assert.Equal(LedgerCommandRefusal.StationUncertain, result.Refusal);
        Assert.Equal(LedgerSessionMode.Quarantined, session.Mode);
        Assert.Equal(FixtureOutcome.Uncertain, result.Receipt!.Outcome);
        Assert.Equal(beforeTheMove ? 0 : 1, world.Writes.Count); // the re-read inside Apply stops the move itself
    }
}
