namespace IndustrialFrontier.SE2.Plugin;

internal sealed record PanelView(string Mode, string Revision, string Station, string Balances, string Warning,
    string Status, bool CommandsAllowed);

/// <summary>Formats immutable ledger state into values the UI thread can render.</summary>
internal static class LedgerPanelView
{
    public const string ScreenName = "IndustrialFrontierLedgerPanel";
    public const string ModeName = "IfLedgerMode";
    public const string RevisionName = "IfLedgerRevision";
    public const string StationName = "IfLedgerStation";
    public const string BalancesName = "IfLedgerBalances";
    public const string WarningName = "IfLedgerWarning";
    public const string StatusName = "IfLedgerStatus";
    public const string InitializeName = "IfLedgerInitialize";
    public const string AdvanceName = "IfLedgerAdvance";
    public const string CloseName = "IfLedgerClose";
    // Phase 4 controls use another prefix: the guarded driver checks the exact IfLedger* set on the Ledger tab.
    public const string NotEnabledName = "IfPanelNotEnabled";
    public const string EnableName = "IfPanelEnable";
    public const string EnableConfirmName = "IfPanelEnableConfirm";
    public const string EnableCancelName = "IfPanelEnableCancel";
    public const string EnableStatusName = "IfPanelEnableStatus";
    public const string DiagnosticsSummaryName = "IfPanelDiagnosticsSummary";
    public const string DiagnosticsDetailName = "IfPanelDiagnosticsDetail";
    public const string VerboseName = "IfPanelVerbose";
    public const string KeepVerboseName = "IfPanelKeepVerbose";
    public const string NoteName = "IfPanelNote";
    public const string SaveReportName = "IfPanelSaveReport";
    public const string ReportStatusName = "IfPanelReportStatus";
    public const string HotkeyName = "IfPanelHotkey";
    public const string AllowUntestedName = "IfPanelAllowUntested";
    public const string SettingsStatusName = "IfPanelSettingsStatus";

    public const string NotEnabledText = "Industrial Frontier is not enabled for this world. Nothing is added to it " +
        "unless you enable it here.";

    /// <summary>The Diagnostics tab's headline lines: mode, revision, stored schema, payload size, world id, reason.</summary>
    public static string DiagnosticsSummary(LedgerDiagnosticsView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var lines = new List<string>
        {
            $"Mode: {view.Mode}", $"Revision: {view.Revision}", $"Stored schema: {view.Schema}",
            $"Payload: {view.PayloadSize}", $"World ledger id: {view.WorldLedgerId}"
        };
        if (view.Reason.Length > 0) lines.Add(view.Reason);
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>The Diagnostics tab's read-only detail: balances, stations, newest receipts.</summary>
    public static string DiagnosticsDetail(LedgerDiagnosticsView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var lines = new List<string> { $"Balances: {view.Balances}", "Stations:" };
        lines.AddRange(view.Stations.Count == 0 ? ["  —"] : view.Stations.Select(s => "  " + s));
        lines.Add($"Receipts (newest first, up to {LedgerDiagnosticsView.MaxReceipts}):");
        lines.AddRange(view.Receipts.Count == 0 ? ["  —"] : view.Receipts.Select(r => "  " + r));
        return string.Join(Environment.NewLine, lines);
    }

    /// <param name="compatibilityBanner">The untested-game-build banner (phase 6), shown first when present. When
    /// it is the reason commands are off, it replaces the generic "unavailable" text.</param>
    public static PanelView Format(LedgerSnapshot? snapshot, string? feedback, bool commandsAllowed,
        string? refusalReason = null, string? compatibilityBanner = null)
    {
        var mode = snapshot?.Mode ?? LedgerSessionMode.Unloaded;
        var ledger = snapshot?.Ledger;
        var data = ledger?.State;
        var station = data?.Stations.FirstOrDefault(item => item.Id == data.Location);
        var warning = mode == LedgerSessionMode.Uninitialized
            ? "Initialize required. " + LedgerMessages.Uninitialized
            : (snapshot is null ? null : LedgerMessages.For(snapshot)) ?? string.Empty;

        if (!commandsAllowed)
        {
            var reason = !string.IsNullOrWhiteSpace(refusalReason) ? refusalReason
                : string.IsNullOrWhiteSpace(compatibilityBanner) ? "Ledger commands are unavailable in this session." : null;
            if (reason is not null) warning = warning.Length > 0 ? warning + " " + reason : reason;
        }
        if (!string.IsNullOrWhiteSpace(compatibilityBanner))
            warning = warning.Length > 0 ? compatibilityBanner + " " + warning : compatibilityBanner;

        return new PanelView(mode.ToString(),
            ledger is null ? "—" : FormattableString.Invariant($"{ledger.Revision}"),
            station is null ? "—" : FormattableString.Invariant($"{station.Name} · stock {station.Stock}/{station.Capacity}"),
            data is null || station is null ? "—" : FormattableString.Invariant(
                $"Player credits {data.Credits:0.00} · cargo {data.Cargo}/{data.CargoCapacity} · station credits {station.Credits:0.00} · tick {data.Tick}"),
            warning, feedback ?? string.Empty, commandsAllowed && mode is LedgerSessionMode.Active or LedgerSessionMode.Uninitialized);
    }
}
