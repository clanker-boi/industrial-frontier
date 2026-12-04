using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Keen.VRage.Input;
using Keen.VRage.UI.Screens;
using Keen.VRage.UI.Shared.ViewModels;

namespace IndustrialFrontier.SE2.Plugin;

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
    private LedgerPanelViewModel? model;
    private int wasDisposed;

    public LedgerPanelScreen()
    {
        Name = LedgerPanelView.ScreenName;
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var button in new[] { initialize, advance, close })
        {
            button.Margin = new Thickness(0, 0, 8, 8);
            buttons.Children.Add(button);
        }
        initialize.Click += (_, _) => model?.Invoke(LedgerHostAction.Initialize);
        advance.Click += (_, _) => model?.Invoke(LedgerHostAction.Advance);
        close.Click += (_, _) => model?.RequestClose();
        Content = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromRgb(23, 31, 41)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(75, 96, 118)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(26),
            Width = 560,
            MaxHeight = 540,
            Child = new ScrollViewer
            {
                Content = new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        new TextBlock { Text = "Industrial Frontier", FontSize = 24, FontWeight = FontWeight.SemiBold },
                        Row("Mode", mode), Row("Revision", revision), Row("Current station", station),
                        Row("Simulated balances", balances), warning, status, buttons
                    }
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

    internal void Apply(PanelView view)
    {
        mode.Text = view.Mode;
        revision.Text = view.Revision;
        station.Text = view.Station;
        balances.Text = view.Balances;
        warning.Text = view.Warning;
        status.Text = view.Status;
        initialize.IsEnabled = advance.IsEnabled = view.CommandsAllowed;
    }

    protected override void OnDispose()
    {
        Volatile.Write(ref wasDisposed, 1);
        model = null;
        base.OnDispose();
    }

    private static TextBlock Field(string name) => new() { Name = name, TextWrapping = TextWrapping.Wrap };

    private static StackPanel Row(string label, TextBlock field) => new()
    {
        Spacing = 2,
        Children = { new TextBlock { Text = label, FontWeight = FontWeight.SemiBold }, field }
    };
}

internal sealed class LedgerPanelViewModel : ScreenViewModel
{
    private readonly Action<LedgerPanelViewModel, LedgerHostAction, LedgerPanel.Presentation> command;
    private readonly Action<LedgerPanelViewModel> disposed;
    private LedgerPanel.Presentation displayed;
    private LedgerPanelScreen? screen;
    private int closeRequested;

    internal LedgerPanelViewModel(IViewModelFactory factory, LedgerPanel.Presentation initial,
        Action<LedgerPanelViewModel, LedgerHostAction, LedgerPanel.Presentation> command,
        Action<LedgerPanelViewModel> disposed) : base(factory)
    {
        displayed = initial;
        this.command = command;
        this.disposed = disposed;
        NeedsGeneralUIInput = true;
        AllowsInputBelowUI = false;
        KeepsOtherScreensVisible = true;
        DisposeOnClosingAction = true;
    }

    internal void AttachScreen(LedgerPanelScreen view)
    {
        screen = view;
        screen.Apply(displayed.View);
    }

    internal void InitializeControls()
    {
        if (InputContext is not null) return;
        InitializeInputContext([LedgerPanel.ToggleAction]);
        InputContext.SetHandler<bool>(LedgerPanel.ToggleAction, (_, _) => RequestClose(), ControlActivationFlags.Start);
    }

    internal void Apply(LedgerPanel.Presentation updated)
    {
        displayed = updated;
        screen?.Apply(updated.View);
    }

    internal void RequestClose() => SignalWantsClose();

    internal bool IsClosing => Volatile.Read(ref closeRequested) != 0;

    internal void Invoke(LedgerHostAction action)
    {
        if (!IsClosing && displayed.View.CommandsAllowed) command(this, action, displayed);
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
        disposed(this);
        base.OnDispose();
    }
}
