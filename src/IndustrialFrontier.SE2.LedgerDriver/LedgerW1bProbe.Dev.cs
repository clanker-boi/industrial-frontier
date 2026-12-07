using System.Diagnostics;
using System.Globalization;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.GameSystems.GridPrefabs;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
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

// DEV/TEST ONLY (R01 W1b follow-up window, docs/integration/R01-SPIKES.md "W1b plan"). Test-only ledger driver, never
// shipped, never linked into the contract tests. It answers the facts the Player port adapter (N1c) still needs:
//   R1-R3  quick re-checks of S1 (the EDGE-003 crate resolves by its key), S2 (exact inventory deltas) and S3 (game time
//          on the server scene), so a game update that broke them shows first;
//   K      PortKey stability on a static station grid across a block add, a leaf removal, removal of the grid's origin
//          block and a grid split (the port's part moves to the new grid), and across save, reload and copy;
//   L      what public API says about stack limits (InventoryDefinition.MaxStacks and MaxMass, item flags) and how a
//          deposit of many units of one definition lands (one stack or several);
//   I      ConveyorSystem, HasConnectedSystems, IsInventoryRegistered and IsLootGenerated for (a) an unconnected cargo
//          container, (b) one linked to other containers on the same grid, (c) one on a grid docked to another grid
//          (only if the fixture world has one) and (d) world-generated loot containers;
//   S      single writer, best effort: two back-to-back reads in one scene continuation, and foreign change signals;
//   P      presence: the character owned by IdentitiesSessionComponent.LocalIdentity and its seat state;
//   T      test placement: DevCharacterPlacement.Teleport next to the isolated port, with the real distances logged.
// Every world write (spawns, one attach, three block removals, inventory operations, the teleport) sits in the
// SURVEY WRITES region below, runs only in W1bSurvey (a fresh, disposable SurvivalNOFTUE world, LedgerDriverConfig
// .IsValidSpike) and goes through LedgerSpikeNative or DevCharacterPlacement. W1bVerify only reads. No Harmony, no
// patching, no reflection. Observations go to ledger-observations.jsonl only.

/// <summary>
/// Every 2 s it queues ONE server-scene continuation (engine UpdateQueue, then Scene.MoveToDCS), like LedgerSpikeProbe.
/// W1bSurvey waits for the crate and a settled character, casts surface rays in the physics DCS, then runs a fixed
/// timeline of writes and reads for WindowTicks, reports w1bSummary and spikeDone, and requests the run-bound save.
/// W1bVerify reads the saved world for VerifyWindowTicks.
/// </summary>
internal sealed class LedgerW1bProbe(LedgerDriverConfig cfg, Session server, Action done) : ILedgerUiProbe
{
    internal const string Prefix = "IF-W1b-";
    internal const string KGridName = Prefix + "K";
    internal const string IsoName = Prefix + "Iso";
    internal const string PortName = Prefix + "P";
    internal const string OriginName = Prefix + "O";
    internal const string BridgeName = Prefix + "X";
    internal const string LeafName = Prefix + "L";
    internal const string AddedName = Prefix + "N";
    internal const string FixtureKey = LedgerSpikeProbe.FixtureKey;
    private static readonly Guid SteelPlate = LedgerSpikeProbe.SteelPlate;
    private static readonly Guid IronOre = LedgerSpikeProbe.IronOre;
    private static readonly Guid Cargo150ServerPrefab = LedgerSpikeProbe.Cargo150ServerPrefab;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan MinSettle = TimeSpan.FromSeconds(10);
    private const double SettleMeters = 0.05;
    private const int SettleTicks = 3;
    private const int RayWaitTicks = 3;
    private const double Horizontal = 8;
    private const double RayAbove = 10;
    private const double RayLength = 30;
    // The Cargo150 block's cells around its placement cell (R01 S8 follow-up 2: -2..+3 on every axis). Blocks of the K
    // grid sit Spacing cells apart, so neighbours touch face to face and never share a cell.
    private const int PortCellMin = -2;
    private const int PortCells = 6;
    internal const int Spacing = 6;
    // The marker that identifies the K port's container whatever its key: no other container in the probe holds 7 steel.
    internal const decimal MarkerSteel = 7m;
    private const decimal IsoSteel = 3m;
    private const double SearchRadius = 300;
    private const int MaxGrids = 512;
    private const int MaxBlocks = 40_000;
    private const int MaxRows = 16;
    private const int MaxDefinitionRows = 48;
    // After the split the new grid enters the scene and gets the engine's one-shot anchor test (worst case 5 + 29 + 5 s,
    // R01 S8 follow-up); the key must still resolve after it, plus a margin.
    internal const int SplitWatchSeconds = 5 + 29 + 5 + 15;
    internal const int WindowTicks = 40;
    internal const int VerifyWindowTicks = 15;
    internal const int TeleportTick = 9;
    private const double TeleportBeyondIso = 3;
    private const double TeleportUp = 1.5;
    private const double TeleportStayMeters = 3;

    private readonly Stopwatch wall = new();
    private readonly object gate = new();
    private readonly List<Dictionary<string, object?>> timeSamples = [];
    private readonly List<Dictionary<string, object?>> kSamples = [];
    private readonly List<(string Label, long AtMs)> ourWrites = [];
    private readonly List<(string Source, long AtMs, bool? SceneThread)> signals = [];
    private readonly List<Dictionary<string, object?>> teleportSamples = [];
    private Timer? timer;
    private int disposed;
    private int queued;
    private int finished;
    private int ticks;
    private int readyTick = -1;
    private Vector3D? lastCharacter;
    private int stableTicks;
    // Survey frame and surface rays (written on the server scene before the physics-DCS request, read after rayState 2).
    private int rayState; // 0 not requested, 1 requested, 2 done
    private int rayRequestTick;
    private (double X, double Y, double Z) frameUp = (0, 1, 0);
    private (double X, double Y, double Z)[] frameForwards = [];
    private Vector3D frameCharacter;
    private List<Dictionary<string, object?>>? rayRows;
    private int chosenFrame = -1;
    private Vector3D? kSurface;
    private Vector3D? isoSurface;
    private string? rayError;
    // Survey state.
    private PrefabDefinition? cargo;
    private Entity? kGrid;
    private Entity? isoGrid;
    private (Vector3I Lo, Vector3I Hi) extent = (new Vector3I(PortCellMin), new Vector3I(PortCellMin + PortCells - 1));
    private string? key0;
    private Entity? holderAtBaseline;
    private long splitAtMs = -1;
    private bool splitRequested;
    private bool editsSkipped;
    private string? editsSkipReason;
    private Dictionary<string, object?>? stackFacts;
    private bool? doubleReadEqual;
    private Entity? isoEntitySubscribed;
    private InventoryComponent.ItemsChangedSignal.ExternalApi? isoSignal;
    private Vector3D? teleportTarget;
    private bool teleported;
    private Dictionary<string, object?>? presence;
    // Keys and totals only: no engine reference is held across ticks (a destroyed container's pooled entity can still look
    // in scene).
    private readonly Dictionary<string, decimal> lootStart = new(StringComparer.Ordinal);
    private Dictionary<string, object?>? portFactsA;
    private Dictionary<string, object?>? portFactsB;
    private Dictionary<string, object?>? portFactsC;
    private int lootContainers;
    private bool? r1CrateFound;
    private bool? r2AllExact;
    private string? verifyKeyNow;
    private int verifyMarkerHolders;

    private bool Survey => cfg.Spike == LedgerDriverConfig.SpikeW1bSurvey;
    private int Window => Survey ? WindowTicks : VerifyWindowTicks;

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
                    // Engine queue: the pause flag lives on the core scene.
                    var scene = Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject as GameCoreScene;
                    var paused = scene?.GameServer?.TryGet<WorldSessionComponent>()?.Pause?.IsPaused;
                    var queuedAtMs = wall.ElapsedMilliseconds;
                    server.Scene.MoveToDCS().OnCompleted(() =>
                    {
                        try { lock (gate) Tick(paused, queuedAtMs); }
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
    private void Tick(bool? paused, long queuedAtMs)
    {
        if (Volatile.Read(ref disposed) != 0 || Volatile.Read(ref finished) != 0) return;
        if (!server.Scene.IsCurrentThreadDCS()) { Finish("spikeFailed", StorageInspector.NotOnServerSceneThread); return; }
        if (server.IsUnloading) { Finish("spikeFailed", StorageInspector.SessionUnloading); return; }
        ticks++;
        SampleTime(paused, queuedAtMs);
        if (readyTick < 0)
        {
            var character = FindLocalCharacter(out _);
            var timedOut = wall.Elapsed > ReadyTimeout;
            StorageInspector.Inspect(server, FixtureKey, out var crate);
            bool? settled = null;
            if (Survey)
            {
                TrackSettle(character);
                settled = character is not null && stableTicks >= SettleTicks && wall.Elapsed >= MinSettle;
                if (!timedOut && (settled != true || crate is null)) return; // still streaming in
                if (Volatile.Read(ref rayState) == 0 && Frame(character)) { RequestRays(); return; }
                if (Volatile.Read(ref rayState) == 1 && ticks - rayRequestTick < RayWaitTicks) return;
            }
            else if (!timedOut && (character is null || crate is null || FindNamedGrid(IsoName) is null)) return;
            readyTick = ticks;
            cfg.WriteEvent("w1bReady", null, new Dictionary<string, object?>
            {
                ["mode"] = cfg.Spike,
                ["ticks"] = ticks,
                ["elapsedMs"] = wall.ElapsedMilliseconds,
                ["characterFound"] = character is not null,
                ["crateFound"] = crate is not null,
                ["settled"] = settled,
                ["rayState"] = Survey ? Volatile.Read(ref rayState) : null,
                ["timedOut"] = timedOut
            });
            Step("R1", RecheckS1);
            Step("P", () => Presence("ready"));
            Step("I", () => WorldSurvey("start"));
            if (Survey) SurveyTimeline(0);
            else
            {
                Step("K", VerifyKey);
                Step("L", () => StackFacts(FindNamedGrid(IsoName)));
                Step("I", () => portFactsA = PortFacts("a", PortInventory(FindNamedGrid(IsoName))));
                Step("I", () => portFactsB = PortFacts("b", LocatePort()?.Inventory));
            }
            return;
        }
        var since = ticks - readyTick;
        if (Survey) SurveyTimeline(since);
        if (Survey && since is 2 or 8)
        {
            Step("I", () => portFactsA = PortFacts("a", PortInventory(isoGrid)));
            Step("I", () => portFactsB = PortFacts("b", LocatePort()?.Inventory));
        }
        if (Survey && since >= 7 && (since == 7 || since % 2 == 1)) Step("K", () => KSample(since == 7 ? "afterSplit" : "splitWatch"));
        if (Survey && teleported && since is 10 or 12 or 16 or 24 or 32) Step("T", () => TeleportSample(since));
        if (since >= Window)
        {
            if (Survey)
            {
                Step("K", () => KSample("final"));
                Step("I", () => portFactsA = PortFacts("a", PortInventory(isoGrid)));
                Step("I", () => portFactsB = PortFacts("b", LocatePort()?.Inventory));
                Step("L", () => StackFacts(isoGrid));
                Step("P", () => Presence("final"));
            }
            Step("I", () => WorldSurvey("end"));
            Complete();
        }
    }

    private void Step(string spike, Action run)
    {
        try { run(); }
        catch (Exception ex)
        {
            cfg.WriteEvent("spikeStepError", ex.GetType().Name, new Dictionary<string, object?> { ["spike"] = "W1b-" + spike, ["message"] = Trim(ex.Message) });
        }
    }

    // ---- R1 / R3 re-checks ------------------------------------------------------------------------------------------
    private void SampleTime(bool? paused, long queuedAtMs)
    {
        if (timeSamples.Count >= 64) return;
        var time = server.TryGet<IGameTime>();
        timeSamples.Add(new Dictionary<string, object?>
        {
            ["tick"] = ticks,
            ["wallMs"] = wall.ElapsedMilliseconds,
            ["queueToSceneMs"] = wall.ElapsedMilliseconds - queuedAtMs,
            ["frameTimeMs"] = time is null ? null : (long)time.FrameTime.TotalMilliseconds,
            ["paused"] = paused,
            ["onServerSceneThread"] = server.Scene.IsCurrentThreadDCS()
        });
    }

    private void RecheckS1()
    {
        var inspection = StorageInspector.Inspect(server, FixtureKey, out var crate);
        r1CrateFound = crate is not null;
        var around = Position(FindLocalCharacter(out _));
        int grids = 0, staticGrids = 0, containers = 0;
        foreach (Entity grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++grids > MaxGrids) break;
            if (grid.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Static) continue;
            staticGrids++;
            if (around is { } a && Position(grid) is { } p && Distance(a, p) <= 200)
                grid.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<CubeBlockComponent>(b => { if (HasInventory(b)) containers++; }, includeSubgrids: false);
        }
        cfg.WriteEvent("w1bR1", null, new Dictionary<string, object?>
        {
            ["crateFound"] = crate is not null,
            ["crateFailure"] = inspection.Failure,
            ["crateStacks"] = crate is null ? null : crate.Items.Length,
            ["grids"] = grids,
            ["staticGrids"] = staticGrids,
            ["staticContainersWithin200m"] = containers
        });
    }

    // ---- K: key stability (reads) -----------------------------------------------------------------------------------
    private readonly record struct PortHit(Entity Grid, CubeBlockComponent Block, InventoryComponent Inventory, string? Key);

    /// <summary>Every container slot of every grid within SearchRadius of the K surface point (or the character), with its
    /// port key computed the way the product does (PortKey: grid position, block AABB.Min, block definition, slot).</summary>
    private List<PortHit> PortsNear()
    {
        var around = kSurface ?? Position(FindNamedGrid(IsoName)) ?? Position(FindLocalCharacter(out _));
        var hits = new List<PortHit>();
        if (around is not { } center) return hits;
        int grids = 0, blocks = 0;
        foreach (Entity grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++grids > MaxGrids || blocks > MaxBlocks) break;
            if (Position(grid) is not { } g || Distance(g, center) > SearchRadius) continue;
            grid.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
            {
                if (++blocks > MaxBlocks) return;
                var slot = 0;
                foreach (var component in block.Entity.Components)
                {
                    if (component is not InventoryComponent inventory) continue;
                    var min = block.AABB.Min;
                    hits.Add(new PortHit(grid, block, inventory,
                        PortKey.TryFormat(g.X, g.Y, g.Z, min.X, min.Y, min.Z, block.Definition.Guid, slot++)));
                }
            }, includeSubgrids: false);
        }
        return hits;
    }

    /// <summary>The K port's container: the block named PortName, else the one container holding exactly MarkerSteel.</summary>
    private PortHit? LocatePort() => LocatePort(PortsNear(), out _, out _);

    private PortHit? LocatePort(List<PortHit> ports, out string? how, out int markerHolders)
    {
        var steel = Item(SteelPlate);
        var holders = steel is null ? new List<PortHit>() : ports.Where(p => (decimal)p.Inventory.CountItem(steel) == MarkerSteel).ToList();
        markerHolders = holders.Count;
        foreach (var port in ports)
            if (string.Equals(port.Block.Entity.DebugName, PortName, StringComparison.Ordinal)) { how = "name"; return port; }
        how = holders.Count == 1 ? "marker" : null;
        return holders.Count == 1 ? holders[0] : null;
    }

    private void KSample(string step)
    {
        var ports = PortsNear();
        var port = LocatePort(ports, out var how, out var markerHolders);
        var steel = Item(SteelPlate);
        var matches = key0 is null ? new List<PortHit>() : ports.Where(p => p.Key == key0).ToList();
        var match = matches.Count == 1 ? matches[0] : (PortHit?)null;
        var holder = port?.Grid;
        var min = port?.Block.AABB.Min;
        var row = new Dictionary<string, object?>
        {
            ["step"] = step,
            ["since"] = ticks - readyTick,
            ["elapsedMs"] = wall.ElapsedMilliseconds,
            ["secondsAfterSplit"] = splitAtMs < 0 ? null : Math.Round((wall.ElapsedMilliseconds - splitAtMs) / 1000.0, 1),
            ["key0"] = key0,
            ["portFound"] = port is not null,
            ["portFoundBy"] = how,
            ["markerHolders"] = markerHolders,
            ["keyNow"] = port?.Key,
            ["keyNowEqualsKey0"] = port is { } pk && key0 is not null && pk.Key == key0,
            ["key0Matches"] = matches.Count,
            ["key0ResolvesToPort"] = match is { } m && port is { } pp && ReferenceEquals(m.Inventory, pp.Inventory),
            ["key0Static"] = match is { } ms && ms.Grid.TryGet<GridPhysicsComponent>()?.GridMotionType == BodyArgs.Motion.Static,
            ["key0Steel"] = match is { } mi && steel is not null ? (decimal)mi.Inventory.CountItem(steel) : null,
            ["holderGrid"] = holder?.DEntity.ToString(),
            ["holderDebugName"] = holder?.DebugName,
            ["holderIsKGrid"] = holder is not null && ReferenceEquals(holder, kGrid),
            ["holderIsBaselineGrid"] = holder is not null && ReferenceEquals(holder, holderAtBaseline),
            ["holderMotion"] = holder?.TryGet<GridPhysicsComponent>()?.GridMotionType.ToString(),
            ["holderBlocks"] = holder?.TryGet<CubeGridComponent>()?.CubeBlockStorage.CubeBlockCount,
            ["holderPosition"] = Text(Position(holder)),
            ["portCell"] = min is { } c ? $"{c.X},{c.Y},{c.Z}" : null,
            ["portWorld"] = port is { } pw && min is { } cw ? Text(pw.Grid.TryGet<CubeGridComponent>()?.GetWorldTransform(cw).Position) : null,
            ["kGridInScene"] = kGrid is not null && server.IsEntityInScene(kGrid),
            ["kGridPosition"] = kGrid is not null && server.IsEntityInScene(kGrid) ? Text(Position(kGrid)) : null,
            ["kGridBlocks"] = kGrid is not null && server.IsEntityInScene(kGrid) ? kGrid.TryGet<CubeGridComponent>()?.CubeBlockStorage.CubeBlockCount : null,
            ["kGridCells"] = kGrid is not null && server.IsEntityInScene(kGrid) ? GridCells(kGrid) : null
        };
        kSamples.Add(row);
        cfg.WriteEvent("w1bK", null, row);
    }

    private void VerifyKey()
    {
        var ports = PortsNear();
        var port = LocatePort(ports, out var how, out var markerHolders);
        verifyKeyNow = port?.Key;
        verifyMarkerHolders = markerHolders;
        var probeKeys = ports.Where(p => p.Grid.DebugName is { } n && n.StartsWith(Prefix, StringComparison.Ordinal))
            .Take(MaxRows).Select(p => new Dictionary<string, object?>
            {
                ["key"] = p.Key,
                ["gridDebugName"] = p.Grid.DebugName,
                ["blockDebugName"] = p.Block.Entity.DebugName,
                ["static"] = p.Grid.TryGet<GridPhysicsComponent>()?.GridMotionType == BodyArgs.Motion.Static
            }).ToArray();
        cfg.WriteEvent("w1bK", null, new Dictionary<string, object?>
        {
            ["step"] = "verify",
            ["portFound"] = port is not null,
            ["portFoundBy"] = how,
            ["markerHolders"] = markerHolders,
            ["keyNow"] = port?.Key,
            ["holderDebugName"] = port?.Grid.DebugName,
            ["holderMotion"] = port?.Grid.TryGet<GridPhysicsComponent>()?.GridMotionType.ToString(),
            ["holderPosition"] = Text(Position(port?.Grid)),
            ["portCell"] = port?.Block.AABB.Min is { } c ? $"{c.X},{c.Y},{c.Z}" : null,
            ["probeKeys"] = probeKeys
        });
    }

    // ---- L: stack limits (reads) ------------------------------------------------------------------------------------
    private void StackFacts(Entity? grid)
    {
        var inventory = PortInventory(grid);
        var ore = Item(IronOre);
        var steel = Item(SteelPlate);
        var detail = new Dictionary<string, object?>
        {
            ["inventory"] = inventory is not null,
            // InventoryDefinition is public through InventoryComponent.Definition.
            ["maxStacks"] = inventory?.Definition?.MaxStacks,
            ["maxMass"] = inventory is null ? null : (decimal)inventory.Definition.MaxMass,
            ["massMax"] = inventory is null ? null : (decimal)inventory.Mass.Max,
            ["massCurrent"] = inventory is null ? null : (decimal)inventory.Mass.Current,
            ["stacks"] = inventory is null ? null : inventory.Items.Length,
            ["items"] = inventory is null ? null : Stacks(inventory),
            ["ore"] = Traits(ore),
            ["steel"] = Traits(steel),
            // N1 binding (D5): the Exchange is set up with the live iron-ore definition GUID ("D" format). The probe looks it
            // up by the W1 GUID; oreCandidates lists every item definition whose name (letters only) contains "ironore", so a GUID that
            // changed in a game update shows here instead of only as a missing definition.
            ["oreResolves"] = ore is not null,
            ["oreCandidates"] = OreCandidates(),
            // ItemDefinition exposes Flags (Stackable, Divisible), MassPerUnit, Type and IsRareLoot; no per-definition
            // maximum stack amount exists in the public API (static read, R01-SPIKES.md W1b plan).
            ["perDefinitionMaxStackMember"] = false
        };
        stackFacts ??= detail;
        cfg.WriteEvent("w1bL", null, detail);
    }

    // ---- I: isolation facts (reads) ---------------------------------------------------------------------------------
    private Dictionary<string, object?> PortFacts(string label, InventoryComponent? inventory)
    {
        var detail = new Dictionary<string, object?> { ["case"] = label, ["present"] = inventory is not null };
        if (inventory is not null)
        {
            var conveyor = inventory.ConveyorSystem;
            var ownGrid = inventory.Entity.TryGet<CubeBlockComponent>()?.Grid?.Entity;
            detail["block"] = inventory.Entity.TryGet<CubeBlockComponent>()?.Definition.DebugNameShort;
            // N1 binding (ExchangeBindHost PortBindCandidate): the block definition (the input for a cargo-block whitelist,
            // since no cargo-container component type exists), the grid's static flag (IsStatic), and the distance from
            // this container to Iso, both measured at the block's AABB.Min cell like PortKey (BoundPortDistances).
            detail["blockDefinitionId"] = inventory.Entity.TryGet<CubeBlockComponent>()?.Definition.Guid.ToString("D");
            detail["gridStatic"] = ownGrid?.TryGet<GridPhysicsComponent>()?.GridMotionType == BodyArgs.Motion.Static;
            detail["gridDebugName"] = ownGrid?.DebugName;
            detail["conveyorSystem"] = conveyor is not null;
            detail["hasConnectedSystems"] = conveyor?.HasConnectedSystems;
            detail["isInventoryRegistered"] = conveyor?.IsInventoryRegistered(inventory);
            detail["isLootGenerated"] = inventory.IsLootGenerated;
            // The engine indexes its conveyor graph by registered inventory and throws for an unregistered one (the check is an
            // assertion stripped from release builds), which can happen right after a grid split.
            var registered = conveyor is not null && conveyor.IsInventoryRegistered(inventory);
            detail["reachable"] = registered ? (object)Reachable(inventory, ownGrid, followEdgeDirection: true) : "unregistered";
            detail["reachableAnyDirection"] = registered ? (object)Reachable(inventory, ownGrid, followEdgeDirection: false) : "unregistered";
            // Last, and guarded, so a failed position read cannot drop the facts above.
            try
            {
                detail["toIsoBlockMeters"] = BlockWorld(inventory) is { } here && BlockWorld(PortInventory(isoGrid ?? FindNamedGrid(IsoName))) is { } iso
                    ? Math.Round(Distance(here, iso), 3) : null;
            }
            catch (Exception ex) { detail["toIsoBlockMeters"] = null; detail["toIsoBlockError"] = ex.GetType().Name; }
        }
        detail["since"] = readyTick < 0 ? 0 : ticks - readyTick;
        cfg.WriteEvent("w1bI", null, detail);
        return detail;
    }

    /// <summary>Public conveyor reachability (the game's own pull/push walk). Read only; capped.</summary>
    private static Dictionary<string, object?> Reachable(InventoryComponent inventory, Entity? ownGrid, bool followEdgeDirection)
    {
        int count = 0, sameGrid = 0, otherGrid = 0;
        var blocks = new List<string?>();
        foreach (var other in ConveyorSystemComponent.IterateReachableInventories(inventory, null, followEdgeDirection))
        {
            if (++count > 64) break;
            var grid = other.Entity.TryGet<CubeBlockComponent>()?.Grid?.Entity;
            if (grid is not null && ReferenceEquals(grid, ownGrid)) sameGrid++; else otherGrid++;
            if (blocks.Count < MaxRows) blocks.Add(other.Entity.TryGet<CubeBlockComponent>()?.Definition.DebugNameShort);
        }
        return new Dictionary<string, object?> { ["count"] = count, ["sameGrid"] = sameGrid, ["otherGrid"] = otherGrid, ["blocks"] = blocks.ToArray() };
    }

    /// <summary>World survey for I (c) and (d): grids whose conveyor system links to another grid's, connected connectors,
    /// and world-generated loot containers with their item totals (start and end of the window, for an in-session refill).</summary>
    private void WorldSurvey(string when)
    {
        var around = Position(FindLocalCharacter(out _)) ?? kSurface;
        var connectedGrids = new List<Dictionary<string, object?>>();
        var connectors = new List<Dictionary<string, object?>>();
        var loot = new List<(double Meters, Dictionary<string, object?> Row, string Key, decimal Total, CubeBlockComponent? Block)>();
        InventoryComponent? docked = null;
        // N1 binding: every block definition that carries an inventory, with counts, so N1c can build its cargo-block
        // whitelist (IsCargoBlock) from what the world really holds. Keyed by definition GUID; capped.
        // Counted once per block (inventory slot 0), so "loot" here counts blocks, not loot slots like lootContainers.
        var containerDefinitions = new Dictionary<Guid, (string? Block, int Count, int Static, int Loot, double? Nearest)>();
        var definitionsDropped = false;
        int grids = 0, blocks = 0, lootCount = 0;
        foreach (Entity grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++grids > MaxGrids || blocks > MaxBlocks) break;
            var gridPosition = Position(grid);
            var meters = around is { } a && gridPosition is { } gp ? Math.Round(Distance(a, gp), 1) : (double?)null;
            var conveyor = grid.TryGet<ConveyorSystemComponent>();
            var linked = conveyor?.HasConnectedSystems == true;
            if (linked && connectedGrids.Count < MaxRows)
                connectedGrids.Add(new Dictionary<string, object?> { ["gridDebugName"] = grid.DebugName, ["meters"] = meters });
            grid.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
            {
                if (++blocks > MaxBlocks) return;
                var connector = block.Entity.TryGet<ConnectorComponent>();
                if (connector is not null && connector.IsConnected && connectors.Count < MaxRows)
                    connectors.Add(new Dictionary<string, object?>
                    {
                        ["gridDebugName"] = grid.DebugName,
                        ["connectedTo"] = connector.ConnectedEntity?.DebugName,
                        ["meters"] = meters
                    });
                var slot = 0;
                foreach (var component in block.Entity.Components)
                {
                    if (component is not InventoryComponent inventory) continue;
                    var inventorySlot = slot++;
                    if (linked && docked is null && inventory.ConveyorSystem is not null) docked = inventory;
                    if (inventorySlot == 0 && containerDefinitions.Count >= MaxDefinitionRows && !containerDefinitions.ContainsKey(block.Definition.Guid))
                        definitionsDropped = true;
                    else if (inventorySlot == 0)
                    {
                        (string? Block, int Count, int Static, int Loot, double? Nearest) known = containerDefinitions.TryGetValue(block.Definition.Guid, out var d) ? d : (block.Definition.DebugNameShort, 0, 0, 0, (double?)null);
                        var isStatic = grid.TryGet<GridPhysicsComponent>()?.GridMotionType == BodyArgs.Motion.Static;
                        containerDefinitions[block.Definition.Guid] = (known.Block, known.Count + 1, known.Static + (isStatic ? 1 : 0),
                            known.Loot + (inventory.IsLootGenerated ? 1 : 0),
                            meters is { } m && (known.Nearest is null || m < known.Nearest) ? m : known.Nearest);
                    }
                    if (!inventory.IsLootGenerated) continue;
                    lootCount++;
                    var min = block.AABB.Min;
                    var key = gridPosition is { } g ? PortKey.TryFormat(g.X, g.Y, g.Z, min.X, min.Y, min.Z, block.Definition.Guid, inventorySlot) : null;
                    var total = Total(inventory);
                    loot.Add((meters ?? double.MaxValue, new Dictionary<string, object?>
                    {
                        ["key"] = key,
                        ["block"] = block.Definition.DebugNameShort,
                        ["blockDefinitionId"] = block.Definition.Guid.ToString("D"),
                        ["gridDebugName"] = grid.DebugName,
                        ["static"] = grid.TryGet<GridPhysicsComponent>()?.GridMotionType == BodyArgs.Motion.Static,
                        ["meters"] = meters,
                        ["stacks"] = inventory.Items.Length,
                        ["total"] = total,
                        ["conveyorSystem"] = inventory.ConveyorSystem is not null,
                        ["hasConnectedSystems"] = inventory.ConveyorSystem?.HasConnectedSystems,
                        ["isInventoryRegistered"] = inventory.ConveyorSystem?.IsInventoryRegistered(inventory)
                    }, key ?? $"{grid.DEntity}/{min.X},{min.Y},{min.Z}/{inventorySlot}", total, block));
                }
            }, includeSubgrids: false);
        }
        var nearest = loot.OrderBy(l => l.Meters).Take(MaxRows).ToList();
        // Block distance (the AABB.Min cell, like PortKey) for the listed rows only, not for every loot slot in the walk.
        foreach (var l in nearest)
            l.Row["blockMeters"] = around is { } c && l.Block is { } b && b.Grid?.GetWorldTransform(b.AABB.Min).Position is { } bw ? Math.Round(Distance(c, bw), 1) : null;
        if (when == "start")
        {
            lootContainers = lootCount;
            foreach (var l in nearest) lootStart[l.Key] = l.Total;
            if (docked is not null) portFactsC = PortFacts("c", docked);
        }
        // Refill check: the end survey walks the scene again and matches the start containers by key (Survey or Verify, one
        // session each). A start container the end walk no longer finds (despawned encounter) is listed apart.
        var endTotals = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var l in loot) if (!endTotals.ContainsKey(l.Key)) endTotals[l.Key] = l.Total;
        var gone = when == "end" ? lootStart.Keys.Where(k => !endTotals.ContainsKey(k)).Take(MaxRows).ToArray() : null;
        var changed = when == "end"
            ? lootStart.Where(kv => endTotals.TryGetValue(kv.Key, out var now) && now != kv.Value).Select(kv => kv.Key).Take(MaxRows).ToArray()
            : null;
        cfg.WriteEvent("w1bWorld", null, new Dictionary<string, object?>
        {
            ["when"] = when,
            ["grids"] = grids,
            ["blocks"] = blocks,
            ["connectedGrids"] = connectedGrids,
            ["connectedConnectors"] = connectors,
            ["dockedContainerFound"] = docked is not null,
            ["lootContainers"] = lootCount,
            ["containerDefinitions"] = containerDefinitions.OrderByDescending(kv => kv.Value.Count).Select(kv => new Dictionary<string, object?>
            {
                ["id"] = kv.Key.ToString("D"),
                ["block"] = kv.Value.Block,
                ["count"] = kv.Value.Count,
                ["onStaticGrids"] = kv.Value.Static,
                ["lootBlocks"] = kv.Value.Loot,
                ["nearestGridMeters"] = kv.Value.Nearest
            }).ToArray(),
            ["containerDefinitionsDropped"] = definitionsDropped,
            ["loot"] = nearest.Select(l => l.Row).ToArray(),
            ["lootTotalsChanged"] = changed,
            ["lootLeftScene"] = gone
        });
    }

    // ---- S: single writer (reads) -----------------------------------------------------------------------------------
    /// <summary>Scene job (OnInventoryChanged group). Records only; must not modify inventories.</summary>
    private void OnIsoChanged(Entity entity, ItemChange[] changes)
    {
        try
        {
            lock (signals)
                if (signals.Count < 64) signals.Add(("iso", wall.ElapsedMilliseconds, server.Scene.IsCurrentThreadDCS()));
        }
        catch (Exception) { /* never throw into the engine's signal dispatch */ }
    }

    private void SingleWriterStart()
    {
        var inventory = PortInventory(isoGrid);
        if (inventory is null) { cfg.WriteEvent("w1bS", "NoPort", null); return; }
        // Two reads back to back in ONE scene continuation: Scene.DoSync runs continuations between job phases, so no
        // scene job can run between them (static read). Equal reads are consistent with that, not a proof.
        var first = Snapshot(inventory);
        var second = Snapshot(inventory);
        doubleReadEqual = first == second;
        isoEntitySubscribed = inventory.Entity;
        isoSignal = OnIsoChanged;
        InventoryComponent.ItemsChangedSignal.Subscribe(isoEntitySubscribed, isoSignal);
        cfg.WriteEvent("w1bS", null, new Dictionary<string, object?>
        {
            ["doubleReadEqual"] = doubleReadEqual,
            ["snapshot"] = first,
            ["threadName"] = Thread.CurrentThread.Name,
            ["onServerSceneThread"] = server.Scene.IsCurrentThreadDCS()
        });
    }

    private void UnsubscribeSignals()
    {
        if (isoEntitySubscribed is null || isoSignal is null) return;
        try { InventoryComponent.ItemsChangedSignal.Unsubscribe(isoEntitySubscribed, isoSignal); }
        catch (Exception) { }
        isoSignal = null;
    }

    // ---- P: presence (reads) ----------------------------------------------------------------------------------------
    /// <summary>The character owned by IdentitiesSessionComponent.LocalIdentity (single-player lead only), else the first
    /// owned one.</summary>
    private Entity? FindLocalCharacter(out string? match)
    {
        var identities = server.TryGet<IdentitiesSessionComponent>() ?? server.SessionComponents.TryGet<IdentitiesSessionComponent>();
        var local = identities?.LocalIdentity;
        Entity? owned = null;
        var seen = 0;
        foreach (Entity entity in server.GetEntitiesOfType<CharacterComponent>())
        {
            if (++seen > 64) break;
            var owner = entity.TryGetOwner();
            if (owner is { } o && local is { } l && o.Equals(l)) { match = "localIdentity"; return entity; }
            if (owner is not null) owned ??= entity;
        }
        match = owned is null ? null : "firstOwned";
        return owned;
    }

    private void Presence(string when)
    {
        var identities = server.TryGet<IdentitiesSessionComponent>() ?? server.SessionComponents.TryGet<IdentitiesSessionComponent>();
        var character = FindLocalCharacter(out var match);
        var seat = character?.TryGet<SeatableComponent>()?.CurrentSeat;
        var position = Position(character);
        var port = LocatePort();
        presence = new Dictionary<string, object?>
        {
            ["when"] = when,
            ["identitiesComponent"] = identities is not null,
            ["localIdentity"] = identities?.LocalIdentity.ToString(),
            ["localIsPlayerIdentity"] = identities is null ? null : identities.IsPlayerIdentity(identities.LocalIdentity),
            ["playerIdentities"] = identities?.GetPlayerIdentityIds().Take(8).Select(i => i.ToString()).ToArray(),
            ["characterFound"] = character is not null,
            ["characterMatch"] = match,
            ["characterOwner"] = character?.TryGetOwner()?.ToString(),
            ["characterPosition"] = Text(position),
            ["seatable"] = character?.TryGet<SeatableComponent>() is not null,
            ["seated"] = seat is not null,
            ["seatEntity"] = seat?.Entity.DebugName,
            ["seatPosition"] = Text(Position(seat?.Entity)),
            ["seatParent"] = seat?.Parent?.DebugName,
            ["toIsoMeters"] = position is { } p && Position(isoGrid ?? FindNamedGrid(IsoName)) is { } i ? Math.Round(Distance(p, i), 3) : null,
            ["toPortMeters"] = position is { } q && port?.Block is { } b && b.Grid?.GetWorldTransform(b.AABB.Min).Position is { } w ? Math.Round(Distance(q, w), 3) : null
        };
        cfg.WriteEvent("w1bP", null, presence);
    }

    private void TeleportSample(int since)
    {
        var position = Position(FindLocalCharacter(out _));
        var row = new Dictionary<string, object?>
        {
            ["since"] = since,
            ["position"] = Text(position),
            ["fromTargetMeters"] = position is { } p && teleportTarget is { } t ? Math.Round(Distance(p, t), 3) : null,
            ["toIsoMeters"] = position is { } q && Position(isoGrid) is { } i ? Math.Round(Distance(q, i), 3) : null
        };
        teleportSamples.Add(row);
        cfg.WriteEvent("w1bT", null, row);
    }

    // ---- frame and surface rays (Survey) ----------------------------------------------------------------------------
    private void TrackSettle(Entity? character)
    {
        var position = Position(character);
        stableTicks = position is { } p && lastCharacter is { } last && Distance(last, p) < SettleMeters ? stableTicks + 1 : 0;
        lastCharacter = position;
    }

    /// <summary>Local frame from the character: up from its orientation, four horizontal forwards 90 degrees apart.</summary>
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

    /// <summary>The grid's local +X in the world for a rotation built like GridBuilder.SetRotation(forward, up).</summary>
    private static (double X, double Y, double Z) GridX((double X, double Y, double Z) forward, (double X, double Y, double Z) up)
    {
        var x = Quaternion.CreateFromForwardUp(F(forward), F(up)) * new Vector3(1, 0, 0);
        return Unit(x);
    }

    private void RequestRays()
    {
        rayRequestTick = ticks;
        Volatile.Write(ref rayState, 1);
        var physics = server.TryGet<IPhysics>();
        if (physics is null) { rayError = "NoPhysics"; Volatile.Write(ref rayState, 2); return; }
        // The frame fields are written before this enqueue and not changed afterwards; the continuation takes no lock.
        server.Scene.MoveToDCS<global::Keen.Game2.Simulation.Physics>().OnCompleted(() =>
        {
            try { if (Volatile.Read(ref finished) == 0 && Volatile.Read(ref disposed) == 0) CastRays(physics); }
            catch (Exception ex) { rayError = ex.GetType().Name + ": " + Trim(ex.Message); }
            finally { Volatile.Write(ref rayState, 2); }
        });
    }

    /// <summary>Physics DCS. The first frame whose two downward rays (Horizontal m along the grid's +X for K, along -X for
    /// the isolated port) both hit a voxel first gives the two surface points.</summary>
    private void CastRays(IPhysics physics)
    {
        var rows = new List<Dictionary<string, object?>>();
        for (var i = 0; i < frameForwards.Length && chosenFrame < 0; i++)
        {
            var x = GridX(frameForwards[i], frameUp);
            var k = Ray(physics, Offset(frameCharacter, x, Horizontal, frameUp, RayAbove), i, "K", rows);
            var iso = Ray(physics, Offset(frameCharacter, x, -Horizontal, frameUp, RayAbove), i, "Iso", rows);
            if (k is null || iso is null) continue;
            chosenFrame = i;
            kSurface = k;
            isoSurface = iso;
        }
        rayRows = rows;
    }

    private Vector3D? Ray(IPhysics physics, Vector3D top, int frame, string role, List<Dictionary<string, object?>> rows)
    {
        var row = new Dictionary<string, object?> { ["frame"] = frame, ["role"] = role, ["from"] = Text(top) };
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
            row["position"] = Text(hit.Position);
            row["belowCharacterMeters"] = Math.Round(-Dot(Sub(hit.Position, frameCharacter), frameUp), 3);
            return voxel ? hit.Position : null;
        }
        catch (Exception ex)
        {
            row["error"] = ex.GetType().Name;
            row["message"] = Trim(ex.Message);
            return null;
        }
    }

    // ==== SURVEY WRITES ==============================================================================================
    // Every world write of this probe is in this region, each method starts with the Survey guard, and the region is
    // entered only through SurveyTimeline (called only in Survey). The contract test LedgerSpikeGuardTests pins this.

    private void SurveyTimeline(int since)
    {
        if (!Survey) return;
        switch (since)
        {
            case 0:
                Step("R2", RecheckS2);
                Step("spawn", Spawn);
                break;
            case 2:
                Step("K", Baseline);
                Step("L", StackOps);
                Step("S", SingleWriterStart);
                break;
            case 3:
                Step("K", () => KSample("baseline"));
                Step("K", AddBlockN);
                break;
            case 4:
                Step("K", () => KSample("afterAdd"));
                Step("K", () => RemoveNamed(LeafName));
                break;
            case 5:
                Step("K", () => KSample("afterRemoveLeaf"));
                Step("K", () => RemoveNamed(OriginName));
                break;
            case 6:
                Step("K", () => KSample("afterRemoveOrigin"));
                Step("K", () => RemoveNamed(BridgeName));
                break;
            case TeleportTick:
                Step("T", Teleport);
                break;
        }
    }

    private Dictionary<string, object?> Op(InventoryComponent inventory, ItemDefinition item, string name, bool deposit, decimal amount)
    {
        if (!Survey) throw new InvalidOperationException("W1bVerify never writes.");
        var before = (decimal)inventory.CountItem(item);
        var stacksBefore = inventory.Items.Length;
        decimal? reported = null;
        string? error = null;
        try
        {
            reported = deposit ? LedgerSpikeNative.Deposit(inventory, item, amount) : LedgerSpikeNative.Withdraw(inventory, item, amount);
        }
        catch (Exception ex) { error = ex.GetType().Name; }
        var after = (decimal)inventory.CountItem(item);
        var delta = after - before;
        lock (signals) ourWrites.Add((name, wall.ElapsedMilliseconds));
        return new Dictionary<string, object?>
        {
            ["name"] = name,
            ["direction"] = deposit ? "Deposit" : "Withdraw",
            ["requested"] = amount,
            ["reported"] = reported,
            ["error"] = error,
            ["before"] = before,
            ["after"] = after,
            ["delta"] = delta,
            ["stacksBefore"] = stacksBefore,
            ["stacksAfter"] = inventory.Items.Length,
            ["massAfter"] = (decimal)inventory.Mass.Current,
            ["massMax"] = (decimal)inventory.Mass.Max,
            ["exact"] = reported is { } r && delta == (deposit ? r : -r)
        };
    }

    /// <summary>R2: the S2 exact-delta subset on the EDGE-003 crate.</summary>
    private void RecheckS2()
    {
        if (!Survey) return;
        StorageInspector.Inspect(server, FixtureKey, out var crate);
        var steel = Item(SteelPlate);
        var ore = Item(IronOre);
        if (crate is null || steel is null || ore is null)
        {
            cfg.WriteEvent("w1bR2", "Prerequisite", new Dictionary<string, object?> { ["crateFound"] = crate is not null });
            return;
        }
        Dictionary<string, object?>[] ops =
        [
            Op(crate, steel, "steelDeposit", true, 2m),
            Op(crate, steel, "steelWithdraw", false, 1m),
            Op(crate, ore, "oreFractionDeposit", true, 1.5m),
            Op(crate, ore, "oreQuantumWithdraw", false, 0.000001m),
            Op(crate, ore, "oreSubQuantumDeposit", true, 0.0000001m)
        ];
        // The sub-quantum deposit is the one op expected not to be exact (S2: it is refused or rounds); the rest must be.
        r2AllExact = ops.Take(4).All(o => o["exact"] is true);
        cfg.WriteEvent("w1bR2", null, new Dictionary<string, object?> { ["ops"] = ops, ["firstFourExact"] = r2AllExact });
    }

    /// <summary>The isolated one-block port (I case a, L, S, T) and the K grid: O P X T1 T2 T3 along +X, the leaf L on P's
    /// +Z side. P sits on the surface hit, exactly like the passing S8 follow-up A port.</summary>
    private void Spawn()
    {
        if (!Survey) return;
        var detail = new Dictionary<string, object?>();
        try
        {
            var prefabs = server.TryGet<IGridPrefabProvider>();
            var definitions = Singleton<DefinitionManager>.Instance;
            PrefabDefinition? found = null;
            var cargoFound = definitions is not null && definitions.TryGetDefinition<PrefabDefinition>(Cargo150ServerPrefab, out found!);
            detail["cargoPrefabFound"] = cargoFound;
            detail["gridPrefab"] = prefabs?.GridPrefab?.Guid.ToString("D");
            detail["rayState"] = Volatile.Read(ref rayState);
            detail["rayError"] = rayError;
            detail["surfaceProbes"] = rayRows;
            detail["chosenFrame"] = chosenFrame;
            // The ray results are read only once the physics continuation has finished (rayState 2): after a ray timeout the
            // continuation may still be writing them.
            if (Volatile.Read(ref rayState) != 2 || prefabs?.GridPrefab is null || !cargoFound || found is null || chosenFrame < 0 || kSurface is not { } kHit || isoSurface is not { } isoHit)
            {
                detail["prerequisite"] = false;
                return;
            }
            cargo = found;
            var forward = frameForwards[chosenFrame];
            var x = GridX(forward, frameUp);
            detail["up"] = Text(frameUp);
            detail["forward"] = Text(forward);
            detail["gridX"] = Text(x);
            detail["characterPosition"] = Text(frameCharacter);

            isoGrid = LedgerSpikeNative.SpawnOrientedPort(server, prefabs.GridPrefab, found, isoHit, F(forward), F(frameUp), IsoName);
            detail["isoRequested"] = Text(isoHit);
            detail["isoInScene"] = server.IsEntityInScene(isoGrid);

            // The block's real extent, measured on the one-block port; the K spacing must cover it.
            var measured = MeasuredExtent(isoGrid);
            detail["extentSource"] = measured is null ? "default" : "measured";
            if (measured is { } m) extent = (Vector3I.Min(m.Lo, extent.Lo), Vector3I.Max(m.Hi, extent.Hi));
            detail["extent"] = $"{extent.Lo.X},{extent.Lo.Y},{extent.Lo.Z}..{extent.Hi.X},{extent.Hi.Y},{extent.Hi.Z}";
            var size = extent.Hi - extent.Lo + new Vector3I(1);
            if (size.X > Spacing || size.Y > Spacing || size.Z > Spacing)
            {
                detail["kSkipped"] = "extent larger than the K spacing";
                return;
            }

            // P (cell Spacing,0,0) on the surface hit. The grid position is P's placement cell moved back along +X,
            // nudged along up by at most 0.3 m so no coordinate sits within 0.05 m of a half metre (PortKey refuses those).
            var back = -Spacing * 0.25;
            Vector3D? position = null;
            foreach (var nudge in new[] { 0.0, 0.1, -0.1, 0.2, -0.2, 0.3, -0.3 })
            {
                var candidate = Offset(kHit, x, back, frameUp, nudge);
                if (FarFromHalf(candidate.X) && FarFromHalf(candidate.Y) && FarFromHalf(candidate.Z)) { position = candidate; detail["nudge"] = nudge; break; }
            }
            position ??= Offset(kHit, x, back, frameUp, 0);
            (Vector3I, string)[] blocks =
            [
                (new Vector3I(0, 0, 0), OriginName),
                (new Vector3I(Spacing, 0, 0), PortName),
                (new Vector3I(2 * Spacing, 0, 0), BridgeName),
                (new Vector3I(3 * Spacing, 0, 0), Prefix + "T1"),
                (new Vector3I(4 * Spacing, 0, 0), Prefix + "T2"),
                (new Vector3I(5 * Spacing, 0, 0), Prefix + "T3"),
                (new Vector3I(Spacing, 0, Spacing), LeafName)
            ];
            kGrid = LedgerSpikeNative.SpawnOrientedGrid(server, prefabs.GridPrefab, found, position.Value, F(forward), F(frameUp), KGridName, blocks);
            detail["kRequested"] = Text(position);
            detail["kSurface"] = Text(kHit);
            detail["kInScene"] = server.IsEntityInScene(kGrid);
            detail["kBlocks"] = blocks.Select(b => $"{b.Item2}@{b.Item1.X},{b.Item1.Y},{b.Item1.Z}").ToArray();
        }
        finally { cfg.WriteEvent("w1bSpawn", null, detail); }
    }

    /// <summary>K baseline: find P, record key0 and the grid holding it, and put the 7-steel marker into P.</summary>
    private void Baseline()
    {
        if (!Survey) return;
        var port = LocatePort();
        var steel = Item(SteelPlate);
        var detail = new Dictionary<string, object?> { ["portFound"] = port is not null, ["steelFound"] = steel is not null };
        if (port is { } p && steel is not null)
        {
            key0 = p.Key;
            holderAtBaseline = p.Grid;
            detail["key0"] = key0;
            detail["portCell"] = $"{p.Block.AABB.Min.X},{p.Block.AABB.Min.Y},{p.Block.AABB.Min.Z}";
            detail["gridPosition"] = Text(Position(p.Grid));
            detail["portWorld"] = Text(p.Grid.TryGet<CubeGridComponent>()?.GetWorldTransform(p.Block.AABB.Min).Position);
            detail["portOnKGrid"] = ReferenceEquals(p.Grid, kGrid);
            detail["marker"] = Op(p.Inventory, steel, "marker", true, MarkerSteel);
        }
        if (key0 is null) { editsSkipped = true; editsSkipReason = port is null ? "port not found" : "key0 null (half-metre edge or no position)"; }
        detail["editsSkipped"] = editsSkipped;
        cfg.WriteEvent("w1bKBaseline", null, detail);
    }

    /// <summary>L: what one container does with many units of one definition. Ore up to half the free mass, steel, then
    /// one more ore unit: one stack per definition means no per-stack cap below the mass limit.</summary>
    private void StackOps()
    {
        if (!Survey) return;
        var inventory = PortInventory(isoGrid);
        var ore = Item(IronOre);
        var steel = Item(SteelPlate);
        if (inventory is null || ore is null || steel is null) { cfg.WriteEvent("w1bLOps", "Prerequisite", null); return; }
        var free = (decimal)inventory.Mass.Max - (decimal)inventory.Mass.Current;
        var perUnit = (decimal)ore.MassPerUnit;
        var oreUnits = perUnit > 0 ? Math.Min(1_000_000m, Math.Floor(free / 2 / perUnit)) : 1000m;
        Dictionary<string, object?>[] ops =
        [
            Op(inventory, ore, "oreBulk", true, oreUnits),
            Op(inventory, steel, "steel", true, IsoSteel),
            Op(inventory, ore, "oreOneMore", true, 1m)
        ];
        StackFacts(isoGrid);
        cfg.WriteEvent("w1bLOps", null, new Dictionary<string, object?>
        {
            ["ops"] = ops,
            ["oreUnits"] = oreUnits,
            ["stacksAfter"] = inventory.Items.Length,
            ["oreStacks"] = Stacks(inventory).Count(s => Equals(s["item"], IronOre.ToString("D")))
        });
    }

    /// <summary>K: one block added on P's -Z side through AttachPort, after a read-only overlap check of every K block.</summary>
    private void AddBlockN()
    {
        if (!Survey) return;
        if (editsSkipped || kGrid is null || cargo is null || !server.IsEntityInScene(kGrid)) { cfg.WriteEvent("w1bKEdit", "Skipped", new Dictionary<string, object?> { ["edit"] = "add" }); return; }
        var cell = new Vector3I(Spacing, 0, -Spacing);
        var boxMin = cell + extent.Lo;
        var boxMax = cell + extent.Hi;
        var detail = new Dictionary<string, object?>
        {
            ["edit"] = "add",
            ["cell"] = $"{cell.X},{cell.Y},{cell.Z}",
            ["box"] = $"{boxMin.X},{boxMin.Y},{boxMin.Z}..{boxMax.X},{boxMax.Y},{boxMax.Z}"
        };
        var blocker = FirstOverlap(kGrid, boxMin, boxMax);
        if (blocker is not null)
        {
            detail["skipped"] = "overlap";
            detail["overlapCells"] = blocker;
            cfg.WriteEvent("w1bKEdit", null, detail);
            return;
        }
        LedgerSpikeNative.AttachPort(kGrid, cell, cargo, AddedName);
        detail["attached"] = true;
        cfg.WriteEvent("w1bKEdit", null, detail);
    }

    /// <summary>K: removes one named probe block of the K grid; never a block of another grid, never the last block.</summary>
    private void RemoveNamed(string blockName)
    {
        if (!Survey) return;
        var detail = new Dictionary<string, object?> { ["edit"] = "remove", ["block"] = blockName };
        var cube = kGrid?.TryGet<CubeGridComponent>();
        if (editsSkipped || kGrid is null || cube is null || !server.IsEntityInScene(kGrid) ||
            !string.Equals(kGrid.DebugName, KGridName, StringComparison.Ordinal) || !blockName.StartsWith(Prefix, StringComparison.Ordinal))
        {
            detail["skipped"] = "prerequisite";
            cfg.WriteEvent("w1bKEdit", null, detail);
            return;
        }
        CubeBlockComponent? target = null;
        cube.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
        {
            if (target is null && string.Equals(block.Entity.DebugName, blockName, StringComparison.Ordinal)) target = block;
        }, includeSubgrids: false);
        detail["blocksBefore"] = cube.CubeBlockStorage.CubeBlockCount;
        if (target is null || cube.CubeBlockStorage.CubeBlockCount <= 1)
        {
            detail["skipped"] = target is null ? "not found" : "last block";
            cfg.WriteEvent("w1bKEdit", null, detail);
            return;
        }
        detail["cells"] = Cells(target);
        LedgerSpikeNative.RemoveBlock(cube, target);
        detail["removed"] = true;
        if (blockName == BridgeName) { splitAtMs = wall.ElapsedMilliseconds; splitRequested = true; }
        cfg.WriteEvent("w1bKEdit", null, detail);
    }

    /// <summary>T: moves the local character TeleportBeyondIso m beyond the isolated port (away from K) and TeleportUp m
    /// up, logging the real distances before and after. No presence or separation rule is changed.</summary>
    private void Teleport()
    {
        if (!Survey) return;
        var character = FindLocalCharacter(out var match);
        var detail = new Dictionary<string, object?> { ["characterMatch"] = match, ["rayState"] = Volatile.Read(ref rayState) };
        // As in Spawn: the ray results are read only once the physics continuation has finished (rayState 2), and only
        // toward the port Spawn actually placed.
        if (Volatile.Read(ref rayState) != 2 || isoGrid is null || character is null || Transform(character) is not { } before ||
            isoSurface is not { } iso || chosenFrame < 0)
        {
            cfg.WriteEvent("w1bT", "Prerequisite", detail);
            return;
        }
        var x = GridX(frameForwards[chosenFrame], frameUp);
        var target = Offset(iso, x, -TeleportBeyondIso, frameUp, TeleportUp);
        teleportTarget = target;
        detail["before"] = Text(before.Position);
        detail["target"] = Text(target);
        detail["beforeToIsoMeters"] = Position(isoGrid) is { } i ? Math.Round(Distance(before.Position, i), 3) : null;
        DevCharacterPlacement.Teleport(character, target, before.Orientation);
        teleported = true;
        var after = Position(character);
        detail["after"] = Text(after);
        detail["afterFromTargetMeters"] = after is { } a ? Math.Round(Distance(a, target), 3) : null;
        detail["afterToIsoMeters"] = after is { } b && Position(isoGrid) is { } j ? Math.Round(Distance(b, j), 3) : null;
        cfg.WriteEvent("w1bT", null, detail);
    }

    // ==== END SURVEY WRITES ==========================================================================================

    // ---- completion -------------------------------------------------------------------------------------------------
    private void Complete()
    {
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        timer?.Dispose();
        Release();
        try { Summary(); }
        catch (Exception ex) { cfg.WriteEvent("spikeStepError", ex.GetType().Name, new Dictionary<string, object?> { ["spike"] = "W1b-summary", ["message"] = Trim(ex.Message) }); }
        var splitWatch = splitAtMs < 0 ? 0 : (wall.ElapsedMilliseconds - splitAtMs) / 1000.0;
        try
        {
            cfg.WriteEvent("spikeDone", null, new Dictionary<string, object?>
            {
                ["ticks"] = ticks,
                ["elapsedMs"] = wall.ElapsedMilliseconds,
                ["splitWatchSeconds"] = Math.Round(splitWatch, 1),
                ["splitWatchRequiredSeconds"] = SplitWatchSeconds,
                // Verify has no split to watch.
                ["coversSplitWatch"] = !Survey || splitWatch >= SplitWatchSeconds
            });
        }
        finally { done(); }
    }

    /// <summary>One verdict per case: answered facts, or inconclusive with the reason. Facts, not pass/fail of the game.</summary>
    private void Summary()
    {
        var frames = timeSamples.Select(s => s["frameTimeMs"] as long?).Where(f => f is not null).Select(f => f!.Value).ToArray();
        var r3 = frames.Length >= 3 && frames.Zip(frames.Skip(1)).All(p => p.Second > p.First) && timeSamples.All(s => s["onServerSceneThread"] is true);
        var detail = new Dictionary<string, object?>
        {
            ["mode"] = cfg.Spike,
            ["R1"] = r1CrateFound == true ? "answered" : "inconclusive",
            ["R1crateResolves"] = r1CrateFound,
            ["R2"] = !Survey ? "notRun" : r2AllExact is null ? "inconclusive" : "answered",
            ["R2exact"] = r2AllExact,
            ["R3"] = r3 ? "answered" : "inconclusive",
            ["R3frameTimeAdvances"] = r3
        };
        if (Survey)
        {
            var steps = kSamples.Select(s => (Step: (string)s["step"]!, Ok: s["key0Matches"] is 1 && s["key0ResolvesToPort"] is true && s["key0Steel"] is MarkerSteel && s["key0Static"] is true)).ToArray();
            bool? StepOk(string name) => steps.Any(s => s.Step == name) ? steps.Where(s => s.Step == name).All(s => s.Ok) : null;
            var splitRows = kSamples.Where(s => (string)s["step"]! is "afterSplit" or "splitWatch" or "final").ToArray();
            var splitObserved = splitRows.Any(s => s["portFound"] is true && s["holderIsBaselineGrid"] is false);
            var keyFinal = kSamples.LastOrDefault()?["keyNow"] as string;
            detail["K"] = editsSkipped || key0 is null || !splitRequested ? "inconclusive" : "answered";
            detail["Kreason"] = editsSkipped ? editsSkipReason : key0 is null ? "no key0" : !splitRequested ? "split edit not made" : null;
            detail["Kkey0"] = key0;
            detail["KkeyFinal"] = keyFinal;
            detail["KstableBaseline"] = StepOk("baseline");
            detail["KstableAfterAdd"] = StepOk("afterAdd");
            detail["KstableAfterRemoveLeaf"] = StepOk("afterRemoveLeaf");
            detail["KstableAfterRemoveOrigin"] = StepOk("afterRemoveOrigin");
            detail["KstableAfterSplit"] = splitRows.Length == 0 ? null : splitRows.All(s => s["key0Matches"] is 1 && s["key0ResolvesToPort"] is true && s["key0Steel"] is MarkerSteel && s["key0Static"] is true);
            detail["KsplitMovedPort"] = splitObserved;
            detail["KsplitGrid"] = splitRows.LastOrDefault()?["holderDebugName"];
            var tOk = teleportSamples.Count > 0 && teleportSamples.All(s => s["fromTargetMeters"] is double d && d <= TeleportStayMeters);
            detail["T"] = !teleported ? "inconclusive" : teleportSamples.Count == 0 ? "inconclusive" : "answered";
            detail["Tstays"] = teleported ? tOk : null;
            SignalsSummary(detail);
        }
        else
        {
            detail["K"] = verifyKeyNow is null ? "inconclusive" : "answered";
            detail["KkeyNow"] = verifyKeyNow;
            detail["KmarkerHolders"] = verifyMarkerHolders;
        }
        detail["L"] = stackFacts is { } sf && sf["inventory"] is true ? "answered" : "inconclusive";
        detail["LmaxStacks"] = stackFacts?["maxStacks"];
        detail["LmaxMass"] = stackFacts?["maxMass"];
        detail["LperDefinitionMaxStackMember"] = false;
        detail["LoreId"] = (stackFacts?["ore"] as Dictionary<string, object?>)?["id"];
        detail["LoreResolves"] = stackFacts?["oreResolves"];
        detail["Ia"] = portFactsA?["present"] is true && portFactsA.GetValueOrDefault("reachable") is Dictionary<string, object?> ? "answered" : "inconclusive";
        detail["Ib"] = portFactsB?["present"] is true && portFactsB.GetValueOrDefault("reachable") is Dictionary<string, object?> ? "answered" : "inconclusive";
        detail["Ic"] = portFactsC?["present"] is true && portFactsC.GetValueOrDefault("reachable") is Dictionary<string, object?> ? "answered" : "inconclusive";
        detail["Icreason"] = portFactsC is null ? "no grid with HasConnectedSystems in range of the world survey" : null;
        detail["Id"] = lootContainers > 0 ? "answered" : "inconclusive";
        detail["IdLootContainers"] = lootContainers;
        detail["P"] = presence?["characterFound"] is true && (presence["characterMatch"] as string) == "localIdentity" ? "answered" : "inconclusive";
        detail["Pseated"] = presence?["seated"];
        cfg.WriteEvent("w1bSummary", null, detail);

        void SignalsSummary(Dictionary<string, object?> d)
        {
            (string Source, long AtMs, bool? SceneThread)[] copy;
            (string Label, long AtMs)[] writes;
            lock (signals) { copy = signals.ToArray(); writes = ourWrites.ToArray(); }
            // A signal more than 1 s after every one of our writes is a change we did not make.
            var foreign = copy.Count(s => !writes.Any(w => s.AtMs >= w.AtMs && s.AtMs - w.AtMs <= 1000));
            d["S"] = doubleReadEqual is null ? "inconclusive" : "answered";
            d["SdoubleReadEqual"] = doubleReadEqual;
            d["Ssignals"] = copy.Length;
            d["SforeignSignals"] = foreign;
            d["SsignalsOnSceneThread"] = copy.Count(s => s.SceneThread == true);
        }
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
        ReleaseOnScene();
        cfg.WriteEvent(phase, error, new Dictionary<string, object?> { ["ticks"] = ticks });
    }

    /// <summary>Server scene thread: unsubscribes the port signal and drops every engine reference the probe holds, so
    /// nothing outlives the probe (a destroyed grid's pooled entity can still look in scene).</summary>
    private void Release()
    {
        lock (gate)
        {
            UnsubscribeSignals();
            isoEntitySubscribed = null;
            kGrid = null;
            isoGrid = null;
            holderAtBaseline = null;
        }
    }

    /// <summary>Release on the server scene thread: directly when already there, else through the engine queue and the
    /// scene (the same route as Queue). Finish can run off the scene thread (a timer or queue failure).</summary>
    private void ReleaseOnScene()
    {
        if (server.Scene.IsCurrentThreadDCS()) { Release(); return; }
        try
        {
            if (!VRageCore.HasValue) return;
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                try { server.Scene.MoveToDCS().OnCompleted(() => { try { Release(); } catch (Exception) { } }); }
                catch (Exception) { /* the session is ending: nothing is left to unsubscribe from */ }
            });
        }
        catch (Exception) { /* the session is ending: nothing is left to unsubscribe from */ }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        timer?.Dispose();
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------
    private Entity? FindNamedGrid(string name)
    {
        var seen = 0;
        foreach (Entity grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++seen > MaxGrids) break;
            if (string.Equals(grid.DebugName, name, StringComparison.Ordinal)) return grid;
        }
        return null;
    }

    private static InventoryComponent? PortInventory(Entity? grid)
    {
        var cube = grid?.TryGet<CubeGridComponent>();
        if (cube is null) return null;
        InventoryComponent? found = null;
        cube.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
        {
            if (found is not null) return;
            foreach (var component in block.Entity.Components)
                if (component is InventoryComponent inventory) { found = inventory; return; }
        }, includeSubgrids: false);
        return found;
    }

    private static (Vector3I Lo, Vector3I Hi)? MeasuredExtent(Entity? port)
    {
        if (port is null) return null;
        (Vector3I, Vector3I)? box = null;
        var count = 0;
        port.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
        {
            count++;
            box = (block.AABB.Min, block.AABB.Max);
        }, includeSubgrids: false);
        return count == 1 ? box : null;
    }

    /// <summary>Read only: the cells of the first block of the grid whose box shares a cell with [min, max] (inclusive,
    /// like CubeBlockComponent.AABB), or null when every cell of the box is free.</summary>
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

    private static string GridCells(Entity grid)
    {
        var cells = new List<string>();
        grid.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
        {
            if (cells.Count < MaxRows) cells.Add((block.Entity.DebugName ?? "?") + "@" + Cells(block));
        }, includeSubgrids: false);
        return string.Join(";", cells);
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

    private static bool FarFromHalf(double value)
    {
        var fraction = Math.Abs(value - Math.Floor(value));
        return Math.Abs(fraction - 0.5) >= 0.05;
    }

    private static ItemDefinition? Item(Guid id)
    {
        var definitions = Singleton<DefinitionManager>.Instance;
        return definitions is not null && definitions.TryGetDefinition<ItemDefinition>(id, out var item) ? item : null;
    }

    private static Dictionary<string, object?>[] OreCandidates()
    {
        var definitions = Singleton<DefinitionManager>.Instance;
        if (definitions is null) return [];
        return definitions.GetDefinitionsOfType<ItemDefinition>()
            .Where(d => d.DebugNameShort is { } n && new string(n.Where(char.IsLetter).ToArray()).Contains("ironore", StringComparison.OrdinalIgnoreCase))
            .Take(16)
            .Select(d => new Dictionary<string, object?> { ["id"] = d.Guid.ToString("D"), ["name"] = d.DebugNameShort })
            .ToArray();
    }

    private static Dictionary<string, object?>? Traits(ItemDefinition? item) => item is null ? null : new Dictionary<string, object?>
    {
        ["id"] = item.Guid.ToString("D"),
        ["flags"] = item.Flags.ToString(),
        ["stackable"] = item.IsStackable,
        ["divisible"] = item.IsDivisible,
        ["massPerUnit"] = (decimal)item.MassPerUnit
    };

    private static Dictionary<string, object?>[] Stacks(InventoryComponent inventory) => inventory.Items.ToArray().Take(MaxRows)
        .Select(s => new Dictionary<string, object?> { ["item"] = s.Definition.Guid.ToString("D"), ["amount"] = (decimal)s.Amount }).ToArray();

    private static decimal Total(InventoryComponent inventory)
    {
        var total = 0m;
        foreach (var stack in inventory.Items) total += (decimal)stack.Amount;
        return total;
    }

    private static string Snapshot(InventoryComponent inventory) =>
        string.Join(";", Stacks(inventory).Select(s => $"{s["item"]}={s["amount"]}")) + "|" + ((decimal)inventory.Mass.Current).ToString(CultureInfo.InvariantCulture);

    private static WorldTransform? Transform(Entity? entity)
    {
        if (entity is null) return null;
        foreach (var component in entity.Components)
            if (component is WorldTransformComponent transform) return transform.WorldTransform;
        return null;
    }

    private static Vector3D? Position(Entity? entity) => Transform(entity)?.Position;

    /// <summary>World position of a container's block at its AABB.Min cell (the cell PortKey uses). Block entities carry
    /// no world transform (W1 S4), so this is the only source.</summary>
    private static Vector3D? BlockWorld(InventoryComponent? inventory) =>
        inventory?.Entity.TryGet<CubeBlockComponent>() is { } block ? block.Grid?.GetWorldTransform(block.AABB.Min).Position : null;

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
