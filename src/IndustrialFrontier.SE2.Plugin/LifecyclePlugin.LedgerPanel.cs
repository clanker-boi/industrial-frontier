using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;

namespace IndustrialFrontier.SE2.Plugin;

public sealed partial class LifecyclePlugin
{
    private readonly bool panelEnabled = Environment.GetEnvironmentVariable("IF_R00_LEDGER_PANEL") == "1";
    private readonly bool panelKeyEnabled = Environment.GetEnvironmentVariable("IF_R00_LEDGER_PANEL_F3") == "1";
    private static LedgerPanel? activePanel;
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
            Volatile.Write(ref activePanel, panel);
            if (Volatile.Read(ref disposed) != 0)
            {
                Interlocked.CompareExchange(ref activePanel, null, panel);
                DisposeLedgerPanel();
                return;
            }
        }
        panel.Update(scene);
    }

    // The separate guarded fixture invokes the same toggle as the local input action.
    internal static bool TryToggleLedgerPanel() => Volatile.Read(ref activePanel)?.Toggle() == true;

    partial void DisposeLedgerPanel()
    {
        if (Interlocked.Exchange(ref ledgerPanel, null) is not { } panel) return;
        Interlocked.CompareExchange(ref activePanel, null, panel);
        panel.Dispose();
    }
}
