using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using IndustrialFrontier.SE2.Plugin;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.UI.EngineComponents;
using Keen.VRage.UI.Screens;

namespace IndustrialFrontier.SE2.LedgerDriver;

/// <summary>
/// DEV/TEST ONLY (the R01 visible real-input check). The Visible probe's read-only view of the shipped panel: it observes
/// the screen manager for the panel screen and, on the UI thread, reports the panel's state, the top level's client size
/// in DIPs, the tabs (header boxes, the open tab), the open tab's scroll (offset, extent, viewport and its box), the focused
/// control, and every named panel control (IfPanel*, IfLedger*): its type, box in top-level DIPs, visibility, enabled and
/// hit-test state, whether it is inside the open tab's viewport, and its text, check state or combo state (selected index,
/// items, drop-down open, item boxes). It never changes a control, raises an event, focuses, scrolls or selects anything:
/// the external driver's real mouse and keyboard do that (or, in the hidden run only, LedgerPanelDriver). No ledger, no world, no render target.
/// </summary>
internal sealed class LedgerVisibleUi : IDisposable
{
    private const int MaxControls = 200;
    private const int MaxText = 1_500;
    private const int MaxItems = 40;

    private IScreenManager? screens;
    private Action<ScreenView>? onCreated;
    private LedgerPanelScreen? panel;
    private int creations;
    private int disposed;

    /// <summary>Engine queue: subscribe once to the screen manager's creations (the panel is a new screen each time it opens).</summary>
    public void Observe()
    {
        if (screens is not null || Volatile.Read(ref disposed) != 0) return;
        var manager = EngineComponent.TryGet<UIEngineComponent>()?.ScreenManager;
        if (manager is null) return;
        onCreated = view =>
        {
            if (view is not LedgerPanelScreen screen) return;
            Volatile.Write(ref panel, screen);
            Interlocked.Increment(ref creations);
        };
        manager.OnScreenCreated += onCreated;
        screens = manager;
    }

    /// <summary>The newest panel screen seen, open or not (the hidden run's LedgerPanelDriver).</summary>
    internal LedgerPanelScreen? Panel => Volatile.Read(ref panel);

    /// <summary>Posts one read to the UI thread; <paramref name="then"/> runs there with the facts.</summary>
    public void Read(Action<Dictionary<string, object?>> then)
    {
        void Run()
        {
            Dictionary<string, object?> facts;
            try { facts = Facts(); }
            catch (Exception ex) { facts = new Dictionary<string, object?> { ["error"] = ex.GetType().Name }; }
            then(facts);
        }
        if (Dispatcher.UIThread.CheckAccess()) Run();
        else Dispatcher.UIThread.Post(Run, DispatcherPriority.Background);
    }

    private Dictionary<string, object?> Facts()
    {
        var facts = new Dictionary<string, object?>
        {
            ["observing"] = screens is not null,
            ["creations"] = Volatile.Read(ref creations)
        };
        var screen = Volatile.Read(ref panel);
        if (screen is null)
        {
            facts["panel"] = "None";
            return facts;
        }
        var state = SafeState(screen);
        facts["panel"] = state;
        facts["disposed"] = screen.WasDisposed;
        if (state != "Open" || screen.WasDisposed) return facts;
        if (TopLevel.GetTopLevel(screen) is not { } top)
        {
            facts["topLevel"] = false;
            return facts;
        }
        facts["topLevel"] = true;
        facts["client"] = new[] { Round(top.ClientSize.Width), Round(top.ClientSize.Height) };
        facts["renderScaling"] = top.RenderScaling;
        facts["screenBox"] = Box(screen, top);
        try { facts["focused"] = (top.FocusManager?.GetFocusedElement() as Control) is { } focused ? Label(focused) : null; }
        catch (Exception ex) { facts["focused"] = "error:" + ex.GetType().Name; }

        var tabs = screen.GetLogicalDescendants().OfType<TabControl>().FirstOrDefault();
        ScrollViewer? scroller = null;
        if (tabs is not null)
        {
            facts["openTab"] = (tabs.SelectedItem as TabItem) is { } open ? Header(open) : null;
            facts["tabs"] = tabs.Items.OfType<TabItem>().Select(item => new Dictionary<string, object?>
            {
                ["header"] = Header(item),
                ["selected"] = item.IsSelected,
                ["enabled"] = item.IsEffectivelyEnabled,
                ["box"] = Box(item, top)
            }).ToArray();
            scroller = (tabs.SelectedItem as TabItem)?.Content as ScrollViewer;
            if (scroller is not null)
                facts["scroll"] = new Dictionary<string, object?>
                {
                    ["offsetY"] = Round(scroller.Offset.Y),
                    ["extentHeight"] = Round(scroller.Extent.Height),
                    ["viewportHeight"] = Round(scroller.Viewport.Height),
                    ["box"] = Box(scroller, top)
                };
        }
        var named = screen.GetLogicalDescendants().OfType<Control>()
            .Where(c => c.Name is { } n && (n.StartsWith("IfPanel", StringComparison.Ordinal) || n.StartsWith("IfLedger", StringComparison.Ordinal)))
            .Distinct().ToArray();
        facts["controlsTruncated"] = named.Length > MaxControls;
        facts["controls"] = named.Take(MaxControls).Select(c => Describe(c, top, scroller)).ToArray();
        return facts;
    }

    private static Dictionary<string, object?> Describe(Control control, TopLevel top, ScrollViewer? scroller)
    {
        var box = Box(control, top);
        var row = new Dictionary<string, object?>
        {
            ["name"] = control.Name,
            ["type"] = control.GetType().Name,
            ["visible"] = control.IsEffectivelyVisible,
            ["enabled"] = control.IsEffectivelyEnabled,
            ["hitTest"] = control.IsHitTestVisible,
            ["box"] = box
        };
        if (scroller is not null && scroller.IsVisualAncestorOf(control))
        {
            row["inScroll"] = true;
            row["inViewport"] = control.TranslatePoint(default, scroller) is { } p &&
                p.Y >= -0.5 && p.Y + control.Bounds.Height <= scroller.Bounds.Height + 0.5;
        }
        else row["inViewport"] = box is not null;
        switch (control)
        {
            case TextBlock text:
                row["text"] = Cap(text.Text);
                break;
            case TextBox box2:
                row["text"] = Cap(box2.Text);
                break;
            case ComboBox combo:
                var items = combo.Items.Cast<object?>().Take(MaxItems).ToArray();
                row["selectedIndex"] = combo.SelectedIndex;
                row["open"] = combo.IsDropDownOpen;
                row["items"] = items.Select(ItemText).ToArray();
                if (combo.IsDropDownOpen)
                    row["itemBoxes"] = Enumerable.Range(0, items.Length)
                        .Select(i => combo.ContainerFromIndex(i) is Control item && item.IsEffectivelyVisible ? Box(item, top) : null).ToArray();
                break;
            case ToggleButton toggle:
                row["checked"] = toggle.IsChecked;
                row["text"] = Cap(ContentText(toggle.Content));
                break;
            case Button button:
                row["text"] = Cap(ContentText(button.Content) ?? button.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).FirstOrDefault(t => !string.IsNullOrEmpty(t)));
                break;
        }
        return row;
    }

    /// <summary>The control's box [x, y, width, height] in the top level's DIPs, or null when it is not on that top level
    /// (not shown, or in a separate popup root).</summary>
    private static double[]? Box(Visual visual, TopLevel top)
    {
        if (!visual.IsEffectivelyVisible || TopLevel.GetTopLevel(visual) != top) return null;
        return visual.TranslatePoint(default, top) is { } p
            ? [Round(p.X), Round(p.Y), Round(visual.Bounds.Width), Round(visual.Bounds.Height)]
            : null;
    }

    private static string Label(Control control) => string.IsNullOrEmpty(control.Name) ? control.GetType().Name : control.Name;

    internal static string? Header(TabItem item) => item.Header as string ?? (item.Header as TextBlock)?.Text;

    internal static string? ItemText(object? item) => item switch
    {
        ComboBoxItem container => ContentText(container.Content),
        _ => ContentText(item)
    };

    private static string? ContentText(object? content) => content switch
    {
        null => null,
        string text => text,
        TextBlock block => block.Text,
        _ => content.ToString()
    };

    private static string? Cap(string? text) => text is null ? null : text.Length <= MaxText ? text : text[..MaxText];

    private static double Round(double value) => Math.Round(value, 1);

    private static string? SafeState(ScreenView view)
    {
        try { return view.State.ToString(); }
        catch (Exception ex) { return ex.GetType().Name; }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        var manager = screens;
        if (manager is not null && onCreated is not null) manager.OnScreenCreated -= onCreated;
    }
}
