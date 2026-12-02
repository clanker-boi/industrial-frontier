using IndustrialFrontier.Core;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Plugins;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;

namespace IndustrialFrontier.SE2.Plugin;

/// <summary>R00 read-only prototype. Storage diagnostics are explicitly opt-in; no gameplay writes.</summary>
public sealed class LifecyclePlugin : IPlugin, IDisposable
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
    private Session? inspectedServer;
    private int serverStableProbes;
    private long inspectionGeneration;
    private readonly string? storageFilter;
    internal const int InspectionSettleProbes = 5;

    public LifecyclePlugin(PluginHost host)
        : this(CreateFileLogger(), startTimer: true, Environment.GetEnvironmentVariable("IF_R00_STORAGE_BLOCK")) { }

    internal LifecyclePlugin(Action<string> writeLog, bool startTimer, string? storageFilter = null)
    {
        this.writeLog = writeLog;
        this.storageFilter = string.IsNullOrWhiteSpace(storageFilter) ? null : storageFilter.Trim();
        Log($"Plugin constructed; runtime {Environment.Version}; PID {Environment.ProcessId}.");
        if (startTimer)
            timer = new Timer(_ => QueueProbe(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1));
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
            Log($"Shared simulation loaded; reference quote {Exchange.Quote(ExchangeState.Fixture())} CR.");
        }
        Session? client = null;
        Session? server = null;
        var engine = Singleton<VRageCore>.Instance.Engine;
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
            Interlocked.Increment(ref inspectionGeneration);
            inspectedServer = null;
            Log(server is null ? "Server candidate detached." : "Server candidate attached (authority not verified).");
        }
        serverStableProbes = server is not null && !serverChanged
            ? Math.Min(serverStableProbes + 1, InspectionSettleProbes) : 0;
        lastClient = client;
        Volatile.Write(ref lastServer, server);
        errorLogged = false;

        // Empty/unset filter means no storage inspection in normal gameplay. '*' explicitly
        // requests discovery. Name filters are diagnostic; use an exact unambiguous key to repeat.
        var gameServer = (engine?.Scene?.UserObject as GameCoreScene)?.GameServer
            ?.TryGet<WorldSessionComponent>()?.OwnedSession;
        if (storageFilter is not null && server is not null && ReferenceEquals(server, gameServer) &&
            !ReferenceEquals(inspectedServer, server) && serverStableProbes >= InspectionSettleProbes)
        {
            inspectedServer = server;
            var generation = Volatile.Read(ref inspectionGeneration);
            bool IsCurrent() => Volatile.Read(ref disposed) == 0 &&
                Volatile.Read(ref inspectionGeneration) == generation &&
                ReferenceEquals(Volatile.Read(ref lastServer), server);
            Log("Storage inspection scheduled on the server scene.");
            StorageInspector.Schedule(server, storageFilter == "*" ? null : storageFilter, result =>
            {
                if (!IsCurrent()) return;
                Log(result.Failure == StorageInspector.SessionUnloading
                    ? "Storage inspection skipped: session unloading." : result.Summary());
            }, IsCurrent);
        }
    }

    private void Log(string text) => writeLog(text);

    private static Action<string> CreateFileLogger()
    {
        var gate = new object();
        var logOverride = Environment.GetEnvironmentVariable("IF_R00_LOG_DIR");
        var folder = string.IsNullOrWhiteSpace(logOverride)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "IndustrialFrontier")
            : Path.GetFullPath(logOverride);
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
        Interlocked.Increment(ref inspectionGeneration);
        timer?.Dispose();
        Log("Plugin disposed.");
    }
}
