namespace IndustrialFrontier.SE2.Plugin;

// DEV BUILD ONLY (Configuration=Dev, IF_DEV_HOOKS). Listed only in the Dev item group of PluginSources.props.
public sealed partial class LifecyclePlugin
{
    private static LedgerPanel? activePanel;

    // The separate guarded fixture invokes the same toggle as the local input action.
    internal static bool TryToggleLedgerPanel() => Volatile.Read(ref activePanel)?.Toggle() == true;

    // The PanelInput probe closes the panel through the hotkey's toggle path (a hidden window gets no key presses).
    internal static bool TryToggleLedgerPanelAsHotkey() => Volatile.Read(ref activePanel)?.ToggleAsHotkey() == true;

    partial void PanelCreated(LedgerPanel panel) => Volatile.Write(ref activePanel, panel);

    partial void PanelDisposed(LedgerPanel panel) => Interlocked.CompareExchange(ref activePanel, null, panel);
}
