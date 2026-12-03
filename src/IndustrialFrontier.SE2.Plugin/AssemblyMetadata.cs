using IndustrialFrontier.SE2.Plugin;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Internal;
using Keen.VRage.Library.Reflection;
using Keen.VRage.Library.Serialization;
using Keen.VRage.Library.Threading;
using Keen.VRage.Library.Utils.Cloning;

// Hand-authored metadata index, copied from the SessionMarker probe that passed EDGE-012. Nothing
// here patches the engine. The ledger stays default-off: the indexer adds nothing until
// LedgerRuntime.TryEnable. Multi-assembly discovery (plugin + Core) still needs a retail run.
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
[assembly: Bundle(LedgerBundle.Name, LedgerBundle.Version)]
[module: ModuleMetadataIndexers(new[] { typeof(LedgerSessionIndexer) })]
[module: ModuleIndexedAttributes(typeof(IndexedComponentAttribute), new[] { typeof(LedgerSessionComponent) }, new string[0])]
[module: ModuleIndexedAttributes(typeof(HasSerializableMetadataAttribute), new[] { typeof(LedgerSessionComponent) }, new string[0])]
[module: ModuleIndexedAttributes(typeof(WithLifetimeAdapterAttribute), new[] { typeof(LedgerSessionComponent) }, new string[0])]
[module: ModuleCustomSerializers(new[] { typeof(IndustrialFrontierLedgerObjectBuilderSerializer) },
    new[] { typeof(IndustrialFrontierLedgerObjectBuilder) }, new[] { SerializerFormatSet.All })]
[module: ModuleCustomCloners(new[] { typeof(IndustrialFrontierLedgerObjectBuilderCloner) }, new[] { typeof(IndustrialFrontierLedgerObjectBuilder) })]
