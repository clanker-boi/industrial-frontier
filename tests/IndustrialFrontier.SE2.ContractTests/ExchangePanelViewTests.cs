using System.Globalization;
using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class ExchangePanelViewTests
{
    private static readonly Guid Generation = Guid.Parse("174226e0-5345-4367-992c-e20417c707aa");
    private static readonly ExchangePortView Quarry = new("quarry", "port:quarry", 12, 42);

    [Fact]
    public void BoardUsesMarketPricesAndDistinguishesUnknownPortFactsFromZero()
    {
        var state = FrontierState.Fixture();
        var board = ExchangePanelView.Format(state, [Quarry, new("foundry", "port:foundry", 0, null)], null);
        var market = MarketBoard.View(state);

        Assert.Equal(market.Tick, board.Tick);
        Assert.Equal(market.Credits, board.Credits);
        Assert.Equal(market.Stations, board.Rows.Select(row => row.Station));
        Assert.Equal("3.67 cr", board.Rows[0].Ask);
        Assert.Equal("2.99 cr", board.Rows[0].Bid);
        Assert.Equal("Port holds 12 units", board.Rows[0].Port);
        Assert.Equal("42 m", board.Rows[0].Distance);
        Assert.Equal("Port holds 0 units", board.Rows[1].Port);
        Assert.Equal("Distance unavailable", board.Rows[1].Distance);
        Assert.Empty(board.Receipts);

        var noBid = state with { Stations = [state.Stations[0] with { Credits = 0 }, state.Stations[1]] };
        var missing = ExchangePanelView.Format(noBid, [Quarry with { ObservedUnits = null, DistanceMeters = 2500 }], null);
        Assert.Equal("Unavailable", missing.Rows[0].Bid);
        Assert.Equal("Port quantity unavailable", missing.Rows[0].Port);
        Assert.Equal("2.5 km", missing.Rows[0].Distance);
        Assert.Equal("No port bound", missing.Rows[1].Port);
    }

    [Theory]
    [InlineData(TradeSide.Buy, "Buy 10 units from", "Pay at most")]
    [InlineData(TradeSide.Sell, "Sell 10 units to", "Receive at least")]
    public void ConfirmationRetainsTheQuotedLimitAndObservedFacts(TradeSide side, string quoteStart, string limitStart)
    {
        var state = FrontierState.Fixture();
        var expected = FrontierMarket.Quote(state, Quarry.StationId, side, 10).Total;
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            var preview = ExchangePanelView.Preview(state, Quarry.StationId, side, 10, Quarry, Generation, 23);
            Assert.Equal(expected, preview.Total);
            Assert.StartsWith(quoteStart, preview.QuoteText);
            Assert.Equal($"{preview.QuoteText} {limitStart} {expected.ToString("N2", CultureInfo.InvariantCulture)} cr.", preview.ConfirmText);
            Assert.Equal(new ExchangeConfirmation(Generation, 23, "quarry", Quarry.PortKey, side, 10, 12, expected),
                preview.Confirmation);
            Assert.Null(preview.Refusal);

            var advanced = FrontierMarket.Advance(state, 10).State;
            var refreshed = ExchangePanelView.Preview(advanced, Quarry.StationId, side, 10,
                Quarry with { ObservedUnits = 18 }, Generation, 24);
            Assert.NotEqual(expected, refreshed.Confirmation!.LimitTotal);
            Assert.Equal(23, preview.Confirmation!.ExpectedRevision);
            Assert.Equal(12, preview.Confirmation.ExpectedBeforeUnits);
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    [Fact]
    public void AQuoteDoesNotEnableConfirmationWithoutALiveBoundPort()
    {
        var state = FrontierState.Fixture();
        ExchangeQuoteView Preview(ExchangePortView? port, LedgerCommandRefusal blocked = LedgerCommandRefusal.None) =>
            ExchangePanelView.Preview(state, "quarry", TradeSide.Buy, 10, port, Generation, 4, blocked);

        Assert.Equal(ExchangeRefusalMessages.PortNotBound, Preview(null).Refusal);
        Assert.Equal(ExchangeRefusalMessages.PortNotBound, Preview(Quarry with { StationId = "foundry" }).Refusal);
        var unavailable = Preview(Quarry with { ObservedUnits = null });
        Assert.Equal(ExchangeRefusalMessages.PortUnavailable, unavailable.Refusal);
        Assert.NotNull(unavailable.Total);
        Assert.Null(unavailable.Confirmation);
        Assert.Null(unavailable.ConfirmText);

        var quarantined = Preview(Quarry, LedgerCommandRefusal.Quarantined);
        Assert.Equal(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.Quarantined), quarantined.Refusal);
        Assert.Null(quarantined.Confirmation);

        var noStock = ExchangePanelView.Preview(state, "foundry", TradeSide.Buy, 41, null, Generation, 4);
        Assert.Null(noStock.Total);
        Assert.Null(noStock.Confirmation);
        Assert.Contains("stock", noStock.Refusal);
    }

    [Fact]
    public void ReceiptsShowTheNewestFirstAndPreserveUncertainWitnessText()
    {
        var state = FrontierState.Fixture();
        var order = new StationOrder(Generation, "quarry", TradeSide.Buy, 1, 10, Quarry.PortKey,
            "95bff505-91f6-4849-9f9e-38d96f43281b", 0);
        var applied = new StationReceipt(order, FixtureOutcome.Applied, 0, 1, 3.67m, 0, 1);
        var journal = Enumerable.Range(1, ExchangePanelView.MaxDisplayedReceipts + 1)
            .Select(revision => applied with { Revision = revision }).ToArray();
        journal[^1] = StationExchange.Uncertain(journal[^1]);

        var view = ExchangePanelView.Format(state, [Quarry], journal);

        Assert.Equal(ExchangePanelView.MaxDisplayedReceipts, view.Receipts.Count);
        Assert.Equal(ReceiptText.Line(journal[^1], "Quarry Exchange"), view.Receipts[0]);
        Assert.Contains("UNCERTAIN", view.Receipts[0]);
        Assert.StartsWith("r2 ", view.Receipts[^1]);
        journal[^1] = applied;
        Assert.Contains("UNCERTAIN", view.Receipts[0]);
    }
}
