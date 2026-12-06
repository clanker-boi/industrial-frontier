using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keen.VRage.Input;
using Keen.VRage.UI.Screens;
using Keen.VRage.UI.Shared.ViewModels;

namespace IndustrialFrontier.SE2.Plugin;

/// <summary>
/// The panel screen: Ledger (state, commands, and Enable for a world without the ledger), Diagnostics (a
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
    private readonly TextBlock settingsStatus = Field(LedgerPanelView.SettingsStatusName);
    private readonly TextBlock compatibility = Field("IfPanelCompatibility");

    private readonly TabControl tabs;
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

        tabs = new TabControl
        {
            Items =
            {
                Tab("Ledger", new StackPanel { Spacing = 12, Children = { compatibility, notEnabledSection, ledgerSection } }),
                Tab("Diagnostics", new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        Heading("Ledger (read only)"), diagnosticsSummary, diagnosticsDetail,
                        Heading("Logging"), verbose, keepVerbose,
                        Heading("Bug report"),
                        new TextBlock
                        {
                            TextWrapping = TextWrapping.Wrap,
                            Text = "Saves one zip with recent Industrial Frontier logs, an excerpt of the game log and a copy of the ledger. Personal " +
                                "paths and your user name are removed. Nothing is sent anywhere: attach the zip yourself."
                        },
                        note, Buttons(saveReport), reportStatus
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
                        allowUntested, settingsStatus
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
        // Both passes see handled events too: the tunnel pass records where the open tab was, and the bubble pass
        // scrolls it only when nothing below (the tab's own ScrollViewer) already did.
        AddHandler(PointerWheelChangedEvent, OnWheelTunnel, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, OnWheelBubble, RoutingStrategies.Bubble, handledEventsToo: true);
        // ScreenManager supplies the initial model in the base constructor.
        if (DataContext is LedgerPanelViewModel initial)
        {
            model = initial;
            initial.InitializeControls();
            initial.AttachScreen(this);
        }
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
            initialize.IsEnabled = advance.IsEnabled = view.CommandsAllowed;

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
            reportStatus.Text = extras.ReportStatus;

            hotkey.Text = $"{extras.Hotkey} opens and closes this panel. To change it, set \"hotkey\": {{ \"togglePanel\": \"Ctrl+Alt+P\" }} " +
                "in settings.json (the IndustrialFrontier folder next to your saves) and restart the game. It needs Ctrl or Alt.";
            allowUntested.IsChecked = extras.AllowUntestedBuild;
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

    internal LedgerPanelViewModel(IViewModelFactory factory, LedgerPanel.Presentation initial, LedgerPanelActions actions)
        : base(factory)
    {
        displayed = initial;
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
    }

    internal void RequestClose() => SignalWantsClose();

    internal bool IsClosing => Volatile.Read(ref closeRequested) != 0;

    internal void Invoke(LedgerHostAction action)
    {
        if (!IsClosing && displayed.View.CommandsAllowed) actions.Command(this, action, displayed);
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

    protected override void SignalWantsClose()
    {
        if (Interlocked.Exchange(ref closeRequested, 1) != 0) return;
        if (Dispatcher.UIThread.CheckAccess()) base.SignalWantsClose();
        else Dispatcher.UIThread.Post(() => base.SignalWantsClose(), DispatcherPriority.Background);
    }

    public override void OnClosing()
    {
        Volatile.Write(ref closeRequested, 1);
        base.OnClosing();
    }

    protected override void OnDispose()
    {
        screen = null;
        actions.Disposed(this);
        base.OnDispose();
    }
}
