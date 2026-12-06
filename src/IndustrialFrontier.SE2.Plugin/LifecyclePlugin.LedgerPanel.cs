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
            // R01 N1d: the Exchange host exists only for an available port provider. Until N1c the production provider
            // is unavailable, so this is null and the panel keeps its read-only "trading unavailable" defaults.
            var exchangeHost = ExchangeHost.ForProvider(ExchangeHost.ProductionProvider, Log);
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

    // Dev only (LifecyclePlugin.LedgerPanel.Dev.cs): tracks the panel for the guarded driver's toggle.
    partial void PanelCreated(LedgerPanel panel);
    partial void PanelDisposed(LedgerPanel panel);
}
