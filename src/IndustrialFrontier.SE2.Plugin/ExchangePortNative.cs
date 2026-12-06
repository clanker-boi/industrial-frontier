using IndustrialFrontier.Core;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Data;

namespace IndustrialFrontier.SE2.Plugin;

// R01 N1c: the retail Exchange port provider and the ONE file that reads the game for it. PLAYER BUILD: listed in
// PluginSources.props for both configurations, but production does NOT use it: ExchangeHost.ProductionProvider stays
// UnavailableExchangePortProvider until the W2 integration window measures Player port trades on the server scene. Only
// the Dev build selects it (LifecyclePlugin.LedgerPanel.Dev.cs), and the host still refuses every read and submission
// while IFExchangeTrading is off (its default). Every decision is in ExchangePortAdapter.cs (engine-free, contract
// tested); this file only reads facts and makes the two writes, AddItemByDef(allowPartial: false) and an exact
// RemoveItemByDef, each called only from ExchangePorts.BoundPort.Apply after a fresh identical read. Facts and signatures
// from docs/integration/R01-SPIKES.md (W1b results, build 26536832). No patching, no reflection. The contract-test
// doubles have no grid, conveyor or identity surface, so this file is the documented doubles exception
// (tests/scripts/Test-PlayerBuild.ps1); the guard tests pin its native call set.

/// <summary>The retail provider: a thin bridge from the host's seam to <see cref="ExchangePorts"/> over one session.</summary>
internal sealed class RetailExchangePortProvider : IExchangePortProvider
{
    public static RetailExchangePortProvider Instance { get; } = new();

    private readonly SessionAgeClock clock = new(() => Environment.TickCount64);

    private RetailExchangePortProvider() { }

    /// <summary>Compiled against the game API this build targets; the untested-build pause is the host's own gate.</summary>
    public bool IsAvailable => true;

    public string? CommodityDefinitionId(Session server) => ExchangePorts.CommodityDefinitionId(World(server));

    public IPortInventory? PortFor(Session server, string portKey) => ExchangePorts.PortFor(World(server), portKey);

    public StationPresence? MeasurePresence(Session server, string portKey) => ExchangePorts.MeasurePresence(World(server), portKey);

    public PortBindSurvey? SurveyBindCandidates(Session server, WorldExchange exchange) =>
        ExchangePorts.SurveyBindCandidates(World(server), exchange);

    private ExchangePortNative World(Session server) => new(server ?? throw new ArgumentNullException(nameof(server)), clock);
}

/// <summary>
/// The native reads and writes, for one server session. Holds only the session and the clock: no grid, block or
/// inventory reference outlives the call that read it (W1b K: after a split two grids share a position, so every lookup
/// scans again). Every member runs on the server scene thread inside the host's continuation.
/// </summary>
internal sealed class ExchangePortNative(Session server, SessionAgeClock clock) : IExchangePortWorld
{
    // Bounds the character walk; only characters owned by LocalIdentity count toward "exactly one".
    private const int MaxCharacters = 4096;

    public bool OnServerScene() => !server.IsUnloading && server.Scene.IsCurrentThreadDCS();

    // Wall clock and game time (IGameTime.FrameTime: pauses with the game); null when the game time is unavailable.
    public TimeSpan? SessionAge() => clock.Age(server, server.TryGet<IGameTime>()?.FrameTime);

    public PortScan SlotsAtCell(Func<PortPoint, bool> gridMatches, int cellX, int cellY, int cellZ, int maxGrids)
    {
        var slots = new List<PortSlot>();
        var grids = 0;
        var cell = new Vector3I(cellX, cellY, cellZ);
        foreach (Entity gridEntity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++grids > maxGrids) return new PortScan(slots, true);
            if (Position(gridEntity) is not { } position || !gridMatches(position)) continue;
            var grid = gridEntity.TryGet<CubeGridComponent>();
            if (grid?.CubeBlockStorage.TryGetCubeBlock(cell) is not { } block) continue;
            AddSlots(slots, gridEntity, grid, position, block);
        }
        return new PortScan(slots, false);
    }

    public PortScan SlotsNear(PortPoint center, double radiusMeters, IReadOnlySet<Guid> blockDefinitions, int maxGrids, int maxBlocks)
    {
        var slots = new List<PortSlot>();
        int grids = 0, blocks = 0;
        var truncated = false;
        foreach (Entity gridEntity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++grids > maxGrids) return new PortScan(slots, true);
            if (Position(gridEntity) is not { } position || gridEntity.TryGet<CubeGridComponent>() is not { } grid) continue;
            // A grid can hold a block within the radius only if its origin is within the radius plus the grid's own extent
            // (the farthest corner of its cell boundary, any rotation) plus one block's margin.
            var box = grid.CubeBlockStorage.Boundary;
            var reach = Math.Max(Corner(box.Min), Corner(box.Max)) * CubeGridComponent.CELL_SIZE + 2.0;
            if (position.DistanceTo(center) > radiusMeters + reach) continue;
            var found = new List<CubeBlockComponent>();
            // No verified early-stop overload exists, so the visitor only stops capturing at the limit.
            grid.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
            {
                if (++blocks > maxBlocks) { truncated = true; return; }
                if (blockDefinitions.Contains(block.Definition.Guid)) found.Add(block);
            }, includeSubgrids: false);
            // Only a block found again at its own key cell (AABB.Min) can be resolved later by SlotsAtCell, so list only those.
            foreach (var block in found)
                if (ReferenceEquals(grid.CubeBlockStorage.TryGetCubeBlock(block.AABB.Min), block))
                    AddSlots(slots, gridEntity, grid, position, block);
            if (truncated) return new PortScan(slots, true);
        }
        return new PortScan(slots, false);
    }

    public PortPoint? LocalPlayerPosition()
    {
        var identities = server.TryGet<IdentitiesSessionComponent>() ?? server.SessionComponents.TryGet<IdentitiesSessionComponent>();
        if (identities is null) return null;
        var local = identities.LocalIdentity;
        PortPoint? found = null;
        var matches = 0;
        var seen = 0;
        foreach (Entity entity in server.GetEntitiesOfType<CharacterComponent>())
        {
            if (++seen > MaxCharacters) return null;
            if (entity.TryGetOwner() is not { } owner || !owner.Equals(local)) continue;
            if (++matches > 1) return null;
            found = Position(entity);
        }
        return matches == 1 ? found : null;
    }

    public PortContents? Contents(object handle)
    {
        var inventory = Inventory(handle);
        var stacks = new List<PortStack>();
        foreach (var stack in inventory.Items)
            stacks.Add(new PortStack(stack.Definition.Guid.ToString("D"), (decimal)stack.Amount, stack.MetaData is not null));
        var mass = inventory.Mass;
        return new PortContents(stacks.AsReadOnly(), (decimal)mass.Current, (decimal)mass.Max, inventory.Definition.MaxStacks);
    }

    public int? ReachableInventories(object handle, int cap)
    {
        var inventory = Inventory(handle);
        var conveyor = inventory.ConveyorSystem;
        // No conveyor system iterates as empty, and an unregistered inventory is not in the graph: both are unknown.
        if (conveyor is null || !conveyor.IsInventoryRegistered(inventory)) return null;
        var count = 0;
        foreach (var direction in Directions)
            foreach (var other in ConveyorSystemComponent.IterateReachableInventories(inventory, null, direction))
            {
                if (ReferenceEquals(other, inventory)) continue;
                if (++count >= cap) return count;
            }
        // Nothing reached although this grid's conveyor system is linked to another grid's: the link may be latent (W1b I c
        // saw a docked container reach nothing), so this is unknown, never isolated. HasConnectedSystems only demotes.
        return count == 0 && conveyor.HasConnectedSystems ? null : count;
    }

    public bool? IsLootGenerated(object handle) => Inventory(handle).IsLootGenerated;

    public bool? FitsFilter(object handle, string itemDefinitionId) =>
        Item(itemDefinitionId) is { } item ? item.CanFitInventoryFilter(Inventory(handle)) : null;

    public string? DisplayName(object handle) => Inventory(handle).Entity.TryGetLocalizedDisplayName();

    public PortItemDefinition? ItemDefinition(string itemDefinitionId) => Item(itemDefinitionId) is { } item
        ? new PortItemDefinition(item.Guid.ToString("D"), item.IsStackable, item.IsDivisible, (decimal)item.MassPerUnit)
        : null;

    public decimal Add(object handle, string itemDefinitionId, long units) =>
        (decimal)Inventory(handle).AddItemByDef(Definition(itemDefinitionId), null, (FixedPoint)(decimal)units, allowPartial: false);

    public decimal Remove(object handle, string itemDefinitionId, long units) =>
        (decimal)Inventory(handle).RemoveItemByDef(Definition(itemDefinitionId), (FixedPoint)(decimal)units).Amount;

    private static void AddSlots(List<PortSlot> slots, Entity gridEntity, CubeGridComponent grid, PortPoint position, CubeBlockComponent block)
    {
        var min = block.AABB.Min;
        var world = grid.GetWorldTransform(min).Position;
        var isStatic = gridEntity.TryGet<GridPhysicsComponent>() is { } physics ? physics.GridMotionType == BodyArgs.Motion.Static : (bool?)null;
        var slot = 0;
        foreach (var component in block.Entity.Components)
        {
            if (component is not InventoryComponent inventory) continue;
            slots.Add(new PortSlot(inventory, position, min.X, min.Y, min.Z, block.Definition.Guid, slot++, isStatic,
                new PortPoint(world.X, world.Y, world.Z)));
        }
    }

    private static readonly bool[] Directions = [true, false];

    private static double Corner(Vector3I cell) => Math.Sqrt((double)cell.X * cell.X + (double)cell.Y * cell.Y + (double)cell.Z * cell.Z);

    private static PortPoint? Position(Entity entity)
    {
        foreach (var component in entity.Components)
        {
            if (component is not WorldTransformComponent transform) continue;
            var position = transform.WorldTransform.Position;
            return new PortPoint(position.X, position.Y, position.Z);
        }
        return null;
    }

    private static InventoryComponent Inventory(object handle) =>
        handle as InventoryComponent ?? throw new ArgumentException("Not a native inventory handle.", nameof(handle));

    private static ItemDefinition? Item(string itemDefinitionId) =>
        Guid.TryParseExact(itemDefinitionId, "D", out var id) && Singleton<DefinitionManager>.Instance is { } definitions &&
        definitions.TryGetDefinition<ItemDefinition>(id, out var item) ? item : null;

    private static ItemDefinition Definition(string itemDefinitionId) =>
        Item(itemDefinitionId) ?? throw new InvalidOperationException("Item definition not found.");
}
