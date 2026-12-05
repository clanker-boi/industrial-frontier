using Avalonia.Threading;
using Keen.Game2.Client.UI.Library;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Input;
using Keen.VRage.DCS.Components;
using Keen.VRage.Input;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Utils;
using Keen.VRage.UI.EngineComponents;
using Keen.VRage.UI.Screens;
using Keen.VRage.UI.Shared.ViewModels;

namespace IndustrialFrontier.SE2.Plugin;

/// <summary>Handles session discovery on the engine queue and presents immutable state on Avalonia.</summary>
internal sealed class LedgerPanel(Action<string> report, bool enablePhysicalBinding) : IDisposable
{
    internal sealed record Presentation(PanelView View, LedgerHostCommands.Host? Host, long Revision);

    private sealed record ClientRoute(Session Client, IViewModelFactory Factory,
        SharedUIComponent? SharedUI, IScreenManager? Screens, GameInputProcessorComponent? Input);

    internal static readonly InputActionDefinition ToggleAction = new(LocKey.FromString("Industrial Frontier panel"));
    private ClientRoute? route;
    private InputContext? inputContext;
    private bool mapped;
    private GameCoreScene? scene;
    private string? feedback;
    private Presentation? lastPresentation;
    private int disposed;
    private LedgerPanelViewModel? model;
    private IDisposable? screenHandle;
    private bool closing;

    // Called on the engine queue, at the lifecycle probe's one-second cadence.
    internal void Update(GameCoreScene? currentScene)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        scene = currentScene;
        var client = scene?.GameClient?.TryGet<WorldSessionComponent>()?.OwnedSession;
        if (client is not { IsUnloading: false }) client = null;
        if (!ReferenceEquals(route?.Client, client))
        {
            DetachRoute();
            if (client is not null) BindRoute(scene!, client);
        }
        Refresh();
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
        if (input is null)
        {
            report("Ledger panel input processor unavailable.");
            return;
        }
        inputContext = new InputContext(new InputContextDefinition("Industrial Frontier panel", ToggleAction));
        inputContext.SetHandler<bool>(ToggleAction, (_, _) => LedgerHostCommands.Dispatch(() => Toggle(), report),
            ControlActivationFlags.Start);
        input.ActivateContext(inputContext);

        if (!enablePhysicalBinding) return;
        var key = new DigitalControl(KeyboardInputs.F3);
        var mapping = input.Mapping;
        foreach (var pair in mapping)
        {
            if (!pair.Key.Equals(key)) continue;
            report("Ledger panel F3 binding skipped because F3 already has a mapping.");
            return;
        }
        var builder = mapping.ToBuilder();
        builder.AddControl(ToggleAction, key);
        input.SetMapping(builder.ToMapping());
        mapped = true;
    }

    // Engine queue only. No screen is constructed until there is a client factory and route.
    internal bool Toggle()
    {
        if (Volatile.Read(ref disposed) != 0 || route is not { } selected) return false;
        var initial = Compose();
        OnUi(() => ToggleOnUi(selected, initial));
        return true;
    }

    private Presentation Compose()
    {
        var host = LedgerHostCommands.FindHost(scene, out var gate);
        var snapshot = (host?.State ?? LedgerHostCommands.FindState(scene))?.Capture();
        var refusal = LedgerHostCommands.RefusalFor(gate) switch
        {
            LedgerCommandRefusal.None => null,
            LedgerCommandRefusal.MultiplayerUnsupported => "Ledger commands are disabled in multiplayer and listen-server sessions.",
            LedgerCommandRefusal.DedicatedServerUnsupported => "Ledger commands are disabled on dedicated servers.",
            var reason => $"Ledger commands unavailable. {reason}."
        };
        // Phase 6: on an untested game build, commands pause (unless the player opted in); reading stays on.
        var paused = LedgerRuntime.CommandsPaused;
        var view = LedgerPanelView.Format(snapshot, feedback, host is not null && !paused, refusal, LedgerRuntime.CompatibilityBanner);
        return new(view, host, snapshot?.Revision ?? -1);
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

    private void ToggleOnUi(ClientRoute selected, Presentation initial)
    {
        if (Volatile.Read(ref disposed) != 0 || !ReferenceEquals(Volatile.Read(ref route), selected)) return;
        if (model is not null)
        {
            CloseOnUi();
            return;
        }
        var next = new LedgerPanelViewModel(selected.Factory, initial, Request, OnModelDisposed);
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

    private void Request(LedgerPanelViewModel source, LedgerHostAction action, Presentation displayed)
    {
        if (displayed.Host is not { } host) return;
        bool IsActive() => Volatile.Read(ref disposed) == 0 && !Volatile.Read(ref closing) && !source.IsClosing &&
            ReferenceEquals(Volatile.Read(ref model), source);
        LedgerHostCommands.Queue(host, action, displayed.Revision, IsActive, message =>
        {
            feedback = message;
            Refresh();
        }, report);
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
        screenHandle = null;
        Volatile.Write(ref model, null);
        Volatile.Write(ref closing, false);
    });

    private void DetachRoute()
    {
        var previous = Interlocked.Exchange(ref route, null);
        if (previous is null) return;
        lastPresentation = null;
        feedback = null;
        OnUi(CloseOnUi);
        if (previous.Input is not { } input || inputContext is null) return;
        input.DeactivateContext(inputContext);
        inputContext = null;
        if (!mapped) return;
        mapped = false;
        var builder = input.Mapping.ToBuilder();
        if (builder.RemoveAction(ToggleAction)) input.SetMapping(builder.ToMapping());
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
        LedgerHostCommands.Dispatch(DetachRoute, report);
    }
}
