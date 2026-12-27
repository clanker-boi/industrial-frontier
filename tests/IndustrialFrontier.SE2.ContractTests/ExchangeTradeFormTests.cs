using System.Text;
using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>R02 trade form: typed quantity, presets, Max, the live preview and one trade per confirm.</summary>
public sealed class ExchangeTradeFormTests
{
    private static readonly Guid Generation = Guid.Parse("5b0f6c59-3f0e-4a4b-9b55-1c6a1a2f7d11");
    private const string Commodity = "95bff505-91f6-4849-9f9e-38d96f43281b";
    private const string Station = "quarry";
    private const string Port = "port:quarry";

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("+5")]
    [InlineData("abc")]
    [InlineData("1.5")]
    [InlineData("1,000")]
    [InlineData(" 5")]
    [InlineData("1e3")]
    [InlineData("10001")]
    [InlineData("99999999999999999999")]
    public void BadTypedQuantitiesAreExplainedAndCannotBeConfirmed(string text)
    {
        var form = new Form();
        form.Type(text);

        Assert.Equal("Enter a whole quantity from 1 to 10000.", form.Model.Quote?.Refusal);
        Assert.False(form.Model.CanConfirm);
        Assert.Null(form.Model.BeginConfirm());
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void AnEmptyQuantityHasNoQuoteAndCannotBeConfirmed(string? text)
    {
        var form = new Form();
        form.Type("5");
        form.Type(text);

        Assert.Null(form.Model.Quote);
        Assert.False(form.Model.CanConfirm);
        Assert.Null(form.Model.BeginConfirm());
    }

    [Fact]
    public void TypingPreviewsAtOnceWithExactCentsMassAndFit()
    {
        var form = new Form();
        form.Type("10");

        var quote = Assert.IsType<ExchangeQuoteView>(form.Model.Quote);
        var expected = FrontierMarket.Quote(form.State, Station, TradeSide.Buy, 10).Total;
        Assert.Equal(expected, quote.Total);
        Assert.Equal(expected, quote.Confirmation!.Order.LimitTotal);
        Assert.Equal("Mass 10 kg · Fits in the port", quote.CargoText);
        Assert.True(form.Model.CanConfirm);
    }

    [Fact]
    public void ThePreviewFollowsTheFactsWithoutBeingAskedAgain()
    {
        var form = new Form();
        form.Type("10");
        var first = form.Model.Quote!.Confirmation!.Order;

        form.State = FrontierMarket.Advance(form.State, 10).State;
        form.Revision++;
        form.OreInPort = 40;
        form.Refresh();

        var next = form.Model.Quote!.Confirmation!.Order;
        Assert.Equal(form.Revision, next.ExpectedRevision);
        Assert.Equal(40, next.ExpectedBeforeUnits);
        Assert.Equal(FrontierMarket.Quote(form.State, Station, TradeSide.Buy, 10).Total, next.LimitTotal);
        Assert.NotEqual(first.OrderId, next.OrderId);
    }

    [Fact]
    public void MaxIsClampedToThePortsFreeRoomAndOneMoreWontFit()
    {
        var form = new Form { OreInPort = 16_750 };
        form.Refresh();
        form.Model.ChooseMax(Station, TradeSide.Buy, 1);

        Assert.Equal("50", form.Model.Quantity);
        Assert.Equal(50, form.Model.Quote?.Confirmation?.Order.Units);
        Assert.True(form.Model.CanConfirm);

        form.Type("51");
        Assert.Equal("Won't fit: the port has room for 50 more units.", form.Model.Quote?.Refusal);
        Assert.EndsWith("Won't fit in the port", form.Model.Quote?.CargoText);
        Assert.False(form.Model.CanConfirm);
        Assert.Null(form.Model.BeginConfirm());
    }

    [Fact]
    public void MaxOfABuyWithALargePortStopsAtWhatTheCreditsPayFor()
    {
        var form = new Form();
        form.Model.ChooseMax(Station, TradeSide.Buy, 1);

        var units = form.Model.Quote!.Confirmation!.Order.Units;
        Assert.True(FrontierMarket.Quote(form.State, Station, TradeSide.Buy, units).Total <= form.State.Credits);
        Assert.True(FrontierMarket.Quote(form.State, Station, TradeSide.Buy, units + 1).Total > form.State.Credits);
    }

    [Fact]
    public void MaxOfASellIsEveryWholeUnitInThePort()
    {
        var form = new Form { OreInPort = 37 };
        form.Refresh();
        form.Model.ChooseMax(Station, TradeSide.Sell, 1);

        Assert.Equal("37", form.Model.Quantity);
        Assert.Equal(TradeSide.Sell, form.Model.Side);
        Assert.Equal(37, form.Model.Quote?.Confirmation?.Order.Units);
    }

    [Fact]
    public void MaxWithNothingToSellChoosesOneAndSaysWhy()
    {
        var form = new Form { OreInPort = 0 };
        form.Refresh();
        form.Model.ChooseMax(Station, TradeSide.Sell, 1);

        Assert.Equal("1", form.Model.Quantity);
        Assert.NotNull(form.Model.Quote?.Refusal);
        Assert.False(form.Model.CanConfirm);
    }

    [Fact]
    public void APresetSetsTheQuantityAndTellsTheScreenToRewriteTheBox()
    {
        var form = new Form();
        var version = form.Model.QuantityVersion;
        form.Model.Choose(Station, TradeSide.Buy, 100, 1);

        Assert.Equal("100", form.Model.Quantity);
        Assert.NotEqual(version, form.Model.QuantityVersion);
        Assert.Equal(100, form.Model.Quote?.Confirmation?.Order.Units);
    }

    [Fact]
    public void RepeatedClicksOnOneOrderMoveGoodsOnce()
    {
        var game = new Game();
        var first = Assert.IsType<ExchangeConfirmation>(game.Model.BeginConfirm());
        for (var repeat = 0; repeat < 10; repeat++) Assert.Null(game.Model.BeginConfirm()); // while submitting
        game.Complete(first, game.Apply(first));
        for (var repeat = 0; repeat < 10; repeat++) Assert.Null(game.Model.BeginConfirm()); // after the receipt
        game.Refresh();
        Assert.Null(game.Model.BeginConfirm()); // and after the next live refresh

        Assert.Equal(1, game.Moves);
        Assert.Equal(string.Empty, game.Model.Quantity);
        Assert.Contains("Order completed", game.Model.Status);
    }

    [Fact]
    public void RetriesOfAnUnknownOutcomeReplayTheSameOrderAndMoveGoodsOnce()
    {
        var game = new Game();
        var first = Assert.IsType<ExchangeConfirmation>(game.Model.BeginConfirm());
        game.Apply(first); // applied by the server, but the answer is lost
        game.Complete(first, null);
        game.Refresh();

        var retry = Assert.IsType<ExchangeConfirmation>(game.Model.BeginConfirm());
        Assert.Equal(first.Order, retry.Order);
        var replay = game.Apply(retry);
        Assert.True(replay.Replayed);
        game.Complete(retry, replay);

        Assert.Null(game.Model.BeginConfirm());
        Assert.Equal(1, game.Moves);
        Assert.Equal(ExchangeRefusalMessages.OrderAlreadyRecorded, game.Model.Status);
    }

    [Fact]
    public void ARefusedOrderKeepsTheQuantityAndPreviewsItAgain()
    {
        var form = new Form();
        form.Type("10");
        var first = Assert.IsType<ExchangeConfirmation>(form.Model.BeginConfirm());
        form.Model.Complete(first, new(LedgerCommandRefusal.PortRejected, null, null, null, false, false, null, null, [],
            PortRefusal.StaleInventory), 500);

        Assert.Equal("10", form.Model.Quantity);
        Assert.NotEqual(first.Order.OrderId, form.Model.Quote?.Confirmation?.Order.OrderId);
        Assert.False(form.Model.Waiting);
    }

    [Fact]
    public void ANewSessionEmptiesTheForm()
    {
        var form = new Form();
        form.Type("10");
        form.Session = Guid.NewGuid();
        form.Refresh();

        Assert.Equal(string.Empty, form.Model.Quantity);
        Assert.Null(form.Model.Quote);
    }

    // The quarry's stock sets its prices: less stock makes a buy dearer and a sale pay more.
    private static FrontierState QuarryStock(FrontierState state, long stock) =>
        state with { Stations = [.. state.Stations.Select(s => s.Id == Station ? s with { Stock = stock } : s)] };

    private static StationTradeResult Refused(LedgerCommandRefusal refusal, PortRefusal port = PortRefusal.None) =>
        new(refusal, null, null, null, false, false, null, null, [], port);

    private static void Move(Form form, long stock)
    {
        form.State = QuarryStock(form.State, stock);
        form.Revision++;
        form.Refresh();
    }

    [Theory]
    [InlineData(LedgerCommandRefusal.StaleRevision, "double click")]
    [InlineData(LedgerCommandRefusal.StaleRevision, "held Enter")]
    [InlineData(LedgerCommandRefusal.StaleRevision, "repeated Enter")]
    [InlineData(LedgerCommandRefusal.PortRejected, "double click")]
    [InlineData(LedgerCommandRefusal.PortRejected, "held Enter")]
    public void ARefusalThatWorsensThePriceIsNotAcceptedByTheSameGesture(LedgerCommandRefusal refusal, string gesture)
    {
        const int enter = 13;
        var now = 10_000L;
        var press = new ConfirmGesture(() => now);
        var form = new Form(() => now);
        form.Type("10");
        if (gesture == "double click") press.PointerDown();
        else press.KeyDown(enter);
        var first = Assert.IsType<ExchangeConfirmation>(form.Model.BeginConfirm(press.StartedAt));
        if (gesture == "repeated Enter") press.KeyUp(enter);

        Move(form, 200);
        now += 20;
        form.Model.Complete(first, Refused(refusal,
            refusal == LedgerCommandRefusal.PortRejected ? PortRefusal.StaleInventory : PortRefusal.None), 500);
        var next = form.Model.Quote!.Confirmation!.Order;
        Assert.True(next.LimitTotal > first.Order.LimitTotal);
        Assert.Contains(FormattableString.Invariant(
            $"Price changed from {first.Order.LimitTotal:N2} cr to {next.LimitTotal:N2} cr"), form.Model.PriceWarning);
        if (refusal == LedgerCommandRefusal.PortRejected)
            Assert.Contains(FormattableString.Invariant(
                $"Old price {first.Order.LimitTotal:N2} cr, new price {next.LimitTotal:N2} cr."), form.Model.Status);

        if (gesture == "held Enter")
            // The key never goes up: auto-repeat clicks long after any delay, and still nothing is submitted.
            for (var repeat = 0; repeat < 200; repeat++)
            {
                now += 33;
                press.KeyDown(enter);
                Assert.Null(form.Model.BeginConfirm(press.StartedAt));
                if (repeat == 100) form.Refresh();
            }
        else
            for (var repeat = 0; repeat < 5; repeat++)
            {
                now += 100;
                if (gesture == "double click") press.PointerDown();
                else press.KeyDown(enter);
                Assert.Null(form.Model.BeginConfirm(press.StartedAt));
                press.KeyUp(enter);
            }

        // Released, the delay passed, pressed again: the player accepts the shown price.
        press.KeyUp(enter);
        now += ExchangeTabModel.ConfirmRearmMilliseconds;
        press.KeyDown(enter);
        Assert.Equal(next.LimitTotal, form.Model.BeginConfirm(press.StartedAt)?.Order.LimitTotal);
    }

    [Fact]
    public void AKeyUpMissedWhenFocusLeftDoesNotSwallowTheNextPress()
    {
        const int enter = 13;
        var now = 10_000L;
        var press = new ConfirmGesture(() => now);
        press.KeyDown(enter); // confirms; the button disables, focus leaves and the release is never seen
        press.FocusLost();

        now += 5_000;
        press.KeyDown(enter);

        Assert.Equal(now, press.StartedAt);
    }

    [Fact]
    public void AKeyStillHeldWhenFocusLeftIsNotANewPress()
    {
        const int enter = 13;
        var now = 10_000L;
        var press = new ConfirmGesture(() => now);
        press.KeyDown(enter);
        press.FocusLost();

        now += 1_000; // the longest delay before the first repeat
        press.KeyDown(enter);
        for (var repeat = 0; repeat < 100; repeat++)
        {
            now += repeat % 2 == 0 ? 33 : 400;
            press.KeyDown(enter);
            if (repeat == 50) press.FocusLost();
        }
        Assert.Equal(10_000L, press.StartedAt);

        press.KeyUp(enter);
        now += 10;
        press.KeyDown(enter);
        Assert.Equal(now, press.StartedAt);
    }

    [Theory]
    [InlineData(TradeSide.Buy, 200)]
    [InlineData(TradeSide.Sell, 400)]
    public void ATickThatWorsensTheShownPriceJustBeforeAClickNeedsALaterPress(TradeSide side, long stock)
    {
        var now = 10_000L;
        var form = new Form(() => now);
        form.Model.Preview(Station, side, "10", 1);
        var old = form.Model.Quote!.Confirmation!.Order.LimitTotal;
        now += 5_000;

        var pressed = now; // the button went down before the new price was drawn
        now += 5;
        Move(form, stock);
        var current = form.Model.Quote!.Confirmation!.Order.LimitTotal;
        Assert.NotEqual(old, current);
        Assert.Equal(new ExchangeLimitChange(old, current), form.Model.LimitChange);
        Assert.Contains("again to accept it", form.Model.PriceWarning);
        Assert.Null(form.Model.BeginConfirm(pressed));
        now += 100;
        Assert.Null(form.Model.BeginConfirm()); // too soon to have been read

        now += ExchangeTabModel.ConfirmRearmMilliseconds;
        Assert.Equal(current, form.Model.BeginConfirm()?.Order.LimitTotal);
    }

    [Theory]
    [InlineData(400)] // cheaper for a buy
    [InlineData(300)] // unchanged
    public void AnUnchangedOrBetterPriceDoesNotNag(long stock)
    {
        var now = 10_000L;
        var form = new Form(() => now);
        form.Type("10");
        Move(form, stock);
        Assert.Null(form.Model.PriceWarning);

        var first = Assert.IsType<ExchangeConfirmation>(form.Model.BeginConfirm());
        form.Model.Complete(first, Refused(LedgerCommandRefusal.PortRejected, PortRefusal.StaleInventory), 500);
        Assert.Null(form.Model.PriceWarning);
        Assert.NotNull(form.Model.BeginConfirm());
    }

    [Fact]
    public void ThePlayersOwnChangeOfQuantityNeedsNoSecondPress()
    {
        var form = new Form();
        form.Type("10");
        form.Type("20");

        Assert.Null(form.Model.PriceWarning);
        Assert.NotNull(form.Model.BeginConfirm());
    }

    [Fact]
    public void APriceFirstShownAfterTheFactsArriveStillNeedsALaterPress()
    {
        var now = 10_000L;
        var form = new Form(() => now);
        form.Type("10");
        var first = Assert.IsType<ExchangeConfirmation>(form.Model.BeginConfirm());
        form.Model.Complete(first, Refused(LedgerCommandRefusal.StaleRevision), 500);
        Assert.Null(form.Model.BeginConfirm()); // no new facts yet

        now += 5_000;
        var pressedBeforeItAppeared = now - 1;
        Move(form, 200);

        Assert.NotNull(form.Model.Quote?.Confirmation);
        Assert.Null(form.Model.BeginConfirm(pressedBeforeItAppeared));
        Assert.Null(form.Model.BeginConfirm());
        now += ExchangeTabModel.ConfirmRearmMilliseconds;
        Assert.NotNull(form.Model.BeginConfirm());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnOrderThatCompletesWithThePanelClosedLeavesNoForm(bool refused)
    {
        var form = new Form();
        form.Model.Preview(Station, TradeSide.Sell, "10", 1);
        var first = Assert.IsType<ExchangeConfirmation>(form.Model.BeginConfirm());
        form.Model.Close();
        form.Model.Complete(first, refused ? Refused(LedgerCommandRefusal.PortRejected, PortRefusal.StaleInventory)
            : Refused(LedgerCommandRefusal.NotReady), 500);
        form.Model.Open();

        Assert.Equal(string.Empty, form.Model.Quantity);
        Assert.Equal(string.Empty, form.Model.StationId);
        Assert.Null(form.Model.Quote);
        Assert.Null(form.Model.BeginConfirm());
        Assert.NotEmpty(form.Model.Status);
    }

    [Fact]
    public void AHeldOrderStillNamesItsStationAndSideForAReopenedPanel()
    {
        var form = new Form();
        form.Model.Preview(Station, TradeSide.Sell, "10", 1);
        var first = Assert.IsType<ExchangeConfirmation>(form.Model.BeginConfirm());
        form.Model.Close();
        form.Model.Complete(first, null, 500);
        form.Model.Open();
        form.Refresh();

        Assert.Equal(Station, form.Model.StationId);
        Assert.Equal(TradeSide.Sell, form.Model.Side);
        Assert.Equal("10", form.Model.Quantity);
        Assert.Equal(first.Order, form.Model.BeginConfirm()?.Order);
    }

    private static PortObservation Observation(long ore) => new(Port,
        ore == 0 ? [] : [new(Commodity, ore, false)], ore, 16_800, null, null, null,
        new(Commodity, true, false, 1, null, null, true), PortWriters.Isolated, true, MassOnly: true, NoStackLimit: true);

    private sealed class Form
    {
        private ulong nonce;

        public Form(Func<long>? clock = null)
        {
            Model = new(clock ?? (() => 0));
            Refresh();
        }

        public ExchangeTabModel Model { get; }
        public FrontierState State { get; set; } = FrontierState.Fixture();
        public long Revision { get; set; } = 7;
        public Guid Session { get; set; } = Generation;
        public long OreInPort { get; set; } = 12;

        public WorldLedger Ledger => WorldLedger.Create(Revision, State,
            exchange: WorldExchange.Create(Commodity) with { Ports = [new(Station, Port, 1)] });

        public void Refresh(WorldLedger? ledger = null) => Model.Apply(new(ledger ?? Ledger, Session,
            [ExchangePortView.FromObservation(Station, Commodity, Observation(OreInPort), 10)], true, true,
            LedgerCommandRefusal.None));

        public void Type(string? text) => Model.Preview(Station, TradeSide.Buy, text, ++nonce);
    }

    // The form against the real LedgerSessionState and journal, with a port that counts native moves.
    private sealed class Game
    {
        private readonly LedgerSessionState session = new(true, WorldLedgerCodec.MaxPayloadBytes,
            () => LedgerAuthorityEnvironment.SinglePlayer);
        private readonly FakePort port = new FakePort().Ore().With((FakePort.Item, 12m));
        private ulong nonce;

        public Game()
        {
            var ledger = WorldLedger.Create(1, FrontierState.Fixture(), exchange:
                WorldExchange.Create(FakePort.Item) with { Ports = [new(Station, FakePort.QuarryPort, 1)] });
            session.Init(Encoding.UTF8.GetString(WorldLedgerCodec.Encode(ledger)));
            session.MarkReady();
            Model = new(() => 0);
            Refresh();
            Model.Preview(Station, TradeSide.Buy, "10", ++nonce);
        }

        public ExchangeTabModel Model { get; }
        public int Moves => port.Applies;

        public void Refresh() => Model.Apply(new(session.Capture().Ledger, session.SessionGeneration,
            [ExchangePortView.FromObservation(Station, FakePort.Item,
                port.Observe(FakePort.QuarryPort, FakePort.Item).Observation!, 10)], true, true, LedgerCommandRefusal.None));

        public StationTradeResult Apply(ExchangeConfirmation confirmation) => session.ApplyStationTrade(
            new(LedgerCaller.AuthenticatedServer, confirmation.SessionGeneration, confirmation.Order.ExpectedRevision),
            confirmation.Order, new(FakePort.QuarryPort, 10), port);

        public void Complete(ExchangeConfirmation confirmation, StationTradeResult? result) =>
            Model.Complete(confirmation, result, ++nonce);
    }
}
