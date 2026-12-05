using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;

namespace IndustrialFrontier.SE2.Plugin;

public sealed partial class LifecyclePlugin
{
    private readonly bool panelEnabled = Environment.GetEnvironmentVariable("IF_R00_LEDGER_PANEL") == "1";
    private readonly bool panelKeyEnabled = Environment.GetEnvironmentVariable("IF_R00_LEDGER_PANEL_F3") == "1";
    private LedgerPanel? ledgerPanel;

    partial void ProbeLedgerPanel(GameCoreScene? scene)
    {
        if (!panelEnabled || !LedgerRuntime.Enabled || Volatile.Read(ref disposed) != 0)
        {
            DisposeLedgerPanel();
            return;
        }
        var panel = Volatile.Read(ref ledgerPanel);
        if (panel is null)
        {
            panel = new LedgerPanel(Log, panelKeyEnabled);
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
