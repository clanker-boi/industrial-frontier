using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.Core.Tests;

public sealed class StationExchangeTests
{
    private const string Item = "248b2687-a9c6-4806-8c55-d0fe4ba65784";
    private const string Port = "station-port-1";

    private static StationOrder Order(TradeSide side, long units, long expectedBefore, decimal limit, string station = "foundry",
        Guid? id = null) => new(id ?? Guid.NewGuid(), station, side, units, limit, Port, Item, expectedBefore);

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
        var (after, receipt) = Settled(StationExchange.Settle(state, null, Order(TradeSide.Buy, 25, 0, quote.Total, "quarry"), 0, 7));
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
        var (sold, _) = Settled(StationExchange.Settle(bought, [first], Order(TradeSide.Sell, 50, 50, sellQuote, "quarry"), 50, 2));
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
        var traded = FrontierMarket.Trade(state, state.WorldId, new(Guid.NewGuid(), "quarry", TradeSide.Buy, 1)).State;
        var reused = Order(TradeSide.Sell, 1, 1, 1m, id: traded.Receipts[0].Intent.CommandId);
        Refused(traded, StationExchange.Settle(traded, null, reused, 1, 1), "simulated trade");
    }

    [Fact]
    public void RevisionsMustIncreaseAndAFullJournalStopsTrading()
    {
        var state = FrontierState.Fixture();
        var (_, first) = Settled(StationExchange.Settle(state, null, Order(TradeSide.Sell, 1, 5, 1m), 5, 3));
        Refused(state, StationExchange.Settle(state, [first], Order(TradeSide.Sell, 1, 4, 1m), 4, 3), "revision must increase");
        Refused(state, StationExchange.Settle(state, null, Order(TradeSide.Sell, 1, 4, 1m), 4, 0), "revision must increase");

        var journal = Enumerable.Range(1, StationExchange.MaxReceipts)
            .Select(i => first with { Order = first.Order with { OrderId = Guid.NewGuid() }, Revision = i }).ToArray();
        Refused(state, StationExchange.Settle(state, journal, Order(TradeSide.Sell, 1, 4, 1m), 4, 5_000), "journal is full");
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
        var (s2, r2) = Settled(StationExchange.Settle(s1, [r1], Order(TradeSide.Buy, 5, 0, 1_000m, "quarry"), 0, 2));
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
            var result = StationExchange.Settle(state, journal, Order(side, units, port, limit, station), port, revision + 1);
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
