using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.GameSystems.GridPrefabs;
using Keen.Game2.Simulation.GameSystems.Identities;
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

// DEV/TEST ONLY (the R01 visible real-input check, probes/visible-check/README.md). Test-only ledger driver, never shipped,
// never linked into the contract tests, never in a default case set. It builds NO ExchangeHost and issues NO ledger command:
// every set-up, bind and trade of the check is the player's own click on the shipped panel, sent by the external driver.
//
// VisibleSeed (a fresh, disposable SurvivalNOFTUE world, hidden, ledger initialized by the driver from the real fixture
//   market): places the W4 pair the way W4Survey does (the quarry port, a lone Cargo150 on its own static grid on the ground;
//   the foundry port 2.3 km away along the frame, on the planet's sampled surface), moves the character beside the quarry
//   port, records the placement (visibleSeed) and saves. The Exchange is NOT set up: the visible run does that by panel.
// Visible (a COPY of the seed save under a new run name, in a VISIBLE window, never saved): once a second it publishes, for
//   the external driver, the ledger (mode, revision, tick, credits, the stations' stock, bid and ask, the bindings and the
//   newest receipts), both ports (key, iron ore, the provider's writers verdict, distance from the character, presence) and
//   the panel's layout (LedgerVisibleUi: every named control's box in top-level DIPs, text, state and the open tab's
//   scroll) to visible-state.json. The driver decides every verdict from these facts, never from pixels. On request
//   (visible-request.json) it runs one Dev stand-in: a teleport beside a port, or the haul (the bought units out of the
//   quarry port and into the foundry port, as the player would carry them).
//
// Every world write of the seed sits in the SURVEY WRITES region; every world write of the visible run sits in the VISIBLE
// WRITES region; both go through LedgerSpikeNative or DevCharacterPlacement only. No Harmony, no patching, no reflection.

/// <summary>
/// Every second it queues ONE server-scene continuation (as the W4 probe does every 2 s). In Visible that continuation also
/// posts one read-only UI read; the state file is written off both threads.
/// </summary>
internal sealed class LedgerVisibleProbe(LedgerDriverConfig cfg, LedgerSessionState state, Session server, Action done) : ILedgerUiProbe
{
    internal const string Prefix = "IF-VR-";
    internal const string QuarryGrid = Prefix + "Q";
    internal const string QuarryPort = Prefix + "QP";
    internal const string FoundryGrid = Prefix + "F";
    internal const string FoundryPort = Prefix + "FP";
    internal const string Quarry = "quarry";
    internal const string Foundry = "foundry";
    internal const string HaulLabel = "devHaulStandIn";
    private static readonly Guid IronOre = LedgerSpikeProbe.IronOre;
    private static readonly Guid Cargo150ServerPrefab = LedgerSpikeProbe.Cargo150ServerPrefab;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan MinSettle = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PublishStale = TimeSpan.FromSeconds(10);
    private const double SettleMeters = 0.05;
    private const int SettleTicks = 3;
    private const double RayAbove = 10;
    private const double RayLength = 30;
    private const double QuarryX = -8;
    private const double TeleportBeside = 3;
    private const double QuarryTeleportUp = 1.5;
    private const double FoundryTeleportUp = 2.5;
    // W4's placement: past the required 2 km, with room for the pad and the port's offset.
    internal const double FoundryForward = 2300;
    internal const double MinSeparationMeters = 2000;
    internal const double SeedCharacterMaxMeters = 10;
    private const double NudgeCentre = 0.15;
    internal const int SeedMaxTicks = 120;
    internal const int SeedRecordAfterTicks = 3;
    internal const long MaxHaulUnits = 1_000;
    internal const int VisibleMaxMinutes = 90;
    private const int MaxGrids = 512;
    private const int MaxScanBlocks = 40_000;
    private const int MaxReceiptsShown = 6;

    private static readonly JsonSerializerOptions RequestJson = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    private readonly Stopwatch wall = new();
    private readonly object gate = new();
    private readonly IExchangePortProvider provider = LifecyclePlugin.DevExchangeProvider;
    private readonly LedgerVisibleUi ui = new();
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
    private Vector3D? quarrySurface;
    private Vector3D? foundrySurface;
    private string? rayError;
    private int stage;
    private int stageTick;
    private bool scanTruncated;
    private long published;
    private long publishStartedMs = -1;
    private int publishing;
    private long lastRequestSeq;
    private Dictionary<string, object?>? lastRequest;

    private bool Survey => cfg.Spike == LedgerDriverConfig.SpikeVisibleSeed;
    private bool Visible => cfg.Spike == LedgerDriverConfig.SpikeVisible;

    public void Start()
    {
        cfg.WriteEvent("visibleStart", null, new Dictionary<string, object?>
        {
            ["mode"] = cfg.Spike,
            ["tradingOptIn"] = PlayerDiagnostics.Settings.IFExchangeTrading,
            ["ledgerMode"] = state.Mode.ToString(),
            ["revision"] = state.Capture().Revision
        });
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
                    // The screen manager is the engine's; observe it from the engine queue, as the UI probes do.
                    if (Visible) ui.Observe();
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
        if (Visible)
        {
            if (wall.Elapsed > TimeSpan.FromMinutes(VisibleMaxMinutes)) { Finish("visibleWindowEnded", null); return; }
            if (Visible) HandleRequest();
            Publish();
            return;
        }
        if (readyTick < 0)
        {
            var character = FindLocalCharacter();
            var timedOut = wall.Elapsed > ReadyTimeout;
            TrackSettle(character);
            var settled = character is not null && stableTicks >= SettleTicks && wall.Elapsed >= MinSettle;
            if (!timedOut && !settled) return;
            if (Volatile.Read(ref rayState) == 0 && Frame(character)) { RequestRays(); return; }
            if (Volatile.Read(ref rayState) == 1 && !timedOut) return;
            readyTick = ticks;
            stageTick = ticks;
            cfg.WriteEvent("visibleReady", null, new Dictionary<string, object?>
            {
                ["mode"] = cfg.Spike,
                ["ticks"] = ticks,
                ["elapsedMs"] = wall.ElapsedMilliseconds,
                ["characterFound"] = character is not null,
                ["timedOut"] = timedOut,
                ["ledgerMode"] = state.Mode.ToString()
            });
        }
        if (Survey) SurveyTimeline();
        if (Volatile.Read(ref finished) == 0 && ticks - readyTick >= SeedMaxTicks)
        {
            cfg.WriteEvent("visibleSeed", "WindowEnded", new Dictionary<string, object?> { ["stage"] = stage });
            Complete();
        }
    }

    private void Step(string what, Action run)
    {
        try { run(); }
        catch (Exception ex)
        {
            cfg.WriteEvent("spikeStepError", ex.GetType().Name, new Dictionary<string, object?> { ["spike"] = "Visible-" + what, ["message"] = Trim(ex.Message) });
        }
    }

    private void Next(int next)
    {
        stage = next;
        stageTick = ticks;
    }

    private int InStage => ticks - stageTick;

    // ---- reads (both modes) -----------------------------------------------------------------------------------------
    private readonly record struct PortHit(Entity Grid, CubeBlockComponent Block, InventoryComponent Inventory, string? Key);

    /// <summary>Every named visible-check container (by block debug name) on a visible-check grid, with its port key computed
    /// the way the product does.</summary>
    private Dictionary<string, PortHit> Ports()
    {
        var hits = new Dictionary<string, PortHit>(StringComparer.Ordinal);
        int grids = 0, blocks = 0;
        foreach (Entity grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++grids > MaxGrids || blocks > MaxScanBlocks) { scanTruncated = true; break; }
            if (grid.DebugName is not { } name || !name.StartsWith(Prefix, StringComparison.Ordinal)) continue;
            if (Position(grid) is not { } g) continue;
            grid.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<CubeBlockComponent>(block =>
            {
                if (++blocks > MaxScanBlocks || block.Entity.DebugName is not { } blockName) return;
                var slot = 0;
                foreach (var component in block.Entity.Components)
                {
                    if (component is not InventoryComponent inventory) continue;
                    var min = block.AABB.Min;
                    if (slot == 0)
                        hits[blockName] = new PortHit(grid, block, inventory,
                            PortKey.TryFormat(g.X, g.Y, g.Z, min.X, min.Y, min.Z, block.Definition.Guid, slot));
                    slot++;
                }
            }, includeSubgrids: false);
        }
        if (blocks > MaxScanBlocks) scanTruncated = true;
        return hits;
    }

    private PortHit? FindPort(string blockName) => Ports().TryGetValue(blockName, out var hit) ? hit : null;

    private WorldExchange? Exchange => state.Capture().Ledger?.Exchange;

    private string? BoundKey(string stationId) => Exchange?.Ports.FirstOrDefault(p => p.StationId == stationId)?.PortKey;

    private static decimal? Ore(PortHit? port) =>
        port?.Inventory is { } inventory && Item(IronOre) is { } ore ? (decimal)inventory.CountItem(ore) : null;

    private static Vector3D? BlockPosition(PortHit? hit) => hit is { } port ? port.Block.Grid?.GetWorldTransform(port.Block.AABB.Min).Position : null;

    /// <summary>One provider read of a port, as the host makes it: the writers verdict and the failure, if any.</summary>
    private (string? Writers, string? Failure, bool Resolved, decimal? Units) Observe(string? key)
    {
        var item = Exchange?.ItemDefinitionId ?? provider.CommodityDefinitionId(server);
        if (key is null || item is null) return (null, "noKeyOrItem", false, null);
        var port = provider.PortFor(server, key);
        if (port is null) return (null, "notResolved", false, null);
        var read = port.Observe(key, item);
        return (read.Observation?.Writers.ToString(), read.Failure, true, read.Observation?.Amount(item));
    }

    private readonly record struct CharacterFacts(int Owned, int Alive, Entity? FirstAlive, Entity? First);

    /// <summary>The characters owned by the local identity.</summary>
    private CharacterFacts Characters()
    {
        var identities = server.TryGet<IdentitiesSessionComponent>() ?? server.SessionComponents.TryGet<IdentitiesSessionComponent>();
        var local = identities?.LocalIdentity;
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

    private Entity? FindLocalCharacter()
    {
        var facts = Characters();
        return facts.FirstAlive ?? facts.First;
    }

    /// <summary>Server scene: the ledger, both ports and the character, as the external driver's verdicts need them.</summary>
    private Dictionary<string, object?> ServerFacts()
    {
        var snapshot = state.Capture();
        var ledger = snapshot.Ledger;
        var facts = new Dictionary<string, object?>
        {
            ["sessionMode"] = state.Mode.ToString(),
            ["revision"] = snapshot.Revision,
            ["tradingOptIn"] = PlayerDiagnostics.Settings.IFExchangeTrading,
            ["commandsPaused"] = LedgerRuntime.CommandsPaused
        };
        if (ledger is not null)
        {
            facts["ledgerMode"] = ledger.Mode.ToString();
            facts["tick"] = ledger.State.Tick;
            facts["credits"] = ledger.State.Credits;
            facts["stations"] = ledger.State.Stations.Select(s => new Dictionary<string, object?>
            {
                ["id"] = s.Id,
                ["name"] = s.Name,
                ["stock"] = s.Stock,
                ["capacity"] = s.Capacity,
                ["bid"] = FrontierMarket.Bid(s),
                ["ask"] = FrontierMarket.Ask(s)
            }).ToArray();
            facts["exchange"] = ledger.Exchange is not null;
            if (ledger.Exchange is { } exchange)
            {
                facts["paused"] = exchange.Paused;
                facts["periodMs"] = exchange.Clock.PeriodMilliseconds;
                facts["bindings"] = exchange.Ports.Select(p => new Dictionary<string, object?>
                {
                    ["station"] = p.StationId,
                    ["key"] = p.PortKey,
                    ["revision"] = p.BoundAtRevision
                }).ToArray();
                var receipts = exchange.Receipts ?? [];
                facts["receiptCount"] = receipts.Length;
                facts["receipts"] = receipts.Skip(Math.Max(0, receipts.Length - MaxReceiptsShown)).Select(r => new Dictionary<string, object?>
                {
                    ["orderId"] = r.Order.OrderId.ToString("N"),
                    ["station"] = r.Order.StationId,
                    ["side"] = r.Order.Side.ToString(),
                    ["units"] = r.Order.Units,
                    ["outcome"] = r.Outcome.ToString(),
                    ["total"] = r.Total,
                    ["before"] = r.BeforeUnits,
                    ["after"] = r.AfterUnits,
                    ["tick"] = r.Tick,
                    ["revision"] = r.Revision
                }).ToArray();
            }
        }
        var character = FindLocalCharacter();
        var at = Position(character);
        facts["characterFound"] = character is not null;
        var ports = Ports();
        var positions = new Dictionary<string, Vector3D?>();
        foreach (var (name, stationId) in new[] { (QuarryPort, Quarry), (FoundryPort, Foundry) })
        {
            PortHit? hit = ports.TryGetValue(name, out var found) ? found : null;
            var key = hit?.Key;
            var position = BlockPosition(hit);
            positions[stationId] = position;
            var bound = BoundKey(stationId);
            var read = Observe(key);
            var presence = bound is null ? null : provider.MeasurePresence(server, bound);
            facts[stationId + "Port"] = new Dictionary<string, object?>
            {
                ["found"] = hit is not null,
                ["key"] = key,
                ["ore"] = Ore(hit),
                ["resolved"] = read.Resolved,
                ["writers"] = read.Writers,
                ["failure"] = read.Failure,
                ["observedUnits"] = read.Units,
                ["boundKey"] = bound,
                ["boundHere"] = key is not null && bound == key,
                ["fromCharacterMeters"] = position is { } p && at is { } c ? Math.Round(Distance(p, c), 2) : null,
                ["presenceMeters"] = presence is null ? null : Math.Round(presence.DistanceMeters, 2)
            };
        }
        facts["portSeparationMeters"] = positions[Quarry] is { } q && positions[Foundry] is { } f ? Math.Round(Distance(q, f), 1) : null;
        facts["scanTruncated"] = scanTruncated;
        facts["lastRequestSeq"] = lastRequestSeq;
        facts["lastRequest"] = lastRequest;
        return facts;
    }

    /// <summary>
    /// Server scene: reads the server facts, then posts the read-only panel read; the UI thread serializes both and a pool
    /// thread replaces visible-state.json. One publish in flight at a time (a stuck one is dropped after PublishStale).
    /// </summary>
    private void Publish()
    {
        if (Interlocked.CompareExchange(ref publishing, 1, 0) != 0)
        {
            if (wall.ElapsedMilliseconds - Interlocked.Read(ref publishStartedMs) < PublishStale.TotalMilliseconds) return;
            cfg.WriteEvent("visiblePublish", "Stale", new Dictionary<string, object?> { ["published"] = Interlocked.Read(ref published) });
        }
        Interlocked.Exchange(ref publishStartedMs, wall.ElapsedMilliseconds);
        var serverFacts = ServerFacts();
        var sequence = Interlocked.Increment(ref published);
        var started = wall.ElapsedMilliseconds;
        ui.Read(panel =>
        {
            string json;
            try
            {
                json = JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["schema"] = "if-visible-state/1",
                    ["seq"] = sequence,
                    ["runMs"] = started,
                    ["utc"] = DateTime.UtcNow.ToString("O"),
                    ["server"] = serverFacts,
                    ["ui"] = panel
                });
            }
            catch (Exception ex)
            {
                json = JsonSerializer.Serialize(new Dictionary<string, object?> { ["schema"] = "if-visible-state/1", ["seq"] = sequence, ["error"] = ex.GetType().Name });
            }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { cfg.WriteVisibleState(json); }
                finally { Interlocked.Exchange(ref publishing, 0); }
            });
        });
    }

    internal sealed record VisibleRequest(long Seq, string? Op, long Units);

    // ---- frame and surface ray (VisibleSeed) ------------------------------------------------------------------------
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

    private void RequestRays()
    {
        Volatile.Write(ref rayState, 1);
        var physics = server.TryGet<IPhysics>();
        if (physics is null) { rayError = "NoPhysics"; Volatile.Write(ref rayState, 2); return; }
        server.Scene.MoveToDCS<global::Keen.Game2.Simulation.Physics>().OnCompleted(() =>
        {
            try { if (Volatile.Read(ref finished) == 0 && Volatile.Read(ref disposed) == 0) CastRays(physics); }
            catch (Exception ex) { rayError = ex.GetType().Name + ": " + Trim(ex.Message); }
            finally { Volatile.Write(ref rayState, 2); }
        });
    }

    /// <summary>Physics DCS. The first frame whose quarry ray hits a voxel first gives the quarry's surface point.</summary>
    private void CastRays(IPhysics physics)
    {
        var rows = new List<Dictionary<string, object?>>();
        for (var i = 0; i < frameForwards.Length && chosenFrame < 0; i++)
        {
            var x = GridAxis(frameForwards[i], frameUp, new Vector3(1, 0, 0));
            var top = Offset(frameCharacter, x, QuarryX, frameUp, RayAbove);
            if (Ray(physics, top, i, rows) is not { } hit) continue;
            chosenFrame = i;
            quarrySurface = hit;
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

    /// <summary>The seed's record: both ports placed, keyed and 2 km or more apart, the character beside the quarry port, the
    /// ledger Active and the Exchange not yet set up (the visible run sets it up by panel).</summary>
    private void SeedRecord()
    {
        var ports = Ports();
        PortHit? quarry = ports.TryGetValue(QuarryPort, out var q) ? q : null;
        PortHit? foundry = ports.TryGetValue(FoundryPort, out var f) ? f : null;
        var qp = BlockPosition(quarry);
        var fp = BlockPosition(foundry);
        var at = Position(FindLocalCharacter());
        var separation = qp is { } a && fp is { } b ? Math.Round(Distance(a, b), 1) : (double?)null;
        var fromQuarry = qp is { } c && at is { } d ? Math.Round(Distance(c, d), 2) : (double?)null;
        var ledger = state.Capture().Ledger;
        var detail = new Dictionary<string, object?>
        {
            ["quarryFound"] = quarry is not null,
            ["foundryFound"] = foundry is not null,
            ["quarryKey"] = quarry?.Key,
            ["foundryKey"] = foundry?.Key,
            ["separationMeters"] = separation,
            ["characterToQuarryMeters"] = fromQuarry,
            ["ledgerMode"] = ledger?.Mode.ToString(),
            ["exchange"] = ledger?.Exchange is not null,
            ["quarryOre"] = Ore(quarry),
            ["foundryOre"] = Ore(foundry),
            ["scanTruncated"] = scanTruncated,
            ["rays"] = rayRows,
            ["rayError"] = rayError
        };
        var ok = quarry?.Key is not null && foundry?.Key is not null && separation >= MinSeparationMeters &&
            fromQuarry <= SeedCharacterMaxMeters && ledger is { Mode: WorldLedgerMode.Active, Exchange: null } && !scanTruncated;
        cfg.WriteEvent("visibleSeed", ok ? null : "SeedIncomplete", detail);
    }

    // ==== SURVEY WRITES ==============================================================================================
    // Every world write of the seed is in this region, each method starts with the Survey guard, and the region is entered
    // only through SurveyTimeline (called only in VisibleSeed). The contract test LedgerVisibleGuardTests pins this.

    private void SurveyTimeline()
    {
        if (!Survey) return;
        if (Volatile.Read(ref finished) != 0) return;
        switch (stage)
        {
            case 0:
                Step("spawn", Spawn);
                Next(1);
                break;
            case 1:
                Step("teleport", () => TeleportTo(Quarry));
                Next(2);
                break;
            case 2:
                if (InStage < SeedRecordAfterTicks) break;
                Step("record", SeedRecord);
                Complete();
                break;
        }
    }

    private void Spawn()
    {
        if (!Survey) return;
        var detail = new Dictionary<string, object?>();
        try
        {
            var prefabs = server.TryGet<IGridPrefabProvider>();
            var cargo = Prefab(Cargo150ServerPrefab);
            detail["cargoPrefabFound"] = cargo is not null;
            detail["rayState"] = Volatile.Read(ref rayState);
            detail["rayError"] = rayError;
            detail["chosenFrame"] = chosenFrame;
            if (Volatile.Read(ref rayState) != 2 || prefabs?.GridPrefab is null || cargo is null || chosenFrame < 0 || quarrySurface is not { } surface)
            {
                detail["prerequisite"] = false;
                return;
            }
            var forward = frameForwards[chosenFrame];
            var quarry = LedgerSpikeNative.SpawnBlocks(server, prefabs.GridPrefab, Nudge(surface), F(forward), F(frameUp), QuarryGrid,
                BodyArgs.Motion.Static, BlocksFor(QuarryGrid, cargo)!);
            detail["quarryInScene"] = server.IsEntityInScene(quarry);
            var far = Offset(surface, forward, FoundryForward, frameUp, 0);
            if (SampledSurface(far, detail) is not { } site)
            {
                detail["foundrySurface"] = false;
                return;
            }
            foundrySurface = site;
            var foundry = LedgerSpikeNative.SpawnBlocks(server, prefabs.GridPrefab, Nudge(Offset(site, frameUp, -NudgeCentre, frameUp, 0)), F(forward), F(frameUp),
                FoundryGrid, BodyArgs.Motion.Static, BlocksFor(FoundryGrid, cargo)!);
            detail["foundryInScene"] = server.IsEntityInScene(foundry);
            detail["foundryToQuarryMeters"] = Math.Round(Distance(site, surface), 1);
        }
        finally { cfg.WriteEvent("visibleSpawn", null, detail); }
    }

    /// <summary>The blocks of one fixture grid: a lone port at cell 0.</summary>
    private IReadOnlyList<LedgerSpikeNative.SpawnBlock>? BlocksFor(string grid, PrefabDefinition cargo)
    {
        if (!Survey) return null;
        return grid switch
        {
            QuarryGrid => [new(Vector3I.Zero, cargo, QuarryPort)],
            FoundryGrid => [new(Vector3I.Zero, cargo, FoundryPort)],
            _ => null
        };
    }

    /// <summary>Moves the local (live) character beside the quarry port, on the ground.</summary>
    private void TeleportTo(string stationId)
    {
        if (!Survey) return;
        var character = Characters().FirstAlive;
        var site = stationId == Quarry ? quarrySurface : foundrySurface;
        if (character is null || Transform(character) is not { } before || site is not { } surface || chosenFrame < 0)
        {
            cfg.WriteEvent("visibleTeleport", "Prerequisite", new Dictionary<string, object?> { ["to"] = stationId });
            return;
        }
        var x = GridAxis(frameForwards[chosenFrame], frameUp, new Vector3(1, 0, 0));
        var target = Offset(surface, x, -TeleportBeside, frameUp, stationId == Quarry ? QuarryTeleportUp : FoundryTeleportUp);
        var from = Math.Round(Distance(before.Position, target), 1);
        DevCharacterPlacement.Teleport(character, target, before.Orientation);
        var after = Position(character);
        cfg.WriteEvent("visibleTeleport", null, new Dictionary<string, object?>
        {
            ["to"] = stationId,
            ["fromMeters"] = from,
            ["afterFromTargetMeters"] = after is { } a ? Math.Round(Distance(a, target), 3) : null
        });
    }

    // ==== END SURVEY WRITES ==========================================================================================

    // ==== VISIBLE WRITES =============================================================================================
    // Every world write of the visible run is in this region, each method starts with the Visible guard, and the region is
    // entered only through HandleRequest (called only in Visible). Each runs once per new request sequence number. The
    // contract test LedgerVisibleGuardTests pins this.

    private void HandleRequest()
    {
        if (!Visible) return;
        if (cfg.ReadVisibleRequest() is not { } text) return;
        VisibleRequest? request;
        try { request = JsonSerializer.Deserialize<VisibleRequest>(text, RequestJson); }
        catch (JsonException) { request = null; }
        if (request is null || request.Seq <= lastRequestSeq) return;
        lastRequestSeq = request.Seq;
        var detail = new Dictionary<string, object?> { ["seq"] = request.Seq, ["op"] = request.Op, ["units"] = request.Units, ["tick"] = ticks };
        switch (request.Op)
        {
            case "teleport-quarry":
                MoveBeside(Quarry, detail);
                break;
            case "teleport-foundry":
                MoveBeside(Foundry, detail);
                break;
            case "haul":
                Haul(request.Units, detail);
                break;
            default:
                detail["error"] = "UnknownOp";
                break;
        }
        lastRequest = detail;
        cfg.WriteEvent("visibleRequest", detail.TryGetValue("error", out var error) ? error as string : null, detail);
    }

    /// <summary>Moves the local (live) character beside a port, on the ground: W4's spot (3 m along the grid's -X, a little
    /// above the pad), taken from the port grid's own transform.</summary>
    private void MoveBeside(string stationId, Dictionary<string, object?> detail)
    {
        if (!Visible) return;
        var character = Characters().FirstAlive;
        var port = FindPort(stationId == Quarry ? QuarryPort : FoundryPort);
        if (character is null || Transform(character) is not { } before || port is not { } hit || Transform(hit.Grid) is not { } grid)
        {
            detail["error"] = "Prerequisite";
            return;
        }
        var x = Unit(grid.Orientation * new Vector3(1, 0, 0));
        var up = Unit(grid.Orientation.GetUp());
        var target = Offset(grid.Position, x, -TeleportBeside, up, stationId == Quarry ? QuarryTeleportUp : FoundryTeleportUp);
        detail["fromMeters"] = Math.Round(Distance(before.Position, target), 1);
        DevCharacterPlacement.Teleport(character, target, before.Orientation);
        var after = Position(character);
        detail["afterFromTargetMeters"] = after is { } a ? Math.Round(Distance(a, target), 3) : null;
        detail["afterFromPortMeters"] = after is { } b && BlockPosition(hit) is { } p ? Math.Round(Distance(b, p), 2) : null;
    }

    /// <summary>The Dev haul stand-in: the bought units leave the quarry port and the same number arrive in the foundry port
    /// (the player would carry them). The deposit runs only after a withdrawal of exactly that many.</summary>
    private void Haul(long units, Dictionary<string, object?> detail)
    {
        if (!Visible) return;
        detail["label"] = HaulLabel;
        var ore = Item(IronOre);
        var quarry = FindPort(QuarryPort);
        var foundry = FindPort(FoundryPort);
        var quarryBefore = Ore(quarry);
        var foundryBefore = Ore(foundry);
        detail["quarryOreBefore"] = quarryBefore;
        detail["foundryOreBefore"] = foundryBefore;
        if (units is <= 0 or > MaxHaulUnits || ore is null || quarry is not { } from || foundry is not { } to || quarryBefore < units || foundryBefore is null)
        {
            detail["error"] = "Prerequisite";
            return;
        }
        var withdrawn = LedgerSpikeNative.Withdraw(from.Inventory, ore, units);
        detail["withdrawn"] = withdrawn;
        var quarryAfter = Ore(quarry);
        detail["quarryOreAfter"] = quarryAfter;
        if (withdrawn != units || quarryAfter != quarryBefore - units)
        {
            detail["error"] = "WithdrawMismatch";
            return;
        }
        var deposited = LedgerSpikeNative.Deposit(to.Inventory, ore, units);
        detail["deposited"] = deposited;
        detail["foundryOreAfter"] = Ore(foundry);
        if (deposited != units) detail["error"] = "DepositMismatch";
    }

    // ==== END VISIBLE WRITES =========================================================================================

    /// <summary>
    /// Server scene (the planet tracker's list is DCS-thread only): the planet surface under a world point, from the
    /// closest planet's analytic shape sample (no physics, no voxel storage read), or null. Read-only.
    /// </summary>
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
            var result = WorldTransform.Transform((Vector3D)surfaceLocal, planet.Transform);
            detail["planet"] = "sampled";
            detail["sampleDropMeters"] = Math.Round(Distance(world, result), 2);
            return result;
        }
        catch (Exception ex)
        {
            detail["planet"] = "error:" + ex.GetType().Name;
            return null;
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
        cfg.WriteEvent(phase, error, new Dictionary<string, object?> { ["ticks"] = ticks, ["stage"] = stage, ["published"] = Interlocked.Read(ref published) });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        timer?.Dispose();
        ui.Dispose();
        cfg.WriteEvent("visibleDisposed", null, new Dictionary<string, object?>
        {
            ["mode"] = cfg.Spike,
            ["ticks"] = ticks,
            ["published"] = Interlocked.Read(ref published),
            ["lastRequestSeq"] = lastRequestSeq
        });
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------
    private static PrefabDefinition? Prefab(Guid id)
    {
        var definitions = Singleton<DefinitionManager>.Instance;
        return definitions is not null && definitions.TryGetDefinition<PrefabDefinition>(id, out var prefab) ? prefab : null;
    }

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

    private static ItemDefinition? Item(Guid id)
    {
        var definitions = Singleton<DefinitionManager>.Instance;
        return definitions is not null && definitions.TryGetDefinition<ItemDefinition>(id, out var item) ? item : null;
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
