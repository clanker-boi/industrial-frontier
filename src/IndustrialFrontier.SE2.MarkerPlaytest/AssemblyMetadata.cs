using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Internal;
using Keen.VRage.Library.Reflection;

// Hand-authored GENERATED-index equivalent, required for component discovery.
// Does NOT attach an instance to any world; only the explicit guarded test hook can do that.
// PluginHost metadata discovery and runtime requirements require retail validation.
[assembly: IndexMetadata]
[assembly: MetadataDependencies(new[] { "VRage.Library", "VRage.DCS", "VRage.Core", "VRage.Core.Game", "Game2.Game", "Game2.Simulation" })]
[module: ModuleIndexedAttributes(typeof(IndexedComponentAttribute),
    new[] { typeof(IndustrialFrontier.SE2.MarkerPlaytest.MarkerProofListener) }, new string[0])]
