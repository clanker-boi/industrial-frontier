using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;

namespace IndustrialFrontier.SE2.Plugin;

/// <summary>
/// Read-only DEV-002a probe. Uses the retail-inspected server Scene.MoveToDCS continuation
/// path, and rechecks synchronization/unloading at execution. This is not write authority.
/// Limits bound retained snapshots and post-visitor processing, not native traversal time.
/// </summary>
public static class StorageInspector
{
    public const string SessionUnloading = "SessionUnloading";
    public const string NotOnServerSceneThread = "NotOnServerSceneThread";
    public const string RequestExpired = "RequestExpired";
    public const string LimitExceeded = "InspectionLimitExceeded";

    // isCurrent may read host lifecycle flags only, never unsynchronized game objects.
    // The completion callback runs on the scene thread and must not block.
    public static void Schedule(Session server, string? blockNameFilter, Action<StorageInspection> completed,
        Func<bool>? isCurrent = null, StorageReadLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(completed);
        limits ??= StorageReadLimits.Default;
        limits.Validate();
        try
        {
            var token = server.Scene.MoveToDCS();
            token.OnCompleted(() =>
            {
                StorageInspection result;
                try { result = Inspect(server, blockNameFilter, isCurrent, limits); }
                catch (Exception ex) { result = StorageInspection.Failed(ex.GetType().Name); }
                Complete(completed, result);
            });
        }
        catch (Exception ex) { Complete(completed, StorageInspection.Failed(ex.GetType().Name)); }
    }

    private static void Complete(Action<StorageInspection> completed, StorageInspection result)
    {
        try { completed(result); }
        catch (Exception) { /* never propagate observer failures into the game queue */ }
    }

    internal static StorageInspection Inspect(Session server, string? blockNameFilter,
        Func<bool>? isCurrent = null, StorageReadLimits? limits = null)
    {
        limits ??= StorageReadLimits.Default;
        limits.Validate();
        var threadName = Thread.CurrentThread.Name;
        if (isCurrent is not null && !isCurrent()) return StorageInspection.Failed(RequestExpired);
        if (!server.Scene.IsCurrentThreadDCS())
            return StorageInspection.Failed(NotOnServerSceneThread, false, threadName);
        if (server.IsUnloading) return StorageInspection.Failed(SessionUnloading, true, threadName);

        var candidates = new List<StorageCandidate>();
        var entities = new Dictionary<StorageCandidate, (Entity Grid, Entity Block)>(ReferenceEqualityComparer.Instance);
        var gridsVisited = 0;
        var gridCount = 0;
        var blocksCaptured = 0;
        var stacksCaptured = 0;
        foreach (Entity gridEntity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (isCurrent is not null && !isCurrent()) return StorageInspection.Failed(RequestExpired, true, threadName);
            if (server.IsUnloading) return StorageInspection.Failed(SessionUnloading, true, threadName);
            if (++gridsVisited > limits.MaxGrids) return StorageInspection.Failed(LimitExceeded, true, threadName);
            var grid = gridEntity.Get<CubeGridComponent>();
            var blocks = new List<CubeBlockComponent>();
            var remaining = limits.MaxBlocks - blocksCaptured;
            var overLimit = false;
            // This native visitor has no verified early-stop overload. Do not throw from it merely
            // to interrupt traversal: retain bounded data and refuse the incomplete snapshot after it.
            grid.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
            {
                if (blocks.Count < remaining) blocks.Add(block);
                else overLimit = true;
            }, includeSubgrids: false);
            if (overLimit) return StorageInspection.Failed(LimitExceeded, true, threadName);
            blocksCaptured += blocks.Count;
            if (blocks.Count == 0) continue;
            gridCount++;
            // No enumeration-derived #2/#3 suffix. A collision must remain visible and unselectable.
            var world = WorldPosition(gridEntity);
            var gridKey = StorageSelection.GridKey(blocks.Count, world);
            var precise = StorageSelection.PrecisePosition(world);
            foreach (var block in blocks)
            {
                var slot = 0;
                foreach (var component in block.Entity.Components)
                {
                    if (component is not InventoryComponent inventory) continue;
                    if (candidates.Count >= limits.MaxInventories)
                        return StorageInspection.Failed(LimitExceeded, true, threadName);
                    var candidate = Describe(gridKey, precise, gridEntity, block, slot++, inventory,
                        limits.MaxItemStacks, ref stacksCaptured);
                    if (candidate is null) return StorageInspection.Failed(LimitExceeded, true, threadName);
                    candidates.Add(candidate);
                    entities[candidate] = (gridEntity, block.Entity);
                }
            }
        }
        if (isCurrent is not null && !isCurrent()) return StorageInspection.Failed(RequestExpired, true, threadName);
        var result = StorageSelection.Build(gridCount, candidates, blockNameFilter, threadName);
        // Component type names of the selected grid and block: evidence of whether any identifier component exists.
        return result.Selected is not null && entities.TryGetValue(result.Selected, out var selected)
            ? result with { SelectedGridComponents = ComponentTypes(selected.Grid), SelectedBlockComponents = ComponentTypes(selected.Block) }
            : result;
    }

    private static IReadOnlyList<string> ComponentTypes(Entity entity)
    {
        var names = new List<string>();
        foreach (var component in entity.Components)
            if (component is not null) names.Add(component.GetType().Name);
        names.Sort(StringComparer.Ordinal);
        return names.AsReadOnly();
    }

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

    private static StorageCandidate? Describe(string gridKey, string gridPosition, Entity grid, CubeBlockComponent block,
        int slot, InventoryComponent inventory, int maxStacks, ref int stacksCaptured)
    {
        var items = new List<StorageItem>();
        foreach (var stack in inventory.Items)
        {
            if (stacksCaptured >= maxStacks) return null;
            stacksCaptured++;
            items.Add(new StorageItem(stack.Definition.Guid.ToString("D"), stack.Definition.DebugNameShort,
                (decimal)stack.Amount));
        }
        var mass = inventory.Mass;
        var min = block.AABB.Min;
        return new StorageCandidate(gridKey, block.Definition.Guid.ToString("D"), block.Definition.DebugNameShort,
            StorageSelection.Position(min.X, min.Y, min.Z), block.BlockOrientation.ToString(), slot,
            inventory.Definition.Guid.ToString("D"), inventory.Definition.DebugNameShort,
            (decimal)mass.Current, (decimal)mass.Max, inventory.IsLootGenerated, items.AsReadOnly(),
            gridPosition, grid.DEntity.ToString(), block.Entity.DEntity.ToString());
    }
}
