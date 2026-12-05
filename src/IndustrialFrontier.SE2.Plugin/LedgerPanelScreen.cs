using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Keen.VRage.Input;
using Keen.VRage.UI.Screens;
using Keen.VRage.UI.Shared.ViewModels;

namespace IndustrialFrontier.SE2.Plugin;

/// <summary>
/// The panel screen: Ledger (state, commands, and Enable for a world without the ledger), Diagnostics (a
/// read-only ledger view, verbose logging, Save bug report) and Settings (hotkey, Allow on untested build).
/// </summary>
public sealed class LedgerPanelScreen : ScreenView
{
    private readonly TextBlock mode = Field(LedgerPanelView.ModeName);
    private readonly TextBlock revision = Field(LedgerPanelView.RevisionName);
    private readonly TextBlock station = Field(LedgerPanelView.StationName);
    private readonly TextBlock balances = Field(LedgerPanelView.BalancesName);
    private readonly TextBlock warning = Field(LedgerPanelView.WarningName);
    private readonly TextBlock status = Field(LedgerPanelView.StatusName);
    private readonly Button initialize = new() { Name = LedgerPanelView.InitializeName, Content = "Initialize" };
    private readonly Button advance = new() { Name = LedgerPanelView.AdvanceName, Content = "Advance one tick" };
    private readonly Button close = new() { Name = LedgerPanelView.CloseName, Content = "Close" };
    private readonly StackPanel ledgerSection = new() { Spacing = 12 };

    private readonly StackPanel notEnabledSection = new() { Spacing = 12 };
    private readonly TextBlock notEnabled = Field(LedgerPanelView.NotEnabledName);
    private readonly TextBlock enableStatus = Field(LedgerPanelView.EnableStatusName);
    private readonly Button enable = new() { Name = LedgerPanelView.EnableName, Content = "Enable Industrial Frontier for this world" };
    private readonly StackPanel confirm = new() { Spacing = 8, IsVisible = false };
    private readonly Button enableConfirm = new() { Name = LedgerPanelView.EnableConfirmName, Content = "Enable and reload" };
    private readonly Button enableCancel = new() { Name = LedgerPanelView.EnableCancelName, Content = "Cancel" };

    private readonly TextBlock diagnosticsSummary = Field(LedgerPanelView.DiagnosticsSummaryName);
    private readonly TextBlock diagnosticsDetail = Field(LedgerPanelView.DiagnosticsDetailName);
    private readonly CheckBox verbose = new() { Name = LedgerPanelView.VerboseName, Content = "Verbose logging" };
    private readonly CheckBox keepVerbose = new() { Name = LedgerPanelView.KeepVerboseName, Content = "Keep verbose logging on after a restart" };
    private readonly TextBox note = new()
    {
        Name = LedgerPanelView.NoteName, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = 2000, Height = 70,
        Watermark = "Optional: what happened? (included in the report)"
    };
    private readonly Button saveReport = new() { Name = LedgerPanelView.SaveReportName, Content = "Save bug report" };
    private readonly TextBlock reportStatus = Field(LedgerPanelView.ReportStatusName);

    private readonly TextBlock hotkey = Field(LedgerPanelView.HotkeyName);
    private readonly CheckBox allowUntested = new() { Name = LedgerPanelView.AllowUntestedName, Content = "Allow on untested build" };
    private readonly TextBlock settingsStatus = Field(LedgerPanelView.SettingsStatusName);
    private readonly TextBlock compatibility = Field("IfPanelCompatibility");

    private LedgerPanelViewModel? model;
    private bool applying;
    private int wasDisposed;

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

        var tabs = new TabControl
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
            Width = 620,
            MaxHeight = 640,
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

    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) };

    private static TabItem Tab(string header, Control content) => new()
    {
        Header = header,
        Content = new ScrollViewer { Content = content, Padding = new Thickness(0, 8, 12, 8) }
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
