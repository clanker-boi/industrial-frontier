using System.Diagnostics;
using System.Globalization;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Simulation.GameSystems.GridPrefabs;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.FloatingObjects;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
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

// DEV/TEST ONLY (R02 spawned-port spike, docs/integration/R02-SPAWNED-PORT-SPIKE.md). Test-only ledger driver, never
// shipped, never linked into the contract tests, never in a default case set. Can the mod place the player's trade crate
// itself? SpawnSurvey (a fresh, disposable SurvivalNOFTUE world) places one-crate static grids on the terrain near the
// character and then does to them what a player could do:
//   Main     owned by the local player, 25 iron ore inside, otherwise left alone;
//   Buried   the control, 2 m under Main's spot: must turn dynamic, which proves the engine's anchor test ran;
//   Link     a conveyor piece is attached and removed again, then a second crate;
//   Grind    ground down by the call the grinder makes, first by half and then to nothing, with ore inside;
//   OverlapA and OverlapB   two crates sharing half their space, spawned without naming an owner.
// SpawnVerify loads that save (or a copy) and only reads. Every reading carries the product's own answer for the crate
// (IExchangePortProvider: Isolated, Shared or Unknown). It changes no world setting. No Harmony, no patching, no reflection.
internal sealed class LedgerSpawnProbe(LedgerDriverConfig cfg, Session server, Action done) : ILedgerUiProbe
{
    internal const string Prefix = "IF-R02-";
    private const string Main = "Main", Buried = "Buried", Link = "Link", Grind = "Grind", OverlapA = "OverlapA", OverlapB = "OverlapB";
    private const string AttachedName = Prefix + "Attached";
    private static readonly Guid Cargo150ServerPrefab = new("a17bf3a3-8ffc-4543-925e-3c59ffb18c1b");
    private static readonly Guid ConveyorShort150ServerPrefab = new("c523b30b-01e2-4519-9170-b2b894ca5027");
    private const decimal Ore = 25;
    private const double BuriedDepth = 2.0;
    private const double OverlapMeters = 0.75;
    private const double SiteSpacing = 6;
    private const double RayAbove = 12;
    private const double RayLength = 34;
    private const double SettleMeters = 0.05;
    private const int SettleTicks = 3;
    private const int RayWaitTicks = 3;
    private const int MaxGrids = 512;
    private const double DebrisMeters = 10;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan MinSettle = TimeSpan.FromSeconds(10);
    // The engine's one-shot anchor test after a grid enters the scene, worst case (see LedgerAnchorProbe), plus a margin.
    internal const int AnchorTestWorstSeconds = 5 + 29 + 5;
    internal const int AnchorTestMarginSeconds = 15;
    // Ticks (2 s) after the first spawn. ActTick is also past the product's 60 s settle window.
    internal const int ActTick = 36;
    internal const int OverlapTick = 60;
    internal const int WindowTicks = 36;
    private const int SurveyTicks = OverlapTick + WindowTicks;

    private readonly Stopwatch wall = new();
    private readonly object gate = new();
    private readonly IExchangePortProvider provider = LifecyclePlugin.DevExchangeProvider;
    private readonly Dictionary<string, Vector3D> spawned = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Vector3D> first = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> keys = new(StringComparer.Ordinal);
    private List<Vector3D> sites = [];
    private List<Dictionary<string, object?>> rayRows = [];
    private string? rayError;
    private int rayState; // 0 not requested, 1 requested, 2 done
    private int rayRequestTick;
    private (double X, double Y, double Z) up = (0, 1, 0);
    private (double X, double Y, double Z) forward = (1, 0, 0);
    private Vector3D origin;
    private Vector3D? lastCharacter;
    private int stableTicks;
    private int conveyorTry;
    private bool conveyorLinked;
    private Timer? timer;
    private int disposed, queued, finished, ticks;
    private int readyTick = -1;
    private long lastSpawnMs = -1;

    private bool Survey => cfg.Spike == LedgerDriverConfig.SpikeSpawnSurvey;

    public void Start()
    {
        cfg.WriteEvent("spikeStart", null, new Dictionary<string, object?> { ["mode"] = cfg.Spike });
        wall.Start();
        timer = new Timer(_ => Queue(), null, Interval, Interval);
    }

    private void Queue()
    {
        if (Volatile.Read(ref disposed) != 0 || Volatile.Read(ref finished) != 0 || Interlocked.CompareExchange(ref queued, 1, 0) != 0) return;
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
        if (readyTick < 0) { Ready(); return; }
        var since = ticks - readyTick;
        if (Survey) Script(since);
        // The odd ticks around the scripted actions catch the first state after each one.
        if (since % 4 == 0 || (Survey && since >= ActTick && since <= OverlapTick + 2)) Step("sample", () => Sample(since));
        if (since >= (Survey ? SurveyTicks : WindowTicks)) Complete();
    }

    private void Ready()
    {
        var character = FindCharacter();
        var timedOut = wall.Elapsed > ReadyTimeout;
        if (Survey)
        {
            var at = Position(character);
            stableTicks = at is { } p && lastCharacter is { } last && Distance(last, p) < SettleMeters ? stableTicks + 1 : 0;
            lastCharacter = at;
            if (!timedOut && (character is null || stableTicks < SettleTicks || wall.Elapsed < MinSettle)) return;
            if (Volatile.Read(ref rayState) == 0 && Frame(character)) { RequestRays(); return; }
            if (Volatile.Read(ref rayState) == 1 && ticks - rayRequestTick < RayWaitTicks) return;
        }
        else if (!timedOut && (character is null || FindGrids().Count == 0)) return;
        readyTick = ticks;
        lastSpawnMs = wall.ElapsedMilliseconds;
        cfg.WriteEvent("spikeReady", null, new Dictionary<string, object?>
        {
            ["elapsedMs"] = wall.ElapsedMilliseconds, ["characterFound"] = character is not null, ["timedOut"] = timedOut,
            ["gridsFound"] = FindGrids().Count, ["sites"] = sites.Count, ["rays"] = rayRows, ["rayError"] = rayError
        });
        if (Survey) Step("spawn", Spawn);
        Step("sample", () => Sample(0));
    }

    private bool Frame(Entity? character)
    {
        if (Transform(character) is not { } t) return false;
        up = Unit(t.Orientation.GetUp());
        var flat = Reject(t.Orientation.GetForward(), up);
        if (Length(flat) < 1e-3) flat = Reject(Math.Abs(up.X) < 0.9 ? new Vector3(1, 0, 0) : new Vector3(0, 0, 1), up);
        forward = Unit(flat);
        origin = t.Position;
        return true;
    }

    private void RequestRays()
    {
        rayRequestTick = ticks;
        Volatile.Write(ref rayState, 1);
        var physics = server.TryGet<IPhysics>();
        if (physics is null) { rayError = "NoPhysics"; Volatile.Write(ref rayState, 2); return; }
        // Physics queries run in the physics DCS; the results are published before rayState 2 and only read after it.
        server.Scene.MoveToDCS<global::Keen.Game2.Simulation.Physics>().OnCompleted(() =>
        {
            try { if (Volatile.Read(ref finished) == 0 && Volatile.Read(ref disposed) == 0) CastRays(physics); }
            catch (Exception ex) { rayError = ex.GetType().Name + ": " + Trim(ex.Message); }
            finally { Volatile.Write(ref rayState, 2); }
        });
    }

    /// <summary>Physics DCS. Rings of downward rays around the character; a site is a closest hit on terrain, SiteSpacing from
    /// every other site.</summary>
    private void CastRays(IPhysics physics)
    {
        var right = Unit(Cross(forward, up));
        var found = new List<Vector3D>();
        var rows = new List<Dictionary<string, object?>>();
        foreach (var (radius, turn) in new[] { (8.0, 0.0), (15.0, 22.5), (22.0, 0.0) })
            for (var i = 0; i < 8; i++)
            {
                var angle = (i * 45 + turn) * Math.PI / 180;
                var top = Offset(Offset(origin, forward, radius * Math.Cos(angle), right, radius * Math.Sin(angle)), up, RayAbove, up, 0);
                using Buffer<SweepQueryHit> hits = default;
                var args = new RayCastArgs { Position = top, Direction = F(Scale(up, -1)) * (float)RayLength };
                physics.CastRay(hits, in args, CollisionPreset.Closest);
                var row = new Dictionary<string, object?> { ["radius"] = radius, ["degrees"] = i * 45 + turn, ["hit"] = hits.Count > 0 };
                if (hits.Count > 0)
                {
                    var hit = hits[0];
                    var voxel = VoxelStorageComponentBase.IsEntityVoxel(Entity.TryGetFromDataEntity((server.Scene, hit.Body)));
                    row["voxel"] = voxel;
                    row["normalDotUp"] = Math.Round(hit.Normal.X * up.X + hit.Normal.Y * up.Y + hit.Normal.Z * up.Z, 3);
                    if (voxel && found.All(s => Distance(s, hit.Position) >= SiteSpacing)) found.Add(hit.Position);
                }
                rows.Add(row);
            }
        rayRows = rows;
        sites = found;
    }

    // ---- SPAWN WRITES: every world write of this probe, each behind the Survey guard ----------------------------------
    private void Spawn()
    {
        if (!Survey) return;
        var owner = LocalIdentity();
        if (sites.Count < 4 || owner is null)
        {
            Finish("spikeFailed", owner is null ? "NoLocalIdentity" : "TooFewTerrainSites");
            return;
        }
        SpawnCrate(Main, sites[0], owner);
        SpawnCrate(Buried, Offset(sites[0], up, -BuriedDepth, up, 0), owner);
        SpawnCrate(Link, sites[1], owner);
        SpawnCrate(Grind, sites[2], owner);
        foreach (var name in new[] { Main, Grind })
        {
            var inventory = Block(name) is { } block ? FirstInventory(block.Entity) : null;
            var item = OreDefinition();
            cfg.WriteEvent("spawnDeposit", null, new Dictionary<string, object?>
            {
                ["name"] = name,
                ["deposited"] = inventory is null || item is null ? null : LedgerSpikeNative.Deposit(inventory, item, Ore)
            });
        }
    }

    private void SpawnCrate(string name, Vector3D position, IdentityId? owner)
    {
        if (!Survey) return;
        var at = Nudge(position);
        var detail = new Dictionary<string, object?> { ["name"] = name, ["requested"] = Text(at), ["ownerGiven"] = owner is not null };
        try
        {
            var prefabs = server.TryGet<IGridPrefabProvider>();
            var cargo = Prefab(Cargo150ServerPrefab);
            detail["prefabs"] = prefabs?.GridPrefab is not null && cargo is not null;
            if (prefabs?.GridPrefab is null || cargo is null) return;
            var watch = Stopwatch.StartNew();
            var grid = LedgerSpikeNative.SpawnBlocks(server, prefabs.GridPrefab, at, F(forward), F(up), Prefix + name, BodyArgs.Motion.Static,
                [new LedgerSpikeNative.SpawnBlock(Vector3I.Zero, cargo, Prefix + name + "-Crate")], owner);
            detail["spawnMs"] = Math.Round(watch.Elapsed.TotalMilliseconds, 2);
            detail["inScene"] = server.IsEntityInScene(grid);
            spawned[name] = at;
            lastSpawnMs = wall.ElapsedMilliseconds;
        }
        catch (Exception ex) { detail["error"] = ex.GetType().Name; detail["message"] = Trim(ex.Message); }
        finally { cfg.WriteEvent("spawnCrate", null, detail); }
    }

    /// <summary>What a player could do to the crates, one action per tick, each followed by a sample on the next ticks.</summary>
    private void Script(int since)
    {
        if (!Survey) return;
        switch (since)
        {
            case ActTick: GrindDown(-0.5f); break;
            case ActTick + 2: GrindDown(-1f); break;
            // Up to three orientations of the conveyor piece: a piece whose openings miss the crate's does not connect.
            case ActTick + 4 or ActTick + 7 or ActTick + 10: if (!conveyorLinked) Attach(ConveyorShort150ServerPrefab, conveyorTry++); break;
            case ActTick + 6 or ActTick + 9 or ActTick + 12: conveyorLinked |= Observe(Link).Writers == nameof(PortWriters.Shared); Detach(); break;
            case ActTick + 15: Attach(Cargo150ServerPrefab, 0); break;
            case ActTick + 18: Detach(); break;
            case OverlapTick:
                SpawnCrate(OverlapA, sites[3], null);
                SpawnCrate(OverlapB, Offset(sites[3], forward, OverlapMeters, up, 0), null);
                break;
        }
    }

    private void GrindDown(float change) => Step("grind", () =>
    {
        if (!Survey || Block(Grind) is not { } block) return;
        var before = Debris(spawned[Grind]);
        var result = LedgerSpikeNative.Grind(block, change);
        cfg.WriteEvent("spawnGrind", null, new Dictionary<string, object?> { ["change"] = change, ["result"] = result, ["debrisBefore"] = before });
    });

    /// <summary>Attaches one block to the Link crate where DevShipLayout finds a free, mountable face; AddBlockToGrid itself
    /// checks nothing.</summary>
    private void Attach(Guid prefabId, int orientation) => Step("attach", () =>
    {
        if (!Survey) return;
        var detail = new Dictionary<string, object?> { ["block"] = prefabId == Cargo150ServerPrefab ? "crate" : "conveyor", ["orientation"] = orientation };
        var grid = FindGrids().GetValueOrDefault(Link);
        if (grid is not null && Blocks(grid).Count == 1 && Prefab(Cargo150ServerPrefab) is { } cargo && Prefab(prefabId) is { } prefab)
        {
            var turn = orientation switch
            {
                1 => new IntegerOrientation(Base6Directions.Direction.Right, Base6Directions.Direction.Up),
                2 => new IntegerOrientation(Base6Directions.Direction.Up, Base6Directions.Direction.Backward),
                _ => IntegerOrientation.Identity
            };
            var plan = DevShipLayout.Plan([new("crate", cargo, IntegerOrientation.Identity, null, default),
                new(AttachedName, prefab, turn, "crate", Base6Directions.Direction.Right)], detail, "plan");
            if (plan is not null)
            {
                LedgerSpikeNative.AttachPort(grid, plan[1].Cell, prefab, AttachedName, turn);
                detail["attached"] = true;
            }
        }
        cfg.WriteEvent("spawnAttach", null, detail);
    });

    private void Detach() => Step("detach", () =>
    {
        if (!Survey || FindGrids().GetValueOrDefault(Link) is not { } grid) return;
        var blocks = Blocks(grid);
        // Never the crate itself, and never a grid's last block.
        if (blocks.Count < 2 || blocks.Find(b => b.Entity.DebugName == AttachedName) is not { } added || added.Grid is not { } owner) return;
        LedgerSpikeNative.RemoveBlock(owner, added);
        cfg.WriteEvent("spawnDetach", null);
    });
    // ---- END SPAWN WRITES ---------------------------------------------------------------------------------------------

    private void Sample(int since)
    {
        var grids = FindGrids();
        var rows = new List<Dictionary<string, object?>>();
        foreach (var name in new[] { Main, Buried, Link, Grind, OverlapA, OverlapB })
        {
            var row = new Dictionary<string, object?> { ["name"] = name, ["found"] = grids.ContainsKey(name) };
            rows.Add(row);
            if (grids.TryGetValue(name, out var grid))
            {
                var motion = grid.TryGet<GridPhysicsComponent>()?.GridMotionType;
                var at = Position(grid);
                if (at is { } p) first.TryAdd(name, p);
                row["static"] = motion is null ? null : motion == BodyArgs.Motion.Static;
                row["position"] = Text(at);
                row["driftMeters"] = at is { } now ? Math.Round(Distance(spawned.TryGetValue(name, out var start) ? start : first[name], now), 3) : null;
                row["blocks"] = Blocks(grid).Count;
                var owner = grid.TryGetOwner();
                row["owner"] = owner is not { } o ? "none" : LocalIdentity() is { } local && o.Equals(local) ? "localPlayer" : "other";
                if (Block(name) is { } block)
                {
                    row["buildProgress"] = Math.Round(block.BuildProgress, 3);
                    row["ore"] = FirstInventory(block.Entity) is { } inventory && OreDefinition() is { } ore ? (decimal)inventory.CountItem(ore) : null;
                    if (KeyOf(block) is { } key) keys[name] = key;
                }
            }
            // Also for a crate that is gone: the product's answer for the key it had.
            if (keys.TryGetValue(name, out var known))
            {
                var read = Observe(name);
                row["key"] = known;
                row["writers"] = read.Writers;
                row["failure"] = read.Failure;
            }
            if (name == Grind && spawned.TryGetValue(name, out var site)) row["debris"] = Debris(site);
        }
        cfg.WriteEvent("spawnSample", null, new Dictionary<string, object?> { ["since"] = since, ["elapsedMs"] = wall.ElapsedMilliseconds, ["crates"] = rows });
    }

    /// <summary>One provider read, as the product's host makes it.</summary>
    private (string? Writers, string? Failure) Observe(string name)
    {
        var item = provider.CommodityDefinitionId(server);
        if (item is null || !keys.TryGetValue(name, out var key)) return (null, "noKeyOrItem");
        if (provider.PortFor(server, key) is not { } port) return (null, "notResolved");
        var read = port.Observe(key, item);
        return (read.Observation?.Writers.ToString(), read.Failure);
    }

    /// <summary>Loose items lying within DebrisMeters: what a destroyed crate would have dropped.</summary>
    private int Debris(Vector3D around)
    {
        var count = 0;
        foreach (Entity entity in server.GetEntitiesOfType<FloatingObjectComponent>())
            if (Position(entity) is { } p && Distance(p, around) <= DebrisMeters) count++;
        return count;
    }

    private Dictionary<string, Entity> FindGrids()
    {
        var found = new Dictionary<string, Entity>(StringComparer.Ordinal);
        var seen = 0;
        foreach (Entity grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++seen > MaxGrids) break;
            if (grid.DebugName is { } name && name.StartsWith(Prefix, StringComparison.Ordinal)) found.TryAdd(name[Prefix.Length..], grid);
        }
        return found;
    }

    private static List<CubeBlockComponent> Blocks(Entity grid)
    {
        var blocks = new List<CubeBlockComponent>();
        grid.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<CubeBlockComponent>(blocks.Add, includeSubgrids: false);
        return blocks;
    }

    /// <summary>The crate this probe spawned (never the block attached to it).</summary>
    private CubeBlockComponent? Block(string name) =>
        FindGrids().TryGetValue(name, out var grid) ? Blocks(grid).Find(b => b.Entity.DebugName != AttachedName) : null;

    private Entity? FindCharacter()
    {
        Entity? any = null;
        foreach (Entity entity in server.GetEntitiesOfType<CharacterComponent>())
        {
            if (entity.TryGetOwner() is not null) return entity;
            any ??= entity;
        }
        return any;
    }

    private IdentityId? LocalIdentity() =>
        (server.TryGet<IdentitiesSessionComponent>() ?? server.SessionComponents.TryGet<IdentitiesSessionComponent>())?.LocalIdentity;

    private static PrefabDefinition? Prefab(Guid id) =>
        Singleton<DefinitionManager>.Instance is { } d && d.TryGetDefinition<PrefabDefinition>(id, out var prefab) ? prefab : null;

    private static ItemDefinition? OreDefinition() =>
        Singleton<DefinitionManager>.Instance is { } d && d.TryGetDefinition<ItemDefinition>(LedgerSpikeProbe.IronOre, out var item) ? item : null;

    private static InventoryComponent? FirstInventory(Entity entity)
    {
        foreach (var component in entity.Components)
            if (component is InventoryComponent inventory) return inventory;
        return null;
    }

    private static string? KeyOf(CubeBlockComponent block)
    {
        if (block.Grid is not { } grid || Position(grid.Entity) is not { } g || FirstInventory(block.Entity) is null) return null;
        var min = block.AABB.Min;
        return PortKey.TryFormat(g.X, g.Y, g.Z, min.X, min.Y, min.Z, block.Definition.Guid, 0);
    }

    /// <summary>A port key holds rounded coordinates, so a spot on a half metre could round either way after a reload.</summary>
    private Vector3D Nudge(Vector3D position)
    {
        static bool Clear(double v) => Math.Abs(v - Math.Floor(v) - 0.5) > 0.05;
        foreach (var nudge in new[] { 0.0, 0.1, -0.1, 0.2, -0.2, 0.3, -0.3 })
        {
            var candidate = Offset(position, up, nudge, up, 0);
            if (Clear(candidate.X) && Clear(candidate.Y) && Clear(candidate.Z)) return candidate;
        }
        return position;
    }

    private void Step(string step, Action run)
    {
        try { run(); }
        catch (Exception ex)
        {
            cfg.WriteEvent("spikeStepError", ex.GetType().Name, new Dictionary<string, object?> { ["spike"] = "R02", ["step"] = step, ["message"] = Trim(ex.Message) });
        }
    }

    private void Complete()
    {
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        timer?.Dispose();
        var window = (wall.ElapsedMilliseconds - lastSpawnMs) / 1000.0;
        try
        {
            cfg.WriteEvent("spikeDone", null, new Dictionary<string, object?>
            {
                ["elapsedMs"] = wall.ElapsedMilliseconds,
                ["anchorWindowSeconds"] = Math.Round(window, 1),
                ["coversAnchorTest"] = window >= AnchorTestWorstSeconds + AnchorTestMarginSeconds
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

    // ---- helpers ------------------------------------------------------------------------------------------------------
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
        var length = Length(v);
        return length < 1e-9 ? (0, 1, 0) : (v.X / length, v.Y / length, v.Z / length);
    }

    private static (double X, double Y, double Z) Reject(Vector3 v, (double X, double Y, double Z) unit)
    {
        var dot = v.X * unit.X + v.Y * unit.Y + v.Z * unit.Z;
        return (v.X - dot * unit.X, v.Y - dot * unit.Y, v.Z - dot * unit.Z);
    }

    private static Vector3D Offset(Vector3D from, (double X, double Y, double Z) a, double am, (double X, double Y, double Z) b, double bm) =>
        new(from.X + a.X * am + b.X * bm, from.Y + a.Y * am + b.Y * bm, from.Z + a.Z * am + b.Z * bm);

    private static double Length((double X, double Y, double Z) v) => Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

    private static (double X, double Y, double Z) Cross((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
        (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    private static (double X, double Y, double Z) Scale((double X, double Y, double Z) v, double by) => (v.X * by, v.Y * by, v.Z * by);

    private static Vector3 F((double X, double Y, double Z) v) => new((float)v.X, (float)v.Y, (float)v.Z);

    private static double Distance(Vector3D a, Vector3D b) => Length((a.X - b.X, a.Y - b.Y, a.Z - b.Z));

    private static string Trim(string? text) => text is null ? "" : text.Length <= 200 ? text : text[..200];

    private static string? Text(Vector3D? v) => v is not { } p ? null : string.Create(CultureInfo.InvariantCulture, $"{p.X:F3},{p.Y:F3},{p.Z:F3}");
}
