using System.Globalization;
using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class ExchangePanelViewTests
{
    private static readonly Guid Generation = Guid.Parse("174226e0-5345-4367-992c-e20417c707aa");
    private const string Commodity = "95bff505-91f6-4849-9f9e-38d96f43281b";
    private const ulong Nonce = 0x1234567890abcdef;
    private static readonly ExchangePortView Quarry = new("quarry", "port:quarry", 12, 42);
    private static readonly ExchangePortView Foundry = new("foundry", "port:foundry", 0, null);

    private static WorldLedger Ledger(FrontierState state, long revision = 23,
        StationReceipt[]? receipts = null) =>
        WorldLedger.Create(revision, state, exchange: WorldExchange.Create(Commodity) with
        {
            Ports = [new(Quarry.StationId, Quarry.PortKey, 1), new(Foundry.StationId, Foundry.PortKey, 1)],
            Receipts = receipts
        });

    [Fact]
    public void BoardUsesMarketPricesAndDistinguishesUnknownPortFactsFromZero()
    {
        var state = FrontierState.Fixture();
        var board = ExchangePanelView.Format(Ledger(state), [Quarry, Foundry]);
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
        var ledger = Ledger(noBid);
        var missing = ExchangePanelView.Format(ledger with
        {
            Exchange = ledger.Exchange! with { Ports = [ledger.Exchange.Ports[0]] }
        }, [Quarry with { ObservedUnits = null, DistanceMeters = 2500 }, Foundry]);
        Assert.Equal("None (station out of credits)", missing.Rows[0].Bid);
        Assert.Equal("Port quantity unavailable", missing.Rows[0].Port);
        Assert.Equal("2.5 km", missing.Rows[0].Distance);
        Assert.Equal("No port bound", missing.Rows[1].Port);
    }

    [Fact]
    public void BoardSaysWhyASideCannotTradeAndWhyPortsWereNotRead()
    {
        // v0.2.0 hands-on check: the foundry drained to 0 and its ask read a bare "Unavailable" after a reload.
        var state = FrontierState.Fixture();
        var empty = state with { Stations = [state.Stations[0] with { Stock = 0 }, state.Stations[1] with { Stock = state.Stations[1].Capacity }] };
        var board = ExchangePanelView.Format(Ledger(empty), [Quarry, Foundry]);
        Assert.Equal("None (out of stock)", board.Rows[0].Ask);
        Assert.EndsWith(" cr", board.Rows[0].Bid);
        Assert.Equal("None (station full)", board.Rows[1].Bid);
        Assert.EndsWith(" cr", board.Rows[1].Ask);

        // Trading off: the host reads no port, and the board says so instead of "Port quantity unavailable".
        const string notRead = "Port not read while trading is off";
        var off = ExchangePanelView.Format(Ledger(state), [], notRead);
        Assert.All(off.Rows, row => Assert.Equal(notRead, row.Port));
        // A port that WAS read keeps its facts; an unbound station still says so.
        var mixed = ExchangePanelView.Format(Ledger(state), [Quarry], notRead);
        Assert.Equal("Port holds 12 units", mixed.Rows[0].Port);
        Assert.Equal(notRead, mixed.Rows[1].Port);
        var ledger = Ledger(state);
        var unbound = ExchangePanelView.Format(ledger with { Exchange = ledger.Exchange! with { Ports = [] } }, [], notRead);
        Assert.All(unbound.Rows, row => Assert.Equal("No port bound", row.Port));
    }

    [Fact]
    public void BuyingFromAnEmptyStationSaysItIsOutOfStockAndHowItRestocks()
    {
        var state = FrontierState.Fixture();
        var empty = state with { Stations = [state.Stations[0] with { Stock = 0 }, state.Stations[1]] };
        var buy = ExchangePanelView.Preview(Ledger(empty), Quarry.StationId, TradeSide.Buy, 1, Quarry, Generation, Nonce);
        Assert.Equal(ExchangeRefusalMessages.OutOfStock, buy.Refusal);
        Assert.Contains("sell to it", buy.Refusal);
        Assert.Null(buy.Confirmation);

        // Some stock but not enough: the existing "too little stock" message.
        var low = state with { Stations = [state.Stations[0] with { Stock = 3 }, state.Stations[1]] };
        Assert.Equal(ExchangeRefusalMessages.ForDomain("Station has insufficient stock."),
            ExchangePanelView.Preview(Ledger(low), Quarry.StationId, TradeSide.Buy, 4, Quarry, Generation, Nonce).Refusal);
        // Another refusal at an empty station keeps its own reason.
        Assert.Equal(ExchangeRefusalMessages.ForDomain($"Trade quantity must be 1..{FrontierMarket.MaxUnitsPerTrade} and side must be Buy or Sell."),
            ExchangePanelView.Preview(Ledger(empty), Quarry.StationId, TradeSide.Buy, FrontierMarket.MaxUnitsPerTrade + 1, Quarry,
                Generation, Nonce).Refusal);
        // Selling to an empty station is still offered.
        Assert.Null(ExchangePanelView.Preview(Ledger(empty), Quarry.StationId, TradeSide.Sell, 1, Quarry, Generation, Nonce).Refusal);
    }

    [Fact]
    public void BoardDoesNotUseWrongBindingOrAmbiguousObservation()
    {
        var ledger = Ledger(FrontierState.Fixture());
        var wrong = ExchangePanelView.Format(ledger, [Quarry with { PortKey = "port:unbound" }]);
        var multiple = ExchangePanelView.Format(ledger, [Quarry, Quarry with { ObservedUnits = 13 }]);
        foreach (var row in new[] { wrong.Rows[0], multiple.Rows[0] })
        {
            Assert.Equal("Port quantity unavailable", row.Port);
            Assert.Equal("Distance unavailable", row.Distance);
        }
    }

    [Theory]
    [InlineData(999.4, "999 m")]
    [InlineData(999.6, "1.0 km")]
    [InlineData(1000, "1.0 km")]
    public void DistanceUsesKilometersOnceRoundedMetersReachOneThousand(double distance, string text)
    {
        var board = ExchangePanelView.Format(Ledger(FrontierState.Fixture()), [Quarry with { DistanceMeters = distance }]);
        Assert.Equal(text, board.Rows[0].Distance);
    }

    [Theory]
    [InlineData(TradeSide.Buy, "Buy 10 units from", "Pay at most")]
    [InlineData(TradeSide.Sell, "Sell 10 units to", "Receive at least")]
    public void ConfirmationRetainsTheExactOrderForAdmissionAndReplay(TradeSide side, string quoteStart, string limitStart)
    {
        var ledger = Ledger(FrontierState.Fixture());
        var expected = FrontierMarket.Quote(ledger.State, Quarry.StationId, side, 10).Total;
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            var preview = ExchangePanelView.Preview(ledger, Quarry.StationId, side, 10, Quarry, Generation, Nonce);
            Assert.Equal(expected, preview.Total);
            Assert.StartsWith(quoteStart, preview.QuoteText);
            Assert.Equal($"{preview.QuoteText} {limitStart} {expected.ToString("N2", CultureInfo.InvariantCulture)} cr.",
                preview.ConfirmText);
            Assert.Null(preview.Refusal);
            var confirmation = Assert.IsType<ExchangeConfirmation>(preview.Confirmation);
            Assert.Equal(new ExchangeConfirmation(Generation,
                new StationOrder(StationExchange.NewOrderId(23, Nonce), "quarry", side, 10, expected,
                    Quarry.PortKey, Commodity, 12, 23)), confirmation);
            Assert.Equal(StationAdmissionKind.New, StationExchange.Admit(null, confirmation.Order, ledger.Revision).Kind);

            var advanced = Ledger(FrontierMarket.Advance(ledger.State, 10).State, 24);
            Assert.Equal(StationAdmissionKind.Stale, StationExchange.Admit(null, confirmation.Order, advanced.Revision).Kind);
            var refreshed = ExchangePanelView.Preview(advanced, Quarry.StationId, side, 10,
                Quarry with { ObservedUnits = 18 }, Generation, Nonce + 1);
            var nextOrder = Assert.IsType<ExchangeConfirmation>(refreshed.Confirmation).Order;
            Assert.NotEqual(confirmation.Order.OrderId, nextOrder.OrderId);
            Assert.NotEqual(confirmation.Order.LimitTotal, nextOrder.LimitTotal);
            Assert.Equal(StationAdmissionKind.New, StationExchange.Admit(null, nextOrder, advanced.Revision).Kind);

            var receipt = Assert.IsType<StationReceipt>(
                StationExchange.Settle(ledger.State, null, confirmation.Order, 12, 24).Receipt);
            var retry = StationExchange.Admit([receipt], confirmation.Order, advanced.Revision + 1);
            Assert.Equal(StationAdmissionKind.Replay, retry.Kind);
            Assert.Equal(receipt, retry.Receipt);
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    [Fact]
    public void PortViewAndHostUseTheSameWholeUnitsForFractionalStacks()
    {
        var observation = new PortObservation(Quarry.PortKey,
            [new(Commodity, 10m, false), new(Commodity, 6.999999m, false)],
            16.999999m, 100m, null, null, 4,
            new(Commodity, true, true, 1m, null, 20m, true, PortItemTraits.ProvenQuantum),
            PortWriters.Isolated, OnServerScene: true, MassOnly: true);
        var port = ExchangePortView.FromObservation(Quarry.StationId, Commodity, observation, Quarry.DistanceMeters);
        var ledger = Ledger(FrontierState.Fixture());
        var preview = ExchangePanelView.Preview(ledger, Quarry.StationId, TradeSide.Sell, 16, port, Generation, Nonce);
        var order = Assert.IsType<ExchangeConfirmation>(preview.Confirmation).Order;

        Assert.Equal(16, port.ObservedUnits);
        Assert.Equal(Quarry.DistanceMeters, port.DistanceMeters);
        Assert.Equal((PortRefusal.None, 16L),
            PortPreflight.Check(observation, PortMove.For(order), order.ExpectedBeforeUnits));
        Assert.Null(ExchangePanelView.Preview(ledger, Quarry.StationId, TradeSide.Sell, 17, port, Generation, Nonce).Confirmation);
        Assert.Null(ExchangePortView.FromObservation(Quarry.StationId, "other-item", observation).ObservedUnits);
    }

    [Fact]
    public void StaleTradeOffersFreshConfirmationWithoutResubmittingTheOldOrder()
    {
        var ledger = Ledger(FrontierState.Fixture());
        var original = Assert.IsType<ExchangeConfirmation>(ExchangePanelView.Preview(ledger,
            "quarry", TradeSide.Buy, 10, Quarry, Generation, Nonce).Confirmation);
        var advanced = Ledger(FrontierMarket.Advance(ledger.State, 10).State, 24);
        var stale = new StationTradeResult(LedgerCommandRefusal.StaleRevision, null, null, null,
            false, false, null, null, [], Admission: StationAdmissionKind.Stale);

        var fresh = Assert.IsType<ExchangeQuoteView>(ExchangePanelView.RequoteAfterStale(stale, original,
            advanced, Quarry with { ObservedUnits = 16 }, Generation, Nonce + 1));
        var order = Assert.IsType<ExchangeConfirmation>(fresh.Confirmation).Order;
        Assert.Equal(ExchangeRefusalMessages.PricesUpdated, fresh.Notice);
        Assert.Null(fresh.Refusal);
        Assert.NotNull(fresh.ConfirmText);
        Assert.NotEqual(original.Order.OrderId, order.OrderId);
        Assert.NotEqual(original.Order.LimitTotal, order.LimitTotal);
        Assert.Equal(24, order.ExpectedRevision);
        Assert.Equal(16, order.ExpectedBeforeUnits);
        var refused = Assert.IsType<ExchangeQuoteView>(ExchangePanelView.RequoteAfterStale(stale, original,
            advanced, Quarry with { ObservedUnits = null }, Generation, Nonce + 1));
        Assert.Equal(ExchangeRefusalMessages.PortUnavailable, refused.Refusal);
        Assert.Null(refused.Notice);
        Assert.Null(ExchangePanelView.RequoteAfterStale(null, original, advanced, Quarry, Generation, Nonce + 1));
        Assert.Null(ExchangePanelView.RequoteAfterStale(stale with { NativeInvoked = true }, original,
            advanced, Quarry, Generation, Nonce + 1));
        Assert.Null(ExchangePanelView.RequoteAfterStale(stale, original, ledger, Quarry, Generation, Nonce + 1)!.Confirmation);
        Assert.Null(ExchangePanelView.RequoteAfterStale(stale, original, advanced, Quarry, Guid.Empty, Nonce + 1)!.Confirmation);
        var later = stale with
        {
            Snapshot = new LedgerSnapshot(LedgerSessionMode.Active, WorldLedgerDecodeStatus.Valid,
                advanced with { Revision = 25 }, null, null)
        };
        Assert.Null(ExchangePanelView.RequoteAfterStale(later, original, advanced, Quarry, Generation, Nonce + 1)!.Confirmation);

        var receipt = Assert.IsType<StationReceipt>(
            StationExchange.Settle(ledger.State, null, original.Order, 12, 24).Receipt);
        var posted = Ledger(advanced.State, 24, [receipt]);
        var replay = Assert.IsType<ExchangeQuoteView>(ExchangePanelView.RequoteAfterStale(stale, original,
            posted, Quarry, Generation, Nonce + 1));
        Assert.Null(replay.Confirmation);
        Assert.Equal(ExchangeRefusalMessages.OrderAlreadyRecorded, replay.Refusal);
    }

    [Fact]
    public void PortObservationsMustMatchTheCurrentBinding()
    {
        var ledger = Ledger(FrontierState.Fixture());
        ExchangeQuoteView Preview(ExchangePortView? port) =>
            ExchangePanelView.Preview(ledger, "quarry", TradeSide.Buy, 10, port, Generation, Nonce);

        Assert.Equal(ExchangeRefusalMessages.PortNotBound, Preview(null).Refusal);
        Assert.Equal(ExchangeRefusalMessages.PortNotBound, Preview(Quarry with { StationId = "foundry" }).Refusal);
        Assert.Equal(ExchangeRefusalMessages.PortNotBound, Preview(Quarry with { PortKey = "port:unbound" }).Refusal);
        Assert.Equal(ExchangeRefusalMessages.PortNotBound, Preview(Quarry with { PortKey = "port: quarry" }).Refusal);
        Assert.Equal(ExchangeRefusalMessages.PortNotBound,
            Preview(Quarry with { PortKey = new string('a', StationExchange.MaxKeyLength + 1) }).Refusal);

        var unavailable = Preview(Quarry with { ObservedUnits = null });
        Assert.Equal(ExchangeRefusalMessages.PortUnavailable, unavailable.Refusal);
        Assert.NotNull(unavailable.Total);
        Assert.Null(unavailable.Confirmation);
        Assert.Null(unavailable.ConfirmText);
    }

    [Fact]
    public void LedgerReadinessTakesPriorityOverMarketAndPortRefusals()
    {
        var ledger = Ledger(FrontierState.Fixture());
        ExchangeQuoteView Preview(WorldLedger snapshot, Guid session, LedgerCommandRefusal blocked = LedgerCommandRefusal.None) =>
            ExchangePanelView.Preview(snapshot, "foundry", TradeSide.Buy, 41, null, session, Nonce, blocked);

        var quarantined = Preview(ledger with { Mode = WorldLedgerMode.Quarantined }, Generation);
        Assert.Equal(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.Quarantined), quarantined.Refusal);
        Assert.Null(quarantined.Confirmation);
        Assert.Null(quarantined.Total);
        Assert.Equal(ExchangeRefusalMessages.ExchangePaused,
            Preview(ledger with { Exchange = ledger.Exchange! with { Paused = true } }, Generation).Refusal);
        Assert.Equal(ExchangeRefusalMessages.ExchangeNotSetUp,
            Preview(ledger with { Exchange = null }, Generation).Refusal);
        var pending = FrontierRecovery.Prepare(ledger.State, ledger.State.WorldId,
            new FrontierTrade(Generation, "quarry", TradeSide.Buy, 1),
            new RecoveryBinding(Generation, Commodity, "player-port", "station-port", 0, 0));
        Assert.Equal(ExchangeRefusalMessages.PendingRecovery,
            Preview(ledger with { Pending = pending }, Generation).Refusal);
        Assert.Equal(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.NotReady), Preview(ledger, Guid.Empty).Refusal);
        Assert.Equal(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.RevisionExhausted),
            Preview(ledger with { Revision = long.MaxValue }, Generation).Refusal);
        Assert.Equal(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.UntestedGameBuild),
            Preview(ledger, Generation, LedgerCommandRefusal.UntestedGameBuild).Refusal);

        var noStock = Preview(ledger, Generation);
        Assert.Null(noStock.Total);
        Assert.Null(noStock.Confirmation);
        Assert.Contains("stock", noStock.Refusal);
    }

    [Fact]
    public void CannotConfirmAnOrderIdThatAlreadyNamesAFixtureOperation()
    {
        var ledger = Ledger(FrontierState.Fixture());
        var fixture = new FixtureReceipt(new(StationExchange.NewOrderId(ledger.Revision, Nonce),
            "fixture-1", Commodity, FixtureDirection.Deposit, 1, 1m, 0), FixtureOutcome.Applied, 0, 1, 1m, 1);
        var preview = ExchangePanelView.Preview(ledger with { FixtureReceipts = [fixture] },
            "quarry", TradeSide.Buy, 10, Quarry, Generation, Nonce);

        Assert.Equal(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.OperationConflict), preview.Refusal);
        Assert.Null(preview.Confirmation);
    }

    [Fact]
    public void APriceAloneDoesNotAuthorizeASettlementThatWouldFail()
    {
        var state = FrontierState.Fixture();
        var noBid = state with { Stations = [state.Stations[0] with { Credits = 0 }, state.Stations[1]] };
        var tests = new (FrontierState State, TradeSide Side, long Units, string Error)[]
        {
            (state with { Credits = 0 }, TradeSide.Buy, 10, "Project account has insufficient credits."),
            (noBid, TradeSide.Sell, 10, "Station has insufficient credits."),
            (state, TradeSide.Sell, 13, "Port container has insufficient units.")
        };

        foreach (var (snapshot, side, units, error) in tests)
        {
            var preview = ExchangePanelView.Preview(Ledger(snapshot), "quarry", side, units, Quarry, Generation, Nonce);
            Assert.Equal(FrontierMarket.Quote(snapshot, "quarry", side, units).Total, preview.Total);
            Assert.Equal(ExchangeRefusalMessages.ForDomain(error), preview.Refusal);
            Assert.Null(preview.Confirmation);
            Assert.Null(preview.ConfirmText);
        }
    }

    [Fact]
    public void ReceiptsShowTheNewestFirstWithSanitizedLabelsAndNonce()
    {
        var state = FrontierState.Fixture();
        state = state with { Stations = [state.Stations[0] with { Name = "\0" }, state.Stations[1]] };
        var journal = Enumerable.Range(1, ExchangePanelView.MaxDisplayedReceipts + 1).Select(revision =>
        {
            var expectedRevision = revision - 1L;
            var order = new StationOrder(StationExchange.NewOrderId(expectedRevision, Nonce), "quarry",
                TradeSide.Buy, 1, 10, Quarry.PortKey, Commodity, 0, expectedRevision);
            return new StationReceipt(order, FixtureOutcome.Applied, 0, 1, 3.67m, 0, revision, StationExchange.HostAccountId);
        }).ToArray();
        journal[^1] = StationExchange.Uncertain(journal[^1]);

        var view = ExchangePanelView.Format(Ledger(state, journal.Length, journal), [Quarry]);
        Assert.Equal(ExchangePanelView.MaxDisplayedReceipts, view.Receipts.Count);
        Assert.Equal("quarry", view.Rows[0].Station.Name);
        Assert.Equal(ReceiptText.Line(journal[^1], "quarry"), view.Receipts[0]);
        Assert.Contains("[12345678] UNCERTAIN", view.Receipts[0]);
        Assert.StartsWith("r2 ", view.Receipts[^1]);
        journal[^1] = journal[^2];
        Assert.Contains("UNCERTAIN", view.Receipts[0]);
    }
}
