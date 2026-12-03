using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Plugins;

namespace IndustrialFrontier.SE2.SessionMarker;

/// <summary>
/// SEPARATE, opt-in, isolated test IPlugin. No Harmony and no patching: the only engine entry
/// is the indexed <see cref="SessionMarkerIndexer"/> (ISessionConfigurator) that PluginHost's
/// metadata context exposes. Never packaged with the normal plugin.
/// </summary>
/// <remarks>
/// PluginHost pushes this assembly's metadata context BEFORE constructing the plugin, so the
/// indexer may exist before the configuration is loaded. The indexer reads the configuration
/// lazily, at session configuration time, and does nothing while it is absent.
/// </remarks>
public sealed class SessionMarkerPlugin : IPlugin, IDisposable
{
    public SessionMarkerPlugin(PluginHost host)
    {
        // Without an exact private-run match, do nothing at all: no file writes, no state.
        var cfg = SessionMarkerConfig.TryLoadGuarded(
            Environment.GetEnvironmentVariable("IF_R00_MARKER_CONFIG"), Environment.GetCommandLineArgs());
        if (cfg is null) return;
        if (!SessionMarkerRuntime.TryActivate(cfg)) return;
        cfg.WriteEvent("pluginLoaded", null, new Dictionary<string, object?>
        {
            ["indexerConstructed"] = SessionMarkerRuntime.IndexerConstructed
        });
    }

    public void Dispose() => SessionMarkerRuntime.Deactivate();
}

/// <summary>Process-wide opt-in state shared by the plugin, indexer and component.</summary>
internal static class SessionMarkerRuntime
{
    private static readonly object Gate = new();
    private static SessionMarkerConfig? active;
    private static SessionMarkerSaveTrigger? saveTrigger;
    private static int indexerConstructed;

    public static bool IndexerConstructed => Volatile.Read(ref indexerConstructed) != 0;

    public static void NoteIndexerConstructed() => Interlocked.Exchange(ref indexerConstructed, 1);

    public static SessionMarkerConfig? Current
    {
        get { lock (Gate) return active; }
    }

    public static bool TryActivate(SessionMarkerConfig cfg)
    {
        lock (Gate)
        {
            if (active is not null) return false;
            active = cfg;
            return true;
        }
    }

    /// <summary>
    /// Saving launch only: at most one disposable save per process, of the server session
    /// whose marker component just finished loading. Returns false when none is configured.
    /// </summary>
    public static bool TryStartSave(SessionMarkerConfig cfg, Session server)
    {
        lock (Gate)
        {
            if (!ReferenceEquals(active, cfg) || cfg.SaveName is null || saveTrigger is not null) return false;
            saveTrigger = SessionMarkerSaveTrigger.Start(cfg.WriteEvent, cfg.SaveName, server);
            return true;
        }
    }

    public static void Deactivate()
    {
        SessionMarkerSaveTrigger? trigger;
        lock (Gate)
        {
            active = null;
            trigger = saveTrigger;
            saveTrigger = null;
        }
        trigger?.Dispose();
    }

#if IF_CONTRACT_TESTS
    internal static void SetForContract(SessionMarkerConfig? cfg)
    {
        SessionMarkerSaveTrigger? trigger;
        lock (Gate)
        {
            active = cfg;
            trigger = saveTrigger;
            saveTrigger = null;
        }
        trigger?.Dispose();
    }

    internal static bool SaveStarted
    {
        get { lock (Gate) return saveTrigger is not null; }
    }
#endif
}
