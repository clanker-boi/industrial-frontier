using System.Diagnostics;
using Avalonia.Threading;
using IndustrialFrontier.SE2.Plugin;
using Keen.VRage.Core;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Utils;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.EngineComponents;
using Keen.VRage.Render.Utils;
using Keen.VRage.UI.EngineComponents;
using Keen.VRage.UI.Screens;

namespace IndustrialFrontier.SE2.LedgerDriver;

/// <summary>One guarded retail probe. Registers read-only native stats recorders only after the first native save.</summary>
internal sealed class LedgerPerformanceProbe(LedgerDriverConfig cfg, LedgerSessionState ledger, Session server)
    : ILedgerUiProbe, IVRageStatsRecorder, IVRageRenderStatsRecorder
{
    private enum Stage { WaitForNativeSave, WaitForActive, SettleIdle, Idle, WaitForOpen, SettleOpen, Open, Done }
    private const int BufferSize = 5000;
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(90);

    private readonly object gate = new();
    private readonly object samplesGate = new();
    private readonly SampleBuffer updates = new();
    private readonly SampleBuffer presents = new();
    private readonly SampleBuffer renderWork = new();
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private Timer? timer;
    private StatsRecorderEngineComponent? recorder;
    private IScreenManager? screens;
    private LedgerPanelScreen? panel;
    private string? initialized;
    private Stage stage;
    private TimeSpan stageStarted;
    private DateTimeOffset windowStarted;
    private ulong firstFrame;
    private bool sampling;
    private long lastUpdateStamp;
    private int disposed;
    private int queued;
    private int uiQueued;
    private bool panelOpen;
    private bool succeeded;

    public bool IsRecording { get { lock (samplesGate) return sampling; } }

    public void Start()
    {
        cfg.WriteEvent("perfObserve", null, null);
        timer = new Timer(_ => Queue(), null, TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250));
    }

    private void Queue()
    {
        if (Volatile.Read(ref disposed) != 0 || Interlocked.CompareExchange(ref queued, 1, 0) != 0) return;
        var submitted = false;
        try
        {
            if (!VRageCore.HasValue) return;
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                lock (gate)
                {
                    try { if (Volatile.Read(ref disposed) == 0) Tick(); }
                    catch (Exception ex) { Fail(ex.GetType().Name); }
                    finally { Interlocked.Exchange(ref queued, 0); }
                }
            });
            submitted = true;
        }
        catch (Exception ex) { lock (gate) Fail(ex.GetType().Name); }
        finally { if (!submitted) Interlocked.Exchange(ref queued, 0); }
    }

    private void Tick()
    {
        if (stage == Stage.Done) return;
        if (elapsed.Elapsed > ProbeTimeout) { Fail("Timeout"); return; }
        switch (stage)
        {
            case Stage.WaitForNativeSave when cfg.NativeSaveSignalReady():
                StartAfterNativeSave();
                break;
            case Stage.WaitForActive when Volatile.Read(ref initialized) is { } result:
                if (result == "Active") Enter(Stage.SettleIdle);
                else Fail(result);
                break;
            case Stage.SettleIdle when SinceStage >= Settle:
                StartWindow(Stage.Idle);
                break;
            case Stage.Idle when SinceStage >= Window:
                if (!FinishWindow("idle")) break;
                if (!LifecyclePlugin.TryToggleLedgerPanel()) Fail("PanelToggleUnavailable");
                else Enter(Stage.WaitForOpen);
                break;
            case Stage.WaitForOpen:
                ObservePanel();
                if (Volatile.Read(ref panelOpen)) Enter(Stage.SettleOpen);
                break;
            case Stage.SettleOpen when SinceStage >= Settle:
                StartWindow(Stage.Open);
                break;
            case Stage.Open when SinceStage >= Window:
                if (!FinishWindow("open")) break;
                if (!LifecyclePlugin.TryToggleLedgerPanel()) { Fail("PanelCloseUnavailable"); break; }
                succeeded = true;
                ReleaseHooks();
                Enter(Stage.Done);
                cfg.WriteEvent("perfDone", null, null);
                break;
        }
    }

    private void StartAfterNativeSave()
    {
        if (ledger.Mode != LedgerSessionMode.Uninitialized) { Fail("ExpectedMissingLedger"); return; }
        recorder = EngineComponent.TryGet<StatsRecorderEngineComponent>();
        screens = EngineComponent.TryGet<UIEngineComponent>()?.ScreenManager;
        if (screens is null) { Fail("PublicScreenManagerUnavailable"); return; }
        recorder?.RegisterStatsRecorder(this);
        recorder?.RegisterRenderStatsRecorder(this);
        screens.OnScreenCreated += ScreenCreated;
        Enter(Stage.WaitForActive);
        server.Scene.MoveToDCS().OnCompleted(() =>
        {
            try
            {
                if (Volatile.Read(ref disposed) != 0) return;
                var worldId = Guid.NewGuid();
                var context = new LedgerCommandContext(LedgerCaller.AuthenticatedServer, ledger.SessionGeneration, ledger.Capture().Revision);
                var result = ledger.InitializeForWorld(context, worldId, LedgerDriverScript.Seed(worldId, fill: false));
                Volatile.Write(ref initialized, result.Accepted ? ledger.Mode.ToString() : result.Refusal.ToString());
            }
            catch (Exception ex) { Volatile.Write(ref initialized, ex.GetType().Name); }
        });
    }

    private TimeSpan SinceStage => elapsed.Elapsed - stageStarted;

    private void Enter(Stage next)
    {
        stageStarted = elapsed.Elapsed;
        stage = next;
    }

    private void ScreenCreated(ScreenView screen)
    {
        if (screen is LedgerPanelScreen ledgerScreen) Volatile.Write(ref panel, ledgerScreen);
    }

    private void ObservePanel()
    {
        var current = Volatile.Read(ref panel);
        if (current is null || Interlocked.CompareExchange(ref uiQueued, 1, 0) != 0) return;
        void Visit()
        {
            try { Volatile.Write(ref panelOpen, current.State.ToString() == "Open" && !current.WasDisposed); }
            finally { Interlocked.Exchange(ref uiQueued, 0); }
        }
        if (Dispatcher.UIThread.CheckAccess()) Visit();
        else Dispatcher.UIThread.Post(Visit, DispatcherPriority.Background);
    }

    private void StartWindow(Stage next)
    {
        var current = ledger.Capture();
        if (current.Mode != LedgerSessionMode.Active || current.Revision != 0) { Fail("UnexpectedLedgerState"); return; }
        if (next == Stage.Idle && Volatile.Read(ref panel) is not null) { Fail("PanelCreatedBeforeIdle"); return; }
        windowStarted = DateTimeOffset.UtcNow;
        firstFrame = Singleton<VRageCore>.Instance.FrameCounter;
        lock (samplesGate)
        {
            updates.Reset();
            presents.Reset();
            renderWork.Reset();
            lastUpdateStamp = 0;
            sampling = true;
        }
        Enter(next);
    }

    public void Record()
    {
        var now = Stopwatch.GetTimestamp();
        lock (samplesGate)
        {
            if (!sampling) return;
            if (lastUpdateStamp != 0) updates.Add(Stopwatch.GetElapsedTime(lastUpdateStamp, now).TotalMilliseconds);
            lastUpdateStamp = now;
        }
    }

    public void RecordRenderFrame(in RenderFrameStatistics.FrameStatistics frame)
    {
        lock (samplesGate)
        {
            if (!sampling) return;
            presents.Add(frame.PresentTimeDelta.TotalMilliseconds);
            renderWork.Add(frame.RenderThreadWorkDelta.TotalMilliseconds);
        }
    }

    private bool FinishWindow(string name)
    {
        var end = DateTimeOffset.UtcNow;
        var seconds = SinceStage.TotalSeconds;
        var frameDelta = Singleton<VRageCore>.Instance.FrameCounter - firstFrame;
        Dictionary<string, object?> updateStats, presentStats, workStats;
        bool complete;
        lock (samplesGate)
        {
            sampling = false;
            complete = frameDelta >= 10;
            updateStats = updates.Summary();
            presentStats = presents.Summary();
            workStats = renderWork.Summary();
        }
        cfg.WriteEvent("perfWindow", complete ? null : "IncompleteNativeSamples", new Dictionary<string, object?>
        {
            ["window"] = name,
            ["startUtc"] = windowStarted.ToString("O"),
            ["endUtc"] = end.ToString("O"),
            ["seconds"] = seconds,
            ["updateFrameDelta"] = frameDelta,
            ["updateFramesPerSecond"] = frameDelta / seconds,
            ["mode"] = ledger.Mode.ToString(),
            ["revision"] = ledger.Capture().Revision,
            ["panelOpen"] = Volatile.Read(ref panelOpen),
            ["updateMs"] = updateStats,
            ["presentMs"] = presentStats,
            ["renderWorkMs"] = workStats
        });
        if (!complete) Fail("IncompleteNativeSamples");
        return complete;
    }

    private void ReleaseHooks()
    {
        lock (samplesGate) sampling = false;
        if (recorder is not null)
        {
            recorder.UnregisterRenderStatsRecorder(this);
            recorder.UnregisterStatsRecorder(this);
            recorder = null;
        }
        if (screens is not null)
        {
            screens.OnScreenCreated -= ScreenCreated;
            screens = null;
        }
    }

    private void Fail(string reason)
    {
        if (stage == Stage.Done) return;
        var failedStage = stage.ToString();
        ReleaseHooks();
        Enter(Stage.Done);
        cfg.WriteEvent("perfFailed", reason, new Dictionary<string, object?> { ["stage"] = failedStage });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        timer?.Dispose();
        lock (gate)
        {
            ReleaseHooks();
            cfg.WriteEvent("perfDisposed", null, new Dictionary<string, object?> { ["succeeded"] = succeeded });
        }
    }

    private sealed class SampleBuffer
    {
        private readonly double[] samples = new double[BufferSize];
        private int count;
        private int dropped;

        public bool IsComplete => count >= 10 && dropped == 0;

        public void Reset() { count = 0; dropped = 0; }

        public void Add(double milliseconds)
        {
            if (milliseconds <= 0 || !double.IsFinite(milliseconds)) return;
            if (count == samples.Length) dropped++;
            else samples[count++] = milliseconds;
        }

        public Dictionary<string, object?> Summary()
        {
            Array.Sort(samples, 0, count);
            return new()
            {
                ["count"] = count,
                ["dropped"] = dropped,
                ["available"] = IsComplete,
                ["p50"] = IsComplete ? samples[(int)Math.Ceiling(count * 0.50) - 1] : null,
                ["p95"] = IsComplete ? samples[(int)Math.Ceiling(count * 0.95) - 1] : null,
                ["max"] = IsComplete ? samples[count - 1] : null
            };
        }
    }
}
