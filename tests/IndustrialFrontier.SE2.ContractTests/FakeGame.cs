// Original minimal test doubles for the public documented prototype example.
// These deliberately do not represent the actual game assembly identity or behavior.
// Never load this test assembly into Space Engineers 2.
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;

namespace Keen.VRage.Core.Plugins
{
    public interface IPlugin { }
    public sealed class PluginHost { }
}

namespace Keen.VRage.Library.Utils
{
    public static class Singleton<T> where T : class, new()
    {
        public static T Instance { get; set; } = new();
    }
}

namespace Keen.VRage.Core.Game.Systems
{
    public sealed class Session { }
}

namespace Keen.Game2.Game.SessionComponents
{
    public sealed class WorldSessionComponent
    {
        public Session? OwnedSession { get; init; }
    }
}

namespace Keen.VRage.DCS.Components
{
    public sealed class Entity
    {
        public object? Component { get; set; }
        public FakeScene? Scene { get; set; }
        public T? TryGet<T>() where T : class => Component as T;
    }

    public sealed class FakeScene
    {
        public object? UserObject { get; set; }
    }
}

namespace Keen.Game2.Simulation.RuntimeSystems.CoreScenes
{
    public sealed class GameCoreScene
    {
        public Entity? GameClient { get; set; }
        public Entity? GameServer { get; set; }
        public List<Entity> Entities { get; } = [];
    }
}

namespace Keen.VRage.Core
{
    public sealed class VRageCore
    {
        public static bool HasValue { get; set; }
        public FakeUpdateQueue UpdateQueue { get; } = new();
        public Entity? Engine { get; set; }
    }

    public sealed class FakeUpdateQueue
    {
        private readonly Queue<Action> pending = new();
        public int Count => pending.Count;
        public bool FailNextEnqueue { get; set; }
        public void Enqueue(Action action)
        {
            if (FailNextEnqueue)
            {
                FailNextEnqueue = false;
                throw new InvalidOperationException("Simulated dispatch failure");
            }
            pending.Enqueue(action);
        }
        public void Drain()
        {
            while (pending.TryDequeue(out var action)) action();
        }
    }
}
