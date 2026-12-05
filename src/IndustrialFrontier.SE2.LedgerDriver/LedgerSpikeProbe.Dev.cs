using System.Diagnostics;
using System.Globalization;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Client.GameSystems.GPS;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.GameSystems.AI.Perception;
using Keen.Game2.Simulation.GameSystems.Economy;
using Keen.Game2.Simulation.GameSystems.GPS;
using Keen.Game2.Simulation.GameSystems.GridPrefabs;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Data;

namespace IndustrialFrontier.SE2.LedgerDriver;

// DEV/TEST ONLY (R01 W1 spike window, docs/integration/R01-SPIKES.md). Test-only ledger driver, never shipped, never
// linked into the contract tests. Reads public engine API on the server scene thread; the only native writes go
// through LedgerSpikeNative and only in Survey mode (a fresh, disposable SurvivalNOFTUE world). No Harmony, no
// patching, no reflection. Every observation goes to ledger-observations.jsonl, never the engine log.

/// <summary>
/// Every 2 s it queues ONE server-scene continuation (engine UpdateQueue, then Scene.MoveToDCS). Once the EDGE-003
/// fixture crate and the player character have streamed in (or after 90 s), it runs the spike reads once; Survey also
/// runs the S2 inventory cases, the S7 credit change and the S8 port spawn. It keeps sampling game time (S3) and the
/// crate's inventory-change signal (S2 conveyor) for a fixed window, then reports spikeDone and requests the optional
/// run-bound save.
/// </summary>
internal sealed class LedgerSpikeProbe(LedgerDriverConfig cfg, Session server, Action done) : ILedgerUiProbe
{
    // EDGE-003 fixture (scripts/SE2.LedgerFixture.ps1): Crate100 of a fresh SurvivalNOFTUE world.
    internal const string FixtureKey = "grid[1052@8309,-10000,-276972]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0";
    internal static readonly Guid SteelPlate = new("292eba9e-e5f8-4951-8038-e476a677b584"); // stackable, indivisible
    internal static readonly Guid IronOre = new("cb651320-76fb-413d-bdde-c46f35b7180d");    // stackable, divisible
    internal static readonly Guid Cargo150ServerPrefab = new("a17bf3a3-8ffc-4543-925e-3c59ffb18c1b");
    internal const string PortDebugName = "IF-W1-Port";
    private const string MarkerName = "IF-W1 spike marker";
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(90);
    private const int MaxContainers = 64;
    private const int MaxBlocks = 40_000;
    private const int MaxGrids = 512;
    private const double DiscoveryRadius = 200;

    private readonly Stopwatch wall = new();
    private readonly object gate = new();
    private readonly object markerGate = new(); // client scene only; never taken together with gate
    private readonly List<Dictionary<string, object?>> timeSamples = [];
    private readonly List<Dictionary<string, object?>> signals = [];
    private Timer? timer;
    private int disposed;
    private int queued;
    private int finished;
    private int ticks;
    private int readyTick = -1;
    private long opWindowEndMs = -1;
    private Entity? crateEntity;
    private InventoryComponent.ItemsChangedSignal.ExternalApi? signalHandler;
    private Entity? spawnedPort;
    private Vector3D? portPosition;
    private GPSMarker? marker;
    private IGPSMarkersProvider? markerProvider;
    private Session? clientSession;

    private bool Survey => cfg.Spike == LedgerDriverConfig.SpikeSurvey;
    private int WindowTicks => Survey ? 25 : 15;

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
                    // Engine queue: the pause flag and the client session live on the core scene.
                    var scene = Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject as GameCoreScene;
                    var paused = scene?.GameServer?.TryGet<WorldSessionComponent>()?.Pause?.IsPaused;
                    clientSession ??= scene?.GameClient?.TryGet<WorldSessionComponent>()?.OwnedSession;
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
            var crate = StorageInspector.Inspect(server, FixtureKey, out var crateInventory);
            var character = FindCharacter(out _);
            var timedOut = wall.Elapsed > ReadyTimeout;
            if ((crateInventory is null || character is null) && !timedOut) return; // grids still streaming in
            readyTick = ticks;
            cfg.WriteEvent("spikeReady", null, new Dictionary<string, object?>
            {
                ["ticks"] = ticks,
                ["elapsedMs"] = wall.ElapsedMilliseconds,
                ["crateFound"] = crateInventory is not null,
                ["crateFailure"] = crate.Failure,
                ["characterFound"] = character is not null,
                ["timedOut"] = timedOut
            });
            // Each step is guarded on its own: one missing API must not discard the other spikes or the survey save.
            Step("S1", () => RunS1AndS4(crateInventory));
            Step("S7", RunS7);
            if (Survey)
            {
                Step("S2", () => RunS2(crateInventory));
                Step("S8", () => RunS8Spawn(character));
            }
            else Step("S8", RunS8Verify);
            return;
        }
        var since = ticks - readyTick;
        if (Survey && since == 2) Step("S8", RunS8Inspect);
        if (Survey && since == 3) Step("S5", () => QueueMarker(add: true));
        if (Survey && since == 8) Step("S5", () => QueueMarker(add: false));
        if (since >= WindowTicks) Complete();
    }

    private void Step(string spike, Action run)
    {
        try { run(); }
        catch (Exception ex)
        {
            cfg.WriteEvent("spikeStepError", ex.GetType().Name, new Dictionary<string, object?> { ["spike"] = spike, ["message"] = Trim(ex.Message) });
        }
    }

    private static string Trim(string? text) => text is null ? "" : text.Length <= 200 ? text : text[..200];

    // ---- S3: game simulation time and the periodic server-scene continuation -------------------------------------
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
            ["gameTimeTicks"] = time?.CurrentGameTime.Ticks,
            ["deltaMs"] = time?.DeltaTime.TotalMilliseconds,
            ["paused"] = paused,
            ["threadName"] = Thread.CurrentThread.Name,
            ["managedThreadId"] = Environment.CurrentManagedThreadId,
            ["onServerSceneThread"] = server.Scene.IsCurrentThreadDCS()
        });
    }

    // ---- S1 durable binding / discovery and S4 presence ------------------------------------------------------------
    private Entity? FindCharacter(out List<Dictionary<string, object?>> all)
    {
        all = [];
        Entity? first = null;
        Entity? owned = null;
        foreach (Entity entity in server.GetEntitiesOfType<CharacterComponent>())
        {
            var position = Position(entity);
            all.Add(new Dictionary<string, object?>
            {
                ["position"] = Text(position),
                ["owner"] = entity.TryGetOwner()?.ToString(),
                ["debugName"] = entity.DebugName
            });
            if (entity.TryGetOwner() is not null) owned ??= entity;
            first ??= entity;
            if (all.Count >= 8) break;
        }
        return owned ?? first;
    }

    private void RunS1AndS4(InventoryComponent? crateInventory)
    {
        var character = FindCharacter(out var characters);
        var characterPosition = character is null ? (Vector3D?)null : Position(character);
        Vector3D? perceived = null;
        var perception = server.TryGet<PerceivableSessionComponent>() ?? server.SessionComponents.TryGet<PerceivableSessionComponent>();
        if (perception is not null && characterPosition is { } cp && perception.FindNearestPlayerCharacter(cp, out var nearest) is not null)
            perceived = nearest;
        var containers = new List<Dictionary<string, object?>>();
        var grids = 0;
        var blocksSeen = 0;
        var staticGrids = 0;
        string? limit = null;
        Dictionary<string, object?>? crateRecord = null;
        foreach (Entity gridEntity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++grids > MaxGrids) { limit = "MaxGrids"; break; }
            var grid = gridEntity.Get<CubeGridComponent>();
            var motion = gridEntity.TryGet<GridPhysicsComponent>()?.GridMotionType;
            if (motion == BodyArgs.Motion.Static) staticGrids++;
            var blocks = new List<CubeBlockComponent>();
            grid.VisitAllBlocksWithComponent<CubeBlockComponent>(block => { if (blocks.Count < MaxBlocks) blocks.Add(block); }, includeSubgrids: false);
            blocksSeen += blocks.Count;
            if (blocksSeen > MaxBlocks) { limit = "MaxBlocks"; break; }
            if (blocks.Count == 0) continue;
            var gridWorld = Position(gridEntity);
            var gridKey = StorageSelection.GridKey(blocks.Count, gridWorld is { } g ? (g.X, g.Y, g.Z) : null);
            foreach (var block in blocks)
            {
                var slot = 0;
                foreach (var component in block.Entity.Components)
                {
                    if (component is not InventoryComponent inventory) continue;
                    var inventorySlot = slot++;
                    var min = block.AABB.Min;
                    var key = $"{gridKey}/{StorageSelection.Position(min.X, min.Y, min.Z)}/{block.Definition.Guid:D}/{inventorySlot}";
                    var viaGrid = grid.GetWorldTransform(min).Position;
                    var viaEntity = Position(block.Entity);
                    double? distance = characterPosition is { } c ? Distance(c, viaGrid) : null;
                    var isCrate = ReferenceEquals(inventory, crateInventory);
                    if (!isCrate && (distance is null || distance > DiscoveryRadius)) continue;
                    var record = new Dictionary<string, object?>
                    {
                        ["key"] = key,
                        ["isFixtureCrate"] = isCrate,
                        ["static"] = motion == BodyArgs.Motion.Static,
                        ["motion"] = motion?.ToString(),
                        ["blockName"] = block.Entity.TryGetLocalizedDisplayName(),
                        ["gridName"] = gridEntity.TryGetLocalizedDisplayName(),
                        ["gridDebugName"] = gridEntity.DebugName,
                        ["blockDefinition"] = block.Definition.Guid.ToString("D"),
                        ["blockDefinitionName"] = block.Definition.DebugNameShort,
                        ["gridPositionPrecise"] = Text(gridWorld),
                        ["blockWorldViaGrid"] = Text(viaGrid),
                        ["blockWorldViaEntity"] = Text(viaEntity),
                        ["gridVsEntityMeters"] = viaEntity is { } e ? Distance(e, viaGrid) : null,
                        ["distanceToCharacter"] = distance,
                        ["runtimeGrid"] = gridEntity.DEntity.ToString(),
                        ["runtimeBlock"] = block.Entity.DEntity.ToString(),
                        ["stacks"] = inventory.Items.Length,
                        ["massCurrent"] = (decimal)inventory.Mass.Current,
                        ["massMax"] = (decimal)inventory.Mass.Max
                    };
                    if (isCrate) crateRecord = record;
                    if (containers.Count < MaxContainers || isCrate) containers.Add(record);
                }
            }
        }
        cfg.WriteEvent("spikeS1", null, new Dictionary<string, object?>
        {
            ["onServerSceneThread"] = server.Scene.IsCurrentThreadDCS(),
            ["grids"] = grids,
            ["staticGrids"] = staticGrids,
            ["blocksSeen"] = blocksSeen,
            ["limit"] = limit,
            ["radius"] = DiscoveryRadius,
            ["containers"] = containers,
            ["crateFound"] = crateRecord is not null
        });
        cfg.WriteEvent("spikeS4", null, new Dictionary<string, object?>
        {
            ["characters"] = characters,
            ["characterPosition"] = Text(characterPosition),
            ["perceptionAvailable"] = perception is not null,
            ["perceivedPosition"] = Text(perceived),
            ["characterVsPerceivedMeters"] = characterPosition is { } a && perceived is { } b ? Distance(a, b) : null,
            ["crateDistance"] = crateRecord?["distanceToCharacter"],
            ["crateGridVsEntityMeters"] = crateRecord?["gridVsEntityMeters"]
        });
    }

    // ---- S2 port preflight on the fixture crate --------------------------------------------------------------------
    private void RunS2(InventoryComponent? crate)
    {
        var detail = new Dictionary<string, object?>();
        if (crate is null) { cfg.WriteEvent("spikeS2", "CrateNotFound", detail); return; }
        var steel = Item(SteelPlate);
        var ore = Item(IronOre);
        detail["steelFound"] = steel is not null;
        detail["oreFound"] = ore is not null;
        detail["steel"] = Traits(steel);
        detail["ore"] = Traits(ore);
        var conveyor = crate.ConveyorSystem;
        detail["conveyorSystem"] = conveyor is not null;
        detail["conveyorRegistered"] = conveyor?.IsInventoryRegistered(crate);
        detail["conveyorHasConnectedSystems"] = conveyor?.HasConnectedSystems;
        crateEntity = crate.Entity;
        signalHandler = OnItemsChanged;
        InventoryComponent.ItemsChangedSignal.Subscribe(crateEntity, signalHandler);
        var ops = new List<Dictionary<string, object?>>();
        if (steel is not null)
        {
            ops.Add(Op(crate, steel, "zeroStackDeposit", true, 2m));
            ops.Add(Op(crate, steel, "multiStackWithdraw", false, 1m));
            ops.Add(Op(crate, steel, "massLimitDeposit", true, 100m));
            ops.Add(Op(crate, steel, "overWithdraw", false, 5m));
        }
        if (ore is not null)
        {
            ops.Add(Op(crate, ore, "oreFractionDeposit", true, 1.5m));
            ops.Add(Op(crate, ore, "oreQuantumWithdraw", false, 0.000001m));
            ops.Add(Op(crate, ore, "oreSubQuantumDeposit", true, 0.0000001m));
        }
        opWindowEndMs = wall.ElapsedMilliseconds;
        detail["ops"] = ops;
        detail["threadName"] = Thread.CurrentThread.Name;
        detail["managedThreadId"] = Environment.CurrentManagedThreadId;
        detail["onServerSceneThread"] = server.Scene.IsCurrentThreadDCS();
        cfg.WriteEvent("spikeS2", null, detail);
    }

    private Dictionary<string, object?> Op(InventoryComponent inventory, ItemDefinition item, string name, bool deposit, decimal amount)
    {
        var before = (decimal)inventory.CountItem(item);
        var stacksBefore = inventory.Items.Length;
        var massBefore = (decimal)inventory.Mass.Current;
        decimal? reported = null;
        string? error = null;
        try
        {
            reported = deposit ? LedgerSpikeNative.Deposit(inventory, item, amount) : LedgerSpikeNative.Withdraw(inventory, item, amount);
        }
        catch (Exception ex) { error = ex.GetType().Name; }
        var after = (decimal)inventory.CountItem(item);
        var delta = after - before;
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
            ["massBefore"] = massBefore,
            ["massAfter"] = (decimal)inventory.Mass.Current,
            ["massMax"] = (decimal)inventory.Mass.Max,
            // Exact: the observed count delta equals what the engine reported, with the right sign.
            ["exact"] = reported is { } r && delta == (deposit ? r : -r),
            ["atMs"] = wall.ElapsedMilliseconds
        };
    }

    /// <summary>Scene job (OnInventoryChanged group). Records only; must not modify inventories.</summary>
    private void OnItemsChanged(Entity entity, ItemChange[] changes)
    {
        try
        {
            lock (signals)
            {
                if (signals.Count >= 64) return;
                signals.Add(new Dictionary<string, object?>
                {
                    ["atMs"] = wall.ElapsedMilliseconds,
                    ["changes"] = changes?.Length,
                    ["threadName"] = Thread.CurrentThread.Name,
                    ["managedThreadId"] = Environment.CurrentManagedThreadId,
                    ["onServerSceneThread"] = server.Scene.IsCurrentThreadDCS()
                });
            }
        }
        catch (Exception) { /* never throw into the engine's signal dispatch */ }
    }

    // ---- S7 native credits and trader components -------------------------------------------------------------------
    private void RunS7()
    {
        var detail = new Dictionary<string, object?>();
        var traders = new List<Dictionary<string, object?>>();
        var traderCount = 0;
        foreach (Entity entity in server.GetEntitiesOfType<TraderComponent>())
        {
            traderCount++;
            if (traders.Count >= 16) continue;
            var trader = entity.Get<TraderComponent>();
            traders.Add(new Dictionary<string, object?>
            {
                ["station"] = trader.StationDefinition?.Guid.ToString("D"),
                ["stationName"] = trader.StationDefinition?.DebugNameShort,
                ["position"] = Text(Position(entity))
            });
        }
        detail["traderCount"] = traderCount;
        detail["traders"] = traders;
        var perPlayer = server.TryGet<IPerPlayerData>();
        detail["perPlayerDataAvailable"] = perPlayer is not null;
        var character = FindCharacter(out _);
        var owner = character?.TryGetOwner();
        detail["characterOwner"] = owner?.ToString();
        if (perPlayer is not null)
        {
            detail["identities"] = perPlayer.GetIdentityIds().Take(16).Select(i => i.ToString()).ToArray();
            if (owner is { } identity)
            {
                var credits = perPlayer.GetPerPlayerData<PlayerCreditsData>(identity);
                var before = (decimal)credits.Credits;
                detail["creditsBefore"] = before;
                if (Survey)
                {
                    LedgerSpikeNative.Credit(credits, 7);
                    var after = (decimal)credits.Credits;
                    detail["creditsAfter"] = after;
                    detail["creditDeltaExact"] = after - before == 7m;
                }
            }
        }
        cfg.WriteEvent("spikeS7", null, detail);
    }

    // ---- S8 station grid without patching ------------------------------------------------------------------------
    private void RunS8Spawn(Entity? character)
    {
        var detail = new Dictionary<string, object?>();
        var prefabs = server.TryGet<IGridPrefabProvider>();
        var spawner = server.TryGet<IEntitySpawner>();
        var definitions = Singleton<DefinitionManager>.Instance;
        PrefabDefinition? cargo = null;
        var cargoFound = definitions is not null && definitions.TryGetDefinition<PrefabDefinition>(Cargo150ServerPrefab, out cargo!);
        detail["gridPrefabProvider"] = prefabs is not null;
        detail["gridPrefab"] = prefabs?.GridPrefab?.Guid.ToString("D");
        detail["entitySpawner"] = spawner?.GetType().Name;
        detail["cargoPrefabFound"] = cargoFound;
        if (character is null || prefabs?.GridPrefab is null || spawner is null || !cargoFound || cargo is null)
        {
            cfg.WriteEvent("spikeS8", "Prerequisite", detail);
            return;
        }
        // 60 m from the character, along the character's position vector (above it if the planet is at the origin).
        var c = Position(character)!.Value;
        var length = Math.Sqrt(c.X * c.X + c.Y * c.Y + c.Z * c.Z);
        var target = length > 1 ? new Vector3D(c.X + c.X / length * 60, c.Y + c.Y / length * 60, c.Z + c.Z / length * 60)
            : new Vector3D(c.X + 60, c.Y, c.Z);
        portPosition = target;
        detail["requestedPosition"] = Text(target);
        try
        {
            spawnedPort = LedgerSpikeNative.SpawnStaticPort(server, prefabs.GridPrefab, cargo, target);
            detail["spawned"] = spawnedPort is not null;
            detail["inScene"] = spawnedPort is not null && server.IsEntityInScene(spawnedPort);
        }
        catch (Exception ex)
        {
            detail["spawned"] = false;
            detail["error"] = ex.GetType().Name;
        }
        cfg.WriteEvent("spikeS8", null, detail);
    }

    private void RunS8Inspect()
    {
        var detail = DescribePort(spawnedPort);
        detail["phase"] = "inspect";
        detail["requestedPosition"] = Text(portPosition);
        if (detail["positionErrorMeters"] is null && portPosition is { } p && Position(spawnedPort) is { } actual)
            detail["positionErrorMeters"] = Distance(p, actual);
        // S2 on a genuinely empty port: a zero-stack deposit into the fresh cargo container.
        if (PortInventory(spawnedPort) is { } inventory && Item(SteelPlate) is { } steel)
            detail["emptyPortDeposit"] = Op(inventory, steel, "emptyPortDeposit", true, 3m);
        cfg.WriteEvent("spikeS8Inspect", null, detail);
    }

    private void RunS8Verify()
    {
        Entity? found = null;
        var candidates = 0;
        foreach (Entity gridEntity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (!string.Equals(gridEntity.DebugName, PortDebugName, StringComparison.Ordinal)) continue;
            candidates++;
            found ??= gridEntity;
        }
        var detail = DescribePort(found);
        detail["phase"] = "verify";
        detail["debugNameMatches"] = candidates;
        cfg.WriteEvent("spikeS8Verify", null, detail);
    }

    private Dictionary<string, object?> DescribePort(Entity? grid)
    {
        var detail = new Dictionary<string, object?> { ["present"] = grid is not null };
        if (grid is null) return detail;
        var cube = grid.TryGet<CubeGridComponent>();
        detail["cubeGrid"] = cube is not null;
        detail["motion"] = grid.TryGet<GridPhysicsComponent>()?.GridMotionType.ToString();
        detail["static"] = grid.TryGet<GridPhysicsComponent>()?.GridMotionType == BodyArgs.Motion.Static;
        detail["debugName"] = grid.DebugName;
        detail["position"] = Text(Position(grid));
        detail["positionErrorMeters"] = null;
        var blocks = 0;
        cube?.VisitAllBlocksWithComponent<CubeBlockComponent>(_ => blocks++, includeSubgrids: false);
        detail["blocks"] = blocks;
        var inventory = PortInventory(grid);
        detail["inventory"] = inventory is not null;
        if (inventory is not null)
        {
            detail["massMax"] = (decimal)inventory.Mass.Max;
            detail["items"] = inventory.Items.ToArray().Select(s => new Dictionary<string, object?>
            {
                ["item"] = s.Definition.Guid.ToString("D"),
                ["amount"] = (decimal)s.Amount
            }).ToArray();
        }
        return detail;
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

    // ---- S5 marker on the client scene ---------------------------------------------------------------------------
    private void QueueMarker(bool add)
    {
        var client = clientSession;
        if (client is null)
        {
            cfg.WriteEvent("spikeS5", "NoClientSession", new Dictionary<string, object?> { ["add"] = add });
            return;
        }
        var sameSession = ReferenceEquals(client, server);
        var position = portPosition;
        try
        {
            client.Scene.MoveToDCS().OnCompleted(() =>
            {
                try { lock (markerGate) Marker(client, add, sameSession, position); }
                catch (Exception ex) { cfg.WriteEvent("spikeS5", ex.GetType().Name, new Dictionary<string, object?> { ["add"] = add }); }
            });
        }
        catch (Exception ex) { cfg.WriteEvent("spikeS5", ex.GetType().Name, new Dictionary<string, object?> { ["add"] = add }); }
    }

    /// <summary>Client scene thread, under markerGate.</summary>
    private void Marker(Session client, bool add, bool sameSession, Vector3D? position)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        var detail = new Dictionary<string, object?>
        {
            ["add"] = add,
            ["sameSessionAsServer"] = sameSession,
            ["onClientSceneThread"] = client.Scene.IsCurrentThreadDCS(),
            ["threadName"] = Thread.CurrentThread.Name
        };
        if (add)
        {
            markerProvider = client.SessionComponents.TryGet<BlockMarkersClientSessionComponent>();
            detail["provider"] = markerProvider?.GetType().Name;
            // Built like a player-made marker: the configured type, icon and colour (never an unset icon).
            var configured = Singleton<DefinitionManager>.Instance.TryGetConfiguration<GPSMarkersConfiguration>(out var markers);
            detail["configuration"] = configured;
            detail["markerType"] = configured ? markers!.PlayerMadeMarkerType?.Guid.ToString("D") : null;
            if (markerProvider is null || !configured || markers!.PlayerMadeMarkerType is null || position is null)
            {
                cfg.WriteEvent("spikeS5", "Prerequisite", detail);
                return;
            }
            var created = new GPSMarker(markers.PlayerMadeMarkerType, MarkerName, "", position.Value, markers.PlayerCreatedMarkerIcon,
                markers.DefaultColor, alwaysShow: true, hidden: false, identifier: "IF-W1");
            detail["countBefore"] = markerProvider.Markers.Count;
            markerProvider.Markers.Add(created);
            marker = created;
            detail["countAfter"] = markerProvider.Markers.Count;
            detail["present"] = markerProvider.Markers.Contains(created);
        }
        else
        {
            detail["hadMarker"] = marker is not null;
            if (markerProvider is not null && marker is not null)
            {
                detail["presentBeforeRemove"] = markerProvider.Markers.Contains(marker);
                detail["countBefore"] = markerProvider.Markers.Count;
                detail["removed"] = markerProvider.Markers.Remove(marker);
                detail["countAfter"] = markerProvider.Markers.Count;
                detail["presentAfterRemove"] = markerProvider.Markers.Contains(marker);
                marker = null;
            }
        }
        cfg.WriteEvent("spikeS5", null, detail);
    }

    // ---- completion -------------------------------------------------------------------------------------------------
    private void Complete()
    {
        UnsubscribeSignals();
        Dictionary<string, object?>[] signalCopy;
        lock (signals) signalCopy = signals.ToArray();
        cfg.WriteEvent("spikeS3", null, new Dictionary<string, object?>
        {
            ["samples"] = timeSamples.ToArray(),
            ["intervalMs"] = (long)Interval.TotalMilliseconds
        });
        if (Survey)
            cfg.WriteEvent("spikeS2Signals", null, new Dictionary<string, object?>
            {
                ["signals"] = signalCopy,
                ["opWindowEndMs"] = opWindowEndMs,
                // Dispatches more than one tick after our last operation: inventory changes we did not make.
                ["laterSignals"] = signalCopy.Count(s => s["atMs"] is long at && opWindowEndMs >= 0 && at > opWindowEndMs + 1000)
            });
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        timer?.Dispose();
        cfg.WriteEvent("spikeDone", null, new Dictionary<string, object?> { ["ticks"] = ticks, ["elapsedMs"] = wall.ElapsedMilliseconds });
        done();
    }

    private void UnsubscribeSignals()
    {
        if (crateEntity is null || signalHandler is null) return;
        try { InventoryComponent.ItemsChangedSignal.Unsubscribe(crateEntity, signalHandler); }
        catch (Exception) { }
        signalHandler = null;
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
        if (server.Scene.IsCurrentThreadDCS()) UnsubscribeSignals();
        cfg.WriteEvent(phase, error, new Dictionary<string, object?> { ["ticks"] = ticks });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        timer?.Dispose();
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------
    private static ItemDefinition? Item(Guid id)
    {
        var definitions = Singleton<DefinitionManager>.Instance;
        return definitions is not null && definitions.TryGetDefinition<ItemDefinition>(id, out var item) ? item : null;
    }

    private static Dictionary<string, object?>? Traits(ItemDefinition? item) => item is null ? null : new Dictionary<string, object?>
    {
        ["id"] = item.Guid.ToString("D"),
        ["stackable"] = item.IsStackable,
        ["divisible"] = item.IsDivisible,
        ["massPerUnit"] = (decimal)item.MassPerUnit
    };

    private static Vector3D? Position(Entity? entity)
    {
        if (entity is null) return null;
        foreach (var component in entity.Components)
            if (component is WorldTransformComponent transform) return transform.WorldTransform.Position;
        return null;
    }

    private static double Distance(Vector3D a, Vector3D b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static string? Text(Vector3D? v) => v is not { } p ? null
        : string.Create(CultureInfo.InvariantCulture, $"{p.X:F3},{p.Y:F3},{p.Z:F3}");
}
