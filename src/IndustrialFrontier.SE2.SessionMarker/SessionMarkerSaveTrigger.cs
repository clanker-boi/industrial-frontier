using System.Diagnostics;
using IndustrialFrontier.SE2.Playtest;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Utils;

namespace IndustrialFrontier.SE2.SessionMarker;

/// <summary>
/// Saving launch only (run A): one disposable save of the loaded server session to
/// IF-R00-&lt;RunId&gt; in the private appData, with no UI driving. Reuses the EDGE-003 Cycle
/// driver's <see cref="DisposableSave"/> entry (linked source, unchanged) and its acceptance
/// rule: Success plus existence on the server scene thread, retried only while another save
/// is in progress. Observations: saveRequested, then exactly one of saveCompleted/saveFailed.
/// </summary>
internal sealed class SessionMarkerSaveTrigger : IDisposable
{
    internal static readonly TimeSpan Settle = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan RetrySpacing = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan Deadline = TimeSpan.FromSeconds(90);
    internal const int MaxAttempts = 5;

    internal delegate void Scheduler(string saveName, Action<DisposableSave.Outcome> completed);
    // Observation sink, so the ledger driver can link this file without the marker config.
    internal delegate void EventWriter(string phase, string? errorType, IReadOnlyDictionary<string, object?>? detail);

    private readonly EventWriter writeEvent;
    private readonly string saveName;
    private readonly Scheduler schedule;
    private readonly Func<TimeSpan> now;
    private readonly Timer? timer;
    private DisposableSave.Outcome? outcome;
    private TimeSpan lastRequest = TimeSpan.MinValue / 2;
    private int attempts;
    private int pending;
    private int queued;
    private int finished;

    internal SessionMarkerSaveTrigger(EventWriter writeEvent, string saveName, Scheduler schedule, Func<TimeSpan> now,
        bool startTimer)
    {
        this.writeEvent = writeEvent;
        this.saveName = saveName;
        this.schedule = schedule;
        this.now = now;
        if (startTimer) timer = new Timer(_ => QueueStep(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    /// <summary>Started from the server session's OnSessionLoaded; the session is the save target.</summary>
    public static SessionMarkerSaveTrigger Start(EventWriter writeEvent, string saveName, Session server)
    {
        var clock = Stopwatch.StartNew();
        return new SessionMarkerSaveTrigger(writeEvent, saveName,
            (name, completed) => DisposableSave.Schedule(server, name, completed), () => clock.Elapsed, startTimer: true);
    }

    public bool Finished => Volatile.Read(ref finished) != 0;

    // Same marshalling as the Cycle driver: the step runs on the engine update queue, and
    // DisposableSave moves to the server scene thread itself.
    private void QueueStep()
    {
        if (Finished || Interlocked.CompareExchange(ref queued, 1, 0) != 0) return;
        var submitted = false;
        try
        {
            if (!VRageCore.HasValue) return;
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                try { Step(); }
                catch (Exception ex) { Fail(ex.GetType().Name); }
                finally { Interlocked.Exchange(ref queued, 0); }
            });
            submitted = true;
        }
        catch (Exception ex) { Fail(ex.GetType().Name); }
        finally
        {
            if (!submitted) Interlocked.Exchange(ref queued, 0);
        }
    }

    /// <summary>One serial step. Returns true once a terminal observation has been written.</summary>
    internal bool Step()
    {
        if (Finished) return true;
        var elapsed = now();
        if (elapsed >= Deadline) { Fail(nameof(TimeoutException)); return true; }
        if (Volatile.Read(ref pending) != 0) return false;
        var done = Volatile.Read(ref outcome);
        if (done is not null)
        {
            if (done.Failure is null && done.Result == "Success" && done.Exists == true && done.OnServerSceneThread)
            {
                Complete("saveCompleted", null, done);
                return true;
            }
            if (done.Failure is not null || done.Result != "FailureSaveInProgress" || attempts >= MaxAttempts)
            {
                Complete("saveFailed", done.Failure ?? "SaveResult" + (done.Result ?? "Unknown"), done);
                return true;
            }
            Volatile.Write(ref outcome, null);
        }
        if (elapsed < Settle || elapsed - lastRequest < RetrySpacing) return false;
        lastRequest = elapsed;
        if (attempts++ == 0)
            writeEvent("saveRequested", null, new Dictionary<string, object?> { ["saveName"] = saveName });
        Volatile.Write(ref pending, 1);
        try
        {
            schedule(saveName, result =>
            {
                Volatile.Write(ref outcome, result);
                Volatile.Write(ref pending, 0);
            });
        }
        catch (Exception ex)
        {
            Volatile.Write(ref pending, 0);
            Fail(ex.GetType().Name);
            return true;
        }
        return false;
    }

    private void Fail(string errorType) => Complete("saveFailed", errorType, null);

    private void Complete(string phase, string? errorType, DisposableSave.Outcome? done)
    {
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        try { timer?.Dispose(); } catch (Exception) { }
        writeEvent(phase, errorType, new Dictionary<string, object?>
        {
            ["saveName"] = saveName,
            ["attempts"] = attempts,
            ["result"] = done?.Result,
            ["exists"] = done?.Exists,
            ["onServerSceneThread"] = done?.OnServerSceneThread,
            ["threadName"] = done?.ThreadName,
            ["seconds"] = done?.Seconds
        });
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref finished, 1);
        try { timer?.Dispose(); } catch (Exception) { }
    }
}
