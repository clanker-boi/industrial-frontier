using System.Globalization;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;

namespace IndustrialFrontier.SE2.Plugin;

// DEV BUILD ONLY (Configuration=Dev): the opt-in positional storage inspection (IF_R00_STORAGE_BLOCK) used by the playtest and ledger drivers.
// Listed only in the Dev item group of PluginSources.props; never part of the Player plugin.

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
        Func<bool>? isCurrent = null, StorageReadLimits? limits = null) =>
        Inspect(server, blockNameFilter, out _, isCurrent, limits);

    /// <summary>
    /// Same read, also returning the selected inventory object for a caller already on the server scene
    /// thread (ADR-008 fixture adapter). Returning the reference is not a write; it is valid only within
    /// the caller's current synchronous continuation and must never be retained across awaits.
    /// </summary>
    internal static StorageInspection Inspect(Session server, string? blockNameFilter, out InventoryComponent? selectedInventory,
        Func<bool>? isCurrent = null, StorageReadLimits? limits = null)
    {
        selectedInventory = null;
        limits ??= StorageReadLimits.Default;
        limits.Validate();
        var threadName = Thread.CurrentThread.Name;
        if (isCurrent is not null && !isCurrent()) return StorageInspection.Failed(RequestExpired);
        if (!server.Scene.IsCurrentThreadDCS())
            return StorageInspection.Failed(NotOnServerSceneThread, false, threadName);
        if (server.IsUnloading) return StorageInspection.Failed(SessionUnloading, true, threadName);

        var exactKey = blockNameFilter?.Contains('/') == true ? blockNameFilter : null;
        var keyParts = exactKey?.Split('/');
        // This is only a conservative prefilter. Final selection always compares the WHOLE key.
        // An unfamiliar key shape retains the bounded discovery path; it cannot widen a match.
        var exactGrid = keyParts is { Length: 4 } && keyParts[0].StartsWith("grid[", StringComparison.Ordinal) &&
            keyParts[0].EndsWith(']') && keyParts[0].IndexOf('@') >= 6 ? keyParts[0] : null;
        var targetPosition = exactGrid is null ? null : exactGrid[(exactGrid.IndexOf('@') + 1)..];
        var candidates = new List<StorageCandidate>();
        var entities = new Dictionary<StorageCandidate, (Entity Grid, Entity Block, InventoryComponent Inventory)>(ReferenceEqualityComparer.Instance);
        var gridsVisited = 0;
        var gridCount = 0;
        var blocksCaptured = 0;
        var stacksCaptured = 0;
        StorageReadStatistics Statistics() => new(exactKey is null ? "Discovery" : "ExactTarget",
            gridsVisited, gridCount, blocksCaptured, candidates.Count, stacksCaptured);
        StorageInspection Refused(string budget, int limit, int observed) =>
            StorageInspection.Failed(LimitExceeded, true, threadName) with
            {
                LimitViolation = new StorageLimitViolation(budget, limit, observed),
                Statistics = Statistics()
            };

        foreach (Entity gridEntity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (isCurrent is not null && !isCurrent()) return StorageInspection.Failed(RequestExpired, true, threadName);
            if (server.IsUnloading) return StorageInspection.Failed(SessionUnloading, true, threadName);
            if (++gridsVisited > limits.MaxGrids)
                return Refused(nameof(StorageReadLimits.MaxGrids), limits.MaxGrids, gridsVisited);
            var world = WorldPosition(gridEntity);
            if (targetPosition is not null)
            {
                var positionKey = StorageSelection.GridKey(0, world);
                if (!string.Equals(positionKey[(positionKey.IndexOf('@') + 1)..], targetPosition, StringComparison.Ordinal))
                    continue; // Do not capture blocks or read inventories on unrelated grids.
            }
            var grid = gridEntity.Get<CubeGridComponent>();
            var blocks = new List<CubeBlockComponent>();
            var remaining = limits.MaxBlocks - blocksCaptured;
            var overLimit = false;
            // No verified early-stop overload. Never throw into the native visitor to stop it.
            grid.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
            {
                if (blocks.Count < remaining) blocks.Add(block);
                else overLimit = true;
            }, includeSubgrids: false);
            blocksCaptured += blocks.Count;
            if (overLimit)
                return Refused(nameof(StorageReadLimits.MaxBlocks), limits.MaxBlocks, blocksCaptured + 1);
            if (blocks.Count == 0) continue;
            var gridKey = StorageSelection.GridKey(blocks.Count, world);
            if (exactGrid is not null && !string.Equals(gridKey, exactGrid, StringComparison.Ordinal)) continue;
            gridCount++;
            var precise = StorageSelection.PrecisePosition(world);
            foreach (var block in blocks)
            {
                var min = block.AABB.Min;
                var prefix = $"{gridKey}/{StorageSelection.Position(min.X, min.Y, min.Z)}/{block.Definition.Guid:D}/";
                if (exactKey is not null && !exactKey.StartsWith(prefix, StringComparison.Ordinal)) continue;
                var slot = 0;
                foreach (var component in block.Entity.Components)
                {
                    if (component is not InventoryComponent inventory) continue;
                    var inventorySlot = slot++;
                    if (exactKey is not null && !string.Equals(exactKey,
                            prefix + inventorySlot.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)) continue;
                    if (candidates.Count >= limits.MaxInventories)
                        return Refused(nameof(StorageReadLimits.MaxInventories), limits.MaxInventories, candidates.Count + 1);
                    var candidate = Describe(gridKey, precise, gridEntity, block, inventorySlot, inventory, limits.MaxItemStacks, ref stacksCaptured);
                    if (candidate is null)
                        return Refused(nameof(StorageReadLimits.MaxItemStacks), limits.MaxItemStacks, stacksCaptured + 1);
                    candidates.Add(candidate);
                    entities[candidate] = (gridEntity, block.Entity, inventory);
                }
            }
        }
        // Do not stop at the first match: the rest of the bounded grid scan must rule out collisions.
        if (isCurrent is not null && !isCurrent()) return StorageInspection.Failed(RequestExpired, true, threadName);
        var result = StorageSelection.Build(gridCount, candidates, blockNameFilter, threadName) with { Statistics = Statistics() };
        if (result.Selected is null || !entities.TryGetValue(result.Selected, out var selected)) return result;
        selectedInventory = selected.Inventory;
        return result with { SelectedGridComponents = ComponentTypes(selected.Grid), SelectedBlockComponents = ComponentTypes(selected.Block) };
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

    private static StorageCandidate? Describe(string gridKey, string gridPosition, Entity grid, CubeBlockComponent block, int slot,
        InventoryComponent inventory, int maxStacks, ref int stacksCaptured)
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
