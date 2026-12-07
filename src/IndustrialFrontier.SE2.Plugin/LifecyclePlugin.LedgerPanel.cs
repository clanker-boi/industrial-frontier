using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;

namespace IndustrialFrontier.SE2.Plugin;

public sealed partial class LifecyclePlugin
{
    private LedgerPanel? ledgerPanel;

    // R00.5 phase 4: the panel is part of the product in both flavors. It is created on the first probe and
    // binds to each loaded world's client session; the raw-device hotkey (settings.json hotkey.togglePanel,
    // default Ctrl+Shift+I) opens it. No environment variable and no game key mapping is involved.
    partial void ProbeLedgerPanel(GameCoreScene? scene)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            DisposeLedgerPanel();
            return;
        }
        var panel = Volatile.Read(ref ledgerPanel);
        if (panel is null)
        {
            // R01 N1d: the Exchange host exists only for an available port provider. v0.2.0: both builds select the retail
            // provider (ExchangePortNative.cs, after W2). The host still refuses every read and submission unless the world
            // is enabled, IFExchangeTrading is on (default off) and the build is not paused as untested.
            var provider = ExchangeHost.FallbackProvider;
            SelectRetailExchangeProvider(ref provider);
            var exchangeHost = ExchangeHost.ForProvider(provider, Log);
            Log(exchangeHost is null
                ? "Exchange host: unavailable (no port reader); the Exchange tab stays read-only."
                : $"Exchange host: retail port reader; trading {(PlayerDiagnostics.Settings.IFExchangeTrading ? "on" : "off")} in settings.");
            panel = new LedgerPanel(Log, PlayerDiagnostics.Settings.Hotkey, exchangeHost, exchangeHost);
            Volatile.Write(ref ledgerPanel, panel);
            PanelCreated(panel);
            if (Volatile.Read(ref disposed) != 0)
            {
                DisposeLedgerPanel();
                return;
            }
        }
        panel.Update(scene);
    }

    partial void DisposeLedgerPanel()
    {
        if (Interlocked.Exchange(ref ledgerPanel, null) is not { } panel) return;
        PanelDisposed(panel);
        panel.Dispose();
    }

    // ExchangePortNative.cs (Player and Dev): the retail Exchange port provider (R01 N1c, Player since v0.2.0).
    partial void SelectRetailExchangeProvider(ref IExchangePortProvider provider);

    // Dev only (LifecyclePlugin.LedgerPanel.Dev.cs): tracks the panel for the guarded driver's toggle.
    partial void PanelCreated(LedgerPanel panel);
    partial void PanelDisposed(LedgerPanel panel);
}
