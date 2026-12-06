using System.Diagnostics;
using IndustrialFrontier.SE2.Plugin;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Utils;

namespace IndustrialFrontier.SE2.LedgerDriver;

// DEV/TEST ONLY (R01 N2a, the hidden EconomyTick lifecycle case). Never shipped, never linked into the contract tests.
// READ-ONLY: it issues no ledger command and touches no inventory, credits or entities. It samples the PRODUCT economy
// tick (LedgerSessionComponent's periodic driver) from the server scene thread. No Harmony, no patching, no reflection.
// Every observation goes to ledger-observations.jsonl, never the engine log.

/// <summary>
/// Every 2 s it queues ONE server-scene continuation (engine UpdateQueue, then Scene.MoveToDCS, as spike S3 did) and
/// records an economySample: FrameTime, the published ledger Tick and revision, the Exchange clock, and the product
/// driver's last result. Once FrameTime has advanced by the window (Fresh 200 s, Reload 140 s), or after a wall-time
/// cap, it reports economyDone; Fresh then requests the run-bound save. The runner judges the samples
/// (scripts/SE2.EconomyTick.ps1).
/// </summary>
internal sealed class LedgerEconomyProbe(LedgerDriverConfig cfg, LedgerSessionState state, Session server, Action done) : ILedgerUiProbe
{
    internal const long FreshWindowMilliseconds = 200_000;
    internal const long ReloadWindowMilliseconds = 140_000;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan WallCap = TimeSpan.FromSeconds(330);
    private const int MaxSamples = 200;

    private readonly Stopwatch wall = new();
    private readonly object gate = new();
    private Timer? timer;
    private int disposed;
    private int queued;
    private int finished;
    private int samples;
    private long firstFrameMs = -1;

    private long WindowMilliseconds => cfg.Economy == LedgerDriverConfig.EconomyFresh ? FreshWindowMilliseconds : ReloadWindowMilliseconds;

    public void Start()
    {
        cfg.WriteEvent("economyStart", null, new Dictionary<string, object?>
        {
            ["mode"] = cfg.Economy,
            ["windowMs"] = WindowMilliseconds,
            ["intervalMs"] = (long)Interval.TotalMilliseconds
        });
        wall.Start();
        timer = new Timer(_ => Queue(), null, Interval, Interval);
    }

    private void Queue()
    {
        if (Volatile.Read(ref disposed) != 0 || Volatile.Read(ref finished) != 0 ||
            Interlocked.CompareExchange(ref queued, 1, 0) != 0) return;
        var submitted = false;
        try
        {
            if (!VRageCore.HasValue) return;
            var queuedAtMs = wall.ElapsedMilliseconds;
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                try
                {
                    server.Scene.MoveToDCS().OnCompleted(() =>
                    {
                        try { lock (gate) Sample(queuedAtMs); }
                        catch (Exception ex) { Fail("sample", ex); }
                        finally { Interlocked.Exchange(ref queued, 0); }
                    });
                }
                catch (Exception ex)
                {
                    Fail("queue", ex);
                    Interlocked.Exchange(ref queued, 0);
                }
            });
            submitted = true;
        }
        catch (Exception ex) { Fail("enqueue", ex); }
        finally { if (!submitted) Interlocked.Exchange(ref queued, 0); }
    }

    /// <summary>Server scene thread, under gate. Reads only.</summary>
    private void Sample(long queuedAtMs)
    {
        if (Volatile.Read(ref disposed) != 0 || Volatile.Read(ref finished) != 0) return;
        if (!server.Scene.IsCurrentThreadDCS()) { Finish("economyFailed", "NotOnServerSceneThread"); return; }
        if (server.IsUnloading) { Finish("economyFailed", "SessionUnloading"); return; }
        samples++;
        var time = server.TryGet<IGameTime>();
        long? frameMs = time is null ? null : time.FrameTime.Ticks / TimeSpan.TicksPerMillisecond;
        var snapshot = state.Capture();
        var ledger = snapshot.Ledger;
        var component = server.SessionComponents.TryGet<LedgerSessionComponent>();
        var last = component?.LastEconomyTick;
        cfg.WriteEvent("economySample", null, new Dictionary<string, object?>
        {
            ["sample"] = samples,
            ["wallMs"] = wall.ElapsedMilliseconds,
            ["queueToSceneMs"] = wall.ElapsedMilliseconds - queuedAtMs,
            ["frameTimeMs"] = frameMs,
            ["mode"] = snapshot.Mode.ToString(),
            ["revision"] = snapshot.Revision,
            ["tick"] = ledger?.State.Tick,
            ["exchange"] = ledger?.Exchange is not null,
            ["exchangePaused"] = ledger?.Exchange?.Paused,
            ["periodMs"] = ledger?.Exchange?.Clock.PeriodMilliseconds,
            ["maxCatchUpTicks"] = ledger?.Exchange?.Clock.MaxCatchUpTicks,
            ["commandsPaused"] = LedgerRuntime.CommandsPaused,
            ["driverRunning"] = component?.EconomyDriver is not null,
            ["lastOutcome"] = last?.Outcome.ToString(),
            ["lastRefusal"] = last?.Refusal.ToString(),
            ["lastLedgerRefusal"] = last?.LedgerRefusal.ToString(),
            ["lastTicksApplied"] = last?.TicksApplied,
            ["lastTicksSkipped"] = last?.TicksSkipped,
            ["lastTickBefore"] = last?.TickBefore,
            ["lastTickAfter"] = last?.TickAfter,
            ["lastElapsedMs"] = last?.ElapsedMilliseconds,
            ["lastNextDueAt"] = last?.NextDueAt,
            ["lastClockBehindLedger"] = last?.ClockBehindLedger,
            ["lastError"] = last?.Error
        });
        if (frameMs is { } now && firstFrameMs < 0) firstFrameMs = now;
        var advanced = frameMs is { } current && firstFrameMs >= 0 ? current - firstFrameMs : 0;
        var timedOut = wall.Elapsed > WallCap;
        if (advanced >= WindowMilliseconds || timedOut || samples >= MaxSamples)
        {
            cfg.WriteEvent("economyDone", null, new Dictionary<string, object?>
            {
                ["mode"] = cfg.Economy,
                ["samples"] = samples,
                ["frameAdvanceMs"] = advanced,
                ["timedOut"] = timedOut,
                ["revision"] = snapshot.Revision,
                ["tick"] = ledger?.State.Tick
            });
            Finish(null, null);
            done();
        }
    }

    private void Finish(string? phase, string? error)
    {
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        timer?.Dispose();
        if (phase is not null) cfg.WriteEvent(phase, error);
    }

    private void Fail(string where, Exception ex)
    {
        cfg.WriteEvent("economyProbeError", ex.GetType().Name, new Dictionary<string, object?> { ["where"] = where });
        Finish("economyFailed", ex.GetType().Name);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        timer?.Dispose();
    }
}
