using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.Replication;
using Keen.Game2.Simulation.RuntimeSystems;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Worlds;
using Keen.VRage.Library.Filesystem.StorageManagers;
using KeenTask = Keen.VRage.Library.Threading;

namespace IndustrialFrontier.SE2.Plugin;

/// <summary>
/// R00.5 phase 4: the engine side of "Enable Industrial Frontier for this world" (<see cref="LedgerEnableFlow"/>).
/// Single player only. Every step starts on the engine queue; saves run on the server scene thread through the
/// game's own save service, the same way a quicksave does, and the reload uses the game's own load call.
///   1. Save in place (no component yet, so this save is vanilla).
///   2. Arm the one-shot declare, then reload the save just written.
///   3. When the reloaded world is the target and has the ledger, initialize it (unless commands are paused on an
///      untested build) and save again, so the save holds the ledger entry.
/// No Harmony and no patching; nothing here touches inventory, funds or other game state.
/// </summary>
internal static class LedgerEnable
{
    private const int FinishWaitProbes = 30;
    private static readonly object Gate = new();
    private static LedgerEnableFlow Flow = new();
    private static Session? reloadFrom;
    private static Session? finishing;
    private static int finishWait;
    private static bool finishStarted;

#if IF_DEV_HOOKS
    /// <summary>Dev only: whether the panel is open, and on its Exchange tab (set by LifecyclePlugin.LedgerPanel.Dev.cs).</summary>
    internal static Func<(bool Open, bool ExchangeTab)>? PanelState { get; set; }
#endif

    internal static (LedgerEnableStage Stage, string? Message) Status
    {
        get { lock (Gate) return (Flow.Stage, Flow.Message); }
    }

    /// <summary>
    /// Why Enable is not offered for this scene, or null when it is: a loaded single-player world whose server
    /// session has no ledger component, and no Enable already running.
    /// </summary>
    internal static string? Unavailable(GameCoreScene? scene)
    {
        lock (Gate) if (Flow.InProgress) return "Enabling is already in progress.";
        if (LedgerRuntime.EnableArmed) return "Enabling is already in progress.";
        LedgerHostCommands.FindHost(scene, out var gate);
        if (gate != LedgerHostCommands.HostGate.NoLedgerComponent)
            return gate switch
            {
                LedgerHostCommands.HostGate.Ready or LedgerHostCommands.HostGate.LedgerNotReady or
                    LedgerHostCommands.HostGate.UnknownAuthorityEnvironment => "Industrial Frontier is already enabled for this world.",
                LedgerHostCommands.HostGate.Multiplayer or LedgerHostCommands.HostGate.DedicatedServer =>
                    "Industrial Frontier is single player only.",
                _ => "Load a single-player world first."
            };
        var server = Server(scene);
        return LedgerSessionComponent.ClassifyAuthority(server) == LedgerAuthorityEnvironment.SinglePlayer
            ? null : "Industrial Frontier is single player only.";
    }

    /// <summary>Starts the flow. Engine queue only. Returns false (and changes nothing) when it is not available.</summary>
    internal static bool TryStart(GameCoreScene? scene, Action<string> report)
    {
        if (Unavailable(scene) is { } reason)
        {
            report($"Enable refused: {reason}");
            return false;
        }
        var server = Server(scene)!;
        lock (Gate)
        {
            if (!Flow.TryStart()) return false;
            reloadFrom = server;
            finishing = null;
            finishStarted = false;
            finishWait = 0;
        }
        report("Enable: saving the world before the reload.");
        SaveInPlace(server, failure => LedgerHostCommands.Dispatch(() => AfterFirstSave(scene!, failure, report), report));
        return true;
    }

    private static void AfterFirstSave(GameCoreScene scene, string? failure, Action<string> report)
    {
        var id = scene.GameServer?.TryGet<WorldSessionComponent>()?.SaveContainerId;
        var target = id?.ToString();
        lock (Gate) Flow.SaveCompleted(failure is null, target, failure);
        if (Status.Stage != LedgerEnableStage.Reloading)
        {
            report($"Enable stopped after the first save: {Status.Message}");
            return;
        }
        var app = scene.Engine?.Components.OfType<IGameApp>().FirstOrDefault();
        if (app is null || !LedgerRuntime.ArmEnable())
        {
            LedgerRuntime.DisarmEnable();
            lock (Gate) Flow.ReloadFailed(app is null ? "no game app" : "already armed");
            report($"Enable stopped: {Status.Message}");
            return;
        }
        report("Enable: armed the one-shot declare; reloading the saved world.");
        _ = ReloadAsync(app, id, report);
    }

    private static async System.Threading.Tasks.Task ReloadAsync(IGameApp app, ContainerId? id, Action<string> report)
    {
        string? failure = null;
        try
        {
            // The game's own reload of a save, as its Reconnect does. Autosave and the warnings keep the
            // player's settings: nothing here overrides them.
            await app.LoadGameAsync(new WorldLoadArgs { SaveId = id });
        }
        catch (Exception ex) { failure = ex.GetType().Name; }
        // The arm is consumed by the reloaded world's server configure, which runs inside the load. An arm still
        // set here means no world was built (an error, or the player cancelled a load prompt): disarm it so no
        // other world can take it.
        if (LedgerRuntime.DisarmEnable() || failure is not null)
        {
            LedgerHostCommands.Dispatch(() =>
            {
                lock (Gate) Flow.ReloadFailed(failure ?? "the load was cancelled");
                report($"Enable stopped: {Status.Message}");
            }, report);
        }
    }

    /// <summary>The lifecycle probe, once a second on the engine queue: follows the reload and finishes.</summary>
    internal static void Probe(GameCoreScene? scene, Action<string> report)
    {
        LedgerEnableStage stage;
        lock (Gate) stage = Flow.Stage;
        if (stage is not (LedgerEnableStage.Saving or LedgerEnableStage.Reloading or LedgerEnableStage.Finishing)) return;
        var server = Server(scene);
        if (stage == LedgerEnableStage.Reloading)
        {
            if (server is null || server.IsUnloading || ReferenceEquals(server, Volatile.Read(ref reloadFrom))) return;
            var target = scene!.GameServer?.TryGet<WorldSessionComponent>()?.SaveContainerId?.ToString();
            var hasLedger = server.SessionComponents.TryGet<LedgerSessionComponent>() is not null;
            lock (Gate)
            {
                Flow.WorldAttached(target, hasLedger);
                if (Flow.Stage == LedgerEnableStage.Finishing) finishing = server;
            }
            report(Status.Stage == LedgerEnableStage.Finishing
                ? "Enable: the reloaded world has the ledger."
                : $"Enable stopped after the reload: {Status.Message}");
            return;
        }
        Session? expected;
        lock (Gate) expected = stage == LedgerEnableStage.Saving ? reloadFrom : finishing;
        if (server is null || !ReferenceEquals(server, expected) || server.IsUnloading)
        {
            lock (Gate) Flow.Abandoned();
            report($"Enable stopped: {Status.Message}");
            return;
        }
        if (stage == LedgerEnableStage.Finishing) Finish(scene!, server, report);
    }

    private static void Finish(GameCoreScene scene, Session server, Action<string> report)
    {
        lock (Gate)
        {
            if (finishStarted) return;
            var host = LedgerHostCommands.FindHost(scene, out _);
            if (host is null && ++finishWait < FinishWaitProbes) return; // wait for the world to finish loading
            finishStarted = true;
        }
        var ready = LedgerHostCommands.FindHost(scene, out var gate);
        var snapshot = ready?.State.Capture();
        if (ready is not null && snapshot is { Mode: LedgerSessionMode.Uninitialized } && !LedgerRuntime.CommandsPaused)
        {
            LedgerHostCommands.Queue(ready, LedgerHostAction.Initialize, snapshot.Revision, () => true, message =>
            {
                var captured = ready.State.Capture();
                var initialized = captured.Mode == LedgerSessionMode.Active;
                // R02: only a ledger this flow itself initialized is "newly enabled" (ADR-010 amendment 10).
                if (initialized && captured.Ledger is { } ledger) DefaultTradingOn(ledger.WorldBindingId, report);
                report($"Enable: initialize {(initialized ? "accepted" : "not accepted")} ({message})");
                SaveFinal(server, initialized, report);
            }, report);
            return;
        }
        report($"Enable: not initializing now ({(ready is null ? gate.ToString() : LedgerRuntime.CommandsPaused ? "commands paused" : snapshot?.Mode.ToString())}).");
        SaveFinal(server, false, report);
    }

    private static void DefaultTradingOn(Guid world, Action<string> report) => PlayerDiagnostics.QueueSettingsChange(() =>
    {
        var saved = PlayerDiagnostics.DefaultExchangeTradingOn(world);
        report(saved && PlayerDiagnostics.Settings.ExchangeTradingFor(world)
            ? "Enable: Exchange trading is on for this world."
            : "Enable: Exchange trading stays off until turned on in Settings.");
    }, report);

    private static void SaveFinal(Session server, bool initialized, Action<string> report) =>
        SaveInPlace(server, failure => LedgerHostCommands.Dispatch(() =>
        {
            lock (Gate)
            {
                Flow.Finished(failure is null, initialized, failure);
                finishing = null;
                reloadFrom = null;
            }
            report($"Enable finished: {Status.Stage}. {Status.Message}");
        }, report));

    private static Session? Server(GameCoreScene? scene) =>
        scene?.GameServer?.TryGet<WorldSessionComponent>()?.OwnedSession;

    /// <summary>Saves the server world in place on its scene thread (a null name: the quicksave path). The
    /// callback gets null on success or a short failure name.</summary>
    internal static void SaveInPlace(Session server, Action<string?> done)
    {
        var finished = 0;
        void Finish(string? failure)
        {
            if (Interlocked.Exchange(ref finished, 1) != 0) return;
            try { done(failure); } catch (Exception) { /* never escape into the engine */ }
        }
        try
        {
            server.Scene.MoveToDCS().OnCompleted(() =>
            {
                try
                {
                    if (server.IsUnloading) { Finish("session unloading"); return; }
                    if (server.TryGet<IGameServer>() is not SaveSessionComponent.ISaveShortcut shortcut) { Finish("no save service"); return; }
                    Then(shortcut.SaveGameImplementation(null), result => Finish(result == SaveResults.Success ? null : result.ToString()),
                        error => Finish(error.GetType().Name));
                }
                catch (Exception ex) { Finish(ex.GetType().Name); }
            });
        }
        catch (Exception ex) { Finish(ex.GetType().Name); }
    }

    // Contains GetAwaiter, IsCompleted, registration and GetResult failures (the DisposableSave pattern).
    private static void Then<T>(KeenTask.Task<T> task, Action<T> next, Action<Exception> failed)
    {
        var invoked = 0;
        void Fail(Exception error) { try { failed(error); } catch (Exception) { } }
        try
        {
            var awaiter = task.GetAwaiter();
            void Run()
            {
                if (Interlocked.Exchange(ref invoked, 1) != 0) return;
                try { next(awaiter.GetResult()); }
                catch (Exception ex) { Fail(ex); }
            }
            if (awaiter.IsCompleted) Run();
            else awaiter.OnCompleted(Run);
        }
        catch (Exception ex) { if (Interlocked.Exchange(ref invoked, 1) == 0) Fail(ex); }
    }

    /// <summary>Contract tests only: forget any flow.</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            Flow = new LedgerEnableFlow();
            reloadFrom = finishing = null;
            finishStarted = false;
            finishWait = 0;
        }
        LedgerRuntime.DisarmEnable();
    }
}
