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
/// R00 read-only prototype. Uses the public PrototypeEngineers documentation as a reference.
/// No game state mutation, Harmony patches, network listeners, or persistent world writes.
/// </summary>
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

    public LifecyclePlugin(PluginHost host) : this(CreateFileLogger(), startTimer: true) { }

    // Test seam: no timer or file writes are needed to exercise the production source.
    internal LifecyclePlugin(Action<string> writeLog, bool startTimer)
    {
        this.writeLog = writeLog;
        Log($"Plugin constructed; runtime {Environment.Version}; PID {Environment.ProcessId}.");
        // Construction also happens in the bootstrap process. Do not touch engine state here.
        if (startTimer)
            timer = new Timer(_ => QueueProbe(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1));
    }

    internal void QueueProbe()
    {
        if (Volatile.Read(ref disposed) != 0 ||
            Interlocked.CompareExchange(ref queued, 1, 0) != 0)
            return;
        var submitted = false;
        try
        {
            if (!VRageCore.HasValue) return;
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                try
                {
                    if (Volatile.Read(ref disposed) == 0) Probe();
                }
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
        finally
        {
            if (!submitted) Interlocked.Exchange(ref queued, 0);
        }
    }

    // Only called from the engine queue, never directly by the timer.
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
            // Retail single-player has a separate in-process authoritative session.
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
        if (!ReferenceEquals(lastServer, server))
            Log(server is null ? "Server candidate detached." : "Server candidate attached (authority not verified).");
        lastClient = client;
        lastServer = server;
        errorLogged = false;
    }

    private void Log(string text) => writeLog(text);

    private static Action<string> CreateFileLogger()
    {
        var gate = new object();
        var logOverride = Environment.GetEnvironmentVariable("IF_R00_LOG_DIR");
        var folder = string.IsNullOrWhiteSpace(logOverride)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SpaceEngineers2", "IndustrialFrontier")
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
        timer?.Dispose();
        Log("Plugin disposed.");
    }
}
