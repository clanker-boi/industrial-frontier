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

    public static void Deactivate()
    {
        lock (Gate) active = null;
    }

#if IF_CONTRACT_TESTS
    internal static void SetForContract(SessionMarkerConfig? cfg)
    {
        lock (Gate) active = cfg;
    }
#endif
}
