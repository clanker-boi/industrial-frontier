using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using IndustrialFrontier.Core;
using Keen.Game2.Client.UI.Shared.SystemNotification;
using Keen.Game2.Client.UI.InGame;
using Keen.Game2.Client.UI.Library;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Input;
using Keen.VRage.Core.Platform;
using Keen.VRage.DCS.Components;
using Keen.VRage.Input;
using Keen.VRage.Input.EngineComponents;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Utils;
using Keen.VRage.UI.EngineComponents;
using Keen.VRage.UI.Screens;
using Keen.VRage.UI.Shared.ViewModels;

namespace IndustrialFrontier.SE2.Plugin;

/// <summary>
/// The Industrial Frontier panel. Session discovery runs on the engine queue at the lifecycle probe's cadence;
/// immutable presentations are applied on Avalonia. R00.5 phase 4: it binds to every loaded world, opens on a
/// raw-device hotkey (no game key mapping is added or changed).
/// </summary>
internal sealed class LedgerPanel(Action<string> report, PanelHotkey configuredHotkey,
    IExchangePanelHost? exchangeHost = null, IExchangeBindHost? bindHost = null) : IDisposable
{
    internal sealed record Presentation(PanelView View, LedgerHostCommands.Host? Host, long Revision, PanelExtras Extras,
        ExchangeTabInput Exchange, ExchangeBindInput Binding);

    internal sealed record PanelExtras(
        bool LedgerPresent,
        string? EnableUnavailable,
        string EnableStatus,
        string DiagnosticsSummary,
        string DiagnosticsDetail,
        string ReportStatus,
        bool ReportBusy,
        bool VerboseLogging,
        bool KeepVerboseOn,
        string Hotkey,
        bool AllowUntestedBuild,
        bool ExchangeTrading,
        string SettingsStatus,
        string? CompatibilityBanner);

    private sealed record ClientRoute(Session Client, IViewModelFactory Factory,
        SharedUIComponent? SharedUI, IScreenManager? Screens, GameInputProcessorComponent? Input);

    // Input names (KeyboardInputs) resolved once per chosen chord; replaced whole, read by the input thread.
    private sealed record Chord(PanelHotkey Hotkey, IReadOnlyDictionary<string, InputId> Ids);

    internal static readonly InputActionDefinition ToggleAction = new(LocKey.FromString("Industrial Frontier panel"));
    private ClientRoute? route;
    private GameCoreScene? scene;
    private string? feedback;
    private Presentation? lastPresentation;
    private int disposed;
    private LedgerPanelViewModel? model;
    private IDisposable? screenHandle;
    private bool closing;
    private Chord? chord;
    private readonly PanelHotkeyEdge edge = new();
    private InputDeviceManager? devices;
    private Action<InputDeviceManager>? inputHandler;
    private int inputErrorLogged;
    private int focusErrorLogged;
    private Session? announcedFor;
    private (LedgerEnableStage Stage, string? Message) lastEnable;
    private readonly PanelAutoOpen openAfterEnable = new(); // engine queue only
    private string reportStatus = string.Empty;
    private bool reportBusy;
    private string settingsStatus = string.Empty;
    private readonly IExchangePanelHost exchange = exchangeHost ?? UnavailableExchangePanelHost.Instance;
    // Kept across screen close/reopen. Only the UI thread accesses the workflow state.
    private readonly ExchangeTabModel exchangeTab = new();
    private bool exchangeReadErrorLogged;
    // R01 N1 binding: unavailable until N1c installs the retail adapter. Gated like trading by IFExchangeTrading: setting
    // up and binding create Exchange state, which only the opted-in, in-development Exchange can use.
    private readonly IExchangeBindHost binder = bindHost ?? UnavailableExchangeBindHost.Instance;
    private readonly ExchangeBindModel bindTab = new();
    private bool bindReadErrorLogged;
    // Written on the UI thread, read on the engine queue: the open screen shows its Exchange tab (the set-up and bind
    // view). The bind survey is asked for only while it does (W2 item 10: a 50 m scan costs 5 to 9 ms near a big base).
    private volatile bool bindViewOpen;
    private bool bindViewErrorLogged;

    // Called on the engine queue, at the lifecycle probe's one-second cadence.
    internal void Update(GameCoreScene? currentScene)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        scene = currentScene;
        EnsureInput();
        var client = scene?.GameClient?.TryGet<WorldSessionComponent>()?.OwnedSession;
        if (client is not { IsUnloading: false }) client = null;
        if (!ReferenceEquals(route?.Client, client))
        {
            DetachRoute();
            if (client is not null) BindRoute(scene!, client);
        }
        AnnounceHotkey();
        AnnounceEnableResult();
        Refresh();
        OpenAfterEnable();
        if (route is not null) OnUi(ExpireExchangeWaits);
    }

    // UI thread, once per refresh tick: a submission whose completion was lost stops waiting after the models' bounded
    // timeout (monotonic clock). Nothing is resubmitted; a late completion no longer matches and is ignored.
    private void ExpireExchangeWaits()
    {
        if (Volatile.Read(ref disposed) != 0) return;
        var expired = exchangeTab.Expire() | bindTab.Expire();
        if (expired && model is { IsClosing: false } live) live.RenderExchange();
    }

    private void BindRoute(GameCoreScene currentScene, Session client)
    {
        var factory = client.SessionComponents.TryGet<ViewModelFactorySessionComponent>(StringId.Get("IViewModelFactory"));
        var factoryLookup = "IViewModelFactory tag";
        if (factory is null)
        {
            factory = client.SessionComponents.TryGet<ViewModelFactorySessionComponent>();
            factoryLookup = "untagged session component";
        }
        if (factory is null) return;

        var shared = client.TryGet<SharedUIComponent>();
        var lookup = "client session service";
        if (shared is null)
        {
            shared = currentScene.Engine?.TryGet<SharedUIComponent>();
            lookup = "engine entity component";
        }
        var screens = shared is null ? EngineComponent.TryGet<UIEngineComponent>()?.ScreenManager : null;
        if (shared is null && screens is null) return;
        if (shared is null) lookup = "UIEngineComponent screen manager";

        var input = client.TryGet<GameInputProcessorComponent>();
        Volatile.Write(ref route, new ClientRoute(client, factory, shared, screens, input));
        report($"Ledger panel screen route bound via {lookup}. Factory resolved via {factoryLookup}.");
        ChooseHotkey(input);
    }

    // Owner decision Q8: Ctrl+Shift+I (or the settings.json chord); when a game control already uses that chord,
    // Ctrl+Shift+Home. The game's own mapping is only read, never changed.
    private void ChooseHotkey(GameInputProcessorComponent? input)
    {
        var shared = 0;
        bool Conflicts(PanelHotkey candidate)
        {
            if (input is null) return false;
            var conflict = false;
            foreach (var pair in input.Mapping)
            {
                var names = pair.Key.Inputs.Select(id => KeyboardInputs.TryGetName(id, out var name) ? name : null).ToArray();
                switch (candidate.Classify(names))
                {
                    case HotkeyConflict.Conflict: conflict = true; break;
                    case HotkeyConflict.SharesKey: if (candidate == configuredHotkey) shared++; break;
                }
            }
            return conflict;
        }
        PanelHotkey chosen;
        string reason;
        try { (chosen, reason) = PanelHotkey.Choose(configuredHotkey, Conflicts); }
        catch (Exception ex)
        {
            (chosen, reason) = (configuredHotkey, $"the control check failed ({ex.GetType().Name})");
        }
        var ids = new Dictionary<string, InputId>(StringComparer.Ordinal);
        foreach (var name in chosen.InputNames)
        {
            if (KeyboardInputs.TryGetInputFromName("Keyboard::" + name) is { } id) ids[name] = id;
            else
            {
                report($"Ledger panel hotkey {chosen} has no keyboard input named {name}; the hotkey is off.");
                Volatile.Write(ref chord, null);
                return;
            }
        }
        Volatile.Write(ref chord, new Chord(chosen, ids));
        report($"Ledger panel hotkey: {chosen} ({reason}){(input is null ? "; the game's controls were not available to check" : string.Empty)}" +
            $"{(shared > 0 ? $"; {shared} game control(s) use {configuredHotkey.Key} alone, which still fires with the chord" : string.Empty)}.");
    }

    private void EnsureInput()
    {
        if (inputHandler is not null) return;
        try
        {
            if (!VRageCore.HasValue) return;
            // Before the first client session the input component may not exist yet: try again next time, quietly.
            var manager = Singleton<VRageCore>.Instance.Engine?.Get<InputEngineComponent>()?.DeviceManager;
            if (manager is null) return;
            inputHandler = OnInput;
            manager.OnBeforeProcessInput += inputHandler;
            devices = manager;
        }
        catch (Exception ex)
        {
            inputHandler = null;
            if (route is not null && Interlocked.Exchange(ref inputErrorLogged, 1) == 0) report($"Ledger panel hotkey unavailable ({ex.GetType().Name}).");
        }
    }

    // The game's input thread, once per input update, before game controls are processed. Reads key state only.
    private void OnInput(InputDeviceManager manager)
    {
        try
        {
            var current = Volatile.Read(ref chord);
            var keyboard = manager.Keyboard;
            var down = current is not null && keyboard is not null && Volatile.Read(ref route) is not null &&
                current.Hotkey.IsDown(name => current.Ids.TryGetValue(name, out var id) && keyboard.GetDigitalState(id));
            if (!edge.Update(down) || !WindowActive()) return;
            LedgerHostCommands.Dispatch(() => Toggle(fromHotkey: true), report);
        }
        catch (Exception ex)
        {
            if (Interlocked.Exchange(ref inputErrorLogged, 1) == 0) report($"Ledger panel hotkey failed ({ex.GetType().Name}).");
        }
    }

    // Fails closed: when the window state cannot be read, the hotkey does nothing (logged once).
    private bool WindowActive()
    {
        try { return Singleton<VRageCore>.Instance.Engine.Single<IPlatformWindows>().Window.IsActive; }
        catch (Exception ex)
        {
            if (Interlocked.Exchange(ref focusErrorLogged, 1) == 0) report($"Ledger panel hotkey ignored: window state unavailable ({ex.GetType().Name}).");
            return false;
        }
    }

    // UI thread. A focused text box (chat, a name field, the panel's own note) owns the keys. Fails closed: when
    // focus cannot be determined (an unknown app lifetime, no top level, an exception), the hotkey is treated as
    // typed into a text box and ignored (logged once).
    private bool TextInputFocused()
    {
        try
        {
            Visual? root = Application.Current?.ApplicationLifetime switch
            {
                ISingleViewApplicationLifetime single => single.MainView,
                IClassicDesktopStyleApplicationLifetime desktop => desktop.MainWindow,
                _ => null
            };
            var focus = root is null ? null : TopLevel.GetTopLevel(root)?.FocusManager;
            if (focus is null)
            {
                if (Interlocked.Exchange(ref focusErrorLogged, 1) == 0) report("Ledger panel hotkey ignored: keyboard focus unavailable.");
                return true;
            }
            return focus.GetFocusedElement() is TextBox;
        }
        catch (Exception ex)
        {
            if (Interlocked.Exchange(ref focusErrorLogged, 1) == 0) report($"Ledger panel hotkey ignored: keyboard focus unavailable ({ex.GetType().Name}).");
            return true;
        }
    }

    // Once per loaded world: a HUD line naming the key, so the panel (and Enable) can be found.
    private void AnnounceHotkey()
    {
        if (route is not { } selected || ReferenceEquals(announcedFor, selected.Client) || Volatile.Read(ref chord) is not { } current) return;
        if (ShowHudLine(selected.Client, $"Loaded. Press {current.Hotkey} for the panel.")) announcedFor = selected.Client;
    }

    private void AnnounceEnableResult()
    {
        var status = LedgerEnable.Status;
        if (status == lastEnable) return;
        lastEnable = status;
        if (status.Stage == LedgerEnableStage.Completed) openAfterEnable.Arm();
        else openAfterEnable.Cancel();
        if (status.Stage is not (LedgerEnableStage.Completed or LedgerEnableStage.Failed) || route is not { } selected) return;
        ShowHudLine(selected.Client, status.Message ?? status.Stage.ToString());
    }

    // R02: once after the Enable reload. It only creates the panel inside the game's own UI, as the hotkey does:
    // nothing activates or raises the game window. Waits for the reloaded world's route, ledger host and HUD; the
    // completion toast above is the fallback when they do not show up.
    private void OpenAfterEnable()
    {
        if (!openAfterEnable.Pending) return;
        var selected = route;
        var ready = selected is not null && LedgerHostCommands.FindHost(scene, out _) is not null &&
            (selected.Client.TryGet<InGameUI>() is not null ||
             selected.Client.SessionComponents.TryGet<SessionInGameUISessionComponent>() is not null);
        if (!openAfterEnable.TryTake(ready)) return;
        var initial = Compose();
        OnUi(() =>
        {
            if (model is null) ToggleOnUi(selected!, initial, fromHotkey: false, onExchangeTab: true);
        });
    }

    private bool ShowHudLine(Session client, string text)
    {
        try
        {
            var ui = client.TryGet<InGameUI>() ?? client.SessionComponents.TryGet<SessionInGameUISessionComponent>();
            if (ui is null) return false;
            // A plain-text toast: a LocKey HUD line would look the text up as a localization key and log a
            // missing-key warning, which the game treats as a diagnostic report.
            OnUi(() => ui.DisplayNotification(new NotificationViewModel("Industrial Frontier", text, TimeSpan.FromSeconds(8))));
            return true;
        }
        catch (Exception ex)
        {
            report($"Ledger panel notification failed ({ex.GetType().Name}).");
            return true; // do not retry every second
        }
    }

    // Engine queue only. No screen is constructed until there is a client factory and route.
    internal bool Toggle() => Toggle(fromHotkey: false);

#if IF_DEV_HOOKS
    // DEV BUILD ONLY: the toggle the hotkey runs once it has read the chord (OnInput), text-box focus check included.
    internal bool ToggleAsHotkey() => Toggle(fromHotkey: true);

    internal (bool Open, bool ExchangeTab) PanelState() =>
        Volatile.Read(ref model) is { IsClosing: false } live ? (true, live.ExchangeTabShown) : (false, false);
#endif

    private bool Toggle(bool fromHotkey)
    {
        if (Volatile.Read(ref disposed) != 0 || route is not { } selected) return false;
        var initial = Compose();
        OnUi(() => ToggleOnUi(selected, initial, fromHotkey));
        return true;
    }

    private Presentation Compose()
    {
        var host = LedgerHostCommands.FindHost(scene, out var gate);
        var state = host?.State ?? LedgerHostCommands.FindState(scene);
        var snapshot = state?.Capture();
        var present = gate != LedgerHostCommands.HostGate.NoLedgerComponent;
        var refusal = LedgerHostCommands.RefusalFor(gate) switch
        {
            LedgerCommandRefusal.None => null,
            _ when !present => null,
            LedgerCommandRefusal.MultiplayerUnsupported => "Ledger commands are disabled in multiplayer and listen-server sessions.",
            LedgerCommandRefusal.DedicatedServerUnsupported => "Ledger commands are disabled on dedicated servers.",
            var reason => $"Ledger commands unavailable. {reason}."
        };
        // Phase 6: on an untested game build, commands pause (unless the player opted in); reading stays on.
        var paused = LedgerRuntime.CommandsPaused;
        var banner = LedgerRuntime.CompatibilityBanner;
        var view = LedgerPanelView.Format(snapshot, feedback, host is not null && !paused, refusal, banner);
        var diagnostics = LedgerDiagnosticsView.Format(snapshot);
        var enable = LedgerEnable.Status;
        var unavailable = present ? null : LedgerEnable.Unavailable(scene);
        var settings = PlayerDiagnostics.Settings;
        var trading = settings.ExchangeTradingFor(snapshot?.Ledger?.WorldBindingId ?? Guid.Empty);
        var extras = new PanelExtras(
            present,
            unavailable,
            enable.Stage == LedgerEnableStage.Idle ? string.Empty : enable.Message ?? enable.Stage.ToString(),
            LedgerPanelView.DiagnosticsSummary(diagnostics),
            LedgerPanelView.DiagnosticsDetail(diagnostics),
            reportStatus,
            reportBusy,
            settings.Diagnostics.VerboseLogging,
            settings.Diagnostics.KeepVerboseOn,
            Volatile.Read(ref chord)?.Hotkey.ToString() ?? configuredHotkey.ToString(),
            LedgerRuntime.AllowUntestedBuild,
            trading,
            settingsStatus,
            banner);
        var exchangeBlocked = snapshot?.Mode switch
        {
            LedgerSessionMode.Uninitialized => LedgerCommandRefusal.Uninitialized,
            LedgerSessionMode.Rejected when snapshot.InitStatus == WorldLedgerDecodeStatus.FutureVersion =>
                LedgerCommandRefusal.UpdateRequired,
            LedgerSessionMode.Rejected => LedgerCommandRefusal.Rejected,
            _ when host is null => LedgerHostCommands.RefusalFor(gate),
            // R01 D2: the Exchange stays off on an untested build even when "Allow on untested build" lifts the pause.
            _ when paused || LedgerRuntime.ExchangePaused => LedgerCommandRefusal.UntestedGameBuild,
            LedgerSessionMode.Quarantined => LedgerCommandRefusal.Quarantined,
            _ => LedgerHostCommands.RefusalFor(gate)
        };
        var generation = state?.SessionGeneration ?? Guid.Empty;
        var ports = CaptureExchangePorts(snapshot?.Ledger, generation);
        var exchangeInput = new ExchangeTabInput(snapshot?.Ledger, generation, ports, trading,
            exchange.IsTradingAvailable, exchangeBlocked);
        var bindInput = new ExchangeBindInput(snapshot?.Ledger, generation,
            trading && BindViewOpen() ? CaptureBindCandidates(snapshot?.Ledger, generation) : null,
            trading, binder.IsBindingAvailable, exchangeBlocked);
        return new(view, host, snapshot?.Revision ?? -1, extras, exchangeInput, bindInput);
    }

    // Engine queue. The screen is open, not closing, and shows its Exchange tab.
    private bool BindViewOpen() => bindViewOpen && Volatile.Read(ref model) is { IsClosing: false };

    private PortBindSurveyRead? CaptureBindCandidates(WorldLedger? ledger, Guid generation)
    {
        if (ledger?.Exchange is null || generation == Guid.Empty || !binder.IsBindingAvailable) return null;
        try
        {
            var read = binder.CaptureBindCandidates(ledger, generation);
            var previous = lastPresentation?.Binding.Survey?.Survey;
            return read is not null && previous is not null && PortBindSurvey.SameFacts(previous, read.Survey)
                ? read with { Survey = previous } : read;
        }
        catch (Exception ex)
        {
            if (!bindReadErrorLogged)
            {
                report($"Exchange bind candidates unavailable ({ex.GetType().Name}).");
                bindReadErrorLogged = true;
            }
            return null;
        }
    }

    private IReadOnlyList<ExchangePortView> CaptureExchangePorts(WorldLedger? ledger, Guid generation)
    {
        if (ledger?.Exchange is not { } configured || generation == Guid.Empty) return [];
        try
        {
            var ports = exchange.CapturePorts(ledger, generation).Select(observed => ExchangePortView.FromObservation(
                observed.StationId, configured.ItemDefinitionId, observed.Observation, observed.DistanceMeters)).ToArray();
            var previous = lastPresentation?.Exchange;
            return previous is not null && previous.Ports.SequenceEqual(ports) ? previous.Ports : ports;
        }
        catch (Exception ex)
        {
            if (!exchangeReadErrorLogged)
            {
                report($"Exchange port observations unavailable ({ex.GetType().Name}).");
                exchangeReadErrorLogged = true;
            }
            return [];
        }
    }

    private void Refresh()
    {
        if (route is not { } selected) return;
        var current = Compose();
        if (current == lastPresentation) return;
        lastPresentation = current;
        OnUi(() =>
        {
            if (ReferenceEquals(Volatile.Read(ref route), selected)) model?.Apply(current);
        });
    }

    private void ToggleOnUi(ClientRoute selected, Presentation initial, bool fromHotkey, bool onExchangeTab = false)
    {
        if (Volatile.Read(ref disposed) != 0 || !ReferenceEquals(Volatile.Read(ref route), selected)) return;
        if (fromHotkey && TextInputFocused()) return;
        if (model is not null)
        {
            CloseOnUi();
            return;
        }
        var next = new LedgerPanelViewModel(selected.Factory, initial, exchangeTab, bindTab, new LedgerPanelActions(
            Request, OnModelDisposed, Enable, SaveBugReport, SetDiagnostics, SetAllowUntestedBuild, SetExchangeTrading,
            SubmitExchange, AcknowledgeExchange, SubmitSetUp, SubmitBind, ShowBindView, RefreshBindSurvey, CopyText))
        {
            OpenOnExchangeTab = onExchangeTab
        };
        Volatile.Write(ref model, next);
        try
        {
            screenHandle = selected.SharedUI is { } shared
                ? shared.CreateScreen<LedgerPanelScreen>(next, showCursor: true, ScreenLayer.Normal, false, false)
                : selected.Screens!.CreateAndAddScreen<LedgerPanelScreen>(next, ScreenLayer.Normal, false, false);
        }
        catch
        {
            Volatile.Write(ref model, null);
            throw;
        }
    }

    private bool IsActive(LedgerPanelViewModel source) => Volatile.Read(ref disposed) == 0 && !Volatile.Read(ref closing) &&
        !source.IsClosing && ReferenceEquals(Volatile.Read(ref model), source);

    private void Request(LedgerPanelViewModel source, LedgerHostAction action, Presentation displayed)
    {
        if (displayed.Host is not { } host) return;
        LedgerHostCommands.Queue(host, action, displayed.Revision, () => IsActive(source), message =>
        {
            feedback = message;
            Refresh();
        }, report);
    }

    private void SubmitExchange(LedgerPanelViewModel source, ExchangeConfirmation confirmation) =>
        RunExchangeCommand<StationTradeResult>(source, confirmation.SessionGeneration,
            (maySubmit, completed) => exchange.Submit(confirmation, maySubmit, completed),
            refusal => new StationTradeResult(refusal, null, null, null, false, false, null, null, []),
            result => exchangeTab.Complete(confirmation, result, LedgerPanelViewModel.NewNonce()));

    private void AcknowledgeExchange(LedgerPanelViewModel source, ExchangeAcknowledgement acknowledgement) =>
        RunExchangeCommand<StationAcknowledgeResult>(source, acknowledgement.SessionGeneration,
            (maySubmit, completed) => exchange.Acknowledge(acknowledgement, maySubmit, completed),
            refusal => new StationAcknowledgeResult(refusal, null, null, null, false, false),
            result => exchangeTab.CompleteAcknowledgement(acknowledgement, result));

    // R01 N1 binding. The host wakes the economy tick after an accepted set-up (R01 N1d, ExchangeHost), on the server
    // scene right after the command; the panel does not wake it again. A bind or rebind does not change the tick.
    private void SubmitSetUp(LedgerPanelViewModel source, ExchangeSetUpRequest request) =>
        RunExchangeCommand<LedgerCommandResult>(source, request.SessionGeneration,
            (maySubmit, completed) => binder.SubmitSetUp(request, maySubmit, completed),
            refusal => new LedgerCommandResult(refusal, null, null, null),
            result => bindTab.CompleteSetUp(request, result), () => binder.IsBindingAvailable);

    private void SubmitBind(LedgerPanelViewModel source, PortBindRequest request) =>
        RunExchangeCommand<PortBindResult>(source, request.SessionGeneration,
            (maySubmit, completed) => binder.SubmitBind(request, maySubmit, completed),
            refusal => new PortBindResult(refusal, PortBindRefusal.None, null, null, null, false),
            result => bindTab.CompleteBind(request, result), () => binder.IsBindingAvailable);

    // UI thread: the screen's Exchange tab was shown or hidden (or the screen went away). The host surveys only while it
    // is shown; opening it measures one at once, and the engine-queue refresh queued here picks it up within a frame.
    private void ShowBindView(LedgerPanelViewModel source, bool shown)
    {
        if (ReferenceEquals(model, source)) SetBindView(shown && IsActive(source));
    }

    // UI thread: the player pressed Refresh list. One survey at the next refresh, whatever the host's interval.
    private void RefreshBindSurvey(LedgerPanelViewModel source)
    {
        if (!IsActive(source) || !bindViewOpen) return;
        if (TellBinder(binder.RequestBindSurvey)) RefreshSoon();
    }

    // UI thread: the "Copy diagnostics" button. The engine's own clipboard call: it only sets the clipboard text, so it
    // opens nothing, takes no focus and reads nothing back. It returns a task, which is observed off the UI thread and the
    // outcome handed back to the UI thread (LedgerHostCommands.Dispatch); the UI thread never waits on it.
    private void CopyText(string text, Action<bool> done)
    {
        Keen.VRage.Library.Threading.Task copying;
        try { copying = Singleton<VRageCore>.Instance.Engine.Single<IPlatformWindows>().SetClipboardTextAsync(text); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            report($"Copy diagnostics failed ({ex.GetType().Name}).");
            done(false);
            return;
        }
        _ = ObserveCopy(copying, done);
    }

    // The engine's task is its own awaitable (no ContinueWith): awaited here so the UI thread never waits, then the outcome
    // is handed to the UI thread through the same dispatch every panel callback uses.
    private async System.Threading.Tasks.Task ObserveCopy(Keen.VRage.Library.Threading.Task copying, Action<bool> done)
    {
        var copied = false;
        try
        {
            await copying;
            copied = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            report($"Copy diagnostics failed ({ex.GetType().Name}).");
        }
        LedgerHostCommands.Dispatch(() => done(copied), report);
    }

    private void SetBindView(bool open)
    {
        if (bindViewOpen == open) return;
        bindViewOpen = open;
        if (TellBinder(() => binder.SetBindViewOpen(open)) && open) RefreshSoon();
    }

    private bool TellBinder(Action tell)
    {
        try
        {
            tell();
            return true;
        }
        catch (Exception ex)
        {
            if (!bindViewErrorLogged)
            {
                report($"Exchange bind view update failed ({ex.GetType().Name}).");
                bindViewErrorLogged = true;
            }
            return false;
        }
    }

    // A recompose on the engine queue (as Update does), so a requested survey is queued now rather than at the next tick.
    private void RefreshSoon() => LedgerHostCommands.Dispatch(() =>
    {
        if (Volatile.Read(ref disposed) == 0) Refresh();
    }, report);

    private void RunExchangeCommand<TResult>(LedgerPanelViewModel source, Guid sessionGeneration,
        Action<Func<bool>, Action<TResult?>> submit, Func<LedgerCommandRefusal, TResult> refuse, Action<TResult?> complete,
        Func<bool>? available = null)
        where TResult : class
    {
        var routeAtSubmit = Volatile.Read(ref route);
        var completed = 0;
        bool SameRoute() => routeAtSubmit is not null && ReferenceEquals(Volatile.Read(ref route), routeAtSubmit);
        bool MaySubmit() => SameRoute() && IsActive(source) && PlayerDiagnostics.ExchangeTrading &&
            !LedgerRuntime.ExchangePaused && (available?.Invoke() ?? exchange.IsTradingAvailable);

        void Deliver(Presentation? updated, TResult? result) => OnUi(() =>
        {
            if (!SameRoute() || Volatile.Read(ref disposed) != 0) return;
            if (updated is not null) exchangeTab.Apply(updated.Exchange);
            if (updated is not null) bindTab.Apply(updated.Binding);
            complete(result);
            if (model is { IsClosing: false } live)
            {
                if (updated is not null) live.Apply(updated);
                else live.RenderExchange();
            }
        });

        void Complete(TResult? result)
        {
            if (Interlocked.Exchange(ref completed, 1) != 0) return;
            LedgerHostCommands.Dispatch(() =>
            {
                if (SameRoute()) Deliver(Compose(), result);
            }, report, () => Deliver(null, result));
        }

        LedgerHostCommands.Dispatch(() =>
        {
            if (!SameRoute()) return;
            var current = LedgerHostCommands.FindHost(scene, out var gate);
            var refusal = !MaySubmit() ? LedgerCommandRefusal.NotReady
                : current is null ? LedgerHostCommands.RefusalFor(gate)
                : current.State.SessionGeneration != sessionGeneration ? LedgerCommandRefusal.StaleSessionGeneration
                : LedgerCommandRefusal.None;
            if (refusal != LedgerCommandRefusal.None)
            {
                Complete(refuse(refusal));
                return;
            }

            try { submit(MaySubmit, Complete); }
            catch (Exception ex)
            {
                report($"Exchange submission outcome unavailable ({ex.GetType().Name}).");
                Complete(null);
            }
        }, report, () => Complete(null));
    }

    // UI thread: the player confirmed the warning. The panel closes so the save and reload run unobstructed.
    private void Enable(LedgerPanelViewModel source)
    {
        if (!IsActive(source)) return;
        LedgerHostCommands.Dispatch(() =>
        {
            if (Volatile.Read(ref disposed) != 0) return;
            if (!LedgerEnable.TryStart(scene, report)) feedback = LedgerEnable.Unavailable(scene) ?? "Enable could not start.";
            Refresh();
        }, report);
        CloseOnUi();
    }

    // UI thread click; the snapshot is taken on the engine queue and the zip is written on a worker thread.
    private void SaveBugReport(LedgerPanelViewModel source, string? note)
    {
        if (!IsActive(source)) return;
        LedgerHostCommands.Dispatch(() =>
        {
            if (reportBusy || Volatile.Read(ref disposed) != 0) return;
            var host = LedgerHostCommands.FindHost(scene, out var gate);
            var snapshot = (host?.State ?? LedgerHostCommands.FindState(scene))?.Capture();
            BugReportSnapshot captured;
            try
            {
                captured = PlayerDiagnostics.Capture(snapshot, SessionType(gate), RunningGame(),
                    PlayerDiagnostics.Settings.Diagnostics, note, DateTimeOffset.UtcNow);
            }
            catch (Exception ex)
            {
                reportStatus = $"The bug report could not be prepared ({ex.GetType().Name}).";
                Refresh();
                return;
            }
            reportBusy = true;
            reportStatus = "Saving the bug report...";
            Refresh();
            PlayerDiagnostics.SaveBugReportAsync(captured).ContinueWith(task => LedgerHostCommands.Dispatch(() =>
            {
                reportBusy = false;
                reportStatus = task.IsCompletedSuccessfully
                    ? $"Saved: {task.Result.ZipPath}"
                    : $"The bug report could not be saved ({task.Exception?.GetBaseException().GetType().Name ?? "cancelled"}).";
                report(task.IsCompletedSuccessfully ? "Bug report saved." : reportStatus);
                Refresh();
            }, report), TaskScheduler.Default);
        }, report);
    }

    private void SetDiagnostics(DiagnosticsSettings settings) => PlayerDiagnostics.QueueSettingsChange(() =>
    {
        var saved = PlayerDiagnostics.SetDiagnostics(settings);
        report($"Diagnostics settings: verbose {settings.VerboseLogging}, keep on {settings.KeepVerboseOn}{(saved ? string.Empty : " (settings.json not written)")}.");
        LedgerHostCommands.Dispatch(() =>
        {
            settingsStatus = saved ? string.Empty : "settings.json could not be written; the change applies to this session only.";
            Refresh();
        }, report);
    }, report);

    private void SetAllowUntestedBuild(bool allow) => PlayerDiagnostics.QueueSettingsChange(() =>
    {
        var saved = PlayerDiagnostics.SetAllowUntestedBuild(allow);
        report($"Allow on untested build: {allow}{(saved ? string.Empty : " (settings.json not written)")}.");
        LedgerHostCommands.Dispatch(() =>
        {
            settingsStatus = saved ? string.Empty : "settings.json could not be written; the change applies to this session only.";
            Refresh();
        }, report);
    }, report);

    // R01 v0.2.0: the Frontier Exchange opt-in (experimental, simulated credits). The host re-reads the flag before every
    // read and submission; the per-world Enable and the untested-build pause still apply.
    private void SetExchangeTrading(bool enabled) => PlayerDiagnostics.QueueSettingsChange(() =>
    {
        var saved = PlayerDiagnostics.SetExchangeTrading(enabled);
        report($"Frontier Exchange trading (experimental): {enabled}{(saved ? string.Empty : " (settings.json not written)")}.");
        LedgerHostCommands.Dispatch(() =>
        {
            settingsStatus = saved ? string.Empty : "settings.json could not be written; the change applies to this session only.";
            Refresh();
        }, report);
    }, report);

    private static string SessionType(LedgerHostCommands.HostGate gate) => gate switch
    {
        LedgerHostCommands.HostGate.Multiplayer => "Multiplayer",
        LedgerHostCommands.HostGate.DedicatedServer => "DedicatedServer",
        LedgerHostCommands.HostGate.NoScene or LedgerHostCommands.HostGate.NoGameServer => "NoWorld",
        _ => "SinglePlayer"
    };

    private static string RunningGame()
    {
        try { return typeof(VRageCore).Assembly.GetName().Version?.ToString() ?? PlayerDiagnostics.UnknownValue; }
        catch (Exception) { return PlayerDiagnostics.UnknownValue; }
    }

    private void CloseOnUi()
    {
        if (closing || screenHandle is null) return;
        Volatile.Write(ref closing, true);
        screenHandle.Dispose();
    }

    private void OnModelDisposed(LedgerPanelViewModel source) => OnUi(() =>
    {
        if (!ReferenceEquals(model, source)) return;
        SetBindView(false);
        exchangeTab.Edit();
        exchangeTab.CancelAcknowledgement();
        bindTab.Cancel();
        screenHandle = null;
        Volatile.Write(ref model, null);
        Volatile.Write(ref closing, false);
    });

    private void DetachRoute()
    {
        var previous = Interlocked.Exchange(ref route, null);
        if (previous is null) return;
        Volatile.Write(ref chord, null);
        lastPresentation = null;
        feedback = null;
        OnUi(CloseOnUi);
    }

    private void OnUi(Action action)
    {
        void Run()
        {
            try { action(); }
            catch (Exception ex) { report($"Ledger panel UI failed ({ex.GetType().Name})."); }
        }
        if (Dispatcher.UIThread.CheckAccess()) Run();
        else Dispatcher.UIThread.Post(Run, DispatcherPriority.Background);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try
        {
            if (devices is not null && inputHandler is not null) devices.OnBeforeProcessInput -= inputHandler;
        }
        catch (Exception) { }
        LedgerHostCommands.Dispatch(DetachRoute, report);
    }
}

/// <summary>What the screen can ask of the panel. Every callback runs on the UI thread.</summary>
internal sealed record LedgerPanelActions(
    Action<LedgerPanelViewModel, LedgerHostAction, LedgerPanel.Presentation> Command,
    Action<LedgerPanelViewModel> Disposed,
    Action<LedgerPanelViewModel> Enable,
    Action<LedgerPanelViewModel, string?> SaveBugReport,
    Action<DiagnosticsSettings> SetDiagnostics,
    Action<bool> SetAllowUntestedBuild,
    Action<bool> SetExchangeTrading,
    Action<LedgerPanelViewModel, ExchangeConfirmation> SubmitExchange,
    Action<LedgerPanelViewModel, ExchangeAcknowledgement> AcknowledgeExchange,
    Action<LedgerPanelViewModel, ExchangeSetUpRequest> SubmitSetUp,
    Action<LedgerPanelViewModel, PortBindRequest> SubmitBind,
    Action<LedgerPanelViewModel, bool> ShowBindView,
    Action<LedgerPanelViewModel> RefreshBindSurvey,
    Action<string, Action<bool>> CopyText);
