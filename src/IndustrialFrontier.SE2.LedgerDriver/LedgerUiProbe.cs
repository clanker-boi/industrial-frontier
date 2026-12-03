using System.Text.Json;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using IndustrialFrontier.SE2.Plugin;
using Keen.VRage.Core;
using Keen.VRage.Core.DebugMenu;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.EngineComponents;
using Keen.VRage.UI.EngineComponents;
using Keen.VRage.UI.Screens;
using KeenTask = Keen.VRage.Library.Threading.Task;

namespace IndustrialFrontier.SE2.LedgerDriver;

/// <summary>
/// EDGE-017 (i), retail only (never linked into the contract tests). Test-only probe of the real
/// Debug Menu UI, using supported public engine and Avalonia API only: no Harmony, no reflection
/// writes, no window, focus or input. It captures the game's OWN render output in-process
/// (MainRenderTarget.TakeScreenshotAsync, downsampled) into the isolated appdata "ui/" folder,
/// asks the engine's IDebugMenu to open (ToggleView), selects the plugin's tab (SelectTab), dumps
/// the captured Debug Menu screen's Avalonia logical tree, and presses the plugin's buttons only
/// through their Avalonia automation peers (IInvokeProvider, the same Click path a mouse uses).
/// Buttons are pressed ONLY while the engine reports the menu open: the retail developer-mode gate
/// (dev key chord plus confirmation dialog) decides that, and this probe never bypasses it. When the
/// gate keeps the menu closed the probe records the frames and tree it has and fails with
/// DeveloperModeGate. One step per 500 ms engine-queue tick. Observations: uiObserve, uiFrame,
/// uiScreen, uiMenu, uiTree, uiInvoke, uiLedger, uiDone or uiFailed, and uiDisposed.
/// </summary>
internal sealed class LedgerUiProbe(LedgerDriverConfig cfg, LedgerSessionState state) : ILedgerUiProbe
{
    public const int SettleTicks = 20;
    public const int FrameTicks = 40;
    public const int RenderTicks = 4;
    public const int UiTicks = 20;
    public const int LedgerTicks = 40;
    public const int MaxTreeNodes = 3000;
    public const int MaxText = 160;
    public static readonly Vector2I FrameSize = new(1280, 720);
    private static readonly string[] DebugMenuTags = ["DebugMenuEngineComponent", nameof(IDebugMenuComponent)];

    private enum Stage { Settle, Frame0, Menu, MenuRender, Frame1, Tree1, Initialize, AwaitInitialized, Frame2, Tree2, Advance, AwaitAdvanced, Finished }

    private readonly object gate = new();
    private Timer? timer;
    private int queued;
    private int disposed;
    private Stage stage = Stage.Settle;
    private int waited;
    private IScreenManager? screens;
    private Action<ScreenView>? onCreated;
    private ScreenView? menuScreen;
    private readonly List<string> createdScreens = [];
    private IDebugMenu? menu;
    private bool openedByProbe;
    private (string Name, FileHandleWritable Handle, KeenTask Task, long LastLength)? frame;
    private Func<object?>? uiWork;
    private object? uiResult;
    private int uiState; // 0 idle, 1 posted, 2 done
    private readonly List<string> framesTaken = [];
    private bool finished;

    public void Start()
    {
        lock (gate)
            if (timer is null && Volatile.Read(ref disposed) == 0)
            {
                cfg.WriteEvent("uiObserve", null, new Dictionary<string, object?>
                {
                    ["ui"] = cfg.Ui,
                    ["settleTicks"] = SettleTicks,
                    ["frameWidth"] = FrameSize.X,
                    ["frameHeight"] = FrameSize.Y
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

    private void Tick()
    {
        lock (gate)
        {
            if (finished) return;
            switch (stage)
            {
                case Stage.Settle:
                    if (++waited >= SettleTicks) RequestFrame("frame0", Stage.Menu);
                    break;
                case Stage.Frame0:
                case Stage.Frame1:
                case Stage.Frame2:
                    PollFrame();
                    break;
                case Stage.Menu:
                    OpenMenu();
                    break;
                case Stage.MenuRender:
                    RequestFrameAfterRender();
                    break;
                case Stage.Tree1:
                case Stage.Tree2:
                    PollTree();
                    break;
                case Stage.Initialize:
                    Press(LedgerPanelProbe.InitializeButton, Stage.AwaitInitialized);
                    break;
                case Stage.AwaitInitialized:
                    AwaitLedger(LedgerSessionMode.Active, 0, "initialize", () => RequestFrame("frame2", Stage.Tree2));
                    break;
                case Stage.Advance:
                    Press(LedgerPanelProbe.AdvanceButton, Stage.AwaitAdvanced);
                    break;
                case Stage.AwaitAdvanced:
                    AwaitLedger(LedgerSessionMode.Active, 1, "advance", Done);
                    break;
            }
        }
    }

    // ---- frames: the game's own main render target, downsampled, written by the engine ----

    private Stage afterFrame;

    private void RequestFrame(string name, Stage next)
    {
        var render = EngineComponent.TryGet<RenderEngineComponent>();
        if (render is null)
        {
            FailLocked("NoRenderEngine", name);
            return;
        }
        var handle = new FileHandleWritable(RootPath.AppData, "ui/" + name + ".png");
        handle.CreateDirectories();
        var task = render.RenderContracts.GetMainTarget().TakeScreenshotAsync(handle, FrameSize);
        frame = (name, handle, task, -1);
        afterFrame = next;
        waited = 0;
        stage = name switch { "frame0" => Stage.Frame0, "frame1" => Stage.Frame1, _ => Stage.Frame2 };
    }

    private void PollFrame()
    {
        var (name, handle, task, lastLength) = frame!.Value;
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
            frame = (name, handle, task, 0);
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
            frame = (name, handle, task, bytes.LongLength); // still being written: retry next tick
            return;
        }
        framesTaken.Add(name);
        cfg.WriteEvent("uiFrame", stats is null ? reason : null, new Dictionary<string, object?>
        {
            ["frame"] = name,
            ["file"] = "ui/" + name + ".png",
            ["bytes"] = bytes.LongLength,
            ["width"] = stats?.Width,
            ["height"] = stats?.Height,
            ["mean"] = stats?.Mean,
            ["variance"] = stats?.Variance,
            ["minLuma"] = stats?.MinLuma,
            ["maxLuma"] = stats?.MaxLuma,
            ["menuOpen"] = SafeIsOpen(),
            ["waitedTicks"] = waited
        });
        frame = null;
        waited = 0;
        stage = afterFrame;
        if (stage == Stage.Tree1 || stage == Stage.Tree2) PostTree(stage == Stage.Tree1 ? "tree1" : "tree2");
    }

    // ---- menu: the engine's own IDebugMenu; the developer-mode gate decides whether it opens ----

    private void OpenMenu()
    {
        var ui = EngineComponent.TryGet<UIEngineComponent>();
        screens = ui?.ScreenManager;
        if (screens is not null)
        {
            onCreated = view =>
            {
                lock (createdScreens) createdScreens.Add(view.GetType().Name);
                if (view.GetType().Name.Contains("DebugMenu", StringComparison.Ordinal)) menuScreen = view;
                cfg.WriteEvent("uiScreen", null, new Dictionary<string, object?>
                {
                    ["type"] = view.GetType().FullName,
                    ["name"] = SafeScreenName(view)
                });
            };
            screens.OnScreenCreated += onCreated;
        }
        string? foundTag = null;
        var engine = Singleton<VRageCore>.Instance.Engine;
        foreach (var tag in DebugMenuTags)
            if (engine.TryGet(StringId.Get(tag)) is IDebugMenuComponent component)
            {
                menu = component.DebugMenu;
                foundTag = tag;
                break;
            }
        if (menu is null)
        {
            cfg.WriteEvent("uiMenu", "NoDebugMenu", new Dictionary<string, object?> { ["screenManager"] = screens is not null });
            FailLocked("NoDebugMenu", "openMenu");
            return;
        }
        var openBefore = menu.IsOpen;
        string? toggleError = null, selectError = null;
        if (!openBefore)
        {
            try { menu.ToggleView(); }
            catch (Exception ex) { toggleError = ex.GetType().Name; }
        }
        var openAfter = menu.IsOpen;
        openedByProbe = !openBefore && openAfter;
        try { menu.SelectTab(LedgerPanelProbe.Category, LedgerPanelProbe.Name); }
        catch (Exception ex) { selectError = ex.GetType().Name; }
        cfg.WriteEvent("uiMenu", toggleError ?? selectError, new Dictionary<string, object?>
        {
            ["componentTag"] = foundTag,
            ["screenManager"] = screens is not null,
            ["openBefore"] = openBefore,
            ["openAfterToggle"] = openAfter,
            ["toggleError"] = toggleError,
            ["selectTabError"] = selectError,
            ["screenCaptured"] = menuScreen is not null,
            ["screenState"] = menuScreen is null ? null : SafeState(menuScreen)
        });
        waited = 0;
        stage = Stage.MenuRender;
    }

    private void RequestFrameAfterRender()
    {
        // Give the UI a few frames to lay out and draw before capturing.
        if (++waited < RenderTicks) return;
        RequestFrame("frame1", Stage.Tree1);
    }

    // ---- tree: Avalonia work runs on its UI thread; the engine tick only posts and polls ----

    private void PostTree(string name)
    {
        var screen = menuScreen;
        Post(() => DumpTree(name, screen));
    }

    private void PollTree()
    {
        if (uiState == 0) return;
        if (uiState == 1)
        {
            if (++waited > UiTicks) FailLocked("UiThreadTimeout", stage == Stage.Tree1 ? "tree1" : "tree2");
            return;
        }
        var result = TakeUiResult();
        if (result is Exception ex)
        {
            FailLocked(ex.GetType().Name, stage == Stage.Tree1 ? "tree1" : "tree2");
            return;
        }
        var tree = (TreeSummary)result!;
        cfg.WriteEvent("uiTree", null, tree.ToDetail());
        waited = 0;
        if (stage == Stage.Tree2)
        {
            stage = Stage.Advance;
            return;
        }
        // Buttons are only pressed while the engine itself reports the menu open (gate passed).
        if (!SafeIsOpen())
        {
            FailLocked("DeveloperModeGate", "openMenu");
            return;
        }
        stage = Stage.Initialize;
    }

    private void Press(string button, Stage next)
    {
        if (uiState == 0)
        {
            var screen = menuScreen;
            Post(() => Invoke(screen, button));
            waited = 0;
            return;
        }
        if (uiState == 1)
        {
            if (++waited > UiTicks) FailLocked("UiThreadTimeout", button);
            return;
        }
        var result = TakeUiResult();
        if (result is Exception ex)
        {
            FailLocked(ex.GetType().Name, button);
            return;
        }
        var (route, error) = ((string?, string?))result!;
        cfg.WriteEvent("uiInvoke", error, new Dictionary<string, object?>
        {
            ["button"] = button,
            ["route"] = route,
            ["revisionBefore"] = state.Capture().Revision,
            ["mode"] = state.Mode.ToString()
        });
        if (error is not null)
        {
            FailLocked(error, button);
            return;
        }
        waited = 0;
        stage = next;
    }

    private void AwaitLedger(LedgerSessionMode mode, long revision, string step, Action next)
    {
        var snapshot = state.Capture();
        var reached = state.Mode == mode && snapshot.Revision == revision;
        if (!reached && ++waited <= LedgerTicks) return;
        cfg.WriteEvent("uiLedger", reached ? null : "LedgerUnchanged", new Dictionary<string, object?>
        {
            ["step"] = step,
            ["mode"] = state.Mode.ToString(),
            ["revision"] = snapshot.Revision,
            ["expectedRevision"] = revision,
            ["waitedTicks"] = waited
        });
        if (!reached)
        {
            FailLocked("LedgerUnchanged", step);
            return;
        }
        waited = 0;
        next();
    }

    private void Post(Func<object?> work)
    {
        uiWork = work;
        uiState = 1;
        void Run()
        {
            object? result;
            try { result = work(); }
            catch (Exception ex) { result = ex; }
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

    // ---- UI-thread helpers (read-only except the automation-peer press) ----

    private sealed record TreeSummary(string Name, string? File, int Nodes, bool Truncated, bool Captured, bool Attached,
        string? TopLevel, bool? IsVisible, int VisualDescendants, string[] Buttons, bool LedgerTabText, bool InitializeButton, string? WriteError)
    {
        public Dictionary<string, object?> ToDetail() => new()
        {
            ["tree"] = Name,
            ["file"] = File,
            ["nodes"] = Nodes,
            ["truncated"] = Truncated,
            ["screenCaptured"] = Captured,
            ["attachedToTopLevel"] = Attached,
            ["topLevel"] = TopLevel,
            ["isVisible"] = IsVisible,
            ["visualDescendants"] = VisualDescendants,
            ["buttons"] = Buttons,
            ["ledgerTabText"] = LedgerTabText,
            ["initializeButton"] = InitializeButton,
            ["writeError"] = WriteError
        };
    }

    private static TreeSummary DumpTree(string name, ScreenView? screen)
    {
        if (screen is null) return new(name, null, 0, false, false, false, null, null, 0, [], false, false, null);
        var nodes = new List<Dictionary<string, object?>>();
        var buttons = new List<string>();
        var truncated = false;
        var ledgerText = false;
        void Walk(ILogical node, int depth)
        {
            if (nodes.Count >= MaxTreeNodes)
            {
                truncated = true;
                return;
            }
            var text = TextOf(node);
            if (text == LedgerPanelProbe.Name) ledgerText = true;
            if (node is Button button && ButtonText(button) is { } label) buttons.Add(label);
            nodes.Add(new Dictionary<string, object?>
            {
                ["depth"] = depth,
                ["type"] = node.GetType().Name,
                ["name"] = (node as Control)?.Name,
                ["text"] = text,
                ["visible"] = (node as Control)?.IsVisible,
                ["enabled"] = (node as Control)?.IsEnabled
            });
            foreach (var child in node.GetLogicalChildren()) Walk(child, depth + 1);
        }
        Walk(screen, 0);
        var top = TopLevel.GetTopLevel(screen);
        var visuals = screen.GetVisualDescendants().Take(MaxTreeNodes + 1).Count();
        string? file = "ui/" + name + ".json", writeError = null;
        try
        {
            var handle = new FileHandleWritable(RootPath.AppData, file);
            handle.CreateDirectories();
            using var stream = handle.Open(FileMode.Create, FileAccess.Write, FileShare.None);
            JsonSerializer.Serialize(stream, new Dictionary<string, object?>
            {
                ["screen"] = screen.GetType().FullName,
                ["attachedToTopLevel"] = top is not null,
                ["truncated"] = truncated,
                ["nodes"] = nodes
            }, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            writeError = ex.GetType().Name;
            file = null;
        }
        return new(name, file, nodes.Count, truncated, true, top is not null, top?.GetType().Name, screen.IsVisible, visuals,
            buttons.Distinct(StringComparer.Ordinal).Take(64).ToArray(), ledgerText,
            buttons.Contains(LedgerPanelProbe.InitializeButton, StringComparer.Ordinal), writeError);
    }

    private static (string? Route, string? Error) Invoke(ScreenView? screen, string label)
    {
        if (screen is null) return (null, "NoMenuScreen");
        var match = screen.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => ButtonText(b) == label);
        if (match is null) return (null, "ButtonMissing");
        if (!match.IsEffectivelyVisible || !match.IsEffectivelyEnabled) return ("automationPeer", "ButtonNotInteractive");
        var peer = ControlAutomationPeer.CreatePeerForElement(match);
        var invoke = peer.GetProvider<IInvokeProvider>();
        if (invoke is null) return ("automationPeer", "NoInvokeProvider");
        invoke.Invoke();
        return ("automationPeer", null);
    }

    private static string? ButtonText(Button button) =>
        button.Content as string ?? button.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).FirstOrDefault(t => !string.IsNullOrEmpty(t));

    private static string? TextOf(ILogical node)
    {
        var text = node switch
        {
            TextBlock block => block.Text,
            TextBox box => box.Text,
            HeaderedContentControl headered when headered.Header is string header => header,
            ContentControl content when content.Content is string value => value,
            _ => null
        };
        return text is { Length: > MaxText } ? text[..MaxText] : text;
    }

    // ---- bookkeeping ----

    private bool SafeIsOpen()
    {
        try { return menu?.IsOpen ?? false; }
        catch (Exception) { return false; }
    }

    private static string? SafeState(ScreenView view)
    {
        try { return view.State.ToString(); }
        catch (Exception ex) { return ex.GetType().Name; }
    }

    private static string? SafeScreenName(ScreenView view)
    {
        try { return view.ScreenViewName; }
        catch (Exception ex) { return ex.GetType().Name; }
    }

    private void Done()
    {
        finished = true;
        stage = Stage.Finished;
        CloseIfOpened();
        cfg.WriteEvent("uiDone", null, Summary());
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
        CloseIfOpened();
        var detail = Summary();
        detail["stage"] = where;
        cfg.WriteEvent("uiFailed", errorType, detail);
    }

    private void CloseIfOpened()
    {
        if (!openedByProbe || menu is null) return;
        try { if (menu.IsOpen) menu.ToggleView(); }
        catch (Exception) { }
        openedByProbe = false;
    }

    private Dictionary<string, object?> Summary()
    {
        string[] created;
        lock (createdScreens) created = createdScreens.ToArray();
        return new()
        {
            ["ui"] = cfg.Ui,
            ["frames"] = framesTaken.ToArray(),
            ["menuFound"] = menu is not null,
            ["menuOpen"] = SafeIsOpen(),
            ["screenCaptured"] = menuScreen is not null,
            ["screensCreated"] = created,
            ["mode"] = state.Mode.ToString(),
            ["revision"] = state.Capture().Revision
        };
    }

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
            cfg.WriteEvent("uiDisposed", null, detail);
        }
    }
}
