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
using Keen.VRage.Physics.Data;

namespace IndustrialFrontier.SE2.LedgerDriver;

// DEV/TEST ONLY (R01 S8 follow-up, docs/integration/R01-SPIKES.md). Test-only ledger driver, never shipped, never
// linked into the contract tests. The engine converts a small static grid with no voxel support to dynamic
// (ConvertGridToDynamicWhenNotAnchoredComponent). This probe spawns one-block static ports placed INTO the terrain
// beside the player character, rotated to the character's up axis, plus one floating control, and watches which stay
// static through save, reload and a copied save. It changes no world setting: the engine's world-wide
// StaticGridsOverridesComponent.GridsNeedSupport (a debug override marked for removal) is only read. The only
// writes are the spawns, through LedgerSpikeNative, in AnchorSurvey mode on a fresh SurvivalNOFTUE world.
// No Harmony, no patching, no reflection.

/// <summary>
/// Every 2 s it queues ONE server-scene continuation (engine UpdateQueue, then Scene.MoveToDCS), like
/// LedgerSpikeProbe. AnchorSurvey spawns the variants once the character has streamed in, samples them for about
/// 44 s, reports spikeDone and requests the run-bound save. AnchorVerify samples the saved ports for about 30 s.
/// </summary>
internal sealed class LedgerAnchorProbe(LedgerDriverConfig cfg, Session server, Action done) : ILedgerUiProbe
{
    internal const string Prefix = "IF-S8-";
    private static readonly Guid Cargo150ServerPrefab = new("a17bf3a3-8ffc-4543-925e-3c59ffb18c1b");
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(90);
    private const double Horizontal = 8;
    // Spawn only once the character has stopped settling, so nearby voxels have streamed in (review finding).
    private static readonly TimeSpan MinSettle = TimeSpan.FromSeconds(10);
    private const double SettleMeters = 0.05;
    private const int SettleTicks = 3;

    // Name, metres along the horizontal direction, metres along up (negative = into the ground), direction index.
    private static readonly (string Name, double Up, int Direction)[] Variants =
    [
        ("Sink025", -0.25, 0),
        ("Sink100", -1.0, 1),
        ("Sink200", -2.0, 2),
        ("Float30", 30, 3)
    ];

    private readonly Stopwatch wall = new();
    private readonly object gate = new();
    private readonly Dictionary<string, Vector3D> spawned = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Vector3D> firstSample = new(StringComparer.Ordinal);
    private Vector3D? lastCharacter;
    private int stableTicks;
    private Timer? timer;
    private int disposed;
    private int queued;
    private int finished;
    private int ticks;
    private int readyTick = -1;

    private bool Survey => cfg.Spike == LedgerDriverConfig.SpikeAnchorSurvey;
    // The engine's anchor test first runs 5 to 34 s after a grid appears, then every 5 s: sample past that.
    private int WindowTicks => Survey ? 30 : 22;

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
            var ports = Survey ? 0 : FindPorts().Count;
            if (Survey) TrackSettle(character);
            var settled = character is not null && stableTicks >= SettleTicks && wall.Elapsed >= MinSettle;
            if (!timedOut && (Survey ? !settled : ports == 0)) return; // still streaming in
            readyTick = ticks;
            cfg.WriteEvent("spikeReady", null, new Dictionary<string, object?>
            {
                ["ticks"] = ticks,
                ["elapsedMs"] = wall.ElapsedMilliseconds,
                ["characterFound"] = character is not null,
                ["portsFound"] = ports,
                ["settled"] = Survey ? settled : null,
                ["stableTicks"] = Survey ? stableTicks : null,
                ["timedOut"] = timedOut
            });
            if (Survey) Step("spawn", () => Spawn(character));
            Step("sample", Sample);
            return;
        }
        var since = ticks - readyTick;
        if (since < WindowTicks && (since is 1 or 4 or 8 || (!Survey && since == 5) || (since >= 10 && since % 2 == 0))) Step("sample", Sample);
        if (since >= WindowTicks)
        {
            Step("sample", Sample);
            Complete();
        }
    }

    private void Spawn(Entity? character)
    {
        var detail = new Dictionary<string, object?>();
        // World-wide engine override, read only (null when absent: every static grid then needs voxel support).
        var overrides = server.TryGet<StaticGridsOverridesComponent>() ?? server.SessionComponents.TryGet<StaticGridsOverridesComponent>();
        detail["overridesPresent"] = overrides is not null;
        detail["gridsNeedSupport"] = overrides?.GridsNeedSupport;
        var prefabs = server.TryGet<IGridPrefabProvider>();
        PrefabDefinition? cargo = null;
        var definitions = Singleton<DefinitionManager>.Instance;
        var cargoFound = definitions is not null && definitions.TryGetDefinition<PrefabDefinition>(Cargo150ServerPrefab, out cargo!);
        var transform = Transform(character);
        detail["characterFound"] = character is not null;
        detail["gridPrefab"] = prefabs?.GridPrefab?.Guid.ToString("D");
        detail["cargoPrefabFound"] = cargoFound;
        if (transform is not { } t || prefabs?.GridPrefab is null || !cargoFound || cargo is null)
        {
            cfg.WriteEvent("spikeAnchorSpawn", "Prerequisite", detail);
            return;
        }
        // Local frame from the character: up from its orientation, forward made perpendicular to up.
        var up = Unit(t.Orientation.GetUp());
        var rejected = Reject(t.Orientation.GetForward(), up);
        if (Length(rejected) < 1e-3) rejected = Reject(Math.Abs(up.X) < 0.9 ? new Vector3(1, 0, 0) : new Vector3(0, 0, 1), up);
        var forward = Unit(rejected);
        var right = Unit(Cross(forward, up));
        (double X, double Y, double Z)[] directions = [forward, Neg(forward), right, Neg(right)];
        var c = t.Position;
        detail["characterPosition"] = Text(c);
        detail["up"] = Text(up);
        detail["forward"] = Text(forward);
        var results = new List<Dictionary<string, object?>>();
        foreach (var (name, alongUp, direction) in Variants)
        {
            var h = directions[direction];
            var position = new Vector3D(c.X + h.X * Horizontal + up.X * alongUp, c.Y + h.Y * Horizontal + up.Y * alongUp,
                c.Z + h.Z * Horizontal + up.Z * alongUp);
            var result = new Dictionary<string, object?> { ["name"] = Prefix + name, ["alongUp"] = alongUp, ["requested"] = Text(position) };
            try
            {
                var grid = LedgerSpikeNative.SpawnOrientedPort(server, prefabs.GridPrefab, cargo, position, F(forward), F(up), Prefix + name);
                spawned[Prefix + name] = position;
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
        cfg.WriteEvent("spikeAnchorSpawn", null, detail);
    }

    private void Sample()
    {
        var ports = FindPorts();
        var rows = new List<Dictionary<string, object?>>();
        foreach (var (name, grid) in ports.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var cube = grid.TryGet<CubeGridComponent>();
            var motion = grid.TryGet<GridPhysicsComponent>()?.GridMotionType;
            var position = Position(grid);
            var row = new Dictionary<string, object?>
            {
                ["name"] = name,
                ["motion"] = motion?.ToString(),
                ["static"] = motion == BodyArgs.Motion.Static,
                ["position"] = Text(position),
                ["fromSpawnMeters"] = spawned.TryGetValue(name, out var start) && position is { } p ? Distance(start, p) : null,
                ["fromFirstSampleMeters"] = FromFirst(name, position)
            };
            if (cube is not null)
            {
                var blocks = 0;
                string? aabb = null;
                string? blockMin = null;
                string? blockMax = null;
                var inventory = false;
                cube.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
                {
                    blocks++;
                    if (aabb is not null) return;
                    var box = block.AABB;
                    aabb = $"{box.Min.X},{box.Min.Y},{box.Min.Z}..{box.Max.X},{box.Max.Y},{box.Max.Z}";
                    blockMin = Text(cube.GetWorldTransform(box.Min).Position);
                    blockMax = Text(cube.GetWorldTransform(box.Max).Position);
                    foreach (var component in block.Entity.Components)
                        if (component is InventoryComponent) inventory = true;
                }, includeSubgrids: false);
                row["blocks"] = blocks;
                row["blockCells"] = aabb;
                row["blockMinWorld"] = blockMin;
                row["blockMaxWorld"] = blockMax;
                row["inventory"] = inventory;
            }
            rows.Add(row);
        }
        cfg.WriteEvent("spikeAnchorSample", null, new Dictionary<string, object?>
        {
            ["since"] = readyTick < 0 ? 0 : ticks - readyTick,
            ["elapsedMs"] = wall.ElapsedMilliseconds,
            ["ports"] = rows
        });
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
        try { cfg.WriteEvent("spikeDone", null, new Dictionary<string, object?> { ["ticks"] = ticks, ["elapsedMs"] = wall.ElapsedMilliseconds }); }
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
