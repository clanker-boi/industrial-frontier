using IndustrialFrontier.SE2.SessionMarker;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Internal;
using Keen.VRage.Library.Reflection;
using Keen.VRage.Library.Serialization;
using Keen.VRage.Library.Threading;
using Keen.VRage.Library.Utils.Cloning;

// Hand-authored equivalent of the engine's generated metadata index. Nothing here patches the
// engine: PluginHost pushes this assembly into the metadata context, the indexer is discovered
// through ModuleMetadataIndexers, and the component/serializer through module indexes.
// Retail discovery and save/reload behaviour still require a runtime test.
[assembly: IndexMetadata]
// SpaceEngineers2 plus the exact simple names SpaceEngineers2 lists in its own
// MetadataDependencies (4.0.0.3169). Resolution is one level deep only.
[assembly: MetadataDependencies(new[]
{
    "SpaceEngineers2",
    "Game2.Client", "Game2.ContentBuilder", "Game2.Game", "Game2.Simulation",
    "System.Collections.Immutable", "VRage.AI", "VRage.Analytics", "VRage.Animation.Client",
    "VRage.Audio", "VRage.Client.ContentBuilder", "VRage.Client",
    "VRage.ContentPipeline.Builder.Plugin", "VRage.Core", "VRage.Core.Game", "VRage.DCS",
    "VRage.Game.Client", "VRage.Game", "VRage.Input", "VRage.Library", "VRage.Multiplayer",
    "VRage.Physics.Client", "VRage.Physics", "VRage.Platform.Windows", "VRage.Render",
    "VRage.Render12", "VRage.Scripting", "VRage.Steam", "VRage.UI", "VRage.UI.Shared",
    "VRage.Voxels.Client", "VRage.Voxels", "VRage.Water.Client", "VRage.Water"
})]
[assembly: Bundle(SessionMarkerBundle.Name, SessionMarkerBundle.Version)]
[module: ModuleMetadataIndexers(new[] { typeof(SessionMarkerIndexer) })]
// Mirrors the native WorldSeedProviderSessionComponent index entries. The attributes
// themselves are inherited from Component; these lists are the generator's index.
[module: ModuleIndexedAttributes(typeof(IndexedComponentAttribute), new[] { typeof(SessionMarkerComponent) }, new string[0])]
[module: ModuleIndexedAttributes(typeof(HasSerializableMetadataAttribute), new[] { typeof(SessionMarkerComponent) }, new string[0])]
[module: ModuleIndexedAttributes(typeof(WithLifetimeAdapterAttribute), new[] { typeof(SessionMarkerComponent) }, new string[0])]
[module: ModuleCustomSerializers(new[] { typeof(SessionMarkerObjectBuilderSerializer) },
    new[] { typeof(SessionMarkerObjectBuilder) }, new[] { SerializerFormatSet.All })]
[module: ModuleCustomCloners(new[] { typeof(SessionMarkerObjectBuilderCloner) }, new[] { typeof(SessionMarkerObjectBuilder) })]
