using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class ExchangeTabAcknowledgementTests
{
    [Fact]
    public void ReportOfferAndReviewPrecedeTheExplicitSubmissionOfOneReceipt()
    {
        var panel = new PanelFixture();
        var receipt = panel.Quarry;
        Assert.True(panel.Model.CanAcknowledge);
        Assert.Contains("UNCERTAIN", Assert.Single(panel.Model.UncertainReceipts).Text);

        panel.Model.ReviewAcknowledgement();
        panel.Model.OfferAcknowledgement(Guid.Empty);
        Assert.Null(panel.Confirm());
        Assert.Empty(panel.Host.Submitted);

        panel.Model.OfferAcknowledgement(receipt.Order.OrderId);
        Assert.Equal(ExchangeAcknowledgementStage.OfferReport, panel.Model.AcknowledgementStage);
        Assert.Equal(receipt.Order.OrderId, panel.Model.SelectedUncertainReceipt?.OrderId);
        Assert.Null(panel.Confirm());
        Assert.Empty(panel.Host.Submitted);

        panel.Model.ReviewAcknowledgement();
        Assert.Equal(ExchangeAcknowledgementStage.Confirm, panel.Model.AcknowledgementStage);
        Assert.Empty(panel.Host.Submitted);
        var original = new ExchangeAcknowledgement(panel.Host.Session.SessionGeneration,
            panel.Host.Session.Capture().Revision, receipt.Order.StationId, receipt.Order.OrderId);
        var submitted = Assert.IsType<ExchangeAcknowledgement>(panel.Confirm());
        Assert.Equal(original, submitted);
        Assert.Same(submitted, Assert.Single(panel.Host.Submitted));
        Assert.Equal(ExchangeAcknowledgementStage.Submitting, panel.Model.AcknowledgementStage);
        Assert.Null(panel.Confirm());

        var result = panel.Finish();
        Assert.True(result.Resumed);
        Assert.Equal(ExchangeAcknowledgementStage.None, panel.Model.AcknowledgementStage);
        Assert.Contains("ledger is active", panel.Model.AcknowledgementStatus);
        Assert.Empty(panel.Model.UncertainReceipts);
        Assert.Contains("acknowledged", Assert.Single(panel.Model.Board!.Receipts));
        Assert.False(panel.Model.CanAcknowledge);
        Assert.Single(panel.Host.Submitted);
    }

    [Theory]
    [InlineData(false, true, LedgerCommandRefusal.Quarantined)]
    [InlineData(true, false, LedgerCommandRefusal.Quarantined)]
    [InlineData(true, true, LedgerCommandRefusal.UntestedGameBuild)]
    public void DisablingAnAcknowledgementAfterAnOfferClearsTheSelectionAndPreventsWrites(bool enabled,
        bool available, LedgerCommandRefusal gate)
    {
        var panel = new PanelFixture();
        panel.OfferAndReview(panel.Quarry);
        panel.TradingEnabled = enabled;
        panel.Host.IsTradingAvailable = available;
        panel.Blocked = gate;
        panel.Refresh();

        Assert.False(panel.Model.CanAcknowledge);
        Assert.Equal(ExchangeAcknowledgementStage.None, panel.Model.AcknowledgementStage);
        Assert.Null(panel.Model.SelectedUncertainReceipt);
        Assert.Single(panel.Model.UncertainReceipts);
        panel.OfferAndReview(panel.Quarry);
        Assert.Null(panel.Confirm());
        Assert.Empty(panel.Host.Submitted);
    }

    [Fact]
    public void LocalRevisionChangeBeforeConfirmRequiresReviewOfTheCurrentReceipt()
    {
        var panel = new PanelFixture(twoReceipts: true);
        panel.OfferAndReview(panel.Quarry);

        var elsewhere = panel.Host.AcknowledgeDirectly(panel.Foundry!);
        Assert.True(elsewhere.Accepted);
        Assert.False(elsewhere.Resumed);
        panel.Refresh();
        Assert.Equal(ExchangeAcknowledgementStage.None, panel.Model.AcknowledgementStage);
        Assert.Contains("Review the current receipt", panel.Model.AcknowledgementStatus);
        Assert.Null(panel.Confirm());
        Assert.Empty(panel.Host.Submitted);
        Assert.Equal(panel.Quarry.Order.OrderId, Assert.Single(panel.Model.UncertainReceipts).OrderId);

        panel.OfferAndReview(panel.Quarry);
        var submitted = Assert.IsType<ExchangeAcknowledgement>(panel.Confirm());
        Assert.Equal(elsewhere.Snapshot!.Revision, submitted.ExpectedRevision);
        Assert.Equal(panel.Quarry.Order.OrderId, submitted.OrderId);
    }

    [Fact]
    public void HostStaleRefusalClearsConfirmationAndShowsTheRemainingWitnessForFreshReview()
    {
        var panel = new PanelFixture(twoReceipts: true);
        panel.OfferAndReview(panel.Quarry);
        var original = Assert.IsType<ExchangeAcknowledgement>(panel.Confirm());
        Assert.True(panel.Host.AcknowledgeDirectly(panel.Foundry!).Accepted);

        var stale = panel.Finish();
        Assert.Equal(LedgerCommandRefusal.StaleRevision, stale.Refusal);
        Assert.Contains("Review the current receipt", panel.Model.AcknowledgementStatus);
        Assert.Equal(ExchangeAcknowledgementStage.None, panel.Model.AcknowledgementStage);
        Assert.Null(panel.Model.SelectedUncertainReceipt);
        Assert.Null(panel.Confirm());
        Assert.Equal(panel.Quarry.Order.OrderId, Assert.Single(panel.Model.UncertainReceipts).OrderId);
        Assert.Single(panel.Host.Submitted);

        panel.OfferAndReview(panel.Quarry);
        var fresh = Assert.IsType<ExchangeAcknowledgement>(panel.Confirm());
        Assert.NotEqual(original.ExpectedRevision, fresh.ExpectedRevision);
        Assert.Equal(original.OrderId, fresh.OrderId);
        Assert.True(panel.Finish().Resumed);
    }

    [Fact]
    public void OrdinaryRefusalClearsTheSelectionWithoutAnAutomaticRetry()
    {
        var panel = new PanelFixture();
        panel.OfferAndReview(panel.Quarry);
        Assert.NotNull(panel.Confirm());
        panel.Host.CommandsPaused = true;

        var refused = panel.Finish();
        Assert.Equal(LedgerCommandRefusal.UntestedGameBuild, refused.Refusal);
        Assert.Equal(ExchangeRefusalMessages.ForLedger(refused.Refusal), panel.Model.AcknowledgementStatus);
        Assert.Equal(ExchangeAcknowledgementStage.None, panel.Model.AcknowledgementStage);
        Assert.Null(panel.Model.SelectedUncertainReceipt);
        Assert.Null(panel.Confirm());
        Assert.Single(panel.Host.Submitted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolvedReceiptIsSkippedAndAnotherWitnessKeepsTradingQuarantined(bool replay)
    {
        var panel = new PanelFixture(twoReceipts: true);
        panel.OfferAndReview(panel.Quarry);
        Assert.NotNull(panel.Confirm());
        if (replay)
            Assert.True(panel.Host.AcknowledgeDirectly(panel.Quarry).Accepted);

        var result = panel.Finish();
        Assert.True(result.Accepted);
        Assert.Equal(replay, result.Replayed);
        Assert.False(result.Resumed);
        Assert.Contains(replay ? "already acknowledged" : "was acknowledged", panel.Model.AcknowledgementStatus);
        Assert.Contains("remains quarantined", panel.Model.AcknowledgementStatus);
        Assert.Contains("another uncertain receipt", panel.Model.AcknowledgementStatus);
        Assert.Equal(panel.Foundry!.Order.OrderId, Assert.Single(panel.Model.UncertainReceipts).OrderId);
        Assert.Contains(panel.Model.Board!.Receipts, receipt => receipt.Contains("acknowledged"));
        Assert.Equal(WorldLedgerMode.Quarantined, panel.Host.Session.Capture().Ledger!.Mode);

        panel.Model.OfferAcknowledgement(panel.Quarry.Order.OrderId);
        Assert.Equal(ExchangeAcknowledgementStage.None, panel.Model.AcknowledgementStage);
        Assert.Null(panel.Confirm());
        Assert.Single(panel.Host.Submitted);
    }

    [Fact]
    public void LostAcknowledgementTimesOutToRefreshAndALateCompletionIsIgnored()
    {
        var panel = new PanelFixture();
        panel.OfferAndReview(panel.Quarry);
        Assert.NotNull(panel.Confirm());
        var late = panel.Host.Lose();

        panel.Now += ExchangeTabModel.CompletionTimeoutMilliseconds - 1;
        Assert.False(panel.Model.Expire());
        Assert.Equal(ExchangeAcknowledgementStage.Submitting, panel.Model.AcknowledgementStage);
        Assert.False(panel.Model.CanAcknowledge);

        panel.Now++;
        Assert.True(panel.Model.Expire());
        Assert.Equal(ExchangeAcknowledgementStage.None, panel.Model.AcknowledgementStage);
        Assert.Equal(TimedOut, panel.Model.AcknowledgementStatus);
        Assert.False(panel.Model.Expire());
        Assert.Single(panel.Host.Submitted);
        Assert.True(panel.Model.CanAcknowledge); // only a new, explicit offer and review can submit again

        // The server applied it late: the result is ignored, and the refreshed receipts show the truth.
        late();
        Assert.Equal(ExchangeAcknowledgementStage.None, panel.Model.AcknowledgementStage);
        Assert.Equal(TimedOut, panel.Model.AcknowledgementStatus);
        Assert.Empty(panel.Model.UncertainReceipts);
        Assert.False(panel.Model.CanAcknowledge);
        Assert.Single(panel.Host.Submitted);
    }

    [Fact]
    public void ALateAcknowledgementCannotSettleANewerOne()
    {
        var panel = new PanelFixture();
        panel.OfferAndReview(panel.Quarry);
        Assert.NotNull(panel.Confirm());
        var late = panel.Host.Lose();
        panel.Now += ExchangeTabModel.CompletionTimeoutMilliseconds;
        Assert.True(panel.Model.Expire());

        panel.OfferAndReview(panel.Quarry);
        var second = Assert.IsType<ExchangeAcknowledgement>(panel.Confirm());
        late();
        // The first one applied; the newer request still waits for its own outcome, which is a replay.
        Assert.Equal(ExchangeAcknowledgementStage.Submitting, panel.Model.AcknowledgementStage);
        var result = panel.Finish();
        Assert.True(result.Replayed);
        Assert.Equal(ExchangeAcknowledgementStage.None, panel.Model.AcknowledgementStage);
        Assert.Contains("already acknowledged", panel.Model.AcknowledgementStatus);
        Assert.Single(panel.Host.Session.Capture().Ledger!.Exchange!.Receipts!, r => r.Resolution is not null);
        Assert.Equal(2, panel.Host.Submitted.Count);
        Assert.Same(second, panel.Host.Submitted[1]);
    }

    private const string TimedOut = "No acknowledgement outcome was received in time. Check the refreshed receipt.";

    private sealed class PanelFixture
    {
        public PanelFixture(bool twoReceipts = false)
        {
            var state = FrontierState.Fixture();
            Quarry = Witness(state, "quarry", FakePort.QuarryPort, 1);
            Foundry = twoReceipts ? Witness(state, "foundry", FakePort.FoundryPort, 2) : null;
            var exchange = WorldExchange.Create(FakePort.Item) with
            {
                Ports = [new("quarry", FakePort.QuarryPort, 1), new("foundry", FakePort.FoundryPort, 1)],
                Receipts = Foundry is null ? [Quarry] : [Quarry, Foundry]
            };
            Host = new FakeHost(WorldLedger.Create(twoReceipts ? 3 : 2, state,
                mode: WorldLedgerMode.Quarantined, exchange: exchange));
            Model = new(() => Now);
            Refresh();
        }

        public long Now { get; set; } = 1_000;
        public ExchangeTabModel Model { get; }
        public FakeHost Host { get; }
        public StationReceipt Quarry { get; }
        public StationReceipt? Foundry { get; }
        public bool TradingEnabled { get; set; } = true;
        public LedgerCommandRefusal Blocked { get; set; } = LedgerCommandRefusal.Quarantined;

        public void Refresh()
        {
            var snapshot = Host.Session.Capture();
            var gate = Blocked == LedgerCommandRefusal.Quarantined && snapshot.Mode == LedgerSessionMode.Active
                ? LedgerCommandRefusal.None : Blocked;
            Model.Apply(new(snapshot.Ledger, Host.Session.SessionGeneration, [], TradingEnabled,
                Host.IsTradingAvailable, gate));
        }

        public void OfferAndReview(StationReceipt receipt)
        {
            Model.OfferAcknowledgement(receipt.Order.OrderId);
            Model.ReviewAcknowledgement();
        }

        public ExchangeAcknowledgement? Confirm()
        {
            var request = Model.BeginAcknowledgement();
            if (request is not null)
                Host.Acknowledge(request, () => TradingEnabled, result =>
                {
                    Refresh();
                    Model.CompleteAcknowledgement(request, result);
                });
            return request;
        }

        public StationAcknowledgeResult Finish() => Host.Finish();

        private static StationReceipt Witness(FrontierState state, string station, string port, long revision)
        {
            var order = new StationOrder(StationExchange.NewOrderId(revision, 0x1234567890abcdef), station,
                TradeSide.Buy, 5, 500m, port, FakePort.Item, 0, revision);
            var settled = StationExchange.Settle(state, null, order, 0, revision + 1);
            return StationExchange.Uncertain(Assert.IsType<StationReceipt>(settled.Receipt));
        }
    }

    private sealed class FakeHost : IExchangePanelHost
    {
        private (ExchangeAcknowledgement Request, Func<bool> Allowed, Action<StationAcknowledgeResult?> Complete)? pending;

        public FakeHost(WorldLedger ledger)
        {
            Session = new LedgerSessionState(true, environment: LedgerAuthorityEnvironment.SinglePlayer)
            {
                CommandsPaused = () => CommandsPaused
            };
            Session.Init(System.Text.Encoding.UTF8.GetString(WorldLedgerCodec.Encode(ledger)));
            Session.MarkReady();
        }

        public LedgerSessionState Session { get; }
        public List<ExchangeAcknowledgement> Submitted { get; } = [];
        public bool CommandsPaused { get; set; }
        public bool IsTradingAvailable { get; set; } = true;

        public IReadOnlyList<ExchangePortObservation> CapturePorts(WorldLedger ledger, Guid sessionGeneration) => [];

        public void Submit(ExchangeConfirmation confirmation, Func<bool> maySubmit, Action<StationTradeResult?> completed) =>
            throw new InvalidOperationException("Acknowledging a receipt must never submit a trade.");

        public void Acknowledge(ExchangeAcknowledgement acknowledgement, Func<bool> maySubmit,
            Action<StationAcknowledgeResult?> completed)
        {
            Assert.Null(pending);
            Submitted.Add(acknowledgement);
            pending = (acknowledgement, maySubmit, completed);
        }

        public StationAcknowledgeResult AcknowledgeDirectly(StationReceipt receipt) => Run(new(Session.SessionGeneration,
            Session.Capture().Revision, receipt.Order.StationId, receipt.Order.OrderId));

        /// <summary>The completion is lost for now; invoking the returned action runs the request and delivers it late.</summary>
        public Action Lose()
        {
            Assert.True(pending.HasValue);
            var (request, _, complete) = pending.Value;
            pending = null;
            return () => complete(Run(request));
        }

        public StationAcknowledgeResult Finish()
        {
            Assert.True(pending.HasValue);
            var (request, allowed, complete) = pending.Value;
            pending = null;
            Assert.True(IsTradingAvailable && allowed());
            var result = Run(request);
            complete(result);
            return result;
        }

        private StationAcknowledgeResult Run(ExchangeAcknowledgement request) => Session.AcknowledgeUncertain(
            new(LedgerCaller.AuthenticatedServer, request.SessionGeneration, request.ExpectedRevision),
            request.StationId, request.OrderId);
    }
}
