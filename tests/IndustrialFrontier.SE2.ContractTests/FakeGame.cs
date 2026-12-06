// Original minimal test doubles for the public documented prototype example.
// These deliberately do not represent the actual game assembly identity or behavior.
// Never load this test assembly into Space Engineers 2.
//
// The inventory doubles expose ONLY read members. Production sources compiled into this project
// therefore cannot call an inventory mutation API without failing the contract build.
using System.Collections.Immutable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;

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

    /// <summary>Original shape of the retail interned tag (public static Get(string)).</summary>
    public readonly record struct StringId(string Value)
    {
        public static StringId Get(string? str) => new(str ?? "");
    }
}

namespace Keen.VRage.Library.Definitions
{
    public class Definition
    {
        public Guid Guid { get; init; } = Guid.NewGuid();
        public string DebugNameShort { get; init; } = "Unnamed";
    }
}

namespace Keen.VRage.Library.Mathematics
{
    public struct FixedPoint
    {
        public long RawValue;
        public static FixedPoint FromRaw(long raw) => new() { RawValue = raw };
        public static explicit operator decimal(FixedPoint value) => value.RawValue / 1000000m;
    }

    public struct Vector3I(int x, int y, int z)
    {
        public int X = x;
        public int Y = y;
        public int Z = z;
    }

    public struct Vector3D(double x, double y, double z)
    {
        public double X = x;
        public double Y = y;
        public double Z = z;
    }

    public struct BoundingBoxI
    {
        public Vector3I Min;
    }

    public struct IntegerOrientation
    {
        public override readonly string ToString() => "[Forward:Forward, Up:Up]";
    }

    public struct WorldTransform
    {
        public Vector3D Position;
    }
}

namespace Keen.VRage.DCS.Scenes
{
    public sealed class Scene
    {
        private readonly Queue<Action> continuations = new();
        private bool dcs;
        public object? UserObject { get; set; }
        public int Pending => continuations.Count;
        public bool IsCurrentThreadDCS() => dcs;
        public FakeAwaitToken MoveToDCS() => new(continuations);

        // Mirrors Scene.DoSync pumping its continuation queue on the synchronized thread.
        public void Pump()
        {
            dcs = true;
            try { while (continuations.TryDequeue(out var action)) action(); }
            finally { dcs = false; }
        }

        // Simulates the scene running a continuation on a thread it does not treat as DCS.
        public void PumpUnsynchronized()
        {
            while (continuations.TryDequeue(out var action)) action();
        }
    }

    public readonly struct FakeAwaitToken(Queue<Action> queue)
    {
        public void OnCompleted(Action continuation) => queue.Enqueue(continuation);
    }
}

namespace Keen.VRage.Core.Game.Systems
{
    public sealed class Session
    {
        public Scene Scene { get; } = new();
        public Entity SessionComponents { get; } = new();
        public bool IsUnloading { get; set; }
        public List<Entity> Entities { get; } = [];
        public int EntityQueries { get; private set; }

        public IEnumerable<Entity> GetEntitiesOfType<T>() where T : Component
        {
            if (!Scene.IsCurrentThreadDCS()) throw new InvalidOperationException("Assertion: Scene.IsCurrentThreadDCS()");
            EntityQueries++;
            return Entities.Where(e => e.Components.Any(c => c.GetType() == typeof(T))).ToArray();
        }
    }
}

namespace Keen.VRage.Core.Game.GameSystems.GameTimes
{
    // Original shape of the retail game-time service (S3: FrameTime is the saved simulation time).
    public interface IGameTime
    {
        DateTime CurrentGameTime { get; }
        TimeSpan DeltaTime { get; }
        TimeSpan FrameTime { get; }
    }
}

namespace Keen.VRage.Core.Game.Components
{
    public sealed class WorldTransformComponent : Component
    {
        public WorldTransform WorldTransform { get; set; }
    }
}

namespace Keen.Game2.Game.SessionComponents
{
    public sealed class WorldSessionComponent
    {
        public Session? OwnedSession { get; init; }
        public Keen.VRage.Library.Filesystem.StorageManagers.ContainerId? SaveContainerId { get; set; }
    }
}

namespace Keen.VRage.DCS.Accessors
{
    public readonly struct DEntity(int index, uint version)
    {
        public override string ToString() => $"{index}:{version}";
    }
}

namespace Keen.VRage.DCS.Components
{
    public class Component
    {
        public Entity Entity { get; internal set; } = null!;
    }

    public sealed class Entity
    {
        private ImmutableArray<Component> components = [];
        public Keen.VRage.DCS.Accessors.DEntity DEntity { get; init; }
        public object? Primary { get; set; }
        public Scene? Scene { get; set; }
        // Retail TryGet<T>() looks up only the default tag; a component added with explicit tags
        // (Tagged here) is reachable only through TryGet<T>(StringId tag).
        public T? TryGet<T>() where T : class => Primary as T ?? components.OfType<T>().FirstOrDefault();
        public T? TryGet<T>(Keen.VRage.Library.Utils.StringId tag) where T : class =>
            Tagged.TryGetValue(tag.Value, out var component) ? component as T : null;
        public Dictionary<string, Component> Tagged { get; } = new(StringComparer.Ordinal);
        public T Get<T>() where T : Component => (T)components.Single(c => c is T);

        public ImmutableArray<Component> Components
        {
            get => components;
            set
            {
                components = value;
                foreach (var component in value) component.Entity = this;
            }
        }
    }
}

namespace Keen.Game2.Simulation.WorldObjects.CubeGrids
{
    public sealed class CubeGridComponent : Component
    {
        public List<CubeBlockComponent> Blocks { get; } = [];

        public void VisitAllBlocksWithComponent<T>(Action<T> visitor, bool includeSubgrids = true) where T : Component
        {
            foreach (var block in Blocks)
                if (block is T match) visitor(match);
        }
    }
}

namespace Keen.Game2.Simulation.WorldObjects.CubeBlocks
{
    public sealed class CubeBlockDefinition : Definition { }

    public sealed class CubeBlockComponent : Component
    {
        public CubeBlockDefinition Definition { get; init; } = new();
        public BoundingBoxI AABB { get; init; }
        public IntegerOrientation BlockOrientation { get; init; }
    }
}

namespace Keen.Game2.Simulation.WorldObjects.Items
{
    public sealed class ItemDefinition : Definition { }
    public sealed class InventoryDefinition : Definition { }

    public struct ItemStack(ItemDefinition definition, FixedPoint amount)
    {
        public ItemDefinition Definition = definition;
        public FixedPoint Amount = amount;
    }

    public sealed class InventoryComponent : Component
    {
        private readonly ItemStack[] items;
        public InventoryComponent(params ItemStack[] items) => this.items = items;
        public InventoryDefinition Definition = new();
        public ReadOnlySpan<ItemStack> Items => items;
        public (FixedPoint Max, FixedPoint Current) Mass { get; init; }
        public bool IsLootGenerated { get; init; }
    }
}

namespace Keen.Game2.Simulation.RuntimeSystems.CoreScenes
{
    public sealed class GameCoreScene
    {
        public Entity Engine { get; set; } = new();
        public Entity? MainMenu { get; set; }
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
