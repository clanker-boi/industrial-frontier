using System.Diagnostics;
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
using Keen.VRage.Core.Game.GameSystems.GameTimes;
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

// DEV/TEST ONLY (R01 W4 "two-station loop", docs/releases/R01-WRAPUP.md item A1). Test-only ledger driver, never shipped,
// never linked into the contract tests. Like the W2 and W3 probes it drives the PRODUCT Exchange path, hidden: its own
// ExchangeHost over the Dev retail provider (LifecyclePlugin.DevExchangeProvider), so every set-up, bind and trade passes
// ExchangeHost's gates, the ledger command and the N1c port adapter's one write.
//
// W4Survey (a fresh, disposable SurvivalNOFTUE world, ledger initialized by the driver): spawns the quarry port (a lone
//   Cargo150 on its own static grid on the ground) and, 2.3 km away along the frame, the foundry port (a lone Cargo150 on its
//   own static grid, centred on the planet's sampled surface there, so the engine's one-shot anchor test finds voxel under
//   it, as the S8 follow-up's surface spawn did). It sets the Exchange up once the game clock is past
//   one economy period (amendment 7: stock must still be at the defaults), binds the quarry through the host, tries to bind
//   the far foundry port from the quarry (out of range), buys at the quarry, buys in two halves and sells back (round trip),
//   provokes the insufficient-credits and insufficient-units refusals, takes the bought goods out of the quarry port and
//   teleports beside the foundry port (the Dev haul stand-in, stated as such), binds the foundry through the host, puts the goods into the
//   foundry port, sells them, provokes the insufficient-stock and station-room refusals, teleports back, fills the receipt
//   ring to 1,024 with real one-unit host trades (a Dev lever: a chain of quarry trades through the probe's host), times host
//   trades and economy ticks with the full ring, fills the quarry port to its
//   mass limit (receiving-capacity refusal), waits until two or more economy ticks have passed since the delivery, and saves.
// W4Copy (a COPY of the survey save under a new run name, never saved): checks that both bindings, the ring and the account
//   are as the survey left them, that both ports resolve and read Isolated, and sells one unit at the quarry.
//
// Every world write of the probe itself (spawns, the haul's withdraw and deposit, the room seeds and teleports) sits in the
// SURVEY WRITES region and goes through LedgerSpikeNative or DevCharacterPlacement; the ring fill's trades sit there too.
// Ledger writes happen only through the product host (set-up, binds, trades); the economy tick is the product's own
// scheduler, which the probe also calls, timed, at period boundaries (idempotent by design). No Harmony, no patching, no
// reflection. Observations go to ledger-observations.jsonl only.

/// <summary>
/// Every 2 s it queues ONE engine-queue read (the panel's CapturePorts, timed) and then ONE server-scene continuation, like
/// the W3 probe. Host submissions complete asynchronously; the timeline waits for each before the next step. Near each
/// economy period boundary of every other period a 50 ms poller times the product scheduler's TryTick on the server scene;
/// the other periods are left to the shipped driver alone.
/// </summary>
internal sealed class LedgerW4Probe(LedgerDriverConfig cfg, LedgerSessionState state, Session server, Action done) : ILedgerUiProbe
{
    internal const string Prefix = "IF-W4-";
    internal const string QuarryGrid = Prefix + "Q";
    internal const string QuarryPort = Prefix + "QP";
    internal const string FoundryGrid = Prefix + "F";
    internal const string FoundryPort = Prefix + "FP";
    internal const string Quarry = "quarry";
    internal const string Foundry = "foundry";
    internal const string HaulLabel = "devHaulStandIn";
    private static readonly Guid IronOre = LedgerSpikeProbe.IronOre;
    private static readonly Guid Cargo150ServerPrefab = LedgerSpikeProbe.Cargo150ServerPrefab;
    private const int TickSeconds = 2;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(TickSeconds);
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan MinSettle = TimeSpan.FromSeconds(10);
    private const double SettleMeters = 0.05;
    private const int SettleTicks = 3;
    private const double RayAbove = 10;
    private const double RayLength = 30;
    // Cells (0.25 m): a Cargo150 spans six cells.
    private const int Spacing = 6;
    private const double QuarryX = -8;
    private const double TeleportBeyondQuarry = 3;
    private const double TeleportUp = 1.5;
    // The foundry site: FoundryForward metres along the chosen frame's forward from the quarry's surface hit, projected onto
    // the planet's sampled surface (VoxelPlanetComponent.QuerySurfacePosition, an analytic shape sample: voxel physics is not
    // generated 2.3 km away, so no ray can find it). The character lands FoundryTeleportUp above the sample (the sample and
    // the voxel mesh may differ by a fraction of a metre; a short drop is harmless).
    internal const double FoundryForward = 2300;
    private const double FoundryTeleportUp = 2.5;
    // Nudge only moves up (at most 0.3 m): the foundry starts this far below the sample, so it stays centred on it.
    private const double NudgeCentre = 0.15;
    // Ten foundry economy ticks of consumption (5 a tick): the seed's margin over the station's room.
    private const long StationRoomMargin = 50;
    // The economy clock must be past one period before set-up, so a catch-up would show in the stock.
    internal const int SetUpMinFrameSeconds = 70;
    private const int SettleSeconds = 60;
    private const int SettleGiveUpTicks = 70;
    private const int PendingTimeoutTicks = 8;
    private const int StreamTicks = 3;
    // A port read that fails right after a 2.3 km teleport (the grid not resolvable yet) is retried for this many ticks.
    private const int FillPortRetryTicks = 10;
    // The copy waits this many ticks for both ports to resolve before its first read.
    private const int CopyPortsGiveUpTicks = 15;
    internal const long HaulUnits = 60;
    internal const long SplitUnits = 5;
    internal const long RoundTripUnits = 2 * SplitUnits;
    internal const int BidTicks = 2;
    private const int BidWaitGiveUpTicks = 90;
    // The ring fill: one host trade at a time, chained from each completion, given up after RingFillMaxTicks probe ticks; a
    // limit with FillLimitSlack (an economy tick between an order and its settlement moves the price by a few cents), and
    // at most FillStaleRetries resubmissions after a StaleRevision (the tick published in between).
    private const int RingFillMaxTicks = 80;
    private const decimal FillLimitSlack = 1.00m;
    private const int FillStaleRetries = 16;
    private const int RingNearFullFrom = StationExchange.MaxReceipts - 64;
    // Boundary poller: armed when the next period boundary is at most PollLeadMs away, polls every PollMs, gives up after PollGiveUpMs.
    private const long PollLeadMs = 3_000;
    private const int PollMs = 50;
    private const long PollGiveUpMs = 6_000;
    internal const int SurveyMaxTicks = 235;
    internal const int CopyMaxTicks = 75;
    private const int MaxGrids = 512;
    private const int MaxScanBlocks = 40_000;
    private const int MaxSamples = 64;
    private const int MaxTimings = 4_096;

    private readonly Stopwatch wall = new();
    private readonly object gate = new();
    private readonly IExchangePortProvider provider = LifecyclePlugin.DevExchangeProvider;
    private ExchangeHost? host;
    private Timer? timer;
    private Timer? poller;
    private int disposed;
    private int queued;
    private int pollQueued;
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
    private int captureCalls;
    // Timeline.
    private int stage;
    private int stageTick;
    private string? pending;
    private int pendingTick;
    private ulong nonce = (ulong)Random.Shared.NextInt64(1, long.MaxValue);
    private int providerFirstTick = -1;
    private readonly Dictionary<string, string?> previewRefusals = new(StringComparer.Ordinal);
    private string? quarryKey;
    private string? foundryKey;
    private decimal? quote10;
    private decimal? creditsQuoteTotal;
    private long stationRoomUnits;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> completedOffScene = new();
    private readonly Dictionary<string, Dictionary<string, object?>> results = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, object?>> checks = new(StringComparer.Ordinal);
    private readonly List<Dictionary<string, object?>> presenceSamples = [];
    private readonly List<string> hostReports = [];
    private Dictionary<string, object?>? setUpFacts;
    private Dictionary<string, object?>? firstRead;
    private Dictionary<string, object?>? atEnd;
    private Dictionary<string, object?>? afterTicks;
    // Sticky: a fixture lookup stopped at MaxGrids or MaxScanBlocks, so a missing fixture may be unseen.
    private bool fixtureScanTruncated;
    // Economy observations (server scene, under gate).
    private long setUpTick = -1;
    private long previousTick = -1;
    private int economySamples;
    private int tickAheadSamples;
    private int tickLagSamples;
    private int tickBackwardsSamples;
    private long tickMaxStep;
    private long tickSteps;
    private int advancedSeen;
    private int advancedNotSingle;
    private int driverAdvanced;
    private int staleRetries;
    private readonly HashSet<string> staleRetried = [];
    private int fillPortRetries;
    private int fillPortFailStreak;
    private EconomyTickResult? lastDriverResult;
    private long pollBoundaryMs = -1;
    private long pollStartedMs;
    private int pollTimeouts;
    private readonly List<(string Outcome, bool FullRing, double Ms)> tickTimings = [];
    private readonly List<Dictionary<string, object?>> tickRows = [];
    // Panel capture timing (engine queue): under captureTimes' own lock.
    private readonly List<(bool FullRing, double Ms)> captureTimes = [];
    // Ring fill.
    private int ringFillTicks;
    private int ringFillTrades;
    private int ringFillFailures;
    private int ringFillStale;
    private bool fillInFlight;
    private string? ringFillError;
    private bool ringFillDone;
    private TradeSide? lastFillSide;
    private readonly List<(int Receipts, double Ms)> fillTimes = [];
    private int bidWaitTicks;

    private bool Survey => cfg.Spike == LedgerDriverConfig.SpikeW4Survey;
    private bool Copy => cfg.Spike == LedgerDriverConfig.SpikeW4Copy;
    private int MaxTicks => Survey ? SurveyMaxTicks : CopyMaxTicks;

    public void Start()
    {
        host = ExchangeHost.ForProvider(provider, Report);
        cfg.WriteEvent("spikeStart", null, new Dictionary<string, object?>
        {
            ["mode"] = cfg.Spike,
            ["hostBuilt"] = host is not null,
            ["tradingOptIn"] = PlayerDiagnostics.Settings.IFExchangeTrading,
            ["commandsPaused"] = LedgerRuntime.CommandsPaused
        });
        wall.Start();
        timer = new Timer(_ => Queue(), null, Interval, Interval);
    }

    private void Report(string message)
    {
        lock (hostReports) if (hostReports.Count < MaxSamples) hostReports.Add(message);
        cfg.WriteEvent("w4HostReport", null, new Dictionary<string, object?> { ["message"] = Trim(message) });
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
                    CaptureLikeThePanel();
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

    /// <summary>Engine queue: the panel's port read, timed, split by whether the receipt ring is full.</summary>
    private void CaptureLikeThePanel()
    {
        if (host is null || Volatile.Read(ref readyTick) < 0 ||
            state.Capture().Ledger is not { Exchange: not null } ledger) return;
        Interlocked.Increment(ref captureCalls);
        var clock = Stopwatch.StartNew();
        host.CapturePorts(ledger, state.SessionGeneration);
        var ms = clock.Elapsed.TotalMilliseconds;
        lock (captureTimes)
            if (captureTimes.Count < MaxTimings) captureTimes.Add((ledger.Exchange.Receipts?.Length == StationExchange.MaxReceipts, ms));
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
            var character = FindLocalCharacter();
            var timedOut = wall.Elapsed > ReadyTimeout;
            if (Survey)
            {
                TrackSettle(character);
                var settled = character is not null && stableTicks >= SettleTicks && wall.Elapsed >= MinSettle;
                if (!timedOut && !settled) return;
                if (Volatile.Read(ref rayState) == 0 && Frame(character)) { RequestRays(); return; }
                if (Volatile.Read(ref rayState) == 1 && !timedOut) return;
            }
            else if (!timedOut && (character is null || FindPort(QuarryPort) is null)) return;
            readyTick = ticks;
            stageTick = ticks;
            cfg.WriteEvent("w4Ready", null, new Dictionary<string, object?>
            {
                ["mode"] = cfg.Spike,
                ["ticks"] = ticks,
                ["elapsedMs"] = wall.ElapsedMilliseconds,
                ["characterFound"] = character is not null,
                ["timedOut"] = timedOut,
                ["ledgerMode"] = state.Mode.ToString(),
                ["revision"] = state.Capture().Revision,
                ["exchange"] = state.Capture().Ledger?.Exchange is not null,
                ["frameSeconds"] = FrameMs() is { } f ? f / 1000 : null
            });
        }
        else if (pending is not null && ticks - pendingTick > PendingTimeoutTicks)
        {
            results[pending] = new Dictionary<string, object?> { ["label"] = pending, ["outcome"] = "noCompletion" };
            cfg.WriteEvent("w4Result", "NoCompletion", results[pending]);
            pending = null;
        }
        Step("economy", SampleEconomy);
        if (Survey) SurveyTimeline();
        else CopyTimeline();
        if (Volatile.Read(ref finished) == 0 && ticks - readyTick >= MaxTicks)
        {
            cfg.WriteEvent("w4Timeline", "WindowEnded", new Dictionary<string, object?> { ["stage"] = stage, ["pending"] = pending });
            Complete();
        }
    }

    private void Step(string what, Action run)
    {
        try { run(); }
        catch (Exception ex)
        {
            cfg.WriteEvent("spikeStepError", ex.GetType().Name, new Dictionary<string, object?> { ["spike"] = "W4-" + what, ["message"] = Trim(ex.Message) });
        }
    }

    private void Next(int next)
    {
        stage = next;
        stageTick = ticks;
    }

    private int InStage => ticks - stageTick;

    // ---- Copy timeline (reads and one host trade; no probe world write) -----------------------------------------------
    private void CopyTimeline()
    {
        if (!Copy || pending is not null || Volatile.Read(ref finished) != 0) return;
        switch (stage)
        {
            case 0:
            {
                var both = FindPort(QuarryPort) is not null && FindPort(FoundryPort) is not null;
                if (!both && InStage <= CopyPortsGiveUpTicks) break;
                if (!both) cfg.WriteEvent("w4Timeline", "CopyPortsNotResolved", null);
                Step("firstRead", FirstRead);
                Next(1);
                break;
            }
            case 1:
            {
                var settled = (ticks - providerFirstTick) * TickSeconds >= SettleSeconds && Observe(quarryKey).Writers == nameof(PortWriters.Isolated);
                if (!settled && InStage <= SettleGiveUpTicks) break;
                if (!settled) cfg.WriteEvent("w4Timeline", "QuarryNeverIsolated", new Dictionary<string, object?> { ["where"] = "copy" });
                Next(2);
                break;
            }
            case 2:
                Step("copyPorts", () => PortCheck("copyPorts"));
                Step("presence", () => Presence("copy", Quarry));
                Next(3);
                break;
            case 3:
                Step("copySell", () => Trade("copySell", Quarry, TradeSide.Sell, 1));
                Next(4);
                break;
            case 4:
                Step("end", () => AtEnd("copy"));
                Complete();
                break;
        }
    }

    // ---- reads ------------------------------------------------------------------------------------------------------
    private readonly record struct PortHit(Entity Grid, CubeBlockComponent Block, InventoryComponent Inventory, string? Key);

    /// <summary>Every named W4 container (by block debug name) on a W4 grid, wherever it is, with its port key computed the
    /// way the product does.</summary>
    private Dictionary<string, PortHit> Ports()
    {
        var hits = new Dictionary<string, PortHit>(StringComparer.Ordinal);
        int grids = 0, blocks = 0;
        foreach (Entity grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++grids > MaxGrids || blocks > MaxScanBlocks) { fixtureScanTruncated = true; break; }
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
        if (blocks > MaxScanBlocks) fixtureScanTruncated = true;
        return hits;
    }

    private PortHit? FindPort(string blockName) => Ports().TryGetValue(blockName, out var hit) ? hit : null;

    private PortHit? FindPortByKey(string key) => Ports().Values.Where(p => p.Key == key).Select(p => (PortHit?)p).FirstOrDefault();

    private WorldExchange? Exchange => state.Capture().Ledger?.Exchange;

    private string? BoundKey(string stationId) => Exchange?.Ports.FirstOrDefault(p => p.StationId == stationId)?.PortKey;

    private FrontierStation? Station(string stationId) => state.Capture().Ledger?.State.Stations.FirstOrDefault(s => s.Id == stationId);

    private static decimal? Ore(PortHit? port) =>
        port?.Inventory is { } inventory && Item(IronOre) is { } ore ? (decimal)inventory.CountItem(ore) : null;

    private long? FrameMs()
    {
        var time = server.TryGet<IGameTime>();
        return time is null ? null : time.FrameTime.Ticks / TimeSpan.TicksPerMillisecond;
    }

    private Vector3D? BlockPosition(PortHit? hit) => hit is { } port ? port.Block.Grid?.GetWorldTransform(port.Block.AABB.Min).Position : null;

    /// <summary>One provider read of a port, as the host makes it: the writers verdict and the failure, if any. Before the
    /// Exchange is set up it reads the provider's own commodity (this also starts the provider's settle clock).</summary>
    private (string? Writers, string? Failure, bool Resolved, decimal? Units) Observe(string? key)
    {
        var item = Exchange?.ItemDefinitionId ?? provider.CommodityDefinitionId(server);
        if (key is null || item is null) return (null, "noKeyOrItem", false, null);
        if (providerFirstTick < 0) providerFirstTick = ticks;
        var port = provider.PortFor(server, key);
        if (port is null) return (null, "notResolved", false, null);
        var read = port.Observe(key, item);
        return (read.Observation?.Writers.ToString(), read.Failure, true, read.Observation?.Amount(item));
    }

    private void Check(string name, Dictionary<string, object?> detail)
    {
        detail["check"] = name;
        detail["since"] = ticks - readyTick;
        checks[name] = detail;
        cfg.WriteEvent("w4Check", null, detail);
    }

    /// <summary>Both ports from where the character stands: resolved, writers, units, and the distance between them.</summary>
    private void PortCheck(string name)
    {
        quarryKey ??= BoundKey(Quarry) ?? FindPort(QuarryPort)?.Key;
        foundryKey ??= BoundKey(Foundry) ?? FindPort(FoundryPort)?.Key;
        var quarry = Observe(quarryKey);
        var foundry = Observe(foundryKey);
        var q = BlockPosition(FindPort(QuarryPort));
        var f = BlockPosition(FindPort(FoundryPort));
        Check(name, new Dictionary<string, object?>
        {
            ["quarryKey"] = quarryKey,
            ["foundryKey"] = foundryKey,
            ["quarryResolved"] = quarry.Resolved,
            ["quarryWriters"] = quarry.Writers,
            ["quarryFailure"] = quarry.Failure,
            ["quarryUnits"] = quarry.Units,
            ["foundryResolved"] = foundry.Resolved,
            ["foundryWriters"] = foundry.Writers,
            ["foundryFailure"] = foundry.Failure,
            ["foundryUnits"] = foundry.Units,
            ["portSeparationMeters"] = q is { } a && f is { } b ? Math.Round(Distance(a, b), 1) : null,
            ["quarryKeyMatchesPort"] = quarryKey is not null && FindPort(QuarryPort)?.Key == quarryKey,
            ["foundryKeyMatchesPort"] = foundryKey is not null && FindPort(FoundryPort)?.Key == foundryKey
        });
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

    /// <summary>Presence as the product measures it for a station's port.</summary>
    private void Presence(string when, string stationId)
    {
        var key = BoundKey(stationId) ?? (stationId == Quarry ? quarryKey : foundryKey);
        var measured = key is null ? null : provider.MeasurePresence(server, key);
        var row = new Dictionary<string, object?>
        {
            ["when"] = when,
            ["station"] = stationId,
            ["since"] = ticks - readyTick,
            ["key"] = key,
            ["measuredMeters"] = measured is null ? null : Math.Round(measured.DistanceMeters, 3)
        };
        if (presenceSamples.Count < MaxSamples) presenceSamples.Add(row);
        cfg.WriteEvent("w4Presence", null, row);
    }

    // ---- the economy tick (reads; the product scheduler's TryTick, timed) -------------------------------------------
    private LedgerSessionComponent? Component() => server.SessionComponents.TryGet<LedgerSessionComponent>();

    /// <summary>
    /// Every probe tick after set-up: the ledger Tick against the clock's target (never ahead, never more than one period
    /// behind, never more than one step between samples), the product driver's newest result (one tick applied, none
    /// skipped), one timed TryTick (NotDue unless a boundary just passed), and the boundary poller.
    /// </summary>
    private void SampleEconomy()
    {
        if (setUpTick < 0 || state.Capture().Ledger is not { Exchange: { } exchange } ledger || FrameMs() is not { } frameMs) return;
        var period = exchange.Clock.PeriodMilliseconds;
        var tick = ledger.State.Tick;
        var target = frameMs / period;
        economySamples++;
        if (tick > target) tickAheadSamples++;
        if (tick < target - 1) tickLagSamples++;
        if (previousTick >= 0)
        {
            var step = tick - previousTick;
            if (step > tickMaxStep) tickMaxStep = step;
            if (step > 0) tickSteps += step;
            if (step < 0) tickBackwardsSamples++;
        }
        previousTick = tick;
        if (Component()?.LastEconomyTick is { } last && !ReferenceEquals(last, lastDriverResult))
        {
            lastDriverResult = last;
            if (last.Outcome == EconomyTickOutcome.Advanced) Advanced(last, "driver");
        }
        // Alternate periods: the probe calls the scheduler (timed) only while the next tick is odd, so every even tick is
        // the shipped driver's alone (its 2 s timer would otherwise lose nearly every boundary to the 50 ms poller).
        if (ProbePeriod(tick)) TimedTick("probeTick");
        ArmPoller(frameMs, ledger.State.Tick, period);
    }

    private static bool ProbePeriod(long tick) => (tick + 1) % 2 == 1;

    private void Advanced(EconomyTickResult result, string by)
    {
        advancedSeen++;
        if (by == "driver") driverAdvanced++;
        if (result.TicksApplied != 1 || result.TicksSkipped != 0) advancedNotSingle++;
        if (tickRows.Count < MaxSamples)
            tickRows.Add(new Dictionary<string, object?>
            {
                ["by"] = by,
                ["applied"] = result.TicksApplied,
                ["skipped"] = result.TicksSkipped,
                ["tickBefore"] = result.TickBefore,
                ["tickAfter"] = result.TickAfter,
                ["elapsedMs"] = result.ElapsedMilliseconds
            });
    }

    /// <summary>Server scene: one TryTick of the product scheduler, timed, with the ring size it ran against.</summary>
    private void TimedTick(string where)
    {
        if (Component()?.EconomyScheduler is not { } scheduler) return;
        var receipts = Exchange?.Receipts?.Length ?? 0;
        var clock = Stopwatch.StartNew();
        var result = scheduler.TryTick();
        var ms = clock.Elapsed.TotalMilliseconds;
        if (tickTimings.Count < MaxTimings) tickTimings.Add((result.Outcome.ToString(), receipts == StationExchange.MaxReceipts, ms));
        if (result.Outcome == EconomyTickOutcome.Advanced)
        {
            Advanced(result, where);
            cfg.WriteEvent("w4TickTimed", null, new Dictionary<string, object?>
            {
                ["where"] = where,
                ["ms"] = Math.Round(ms, 3),
                ["receipts"] = receipts,
                ["tickAfter"] = result.TickAfter,
                ["payloadBytes"] = state.Capture().Payload?.Length
            });
        }
    }

    /// <summary>Starts the 50 ms boundary poller when the next period boundary is at most PollLeadMs away.</summary>
    private void ArmPoller(long frameMs, long tick, long period)
    {
        if (poller is not null || Volatile.Read(ref finished) != 0 || !ProbePeriod(tick)) return;
        var boundary = (tick + 1) * period;
        var until = boundary - frameMs;
        if (until <= 0 || until > PollLeadMs) return;
        pollBoundaryMs = boundary;
        pollStartedMs = wall.ElapsedMilliseconds;
        poller = new Timer(_ => QueuePoll(), null, 0, PollMs);
    }

    private void QueuePoll()
    {
        if (Volatile.Read(ref disposed) != 0 || Volatile.Read(ref finished) != 0 ||
            Interlocked.CompareExchange(ref pollQueued, 1, 0) != 0) return;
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
                        try { lock (gate) PollBoundary(); }
                        catch (Exception ex) { Fail(ex, "poll"); }
                        finally { Interlocked.Exchange(ref pollQueued, 0); }
                    });
                }
                catch (Exception ex)
                {
                    Fail(ex, "pollQueue");
                    Interlocked.Exchange(ref pollQueued, 0);
                }
            });
            submitted = true;
        }
        catch (Exception ex) { Fail(ex, "pollEnqueue"); }
        finally { if (!submitted) Interlocked.Exchange(ref pollQueued, 0); }
    }

    /// <summary>Server scene, under gate: once the clock reaches the boundary, one timed TryTick, then the poller stops.</summary>
    private void PollBoundary()
    {
        if (Volatile.Read(ref disposed) != 0 || Volatile.Read(ref finished) != 0 || poller is null) return;
        if (!server.Scene.IsCurrentThreadDCS() || server.IsUnloading) return;
        if (FrameMs() is { } frameMs && frameMs >= pollBoundaryMs)
        {
            TimedTick("boundary");
            StopPoller();
        }
        else if (wall.ElapsedMilliseconds - pollStartedMs > PollGiveUpMs)
        {
            pollTimeouts++;
            StopPoller();
        }
    }

    private void StopPoller()
    {
        poller?.Dispose();
        poller = null;
    }

    // ---- host submissions -------------------------------------------------------------------------------------------
    private void Pending(string label)
    {
        pending = label;
        pendingTick = ticks;
    }

    /// <summary>Host completions run on the server scene, except an early refusal, which completes synchronously on the
    /// engine queue: hop it to the server scene.</summary>
    private void OnServerScene(string label, Action run)
    {
        void Guarded()
        {
            try { run(); }
            catch (Exception ex)
            {
                cfg.WriteEvent("spikeStepError", ex.GetType().Name, new Dictionary<string, object?> { ["spike"] = "W4-completion-" + label, ["message"] = Trim(ex.Message) });
            }
        }
        if (server.Scene.IsCurrentThreadDCS()) Guarded();
        else
        {
            completedOffScene.Enqueue(label);
            server.Scene.MoveToDCS().OnCompleted(Guarded);
        }
    }

    private void Completed(string label, Dictionary<string, object?> detail, string? error)
    {
        lock (gate)
        {
            detail["label"] = label;
            detail["sinceCompleted"] = readyTick < 0 ? null : ticks - readyTick;
            detail["onServerScene"] = server.Scene.IsCurrentThreadDCS();
            results[label] = detail;
            cfg.WriteEvent("w4Result", error, detail);
            if (pending == label) pending = null;
        }
    }

    /// <summary>The product set-up. Its completion runs in the same server-scene continuation as the command, so the facts
    /// recorded there (Tick, the clock, both stations' stock) are the state right after set-up (amendment 7).</summary>
    private void SetUp()
    {
        if (host is null) { results["setUp"] = new() { ["label"] = "setUp", ["outcome"] = "noHost" }; return; }
        Pending("setUp");
        host.SubmitSetUp(new ExchangeSetUpRequest(state.SessionGeneration, state.Capture().Revision), () => true, result => OnServerScene("setUp", () =>
        {
            var ledger = result?.Snapshot?.Ledger;
            var frameMs = FrameMs();
            var period = ledger?.Exchange?.Clock.PeriodMilliseconds;
            if (result is { Accepted: true } && ledger is not null)
            {
                setUpTick = ledger.State.Tick;
                previousTick = setUpTick;
                setUpFacts = new Dictionary<string, object?>
                {
                    ["tick"] = ledger.State.Tick,
                    ["target"] = frameMs is { } f && period is { } p ? f / p : null,
                    ["frameSeconds"] = frameMs is { } s ? Math.Round(s / 1000.0, 3) : null,
                    ["periodMs"] = period,
                    ["quarryStock"] = ledger.State.Stations.FirstOrDefault(s => s.Id == Quarry)?.Stock,
                    ["foundryStock"] = ledger.State.Stations.FirstOrDefault(s => s.Id == Foundry)?.Stock,
                    ["consumed"] = ledger.State.Consumed,
                    ["foundryConsumption"] = ledger.State.Stations.FirstOrDefault(s => s.Id == Foundry)?.ConsumptionPerTick,
                    ["credits"] = ledger.State.Credits,
                    ["revision"] = ledger.Revision
                };
                cfg.WriteEvent("w4SetUp", null, setUpFacts);
            }
            Completed("setUp", new Dictionary<string, object?>
            {
                ["outcome"] = result is null ? "unknown" : result.Accepted ? "accepted" : "refused",
                ["refusal"] = result?.Refusal.ToString(),
                ["error"] = result?.Error
            }, result is { Accepted: false } ? result.Refusal.ToString() : null);
        }));
    }

    /// <summary>A real first bind through the product host, with the survey's facts for the candidate: listed, static,
    /// distance, and its distance to every other bound port (the 2 km separation).</summary>
    private void Bind(string label, string stationId, string? portKey)
    {
        if (host is null || portKey is null || Exchange is not { } exchange)
        {
            results[label] = new() { ["label"] = label, ["outcome"] = "prerequisite", ["key"] = portKey };
            return;
        }
        var survey = provider.SurveyBindCandidates(server, exchange)?.Find(portKey);
        var others = survey?.BoundPortDistances;
        var facts = new Dictionary<string, object?>
        {
            ["key"] = portKey,
            ["candidateListed"] = survey is not null,
            ["candidateStatic"] = survey?.IsStatic,
            ["candidateConveyor"] = survey?.ConveyorConnected,
            ["candidateDistance"] = survey is null ? null : Math.Round(survey.DistanceMeters, 2),
            ["otherBound"] = exchange.Ports.Count(p => p.StationId != stationId),
            ["separationMeters"] = others is null || others.Count == 0 || others.Values.Any(v => v is null) ? null
                : Math.Round(others.Values.Min(v => v!.Value), 1)
        };
        Pending(label);
        host.SubmitBind(new PortBindRequest(state.SessionGeneration, state.Capture().Revision, stationId, portKey, null), () => true, result => OnServerScene(label, () =>
        {
            facts["outcome"] = result is null ? "unknown" : result.Accepted ? "accepted" : "refused";
            facts["refusal"] = result?.Refusal.ToString();
            facts["bindRefusal"] = result?.BindRefusal.ToString();
            facts["error"] = result?.Error;
            facts["bound"] = result?.Binding?.PortKey;
            Completed(label, facts, result is { Accepted: false } ? result.Refusal.ToString() : null);
        }));
    }

    /// <summary>
    /// A trade as the panel builds it: one provider read of the bound port on the server scene, ExchangePanelView.Preview,
    /// then Submit through the probe's host. When the Preview refuses and <paramref name="knownUnits"/> is given, the probe
    /// builds the order itself from the port's units so the host decides (source probeOrder); when the Core quote itself
    /// refuses (stock or room), the order carries a token limit and the host's Settle must give the refusal.
    /// </summary>
    private ExchangeConfirmation? Trade(string label, string stationId, TradeSide side, long units, decimal? knownUnits = null)
    {
        var ledger = state.Capture().Ledger;
        var exchange = ledger?.Exchange;
        var binding = exchange?.Ports.FirstOrDefault(p => p.StationId == stationId);
        if (host is null || ledger is null || exchange is null || binding is null)
        {
            results[label] = new() { ["label"] = label, ["outcome"] = "prerequisite", ["bound"] = binding is not null };
            return null;
        }
        var source = "direct";
        ExchangePortView? view = null;
        if (providerFirstTick < 0) providerFirstTick = ticks;
        var read = provider.PortFor(server, binding.PortKey)?.Observe(binding.PortKey, exchange.ItemDefinitionId);
        if (read?.Observation is { } observation)
            view = ExchangePortView.FromObservation(stationId, exchange.ItemDefinitionId, observation, null);
        var quote = ExchangePanelView.Preview(ledger, stationId, side, units, view, state.SessionGeneration, nonce++);
        var confirmation = quote.Confirmation;
        if (confirmation is null && knownUnits is { } known)
        {
            source = "probeOrder";
            var total = FrontierMarket.Quote(ledger.State, stationId, side, units);
            var limit = total.Error is null ? total.Total : side == TradeSide.Buy ? Math.Max(0.01m, decimal.Round(ledger.State.Credits, 2)) : 0.01m;
            if (total.Error is not null) source += ":quoteRefused";
            confirmation = new ExchangeConfirmation(state.SessionGeneration, new StationOrder(StationExchange.NewOrderId(ledger.Revision, nonce++),
                stationId, side, units, limit, binding.PortKey, exchange.ItemDefinitionId, (long)known, ledger.Revision));
        }
        if (confirmation is null)
        {
            results[label] = new() { ["label"] = label, ["outcome"] = "noConfirmation", ["previewRefusal"] = quote.Refusal, ["source"] = source };
            cfg.WriteEvent("w4Result", "NoConfirmation", results[label]);
            return null;
        }
        if (quote.Confirmation is null) previewRefusals[label] = quote.Refusal;
        // An economy tick between the order's revision and its execution refuses it StaleRevision: rebuilt once, the
        // same way, against the new revision.
        SubmitTrade(label, confirmation, source, staleRetried.Contains(label) ? null : () => Trade(label, stationId, side, units, knownUnits));
        return confirmation;
    }

    /// <summary>Submits through the probe's host, timed from Submit to completion, with the port's ore, the account, the
    /// revision, and the station's stock, bid and Tick before (at submit) and after (the published snapshot).</summary>
    private void SubmitTrade(string label, ExchangeConfirmation confirmation, string source, Action? rebuild)
    {
        var port = FindPortByKey(confirmation.Order.PortKey);
        var before = Ore(port);
        var snapshot = state.Capture();
        var stationBefore = snapshot.Ledger?.State.Stations.FirstOrDefault(s => s.Id == confirmation.Order.StationId);
        var creditsBefore = snapshot.Ledger?.State.Credits;
        var revisionBefore = snapshot.Revision;
        var tickBefore = snapshot.Ledger?.State.Tick;
        var clock = Stopwatch.StartNew();
        Pending(label);
        host!.Submit(confirmation, () => true, result => OnServerScene(label, () =>
        {
            if (result is { Refusal: LedgerCommandRefusal.StaleRevision, Receipt: null, Replayed: false } && rebuild is not null)
            {
                lock (gate)
                {
                    staleRetried.Add(label);
                    staleRetries++;
                    cfg.WriteEvent("w4StaleRetry", null, new Dictionary<string, object?> { ["label"] = label, ["revisionBefore"] = revisionBefore });
                    if (pending == label) pending = null;
                    if (Volatile.Read(ref finished) == 0) rebuild();
                }
                return;
            }
            var hostMs = clock.Elapsed.TotalMilliseconds;
            var after = Ore(port);
            var published = result?.Snapshot ?? state.Capture();
            var stationAfter = published.Ledger?.State.Stations.FirstOrDefault(s => s.Id == confirmation.Order.StationId);
            Completed(label, new Dictionary<string, object?>
            {
                ["source"] = source,
                ["station"] = confirmation.Order.StationId,
                ["side"] = confirmation.Order.Side.ToString(),
                ["units"] = confirmation.Order.Units,
                ["key"] = confirmation.Order.PortKey,
                ["orderId"] = confirmation.Order.OrderId.ToString("N"),
                ["limitTotal"] = confirmation.Order.LimitTotal,
                ["outcome"] = result is null ? "unknown" : result.Receipt?.Outcome.ToString() ?? (result.Replayed ? "replayed" : "refused"),
                ["refusal"] = result?.Refusal.ToString(),
                ["portRefusal"] = result?.PortRefusal.ToString(),
                ["error"] = result?.Error,
                ["replayed"] = result?.Replayed,
                ["nativeInvoked"] = result?.NativeInvoked,
                ["verificationFailures"] = result?.VerificationFailures.ToArray(),
                ["receiptTotal"] = result?.Receipt?.Total,
                ["oreBefore"] = before,
                ["oreAfter"] = after,
                ["oreDelta"] = before is { } b && after is { } a ? a - b : null,
                ["creditsBefore"] = creditsBefore,
                ["creditsAfter"] = published.Ledger?.State.Credits,
                ["revisionBefore"] = revisionBefore,
                ["revisionAfter"] = published.Revision,
                ["tickBefore"] = tickBefore,
                ["tickAfter"] = published.Ledger?.State.Tick,
                ["stationStockBefore"] = stationBefore?.Stock,
                ["stationStockAfter"] = stationAfter?.Stock,
                ["bidBefore"] = stationBefore is null ? null : FrontierMarket.Bid(stationBefore),
                ["bidAfter"] = stationAfter is null ? null : FrontierMarket.Bid(stationAfter),
                ["askBefore"] = stationBefore is null ? null : FrontierMarket.Ask(stationBefore),
                ["receiptsBefore"] = snapshot.Ledger?.Exchange is { } exchange ? exchange.Receipts?.Length ?? 0 : null,
                ["receiptsAfter"] = published.Ledger?.Exchange?.Receipts?.Length,
                ["hostMs"] = Math.Round(hostMs, 3),
                ["modeAfter"] = state.Mode.ToString()
            }, result is null ? "Unknown" : result.Receipt is null && !result.Replayed ? result.Refusal.ToString() : null);
        }));
    }

    // ---- frame and surface ray (Survey) -----------------------------------------------------------------------------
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

    // ---- survey reads -----------------------------------------------------------------------------------------------
    /// <summary>The first read of a launch on a save: what it holds (bindings, ring, account, keys against the ports).</summary>
    private void FirstRead()
    {
        firstRead = LedgerFacts("first");
        quarryKey = BoundKey(Quarry);
        foundryKey = BoundKey(Foundry);
        firstRead["quarryKeyMatchesPort"] = quarryKey is not null && FindPort(QuarryPort)?.Key == quarryKey;
        firstRead["foundryKeyMatchesPort"] = foundryKey is not null && FindPort(FoundryPort)?.Key == foundryKey;
        cfg.WriteEvent("w4FirstRead", null, firstRead);
        Observe(quarryKey);
    }

    private void AtEnd(string when)
    {
        atEnd = LedgerFacts(when);
        cfg.WriteEvent("w4AtEnd", null, atEnd);
    }

    private Dictionary<string, object?> LedgerFacts(string when)
    {
        var snapshot = state.Capture();
        var ledger = snapshot.Ledger;
        var receipts = ledger?.Exchange?.Receipts;
        return new Dictionary<string, object?>
        {
            ["when"] = when,
            ["mode"] = state.Mode.ToString(),
            ["revision"] = snapshot.Revision,
            ["tick"] = ledger?.State.Tick,
            ["bindings"] = ledger?.Exchange?.Ports.Length,
            ["quarryKey"] = ledger?.Exchange?.Ports.FirstOrDefault(p => p.StationId == Quarry)?.PortKey,
            ["foundryKey"] = ledger?.Exchange?.Ports.FirstOrDefault(p => p.StationId == Foundry)?.PortKey,
            ["receipts"] = receipts?.Length,
            ["lastReceiptRevision"] = receipts is { Length: > 0 } ? receipts[^1].Revision : null,
            ["lastReceiptOrderId"] = receipts is { Length: > 0 } ? receipts[^1].Order.OrderId.ToString("N") : null,
            ["credits"] = ledger?.State.Credits,
            ["payloadBytes"] = snapshot.Payload?.Length,
            ["quarryOre"] = Ore(FindPort(QuarryPort)),
            ["foundryOre"] = Ore(FindPort(FoundryPort))
        };
    }

    /// <summary>Stage 2's gate: the game clock past SetUpMinFrameSeconds and the quarry port reading Isolated after the
    /// provider's settle window (or given up).</summary>
    private bool ReadyForSetUp()
    {
        quarryKey ??= FindPort(QuarryPort)?.Key;
        var frameOk = FrameMs() is { } f && f >= SetUpMinFrameSeconds * 1000L;
        var settled = providerFirstTick >= 0 && (ticks - providerFirstTick) * TickSeconds >= SettleSeconds &&
            Observe(quarryKey).Writers == nameof(PortWriters.Isolated);
        if (frameOk && settled) return true;
        if (InStage <= SettleGiveUpTicks) return false;
        cfg.WriteEvent("w4Timeline", "SetUpGateGaveUp", new Dictionary<string, object?> { ["frameOk"] = frameOk, ["settled"] = settled });
        return true;
    }

    /// <summary>Stage 25's gate: two or more economy ticks since delivery and timing samples taken at exactly 1,024 receipts.</summary>
    private bool TicksAfterDelivery()
    {
        bidWaitTicks++;
        var deliveryTick = Field(Result("sellFoundry"), "tickAfter") is long d ? d : (long?)null;
        var tick = state.Capture().Ledger?.State.Tick;
        var enough = deliveryTick is { } dt && tick is { } t && t - dt >= BidTicks;
        var timedFull = HaveFullRingTimings();
        if (enough && timedFull) return true;
        if (bidWaitTicks <= BidWaitGiveUpTicks) return false;
        cfg.WriteEvent("w4Timeline", "BidWaitGaveUp", new Dictionary<string, object?> { ["enough"] = enough, ["timedFull"] = timedFull });
        return true;
    }

    private bool HaveFullRingTimings()
    {
        if (!tickTimings.Any(timing => timing.FullRing && timing.Outcome == nameof(EconomyTickOutcome.Advanced)) ||
            !tickTimings.Any(timing => timing.FullRing && timing.Outcome == nameof(EconomyTickOutcome.NotDue))) return false;
        lock (captureTimes) return captureTimes.Any(timing => timing.FullRing);
    }

    private void RecordAfterTicks()
    {
        var station = Station(Foundry);
        afterTicks = new Dictionary<string, object?>
        {
            ["tick"] = state.Capture().Ledger?.State.Tick,
            ["foundryStock"] = station?.Stock,
            ["foundryBid"] = station is null ? null : FrontierMarket.Bid(station)
        };
        cfg.WriteEvent("w4AfterTicks", null, afterTicks);
    }

    // ==== SURVEY WRITES ==============================================================================================
    // Every world write of the probe itself is in this region, each method starts with the Survey guard, and the region is
    // entered only through SurveyTimeline (called only in Survey). The contract test LedgerW4GuardTests pins this. The
    // product host's set-up, bind and trade submissions are not probe writes: they pass the host's own gates.

    private void SurveyTimeline()
    {
        if (!Survey) return;
        if (Volatile.Read(ref finished) != 0) return;
        if (pending is not null) return;
        switch (stage)
        {
            case 0:
                Step("spawn", Spawn);
                Next(1);
                break;
            case 1:
                // The first provider read of the quarry port starts the provider's settle clock.
                quarryKey = FindPort(QuarryPort)?.Key;
                foundryKey = FindPort(FoundryPort)?.Key;
                Step("warmRead", () => Observe(quarryKey));
                Step("teleport", () => TeleportTo(Quarry));
                Next(2);
                break;
            case 2:
                if (!ReadyForSetUp()) break;
                Step("presence", () => Presence("beforeSetUp", Quarry));
                Step("setUp", SetUp);
                Next(3);
                break;
            case 3:
                if (Exchange is null)
                {
                    if (InStage > 12) { cfg.WriteEvent("w4Timeline", "ExchangeNotSetUp", null); Complete(); }
                    break;
                }
                Next(4);
                break;
            case 4:
                quarryKey = FindPort(QuarryPort)?.Key;
                Step("bindQuarry", () => Bind("bindQuarry", Quarry, quarryKey));
                Next(5);
                break;
            case 5:
                // The foundry port is 2.3 km away: the host's survey does not list it, so the bind must refuse.
                foundryKey = FindPort(FoundryPort)?.Key;
                Step("bindFoundryFar", () => Bind("bindFoundryFar", Foundry, foundryKey));
                Next(6);
                break;
            case 6:
                Step("buyQuarry", () => Trade("buyQuarry", Quarry, TradeSide.Buy, HaulUnits));
                Next(7);
                break;
            case 7:
                // Round trip: the quote for the whole order, then the same units in two halves, then sold back.
                quote10 = state.Capture().Ledger is { } ledger && FrontierMarket.Quote(ledger.State, Quarry, TradeSide.Buy, RoundTripUnits) is { Error: null } q
                    ? q.Total : null;
                Step("splitBuy1", () => Trade("splitBuy1", Quarry, TradeSide.Buy, SplitUnits));
                Next(8);
                break;
            case 8:
                Step("splitBuy2", () => Trade("splitBuy2", Quarry, TradeSide.Buy, SplitUnits));
                Next(9);
                break;
            case 9:
                Step("roundTripSell", () => Trade("roundTripSell", Quarry, TradeSide.Sell, RoundTripUnits));
                Next(10);
                break;
            case 10:
                Step("refuseCredits", RefuseCredits);
                Next(11);
                break;
            case 11:
                Step("refuseUnits", () =>
                {
                    var ore = Ore(FindPort(QuarryPort)) ?? 0;
                    Trade("refuseUnits", Quarry, TradeSide.Sell, (long)ore + 1, knownUnits: ore);
                });
                Next(12);
                break;
            case 12:
                Step("haulWithdraw", HaulWithdraw);
                Step("teleport", () => TeleportTo(Foundry));
                Next(13);
                break;
            case 13:
                if (InStage < StreamTicks) break;
                Step("presence", () => Presence("atFoundry", Foundry));
                Step("portsAtFoundry", () => PortCheck("atFoundry"));
                foundryKey = FindPort(FoundryPort)?.Key;
                Step("bindFoundry", () => Bind("bindFoundry", Foundry, foundryKey));
                Next(14);
                break;
            case 14:
                Step("haulDeposit", HaulDeposit);
                Next(15);
                break;
            case 15:
                Step("sellFoundry", () => Trade("sellFoundry", Foundry, TradeSide.Sell, HaulUnits));
                Next(16);
                break;
            case 16:
                Step("refuseStock", () =>
                {
                    var stock = Station(Foundry)?.Stock ?? 0;
                    Trade("refuseStock", Foundry, TradeSide.Buy, stock + 1, knownUnits: Ore(FindPort(FoundryPort)) ?? 0);
                });
                Next(17);
                break;
            case 17:
                Step("seedStationRoom", SeedStationRoom);
                Next(18);
                break;
            case 18:
                Step("refuseStationRoom", RefuseStationRoom);
                Next(19);
                break;
            case 19:
                Step("teleport", () => TeleportTo(Quarry));
                Next(20);
                break;
            case 20:
                if (InStage < StreamTicks) break;
                if (InStage == StreamTicks) Step("presence", () => Presence("backAtQuarry", Quarry));
                Step("fillRing", FillRing);
                if (ringFillDone && (!fillInFlight || InStage > StreamTicks + RingFillMaxTicks + PendingTimeoutTicks)) Next(21);
                break;
            case 21:
                Step("buyFullRing", () => Trade("buyFullRing", Quarry, TradeSide.Buy, 1));
                Next(22);
                break;
            case 22:
                Step("sellFullRing", () => Trade("sellFullRing", Quarry, TradeSide.Sell, 1));
                Next(23);
                break;
            case 23:
                Step("fillQuarryPort", FillQuarryPort);
                Next(24);
                break;
            case 24:
                Step("refusePortRoom", () => Trade("refusePortRoom", Quarry, TradeSide.Buy, 1, knownUnits: Ore(FindPort(QuarryPort)) ?? 0));
                Next(25);
                break;
            case 25:
                if (!TicksAfterDelivery()) break;
                Step("afterTicks", RecordAfterTicks);
                Step("portsAtEnd", () => PortCheck("atEnd"));
                Step("end", () => AtEnd("survey"));
                Complete();
                break;
        }
    }

    /// <summary>The quarry port on the ground at the ray's surface hit, and far away the foundry port on the planet's sampled
    /// surface, each on its own static grid.</summary>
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
            detail["rays"] = rayRows;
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
        finally { cfg.WriteEvent("w4Spawn", null, detail); }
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

    /// <summary>Moves the local (live) character beside the quarry port or the foundry port, on the ground.</summary>
    private void TeleportTo(string stationId)
    {
        if (!Survey) return;
        var character = Characters().FirstAlive;
        var site = stationId == Quarry ? quarrySurface : foundrySurface;
        if (character is null || Transform(character) is not { } before || site is not { } surface || chosenFrame < 0)
        {
            cfg.WriteEvent("w4Teleport", "Prerequisite", new Dictionary<string, object?> { ["to"] = stationId });
            return;
        }
        var forward = frameForwards[chosenFrame];
        var x = GridAxis(forward, frameUp, new Vector3(1, 0, 0));
        var target = Offset(surface, x, -TeleportBeyondQuarry, frameUp, stationId == Quarry ? TeleportUp : FoundryTeleportUp);
        var from = Math.Round(Distance(before.Position, target), 1);
        DevCharacterPlacement.Teleport(character, target, before.Orientation);
        var after = Position(character);
        cfg.WriteEvent("w4Teleport", null, new Dictionary<string, object?>
        {
            ["to"] = stationId,
            ["fromMeters"] = from,
            ["afterFromTargetMeters"] = after is { } a ? Math.Round(Distance(a, target), 3) : null
        });
    }

    /// <summary>The Dev haul stand-in, part one: the bought units leave the quarry port (the player would carry them).</summary>
    private void HaulWithdraw()
    {
        if (!Survey) return;
        var ore = Item(IronOre);
        var port = FindPort(QuarryPort);
        var before = Ore(port);
        var withdrawn = ore is not null && port is { } hit && before is >= HaulUnits
            ? LedgerSpikeNative.Withdraw(hit.Inventory, ore, HaulUnits) : (decimal?)null;
        var after = Ore(port);
        var delta = withdrawn is not null && before is { } b && after is { } a ? a - b : (decimal?)null;
        var detail = new Dictionary<string, object?>
        {
            ["label"] = HaulLabel,
            ["step"] = "withdraw",
            ["requested"] = HaulUnits,
            ["withdrawn"] = withdrawn,
            ["quarryOreBefore"] = before,
            ["quarryOreAfter"] = after,
            ["delta"] = delta
        };
        checks[HaulLabel + ":withdraw"] = detail;
        cfg.WriteEvent("w4Haul", withdrawn is null ? "Prerequisite" : delta is null ? "MissingOreObservation" : null, detail);
    }

    /// <summary>The Dev haul stand-in, part two: the same units arrive in the (now bound) foundry port.</summary>
    private void HaulDeposit()
    {
        if (!Survey) return;
        var ore = Item(IronOre);
        var port = FindPort(FoundryPort);
        var before = Ore(port);
        var withdrawal = CheckOf(HaulLabel + ":withdraw");
        var hauled = Field(withdrawal, "withdrawn") is decimal removed && removed == HaulUnits &&
            Field(withdrawal, "delta") is decimal change && change == -HaulUnits;
        var deposited = ore is not null && port is { } hit && before is not null && hauled
            ? LedgerSpikeNative.Deposit(hit.Inventory, ore, HaulUnits) : (decimal?)null;
        var after = Ore(port);
        var delta = deposited is not null && before is { } b && after is { } a ? a - b : (decimal?)null;
        var detail = new Dictionary<string, object?>
        {
            ["label"] = HaulLabel,
            ["step"] = "deposit",
            ["requested"] = HaulUnits,
            ["deposited"] = deposited,
            ["foundryOreBefore"] = before,
            ["foundryOreAfter"] = after,
            ["delta"] = delta
        };
        checks[HaulLabel + ":deposit"] = detail;
        cfg.WriteEvent("w4Haul", deposited is null ? "Prerequisite" : delta is null ? "MissingOreObservation" : null, detail);
    }

    /// <summary>Dev seed: StationRoomMargin units more than the foundry station has room for go into the foundry port, so a
    /// sell of all of it is a valid port move that the station's capacity must refuse (the margin covers economy ticks
    /// before the trade).</summary>
    private void SeedStationRoom()
    {
        if (!Survey) return;
        var station = Station(Foundry);
        var ore = Item(IronOre);
        var port = FindPort(FoundryPort);
        stationRoomUnits = station is null ? 0 : station.Capacity - station.Stock + StationRoomMargin;
        var have = Ore(port) ?? 0;
        var need = Math.Max(0, stationRoomUnits - (long)have);
        var deposited = ore is not null && port is { } hit && need > 0 ? LedgerSpikeNative.Deposit(hit.Inventory, ore, need) : 0m;
        checks["stationRoomSeed"] = new Dictionary<string, object?>
        {
            ["units"] = stationRoomUnits,
            ["needed"] = need,
            ["deposited"] = deposited,
            ["foundryOreAfter"] = Ore(port)
        };
        cfg.WriteEvent("w4Seed", null, checks["stationRoomSeed"]);
    }

    /// <summary>Dev seed: the quarry port is filled to its mass limit, so a buy of one more unit has no room in the port.</summary>
    private void FillQuarryPort()
    {
        if (!Survey) return;
        var ore = Item(IronOre);
        var port = FindPort(QuarryPort);
        var item = Exchange?.ItemDefinitionId;
        var read = quarryKey is null || item is null ? null : provider.PortFor(server, quarryKey)?.Observe(quarryKey, item).Observation;
        var unitMass = read?.Item?.UnitMass;
        var room = read is null || unitMass is not > 0m ? 0 : (long)decimal.Floor((read.MassMax - read.MassCurrent) / unitMass.Value);
        var deposited = ore is not null && port is { } hit && room > 0 ? LedgerSpikeNative.Deposit(hit.Inventory, ore, room) : 0m;
        checks["portFill"] = new Dictionary<string, object?>
        {
            ["massMax"] = read?.MassMax,
            ["massBefore"] = read?.MassCurrent,
            ["unitMass"] = unitMass,
            ["room"] = room,
            ["deposited"] = deposited,
            ["quarryOreAfter"] = Ore(port)
        };
        cfg.WriteEvent("w4Seed", null, checks["portFill"]);
    }

    /// <summary>
    /// Dev lever, stated in the report: fills the receipt ring to StationExchange.MaxReceipts with real one-unit trades at
    /// the quarry, alternating buy and sell, each submitted through the probe's product host (so every one passes the host's
    /// gates, the ledger command and the port adapter's one write). One trade is in flight at a time; FillNext chains the
    /// next from each completion. Each is timed from Submit to completion (host round trip, queue hops included) with the
    /// ring size it ran against. It ends on a sell, so the port is back where it started.
    /// </summary>
    private void FillRing()
    {
        if (!Survey) return;
        if (ringFillDone) return;
        if (++ringFillTicks > RingFillMaxTicks) { EndFill("gaveUp"); return; }
        if (!fillInFlight) FillNext();
    }

    private void FillNext()
    {
        if (!Survey) return;
        if (ringFillDone || Volatile.Read(ref finished) != 0 || host is null) return;
        var ledger = state.Capture().Ledger;
        var exchange = ledger?.Exchange;
        var key = exchange?.Ports.FirstOrDefault(p => p.StationId == Quarry)?.PortKey;
        var receipts = exchange?.Receipts?.Length ?? 0;
        if (ledger is null || exchange is null || key is null) { EndFill("prerequisite"); return; }
        if (receipts >= StationExchange.MaxReceipts && lastFillSide == TradeSide.Sell) { EndFill(null); return; }
        var read = provider.PortFor(server, key)?.Observe(key, exchange.ItemDefinitionId);
        if (read?.Observation is not { } observation)
        {
            // FillRing calls again on the next probe tick while no trade is in flight.
            if (++fillPortFailStreak > FillPortRetryTicks) EndFill("portUnavailable:" + read?.Failure);
            fillPortRetries++;
            return;
        }
        fillPortFailStreak = 0;
        var units = (long)observation.Amount(exchange.ItemDefinitionId);
        var side = units == 0 || lastFillSide == TradeSide.Sell ? TradeSide.Buy : TradeSide.Sell;
        var quote = FrontierMarket.Quote(ledger.State, Quarry, side, 1);
        if (quote.Error is not null) { EndFill("quote:" + quote.Error); return; }
        var limit = side == TradeSide.Buy ? quote.Total + FillLimitSlack : Math.Max(0.01m, quote.Total - FillLimitSlack);
        var order = new StationOrder(StationExchange.NewOrderId(ledger.Revision, nonce++), Quarry, side, 1, limit, key,
            exchange.ItemDefinitionId, units, ledger.Revision);
        fillInFlight = true;
        var clock = Stopwatch.StartNew();
        host.Submit(new ExchangeConfirmation(state.SessionGeneration, order), () => true, result => OnServerScene("fillRing", () =>
        {
            lock (gate)
            {
                fillInFlight = false;
                var ms = clock.Elapsed.TotalMilliseconds;
                if (result is { Receipt.Outcome: FixtureOutcome.Applied, Replayed: false })
                {
                    ringFillTrades++;
                    lastFillSide = side;
                    if (fillTimes.Count < MaxTimings) fillTimes.Add((receipts, ms));
                    FillNext();
                }
                else if (result?.Refusal == LedgerCommandRefusal.StaleRevision && ++ringFillStale <= FillStaleRetries) FillNext();
                else
                {
                    ringFillFailures++;
                    EndFill((result is null ? "unknown" : result.Receipt?.Outcome.ToString() ?? result.Refusal.ToString()) + ":" + Trim(result?.Error));
                }
            }
        }));
    }

    // ==== END SURVEY WRITES ==========================================================================================

    /// <summary>Insufficient credits: a quarry buy of all but one unit of its stock, whose quote is far above the account.</summary>
    private void RefuseCredits()
    {
        var ledger = state.Capture().Ledger;
        var stock = Station(Quarry)?.Stock ?? 0;
        var units = Math.Max(1, stock - 1);
        creditsQuoteTotal = ledger is null ? null : FrontierMarket.Quote(ledger.State, Quarry, TradeSide.Buy, units) is { Error: null } q ? q.Total : null;
        Trade("refuseCredits", Quarry, TradeSide.Buy, units, knownUnits: Ore(FindPort(QuarryPort)) ?? 0);
    }

    /// <summary>Station room: a foundry sell of everything in the port, which must exceed the station's room right now (the
    /// seed left a margin for economy ticks in between; if the room still grew past it, nothing is submitted).</summary>
    private void RefuseStationRoom()
    {
        var ore = Ore(FindPort(FoundryPort)) ?? 0;
        var station = Station(Foundry);
        var units = (long)ore;
        if (station is null || units <= station.Capacity - station.Stock)
        {
            results["refuseStationRoom"] = new() { ["label"] = "refuseStationRoom", ["outcome"] = "roomGrew", ["units"] = units };
            cfg.WriteEvent("w4Result", "RoomGrew", results["refuseStationRoom"]);
            return;
        }
        Trade("refuseStationRoom", Foundry, TradeSide.Sell, units, knownUnits: ore);
    }

    private void EndFill(string? error)
    {
        ringFillDone = true;
        ringFillError = error;
        cfg.WriteEvent("w4RingFill", error, new Dictionary<string, object?>
        {
            ["trades"] = ringFillTrades,
            ["failures"] = ringFillFailures,
            ["ticks"] = ringFillTicks,
            ["receipts"] = Exchange?.Receipts?.Length,
            ["payloadBytes"] = state.Capture().Payload?.Length
        });
    }

    /// <summary>
    /// Server scene (the planet tracker's list is DCS-thread only): the planet surface under a world point, from the
    /// closest planet's analytic shape sample (no physics, no voxel storage read), or null when there is no planet or the
    /// sample fails. Read-only.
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
        StopPoller();
        try { Summary(); }
        catch (Exception ex) { cfg.WriteEvent("spikeStepError", ex.GetType().Name, new Dictionary<string, object?> { ["spike"] = "W4-summary", ["message"] = Trim(ex.Message) }); }
        cfg.WriteEvent("spikeDone", null, new Dictionary<string, object?> { ["mode"] = cfg.Spike, ["ticks"] = ticks, ["stage"] = stage });
        done();
    }

    private Dictionary<string, object?>? Result(string label) => results.TryGetValue(label, out var r) ? r : null;

    private Dictionary<string, object?>? CheckOf(string name) => checks.TryGetValue(name, out var c) ? c : null;

    private static object? Field(Dictionary<string, object?>? row, string key) => row is not null && row.TryGetValue(key, out var v) ? v : null;

    private static double? Median(IEnumerable<double> values) => Percentile(values, 0.50);

    private static double? Percentile(IEnumerable<double> values, double p)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? null : Math.Round(sorted[Math.Max(0, (int)Math.Ceiling(sorted.Length * p) - 1)], 4);
    }

    private void Summary()
    {
        var summary = new Dictionary<string, object?>
        {
            ["mode"] = cfg.Spike,
            ["stage"] = stage,
            ["tradingOptIn"] = PlayerDiagnostics.Settings.IFExchangeTrading,
            ["commandsPaused"] = LedgerRuntime.CommandsPaused,
            ["hostBuilt"] = host is not null,
            ["captureCalls"] = Volatile.Read(ref captureCalls),
            ["hostReports"] = hostReports.Count,
            ["ledgerMode"] = state.Mode.ToString(),
            ["revision"] = state.Capture().Revision,
            ["results"] = results.Values.ToArray(),
            ["checks"] = checks.Values.ToArray(),
            ["presence"] = presenceSamples,
            ["tickRows"] = tickRows,
            ["setUpDetail"] = setUpFacts,
            ["firstReadDetail"] = firstRead,
            ["atEndDetail"] = atEnd,
            ["completedOffScene"] = completedOffScene.ToArray()
        };
        // Short verdict fields the runner records and checks (Get-SE2W4CaseResults); the doc entry reads the detail above.
        foreach (var label in new[] { "setUp", "bindQuarry", "bindFoundryFar", "bindFoundry", "buyQuarry", "splitBuy1", "splitBuy2", "roundTripSell",
                     "refuseCredits", "refuseUnits", "sellFoundry", "refuseStock", "refuseStationRoom", "buyFullRing", "sellFullRing", "refusePortRoom",
                     "copySell" })
        {
            if (Result(label) is not { } r) continue;
            foreach (var field in new[] { "outcome", "refusal", "bindRefusal", "portRefusal", "error", "nativeInvoked", "replayed", "units", "oreDelta",
                         "oreBefore", "oreAfter", "creditsBefore", "creditsAfter", "revisionBefore", "revisionAfter", "tickBefore", "tickAfter",
                         "stationStockBefore", "stationStockAfter", "bidBefore", "bidAfter", "receiptTotal", "receiptsBefore", "receiptsAfter", "hostMs", "source",
                         "candidateListed", "candidateStatic", "candidateDistance", "separationMeters", "otherBound" })
                if (r.TryGetValue(field, out var value) && (value is null or string or ValueType)) summary[label + "_" + field] = value;
        }
        // The panel-layer refusal of an order the probe then built itself (the host decided after it).
        foreach (var (label, refusal) in previewRefusals) summary[label + "_previewRefusal"] = refusal;
        if (setUpFacts is not null)
            foreach (var field in new[] { "tick", "target", "frameSeconds", "periodMs", "quarryStock", "foundryStock", "consumed", "foundryConsumption" })
                summary["setUp_" + field] = Field(setUpFacts, field);
        summary["economySamples"] = economySamples;
        summary["tickAheadSamples"] = tickAheadSamples;
        summary["tickLagSamples"] = tickLagSamples;
        summary["tickBackwardsSamples"] = tickBackwardsSamples;
        summary["tickMaxStep"] = tickMaxStep;
        summary["tickSteps"] = tickSteps;
        summary["advancedSeen"] = advancedSeen;
        summary["advancedNotSingle"] = advancedNotSingle;
        summary["driverAdvanced"] = driverAdvanced;
        summary["staleRetries"] = staleRetries;
        summary["fillPortRetries"] = fillPortRetries;
        summary["quote10"] = quote10;
        summary["refuseCredits_quoteTotal"] = creditsQuoteTotal;
        summary["haulWithdrawn"] = Field(CheckOf(HaulLabel + ":withdraw"), "withdrawn");
        summary["haulDeposited"] = Field(CheckOf(HaulLabel + ":deposit"), "deposited");
        summary["haulQuarryDelta"] = Field(CheckOf(HaulLabel + ":withdraw"), "delta");
        summary["haulFoundryDelta"] = Field(CheckOf(HaulLabel + ":deposit"), "delta");
        summary["haulLabel"] = HaulLabel;
        summary["stationRoomUnits"] = Field(CheckOf("stationRoomSeed"), "units");
        summary["stationRoomDeposited"] = Field(CheckOf("stationRoomSeed"), "deposited");
        summary["portFillDeposited"] = Field(CheckOf("portFill"), "deposited");
        summary["portFillRoom"] = Field(CheckOf("portFill"), "room");
        foreach (var name in new[] { "atFoundry", "atEnd", "copyPorts" })
            if (CheckOf(name) is { } c)
                foreach (var field in new[] { "quarryResolved", "quarryWriters", "foundryResolved", "foundryWriters", "portSeparationMeters" })
                    summary[name + "_" + field] = Field(c, field);
        summary["afterTicks_tick"] = Field(afterTicks, "tick");
        summary["afterTicks_foundryStock"] = Field(afterTicks, "foundryStock");
        summary["afterTicks_foundryBid"] = Field(afterTicks, "foundryBid");
        foreach (var row in presenceSamples)
            if (Field(row, "when") is string when) summary["presence_" + when] = Field(row, "measuredMeters");
        // PERF-002: the ring fill, the economy tick and the panel capture, by ring size.
        summary["ringFillTrades"] = ringFillTrades;
        summary["ringFillFailures"] = ringFillFailures;
        summary["ringFillStale"] = ringFillStale;
        summary["ringFillError"] = ringFillError;
        summary["ringFillDone"] = ringFillDone;
        var fillFirst = fillTimes.Take(64).Select(t => t.Ms).ToArray();
        var fillNearFull = fillTimes.Where(t => t.Receipts >= RingNearFullFrom).Select(t => t.Ms).ToArray();
        summary["fillMs_count"] = fillTimes.Count;
        summary["fillMs_firstMedian"] = Median(fillFirst);
        summary["fillMs_nearFullCount"] = fillNearFull.Length;
        summary["fillMs_nearFullMedian"] = Median(fillNearFull);
        summary["fillMs_nearFullP95"] = Percentile(fillNearFull, 0.95);
        summary["fillMs_max"] = fillTimes.Count == 0 ? null : Math.Round(fillTimes.Max(t => t.Ms), 4);
        foreach (var (name, full, outcome) in new[] { ("tickAdvancedFull", true, "Advanced"), ("tickAdvancedSmall", false, "Advanced"), ("tickNotDueFull", true, "NotDue"),
                     ("tickNotDueSmall", false, "NotDue") })
        {
            var values = tickTimings.Where(t => t.FullRing == full && t.Outcome == outcome).Select(t => t.Ms).ToArray();
            summary[name + "_count"] = values.Length;
            summary[name + "_medianMs"] = Median(values);
            summary[name + "_maxMs"] = values.Length == 0 ? null : Math.Round(values.Max(), 4);
        }
        summary["pollTimeouts"] = pollTimeouts;
        (bool FullRing, double Ms)[] captures;
        lock (captureTimes) captures = [.. captureTimes];
        foreach (var (name, full) in new[] { ("captureFull", true), ("captureSmall", false) })
        {
            var values = captures.Where(c => c.FullRing == full).Select(c => c.Ms).ToArray();
            summary[name + "_count"] = values.Length;
            summary[name + "_medianMs"] = Median(values);
            summary[name + "_p95Ms"] = Percentile(values, 0.95);
        }
        foreach (var (name, row) in new[] { ("first", firstRead), ("end", atEnd) })
            if (row is not null)
                foreach (var field in new[] { "mode", "revision", "tick", "bindings", "quarryKey", "foundryKey", "receipts", "lastReceiptRevision",
                             "lastReceiptOrderId", "credits", "payloadBytes", "quarryOre", "foundryOre", "quarryKeyMatchesPort", "foundryKeyMatchesPort" })
                    if (row.TryGetValue(field, out var value)) summary[name + "_" + field] = value;
        summary["fixtureScanTruncated"] = fixtureScanTruncated;
        cfg.WriteEvent("w4Summary", null, summary);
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
        lock (gate) StopPoller();
        cfg.WriteEvent(phase, error, new Dictionary<string, object?> { ["ticks"] = ticks, ["stage"] = stage });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        timer?.Dispose();
        lock (gate) StopPoller();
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
