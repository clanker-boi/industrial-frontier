using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using IndustrialFrontier.SE2.Plugin;
using Keen.VRage.Core;
using Keen.VRage.Library.Utils;

namespace IndustrialFrontier.SE2.LedgerDriver;

/// <summary>
/// DEV/TEST ONLY. Drives the shipped order form in the HIDDEN Snapshot run, which sends no input: the step file's
/// panel-* requests select, type and press the panel's own controls on the UI thread, so the trade goes through the same
/// screen, model and server path as a player's. It never runs in the windowed Visible run, where every trade must be a
/// real click. Only the controls listed here; a disabled or hidden control is refused, as a player could not use it.
/// No input, no focus, no window, no ledger call.
/// </summary>
internal static class LedgerPanelDriver
{
    private static readonly string[] Combos = ["IfPanelExchangeStation", "IfPanelExchangeSide"];
    private const string Quantity = "IfPanelExchangeQuantity";
    private static readonly string[] Buttons =
    [
        "IfPanelExchangeMax", "IfPanelExchangeQty1", "IfPanelExchangeQty10", "IfPanelExchangeQty100",
        "IfPanelExchangeQty1000", "IfPanelExchangeConfirm"
    ];

    public static void Run(LedgerDriverConfig cfg, LedgerVisibleUi ui, long seq, string op, string? target, string? value)
    {
        if (cfg.Spike != LedgerDriverConfig.SpikeSnapshot) return;
        void Report(string? error) => cfg.WriteEvent("visiblePanel", error, new Dictionary<string, object?>
        {
            ["seq"] = seq, ["op"] = op, ["target"] = target, ["value"] = value
        });
        void Guarded(Func<string?> action)
        {
            try { Report(action()); }
            catch (Exception ex) { Report(ex.GetType().Name); }
        }

        if (op == "panel-open")
        {
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() => Guarded(() =>
                ui.Panel is { WasDisposed: false } || LifecyclePlugin.TryToggleLedgerPanel() ? null : "PanelUnavailable"));
            return;
        }
        Dispatcher.UIThread.Post(() => Guarded(() => Act(ui.Panel, op, target, value)), DispatcherPriority.Background);
    }

    private static string? Act(LedgerPanelScreen? screen, string op, string? target, string? value)
    {
        if (screen is null || screen.WasDisposed) return "PanelNotOpen";
        var all = screen.GetLogicalDescendants().OfType<Control>().ToArray();
        if (op == "panel-tab")
        {
            var tabs = all.OfType<TabControl>().FirstOrDefault();
            var item = tabs?.Items.OfType<TabItem>().SingleOrDefault(t => LedgerVisibleUi.Header(t) == target);
            if (tabs is null || item is null || !item.IsEffectivelyEnabled) return "NoTab";
            tabs.SelectedItem = item;
            return null;
        }
        var control = all.FirstOrDefault(c => c.Name == target);
        if (control is null) return "NoControl";
        if (!control.IsEffectivelyEnabled || !control.IsEffectivelyVisible) return "NotUsable";
        if (op == "panel-set" && control is TextBox box && target == Quantity && value is not null)
        {
            box.Text = value;
            return null;
        }
        if (op == "panel-set" && control is ComboBox combo && Combos.Contains(target) && value is { Length: > 0 })
        {
            var matches = combo.Items.Cast<object?>().Select((entry, index) => (Text: LedgerVisibleUi.ItemText(entry), index))
                .Where(entry => entry.Text?.StartsWith(value, StringComparison.Ordinal) == true).ToArray();
            if (matches.Length != 1) return "NoItem";
            combo.SelectedIndex = matches[0].index;
            return null;
        }
        if (op is "panel-click" or "panel-double-click" && control is Button button && Buttons.Contains(target))
        {
            // A double click is both clicks in this one UI action: the second reaches the model even though the first
            // already disabled the button, so the model's own gate is what stops a second order.
            for (var click = op == "panel-click" ? 1 : 2; click > 0; click--)
            {
                screen.PressNow(); // the price guard judges a press by when it began
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            return null;
        }
        return "Refused";
    }
}
