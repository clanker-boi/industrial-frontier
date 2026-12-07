using System.Text;
using System.Text.RegularExpressions;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// In-memory stand-in for one bound, ISOLATED port container. Models what R01 E3 assumes of the native add and
/// remove paths until spike W1/S2 proves it: an add fills fresh stacks of at most MaxStack units, all or nothing; a
/// remove takes exactly the units across the item's stacks. Faults and a concurrent "conveyor" can be injected to
/// prove that anything other than the exact requested delta on an isolated port quarantines.
/// </summary>
internal sealed class FakePort : IPortInventory
{
    public const string Item = "248b2687-a9c6-4806-8c55-d0fe4ba65784";
    public const string Other = "11111111-2222-4333-8444-555555555555";
    public const string QuarryPort = "port-quarry";
    public const string FoundryPort = "port-foundry";

    public FakePort(string key = QuarryPort) => Key = key;

    public string Key { get; set; }
    public List<PortStack> Stacks { get; } = [];
    public decimal UnitMass { get; set; } = 2m;
    public decimal? UnitVolume { get; set; } = 0.5m;
    public decimal MassMax { get; set; } = 10_000m;
    public decimal? VolumeMax { get; set; } = 10_000m;
    public int? SlotLimit { get; set; } = 20;
    public decimal? MaxStack { get; set; } = 100m;
    public bool Stackable { get; set; } = true;
    public bool Divisible { get; set; }
    public decimal? Quantum { get; set; }
    /// <summary>The adapter's positive fact that the container has no volume limit.</summary>
    public bool MassOnlyContainer { get; set; }
    public bool FitsFilter { get; set; } = true;
    public bool TraitsKnown { get; set; } = true;
    public PortWriters Writers { get; set; } = PortWriters.Isolated;
    public bool OnServerScene { get; set; } = true;
    public string? Unavailable { get; set; }
    public bool ThrowOnObserve { get; set; }
    public bool ThrowOnSecondObserve { get; set; }
    public Func<PortMove, decimal>? Fault { get; set; }
    /// <summary>Runs after the native move: a writer the isolation fact failed to exclude.</summary>
    public Action<FakePort>? Concurrent { get; set; }
    public Func<PortObservation, PortObservation>? Tamper { get; set; }
    /// <summary>Runs at the start of every Observe: an engine callback during the read.</summary>
    public Action<FakePort>? OnObserve { get; set; }
    public int Applies { get; private set; }
    public int Observes { get; private set; }

    public decimal Units => Stacks.Where(s => s.DefinitionId == Item).Sum(s => s.Amount);
    private decimal Mass => Stacks.Sum(s => s.Amount * (s.DefinitionId == Item ? UnitMass : 3m));
    // Null for a mass-only container: no unit volume, so no volume reading.
    private decimal? Volume => UnitVolume is { } unit ? Stacks.Sum(s => s.Amount * (s.DefinitionId == Item ? unit : 1m)) : null;

    /// <summary>A mass-only container (R01 N1b, spike S2): no volume limit and no unit volume.</summary>
    public FakePort MassOnly()
    {
        UnitVolume = null;
        VolumeMax = null;
        MassOnlyContainer = true;
        return this;
    }

    /// <summary>Iron ore as spike S2 measured it: stackable, divisible with the 1e-6 quantum, mass 1.</summary>
    public FakePort Ore()
    {
        Divisible = true;
        Quantum = PortItemTraits.ProvenQuantum;
        UnitMass = 1m;
        return MassOnly();
    }

    /// <summary>Removes an exact (possibly fractional) amount of the item across its stacks.</summary>
    public void Remove(decimal amount)
    {
        for (var i = 0; i < Stacks.Count && amount > 0;)
        {
            if (Stacks[i].DefinitionId != Item) { i++; continue; }
            var take = Math.Min(amount, Stacks[i].Amount);
            amount -= take;
            if (take == Stacks[i].Amount) Stacks.RemoveAt(i);
            else { Stacks[i] = Stacks[i] with { Amount = Stacks[i].Amount - take }; i++; }
        }
    }

    public FakePort With(params (string Definition, decimal Amount)[] stacks)
    {
        foreach (var (definition, amount) in stacks) Stacks.Add(new(definition, amount, false));
        return this;
    }

    public PortRead Observe(string portKey, string itemDefinitionId)
    {
        Observes++;
        OnObserve?.Invoke(this);
        if (ThrowOnObserve || (ThrowOnSecondObserve && Applies > 0)) throw new InvalidOperationException("native");
        if (Unavailable is not null) return PortRead.Unavailable(Unavailable);
        var traits = TraitsKnown
            ? new PortItemTraits(itemDefinitionId, Stackable, Divisible, UnitMass, UnitVolume, MaxStack, FitsFilter, Quantum)
            : null;
        var observation = new PortObservation(Key, Stacks.ToArray(), Mass, MassMax, Volume, VolumeMax, SlotLimit, traits, Writers,
            OnServerScene, MassOnlyContainer);
        return new(Tamper is null ? observation : Tamper(observation), null);
    }

    public decimal Apply(PortMove move)
    {
        Applies++;
        var moved = Fault is not null ? Fault(move) : Move(move.Signed);
        Concurrent?.Invoke(this);
        return moved;
    }

    public decimal Move(long signed)
    {
        if (signed > 0)
        {
            var left = (decimal)signed;
            while (left > 0)
            {
                var chunk = Math.Min(left, MaxStack ?? left);
                Stacks.Add(new(Item, chunk, false));
                left -= chunk;
            }
            return signed;
        }
        var take = (decimal)-signed;
        for (var i = 0; i < Stacks.Count && take > 0;)
        {
            if (Stacks[i].DefinitionId != Item) { i++; continue; }
            var amount = Math.Min(take, Stacks[i].Amount);
            take -= amount;
            if (amount == Stacks[i].Amount) Stacks.RemoveAt(i);
            else { Stacks[i] = Stacks[i] with { Amount = Stacks[i].Amount - amount }; i++; }
        }
        return -signed;
    }
}

/// <summary>
/// R01 E3: LedgerSessionState.ApplyStationTrade against fakes, one test per ADR-008 branch plus the ADR-010
/// admission order (replay before the revision gate, evicted IDs, isolation, presence, ExchangePaused).
/// </summary>
public sealed class StationTradeTests
{
    private const string Item = FakePort.Item;
    private static readonly StationPresence Near = new(FakePort.QuarryPort, 12.5);
    private ulong nonce = 0x5eed;

    private static WorldExchange Exchange(bool paused = false, StationReceipt[]? receipts = null) =>
        WorldExchange.Create(Item) with
        {
            Ports = [new("quarry", FakePort.QuarryPort, 1), new("foundry", FakePort.FoundryPort, 1)],
            Paused = paused, Receipts = receipts
        };

    private static LedgerSessionState Session(WorldLedger ledger, int max = WorldLedgerCodec.MaxPayloadBytes,
        LedgerAuthorityEnvironment environment = LedgerAuthorityEnvironment.SinglePlayer, Func<bool>? paused = null)
    {
        var session = new LedgerSessionState(true, max, () => environment) { CommandsPaused = paused };
        session.Init(Encoding.UTF8.GetString(WorldLedgerCodec.Encode(ledger)));
        session.MarkReady();
        return session;
    }

    private static LedgerSessionState Active(WorldExchange? exchange = null, long revision = 1, FrontierState? state = null,
        int max = WorldLedgerCodec.MaxPayloadBytes, FixtureReceipt[]? fixtureReceipts = null)
    {
        var session = Session(WorldLedger.Create(revision, state ?? FrontierState.Fixture(), fixtureReceipts: fixtureReceipts,
            exchange: exchange ?? Exchange()), max);
        Assert.Equal(LedgerSessionMode.Active, session.Mode);
        return session;
    }

    private static LedgerCommandContext Context(LedgerSessionState session, long? revision = null, LedgerCaller? caller = null) =>
        new(caller ?? LedgerCaller.AuthenticatedServer, session.SessionGeneration, revision ?? session.Capture().Revision);

    private StationOrder Buy(LedgerSessionState session, long units = 5, long before = 0, decimal limit = 500m) =>
        new(StationExchange.NewOrderId(session.Capture().Revision, nonce++), "quarry", TradeSide.Buy, units, limit,
            FakePort.QuarryPort, Item, before, session.Capture().Revision);

    private StationOrder Sell(LedgerSessionState session, long units = 5, long before = 5, decimal limit = 0.01m) =>
        new(StationExchange.NewOrderId(session.Capture().Revision, nonce++), "quarry", TradeSide.Sell, units, limit,
            FakePort.QuarryPort, Item, before, session.Capture().Revision);

    private static StationTradeResult Trade(LedgerSessionState session, StationOrder order, FakePort port,
        StationPresence? presence = null, LedgerCommandContext? context = null) =>
        session.ApplyStationTrade(context ?? Context(session), order, presence ?? Near, port);

    private static void Unchanged(LedgerSessionState session, LedgerSnapshot before, StationTradeResult result, FakePort port,
        int observes = 0)
    {
        Assert.False(result.Accepted);
        Assert.Same(before, session.Capture());
        Assert.Same(before, result.Snapshot);
        Assert.Null(result.Receipt);
        Assert.False(result.NativeInvoked);
        Assert.Equal(0, port.Applies);
        Assert.Equal(observes, port.Observes);
    }

    // ---- Verified effects ----------------------------------------------------------------------------------

    [Fact]
    public void BuyIntoAnEmptyPortAddsExactlyTheUnitsAndMovesCreditsAndStock()
    {
        var session = Active();
        var port = new FakePort();
        var order = Buy(session, units: 150, limit: 1_000m);
        var quote = FrontierMarket.Quote(session.Capture().Ledger!.State, "quarry", TradeSide.Buy, 150);
        var result = Trade(session, order, port);
        Assert.True(result.Accepted, result.Error);
        Assert.Equal(StationAdmissionKind.New, result.Admission);
        Assert.False(result.Replayed);
        Assert.True(result.NativeInvoked);
        Assert.Equal((1, 2), (port.Applies, port.Observes));
        Assert.Equal(150, port.Units);
        Assert.Equal(2, port.Stacks.Count); // two fresh stacks under the 100-unit limit
        var ledger = session.Capture().Ledger!;
        Assert.Equal(2, ledger.Revision);
        Assert.Equal(1_000m - quote.Total, ledger.State.Credits);
        Assert.Equal(150, ledger.State.Stations.Single(s => s.Id == "quarry").Stock);
        Assert.Equal(10_000m + quote.Total, ledger.State.Stations.Single(s => s.Id == "quarry").Credits);
        var receipt = Assert.Single(ledger.Exchange!.Receipts!);
        Assert.Equal(result.Receipt, receipt);
        Assert.Equal((FixtureOutcome.Applied, 0L, (long?)150L, 2L, "host"),
            (receipt.Outcome, receipt.BeforeUnits, receipt.AfterUnits, receipt.Revision, receipt.AccountId));
        // Simulated trader state is untouched.
        Assert.Equal((0L, "quarry"), (ledger.State.Cargo, ledger.State.Location));
        Assert.Empty(ledger.State.Receipts);
    }

    [Fact]
    public void SellAcrossSeveralStacksRemovesExactlyTheUnitsAndLeavesOtherItems()
    {
        var session = Active();
        var port = new FakePort().With((Item, 4), (FakePort.Other, 7), (Item, 6));
        var order = Sell(session, units: 8, before: 10);
        var quote = FrontierMarket.Quote(session.Capture().Ledger!.State, "quarry", TradeSide.Sell, 8);
        var result = Trade(session, order, port);
        Assert.True(result.Accepted, result.Error);
        Assert.Equal(2, port.Units);
        Assert.Contains(port.Stacks, s => s.DefinitionId == FakePort.Other && s.Amount == 7);
        var ledger = session.Capture().Ledger!;
        Assert.Equal(1_000m + quote.Total, ledger.State.Credits);
        Assert.Equal(308, ledger.State.Stations.Single(s => s.Id == "quarry").Stock);
        Assert.Equal((10L, (long?)2L), (result.Receipt!.BeforeUnits, result.Receipt.AfterUnits));
    }

    [Fact]
    public void SellingTheWholePortLeavesZeroStacksOfTheItem()
    {
        var session = Active();
        var port = new FakePort().With((Item, 5));
        Assert.True(Trade(session, Sell(session), port).Accepted);
        Assert.Empty(port.Stacks);
    }

    [Fact]
    public void PresenceAtExactlyFiftyMetresTrades()
    {
        var session = Active();
        Assert.True(Trade(session, Buy(session), new FakePort(), new(FakePort.QuarryPort, 50)).Accepted);
    }

    // ---- 1. Authority (no revision check yet) -------------------------------------------------------------

    public static TheoryData<string> AuthorityCases => new() { "notServer", "notReady", "ended", "generation", "remote",
        "unknownCaller", "unauthenticated", "multiplayer", "listen", "dedicated", "unknownEnvironment", "uninitialized", "untested", "untestedAllowed" };

    [Theory]
    [MemberData(nameof(AuthorityCases))]
    public void AuthorityAndLifecycleRefuseBeforeAnyPortIo(string name)
    {
        var ledger = WorldLedger.Create(1, FrontierState.Fixture(), exchange: Exchange());
        var text = Encoding.UTF8.GetString(WorldLedgerCodec.Encode(ledger));
        LedgerSessionState session;
        var caller = LedgerCaller.AuthenticatedServer;
        Guid? generation = null;
        var expected = name switch
        {
            "notServer" => LedgerCommandRefusal.NotServer,
            "notReady" => LedgerCommandRefusal.NotReady,
            "ended" or "generation" => LedgerCommandRefusal.StaleSessionGeneration,
            "remote" => LedgerCommandRefusal.RemoteCallerUnsupported,
            "unknownCaller" => LedgerCommandRefusal.UnknownCaller,
            "unauthenticated" => LedgerCommandRefusal.UnauthenticatedCaller,
            "multiplayer" or "listen" => LedgerCommandRefusal.MultiplayerUnsupported,
            "dedicated" => LedgerCommandRefusal.DedicatedServerUnsupported,
            "unknownEnvironment" => LedgerCommandRefusal.UnknownAuthorityEnvironment,
            "uninitialized" => LedgerCommandRefusal.Uninitialized,
            "untested" or "untestedAllowed" => LedgerCommandRefusal.UntestedGameBuild,
            _ => throw new ArgumentOutOfRangeException(nameof(name))
        };
        var environment = name switch
        {
            "multiplayer" => LedgerAuthorityEnvironment.Multiplayer,
            "listen" => LedgerAuthorityEnvironment.ListenServer,
            "dedicated" => LedgerAuthorityEnvironment.DedicatedServer,
            "unknownEnvironment" => LedgerAuthorityEnvironment.Unknown,
            _ => LedgerAuthorityEnvironment.SinglePlayer
        };
        session = new LedgerSessionState(name != "notServer", WorldLedgerCodec.MaxPayloadBytes, () => environment)
        {
            CommandsPaused = name == "untested" ? () => true : null,
            // R01 D2: "Allow on untested build" lifts CommandsPaused, never the Exchange pause.
            ExchangePaused = name is "untested" or "untestedAllowed" ? () => true : null
        };
        session.Init(name == "uninitialized" ? "" : text);
        if (name != "notReady") session.MarkReady();
        if (name == "ended") session.EndSession();
        if (name == "generation") generation = Guid.NewGuid();
        if (name == "remote") caller = new(LedgerCallerSource.RemoteClient, true, RemoteClientId: 7);
        if (name == "unknownCaller") caller = new(LedgerCallerSource.Unknown, true);
        if (name == "unauthenticated") caller = new(LedgerCallerSource.Server, false);
        var port = new FakePort();
        var before = session.Capture();
        var order = new StationOrder(StationExchange.NewOrderId(1, 9), "quarry", TradeSide.Buy, 5, 500m, FakePort.QuarryPort, Item, 0, 1);
        var result = session.ApplyStationTrade(new(caller, generation ?? session.SessionGeneration, 1), order, Near, port);
        Assert.Equal(expected, result.Refusal);
        Unchanged(session, before, result, port);
        Assert.Null(result.Admission);
    }

    // ---- 2. Admission: replay and conflict before the revision gate -----------------------------------------

    [Fact]
    public void ALostResponseRetryReplaysItsReceiptAtAnyLaterRevisionWithNoPortIo()
    {
        var session = Active();
        var port = new FakePort();
        var first = Buy(session);
        var applied = Trade(session, first, port);
        Assert.True(applied.Accepted);
        // Fifty later trades move the revision on.
        for (var i = 0; i < 50; i++)
        {
            var units = (long)port.Units;
            var next = i % 2 == 0 ? Sell(session, units: 1, before: units) : Buy(session, units: 1, before: units);
            Assert.True(Trade(session, next, port).Accepted);
        }
        Assert.Equal(52, session.Capture().Revision);
        var before = session.Capture();
        var probe = new FakePort();
        // The client re-read the ledger (context at the current revision) or did not (context at the old one).
        foreach (var context in new[] { Context(session), Context(session, revision: 1) })
        {
            var replay = session.ApplyStationTrade(context, first, null, probe);
            Assert.True(replay.Accepted);
            Assert.True(replay.Replayed);
            Assert.False(replay.NativeInvoked);
            Assert.Equal(StationAdmissionKind.Replay, replay.Admission);
            Assert.Equal(applied.Receipt, replay.Receipt);
            Assert.Same(before, session.Capture());
        }
        Assert.Equal(0, probe.Observes + probe.Applies);
    }

    [Fact]
    public void ReplayIsAnsweredWhilePausedAndWhileQuarantined()
    {
        var session = Active();
        var order = Buy(session);
        var receipt = Trade(session, order, new FakePort()).Receipt!;
        var ledger = session.Capture().Ledger!;
        var probe = new FakePort();

        var paused = Session(ledger with { Exchange = ledger.Exchange! with { Paused = true } });
        var replay = paused.ApplyStationTrade(Context(paused), order, null, probe);
        Assert.True(replay.Replayed && replay.Accepted);
        Assert.Equal(receipt, replay.Receipt);

        var quarantined = Session(ledger with { Mode = WorldLedgerMode.Quarantined });
        Assert.Equal(LedgerSessionMode.Quarantined, quarantined.Mode);
        replay = quarantined.ApplyStationTrade(Context(quarantined), order, null, probe);
        Assert.True(replay.Replayed && replay.Accepted);
        // A new order on the quarantined ledger is refused, still with no port I/O.
        var fresh = quarantined.ApplyStationTrade(Context(quarantined), Buy(quarantined), Near, probe);
        Assert.Equal(LedgerCommandRefusal.Quarantined, fresh.Refusal);
        Assert.Equal(StationAdmissionKind.New, fresh.Admission);
        Assert.Equal(0, probe.Observes + probe.Applies);
    }

    [Fact]
    public void ASameIdWithADifferentOrderConflictsWithNoPortIo()
    {
        var session = Active();
        var order = Buy(session);
        Assert.True(Trade(session, order, new FakePort()).Accepted);
        var before = session.Capture();
        var port = new FakePort();
        var conflict = Trade(session, order with { Units = 4 }, port);
        Assert.Equal(LedgerCommandRefusal.OperationConflict, conflict.Refusal);
        Assert.Equal(StationAdmissionKind.Conflict, conflict.Admission);
        Unchanged(session, before, conflict, port);
    }

    [Fact]
    public void AStaleNewOrderIsRefusedWithNoPortIo()
    {
        var session = Active();
        var stale = Buy(session);
        Assert.True(Trade(session, Buy(session), new FakePort()).Accepted);
        var before = session.Capture();
        var port = new FakePort();
        var result = Trade(session, stale, port);
        Assert.Equal(LedgerCommandRefusal.StaleRevision, result.Refusal);
        Assert.Equal(StationAdmissionKind.Stale, result.Admission);
        Unchanged(session, before, result, port);
    }

    [Fact]
    public void ANewOrderNeedsTheContextRevisionToMatchItsOwn()
    {
        var session = Active(revision: 3);
        var port = new FakePort();
        var before = session.Capture();
        var result = Trade(session, Buy(session), port, context: Context(session, revision: 2));
        Assert.Equal(LedgerCommandRefusal.StaleRevision, result.Refusal);
        Assert.Equal(StationAdmissionKind.New, result.Admission);
        Unchanged(session, before, result, port);
    }

    // A full ring whose oldest receipts have been dropped: orders 0..count-1 alternate buy and sell of one unit at
    // the quarry, order i made at revision 1 + i.
    private static (WorldLedger Ledger, StationOrder[] Orders) FullRing(int count)
    {
        var state = FrontierState.Fixture();
        StationReceipt[]? journal = null;
        var orders = new List<StationOrder>();
        for (var i = 0; i < count; i++)
        {
            var revision = 1L + i;
            var buy = i % 2 == 0;
            var order = new StationOrder(StationExchange.NewOrderId(revision, 0x1000UL + (ulong)i), "quarry",
                buy ? TradeSide.Buy : TradeSide.Sell, 1, buy ? 500m : 0.01m, FakePort.QuarryPort, Item, buy ? 0 : 1, revision);
            var settled = StationExchange.Settle(state, journal, order, order.ExpectedBeforeUnits, revision + 1);
            Assert.True(settled.Success, settled.Error);
            var (next, error) = StationExchange.Append(journal, settled.Receipt!, WorldLedgerMode.Active);
            Assert.Null(error);
            (state, journal) = (settled.State, next);
            orders.Add(order);
        }
        return (WorldLedger.Create(1L + count, state, exchange: Exchange(receipts: journal)), orders.ToArray());
    }

    [Fact]
    public void AnEvictedOrderIsBeyondTheJournalAndItsIdCannotBeReSentWithAFresherRevision()
    {
        var (ledger, orders) = FullRing(StationExchange.MaxReceipts + 6);
        var session = Session(ledger);
        Assert.Equal(StationExchange.MaxReceipts, ledger.Exchange!.Receipts!.Length);
        var before = session.Capture();
        var port = new FakePort();

        var evicted = Trade(session, orders[0], port);
        Assert.Equal(LedgerCommandRefusal.OrderBeyondJournal, evicted.Refusal);
        Assert.Equal(StationAdmissionKind.BeyondJournal, evicted.Admission);
        Unchanged(session, before, evicted, port);

        var rebound = Trade(session, orders[0] with { ExpectedRevision = session.Capture().Revision }, port);
        Assert.Equal(LedgerCommandRefusal.DomainRejected, rebound.Refusal);
        Assert.Equal(StationAdmissionKind.Invalid, rebound.Admission);
        Assert.Contains("not bound", rebound.Error);
        Unchanged(session, before, rebound, port);

        // A retained order still replays, and the oldest retained one is exactly at the ring's edge.
        var retained = Trade(session, orders[6], port);
        Assert.True(retained.Replayed && retained.Accepted);
        Assert.Equal(0, port.Observes);

        // A fresh trade on the full ring drops the oldest retained receipt and keeps the ring at its cap.
        var fresh = Trade(session, Buy(session, units: 1), new FakePort());
        Assert.True(fresh.Accepted, fresh.Error);
        var journal = session.Capture().Ledger!.Exchange!.Receipts!;
        Assert.Equal(StationExchange.MaxReceipts, journal.Length);
        Assert.DoesNotContain(journal, r => r.Order.OrderId == orders[6].OrderId);
        Assert.Equal(fresh.Receipt, journal[^1]);
    }

    [Fact]
    public void AnInvalidOrderIsRefusedWithNoPortIo()
    {
        var session = Active();
        var port = new FakePort();
        var before = session.Capture();
        foreach (var order in new StationOrder?[] { null, Buy(session) with { Units = 0 }, Buy(session) with { LimitTotal = 1.001m },
                     Buy(session) with { OrderId = Guid.NewGuid() } })
        {
            var result = Trade(session, order!, port);
            Assert.Equal(LedgerCommandRefusal.DomainRejected, result.Refusal);
            Assert.Equal(StationAdmissionKind.Invalid, result.Admission);
            Unchanged(session, before, result, port);
        }
    }

    // ---- New-order checks before the port is read ------------------------------------------------------------

    [Fact]
    public void AWorldWithoutAnExchangeRefusesNotSetUp()
    {
        var session = Session(WorldLedger.Create(1, FrontierState.Fixture()));
        var port = new FakePort();
        var before = session.Capture();
        var result = Trade(session, Buy(session), port);
        Assert.Equal(LedgerCommandRefusal.ExchangeNotSetUp, result.Refusal);
        Unchanged(session, before, result, port);
    }

    [Fact]
    public void APausedExchangeRefusesNewOrders()
    {
        var session = Active(Exchange(paused: true));
        var port = new FakePort();
        var before = session.Capture();
        var result = Trade(session, Buy(session), port);
        Assert.Equal(LedgerCommandRefusal.ExchangePaused, result.Refusal);
        Unchanged(session, before, result, port);
    }

    [Fact]
    public void TheOrderMustNameTheExchangeCommodityAndItsStationsBoundPort()
    {
        var session = Active(Exchange() with { Ports = [new("quarry", FakePort.QuarryPort, 1)] });
        var port = new FakePort();
        var before = session.Capture();
        var wrongItem = Trade(session, Buy(session) with { ItemDefinitionId = FakePort.Other }, port);
        Assert.Equal(LedgerCommandRefusal.DomainRejected, wrongItem.Refusal);
        Unchanged(session, before, wrongItem, port);
        var wrongKey = Trade(session, Buy(session) with { PortKey = FakePort.FoundryPort }, port);
        Assert.Equal(LedgerCommandRefusal.PortNotBound, wrongKey.Refusal);
        Unchanged(session, before, wrongKey, port);
        var unbound = Trade(session, Buy(session) with { StationId = "foundry", PortKey = FakePort.FoundryPort }, port,
            new(FakePort.FoundryPort, 1));
        Assert.Equal(LedgerCommandRefusal.PortNotBound, unbound.Refusal);
        Unchanged(session, before, unbound, port);
    }

    [Fact]
    public void AnOrderIdUsedByAFixtureOperationConflicts()
    {
        var id = StationExchange.NewOrderId(1, 0xf1);
        var intent = new FixtureIntent(id, "fixture-key", Item, FixtureDirection.Deposit, 1, 1m, 0);
        var session = Active(fixtureReceipts: [new(intent, FixtureOutcome.Applied, 0, 1, 1m, 1)]);
        var port = new FakePort();
        var before = session.Capture();
        var result = Trade(session, Buy(session) with { OrderId = id }, port);
        Assert.Equal(LedgerCommandRefusal.OperationConflict, result.Refusal);
        Unchanged(session, before, result, port);
    }

    public static TheoryData<string?, double, LedgerCommandRefusal> PresenceCases => new()
    {
        { null, 0, LedgerCommandRefusal.PresenceUnknown },
        { FakePort.FoundryPort, 1, LedgerCommandRefusal.PresenceUnknown },
        { FakePort.QuarryPort, double.NaN, LedgerCommandRefusal.PresenceUnknown },
        { FakePort.QuarryPort, double.PositiveInfinity, LedgerCommandRefusal.PresenceUnknown },
        { FakePort.QuarryPort, -1, LedgerCommandRefusal.PresenceUnknown },
        { FakePort.QuarryPort, 50.01, LedgerCommandRefusal.OutOfRange },
        { FakePort.QuarryPort, 2_000, LedgerCommandRefusal.OutOfRange }
    };

    [Theory]
    [MemberData(nameof(PresenceCases))]
    public void PresenceIsAHostFactBoundToThePortAndFiftyMetres(string? key, double distance, LedgerCommandRefusal expected)
    {
        var session = Active();
        var port = new FakePort();
        var before = session.Capture();
        var presence = key is null ? null : new StationPresence(key, distance);
        var result = session.ApplyStationTrade(Context(session), Buy(session), presence, port);
        Assert.Equal(expected, result.Refusal);
        Unchanged(session, before, result, port);
    }

    // ---- 3. Native read and the exact preflight ---------------------------------------------------------------

    [Fact]
    public void AnUnreadablePortRefusesWithNoEffect()
    {
        var session = Active();
        var before = session.Capture();
        var port = new FakePort { Unavailable = "PortMissing" };
        var result = Trade(session, Buy(session), port);
        Assert.Equal(LedgerCommandRefusal.PortUnavailable, result.Refusal);
        Assert.Equal("PortMissing", result.Error);
        Unchanged(session, before, result, port, observes: 1);

        var throwing = new FakePort { ThrowOnObserve = true };
        result = Trade(session, Buy(session), throwing);
        Assert.Equal(LedgerCommandRefusal.PortUnavailable, result.Refusal);
        Assert.Equal("nativeException:InvalidOperationException", result.Error);
        Unchanged(session, before, result, throwing, observes: 1);
    }

    public static TheoryData<string, PortRefusal> PreflightCases => new()
    {
        { "wrongPort", PortRefusal.WrongPort },
        { "offScene", PortRefusal.NotServerScene },
        { "writersUnknown", PortRefusal.WritersUnknown },
        { "shared", PortRefusal.NotIsolated },
        { "noTraits", PortRefusal.ItemUnknown },
        { "otherTraits", PortRefusal.ItemUnknown },
        { "notStackable", PortRefusal.NotStackable },
        { "divisible", PortRefusal.Divisible },
        { "overMass", PortRefusal.InvalidObservation },
        { "zeroUnitMass", PortRefusal.InvalidObservation },
        { "zeroUnitVolume", PortRefusal.InvalidObservation },
        { "emptyStack", PortRefusal.InvalidObservation },
        { "overSlots", PortRefusal.InvalidObservation },
        { "metadata", PortRefusal.Metadata },
        { "fraction", PortRefusal.FractionalQuantity },
        { "filter", PortRefusal.FilterRejects },
        { "stale", PortRefusal.StaleInventory },
        { "sellTooMany", PortRefusal.InsufficientUnits },
        { "mass", PortRefusal.InsufficientMass },
        { "volume", PortRefusal.InsufficientVolume },
        { "noStackLimit", PortRefusal.StackLimitUnknown },
        { "noSlotLimit", PortRefusal.StackLimitUnknown },
        { "badStackLimit", PortRefusal.InvalidObservation },
        { "overfullStack", PortRefusal.InvalidObservation },
        { "slots", PortRefusal.InsufficientSlots },
        { "slotsDespiteRoomInAStack", PortRefusal.InsufficientSlots },
        // A known stack limit must be sane for a sell too, or verification would quarantine a correct sell.
        { "sellOverfullStack", PortRefusal.InvalidObservation },
        { "sellBadStackLimit", PortRefusal.InvalidObservation }
    };

    [Theory]
    [MemberData(nameof(PreflightCases))]
    public void PreflightRefusesBeforeSettlementAndBeforeAnyEffect(string name, PortRefusal expected)
    {
        var session = Active();
        var port = new FakePort().With((Item, 3));
        var order = Buy(session, units: 5, before: 3);
        switch (name)
        {
            case "wrongPort": port.Key = FakePort.FoundryPort; break;
            case "offScene": port.OnServerScene = false; break;
            case "writersUnknown": port.Writers = PortWriters.Unknown; break;
            case "shared": port.Writers = PortWriters.Shared; break;
            case "noTraits": port.TraitsKnown = false; break;
            case "otherTraits": port.Tamper = o => o with { Item = o.Item! with { DefinitionId = FakePort.Other } }; break;
            case "notStackable": port.Stackable = false; break;
            case "divisible": port.Divisible = true; break;
            case "overMass": port.Tamper = o => o with { MassCurrent = o.MassMax + 1 }; break;
            case "zeroUnitMass": port.Tamper = o => o with { Item = o.Item! with { UnitMass = 0 } }; break;
            case "zeroUnitVolume": port.Tamper = o => o with { Item = o.Item! with { UnitVolume = 0 } }; break;
            case "emptyStack": port.Stacks.Add(new(FakePort.Other, 0, false)); break;
            case "overSlots": port.SlotLimit = 0; break;
            case "metadata": port.Stacks[0] = port.Stacks[0] with { HasMetadata = true }; break;
            case "fraction": port.Stacks[0] = port.Stacks[0] with { Amount = 2.5m }; break;
            case "filter": port.FitsFilter = false; break;
            case "stale": order = order with { ExpectedBeforeUnits = 4 }; break;
            case "sellTooMany": order = Sell(session, units: 4, before: 3); break;
            case "mass": port.MassMax = 6m + 9m; break; // 3 units held (6), 5 more need 10
            case "volume": port.VolumeMax = 1.5m + 2m; break; // 3 held (1.5), 5 more need 2.5
            case "noStackLimit": port.MaxStack = null; break;
            case "noSlotLimit": port.SlotLimit = null; break;
            case "badStackLimit": port.MaxStack = 2.5m; break;
            case "overfullStack": port.MaxStack = 2m; break;
            case "slots": port.SlotLimit = 1; break;
            case "slotsDespiteRoomInAStack": port.SlotLimit = 1; port.MaxStack = 100; break; // 97 free in the stack, no free slot
            case "sellOverfullStack": port.MaxStack = 2m; order = Sell(session, units: 1, before: 3); break;
            case "sellBadStackLimit": port.MaxStack = 0m; order = Sell(session, units: 1, before: 3); break;
            default: throw new ArgumentOutOfRangeException(nameof(name));
        }
        var before = session.Capture();
        var result = Trade(session, order, port);
        Assert.Equal(LedgerCommandRefusal.PortRejected, result.Refusal);
        Assert.Equal(expected, result.PortRefusal);
        Assert.Equal(expected.ToString(), result.Error);
        Unchanged(session, before, result, port, observes: 1);
    }

    [Fact]
    public void ABuyNeedsOneFreeSlotPerStackItWillCreate()
    {
        var session = Active();
        var port = new FakePort { SlotLimit = 3, MaxStack = 10 }.With((FakePort.Other, 1));
        // 2 free slots: 20 units fit, 21 do not.
        var refused = Trade(session, Buy(session, units: 21), port);
        Assert.Equal(PortRefusal.InsufficientSlots, refused.PortRefusal);
        Assert.True(Trade(session, Buy(session, units: 20), port).Accepted);
    }

    // ---- 4. Settlement and the trial encode ------------------------------------------------------------------

    [Fact]
    public void SettlementRefusalsComeBeforeTheEffect()
    {
        var session = Active(state: FrontierState.Fixture() with { Credits = 1m });
        var before = session.Capture();
        var port = new FakePort();
        var limit = Trade(session, Buy(session, limit: 0.01m), port);
        Assert.Equal(LedgerCommandRefusal.DomainRejected, limit.Refusal);
        Assert.Equal("Price rose above your limit.", limit.Error);
        Unchanged(session, before, limit, port, observes: 1);
        var credits = Trade(session, Buy(session), port);
        Assert.Equal("Project account has insufficient credits.", credits.Error);
        Unchanged(session, before, credits, port, observes: 2);
        var floor = Trade(session, Sell(session, limit: 10_000m), port.With((Item, 5)));
        Assert.Equal("Price fell below your limit.", floor.Error);
        Unchanged(session, before, floor, port, observes: 3);
    }

    [Fact]
    public void ATrialEncodeOverTheCapRefusesBeforeTheEffect()
    {
        var ledger = WorldLedger.Create(1, FrontierState.Fixture(), exchange: Exchange());
        var size = WorldLedgerCodec.Encode(ledger).Length;
        var session = Session(ledger, max: size + 64);
        var port = new FakePort();
        var before = session.Capture();
        var result = Trade(session, Buy(session), port);
        Assert.Equal(LedgerCommandRefusal.PayloadTooLarge, result.Refusal);
        Unchanged(session, before, result, port, observes: 1);
    }

    // ---- 5. The effect, verification and quarantine -----------------------------------------------------------

    // Each case names the verification token it must raise. "Only" cases change exactly one thing, so the token is the
    // sole failure: deleting that one check would fail the test.
    public static TheoryData<string, string, bool> UnverifiedCases => new()
    {
        { "partial", "movedAmount", false },
        { "overReported", "movedAmount", true },
        { "zeroButMoved", "movedAmount", true },
        { "throws", "nativeException:InvalidOperationException", true },
        { "afterThrows", "nativeException:InvalidOperationException", true },
        { "afterUnavailable", "afterUnavailable", true },
        { "conveyorMasksPartial", "writers", false },
        { "lostIsolation", "writers", true },
        { "otherStacks", "otherStacks", true },
        { "massDrift", "massDelta", true },
        { "volumeDrift", "volumeDelta", true },
        { "capacity", "capacity", true },
        { "slotLimitChanged", "capacity", true },
        { "wrongPortAfter", "portKey", true },
        { "metadataAfter", "targetMetadata", true },
        { "fractionalTarget", "targetFractional", true },
        { "offSceneAfter", "serverScene", true },
        { "traitsChanged", "itemTraits", true },
        { "overStackLimit", "stackLimit", true },
        { "slotsAfter", "slots", true }
    };

    [Theory]
    [MemberData(nameof(UnverifiedCases))]
    public void AnUnverifiedEffectQuarantinesWithAnUncertainReceiptAndIsNeverReRun(string name, string token, bool only)
    {
        var session = Active();
        var port = new FakePort().With((FakePort.Other, 2));
        var order = Buy(session, units: 10);
        switch (name)
        {
            case "partial": port.Fault = m => { port.Move(6); return 6; }; break;
            case "overReported": port.Fault = m => { port.Move(m.Signed); return m.Units + 1; }; break;
            case "zeroButMoved": port.Fault = m => { port.Move(m.Signed); return 0; }; break;
            case "throws": port.Fault = m => { port.Move(3); throw new InvalidOperationException("native"); }; break;
            case "afterThrows": port.ThrowOnSecondObserve = true; break;
            case "afterUnavailable": port.Concurrent = p => p.Unavailable = "SessionUnloading"; break;
            // The R01 P1 masked case: the add creates only 6 and reports 10, while a conveyor moves 4 in. The net delta
            // matches, but the adapter's isolation fact no longer holds, so it is never marked Applied.
            case "conveyorMasksPartial":
                port.Fault = m => { port.Move(6); return 10; };
                port.Concurrent = p => { p.Move(4); p.Writers = PortWriters.Shared; };
                break;
            case "lostIsolation": port.Concurrent = p => p.Writers = PortWriters.Shared; break;
            // Same other-item total, mass and volume, different stacks.
            case "otherStacks": port.Concurrent = p => { p.Stacks.RemoveAt(0); p.Stacks.Add(new(FakePort.Other, 1, false)); p.Stacks.Add(new(FakePort.Other, 1, false)); }; break;
            case "massDrift": port.Concurrent = p => p.Tamper = o => o with { MassCurrent = o.MassCurrent + 1 }; break;
            case "volumeDrift": port.Concurrent = p => p.Tamper = o => o with { VolumeCurrent = o.VolumeCurrent + 0.5m }; break;
            case "capacity": port.Concurrent = p => p.MassMax = 9_999m; break;
            case "slotLimitChanged": port.Concurrent = p => p.SlotLimit = 30; break;
            case "wrongPortAfter": port.Concurrent = p => p.Key = FakePort.FoundryPort; break;
            case "fractionalTarget": port.Fault = m => { port.Stacks.Add(new(Item, 9.5m, false)); port.Stacks.Add(new(Item, 0.5m, false)); return m.Units; }; break;
            case "slotsAfter":
                port.SlotLimit = 5; // 4 free: preflight needs 1 for 10 units
                port.Fault = m => { for (var i = 0; i < m.Units; i++) port.Stacks.Add(new(Item, 1, false)); return m.Units; };
                break;
            case "metadataAfter": port.Concurrent = p => p.Stacks[^1] = p.Stacks[^1] with { HasMetadata = true }; break;
            case "offSceneAfter": port.Concurrent = p => p.OnServerScene = false; break;
            case "traitsChanged": port.Concurrent = p => p.FitsFilter = false; break;
            case "overStackLimit": break;
            default: throw new ArgumentOutOfRangeException(nameof(name));
        }
        if (name == "overStackLimit")
        {
            // The engine merged into the existing stack past the stack limit: the total is right, the shape is not.
            port.With((Item, 4));
            port.MaxStack = 8;
            order = Buy(session, units: 8, before: 4);
            port.Fault = m =>
            {
                var i = port.Stacks.FindIndex(s => s.DefinitionId == Item);
                port.Stacks[i] = port.Stacks[i] with { Amount = 12 };
                return m.Units;
            };
        }
        var before = session.Capture();
        var result = Trade(session, order, port);
        Assert.Equal(LedgerCommandRefusal.StationUncertain, result.Refusal);
        Assert.True(result.NativeInvoked);
        Assert.Contains(token, result.VerificationFailures);
        if (only) Assert.Equal([token], result.VerificationFailures);
        Assert.Equal(1, port.Applies);
        var quarantined = session.Capture();
        Assert.NotSame(before, quarantined);
        Assert.Same(quarantined, result.Snapshot);
        Assert.Equal(LedgerSessionMode.Quarantined, quarantined.Mode);
        Assert.Equal(WorldLedgerMode.Quarantined, quarantined.Ledger!.Mode);
        Assert.Equal(2, quarantined.Revision);
        // Neither the account nor the station moved; the receipt is the quarantine's witness.
        Assert.Equal(before.Ledger!.State, quarantined.Ledger.State);
        var witness = Assert.Single(quarantined.Ledger.Exchange!.Receipts!);
        Assert.Equal(result.Receipt, witness);
        Assert.Equal((FixtureOutcome.Uncertain, (long?)null, 2L), (witness.Outcome, witness.AfterUnits, witness.Revision));

        // A retry of the same order reports Uncertain and never re-runs; a new order is refused by the quarantine.
        var probe = new FakePort();
        var replay = session.ApplyStationTrade(Context(session), order, null, probe);
        Assert.Equal(LedgerCommandRefusal.StationUncertain, replay.Refusal);
        Assert.True(replay.Replayed);
        Assert.Equal(witness, replay.Receipt);
        Assert.Equal(LedgerCommandRefusal.Quarantined, Trade(session, Buy(session), probe).Refusal);
        Assert.Equal(0, probe.Observes + probe.Applies);
        Assert.Same(quarantined, session.Capture());

        // The quarantine and its witness survive a save and reload.
        var reloaded = new LedgerSessionState(true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        reloaded.Init(quarantined.Text);
        reloaded.MarkReady();
        Assert.Equal(LedgerSessionMode.Quarantined, reloaded.Mode);
        Assert.Equal(LedgerCommandRefusal.StationUncertain, reloaded.ApplyStationTrade(Context(reloaded), order, null, probe).Refusal);
    }

    [Fact]
    public void AnEngineReportedZeroWithAnIdenticalIsolatedReadIsACleanNothingMoved()
    {
        var session = Active();
        var port = new FakePort { Fault = _ => 0m }.With((Item, 3));
        var order = Buy(session, units: 5, before: 3);
        var before = session.Capture();
        var result = Trade(session, order, port);
        Assert.Equal(LedgerCommandRefusal.PortRejected, result.Refusal);
        Assert.Equal(PortRefusal.NothingMoved, result.PortRefusal);
        Assert.True(result.NativeInvoked);
        Assert.Null(result.Receipt);
        Assert.Same(before, session.Capture());
        Assert.Equal(3, port.Units);
        // Nothing was recorded, so the identical order may run again and apply exactly once.
        port.Fault = null;
        var retry = Trade(session, order, port);
        Assert.True(retry.Accepted, retry.Error);
        Assert.False(retry.Replayed);
        Assert.Equal(8, port.Units);
    }

    [Fact]
    public void AZeroReportOnAPortThatLostIsolationIsNotNothingMoved()
    {
        // A masked no-op: the remove reports 0 and the read looks identical, but another writer may have moved the
        // same units the other way. Without isolation it is Uncertain, never a clean refusal.
        var session = Active();
        var port = new FakePort { Fault = _ => 0m, Concurrent = p => p.Writers = PortWriters.Shared }.With((Item, 5));
        var result = Trade(session, Sell(session), port);
        Assert.Equal(LedgerCommandRefusal.StationUncertain, result.Refusal);
        Assert.Equal(LedgerSessionMode.Quarantined, session.Mode);
    }

    // ---- Persistence: replay after reload, forced stop before a save ------------------------------------------

    [Fact]
    public void AnAppliedReceiptReplaysAfterReloadAndAnUnsavedTradeAppliesOnceAfterAForcedStop()
    {
        var session = Active();
        var saved = session.Capture().Text;
        var order = Buy(session);
        var port = new FakePort();
        var applied = Trade(session, order, port);
        Assert.True(applied.Accepted);

        var reloaded = new LedgerSessionState(true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        reloaded.Init(session.Capture().Text);
        reloaded.MarkReady();
        var probe = new FakePort();
        var replay = reloaded.ApplyStationTrade(Context(reloaded), order, null, probe);
        Assert.True(replay.Accepted && replay.Replayed);
        Assert.Equal(applied.Receipt, replay.Receipt);
        Assert.Equal(0, probe.Observes);

        // Stopped before any save: goods and receipt are both absent, so the same order applies exactly once.
        var restarted = new LedgerSessionState(true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        restarted.Init(saved);
        restarted.MarkReady();
        var fresh = new FakePort();
        var again = restarted.ApplyStationTrade(Context(restarted), order, Near, fresh);
        Assert.True(again.Accepted);
        Assert.False(again.Replayed);
        Assert.Equal(5, fresh.Units);
        Assert.True(restarted.ApplyStationTrade(Context(restarted), order, Near, fresh).Replayed);
        Assert.Equal(5, fresh.Units);
    }

    [Fact]
    public void ASeededSequenceConservesPortUnitsPlusStockAndCredits()
    {
        var session = Active();
        var port = new FakePort { SlotLimit = 1_000 };
        var random = new Random(20261205);
        var initial = session.Capture().Ledger!.State;
        var goods = initial.Stations.Sum(s => s.Stock) + (long)port.Units;
        var money = initial.Credits + initial.Stations.Sum(s => s.Credits);
        var (buys, sells) = (0, 0);
        for (var i = 0; i < 200; i++)
        {
            var held = (long)port.Units;
            var units = random.Next(1, 20);
            var order = random.Next(2) == 0 || held < units ? Buy(session, units, held, limit: 10_000m) : Sell(session, units, held);
            var result = Trade(session, order, port);
            if (result.Accepted) { if (order.Side == TradeSide.Buy) buys++; else sells++; }
            var state = session.Capture().Ledger!.State;
            Assert.Equal(goods, state.Stations.Sum(s => s.Stock) + (long)port.Units);
            Assert.Equal(money, state.Credits + state.Stations.Sum(s => s.Credits));
            Assert.True(result.Accepted || result.Refusal == LedgerCommandRefusal.DomainRejected, result.Error);
        }
        Assert.Equal(LedgerSessionMode.Active, session.Mode);
        // Not vacuous: plenty of both sides actually applied.
        Assert.True(buys >= 40 && sells >= 40, $"buys {buys}, sells {sells}");
    }

    // ---- Review follow-ups ----------------------------------------------------------------------------------------

    public static TheoryData<string, string> UnverifiedSellCases => new()
    {
        { "partial", "movedAmount" },
        // A remove of 5 takes only 2 and reports 5, while another writer takes 3: the net delta matches.
        { "masked", "writers" }
    };

    [Theory]
    [MemberData(nameof(UnverifiedSellCases))]
    public void AnUnverifiedSellQuarantinesAndMovesNoCredits(string name, string token)
    {
        var session = Active();
        var port = new FakePort().With((Item, 5));
        port.Fault = name == "partial"
            ? _ => { port.Move(-3); return 3; }
            : _ => { port.Move(-2); return 5; };
        if (name == "masked") port.Concurrent = p => { p.Move(-3); p.Writers = PortWriters.Shared; };
        var before = session.Capture();
        var result = Trade(session, Sell(session), port);
        Assert.Equal(LedgerCommandRefusal.StationUncertain, result.Refusal);
        Assert.Contains(token, result.VerificationFailures);
        Assert.Equal(before.Ledger!.State, session.Capture().Ledger!.State);
        Assert.Equal(LedgerSessionMode.Quarantined, session.Mode);
    }

    [Fact]
    public void ASellThatVerifiablyMovedNothingIsACleanRefusal()
    {
        var session = Active();
        var port = new FakePort { Fault = _ => 0m }.With((Item, 5));
        var before = session.Capture();
        var result = Trade(session, Sell(session), port);
        Assert.Equal(PortRefusal.NothingMoved, result.PortRefusal);
        Assert.Same(before, session.Capture());
        Assert.Equal(5, port.Units);
    }

    [Fact]
    public void ASellWithAnUnknownStackLimitStillTrades()
    {
        // The stack limit only gates a buy (slots); a sell needs none.
        var session = Active();
        var port = new FakePort { MaxStack = null, SlotLimit = null }.With((Item, 5));
        var result = Trade(session, Sell(session), port);
        Assert.True(result.Accepted, result.Error);
    }

    [Fact]
    public void StationStockAndCreditLimitsRefuseBeforeTheEffect()
    {
        var fixture = FrontierState.Fixture();
        var poor = fixture with
        {
            Stations = fixture.Stations.Select(s => s.Id == "quarry" ? s with { Credits = 1m } : s).ToArray()
        };
        var session = Active(state: poor);
        var before = session.Capture();
        var port = new FakePort().With((Item, 5));
        var stock = Trade(session, Buy(session, units: 301, before: 5, limit: 1_000_000m), port);
        Assert.Equal("Station has insufficient stock.", stock.Error);
        Unchanged(session, before, stock, port, observes: 1);
        var credits = Trade(session, Sell(session), port);
        Assert.Equal("Station has insufficient credits.", credits.Error);
        Unchanged(session, before, credits, port, observes: 2);
    }

    [Fact]
    public void AnOrderIdUsedByASimulatedTradeConflictsBeforeAnyPortIo()
    {
        var id = StationExchange.NewOrderId(1, 0x77);
        var state = FrontierState.Fixture();
        var traded = FrontierMarket.Trade(state, state.WorldId, new(id, "quarry", TradeSide.Buy, 1));
        Assert.Null(traded.Error);
        var session = Active(state: traded.State);
        var port = new FakePort();
        var before = session.Capture();
        var result = Trade(session, Buy(session) with { OrderId = id }, port);
        Assert.Equal(LedgerCommandRefusal.OperationConflict, result.Refusal);
        Unchanged(session, before, result, port);
    }

    [Fact]
    public void AnOldResolvedUncertainReceiptMayLeaveAFullRingOfAnActiveLedger()
    {
        var (ledger, _) = FullRing(StationExchange.MaxReceipts);
        var receipts = ledger.Exchange!.Receipts!.ToArray();
        receipts[0] = StationExchange.Uncertain(receipts[0]);
        var session = Session(ledger with { Exchange = ledger.Exchange with { Receipts = receipts } });
        Assert.Equal(LedgerSessionMode.Active, session.Mode);
        var result = Trade(session, Buy(session, units: 1), new FakePort());
        Assert.True(result.Accepted, result.Error);
        Assert.DoesNotContain(session.Capture().Ledger!.Exchange!.Receipts!, r => r.Outcome == FixtureOutcome.Uncertain);
    }

    [Fact]
    public void AnUntestedGameBuildRefusesReplaysUntilThePlayerAllowsIt()
    {
        var paused = false;
        var session = Session(WorldLedger.Create(1, FrontierState.Fixture(), exchange: Exchange()), paused: () => paused);
        var order = Buy(session);
        var applied = Trade(session, order, new FakePort());
        Assert.True(applied.Accepted, applied.Error);
        paused = true;
        var probe = new FakePort();
        Assert.Equal(LedgerCommandRefusal.UntestedGameBuild, session.ApplyStationTrade(Context(session), order, null, probe).Refusal);
        paused = false;
        var replay = session.ApplyStationTrade(Context(session), order, null, probe);
        Assert.True(replay.Replayed && replay.Accepted);
        Assert.Equal(applied.Receipt, replay.Receipt);
        Assert.Equal(0, probe.Observes + probe.Applies);
    }

    [Fact]
    public void ACommandFromAnEngineCallbackDuringTheEffectIsRefused()
    {
        // Monitor is re-entrant: a synchronous callback on the scene thread would otherwise publish, then be overwritten
        // by the outer trade's pre-encoded snapshot.
        var session = Active();
        var nested = new List<LedgerCommandRefusal>();
        var port = new FakePort();
        port.Fault = m =>
        {
            nested.Add(session.Advance(Context(session), 1).Refusal);
            nested.Add(session.ApplyStationTrade(Context(session), Buy(session, units: 1), Near, new FakePort()).Refusal);
            return port.Move(m.Signed);
        };
        var result = Trade(session, Buy(session), port);
        Assert.True(result.Accepted, result.Error);
        Assert.Equal([LedgerCommandRefusal.NativeEffectInProgress, LedgerCommandRefusal.NativeEffectInProgress], nested);
        Assert.Equal(2, session.Capture().Revision);

        // The flag is cleared afterwards, including after an exception (which quarantines).
        Assert.True(session.Advance(Context(session), 1).Accepted);
        var throwing = new FakePort { Fault = _ => throw new InvalidOperationException("native") };
        Assert.Equal(LedgerCommandRefusal.StationUncertain, Trade(session, Buy(session), throwing).Refusal);
        Assert.NotEqual(LedgerCommandRefusal.NativeEffectInProgress, session.Advance(Context(session), 1).Refusal);
    }


    // Re-review A: a write that re-entered during the FIRST read used to be accepted and then silently overwritten by
    // the trade's snapshot (Advance(3) published rev 2 with Tick 3; the trade published rev 2 with Tick 0).
    public static TheoryData<string> ReentryPoints => new() { "firstRead", "effect", "secondRead" };

    [Theory]
    [MemberData(nameof(ReentryPoints))]
    public void AWriteReEnteringDuringAnyPortCallIsRefusedAndNoUpdateIsLost(string point)
    {
        var session = Active();
        var tick = session.Capture().Ledger!.State.Tick;
        var nested = new List<LedgerCommandResult>();
        var port = new FakePort();
        void Reenter() => nested.Add(session.Advance(Context(session), 3));
        if (point == "effect") port.Fault = m => { Reenter(); return port.Move(m.Signed); };
        else port.OnObserve = p => { if ((p.Applies == 0) == (point == "firstRead")) Reenter(); };
        var result = Trade(session, Buy(session), port);
        Assert.True(result.Accepted, result.Error);
        var refused = Assert.Single(nested);
        Assert.Equal(LedgerCommandRefusal.NativeEffectInProgress, refused.Refusal);
        // Nothing was accepted and then overwritten: the published ledger is exactly the trade on top of the start.
        var published = session.Capture().Ledger!;
        Assert.Equal((2L, tick), (published.Revision, published.State.Tick));
        Assert.Same(result.Snapshot, session.Capture());
        // Afterwards the same write applies on top of the trade.
        var later = session.Advance(Context(session), 3);
        Assert.True(later.Accepted);
        Assert.Equal((3L, tick + 3), (session.Capture().Revision, session.Capture().Ledger!.State.Tick));
        Assert.Single(session.Capture().Ledger!.Exchange!.Receipts!);
    }

    [Fact]
    public void ARefusedOrUnreadablePortClearsTheInProgressGuard()
    {
        var session = Active();
        Assert.Equal(PortRefusal.WritersUnknown,
            Trade(session, Buy(session), new FakePort { Writers = PortWriters.Unknown }).PortRefusal);
        Assert.Equal(LedgerCommandRefusal.PortUnavailable, Trade(session, Buy(session), new FakePort { ThrowOnObserve = true }).Refusal);
        Assert.True(session.Advance(Context(session), 1).Accepted);
    }

    [Fact]
    public void AFixtureOperationAlsoRefusesReEntrantWrites()
    {
        var session = Active(fixtureReceipts: null);
        var fixture = new FakeFixture();
        var nested = new List<LedgerCommandRefusal>();
        fixture.Fault = intent =>
        {
            nested.Add(session.Advance(Context(session), 3).Refusal);
            return fixture.Move(intent.Units);
        };
        var grant = FixtureWriteGrant.TryCreate(FakeFixture.Key, session.SessionGeneration)!;
        var intent = new FixtureIntent(Guid.NewGuid(), FakeFixture.Key, FakeFixture.Item, FixtureDirection.Deposit, 5, 12.50m, 1);
        var result = session.ApplyFixture(Context(session), grant, intent, fixture);
        Assert.True(result.Accepted, result.Error);
        Assert.Equal([LedgerCommandRefusal.NativeEffectInProgress], nested);
        Assert.True(session.Advance(Context(session), 1).Accepted);
    }

    // Re-review C: one ID, one operation, across the fixture and station journals.
    [Fact]
    public void AFixtureOperationUnderAStationOrderIdConflictsCleanly()
    {
        var (ledger, orders) = FullRing(2);
        var session = Session(ledger);
        var fixture = new FakeFixture();
        var grant = FixtureWriteGrant.TryCreate(FakeFixture.Key, session.SessionGeneration)!;
        var intent = new FixtureIntent(orders[1].OrderId, FakeFixture.Key, FakeFixture.Item, FixtureDirection.Deposit, 5, 12.50m, 1);
        var before = session.Capture();
        var result = session.ApplyFixture(Context(session), grant, intent, fixture);
        Assert.Equal(LedgerCommandRefusal.OperationConflict, result.Refusal);
        Assert.Same(before, session.Capture());
        Assert.Equal((0, 0), (fixture.Observes, fixture.Applies));
    }

    // Re-review B: decimal + rounds silently past 28 significant digits. A delta that only matches after rounding is
    // not an exact delta.
    [Theory]
    [InlineData("mass")]
    [InlineData("volume")]
    public void VerificationRefusesADeltaThatOnlyMatchesAfterRounding(string quantity)
    {
        const decimal precise = 1.2345678901234567890123456789m; // 29 significant digits: + 70 must round
        var port = new FakePort { UnitMass = 7m, UnitVolume = 7m };
        var move = new PortMove(FakePort.QuarryPort, Item, 10, true);
        var before = port.Observe(FakePort.QuarryPort, Item).Observation!;
        port.Move(10);
        var after = port.Observe(FakePort.QuarryPort, Item).Observation!;
        Assert.Empty(PortVerification.Check(before, after, move, 10));
        var rounded = precise + 70m;
        (before, after) = quantity == "mass"
            ? (before with { MassCurrent = precise }, after with { MassCurrent = rounded })
            : (before with { VolumeCurrent = precise }, after with { VolumeCurrent = rounded });
        Assert.Equal([quantity + "Delta"], PortVerification.Check(before, after, move, 10));
    }

    [Fact]
    public void PreflightRefusesABuyWhoseNewTotalWouldRound()
    {
        var session = Active();
        var port = new FakePort { UnitMass = 7m, Tamper = o => o with { MassCurrent = 1.2345678901234567890123456789m } };
        var before = session.Capture();
        var result = Trade(session, Buy(session, units: 10), port);
        Assert.Equal(PortRefusal.InvalidObservation, result.PortRefusal);
        Unchanged(session, before, result, port, observes: 1);
    }

    // ---- R01 N1b: mass-only ports and iron ore (Divisible, 1e-6 quantum) ----------------------------------------

    [Fact]
    public void AMassOnlyPortBuysAndSellsWithNoVolumeReadings()
    {
        var session = Active();
        var port = new FakePort().MassOnly();
        var buy = Trade(session, Buy(session, units: 10), port);
        Assert.True(buy.Accepted, buy.Error);
        Assert.True(buy.Before!.MassOnly && buy.After!.MassOnly);
        Assert.Null(buy.Before.Item!.UnitVolume);
        var sell = Trade(session, Sell(session, units: 4, before: 10), port);
        Assert.True(sell.Accepted, sell.Error);
        Assert.Equal(6, port.Units);
        Assert.Equal(3, session.Capture().Revision);
    }

    [Theory]
    [InlineData("volumeMaxOnly")]
    [InlineData("volumeCurrentOnly")]
    [InlineData("unitVolumeOnly")]
    [InlineData("noUnitVolume")]
    [InlineData("noVolumeCurrent")]
    [InlineData("noVolumeMax")]
    [InlineData("unknownVolumesNotMassOnly")]
    [InlineData("massOnlyWithAllVolumes")]
    public void AMixOfKnownAndNullVolumesIsAnInvalidRead(string name)
    {
        var session = Active();
        var port = new FakePort().With((Item, 3));
        switch (name)
        {
            case "volumeMaxOnly": port.MassOnly(); port.Tamper = o => o with { VolumeMax = 100m }; break;
            case "volumeCurrentOnly": port.MassOnly(); port.Tamper = o => o with { VolumeCurrent = 0m }; break;
            case "unitVolumeOnly": port.MassOnly(); port.Tamper = o => o with { Item = o.Item! with { UnitVolume = 0.5m } }; break;
            case "noUnitVolume": port.Tamper = o => o with { Item = o.Item! with { UnitVolume = null } }; break;
            case "noVolumeCurrent": port.Tamper = o => o with { VolumeCurrent = null }; break;
            case "noVolumeMax": port.Tamper = o => o with { VolumeMax = null }; break;
            // An adapter that failed to read volume: all three null, but no positive mass-only fact. Unknown, not "no limit".
            case "unknownVolumesNotMassOnly": port.MassOnly(); port.MassOnlyContainer = false; break;
            case "massOnlyWithAllVolumes": port.MassOnlyContainer = true; break;
        }
        var before = session.Capture();
        var result = Trade(session, Buy(session, units: 5, before: 3), port);
        Assert.Equal(PortRefusal.InvalidObservation, result.PortRefusal);
        Unchanged(session, before, result, port, observes: 1);
    }

    [Fact]
    public void AMassOnlyPortStillRefusesABuyOverItsMassLimit()
    {
        var session = Active();
        var port = new FakePort { MassMax = 9m }.MassOnly(); // 5 units need 10
        var before = session.Capture();
        var result = Trade(session, Buy(session), port);
        Assert.Equal(PortRefusal.InsufficientMass, result.PortRefusal);
        Unchanged(session, before, result, port, observes: 1);
    }

    [Theory]
    [InlineData("volumeAppears", "volumeDelta")]
    [InlineData("volumeMaxAppears", "capacity")]
    [InlineData("massOnlyFactLost", "capacity")]
    public void AMassOnlyPortThatReadsAVolumeAfterTheEffectQuarantines(string name, string token)
    {
        var session = Active();
        var port = new FakePort().MassOnly();
        port.Concurrent = p => p.Tamper = name switch
        {
            "volumeAppears" => o => o with { VolumeCurrent = 0m },
            "volumeMaxAppears" => o => o with { VolumeMax = 100m },
            _ => o => o with { MassOnly = false },
        };
        var result = Trade(session, Buy(session), port);
        Assert.Equal(LedgerCommandRefusal.StationUncertain, result.Refusal);
        Assert.Contains(token, result.VerificationFailures);
        Assert.Equal(LedgerSessionMode.Quarantined, session.Mode);
    }

    [Fact]
    public void OreWithFractionalStacksSellsWholeUnitsAndLeavesTheFractionBehind()
    {
        var session = Active();
        var port = new FakePort().Ore().With((Item, 2m), (Item, 0.5m), (Item, 0.000001m));
        // Exact total 2.500001: BeforeUnits is its floor, 2.
        var result = Trade(session, Sell(session, units: 2, before: 2), port);
        Assert.True(result.Accepted, result.Error);
        Assert.Equal((2L, (long?)0L), (result.Receipt!.BeforeUnits, result.Receipt.AfterUnits));
        Assert.Equal(0.500001m, port.Units);
        Assert.Equal(0.500001m, result.After!.MassCurrent);
        // No whole unit is left, so the fraction cannot be sold.
        var left = new FakePort().Ore();
        left.Stacks.AddRange(port.Stacks);
        var before = session.Capture();
        var none = Trade(session, Sell(session, units: 1, before: 0), left);
        Assert.Equal(PortRefusal.InsufficientUnits, none.PortRefusal);
        Unchanged(session, before, none, left, observes: 1);
    }

    [Fact]
    public void OreBuysWholeUnitsIntoAPortHoldingAFraction()
    {
        var session = Active();
        var port = new FakePort().Ore().With((Item, 0.75m));
        var result = Trade(session, Buy(session, units: 3, before: 0), port);
        Assert.True(result.Accepted, result.Error);
        Assert.Equal((0L, (long?)3L), (result.Receipt!.BeforeUnits, result.Receipt.AfterUnits));
        Assert.Equal(3.75m, port.Units);
    }

    [Theory]
    [InlineData(3L, true)]
    [InlineData(2L, false)]
    public void OreExpectedBeforeUnitsIsMatchedAgainstTheFloorOfTheExactTotal(long expected, bool stale)
    {
        var session = Active();
        var port = new FakePort().Ore().With((Item, 2.999999m));
        var before = session.Capture();
        var result = Trade(session, Sell(session, units: 1, before: expected), port);
        if (!stale) { Assert.True(result.Accepted, result.Error); Assert.Equal(1.999999m, port.Units); return; }
        Assert.Equal(PortRefusal.StaleInventory, result.PortRefusal);
        Unchanged(session, before, result, port, observes: 1);
    }

    [Theory]
    [InlineData("quantumUnknown", PortRefusal.Divisible)]
    [InlineData("coarserQuantum", PortRefusal.Divisible)]
    [InlineData("finerQuantum", PortRefusal.Divisible)]
    [InlineData("offQuantumStack", PortRefusal.FractionalQuantity)]
    [InlineData("indivisibleFraction", PortRefusal.FractionalQuantity)]
    public void OnlyTheProvenQuantumAllowsFractionalStacks(string name, PortRefusal expected)
    {
        var session = Active();
        var port = new FakePort().Ore().With((Item, 2.5m));
        switch (name)
        {
            case "quantumUnknown": port.Quantum = null; break;
            case "coarserQuantum": port.Quantum = 0.001m; break;
            case "finerQuantum": port.Quantum = 0.0000001m; break;
            case "offQuantumStack": port.Stacks.Add(new(Item, 0.0000005m, false)); break;
            case "indivisibleFraction": port.Divisible = false; break;
        }
        var before = session.Capture();
        var result = Trade(session, Sell(session, units: 1, before: 2), port);
        Assert.Equal(expected, result.PortRefusal);
        Unchanged(session, before, result, port, observes: 1);
    }

    [Fact]
    public void OreTradesOnAPortWithKnownVolumes()
    {
        var session = Active();
        var port = new FakePort { Divisible = true, Quantum = PortItemTraits.ProvenQuantum, UnitMass = 1m, UnitVolume = 0.37m }
            .With((Item, 1.25m));
        var buy = Trade(session, Buy(session, units: 2, before: 1), port);
        Assert.True(buy.Accepted, buy.Error);
        Assert.False(buy.After!.MassOnly);
        Assert.Equal(3.25m * 0.37m, buy.After.VolumeCurrent);
        var sell = Trade(session, Sell(session, units: 3, before: 3), port);
        Assert.True(sell.Accepted, sell.Error);
        Assert.Equal(0.25m, port.Units);
    }

    [Fact]
    public void AQuantumChangeBetweenTheReadsQuarantines()
    {
        var session = Active();
        var port = new FakePort().Ore().With((Item, 2.5m));
        port.Concurrent = p => p.Quantum = 0.001m;
        var result = Trade(session, Sell(session, units: 1, before: 2), port);
        Assert.Equal(LedgerCommandRefusal.StationUncertain, result.Refusal);
        Assert.Contains("itemTraits", result.VerificationFailures);
        Assert.Equal(LedgerSessionMode.Quarantined, session.Mode);
    }

    [Fact]
    public void TheProvenQuantumIsTenToTheMinusProvenPlaces()
    {
        var quantum = 1m;
        for (var i = 0; i < PortItemTraits.ProvenPlaces; i++) quantum /= 10m;
        Assert.Equal(PortItemTraits.ProvenQuantum, quantum);
    }

    [Theory]
    [InlineData("partialReportedAsAll", "targetDelta")]
    [InlineData("partialReportedExactly", "movedAmount")]
    [InlineData("conveyorMasksPartial", "writers")]
    [InlineData("offQuantumAfter", "targetFractional")]
    public void AMaskedOrPartialOreEffectStillGoesUncertain(string name, string token)
    {
        var session = Active();
        var port = new FakePort().Ore().With((Item, 2.5m));
        var order = Sell(session, units: 2, before: 2);
        switch (name)
        {
            // The engine removed 1.5 of the 2: the remaining 1.0 holds a whole unit, so nothing looks fractional.
            case "partialReportedAsAll": port.Fault = m => { port.Remove(1.5m); return 2m; }; break;
            case "partialReportedExactly": port.Fault = m => { port.Remove(1.5m); return 1.5m; }; break;
            // A partial removal of 1.5 masked by another writer taking 0.5: the net delta matches, isolation does not.
            case "conveyorMasksPartial":
                port.Fault = m => { port.Remove(1.5m); return 2m; };
                port.Concurrent = p => { p.Remove(0.5m); p.Writers = PortWriters.Shared; };
                break;
            case "offQuantumAfter":
                port.Fault = m => { port.Remove(2m); port.Remove(0.0000005m); port.Stacks.Add(new(Item, 0.0000005m, false)); return 2m; };
                break;
        }
        var result = Trade(session, order, port);
        Assert.Equal(LedgerCommandRefusal.StationUncertain, result.Refusal);
        Assert.Contains(token, result.VerificationFailures);
        Assert.True(result.NativeInvoked);
        Assert.Equal(LedgerSessionMode.Quarantined, session.Mode);
        Assert.Equal(FixtureOutcome.Uncertain, result.Receipt!.Outcome);
    }

    // ---- Source policy ------------------------------------------------------------------------------------------

    private static string Repo()
    {
        var directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Plugin")))
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException();
        return directory;
    }

    [Fact]
    public void TheStationWritePathIsPlayerSourceInternalUncalledAndFreeOfDevTypes()
    {
        var root = Repo();
        var shared = Path.Combine(root, "src", "IndustrialFrontier.SE2");
        var station = File.ReadAllText(Path.Combine(shared, "LedgerSessionState.Station.cs"));
        var seam = File.ReadAllText(Path.Combine(shared, "StationPort.cs"));
        Assert.Contains("internal StationTradeResult ApplyStationTrade(", station);
        // Player sources must not lean on the Dev-only fixture write path or name a native API.
        var devTypes = new Regex(@"\b(IFixtureInventory|FixtureObservation|FixtureStack|FixtureItemTraits|FixtureRead|FixturePreflight|FixtureVerification|FixtureWriteGrant|FixtureRefusal|FixtureCommandResult|ApplyFixture)\b");
        Assert.DoesNotMatch(devTypes, station);
        Assert.DoesNotMatch(devTypes, seam);
        Assert.DoesNotMatch(new Regex(@"Keen\.|VRage|System\.Reflection|BindingFlags|HarmonyLib"), station + seam);

        // Listed in the Player group of the plugin's explicit source list (not the Dev group).
        var props = File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin", "PluginSources.props"));
        var devGroup = Regex.Match(props, @"<ItemGroup Condition=""'\$\(Configuration\)' == 'Dev'"">(.*?)</ItemGroup>", RegexOptions.Singleline).Groups[1].Value;
        foreach (var file in new[] { "LedgerSessionState.Station.cs", "StationPort.cs", "ExactTransferArithmetic.cs", "LedgerSessionState.Exchange.cs", "PortKey.cs" })
        {
            Assert.Contains($"$(IFSharedDir){file}", props);
            Assert.DoesNotContain(file, devGroup);
        }

        // R01 capture-thread gate: the only production caller is the N1d ExchangeHost, which the Player build never builds
        // (its provider stays unavailable until W2 measures capture; only the Dev build selects the retail provider). The
        // one retail adapter is N1c's ExchangePorts.BoundPort (engine-free, re-observes before its one move); the host's
        // own MissingPort only refuses.
        var production = new[] { "IndustrialFrontier.SE2", "IndustrialFrontier.SE2.Plugin", "IndustrialFrontier.SE2.LedgerDriver", "IndustrialFrontier.Core" }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(root, "src", d), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToArray();
        var host = Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin", "ExchangeHost.cs");
        Assert.Equal([host], production.Where(f => File.ReadAllText(f).Contains(".ApplyStationTrade(", StringComparison.Ordinal)));
        var adapter = Path.Combine(root, "src", "IndustrialFrontier.SE2", "ExchangePortAdapter.cs");
        // R01 W3: the Dev-only driver's W3 probe wraps a bound port for its quarantine case; the wrapper passes the host's one
        // Apply through unchanged (LedgerW3GuardTests pins it) and never ships (Dev driver only).
        var w3 = Path.Combine(root, "src", "IndustrialFrontier.SE2.LedgerDriver", "LedgerW3Probe.Dev.cs");
        Assert.Equal(new[] { host, adapter, w3 }.Order(StringComparer.Ordinal),
            production.Where(f => Regex.IsMatch(File.ReadAllText(f), @":\s*IPortInventory\b")).Order(StringComparer.Ordinal));
        Assert.Single(Regex.Matches(File.ReadAllText(w3), @":\s*IPortInventory\b"));
        Assert.Contains("private sealed class LyingPort(IPortInventory port) : IPortInventory", File.ReadAllText(w3));
        Assert.Single(Regex.Matches(File.ReadAllText(adapter), @":\s*IPortInventory\b"));
        Assert.Contains("internal sealed class BoundPort(IExchangePortWorld world, string boundKey) : IPortInventory", File.ReadAllText(adapter));
        var hostSource = File.ReadAllText(host);
        Assert.Single(Regex.Matches(hostSource, @":\s*IPortInventory\b"));
        Assert.Contains("private sealed class MissingPort : IPortInventory", hostSource);
        Assert.Contains("FallbackProvider => UnavailableExchangePortProvider.Instance;", hostSource);
    }
}
