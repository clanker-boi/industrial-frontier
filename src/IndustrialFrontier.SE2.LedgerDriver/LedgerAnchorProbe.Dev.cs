using System.Diagnostics;
using System.Globalization;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Simulation.GameSystems.GridPrefabs;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Library.Memory;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Voxels.Components;
using Keen.VRage.Voxels.Storage;

namespace IndustrialFrontier.SE2.LedgerDriver;

// DEV/TEST ONLY (R01 S8 follow-up 2, docs/integration/R01-SPIKES.md). Test-only ledger driver, never shipped, never
// linked into the contract tests. The engine tests a static grid ONCE when it enters the scene: a collider overlap of
// the grid's own collider against voxel surface triangles (ConvertGridToDynamicWhenNotAnchoredComponent); no hit turns
// it dynamic. The first AnchoredPort batch showed buried and hovering ports both miss. This probe tries:
//   A) a one-block port centred on the voxel surface found by a downward ray 8 m from the character (Surface), with a
//      control 2 m fully below that surface point (Buried, expected to go dynamic);
//   B) one Cargo150 block attached face to face to the nearest existing static station grid (GridBuilder.AddBlockToGrid
//      through LedgerSpikeNative). The converter does not re-test on a block add, so the block should share the
//      station's anchor. The station's own blocks, position and motion are sampled before and after the add.
// It changes no world setting (GridsNeedSupport is only read) and no inventory. All writes are the two spawns and the
// one attach, through LedgerSpikeNative, in AnchorSurvey mode on a fresh, disposable SurvivalNOFTUE world.
// No Harmony, no patching, no reflection.

/// <summary>
/// Every 2 s it queues ONE server-scene continuation (engine UpdateQueue, then Scene.MoveToDCS), like
/// LedgerSpikeProbe. AnchorSurvey waits for the character to settle, spawns and attaches, samples for WindowTicks, reports
/// spikeDone with a timing check and requests the run-bound save. AnchorVerify samples the saved world for WindowTicks.
/// </summary>
internal sealed class LedgerAnchorProbe(LedgerDriverConfig cfg, Session server, Action done) : ILedgerUiProbe
{
    internal const string Prefix = "IF-S8-";
    internal const string SurfaceName = Prefix + "Surface";
    internal const string BuriedName = Prefix + "Buried";
    internal const string StationBlockName = Prefix + "StationPort";
    private static readonly Guid Cargo150ServerPrefab = new("a17bf3a3-8ffc-4543-925e-3c59ffb18c1b");
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(90);
    private const double Horizontal = 8;
    private const double RayAbove = 10;
    private const double RayLength = 30;
    private const double BuriedDepth = 2.0;
    private const double StationRadius = 300;
    private const int StationCandidates = 3;
    // Lowest cell of the cargo block relative to its placement cell (observed blockCells -2..3).
    private const int PortCellMin = -2;
    private const int PortCells = 6;
    // Spawn only once the character has stopped settling, so nearby voxels have streamed in.
    private static readonly TimeSpan MinSettle = TimeSpan.FromSeconds(10);
    private const double SettleMeters = 0.05;
    private const int SettleTicks = 3;
    // Worst case of the engine's one-shot anchor test after a grid enters the scene: 5 + (hash % 30) s under sync
    // loading (the first batch's tests landed 16-22 s after spawn, so sync loading applies), then a 5 s wait for voxel
    // colliders. The window must cover that plus a margin; spikeDone reports the check and the harness gates on it.
    internal const int AnchorTestWorstSeconds = 5 + 29 + 5;
    internal const int AnchorTestMarginSeconds = 15;
    internal const int WindowTicks = 36;
    private const int RayWaitTicks = 3;
    private const int HolderGraceSamples = 3;
    private const int MaxHolderSearches = 8;

    private readonly Stopwatch wall = new();
    private readonly object gate = new();
    private readonly Dictionary<string, Vector3D> spawned = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Vector3D> firstSample = new(StringComparer.Ordinal);
    private Vector3D? lastCharacter;
    private int stableTicks;
    private long anchorStartMs = -1;
    // Survey frame and surface rays (written on the server scene before the physics-DCS request, read after rayState 2).
    private int rayState; // 0 not requested, 1 requested, 2 done
    private int rayRequestTick;
    private (double X, double Y, double Z) frameUp = (0, 1, 0);
    private (double X, double Y, double Z) frameForward = (1, 0, 0);
    private Vector3D frameCharacter;
    private List<Dictionary<string, object?>>? rayRows;
    private Vector3D? surfaceHit;
    private string? rayError;
    private Entity? stationGrid;
    private Entity? blockHolder;
    private int holderMisses;
    private int holderSearches;
    private Timer? timer;
    private int disposed;
    private int queued;
    private int finished;
    private int ticks;
    private int readyTick = -1;

    private bool Survey => cfg.Spike == LedgerDriverConfig.SpikeAnchorSurvey;

    public void Start()
    {
        cfg.WriteEvent("spikeStart", null, new Dictionary<string, object?> { ["mode"] = cfg.Spike });
        wall.Start();
        timer = new Timer(_ => Queue(), null, Interval, Interval);
    }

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
        if (Volatile.Read(ref disposed) != 0 || Volatile.Read(ref finished) != 0) return;
        if (!server.Scene.IsCurrentThreadDCS()) { Finish("spikeFailed", StorageInspector.NotOnServerSceneThread); return; }
        if (server.IsUnloading) { Finish("spikeFailed", StorageInspector.SessionUnloading); return; }
        ticks++;
        if (readyTick < 0)
        {
            var character = FindCharacter();
            var timedOut = wall.Elapsed > ReadyTimeout;
            bool? settled = null;
            if (Survey)
            {
                TrackSettle(character);
                settled = character is not null && stableTicks >= SettleTicks && wall.Elapsed >= MinSettle;
                if (!timedOut && settled != true) return; // still streaming in
                // The surface rays run in the engine's physics DCS, as the converter's own query does; spawn on a later
                // tick, once they are back (or after RayWaitTicks).
                if (Volatile.Read(ref rayState) == 0 && Frame(character)) { RequestRays(); return; }
                if (Volatile.Read(ref rayState) == 1 && ticks - rayRequestTick < RayWaitTicks) return;
            }
            else
            {
                var found = character is not null && (FindPorts().Count > 0 || FindBlockHolder() is not null);
                if (!timedOut && !found) return;
            }
            readyTick = ticks;
            cfg.WriteEvent("spikeReady", null, new Dictionary<string, object?>
            {
                ["ticks"] = ticks,
                ["elapsedMs"] = wall.ElapsedMilliseconds,
                ["characterFound"] = character is not null,
                ["portsFound"] = Survey ? 0 : FindPorts().Count,
                ["settled"] = settled,
                ["stableTicks"] = Survey ? stableTicks : null,
                ["rayState"] = Survey ? Volatile.Read(ref rayState) : null,
                ["timedOut"] = timedOut
            });
            // Survey: the grids enter the scene now. Verify: they entered at load, before this point (a lower bound).
            anchorStartMs = wall.ElapsedMilliseconds;
            if (Survey) Step("spawn", Spawn);
            // The block attached in Spawn is committed to the grid at the engine's next block commit, so this first
            // sample still shows the station as before; the first after-sample is since 1.
            Step("sample", Sample);
            return;
        }
        var since = ticks - readyTick;
        if (since < WindowTicks && (since is 1 or 4 or 5 or 8 || (since >= 10 && since % 2 == 0))) Step("sample", Sample);
        if (since >= WindowTicks)
        {
            Step("sample", Sample);
            Complete();
        }
    }

    /// <summary>Local frame from the character: up from its orientation, forward made perpendicular to up.</summary>
    private bool Frame(Entity? character)
    {
        if (Transform(character) is not { } t) return false;
        var up = Unit(t.Orientation.GetUp());
        var rejected = Reject(t.Orientation.GetForward(), up);
        if (Length(rejected) < 1e-3) rejected = Reject(Math.Abs(up.X) < 0.9 ? new Vector3(1, 0, 0) : new Vector3(0, 0, 1), up);
        frameUp = up;
        frameForward = Unit(rejected);
        frameCharacter = t.Position;
        return true;
    }

    private void RequestRays()
    {
        rayRequestTick = ticks;
        Volatile.Write(ref rayState, 1);
        var physics = server.TryGet<IPhysics>();
        if (physics is null) { rayError = "NoPhysics"; Volatile.Write(ref rayState, 2); return; }
        // The frame fields are written before this enqueue and not changed afterwards. The continuation publishes its
        // results and then sets rayState = 2; it takes no lock, so it never waits on a tick.
        server.Scene.MoveToDCS<global::Keen.Game2.Simulation.Physics>().OnCompleted(() =>
        {
            try { if (Volatile.Read(ref finished) == 0 && Volatile.Read(ref disposed) == 0) CastRays(physics); }
            catch (Exception ex) { rayError = ex.GetType().Name + ": " + Trim(ex.Message); }
            finally { Volatile.Write(ref rayState, 2); }
        });
    }

    /// <summary>Physics DCS. The first of four directions whose closest downward ray hit is a voxel gives the surface.</summary>
    private void CastRays(IPhysics physics)
    {
        var up = frameUp;
        var right = Unit(Cross(frameForward, up));
        (double X, double Y, double Z)[] directions = [frameForward, Neg(frameForward), right, Neg(right)];
        var rows = new List<Dictionary<string, object?>>();
        Vector3D? surface = null;
        for (var i = 0; i < directions.Length && surface is null; i++)
        {
            var top = Offset(frameCharacter, directions[i], Horizontal, up, RayAbove);
            var row = new Dictionary<string, object?> { ["direction"] = i, ["from"] = Text(top) };
            try
            {
                using Buffer<SweepQueryHit> hits = default;
                var args = new RayCastArgs { Position = top, Direction = F(Neg(up)) * (float)RayLength };
                physics.CastRay(hits, in args, CollisionPreset.Closest);
                row["hit"] = hits.Count > 0;
                if (hits.Count > 0)
                {
                    var hit = hits[0];
                    var voxel = VoxelStorageComponentBase.IsEntityVoxel(Entity.TryGetFromDataEntity((server.Scene, hit.Body)));
                    row["voxel"] = voxel;
                    row["position"] = Text(hit.Position);
                    row["belowCharacterMeters"] = Math.Round(-Dot(Sub(hit.Position, frameCharacter), up), 3);
                    row["normalDotUp"] = Math.Round(hit.Normal.X * up.X + hit.Normal.Y * up.Y + hit.Normal.Z * up.Z, 3);
                    if (voxel) surface = hit.Position;
                }
            }
            catch (Exception ex)
            {
                row["error"] = ex.GetType().Name;
                row["message"] = Trim(ex.Message);
            }
            rows.Add(row);
        }
        rayRows = rows;
        surfaceHit = surface;
    }

    private void Spawn()
    {
        var detail = new Dictionary<string, object?>();
        try
        {
            // World-wide engine override, read only (null when absent: every static grid then needs voxel support).
            var overrides = server.TryGet<StaticGridsOverridesComponent>() ?? server.SessionComponents.TryGet<StaticGridsOverridesComponent>();
            detail["overridesPresent"] = overrides is not null;
            detail["gridsNeedSupport"] = overrides?.GridsNeedSupport;
            var prefabs = server.TryGet<IGridPrefabProvider>();
            PrefabDefinition? cargo = null;
            var definitions = Singleton<DefinitionManager>.Instance;
            var cargoFound = definitions is not null && definitions.TryGetDefinition<PrefabDefinition>(Cargo150ServerPrefab, out cargo!);
            var framed = Volatile.Read(ref rayState) != 0;
            detail["framed"] = framed;
            detail["gridPrefab"] = prefabs?.GridPrefab?.Guid.ToString("D");
            detail["cargoPrefabFound"] = cargoFound;
            detail["anchorTestWorstSeconds"] = AnchorTestWorstSeconds;
            detail["rayState"] = Volatile.Read(ref rayState);
            detail["rayError"] = rayError;
            detail["surfaceProbes"] = rayRows;
            if (!framed || prefabs?.GridPrefab is null || !cargoFound || cargo is null)
            {
                detail["prerequisite"] = false;
                return;
            }
            detail["characterPosition"] = Text(frameCharacter);
            detail["up"] = Text(frameUp);
            detail["forward"] = Text(frameForward);

            // A: a port centred on the voxel surface hit, and a control fully below it.
            var results = new List<Dictionary<string, object?>>();
            Entity? measuredPort = null;
            if (Volatile.Read(ref rayState) == 2 && surfaceHit is { } ground)
                foreach (var (name, alongUp) in new[] { (SurfaceName, 0.0), (BuriedName, -BuriedDepth) })
                {
                    var position = Offset(ground, frameUp, alongUp, frameUp, 0);
                    var result = new Dictionary<string, object?> { ["name"] = name, ["alongUpFromSurface"] = alongUp, ["requested"] = Text(position) };
                    try
                    {
                        var grid = LedgerSpikeNative.SpawnOrientedPort(server, prefabs.GridPrefab, cargo, position, F(frameForward), F(frameUp), name);
                        spawned[name] = position;
                        measuredPort ??= grid;
                        result["spawned"] = true;
                        result["inScene"] = server.IsEntityInScene(grid);
                    }
                    catch (Exception ex)
                    {
                        result["spawned"] = false;
                        result["error"] = ex.GetType().Name;
                        result["message"] = Trim(ex.Message);
                    }
                    results.Add(result);
                }
            detail["variants"] = results;

            // B: attach one block face to face beyond the station's +X extent, where no block of the grid can be.
            // AddBlockToGrid does not check overlap: an overlapping add crashed the server thread in the block octree
            // (batch 2). The block's extent around its placement cell is the union of -2..+3 (batch 2's log) and the
            // box measured on an A port (placed at cell 0 with the same Identity orientation). The block's lowest X cell is
            // OwnMaxX + 1, touching the station's +X face, and a read-only check of every block of the station skips
            // B if any of them shares a cell with the box the block would occupy.
            var attach = new Dictionary<string, object?>();
            detail["stationAttach"] = attach;
            try
            {
                var target = Stations(frameCharacter).Select(st => st.Grid).FirstOrDefault();
                if (target is null) { attach["station"] = null; return; }
                var before = Scan(target);
                detail["stationBefore"] = StationRow(target, before, frameCharacter);
                if (before.OursFound) { attach["attached"] = false; attach["skipped"] = "B skipped: a probe block is already on the station"; return; }
                var extent = MeasuredExtent(measuredPort);
                attach["extentSource"] = extent is null ? "default" : "measured";
                // The union of the measured and default boxes: a bad or empty measurement can only widen the check.
                var defaultLo = new Vector3I(PortCellMin);
                var defaultHi = new Vector3I(PortCellMin + PortCells - 1);
                var (lo, hi) = extent is { } m
                    ? (Vector3I.Min(m.Lo, defaultLo), Vector3I.Max(m.Hi, defaultHi))
                    : (defaultLo, defaultHi);
                attach["extent"] = $"{lo.X},{lo.Y},{lo.Z}..{hi.X},{hi.Y},{hi.Z}";
                var cell = new Vector3I(before.OwnMaxX + 1 - lo.X, before.FrontMinY - lo.Y, before.FrontMinZ - lo.Z);
                attach["cell"] = $"{cell.X},{cell.Y},{cell.Z}";
                var boxMin = cell + lo;
                var boxMax = cell + hi;
                attach["box"] = $"{boxMin.X},{boxMin.Y},{boxMin.Z}..{boxMax.X},{boxMax.Y},{boxMax.Z}";
                var blocker = FirstOverlap(target, boxMin, boxMax);
                if (blocker is not null)
                {
                    attach["attached"] = false;
                    attach["skipped"] = "B skipped: overlap";
                    attach["overlapCells"] = blocker;
                    cfg.WriteEvent("spikeAnchorAttachSkipped", null, new Dictionary<string, object?> { ["reason"] = "overlap", ["box"] = attach["box"], ["overlapCells"] = blocker });
                    return;
                }
                stationGrid = target;
                blockHolder = target;
                LedgerSpikeNative.AttachPort(target, cell, cargo, StationBlockName);
                attach["attached"] = true;
            }
            catch (Exception ex)
            {
                attach["attached"] = false;
                attach["error"] = ex.GetType().Name;
                attach["message"] = Trim(ex.Message);
            }
        }
        finally { cfg.WriteEvent("spikeAnchorSpawn", null, detail); }
    }

    private void Sample()
    {
        var character = Position(FindCharacter());
        var rows = new List<Dictionary<string, object?>>();
        foreach (var (name, grid) in FindPorts().OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var motion = grid.TryGet<GridPhysicsComponent>()?.GridMotionType;
            var position = Position(grid);
            var scan = Scan(grid);
            rows.Add(new Dictionary<string, object?>
            {
                ["name"] = name,
                ["motion"] = motion?.ToString(),
                ["static"] = motion == BodyArgs.Motion.Static,
                ["position"] = Text(position),
                ["fromSpawnMeters"] = spawned.TryGetValue(name, out var start) && position is { } p ? Distance(start, p) : null,
                ["fromFirstSampleMeters"] = FromFirst(name, position),
                ["blocks"] = scan.Blocks,
                ["blockCells"] = scan.OwnCells,
                ["inventory"] = scan.FrontInventory
            });
        }
        // B: the attached station (Survey: the very grid, whatever its motion) and the grid holding the attached block,
        // found by the block's name whatever its motion. A split shows as a holder other than the station.
        var stations = new List<Dictionary<string, object?>>();
        var around = character ?? frameCharacter;
        if (Survey && stationGrid is { } g && server.IsEntityInScene(g)) stations.Add(StationSample("station", g, around));
        var holder = FindBlockHolder();
        if (holder is not null && !ReferenceEquals(holder, stationGrid)) stations.Add(StationSample(Survey ? "blockHolder" : "station", holder, around));
        // Verify fallback when the name did not survive: the nearest static candidates, for the "front" block check.
        if (!Survey && holder is null && character is { } c)
            foreach (var (candidate, _) in Stations(c).Take(StationCandidates))
                if (candidate is not null) stations.Add(StationSample("candidate", candidate, c));
        cfg.WriteEvent("spikeAnchorSample", null, new Dictionary<string, object?>
        {
            ["since"] = readyTick < 0 ? 0 : ticks - readyTick,
            ["elapsedMs"] = wall.ElapsedMilliseconds,
            ["ports"] = rows,
            ["stations"] = stations
        });
    }

    private Dictionary<string, object?> StationSample(string role, Entity grid, Vector3D around)
    {
        var position = Position(grid);
        var row = StationRow(grid, Scan(grid), around);
        row["role"] = role;
        row["fromFirstSampleMeters"] = FromFirst(role == "candidate" ? "candidate:" + grid.DebugName : role, position);
        return row;
    }

    /// <summary>The grid holding the block named StationBlockName, any motion type; cached while it still holds it.</summary>
    private Entity? FindBlockHolder()
    {
        if (blockHolder is { } cached && server.IsEntityInScene(cached) && Holds(cached)) { holderMisses = 0; return cached; }
        // Survey: the add is committed at the engine's next block commit; keep the attached station for a few samples
        // instead of searching the world.
        if (Survey && blockHolder is not null && ReferenceEquals(blockHolder, stationGrid) && ++holderMisses <= HolderGraceSamples) return null;
        blockHolder = null;
        // Bounded search: grids within StationRadius of the character only, and none after MaxHolderSearches misses.
        if (holderSearches >= MaxHolderSearches || Position(FindCharacter()) is not { } around) return null;
        holderSearches++;
        var seen = 0;
        foreach (Entity grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++seen > 512) break;
            if (grid.DebugName is { } n && n.StartsWith(Prefix, StringComparison.Ordinal)) continue;
            if (Position(grid) is not { } p || Distance(p, around) > StationRadius) continue;
            if (Holds(grid)) { holderSearches = 0; return blockHolder = grid; }
        }
        return null;
    }

    private static bool Holds(Entity grid)
    {
        var found = false;
        grid.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
        {
            if (!found && string.Equals(block.Entity.DebugName, StationBlockName, StringComparison.Ordinal)) found = true;
        }, includeSubgrids: false);
        return found;
    }

    /// <summary>Static grids within StationRadius of a point with at least two blocks, nearest first, own probe grids
    /// excluded.</summary>
    private (Entity? Grid, double Meters)[] Stations(Vector3D around)
    {
        var found = new List<(Entity? Grid, double Meters)>();
        var seen = 0;
        foreach (Entity grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++seen > 512) break;
            if (grid.DebugName is { } n && n.StartsWith(Prefix, StringComparison.Ordinal)) continue;
            if (grid.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Static) continue;
            if (Position(grid) is not { } p) continue;
            var meters = Distance(p, around);
            if (meters > StationRadius) continue;
            if ((grid.TryGet<CubeGridComponent>()?.CubeBlockStorage.CubeBlockCount ?? 0) >= 2) found.Add((grid, meters));
        }
        return found.OrderBy(f => f.Meters).ToArray();
    }

    private readonly record struct GridScan(int Blocks, int OwnBlocks, string? OwnCells, int OwnMaxX, int FrontMinY, int FrontMinZ,
        bool OursFound, string? OursCells, string? OursDefinition, bool OursInventory, string? FrontCells, string? FrontDefinition,
        string? FrontDebugName, bool FrontInventory);

    /// <summary>Blocks of one grid. "Own" excludes the block this probe attached (matched by its debug name); "front"
    /// is the block reaching furthest along +X, which is where the attached block goes, so it identifies the block even
    /// if the name does not survive a reload.</summary>
    private static GridScan Scan(Entity grid)
    {
        int blocks = 0, own = 0;
        Vector3I? min = null, max = null;
        CubeBlockComponent? front = null, ours = null;
        grid.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
        {
            blocks++;
            if (string.Equals(block.Entity.DebugName, StationBlockName, StringComparison.Ordinal)) { ours ??= block; return; }
            own++;
            var box = block.AABB;
            min = min is { } a ? new Vector3I(Math.Min(a.X, box.Min.X), Math.Min(a.Y, box.Min.Y), Math.Min(a.Z, box.Min.Z)) : box.Min;
            max = max is { } b ? new Vector3I(Math.Max(b.X, box.Max.X), Math.Max(b.Y, box.Max.Y), Math.Max(b.Z, box.Max.Z)) : box.Max;
            if (front is null || box.Max.X > front.AABB.Max.X) front = block;
        }, includeSubgrids: false);
        var frontAll = ours is not null && (front is null || ours.AABB.Max.X >= front.AABB.Max.X) ? ours : front;
        return new GridScan(blocks, own,
            min is { } lo && max is { } hi ? $"{lo.X},{lo.Y},{lo.Z}..{hi.X},{hi.Y},{hi.Z}" : null,
            max?.X ?? 0, front?.AABB.Min.Y ?? 0, front?.AABB.Min.Z ?? 0,
            ours is not null, ours is null ? null : Cells(ours), ours?.Definition?.Guid.ToString("D"), ours is not null && HasInventory(ours),
            frontAll is null ? null : Cells(frontAll), frontAll?.Definition?.Guid.ToString("D"), frontAll?.Entity.DebugName,
            frontAll is not null && HasInventory(frontAll));
    }

    /// <summary>The block box of a freshly spawned A port, whose only block sits at cell 0: the Cargo150's extent
    /// around its placement cell. Null if the port or its block is not readable.</summary>
    private static (Vector3I Lo, Vector3I Hi)? MeasuredExtent(Entity? port)
    {
        if (port is null) return null;
        (Vector3I, Vector3I)? box = null;
        int count = 0;
        port.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
        {
            count++;
            box = (block.AABB.Min, block.AABB.Max);
        }, includeSubgrids: false);
        return count == 1 ? box : null;
    }

    /// <summary>Read only: the cells of the first block of the grid whose box shares a cell with [min, max]
    /// (inclusive, like CubeBlockComponent.AABB), or null when every cell of the box is free.</summary>
    private static string? FirstOverlap(Entity grid, Vector3I min, Vector3I max)
    {
        string? hit = null;
        var component = grid.TryGet<CubeGridComponent>();
        if (component is null) return "no grid component";
        component.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
        {
            if (hit is not null) return;
            var box = block.AABB;
            if (box.Min.X <= max.X && box.Max.X >= min.X && box.Min.Y <= max.Y && box.Max.Y >= min.Y && box.Min.Z <= max.Z && box.Max.Z >= min.Z)
                hit = Cells(block);
        }, includeSubgrids: false);
        return hit;
    }

    private static Dictionary<string, object?> StationRow(Entity grid, GridScan scan, Vector3D around)
    {
        var motion = grid.TryGet<GridPhysicsComponent>()?.GridMotionType;
        var position = Position(grid);
        return new Dictionary<string, object?>
        {
            ["gridDebugName"] = grid.DebugName,
            ["motion"] = motion?.ToString(),
            ["static"] = motion == BodyArgs.Motion.Static,
            ["position"] = Text(position),
            ["fromCharacterMeters"] = position is { } p ? Math.Round(Distance(p, around), 3) : null,
            ["blocks"] = scan.Blocks,
            ["ownBlocks"] = scan.OwnBlocks,
            ["ownCells"] = scan.OwnCells,
            ["oursFound"] = scan.OursFound,
            ["oursCells"] = scan.OursCells,
            ["oursDefinition"] = scan.OursDefinition,
            ["oursInventory"] = scan.OursInventory,
            ["frontCells"] = scan.FrontCells,
            ["frontDefinition"] = scan.FrontDefinition,
            ["frontDebugName"] = scan.FrontDebugName,
            ["frontInventory"] = scan.FrontInventory
        };
    }

    private static bool HasInventory(CubeBlockComponent block)
    {
        foreach (var component in block.Entity.Components)
            if (component is InventoryComponent) return true;
        return false;
    }

    private static string Cells(CubeBlockComponent block)
    {
        var box = block.AABB;
        return $"{box.Min.X},{box.Min.Y},{box.Min.Z}..{box.Max.X},{box.Max.Y},{box.Max.Z}";
    }

    private double? FromFirst(string name, Vector3D? position)
    {
        if (position is not { } p) return null;
        if (!firstSample.TryGetValue(name, out var first)) { firstSample[name] = p; return 0; }
        return Distance(first, p);
    }

    private void TrackSettle(Entity? character)
    {
        var position = Position(character);
        stableTicks = position is { } p && lastCharacter is { } last && Distance(last, p) < SettleMeters ? stableTicks + 1 : 0;
        lastCharacter = position;
    }

    private Dictionary<string, Entity> FindPorts()
    {
        var found = new Dictionary<string, Entity>(StringComparer.Ordinal);
        var seen = 0;
        foreach (Entity grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++seen > 512) break;
            var name = grid.DebugName;
            if (name is not null && name.StartsWith(Prefix, StringComparison.Ordinal) && !found.ContainsKey(name)) found[name] = grid;
        }
        return found;
    }

    private Entity? FindCharacter()
    {
        Entity? first = null;
        foreach (Entity entity in server.GetEntitiesOfType<CharacterComponent>())
        {
            if (entity.TryGetOwner() is not null) return entity;
            first ??= entity;
        }
        return first;
    }

    private void Step(string step, Action run)
    {
        try { run(); }
        catch (Exception ex)
        {
            cfg.WriteEvent("spikeStepError", ex.GetType().Name, new Dictionary<string, object?> { ["spike"] = "S8", ["step"] = step, ["message"] = Trim(ex.Message) });
        }
    }

    private void Complete()
    {
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        timer?.Dispose();
        var windowSeconds = anchorStartMs < 0 ? 0 : (wall.ElapsedMilliseconds - anchorStartMs) / 1000.0;
        try
        {
            cfg.WriteEvent("spikeDone", null, new Dictionary<string, object?>
            {
                ["ticks"] = ticks,
                ["elapsedMs"] = wall.ElapsedMilliseconds,
                ["anchorWindowSeconds"] = Math.Round(windowSeconds, 1),
                ["anchorTestWorstSeconds"] = AnchorTestWorstSeconds,
                ["anchorTestMarginSeconds"] = AnchorTestMarginSeconds,
                ["coversAnchorTest"] = windowSeconds >= AnchorTestWorstSeconds + AnchorTestMarginSeconds
            });
        }
        finally { done(); }
    }

    private void Fail(Exception error, string where)
    {
        if (Volatile.Read(ref finished) != 0) return;
        cfg.WriteEvent("spikeError", error.GetType().Name, new Dictionary<string, object?> { ["where"] = where });
        Finish("spikeFailed", error.GetType().Name);
    }

    private void Finish(string phase, string? error)
    {
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        timer?.Dispose();
        cfg.WriteEvent(phase, error, new Dictionary<string, object?> { ["ticks"] = ticks });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        timer?.Dispose();
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------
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

    private static (double X, double Y, double Z) Sub(Vector3D a, Vector3D b) => (a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    private static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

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

    private static string? Text(Vector3D? v) => v is not { } p ? null
        : string.Create(CultureInfo.InvariantCulture, $"{p.X:F3},{p.Y:F3},{p.Z:F3}");

    private static string Text((double X, double Y, double Z) v) =>
        string.Create(CultureInfo.InvariantCulture, $"{v.X:F4},{v.Y:F4},{v.Z:F4}");
}
