using System.Text;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// R01 N1e: LedgerSessionState.AcknowledgeUncertain, "Acknowledge and resume" (ADR-010 decision 5 and amendment 3).
/// No refund or compensation, a replay of the original order still reports Uncertain, the acknowledgement is idempotent,
/// a station that is not quarantined is refused with StationNotQuarantined, the usual authority, untested-build and
/// stale-revision checks apply, and every refusal leaves the published snapshot unchanged (the same object).
/// </summary>
public sealed class AcknowledgeUncertainTests
{
    private const string Item = FakePort.Item;
    private static readonly StationPresence Near = new(FakePort.QuarryPort, 12.5);
    private ulong nonce = 0xac4;

    private static WorldExchange Exchange(StationReceipt[]? receipts = null, bool paused = false) =>
        WorldExchange.Create(Item) with
        {
            Ports = [new("quarry", FakePort.QuarryPort, 1), new("foundry", FakePort.FoundryPort, 1)],
            Receipts = receipts, Paused = paused
        };

    private static LedgerSessionState Session(WorldLedger ledger, int max = WorldLedgerCodec.MaxPayloadBytes,
        LedgerAuthorityEnvironment environment = LedgerAuthorityEnvironment.SinglePlayer, Func<bool>? paused = null)
    {
        var session = new LedgerSessionState(true, max, () => environment) { CommandsPaused = paused };
        session.Init(Encoding.UTF8.GetString(WorldLedgerCodec.Encode(ledger)));
        session.MarkReady();
        return session;
    }

    private static LedgerCommandContext Context(LedgerSessionState session, long? revision = null, LedgerCaller? caller = null) =>
        new(caller ?? LedgerCaller.AuthenticatedServer, session.SessionGeneration, revision ?? session.Capture().Revision);

    private StationOrder Buy(LedgerSessionState session, string station = "quarry", string port = FakePort.QuarryPort) =>
        new(StationExchange.NewOrderId(session.Capture().Revision, nonce++), station, TradeSide.Buy, 5, 500m, port, Item, 0,
            session.Capture().Revision);

    // A witness made the way the session makes one: a settled order at ExpectedRevision + 1, turned Uncertain.
    private static StationReceipt Witness(FrontierState state, string station, string port, long expectedRevision, ulong id) =>
        StationExchange.Uncertain(StationExchange.Settle(state, null,
            new(StationExchange.NewOrderId(expectedRevision, id), station, TradeSide.Buy, 5, 500m, port, Item, 0, expectedRevision),
            0, expectedRevision + 1).Receipt!);

    // A quarantined ledger at revision 2 whose only witness is the quarry's Uncertain buy.
    private static (LedgerSessionState Session, StationReceipt Witness) Quarantined(Func<bool>? paused = null,
        LedgerAuthorityEnvironment environment = LedgerAuthorityEnvironment.SinglePlayer, int max = WorldLedgerCodec.MaxPayloadBytes,
        bool exchangePaused = false)
    {
        var state = FrontierState.Fixture();
        var witness = Witness(state, "quarry", FakePort.QuarryPort, 1, 0x51);
        var session = Session(WorldLedger.Create(2, state, mode: WorldLedgerMode.Quarantined,
            exchange: Exchange([witness], exchangePaused)), max, environment, paused);
        Assert.Equal(LedgerSessionMode.Quarantined, session.Mode);
        return (session, witness);
    }

    // The quarantine as the real trade path publishes it: an unverified buy through ApplyStationTrade.
    private (LedgerSessionState Session, StationOrder Order, StationReceipt Witness) UncertainTrade()
    {
        var session = Session(WorldLedger.Create(1, FrontierState.Fixture(), exchange: Exchange()));
        var port = new FakePort();
        port.Fault = _ => { port.Move(6); return 6; };
        var order = Buy(session);
        var result = session.ApplyStationTrade(Context(session), order, Near, port);
        Assert.Equal(LedgerCommandRefusal.StationUncertain, result.Refusal);
        Assert.Equal(LedgerSessionMode.Quarantined, session.Mode);
        return (session, order, result.Receipt!);
    }

    private static void Unchanged(LedgerSessionState session, LedgerSnapshot before, StationAcknowledgeResult result,
        LedgerCommandRefusal expected)
    {
        Assert.Equal(expected, result.Refusal);
        Assert.False(result.Accepted);
        Assert.False(result.Replayed);
        Assert.False(result.Resumed);
        Assert.Null(result.Receipt);
        Assert.Same(before, session.Capture());
        Assert.Same(before, result.Snapshot);
    }

    // ---- Acknowledge and resume ---------------------------------------------------------------------------

    [Fact]
    public void AcknowledgeRecordsAResolutionResumesAndRefundsNothing()
    {
        var (session, order, witness) = UncertainTrade();
        var quarantined = session.Capture();
        var result = session.AcknowledgeUncertain(Context(session), "quarry", order.OrderId);
        Assert.True(result.Accepted, result.Error);
        Assert.False(result.Replayed);
        Assert.True(result.Resumed);
        Assert.False(result.CanCommitPayment);
        var published = session.Capture();
        Assert.Same(published, result.Snapshot);
        Assert.Equal(LedgerSessionMode.Active, published.Mode);
        Assert.Equal(WorldLedgerMode.Active, published.Ledger!.Mode);
        Assert.Equal(quarantined.Revision + 1, published.Revision);
        // No refund or compensation: the account, the stations, the clock and the bindings are exactly as quarantined.
        Assert.Equal(quarantined.Ledger!.State, published.Ledger.State);
        Assert.Equal(quarantined.Ledger.Exchange! with { Receipts = null }, published.Ledger.Exchange! with { Receipts = null });
        // The witness keeps its order, outcome, quantities and total, and gains only the resolution.
        var acknowledged = Assert.Single(published.Ledger.Exchange.Receipts!);
        Assert.Equal(witness with { Resolution = new(published.Revision, published.Ledger.State.Tick, "host") }, acknowledged);
        Assert.Equal(acknowledged, result.Receipt);
        Assert.Equal((FixtureOutcome.Uncertain, (long?)null), (acknowledged.Outcome, acknowledged.AfterUnits));
        // The published bytes decode and re-encode exactly.
        var bytes = published.Payload!.Value.ToArray();
        var decoded = WorldLedgerCodec.Decode(bytes);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, decoded.Status);
        Assert.Equal(bytes, WorldLedgerCodec.Encode(decoded.Ledger!));
    }

    [Fact]
    public void ReplayingTheOriginalOrderAfterAcknowledgeStillReturnsUncertainAndNeverReRuns()
    {
        var (session, order, _) = UncertainTrade();
        Assert.True(session.AcknowledgeUncertain(Context(session), "quarry", order.OrderId).Accepted);
        var resumed = session.Capture();
        var probe = new FakePort();
        var replay = session.ApplyStationTrade(Context(session), order, Near, probe);
        Assert.Equal(LedgerCommandRefusal.StationUncertain, replay.Refusal);
        Assert.True(replay.Replayed);
        Assert.False(replay.NativeInvoked);
        Assert.Equal(FixtureOutcome.Uncertain, replay.Receipt!.Outcome);
        Assert.NotNull(replay.Receipt.Resolution);
        Assert.Equal(0, probe.Observes + probe.Applies);
        Assert.Same(resumed, session.Capture());
        // After a save and reload too.
        var reloaded = new LedgerSessionState(true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        reloaded.Init(resumed.Text);
        reloaded.MarkReady();
        Assert.Equal(LedgerSessionMode.Active, reloaded.Mode);
        Assert.Equal(LedgerCommandRefusal.StationUncertain, reloaded.ApplyStationTrade(Context(reloaded), order, Near, probe).Refusal);
        Assert.Equal(0, probe.Observes + probe.Applies);
    }

    [Fact]
    public void AfterResumingANewOrderTradesNormally()
    {
        var (session, order, _) = UncertainTrade();
        Assert.Equal(LedgerCommandRefusal.Quarantined, session.ApplyStationTrade(Context(session), Buy(session), Near, new FakePort()).Refusal);
        Assert.True(session.AcknowledgeUncertain(Context(session), "quarry", order.OrderId).Accepted);
        var port = new FakePort().With((Item, 6));
        var next = Buy(session) with { ExpectedBeforeUnits = 6 };
        var result = session.ApplyStationTrade(Context(session), next, Near, port);
        Assert.True(result.Accepted, result.Error);
        Assert.Equal(11, port.Units);
    }

    [Fact]
    public void AcknowledgeIsIdempotentAndARetryAtAnOldRevisionGetsTheSameResolution()
    {
        var (session, order, _) = UncertainTrade();
        var oldRevision = session.Capture().Revision;
        var first = session.AcknowledgeUncertain(Context(session), "quarry", order.OrderId);
        Assert.True(first.Accepted, first.Error);
        var published = session.Capture();
        // The same acknowledgement again, at the current revision and (a lost response) at the old one.
        foreach (var revision in new[] { published.Revision, oldRevision })
        {
            var again = session.AcknowledgeUncertain(Context(session, revision), "quarry", order.OrderId);
            Assert.True(again.Accepted, again.Error);
            Assert.True(again.Replayed);
            Assert.True(again.Resumed);
            Assert.Equal(first.Receipt, again.Receipt);
            Assert.Same(published, again.Snapshot);
            Assert.Same(published, session.Capture());
        }
    }

    // ---- Not quarantined: a distinct refusal ------------------------------------------------------------

    [Fact]
    public void AcknowledgingAStationThatIsNotQuarantinedIsRefusedWithoutChange()
    {
        // An Active ledger with no Uncertain receipt at all.
        var active = Session(WorldLedger.Create(1, FrontierState.Fixture(), exchange: Exchange()));
        var before = active.Capture();
        Unchanged(active, before, active.AcknowledgeUncertain(Context(active), "quarry", StationExchange.NewOrderId(0, 1)),
            LedgerCommandRefusal.StationNotQuarantined);

        // An Active ledger holding an unacknowledged Uncertain receipt (no quarantine to leave).
        var state = FrontierState.Fixture();
        var witness = Witness(state, "quarry", FakePort.QuarryPort, 1, 0x52);
        var legacy = Session(WorldLedger.Create(2, state, exchange: Exchange([witness])));
        Assert.Equal(LedgerSessionMode.Active, legacy.Mode);
        before = legacy.Capture();
        Unchanged(legacy, before, legacy.AcknowledgeUncertain(Context(legacy), "quarry", witness.Order.OrderId),
            LedgerCommandRefusal.StationNotQuarantined);

        // A quarantined ledger, but the foundry has no witness, whichever order is named.
        var (session, quarry) = Quarantined();
        before = session.Capture();
        foreach (var id in new[] { quarry.Order.OrderId, Guid.NewGuid() })
            Unchanged(session, before, session.AcknowledgeUncertain(Context(session), "foundry", id),
                LedgerCommandRefusal.StationNotQuarantined);
    }

    // ---- The usual gates, every refusal unchanged ---------------------------------------------------------

    public static TheoryData<string> AuthorityCases => new() { "notServer", "notReady", "ended", "generation", "remote",
        "unknownCaller", "unauthenticated", "multiplayer", "listen", "dedicated", "unknownEnvironment", "uninitialized", "untested", "untestedAllowed" };

    [Theory]
    [MemberData(nameof(AuthorityCases))]
    public void AuthorityLifecycleAndUntestedBuildRefuseWithoutChange(string name)
    {
        var state = FrontierState.Fixture();
        var witness = Witness(state, "quarry", FakePort.QuarryPort, 1, 0x53);
        var text = Encoding.UTF8.GetString(WorldLedgerCodec.Encode(WorldLedger.Create(2, state, mode: WorldLedgerMode.Quarantined,
            exchange: Exchange([witness]))));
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
        var session = new LedgerSessionState(name != "notServer", WorldLedgerCodec.MaxPayloadBytes, () => environment)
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
        var before = session.Capture();
        var result = session.AcknowledgeUncertain(new(caller, generation ?? session.SessionGeneration, 2), "quarry", witness.Order.OrderId);
        Unchanged(session, before, result, expected);
    }

    [Fact]
    public void AnUntestedBuildRefusesEvenAnAcknowledgementThatWasAlreadyRecorded()
    {
        var paused = false;
        var (session, witness) = Quarantined(() => paused);
        Assert.True(session.AcknowledgeUncertain(Context(session), "quarry", witness.Order.OrderId).Accepted);
        paused = true;
        var before = session.Capture();
        Unchanged(session, before, session.AcknowledgeUncertain(Context(session), "quarry", witness.Order.OrderId),
            LedgerCommandRefusal.UntestedGameBuild);
        paused = false;
        Assert.True(session.AcknowledgeUncertain(Context(session), "quarry", witness.Order.OrderId).Replayed);
    }

    [Fact]
    public void ANewAcknowledgementAtAStaleRevisionIsRefusedWithoutChange()
    {
        var (session, witness) = Quarantined();
        var before = session.Capture();
        foreach (var revision in new[] { 1L, 3L })
            Unchanged(session, before, session.AcknowledgeUncertain(Context(session, revision), "quarry", witness.Order.OrderId),
                LedgerCommandRefusal.StaleRevision);
        Assert.True(session.AcknowledgeUncertain(Context(session), "quarry", witness.Order.OrderId).Accepted);
    }

    [Fact]
    public void BadArgumentsAndAMissingExchangeAreRefusedWithoutChange()
    {
        var (session, witness) = Quarantined();
        var before = session.Capture();
        Unchanged(session, before, session.AcknowledgeUncertain(Context(session), "nowhere", witness.Order.OrderId),
            LedgerCommandRefusal.DomainRejected);
        Unchanged(session, before, session.AcknowledgeUncertain(Context(session), null!, witness.Order.OrderId),
            LedgerCommandRefusal.DomainRejected);
        // The quarry is quarantined, but these do not name its witness.
        foreach (var id in new[] { Guid.Empty, Guid.NewGuid(), StationExchange.NewOrderId(1, 0x52) })
            Unchanged(session, before, session.AcknowledgeUncertain(Context(session), "quarry", id), LedgerCommandRefusal.DomainRejected);

        // A quarantined world without an Exchange.
        var bare = Session(WorldLedger.Create(2, FrontierState.Fixture(), mode: WorldLedgerMode.Quarantined));
        before = bare.Capture();
        Unchanged(bare, before, bare.AcknowledgeUncertain(Context(bare), "quarry", witness.Order.OrderId),
            LedgerCommandRefusal.ExchangeNotSetUp);

        // An Oversize payload is quarantined without a decoded ledger: nothing to acknowledge, held read-only.
        var oversize = new LedgerSessionState(true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        oversize.Init(new byte[WorldLedgerCodec.MaxPayloadBytes + 1]);
        oversize.MarkReady();
        before = oversize.Capture();
        Unchanged(oversize, before, oversize.AcknowledgeUncertain(new(LedgerCaller.AuthenticatedServer, oversize.SessionGeneration, -1),
            "quarry", witness.Order.OrderId), LedgerCommandRefusal.Quarantined);
    }

    [Fact]
    public void ACommandDuringATradesNativeEffectIsRefusedWithoutChange()
    {
        var (session, _, _) = UncertainTrade();
        Assert.True(session.AcknowledgeUncertain(Context(session), "quarry", session.Capture().Ledger!.Exchange!.Receipts![0].Order.OrderId).Accepted);
        StationAcknowledgeResult? reentrant = null;
        LedgerSnapshot? during = null;
        var port = new FakePort();
        port.OnObserve = _ =>
        {
            during ??= session.Capture();
            reentrant ??= session.AcknowledgeUncertain(Context(session), "quarry", Guid.NewGuid());
        };
        Assert.True(session.ApplyStationTrade(Context(session), Buy(session), Near, port).Accepted);
        Assert.Equal(LedgerCommandRefusal.NativeEffectInProgress, reentrant!.Refusal);
        Assert.Same(during, reentrant.Snapshot);
    }

    [Fact]
    public void ARevisionThatCannotRiseAndAnOversizePublishAreRefusedWithoutChange()
    {
        var state = FrontierState.Fixture();
        var witness = Witness(state, "quarry", FakePort.QuarryPort, 1, 0x54);
        var exhausted = Session(WorldLedger.Create(long.MaxValue, state, mode: WorldLedgerMode.Quarantined, exchange: Exchange([witness])));
        var before = exhausted.Capture();
        Unchanged(exhausted, before, exhausted.AcknowledgeUncertain(Context(exhausted), "quarry", witness.Order.OrderId),
            LedgerCommandRefusal.RevisionExhausted);

        // A host publish limit of exactly the quarantined payload: the resolution's bytes do not fit.
        var size = WorldLedgerCodec.Encode(WorldLedger.Create(2, state, mode: WorldLedgerMode.Quarantined, exchange: Exchange([witness]))).Length;
        var (tight, _) = Quarantined(max: size);
        before = tight.Capture();
        var tightWitness = before.Ledger!.Exchange!.Receipts![0];
        Unchanged(tight, before, tight.AcknowledgeUncertain(Context(tight), "quarry", tightWitness.Order.OrderId),
            LedgerCommandRefusal.PayloadTooLarge);
    }

    // ---- When the quarantine has more than one cause ------------------------------------------------------

    [Fact]
    public void TheLedgerResumesOnlyOnceEveryStationWitnessIsAcknowledged()
    {
        var state = FrontierState.Fixture();
        var quarry = Witness(state, "quarry", FakePort.QuarryPort, 1, 0x55);
        var foundry = Witness(state, "foundry", FakePort.FoundryPort, 2, 0x56);
        var session = Session(WorldLedger.Create(3, state, mode: WorldLedgerMode.Quarantined, exchange: Exchange([quarry, foundry])));

        var first = session.AcknowledgeUncertain(Context(session), "quarry", quarry.Order.OrderId);
        Assert.True(first.Accepted, first.Error);
        Assert.False(first.Resumed);
        Assert.Equal(LedgerSessionMode.Quarantined, session.Mode);
        Assert.Equal(4, session.Capture().Revision);
        // Still quarantined: a new order is refused, and the quarry has nothing more to acknowledge.
        Assert.Equal(LedgerCommandRefusal.Quarantined, session.ApplyStationTrade(Context(session), Buy(session), Near, new FakePort()).Refusal);
        var before = session.Capture();
        Unchanged(session, before, session.AcknowledgeUncertain(Context(session), "quarry", foundry.Order.OrderId),
            LedgerCommandRefusal.StationNotQuarantined);

        var second = session.AcknowledgeUncertain(Context(session), "foundry", foundry.Order.OrderId);
        Assert.True(second.Accepted, second.Error);
        Assert.True(second.Resumed);
        Assert.Equal(LedgerSessionMode.Active, session.Mode);
        var receipts = session.Capture().Ledger!.Exchange!.Receipts!;
        Assert.Equal([4L, 5L], receipts.Select(r => r.Resolution!.Revision));
    }

    [Fact]
    public void AnUncertainFixtureReceiptKeepsTheQuarantineAfterTheStationIsAcknowledged()
    {
        var state = FrontierState.Fixture();
        var witness = Witness(state, "quarry", FakePort.QuarryPort, 2, 0x57);
        var fixture = new FixtureReceipt(new(Guid.NewGuid(), "fixture-1", Item, FixtureDirection.Deposit, 1, 1m, 0),
            FixtureOutcome.Uncertain, 0, null, 1m, 1);
        var session = Session(WorldLedger.Create(3, state, mode: WorldLedgerMode.Quarantined, fixtureReceipts: [fixture],
            exchange: Exchange([witness])));
        var result = session.AcknowledgeUncertain(Context(session), "quarry", witness.Order.OrderId);
        Assert.True(result.Accepted, result.Error);
        Assert.False(result.Resumed);
        Assert.Equal(LedgerSessionMode.Quarantined, session.Mode);
        Assert.NotNull(session.Capture().Ledger!.Exchange!.Receipts![0].Resolution);
        // The fixture witness has no acknowledgement here: the ledger stays quarantined, and the retry is idempotent.
        var again = session.AcknowledgeUncertain(Context(session), "quarry", witness.Order.OrderId);
        Assert.True(again.Replayed);
        Assert.False(again.Resumed);
    }

    [Fact]
    public void TwoWitnessesOfOneStationNeedTwoAcknowledgements()
    {
        var state = FrontierState.Fixture();
        var first = Witness(state, "quarry", FakePort.QuarryPort, 1, 0x58);
        var second = Witness(state, "quarry", FakePort.QuarryPort, 2, 0x59);
        var session = Session(WorldLedger.Create(3, state, mode: WorldLedgerMode.Quarantined, exchange: Exchange([first, second])));

        var one = session.AcknowledgeUncertain(Context(session), "quarry", second.Order.OrderId);
        Assert.True(one.Accepted, one.Error);
        Assert.False(one.Resumed);
        Assert.Equal(LedgerSessionMode.Quarantined, session.Mode);
        // The station is still quarantined by its other witness.
        var two = session.AcknowledgeUncertain(Context(session), "quarry", first.Order.OrderId);
        Assert.True(two.Accepted, two.Error);
        Assert.True(two.Resumed);
        Assert.Equal(LedgerSessionMode.Active, session.Mode);
        Assert.Equal([5L, 4L], session.Capture().Ledger!.Exchange!.Receipts!.Select(r => r.Resolution!.Revision));
    }

    [Fact]
    public void ARecoveryJournalKeepsTheQuarantineAfterTheStationIsAcknowledged()
    {
        var state = FrontierState.Fixture();
        state = FrontierMarket.Trade(state, state.WorldId, new(Guid.NewGuid(), "quarry", TradeSide.Buy, 20)).State;
        var journal = FrontierRecovery.BeginNext(FrontierRecovery.Prepare(state, state.WorldId,
            new(Guid.NewGuid(), state.Location, TradeSide.Sell, 5),
            new(new("0b7d3e91-5c2a-4f86-b14e-7a9d2c6e3f58"), "iron-unit", "player-hold", "station-hold", 1, 7)));
        var witness = Witness(state, "quarry", FakePort.QuarryPort, 1, 0x5a);
        var session = Session(WorldLedger.Create(2, state, journal, WorldLedgerMode.Quarantined, exchange: Exchange([witness])));
        Assert.Equal(LedgerSessionMode.Quarantined, session.Mode);
        Assert.NotNull(session.Capture().Ledger!.Pending);

        var result = session.AcknowledgeUncertain(Context(session), "quarry", witness.Order.OrderId);
        Assert.True(result.Accepted, result.Error);
        Assert.False(result.Resumed);
        var published = session.Capture();
        Assert.Equal(LedgerSessionMode.Quarantined, published.Mode);
        Assert.Equal(WorldLedgerMode.Quarantined, published.Ledger!.Mode);
        Assert.NotNull(published.Ledger.Pending);
        Assert.NotNull(published.Ledger.Exchange!.Receipts![0].Resolution);
        Assert.Equal(LedgerCommandRefusal.Quarantined, session.ApplyStationTrade(Context(session), Buy(session), Near, new FakePort()).Refusal);
    }

    [Fact]
    public void AcknowledgeIsAllowedWhileTheExchangeIsPausedAndLeavesItPaused()
    {
        var (session, witness) = Quarantined(exchangePaused: true);
        var result = session.AcknowledgeUncertain(Context(session), "quarry", witness.Order.OrderId);
        Assert.True(result.Accepted, result.Error);
        Assert.True(session.Capture().Ledger!.Exchange!.Paused);
    }
}
