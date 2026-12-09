using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Utils;

namespace IndustrialFrontier.SE2.Plugin;

/// <summary>
/// R01 N2a: the retail IEconomyTickHost for ONE server session, built on what spike S3 proved
/// (docs/integration/R01-SPIKES.md): IGameTime.FrameTime is saved simulation time, Scene.IsCurrentThreadDCS() tells
/// the server scene thread apart, and an engine UpdateQueue entry followed by Scene.MoveToDCS() runs on the server
/// scene. Every member is safe from any thread and never throws into the engine. The host is no write authority:
/// the ledger's own gate decides every write (ADR-009).
/// </summary>
internal sealed class EconomyTickHost(Session server, Func<bool>? onTimeRead = null) : IEconomyTickHost
{
    private bool timeReadHandled;
    private readonly Session server = server ?? throw new ArgumentNullException(nameof(server));

    /// <summary>True only on THIS session's server scene thread, and never while it unloads.</summary>
    public bool IsServerScene
    {
        get
        {
            try { return !server.IsUnloading && server.Scene.IsCurrentThreadDCS(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return false; } // not proven is "no"
        }
    }

    /// <summary>
    /// FrameTime of the server session in whole milliseconds, read only on its server scene thread (S3 sampled it
    /// there); anywhere else, or without an IGameTime, there is no reading. Whole ticks, no floating point.
    /// </summary>
    public bool TryReadElapsedSimulationMilliseconds(out long elapsedMilliseconds)
    {
        elapsedMilliseconds = 0;
        try
        {
            if (!IsServerScene || server.TryGet<IGameTime>() is not { } time) return false;
            var frameTime = time.FrameTime;
            if (frameTime < TimeSpan.Zero) return false;
            elapsedMilliseconds = frameTime.Ticks / TimeSpan.TicksPerMillisecond;
            // The first readings also (re)try the Exchange settle clock, until it reports running.
            if (!timeReadHandled && onTimeRead is not null) timeReadHandled = onTimeRead();
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    /// <summary>
    /// The S3 route: engine UpdateQueue, then this session's Scene.MoveToDCS(). The work runs on the server scene
    /// unless the session starts unloading first; then it is dropped, which the lazy driver tolerates.
    /// </summary>
    public bool TryPostToServerScene(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        try
        {
            if (!VRageCore.HasValue || server.IsUnloading) return false;
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                try
                {
                    if (server.IsUnloading) return;
                    server.Scene.MoveToDCS().OnCompleted(() =>
                    {
                        try { if (!server.IsUnloading && server.Scene.IsCurrentThreadDCS()) work(); }
                        catch (Exception ex) when (ex is not OutOfMemoryException) { Report("post", ex); }
                    });
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { Report("queue", ex); }
            });
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    internal static void Report(string where, Exception ex) =>
        LedgerRuntime.Report($"Economy tick {where} failed: {ex.GetType().Name}.");
}

/// <summary>
/// R01 N2a: the periodic driver's host callback, the same 2 s System.Threading.Timer that spike S3 ran (regular, about
/// 15 ms from queue to scene). The timer thread only ENQUEUES: each due tick puts one entry on the engine UpdateQueue,
/// which moves onto this session's server scene with Scene.MoveToDCS(), and only there, behind IsCurrentThreadDCS(),
/// is the callback run. At most one continuation is in flight; a tick that finds one pending is skipped. Disposing the
/// subscription stops the timer, and a continuation already queued then does nothing.
/// </summary>
internal sealed class TimerPeriodicSource : IEconomyPeriodicSource
{
    /// <summary>The S3 sampling interval.</summary>
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    /// <summary>
    /// PeriodicEconomyTickDriver's no-clock retry count for this source. Its default (60) assumes about 60 callbacks a
    /// second; at one callback per 2 s that would be a 2 minute retry, so every callback asks. A no-clock attempt only
    /// reads a snapshot and refuses with ClockUnavailable; it never writes.
    /// </summary>
    internal const int NoClockRetryCallbacks = 0;

    private readonly Session server;
    private readonly TimeSpan interval;

    public TimerPeriodicSource(Session server) : this(server, Interval) { }

    /// <summary>Contract tests pass Timeout.InfiniteTimeSpan and drive <see cref="Subscription.QueueOnce"/> by hand.</summary>
    internal TimerPeriodicSource(Session server, TimeSpan interval)
    {
        this.server = server ?? throw new ArgumentNullException(nameof(server));
        this.interval = interval;
    }

    public IDisposable Subscribe(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return new Subscription(server, callback, interval);
    }

    internal sealed class Subscription : IDisposable
    {
        private readonly Session server;
        private readonly Action callback;
        private readonly Timer timer;
        private int disposed;
        private int queued;
        private long queuedAt; // Environment.TickCount64 when the pending continuation was queued

        /// <summary>
        /// A continuation pending longer than this is presumed dropped by the engine (S3 measured about 15 ms from
        /// queue to scene): the slot is reclaimed so one lost continuation cannot stop the tick until reload.
        /// </summary>
        internal static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(30);

        internal Subscription(Session server, Action callback, TimeSpan interval)
        {
            this.server = server;
            this.callback = callback;
            timer = new Timer(_ => QueueOnce(), null, interval, interval);
        }

        internal bool Disposed => Volatile.Read(ref disposed) != 0;

        /// <summary>
        /// Timer thread: enqueue one server-scene continuation unless one is still pending. Touches no ledger,
        /// game time or other session state here; returns true when an entry was queued.
        /// </summary>
        internal bool QueueOnce() => QueueOnce(Environment.TickCount64);

        internal bool QueueOnce(long now)
        {
            if (Disposed) return false;
            if (Interlocked.CompareExchange(ref queued, 1, 0) != 0)
            {
                // Still pending: normal unless it has been pending far longer than any scene frame.
                var since = Volatile.Read(ref queuedAt);
                if (now - since < (long)StuckAfter.TotalMilliseconds ||
                    Interlocked.CompareExchange(ref queuedAt, now, since) != since) return false;
                LedgerRuntime.Report("Economy tick continuation was not run; queueing again.");
            }
            Volatile.Write(ref queuedAt, now);
            var submitted = false;
            try
            {
                if (!VRageCore.HasValue || server.IsUnloading) return false;
                Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(OnEngineQueue);
                submitted = true;
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                EconomyTickHost.Report("enqueue", ex);
                return false;
            }
            finally { if (!submitted) Interlocked.Exchange(ref queued, 0); }
        }

        // Engine queue: hop onto this session's server scene. Still no ledger access.
        private void OnEngineQueue()
        {
            var moved = false;
            try
            {
                if (Disposed || server.IsUnloading) return;
                server.Scene.MoveToDCS().OnCompleted(OnServerScene);
                moved = true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { EconomyTickHost.Report("queue", ex); }
            finally { if (!moved) Interlocked.Exchange(ref queued, 0); }
        }

        // The only place the callback runs: on the server scene thread of a live, subscribed session.
        private void OnServerScene()
        {
            try
            {
                if (!Disposed && !server.IsUnloading && server.Scene.IsCurrentThreadDCS()) callback();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { EconomyTickHost.Report("callback", ex); }
            finally { Interlocked.Exchange(ref queued, 0); }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            timer.Dispose();
        }
    }
}
