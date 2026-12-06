using System.Globalization;
using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.Core.Tests;

public sealed class MarketBoardTests
{
    private static readonly Guid Id = new("01234567-89ab-cdef-0123-456789abcdef");

    [Fact]
    public void FixtureBoardShowsWhereDemandIs()
    {
        var state = FrontierState.Fixture();
        var view = MarketBoard.View(state);
        Assert.Equal(state.WorldId, view.WorldId);
        Assert.Equal(state.Credits, view.Credits);
        var quarry = view.Stations[0];
        var foundry = view.Stations[1];
        Assert.Equal(DemandLevel.Glut, quarry.Demand);
        Assert.Equal(0, quarry.WantedUnits);
        Assert.Equal(DemandLevel.Shortage, foundry.Demand);
        Assert.Equal(60, foundry.WantedUnits);
        Assert.Equal(FrontierMarket.Ask(state.Stations[0]), quarry.Ask);
        Assert.Equal(FrontierMarket.Bid(state.Stations[1]), foundry.Bid);
        // The board's prices agree with a one-unit quote, so the panel never shows a price it cannot honour.
        Assert.Equal(FrontierMarket.Quote(state, "quarry", TradeSide.Buy, 1).Total, quarry.Ask);
        Assert.Equal(FrontierMarket.Quote(state, "foundry", TradeSide.Sell, 1).Total, foundry.Bid);
        Assert.True(foundry.Bid > quarry.Ask);
    }

    [Theory]
    [InlineData(0, DemandLevel.Critical)] [InlineData(25, DemandLevel.Critical)] [InlineData(26, DemandLevel.Shortage)]
    [InlineData(75, DemandLevel.Shortage)] [InlineData(76, DemandLevel.Balanced)] [InlineData(124, DemandLevel.Balanced)]
    [InlineData(125, DemandLevel.Surplus)] [InlineData(199, DemandLevel.Surplus)] [InlineData(200, DemandLevel.Glut)]
    public void DemandBandsFollowStockAgainstTarget(long stock, DemandLevel expected)
    {
        var station = FrontierState.Fixture().Stations[1] with { Stock = stock };
        Assert.Equal(expected, MarketBoard.Demand(station));
    }

    [Fact]
    public void SidesCloseWhenTheyCannotTrade()
    {
        var station = FrontierState.Fixture().Stations[1];
        Assert.Null(MarketBoard.Station(station with { Stock = 0 }).Ask);
        Assert.Null(MarketBoard.Station(station with { Stock = station.Capacity, TargetStock = 100 }).Bid);
        var broke = MarketBoard.Station(station with { Credits = 0m });
        Assert.Null(broke.Bid);
        Assert.Equal(0, broke.WantedUnits);
        Assert.NotNull(broke.Ask);
    }

    [Fact]
    public void WantedUnitsStopAtTheStationBudget()
    {
        var station = FrontierState.Fixture().Stations[1] with { Stock = 0, Credits = 100m };
        var wanted = MarketBoard.Wanted(station);
        Assert.InRange(wanted, 1, 99);
        var state = FrontierState.Fixture() with { Stations = [FrontierState.Fixture().Stations[0], station] };
        // Exactly the wanted quantity is affordable at the real quote, and one more is not.
        Assert.True(FrontierMarket.Quote(state, station.Id, TradeSide.Sell, wanted).Total <= station.Credits);
        Assert.True(FrontierMarket.Quote(state, station.Id, TradeSide.Sell, wanted + 1).Total > station.Credits);
    }

    [Fact]
    public void HaulEstimateMatchesTheActualBuyTravelSellLoop()
    {
        var state = FrontierState.Fixture();
        var estimate = MarketBoard.Haul(state, "quarry", "foundry", 20, FrontierMarket.TravelTicks);
        Assert.True(estimate.Success);
        Assert.True(estimate.Profit > 0);

        var bought = FrontierMarket.Trade(state, state.WorldId, new(Guid.NewGuid(), "quarry", TradeSide.Buy, 20)).State;
        var arrived = FrontierMarket.Travel(bought, "foundry").State;
        var sold = FrontierMarket.Trade(arrived, state.WorldId, new(Guid.NewGuid(), "foundry", TradeSide.Sell, 20)).State;
        Assert.Equal(sold.Credits - state.Credits, estimate.Profit);
    }

    [Fact]
    public void HaulEstimateReportsWhyARouteFails()
    {
        var state = FrontierState.Fixture();
        Assert.False(MarketBoard.Haul(state, "quarry", "quarry", 1, 4).Success);
        Assert.False(MarketBoard.Haul(state, "quarry", "nowhere", 1, 4).Success);
        Assert.False(MarketBoard.Haul(state, "quarry", "foundry", 1, -1).Success);
        Assert.Contains("insufficient stock", MarketBoard.Haul(state, "foundry", "quarry", 41, 0).Error);
        // The reverse route exists but loses money: the quarry is glutted.
        var reverse = MarketBoard.Haul(state, "foundry", "quarry", 10, 4);
        Assert.True(reverse.Success);
        Assert.True(reverse.Profit < 0);
    }

    [Fact]
    public void HaulEstimateRefusesADestinationThatCannotPay()
    {
        var fixture = FrontierState.Fixture();
        var broke = fixture with { Stations = [fixture.Stations[0], fixture.Stations[1] with { Credits = 0m }] };
        Assert.Null(MarketBoard.View(broke).Stations[1].Bid);
        var estimate = MarketBoard.Haul(broke, "quarry", "foundry", 20, FrontierMarket.TravelTicks);
        Assert.False(estimate.Success);
        Assert.Equal(0m, estimate.Profit);
        Assert.Contains("Destination station has insufficient credits", estimate.Error);

        // A budget that covers part of the load but not all of it is refused too, the same as the real sale.
        var full = MarketBoard.Haul(fixture, "quarry", "foundry", 20, FrontierMarket.TravelTicks);
        var partial = fixture with { Stations = [fixture.Stations[0], fixture.Stations[1] with { Credits = full.SellTotal - 0.01m }] };
        Assert.False(MarketBoard.Haul(partial, "quarry", "foundry", 20, FrontierMarket.TravelTicks).Success);
        var exact = fixture with { Stations = [fixture.Stations[0], fixture.Stations[1] with { Credits = full.SellTotal }] };
        Assert.True(MarketBoard.Haul(exact, "quarry", "foundry", 20, FrontierMarket.TravelTicks).Success);
    }

    [Fact]
    public void HaulEstimateRefusesASourceWithoutCreditHeadroom()
    {
        var fixture = FrontierState.Fixture();
        var capped = fixture with { Stations = [fixture.Stations[0] with { Credits = FrontierMarket.MaxCredits }, fixture.Stations[1]] };
        var estimate = MarketBoard.Haul(capped, "quarry", "foundry", 20, FrontierMarket.TravelTicks);
        Assert.False(estimate.Success);
        Assert.Contains("Source station credit capacity exceeded", estimate.Error);
        // The real buy refuses for the same reason, so the estimate never promises a route the trade rejects.
        Assert.False(FrontierMarket.Trade(capped, capped.WorldId, new(Guid.NewGuid(), "quarry", TradeSide.Buy, 20)).Success);
    }

    [Fact]
    public void StationReceiptLineIsStableAndCultureInvariant()
    {
        // A bound ID starts with its revision (11 = 000000000000000b); the short ID is the nonce's first 8 digits.
        var order = new StationOrder(StationExchange.NewOrderId(11, 0x0123456789abcdef), "foundry", TradeSide.Sell, 20, 300m, "port",
            "248b2687-a9c6-4806-8c55-d0fe4ba65784", 30, 11);
        Assert.Null(StationExchange.CheckOrder(order));
        var receipt = new StationReceipt(order, FixtureOutcome.Applied, 30, 10, 312.40m, 4, 12, StationExchange.HostAccountId);
        const string expected = "r12 t4 SOLD 20 to Foundry Exchange for 312.40 cr (15.62/u) port 30->10 [01234567]";
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal(expected, ReceiptText.Line(receipt, "Foundry Exchange"));
        }
        finally { CultureInfo.CurrentCulture = previous; }
        Assert.Equal(expected, ReceiptText.Line(receipt, "Foundry Exchange"));
        Assert.Equal("r12 t4 SOLD 20 to foundry for 312.40 cr (15.62/u) port 30->? [01234567] UNCERTAIN: not settled, ledger quarantined",
            ReceiptText.Line(StationExchange.Uncertain(receipt), " "));
        Assert.Equal("r12 t4 SOLD 20 to foundry for 312.40 cr (15.62/u) port 30->? [01234567] UNCERTAIN: not settled, acknowledged r13",
            ReceiptText.Line(StationExchange.Uncertain(receipt) with { Resolution = new(13, 4, StationExchange.HostAccountId) }, " "));
        Assert.DoesNotContain('\n', ReceiptText.Line(receipt, "Evil\nName"));
    }

    [Fact]
    public void SimulatedReceiptLineSaysSimulated()
    {
        var receipt = new FrontierReceipt(FrontierState.FixtureWorld, new(Id, "quarry", TradeSide.Buy, 20), 0, 213.40m);
        Assert.Equal("t0 BOUGHT 20 from Quarry Exchange for 213.40 cr (10.67/u) simulated [01234567]",
            ReceiptText.Line(receipt, "Quarry Exchange"));
    }
}
