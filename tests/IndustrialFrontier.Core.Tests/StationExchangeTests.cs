using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.Core.Tests;

public sealed class StationExchangeTests
{
    private const string Item = "248b2687-a9c6-4806-8c55-d0fe4ba65784";
    private const string Port = "station-port-1";

    private static StationOrder Order(TradeSide side, long units, long expectedBefore, decimal limit, string station = "foundry",
        Guid? id = null, long revision = 0) => new(id ?? Id(revision), station, side, units, limit, Port, Item, expectedBefore, revision);

    private static readonly Random Nonces = new(20261205);

    // A bound ID for a valid revision; an unbound random one for the out-of-range revisions CheckOrder must refuse.
    private static Guid Id(long revision) => revision is >= 0 and < long.MaxValue
        ? StationExchange.NewOrderId(revision, (ulong)Nonces.NextInt64(1, long.MaxValue))
        : Guid.NewGuid();

    private static decimal Money(FrontierState state) => state.Credits + state.Stations.Sum(s => s.Credits);
    private static long Stock(FrontierState state) => state.Stations.Sum(s => s.Stock);

    private static (FrontierState State, StationReceipt Receipt) Settled(StationSettlement result)
    {
        Assert.Null(result.Error);
        Assert.NotNull(result.Receipt);
        FrontierMarket.Validate(result.State);
        return (result.State, result.Receipt!);
    }

    private static void Refused(FrontierState state, StationSettlement result, string contains)
    {
        Assert.False(result.Success);
        Assert.Null(result.Receipt);
        Assert.Same(state, result.State);
        Assert.Contains(contains, result.Error);
    }

    [Fact]
    public void SellPaysTheQuotedBidAndConservesGoodsAndCredits()
    {
        var state = FrontierState.Fixture();
        var quote = FrontierMarket.Quote(state, "foundry", TradeSide.Sell, 20);
        var order = Order(TradeSide.Sell, 20, 30, quote.Total);
        var (after, receipt) = Settled(StationExchange.Settle(state, null, order, 30, 1));

        Assert.Equal(quote.Total, receipt.Total);
        Assert.Equal(FixtureOutcome.Applied, receipt.Outcome);
        Assert.Equal(30, receipt.BeforeUnits);
        Assert.Equal(10, receipt.AfterUnits);
        Assert.Equal(state.Credits + quote.Total, after.Credits);
        Assert.Equal(60, after.Stations[1].Stock);
        Assert.Equal(Money(state), Money(after));
        // Port units plus station stock are conserved: 20 left the port and entered the station.
        Assert.Equal(Stock(state) + 30, Stock(after) + receipt.AfterUnits);
        // The simulated trader is untouched: no cargo, no location check, no simulated receipt.
        Assert.Equal(state.Cargo, after.Cargo);
        Assert.Equal(state.Location, after.Location);
        Assert.Empty(after.Receipts);
    }

    [Fact]
    public void BuyChargesTheQuotedAskAndFillsThePort()
    {
        var state = FrontierState.Fixture();
        var quote = FrontierMarket.Quote(state, "quarry", TradeSide.Buy, 25);
        var (after, receipt) = Settled(StationExchange.Settle(state, null, Order(TradeSide.Buy, 25, 0, quote.Total, "quarry", revision: 6), 0, 7));
        Assert.Equal(25, receipt.AfterUnits);
        Assert.Equal(7, receipt.Revision);
        Assert.Equal(state.Credits - quote.Total, after.Credits);
        Assert.Equal(275, after.Stations[0].Stock);
        Assert.Equal(Money(state), Money(after));
    }

    [Fact]
    public void PhysicalRoundTripAtOneStationLosesTheSpread()
    {
        var state = FrontierState.Fixture() with { Credits = 100_000m };
        var buyQuote = FrontierMarket.Quote(state, "quarry", TradeSide.Buy, 50).Total;
        var (bought, first) = Settled(StationExchange.Settle(state, null, Order(TradeSide.Buy, 50, 0, buyQuote, "quarry"), 0, 1));
        var sellQuote = FrontierMarket.Quote(bought, "quarry", TradeSide.Sell, 50).Total;
        var (sold, _) = Settled(StationExchange.Settle(bought, [first], Order(TradeSide.Sell, 50, 50, sellQuote, "quarry", revision: 1), 50, 2));
        Assert.True(sold.Credits < state.Credits);
        Assert.Equal(state.Stations[0].Stock, sold.Stations[0].Stock);
        Assert.Equal(Money(state), Money(sold));
    }

    [Fact]
    public void PriceLimitsGuardBothSides()
    {
        var state = FrontierState.Fixture();
        var sell = FrontierMarket.Quote(state, "foundry", TradeSide.Sell, 10).Total;
        Refused(state, StationExchange.Settle(state, null, Order(TradeSide.Sell, 10, 10, sell + 0.01m), 10, 1), "below your limit");
        var buy = FrontierMarket.Quote(state, "quarry", TradeSide.Buy, 10).Total;
        Refused(state, StationExchange.Settle(state, null, Order(TradeSide.Buy, 10, 0, buy - 0.01m, "quarry"), 0, 1), "above your limit");
        // A looser limit settles at the actual quote, never at the limit.
        var (_, receipt) = Settled(StationExchange.Settle(state, null, Order(TradeSide.Buy, 10, 0, buy + 100m, "quarry"), 0, 1));
        Assert.Equal(buy, receipt.Total);
    }

    [Fact]
    public void ConsumptionBetweenQuoteAndConfirmCanTripTheLimit()
    {
        var state = FrontierState.Fixture();
        var seen = FrontierMarket.Quote(state, "quarry", TradeSide.Buy, 10).Total;
        // Fifty ticks of consumption shrink quarry stock, so the ask rises above what the player saw.
        var later = FrontierMarket.Advance(state, 50).State;
        Refused(later, StationExchange.Settle(later, null, Order(TradeSide.Buy, 10, 0, seen, "quarry"), 0, 1), "above your limit");
    }

    [Fact]
    public void RefusesStalePortQuantityAndInsufficientPortUnits()
    {
        var state = FrontierState.Fixture();
        Refused(state, StationExchange.Settle(state, null, Order(TradeSide.Sell, 5, 10, 1m), 9, 1), "changed since it was observed");
        Refused(state, StationExchange.Settle(state, null, Order(TradeSide.Sell, 11, 10, 1m), 10, 1), "insufficient units");
    }

    [Fact]
    public void RefusesStationAndAccountLimits()
    {
        var state = FrontierState.Fixture();
        Refused(state, StationExchange.Settle(state, null, Order(TradeSide.Buy, 301, 0, 1_000_000m, "quarry"), 0, 1), "insufficient stock");
        var poor = state with { Credits = 1m };
        Refused(poor, StationExchange.Settle(poor, null, Order(TradeSide.Buy, 10, 0, 1_000m, "quarry"), 0, 1), "insufficient credits");
        var broke = state with { Stations = [state.Stations[0], state.Stations[1] with { Credits = 1m }] };
        Refused(broke, StationExchange.Settle(broke, null, Order(TradeSide.Sell, 10, 10, 1m), 10, 1), "Station has insufficient credits");
        var full = state with { Stations = [state.Stations[0], state.Stations[1] with { Stock = 1_000 }] };
        Refused(full, StationExchange.Settle(full, null, Order(TradeSide.Sell, 1, 1, 0.01m), 1, 1), "cargo is full");
        Refused(state, StationExchange.Settle(state, null, Order(TradeSide.Sell, 1, 1, 1m, "nowhere"), 1, 1), "Unknown station");
    }

    [Theory]
    [InlineData(0L)] [InlineData(10_001L)]
    public void RefusesInvalidQuantities(long units)
    {
        var state = FrontierState.Fixture();
        Refused(state, StationExchange.Settle(state, null, Order(TradeSide.Sell, units, 20_000, 1m), 20_000, 1), "Units must be");
    }

    [Fact]
    public void CheckOrderRejectsMalformedFields()
    {
        var good = Order(TradeSide.Sell, 1, 1, 1m);
        Assert.Null(StationExchange.CheckOrder(good));
        Assert.NotNull(StationExchange.CheckOrder(null));
        Assert.NotNull(StationExchange.CheckOrder(good with { OrderId = Guid.Empty }));
        Assert.NotNull(StationExchange.CheckOrder(good with { StationId = "" }));
        Assert.NotNull(StationExchange.CheckOrder(good with { Side = (TradeSide)7 }));
        Assert.NotNull(StationExchange.CheckOrder(good with { LimitTotal = 0m }));
        Assert.NotNull(StationExchange.CheckOrder(good with { LimitTotal = 1.001m }));
        Assert.NotNull(StationExchange.CheckOrder(good with { PortKey = "has space" }));
        Assert.NotNull(StationExchange.CheckOrder(good with { PortKey = new string('k', 257) }));
        Assert.NotNull(StationExchange.CheckOrder(good with { ItemDefinitionId = "not-a-guid" }));
        Assert.NotNull(StationExchange.CheckOrder(good with { ItemDefinitionId = Guid.Empty.ToString() }));
        Assert.NotNull(StationExchange.CheckOrder(good with { ExpectedBeforeUnits = -1 }));
    }

    [Fact]
    public void OrderIdNamesOneOrderForeverAcrossBothJournals()
    {
        var state = FrontierState.Fixture();
        var order = Order(TradeSide.Sell, 5, 5, 1m);
        var (after, receipt) = Settled(StationExchange.Settle(state, null, order, 5, 1));
        Assert.Equal((FixtureReplay.Replay, receipt), StationExchange.Lookup([receipt], order));
        Assert.Equal(FixtureReplay.Conflict, StationExchange.Lookup([receipt], order with { Units = 4 }).Kind);
        Refused(after, StationExchange.Settle(after, [receipt], order, 0, 2), "already has a receipt");

        // An ID already used by a simulated FrontierMarket trade cannot be reused for a station order.
        var traded = FrontierMarket.Trade(state, state.WorldId, new(Id(0), "quarry", TradeSide.Buy, 1)).State;
        var reused = Order(TradeSide.Sell, 1, 1, 1m, id: traded.Receipts[0].Intent.CommandId);
        Refused(traded, StationExchange.Settle(traded, null, reused, 1, 1), "simulated trade");
    }

    [Fact]
    public void RevisionsMustIncreaseAndAnOrderAppliesOnlyAtItsOwnRevision()
    {
        var state = FrontierState.Fixture();
        var (_, first) = Settled(StationExchange.Settle(state, null, Order(TradeSide.Sell, 1, 5, 1m, revision: 2), 5, 3));
        Assert.Equal(StationExchange.HostAccountId, first.AccountId);
        Refused(state, StationExchange.Settle(state, [first], Order(TradeSide.Sell, 1, 4, 1m, revision: 2), 4, 3), "revision must increase");
        Refused(state, StationExchange.Settle(state, null, Order(TradeSide.Sell, 1, 4, 1m), 4, 0), "revision must increase");
        // An order made against revision 3 cannot apply as revision 5 (or 3): the player saw an older ledger.
        Refused(state, StationExchange.Settle(state, [first], Order(TradeSide.Sell, 1, 4, 1m, revision: 3), 4, 5), "ledger changed");
        Refused(state, StationExchange.Settle(state, [first], Order(TradeSide.Sell, 1, 4, 1m, revision: 4), 4, 4), "ledger changed");
        Settled(StationExchange.Settle(state, [first], Order(TradeSide.Sell, 1, 4, 1m, revision: 4), 4, 5));
        Refused(state, StationExchange.Settle(state, null, Order(TradeSide.Sell, 1, 4, 1m), 4, 1, "has space"), "account is required");
        Assert.NotNull(StationExchange.CheckOrder(Order(TradeSide.Sell, 1, 4, 1m, revision: -1)));
        Assert.NotNull(StationExchange.CheckOrder(Order(TradeSide.Sell, 1, 4, 1m, revision: long.MaxValue)));
    }

    // Settles count real sell/buy pairs at consecutive revisions, appending each receipt to the ring.
    private static (FrontierState State, StationReceipt[] Journal, long Port, List<StationOrder> Orders) Trade(int count)
    {
        var state = FrontierState.Fixture() with { Credits = 1_000_000m };
        StationReceipt[]? journal = null;
        var orders = new List<StationOrder>();
        long port = 10;
        for (var revision = 0L; revision < count; revision++)
        {
            var side = revision % 2 == 0 ? TradeSide.Sell : TradeSide.Buy;
            var order = Order(side, 1, port, side == TradeSide.Buy ? 1_000m : 0.01m, "quarry", revision: revision);
            var (next, receipt) = Settled(StationExchange.Settle(state, journal, order, port, revision + 1));
            var appended = StationExchange.Append(journal, receipt, WorldLedgerMode.Active);
            Assert.Null(appended.Error);
            (state, journal, port) = (next, appended.Journal, receipt.AfterUnits!.Value);
            orders.Add(order);
        }
        return (state, journal!, port, orders);
    }

    [Fact]
    public void OrderIdsAreBoundToTheirRevision()
    {
        var id = StationExchange.NewOrderId(10, 0xabcdefUL);
        Assert.Equal("00000000-0000-000a-0000-000000abcdef", id.ToString());
        Assert.Equal(10, StationExchange.BoundRevision(id));
        Assert.Equal(long.MaxValue - 1, StationExchange.BoundRevision(StationExchange.NewOrderId(long.MaxValue - 1, ulong.MaxValue)));
        Assert.Null(StationExchange.BoundRevision(new Guid("00000000-0000-000a-0000-000000000000"))); // zero nonce
        Assert.Null(StationExchange.BoundRevision(new Guid("80000000-0000-0000-0000-000000000001"))); // negative revision
        Assert.Throws<ArgumentOutOfRangeException>(() => StationExchange.NewOrderId(-1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => StationExchange.NewOrderId(long.MaxValue, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => StationExchange.NewOrderId(0, 0));

        var order = Order(TradeSide.Sell, 1, 1, 1m, revision: 10);
        Assert.Null(StationExchange.CheckOrder(order));
        // The same ID with any other revision is malformed, so it can never be re-sent against a fresher ledger.
        Assert.Contains("not bound", StationExchange.CheckOrder(order with { ExpectedRevision = 11 }));
        Assert.Contains("not bound", StationExchange.CheckOrder(order with { OrderId = Guid.NewGuid() }));
    }

    [Fact]
    public void ALostResponseRetryGetsItsOriginalReceiptAtAnyLaterRevision()
    {
        // Applied at r10 -> r11, the response is lost, and 50 more trades publish before the identical retry.
        var (state, journal, _, orders) = Trade(61);
        var lost = orders[10];
        var original = journal.Single(r => r.Order.OrderId == lost.OrderId);
        Assert.Equal(11, original.Revision);
        var retry = StationExchange.Admit(journal, lost, 61);
        Assert.Equal(StationAdmissionKind.Replay, retry.Kind);
        Assert.Same(original, retry.Receipt);
        Assert.Null(retry.Error);
        // Admission never needs the port and never looks at the current revision for a retained order.
        Assert.Equal(StationAdmissionKind.Replay, StationExchange.Admit(journal, lost, 11).Kind);
        Assert.Equal(StationAdmissionKind.Replay, StationExchange.Admit(journal, lost, 1_000_000).Kind);
        // Settle itself never re-applies it.
        Refused(state, StationExchange.Settle(state, journal, lost, lost.ExpectedBeforeUnits, 62), "already has a receipt");
    }

    [Fact]
    public void AdmitClassifiesConflictsStaleAndNewOrdersWithoutPortIo()
    {
        var (_, journal, port, orders) = Trade(5);
        var changed = orders[2] with { Units = 2 };
        var conflict = StationExchange.Admit(journal, changed, 5);
        Assert.Equal(StationAdmissionKind.Conflict, conflict.Kind);
        Assert.Equal(orders[2].OrderId, conflict.Receipt!.Order.OrderId);

        var fresh = Order(TradeSide.Sell, 1, port, 0.01m, "quarry", revision: 5);
        Assert.Equal(StationAdmissionKind.New, StationExchange.Admit(journal, fresh, 5).Kind);
        var old = Order(TradeSide.Sell, 1, port, 0.01m, "quarry", revision: 4);
        var stale = StationExchange.Admit(journal, old, 5);
        Assert.Equal(StationAdmissionKind.Stale, stale.Kind);
        Assert.Contains("ledger changed", stale.Error);
        Assert.Equal(StationAdmissionKind.New, StationExchange.Admit(null, Order(TradeSide.Sell, 1, 1, 1m), 0).Kind);
        Assert.Equal(StationAdmissionKind.Invalid, StationExchange.Admit(journal, null, 5).Kind);
        Assert.Equal(StationAdmissionKind.Invalid, StationExchange.Admit(journal, fresh with { OrderId = Guid.NewGuid() }, 5).Kind);
    }

    [Fact]
    public void AfterEvictionARetryIsNeverAppliedAndTheIdCannotComeBackWithAFreshRevision()
    {
        var count = StationExchange.MaxReceipts + 40;
        var (state, journal, port, orders) = Trade(count);
        var evicted = orders[3];
        Assert.DoesNotContain(journal, r => r.Order.OrderId == evicted.OrderId);

        // The identical retry: older than every retained receipt of a full ring, so it may have applied. Refused.
        var retry = StationExchange.Admit(journal, evicted, count);
        Assert.Equal(StationAdmissionKind.BeyondJournal, retry.Kind);
        Assert.Contains("may already have applied", retry.Error);
        Refused(state, StationExchange.Settle(state, journal, evicted, evicted.ExpectedBeforeUnits, count + 1), "ledger changed");

        // The evicted ID re-sent against the current revision is malformed: the ID is bound to revision 3.
        var rebound = evicted with { ExpectedRevision = count, ExpectedBeforeUnits = port };
        Assert.Equal(StationAdmissionKind.Invalid, StationExchange.Admit(journal, rebound, count).Kind);
        Refused(state, StationExchange.Settle(state, journal, rebound, port, count + 1), "not bound");

        // A stale order newer than the oldest retained receipt was never evicted, so it is plain Stale.
        var recent = Order(TradeSide.Sell, 1, port, 0.01m, "quarry", revision: count - 3);
        Assert.Equal(StationAdmissionKind.Stale, StationExchange.Admit(journal, recent, count).Kind);
    }

    [Fact]
    public void TheJournalIsARingOfTheNewestReceiptsAndNeverStopsTrading()
    {
        Assert.Equal(1_024, StationExchange.MaxReceipts);
        var (state, journal, _, orders) = Trade(StationExchange.MaxReceipts + 5);
        Assert.Equal(StationExchange.MaxReceipts, journal.Length);
        // The five oldest were dropped; the newest is last; revisions stay strictly increasing.
        Assert.Equal(6, journal[0].Revision);
        Assert.Equal(orders[5].OrderId, journal[0].Order.OrderId);
        Assert.Equal(orders[^1].OrderId, journal[^1].Order.OrderId);
        StationExchange.Validate(journal, state, StationExchange.MaxReceipts + 5);
    }

    [Fact]
    public void AReplayedOrderWhoseReceiptLeftTheRingIsRefusedNeverAppliedTwice()
    {
        var (state, journal, port, orders) = Trade(StationExchange.MaxReceipts + 1);
        var pruned = orders[0];
        // Its receipt is gone, so replay lookup no longer recognizes it...
        Assert.Equal(FixtureReplay.None, StationExchange.Lookup(journal, pruned).Kind);
        // ...but it was made against revision 0 and the ledger is now at 1,025: stale, refused, state unchanged.
        var next = StationExchange.MaxReceipts + 2L;
        Refused(state, StationExchange.Settle(state, journal, pruned with { ExpectedBeforeUnits = port }, port, next), "ledger changed");
        Refused(state, StationExchange.Settle(state, journal, pruned, pruned.ExpectedBeforeUnits, next), "ledger changed");
        // A receipt still in the ring is a replay as before.
        Assert.Equal(FixtureReplay.Replay, StationExchange.Lookup(journal, orders[1]).Kind);
    }

    [Fact]
    public void AppendRefusesStaleOrReusedReceiptsAndKeepsTheJournal()
    {
        var (_, journal, _, _) = Trade(3);
        var last = journal[^1];
        var stale = StationExchange.Append(journal, last with { Order = last.Order with { OrderId = Guid.NewGuid() } }, WorldLedgerMode.Active);
        Assert.Contains("must increase", stale.Error);
        Assert.Equal(journal, stale.Journal);
        var reused = StationExchange.Append(journal, last with { Revision = 9 }, WorldLedgerMode.Active);
        Assert.Contains("already has a receipt", reused.Error);
        Assert.Equal(journal, reused.Journal);
        var first = StationExchange.Append(null, journal[0], WorldLedgerMode.Active);
        Assert.Null(first.Error);
        Assert.Equal([journal[0]], first.Journal!);
    }

    [Fact]
    public void AnUncertainReceiptIsNeverDroppedWhileQuarantined()
    {
        var (_, full, _, _) = Trade(StationExchange.MaxReceipts);
        var withUncertain = full.ToArray();
        withUncertain[0] = StationExchange.Uncertain(withUncertain[0]);
        var nextOrder = full[^1].Order with { OrderId = Id(full[^1].Revision), ExpectedRevision = full[^1].Revision };
        var next = full[^1] with { Order = nextOrder, Revision = full[^1].Revision + 1 };

        var refused = StationExchange.Append(withUncertain, next, WorldLedgerMode.Quarantined);
        Assert.Contains("quarantined", refused.Error);
        Assert.Equal(withUncertain, refused.Journal);
        // Applied receipts may still drop while quarantined, and an Uncertain one may drop once Active again.
        Assert.Null(StationExchange.Append(full, next, WorldLedgerMode.Quarantined).Error);
        var resumed = StationExchange.Append(withUncertain, next, WorldLedgerMode.Active);
        Assert.Null(resumed.Error);
        Assert.DoesNotContain(resumed.Journal!, r => r.Outcome == FixtureOutcome.Uncertain);
        // Below capacity nothing drops, so a quarantined append is fine.
        Assert.Null(StationExchange.Append(withUncertain[..10], next, WorldLedgerMode.Quarantined).Error);
    }

    [Fact]
    public void UncertainKeepsTheOrderButNotTheEffect()
    {
        var state = FrontierState.Fixture();
        var (_, applied) = Settled(StationExchange.Settle(state, null, Order(TradeSide.Sell, 5, 5, 1m), 5, 1));
        var uncertain = StationExchange.Uncertain(applied);
        Assert.Equal(FixtureOutcome.Uncertain, uncertain.Outcome);
        Assert.Null(uncertain.AfterUnits);
        Assert.Equal(applied.Total, uncertain.Total);
        Assert.Equal(applied.Revision, uncertain.Revision);
        Assert.Throws<ArgumentException>(() => StationExchange.Uncertain(uncertain));
        // The host publishes the ORIGINAL state with the Uncertain receipt; the journal stays valid.
        StationExchange.Validate([uncertain], state, 1);
    }

    [Fact]
    public void ValidateAcceptsASettledJournalAndRejectsTampering()
    {
        var state = FrontierState.Fixture();
        var (s1, r1) = Settled(StationExchange.Settle(state, null, Order(TradeSide.Sell, 10, 10, 1m), 10, 1));
        var (s2, r2) = Settled(StationExchange.Settle(s1, [r1], Order(TradeSide.Buy, 5, 0, 1_000m, "quarry", revision: 1), 0, 2));
        StationExchange.Validate(null, s2, 2);
        StationExchange.Validate([r1, r2], s2, 2);

        StationReceipt[][] bad =
        [
            [],
            [r2, r1],
            [r1, r1 with { Revision = 2 }],
            [r1 with { AfterUnits = 1 }],
            [r1 with { Outcome = FixtureOutcome.Uncertain }],
            [r1 with { Total = 0m }],
            [r1 with { Total = r1.Order.LimitTotal - 0.01m }],
            [r2 with { Total = r2.Order.LimitTotal + 0.01m }],
            [r1 with { Tick = s2.Tick + 1 }],
            [r1 with { BeforeUnits = 11 }],
            [r1 with { Order = r1.Order with { StationId = "nowhere" } }],
            [r1 with { Revision = 3 }],
            [r1 with { Order = r1.Order with { ExpectedRevision = 1 } }],
            [r1 with { Order = r1.Order with { OrderId = Guid.NewGuid() } }],
            [r1 with { AccountId = "" }],
            [r1 with { AccountId = "two words" }],
            Enumerable.Range(0, StationExchange.MaxReceipts + 1).Select(i => r1).ToArray(),
        ];
        foreach (var journal in bad)
            Assert.Throws<InvalidDataException>(() => StationExchange.Validate(journal, s2, 2));
    }

    [Fact]
    public void SeededSequenceKeepsInvariants()
    {
        var random = new Random(20261205);
        var state = FrontierState.Fixture() with { Credits = 5_000m };
        var journal = new List<StationReceipt>();
        long port = 40, revision = 0;
        var startMoney = Money(state);
        var startGoods = Stock(state) + port;
        for (var step = 0; step < 400; step++)
        {
            if (random.Next(5) == 0)
            {
                var advanced = FrontierMarket.Advance(state, random.Next(1, 4));
                startGoods -= advanced.State.Consumed - state.Consumed;
                state = advanced.State;
                continue;
            }
            var side = random.Next(2) == 0 ? TradeSide.Buy : TradeSide.Sell;
            var station = random.Next(2) == 0 ? "quarry" : "foundry";
            var units = random.Next(1, 30);
            var limit = side == TradeSide.Buy ? 1_000_000m : 0.01m;
            var result = StationExchange.Settle(state, journal, Order(side, units, port, limit, station, revision: revision), port, revision + 1);
            if (!result.Success) { Assert.Same(state, result.State); continue; }
            state = result.State;
            port = result.Receipt!.AfterUnits!.Value;
            journal.Add(result.Receipt);
            revision++;
            Assert.Equal(startMoney, Money(state));
            Assert.Equal(startGoods, Stock(state) + port);
        }
        Assert.NotEmpty(journal);
        StationExchange.Validate(journal, state, revision);
    }
}
