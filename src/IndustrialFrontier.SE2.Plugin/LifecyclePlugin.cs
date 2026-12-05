using IndustrialFrontier.Core;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Plugins;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;

namespace IndustrialFrontier.SE2.Plugin;

/// <summary>
/// R00 read-only prototype: lifecycle logging and the ledger panel. No gameplay writes. Storage diagnostics,
/// the legacy Debug Menu entry and the driver handoff exist only in the Dev build (LifecyclePlugin.Dev.cs).
/// </summary>
public sealed partial class LifecyclePlugin : IPlugin, IDisposable
{
    private readonly Timer? timer;
    private readonly Action<string> writeLog;
    private int disposed;
    private int queued;
    private bool engineSeen;
    private bool errorLogged;
    private int pumpErrorLogged;
    private Session? lastClient;
    private Session? lastServer;

    public LifecyclePlugin(PluginHost host)
#if IF_DEV_HOOKS
        // Constructor initializers cannot call a partial method, so this one choice is an #if.
        : this(CreateFileLogger(), startTimer: true, DevStorageFilterFromEnvironment(), DevLedgerDebugFromEnvironment()) { }
#else
        : this(CreateFileLogger(), startTimer: true) { }
#endif

    internal LifecyclePlugin(Action<string> writeLog, bool startTimer) : this(writeLog)
    {
        timer = Start(startTimer);
    }

    private LifecyclePlugin(Action<string> writeLog) => this.writeLog = writeLog;

    private Timer? Start(bool startTimer)
    {
        Log($"Plugin constructed; runtime {Environment.Version}; PID {Environment.ProcessId}.");
        return startTimer ? new Timer(_ => QueueProbe(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1)) : null;
    }

    internal void QueueProbe()
    {
        if (Volatile.Read(ref disposed) != 0 || Interlocked.CompareExchange(ref queued, 1, 0) != 0) return;
        var submitted = false;
        try
        {
            if (!VRageCore.HasValue) return;
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                try { if (Volatile.Read(ref disposed) == 0) Probe(); }
                catch (Exception ex)
                {
                    if (!errorLogged)
                    {
                        errorLogged = true;
                        Log($"Session probe failed: {ex.GetType().Name}: {ex.Message}");
                    }
                }
                finally { Interlocked.Exchange(ref queued, 0); }
            });
            submitted = true;
        }
        catch (Exception ex)
        {
            if (Interlocked.Exchange(ref pumpErrorLogged, 1) == 0)
                Log($"Dispatch failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally { if (!submitted) Interlocked.Exchange(ref queued, 0); }
    }

    // Engine queue only. Actual inventory reads use the server session's own scene queue.
    private void Probe()
    {
        if (!engineSeen)
        {
            engineSeen = true;
            Log($"Engine callback reached; game assembly {typeof(GameCoreScene).Assembly.GetName().Version}.");
            Log(LedgerRuntime.Compatibility.Describe(LedgerRuntime.AllowUntestedBuild));
            Log($"Shared simulation loaded; reference quote {Exchange.Quote(ExchangeState.Fixture())} CR.");
        }
        Session? client = null;
        Session? server = null;
        var engine = Singleton<VRageCore>.Instance.Engine;
        ProbeLedgerDebug(engine?.Scene?.UserObject as GameCoreScene);
        ProbeLedgerPanel(engine?.Scene?.UserObject as GameCoreScene);
        if (engine?.Scene?.UserObject is GameCoreScene scene)
        {
            var clientEntity = scene.GameClient;
            client = clientEntity?.TryGet<WorldSessionComponent>()?.OwnedSession;
            server = scene.GameServer?.TryGet<WorldSessionComponent>()?.OwnedSession;
            if (server is null)
            {
                foreach (Entity candidate in scene.Entities)
                {
                    if (ReferenceEquals(candidate, clientEntity)) continue;
                    var session = candidate.TryGet<WorldSessionComponent>()?.OwnedSession;
                    if (session is null || ReferenceEquals(session, client)) continue;
                    server = session;
                    break;
                }
            }
        }
        if (!ReferenceEquals(lastClient, client))
            Log(client is null ? "Client session detached." : "Client session attached.");
        var serverChanged = !ReferenceEquals(lastServer, server);
        if (serverChanged)
        {
            ServerChanged();
            Log(server is null ? "Server candidate detached." : "Server candidate attached (authority not verified).");
        }
        lastClient = client;
        Volatile.Write(ref lastServer, server);
        errorLogged = false;
        ProbeStorage(engine?.Scene?.UserObject as GameCoreScene, server, serverChanged);
    }

    private void Log(string text) => writeLog(text);

    private static Action<string> CreateFileLogger()
    {
        var gate = new object();
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "IndustrialFrontier");
        OverrideLogFolder(ref folder);
        var path = Path.Combine(folder, $"lifecycle-{Environment.ProcessId}.log");
        return text =>
        {
            try
            {
                lock (gate)
                {
                    Directory.CreateDirectory(folder);
                    File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {text}{Environment.NewLine}");
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        DisposeDevHooks();
        timer?.Dispose();
        DisposeLedgerPanel();
        Log("Plugin disposed.");
    }

    partial void ProbeLedgerPanel(GameCoreScene? scene);
    partial void DisposeLedgerPanel();

    // Dev only (LifecyclePlugin.Dev.cs): the legacy Debug Menu entry, the opt-in storage inspection and its
    // driver handoff, and the private log folder. Without a body the compiler removes each call.
    partial void ProbeLedgerDebug(GameCoreScene? scene);
    partial void ServerChanged();
    partial void ProbeStorage(GameCoreScene? scene, Session? server, bool serverChanged);
    partial void DisposeDevHooks();
    static partial void OverrideLogFolder(ref string folder);
}
