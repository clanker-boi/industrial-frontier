using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using IndustrialFrontier.SE2.Plugin;
using Keen.VRage.Core;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.EngineComponents;
using Keen.VRage.UI.EngineComponents;
using Keen.VRage.UI.Screens;
using KeenTask = Keen.VRage.Library.Threading.Task;

namespace IndustrialFrontier.SE2.LedgerDriver;

/// <summary>
/// Ui "Visual" (the PanelVisual case): visual evidence of the mod panel, read-only. It opens the panel through the
/// plugin's own toggle, selects each tab through its automation peer (as a click on the header would), and scrolls the
/// Diagnostics tab with real wheel events raised on a control inside it, so the tab's ScrollViewer and the panel's own
/// wheel handler see what a mouse wheel produces. At each named point it records the open tab's layout (every visible
/// button's label box, line count, trimming and scale, and the scroll offsets), takes one 1280x720 still of the game's
/// own render target into this run's appdata, and dumps the frame-history GIF (LedgerFrameHistory) and waits for the
/// engine to log it as written. It then closes the panel with its Close button. No ledger command, no save, no desktop.
/// Observations: visualObserve, visualPanelToggle, visualPanelState, visualPoint, visualFrame, visualGif, visualDone or
/// visualFailed, and visualDisposed.
/// </summary>
internal sealed class LedgerVisualProbe(LedgerDriverConfig cfg, LedgerSessionState state) : ILedgerUiProbe
{
    public const int SettleTicks = 20;
    public const int RenderTicks = 6;
    public const int UiTicks = 20;
    public const int PanelTicks = 40;
    public const int FrameTicks = 40;
    public const int GifTicks = 40;
    public const int WheelNotches = 3;
    public static readonly Keen.VRage.Library.Mathematics.Vector2I FrameSize = new(1280, 720);

    // The named points: which tab is open, and whether the point first scrolls that tab down by wheel.
    internal static readonly (string Point, string Tab, bool Scroll)[] Points =
    [
        ("ledger", "Ledger", false),
        ("exchange", "Exchange", false),
        ("diagnostics", "Diagnostics", false),
        ("diagnostics-scrolled", "Diagnostics", true),
        ("settings", "Settings", false)
    ];

    private enum Stage { Settle, Open, AwaitOpen, Act, Render, Measure, Frame, Gif, Close, AwaitClosed, Finished }

    private readonly object gate = new();
    private Timer? timer;
    private int queued;
    private int disposed;
    private Stage stage = Stage.Settle;
    private int waited;
    private int point = -1;
    private bool finished;
    private IScreenManager? screens;
    private Action<ScreenView>? onCreated;
    private LedgerPanelScreen? panel;
    private int panelCreations;
    private Func<object?>? uiWork;
    private object? uiResult;
    private int uiState; // 0 idle, 1 posted, 2 done
    private (FileHandleWritable Handle, KeenTask Task, long LastLength)? frame;
    private string? gifFile;
    private readonly List<string> pointsDone = [];
    private readonly List<string> gifsWritten = [];

    public void Start()
    {
        lock (gate)
            if (timer is null && Volatile.Read(ref disposed) == 0)
            {
                cfg.WriteEvent("visualObserve", null, new Dictionary<string, object?>
                {
                    ["ui"] = cfg.Ui,
                    ["points"] = Points.Select(p => p.Point).ToArray(),
                    ["settleTicks"] = SettleTicks,
                    ["renderTicks"] = RenderTicks
                });
                timer = new Timer(_ => Queue(), null, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));
            }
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
                try { if (Volatile.Read(ref disposed) == 0) Tick(); }
                catch (Exception ex) { Fail(ex.GetType().Name, "tick"); }
                finally { Interlocked.Exchange(ref queued, 0); }
            });
            submitted = true;
        }
        catch (Exception ex) { Fail(ex.GetType().Name, "dispatch"); }
        finally { if (!submitted) Interlocked.Exchange(ref queued, 0); }
    }

    // Engine update queue.
    private void Tick()
    {
        lock (gate)
        {
            if (finished) return;
            switch (stage)
            {
                case Stage.Settle:
                    if (screens is null && !ObserveScreens()) return;
                    // The ring needs a few seconds of frames before the first dump.
                    if (LedgerFrameHistory.Active?.Enabled != true) { waited = 0; return; }
                    if (++waited >= SettleTicks) Next(Stage.Open);
                    break;
                case Stage.Open:
                    var toggled = LifecyclePlugin.TryToggleLedgerPanel();
                    cfg.WriteEvent("visualPanelToggle", toggled ? null : "PanelUnavailable", new Dictionary<string, object?> { ["accepted"] = toggled });
                    if (!toggled) FailLocked("PanelUnavailable", "open");
                    else Next(Stage.AwaitOpen);
                    break;
                case Stage.AwaitOpen:
                    AwaitPanel(open: true);
                    break;
                case Stage.Act:
                    Act();
                    break;
                case Stage.Render:
                    if (++waited >= RenderTicks) Next(Stage.Measure);
                    break;
                case Stage.Measure:
                    Measure();
                    break;
                case Stage.Frame:
                    PollFrame();
                    break;
                case Stage.Gif:
                    PollGif();
                    break;
                case Stage.Close:
                    Close();
                    break;
                case Stage.AwaitClosed:
                    AwaitPanel(open: false);
                    break;
            }
        }
    }

    private void Next(Stage next)
    {
        waited = 0;
        stage = next;
    }

    private bool ObserveScreens()
    {
        screens = EngineComponent.TryGet<UIEngineComponent>()?.ScreenManager;
        if (screens is null) return false;
        onCreated = view =>
        {
            if (view is not LedgerPanelScreen screen) return;
            Volatile.Write(ref panel, screen);
            Interlocked.Increment(ref panelCreations);
        };
        screens.OnScreenCreated += onCreated;
        return true;
    }

    private void AwaitPanel(bool open)
    {
        var expected = open ? "Open" : "Closed";
        if (++waited > PanelTicks)
        {
            FailLocked("PanelStateTimeout", expected);
            return;
        }
        if (uiState == 0)
        {
            var screen = Volatile.Read(ref panel);
            if (screen is not null) Post(() => (SafeState(screen), screen.WasDisposed));
            return;
        }
        if (uiState != 2) return;
        if (TakeUiResult() is not ValueTuple<string?, bool> result || result.Item1 != expected || result.Item2 == open) return;
        cfg.WriteEvent("visualPanelState", null, new Dictionary<string, object?>
        {
            ["state"] = result.Item1,
            ["disposed"] = result.Item2,
            ["panelCreations"] = Volatile.Read(ref panelCreations)
        });
        if (open)
        {
            point = 0;
            Next(Stage.Act);
        }
        else Done();
    }

    // ---- one point: act (select the tab, or wheel), render, measure, still, GIF ----

    private void Act()
    {
        if (uiState == 0)
        {
            var screen = Volatile.Read(ref panel);
            var (_, tab, scroll) = Points[point];
            Post(() => scroll ? Wheel(screen, tab) : Select(screen, tab));
            waited = 0;
            return;
        }
        if (uiState == 1)
        {
            if (++waited > UiTicks) FailLocked("UiThreadTimeout", Points[point].Point);
            return;
        }
        if (TakeUiResult() is not Dictionary<string, object?> result)
        {
            FailLocked("UiActionFailed", Points[point].Point);
            return;
        }
        result["point"] = Points[point].Point;
        var error = result.GetValueOrDefault("error") as string;
        cfg.WriteEvent(Points[point].Scroll ? "visualScroll" : "visualTab", error, result);
        if (error is not null) FailLocked(error, Points[point].Point);
        else Next(Stage.Render);
    }

    private void Measure()
    {
        if (uiState == 0)
        {
            var screen = Volatile.Read(ref panel);
            Post(() => Layout(screen));
            waited = 0;
            return;
        }
        if (uiState == 1)
        {
            if (++waited > UiTicks) FailLocked("UiThreadTimeout", Points[point].Point);
            return;
        }
        if (TakeUiResult() is not Dictionary<string, object?> layout)
        {
            FailLocked("LayoutFailed", Points[point].Point);
            return;
        }
        layout["point"] = Points[point].Point;
        layout["expectedTab"] = Points[point].Tab;
        cfg.WriteEvent("visualPoint", layout.GetValueOrDefault("error") as string, layout);
        if (layout.GetValueOrDefault("error") is string error)
        {
            FailLocked(error, Points[point].Point);
            return;
        }
        RequestFrame();
    }

    private void RequestFrame()
    {
        var render = EngineComponent.TryGet<RenderEngineComponent>();
        if (render is null)
        {
            FailLocked("NoRenderEngine", Points[point].Point);
            return;
        }
        var handle = new FileHandleWritable(RootPath.AppData, "ui/visual-" + Points[point].Point + ".png");
        handle.CreateDirectories();
        frame = (handle, render.RenderContracts.GetMainTarget().TakeScreenshotAsync(handle, FrameSize), -1);
        Next(Stage.Frame);
    }

    private void PollFrame()
    {
        var (handle, task, lastLength) = frame!.Value;
        var name = Points[point].Point;
        if (++waited > FrameTicks)
        {
            FailLocked("FrameTimeout", name);
            return;
        }
        if (!task.IsCompleted) return;
        if (lastLength == -1)
        {
            try { task.GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                FailLocked(ex.GetType().Name, name);
                return;
            }
        }
        if (!handle.Exists())
        {
            frame = (handle, task, 0);
            return;
        }
        byte[] bytes;
        using (var stream = handle.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
        }
        var stats = LedgerPngStats.TryCompute(bytes, out var reason);
        if (stats is null && bytes.LongLength != lastLength)
        {
            frame = (handle, task, bytes.LongLength); // still being written: retry next tick
            return;
        }
        frame = null;
        cfg.WriteEvent("visualFrame", stats is null ? reason : null, new Dictionary<string, object?>
        {
            ["point"] = name,
            ["file"] = "ui/visual-" + name + ".png",
            ["bytes"] = bytes.LongLength,
            ["width"] = stats?.Width,
            ["height"] = stats?.Height,
            ["maxLuma"] = stats?.MaxLuma,
            ["variance"] = stats?.Variance
        });
        var recorder = LedgerFrameHistory.Active;
        gifFile = recorder?.Request(name);
        if (gifFile is null)
        {
            FailLocked("GifNotRequested", name);
            return;
        }
        Next(Stage.Gif);
    }

    private void PollGif()
    {
        var name = Points[point].Point;
        var recorder = LedgerFrameHistory.Active;
        if (recorder is null)
        {
            FailLocked("NoFrameHistory", name);
            return;
        }
        var result = recorder.Poll(gifFile!, out var wrote);
        if (result == LedgerFrameHistory.GifState.Pending)
        {
            if (++waited > GifTicks) FailLocked("GifTimeout", name);
            return;
        }
        var error = result == LedgerFrameHistory.GifState.Written ? null : "Gif" + result;
        cfg.WriteEvent("visualGif", error, new Dictionary<string, object?>
        {
            ["point"] = name,
            ["file"] = "Temp/" + LedgerFrameHistory.FolderName + "/" + gifFile,
            ["state"] = result.ToString(),
            ["logLine"] = wrote,
            ["waitedTicks"] = waited
        });
        if (error is not null)
        {
            FailLocked(error, name);
            return;
        }
        gifsWritten.Add(gifFile!);
        pointsDone.Add(name);
        if (++point < Points.Length) Next(Stage.Act);
        else Next(Stage.Close);
    }

    private void Close()
    {
        if (uiState == 0)
        {
            var screen = Volatile.Read(ref panel);
            Post(() => PressClose(screen));
            waited = 0;
            return;
        }
        if (uiState == 1)
        {
            if (++waited > UiTicks) FailLocked("UiThreadTimeout", "close");
            return;
        }
        var error = TakeUiResult() as string;
        cfg.WriteEvent("visualClose", error, new Dictionary<string, object?> { ["button"] = LedgerPanelView.CloseName, ["route"] = "automationPeer" });
        if (error is not null) FailLocked(error, "close");
        else Next(Stage.AwaitClosed);
    }

    // ---- UI thread (Avalonia) ----

    private static TabControl? Tabs(LedgerPanelScreen? screen) => screen?.GetLogicalDescendants().OfType<TabControl>().FirstOrDefault();

    private static string? Header(TabItem item) => item.Header as string ?? (item.Header as TextBlock)?.Text;

    private static ScrollViewer? OpenScroller(TabControl tabs) => (tabs.SelectedItem as TabItem)?.Content as ScrollViewer;

    private static Dictionary<string, object?> Select(LedgerPanelScreen? screen, string tab)
    {
        var result = new Dictionary<string, object?> { ["tab"] = tab, ["route"] = "automationPeer" };
        if (screen is null || SafeState(screen) != "Open") return Error(result, "ScreenNotOpen");
        var tabs = Tabs(screen);
        var item = tabs?.Items.OfType<TabItem>().FirstOrDefault(i => Header(i) == tab);
        if (tabs is null || item is null) return Error(result, "TabMissing");
        result["selectedBefore"] = (tabs.SelectedItem as TabItem) is { } before ? Header(before) : null;
        var select = ControlAutomationPeer.CreatePeerForElement(item).GetProvider<ISelectionItemProvider>();
        if (select is null) return Error(result, "NoSelectionProvider");
        select.Select();
        result["selectedAfter"] = (tabs.SelectedItem as TabItem) is { } after ? Header(after) : null;
        return (string?)result["selectedAfter"] == tab ? result : Error(result, "TabNotSelected");
    }

    // Raises WheelNotches wheel events (one notch down each) on the first visible control inside the open tab, the
    // way the input system would deliver them under the pointer: tunnel from the top level, then bubble.
    private static Dictionary<string, object?> Wheel(LedgerPanelScreen? screen, string tab)
    {
        var result = new Dictionary<string, object?> { ["tab"] = tab, ["route"] = "pointerWheelEvent", ["notches"] = WheelNotches };
        if (screen is null || SafeState(screen) != "Open") return Error(result, "ScreenNotOpen");
        var tabs = Tabs(screen);
        if (tabs?.SelectedItem is not TabItem selected || Header(selected) != tab) return Error(result, "TabNotOpen");
        var scroller = OpenScroller(tabs);
        if (scroller?.Content is not Control content) return Error(result, "NoScrollViewer");
        var target = (content as Panel)?.Children.FirstOrDefault(c => c.IsEffectivelyVisible) ?? content;
        var top = TopLevel.GetTopLevel(screen) as Visual ?? screen;
        var at = target.TranslatePoint(new Point(4, 4), top) ?? default;
        var pointer = new Pointer(0x1F00, PointerType.Mouse, true);
        var offsets = new List<double> { Round(scroller.Offset.Y) };
        var handled = new List<bool>();
        for (var notch = 0; notch < WheelNotches; notch++)
        {
            var args = new PointerWheelEventArgs(target, pointer, top, at, (ulong)Environment.TickCount64,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None, new Vector(0, -1));
            target.RaiseEvent(args);
            handled.Add(args.Handled);
            offsets.Add(Round(scroller.Offset.Y));
        }
        result["target"] = target.GetType().Name + (string.IsNullOrEmpty(target.Name) ? "" : ":" + target.Name);
        result["offsets"] = offsets;
        result["handled"] = handled;
        result["extentHeight"] = Round(scroller.Extent.Height);
        result["viewportHeight"] = Round(scroller.Viewport.Height);
        result["moved"] = offsets[^1] > offsets[0];
        return result;
    }

    private static Dictionary<string, object?> Layout(LedgerPanelScreen? screen)
    {
        var result = new Dictionary<string, object?>();
        if (screen is null || SafeState(screen) != "Open") return Error(result, "ScreenNotOpen");
        var tabs = Tabs(screen);
        if (tabs is null) return Error(result, "TabMissing");
        var scroller = OpenScroller(tabs);
        result["openTab"] = (tabs.SelectedItem as TabItem) is { } open ? Header(open) : null;
        result["tabs"] = tabs.Items.OfType<TabItem>().Select(item => Text(item.Header as TextBlock, item, Header(item))).ToArray();
        if (scroller is not null)
            result["scroll"] = new Dictionary<string, object?>
            {
                ["offsetY"] = Round(scroller.Offset.Y),
                ["extentHeight"] = Round(scroller.Extent.Height),
                ["viewportHeight"] = Round(scroller.Viewport.Height),
                ["scrollable"] = scroller.Extent.Height > scroller.Viewport.Height + 0.5
            };
        // Distinct: the logical walk can reach a button twice. Only buttons inside the open tab's scroll area get
        // inViewport; the footer Close button is outside it and always visible.
        result["buttons"] = screen.GetLogicalDescendants().OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && TopLevel.GetTopLevel(b) is not null && b.Bounds.Width > 0)
            .Distinct()
            .Select(b =>
            {
                var text = b.Content as TextBlock ?? b.GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault();
                var metrics = Text(text, b, text?.Text);
                metrics["name"] = b.Name;
                metrics["enabled"] = b.IsEffectivelyEnabled;
                metrics["buttonWidth"] = Round(b.Bounds.Width);
                metrics["buttonHeight"] = Round(b.Bounds.Height);
                var inScrollArea = scroller is not null && scroller.IsVisualAncestorOf(b);
                metrics["inScrollArea"] = inScrollArea;
                if (inScrollArea && b.TranslatePoint(default, scroller!) is { } inScroller)
                    metrics["inViewport"] = inScroller.Y >= -0.5 && inScroller.Y + b.Bounds.Height <= scroller!.Viewport.Height + 0.5;
                return metrics;
            }).ToArray();
        // Exchange tab (R01 N2b): its read-only reason and whether the order editor is shown.
        if (screen.GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Name == "IfPanelExchangeAccess") is { } access)
            result["exchange"] = new Dictionary<string, object?>
            {
                ["accessVisible"] = access.IsEffectivelyVisible,
                ["accessText"] = access.Text,
                ["previewVisible"] = screen.GetLogicalDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible && b.Name is { } n && n.Contains("Exchange") && n.Contains("Preview")),
                ["editorFields"] = screen.GetLogicalDescendants().OfType<Control>().Where(c => c.Name is { } n && n.StartsWith("IfPanelExchange") && c.IsEffectivelyVisible).Select(c => c.Name).ToArray()
            };
        // The bug-report note (Diagnostics): its own size, its watermark's and the body text's, to compare.
        if (screen.GetLogicalDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == LedgerPanelView.NoteName) is { IsEffectivelyVisible: true } note)
        {
            var watermark = note.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Name == "PART_Watermark");
            var body = screen.GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Name == LedgerPanelView.ReportStatusName);
            result["note"] = new Dictionary<string, object?>
            {
                ["fontSize"] = Round(note.FontSize),
                ["watermarkFontSize"] = watermark is null ? null : Round(watermark.FontSize),
                ["bodyFontSize"] = body is null ? null : Round(body.FontSize)
            };
        }
        return result;
    }

    // A text block's laid-out lines, trimming, overflow of its own box, its box inside the owner, and its render scale
    // relative to the owner (the theme's downscale-only content box shrinks instead of clipping).
    private static Dictionary<string, object?> Text(TextBlock? text, Visual owner, string? label)
    {
        var metrics = new Dictionary<string, object?> { ["label"] = label };
        if (text is null) return metrics;
        var layout = text.TextLayout;
        var w = text.Bounds.Width;
        var h = text.Bounds.Height;
        metrics["lines"] = layout.TextLines.Count;
        metrics["trimmed"] = layout.TextLines.Any(l => l.HasCollapsed);
        metrics["textWidth"] = Round(layout.WidthIncludingTrailingWhitespace);
        metrics["boxWidth"] = Round(w);
        metrics["boxHeight"] = Round(h);
        metrics["overflow"] = layout.WidthIncludingTrailingWhitespace > w + 0.5 || layout.Height > h + 0.5;
        if (text.TransformToVisual(owner) is { } matrix)
        {
            var origin = matrix.Transform(default);
            var corner = matrix.Transform(new Point(w, h));
            metrics["scale"] = Math.Round(matrix.M11, 3);
            metrics["insideOwner"] = origin.X >= -0.5 && origin.Y >= -0.5 && corner.X <= owner.Bounds.Width + 0.5 &&
                corner.Y <= owner.Bounds.Height + 0.5;
        }
        return metrics;
    }

    private static string? PressClose(LedgerPanelScreen? screen)
    {
        if (screen is null || SafeState(screen) != "Open") return "ScreenNotOpen";
        var close = screen.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => b.Name == LedgerPanelView.CloseName);
        if (close is null) return "ButtonMissing";
        if (!close.IsEffectivelyVisible || !close.IsEffectivelyEnabled) return "ButtonNotInteractive";
        var invoke = ControlAutomationPeer.CreatePeerForElement(close).GetProvider<IInvokeProvider>();
        if (invoke is null) return "NoInvokeProvider";
        invoke.Invoke();
        return null;
    }

    private static Dictionary<string, object?> Error(Dictionary<string, object?> result, string error)
    {
        result["error"] = error;
        return result;
    }

    private static double Round(double value) => Math.Round(value, 1);

    private static string? SafeState(ScreenView view)
    {
        try { return view.State.ToString(); }
        catch (Exception ex) { return ex.GetType().Name; }
    }

    private void Post(Func<object?> work)
    {
        uiWork = work;
        uiState = 1;
        void Run()
        {
            object? result;
            try { result = work(); }
            catch (Exception ex) { result = new Dictionary<string, object?> { ["error"] = ex.GetType().Name }; }
            lock (gate)
            {
                if (!ReferenceEquals(uiWork, work)) return;
                uiResult = result;
                uiState = 2;
            }
        }
        if (Dispatcher.UIThread.CheckAccess()) Run();
        else Dispatcher.UIThread.Post(Run, DispatcherPriority.Background);
    }

    private object? TakeUiResult()
    {
        var result = uiResult;
        uiResult = null;
        uiWork = null;
        uiState = 0;
        return result;
    }

    // ---- bookkeeping ----

    private void Done()
    {
        finished = true;
        stage = Stage.Finished;
        cfg.WriteEvent("visualDone", null, Summary());
    }

    private void Fail(string errorType, string where)
    {
        lock (gate) FailLocked(errorType, where);
    }

    private void FailLocked(string errorType, string where)
    {
        if (finished) return;
        finished = true;
        stage = Stage.Finished;
        var detail = Summary();
        detail["stage"] = where;
        cfg.WriteEvent("visualFailed", errorType, detail);
    }

    private Dictionary<string, object?> Summary() => new()
    {
        ["ui"] = cfg.Ui,
        ["points"] = pointsDone.ToArray(),
        ["gifs"] = gifsWritten.ToArray(),
        ["panelCreations"] = Volatile.Read(ref panelCreations),
        ["mode"] = state.Mode.ToString(),
        ["revision"] = state.Capture().Revision
    };

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        Timer? stopping;
        lock (gate)
        {
            stopping = timer;
            timer = null;
        }
        stopping?.Dispose();
        lock (gate)
        {
            if (screens is not null && onCreated is not null) screens.OnScreenCreated -= onCreated;
            var detail = Summary();
            detail["finished"] = finished;
            cfg.WriteEvent("visualDisposed", null, detail);
        }
    }
}
