using System.Diagnostics;
using Keen.Game2.Simulation.Replication;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Filesystem.StorageManagers;
using KeenTask = Keen.VRage.Library.Threading;

namespace IndustrialFrontier.SE2.Playtest;

/// <summary>
/// Test-only manual save of the loaded world to a named disposable save in the private appData.
/// Verified against retail 4.0.0.3169: the server session's IGameServer is the in-process server
/// session component, which implements SaveSessionComponent.ISaveShortcut. Its
/// SaveGameImplementation is the same call the game's own mission save-and-reload path makes and
/// the server half of the menu's manual save (IGameServer.TrySaveGame moves to the server, then
/// calls it). It runs WorldSessionComponent.TrySaveWorldSession, which returns SaveResults.Success
/// only after the container commit. Existence is then re-checked with DoesSaveExistImplementation.
/// Started on the server scene thread, like the game's own server-side callers.
/// </summary>
internal static class DisposableSave
{
    public sealed record Outcome(string? Failure, string? Result, bool OnServerSceneThread, string? ThreadName,
        bool? Exists, double Seconds);

    public static void Schedule(Session server, string saveName, Action<Outcome> completed)
    {
        var clock = Stopwatch.StartNew();
        string? threadName = null;
        var onSceneThread = false;
        void Finish(string? failure, string? result = null, bool? exists = null)
        {
            try { completed(new Outcome(failure, result, onSceneThread, threadName, exists, clock.Elapsed.TotalSeconds)); }
            catch (Exception) { /* never propagate into the game's continuation queue */ }
        }

        server.Scene.MoveToDCS().OnCompleted(() =>
        {
            try
            {
                threadName = Thread.CurrentThread.Name;
                if (server.IsUnloading) { Finish("SessionUnloading"); return; }
                if (!server.Scene.IsCurrentThreadDCS()) { Finish("NotOnServerSceneThread"); return; }
                onSceneThread = true;
                if (server.TryGet<IGameServer>() is not SaveSessionComponent.ISaveShortcut shortcut)
                {
                    Finish("NoSaveShortcut");
                    return;
                }
                Then(shortcut.SaveGameImplementation(saveName),
                    result =>
                    {
                        if (result != SaveResults.Success)
                        {
                            Finish(null, result.ToString());
                            return;
                        }
                        Then(shortcut.DoesSaveExistImplementation(new ContainerId(saveName)),
                            exists => Finish(null, result.ToString(), exists),
                            error => Finish(error.GetType().Name, result.ToString()));
                    },
                    error => Finish(error.GetType().Name));
            }
            catch (Exception ex) { Finish(ex.GetType().Name); }
        });
    }

    private static void Then<T>(KeenTask.Task<T> task, Action<T> next, Action<Exception> failed)
    {
        var awaiter = task.GetAwaiter();
        void Run()
        {
            T value;
            try { value = awaiter.GetResult(); }
            catch (Exception ex)
            {
                failed(ex);
                return;
            }
            next(value);
        }
        if (awaiter.IsCompleted) Run();
        else awaiter.OnCompleted(Run);
    }
}
