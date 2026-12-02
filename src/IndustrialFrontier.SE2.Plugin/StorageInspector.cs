using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;

namespace IndustrialFrontier.SE2.Plugin;

/// <summary>
/// DEV-002a read-only inspection of physical storage block inventories in the server session.
/// Verified against retail 4.0.0.3169: Scene.MoveToDCS() returns an awaiter whose OnCompleted
/// enqueues onto that scene's own continuation queue, pumped by Scene.Tick/DoSync on the thread
/// the scene treats as DCS-synchronized. Session.GetEntitiesOfType asserts that synchronization,
/// so the callback re-checks Scene.IsCurrentThreadDCS() before touching any entity.
/// Never calls an inventory mutation API.
/// </summary>
public static class StorageInspector
{
    public const string SessionUnloading = "SessionUnloading";
    public const string NotOnServerSceneThread = "NotOnServerSceneThread";

    // Safe to call from any thread while the server session is attached. The completion callback
    // runs on the server scene thread and must not throw or block.
    public static void Schedule(Session server, string? blockNameFilter, Action<StorageInspection> completed)
    {
        var token = server.Scene.MoveToDCS();
        token.OnCompleted(() =>
        {
            StorageInspection result;
            try { result = Inspect(server, blockNameFilter); }
            catch (Exception ex) { result = StorageInspection.Failed(ex.GetType().Name); }
            try { completed(result); }
            catch (Exception) { /* never propagate into the game's continuation queue */ }
        });
    }

    internal static StorageInspection Inspect(Session server, string? blockNameFilter)
    {
        var threadName = Thread.CurrentThread.Name;
        if (server.IsUnloading) return StorageInspection.Failed(SessionUnloading, false, threadName);
        if (!server.Scene.IsCurrentThreadDCS())
            return StorageInspection.Failed(NotOnServerSceneThread, false, threadName);

        var candidates = new List<StorageCandidate>();
        var entities = new Dictionary<string, (Entity Grid, Entity Block)>(StringComparer.Ordinal);
        var gridKeys = new HashSet<string>(StringComparer.Ordinal);
        var gridCount = 0;
        foreach (Entity gridEntity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            var grid = gridEntity.Get<CubeGridComponent>();
            var blocks = new List<CubeBlockComponent>();
            grid.VisitAllBlocksWithComponent<CubeBlockComponent>(blocks.Add, includeSubgrids: false);
            if (blocks.Count == 0) continue;
            gridCount++;
            // Grid-local block coordinates repeat across copies of one prefab, so the grid is keyed by
            // its world position (whole metres) and block count. Moving grids can change key.
            var world = WorldPosition(gridEntity);
            var gridKey = StorageSelection.GridKey(blocks.Count, world);
            for (var suffix = 2; !gridKeys.Add(gridKey); suffix++)
                gridKey = StorageSelection.GridKey(blocks.Count, world, suffix);
            var precise = StorageSelection.PrecisePosition(world);

            foreach (var block in blocks)
            {
                var slot = 0;
                // Entity.TryGet<InventoryComponent>() asserts (no default tag); scan components instead.
                foreach (var component in block.Entity.Components)
                {
                    if (component is not InventoryComponent inventory) continue;
                    var candidate = Describe(gridKey, precise, gridEntity, block, slot++, inventory);
                    candidates.Add(candidate);
                    entities[candidate.Key] = (gridEntity, block.Entity);
                }
            }
        }
        var result = StorageSelection.Build(gridCount, candidates, blockNameFilter, threadName);
        // Component type names of the selected grid and block: evidence of whether any identifier component exists.
        return result.Selected is not null && entities.TryGetValue(result.Selected.Key, out var selected)
            ? result with { SelectedGridComponents = ComponentTypes(selected.Grid), SelectedBlockComponents = ComponentTypes(selected.Block) }
            : result;
    }

    private static IReadOnlyList<string> ComponentTypes(Entity entity)
    {
        var names = new List<string>();
        foreach (var component in entity.Components)
            if (component is not null) names.Add(component.GetType().Name);
        names.Sort(StringComparer.Ordinal);
        return names;
    }

    // Entity.TryGet<WorldTransformComponent>() would need a default tag; scan components instead.
    private static (double X, double Y, double Z)? WorldPosition(Entity entity)
    {
        foreach (var component in entity.Components)
        {
            if (component is not WorldTransformComponent transform) continue;
            var position = transform.WorldTransform.Position;
            return (position.X, position.Y, position.Z);
        }
        return null;
    }

    private static StorageCandidate Describe(string gridKey, string gridPosition, Entity grid, CubeBlockComponent block,
        int slot, InventoryComponent inventory)
    {
        var items = new List<StorageItem>();
        foreach (var stack in inventory.Items)
            items.Add(new StorageItem(stack.Definition.Guid.ToString("D"), stack.Definition.DebugNameShort,
                (decimal)stack.Amount));
        var mass = inventory.Mass;
        var min = block.AABB.Min;
        return new StorageCandidate(
            gridKey,
            block.Definition.Guid.ToString("D"),
            block.Definition.DebugNameShort,
            StorageSelection.Position(min.X, min.Y, min.Z),
            block.BlockOrientation.ToString(),
            slot,
            inventory.Definition.Guid.ToString("D"),
            inventory.Definition.DebugNameShort,
            (decimal)mass.Current,
            (decimal)mass.Max,
            inventory.IsLootGenerated,
            items,
            gridPosition,
            grid.DEntity.ToString(),
            block.Entity.DEntity.ToString());
    }
}
