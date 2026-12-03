using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Reflection;

namespace IndustrialFrontier.SE2.SessionMarker;

/// <summary>
/// Supported session-configuration entry: WorldSessionComponent.InitAsync calls
/// ConfigureSession on every active-context indexer that implements ISessionConfigurator,
/// after the native session components are declared and before the saved
/// "sessioncomponents" snapshot is applied. Registered via ModuleMetadataIndexers.
/// </summary>
[MetadataIndexer]
public sealed class SessionMarkerIndexer : MetadataIndexerBase<SessionMarkerIndexer>, ISessionConfigurator
{
    public SessionMarkerIndexer() => SessionMarkerRuntime.NoteIndexerConstructed();

    public void ConfigureSession(SessionBuilder sessionBuilder)
    {
        // Opt-in absent: add nothing and record nothing.
        var cfg = SessionMarkerRuntime.Current;
        if (cfg is null || sessionBuilder is null) return;
        var isServer = sessionBuilder.IsServer;
        cfg.WriteEvent("indexerActive", null, new Dictionary<string, object?> { ["isServer"] = isServer });
        // Only the server session owns persistent state; client sessions stay unmodified.
        if (!isServer) return;
        try
        {
            // A non-null object builder is required: the snapshot's Apply step matches saved
            // state to builder entries by object-builder TYPE and replaces this empty instance.
            ref var components = ref sessionBuilder.SessionComponents;
            components.WithComponent<SessionMarkerComponent>(new SessionMarkerObjectBuilder());
            cfg.WriteEvent("sessionConfigured", null);
        }
        catch (Exception ex)
        {
            cfg.WriteEvent("sessionConfigureFailed", ex.GetType().Name);
            throw; // private test world must not silently run without the marker component
        }
    }
}
