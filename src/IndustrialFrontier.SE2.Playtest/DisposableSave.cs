using System.Diagnostics;
using Keen.Game2.Simulation.Replication;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Filesystem.StorageManagers;
using KeenTask = Keen.VRage.Library.Threading;

namespace IndustrialFrontier.SE2.Playtest;

// Test-only save entry inspected against retail 4.0.0.3169. The caller validates the
// private appData and IF-R00 run name before reaching this method. Not a normal plugin API.
internal static class DisposableSave
{
    public sealed record Outcome(string? Failure, string? Result, bool OnServerSceneThread, string? ThreadName,
        bool? Exists, double Seconds);

    public static void Schedule(Session server, string saveName, Action<Outcome> completed)
    {
        var clock = Stopwatch.StartNew();
        string? threadName = null;
        var onSceneThread = false;
        var finished = 0;
        void Finish(string? failure, string? result = null, bool? exists = null)
        {
            if (Interlocked.Exchange(ref finished, 1) != 0) return;
            try { completed(new Outcome(failure, result, onSceneThread, threadName, exists, clock.Elapsed.TotalSeconds)); }
            catch (Exception) { /* observers never escape into the engine queue */ }
        }
        try
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(saveName, "\\AIF-R00-[0-9a-f]{32}\\z"))
            { Finish("InvalidDisposableSaveName"); return; }
            server.Scene.MoveToDCS().OnCompleted(() =>
            {
                try
                {
                    threadName = Thread.CurrentThread.Name;
                    if (server.IsUnloading) { Finish("SessionUnloading"); return; }
                    if (!server.Scene.IsCurrentThreadDCS()) { Finish("NotOnServerSceneThread"); return; }
                    onSceneThread = true;
                    if (server.TryGet<IGameServer>() is not SaveSessionComponent.ISaveShortcut shortcut)
                    { Finish("NoSaveShortcut"); return; }
                    Then(shortcut.SaveGameImplementation(saveName), result =>
                    {
                        if (result != SaveResults.Success) { Finish(null, result.ToString()); return; }
                        Then(shortcut.DoesSaveExistImplementation(new ContainerId(saveName)),
                            exists => Finish(null, result.ToString(), exists),
                            error => Finish(error.GetType().Name, result.ToString()));
                    }, error => Finish(error.GetType().Name));
                }
                catch (Exception ex) { Finish(ex.GetType().Name); }
            });
        }
        catch (Exception ex) { Finish(ex.GetType().Name); }
    }

    // Contain GetAwaiter, IsCompleted, registration, GetResult AND the next continuation.
    // In particular DoesSaveExistImplementation can throw after asynchronous save completion.
    internal static void Then<T>(KeenTask.Task<T> task, Action<T> next, Action<Exception> failed)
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
}
