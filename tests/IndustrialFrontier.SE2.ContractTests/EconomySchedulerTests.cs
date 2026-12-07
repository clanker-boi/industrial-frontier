using System.Text;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

// R01 E4. Engine-free: the host clock, server-scene check, dispatcher and periodic callback are fakes. Passing
// these proves nothing about a retail simulation-time source or a periodic server-scene callback (spike S3).
public sealed class EconomySchedulerTests
{
    private const string Item = "248b2687-a9c6-4806-8c55-d0fe4ba65784";
    private const long Period = 60_000;

    private sealed class FakeHost : IEconomyTickHost
    {
        public bool IsServerScene { get; set; } = true;
        public long? Elapsed { get; set; }
        public bool AcceptPosts { get; set; } = true;
        public Action? OnRead { get; set; }
        public Exception? ThrowOnRead { get; set; }
        public int Reads { get; private set; }
        // Wall clock for the plausibility guard: by default it tracks simulation time 1:1 (real-time play).
        public long? WallMilliseconds { get; set; }
        public long Wall() => WallMilliseconds ?? Elapsed ?? 0;
        public List<Action> Posted { get; } = [];

        public bool TryReadElapsedSimulationMilliseconds(out long elapsedMilliseconds)
        {
            Reads++;
            if (ThrowOnRead is not null) throw ThrowOnRead;
            OnRead?.Invoke();
            elapsedMilliseconds = Elapsed ?? 0;
            return Elapsed is not null;
        }

        // Runs once, inside the next TryPostToServerScene, before it decides: lets a test interleave a request.
        public Action? OnPost { get; set; }

        public bool TryPostToServerScene(Action work)
        {
            var hook = OnPost;
            OnPost = null;
            var accept = AcceptPosts;
            hook?.Invoke();
            if (!accept) return false;
            Posted.Add(work);
            return true;
        }

        // Runs posted work as the server scene would.
        public void Drain()
        {
            var previous = IsServerScene;
            IsServerScene = true;
            var work = Posted.ToArray();
            Posted.Clear();
            foreach (var item in work) item();
            IsServerScene = previous;
        }
    }

    private sealed class FakePeriodic : IEconomyPeriodicSource
    {
        public Action? Callback { get; private set; }
        public int Disposed { get; private set; }

        public IDisposable Subscribe(Action callback)
        {
            Callback = callback;
            return new Subscription(this);
        }

        private sealed class Subscription(FakePeriodic owner) : IDisposable
        {
            public void Dispose()
            {
                owner.Disposed++;
                owner.Callback = null;
            }
        }
    }

    private static WorldExchange Exchange(bool paused = false) =>
        WorldExchange.Create(Item) with { Ports = [new("quarry", "quarry-port", 1)], Paused = paused };

    private static string Payload(WorldLedger ledger) => Encoding.UTF8.GetString(WorldLedgerCodec.Encode(ledger));

    private static string V3(long revision = 5, FrontierState? state = null, WorldExchange? exchange = null,
        bool withExchange = true, WorldLedgerMode mode = WorldLedgerMode.Active) =>
        Payload(WorldLedger.Create(revision, state ?? FrontierState.Fixture(), mode: mode,
            exchange: withExchange ? exchange ?? Exchange() : null));

    private static LedgerSessionState Loaded(string? payload, bool server = true,
        LedgerAuthorityEnvironment environment = LedgerAuthorityEnvironment.SinglePlayer, Func<bool>? paused = null,
        int max = WorldLedgerCodec.MaxPayloadBytes, bool ready = true)
    {
        var session = new LedgerSessionState(server, max, environment) { CommandsPaused = paused };
        session.Init(payload);
        if (ready) session.MarkReady();
        return session;
    }

    private static (LedgerSessionState Session, FakeHost Host, EconomyScheduler Scheduler) Setup(
        string? payload = null, long? elapsed = 0)
    {
        var session = Loaded(payload ?? V3());
        var host = new FakeHost { Elapsed = elapsed };
        return (session, host, new EconomyScheduler(session, host, host.Wall));
    }

    private static LedgerCommandContext Context(LedgerSessionState session) =>
        new(LedgerCaller.AuthenticatedServer, session.SessionGeneration, session.Capture().Revision);

    private static void AssertUnchanged(LedgerSnapshot before, LedgerSessionState session)
    {
        Assert.Same(before, session.Capture());
    }

    [Fact]
    public void NothingIsDueBeforeTheFirstPeriodAndNothingPublishes()
    {
        var (session, host, scheduler) = Setup(elapsed: Period - 1);
        var before = session.Capture();
        var result = scheduler.TryTick();
        Assert.Equal(EconomyTickOutcome.NotDue, result.Outcome);
        Assert.Equal(Period, result.NextDueAt);
        Assert.False(result.ClockBehindLedger);
        Assert.Equal(Period, result.PeriodMilliseconds);
        AssertUnchanged(before, session);
    }

    [Fact]
    public void OneTickPerPeriodPublishesOneRevisionThroughTheLedger()
    {
        var (session, host, scheduler) = Setup(elapsed: Period);
        var before = session.Capture();
        var result = scheduler.TryTick();
        Assert.Equal(EconomyTickOutcome.Advanced, result.Outcome);
        Assert.True(result.Published);
        Assert.Equal((1L, 0L, 1L, 0L), (result.TicksApplied, result.TickBefore, result.TickAfter, result.TicksSkipped));
        Assert.Equal(2 * Period, result.NextDueAt);
        var after = session.Capture();
        Assert.Same(after, result.Snapshot);
        Assert.Equal(before.Revision + 1, after.Revision);
        var expected = FrontierMarket.Advance(before.Ledger!.State, 1).State;
        Assert.Equal(expected.Tick, after.Ledger!.State.Tick);
        Assert.Equal(expected.Consumed, after.Ledger.State.Consumed);
        Assert.Equal(expected.Stations.Select(s => s.Stock), after.Ledger.State.Stations.Select(s => s.Stock));
        Assert.Equal(before.Ledger.Exchange, after.Ledger.Exchange);

        // The same instant again: idempotent, nothing due.
        Assert.Equal(EconomyTickOutcome.NotDue, scheduler.TryTick().Outcome);
        Assert.Same(after, session.Capture());
    }

    [Fact]
    public void CatchUpIsCappedAtTenTicksTotalAndTheExcessIsSkippedInOnePublish()
    {
        var (session, host, scheduler) = Setup(elapsed: 25 * Period + 5);
        var before = session.Capture().Ledger!.State;
        var first = scheduler.TryTick();
        Assert.Equal((10L, 25L, 15L), (first.TicksApplied, first.TickAfter, first.TicksSkipped));
        Assert.Equal(6, session.Capture().Revision); // one revision, one encode
        var after = session.Capture().Ledger!.State;
        // Consumption is exactly ten ticks' worth; the skipped fifteen consumed nothing.
        var ten = FrontierMarket.Advance(before, 10).State;
        Assert.Equal(ten.Consumed, after.Consumed);
        Assert.Equal(ten.Stations.Select(s => s.Stock), after.Stations.Select(s => s.Stock));
        // Nothing is drained later.
        Assert.Equal(EconomyTickOutcome.NotDue, scheduler.TryTick().Outcome);
        Assert.Equal(6, session.Capture().Revision);
    }

    [Fact]
    public void AGapOfExactlyTheCapSkipsNothing()
    {
        var (session, host, scheduler) = Setup(elapsed: 10 * Period);
        var result = scheduler.TryTick();
        Assert.Equal((10L, 10L, 0L), (result.TicksApplied, result.TickAfter, result.TicksSkipped));
    }

    [Fact]
    public void TheExchangeClockSettingsAreHonoured()
    {
        var exchange = WorldExchange.Create(Item, new EconomyClock(1_000, 3));
        var (session, host, scheduler) = Setup(V3(exchange: exchange), elapsed: 7_500);
        var result = scheduler.TryTick();
        Assert.Equal((3L, 4L, 7L), (result.TicksApplied, result.TicksSkipped, result.TickAfter));
        Assert.Equal(1_000, result.PeriodMilliseconds);
    }

    // ---- ADR-010 amendment 7: set-up anchors the economy clock ---------------------------------------------------

    // An SE2 world's FrameTime starts far from zero (S3 sampled about 688.8M ms, 11 480 periods in).
    private const long SetUpAt = 688_814_122;

    private static long Stock(LedgerSessionState session, string station) =>
        session.Capture().Ledger!.State.Stations.Single(s => s.Id == station).Stock;

    private static LedgerSessionState SetUpAtClock(long elapsed)
    {
        var session = Loaded(V3(withExchange: false));
        var result = session.SetUpExchange(Context(session), Item, elapsed);
        Assert.True(result.Accepted, result.Error);
        return session;
    }

    [Fact]
    public void SetUpAnchorsTheClockSoNothingIsCaughtUpAndTheStationsKeepTheirStock()
    {
        // v0.2.0 hands-on check: set-up caught up 10 ticks from the world clock's epoch and emptied the Foundry.
        var fixture = FrontierState.Fixture();
        var session = SetUpAtClock(SetUpAt);
        Assert.Equal(SetUpAt / Period, session.Capture().Ledger!.State.Tick);
        Assert.Equal(fixture.Stations.Single(s => s.Id == "foundry").Stock, Stock(session, "foundry"));
        Assert.Equal(40, Stock(session, "foundry"));
        Assert.Equal(300, Stock(session, "quarry"));

        // The tick right after set-up (the host wakes it): nothing is due until the next period boundary.
        var host = new FakeHost { Elapsed = SetUpAt };
        var scheduler = new EconomyScheduler(session, host, host.Wall);
        var before = session.Capture();
        var first = scheduler.TryTick();
        Assert.Equal(EconomyTickOutcome.NotDue, first.Outcome);
        Assert.Equal((SetUpAt / Period + 1) * Period, first.NextDueAt);
        Assert.False(first.ClockBehindLedger);
        AssertUnchanged(before, session);

        // One period after set-up: exactly one tick.
        host.Elapsed = SetUpAt + Period;
        var one = scheduler.TryTick();
        Assert.Equal(EconomyTickOutcome.Advanced, one.Outcome);
        Assert.Equal(1, one.TicksApplied);
        Assert.Equal(0, one.TicksSkipped);
        Assert.Equal(35, Stock(session, "foundry"));
        Assert.Equal(299, Stock(session, "quarry"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(10)]
    [InlineData(25)]
    public void AReloadAfterNPeriodsCatchesUpAtMostTheCapAfterAnAnchoredSetUp(long periods)
    {
        var session = SetUpAtClock(SetUpAt);
        var anchor = session.Capture().Ledger!.State.Tick;
        var saved = session.Capture();
        session.EndSession();

        // Game time passed while saved (or the world was played without the mod): the E4 total cap still applies.
        var reloaded = Loaded(saved.Text);
        var host = new FakeHost { Elapsed = SetUpAt + periods * Period };
        var result = new EconomyScheduler(reloaded, host, host.Wall).TryTick();
        var applied = Math.Min(periods, EconomyClock.Default.MaxCatchUpTicks);
        Assert.Equal(EconomyTickOutcome.Advanced, result.Outcome);
        Assert.Equal(applied, result.TicksApplied);
        Assert.Equal(periods - applied, result.TicksSkipped);
        Assert.Equal(anchor + periods, reloaded.Capture().Ledger!.State.Tick);
        Assert.Equal(Math.Max(0, 40 - 5 * applied), Stock(reloaded, "foundry"));
    }

    [Fact]
    public void SetUpNeverMovesTheTickBackAndRefusesAnImplausibleClock()
    {
        // A Tick already past the clock (simulated Travel, a restored older clock) is left alone.
        var ahead = Loaded(V3(withExchange: false, state: FrontierState.Fixture() with { Tick = 50_000 }));
        Assert.True(ahead.SetUpExchange(Context(ahead), Item, SetUpAt).Accepted);
        Assert.Equal(50_000, ahead.Capture().Ledger!.State.Tick);
        Assert.Equal(40, Stock(ahead, "foundry"));

        // Zero: the anchor is tick 0, as before.
        var zero = SetUpAtClock(0);
        Assert.Equal(0, zero.Capture().Ledger!.State.Tick);

        foreach (var bad in new[] { -1, EconomyScheduler.MaxPlausibleElapsedMilliseconds + 1 })
        {
            var session = Loaded(V3(withExchange: false));
            var before = session.Capture();
            var refused = session.SetUpExchange(Context(session), Item, bad);
            Assert.Equal(LedgerCommandRefusal.DomainRejected, refused.Refusal);
            AssertUnchanged(before, session);
        }
    }

    [Fact]
    public void AReloadAtTheSavedTimeAppliesNothingTwice()
    {
        var (session, host, scheduler) = Setup(elapsed: 3 * Period + 10);
        Assert.Equal(3, scheduler.TryTick().TicksApplied);
        var saved = session.Capture();
        session.EndSession();

        // The save carries the ledger Tick and the elapsed simulation time together (S3 pass condition).
        var reloaded = Loaded(saved.Text);
        var reloadedHost = new FakeHost { Elapsed = 3 * Period + 10 };
        var again = new EconomyScheduler(reloaded, reloadedHost, reloadedHost.Wall).TryTick();
        Assert.Equal(EconomyTickOutcome.NotDue, again.Outcome);
        Assert.Equal(saved.Text, reloaded.Capture().Text);
        Assert.Equal(saved.Revision, reloaded.Capture().Revision);
    }

    [Fact]
    public void ACrashRollsBackTickAndTimeTogetherAndCatchUpStaysBounded()
    {
        var (session, host, scheduler) = Setup(elapsed: 2 * Period + 1);
        Assert.Equal(2, scheduler.TryTick().TicksApplied);
        var saved = session.Capture().Text; // the last save
        host.Elapsed = 6 * Period;
        Assert.Equal(4, scheduler.TryTick().TicksApplied); // lost in the crash

        var restarted = Loaded(saved);
        var restartedHost = new FakeHost { Elapsed = 2 * Period + 1 }; // the saved time, not the lost one
        var restartedScheduler = new EconomyScheduler(restarted, restartedHost, restartedHost.Wall);
        Assert.Equal(EconomyTickOutcome.NotDue, restartedScheduler.TryTick().Outcome);
        Assert.Equal(2, restarted.Capture().Ledger!.State.Tick);

        restartedHost.Elapsed = 100 * Period; // a long jump consumes at most ten ticks; the rest is skipped
        var catchUp = restartedScheduler.TryTick();
        Assert.Equal((10L, 100L, 88L), (catchUp.TicksApplied, catchUp.TickAfter, catchUp.TicksSkipped));
    }

    [Fact]
    public void AClockBehindTheLedgerAppliesNothingUntilItCatchesUp()
    {
        // A host time that restarts at zero on load (an S3 failure) or simulated Travel ahead of the clock.
        var state = FrontierState.Fixture() with { Tick = 5 };
        var (session, host, scheduler) = Setup(V3(state: state), elapsed: 2 * Period);
        var before = session.Capture();
        var result = scheduler.TryTick();
        Assert.Equal(EconomyTickOutcome.NotDue, result.Outcome);
        Assert.True(result.ClockBehindLedger);
        Assert.Equal(6 * Period, result.NextDueAt);
        AssertUnchanged(before, session);
        host.Elapsed = 6 * Period;
        Assert.Equal(1, scheduler.TryTick().TicksApplied);
    }

    public static TheoryData<string, EconomyTickRefusal, LedgerCommandRefusal> RefusalCases() => new()
    {
        { "quarantined", EconomyTickRefusal.Ledger, LedgerCommandRefusal.Quarantined },
        { "paused-exchange", EconomyTickRefusal.ExchangePaused, LedgerCommandRefusal.None },
        { "no-exchange", EconomyTickRefusal.NoExchange, LedgerCommandRefusal.None },
        { "untested-build", EconomyTickRefusal.Ledger, LedgerCommandRefusal.UntestedGameBuild },
        { "not-ready", EconomyTickRefusal.Ledger, LedgerCommandRefusal.NotReady },
        { "ended", EconomyTickRefusal.Ledger, LedgerCommandRefusal.NotReady },
        { "client", EconomyTickRefusal.Ledger, LedgerCommandRefusal.NotServer },
        { "uninitialized", EconomyTickRefusal.Ledger, LedgerCommandRefusal.Uninitialized },
        { "corrupt", EconomyTickRefusal.Ledger, LedgerCommandRefusal.Rejected },
        { "future", EconomyTickRefusal.Ledger, LedgerCommandRefusal.UpdateRequired },
        { "listen-server", EconomyTickRefusal.Ledger, LedgerCommandRefusal.MultiplayerUnsupported },
        { "dedicated", EconomyTickRefusal.Ledger, LedgerCommandRefusal.DedicatedServerUnsupported },
        { "unknown-environment", EconomyTickRefusal.Ledger, LedgerCommandRefusal.UnknownAuthorityEnvironment },
        { "not-server-scene", EconomyTickRefusal.NotServerScene, LedgerCommandRefusal.None },
        { "no-clock", EconomyTickRefusal.ClockUnavailable, LedgerCommandRefusal.None },
        { "negative-clock", EconomyTickRefusal.ClockUnavailable, LedgerCommandRefusal.None }
    };

    [Theory]
    [MemberData(nameof(RefusalCases))]
    public void EveryRefusalLeavesTheSnapshotUnchanged(string scenario, EconomyTickRefusal refusal, LedgerCommandRefusal ledger)
    {
        var host = new FakeHost { Elapsed = 30 * Period }; // plenty due
        LedgerSessionState session = scenario switch
        {
            "quarantined" => Loaded(V3(mode: WorldLedgerMode.Quarantined)),
            "paused-exchange" => Loaded(V3(exchange: Exchange(paused: true))),
            "no-exchange" => Loaded(V3(withExchange: false)),
            "untested-build" => Loaded(V3(), paused: () => true),
            "not-ready" => Loaded(V3(), ready: false),
            "client" => Loaded(V3(), server: false),
            "uninitialized" => Loaded(null),
            "corrupt" => Loaded("{not json"),
            "future" => Loaded(V3().Replace("\"Version\":3,", "\"Version\":4,")),
            "listen-server" => Loaded(V3(), environment: LedgerAuthorityEnvironment.ListenServer),
            "dedicated" => Loaded(V3(), environment: LedgerAuthorityEnvironment.DedicatedServer),
            "unknown-environment" => Loaded(V3(), environment: LedgerAuthorityEnvironment.Unknown),
            _ => Loaded(V3())
        };
        if (scenario == "ended") session.EndSession();
        if (scenario == "not-server-scene") host.IsServerScene = false;
        if (scenario == "no-clock") host.Elapsed = null;
        if (scenario == "negative-clock") host.Elapsed = -1;
        var before = session.Capture();

        var result = new EconomyScheduler(session, host, host.Wall).TryTick();

        Assert.Equal(EconomyTickOutcome.Refused, result.Outcome);
        Assert.Equal(refusal, result.Refusal);
        Assert.Equal(ledger, result.LedgerRefusal);
        Assert.False(result.Published);
        Assert.Equal(0, result.TicksApplied);
        AssertUnchanged(before, session);
    }

    [Fact]
    public void AnUnloadedSessionRefusesWithoutThrowing()
    {
        var session = new LedgerSessionState(true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        var result = new EconomyScheduler(session, new FakeHost { Elapsed = Period }).TryTick();
        Assert.Equal((EconomyTickRefusal.Ledger, LedgerCommandRefusal.NotLoaded), (result.Refusal, result.LedgerRefusal));
    }

    [Fact]
    public void QuarantineAndPausesDoNotEvenReadTheClock()
    {
        foreach (var session in new[]
                 {
                     Loaded(V3(mode: WorldLedgerMode.Quarantined)), Loaded(V3(exchange: Exchange(paused: true))),
                     Loaded(V3(), paused: () => true), Loaded(V3(withExchange: false))
                 })
        {
            var host = new FakeHost { Elapsed = 30 * Period };
            new EconomyScheduler(session, host, host.Wall).TryTick();
            Assert.Equal(0, host.Reads);
        }
    }

    [Fact]
    public void AnOversizePublishIsRefusedAndKeepsTheRevision()
    {
        var state = FrontierState.Fixture() with { Tick = 9 };
        var payload = V3(state: state);
        var session = Loaded(payload, max: Encoding.UTF8.GetByteCount(payload)); // Tick 10 needs one more byte
        var before = session.Capture();
        var result = new EconomyScheduler(session, new FakeHost { Elapsed = 10 * Period }).TryTick();
        Assert.Equal((EconomyTickRefusal.Ledger, LedgerCommandRefusal.PayloadTooLarge), (result.Refusal, result.LedgerRefusal));
        Assert.Equal(0, result.TicksSkipped);
        AssertUnchanged(before, session);
    }

    [Fact]
    public void AWriteBetweenTheSnapshotAndTheLockIsRecomputedNeverStacked()
    {
        var (session, host, scheduler) = Setup(elapsed: 3 * Period);
        var raced = false;
        host.OnRead = () =>
        {
            if (raced) return;
            raced = true;
            // Simulated travel moves the ledger Tick to 4 and publishes a new revision before our Advance runs.
            Assert.True(session.Travel(Context(session), "foundry").Accepted);
        };
        var result = scheduler.TryTick();
        // The first attempt computed 3 ticks from Tick 0 and was refused StaleRevision under the lock. The retry
        // re-derived from Tick 4: nothing is due, so no consumption was stacked on top of the travel.
        Assert.Equal(EconomyTickOutcome.NotDue, result.Outcome);
        Assert.True(result.ClockBehindLedger);
        Assert.Equal(4, session.Capture().Ledger!.State.Tick);
        Assert.Equal(6, session.Capture().Revision);
    }

    [Fact]
    public void ARepeatedRaceReturnsTheStaleRevisionRefusal()
    {
        var (session, host, scheduler) = Setup(elapsed: 3 * Period);
        var trade = 0;
        host.OnRead = () =>
            Assert.True(session.Trade(Context(session), new(Guid.NewGuid(), "quarry", TradeSide.Buy, 1 + trade++)).Accepted);
        var result = scheduler.TryTick();
        Assert.Equal((EconomyTickRefusal.Ledger, LedgerCommandRefusal.StaleRevision), (result.Refusal, result.LedgerRefusal));
        Assert.Equal(0, session.Capture().Ledger!.State.Tick);
        Assert.Equal(2, host.Reads);
    }

    [Fact]
    public void HostFaultsAreContainedAsFailed()
    {
        var (session, host, scheduler) = Setup(elapsed: Period);
        host.ThrowOnRead = new InvalidOperationException("boom");
        var before = session.Capture();
        var result = scheduler.TryTick();
        Assert.Equal(EconomyTickOutcome.Failed, result.Outcome);
        Assert.Equal(nameof(InvalidOperationException), result.Error);
        AssertUnchanged(before, session);
    }

    [Fact]
    public void TheTickIsServerOwnedAndTakesNoCallerOrContext()
    {
        // Surface check only: no public entry point accepts a caller, command context or tick count. What actually
        // makes the tick server-owned is that LedgerCaller.AuthenticatedServer is internal, the scheduler checks
        // IsServerScene, and the ledger gate checks caller, environment and revision.
        var forbidden = new[] { typeof(LedgerCaller), typeof(LedgerCommandContext), typeof(long) };
        foreach (var type in new[] { typeof(EconomyScheduler), typeof(PeriodicEconomyTickDriver), typeof(LazyEconomyTickDriver) })
        foreach (var method in type.GetMethods().Where(m => m.DeclaringType == type))
            Assert.DoesNotContain(method.GetParameters(), p => forbidden.Contains(p.ParameterType));
    }

    // ----- Periodic driver (S3 pass case) -----

    [Fact]
    public void ThePeriodicDriverPublishesOncePerPeriodAndGatesCallbacksInBetween()
    {
        var (session, host, scheduler) = Setup(elapsed: 0);
        var source = new FakePeriodic();
        var driver = new PeriodicEconomyTickDriver(scheduler, host);
        driver.Start(source);
        Assert.NotNull(source.Callback);

        Assert.Equal(EconomyTickOutcome.NotDue, driver.OnCallback()!.Outcome); // first call learns NextDueAt
        var reads = host.Reads;
        for (var t = 1_000L; t < Period; t += 1_000)
        {
            host.Elapsed = t;
            source.Callback!();
            Assert.Null(driver.OnCallback()); // gated: no scheduler call
        }
        Assert.Equal(5, session.Capture().Revision);
        Assert.Equal(reads + 2 * 59, host.Reads); // only the driver's own clock reads

        for (var minute = 1; minute <= 3; minute++)
        {
            host.Elapsed = minute * Period;
            Assert.Equal(EconomyTickOutcome.Advanced, driver.OnCallback()!.Outcome);
            host.Elapsed = minute * Period + 500;
            Assert.Null(driver.OnCallback());
        }
        Assert.Equal(8, session.Capture().Revision);
        Assert.Equal(3, session.Capture().Ledger!.State.Tick);
    }

    [Fact]
    public void ThePeriodicDriverCatchesUpAGapInOnePublishThenTicksNormally()
    {
        var (session, host, scheduler) = Setup(elapsed: 35 * Period);
        var driver = new PeriodicEconomyTickDriver(scheduler, host);
        var first = driver.OnCallback()!;
        Assert.Equal((10L, 25L, 35L), (first.TicksApplied, first.TicksSkipped, first.TickAfter));
        for (var i = 0; i < 100; i++) Assert.Null(driver.OnCallback()); // same instant, many frames: one encode
        Assert.Equal(6, session.Capture().Revision);

        host.Elapsed = 36 * Period;
        var second = driver.OnCallback()!;
        Assert.Equal((1L, 0L, 36L), (second.TicksApplied, second.TicksSkipped, second.TickAfter));
        host.Elapsed = 36 * Period + Period / 2;
        Assert.Null(driver.OnCallback());
        Assert.Equal(7, session.Capture().Revision);
    }

    [Fact]
    public void ThePeriodicDriverRechecksARefusalOncePerPeriod()
    {
        var session = Loaded(V3(exchange: Exchange(paused: true)));
        var host = new FakeHost { Elapsed = 10 * Period };
        var driver = new PeriodicEconomyTickDriver(new EconomyScheduler(session, host, host.Wall), host);
        Assert.Equal(EconomyTickRefusal.ExchangePaused, driver.OnCallback()!.Refusal);
        host.Elapsed = 11 * Period - 1;
        Assert.Null(driver.OnCallback());
        host.Elapsed = 11 * Period;
        Assert.Equal(EconomyTickRefusal.ExchangePaused, driver.OnCallback()!.Refusal);
        Assert.Equal(EconomyTickRefusal.ExchangePaused, driver.Last!.Refusal);
    }

    [Fact]
    public void ThePeriodicDriverUsesItsRetryIntervalWhenTheLedgerHasNoClock()
    {
        var session = Loaded(V3(mode: WorldLedgerMode.Quarantined));
        var host = new FakeHost { Elapsed = 0 };
        var driver = new PeriodicEconomyTickDriver(new EconomyScheduler(session, host, host.Wall), host, retryMilliseconds: 5_000);
        Assert.Equal(LedgerCommandRefusal.Quarantined, driver.OnCallback()!.LedgerRefusal);
        host.Elapsed = 4_999;
        Assert.Null(driver.OnCallback());
        host.Elapsed = 5_000;
        Assert.NotNull(driver.OnCallback());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PeriodicEconomyTickDriver(new EconomyScheduler(session, host, host.Wall), host, retryMilliseconds: 10));
    }

    [Fact]
    public void ThePeriodicDriverRefusesOffTheServerSceneAndReopensOnAClockReset()
    {
        var (session, host, scheduler) = Setup(elapsed: 2 * Period);
        var driver = new PeriodicEconomyTickDriver(scheduler, host);
        host.IsServerScene = false;
        Assert.Equal(EconomyTickRefusal.NotServerScene, driver.OnCallback()!.Refusal);
        Assert.Equal(5, session.Capture().Revision);
        host.IsServerScene = true;
        Assert.Equal(2, driver.OnCallback()!.TicksApplied);
        host.Elapsed = Period; // backwards: the gate reopens, the ledger still decides (nothing due)
        var reopened = driver.OnCallback()!;
        Assert.Equal(EconomyTickOutcome.NotDue, reopened.Outcome);
        Assert.True(reopened.ClockBehindLedger);
    }

    [Fact]
    public void StoppingThePeriodicDriverUnsubscribesAndSilencesLateCallbacks()
    {
        var (session, host, scheduler) = Setup(elapsed: Period);
        var source = new FakePeriodic();
        var driver = new PeriodicEconomyTickDriver(scheduler, host);
        driver.Start(source);
        Assert.Throws<InvalidOperationException>(() => driver.Start(source));
        driver.Stop();
        driver.Stop();
        Assert.Equal(1, source.Disposed);
        Assert.Null(source.Callback);
        Assert.Null(driver.OnCallback());
        Assert.Equal(5, session.Capture().Revision);
        Assert.Throws<InvalidOperationException>(() => driver.Start(source));
    }

    // ----- Lazy driver (S3 fallback) -----

    [Fact]
    public void ThePanelRequestIsPostedToTheServerSceneAndCoalesced()
    {
        var (session, host, scheduler) = Setup(elapsed: 60 * Period); // an hour away
        host.IsServerScene = false; // the panel runs on the UI thread
        var driver = new LazyEconomyTickDriver(scheduler, host);
        var results = new List<EconomyTickResult>();
        Assert.True(driver.Request(EconomyTickTrigger.PanelOpened, results.Add));
        Assert.True(driver.Request(EconomyTickTrigger.PanelOpened, results.Add));
        Assert.True(driver.Request(EconomyTickTrigger.PanelOpened));
        Assert.True(driver.IsPending);
        Assert.Equal(3, host.Posted.Count); // every request posts; waiters share the first attempt
        Assert.Empty(results);
        Assert.Equal(5, session.Capture().Revision); // nothing ran off the server scene

        host.Drain();
        Assert.False(driver.IsPending);
        Assert.Equal(2, results.Count);
        Assert.Same(results[0], results[1]);
        Assert.Equal((10L, 50L), (results[0].TicksApplied, results[0].TicksSkipped)); // capped, excess skipped
        Assert.Equal(6, session.Capture().Revision); // the duplicate posted attempts published nothing

        // The next open after another minute is a new request.
        host.Elapsed = 61 * Period;
        Assert.True(driver.Request(EconomyTickTrigger.PanelOpened, results.Add));
        host.Drain();
        Assert.Equal(61, session.Capture().Ledger!.State.Tick);
    }

    [Fact]
    public void ATradeTriggerOnTheServerSceneRunsInline()
    {
        var (session, host, scheduler) = Setup(elapsed: 2 * Period);
        var driver = new LazyEconomyTickDriver(scheduler, host);
        EconomyTickResult? seen = null;
        Assert.True(driver.Request(EconomyTickTrigger.StationTrade, r => seen = r));
        Assert.Empty(host.Posted);
        Assert.Equal(2, seen!.TicksApplied);
        Assert.True(driver.Request(EconomyTickTrigger.StationTrade, r => seen = r));
        Assert.Equal(EconomyTickOutcome.NotDue, seen.Outcome);
    }

    [Fact]
    public void ARefusedPostCompletesAtOnceAndClearsThePendingRequest()
    {
        var (session, host, scheduler) = Setup(elapsed: 2 * Period);
        host.IsServerScene = false;
        host.AcceptPosts = false;
        var driver = new LazyEconomyTickDriver(scheduler, host);
        EconomyTickResult? seen = null;
        Assert.False(driver.Request(EconomyTickTrigger.PanelOpened, r => seen = r));
        Assert.Equal(EconomyTickRefusal.NotServerScene, seen!.Refusal);
        Assert.False(driver.IsPending);
        host.AcceptPosts = true;
        Assert.True(driver.Request(EconomyTickTrigger.PanelOpened));
        Assert.Single(host.Posted);
    }

    [Fact]
    public void AStoppedLazyDriverRunsNothingEvenFromAnEarlierPost()
    {
        var (session, host, scheduler) = Setup(elapsed: 2 * Period);
        host.IsServerScene = false;
        var driver = new LazyEconomyTickDriver(scheduler, host);
        EconomyTickResult? seen = null;
        driver.Request(EconomyTickTrigger.PanelOpened, r => seen = r);
        driver.Stop();
        host.Drain();
        Assert.Equal(EconomyTickRefusal.Stopped, seen!.Refusal);
        Assert.Equal(5, session.Capture().Revision);
        driver.Request(EconomyTickTrigger.StationTrade, r => seen = r);
        Assert.Equal(EconomyTickRefusal.Stopped, seen.Refusal);
        Assert.Empty(host.Posted);
    }

    [Fact]
    public void BothDriversReachTheSameLedgerForTheSameTimeline()
    {
        string Run(bool periodic)
        {
            var (session, host, scheduler) = Setup(elapsed: 0);
            var p = new PeriodicEconomyTickDriver(scheduler, host);
            var l = new LazyEconomyTickDriver(scheduler, host);
            foreach (var t in new[] { 30_000L, 60_000, 90_000, 180_000, 185_000, 600_000 })
            {
                host.Elapsed = t;
                if (periodic) p.OnCallback(); else l.Request(EconomyTickTrigger.PanelOpened);
            }
            return session.Capture().Ledger!.State.Tick + "/" + session.Capture().Ledger!.State.Consumed;
        }
        Assert.Equal(Run(true), Run(false));
    }

    // ----- Review follow-ups -----

    [Fact]
    public void TimeDuringAPauseIsCappedAtTenTicksAndTheRestSkipped()
    {
        // ADR-010 decision 7 (owner default): at most ten ticks total after any gap; the excess is skipped.
        var paused = true;
        var session = Loaded(V3(), paused: () => paused);
        var host = new FakeHost { Elapsed = 30 * Period };
        var scheduler = new EconomyScheduler(session, host, host.Wall);
        Assert.Equal(LedgerCommandRefusal.UntestedGameBuild, scheduler.TryTick().LedgerRefusal);
        paused = false; // "Allow on untested build"
        var resumed = scheduler.TryTick();
        Assert.Equal((10L, 20L, 30L), (resumed.TicksApplied, resumed.TicksSkipped, resumed.TickAfter));
        Assert.Equal(EconomyTickOutcome.NotDue, scheduler.TryTick().Outcome); // nothing drains afterwards
    }

    [Fact]
    public void SettingUpTheExchangeInAnOldWorldConsumesAtMostTenTicks()
    {
        // Tick 0 but five hours of simulation time: the first tick after setup consumes ten and skips the rest.
        var (session, host, scheduler) = Setup(elapsed: 300 * Period);
        var first = scheduler.TryTick();
        Assert.Equal((10L, 290L, 300L), (first.TicksApplied, first.TicksSkipped, first.TickAfter));
        Assert.Equal(EconomyTickOutcome.NotDue, scheduler.TryTick().Outcome);
    }

    [Fact]
    public void ANonSinglePlayerSessionReportsNotDueWhenNothingIsDueAndRefusesAnyWrite()
    {
        var session = Loaded(V3(), environment: LedgerAuthorityEnvironment.ListenServer);
        var host = new FakeHost { Elapsed = 0 };
        var scheduler = new EconomyScheduler(session, host, host.Wall);
        Assert.Equal(EconomyTickOutcome.NotDue, scheduler.TryTick().Outcome);
        host.Elapsed = Period;
        Assert.Equal(LedgerCommandRefusal.MultiplayerUnsupported, scheduler.TryTick().LedgerRefusal);
        Assert.Equal(5, session.Capture().Revision);
    }

    [Fact]
    public void APeriodicDriverContainsHostFaultsAndBacksOff()
    {
        var (session, host, scheduler) = Setup(elapsed: Period);
        var driver = new PeriodicEconomyTickDriver(scheduler, host);
        host.ThrowOnRead = new InvalidOperationException("scene gone");
        var failed = driver.OnCallback();
        Assert.Equal(EconomyTickOutcome.Failed, failed!.Outcome);
        Assert.Equal(nameof(InvalidOperationException), failed.Error);
        host.ThrowOnRead = null;
        Assert.Equal(1, driver.OnCallback()!.TicksApplied);
    }

    [Fact]
    public void WakeReopensThePeriodicGate()
    {
        var session = Loaded(V3(exchange: Exchange(paused: true)));
        var host = new FakeHost { Elapsed = 5 * Period };
        var driver = new PeriodicEconomyTickDriver(new EconomyScheduler(session, host, host.Wall), host);
        Assert.Equal(EconomyTickRefusal.ExchangePaused, driver.OnCallback()!.Refusal);
        Assert.Null(driver.OnCallback());
        driver.Wake();
        Assert.NotNull(driver.OnCallback());
    }

    [Fact]
    public void AThrowingCompletionIsContainedAndPeersStillComplete()
    {
        var (session, host, scheduler) = Setup(elapsed: Period);
        host.IsServerScene = false;
        var driver = new LazyEconomyTickDriver(scheduler, host);
        EconomyTickResult? seen = null;
        driver.Request(EconomyTickTrigger.PanelOpened, _ => throw new InvalidOperationException("ui"));
        driver.Request(EconomyTickTrigger.PanelOpened, r => seen = r);
        host.Drain(); // must not throw into the server-scene continuation
        Assert.Equal(1, seen!.TicksApplied);
        Assert.Equal(1, driver.CallbackFaults);
        host.IsServerScene = true;
        driver.Request(EconomyTickTrigger.StationTrade, _ => throw new InvalidOperationException("inline"));
        Assert.Equal(2, driver.CallbackFaults);
    }

    [Fact]
    public void ALostPostIsRepostedAndStopCompletesStrandedRequests()
    {
        var (session, host, scheduler) = Setup(elapsed: 2 * Period);
        host.IsServerScene = false;
        var driver = new LazyEconomyTickDriver(scheduler, host);
        var results = new List<EconomyTickResult>();
        driver.Request(EconomyTickTrigger.PanelOpened, results.Add);
        host.Posted.Clear(); // the host dropped the accepted work mid-session
        Assert.True(driver.IsPending);
        driver.Request(EconomyTickTrigger.PanelOpened, results.Add);
        Assert.Single(host.Posted); // the next request posts again
        host.Drain();
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Same(results[0], r));
        Assert.Equal(2, session.Capture().Ledger!.State.Tick);

        // A request stranded at unload completes Stopped on Stop, and a late run does nothing.
        results.Clear();
        driver.Request(EconomyTickTrigger.PanelOpened, results.Add);
        driver.Stop();
        Assert.Equal(EconomyTickRefusal.Stopped, Assert.Single(results).Refusal);
        Assert.False(driver.IsPending);
        host.Drain();
        Assert.Single(results);
        Assert.Equal(2, session.Capture().Ledger!.State.Tick);
    }

    [Fact]
    public void ARequestThatLosesTheRaceWithStopCompletesStopped()
    {
        var (session, host, scheduler) = Setup(elapsed: 2 * Period);
        host.IsServerScene = false;
        host.AcceptPosts = false; // its post would be dropped
        EconomyTickResult? seen = null;
        // Stop lands after Request read the flag but before it parks its waiter (simulated through the host).
        var raced = new FakeRaceHost(host);
        var racing = new LazyEconomyTickDriver(scheduler, raced);
        raced.Target = racing;
        Assert.True(racing.Request(EconomyTickTrigger.PanelOpened, r => seen = r));
        Assert.Equal(EconomyTickRefusal.Stopped, seen!.Refusal);
        Assert.False(racing.IsPending);
        Assert.Equal(5, session.Capture().Revision);
    }

    // Calls Stop on the target from inside IsServerScene, i.e. between Request's stopped check and its lock.
    private sealed class FakeRaceHost(FakeHost inner) : IEconomyTickHost
    {
        public LazyEconomyTickDriver? Target { get; set; }

        public bool IsServerScene
        {
            get
            {
                Target?.Stop();
                return inner.IsServerScene;
            }
        }

        public bool TryReadElapsedSimulationMilliseconds(out long elapsedMilliseconds) =>
            inner.TryReadElapsedSimulationMilliseconds(out elapsedMilliseconds);

        public bool TryPostToServerScene(Action work) => inner.TryPostToServerScene(work);
    }

    [Fact]
    public void WithoutAClockThePeriodicDriverDoesNoSchedulerWorkPerFrame()
    {
        var (session, host, scheduler) = Setup(elapsed: null);
        var driver = new PeriodicEconomyTickDriver(scheduler, host);
        Assert.Equal(EconomyTickRefusal.ClockUnavailable, driver.OnCallback()!.Refusal); // one attempt
        var readsAfterAttempt = host.Reads;
        // Warm the gated path, then measure: the callbacks in between are O(1) and allocate nothing.
        for (var i = 0; i < 10; i++) Assert.Null(driver.OnCallback());
        var frames = PeriodicEconomyTickDriver.NoClockRetryCallbacks - 10;
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < frames; i++)
        {
            if (driver.OnCallback() is not null) throw new InvalidOperationException("gate opened early");
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - allocated);
        // Only the driver's own clock read per frame: the scheduler (which would read it again) never ran.
        Assert.Equal(readsAfterAttempt + PeriodicEconomyTickDriver.NoClockRetryCallbacks, host.Reads);
        // The next callback retries.
        Assert.Equal(EconomyTickRefusal.ClockUnavailable, driver.OnCallback()!.Refusal);
        // A ledger refusal while the clock is missing is gated the same way (previously the gate reset to 0).
        var quarantined = Loaded(V3(mode: WorldLedgerMode.Quarantined));
        var noClock = new FakeHost { Elapsed = null };
        var gated = new PeriodicEconomyTickDriver(new EconomyScheduler(quarantined, noClock, noClock.Wall), noClock);
        Assert.NotNull(gated.OnCallback());
        Assert.Null(gated.OnCallback());
        // A clock that appears resumes normal gating at once.
        host.Elapsed = Period;
        Assert.Equal(1, driver.OnCallback()!.TicksApplied);
        Assert.Equal(6, session.Capture().Revision);
    }

    [Fact]
    public void ARequestDuringARunningAttemptGetsAFreshAttempt()
    {
        var (session, host, scheduler) = Setup(elapsed: Period);
        host.IsServerScene = false;
        var driver = new LazyEconomyTickDriver(scheduler, host);
        EconomyTickResult? late = null;
        var once = false;
        host.OnRead = () =>
        {
            if (once) return;
            once = true;
            host.IsServerScene = false; // a UI request arrives while the posted attempt runs
            driver.Request(EconomyTickTrigger.PanelOpened, r => late = r);
            host.IsServerScene = true;
        };
        driver.Request(EconomyTickTrigger.PanelOpened);
        host.Drain();
        Assert.Null(late); // not handed the in-flight result
        Assert.Single(host.Posted);
        host.Drain();
        Assert.NotNull(late);
    }

    // ----- Clock plausibility guard (follow-up to #73) -----

    [Fact]
    public void ABogusForwardReadingIsRefusedAndTheEconomyKeepsTicking()
    {
        var log = new List<string>();
        var session = Loaded(V3());
        var host = new FakeHost { Elapsed = Period, WallMilliseconds = Period };
        var scheduler = new EconomyScheduler(session, host, host.Wall, log.Add);
        Assert.Equal(1, scheduler.TryTick().TicksApplied);
        var before = session.Capture();

        // Past the absolute bound (a wrong unit, or something near long.MaxValue).
        host.Elapsed = long.MaxValue - 1;
        var huge = scheduler.TryTick();
        Assert.Equal(EconomyTickRefusal.ClockImplausible, huge.Refusal);
        AssertUnchanged(before, session);

        // Under the bound but far beyond what one second of play can produce.
        host.Elapsed = 10_000 * Period;
        host.WallMilliseconds = Period + 1_000;
        var jump = scheduler.TryTick();
        Assert.Equal(EconomyTickRefusal.ClockImplausible, jump.Refusal);
        Assert.Contains("jumped", jump.Error);
        AssertUnchanged(before, session);
        Assert.Equal(2, log.Count);
        Assert.All(log, line => Assert.Contains("tick refused", line));

        // The next correct reading is judged against the last ACCEPTED one: not frozen behind the bogus value.
        host.Elapsed = 2 * Period;
        host.WallMilliseconds = 2 * Period;
        var next = scheduler.TryTick();
        Assert.Equal((EconomyTickOutcome.Advanced, 1L, 0L), (next.Outcome, next.TicksApplied, next.TicksSkipped));
        Assert.Equal(2, session.Capture().Ledger!.State.Tick);
    }

    [Fact]
    public void TheFirstReadingOfASessionMayBeALongGapAndSkipsAsDesigned()
    {
        // A reload: a new session and scheduler, no baseline, no wall time elapsed, hours of saved game time.
        var session = Loaded(V3(state: FrontierState.Fixture() with { Tick = 2 }));
        var host = new FakeHost { Elapsed = 300 * Period, WallMilliseconds = 0 };
        var first = new EconomyScheduler(session, host, host.Wall).TryTick();
        Assert.Equal((10L, 288L, 300L), (first.TicksApplied, first.TicksSkipped, first.TickAfter));

        // Even the first reading is refused past the absolute bound.
        var other = Loaded(V3());
        var bogus = new FakeHost { Elapsed = EconomyScheduler.MaxPlausibleElapsedMilliseconds + 1, WallMilliseconds = 0 };
        var refused = new EconomyScheduler(other, bogus, bogus.Wall).TryTick();
        Assert.Equal(EconomyTickRefusal.ClockImplausible, refused.Refusal);
        Assert.Equal(5, other.Capture().Revision);
        bogus.Elapsed = EconomyScheduler.MaxPlausibleElapsedMilliseconds;
        Assert.True(new EconomyScheduler(other, bogus, bogus.Wall).TryTick().Published);
    }

    [Fact]
    public void AJumpWithinTheRateAllowanceIsAcceptedAndARealJumpIsRefused()
    {
        var session = Loaded(V3());
        var host = new FakeHost { Elapsed = Period, WallMilliseconds = 0 };
        var scheduler = new EconomyScheduler(session, host, host.Wall);
        Assert.True(scheduler.TryTick().Published); // baseline: elapsed 1P at wall 0

        // Allowed: MaxSimulationRate x wall + 2 periods. 1P -> 7P in 1P of wall is 6P = 4 x 1P + 2P.
        host.Elapsed = 7 * Period;
        host.WallMilliseconds = Period;
        Assert.Equal(6, scheduler.TryTick().TicksApplied);

        // 7P -> 30P in no wall time: refused, and the session anchor (1P at wall 0) keeps refusing it while the
        // average rate since the anchor is too high.
        host.Elapsed = 30 * Period;
        Assert.Equal(EconomyTickRefusal.ClockImplausible, scheduler.TryTick().Refusal);
        host.WallMilliseconds = 6 * Period; // 29P since the anchor > 4 x 6P + 2P
        Assert.Equal(EconomyTickRefusal.ClockImplausible, scheduler.TryTick().Refusal);
        host.WallMilliseconds = 7 * Period; // 29P <= 4 x 7P + 2P, and 23P <= 4 x 6P + 2P from the last accepted
        var healed = scheduler.TryTick();
        Assert.Equal((10L, 13L, 30L), (healed.TicksApplied, healed.TicksSkipped, healed.TickAfter));
    }

    [Fact]
    public void ARealForwardStepIsConfirmedByLaterReadingsAndASpikeIsNot()
    {
        var log = new List<string>();
        var session = Loaded(V3());
        var host = new FakeHost { Elapsed = Period, WallMilliseconds = 0 };
        var scheduler = new EconomyScheduler(session, host, host.Wall, log.Add);
        Assert.True(scheduler.TryTick().Published);

        // A one-sample spike, then the correct clock: the spike never confirms.
        host.Elapsed = 1_000 * Period;
        host.WallMilliseconds = 1_000;
        Assert.Equal(EconomyTickRefusal.ClockImplausible, scheduler.TryTick().Refusal);
        host.Elapsed = Period + 2_000;
        host.WallMilliseconds = 2_000;
        Assert.Equal(EconomyTickOutcome.NotDue, scheduler.TryTick().Outcome);
        host.Elapsed = 1_001 * Period; // the spike value again, but the candidate was cleared by the good reading
        host.WallMilliseconds = 3_000;
        Assert.Equal(EconomyTickRefusal.ClockImplausible, scheduler.TryTick().Refusal);
        Assert.Equal(1, session.Capture().Ledger!.State.Tick);

        // The clock really stepped forward (to ~1001P) and keeps running at real time from there: refused until
        // readings spanning ConfirmPeriods periods confirm it, then accepted as the new baseline.
        for (var i = 1; i < EconomyScheduler.ConfirmPeriods; i++)
        {
            host.Elapsed = (1_001 + i) * Period;
            host.WallMilliseconds = 3_000 + i * Period;
            Assert.Equal(EconomyTickRefusal.ClockImplausible, scheduler.TryTick().Refusal);
        }
        host.Elapsed = (1_001 + EconomyScheduler.ConfirmPeriods) * Period;
        host.WallMilliseconds = 3_000 + EconomyScheduler.ConfirmPeriods * Period;
        var confirmed = scheduler.TryTick();
        Assert.Equal((EconomyTickOutcome.Advanced, 10L, 1_001L + EconomyScheduler.ConfirmPeriods), (confirmed.Outcome, confirmed.TicksApplied, confirmed.TickAfter));
        Assert.Contains(log, line => line.Contains("confirmed", StringComparison.Ordinal));

        // From the new baseline, normal play ticks one at a time.
        host.Elapsed = (1_002 + EconomyScheduler.ConfirmPeriods) * Period;
        host.WallMilliseconds += Period;
        Assert.Equal(1, scheduler.TryTick().TicksApplied);
    }

    [Fact]
    public void ALowReadingDoesNotLowerTheBarForTheNextCorrectReading()
    {
        var session = Loaded(V3());
        var host = new FakeHost { Elapsed = 100 * Period, WallMilliseconds = 0 };
        var scheduler = new EconomyScheduler(session, host, host.Wall);
        Assert.Equal(100, scheduler.TryTick().TickAfter);

        host.Elapsed = 0; // a transient zero: nothing due, behind the ledger
        host.WallMilliseconds = 1_000;
        var zero = scheduler.TryTick();
        Assert.True(zero is { Outcome: EconomyTickOutcome.NotDue, ClockBehindLedger: true });

        host.Elapsed = 101 * Period; // the correct clock is judged from 100P, not from 0
        host.WallMilliseconds = Period;
        Assert.Equal((EconomyTickOutcome.Advanced, 101L), (scheduler.TryTick().Outcome, session.Capture().Ledger!.State.Tick));
    }

    [Fact]
    public void AReadingBehindTheLedgerAtSessionStartIsNotTheBaseline()
    {
        // A reload where the host reads 0 before the saved time is restored. The zero is the baseline (so a spike
        // in that window is NOT trusted as a first reading), and the restored saved time, which the ledger's Tick
        // already expects, is accepted without a rate check.
        var session = Loaded(V3(state: FrontierState.Fixture() with { Tick = 50 }));
        var host = new FakeHost { Elapsed = 0, WallMilliseconds = 0 };
        var scheduler = new EconomyScheduler(session, host, host.Wall);
        Assert.True(scheduler.TryTick() is { Outcome: EconomyTickOutcome.NotDue, ClockBehindLedger: true });
        host.Elapsed = 300 * Period; // a spike while the clock still reads behind the ledger
        host.WallMilliseconds = 16;
        Assert.Equal(EconomyTickRefusal.ClockImplausible, scheduler.TryTick().Refusal);
        host.Elapsed = 50 * Period + 30_000; // the saved time arrives
        host.WallMilliseconds = 32;
        Assert.Equal(EconomyTickOutcome.NotDue, scheduler.TryTick().Outcome);
        host.Elapsed = 51 * Period;
        host.WallMilliseconds = 30_032;
        var next = scheduler.TryTick();
        Assert.Equal((1L, 51L), (next.TicksApplied, next.TickAfter));
    }

    [Theory]
    [InlineData(16_000)] // a microsecond clock reported as milliseconds: 1000 x real time
    [InlineData(1_600)]  // 100 x
    [InlineData(160)]    // 10 x
    public void ASteadilyFastClockIsStoppedThroughThePeriodicDriver(long simPerFrame)
    {
        // Read every 16 ms frame of wall time.
        var session = Loaded(V3());
        var host = new FakeHost { Elapsed = Period, WallMilliseconds = 0 };
        var driver = new PeriodicEconomyTickDriver(new EconomyScheduler(session, host, host.Wall), host);
        var refused = 0;
        for (var frame = 1; frame <= 4_000; frame++)
        {
            var result = driver.OnCallback();
            if (result?.Refusal == EconomyTickRefusal.ClockImplausible) refused++;
            host.WallMilliseconds += 16;
            host.Elapsed += simPerFrame;
        }
        // Each per-call step is under the two-period slack, but the session anchor sees 1000x and stops it
        // within a few ticks; the rest is refused and never confirms (readings outrun the confirmation rate).
        var tick = session.Capture().Ledger!.State.Tick;
        Assert.InRange(tick, 1, 5);
        Assert.True(refused >= 3, $"refused {refused}");
        Assert.Equal(EconomyTickRefusal.ClockImplausible, driver.Last!.Refusal);
    }

    [Fact]
    public void ThePeriodicDriverRetriesFromItsOwnReadingWhenOnlyTheSchedulerSawASpike()
    {
        var session = Loaded(V3());
        var host = new FakeHost { Elapsed = Period };
        var driver = new PeriodicEconomyTickDriver(new EconomyScheduler(session, host, host.Wall), host);
        Assert.Equal(1, driver.OnCallback()!.TicksApplied);

        // The driver reads 2P; the scheduler's own read, a moment later, returns a value near the bound.
        host.Elapsed = 2 * Period;
        var reads = 0;
        host.OnRead = () =>
        {
            if (++reads == 2)
            {
                host.Elapsed = EconomyScheduler.MaxPlausibleElapsedMilliseconds - 1;
                host.WallMilliseconds = 2 * Period;
            }
        };
        Assert.Equal(EconomyTickRefusal.ClockImplausible, driver.OnCallback()!.Refusal);
        host.OnRead = null;
        host.WallMilliseconds = null;

        // Correct readings resume and never go below the driver's 2P: the gate must reopen one period later.
        host.Elapsed = 2 * Period + 16;
        Assert.Null(driver.OnCallback());
        host.Elapsed = 3 * Period;
        Assert.Equal(EconomyTickOutcome.Advanced, driver.OnCallback()!.Outcome);
        Assert.Equal(3, session.Capture().Ledger!.State.Tick);
    }

    [Fact]
    public void ThePeriodicDriverRidesOverAClockSpike()
    {
        var session = Loaded(V3());
        var host = new FakeHost { Elapsed = Period };
        var driver = new PeriodicEconomyTickDriver(new EconomyScheduler(session, host, host.Wall, _ => throw new InvalidOperationException("log")), host);
        Assert.Equal(1, driver.OnCallback()!.TicksApplied);
        host.WallMilliseconds = Period + 16;
        host.Elapsed = 9_000_000_000_000; // one bogus frame (diagnostic sink throws; contained)
        Assert.Equal(EconomyTickRefusal.ClockImplausible, driver.OnCallback()!.Refusal);
        host.WallMilliseconds = null;
        host.Elapsed = 2 * Period; // back to normal: the driver's gate reopens on the backwards reading
        Assert.Equal(1, driver.OnCallback()!.TicksApplied);
        host.Elapsed = 3 * Period;
        Assert.Equal(1, driver.OnCallback()!.TicksApplied);
        Assert.Equal(3, session.Capture().Ledger!.State.Tick);
    }

    // ----- Lazy driver: a failed post must not fail waiters an accepted post will serve -----

    [Fact]
    public void AFailedPostDoesNotFailTheWaitersOfAnEarlierAcceptedPost()
    {
        var (session, host, scheduler) = Setup(elapsed: 2 * Period);
        host.IsServerScene = false;
        var driver = new LazyEconomyTickDriver(scheduler, host);
        var results = new List<EconomyTickResult>();
        Assert.True(driver.Request(EconomyTickTrigger.PanelOpened, results.Add)); // accepted
        host.AcceptPosts = false;
        Assert.True(driver.Request(EconomyTickTrigger.PanelOpened, results.Add)); // refused, but covered
        Assert.Empty(results);
        Assert.True(driver.IsPending);
        host.Drain();
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal(2, r.TicksApplied));

        // With no accepted post pending, a refused post fails its generation at once, as before.
        Assert.False(driver.Request(EconomyTickTrigger.PanelOpened, results.Add));
        Assert.Equal(EconomyTickRefusal.NotServerScene, results[^1].Refusal);
        Assert.False(driver.IsPending);
    }

    [Fact]
    public void AFailedPostWhileAnotherIsInFlightDoesNotFailTheGeneration()
    {
        var (_, host, scheduler) = Setup(elapsed: 2 * Period);
        host.IsServerScene = false;
        var driver = new LazyEconomyTickDriver(scheduler, host);
        var results = new List<EconomyTickResult>();

        // A's post is accepted, but before A records that, B joins and B's post fails. B must not fail A's waiter.
        host.OnPost = () =>
        {
            host.AcceptPosts = false;
            Assert.True(driver.Request(EconomyTickTrigger.StationTrade, results.Add));
            host.AcceptPosts = true;
        };
        Assert.True(driver.Request(EconomyTickTrigger.PanelOpened, results.Add));
        Assert.Empty(results);
        host.Drain();
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal(2, r.TicksApplied));

        // The reverse: A's post fails, but B's post (made while A's is in flight) is accepted. Nobody fails.
        results.Clear();
        host.AcceptPosts = false;
        host.OnPost = () =>
        {
            host.AcceptPosts = true;
            Assert.True(driver.Request(EconomyTickTrigger.StationTrade, results.Add));
        };
        Assert.True(driver.Request(EconomyTickTrigger.PanelOpened, results.Add));
        Assert.Empty(results);
        host.Drain();
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal(EconomyTickOutcome.NotDue, r.Outcome));

        // Both fail: the last one to finish fails the generation, once.
        results.Clear();
        host.AcceptPosts = false;
        host.OnPost = () => Assert.True(driver.Request(EconomyTickTrigger.StationTrade, results.Add));
        Assert.False(driver.Request(EconomyTickTrigger.PanelOpened, results.Add));
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal(EconomyTickRefusal.NotServerScene, r.Refusal));
        Assert.False(driver.IsPending);
    }
}
