using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class ExchangeRefusalMessagesTests
{
    private const string Item = "248b2687-a9c6-4806-8c55-d0fe4ba65784";

    public static TheoryData<LedgerCommandRefusal> LedgerRefusals =>
        new(Enum.GetValues<LedgerCommandRefusal>().Where(value => value != LedgerCommandRefusal.None));

    public static TheoryData<TransferRefusal> TransferRefusals =>
        new(Enum.GetValues<TransferRefusal>().Where(value => value != TransferRefusal.None));

    public static TheoryData<PortRefusal> PortRefusals =>
        new(Enum.GetValues<PortRefusal>().Where(value => value != PortRefusal.None));

    [Theory]
    [MemberData(nameof(LedgerRefusals))]
    public void LedgerRefusalsHavePlayerMessages(LedgerCommandRefusal refusal)
    {
        var detail = refusal switch
        {
            LedgerCommandRefusal.DomainRejected => "Price rose above your limit.",
            LedgerCommandRefusal.FixtureRejected => nameof(TransferRefusal.InsufficientSource),
            LedgerCommandRefusal.PortRejected => nameof(PortRefusal.InsufficientVolume),
            _ => null
        };
        var message = ExchangeRefusalMessages.ForLedger(refusal, detail);
        Assert.False(string.IsNullOrWhiteSpace(message));
        Assert.NotEqual(ExchangeRefusalMessages.ForLedger((LedgerCommandRefusal)(-1)), message);
    }

    [Theory]
    [MemberData(nameof(PortRefusals))]
    public void StationPortRefusalsHaveTypedPlayerMessages(PortRefusal refusal)
    {
        var message = ExchangeRefusalMessages.ForPort(refusal);
        var result = new StationTradeResult(LedgerCommandRefusal.PortRejected, "internal detail", null,
            null, false, false, null, null, [], refusal);

        Assert.False(string.IsNullOrWhiteSpace(message));
        Assert.NotEqual(ExchangeRefusalMessages.ForPort((PortRefusal)(-1)), message);
        Assert.Equal(message, ExchangeRefusalMessages.ForTrade(result));
        Assert.Equal(message, ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.PortRejected, refusal.ToString()));
    }

    [Theory]
    [MemberData(nameof(TransferRefusals))]
    public void Adr008PreflightRefusalsHavePlayerMessages(TransferRefusal refusal)
    {
        var message = ExchangeRefusalMessages.ForTransfer(refusal);
        Assert.False(string.IsNullOrWhiteSpace(message));
        Assert.NotEqual(ExchangeRefusalMessages.ForPreflight(null), message);
        Assert.Equal(message, ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.FixtureRejected, refusal.ToString()));
    }

    [Fact]
    public void MarketQuoteRefusalsHavePlayerGuidance()
    {
        var state = FrontierState.Fixture();
        AssertGuidance(FrontierMarket.Quote(state, "quarry", TradeSide.Buy, 0).Error, "whole units");
        AssertGuidance(FrontierMarket.Quote(state, "missing", TradeSide.Buy, 1).Error, "Select a station");
        AssertGuidance(FrontierMarket.Quote(state, "foundry", TradeSide.Buy, 41).Error, "too little stock");
        AssertGuidance(FrontierMarket.Quote(state, "quarry", TradeSide.Sell, 701).Error, "no room");
    }

    [Fact]
    public void MalformedOrderRefusalsHavePlayerGuidance()
    {
        var order = Order();
        AssertGuidance(StationExchange.CheckOrder(null), "review a quote");
        AssertGuidance(StationExchange.CheckOrder(order with { OrderId = Guid.Empty }), "order could not be identified");
        AssertGuidance(StationExchange.CheckOrder(order with { StationId = "" }), "Select a station");
        AssertGuidance(StationExchange.CheckOrder(order with { Side = (TradeSide)(-1) }), "buy or sell");
        AssertGuidance(StationExchange.CheckOrder(order with { Units = 0 }), "whole units");
        AssertGuidance(StationExchange.CheckOrder(order with { LimitTotal = 1.001m }), "whole cents");
        AssertGuidance(StationExchange.CheckOrder(order with { PortKey = "bad key" }), "Bind a port");
        AssertGuidance(StationExchange.CheckOrder(order with { ItemDefinitionId = "invalid" }), "commodity could not be identified");
        AssertGuidance(StationExchange.CheckOrder(order with { ExpectedBeforeUnits = -1 }), "quantity could not be read");
        AssertGuidance(StationExchange.CheckOrder(order with { ExpectedRevision = long.MaxValue }), "confirm it again");
        AssertGuidance(StationExchange.CheckOrder(order with { ExpectedRevision = 1 }), "order could not be identified");
    }

    [Fact]
    public void SettlementRefusalsHavePlayerGuidance()
    {
        var state = FrontierState.Fixture();
        var buy = Order();
        var sell = buy with { Side = TradeSide.Sell, ExpectedBeforeUnits = 1, LimitTotal = 0.01m };
        AssertGuidance(StationExchange.Settle(state, null, buy, 0, 1, "").Error, "project account could not be verified");
        AssertGuidance(StationExchange.Settle(state, null, buy, 0, 0).Error, "confirm it again");
        AssertGuidance(StationExchange.Settle(state, null, buy, 0, 2).Error, "confirm it again");
        AssertGuidance(StationExchange.Settle(state, null, buy with { StationId = "missing" }, 0, 1).Error, "Select a station");
        AssertGuidance(StationExchange.Settle(state, null, buy, 1, 1).Error, "port quantity changed");
        AssertGuidance(StationExchange.Settle(state, null, sell with { Units = 2 }, 1, 1).Error, "does not hold enough units");
        AssertGuidance(StationExchange.Settle(state, null, buy with { ExpectedBeforeUnits = FrontierMarket.MaxQuantity },
            FrontierMarket.MaxQuantity, 1).Error, "cannot hold that quantity");
        AssertGuidance(StationExchange.Settle(state, null, buy with { LimitTotal = 0.01m }, 0, 1).Error, "rose above your maximum");
        AssertGuidance(StationExchange.Settle(state, null, sell with { LimitTotal = 1_000m }, 1, 1).Error, "fell below your minimum");
        AssertGuidance(StationExchange.Settle(state with { Credits = 0 }, null, buy, 0, 1).Error, "cannot afford");
        var fullStation = state with { Stations = [state.Stations[0] with { Credits = FrontierMarket.MaxCredits }, state.Stations[1]] };
        AssertGuidance(StationExchange.Settle(fullStation, null, buy, 0, 1).Error, "cannot hold the credits");
        var brokeStation = state with { Stations = [state.Stations[0] with { Credits = 0 }, state.Stations[1]] };
        AssertGuidance(StationExchange.Settle(brokeStation, null, sell, 1, 1).Error, "cannot pay");
        AssertGuidance(StationExchange.Settle(state with { Credits = FrontierMarket.MaxCredits }, null, sell, 1, 1).Error, "cannot hold the credits");
        var simulated = FrontierMarket.Trade(state, state.WorldId, new(buy.OrderId, "quarry", TradeSide.Buy, 1)).State;
        AssertGuidance(StationExchange.Settle(simulated, null, buy, 0, 1).Error, "may already have been applied");
    }

    [Fact]
    public void JournalRefusalsDistinguishStaleQuotesFromOrdersThatMayHaveApplied()
    {
        var state = FrontierState.Fixture();
        var order = Order();
        var settled = StationExchange.Settle(state, null, order, 0, 1);
        Assert.NotNull(settled.Receipt);

        Assert.Equal(ExchangeRefusalMessages.PricesUpdated,
            ExchangeRefusalMessages.ForDomain(StationExchange.Admit(null, order, 1).Error));
        Assert.Equal(ExchangeRefusalMessages.PricesUpdated,
            ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.StaleRevision));
        AssertGuidance(StationExchange.Admit([settled.Receipt], order with { Units = 2 }, 1).Error,
            "belongs to a different order");
        AssertGuidance(StationExchange.Settle(state, [settled.Receipt], order, 0, 2).Error,
            "may already have been applied");

        var ring = Enumerable.Range(3, StationExchange.MaxReceipts)
            .Select(revision => new StationReceipt(Order(revision - 1), FixtureOutcome.Applied, 0, 1,
                settled.Receipt.Total, 0, revision, StationExchange.HostAccountId)).ToArray();
        AssertGuidance(StationExchange.Admit(ring, order, ring[^1].Revision).Error, "may already have been applied");
        ring[0] = StationExchange.Uncertain(ring[0]);
        var next = new StationReceipt(Order(ring[^1].Revision), FixtureOutcome.Applied, 0, 1,
            settled.Receipt.Total, 0, ring[^1].Revision + 1, StationExchange.HostAccountId);
        AssertGuidance(StationExchange.Append(ring, next, WorldLedgerMode.Quarantined).Error, "quarantined");
    }

    [Fact]
    public void BindingAndLegacyFixtureDiagnosticsRetainTheirGuidance()
    {
        var state = FrontierState.Fixture();
        var exchange = WorldExchange.Create(Item) with { Ports = [new PortBinding("quarry", "bad key", 1)] };
        var invalid = Assert.Throws<InvalidDataException>(() => WorldExchange.Validate(exchange, state, 1));
        Assert.Equal(ExchangeRefusalMessages.PortBindingChanged, ExchangeRefusalMessages.ForDomain(invalid.Message));
        AssertGuidance("The order is not for the Exchange's commodity.", "commodity changed");
        // Legacy adapter text still reaches the string-based command result. Player code never references its Dev enum.
        Assert.Contains("enough units", ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.FixtureRejected, "InsufficientUnits"));
        Assert.Equal(ExchangeRefusalMessages.PortBindingChanged, ExchangeRefusalMessages.ForPreflight("WrongFixture"));
    }

    [Fact]
    public void UnknownDiagnosticsStayPrivateAndUncertainOrdersAreNotRetried()
    {
        const string nativeDiagnostic = "nativeException: inventory implementation detail";
        Assert.Null(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.None));
        Assert.Null(ExchangeRefusalMessages.ForTransfer(TransferRefusal.None));
        Assert.Equal(ExchangeRefusalMessages.ForDomain(null), ExchangeRefusalMessages.ForDomain(nativeDiagnostic));
        Assert.Equal(ExchangeRefusalMessages.ForPreflight(null), ExchangeRefusalMessages.ForPreflight(nativeDiagnostic));
        var uncertain = ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.FixtureUncertain, nativeDiagnostic);
        Assert.Contains("quarantined", uncertain);
        Assert.Contains("do not retry", uncertain);
        Assert.DoesNotContain(nativeDiagnostic, uncertain);
    }

    private static StationOrder Order(long revision = 0) => new(StationExchange.NewOrderId(revision, 1), "quarry",
        TradeSide.Buy, 1, 1_000m, "quarry-port", Item, 0, revision);

    private static void AssertGuidance(string? reason, string expectedText)
    {
        Assert.NotNull(reason);
        var message = ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.DomainRejected, reason);
        Assert.NotEqual(ExchangeRefusalMessages.ForDomain(null), message);
        Assert.Contains(expectedText, message);
    }
}
