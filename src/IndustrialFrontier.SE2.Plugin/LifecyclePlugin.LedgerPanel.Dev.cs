namespace IndustrialFrontier.SE2.Plugin;

// DEV BUILD ONLY (Configuration=Dev, IF_DEV_HOOKS). Listed only in the Dev item group of PluginSources.props.
public sealed partial class LifecyclePlugin
{
    private static LedgerPanel? activePanel;

    // The separate guarded fixture invokes the same toggle as the local input action.
    internal static bool TryToggleLedgerPanel() => Volatile.Read(ref activePanel)?.Toggle() == true;

    // The PanelInput probe closes the panel through the hotkey's toggle path (a hidden window gets no key presses).
    internal static bool TryToggleLedgerPanelAsHotkey() => Volatile.Read(ref activePanel)?.ToggleAsHotkey() == true;

    // R01 N1c: the Dev build (hidden W2 runs) uses the retail port provider; the Player build keeps the unavailable one
    // until W2 measures Player port trades on the server scene. IFExchangeTrading (default off) still gates the host.
    partial void SelectDevExchangeProvider(ref IExchangePortProvider provider) => provider = RetailExchangePortProvider.Instance;

    // R01 W2: the Dev-only ledger driver's hidden W2 probe drives its own ExchangeHost over this same provider (and so the
    // same per-session settle clock as the Dev panel). The host's IFExchangeTrading and untested-build gates still apply.
    internal static IExchangePortProvider DevExchangeProvider => RetailExchangePortProvider.Instance;

    partial void PanelCreated(LedgerPanel panel) => Volatile.Write(ref activePanel, panel);

    partial void PanelDisposed(LedgerPanel panel) => Interlocked.CompareExchange(ref activePanel, null, panel);
}
