using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Client.UI.HUD.Toolbar;
using Keen.VRage.Core;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Input;
using Keen.VRage.Input.EngineComponents;
using Keen.VRage.Library.Utils;
using Keen.VRage.UI.EngineComponents;
using Keen.VRage.UI.Screens;

namespace IndustrialFrontier.SE2.LedgerDriver;

/// <summary>
/// Ui "Input" (the PanelInput case): checks how the open mod panel routes input, read only. The HUD toolbar screen owns
/// an input context on a layer above the UI layer, and its next/previous-tile actions use the mouse wheel. The panel
/// must make the screen manager turn that context off while it is open (AllowsInputFromLowerScreens = false) and back
/// on when it closes. The probe reads the toolbar context's IsActive before the panel opens, while it is open and after
/// it closes. While the panel is open it also counts the input-thread callbacks the hotkey reader uses and reads the
/// panel's own input context, then closes the panel through the hotkey's own toggle path.
/// It does NOT prove what a physical wheel or key press does: the game reads the mouse and keyboard through DirectInput,
/// and a hidden window gets neither, so that still needs a visible run.
/// Observations: inputObserve, inputToolbar (before, open, closed), inputPanelToggle, inputPanelState, inputHotkeyClose,
/// inputDone or inputFailed, and inputDisposed.
/// </summary>
internal sealed class LedgerInputProbe(LedgerDriverConfig cfg, LedgerSessionState state) : ILedgerUiProbe
{
    public const int SettleTicks = 20;
    public const int ToolbarTicks = 40;
    public const int PanelTicks = 40;
    public const int UiTicks = 20;
    // Ticks to watch the input-thread callback count while the panel is open (500 ms each).
    public const int InputWatchTicks = 4;

    private enum Stage { Settle, Before, Open, AwaitOpen, WhileOpen, WatchInput, HotkeyClose, AwaitClosed, After, Finished }

    private readonly object gate = new();
    private Timer? timer;
    private int queued;
    private int disposed;
    private Stage stage = Stage.Settle;
    private int waited;
    private int matchedReads;
    private bool finished;
    private IScreenManager? screens;
    private Action<ScreenView>? onCreated;
    private InputDeviceManager? devices;
    private Action<InputDeviceManager>? onInput;
    private long inputCallbacks;
    private long inputAtOpen;
    private LedgerPanelScreen? panel;
    private int panelCreations;
    private Func<object?>? uiWork;
    private object? uiResult;
    private int uiState; // 0 idle, 1 posted, 2 done
    private readonly List<string> observed = [];

    public void Start()
    {
        lock (gate)
            if (timer is null && Volatile.Read(ref disposed) == 0)
            {
                cfg.WriteEvent("inputObserve", null, new Dictionary<string, object?> { ["ui"] = cfg.Ui, ["settleTicks"] = SettleTicks });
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
            if (finished || Volatile.Read(ref disposed) != 0) return;
            switch (stage)
            {
                case Stage.Settle:
                    if (screens is null && !Observe()) return;
                    if (++waited >= SettleTicks) Next(Stage.Before);
                    break;
                case Stage.Before:
                    AwaitToolbar("before", expectActive: true, Stage.Open);
                    break;
                case Stage.Open:
                    var toggled = LifecyclePlugin.TryToggleLedgerPanel();
                    cfg.WriteEvent("inputPanelToggle", toggled ? null : "PanelUnavailable", new Dictionary<string, object?> { ["accepted"] = toggled });
                    if (!toggled) FailLocked("PanelUnavailable", "open");
                    else Next(Stage.AwaitOpen);
                    break;
                case Stage.AwaitOpen:
                    AwaitPanel(open: true);
                    break;
                case Stage.WhileOpen:
                    AwaitToolbar("open", expectActive: false, Stage.WatchInput);
                    break;
                case Stage.WatchInput:
                    if (waited == 0) inputAtOpen = Interlocked.Read(ref inputCallbacks);
                    if (++waited > InputWatchTicks) Next(Stage.HotkeyClose);
                    break;
                case Stage.HotkeyClose:
                    HotkeyClose();
                    break;
                case Stage.AwaitClosed:
                    AwaitPanel(open: false);
                    break;
                case Stage.After:
                    AwaitToolbar("closed", expectActive: true, Stage.Finished);
                    break;
            }
        }
    }

    private void Next(Stage next)
    {
        waited = 0;
        stage = next;
        if (next == Stage.Finished) Done();
    }

    private bool Observe()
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
        // The same input-thread callback the panel hotkey reads the keyboard in (LedgerPanel.EnsureInput).
        devices = Singleton<VRageCore>.Instance.Engine?.Get<InputEngineComponent>()?.DeviceManager;
        if (devices is not null)
        {
            onInput = _ => Interlocked.Increment(ref inputCallbacks);
            devices.OnBeforeProcessInput += onInput;
        }
        return true;
    }

    // Polls the toolbar context until it has the expected state, then records it. The toolbar can appear a little
    // after the world loads, and the screen manager updates contexts when a screen transition ends.
    private void AwaitToolbar(string when, bool expectActive, Stage next)
    {
        if (uiState == 0)
        {
            var screen = Volatile.Read(ref panel);
            Post(() => ReadToolbar(screen));
            return;
        }
        if (uiState == 1)
        {
            if (++waited > ToolbarTicks + UiTicks) FailLocked("UiThreadTimeout", when);
            return;
        }
        if (TakeUiResult() is not Dictionary<string, object?> result)
        {
            FailLocked("ToolbarReadFailed", when);
            return;
        }
        var matched = result.GetValueOrDefault("error") is null && result.GetValueOrDefault("toolbarActive") is bool active && active == expectActive;
        // The screen manager turns every context off while a screen transition runs, so "off while open" counts only
        // when two reads in a row, a tick apart, both see it off.
        matchedReads = matched ? matchedReads + 1 : 0;
        if (matched && !expectActive && matchedReads < 2) { ++waited; return; }
        if (!matched && ++waited <= ToolbarTicks) return;
        result["matchedReads"] = matchedReads;
        matchedReads = 0;
        result["when"] = when;
        result["expectedActive"] = expectActive;
        result["waitedTicks"] = waited;
        var error = matched ? null : result.GetValueOrDefault("error") as string ?? (expectActive ? "ToolbarInactive" : "ToolbarStillActive");
        cfg.WriteEvent("inputToolbar", error, result);
        if (error is not null)
        {
            FailLocked(error, when);
            return;
        }
        observed.Add(when);
        Next(next);
    }

    private void AwaitPanel(bool open)
    {
        var expected = open ? "Open" : "Closed";
        if (++waited > PanelTicks)
        {
            // The hotkey toggle only queues the close; on the UI thread it is skipped when a text box has focus.
            FailLocked(open ? "PanelStateTimeout" : "HotkeyCloseNotApplied", expected);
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
        cfg.WriteEvent("inputPanelState", null, new Dictionary<string, object?>
        {
            ["state"] = result.Item1,
            ["disposed"] = result.Item2,
            ["panelCreations"] = Volatile.Read(ref panelCreations)
        });
        Next(open ? Stage.WhileOpen : Stage.After);
    }

    // Records that the hotkey reader still runs and the panel's own context is active, then closes the panel through
    // the toggle the hotkey calls once it has read the chord (the text-box focus check included).
    private void HotkeyClose()
    {
        if (uiState == 0)
        {
            var screen = Volatile.Read(ref panel);
            Post(() => PanelContext(screen));
            waited = 0;
            return;
        }
        if (uiState == 1)
        {
            if (++waited > UiTicks) FailLocked("UiThreadTimeout", "hotkeyClose");
            return;
        }
        var result = TakeUiResult() as Dictionary<string, object?> ?? new Dictionary<string, object?> { ["error"] = "PanelContextReadFailed" };
        var callbacks = Interlocked.Read(ref inputCallbacks) - inputAtOpen;
        result["inputCallbacksWhileOpen"] = callbacks;
        result["probeInputHooked"] = devices is not null;
        var error = result.GetValueOrDefault("error") as string;
        if (error is null && result.GetValueOrDefault("panelContextActive") is not true) error = "PanelContextInactive";
        if (error is null && (devices is null || callbacks <= 0)) error = "NoInputCallbacksWhileOpen";
        bool toggled = false;
        if (error is null)
        {
            toggled = LifecyclePlugin.TryToggleLedgerPanelAsHotkey();
            if (!toggled) error = "HotkeyToggleUnavailable";
        }
        result["route"] = "hotkeyToggle";
        result["accepted"] = toggled;
        cfg.WriteEvent("inputHotkeyClose", error, result);
        if (error is not null) FailLocked(error, "hotkeyClose");
        else Next(Stage.AwaitClosed);
    }

    // ---- UI thread (Avalonia) ----

    // Every ScreenView under the main top level. The toolbar screen is the one whose root view model is the HUD
    // toolbar host; its InputContext is the toolbar's.
    private static IEnumerable<ScreenView> AllScreens()
    {
        Visual? root = Application.Current?.ApplicationLifetime switch
        {
            ISingleViewApplicationLifetime single => single.MainView,
            IClassicDesktopStyleApplicationLifetime desktop => desktop.MainWindow,
            _ => null
        };
        var top = root is null ? null : TopLevel.GetTopLevel(root);
        return top is null ? [] : top.GetVisualDescendants().OfType<ScreenView>();
    }

    private static Dictionary<string, object?> ReadToolbar(LedgerPanelScreen? screen)
    {
        var result = new Dictionary<string, object?>();
        var hosts = AllScreens().Where(s => s.DataContext is ToolbarHostScreenViewModel).ToArray();
        result["toolbarScreens"] = hosts.Length;
        result["panelState"] = screen is null ? null : SafeState(screen);
        if (hosts.Length != 1) return Error(result, hosts.Length == 0 ? "ToolbarScreenMissing" : "ToolbarScreenAmbiguous");
        var context = ((ToolbarHostScreenViewModel)hosts[0].DataContext!).InputContext;
        if (context is null) return Error(result, "ToolbarContextMissing");
        result["toolbarActive"] = context.IsActive;
        result["toolbarLayer"] = context.Layer;
        result["toolbarScreenState"] = SafeState(hosts[0]);
        return result;
    }

    private static Dictionary<string, object?> PanelContext(LedgerPanelScreen? screen)
    {
        var result = new Dictionary<string, object?>();
        if (screen is null || SafeState(screen) != "Open") return Error(result, "ScreenNotOpen");
        if (screen.DataContext is not ScreenViewModel model) return Error(result, "NoViewModel");
        result["panelContextActive"] = model.InputContext?.IsActive;
        return result;
    }

    private static Dictionary<string, object?> Error(Dictionary<string, object?> result, string error)
    {
        result["error"] = error;
        return result;
    }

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
        cfg.WriteEvent("inputDone", null, Summary());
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
        cfg.WriteEvent("inputFailed", errorType, detail);
    }

    private Dictionary<string, object?> Summary() => new()
    {
        ["ui"] = cfg.Ui,
        ["observed"] = observed.ToArray(),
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
            if (devices is not null && onInput is not null) devices.OnBeforeProcessInput -= onInput;
            var detail = Summary();
            detail["finished"] = finished;
            cfg.WriteEvent("inputDisposed", null, detail);
        }
    }
}
