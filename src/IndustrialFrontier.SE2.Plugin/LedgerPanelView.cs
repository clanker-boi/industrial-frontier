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
