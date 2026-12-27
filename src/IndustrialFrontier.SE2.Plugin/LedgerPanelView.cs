namespace IndustrialFrontier.SE2.Plugin;

internal sealed record PanelView(string Mode, string Revision, string Station, string Balances, string Warning,
    string Status, bool CommandsAllowed)
{
    /// <summary>
    /// Initialize applies only to an uninitialized ledger, so the button is shown only then. Once the ledger is Active
    /// (or in any other mode) it would only be refused, so it is hidden rather than offered.
    /// </summary>
    public bool InitializeShown { get; init; }

    /// <summary>
    /// "Advance one tick" is an R00 debug control: it runs FrontierMarket.Advance(1), which consumes station stock and
    /// moves prices outside the economy clock, so a player could drain a station and sell into the higher bid on demand.
    /// Shown (and usable) only in the Dev build (<see cref="LedgerPanelView.DebugAdvance"/>).
    /// </summary>
    public bool AdvanceShown { get; init; }
}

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
    // R01 v0.2.0: the Frontier Exchange opt-in on the Settings tab and the standing note on the Exchange tab.
    public const string ExchangeTradingName = "IfPanelExchangeTrading";
    public const string ExchangeExperimentalName = "IfPanelExchangeExperimental";
    public const string ExchangeTradingOption = "Turn on Frontier Exchange trading (experimental)";
    public const string ExchangeExperimentalText = "Experimental: the Frontier Exchange trades real items in a bound port " +
        "for simulated Industrial Frontier credits (not Space Engineers credits). Single player only. Keep a backup of your save.";
    public const string ExchangeTradingText = "Lets an enabled world trade iron ore at the Frontier Exchange through a " +
        "cargo container you bind as its port. Prices and credits are simulated and belong to Industrial Frontier only; " +
        "items in the port really move. Single player only. Experimental: keep a backup of your saves. Off by default; " +
        "turning it off stops trading at once and keeps your receipts.";
    public const string ExchangeBoardName = "IfPanelExchangeBoard";
    public const string ExchangeReceiptsName = "IfPanelExchangeReceipts";
    public const string ExchangeQuantityName = "IfPanelExchangeQuantity";
    public const string ExchangeMaxName = "IfPanelExchangeMax";
    public const string ExchangeConfirmName = "IfPanelExchangeConfirm";
    public const string ExchangeAcknowledgeName = "IfPanelExchangeAcknowledge";
    public const string ExchangeSaveReportName = "IfPanelExchangeSaveReport";
    public const string ExchangeReviewAcknowledgementName = "IfPanelExchangeReviewAcknowledgement";
    public const string ExchangeConfirmAcknowledgementName = "IfPanelExchangeConfirmAcknowledgement";
    public const string ExchangeCancelAcknowledgementName = "IfPanelExchangeCancelAcknowledgement";
    public const string ExchangeSetUpName = "IfPanelExchangeSetUp";
    public const string ExchangeBindName = "IfPanelExchangeBind";
    public const string ExchangeRebindName = "IfPanelExchangeRebind";
    public const string ExchangeApplyBindName = "IfPanelExchangeApplyBind";
    public const string ExchangeCancelBindName = "IfPanelExchangeCancelBind";
    public const string ExchangeRefreshBindName = "IfPanelExchangeRefreshBind";
    public const string ExchangeCopyDiagnosticsName = "IfPanelExchangeCopyDiagnostics";
    public const string ExchangeWhyName = "IfPanelExchangeWhy";

    public const string NotEnabledText = "Industrial Frontier is not enabled for this world. Nothing is added to it " +
        "unless you enable it here.";

    // Button labels. Every panel button takes its label from here, so ButtonLabels (and the label-fit contract
    // test) covers each one. Keep them short: one line at LedgerPanelLayout.ButtonFontSize.
    public const string InitializeLabel = "Initialize";
    public const string AdvanceLabel = "Advance one tick";
    public const string CloseLabel = "Close";
    public const string EnableLabel = "Enable for this world";
    public const string EnableConfirmLabel = "Enable and reload";
    public const string EnableCancelLabel = "Cancel";
    public const string SaveReportLabel = "Save bug report";
    public const string ExchangeMaxLabel = "Max";
    public const string ExchangeBuyLabel = "Buy";
    public const string ExchangeSellLabel = "Sell";
    public const string ExchangeEnterQuantity = "Enter a quantity, or choose Max or a preset.";
    public static readonly IReadOnlyList<long> ExchangePresets = [1, 10, 100, 1_000];
    public static string ExchangePresetLabel(long units) =>
        units.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
    public static string ExchangePresetName(long units) =>
        "IfPanelExchangeQty" + units.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public const string ExchangeAcknowledgeLabel = "Acknowledge";
    public const string ExchangeReviewAcknowledgementLabel = "Continue";
    public const string ExchangeConfirmAcknowledgementLabel = "Confirm";
    public const string ExchangeSetUpLabel = "Set up Exchange";
    public const string ExchangeBindLabel = "Bind port";
    public const string ExchangeRebindLabel = "Rebind port";
    public const string ExchangeApplyBindLabel = "Apply";
    public const string ExchangeRefreshBindLabel = "Refresh list";
    public const string ExchangeCopyDiagnosticsLabel = "Copy diagnostics";
    public const string ExchangeWhyLabel = "Why?";

    public static IReadOnlyList<string> ButtonLabels { get; } =
        [InitializeLabel, AdvanceLabel, CloseLabel, EnableLabel, EnableConfirmLabel, EnableCancelLabel, SaveReportLabel,
            ExchangeMaxLabel, ExchangeBuyLabel, ExchangeSellLabel, ExchangeAcknowledgeLabel, ExchangeReviewAcknowledgementLabel,
            ExchangeConfirmAcknowledgementLabel, ExchangeSetUpLabel, ExchangeBindLabel, ExchangeRebindLabel, ExchangeApplyBindLabel,
            ExchangeRefreshBindLabel, ExchangeCopyDiagnosticsLabel, ExchangeWhyLabel,
            .. ExchangePresets.Select(ExchangePresetLabel)];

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

    /// <summary>The Ledger tab's "Advance one tick" exists for the Dev build's drivers only (IF_DEV_HOOKS).</summary>
#if IF_DEV_HOOKS
    public const bool DebugAdvance = true;
#else
    public const bool DebugAdvance = false;
#endif

    /// <summary>
    /// The Ledger tab's command gate (LedgerPanelViewModel.Invoke): nothing while closing or while commands are off, and
    /// never Advance unless the view offers it (<see cref="PanelView.AdvanceShown"/>, Dev only).
    /// </summary>
    internal static void Invoke(LedgerHostAction action, PanelView view, bool closing, Action<LedgerHostAction> command)
    {
        if (closing || !view.CommandsAllowed) return;
        if (action == LedgerHostAction.Advance && !view.AdvanceShown) return; // Dev-only debug control
        command(action);
    }

    /// <param name="compatibilityBanner">The untested-game-build banner (phase 6), shown first when present. When
    /// it is the reason commands are off, it replaces the generic "unavailable" text.</param>
    /// <param name="debugAdvance">Whether "Advance one tick" is offered: <see cref="DebugAdvance"/> (the build); tests pass the
    /// Player value.</param>
    public static PanelView Format(LedgerSnapshot? snapshot, string? feedback, bool commandsAllowed,
        string? refusalReason = null, string? compatibilityBanner = null, bool debugAdvance = DebugAdvance)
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
            warning, feedback ?? string.Empty, commandsAllowed && mode is LedgerSessionMode.Active or LedgerSessionMode.Uninitialized)
        {
            InitializeShown = mode == LedgerSessionMode.Uninitialized,
            AdvanceShown = debugAdvance
        };
    }
}

/// <summary>
/// Sizes and scroll arithmetic for the panel screen, kept engine-free so contract tests can check them.
/// SE2's button theme gives a button no padding, puts its content in a downscale-only box at most
/// <see cref="ThemeButtonContentMaxWidth"/> wide and limits the content height to <see cref="ThemeButtonContentMaxHeight"/>.
/// The panel therefore pads buttons itself and keeps label text narrow enough that the theme never shrinks it.
/// </summary>
internal static class LedgerPanelLayout
{
    public const double PanelWidth = 620;
    public const double PanelMaxHeight = 640;
    public const double ThemeButtonContentMaxWidth = 256;
    public const double ThemeButtonContentMaxHeight = 64;
    public const double ButtonFontSize = 18;
    /// <summary>A locked (not disabled) ComboBox is dimmed to this, so it still shows its value: see LedgerPanelScreen.Lock.</summary>
    public const double LockedOpacity = 0.6;
    public const double ButtonPaddingHorizontal = 16;
    public const double ButtonPaddingVertical = 6;
    public const double ButtonMinWidth = 120;
    public const double ButtonTextMaxWidth = ThemeButtonContentMaxWidth - 2 * ButtonPaddingHorizontal;
    public const int ButtonTextMaxLines = 2;
    public const double TabHeaderFontSize = 22;
    public const double NoteMinHeight = 70;
    public const double NoteMaxHeight = 140;
    // Line height as a multiple of the font size, for the label height budget.
    public const double LineHeightFactor = 1.35;
    // A deliberately generous average glyph width (em fraction) for the UI font, used only to budget labels.
    public const double AverageGlyphWidth = 0.55;
    // Pixels per wheel notch, the same step Avalonia's own scroll presenter uses for non-logical content.
    public const double WheelStep = 50;

    /// <summary>A conservative single-line width estimate for <paramref name="text"/> at <paramref name="fontSize"/>.</summary>
    public static double EstimatedTextWidth(string text, double fontSize)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length * fontSize * AverageGlyphWidth;
    }

    /// <summary>True when the label fits on one line inside the padded button, so the theme never shrinks it.</summary>
    public static bool LabelFitsButton(string label) => EstimatedTextWidth(label, ButtonFontSize) <= ButtonTextMaxWidth;

    /// <summary>
    /// The vertical offset after one wheel event: <paramref name="deltaY"/> notches (positive is up, as Avalonia
    /// reports it) times <see cref="WheelStep"/>, clamped to the scrollable range. Content that fits does not move.
    /// </summary>
    public static double WheelOffset(double offset, double deltaY, double extent, double viewport)
    {
        var max = Math.Max(0, extent - viewport);
        if (double.IsNaN(offset)) offset = 0;
        if (max <= 0 || double.IsNaN(deltaY) || double.IsInfinity(deltaY)) return Math.Clamp(offset, 0, max);
        return Math.Clamp(offset - deltaY * WheelStep, 0, max);
    }
}
