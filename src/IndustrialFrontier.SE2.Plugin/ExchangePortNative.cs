using IndustrialFrontier.Core;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Data;

namespace IndustrialFrontier.SE2.Plugin;

// R01 N1c: the retail Exchange port provider and the ONE file that reads the game for it. PLAYER BUILD (v0.2.0): listed in
// PluginSources.props for both configurations after the W2 window (docs/integration/R01-SPIKES.md, "W2 results"). This
// file also selects the provider for the panel's host (LifecyclePlugin.SelectRetailExchangeProvider below), so a build
// without it (the contract-test doubles) keeps UnavailableExchangePortProvider. The host still refuses every read and
// submission unless the world is enabled (a loaded ledger component), the player turned IFExchangeTrading on (default
// off) and the build is not paused as untested. Its static-grid fact needs VRage.Physics, a GameAssembly reference, so
// the release reference stubs include it. Every decision is in ExchangePortAdapter.cs (engine-free, contract tested);
// this file only reads facts and makes the two writes, AddItemByDef(allowPartial: false) and an exact RemoveItemByDef,
// each called only from ExchangePorts.BoundPort.Apply after a fresh identical read. Facts and signatures from
// docs/integration/R01-SPIKES.md (W1b results, build 26536832). No patching, no reflection. The contract-test doubles
// have no grid, conveyor or identity surface, so this file is the documented doubles exception
// (tests/scripts/Test-PlayerBuild.ps1); the guard tests pin its native call set. No Dev harness, fixture or probe type
// lives here: those stay in *.Dev.cs files and the Dev-only LedgerDriver.

public sealed partial class LedgerSessionComponent
{
    private volatile SettleClockStarter? settleClock;

    // At load: start the settle clock now; if the game time is not readable yet, the economy tick retries (RetrySettleClock)
    // and so does the first survey. The one failure line goes to the Verbose log.
    partial void StartSettleClock()
    {
        var server = Session;
        if (server is null) return;
        var starter = new SettleClockStarter(() => RetailExchangePortProvider.Instance.StartSettleClock(server),
            line => PlayerDiagnostics.SessionLog?.Write(line, DiagnosticsLogLevel.Verbose));
        settleClock = starter;
        starter.Ensure();
    }

    partial void RetrySettleClock(ref bool started) => started = settleClock?.Ensure() ?? false;
}

public sealed partial class LifecyclePlugin
{
    // Both configurations: the panel's Exchange host runs over the retail provider. Gated by the host, not here.
    partial void SelectRetailExchangeProvider(ref IExchangePortProvider provider) => provider = RetailExchangePortProvider.Instance;
}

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

    public PortConveyorFacts? ConveyorFacts(Session server, string portKey) => ExchangePorts.ConveyorFactsFor(World(server), portKey);

    public PortStatus? StatusFor(Session server, string portKey) => ExchangePorts.StatusFor(World(server), portKey);

    /// <summary>
    /// Starts the settle window's clock for this session (called through <see cref="SettleClockStarter"/> when the ledger
    /// session loads, and again on later ticks), so the window is measured from the load, not from the first time the panel
    /// looks at a container. True when the clock is running; false when the game time cannot be read yet.
    /// </summary>
    public bool StartSettleClock(Session server) => ExchangePorts.StartSettleClock(World(server));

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

    // Bounds the walk over one container's own conveyor nodes (a block has a handful); past it the answer is unknown.
    private const int MaxOwnNodes = 256;

    // Bounds the other blocks named or counted beside a linked container.
    private const int MaxLinkedBlocks = 32;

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
        var cellRadius = radiusMeters / CubeGridComponent.CELL_SIZE + 1.0;
        foreach (Entity gridEntity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++grids > maxGrids) return new PortScan(slots, true);
            if (Transform(gridEntity) is not { } transform || gridEntity.TryGet<CubeGridComponent>() is not { } grid) continue;
            var position = new PortPoint(transform.Position.X, transform.Position.Y, transform.Position.Z);
            // A grid can hold a block within the radius only if its origin is within the radius plus the grid's own extent
            // (the farthest corner of its cell boundary, any rotation) plus one block's margin.
            var storage = grid.CubeBlockStorage;
            var bounds = storage.Boundary;
            var reach = Math.Max(Corner(bounds.Min), Corner(bounds.Max)) * CubeGridComponent.CELL_SIZE + 2.0;
            if (position.DistanceTo(center) > radiusMeters + reach) continue;
            // Query only the grid cells of the sphere's bounding cube, in grid space (the inverse of GetWorldTransform's
            // position + orientation * cell * CELL_SIZE), so a large base far from the player costs nothing and the work
            // is the octree query over the blocks near the player, not a walk of every block on the grid.
            var offset = new Vector3((float)(center.X - position.X), (float)(center.Y - position.Y), (float)(center.Z - position.Z));
            var local = Quaternion.Inverse(transform.Orientation) * offset;
            double cx = local.X / CubeGridComponent.CELL_SIZE, cy = local.Y / CubeGridComponent.CELL_SIZE, cz = local.Z / CubeGridComponent.CELL_SIZE;
            if (!double.IsFinite(cx) || !double.IsFinite(cy) || !double.IsFinite(cz)) continue;
            var query = new BoundingBoxI(
                new Vector3I(Cell(cx - cellRadius, floor: true), Cell(cy - cellRadius, floor: true), Cell(cz - cellRadius, floor: true)),
                new Vector3I(Cell(cx + cellRadius, floor: false), Cell(cy + cellRadius, floor: false), Cell(cz + cellRadius, floor: false)));
            CubeBlockComponent[] near;
            using (var buffer = default(Buffer<CubeBlockComponent>))
            {
                storage.GetCubeBlocks(query, buffer);
                near = buffer.ToArray();
            }
            var seen = new HashSet<CubeBlockComponent>(ReferenceEqualityComparer.Instance);
            foreach (var block in near)
            {
                if (block is null || !seen.Add(block)) continue;
                if (++blocks > maxBlocks) return new PortScan(slots, true);
                if (!blockDefinitions.Contains(block.Definition.Guid)) continue;
                // Only a block found again at its own key cell (AABB.Min) can be resolved later by SlotsAtCell.
                if (ReferenceEquals(storage.TryGetCubeBlock(block.AABB.Min), block)) AddSlots(slots, gridEntity, grid, position, block);
            }
        }
        return new PortScan(slots, false);
    }

    public bool? PhysicallyLinked(object handle)
    {
        var inventory = Inventory(handle);
        var conveyor = inventory.ConveyorSystem;
        if (conveyor is null || !conveyor.IsInventoryRegistered(inventory)) return null;
        var graph = conveyor.ConveyorGraph;
        var start = graph.GetNodeByInventory(inventory);
        DEntity own = graph.GetNode(start).Owner;
        // Breadth-first over the container's own nodes only: the first node with another owner, or any cross-grid link,
        // ends the walk. Edges count by Multiplicity (built), never by IsEnabledMultiplicity or the nodes' IsEnabled, so
        // an unbuilt, damaged or switched-off part still counts as a physical link.
        var visited = new HashSet<int> { start };
        var pending = new Queue<int>();
        pending.Enqueue(start);
        while (pending.Count > 0)
        {
            var node = graph.GetNode(pending.Dequeue());
            if (node.LinkDecoration.HasValue) return true;
            foreach (var (other, edge) in node.Edges)
            {
                if (edge.Multiplicity <= 0) continue;
                if (!graph.GetNode(other).Owner.Equals(own)) return true;
                if (visited.Add(other))
                {
                    if (visited.Count > MaxOwnNodes) return null;
                    pending.Enqueue(other);
                }
            }
        }
        // Belt and braces: the graph's own link list, for any of the container's nodes.
        foreach (var (localNode, _, _) in graph.Links)
            if (visited.Contains(localNode)) return true;
        return false;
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
            // R01 W3: a corpse is not the player. While dead, presence is unknown (never the body's stale position); after a
            // respawn the corpse stays owned, so counting it would leave presence unknown until the body despawns. An
            // unreadable life state still counts, so "exactly one" never gets looser.
            if (entity.TryGet<CharacterLifeComponent>() is { IsAlive: false }) continue;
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
        var count = RawReach(inventory, cap);
        // Nothing reached although this grid's conveyor system is linked to another grid's: the link may be latent (W1b I c
        // saw a docked container reach nothing), so this is unknown, never isolated. HasConnectedSystems only demotes.
        return count == 0 && conveyor.HasConnectedSystems ? null : count;
    }

    private static int RawReach(InventoryComponent inventory, int cap)
    {
        var count = 0;
        foreach (var direction in Directions)
            foreach (var other in ConveyorSystemComponent.IterateReachableInventories(inventory, null, direction))
            {
                if (ReferenceEquals(other, inventory)) continue;
                if (++count >= cap) return count;
            }
        return count;
    }

    // Diagnostics only (no decision reads it): the raw conveyor facts behind the two null answers above. Allocates one
    // small set (GetConnectedSystems) and only runs for a container whose isolation is not Isolated, or a refused trade.
    public PortConveyorFacts? ConveyorFacts(object handle)
    {
        var inventory = Inventory(handle);
        var conveyor = inventory.ConveyorSystem;
        if (conveyor is null) return new PortConveyorFacts(false, null, null, null, null, null);
        var registered = conveyor.IsInventoryRegistered(inventory);
        int? systems = null;
        try { systems = conveyor.GetConnectedSystems().Count - 1; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        bool? linked = null;
        if (registered)
        {
            try { linked = PhysicallyLinked(handle); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }
        PortLinkedBlocks? blocks = null;
        if (linked == true)
        {
            try { blocks = LinkedBlocks(inventory); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }
        return new PortConveyorFacts(true, registered, systems, conveyor.HasConnectedSystems,
            registered ? RawReach(inventory, ExchangePorts.ReachCap) : null, linked, blocks);
    }

    // Display only (no decision reads it): the names of the other blocks that own a node one built edge away from the
    // container's own nodes, the same walk as PhysicallyLinked. A plain conveyor tube owns no node (it is part of the
    // edge), so the name is the block at the end of the run. Cross-grid links are left to the docked-ship words.
    private static PortLinkedBlocks? LinkedBlocks(InventoryComponent inventory)
    {
        var graph = inventory.ConveyorSystem!.ConveyorGraph;
        var start = graph.GetNodeByInventory(inventory);
        DEntity own = graph.GetNode(start).Owner;
        var visited = new HashSet<int> { start };
        var pending = new Queue<int>();
        pending.Enqueue(start);
        var others = new List<DEntity>();
        while (pending.Count > 0 && others.Count < MaxLinkedBlocks)
            foreach (var (other, edge) in graph.GetNode(pending.Dequeue()).Edges)
            {
                if (edge.Multiplicity <= 0) continue;
                var owner = graph.GetNode(other).Owner;
                if (!owner.Equals(own))
                {
                    if (!others.Contains(owner)) others.Add(owner);
                }
                else if (visited.Count < MaxOwnNodes && visited.Add(other)) pending.Enqueue(other);
            }
        return PortLinkedBlocks.From(others.Select(owner => BlockName(inventory, owner)));
    }

    private static string? BlockName(InventoryComponent inventory, DEntity owner)
    {
        if (Entity.TryGetFromDataEntity((inventory.Entity.Scene, owner)) is not { } block) return null;
        return block.TryGetLocalizedDisplayName() is { Length: > 0 } name
            ? name : block.TryGet<CubeBlockComponent>()?.Definition.LocalizableBlockTypeDisplayName.EvaluateText();
    }

    public bool? IsLootGenerated(object handle) => Inventory(handle).IsLootGenerated;

    public bool? FitsFilter(object handle, string itemDefinitionId) =>
        Item(itemDefinitionId) is { } item ? item.CanFitInventoryFilter(Inventory(handle)) : null;

    public string? DisplayName(object handle) => Inventory(handle).Entity.TryGetLocalizedDisplayName();

    // The game stores the block type's name until a rename overwrites it; a blank one counts as not renamed.
    public bool? IsNamed(object handle) =>
        Inventory(handle).Entity is var block && block.TryGet<FunctionalBlockComponent>() is { } functional
        && block.TryGet<CubeBlockComponent>() is { } cube
            ? !string.IsNullOrWhiteSpace(functional.DisplayName.RawText)
              && functional.DisplayName.RawText != cube.Definition.LocalizableBlockTypeDisplayName.RawText
            : null;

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

    private static int Cell(double value, bool floor)
    {
        var rounded = floor ? Math.Floor(value) : Math.Ceiling(value);
        return (int)Math.Clamp(rounded, int.MinValue / 2, int.MaxValue / 2);
    }

    private static WorldTransform? Transform(Entity entity)
    {
        foreach (var component in entity.Components)
            if (component is WorldTransformComponent transform) return transform.WorldTransform;
        return null;
    }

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
