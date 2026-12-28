using System.Diagnostics;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.GameSystems.GridPrefabs;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Utils;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Voxels.Components;

namespace IndustrialFrontier.SE2.LedgerDriver;

// DEV/TEST ONLY (the generic scenario builder, probes/scenarios/README.md). Test-only ledger driver, never shipped, never
// linked into the contract tests, never in a default case set. It runs a scenario plan (scenario-plan.json in the run folder,
// compiled by scripts/SE2.Scenario.ps1 from a scenario file) so that a new test needs a scenario file, not new probe code.
//
// Scenario (a fresh, disposable EmptyWorld or SurvivalNOFTUE world, hidden; the ledger initialized by the driver from the
//   real fixture market when the plan's ledger is Active): settles the character, takes the scenario frame from it (up, and
//   on a planet the first of four forwards whose downward ray at the first surface entity hits a voxel), spawns every
//   entity in order (each grid's blocks laid out by DevShipLayout from their own definitions, so every block mounts),
//   seeds the declared inventory, sets the Exchange up and binds the declared ports through the product ExchangeHost (the
//   character beside each port for the settle window first), moves the character to its spot (optionally seated), records
//   every fact the generic gates need (scenarioVerify) and saves.
// ScenarioCheck (this run's own save, a COPY of the Scenario save, hidden, never saved): re-reads the same plan, waits the
//   settle window when the plan has isolated ports, and records the same facts from the loaded world.
// The verdicts are pure PowerShell (scripts/SE2.Scenario.ps1 Get-SE2ScenarioGates); this probe only places and reads.
//
// Every world write sits in the SCENARIO WRITES region and starts with the Build guard; every write goes through
// LedgerSpikeNative or DevCharacterPlacement. No Harmony, no patching, no reflection.
internal sealed class LedgerScenarioProbe(LedgerDriverConfig cfg, LedgerSessionState state, Session server, Action done) : ILedgerUiProbe
{
    private const double CellMeters = 0.25;
    private const double SettleMeters = 0.05;
    private const int SettleTicks = 3;
    private const double RayAbove = 10;
    private const double RayLength = 30;
    private const double BesideMeters = 3;
    private const double BesideUp = 1.5;
    private const int RecordAfterTicks = 12;
    private const int MaxGrids = 512;
    private const int MaxScanBlocks = 40_000;
    private const int MaxReach = 64;
    private const int HostWaitTicks = 60;
    private const int DockWaitTicks = 20;
    private const int DockStage = 7;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan MinSettle = TimeSpan.FromSeconds(10);

    private readonly Stopwatch wall = new();
    private readonly object gate = new();
    private readonly IExchangePortProvider provider = LifecyclePlugin.DevExchangeProvider;
    private readonly Dictionary<string, Vector3D> sites = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<DevShipLayout.Part>> layouts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Vector3D> early = new(StringComparer.Ordinal);
    private readonly Dictionary<string, object?> build = new();
    private ScenarioPlan? plan;
    private string planProblem = "";
    private ExchangeHost? host;
    private Timer? timer;
    private int disposed;
    private int queued;
    private int finished;
    private int ticks;
    private int readyTick = -1;
    private Vector3D? lastCharacter;
    private int stableTicks;
    private int rayState; // 0 not requested, 1 requested, 2 done
    private (double X, double Y, double Z) frameUp = (0, 1, 0);
    private (double X, double Y, double Z)[] frameForwards = [];
    private Vector3D frameCharacter;
    private List<Dictionary<string, object?>>? rayRows;
    private int chosenFrame = -1;
    private Vector3D? probeSurface;
    private string? rayError;
    private int stage;
    private int stageTick;
    private int bindIndex;
    private int dockIndex;
    private int dockTries;
    private Dictionary<string, object?> dockDetail = new();
    private int recordWait = RecordAfterTicks;
    private bool scanTruncated;
    private string? pending;
    private int pendingTick;

    private bool Build => cfg.Spike == LedgerDriverConfig.SpikeScenario;
    private bool Surface => plan?.World == ScenarioPlan.WorldSurvival;
    private int MaxTicks => 180 + (plan is null ? 0 : plan.Bindings.Length * (plan.SettleSeconds + HostWaitTicks) + plan.SettleSeconds +
        plan.Entities.Count(e => e.Dock is not null) * (DockWaitTicks + 2));

    public void Start()
    {
        plan = ScenarioPlan.Parse(cfg.ReadScenarioPlan(), out planProblem);
        if (plan is not null && Build && plan.Exchange) host = ExchangeHost.ForProvider(provider, Report);
        cfg.WriteEvent("scenarioStart", plan is null ? "PlanRefused" : null, new Dictionary<string, object?>
        {
            ["mode"] = cfg.Spike,
            ["scenario"] = plan?.Name,
            ["world"] = plan?.World,
            ["planProblem"] = planProblem,
            ["hostBuilt"] = host is not null,
            ["tradingOptIn"] = PlayerDiagnostics.Settings.IFExchangeTrading,
            ["ledgerMode"] = state.Mode.ToString(),
            ["revision"] = state.Capture().Revision
        });
        if (plan is null) { Finish("spikeFailed", "PlanRefused"); return; }
        wall.Start();
        timer = new Timer(_ => Queue(), null, Interval, Interval);
    }

    private void Report(string message) =>
        cfg.WriteEvent("scenarioHostReport", null, new Dictionary<string, object?> { ["message"] = Trim(message) });

    private void Queue()
    {
        if (Volatile.Read(ref disposed) != 0 || Volatile.Read(ref finished) != 0 ||
            Interlocked.CompareExchange(ref queued, 1, 0) != 0) return;
        var submitted = false;
        try
        {
            if (!VRageCore.HasValue) return;
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                try
                {
                    server.Scene.MoveToDCS().OnCompleted(() =>
                    {
                        try { lock (gate) Tick(); }
                        catch (Exception ex) { Fail(ex, "tick"); }
                        finally { Interlocked.Exchange(ref queued, 0); }
                    });
                }
                catch (Exception ex)
                {
                    Fail(ex, "queue");
                    Interlocked.Exchange(ref queued, 0);
                }
            });
            submitted = true;
        }
        catch (Exception ex) { Fail(ex, "enqueue"); }
        finally { if (!submitted) Interlocked.Exchange(ref queued, 0); }
    }

    /// <summary>Server scene thread, under gate.</summary>
    private void Tick()
    {
        if (Volatile.Read(ref disposed) != 0 || Volatile.Read(ref finished) != 0 || plan is null) return;
        if (!server.Scene.IsCurrentThreadDCS()) { Finish("spikeFailed", StorageInspector.NotOnServerSceneThread); return; }
        if (server.IsUnloading) { Finish("spikeFailed", StorageInspector.SessionUnloading); return; }
        ticks++;
        if (readyTick < 0)
        {
            var character = FindLocalCharacter();
            var timedOut = wall.Elapsed > ReadyTimeout;
            TrackSettle(character);
            var settled = character is not null && stableTicks >= SettleTicks && wall.Elapsed >= MinSettle;
            if (!timedOut && !settled) return;
            if (Volatile.Read(ref rayState) == 0 && Frame(character))
            {
                if (Build && Surface) { RequestRays(); return; }
                chosenFrame = 0;
                Volatile.Write(ref rayState, 2);
            }
            if (Volatile.Read(ref rayState) == 1 && !timedOut) return;
            readyTick = ticks;
            stageTick = ticks;
            cfg.WriteEvent("scenarioReady", null, new Dictionary<string, object?>
            {
                ["mode"] = cfg.Spike,
                ["ticks"] = ticks,
                ["elapsedMs"] = wall.ElapsedMilliseconds,
                ["characterFound"] = character is not null,
                ["timedOut"] = timedOut,
                ["ledgerMode"] = state.Mode.ToString()
            });
            if (!Build)
            {
                // The check re-lays the plan out (deterministic, definitions only) to know each grid's planned block count,
                // and waits the settle window when an isolated port must read Isolated.
                foreach (var entity in plan.Entities) Layout(entity, new Dictionary<string, object?>());
                recordWait = Math.Max(RecordAfterTicks, plan.Entities.Any(e => e.Isolated) ? plan.SettleSeconds : 0);
                Next(6);
            }
        }
        if (Build) BuildTimeline();
        else if (stage == 6) RecordWhenDue();
        if (Volatile.Read(ref finished) == 0 && ticks - readyTick >= MaxTicks)
        {
            cfg.WriteEvent("scenarioVerify", "WindowEnded", new Dictionary<string, object?> { ["stage"] = stage, ["pending"] = pending });
            Complete();
        }
    }

    private void Step(string what, Action run)
    {
        try { run(); }
        catch (Exception ex)
        {
            cfg.WriteEvent("spikeStepError", ex.GetType().Name, new Dictionary<string, object?> { ["spike"] = "Scenario-" + what, ["message"] = Trim(ex.Message) });
        }
    }

    private void Next(int next)
    {
        stage = next;
        stageTick = ticks;
    }

    private int InStage => ticks - stageTick;

    private void RecordWhenDue()
    {
        if (InStage == recordWait / 2)
            foreach (var entity in plan!.Entities.Where(e => e.Motion == "dynamic"))
                if (Position(FindGrid(plan.GridName(entity))) is { } at) early[entity.Name] = at;
        if (InStage < recordWait) return;
        Step("record", Record);
        Complete();
    }

    // ---- reads ------------------------------------------------------------------------------------------------------
    private readonly record struct CharacterFacts(int Owned, int Alive, Entity? FirstAlive, Entity? First);

    private CharacterFacts Characters()
    {
        var local = LocalIdentity();
        int owned = 0, alive = 0, seen = 0;
        Entity? firstAlive = null, first = null;
        foreach (Entity entity in server.GetEntitiesOfType<CharacterComponent>())
        {
            if (++seen > 256) break;
            if (entity.TryGetOwner() is not { } owner || local is not { } l || !owner.Equals(l)) continue;
            owned++;
            first ??= entity;
            if (entity.TryGet<CharacterLifeComponent>()?.IsAlive == true) { alive++; firstAlive ??= entity; }
        }
        return new CharacterFacts(owned, alive, firstAlive, first);
    }

    private IdentityId? LocalIdentity() =>
        (server.TryGet<IdentitiesSessionComponent>() ?? server.SessionComponents.TryGet<IdentitiesSessionComponent>())?.LocalIdentity;

    private Entity? FindLocalCharacter()
    {
        var facts = Characters();
        return facts.FirstAlive ?? facts.First;
    }

    private Entity? FindGrid(string name)
    {
        var seen = 0;
        foreach (Entity grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++seen > MaxGrids) { scanTruncated = true; break; }
            if (grid.DebugName == name) return grid;
        }
        return null;
    }

    /// <summary>The named blocks on one grid (by block debug name), not its subgrids.</summary>
    private Dictionary<string, CubeBlockComponent> Blocks(Entity? grid, out int count)
    {
        var found = new Dictionary<string, CubeBlockComponent>(StringComparer.Ordinal);
        var blocks = 0;
        grid?.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
        {
            if (++blocks > MaxScanBlocks) { scanTruncated = true; return; }
            if (block.Entity.DebugName is { } name) found.TryAdd(name, block);
        }, includeSubgrids: false);
        count = blocks;
        return found;
    }

    private static InventoryComponent? FirstInventory(Entity entity)
    {
        foreach (var component in entity.Components)
            if (component is InventoryComponent inventory) return inventory;
        return null;
    }

    private static ISeat? Seat(Entity entity)
    {
        foreach (var component in entity.Components)
            if (component is ISeat seat) return seat;
        return null;
    }

    private static string? KeyOf(CubeBlockComponent block)
    {
        if (block.Grid is not { } grid || Position(grid.Entity) is not { } g || FirstInventory(block.Entity) is null) return null;
        var min = block.AABB.Min;
        return PortKey.TryFormat(g.X, g.Y, g.Z, min.X, min.Y, min.Z, block.Definition.Guid, 0);
    }

    private static Vector3D? BlockPosition(CubeBlockComponent block) => block.Grid?.GetWorldTransform(block.AABB.Min).Position;

    /// <summary>One provider read of a port, as the host makes it: the writers verdict and the failure, if any.</summary>
    private (string? Writers, string? Failure) Observe(string? key)
    {
        var item = state.Capture().Ledger?.Exchange?.ItemDefinitionId ?? provider.CommodityDefinitionId(server);
        if (key is null || item is null) return (null, "noKeyOrItem");
        var port = provider.PortFor(server, key);
        if (port is null) return (null, "notResolved");
        var read = port.Observe(key, item);
        return (read.Observation?.Writers.ToString(), read.Failure);
    }

    private static decimal? Count(InventoryComponent? inventory, Guid item)
    {
        if (inventory is null) return null;
        var definitions = Singleton<DefinitionManager>.Instance;
        return definitions is not null && definitions.TryGetDefinition<ItemDefinition>(item, out var found) ? (decimal)inventory.CountItem(found) : null;
    }

    private static double[]? Xyz(Vector3D? v) => v is { } p ? [Math.Round(p.X, 3), Math.Round(p.Y, 3), Math.Round(p.Z, 3)] : null;

    /// <summary>Every fact the generic gates need, read from the world and the ledger.</summary>
    private void Record()
    {
        var p = plan!;
        var character = FindLocalCharacter();
        string? seatedIn = null;
        var entities = new List<Dictionary<string, object?>>();
        var local = LocalIdentity();
        var ironOre = LedgerSpikeProbe.IronOre;
        foreach (var entity in p.Entities)
        {
            var gridName = p.GridName(entity);
            var grid = FindGrid(gridName);
            var named = Blocks(grid, out var count);
            var thrust = new SortedSet<string>(StringComparer.Ordinal);
            int powerable = 0, supplied = 0;
            grid?.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
            {
                if (block.Entity.TryGet<ThrusterComponent>() is { } thruster)
                    thrust.Add(block.BlockOrientation.TransformDirection(thruster.Definition.ThrustDirection).ToString());
                if (block.Entity.TryGet<PowerableBlockComponent>() is { } power)
                {
                    powerable++;
                    if (power.Supplied) supplied++;
                }
            }, includeSubgrids: false);
            var blockFacts = new List<Dictionary<string, object?>>();
            InventoryComponent? cargo = null, connectorInventory = null;
            foreach (var spec in entity.Blocks)
            {
                var name = p.BlockName(spec);
                var fact = new Dictionary<string, object?> { ["name"] = name, ["role"] = spec.Role, ["found"] = named.ContainsKey(name) };
                if (named.TryGetValue(name, out var block))
                {
                    var inventory = FirstInventory(block.Entity);
                    var key = KeyOf(block);
                    fact["position"] = Xyz(BlockPosition(block));
                    fact["inventory"] = inventory is not null;
                    if (inventory is not null)
                    {
                        var stacks = 0;
                        foreach (var _ in inventory.Items) stacks++;
                        fact["stacks"] = stacks;
                        fact["ore"] = Count(inventory, ironOre);
                    }
                    fact["key"] = key;
                    if (block.Entity.TryGet<ConnectorComponent>() is { } connector) fact["connected"] = connector.IsConnected;
                    if (block.Entity.TryGet<PowerableBlockComponent>() is { } power) fact["supplied"] = power.Supplied;
                    if (Seat(block.Entity) is { } seat)
                    {
                        var pilot = seat.Pilot;
                        fact["seatFound"] = true;
                        fact["piloted"] = pilot is not null;
                        if (pilot is not null && character is not null && ReferenceEquals(pilot, character)) seatedIn = name;
                    }
                    if (spec.Role == "port" && entity.Isolated)
                    {
                        var read = Observe(key);
                        fact["writers"] = read.Writers;
                        fact["failure"] = read.Failure;
                    }
                    if (spec.Role == "cargo") cargo ??= inventory;
                    if (spec.Role == "connector") connectorInventory ??= inventory;
                }
                blockFacts.Add(fact);
            }
            bool? reaches = null;
            string? reachError = null;
            if (cargo is { } start && connectorInventory is { } target)
            {
                try
                {
                    if (start.ConveyorSystem is { } system && system.IsInventoryRegistered(start))
                    {
                        reaches = false;
                        var seen = 0;
                        foreach (var direction in new[] { true, false })
                            foreach (var other in ConveyorSystemComponent.IterateReachableInventories(start, null, direction))
                            {
                                if (ReferenceEquals(other, target)) reaches = true;
                                if (++seen >= MaxReach) break;
                            }
                    }
                }
                catch (Exception ex) { reachError = ex.GetType().Name; }
            }
            var at = Position(grid);
            var owner = grid?.TryGetOwner();
            entities.Add(new Dictionary<string, object?>
            {
                ["name"] = gridName,
                ["entity"] = entity.Name,
                ["kind"] = entity.Kind,
                ["found"] = grid is not null,
                ["position"] = Xyz(at),
                ["blocks"] = count,
                ["planned"] = layouts.TryGetValue(entity.Name, out var parts) ? parts.Count : null,
                ["ownedByLocal"] = owner is { } o && local is { } l && o.Equals(l),
                ["driftMeters"] = early.TryGetValue(entity.Name, out var before) && at is { } now ? Math.Round(Distance(before, now), 3) : null,
                ["thrustDirections"] = thrust.ToArray(),
                ["powerable"] = powerable,
                ["supplied"] = supplied,
                ["cargoReachesConnector"] = reaches,
                ["reachError"] = reachError,
                ["blockFacts"] = blockFacts
            });
        }
        var snapshot = state.Capture();
        var ledger = snapshot.Ledger;
        var ledgerFacts = new Dictionary<string, object?>
        {
            ["sessionMode"] = state.Mode.ToString(),
            ["mode"] = ledger?.Mode.ToString(),
            ["revision"] = snapshot.Revision,
            ["tradingOptIn"] = PlayerDiagnostics.Settings.IFExchangeTrading,
            ["exchange"] = ledger?.Exchange is not null,
            ["bindings"] = ledger?.Exchange?.Ports.Select(b => new Dictionary<string, object?> { ["station"] = b.StationId, ["key"] = b.PortKey }).ToArray()
                ?? Array.Empty<Dictionary<string, object?>>(),
            ["credits"] = ledger?.State.Credits,
            ["tick"] = ledger?.State.Tick,
            ["stations"] = ledger?.State.Stations.Select(s => new Dictionary<string, object?>
            {
                ["id"] = s.Id,
                ["stock"] = s.Stock,
                ["bid"] = FrontierMarket.Bid(s),
                ["ask"] = FrontierMarket.Ask(s)
            }).ToArray()
        };
        cfg.WriteEvent("scenarioVerify", null, new Dictionary<string, object?>
        {
            ["mode"] = cfg.Spike,
            ["scenario"] = p.Name,
            ["world"] = p.World,
            ["character"] = new Dictionary<string, object?>
            {
                ["found"] = character is not null,
                ["position"] = Xyz(Position(character)),
                ["seatedIn"] = seatedIn
            },
            ["entities"] = entities,
            ["ledger"] = ledgerFacts,
            ["scanTruncated"] = scanTruncated,
            ["portFacts"] = DumpPortFacts(),
            ["build"] = Build ? build : null
        });
    }

    // ---- frame and surface ray --------------------------------------------------------------------------------------
    private void TrackSettle(Entity? character)
    {
        var position = Position(character);
        stableTicks = position is { } p && lastCharacter is { } last && Distance(last, p) < SettleMeters ? stableTicks + 1 : 0;
        lastCharacter = position;
    }

    private bool Frame(Entity? character)
    {
        if (Transform(character) is not { } t) return false;
        var up = Unit(t.Orientation.GetUp());
        var rejected = Reject(t.Orientation.GetForward(), up);
        if (Length(rejected) < 1e-3) rejected = Reject(Math.Abs(up.X) < 0.9 ? new Vector3(1, 0, 0) : new Vector3(0, 0, 1), up);
        var forward = Unit(rejected);
        var right = Unit(Cross(forward, up));
        frameUp = up;
        frameForwards = [forward, right, Neg(forward), Neg(right)];
        frameCharacter = t.Position;
        return true;
    }

    /// <summary>A grid-local axis in the world for a rotation built like GridBuilder.SetRotation(forward, up).</summary>
    private static (double X, double Y, double Z) GridAxis((double X, double Y, double Z) forward, (double X, double Y, double Z) up, Vector3 local) =>
        Unit(Quaternion.CreateFromForwardUp(F(forward), F(up)) * local);

    private (double X, double Y, double Z) FrameForward => frameForwards[Math.Max(0, chosenFrame)];
    private (double X, double Y, double Z) FrameRight => GridAxis(FrameForward, frameUp, new Vector3(1, 0, 0));

    /// <summary>The first surface entity anchored at the character (or the first surface entity) chooses the frame.</summary>
    private ScenarioEntity? FrameProbe =>
        plan!.Entities.FirstOrDefault(e => e.Surface && e.Anchor is null) ?? plan.Entities.FirstOrDefault(e => e.Surface);

    private void RequestRays()
    {
        Volatile.Write(ref rayState, 1);
        var physics = server.TryGet<IPhysics>();
        if (physics is null || FrameProbe is null) { rayError = physics is null ? "NoPhysics" : "NoSurfaceEntity"; chosenFrame = 0; Volatile.Write(ref rayState, 2); return; }
        server.Scene.MoveToDCS<global::Keen.Game2.Simulation.Physics>().OnCompleted(() =>
        {
            try { if (Volatile.Read(ref finished) == 0 && Volatile.Read(ref disposed) == 0) CastRays(physics); }
            catch (Exception ex) { rayError = ex.GetType().Name + ": " + Trim(ex.Message); }
            finally { Volatile.Write(ref rayState, 2); }
        });
    }

    /// <summary>Physics DCS. The first frame whose ray at the frame probe hits a voxel first gives its surface point.</summary>
    private void CastRays(IPhysics physics)
    {
        var probe = FrameProbe!;
        var rows = new List<Dictionary<string, object?>>();
        for (var i = 0; i < frameForwards.Length && chosenFrame < 0; i++)
        {
            var x = GridAxis(frameForwards[i], frameUp, new Vector3(1, 0, 0));
            var flat = Offset(Offset(frameCharacter, x, probe.Anchor is null ? probe.Right : 0, frameForwards[i], probe.Anchor is null ? probe.Forward : 0), frameUp, RayAbove, frameUp, 0);
            if (Ray(physics, flat, i, rows) is not { } hit) continue;
            chosenFrame = i;
            probeSurface = hit;
        }
        rayRows = rows;
    }

    private Vector3D? Ray(IPhysics physics, Vector3D top, int frame, List<Dictionary<string, object?>> rows)
    {
        var row = new Dictionary<string, object?> { ["frame"] = frame };
        rows.Add(row);
        try
        {
            using Buffer<SweepQueryHit> hits = default;
            var args = new RayCastArgs { Position = top, Direction = F(Neg(frameUp)) * (float)RayLength };
            physics.CastRay(hits, in args, CollisionPreset.Closest);
            row["hit"] = hits.Count > 0;
            if (hits.Count == 0) return null;
            var hit = hits[0];
            var voxel = VoxelStorageComponentBase.IsEntityVoxel(Entity.TryGetFromDataEntity((server.Scene, hit.Body)));
            row["voxel"] = voxel;
            return voxel ? hit.Position : null;
        }
        catch (Exception ex)
        {
            row["error"] = ex.GetType().Name;
            return null;
        }
    }

    // ---- layout (reads only) ----------------------------------------------------------------------------------------
    private static PrefabDefinition? Prefab(Guid id)
    {
        var definitions = Singleton<DefinitionManager>.Instance;
        return definitions is not null && definitions.TryGetDefinition<PrefabDefinition>(id, out var prefab) ? prefab : null;
    }

    private static Base6Directions.Direction Side(string side) => side switch
    {
        "Forward" => Base6Directions.Direction.Forward,
        "Backward" => Base6Directions.Direction.Backward,
        "Left" => Base6Directions.Direction.Left,
        "Right" => Base6Directions.Direction.Right,
        "Up" => Base6Directions.Direction.Up,
        _ => Base6Directions.Direction.Down
    };

    /// <summary>The entity's blocks laid out by DevShipLayout (deterministic: definitions only), kept for the record.</summary>
    private List<DevShipLayout.Part>? Layout(ScenarioEntity entity, Dictionary<string, object?> detail)
    {
        var requests = new List<DevShipLayout.Request>();
        foreach (var block in entity.Blocks)
        {
            if (Prefab(block.Prefab) is not { } prefab)
            {
                detail[entity.Name + ":prefabMissing"] = block.Name;
                return null;
            }
            var orientation = block.Thrust is { } thrust ? DevShipLayout.Thrusting(prefab, Side(thrust)) : IntegerOrientation.Identity;
            requests.Add(new DevShipLayout.Request(plan!.BlockName(block), prefab, orientation, block.Anchor is null ? null : plan.Prefix + block.Anchor,
                Side(block.Side), block.Cell is { } c ? new Vector3I(c[0], c[1], c[2]) : null));
        }
        var parts = DevShipLayout.Plan(requests, detail, entity.Name + ":layout");
        if (parts is not null) layouts[entity.Name] = parts;
        return parts;
    }

    private static double Bottom(List<DevShipLayout.Part> parts) => parts.Min(p => p.Box.Min.Y) * CellMeters - CellMeters / 2;

    private (double X, double Y, double Z) Facing(string facing) => facing switch
    {
        "right" => FrameRight,
        "back" => Neg(FrameForward),
        "left" => Neg(FrameRight),
        _ => FrameForward
    };

    /// <summary>The highest ground sampled under a footprint's corners, in metres along up from the centre (never below it).</summary>
    private double Ground(Vector3D centre, (double X, double Y, double Z) forward, List<DevShipLayout.Part> parts, Dictionary<string, object?> detail, string name)
    {
        int minX = parts.Min(p => p.Box.Min.X), maxX = parts.Max(p => p.Box.Max.X);
        int minZ = parts.Min(p => p.Box.Min.Z), maxZ = parts.Max(p => p.Box.Max.Z);
        var rotation = Quaternion.CreateFromForwardUp(F(forward), F(frameUp));
        var heights = new List<double>();
        foreach (var (cx, cz) in new[] { (minX, minZ), (minX, maxZ), (maxX, minZ), (maxX, maxZ) })
        {
            var offset = rotation * new Vector3((float)(cx * CellMeters), 0, (float)(cz * CellMeters));
            var probe = new Vector3D(centre.X + offset.X, centre.Y + offset.Y, centre.Z + offset.Z);
            if (SampledSurface(probe, new Dictionary<string, object?>()) is { } hit)
                heights.Add((hit.X - centre.X) * frameUp.X + (hit.Y - centre.Y) * frameUp.Y + (hit.Z - centre.Z) * frameUp.Z);
        }
        var top = heights.Count == 0 ? 0 : Math.Max(0, heights.Max());
        detail[name + ":groundRiseMeters"] = Math.Round(top, 2);
        return top;
    }

    /// <summary>Server scene: the planet surface under a world point, from the closest planet's analytic shape sample.</summary>
    private Vector3D? SampledSurface(Vector3D world, Dictionary<string, object?> detail)
    {
        try
        {
            var tracker = server.TryGet<PlanetTrackerSessionComponent>() ?? server.SessionComponents.TryGet<PlanetTrackerSessionComponent>();
            if (tracker?.TryGetClosestPlanet(world) is not { } closest || closest.Planet.Lifetime.IsInvalidOrExpired)
            {
                detail["planet"] = tracker is null ? "noTracker" : "none";
                return null;
            }
            var planet = closest.Planet;
            var local = (Vector3)WorldTransform.TransformInv(world, planet.Transform);
            if (!planet.Component.QuerySurfacePosition(local, out Vector3 surfaceLocal, 0, true))
            {
                detail["planet"] = "sampleFailed";
                return null;
            }
            return WorldTransform.Transform((Vector3D)surfaceLocal, planet.Transform);
        }
        catch (Exception ex)
        {
            detail["planet"] = "error:" + ex.GetType().Name;
            return null;
        }
    }

    private Vector3D Spot(string? anchor, double right, double up, double forward) =>
        Offset(Offset(anchor is not null && sites.TryGetValue(anchor, out var site) ? site : frameCharacter, FrameRight, right, FrameForward, forward), frameUp, up, frameUp, 0);

    // ==== SCENARIO WRITES ============================================================================================
    // Every world write of the scenario builder is in this region, each method starts with the Build guard, and the region
    // is entered only through BuildTimeline (called only in Scenario). The contract test LedgerScenarioGuardTests pins this.

    private void BuildTimeline()
    {
        if (!Build) return;
        if (Volatile.Read(ref finished) != 0) return;
        var p = plan!;
        switch (stage)
        {
            case 0:
                Step("spawn", Spawn);
                Next(DockStage);
                break;
            case DockStage:
                // A tick after the stations: each docked ship in turn, then the rest as without one.
                if (p.Entities.Where(e => e.Dock is not null).ElementAtOrDefault(dockIndex) is { } docked) Step("dock", () => DockShip(docked));
                else Next(1);
                break;
            case 1:
                Step("deposit", Deposit);
                if (p.Character is { } spot) Step("teleport", () => MoveCharacter(spot.Anchor, spot.Right, spot.Up, spot.Forward));
                Next(p.Exchange ? 2 : 5);
                break;
            case 2:
                if (pending is null)
                {
                    Step("setUp", SetUp);
                    Next(3);
                }
                break;
            case 3:
                if (pending is not null && InStage < HostWaitTicks) break;
                if (bindIndex >= p.Bindings.Length)
                {
                    if (p.Character is { } final) Step("teleport", () => MoveCharacter(final.Anchor, final.Right, final.Up, final.Forward));
                    Next(5);
                    break;
                }
                Step("beside", () => MoveBesidePort(p.Bindings[bindIndex].Block));
                Next(4);
                break;
            case 4:
                if (InStage < p.SettleSeconds) break;
                Step("bind", () => Bind(p.Bindings[bindIndex]));
                bindIndex++;
                Next(3);
                break;
            case 5:
                Step("seat", SeatCharacter);
                Next(6);
                break;
            case 6:
                RecordWhenDue();
                break;
        }
    }

    private void Spawn()
    {
        if (!Build) return;
        var p = plan!;
        var prefabs = server.TryGet<IGridPrefabProvider>();
        build["rayState"] = Volatile.Read(ref rayState);
        build["rayError"] = rayError;
        build["rays"] = rayRows;
        build["chosenFrame"] = chosenFrame;
        if (prefabs?.GridPrefab is null || chosenFrame < 0 || (Surface && probeSurface is null))
        {
            build["prerequisite"] = false;
            cfg.WriteEvent("scenarioSpawn", "Prerequisite", build);
            return;
        }
        var owner = LocalIdentity();
        foreach (var entity in p.Entities)
        {
            var detail = new Dictionary<string, object?>();
            if (Layout(entity, build) is not { } parts || entity.Dock is not null) continue;
            var target = Spot(entity.Anchor, entity.Right, entity.Up, entity.Forward);
            Vector3D site;
            if (Surface && entity.Surface)
            {
                if (ReferenceEquals(entity, FrameProbe) && probeSurface is { } hit) site = hit;
                else if (SampledSurface(target, detail) is { } sampled) site = sampled;
                else { build[entity.Name + ":surface"] = false; continue; }
            }
            else site = target;
            sites[entity.Name] = site;
            var forward = Facing(entity.Facing);
            Vector3D origin;
            if (entity.Motion == "dynamic" && Surface && entity.Surface)
                origin = Offset(site, frameUp, Ground(site, forward, parts, build, entity.Name) - Bottom(parts) + entity.DropMargin, frameUp, 0);
            else
            {
                var lift = entity.Level is { } level && layouts.TryGetValue(level, out var levelParts) ? -Bottom(levelParts) : entity.Lift;
                origin = Offset(site, frameUp, lift, frameUp, 0);
                if (entity.Blocks.Any(b => b.Role == "port")) origin = Nudge(origin);
            }
            var blocks = parts.Select(part => new LedgerSpikeNative.SpawnBlock(part.Cell, part.Prefab, part.Name, Orientation: part.Orientation)).ToList();
            var grid = LedgerSpikeNative.SpawnBlocks(server, prefabs.GridPrefab, origin, F(forward), F(frameUp), p.GridName(entity),
                entity.Motion == "dynamic" ? BodyArgs.Motion.Dynamic : BodyArgs.Motion.Static, blocks,
                entity.Owned ? owner : null, entity.Dampeners);
            build[entity.Name + ":inScene"] = server.IsEntityInScene(grid);
            build[entity.Name + ":fromAnchorMeters"] = Math.Round(Distance(site, entity.Anchor is not null && sites.TryGetValue(entity.Anchor, out var a) ? a : frameCharacter), 1);
        }
        build["ownerKnown"] = owner is not null;
        cfg.WriteEvent("scenarioSpawn", null, build);
    }

    /// <summary>One docked ship: spawned with its connector's pivot on the station connector's, facing it, and locked in the same
    /// continuation, before it can fall (the W3 probe's proven way). Later ticks confirm that both connectors hold each other,
    /// asking again until DockWaitTicks. Both connectors stand unturned on their grids, so the ship's pivot is the
    /// station's moved by the difference of their cells.</summary>
    private void DockShip(ScenarioEntity ship)
    {
        if (!Build) return;
        var p = plan!;
        var first = dockTries++ == 0;
        if (first) dockDetail = new Dictionary<string, object?> { ["ship"] = ship.Name, ["dock"] = ship.Dock };
        dockDetail["tries"] = dockTries;
        var shipSpec = ship.Blocks.Single(b => b.Role == "connector");
        var station = p.Entities.First(e => e.Blocks.Any(b => b.Name == ship.Dock));
        var dockBlock = FindBlock(p.Prefix + ship.Dock);
        var dock = dockBlock?.Entity.TryGet<ConnectorComponent>();
        var prefabs = server.TryGet<IGridPrefabProvider>();
        string? error = null;
        if (dock is null || dockBlock?.Grid?.Entity is not { } dockGrid || Transform(dockGrid) is not { } pose || prefabs?.GridPrefab is null ||
            !layouts.TryGetValue(ship.Name, out var parts) || !layouts.TryGetValue(station.Name, out var stationParts))
            error = "Prerequisite";
        else
        {
            if (first)
            {
                var up = pose.Orientation.GetUp();
                var ahead = pose.Orientation.GetForward();
                var forward = new Vector3(-ahead.X, -ahead.Y, -ahead.Z);
                var shift = parts.First(x => x.Name == p.BlockName(shipSpec)).Cell - stationParts.First(x => x.Name == p.Prefix + ship.Dock).Cell;
                var local = dock.GridSpacePivot.Translation + new Vector3(shift.X, shift.Y, shift.Z) * (float)CellMeters;
                var turned = Quaternion.CreateFromForwardUp(forward, up) * local;
                var pivot = dock.WorldSpacePivotTransform.Position;
                var origin = new Vector3D(pivot.X - turned.X, pivot.Y - turned.Y, pivot.Z - turned.Z);
                var blocks = parts.Select(part => new LedgerSpikeNative.SpawnBlock(part.Cell, part.Prefab, part.Name, Orientation: part.Orientation)).ToList();
                var grid = LedgerSpikeNative.SpawnBlocks(server, prefabs.GridPrefab, origin, forward, up, p.GridName(ship), BodyArgs.Motion.Dynamic, blocks,
                    ship.Owned ? LocalIdentity() : null, ship.Dampeners);
                dockDetail["inScene"] = server.IsEntityInScene(grid);
                sites[ship.Name] = origin;
            }
            var own = FindBlock(p.BlockName(shipSpec))?.Entity.TryGet<ConnectorComponent>();
            dockDetail["shipConnector"] = own is not null;
            if (own is not null) dockDetail["pivotGapMeters"] = Math.Round(Distance(own.WorldSpacePivotTransform.Position, dock.WorldSpacePivotTransform.Position), 4);
            var locked = own is not null && LedgerIsolationSampler.Holds(own, dock) && LedgerIsolationSampler.Holds(dock, own);
            if (!first && locked) dockDetail["connected"] = true;
            else
            {
                if (own is { IsConnected: false } && !dock.IsConnected) dockDetail["accepted"] = LedgerSpikeNative.Connect(dock, own);
                if (dockTries <= DockWaitTicks) return;
                error = "DockTimeout";
            }
        }
        cfg.WriteEvent("scenarioDock", error, dockDetail);
        dockIndex++;
        dockTries = 0;
    }

    /// <summary>The plan's inventory seeds: each an all-or-nothing deposit into the named block's first inventory.</summary>
    private void Deposit()
    {
        if (!Build) return;
        var p = plan!;
        foreach (var seed in p.Inventory)
        {
            var detail = new Dictionary<string, object?> { ["block"] = seed.Block, ["units"] = seed.Units };
            var inventory = FindBlockInventory(p.Prefix + seed.Block);
            var definitions = Singleton<DefinitionManager>.Instance;
            if (inventory is null || definitions is null || !definitions.TryGetDefinition<ItemDefinition>(seed.Item, out var item))
            {
                cfg.WriteEvent("scenarioDeposit", "Prerequisite", detail);
                continue;
            }
            detail["deposited"] = LedgerSpikeNative.Deposit(inventory, item, seed.Units);
            cfg.WriteEvent("scenarioDeposit", (decimal?)detail["deposited"] == seed.Units ? null : "DepositMismatch", detail);
        }
    }

    private void MoveCharacter(string? anchor, double right, double up, double forward)
    {
        if (!Build) return;
        var character = Characters().FirstAlive;
        if (character is null || Transform(character) is not { } before)
        {
            cfg.WriteEvent("scenarioTeleport", "Prerequisite", new Dictionary<string, object?> { ["to"] = anchor });
            return;
        }
        var target = Spot(anchor, right, up, forward);
        DevCharacterPlacement.Teleport(character, target, before.Orientation);
        cfg.WriteEvent("scenarioTeleport", null, new Dictionary<string, object?>
        {
            ["to"] = anchor,
            ["fromMeters"] = Math.Round(Distance(before.Position, target), 1),
            ["afterFromTargetMeters"] = Position(character) is { } after ? Math.Round(Distance(after, target), 3) : null
        });
    }

    /// <summary>Beside a port's grid for its bind: 3 m along the grid's -X, 1.5 m up, from the grid's own transform.</summary>
    private void MoveBesidePort(string blockName)
    {
        if (!Build) return;
        var character = Characters().FirstAlive;
        var block = FindBlock(plan!.Prefix + blockName);
        if (character is null || Transform(character) is not { } before || block?.Grid?.Entity is not { } grid || Transform(grid) is not { } at)
        {
            cfg.WriteEvent("scenarioTeleport", "Prerequisite", new Dictionary<string, object?> { ["to"] = blockName });
            return;
        }
        var x = Unit(at.Orientation * new Vector3(1, 0, 0));
        var up = Unit(at.Orientation.GetUp());
        var target = Offset(at.Position, x, -BesideMeters, up, BesideUp);
        DevCharacterPlacement.Teleport(character, target, before.Orientation);
        cfg.WriteEvent("scenarioTeleport", null, new Dictionary<string, object?> { ["to"] = blockName, ["fromMeters"] = Math.Round(Distance(before.Position, target), 1) });
    }

    private void SeatCharacter()
    {
        if (!Build) return;
        if (plan!.Character?.Seat is not { } seatName) return;
        var character = Characters().FirstAlive;
        var block = FindBlock(plan.Prefix + seatName);
        if (character is null || block is null || Seat(block.Entity) is not { } seat)
        {
            cfg.WriteEvent("scenarioSeat", "Prerequisite", new Dictionary<string, object?> { ["seat"] = seatName });
            return;
        }
        var can = seat.CanSeat(character);
        LedgerSpikeNative.Seat(seat, character);
        cfg.WriteEvent("scenarioSeat", null, new Dictionary<string, object?> { ["seat"] = seatName, ["canSeat"] = can });
    }

    // ==== END SCENARIO WRITES ========================================================================================

    private CubeBlockComponent? FindBlock(string name)
    {
        foreach (var entity in plan!.Entities)
        {
            if (!entity.Blocks.Any(b => plan.BlockName(b) == name)) continue;
            return Blocks(FindGrid(plan.GridName(entity)), out _).TryGetValue(name, out var block) ? block : null;
        }
        return null;
    }

    private InventoryComponent? FindBlockInventory(string name) => FindBlock(name) is { } block ? FirstInventory(block.Entity) : null;

    // ---- the product host (set-up and binds; both are ledger commands through ExchangeHost, not world writes) ----------
    private void SetUp()
    {
        if (host is null) { cfg.WriteEvent("scenarioSetUp", "NoHost"); return; }
        pending = "setUp";
        pendingTick = ticks;
        host.SubmitSetUp(new ExchangeSetUpRequest(state.SessionGeneration, state.Capture().Revision), () => true, result => Completed("setUp",
            new Dictionary<string, object?> { ["accepted"] = result?.Accepted, ["refusal"] = result?.Refusal.ToString(), ["error"] = result?.Error },
            result is { Accepted: true } ? null : result?.Refusal.ToString() ?? "unknown"));
    }

    private Dictionary<string, object?>? DumpPortFacts()
    {
        try { return LedgerPortFacts.Capture(server, state, provider); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return new Dictionary<string, object?> { ["schema"] = LedgerPortFacts.Schema, ["error"] = ex.GetType().Name }; }
    }

    private void Bind(ScenarioBinding binding)
    {
        var block = FindBlock(plan!.Prefix + binding.Block);
        var key = block is null ? null : KeyOf(block);
        var read = Observe(key);
        var label = "bind:" + binding.Station;
        // A station listed again in the plan is a rebind of the port it has now.
        var replaces = state.Capture().Ledger?.Exchange?.Ports.FirstOrDefault(x => x.StationId == binding.Station)?.PortKey;
        var facts = new Dictionary<string, object?> { ["station"] = binding.Station, ["block"] = binding.Block, ["key"] = key, ["replaces"] = replaces, ["writers"] = read.Writers, ["failure"] = read.Failure };
        if (host is null || key is null) { cfg.WriteEvent("scenarioBind", "Prerequisite", facts); return; }
        pending = label;
        pendingTick = ticks;
        host.SubmitBind(new PortBindRequest(state.SessionGeneration, state.Capture().Revision, binding.Station, key, replaces), () => true, result =>
        {
            facts["accepted"] = result?.Accepted;
            facts["refusal"] = result?.Refusal.ToString();
            facts["bindRefusal"] = result?.BindRefusal.ToString();
            facts["error"] = result?.Error;
            facts["bound"] = result?.Binding?.PortKey;
            facts["diagnostics"] = result?.Diagnostics?.ToLine();
            facts["portFacts"] = DumpPortFacts();
            Completed(label, facts, result is { Accepted: true } ? null : result?.Refusal.ToString() ?? "unknown");
        });
    }

    private void Completed(string label, Dictionary<string, object?> detail, string? error)
    {
        detail["label"] = label;
        cfg.WriteEvent(label == "setUp" ? "scenarioSetUp" : "scenarioBind", error, detail);
        lock (gate)
        {
            build[label] = error ?? "accepted";
            if (pending == label) pending = null;
        }
    }

    // ---- completion -------------------------------------------------------------------------------------------------
    private void Complete()
    {
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        timer?.Dispose();
        cfg.WriteEvent("spikeDone", null, new Dictionary<string, object?> { ["mode"] = cfg.Spike, ["ticks"] = ticks, ["stage"] = stage });
        done();
    }

    private void Fail(Exception error, string where)
    {
        if (Volatile.Read(ref finished) != 0) return;
        cfg.WriteEvent("spikeError", error.GetType().Name, new Dictionary<string, object?> { ["where"] = where, ["message"] = Trim(error.Message) });
        Finish("spikeFailed", error.GetType().Name);
    }

    private void Finish(string phase, string? error)
    {
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        timer?.Dispose();
        cfg.WriteEvent(phase, error, new Dictionary<string, object?> { ["ticks"] = ticks, ["stage"] = stage });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        timer?.Dispose();
        cfg.WriteEvent("scenarioDisposed", null, new Dictionary<string, object?> { ["mode"] = cfg.Spike, ["ticks"] = ticks });
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------
    /// <summary>No grid coordinate within 0.05 m of a half metre (PortKey refuses those): nudge along up by at most 0.3 m.</summary>
    private Vector3D Nudge(Vector3D position)
    {
        foreach (var nudge in new[] { 0.0, 0.1, -0.1, 0.2, -0.2, 0.3, -0.3 })
        {
            var candidate = Offset(position, frameUp, nudge, frameUp, 0);
            if (FarFromHalf(candidate.X) && FarFromHalf(candidate.Y) && FarFromHalf(candidate.Z)) return candidate;
        }
        return position;
    }

    private static bool FarFromHalf(double value)
    {
        var frac = value - Math.Floor(value);
        return Math.Abs(frac - 0.5) > 0.05;
    }

    private static WorldTransform? Transform(Entity? entity)
    {
        if (entity is null) return null;
        foreach (var component in entity.Components)
            if (component is WorldTransformComponent transform) return transform.WorldTransform;
        return null;
    }

    private static Vector3D? Position(Entity? entity) => Transform(entity)?.Position;

    private static (double X, double Y, double Z) Unit(Vector3 v) => Unit((v.X, v.Y, v.Z));

    private static (double X, double Y, double Z) Unit((double X, double Y, double Z) v)
    {
        var length = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
        return length < 1e-9 ? (0, 1, 0) : (v.X / length, v.Y / length, v.Z / length);
    }

    private static (double X, double Y, double Z) Reject(Vector3 v, (double X, double Y, double Z) unit)
    {
        var dot = v.X * unit.X + v.Y * unit.Y + v.Z * unit.Z;
        return (v.X - dot * unit.X, v.Y - dot * unit.Y, v.Z - dot * unit.Z);
    }

    private static Vector3D Offset(Vector3D origin, (double X, double Y, double Z) a, double am, (double X, double Y, double Z) b, double bm) =>
        new(origin.X + a.X * am + b.X * bm, origin.Y + a.Y * am + b.Y * bm, origin.Z + a.Z * am + b.Z * bm);

    private static double Length((double X, double Y, double Z) v) => Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

    private static (double X, double Y, double Z) Cross((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
        (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    private static (double X, double Y, double Z) Neg((double X, double Y, double Z) v) => (-v.X, -v.Y, -v.Z);

    private static Vector3 F((double X, double Y, double Z) v) => new((float)v.X, (float)v.Y, (float)v.Z);

    private static double Distance(Vector3D a, Vector3D b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static string Trim(string? text) => text is null ? "" : text.Length <= 200 ? text : text[..200];
}
