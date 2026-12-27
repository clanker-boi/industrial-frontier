using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class ExchangeTabModelTests
{
    private static readonly Guid Generation = Guid.Parse("174226e0-5345-4367-992c-e20417c707aa");
    private const string Commodity = "95bff505-91f6-4849-9f9e-38d96f43281b";
    private const string Station = "quarry";
    private const string Port = "port:quarry";
    private const long ObservedUnits = 12;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaleOrderShowsBothLimitsAndRequiresExplicitConfirmation(bool priceChanged)
    {
        var panel = new PanelFixture();
        panel.Preview();
        var original = Assert.IsType<ExchangeConfirmation>(panel.Model.Quote?.Confirmation);
        Assert.Empty(panel.Host.Submitted);
        Assert.Same(original, panel.Confirm());
        Assert.True(panel.Model.Waiting);
        Assert.Null(panel.Confirm());

        panel.State = priceChanged ? FrontierMarket.Advance(panel.State, 10).State : panel.State;
        panel.Revision++;
        panel.Refresh();
        panel.Host.Finish(Refusal(LedgerCommandRefusal.StaleRevision, StationAdmissionKind.Stale));

        var fresh = Assert.IsType<ExchangeConfirmation>(panel.Model.Quote?.Confirmation);
        Assert.False(panel.Model.Waiting);
        Assert.Single(panel.Host.Submitted);
        Assert.Equal(ExchangeRefusalMessages.PricesUpdated, panel.Model.Quote?.Notice);
        Assert.NotNull(panel.Model.Quote?.ConfirmText);
        var limit = Assert.IsType<ExchangeLimitChange>(panel.Model.LimitChange);
        Assert.Equal(original.Order.LimitTotal, limit.Previous);
        Assert.Equal(FrontierMarket.Quote(panel.State, Station, TradeSide.Buy, 10).Total, limit.Current);
        Assert.Equal(priceChanged, limit.PriceChanged);
        Assert.EndsWith(priceChanged ? "Price changed" : "Price unchanged", limit.Text);
        Assert.NotEqual(original.Order.OrderId, fresh.Order.OrderId);
        Assert.Equal(panel.Revision, StationExchange.BoundRevision(fresh.Order.OrderId));
        Assert.Equal(panel.Revision, fresh.Order.ExpectedRevision);
        Assert.Equal(ObservedUnits, fresh.Order.ExpectedBeforeUnits);

        if (limit.Current > limit.Previous)
        {
            Assert.Null(panel.Confirm()); // a press right after the refusal does not accept the worse quote
            panel.Now += ExchangeTabModel.ConfirmRearmMilliseconds;
        }
        Assert.Same(fresh, panel.Confirm());
        Assert.Collection(panel.Host.Submitted, first => Assert.Same(original, first), second => Assert.Same(fresh, second));
        panel.Host.Finish(Completed(panel.Receipt(fresh), replayed: false));
        Assert.Contains("Order completed", panel.Model.Status);
        Assert.False(panel.Model.CanConfirm);
    }

    [Fact]
    public void StaleOrderWaitsForNewFactsAndDoesNotSubmitAfterRefresh()
    {
        var panel = new PanelFixture();
        panel.Preview();
        var original = Assert.IsType<ExchangeConfirmation>(panel.Confirm());

        panel.Host.Finish(Refusal(LedgerCommandRefusal.StaleRevision, StationAdmissionKind.Stale));
        Assert.Contains("Wait for the Exchange to refresh", panel.Model.Status);
        Assert.Null(panel.Confirm());
        Assert.Single(panel.Host.Submitted);
        panel.Revision++;
        panel.Refresh();
        Assert.Single(panel.Host.Submitted);

        var fresh = Assert.IsType<ExchangeConfirmation>(panel.Model.Quote?.Confirmation);
        Assert.NotEqual(original.Order.OrderId, fresh.Order.OrderId);
        Assert.NotNull(panel.Model.LimitChange);
        Assert.Single(panel.Host.Submitted);
        Assert.Same(fresh, panel.Confirm());
    }

    [Theory]
    [InlineData(50.01, LedgerCommandRefusal.PortTooFar)]
    [InlineData(null, LedgerCommandRefusal.PresenceUnknown)]
    [InlineData(-1.0, LedgerCommandRefusal.PresenceUnknown)]
    [InlineData(double.NaN, LedgerCommandRefusal.PresenceUnknown)]
    public void MissingOrOutOfRangePresenceCannotSubmit(double? distance, LedgerCommandRefusal refusal)
    {
        var panel = new PanelFixture();
        panel.Host.Distance = distance;
        panel.Refresh();
        panel.Preview();

        Assert.Equal(ExchangeRefusalMessages.ForLedger(refusal), panel.Model.Quote?.Refusal);
        Assert.Null(panel.Model.Quote?.Confirmation);
        Assert.Null(panel.Confirm());
        Assert.Empty(panel.Host.Submitted);
    }

    [Fact]
    public void ExactlyFiftyMetresAllowsConfirmationButMovingAwayBeforeClickDoesNot()
    {
        var panel = new PanelFixture();
        panel.Host.Distance = StationPresence.MaxTradeDistanceMeters;
        panel.Refresh();
        panel.Preview();
        Assert.True(panel.Model.CanConfirm);

        panel.Host.Distance++;
        panel.Refresh();
        Assert.Null(panel.Confirm());
        Assert.Equal(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.PortTooFar), panel.Model.Quote?.Refusal);
        Assert.Empty(panel.Host.Submitted);

        panel.Host.Distance = StationPresence.MaxTradeDistanceMeters;
        panel.Refresh();
        panel.Preview();
        Assert.NotNull(panel.Confirm());
        Assert.Single(panel.Host.Submitted);
    }

    [Theory]
    [InlineData(false, true, "off in settings")]
    [InlineData(true, false, "Trading unavailable")]
    public void ReadOnlyExchangeStillShowsPricesAndDeniesNewAndHeldOrders(bool setting, bool hostAvailable, string reason)
    {
        var panel = new PanelFixture();
        panel.Preview();
        Assert.True(panel.Model.CanConfirm);

        panel.TradingEnabled = setting;
        panel.Host.IsTradingAvailable = hostAvailable;
        panel.Refresh();
        Assert.NotNull(panel.Model.Board);
        Assert.Contains(reason, panel.Model.ReadOnlyReason);
        Assert.False(panel.Model.CanEdit);
        Assert.False(panel.Model.CanConfirm);
        Assert.Null(panel.Confirm());

        panel.Model.Close();
        panel.Preview();
        Assert.Null(panel.Model.Quote);
        Assert.Empty(panel.Host.Submitted);
    }

    [Fact]
    public void LostOutcomeCanOnlyRetryTheExactHeldOrderEvenAfterLedgerAdvances()
    {
        var panel = new PanelFixture();
        panel.Preview();
        var original = Assert.IsType<ExchangeConfirmation>(panel.Confirm());
        panel.Host.Finish(null);
        Assert.Contains("retry this same order", panel.Model.Status);
        Assert.True(panel.Model.CanConfirm);
        Assert.False(panel.Model.CanEdit);

        panel.Revision++;
        panel.Refresh();
        panel.Model.Close();
        panel.Preview();
        Assert.Same(original, panel.Model.Quote?.Confirmation);
        Assert.Single(panel.Host.Submitted);

        Assert.Same(original, panel.Confirm());
        Assert.Collection(panel.Host.Submitted, first => Assert.Same(original, first), second => Assert.Same(original, second));
        panel.Host.Finish(Completed(panel.Receipt(original), replayed: true));
        Assert.Equal(ExchangeRefusalMessages.OrderAlreadyRecorded, panel.Model.Status);
        Assert.False(panel.Model.CanConfirm);
        Assert.True(panel.Model.CanEdit);
    }

    [Theory]
    [InlineData(LedgerCommandRefusal.NotReady)]
    [InlineData(LedgerCommandRefusal.NativeEffectInProgress)]
    [InlineData(LedgerCommandRefusal.UntestedGameBuild)]
    public void RefusalBeforeJournalAdmissionDoesNotResolveAnEarlierLostOutcome(LedgerCommandRefusal reason)
    {
        var panel = new PanelFixture();
        panel.Preview();
        var original = Assert.IsType<ExchangeConfirmation>(panel.Confirm());
        panel.Host.Finish(null);
        Assert.Same(original, panel.Confirm());
        panel.Host.Finish(new StationTradeResult(reason, null, null, null, false, false, null, null, []));

        panel.Model.Close(); // The plugin also calls this on close.
        Assert.Contains(ExchangeRefusalMessages.ForLedger(reason)!, panel.Model.Status);
        Assert.False(panel.Model.CanEdit);
        Assert.Same(original, panel.Model.Quote?.Confirmation);
        Assert.Same(original, panel.Confirm());
        Assert.All(panel.Host.Submitted, submitted => Assert.Same(original, submitted));
    }

    [Fact]
    public void StaleResultForOrderAlreadyInTheJournalCannotOpenAReplacementConfirmation()
    {
        var panel = new PanelFixture();
        panel.Preview();
        var original = Assert.IsType<ExchangeConfirmation>(panel.Confirm());
        panel.Receipts = [panel.Receipt(original)];
        panel.Revision++;
        panel.Refresh();
        panel.Host.Finish(Refusal(LedgerCommandRefusal.StaleRevision, StationAdmissionKind.Stale));

        Assert.Equal(ExchangeRefusalMessages.OrderAlreadyRecorded, panel.Model.Quote?.Refusal);
        Assert.Null(panel.Model.Quote?.Confirmation);
        Assert.Null(panel.Confirm());
        Assert.Single(panel.Host.Submitted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LateCompletionCannotChangeTheQuoteAfterSessionOrWorldChanges(bool worldChanged)
    {
        var panel = new PanelFixture();
        panel.Preview();
        var original = Assert.IsType<ExchangeConfirmation>(panel.Confirm());
        var previousReceipt = panel.Receipt(original);

        if (worldChanged)
            panel.State = panel.State with { WorldId = Guid.NewGuid() };
        else
            panel.Session = Guid.NewGuid();
        panel.Refresh();
        Assert.False(panel.Model.Waiting);
        Assert.Null(panel.Model.Quote);

        panel.Preview();
        var newQuote = Assert.IsType<ExchangeQuoteView>(panel.Model.Quote);
        panel.Host.Finish(Completed(previousReceipt, replayed: false));
        Assert.Same(newQuote, panel.Model.Quote);
        Assert.Equal(string.Empty, panel.Model.Status);
        Assert.Single(panel.Host.Submitted);
    }

    [Fact]
    public void LostCompletionTimesOutToTheSameOrderRetryAndNeverResubmitsByItself()
    {
        var panel = new PanelFixture();
        panel.Preview();
        var original = Assert.IsType<ExchangeConfirmation>(panel.Confirm());
        var late = panel.Host.Lose();

        panel.Now += ExchangeTabModel.CompletionTimeoutMilliseconds - 1;
        Assert.False(panel.Model.Expire());
        Assert.True(panel.Model.Waiting);
        Assert.False(panel.Model.CanConfirm);

        panel.Now++;
        Assert.True(panel.Model.Expire());
        Assert.False(panel.Model.Waiting);
        Assert.Contains("retry this same order", panel.Model.Status);
        Assert.True(panel.Model.CanConfirm);
        Assert.False(panel.Model.CanEdit);
        panel.Now += 10 * ExchangeTabModel.CompletionTimeoutMilliseconds;
        Assert.False(panel.Model.Expire());
        panel.Refresh();
        Assert.Single(panel.Host.Submitted);

        // The timed-out attempt's completion arrives late: it is ignored, and the order stays held for an explicit retry.
        var status = panel.Model.Status;
        late(Completed(panel.Receipt(original), replayed: false));
        Assert.Equal(status, panel.Model.Status);
        Assert.True(panel.Model.CanConfirm);
        Assert.False(panel.Model.CanEdit);
        Assert.Single(panel.Host.Submitted);

        // The explicit retry is the same order, so the station replays it rather than trading twice.
        var retry = Assert.IsType<ExchangeConfirmation>(panel.Confirm());
        Assert.Equal(original, retry);
        Assert.Equal(original.Order.OrderId, panel.Host.Submitted[1].Order.OrderId);
        panel.Host.Finish(Completed(panel.Receipt(original), replayed: true));
        Assert.Equal(ExchangeRefusalMessages.OrderAlreadyRecorded, panel.Model.Status);
        Assert.False(panel.Model.CanConfirm);
        Assert.True(panel.Model.CanEdit);
    }

    [Fact]
    public void ALateCompletionCannotSettleTheRetryThatReplacedIt()
    {
        var panel = new PanelFixture();
        panel.Preview();
        var original = Assert.IsType<ExchangeConfirmation>(panel.Confirm());
        var late = panel.Host.Lose();
        panel.Now += ExchangeTabModel.CompletionTimeoutMilliseconds;
        Assert.True(panel.Model.Expire());
        Assert.NotNull(panel.Confirm());
        Assert.True(panel.Model.Waiting);

        // A definite "nothing happened" for the first attempt says nothing about the retry still in flight.
        late(Refusal(LedgerCommandRefusal.StaleRevision, StationAdmissionKind.New));
        Assert.True(panel.Model.Waiting);
        Assert.Equal("Submitting order…", panel.Model.Status);
        Assert.False(panel.Model.CanEdit);
        Assert.Null(panel.Model.LimitChange);

        panel.Host.Finish(Completed(panel.Receipt(original), replayed: false));
        Assert.False(panel.Model.Waiting);
        Assert.Contains("Order completed", panel.Model.Status);
        Assert.Equal(2, panel.Host.Submitted.Count);
    }

    [Fact]
    public void ACompletionInTimeIsNotDisturbedByTheTimeout()
    {
        var panel = new PanelFixture();
        panel.Preview();
        var original = Assert.IsType<ExchangeConfirmation>(panel.Confirm());
        panel.Now += ExchangeTabModel.CompletionTimeoutMilliseconds - 1;
        panel.Host.Finish(Completed(panel.Receipt(original), replayed: false));
        panel.Now += ExchangeTabModel.CompletionTimeoutMilliseconds;
        Assert.False(panel.Model.Expire());
        Assert.Contains("Order completed", panel.Model.Status);
    }

    private static StationTradeResult Refusal(LedgerCommandRefusal refusal, StationAdmissionKind admission) =>
        new(refusal, null, null, null, false, false, null, null, [], Admission: admission);

    private static StationTradeResult Completed(StationReceipt receipt, bool replayed) =>
        new(LedgerCommandRefusal.None, null, null, receipt, replayed, !replayed, null, null, [],
            Admission: replayed ? StationAdmissionKind.Replay : StationAdmissionKind.New);

    [Theory]
    [InlineData(false, true, false, "Port not read while trading is off")]
    [InlineData(false, false, true, "Port not read while trading is off")]
    [InlineData(true, false, true, "Port not read while trading is unavailable")]
    [InlineData(true, true, true, "Port not read while trading is paused on this game version")]
    [InlineData(true, true, false, "Port quantity unavailable")]
    public void TheBoardSaysWhyPortsWereNotRead(bool enabled, bool available, bool untestedBuild, string port)
    {
        // The host reads no port while trading is off, unavailable or paused on an untested build, and returns none.
        // The ledger's own Paused flag does not stop reads, so it gives no reason.
        var ledger = WorldLedger.Create(23, FrontierState.Fixture(), exchange: WorldExchange.Create(Commodity) with
        {
            Ports = [new(Station, Port, 1)],
            Paused = true
        });
        var model = new ExchangeTabModel(() => 0);
        model.Apply(new(ledger, Generation, [], enabled, available,
            untestedBuild ? LedgerCommandRefusal.UntestedGameBuild : LedgerCommandRefusal.None));
        Assert.Equal(port, model.Board!.Rows.Single(row => row.Station.Id == Station).Port);
    }

    private sealed class PanelFixture
    {
        private ulong nextNonce;

        public PanelFixture()
        {
            Model = new(() => Now);
            Refresh();
        }

        public long Now { get; set; } = 1_000;
        public ExchangeTabModel Model { get; }
        public FakeHost Host { get; } = new();
        public FrontierState State { get; set; } = FrontierState.Fixture();
        public StationReceipt[]? Receipts { get; set; }
        public long Revision { get; set; } = 23;
        public Guid Session { get; set; } = Generation;
        public bool TradingEnabled { get; set; } = true;

        public void Refresh()
        {
            var ledger = WorldLedger.Create(Revision, State, exchange: WorldExchange.Create(Commodity) with
            {
                Ports = [new(Station, Port, 1)],
                Receipts = Receipts
            });
            var ports = Host.CapturePorts(ledger, Session).Select(p =>
                ExchangePortView.FromObservation(p.StationId, Commodity, p.Observation, p.DistanceMeters)).ToArray();
            Model.Apply(new(ledger, Session, ports, TradingEnabled, Host.IsTradingAvailable, LedgerCommandRefusal.None));
        }

        public void Preview() => Model.Preview(Station, TradeSide.Buy, "10", ++nextNonce);

        public ExchangeConfirmation? Confirm()
        {
            var confirmation = Model.BeginConfirm();
            if (confirmation is not null)
                Host.Submit(confirmation, () => TradingEnabled && Session == confirmation.SessionGeneration,
                    result => Model.Complete(confirmation, result, ++nextNonce));
            return confirmation;
        }

        public StationReceipt Receipt(ExchangeConfirmation confirmation) => Assert.IsType<StationReceipt>(
            StationExchange.Settle(State, null, confirmation.Order, ObservedUnits, confirmation.Order.ExpectedRevision + 1).Receipt);
    }

    private sealed class FakeHost : IExchangePanelHost
    {
        public void Acknowledge(ExchangeAcknowledgement acknowledgement, Func<bool> maySubmit,
            Action<StationAcknowledgeResult?> completed) => throw new InvalidOperationException("Unexpected acknowledgement.");

        private Action<StationTradeResult?>? completion;

        public bool IsTradingAvailable { get; set; } = true;
        public double? Distance { get; set; } = 42;
        public List<ExchangeConfirmation> Submitted { get; } = [];

        public IReadOnlyList<ExchangePortObservation> CapturePorts(WorldLedger ledger, Guid sessionGeneration) =>
            [new(Station, new PortObservation(Port, [new(Commodity, ObservedUnits, false)], ObservedUnits, 1000,
                null, null, 16, new(Commodity, true, false, 1, null, 1000, true), PortWriters.Isolated, true, MassOnly: true),
                Distance)];

        public void Submit(ExchangeConfirmation confirmation, Func<bool> maySubmit, Action<StationTradeResult?> completed)
        {
            Assert.True(IsTradingAvailable);
            Assert.True(maySubmit());
            Assert.Null(completion);
            Submitted.Add(confirmation);
            completion = completed;
        }

        /// <summary>The completion is lost for now; the caller may deliver it late.</summary>
        public Action<StationTradeResult?> Lose()
        {
            var complete = Assert.IsType<Action<StationTradeResult?>>(completion);
            completion = null;
            return complete;
        }

        public void Finish(StationTradeResult? result)
        {
            var complete = Assert.IsType<Action<StationTradeResult?>>(completion);
            completion = null;
            complete(result);
        }
    }
}
