using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

/// <summary>
/// Host facts the economy tick needs (R01 E4). The retail implementation is spike S3 and lives in the plugin;
/// tests supply fakes. Nothing here is a client intent: the tick is server-owned scheduling (ADR-009).
/// Every member must be safe to call from any thread (the lazy driver asks IsServerScene from the UI thread).
/// </summary>
public interface IEconomyTickHost
{
    /// <summary>
    /// True only when the CURRENT thread is this session's server scene simulation thread (in retail,
    /// server.Scene.IsCurrentThreadDCS()), never merely "a server scene exists".
    /// </summary>
    bool IsServerScene { get; }

    /// <summary>
    /// The world's elapsed SIMULATION milliseconds: they pause with the game and travel in the same save as the
    /// ledger (S3 pass condition). False when no such time is available now; the tick then refuses.
    /// </summary>
    bool TryReadElapsedSimulationMilliseconds(out long elapsedMilliseconds);

    /// <summary>
    /// Queue work onto the server scene (lazy driver only). Return false when it cannot be queued; the work is
    /// then never run. Accepted work should run exactly once; a host that may drop accepted work (teardown) is
    /// tolerated: the driver posts again on the next request and Stop completes stranded requests.
    /// </summary>
    bool TryPostToServerScene(Action work);
}

/// <summary>A host-owned periodic server-scene callback (S3). Disposing the subscription stops callbacks.</summary>
public interface IEconomyPeriodicSource
{
    IDisposable Subscribe(Action callback);
}

public enum EconomyTickOutcome { Advanced, NotDue, Refused, Failed }

/// <summary>
/// Why a tick did not publish. Ledger carries the ledger's own refusal (lifecycle, authority, quarantine,
/// untested-build pause, stale revision, payload size) in EconomyTickResult.LedgerRefusal.
/// </summary>
public enum EconomyTickRefusal { None, Stopped, NotServerScene, Ledger, NoExchange, ExchangePaused, ClockUnavailable }

/// <summary>
/// TickBefore/TickAfter are the ledger Tick around the call. TicksApplied were consumed; TicksSkipped moved the
/// clock past the excess of a gap without consumption (total catch-up cap, ADR-010 decision 7). On a ledger
/// refusal, TicksSkipped is what the refused write would have skipped. ClockBehindLedger means the
/// ledger Tick is ahead of the host clock (for example simulated Travel, or a host time that restarted at
/// zero on load): nothing is due, and nothing is applied twice, until the clock catches up.
/// </summary>
public sealed record EconomyTickResult(
    EconomyTickOutcome Outcome, EconomyTickRefusal Refusal, LedgerCommandRefusal LedgerRefusal,
    long TicksApplied, long TickBefore, long TickAfter, long TicksSkipped, long? ElapsedMilliseconds, long? NextDueAt,
    bool ClockBehindLedger, LedgerSnapshot? Snapshot, string? Error = null, long? PeriodMilliseconds = null)
{
    public bool Published => Outcome == EconomyTickOutcome.Advanced;
}

/// <summary>
/// R01 E4: publishes the economy tick from host simulation time. Engine-free; the plugin supplies the host.
///
/// One call: on the server scene only, read the published snapshot once, refuse unless the ledger is Active,
/// ready, not paused for an untested build, has an Exchange and the Exchange is not Paused; read the host
/// clock; ask Exchange.Clock for TicksDue (at most MaxCatchUpTicks) and TicksSkipped (the excess); then call
/// LedgerSessionState.AdvanceEconomy (consume, then skip, one revision) with the authenticated SERVER caller, the live session generation and the snapshot's revision. The write therefore
/// goes through the same writer lock, authority gate and revision check as every other command, and publishes
/// one revision with one encode. Because the tick count was computed from that exact revision, a write that
/// lands in between is refused StaleRevision (retried once from the new snapshot), never applied on top.
///
/// Idempotency: the ledger's Tick is the only clock state and the host time travels in the same save, so the
/// target tick is a pure function of (saved Tick, saved elapsed time). A reload or a rollback re-derives it
/// and finds nothing due twice; a crash loses the unsaved revisions and the unsaved time together.
///
/// Catch-up (ADR-010 decision 7, owner default): at most MaxCatchUpTicks TOTAL after any gap. Time that passes
/// while the Exchange is paused, commands are paused for an untested build, the clock is unreadable, or before
/// the Exchange was set up in an old world is consumed for at most MaxCatchUpTicks ticks when ticking resumes;
/// the excess is skipped in the same publish, never drained later. Every successful call leaves the ledger
/// Tick at the clock's target.
/// </summary>
public sealed class EconomyScheduler
{
    private readonly LedgerSessionState state;
    private readonly IEconomyTickHost host;

    public EconomyScheduler(LedgerSessionState state, IEconomyTickHost host)
    {
        this.state = state ?? throw new ArgumentNullException(nameof(state));
        this.host = host ?? throw new ArgumentNullException(nameof(host));
    }

    /// <summary>Run one bounded tick attempt. Never throws for host or ledger faults: they return Failed.</summary>
    public EconomyTickResult TryTick()
    {
        try
        {
            var result = Attempt();
            // A write between our snapshot read and the writer lock: recompute once from the new revision.
            return result.LedgerRefusal == LedgerCommandRefusal.StaleRevision ? Attempt() : result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return Fail(ex); }
    }

    private EconomyTickResult Attempt()
    {
        if (!host.IsServerScene) return Refuse(EconomyTickRefusal.NotServerScene, null);
        if (state.Mode == LedgerSessionMode.Unloaded) return RefuseLedger(LedgerCommandRefusal.NotLoaded, null);
        var snapshot = state.Capture();
        var ledgerRefusal = Precheck(snapshot);
        if (ledgerRefusal != LedgerCommandRefusal.None) return RefuseLedger(ledgerRefusal, snapshot);
        var ledger = snapshot.Ledger!;
        var tick = ledger.State.Tick;
        if (ledger.Exchange is not { } exchange) return Refuse(EconomyTickRefusal.NoExchange, snapshot, tick);
        var clock = exchange.Clock;
        if (exchange.Paused)
            return Refuse(EconomyTickRefusal.ExchangePaused, snapshot, tick) with { PeriodMilliseconds = clock.PeriodMilliseconds };
        if (!host.TryReadElapsedSimulationMilliseconds(out var elapsed) || elapsed < 0)
            return Refuse(EconomyTickRefusal.ClockUnavailable, snapshot, tick) with { PeriodMilliseconds = clock.PeriodMilliseconds };

        var target = elapsed / clock.PeriodMilliseconds;
        var due = clock.TicksDue(tick, elapsed);
        var skip = clock.TicksSkipped(tick, elapsed);
        if (due == 0)
            return new(EconomyTickOutcome.NotDue, EconomyTickRefusal.None, LedgerCommandRefusal.None, 0, tick, tick, 0,
                elapsed, clock.NextDueAt(tick), target < tick, snapshot, null, clock.PeriodMilliseconds);

        var context = new LedgerCommandContext(LedgerCaller.AuthenticatedServer, state.SessionGeneration, snapshot.Revision);
        var result = state.AdvanceEconomy(context, due, skip);
        if (!result.Accepted)
            return new(EconomyTickOutcome.Refused, EconomyTickRefusal.Ledger, result.Refusal, 0, tick, tick,
                skip, elapsed, null, false, result.Snapshot ?? snapshot, result.Error, clock.PeriodMilliseconds);
        var after = result.Snapshot!.Ledger!.State.Tick;
        return new(EconomyTickOutcome.Advanced, EconomyTickRefusal.None, LedgerCommandRefusal.None, due, tick,
            after, skip, elapsed, clock.NextDueAt(after), false, result.Snapshot, null, clock.PeriodMilliseconds);
    }

    // Lifecycle, untested-build pause and mode checks, before the clock is read, so quarantine and pauses are
    // reported even when nothing is due. The ledger gate repeats them under the writer lock. Caller/environment
    // authority is checked only there (the environment is private to LedgerSessionState), so in a
    // non-single-player session a call with nothing due reports NotDue; any call that would write is refused.
    private LedgerCommandRefusal Precheck(LedgerSnapshot snapshot)
    {
        if (snapshot.Mode == LedgerSessionMode.Client) return LedgerCommandRefusal.NotServer;
        if (!state.IsReady) return LedgerCommandRefusal.NotReady;
        if (state.CommandsPaused?.Invoke() == true) return LedgerCommandRefusal.UntestedGameBuild;
        return snapshot.Mode switch
        {
            LedgerSessionMode.Active when snapshot.Ledger is not null => LedgerCommandRefusal.None,
            LedgerSessionMode.Quarantined => LedgerCommandRefusal.Quarantined,
            LedgerSessionMode.Uninitialized => LedgerCommandRefusal.Uninitialized,
            LedgerSessionMode.Rejected when snapshot.InitStatus == WorldLedgerDecodeStatus.FutureVersion =>
                LedgerCommandRefusal.UpdateRequired,
            LedgerSessionMode.Rejected => LedgerCommandRefusal.Rejected,
            _ => LedgerCommandRefusal.NotLoaded
        };
    }

    internal static EconomyTickResult Refuse(EconomyTickRefusal refusal, LedgerSnapshot? snapshot, long tick = -1) =>
        new(EconomyTickOutcome.Refused, refusal, LedgerCommandRefusal.None, 0, tick, tick, 0, null, null, false, snapshot,
            refusal.ToString());

    internal static EconomyTickResult Fail(Exception ex) =>
        new(EconomyTickOutcome.Failed, EconomyTickRefusal.None, LedgerCommandRefusal.None, 0, -1, -1, 0,
            null, null, false, null, ex.GetType().Name);

    private static EconomyTickResult RefuseLedger(LedgerCommandRefusal refusal, LedgerSnapshot? snapshot)
    {
        var tick = snapshot?.Ledger?.State.Tick ?? -1;
        return new(EconomyTickOutcome.Refused, EconomyTickRefusal.Ledger, refusal, 0, tick, tick, 0, null, null, false,
            snapshot, refusal.ToString());
    }
}

/// <summary>
/// Driver for the S3 pass case: a host periodic callback on the server scene. Each callback is O(1) until a
/// tick can be due: it reads the host clock and returns before touching the ledger while elapsed time is below
/// the next attempt time, so a tick publishes at most once per period (one encode). A refusal (paused,
/// quarantined, no Exchange) is re-checked once per period; call Wake after a change the gate cannot see.
/// Without a host clock reading the gate counts callbacks instead: the scheduler is asked once every
/// NoClockRetryCallbacks callbacks, and the callbacks in between are O(1) and allocation-free. The gate is in memory only: the ledger and the saved time decide what is due, so a reload starts
/// a fresh driver safely. OnCallback is meant for the server scene thread only; it never throws.
/// </summary>
public sealed class PeriodicEconomyTickDriver
{
    private static readonly EconomyTickResult NotServerScene = EconomyScheduler.Refuse(EconomyTickRefusal.NotServerScene, null);

    /// <summary>Callbacks between scheduler attempts while the host clock cannot be read (about 1 s at 60 Hz).</summary>
    public const int NoClockRetryCallbacks = 60;

    private readonly EconomyScheduler scheduler;
    private readonly IEconomyTickHost host;
    private readonly long retryMilliseconds;
    private IDisposable? subscription;
    private long nextAttemptAt;
    private long lastElapsed = -1;
    private int noClockSkips;
    private volatile bool stopped;

    public PeriodicEconomyTickDriver(EconomyScheduler scheduler, IEconomyTickHost host,
        long retryMilliseconds = 60_000)
    {
        this.scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        if (retryMilliseconds is < EconomyClock.MinPeriodMilliseconds or > EconomyClock.MaxPeriodMilliseconds)
            throw new ArgumentOutOfRangeException(nameof(retryMilliseconds));
        this.retryMilliseconds = retryMilliseconds;
    }

    /// <summary>Last attempt's result, for diagnostics. Null until the first attempt.</summary>
    public EconomyTickResult? Last { get; private set; }

    public void Start(IEconomyPeriodicSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (stopped) throw new InvalidOperationException("Economy tick driver was stopped.");
        if (subscription is not null) throw new InvalidOperationException("Economy tick driver already started.");
        subscription = source.Subscribe(() => OnCallback());
    }

    /// <summary>From session unload. Idempotent; later callbacks do nothing.</summary>
    public void Stop()
    {
        stopped = true;
        Interlocked.Exchange(ref subscription, null)?.Dispose();
    }

    /// <summary>
    /// Re-open the gate so the next callback asks the scheduler at once. Call after the Exchange is set up,
    /// unpaused or reconfigured, or after "Allow on untested build", which the in-memory gate cannot observe.
    /// </summary>
    public void Wake()
    {
        Volatile.Write(ref nextAttemptAt, 0);
        Volatile.Write(ref noClockSkips, 0);
    }

    /// <summary>
    /// The periodic callback. Returns the attempt's result, or null when gated or stopped (no ledger access).
    /// Re-checks use the Exchange clock period, or retryMilliseconds when the ledger has no clock to read (no
    /// Exchange, quarantined, not ready). A host fault returns Failed, so nothing escapes into the engine.
    /// </summary>
    public EconomyTickResult? OnCallback()
    {
        if (stopped) return null;
        try
        {
            // Allocation-free on the wrong thread: a source wired to the client must not make garbage per frame.
            if (!host.IsServerScene) return Last = NotServerScene;
            if (!host.TryReadElapsedSimulationMilliseconds(out var elapsed) || elapsed < 0)
            {
                // No clock: count callbacks instead of time, so the steady state does no scheduler work.
                if (noClockSkips > 0)
                {
                    noClockSkips--;
                    return null;
                }
                noClockSkips = NoClockRetryCallbacks;
                Volatile.Write(ref nextAttemptAt, 0);
                return Last = scheduler.TryTick();
            }
            noClockSkips = 0;
            // A clock that moved backwards (should not happen within a session) re-opens the gate.
            if (elapsed < lastElapsed) Volatile.Write(ref nextAttemptAt, 0);
            lastElapsed = elapsed;
            if (elapsed < Volatile.Read(ref nextAttemptAt)) return null;

            var result = scheduler.TryTick();
            Last = result;
            var now = result.ElapsedMilliseconds ?? elapsed;
            var retry = SaturatingAdd(now, result.PeriodMilliseconds ?? retryMilliseconds);
            Volatile.Write(ref nextAttemptAt, result switch
            {
                { Outcome: EconomyTickOutcome.Advanced or EconomyTickOutcome.NotDue } => result.NextDueAt ?? long.MaxValue,
                // The clock vanished between our read and the scheduler's: re-check on the next callback.
                { Refusal: EconomyTickRefusal.ClockUnavailable } => 0,
                // Refused or failed: re-check once per period.
                _ => retry
            });
            return result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Volatile.Write(ref nextAttemptAt, lastElapsed < 0 ? 0 : SaturatingAdd(lastElapsed, retryMilliseconds));
            return Last = EconomyScheduler.Fail(ex);
        }
    }

    private static long SaturatingAdd(long a, long b) => a > long.MaxValue - b ? long.MaxValue : a + b;
}

public enum EconomyTickTrigger { PanelOpened, StationTrade }

/// <summary>
/// Driver for the S3 fallback: tick only when the player opens the panel or after a station trade (lazy
/// catch-up), still capped at MaxCatchUpTicks of consumption after any gap. Requests may come from any thread
/// (the panel runs on the UI thread): off the server scene each request is posted to it, and the waiters that
/// gather before the first posted attempt runs share its one result; later posted attempts find nothing due
/// and publish nothing. On the server scene (a trade continuation) the attempt runs inline.
///
/// Completion callbacks run on ANY thread: the server scene for an attempt, the caller's thread for an inline
/// refusal (stopped, or the post was refused), and the thread that calls Stop for requests still pending then.
/// Marshal UI work yourself. A throwing callback is contained and counted in CallbackFaults; it never escapes
/// into the server-scene continuation or stops its peers from completing.
/// </summary>
public sealed class LazyEconomyTickDriver
{
    private static readonly EconomyTickResult Stopped = EconomyScheduler.Refuse(EconomyTickRefusal.Stopped, null);

    private readonly EconomyScheduler scheduler;
    private readonly IEconomyTickHost host;
    private readonly object sync = new();
    private List<Action<EconomyTickResult>>? waiting;
    private volatile bool stopped;
    private int callbackFaults;

    public LazyEconomyTickDriver(EconomyScheduler scheduler, IEconomyTickHost host)
    {
        this.scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        this.host = host ?? throw new ArgumentNullException(nameof(host));
    }

    public bool IsPending { get { lock (sync) return waiting is not null; } }

    /// <summary>Completion callbacks that threw, for diagnostics.</summary>
    public int CallbackFaults => Volatile.Read(ref callbackFaults);

    /// <summary>
    /// From session unload. Completes every pending request with Stopped now, so a post the host dropped during
    /// teardown cannot strand them; a posted request that still runs later does nothing.
    /// </summary>
    public void Stop()
    {
        stopped = true;
        Complete(Take(), Stopped);
    }

    /// <summary>
    /// Ask for one bounded catch-up. Returns false only when a request could not be posted (its waiters are then
    /// completed at once with Refused NotServerScene). Call after a trade publishes, not before: a tick between
    /// a player's view and the trade would make the trade's ExpectedRevision stale.
    /// </summary>
    public bool Request(EconomyTickTrigger trigger, Action<EconomyTickResult>? completed = null)
    {
        _ = trigger; // Both triggers behave the same; the parameter documents the call site and S3's fallback.
        if (stopped)
        {
            Complete(completed, Stopped);
            return true;
        }
        bool onServerScene;
        try { onServerScene = host.IsServerScene; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Complete(completed, EconomyScheduler.Fail(ex));
            return false;
        }
        if (onServerScene)
        {
            Complete(completed, scheduler.TryTick());
            return true;
        }
        var stoppedMeanwhile = false;
        lock (sync)
        {
            // Stop sets the flag before it takes the waiters under this lock, so a Request that loses the race
            // sees the flag here and completes Stopped instead of parking a waiter nobody will complete.
            if (stopped) stoppedMeanwhile = true;
            // Waiters share one result. Every request posts, so a post the host dropped strands its waiters only
            // until the next request (or Stop); a duplicate run is harmless (each attempt is capped and
            // idempotent, and finds its waiters already taken).
            else if (waiting is not null) { if (completed is not null) waiting.Add(completed); }
            else waiting = completed is null ? [] : [completed];
        }
        if (stoppedMeanwhile)
        {
            Complete(completed, Stopped);
            return true;
        }
        bool posted;
        try { posted = host.TryPostToServerScene(RunPosted); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { posted = false; }
        if (posted) return true;
        Complete(Take(), EconomyScheduler.Refuse(EconomyTickRefusal.NotServerScene, null));
        return false;
    }

    private void RunPosted()
    {
        // Take the waiters BEFORE the attempt: a request that arrives while it runs (for example right after a
        // trade publishes) posts a fresh attempt instead of receiving a result that predates its trade.
        var callbacks = Take();
        var result = stopped ? Stopped : scheduler.TryTick();
        Complete(callbacks, result);
    }

    private List<Action<EconomyTickResult>> Take()
    {
        lock (sync)
        {
            var taken = waiting ?? [];
            waiting = null;
            return taken;
        }
    }

    private void Complete(List<Action<EconomyTickResult>> callbacks, EconomyTickResult result)
    {
        foreach (var callback in callbacks) Complete(callback, result);
    }

    private void Complete(Action<EconomyTickResult>? callback, EconomyTickResult result)
    {
        if (callback is null) return;
        try { callback(result); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Interlocked.Increment(ref callbackFaults); }
    }
}
