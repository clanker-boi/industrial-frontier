using IndustrialFrontier.SE2.SessionMarker;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.Plugins;
using Keen.VRage.Library.Utils;

namespace IndustrialFrontier.SE2.SaveProbe;

/// <summary>
/// SEPARATE, opt-in, isolated test IPlugin for the Player LateDeclare case. Loaded beside the PLAYER plugin, it saves
/// the loaded run-own world once, in place. It touches no ledger state and declares nothing. Without an exact
/// private-run match it does nothing at all. No Harmony, no patching.
/// Observations: pluginLoaded, then the linked save trigger's saveRequested and saveCompleted / saveFailed.
/// </summary>
public sealed class SaveProbePlugin : IPlugin, IDisposable
{
    private readonly SaveProbeRun? run;

    public SaveProbePlugin(PluginHost host)
    {
        var cfg = SaveProbeConfig.TryLoadGuarded(Environment.GetEnvironmentVariable("IF_R00_SAVE_PROBE_CONFIG"),
            Environment.GetCommandLineArgs());
        if (cfg is null) return;
        cfg.WriteEvent("pluginLoaded", null, new Dictionary<string, object?> { ["saveName"] = cfg.SaveName });
        run = new SaveProbeRun(cfg);
    }

    public void Dispose() => run?.Dispose();
}

/// <summary>
/// Finds the loaded server session the way the EDGE-003 Cycle driver and the ledger driver's withheld save do (the
/// core scene's GameServer entity), then starts one <see cref="SessionMarkerSaveTrigger"/> on it.
/// </summary>
internal sealed class SaveProbeRun : IDisposable
{
    private readonly SaveProbeConfig cfg;
    private readonly object gate = new();
    private Timer? serverWait;
    private SessionMarkerSaveTrigger? saveTrigger;
    private int serverQueued;
    private int disposed;

    public SaveProbeRun(SaveProbeConfig cfg)
    {
        this.cfg = cfg;
        serverWait = new Timer(_ => QueueFindServer(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    private void QueueFindServer()
    {
        if (Volatile.Read(ref disposed) != 0 || Interlocked.CompareExchange(ref serverQueued, 1, 0) != 0) return;
        try
        {
            if (!VRageCore.HasValue) { Interlocked.Exchange(ref serverQueued, 0); return; }
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                try
                {
                    if (Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject is GameCoreScene scene &&
                        scene.GameServer?.TryGet<WorldSessionComponent>()?.OwnedSession is { } server)
                    {
                        StopServerWait();
                        lock (gate)
                            if (Volatile.Read(ref disposed) == 0)
                                saveTrigger ??= SessionMarkerSaveTrigger.Start(cfg.WriteEvent, cfg.SaveName, server);
                        return; // serverQueued stays set: found once.
                    }
                }
                catch (Exception ex)
                {
                    StopServerWait();
                    cfg.WriteEvent("saveFailed", ex.GetType().Name);
                    return;
                }
                Interlocked.Exchange(ref serverQueued, 0);
            });
        }
        catch (Exception ex)
        {
            StopServerWait();
            cfg.WriteEvent("saveFailed", ex.GetType().Name);
        }
    }

    private void StopServerWait()
    {
        Timer? wait;
        lock (gate)
        {
            wait = serverWait;
            serverWait = null;
        }
        wait?.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        StopServerWait();
        SessionMarkerSaveTrigger? trigger;
        lock (gate)
        {
            trigger = saveTrigger;
            saveTrigger = null;
        }
        trigger?.Dispose();
    }
}
