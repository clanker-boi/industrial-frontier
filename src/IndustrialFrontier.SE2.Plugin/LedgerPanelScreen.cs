using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using IndustrialFrontier.Core;
using Keen.VRage.Input;
using Keen.VRage.UI.Screens;
using Keen.VRage.UI.Shared.ViewModels;

namespace IndustrialFrontier.SE2.Plugin;

/// <summary>
/// The panel screen: Ledger (state, commands, and Enable for a world without the ledger), Exchange, Diagnostics (a
/// read-only ledger view, verbose logging, Save bug report) and Settings (hotkey, Allow on untested build).
/// Each tab scrolls inside a height-bounded ScrollViewer, and the screen turns any mouse wheel event over the panel
/// that no ScrollViewer consumed into a scroll of the open tab. Buttons are padded, size to their label with a
/// minimum width, and keep the label inside SE2's button content box (see <see cref="LedgerPanelLayout"/>).
/// </summary>
public sealed class LedgerPanelScreen : ScreenView
{
    private readonly TextBlock mode = Field(LedgerPanelView.ModeName);
    private readonly TextBlock revision = Field(LedgerPanelView.RevisionName);
    private readonly TextBlock station = Field(LedgerPanelView.StationName);
    private readonly TextBlock balances = Field(LedgerPanelView.BalancesName);
    private readonly TextBlock warning = Field(LedgerPanelView.WarningName);
    private readonly TextBlock status = Field(LedgerPanelView.StatusName);
    private readonly Button initialize = ActionButton(LedgerPanelView.InitializeName, LedgerPanelView.InitializeLabel);
    private readonly Button advance = ActionButton(LedgerPanelView.AdvanceName, LedgerPanelView.AdvanceLabel);
    private readonly Button close = ActionButton(LedgerPanelView.CloseName, LedgerPanelView.CloseLabel);
    private readonly StackPanel ledgerSection = new() { Spacing = 12 };

    private readonly TextBlock exchangeBoard = Field(LedgerPanelView.ExchangeBoardName);
    private readonly TextBlock exchangeReceipts = Field(LedgerPanelView.ExchangeReceiptsName);
    private readonly TextBlock exchangeAccess = Field("IfPanelExchangeAccess");
    private readonly TextBlock exchangeQuote = Field("IfPanelExchangeQuote");
    private readonly TextBlock exchangeCargo = Field("IfPanelExchangeCargo");
    private readonly TextBlock exchangePriceWarning = Field("IfPanelExchangePriceWarning");
    private readonly TextBlock exchangeFeedback = Field("IfPanelExchangeFeedback");
    private readonly ComboBox exchangeStation = new() { Name = "IfPanelExchangeStation" };
    private readonly ComboBox exchangeSide = new()
    {
        Name = "IfPanelExchangeSide", ItemsSource = new[] { "Buy", "Sell" }, SelectedIndex = 0
    };
    private readonly TextBox exchangeQuantity = new()
    {
        Name = LedgerPanelView.ExchangeQuantityName, MaxLength = 20, Watermark = "Whole units"
    };
    private readonly Button exchangeMax = ActionButton(LedgerPanelView.ExchangeMaxName, LedgerPanelView.ExchangeMaxLabel);
    private readonly (Button Button, long Units)[] exchangePresets = LedgerPanelView.ExchangePresets
        .Select(units => (ActionButton(LedgerPanelView.ExchangePresetName(units), LedgerPanelView.ExchangePresetLabel(units)),
            units)).ToArray();
    private readonly Button exchangeConfirm = ActionButton(LedgerPanelView.ExchangeConfirmName, LedgerPanelView.ExchangeBuyLabel);
    private int renderedQuantity = -1;
    private readonly ConfirmGesture confirmGesture = new();
    private readonly StackPanel exchangeEditor = new() { Spacing = 6, IsVisible = false };
    private readonly StackPanel acknowledgement = new() { Spacing = 6, IsVisible = false };
    private readonly ComboBox uncertainOrder = new() { Name = "IfPanelExchangeUncertainOrder" };
    private readonly TextBlock uncertainReceipt = Field("IfPanelExchangeUncertainReceipt");
    private readonly TextBlock acknowledgementPrompt = Field("IfPanelExchangeAcknowledgementPrompt");
    private readonly TextBlock acknowledgementFeedback = Field("IfPanelExchangeAcknowledgementFeedback");
    private readonly Button acknowledge = ActionButton(LedgerPanelView.ExchangeAcknowledgeName, LedgerPanelView.ExchangeAcknowledgeLabel);
    private readonly Button acknowledgeSave = ActionButton(LedgerPanelView.ExchangeSaveReportName, LedgerPanelView.SaveReportLabel);
    private readonly Button acknowledgeReview = ActionButton(LedgerPanelView.ExchangeReviewAcknowledgementName,
        LedgerPanelView.ExchangeReviewAcknowledgementLabel);
    private readonly Button acknowledgeConfirm = ActionButton(LedgerPanelView.ExchangeConfirmAcknowledgementName,
        LedgerPanelView.ExchangeConfirmAcknowledgementLabel);
    private readonly Button acknowledgeCancel = ActionButton(LedgerPanelView.ExchangeCancelAcknowledgementName, LedgerPanelView.EnableCancelLabel);
    private ExchangePanelView? renderedExchange;
    private IReadOnlyList<ExchangeBoardRow> exchangeRows = [];
    private IReadOnlyList<ExchangeUncertainReceipt> unresolved = [];
    private bool savingReport;
    // R01 N1 binding: "Set up ports". Shown only when ExchangeBindModel.Visible (opt-in on, native host installed).
    private readonly StackPanel bindSection = new() { Spacing = 6, IsVisible = false };
    private readonly TextBlock bindAccess = Field("IfPanelExchangeBindAccess");
    private readonly ComboBox bindStation = new() { Name = "IfPanelExchangeBindStation" };
    private readonly ComboBox bindCandidate = new() { Name = "IfPanelExchangeBindCandidate" };
    private readonly TextBlock bindDetail = Field("IfPanelExchangeBindDetail");
    private readonly TextBlock bindPrompt = Field("IfPanelExchangeBindPrompt");
    private readonly TextBlock bindFeedback = Field("IfPanelExchangeBindFeedback");
    private readonly TextBlock bindSurveyAge = Field("IfPanelExchangeBindSurveyAge");
    private readonly Button setUp = ActionButton(LedgerPanelView.ExchangeSetUpName, LedgerPanelView.ExchangeSetUpLabel);
    private readonly Button bindPort = ActionButton(LedgerPanelView.ExchangeBindName, LedgerPanelView.ExchangeBindLabel);
    private readonly Button rebindPort = ActionButton(LedgerPanelView.ExchangeRebindName, LedgerPanelView.ExchangeRebindLabel);
    private readonly Button bindApply = ActionButton(LedgerPanelView.ExchangeApplyBindName, LedgerPanelView.ExchangeApplyBindLabel);
    private readonly Button bindCancel = ActionButton(LedgerPanelView.ExchangeCancelBindName, LedgerPanelView.EnableCancelLabel);
    private readonly Button bindRefresh = ActionButton(LedgerPanelView.ExchangeRefreshBindName, LedgerPanelView.ExchangeRefreshBindLabel);
    // Copies the reason code and facts of the refusal on show. A button click only: no text box, nothing takes keyboard focus.
    private readonly Button copyDiagnostics = ActionButton(LedgerPanelView.ExchangeCopyDiagnosticsName, LedgerPanelView.ExchangeCopyDiagnosticsLabel);
    private readonly TextBlock copyStatus = Field("IfPanelExchangeCopyStatus");
    // Containers that cannot be ports are never pickable; this line and its read-only list say why.
    private readonly TextBlock hiddenSummary = Field("IfPanelExchangeHiddenSummary");
    private readonly Button hiddenWhy = ActionButton(LedgerPanelView.ExchangeWhyName, LedgerPanelView.ExchangeWhyLabel);
    private readonly TextBlock hiddenList = Field("IfPanelExchangeHiddenList");
    private IReadOnlyList<ExchangeBindStation> bindStations = [];
    private IReadOnlyList<ExchangeBindRow> bindRows = [];

    private readonly StackPanel notEnabledSection = new() { Spacing = 12 };
    private readonly TextBlock notEnabled = Field(LedgerPanelView.NotEnabledName);
    private readonly TextBlock enableStatus = Field(LedgerPanelView.EnableStatusName);
    private readonly Button enable = ActionButton(LedgerPanelView.EnableName, LedgerPanelView.EnableLabel);
    private readonly StackPanel confirm = new() { Spacing = 8, IsVisible = false };
    private readonly Button enableConfirm = ActionButton(LedgerPanelView.EnableConfirmName, LedgerPanelView.EnableConfirmLabel);
    private readonly Button enableCancel = ActionButton(LedgerPanelView.EnableCancelName, LedgerPanelView.EnableCancelLabel);

    private readonly TextBlock diagnosticsSummary = Field(LedgerPanelView.DiagnosticsSummaryName);
    private readonly TextBlock diagnosticsDetail = Field(LedgerPanelView.DiagnosticsDetailName);
    private readonly CheckBox verbose = Option(LedgerPanelView.VerboseName, "Verbose logging");
    private readonly CheckBox keepVerbose = Option(LedgerPanelView.KeepVerboseName, "Keep verbose logging on after a restart");
    private readonly TextBox note = new()
    {
        Name = LedgerPanelView.NoteName, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = 2000,
        MinHeight = LedgerPanelLayout.NoteMinHeight, MaxHeight = LedgerPanelLayout.NoteMaxHeight,
        Watermark = "What happened? (optional)"
    };
    private readonly Button saveReport = ActionButton(LedgerPanelView.SaveReportName, LedgerPanelView.SaveReportLabel);
    private readonly TextBlock reportStatus = Field(LedgerPanelView.ReportStatusName);

    private readonly TextBlock hotkey = Field(LedgerPanelView.HotkeyName);
    private readonly CheckBox allowUntested = Option(LedgerPanelView.AllowUntestedName, "Allow on untested build");
    private readonly CheckBox exchangeTrading = Option(LedgerPanelView.ExchangeTradingName, LedgerPanelView.ExchangeTradingOption);
    private readonly TextBlock settingsStatus = Field(LedgerPanelView.SettingsStatusName);
    private readonly TextBlock compatibility = Field("IfPanelCompatibility");

    private readonly TabControl tabs;
    private readonly TabItem exchangeTab;
    private LedgerPanelViewModel? model;
    private bool applying;
    private int wasDisposed;
    private ScrollViewer? wheelTarget;
    private double wheelStart;

    public LedgerPanelScreen()
    {
        Name = LedgerPanelView.ScreenName;
        var buttons = Buttons(initialize, advance);
        initialize.Click += (_, _) => model?.Invoke(LedgerHostAction.Initialize);
        advance.Click += (_, _) => model?.Invoke(LedgerHostAction.Advance);
        close.Click += (_, _) => model?.RequestClose();
        ledgerSection.Children.Add(Row("Mode", mode));
        ledgerSection.Children.Add(Row("Revision", revision));
        ledgerSection.Children.Add(Row("Current station", station));
        ledgerSection.Children.Add(Row("Simulated balances", balances));
        ledgerSection.Children.Add(warning);
        ledgerSection.Children.Add(status);
        ledgerSection.Children.Add(buttons);

        foreach (var combo in new[] { exchangeStation, exchangeSide, bindStation, bindCandidate })
            combo.DropDownOpened += (_, _) => CloseIfLocked(combo);
        exchangeStation.SelectionChanged += (_, _) => { if (!RevertLocked(exchangeStation)) ExchangeEdited(); };
        exchangeSide.SelectionChanged += (_, _) => { if (!RevertLocked(exchangeSide)) ExchangeEdited(); };
        // The property change, not TextChanged: it is raised inside the set, so the applying guard covers our own writes.
        exchangeQuantity.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) ExchangeEdited(); };
        exchangeMax.Click += (_, _) =>
        {
            if (OrderForm() is { } order) model?.ChooseMaxExchange(order.StationId, order.Side);
        };
        foreach (var (button, units) in exchangePresets)
            button.Click += (_, _) =>
            {
                if (OrderForm() is { } order) model?.ChooseExchange(order.StationId, order.Side, units);
            };
        // Tunnelled from the screen, handled or not, so the press is timed before any button sees it.
        AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space) confirmGesture.KeyDown((int)e.Key);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.KeyUpEvent, (_, e) => confirmGesture.KeyUp((int)e.Key),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.PointerPressedEvent, (_, _) => confirmGesture.PointerDown(),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        exchangeConfirm.LostFocus += (_, _) => confirmGesture.FocusLost();
        exchangeConfirm.Click += (_, _) => model?.ConfirmExchange(confirmGesture.StartedAt);
        exchangeEditor.Children.Add(Heading("Station"));
        exchangeEditor.Children.Add(exchangeStation);
        exchangeEditor.Children.Add(Heading("Order side"));
        exchangeEditor.Children.Add(exchangeSide);
        exchangeEditor.Children.Add(Heading("Whole units"));
        exchangeEditor.Children.Add(exchangeQuantity);
        exchangeEditor.Children.Add(Buttons([exchangeMax, .. exchangePresets.Select(preset => preset.Button)]));

        uncertainOrder.SelectionChanged += (_, _) =>
        {
            if (!applying) uncertainReceipt.Text = SelectedUncertain()?.Text ?? string.Empty;
        };
        acknowledge.Click += (_, _) =>
        {
            if (SelectedUncertain() is { } receipt) model?.OfferAcknowledgement(receipt.OrderId);
        };
        acknowledgeSave.Click += (_, _) => model?.SaveBugReport("Uncertain Exchange trade.");
        acknowledgeReview.Click += (_, _) => model?.ReviewAcknowledgement();
        acknowledgeConfirm.Click += (_, _) => model?.ConfirmAcknowledgement();
        acknowledgeCancel.Click += (_, _) => model?.CancelAcknowledgement();
        acknowledgement.Children.Add(Heading("Uncertain trade"));
        acknowledgement.Children.Add(uncertainOrder);
        acknowledgement.Children.Add(uncertainReceipt);
        acknowledgement.Children.Add(acknowledgementPrompt);
        acknowledgement.Children.Add(Buttons(acknowledge, acknowledgeSave, acknowledgeReview, acknowledgeConfirm, acknowledgeCancel));

        bindStation.SelectionChanged += (_, _) =>
        {
            if (RevertLocked(bindStation)) return;
            var index = bindStation.SelectedIndex;
            if (!applying && index >= 0 && index < bindStations.Count) model?.SelectBindStation(bindStations[index].Id);
        };
        bindCandidate.SelectionChanged += (_, _) =>
        {
            if (RevertLocked(bindCandidate)) return;
            var index = bindCandidate.SelectedIndex;
            if (!applying) model?.SelectBindCandidate(index >= 0 && index < bindRows.Count ? bindRows[index].PortKey : null);
        };
        setUp.Click += (_, _) => model?.OfferSetUp();
        bindPort.Click += (_, _) => model?.OfferBind();
        rebindPort.Click += (_, _) => model?.OfferBind();
        bindApply.Click += (_, _) => model?.ApplyBind();
        bindCancel.Click += (_, _) => model?.CancelBind();
        bindRefresh.Click += (_, _) => model?.RefreshBindCandidates();
        copyDiagnostics.Click += (_, _) => model?.CopyDiagnostics();
        copyDiagnostics.Focusable = false;
        hiddenWhy.Click += (_, _) => model?.ToggleBindHidden();
        hiddenWhy.Focusable = false;
        bindSection.Children.Add(Heading("Set up ports"));
        bindSection.Children.Add(bindAccess);
        bindSection.Children.Add(bindStation);
        bindSection.Children.Add(bindCandidate);
        bindSection.Children.Add(bindSurveyAge);
        bindSection.Children.Add(Buttons(hiddenWhy));
        bindSection.Children.Add(hiddenSummary);
        bindSection.Children.Add(hiddenList);
        bindSection.Children.Add(bindDetail);
        bindSection.Children.Add(bindPrompt);
        bindSection.Children.Add(Buttons(setUp, bindPort, rebindPort, bindRefresh, bindApply, bindCancel));
        bindSection.Children.Add(bindFeedback);
        bindSection.Children.Add(Buttons(copyDiagnostics));
        bindSection.Children.Add(copyStatus);

        notEnabled.Text = LedgerPanelView.NotEnabledText;
        confirm.Children.Add(new TextBlock { Text = LedgerEnableFlow.ConfirmTitle, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        confirm.Children.Add(new TextBlock { Text = LedgerEnableFlow.ConfirmText, TextWrapping = TextWrapping.Wrap });
        confirm.Children.Add(Buttons(enableConfirm, enableCancel));
        enable.Click += (_, _) => confirm.IsVisible = true;
        enableCancel.Click += (_, _) => confirm.IsVisible = false;
        enableConfirm.Click += (_, _) =>
        {
            confirm.IsVisible = false;
            model?.Enable();
        };
        notEnabledSection.Children.Add(notEnabled);
        notEnabledSection.Children.Add(Buttons(enable));
        notEnabledSection.Children.Add(confirm);
        notEnabledSection.Children.Add(enableStatus);

        verbose.IsCheckedChanged += (_, _) => DiagnosticsChanged();
        keepVerbose.IsCheckedChanged += (_, _) => DiagnosticsChanged();
        saveReport.Click += (_, _) => model?.SaveBugReport(note.Text);
        allowUntested.IsCheckedChanged += (_, _) =>
        {
            if (!applying) model?.SetAllowUntestedBuild(allowUntested.IsChecked == true);
        };
        exchangeTrading.IsCheckedChanged += (_, _) =>
        {
            if (!applying) model?.SetExchangeTrading(exchangeTrading.IsChecked == true);
        };

        tabs = new TabControl
        {
            Items =
            {
                Tab("Ledger", new StackPanel { Spacing = 12, Children = { compatibility, notEnabledSection, ledgerSection } }),
                (exchangeTab = Tab("Exchange", new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        new TextBlock
                        {
                            Name = LedgerPanelView.ExchangeExperimentalName, TextWrapping = TextWrapping.Wrap,
                            Text = LedgerPanelView.ExchangeExperimentalText
                        },
                        exchangeAccess, exchangeBoard, exchangeEditor, exchangeQuote, exchangeCargo, exchangePriceWarning, Buttons(exchangeConfirm), exchangeFeedback,
                        acknowledgement, acknowledgementFeedback, bindSection,
                        Heading("Recent receipts"), exchangeReceipts
                    }
                })),
                Tab("Diagnostics", new StackPanel
                {
                    Spacing = 10,
                    // The bug report comes first, so Save bug report is visible without scrolling.
                    Children =
                    {
                        Heading("Bug report"),
                        new TextBlock
                        {
                            TextWrapping = TextWrapping.Wrap,
                            Text = "Saves one zip with recent Industrial Frontier logs, an excerpt of the game log and a copy of the ledger. Personal " +
                                "paths and your user name are removed. Nothing is sent anywhere: attach the zip yourself."
                        },
                        note, Buttons(saveReport), reportStatus,
                        Heading("Ledger (read only)"), diagnosticsSummary, diagnosticsDetail,
                        Heading("Logging"), verbose, keepVerbose
                    }
                }),
                Tab("Settings", new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        Heading("Panel hotkey"), hotkey,
                        Heading("Compatibility"),
                        new TextBlock
                        {
                            TextWrapping = TextWrapping.Wrap,
                            Text = "On a game build this version was not tested on, ledger commands pause (reading still works). " +
                                "Turn this on to allow them anyway, at your own risk. Keep a backup of your saves."
                        },
                        allowUntested,
                        Heading("Frontier Exchange"),
                        new TextBlock { TextWrapping = TextWrapping.Wrap, Text = LedgerPanelView.ExchangeTradingText },
                        exchangeTrading, settingsStatus
                    }
                })
            }
        };
        Content = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromRgb(23, 31, 41)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(75, 96, 118)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(26),
            Width = LedgerPanelLayout.PanelWidth,
            MaxHeight = LedgerPanelLayout.PanelMaxHeight,
            Child = new DockPanel
            {
                Children =
                {
                    Docked(new TextBlock { Text = "Industrial Frontier", FontSize = 24, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) }, Dock.Top),
                    Docked(Buttons(close), Dock.Bottom),
                    tabs
                }
            }
        };
        // The theme's TextBox style sets a larger FontSize than the panel's body text, and its watermark template binds to
        // that size, so "What happened? (optional)" rendered larger than the text around it. A local binding to a body
        // text field's inherited size outranks the style and keeps the note and its watermark in the same style.
        note.Bind(TemplatedControl.FontSizeProperty, reportStatus.GetObservable(TextBlock.FontSizeProperty));
        exchangeQuantity.Bind(TemplatedControl.FontSizeProperty, exchangeQuote.GetObservable(TextBlock.FontSizeProperty));
        // Both passes see handled events too: the tunnel pass records where the open tab was, and the bubble pass
        // scrolls it only when nothing below (the tab's own ScrollViewer) already did.
        AddHandler(PointerWheelChangedEvent, OnWheelTunnel, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, OnWheelBubble, RoutingStrategies.Bubble, handledEventsToo: true);
        // The bind survey runs only while the Exchange tab is shown. SelectionChanged also bubbles up from the tabs'
        // combo boxes; the model only passes on a change of the shown state.
        tabs.SelectionChanged += (_, _) => model?.ShowExchangeTab(ReferenceEquals(tabs.SelectedItem, exchangeTab));
        // ScreenManager supplies the initial model in the base constructor.
        if (DataContext is LedgerPanelViewModel initial)
        {
            model = initial;
            initial.InitializeControls();
            initial.AttachScreen(this);
            initial.ShowExchangeTab(ReferenceEquals(tabs.SelectedItem, exchangeTab));
        }
    }

    /// <summary>A press that begins now, for a click raised without a pointer or key (the Dev panel driver).</summary>
    internal void PressNow() => confirmGesture.PointerDown();

    internal void ApplyExchange(ExchangeTabModel exchange)
    {
        applying = true;
        try
        {
            if (!ReferenceEquals(renderedExchange, exchange.Board))
                RenderExchangeBoard(exchange.Board);
            exchangeAccess.Text = exchange.ReadOnlyReason ?? string.Empty;
            exchangeAccess.IsVisible = exchange.ReadOnlyReason is not null;
            exchangeEditor.IsVisible = exchange.ReadOnlyReason is null;
            // The lists show the model's station and side (a held order's own), never a fresh screen's defaults.
            // Before Lock, which remembers the selection it holds.
            for (var index = 0; index < exchangeRows.Count; index++)
                if (exchangeRows[index].Station.Id == exchange.StationId) exchangeStation.SelectedIndex = index;
            if (exchange.StationId.Length > 0) exchangeSide.SelectedIndex = exchange.Side == TradeSide.Sell ? 1 : 0;
            Lock(exchangeStation, !exchange.CanEdit);
            Lock(exchangeSide, !exchange.CanEdit);
            exchangeQuantity.IsEnabled = exchange.CanEdit;
            if (renderedQuantity != exchange.QuantityVersion)
            {
                renderedQuantity = exchange.QuantityVersion;
                exchangeQuantity.Text = exchange.Quantity;
            }
            exchangeMax.IsEnabled = exchange.CanEdit && exchangeStation.SelectedIndex >= 0;
            foreach (var (button, _) in exchangePresets) button.IsEnabled = exchangeMax.IsEnabled;
            exchangeConfirm.IsEnabled = exchange.CanConfirm;
            exchangeConfirm.IsVisible = exchange.ReadOnlyReason is null;
            if (exchangeConfirm.Content is TextBlock confirmLabel)
                confirmLabel.Text = exchange.Side == TradeSide.Sell ? LedgerPanelView.ExchangeSellLabel : LedgerPanelView.ExchangeBuyLabel;

            var quote = exchange.Quote;
            exchangeCargo.Text = quote?.CargoText ?? string.Empty;
            exchangePriceWarning.Text = exchange.PriceWarning ?? string.Empty;
            exchangePriceWarning.IsVisible = exchange.PriceWarning is not null;
            exchangeQuote.Text = string.Join(Environment.NewLine,
                new[]
                    {
                        quote?.ConfirmText ?? quote?.QuoteText, quote?.Notice, exchange.LimitChange?.Text,
                        quote?.Refusal,
                        quote is null && exchange.CanEdit && exchange.Quantity.Length == 0 ? LedgerPanelView.ExchangeEnterQuantity : null
                    }
                    .Where(text => !string.IsNullOrWhiteSpace(text)));
            exchangeFeedback.Text = exchange.LastDiagnostics is { } traded
                ? exchange.Status + Environment.NewLine + "Reason: " + traded.Code : exchange.Status;
            RenderAcknowledgement(exchange);
        }
        finally { applying = false; }
    }

    private void RenderExchangeBoard(ExchangePanelView? board)
    {
        renderedExchange = board;
        var oldIndex = exchangeStation.SelectedIndex;
        var selectedId = oldIndex >= 0 && oldIndex < exchangeRows.Count ? exchangeRows[oldIndex].Station.Id : null;
        var previousRows = exchangeRows;
        exchangeRows = board?.Rows ?? [];
        if (!previousRows.Select(row => (row.Station.Id, row.Station.Name))
            .SequenceEqual(exchangeRows.Select(row => (row.Station.Id, row.Station.Name))))
        {
            exchangeStation.ItemsSource = exchangeRows.Select(row => row.Station.Name).ToArray();
            exchangeStation.SelectedIndex = exchangeRows.Count == 0 ? -1 : exchangeRows
                .Select((row, index) => (row.Station.Id, index)).FirstOrDefault(row => row.Id == selectedId).index;
        }
        exchangeBoard.Text = board is null ? string.Empty : string.Join(Environment.NewLine,
            new[] { FormattableString.Invariant($"Tick {board.Tick} · Player credits {board.Credits:N2} cr") }.Concat(
                board.Rows.Select(row => FormattableString.Invariant(
                    $"{row.Station.Name} · {row.Station.Demand} · Wants {row.Station.WantedUnits:N0} units · Bid {row.Bid} · Ask {row.Ask}{Environment.NewLine}{row.Port} · {row.Distance}"))));
        exchangeReceipts.Text = board?.Receipts is { Count: > 0 } receipts
            ? string.Join(Environment.NewLine, receipts) : "No station receipts.";
    }

    internal void ApplyBinding(ExchangeBindModel bind, bool canCopy = false, string copyText = "")
    {
        applying = true;
        try
        {
            bindSection.IsVisible = bind.Visible;
            if (!bindStations.SequenceEqual(bind.Stations))
            {
                bindStations = bind.Stations;
                bindStation.ItemsSource = bindStations.Select(s => s.PortKey is null ? $"{s.Name} · no port" : $"{s.Name} · port bound").ToArray();
            }
            bindStation.SelectedIndex = bindStations.Select((s, i) => (s.Id, i)).FirstOrDefault(s => s.Id == bind.SelectedStationId, (null!, -1)).Item2;
            if (!bindRows.SequenceEqual(bind.Candidates))
            {
                bindRows = bind.Candidates;
                bindCandidate.ItemsSource = bindRows.Select(r => r.Label).ToArray();
            }
            bindCandidate.SelectedIndex = bindRows.Select((r, i) => (r.PortKey, i)).FirstOrDefault(r => r.PortKey == bind.SelectedPortKey, (null!, -1)).Item2;

            var idle = bind.Stage == ExchangeBindStage.None;
            var confirming = bind.Stage is ExchangeBindStage.ConfirmSetUp or ExchangeBindStage.ConfirmBind;
            bindAccess.Text = bind.ReadOnlyReason ?? (bind.SetUpRequired ? "Set up the Frontier Exchange before binding ports." :
                bind.SurveyPending ? "Listing nearby containers…" :
                bind.SurveyUnavailable ? "Nearby containers could not be read. Try again in a moment." :
                bind.Settling ? ExchangeRefusalMessages.ConveyorSettling :
                bind.SelectedStation is not null && bindRows.Count == 0 && bind.Hidden.Count == 0
                    ? "No containers found within 50 m. Stand near a cargo container on a static grid." :
                bind.SelectedStation is not null && bindRows.Count == 0
                    ? "No nearby container can be a port right now." : string.Empty);
            hiddenSummary.Text = bind.HiddenSummary;
            hiddenSummary.IsVisible = hiddenWhy.IsVisible = bind.HiddenSummary.Length > 0;
            hiddenList.Text = bind.HiddenText;
            hiddenList.IsVisible = bind.HiddenText.Length > 0;
            bindAccess.IsVisible = bindAccess.Text.Length > 0;
            bindStation.IsVisible = bindCandidate.IsVisible = !bind.SetUpRequired;
            Lock(bindStation, !idle || bind.ReadOnlyReason is not null);
            Lock(bindCandidate, !idle || bind.ReadOnlyReason is not null);
            bindSurveyAge.Text = bind.SurveyAge;
            bindSurveyAge.IsVisible = bindSurveyAge.Text.Length > 0;
            bindDetail.Text = bind.SelectedCandidate?.Refusal is { } why && bind.ReasonLine.Length > 0
                ? why + Environment.NewLine + bind.ReasonLine : bind.SelectedCandidate?.Refusal ?? string.Empty;
            bindFeedback.Text = bind.ReasonLine.Length > 0 && bind.Status.Length > 0 && bind.SelectedCandidate is null
                ? bind.Status + Environment.NewLine + bind.ReasonLine : bind.Status;
            copyDiagnostics.IsVisible = canCopy;
            copyStatus.Text = copyText;
            copyStatus.IsVisible = copyText.Length > 0;
            bindPrompt.Text = bind.Prompt;
            setUp.IsVisible = bind.SetUpRequired && idle;
            setUp.IsEnabled = bind.CanSetUp;
            bindPort.IsVisible = !bind.SetUpRequired && idle && bind.SelectedStation is { PortKey: null };
            bindPort.IsEnabled = bind.CanBind;
            rebindPort.IsVisible = !bind.SetUpRequired && idle && bind.SelectedStation is { PortKey: not null };
            rebindPort.IsEnabled = bind.CanRebind;
            bindRefresh.IsVisible = !bind.SetUpRequired && idle;
            bindRefresh.IsEnabled = bind.ReadOnlyReason is null;
            bindApply.IsVisible = bindCancel.IsVisible = confirming;
        }
        finally { applying = false; }
    }

    private ExchangeUncertainReceipt? SelectedUncertain()
    {
        var index = uncertainOrder.SelectedIndex;
        return index >= 0 && index < unresolved.Count ? unresolved[index] : null;
    }

    private void RenderAcknowledgement(ExchangeTabModel exchange)
    {
        if (!unresolved.SequenceEqual(exchange.UncertainReceipts))
        {
            var selected = SelectedUncertain()?.OrderId;
            unresolved = exchange.UncertainReceipts;
            uncertainOrder.ItemsSource = unresolved.Select(receipt =>
                $"{receipt.StationId} [{receipt.OrderId.ToString("N")[16..24]}]").ToArray();
            uncertainOrder.SelectedIndex = unresolved.Count == 0 ? -1 : unresolved
                .Select((receipt, index) => (receipt.OrderId, index)).FirstOrDefault(item => item.OrderId == selected).index;
        }

        var stage = exchange.AcknowledgementStage;
        var offeringReport = stage == ExchangeAcknowledgementStage.OfferReport;
        var confirming = stage == ExchangeAcknowledgementStage.Confirm;
        acknowledgement.IsVisible = unresolved.Count > 0;
        uncertainOrder.IsVisible = unresolved.Count > 1 && stage == ExchangeAcknowledgementStage.None;
        uncertainReceipt.Text = (exchange.SelectedUncertainReceipt ?? SelectedUncertain())?.Text ?? string.Empty;
        acknowledgementPrompt.Text = stage switch
        {
            ExchangeAcknowledgementStage.OfferReport => string.Join(Environment.NewLine,
                "The port change could not be verified. Save a bug report to preserve the evidence before continuing.",
                reportStatus.Text),
            ExchangeAcknowledgementStage.Confirm =>
                "Acknowledge this trade and allow the ledger to resume when safe? No goods or credits will be refunded or replaced.",
            ExchangeAcknowledgementStage.Submitting => string.Empty,
            _ => "The port change could not be verified."
        };
        acknowledge.IsVisible = exchange.CanAcknowledge && stage == ExchangeAcknowledgementStage.None;
        acknowledgeSave.IsVisible = acknowledgeReview.IsVisible = offeringReport;
        acknowledgeSave.IsEnabled = acknowledgeReview.IsEnabled = !savingReport;
        acknowledgeConfirm.IsVisible = confirming;
        acknowledgeCancel.IsVisible = offeringReport || confirming;
        acknowledgementFeedback.Text = exchange.AcknowledgementStatus;
    }

    // SE2's theme draws a disabled ComboBox as a blank grey box (the selected text disappears), so a selection that must
    // not change while an order or a bind is being confirmed is locked instead of disabled: the combo keeps showing its
    // value, dims, and ignores pointer and focus. A change that still gets through (keyboard focus held from before the
    // lock) is put back at once, before the model sees it.
    private readonly Dictionary<ComboBox, int> lockedSelection = [];

    private void Lock(ComboBox combo, bool locked)
    {
        combo.IsEnabled = true;
        combo.IsHitTestVisible = combo.Focusable = !locked;
        combo.Opacity = locked ? LedgerPanelLayout.LockedOpacity : 1;
        if (!locked)
        {
            lockedSelection.Remove(combo);
            return;
        }
        combo.IsDropDownOpen = false;
        lockedSelection[combo] = combo.SelectedIndex;
        // Keyboard focus held from before the lock could still open the drop-down (F4, Alt+Down) or step the selection.
        if (combo.IsKeyboardFocusWithin) TopLevel.GetTopLevel(combo)?.FocusManager?.ClearFocus();
    }

    // A locked combo's drop-down never stays open, however it was opened.
    private void CloseIfLocked(ComboBox combo)
    {
        if (lockedSelection.ContainsKey(combo)) combo.IsDropDownOpen = false;
    }

    private bool RevertLocked(ComboBox combo)
    {
        if (applying || !lockedSelection.TryGetValue(combo, out var index) || combo.SelectedIndex == index) return false;
        applying = true;
        try { combo.SelectedIndex = index; }
        finally { applying = false; }
        return true;
    }

    private (string StationId, TradeSide Side)? OrderForm()
    {
        var index = exchangeStation.SelectedIndex;
        return index >= 0 && index < exchangeRows.Count
            ? (exchangeRows[index].Station.Id, exchangeSide.SelectedIndex == 1 ? TradeSide.Sell : TradeSide.Buy)
            : null;
    }

    // The live preview: every change of station, side or quantity reprices the order. Nothing runs per frame.
    private void ExchangeEdited()
    {
        if (!applying && OrderForm() is { } order)
            model?.PreviewExchange(order.StationId, order.Side, exchangeQuantity.Text);
    }

    internal bool WasDisposed => Volatile.Read(ref wasDisposed) != 0;

    internal void Apply(LedgerPanel.Presentation presentation)
    {
        var view = presentation.View;
        var extras = presentation.Extras;
        applying = true;
        try
        {
            mode.Text = view.Mode;
            revision.Text = view.Revision;
            station.Text = view.Station;
            balances.Text = view.Balances;
            warning.Text = view.Warning;
            status.Text = view.Status;
            initialize.IsEnabled = view.CommandsAllowed;
            // Player build: hidden and disabled, but still in the tree under its name for the lifecycle checks.
            advance.IsEnabled = view.CommandsAllowed && view.AdvanceShown;
            advance.IsVisible = view.AdvanceShown;
            initialize.IsVisible = view.InitializeShown; // still in the tree (named) for the drivers; hidden once it cannot apply

            ledgerSection.IsVisible = extras.LedgerPresent;
            notEnabledSection.IsVisible = !extras.LedgerPresent;
            compatibility.Text = extras.CompatibilityBanner ?? string.Empty;
            compatibility.IsVisible = !extras.LedgerPresent && !string.IsNullOrEmpty(extras.CompatibilityBanner);
            enable.IsEnabled = extras.EnableUnavailable is null;
            if (extras.EnableUnavailable is not null) confirm.IsVisible = false;
            enableStatus.Text = extras.EnableUnavailable is { } why && extras.EnableStatus.Length == 0 ? why : extras.EnableStatus;

            diagnosticsSummary.Text = extras.DiagnosticsSummary;
            diagnosticsDetail.Text = extras.DiagnosticsDetail;
            verbose.IsChecked = extras.VerboseLogging;
            keepVerbose.IsChecked = extras.KeepVerboseOn;
            keepVerbose.IsEnabled = extras.VerboseLogging;
            saveReport.IsEnabled = !extras.ReportBusy;
            savingReport = extras.ReportBusy;
            reportStatus.Text = extras.ReportStatus;

            hotkey.Text = $"{extras.Hotkey} opens and closes this panel. To change it, set \"hotkey\": {{ \"togglePanel\": \"Ctrl+Alt+P\" }} " +
                "in settings.json (the IndustrialFrontier folder next to your saves) and restart the game. It needs Ctrl or Alt.";
            allowUntested.IsChecked = extras.AllowUntestedBuild;
            exchangeTrading.IsChecked = extras.ExchangeTrading;
            settingsStatus.Text = extras.SettingsStatus;
        }
        finally { applying = false; }
    }

    // The open tab's ScrollViewer: every tab's content is one (see Tab).
    private ScrollViewer? OpenTabScroller() => (tabs.SelectedItem as TabItem)?.Content as ScrollViewer;

    private void OnWheelTunnel(object? sender, PointerWheelEventArgs e)
    {
        wheelTarget = OpenTabScroller();
        wheelStart = wheelTarget?.Offset.Y ?? 0;
    }

    // A wheel over the title, the tab strip, the Close row or a gap the theme does not hit-test still scrolls the
    // open tab, and so does a wheel event something below marked handled without scrolling. A text box that
    // scrolled its own text keeps the event.
    private void OnWheelBubble(object? sender, PointerWheelEventArgs e)
    {
        var target = wheelTarget;
        wheelTarget = null;
        if (target is null || !ReferenceEquals(target, OpenTabScroller()) || WasDisposed || State != ScreenLifetimeState.Open) return;
        if (target.Offset.Y != wheelStart) return;
        if (e.Handled && e.Source is Visual source && source.FindAncestorOfType<TextBox>(includeSelf: true) is not null) return;
        var next = LedgerPanelLayout.WheelOffset(target.Offset.Y, e.Delta.Y, target.Extent.Height, target.Viewport.Height);
        if (next == target.Offset.Y) return;
        target.Offset = new Vector(target.Offset.X, next);
        e.Handled = true;
    }

    private void DiagnosticsChanged()
    {
        if (applying) return;
        var on = verbose.IsChecked == true;
        keepVerbose.IsEnabled = on;
        model?.SetDiagnostics(new DiagnosticsSettings(on, on && keepVerbose.IsChecked == true));
    }

    protected override void OnDispose()
    {
        Volatile.Write(ref wasDisposed, 1);
        model = null;
        base.OnDispose();
    }

    private static TextBlock Field(string name) => new() { Name = name, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Heading(string text) => new()
    {
        Text = text, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0)
    };

    // Every tab's content scrolls vertically inside the panel's bounded height and never sideways, so text wraps to
    // the panel width. The scroll bar stays shown so the player can see there is more. The header text is sized on
    // its own TextBlock: a FontSize on the TabItem would also be inherited by the tab's content.
    private static TabItem Tab(string header, Control content) => new()
    {
        Header = new TextBlock { Text = header, FontSize = LedgerPanelLayout.TabHeaderFontSize },
        Content = new ScrollViewer
        {
            Content = content,
            Padding = new Thickness(0, 8, 12, 8),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            AllowAutoHide = false
        }
    };

    // The only way the panel makes a button. No fixed Width or Height: the button sizes to its label, at least
    // ButtonMinWidth wide and padded on both sides. The label wraps to a second line (then trims) instead of being
    // shrunk by the theme, because its width stays within the theme's content box.
    private static Button ActionButton(string name, string label) => new()
    {
        Name = name,
        MinWidth = LedgerPanelLayout.ButtonMinWidth,
        Padding = new Thickness(LedgerPanelLayout.ButtonPaddingHorizontal, LedgerPanelLayout.ButtonPaddingVertical),
        HorizontalAlignment = HorizontalAlignment.Left,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
        Content = new TextBlock
        {
            Text = label,
            FontSize = LedgerPanelLayout.ButtonFontSize,
            MaxWidth = LedgerPanelLayout.ButtonTextMaxWidth,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = LedgerPanelLayout.ButtonTextMaxLines,
            TextAlignment = TextAlignment.Center
        }
    };

    // Check box text wraps instead of running past the panel edge.
    private static CheckBox Option(string name, string label) => new()
    {
        Name = name,
        Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }
    };

    private static Control Docked(Control control, Dock dock)
    {
        DockPanel.SetDock(control, dock);
        return control;
    }

    private static WrapPanel Buttons(params Button[] buttons)
    {
        var panel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var button in buttons)
        {
            button.Margin = new Thickness(0, 0, 8, 8);
            panel.Children.Add(button);
        }
        return panel;
    }

    private static StackPanel Row(string label, TextBlock field) => new()
    {
        Spacing = 2,
        Children = { new TextBlock { Text = label, FontWeight = FontWeight.SemiBold }, field }
    };
}

internal sealed class LedgerPanelViewModel : ScreenViewModel
{
    private readonly LedgerPanelActions actions;
    private LedgerPanel.Presentation displayed;
    private LedgerPanelScreen? screen;
    private int closeRequested;
    private bool exchangeTabShown;
    private readonly ExchangeTabModel exchange;
    private readonly ExchangeBindModel binding;

    internal LedgerPanelViewModel(IViewModelFactory factory, LedgerPanel.Presentation initial, ExchangeTabModel exchange,
        ExchangeBindModel binding, LedgerPanelActions actions)
        : base(factory)
    {
        displayed = initial;
        this.exchange = exchange;
        this.binding = binding;
        exchange.Apply(initial.Exchange);
        binding.Apply(initial.Binding);
        this.actions = actions;
        NeedsGeneralUIInput = true;
        AllowsInputBelowUI = false;
        // AllowsInputBelowUI only blocks input layers below the UI layer. The HUD toolbar screen's input context sits on
        // a higher layer and claims the mouse wheel (next/previous tile) before Avalonia sees it, so the screen manager
        // must deactivate the input contexts of the screens below this one while it is open, as Keen's Options screen does.
        AllowsInputFromLowerScreens = false;
        KeepsOtherScreensVisible = true;
        DisposeOnClosingAction = true;
    }

    internal void AttachScreen(LedgerPanelScreen view)
    {
        screen = view;
        screen.Apply(displayed);
        exchange.Open();
        screen.ApplyExchange(exchange);
        screen.ApplyBinding(binding, CanCopyDiagnostics, copyStatus);
    }

    // The screen's own input context. The panel hotkey is read from the raw keyboard by LedgerPanel, so this
    // action has no key mapping; it only gives the screen the context the screen manager expects.
    internal void InitializeControls()
    {
        if (InputContext is not null) return;
        InitializeInputContext([LedgerPanel.ToggleAction]);
        InputContext.SetHandler<bool>(LedgerPanel.ToggleAction, (_, _) => RequestClose(), ControlActivationFlags.Start);
    }

    internal void Apply(LedgerPanel.Presentation updated)
    {
        displayed = updated;
        screen?.Apply(updated);
        exchange.Apply(updated.Exchange);
        screen?.ApplyExchange(exchange);
        binding.Apply(updated.Binding);
        screen?.ApplyBinding(binding, CanCopyDiagnostics, copyStatus);
    }

    private string copyStatus = string.Empty;

    private bool CanCopyDiagnostics
    {
        get
        {
            var any = binding.CurrentDiagnostics is not null || binding.CopyableDiagnostics.Count > 0 || exchange.LastDiagnostics is not null;
            if (!any) copyStatus = string.Empty; // a stale "Copied" never outlives the diagnostics it was about
            return any;
        }
    }

    // UI thread, a button click. Copies the reason code and facts of the refusal(s) on show (the bind refusal, then the last
    // refused trade) as one short text block through the engine's clipboard. Nothing is focused or opened.
    internal void CopyDiagnostics()
    {
        if (IsClosing) return;
        var version = typeof(LedgerPanelViewModel).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "unknown";
        var blocks = binding.CopyableDiagnostics.Prepend(binding.CurrentDiagnostics).Append(exchange.LastDiagnostics).Where(d => d is not null).Distinct()
            .Select(d => d!.ToBlock(version)).ToArray();
        if (blocks.Length == 0) { copyStatus = string.Empty; RenderExchange(); return; }
        // The clipboard call completes later; its outcome comes back on the UI thread. A panel closed meanwhile ignores it.
        var text = string.Join(Environment.NewLine + Environment.NewLine, blocks);
        actions.CopyText(text, copied =>
        {
            if (IsClosing) return;
            copyStatus = copied ? CopiedText : CopyFailedText + Environment.NewLine + text;
            RenderExchange();
        });
    }

    internal const string CopiedText = "Copied";
    internal const string CopyFailedText = "Couldn't copy; select the text below instead";

    internal void RequestClose() => SignalWantsClose();

    internal bool IsClosing => Volatile.Read(ref closeRequested) != 0;

    internal void Invoke(LedgerHostAction action)
    {
        var shown = displayed;
        LedgerPanelView.Invoke(action, shown.View, IsClosing, allowed => actions.Command(this, allowed, shown));
    }

    internal void Enable()
    {
        if (!IsClosing && !displayed.Extras.LedgerPresent && displayed.Extras.EnableUnavailable is null) actions.Enable(this);
    }

    internal void SaveBugReport(string? note)
    {
        if (!IsClosing) actions.SaveBugReport(this, string.IsNullOrWhiteSpace(note) ? null : note);
    }

    internal void SetDiagnostics(DiagnosticsSettings settings)
    {
        if (!IsClosing) actions.SetDiagnostics(settings);
    }

    internal void SetAllowUntestedBuild(bool allow)
    {
        if (!IsClosing) actions.SetAllowUntestedBuild(allow);
    }

    internal void SetExchangeTrading(bool enabled)
    {
        if (!IsClosing) actions.SetExchangeTrading(enabled);
    }

    internal void PreviewExchange(string stationId, TradeSide side, string? quantity)
    {
        if (IsClosing) return;
        exchange.Preview(stationId, side, quantity, NewNonce());
        screen?.ApplyExchange(exchange);
    }

    internal void ChooseExchange(string stationId, TradeSide side, long units)
    {
        if (IsClosing) return;
        exchange.Choose(stationId, side, units, NewNonce());
        screen?.ApplyExchange(exchange);
    }

    internal void ChooseMaxExchange(string stationId, TradeSide side)
    {
        if (IsClosing) return;
        exchange.ChooseMax(stationId, side, NewNonce());
        screen?.ApplyExchange(exchange);
    }

    internal void ConfirmExchange(long pressedAt)
    {
        if (IsClosing) return;
        var confirmation = exchange.BeginConfirm(pressedAt);
        screen?.ApplyExchange(exchange);
        if (confirmation is not null) actions.SubmitExchange(this, confirmation);
    }

    internal void OfferAcknowledgement(Guid orderId)
    {
        if (IsClosing) return;
        exchange.OfferAcknowledgement(orderId);
        RenderExchange();
    }

    internal void ReviewAcknowledgement()
    {
        if (IsClosing || displayed.Extras.ReportBusy) return;
        exchange.ReviewAcknowledgement();
        RenderExchange();
    }

    internal void CancelAcknowledgement()
    {
        if (IsClosing) return;
        exchange.CancelAcknowledgement();
        RenderExchange();
    }

    internal void ConfirmAcknowledgement()
    {
        if (IsClosing) return;
        var acknowledgement = exchange.BeginAcknowledgement();
        RenderExchange();
        if (acknowledgement is not null) actions.AcknowledgeExchange(this, acknowledgement);
    }

    internal void RenderExchange()
    {
        screen?.ApplyExchange(exchange);
        screen?.ApplyBinding(binding, CanCopyDiagnostics, copyStatus);
    }

    // UI thread. Passes on only a change: the panel tells the host, which surveys only while the tab is shown.
    internal void ShowExchangeTab(bool shown)
    {
        if (shown == exchangeTabShown || (shown && IsClosing)) return;
        exchangeTabShown = shown;
        actions.ShowBindView(this, shown);
    }

    internal void RefreshBindCandidates()
    {
        if (!IsClosing) actions.RefreshBindSurvey(this);
    }

    // R01 N1 binding: every write waits for the player's explicit Apply after the confirmation prompt.
    internal void SelectBindStation(string stationId)
    {
        if (IsClosing) return;
        binding.SelectStation(stationId);
        RenderExchange();
    }

    internal void ToggleBindHidden()
    {
        if (IsClosing) return;
        binding.ToggleHidden();
        RenderExchange();
    }

    internal void SelectBindCandidate(string? portKey)
    {
        if (IsClosing) return;
        binding.SelectCandidate(portKey);
        RenderExchange();
    }

    internal void OfferSetUp()
    {
        if (IsClosing) return;
        binding.OfferSetUp();
        RenderExchange();
    }

    internal void OfferBind()
    {
        if (IsClosing) return;
        binding.OfferBind();
        RenderExchange();
    }

    internal void CancelBind()
    {
        if (IsClosing) return;
        binding.Cancel();
        RenderExchange();
    }

    internal void ApplyBind()
    {
        if (IsClosing) return;
        if (binding.Stage == ExchangeBindStage.ConfirmSetUp)
        {
            var request = binding.BeginSetUp();
            RenderExchange();
            if (request is not null) actions.SubmitSetUp(this, request);
        }
        else
        {
            var request = binding.BeginBind();
            RenderExchange();
            if (request is not null) actions.SubmitBind(this, request);
        }
    }

    internal static ulong NewNonce()
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        ulong nonce;
        do
        {
            System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
            nonce = BitConverter.ToUInt64(bytes);
        } while (nonce == 0);
        return nonce;
    }

    protected override void SignalWantsClose()
    {
        if (Interlocked.Exchange(ref closeRequested, 1) != 0) return;
        if (Dispatcher.UIThread.CheckAccess()) base.SignalWantsClose();
        else Dispatcher.UIThread.Post(() => base.SignalWantsClose(), DispatcherPriority.Background);
    }

    public override void OnClosing()
    {
        Volatile.Write(ref closeRequested, 1);
        ShowExchangeTab(false);
        base.OnClosing();
    }

    protected override void OnDispose()
    {
        screen = null;
        actions.Disposed(this);
        base.OnDispose();
    }
}
