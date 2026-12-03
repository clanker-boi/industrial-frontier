// Original compile/control-flow doubles. Not game ABI or runtime evidence.
using Keen.VRage.Core.Worlds;
using Keen.VRage.Library.Filesystem.StorageManagers;
namespace Keen.Game2.Simulation.RuntimeSystems
{
    public interface IGameApp
    {
        void Unload();
        void Disconnect();
        void ExitGame();
        System.Threading.Tasks.Task LoadGameAsync(WorldLoadArgs args);
    }
}
namespace Keen.VRage.Core.Worlds
{
    public sealed class WorldLoadArgs
    {
        public ContainerId? SaveId { get; set; }
        public string? OverrideDisplayName { get; set; }
        public bool EnableAutosave { get; set; }
        public bool SkipDebugMenuWarning { get; set; }
        public bool SkipNewerSaveWarning { get; set; }
    }
    public static class SaveHelper
    {
        public static ContainerId GetContentSaveId(string content) => new(content);
        public static Func<ContainerId, Container<WorldSessionSaveGameMetaData>?>? Lookup { get; set; }
        public static Keen.VRage.Library.Threading.Task<Container<WorldSessionSaveGameMetaData>?> TryGetSaveAsync(ContainerId id) =>
            Keen.VRage.Library.Threading.Task<Container<WorldSessionSaveGameMetaData>?>.FromResult(Lookup?.Invoke(id));
    }
}
