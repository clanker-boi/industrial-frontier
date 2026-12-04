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

    public static PanelView Format(LedgerSnapshot? snapshot, string? feedback, bool commandsAllowed,
        string? refusalReason = null)
    {
        var mode = snapshot?.Mode ?? LedgerSessionMode.Unloaded;
        var ledger = snapshot?.Ledger;
        var data = ledger?.State;
        var station = data?.Stations.FirstOrDefault(item => item.Id == data.Location);
        var warning = mode == LedgerSessionMode.Uninitialized
            ? "Initialize required. " + LedgerMessages.Uninitialized
            : LedgerMessages.For(mode) ?? string.Empty;

        if (!commandsAllowed)
        {
            var reason = string.IsNullOrWhiteSpace(refusalReason)
                ? "Ledger commands are unavailable in this session."
                : refusalReason;
            warning = warning.Length > 0 ? warning + " " + reason : reason;
        }

        return new PanelView(mode.ToString(),
            ledger is null ? "—" : FormattableString.Invariant($"{ledger.Revision}"),
            station is null ? "—" : FormattableString.Invariant($"{station.Name} · stock {station.Stock}/{station.Capacity}"),
            data is null || station is null ? "—" : FormattableString.Invariant(
                $"Player credits {data.Credits:0.00} · cargo {data.Cargo}/{data.CargoCapacity} · station credits {station.Credits:0.00} · tick {data.Tick}"),
            warning, feedback ?? string.Empty, commandsAllowed && mode is LedgerSessionMode.Active or LedgerSessionMode.Uninitialized);
    }
}
