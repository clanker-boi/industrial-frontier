using IndustrialFrontier.Core;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Physics.Data;

namespace IndustrialFrontier.SE2.LedgerDriver;

// DEV/TEST ONLY (never in the Player package; the Player policy forbids this type and file name). The live Exchange state
// dump: on demand, for every candidate port container (a block of the cargo family) in the world, the raw facts the
// Exchange host decides from, in one JSON-ready tree. It writes nothing and changes nothing: reads only, on the server
// scene thread, bounded by grid and block limits. The Visible/Snapshot probe adds it to visible-state.json (server.portFacts)
// on the `dump-port-facts` request, and the Scenario probe adds it to its scenarioVerify record and to each bind event, so
// step files and gates can assert on it. Schema if-port-facts/1.

internal static class LedgerPortFacts
{
    internal const string Schema = "if-port-facts/1";
    private const int MaxGrids = 512;
    private const int MaxContainers = 128;
    private const int MaxNodes = 256;

    /// <summary>
    /// Reads every cargo-family container: its block and grid names, port key, static state, distance from the local player,
    /// the conveyor facts (registered, systems, links, reach), the engine's own graph shape (own nodes, cross-owner edges,
    /// link decorations), the isolation verdict, the survey's candidate row and the bind verdict for the first station
    /// without a port. Also the settle timer and the bindings.
    /// </summary>
    internal static Dictionary<string, object?> Capture(Session server, LedgerSessionState state, IExchangePortProvider provider)
    {
        var world = new ExchangePortNative(server, new SessionAgeClock(static () => Environment.TickCount64));
        var ledger = state.Capture().Ledger;
        var exchange = ledger?.Exchange;
        var survey = exchange is null ? null : Safe(() => provider.SurveyBindCandidates(server, exchange));
        var player = Safe(() => world.LocalPlayerPosition());
        var station = ledger is null || exchange is null ? null
            : ledger.State.Stations.Select(s => s.Id).FirstOrDefault(id => exchange.Ports.All(p => p.StationId != id));
        var containers = new List<Dictionary<string, object?>>();
        var truncated = false;
        var grids = 0;
        foreach (Entity gridEntity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++grids > MaxGrids || containers.Count >= MaxContainers) { truncated = true; break; }
            if (gridEntity.TryGet<CubeGridComponent>() is not { } grid) continue;
            var gridName = gridEntity.DebugName;
            var isStatic = gridEntity.TryGet<GridPhysicsComponent>() is { } physics ? physics.GridMotionType == BodyArgs.Motion.Static : (bool?)null;
            var gridSystem = gridEntity.TryGet<ConveyorSystemComponent>();
            var position = Position(gridEntity);
            grid.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
            {
                if (containers.Count >= MaxContainers || !ExchangePorts.CargoBlocks.TryGetValue(block.Definition.Guid, out var cargoName)) return;
                var slot = 0;
                foreach (var component in block.Entity.Components)
                {
                    if (component is not InventoryComponent inventory) continue;
                    if (containers.Count >= MaxContainers) { truncated = true; return; }
                    var min = block.AABB.Min;
                    var key = position is { } g ? PortKey.TryFormat(g.X, g.Y, g.Z, min.X, min.Y, min.Z, block.Definition.Guid, slot) : null;
                    var blockPosition = block.Grid?.GetWorldTransform(min).Position;
                    var fact = new Dictionary<string, object?>
                    {
                        ["grid"] = gridName,
                        ["block"] = block.Entity.DebugName,
                        ["blockType"] = cargoName,
                        ["slot"] = slot,
                        ["key"] = key,
                        ["gridStatic"] = isStatic,
                        ["fromPlayerMeters"] = player is { } p && blockPosition is { } b
                            ? Math.Round(new PortPoint(b.X, b.Y, b.Z).DistanceTo(p), 2) : null,
                        ["lootGenerated"] = Safe(() => inventory.IsLootGenerated),
                        ["gridHasConveyorSystem"] = gridSystem is not null,
                        ["inventorySystemIsGridSystem"] = gridSystem is null || inventory.ConveyorSystem is null ? null : ReferenceEquals(inventory.ConveyorSystem, gridSystem)
                    };
                    var conveyor = Safe(() => world.ConveyorFacts(inventory));
                    fact["conveyor"] = conveyor is null ? null : new Dictionary<string, object?>
                    {
                        ["hasSystem"] = conveyor.HasSystem,
                        ["registered"] = conveyor.Registered,
                        ["connectedSystems"] = conveyor.ConnectedSystems,
                        ["hasConnectedSystems"] = conveyor.AnyLinkedSystem,
                        ["reachable"] = conveyor.Reachable,
                        ["physicallyLinked"] = conveyor.PhysicallyLinked
                    };
                    fact["linkedBlocks"] = conveyor?.Linked?.Names;
                    fact["linkedBlocksMore"] = conveyor?.Linked?.More;
                    // The product's status for this key (its own settle clock), and the panel's words for it.
                    var status = key is null ? null : Safe(() => provider.StatusFor(server, key));
                    fact["status"] = status?.Kind.ToString();
                    fact["statusReason"] = status?.Reason.ToString();
                    fact["statusSecondsLeft"] = status?.SecondsLeft;
                    fact["statusText"] = status is null ? null : PortStatusText.ForPort(status);
                    fact["graph"] = Graph(inventory);
                    fact["reachableNative"] = Safe(() => world.ReachableInventories(inventory, ExchangePorts.ReachCap));
                    fact["boundTo"] = exchange?.Ports.FirstOrDefault(x => x.PortKey == key)?.StationId;
                    if (key is not null && survey?.Find(key) is { } candidate)
                    {
                        fact["inSurvey"] = true;
                        fact["surveyConveyorConnected"] = candidate.ConveyorConnected;
                        fact["surveyStatic"] = candidate.IsStatic;
                        if (ledger is not null && station is not null)
                        {
                            var verdict = PortBindRules.Evaluate(ledger, station, null, candidate, survey);
                            fact["bindVerdictStation"] = station;
                            fact["bindVerdict"] = verdict.Refusal.ToString();
                        }
                    }
                    else fact["inSurvey"] = key is not null && survey is not null ? false : null;
                    containers.Add(fact);
                    slot++;
                }
            }, includeSubgrids: false);
        }
        return new Dictionary<string, object?>
        {
            ["schema"] = Schema,
            ["utc"] = DateTime.UtcNow.ToString("O"),
            ["settleWindowSeconds"] = ExchangePorts.SettleWindow.TotalSeconds,
            ["settling"] = survey?.Settling,
            ["sessionAgeSeconds"] = survey?.SessionAgeSeconds,
            ["surveyAvailable"] = survey is not null,
            ["gameFrameTimeSeconds"] = Safe(() => (double?)Math.Round(server.TryGet<IGameTime>()?.FrameTime.TotalSeconds ?? double.NaN, 1)),
            ["wallUptimeSeconds"] = Math.Round(Environment.TickCount64 / 1000.0, 1),
            ["bindings"] = exchange?.Ports.Select(p => new Dictionary<string, object?> { ["station"] = p.StationId, ["key"] = p.PortKey }).ToArray()
                ?? Array.Empty<Dictionary<string, object?>>(),
            ["truncated"] = truncated,
            ["containers"] = containers
        };
    }

    /// <summary>The engine's conveyor graph around one inventory: its node, its owner's nodes, edges to other owners and links.</summary>
    private static Dictionary<string, object?>? Graph(InventoryComponent inventory)
    {
        try
        {
            var conveyor = inventory.ConveyorSystem;
            if (conveyor is null || !conveyor.IsInventoryRegistered(inventory)) return null;
            var graph = conveyor.ConveyorGraph;
            var start = graph.GetNodeByInventory(inventory);
            var own = graph.GetNode(start).Owner;
            var visited = new HashSet<int> { start };
            var pending = new Queue<int>();
            pending.Enqueue(start);
            int otherOwnerEdges = 0, links = 0, builtEdges = 0, enabledEdges = 0;
            var capped = false;
            while (pending.Count > 0)
            {
                var node = graph.GetNode(pending.Dequeue());
                if (node.LinkDecoration.HasValue) links++;
                foreach (var (other, edge) in node.Edges)
                {
                    if (edge.Multiplicity > 0) builtEdges++;
                    if (edge.IsEnabledMultiplicity > 0) enabledEdges++;
                    if (edge.Multiplicity <= 0) continue;
                    if (!graph.GetNode(other).Owner.Equals(own)) { otherOwnerEdges++; continue; }
                    if (visited.Add(other))
                    {
                        if (visited.Count > MaxNodes) { capped = true; pending.Clear(); break; }
                        pending.Enqueue(other);
                    }
                }
            }
            return new Dictionary<string, object?>
            {
                ["ownNodes"] = visited.Count,
                ["builtEdges"] = builtEdges,
                ["enabledEdges"] = enabledEdges,
                ["otherOwnerEdges"] = otherOwnerEdges,
                ["linkedNodes"] = links,
                ["graphLinks"] = graph.Links.Count(),
                ["capped"] = capped
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return new Dictionary<string, object?> { ["error"] = ex.GetType().Name }; }
    }

    /// <summary>Whether the engine's graph shows any link from this container's nodes, or from its conveyor system to another
    /// grid. Null when it cannot be read in full.</summary>
    internal static bool? AnyLink(InventoryComponent inventory) =>
        Graph(inventory) is { } graph && graph.TryGetValue("capped", out var capped) && capped is false
            ? graph["otherOwnerEdges"] is > 0 || graph["linkedNodes"] is > 0 || graph["graphLinks"] is > 0
            : null;

    private static PortPoint? Position(Entity entity)
    {
        foreach (var component in entity.Components)
        {
            if (component is not WorldTransformComponent transform) continue;
            var p = transform.WorldTransform.Position;
            return new PortPoint(p.X, p.Y, p.Z);
        }
        return null;
    }

    private static T? Safe<T>(Func<T?> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return default; }
    }
}
