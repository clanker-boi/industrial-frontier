using System.Diagnostics;
using System.Globalization;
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

// DEV/TEST ONLY (R01 W2 integration window, docs/releases/R01.md "W2 must verify"). Test-only ledger driver, never shipped,
// never linked into the contract tests. It drives the PRODUCT Exchange path end to end, hidden: its own ExchangeHost over
// the Dev retail provider (LifecyclePlugin.DevExchangeProvider, the provider the Dev panel uses), so every set-up, bind and
// trade goes through ExchangeHost's dispatch, its IFExchangeTrading and untested-build gates, the ledger command and the
// N1c port adapter's one write. The panel's own buttons are not clicked (the hand-off from a button to these seams is the
// panel's, contract tested); orders are built with ExchangePanelView.Preview from the host's CapturePorts facts, as the
// panel builds them.
//
// W2Survey (a fresh, disposable SurvivalNOFTUE world, LedgerDriverConfig.IsValidSpike, ledger initialized by the driver):
//   spawns the W2 fixtures (an isolated one-block Cargo150 port, a conveyor-linked pair, three ports linked through a built,
//   an unbuilt and a damaged conveyor sorter, a port beside a damaged container, and a port on a dynamic grid), moves the
//   character next to the isolated port, sets up the Exchange, binds the quarry to the isolated port (first inside the
//   settle window, which must refuse, then after it), buys, sells and retries the buy, checks the trade-time refusals of a
//   linked and a dynamic-grid port, times the survey per refresh here and next to the largest static grid in the world,
//   samples presence and the raw link facts, and saves.
// W2Verify (this run's own save): trades inside the settle window (must refuse WritersUnknown), retries the survey's last
//   order (must replay), samples link recovery after the load, and trades again after the window. It never saves.
//
// Every world write of the probe itself (spawns, ore seeds, teleports) sits in the SURVEY WRITES region and goes through
// LedgerSpikeNative or DevCharacterPlacement. Ledger and port writes happen only through the product host (and, as a Dev
// lever for the two trade-time refusal checks, two direct BindPort calls whose facts the probe states; the real bind of the
// same ports is attempted first and must refuse). The raw link facts are read through ExchangePortNative's read members
// only. No Harmony, no patching, no reflection. Observations go to ledger-observations.jsonl only.

/// <summary>
/// Every 2 s it queues ONE engine-queue read (the panel's CapturePorts and CaptureBindCandidates) and then ONE server-scene
/// continuation (Scene.MoveToDCS), like LedgerW1bProbe. Host submissions complete asynchronously; the timeline waits for
/// each before the next step.
/// </summary>
internal sealed class LedgerW2Probe(LedgerDriverConfig cfg, LedgerSessionState state, Session server, Action done) : ILedgerUiProbe
{
    internal const string Prefix = "IF-W2-";
    internal const string IsoGrid = Prefix + "Iso";
    internal const string IsoPort = Prefix + "IsoP";
    internal const string LinkPort = Prefix + "LinkA";
    internal const string SortBuiltPort = Prefix + "SortBA";
    internal const string SortUnbuiltPort = Prefix + "SortUA";
    internal const string SortDamagedPort = Prefix + "SortDA";
    internal const string DamagedNeighbourPort = Prefix + "DmgA";
    internal const string DynamicPort = Prefix + "DynP";
    internal const string Quarry = "quarry";
    internal const string Foundry = "foundry";
    private static readonly Guid IronOre = LedgerSpikeProbe.IronOre;
    private static readonly Guid Cargo150ServerPrefab = LedgerSpikeProbe.Cargo150ServerPrefab;
    private static readonly Guid Sorter150ServerPrefab = new("c73c7530-ebf7-463b-9d0d-f14f826f2225");
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan MinSettle = TimeSpan.FromSeconds(10);
    private const double SettleMeters = 0.05;
    private const int SettleTicks = 3;
    private const int DynamicSettleTicks = 10;
    private const double RayAbove = 10;
    private const double RayLength = 30;
    // Cells (0.25 m) between neighbouring blocks: the Cargo150 and the Sorter150 both span six cells (-2..3), so blocks six
    // cells apart touch face to face and share no cell (W1b K).
    private const int Spacing = 6;
    private const float UnbuiltProgress = 0.05f;
    private const float DamagedHealth = 0.3f;
    private const decimal SeedOre = 10m;
    private const long BuyUnits = 5;
    private const long SellUnits = 2;
    private const int SettleSeconds = 60;
    private const int SettleGiveUpTicks = 50;
    private const int PendingTimeoutTicks = 8;
    internal const int SurveyMaxTicks = 110;
    internal const int VerifyMaxTicks = 70;
    internal const int VerifyLinkWatchTicks = 40;
    private const double TeleportBeyondIso = 3;
    private const double TeleportUp = 1.5;
    private const double LargeBaseMaxMeters = 3000;
    private const int MaxGrids = 512;
    private const int MaxScanBlocks = 40_000;
    private const double SearchRadius = 300;
    private const int MaxSamples = 64;
    private const int LinkReachCap = 16;

    // The W2 fixtures: grid name, offset from the character along the frame's grid X and Z (metres), and blocks. The port
    // under test is each grid's first block.
    private sealed record FixtureGrid(string Name, double X, double Z, bool Dynamic, string Port);

    private static readonly FixtureGrid[] Fixtures =
    [
        new(IsoGrid, -8, 0, false, IsoPort),
        new(Prefix + "Link", 8, 0, false, LinkPort),
        new(Prefix + "SortB", 0, 8, false, SortBuiltPort),
        new(Prefix + "SortU", 0, -8, false, SortUnbuiltPort),
        new(Prefix + "SortD", 8, 8, false, SortDamagedPort),
        new(Prefix + "Dmg", 8, -8, false, DamagedNeighbourPort),
        new(Prefix + "Dyn", -8, 8, true, DynamicPort)
    ];

    private static readonly string[] WatchedPorts = [IsoPort, LinkPort, SortBuiltPort, SortUnbuiltPort, SortDamagedPort, DamagedNeighbourPort];

    private readonly Stopwatch wall = new();
    private readonly object gate = new();
    private readonly IExchangePortProvider provider = LifecyclePlugin.DevExchangeProvider;
    // Raw link facts for the report (read members only), on a clock of its own so it never moves the provider's window.
    private readonly ExchangePortNative raw = new(server, new SessionAgeClock(() => Environment.TickCount64));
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
    private readonly Dictionary<string, Vector3D> surfaces = new(StringComparer.Ordinal);
    private string? rayError;
    // Engine-queue reads (the panel's path), published for the server-scene tick.
    private IReadOnlyList<ExchangePortObservation> capturedPorts = [];
    private PortBindSurvey? capturedSurvey;
    private int captureCalls;
    private int captureSurveys;
    // Timeline.
    private int stage;
    private string? pending;
    private int pendingTick;
    private ulong nonce = (ulong)Random.Shared.NextInt64(1, long.MaxValue);
    private int providerFirstTick = -1;
    private int isoIsolatedTick = -1;
    private ExchangeConfirmation? buyConfirmation;
    private string? isoKey;
    private string? linkKey;
    private string? dynamicKey;
    private string? dynamicKeyPrevious;
    private int dynamicWaitTicks;
    private int dynamicKeyDrifts;
    private bool? dynamicKeyStable;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> completedOffScene = new();
    private decimal? isoOreBefore;
    private readonly Dictionary<string, Dictionary<string, object?>> results = new(StringComparer.Ordinal);
    private readonly List<Dictionary<string, object?>> surveyTimes = [];
    private readonly List<Dictionary<string, object?>> largeBaseTimes = [];
    private readonly List<Dictionary<string, object?>> presenceSamples = [];
    private readonly List<Dictionary<string, object?>> linkSamples = [];
    private readonly List<string> hostReports = [];
    private Dictionary<string, object?>? spawnDetail;
    private Dictionary<string, object?>? seedDetail;
    // Sticky: a fixture lookup (Ports, FindBlock) stopped at MaxGrids or MaxScanBlocks, so a missing fixture may be unseen.
    private bool fixtureScanTruncated;
    // The large-base search stopped at MaxGrids: "largest" is then only the largest among the grids scanned.
    private bool? largeBaseScanTruncated;
    private int? largeBaseGridsScanned;
    private Dictionary<string, object?>? surveyListing;
    private Dictionary<string, object?>? largeBase;
    private Dictionary<string, object?>? verifyFirstRead;

    private bool Survey => cfg.Spike == LedgerDriverConfig.SpikeW2Survey;
    private bool Verify => cfg.Spike == LedgerDriverConfig.SpikeW2Verify;

    public void Start()
    {
        host = ExchangeHost.ForProvider(provider, Report);
        // The probe reads like a panel whose Exchange tab is open, so the host keeps surveying (throttled, SurveyInterval).
        host?.SetBindViewOpen(true);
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
        cfg.WriteEvent("w2HostReport", null, new Dictionary<string, object?> { ["message"] = Trim(message) });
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
                    var scene = Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject as GameCoreScene;
                    var paused = scene?.GameServer?.TryGet<WorldSessionComponent>()?.Pause?.IsPaused;
                    CaptureLikeThePanel();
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

    /// <summary>Engine queue: the panel's two reads. They only return facts an earlier server-scene refresh measured.</summary>
    private void CaptureLikeThePanel()
    {
        // Only once the probe is ready, so in W2Verify the first provider read is the probe's own (inside the settle window).
        if (host is null || Volatile.Read(ref readyTick) < 0 || state.Capture().Ledger is not { Exchange: not null } ledger) return;
        Interlocked.Increment(ref captureCalls);
        Volatile.Write(ref capturedPorts, host.CapturePorts(ledger, state.SessionGeneration));
        var survey = host.CaptureBindCandidates(ledger, state.SessionGeneration)?.Survey;
        if (survey is not null) Interlocked.Increment(ref captureSurveys);
        Volatile.Write(ref capturedSurvey, survey);
    }

    /// <summary>Server scene thread, under gate.</summary>
    private void Tick(bool? paused, long queuedAtMs)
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
                // Never ready while the physics-scene rays are still writing (Spawn reads their results), unless timed out.
                if (Volatile.Read(ref rayState) == 1 && !timedOut) return;
            }
            else if (!timedOut && (character is null || FindPort(IsoPort) is null)) return;
            readyTick = ticks;
            cfg.WriteEvent("w2Ready", null, new Dictionary<string, object?>
            {
                ["mode"] = cfg.Spike,
                ["ticks"] = ticks,
                ["elapsedMs"] = wall.ElapsedMilliseconds,
                ["characterFound"] = character is not null,
                ["timedOut"] = timedOut,
                ["paused"] = paused,
                ["queueToSceneMs"] = wall.ElapsedMilliseconds - queuedAtMs,
                ["ledgerMode"] = state.Mode.ToString(),
                ["revision"] = state.Capture().Revision,
                ["exchange"] = state.Capture().Ledger?.Exchange is not null
            });
            if (Survey) SurveyTimeline();
            else VerifyTimeline();
            return;
        }
        if (pending is not null && ticks - pendingTick > PendingTimeoutTicks)
        {
            results[pending] = new Dictionary<string, object?> { ["label"] = pending, ["outcome"] = "noCompletion" };
            cfg.WriteEvent("w2Result", "NoCompletion", results[pending]);
            pending = null;
        }
        var since = ticks - readyTick;
        if (Survey || since <= VerifyLinkWatchTicks) Step("links", LinkSample);
        // Fixture samples only while the character is at the fixtures (stages 14 and 15 are at the large base).
        if (stage >= 2 && stage is not (14 or 15)) Step("surveyTime", () => TimeSurvey(surveyTimes, "fixture"));
        if (Survey) SurveyTimeline();
        else VerifyTimeline();
        if (Volatile.Read(ref finished) == 0 && since >= (Survey ? SurveyMaxTicks : VerifyMaxTicks))
        {
            cfg.WriteEvent("w2Timeline", "WindowEnded", new Dictionary<string, object?> { ["stage"] = stage, ["pending"] = pending });
            Complete();
        }
    }

    private void Step(string what, Action run)
    {
        try { run(); }
        catch (Exception ex)
        {
            cfg.WriteEvent("spikeStepError", ex.GetType().Name, new Dictionary<string, object?> { ["spike"] = "W2-" + what, ["message"] = Trim(ex.Message) });
        }
    }

    // ---- Verify timeline (trades through the product host only; no probe world write) --------------------------------
    private void VerifyTimeline()
    {
        if (!Verify || pending is not null || Volatile.Read(ref finished) != 0) return;
        var since = ticks - readyTick;
        switch (stage)
        {
            case 0:
                Step("verifyFirstRead", VerifyFirstRead);
                Step("settleTrade", () => Trade("verifySettleWindowBuy", Quarry, TradeSide.Buy, 1, directRead: true));
                stage = 1;
                break;
            case 1:
                Step("replay", ReplayLastReceipt);
                stage = 2;
                break;
            case 2:
                if (IsoIsolatedNow() || since > SettleGiveUpTicks) stage = 3;
                break;
            case 3:
                Step("buyAfterSettle", () => Trade("verifyBuyAfterSettle", Quarry, TradeSide.Buy, 1, directRead: false));
                stage = 4;
                break;
            case 4:
                if (since < VerifyLinkWatchTicks) break;
                Step("presence", () => Presence("verifyEnd"));
                Complete();
                break;
        }
    }

    private void VerifyFirstRead()
    {
        var port = FindPort(IsoPort);
        var ledger = state.Capture().Ledger;
        var binding = ledger?.Exchange?.Ports.FirstOrDefault(p => p.StationId == Quarry);
        isoKey = binding?.PortKey;
        providerFirstTick = ticks;
        var read = isoKey is null || ledger?.Exchange is null ? null : provider.PortFor(server, isoKey)?.Observe(isoKey, ledger.Exchange.ItemDefinitionId);
        verifyFirstRead = new Dictionary<string, object?>
        {
            ["isoFound"] = port is not null,
            ["boundKey"] = isoKey,
            ["boundKeyEqualsIsoKeyNow"] = isoKey is not null && port?.Key == isoKey,
            ["bindings"] = ledger?.Exchange?.Ports.Select(p => p.StationId + "=" + p.PortKey).ToArray(),
            ["receipts"] = ledger?.Exchange?.Receipts?.Length,
            ["credits"] = ledger?.State.Credits,
            ["writers"] = read?.Observation?.Writers.ToString(),
            ["readFailure"] = read?.Failure,
            ["isoOre"] = port?.Inventory is { } inv && Item(IronOre) is { } ore ? (decimal)inv.CountItem(ore) : null
        };
        cfg.WriteEvent("w2VerifyFirstRead", null, verifyFirstRead);
        Step("presence", () => Presence("verifyStart"));
    }

    /// <summary>The survey's last order, resubmitted unchanged with this session's generation: the ledger must replay it.</summary>
    private void ReplayLastReceipt()
    {
        var receipt = state.Capture().Ledger?.Exchange?.Receipts?.LastOrDefault(r => r.Order.StationId == Quarry && r.Outcome == FixtureOutcome.Applied);
        if (receipt is null) { results["verifyReplay"] = new() { ["label"] = "verifyReplay", ["outcome"] = "noReceipt" }; return; }
        SubmitTrade("verifyReplay", new ExchangeConfirmation(state.SessionGeneration, receipt.Order), "receipt");
    }

    // ---- reads ------------------------------------------------------------------------------------------------------
    private readonly record struct PortHit(Entity Grid, CubeBlockComponent Block, InventoryComponent Inventory, string? Key);

    /// <summary>Every named W2 container (by block debug name) within SearchRadius of the isolated port or the character,
    /// with its port key computed the way the product does.</summary>
    private Dictionary<string, PortHit> Ports()
    {
        var hits = new Dictionary<string, PortHit>(StringComparer.Ordinal);
        var center = surfaces.TryGetValue(IsoGrid, out var iso) ? iso : Position(FindLocalCharacter());
        if (center is not { } c) return hits;
        int grids = 0, blocks = 0;
        foreach (Entity grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++grids > MaxGrids || blocks > MaxScanBlocks) { fixtureScanTruncated = true; break; }
            if (grid.DebugName is not { } name || !name.StartsWith(Prefix, StringComparison.Ordinal)) continue;
            if (Position(grid) is not { } g || Distance(g, c) > SearchRadius) continue;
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

    /// <summary>Read only: a named block of a W2 grid (for the sorters, which hold no inventory).</summary>
    private CubeBlockComponent? FindBlock(string gridName, string blockName)
    {
        var seen = 0;
        foreach (Entity grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++seen > MaxGrids) { fixtureScanTruncated = true; break; }
            if (!string.Equals(grid.DebugName, gridName, StringComparison.Ordinal)) continue;
            CubeBlockComponent? found = null;
            grid.TryGet<CubeGridComponent>()?.VisitAllBlocksWithComponent<CubeBlockComponent>(b =>
            {
                if (found is null && string.Equals(b.Entity.DebugName, blockName, StringComparison.Ordinal)) found = b;
            }, includeSubgrids: false);
            return found;
        }
        return null;
    }

    private WorldExchange? Exchange => state.Capture().Ledger?.Exchange;

    /// <summary>Times ONE provider survey on the server scene (the call the host's refresh makes about once a second).</summary>
    private PortBindSurvey? TimeSurvey(List<Dictionary<string, object?>> into, string where)
    {
        if (Exchange is not { } exchange) return null;
        if (providerFirstTick < 0) providerFirstTick = ticks;
        var clock = Stopwatch.StartNew();
        var survey = provider.SurveyBindCandidates(server, exchange);
        clock.Stop();
        if (into.Count < MaxSamples)
            into.Add(new Dictionary<string, object?>
            {
                ["where"] = where,
                ["since"] = ticks - readyTick,
                ["ms"] = Math.Round(clock.Elapsed.TotalMilliseconds, 3),
                ["candidates"] = survey?.Candidates.Count,
                ["boundPorts"] = survey?.BoundPorts?.Count
            });
        if (survey?.Find(isoKey ?? FindPort(IsoPort)?.Key) is { ConveyorConnected: false } && isoIsolatedTick < 0) isoIsolatedTick = ticks;
        return survey;
    }

    private bool IsoIsolatedNow()
    {
        var key = isoKey ?? FindPort(IsoPort)?.Key;
        if (key is null || Exchange is not { } exchange) return false;
        var read = provider.PortFor(server, key)?.Observe(key, exchange.ItemDefinitionId);
        var isolated = read?.Observation?.Writers == PortWriters.Isolated;
        if (isolated && isoIsolatedTick < 0) isoIsolatedTick = ticks;
        return isolated;
    }

    /// <summary>The raw link facts of the watched ports (item 6 and 8 evidence), plus each port's survey verdict.</summary>
    private void LinkSample()
    {
        if (linkSamples.Count >= MaxSamples) return;
        var ports = Ports();
        var survey = Volatile.Read(ref capturedSurvey);
        var row = new Dictionary<string, object?> { ["since"] = ticks - readyTick, ["wallS"] = Math.Round(wall.Elapsed.TotalSeconds, 1) };
        foreach (var name in WatchedPorts)
        {
            if (!ports.TryGetValue(name, out var hit)) { row[name] = null; continue; }
            int? reach = null; bool? linked = null; string? error = null;
            try { reach = raw.ReachableInventories(hit.Inventory, LinkReachCap); linked = raw.PhysicallyLinked(hit.Inventory); }
            catch (Exception ex) { error = ex.GetType().Name; }
            row[name] = new Dictionary<string, object?>
            {
                ["reach"] = reach,
                ["linked"] = linked,
                ["error"] = error,
                ["surveyConveyor"] = survey?.Find(hit.Key)?.ConveyorConnected
            };
        }
        linkSamples.Add(row);
        cfg.WriteEvent("w2Links", null, row);
    }

    private void Presence(string when)
    {
        var key = isoKey ?? FindPort(IsoPort)?.Key;
        var measured = key is null ? null : provider.MeasurePresence(server, key);
        var character = Position(FindLocalCharacter());
        var port = FindPort(IsoPort);
        var block = port?.Block.Grid?.GetWorldTransform(port.Value.Block.AABB.Min).Position;
        var row = new Dictionary<string, object?>
        {
            ["when"] = when,
            ["since"] = ticks - readyTick,
            ["key"] = key,
            ["measuredMeters"] = measured is null ? null : Math.Round(measured.DistanceMeters, 3),
            ["measuredKeyMatches"] = measured?.PortKey == key,
            ["characterToBlockMeters"] = character is { } c && block is { } b ? Math.Round(Distance(c, b), 3) : null,
            ["seated"] = FindLocalCharacter()?.TryGet<SeatableComponent>()?.CurrentSeat is not null
        };
        presenceSamples.Add(row);
        cfg.WriteEvent("w2Presence", null, row);
    }

    /// <summary>Survey facts of every W2 container: listed, display name, static, conveyor verdict, and the bound port states.</summary>
    private void SurveyListing(string when)
    {
        var survey = TimeSurvey(surveyTimes, "listing:" + when);
        var ports = Ports();
        var rows = new List<Dictionary<string, object?>>();
        foreach (var (name, hit) in ports.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var candidate = survey?.Find(hit.Key);
            rows.Add(new Dictionary<string, object?>
            {
                ["block"] = name,
                ["key"] = hit.Key,
                ["listed"] = candidate is not null,
                ["displayName"] = candidate?.DisplayName,
                ["rawDisplayName"] = SafeDisplayName(hit.Inventory),
                ["isStatic"] = candidate?.IsStatic,
                ["isCargo"] = candidate?.IsCargoBlock,
                ["conveyor"] = candidate?.ConveyorConnected,
                ["loot"] = candidate?.IsLootContainer,
                ["distance"] = candidate is null ? null : Math.Round(candidate.DistanceMeters, 2),
                ["stacks"] = candidate?.Contents?.Count,
                ["buildProgress"] = hit.Block.BuildProgress,
                ["health"] = hit.Block.HealthIntegrity
            });
        }
        var detail = new Dictionary<string, object?>
        {
            ["when"] = when,
            ["since"] = ticks - readyTick,
            ["surveyNull"] = survey is null,
            ["candidates"] = survey?.Candidates.Count,
            ["foreignCandidates"] = survey?.Candidates.Count(c => !ports.Values.Any(p => p.Key == c.PortKey)),
            ["boundPorts"] = survey?.BoundPorts?.Select(p => p.Key + "=" + p.Value).ToArray(),
            ["ports"] = rows,
            ["truncated"] = fixtureScanTruncated,
            ["sorters"] = new[] { ("SortB", "SortBS"), ("SortU", "SortUS"), ("SortD", "SortDS") }.Select(s =>
            {
                var block = FindBlock(Prefix + s.Item1, Prefix + s.Item2);
                return new Dictionary<string, object?>
                {
                    ["block"] = s.Item2,
                    ["found"] = block is not null,
                    ["buildProgress"] = block?.BuildProgress,
                    ["health"] = block?.HealthIntegrity
                };
            }).ToArray()
        };
        surveyListing ??= detail;
        if (when == "afterBuy") surveyListing = detail;
        cfg.WriteEvent("w2Survey", null, detail);
    }

    private string? SafeDisplayName(InventoryComponent inventory)
    {
        try { return raw.DisplayName(inventory); }
        catch (Exception ex) { return "error:" + ex.GetType().Name; }
    }

    // ---- host submissions -------------------------------------------------------------------------------------------
    private void Pending(string label)
    {
        pending = label;
        pendingTick = ticks;
    }

    /// <summary>
    /// Host completions run on the server scene, except an early refusal, which completes synchronously on the engine
    /// queue: hop it to the server scene, so it neither reads an inventory off the scene thread nor waits on the gate there.
    /// </summary>
    private void OnServerScene(string label, Action run)
    {
        void Guarded()
        {
            try { run(); }
            catch (Exception ex)
            {
                cfg.WriteEvent("spikeStepError", ex.GetType().Name, new Dictionary<string, object?> { ["spike"] = "W2-completion-" + label, ["message"] = Trim(ex.Message) });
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
            cfg.WriteEvent("w2Result", error, detail);
            if (pending == label) pending = null;
        }
    }

    private void SetUp()
    {
        if (host is null) { results["setUp"] = new() { ["outcome"] = "noHost" }; return; }
        Pending("setUp");
        host.SubmitSetUp(new ExchangeSetUpRequest(state.SessionGeneration, state.Capture().Revision), () => true, result => OnServerScene("setUp", () =>
            Completed("setUp", new Dictionary<string, object?>
            {
                ["outcome"] = result is null ? "unknown" : result.Accepted ? "accepted" : "refused",
                ["refusal"] = result?.Refusal.ToString(),
                ["error"] = result?.Error,
                ["item"] = result?.Snapshot?.Ledger?.Exchange?.ItemDefinitionId
            }, result is { Accepted: false } ? result.Refusal.ToString() : null)));
    }

    private void Bind(string label, string stationId, string? portKey)
    {
        if (host is null || portKey is null) { results[label] = new() { ["label"] = label, ["outcome"] = "prerequisite", ["key"] = portKey }; return; }
        var survey = provider.SurveyBindCandidates(server, Exchange!)?.Find(portKey);
        var facts = new Dictionary<string, object?>
        {
            ["key"] = portKey,
            ["candidateListed"] = survey is not null,
            ["candidateStatic"] = survey?.IsStatic,
            ["candidateConveyor"] = survey?.ConveyorConnected,
            ["candidateDistance"] = survey is null ? null : Math.Round(survey.DistanceMeters, 2),
            ["settleSeconds"] = providerFirstTick < 0 ? null : (ticks - providerFirstTick) * 2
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
    /// Dev lever, stated in the report: binds a port the bind rules refuse, with the facts written here (static, isolated,
    /// 5 m away, 2.5 km from the other bound port), through the ledger's BindPort (no port I/O), so the TRADE-time refusal of
    /// that port can be measured. The real bind of the same port is attempted first through the host and must refuse.
    /// </summary>
    private void ForcedBind(string label, string stationId, string? portKey)
    {
        var snapshot = state.Capture();
        if (portKey is null || snapshot.Ledger?.Exchange is not { } exchange)
        {
            results[label] = new() { ["label"] = label, ["outcome"] = "prerequisite" };
            return;
        }
        var others = exchange.Ports.Where(p => p.StationId != stationId).ToDictionary(p => p.PortKey, _ => (double?)2_500);
        var current = exchange.Ports.FirstOrDefault(p => p.StationId == stationId);
        var facts = new PortBindFacts(portKey, true, PortWriters.Isolated, 5, others, current?.PortKey, CurrentPortState.Empty);
        var context = new LedgerCommandContext(LedgerCaller.AuthenticatedServer, state.SessionGeneration, snapshot.Revision);
        var result = state.BindPort(context, stationId, portKey, facts);
        var detail = new Dictionary<string, object?>
        {
            ["label"] = label,
            ["key"] = portKey,
            ["outcome"] = result.Accepted ? "accepted" : "refused",
            ["refusal"] = result.Refusal.ToString(),
            ["error"] = result.Error,
            ["forcedFacts"] = true
        };
        results[label] = detail;
        cfg.WriteEvent("w2Result", result.Accepted ? null : result.Refusal.ToString(), detail);
    }

    /// <summary>
    /// A trade as the panel makes it: the bound port's facts from the host's CapturePorts (or, with directRead, one provider
    /// read on the server scene, for a read before the host's first refresh), ExchangePanelView.Preview, then Submit. A port
    /// the provider cannot observe (the dynamic grid) gets an order built from the probe's seed amount, so the host decides.
    /// </summary>
    private void Trade(string label, string stationId, TradeSide side, long units, bool directRead, decimal? knownUnits = null)
    {
        var ledger = state.Capture().Ledger;
        var exchange = ledger?.Exchange;
        var binding = exchange?.Ports.FirstOrDefault(p => p.StationId == stationId);
        if (host is null || ledger is null || exchange is null || binding is null)
        {
            results[label] = new() { ["label"] = label, ["outcome"] = "prerequisite", ["bound"] = binding is not null };
            return;
        }
        var source = "capturePorts";
        ExchangePortView? view = null;
        if (!directRead && Volatile.Read(ref capturedPorts).FirstOrDefault(o => o.StationId == stationId && o.Observation.PortKey == binding.PortKey) is { } seen)
            view = ExchangePortView.FromObservation(stationId, exchange.ItemDefinitionId, seen.Observation, seen.DistanceMeters);
        if (view?.ObservedUnits is null)
        {
            source = "direct";
            if (providerFirstTick < 0) providerFirstTick = ticks;
            var read = provider.PortFor(server, binding.PortKey)?.Observe(binding.PortKey, exchange.ItemDefinitionId);
            if (read?.Observation is { } observation)
                view = ExchangePortView.FromObservation(stationId, exchange.ItemDefinitionId, observation, null);
        }
        var quote = ExchangePanelView.Preview(ledger, stationId, side, units, view, state.SessionGeneration, nonce++);
        var confirmation = quote.Confirmation;
        if (confirmation is null && knownUnits is { } known)
        {
            source = "probeOrder";
            var total = FrontierMarket.Quote(ledger.State, stationId, side, units);
            if (total.Error is null)
                confirmation = new ExchangeConfirmation(state.SessionGeneration, new StationOrder(StationExchange.NewOrderId(ledger.Revision, nonce++),
                    stationId, side, units, total.Total, binding.PortKey, exchange.ItemDefinitionId, (long)known, ledger.Revision));
        }
        if (confirmation is null)
        {
            results[label] = new() { ["label"] = label, ["outcome"] = "noConfirmation", ["previewRefusal"] = quote.Refusal, ["source"] = source };
            cfg.WriteEvent("w2Result", "NoConfirmation", results[label]);
            return;
        }
        if (label == "buy") buyConfirmation = confirmation;
        SubmitTrade(label, confirmation, source);
    }

    private void SubmitTrade(string label, ExchangeConfirmation confirmation, string source)
    {
        var port = FindPortByKey(confirmation.Order.PortKey);
        var ore = Item(IronOre);
        var before = port?.Inventory is { } inv && ore is not null ? (decimal)inv.CountItem(ore) : (decimal?)null;
        var creditsBefore = state.Capture().Ledger?.State.Credits;
        Pending(label);
        host!.Submit(confirmation, () => true, result => OnServerScene(label, () =>
        {
            var after = port?.Inventory is { } i && ore is not null ? (decimal)i.CountItem(ore) : (decimal?)null;
            Completed(label, new Dictionary<string, object?>
            {
                ["source"] = source,
                ["station"] = confirmation.Order.StationId,
                ["side"] = confirmation.Order.Side.ToString(),
                ["units"] = confirmation.Order.Units,
                ["key"] = confirmation.Order.PortKey,
                ["outcome"] = result is null ? "unknown" : result.Receipt?.Outcome.ToString() ?? (result.Replayed ? "replayed" : "refused"),
                ["refusal"] = result?.Refusal.ToString(),
                ["portRefusal"] = result?.PortRefusal.ToString(),
                ["error"] = result?.Error,
                ["replayed"] = result?.Replayed,
                ["nativeInvoked"] = result?.NativeInvoked,
                ["admission"] = result?.Admission?.ToString(),
                ["verificationFailures"] = result?.VerificationFailures.ToArray(),
                ["beforeUnits"] = result?.Receipt?.BeforeUnits,
                ["afterUnits"] = result?.Receipt?.AfterUnits,
                ["receiptTotal"] = result?.Receipt?.Total,
                ["oreBefore"] = before,
                ["oreAfter"] = after,
                ["oreDelta"] = before is { } b && after is { } a ? a - b : null,
                ["creditsBefore"] = creditsBefore,
                ["creditsAfter"] = result?.Snapshot?.Ledger?.State.Credits
            }, result is null ? "Unknown" : result.Receipt is null && !result.Replayed ? result.Refusal.ToString() : null);
        }));
    }

    private PortHit? FindPortByKey(string key) => Ports().Values.Where(p => p.Key == key).Select(p => (PortHit?)p).FirstOrDefault();

    private Entity? FindLocalCharacter()
    {
        var identities = server.TryGet<IdentitiesSessionComponent>() ?? server.SessionComponents.TryGet<IdentitiesSessionComponent>();
        var local = identities?.LocalIdentity;
        var seen = 0;
        foreach (Entity entity in server.GetEntitiesOfType<CharacterComponent>())
        {
            if (++seen > 64) break;
            if (entity.TryGetOwner() is { } owner && local is { } l && owner.Equals(l)) return entity;
        }
        return null;
    }

    /// <summary>The static, non-W2 grid with the most blocks within LargeBaseMaxMeters of the isolated port.</summary>
    private (Entity Grid, int Blocks)? LargestStaticGrid()
    {
        if (!surfaces.TryGetValue(IsoGrid, out var iso)) return null;
        (Entity, int)? best = null;
        var seen = 0;
        largeBaseScanTruncated = false;
        foreach (Entity grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++seen > MaxGrids) { largeBaseScanTruncated = true; break; }
            if (grid.DebugName is { } n && n.StartsWith(Prefix, StringComparison.Ordinal)) continue;
            if (grid.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Static) continue;
            if (Position(grid) is not { } p || Distance(p, iso) > LargeBaseMaxMeters) continue;
            var count = grid.TryGet<CubeGridComponent>()?.CubeBlockStorage.CubeBlockCount ?? 0;
            if (best is null || count > best.Value.Item2) best = (grid, count);
        }
        largeBaseGridsScanned = Math.Min(seen, MaxGrids);
        return best;
    }

    // ---- frame and surface rays (Survey) ----------------------------------------------------------------------------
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

    /// <summary>Physics DCS. The first frame whose Iso and Link rays both hit a voxel first gives the surface points; the
    /// other fixtures use that frame's hits where they have one and are skipped where not.</summary>
    private void CastRays(IPhysics physics)
    {
        var rows = new List<Dictionary<string, object?>>();
        for (var i = 0; i < frameForwards.Length && chosenFrame < 0; i++)
        {
            var x = GridAxis(frameForwards[i], frameUp, new Vector3(1, 0, 0));
            var z = GridAxis(frameForwards[i], frameUp, new Vector3(0, 0, 1));
            var hits = new Dictionary<string, Vector3D>(StringComparer.Ordinal);
            foreach (var fixture in Fixtures)
            {
                var top = Offset(Offset(frameCharacter, x, fixture.X, frameUp, RayAbove), z, fixture.Z, frameUp, 0);
                if (Ray(physics, top, i, fixture.Name, rows) is { } hit) hits[fixture.Name] = hit;
            }
            if (!hits.ContainsKey(IsoGrid) || !hits.ContainsKey(Prefix + "Link")) continue;
            chosenFrame = i;
            foreach (var (name, hit) in hits) surfaces[name] = hit;
        }
        rayRows = rows;
    }

    private Vector3D? Ray(IPhysics physics, Vector3D top, int frame, string role, List<Dictionary<string, object?>> rows)
    {
        var row = new Dictionary<string, object?> { ["frame"] = frame, ["role"] = role };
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

    // ==== SURVEY WRITES ==============================================================================================
    // Every world write of the probe itself is in this region, each method starts with the Survey guard, and the region is
    // entered only through SurveyTimeline (called only in Survey). The contract test LedgerW2GuardTests pins this. The
    // product host's set-up, bind and trade submissions are not probe writes: they pass the host's own gates.

    private void SurveyTimeline()
    {
        if (!Survey) return;
        if (pending is not null || Volatile.Read(ref finished) != 0) return;
        var since = ticks - readyTick;
        switch (stage)
        {
            case 0:
                Step("spawn", Spawn);
                stage = 1;
                break;
            case 1:
                Step("seed", Seed);
                Step("teleport", TeleportNearIso);
                Step("presence", () => Presence("afterTeleport"));
                Step("setUp", SetUp);
                stage = 2;
                break;
            case 2:
                if (Exchange is null)
                {
                    // Complete (not Fail) so the w2Summary carries the setUp refusal; the runner's outcome check
                    // (Get-SE2W2OutcomeFailures) then fails the launch on setUp != accepted.
                    if (since > 12) { cfg.WriteEvent("w2Timeline", "ExchangeNotSetUp", null); Complete(); }
                    break;
                }
                isoKey = FindPort(IsoPort)?.Key;
                Step("listing", () => SurveyListing("settleWindow"));
                Step("earlyBind", () => Bind("bindInsideSettleWindow", Quarry, isoKey));
                stage = 3;
                break;
            case 3:
                // Wait out the provider's settle window (it starts at the provider's first session read).
                if (providerFirstTick >= 0 && (ticks - providerFirstTick) * 2 >= SettleSeconds + 2 && IsoIsolatedNow()) stage = 4;
                else if (since > SettleGiveUpTicks) { cfg.WriteEvent("w2Timeline", "IsoNeverIsolated", null); stage = 4; }
                break;
            case 4:
                isoKey = FindPort(IsoPort)?.Key;
                Step("bind", () => Bind("bind", Quarry, isoKey));
                stage = 5;
                break;
            case 5:
                Step("listing", () => SurveyListing("afterBind"));
                isoOreBefore = FindPort(IsoPort)?.Inventory is { } inv && Item(IronOre) is { } ore ? (decimal)inv.CountItem(ore) : null;
                Step("buy", () => Trade("buy", Quarry, TradeSide.Buy, BuyUnits, directRead: false));
                stage = 6;
                break;
            case 6:
                Step("sell", () => Trade("sell", Quarry, TradeSide.Sell, SellUnits, directRead: false));
                stage = 7;
                break;
            case 7:
                if (buyConfirmation is { } retry) Step("replay", () => SubmitTrade("buyRetry", retry, "retry"));
                stage = 8;
                break;
            case 8:
                Step("listing", () => SurveyListing("afterBuy"));
                // Refused by the 2 km rule (the quarry's port is beside it), not by its conveyor (ADR-010 amendment 9).
                linkKey = FindPort(LinkPort)?.Key;
                Step("bindLinked", () => Bind("bindLinked", Foundry, linkKey));
                stage = 9;
                break;
            case 9:
                dynamicKey = FindPort(DynamicPort)?.Key;
                Step("bindDynamic", () => Bind("bindDynamic", Foundry, dynamicKey));
                stage = 10;
                break;
            case 10:
                Step("forcedLinked", () => ForcedBind("forcedBindLinked", Foundry, linkKey));
                stage = 11;
                break;
            case 11:
                Step("sellLinked", () => Trade("sellLinked", Foundry, TradeSide.Sell, 1, directRead: false, knownUnits: SeedOre));
                stage = 12;
                break;
            case 12:
            {
                // The dynamic grid falls after its spawn and its key follows its position: wait (at most DynamicSettleTicks)
                // until two reads agree, then force-bind and trade in the same tick so the bound key still resolves.
                var now = FindPort(DynamicPort)?.Key;
                var stable = now is not null && now == dynamicKeyPrevious;
                if (now != dynamicKeyPrevious) dynamicKeyDrifts++;
                dynamicKeyPrevious = now;
                if (!stable && ++dynamicWaitTicks < DynamicSettleTicks) break;
                dynamicKeyStable = stable;
                dynamicKey = now ?? dynamicKey;
                Step("forcedDynamic", () => ForcedBind("forcedBindDynamic", Foundry, dynamicKey));
                Step("sellDynamic", () => Trade("sellDynamic", Foundry, TradeSide.Sell, 1, directRead: false, knownUnits: SeedOre));
                stage = 14;
                break;
            }
            case 14:
                Step("presence", () => Presence("beforeLargeBase"));
                Step("largeBase", TeleportToLargeBase);
                stage = 15;
                break;
            case 15:
                for (var i = 0; i < 3; i++) Step("largeBaseSurvey", () => TimeSurvey(largeBaseTimes, "largeBase"));
                Step("presence", () => Presence("atLargeBase"));
                Step("teleportBack", TeleportNearIso);
                stage = 16;
                break;
            case 16:
                Step("presence", () => Presence("final"));
                Step("listing", () => SurveyListing("final"));
                Complete();
                break;
        }
    }

    /// <summary>The W2 fixtures, each on its own grid at its surface hit (Dyn 1 m above it), and the ore seeds.</summary>
    private void Spawn()
    {
        if (!Survey) return;
        var detail = new Dictionary<string, object?>();
        try
        {
            var prefabs = server.TryGet<IGridPrefabProvider>();
            var definitions = Singleton<DefinitionManager>.Instance;
            PrefabDefinition? cargo = null, sorter = null;
            var cargoFound = definitions is not null && definitions.TryGetDefinition<PrefabDefinition>(Cargo150ServerPrefab, out cargo!);
            var sorterFound = definitions is not null && definitions.TryGetDefinition<PrefabDefinition>(Sorter150ServerPrefab, out sorter!);
            detail["cargoPrefabFound"] = cargoFound;
            detail["sorterPrefabFound"] = sorterFound;
            detail["rayState"] = Volatile.Read(ref rayState);
            // The ray results are written on the physics scene; read them only once it published rayState 2.
            if (Volatile.Read(ref rayState) != 2 || prefabs?.GridPrefab is null || !cargoFound || cargo is null || chosenFrame < 0)
            {
                detail["prerequisite"] = false;
                return;
            }
            detail["rayError"] = rayError;
            detail["rays"] = rayRows;
            detail["chosenFrame"] = chosenFrame;
            detail["surfaces"] = surfaces.Keys.Order(StringComparer.Ordinal).ToArray();
            var forward = frameForwards[chosenFrame];
            var spawned = new List<string>();
            foreach (var fixture in Fixtures)
            {
                if (!surfaces.TryGetValue(fixture.Name, out var surface)) continue;
                var blocks = BlocksFor(fixture, cargo, sorterFound ? sorter : null);
                if (blocks is null) continue;
                var position = fixture.Dynamic ? Offset(surface, frameUp, 1.0, frameUp, 0) : surface;
                // No grid coordinate within 0.05 m of a half metre (PortKey refuses those): nudge along up by at most 0.3 m.
                foreach (var nudge in new[] { 0.0, 0.1, -0.1, 0.2, -0.2, 0.3, -0.3 })
                {
                    var candidate = Offset(position, frameUp, nudge, frameUp, 0);
                    if (FarFromHalf(candidate.X) && FarFromHalf(candidate.Y) && FarFromHalf(candidate.Z)) { position = candidate; break; }
                }
                var grid = LedgerSpikeNative.SpawnBlocks(server, prefabs.GridPrefab, position, F(forward), F(frameUp), fixture.Name,
                    fixture.Dynamic ? BodyArgs.Motion.Dynamic : BodyArgs.Motion.Static, blocks);
                spawned.Add(fixture.Name + (server.IsEntityInScene(grid) ? "" : "(notInScene)"));
            }
            detail["spawned"] = spawned;
        }
        finally
        {
            spawnDetail = detail;
            cfg.WriteEvent("w2Spawn", null, detail);
        }
    }

    /// <summary>The blocks of one fixture grid (cells in 0.25 m units). Ports linked through a sorter lie along grid Z, where
    /// both the Cargo150 and the Sorter150 have their front and back conveyor ports.</summary>
    private IReadOnlyList<LedgerSpikeNative.SpawnBlock>? BlocksFor(FixtureGrid fixture, PrefabDefinition cargo, PrefabDefinition? sorter)
    {
        if (!Survey) return null;
        var z1 = new Vector3I(0, 0, Spacing);
        var z2 = new Vector3I(0, 0, 2 * Spacing);
        return fixture.Port switch
        {
            IsoPort or DynamicPort => [new(Vector3I.Zero, cargo, fixture.Port)],
            LinkPort => [new(Vector3I.Zero, cargo, LinkPort), new(new Vector3I(Spacing, 0, 0), cargo, Prefix + "LinkB")],
            DamagedNeighbourPort => [new(Vector3I.Zero, cargo, DamagedNeighbourPort), new(new Vector3I(Spacing, 0, 0), cargo, Prefix + "DmgB", HealthIntegrity: DamagedHealth)],
            SortBuiltPort when sorter is not null => [new(Vector3I.Zero, cargo, SortBuiltPort), new(z1, sorter, Prefix + "SortBS"), new(z2, cargo, Prefix + "SortBB")],
            SortUnbuiltPort when sorter is not null => [new(Vector3I.Zero, cargo, SortUnbuiltPort), new(z1, sorter, Prefix + "SortUS", BuildProgress: UnbuiltProgress), new(z2, cargo, Prefix + "SortUB")],
            SortDamagedPort when sorter is not null => [new(Vector3I.Zero, cargo, SortDamagedPort), new(z1, sorter, Prefix + "SortDS", HealthIntegrity: DamagedHealth), new(z2, cargo, Prefix + "SortDB")],
            _ => null
        };
    }

    /// <summary>Moves the character TeleportBeyondIso metres past the isolated port (away from the other fixtures).</summary>
    private void TeleportNearIso()
    {
        if (!Survey) return;
        var character = FindLocalCharacter();
        if (character is null || Transform(character) is not { } before || !surfaces.TryGetValue(IsoGrid, out var iso) || chosenFrame < 0)
        {
            cfg.WriteEvent("w2Teleport", "Prerequisite", null);
            return;
        }
        var x = GridAxis(frameForwards[chosenFrame], frameUp, new Vector3(1, 0, 0));
        var target = Offset(iso, x, -TeleportBeyondIso, frameUp, TeleportUp);
        DevCharacterPlacement.Teleport(character, target, before.Orientation);
        var after = Position(character);
        cfg.WriteEvent("w2Teleport", null, new Dictionary<string, object?>
        {
            ["to"] = "iso",
            ["truncated"] = fixtureScanTruncated,
            ["afterFromTargetMeters"] = after is { } a ? Math.Round(Distance(a, target), 3) : null,
            ["afterToIsoMeters"] = after is { } b ? Math.Round(Distance(b, iso), 3) : null
        });
    }

    /// <summary>Moves the character 3 m above the origin of the largest static grid nearby, for the survey cost there.</summary>
    private void TeleportToLargeBase()
    {
        if (!Survey) return;
        var character = FindLocalCharacter();
        var best = LargestStaticGrid();
        largeBase = new Dictionary<string, object?>
        {
            ["found"] = best is not null,
            ["blocks"] = best?.Blocks,
            ["truncated"] = largeBaseScanTruncated,
            ["gridsScanned"] = largeBaseGridsScanned
        };
        if (character is null || Transform(character) is not { } before || best is null || Position(best.Value.Grid) is not { } origin)
        {
            cfg.WriteEvent("w2Teleport", "Prerequisite", largeBase);
            return;
        }
        var target = Offset(origin, frameUp, 3, frameUp, 0);
        largeBase["fromIsoMeters"] = surfaces.TryGetValue(IsoGrid, out var iso) ? Math.Round(Distance(origin, iso), 1) : null;
        DevCharacterPlacement.Teleport(character, target, before.Orientation);
        largeBase["afterFromTargetMeters"] = Position(character) is { } a ? Math.Round(Distance(a, target), 3) : null;
        cfg.WriteEvent("w2Teleport", null, new Dictionary<string, object?>(largeBase) { ["to"] = "largeBase" });
    }

    /// <summary>
    /// One tick after the spawn (the new grids are then in the scene): the linked and the dynamic port each get SeedOre, so a
    /// sell there is a valid order the host must refuse. A missing port is recorded as "missing".
    /// </summary>
    private void Seed()
    {
        if (!Survey) return;
        var detail = new Dictionary<string, object?>();
        var ore = Item(IronOre);
        var ports = Ports();
        foreach (var name in new[] { LinkPort, DynamicPort })
            detail["seed:" + name] = ore is not null && ports.TryGetValue(name, out var hit)
                ? LedgerSpikeNative.Deposit(hit.Inventory, ore, SeedOre)
                : "missing";
        detail["ports"] = ports.Keys.Order(StringComparer.Ordinal).ToArray();
        seedDetail = detail;
        cfg.WriteEvent("w2Seed", null, detail);
    }

    // ==== END SURVEY WRITES ==========================================================================================

    // ---- completion -------------------------------------------------------------------------------------------------
    private void Complete()
    {
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        timer?.Dispose();
        try { Summary(); }
        catch (Exception ex) { cfg.WriteEvent("spikeStepError", ex.GetType().Name, new Dictionary<string, object?> { ["spike"] = "W2-summary", ["message"] = Trim(ex.Message) }); }
        cfg.WriteEvent("spikeDone", null, new Dictionary<string, object?> { ["mode"] = cfg.Spike, ["ticks"] = ticks, ["stage"] = stage });
        done();
    }

    private Dictionary<string, object?>? Result(string label) => results.TryGetValue(label, out var r) ? r : null;

    private static object? Field(Dictionary<string, object?>? row, string key) => row is not null && row.TryGetValue(key, out var v) ? v : null;

    private void Summary()
    {
        var ledger = state.Capture().Ledger;
        var times = surveyTimes.Select(t => t["ms"]).OfType<double>().Order().ToArray();
        var large = largeBaseTimes.Select(t => t["ms"]).OfType<double>().Order().ToArray();
        var summary = new Dictionary<string, object?>
        {
            ["mode"] = cfg.Spike,
            ["stage"] = stage,
            ["tradingOptIn"] = PlayerDiagnostics.Settings.IFExchangeTrading,
            ["commandsPaused"] = LedgerRuntime.CommandsPaused,
            ["hostBuilt"] = host is not null,
            ["captureCalls"] = Volatile.Read(ref captureCalls),
            ["captureSurveys"] = Volatile.Read(ref captureSurveys),
            ["hostReports"] = hostReports.Count,
            ["providerFirstSince"] = providerFirstTick < 0 ? null : providerFirstTick - readyTick,
            ["isoIsolatedAfterSeconds"] = isoIsolatedTick < 0 || providerFirstTick < 0 ? null : (isoIsolatedTick - providerFirstTick) * 2,
            ["isoKey"] = isoKey,
            ["bindings"] = ledger?.Exchange?.Ports.Select(p => p.StationId + "=" + p.PortKey).ToArray(),
            ["receipts"] = ledger?.Exchange?.Receipts?.Length,
            ["credits"] = ledger?.State.Credits,
            ["revision"] = state.Capture().Revision,
            ["surveyMsMin"] = times.Length == 0 ? null : times[0],
            ["surveyMsMedian"] = times.Length == 0 ? null : times[times.Length / 2],
            ["surveyMsMax"] = times.Length == 0 ? null : times[^1],
            ["surveySamples"] = times.Length,
            ["largeBase"] = largeBase,
            ["largeBaseSurveyMs"] = large,
            ["presence"] = presenceSamples,
            ["results"] = results.Values.ToArray(),
            ["listing"] = surveyListing,
            ["verifyFirstRead"] = verifyFirstRead,
            ["spawnPorts"] = Field(seedDetail, "ports"),
            ["seed"] = seedDetail,
            ["dynamicKeyStable"] = dynamicKeyStable,
            ["dynamicKeyDrifts"] = dynamicKeyDrifts,
            ["dynamicWaitTicks"] = dynamicWaitTicks,
            ["completedOffScene"] = completedOffScene.ToArray(),
            ["linkSamples"] = linkSamples.Count,
            ["firstLinks"] = linkSamples.FirstOrDefault(),
            ["lastLinks"] = linkSamples.LastOrDefault()
        };
        // Short verdict fields the runner records; the doc entry reads the detail above.
        summary["setUp"] = Field(Result("setUp"), "outcome");
        summary["bindInsideSettleWindow"] = Field(Result("bindInsideSettleWindow"), "outcome");
        summary["bind"] = Field(Result("bind"), "outcome");
        summary["buy"] = Field(Result("buy"), "outcome");
        summary["sell"] = Field(Result("sell"), "outcome");
        summary["buyRetryReplayed"] = Field(Result("buyRetry"), "replayed");
        summary["sellLinkedPortRefusal"] = Field(Result("sellLinked"), "portRefusal");
        summary["sellLinkedNativeInvoked"] = Field(Result("sellLinked"), "nativeInvoked");
        summary["sellDynamicRefusal"] = Field(Result("sellDynamic"), "refusal");
        summary["sellDynamicNativeInvoked"] = Field(Result("sellDynamic"), "nativeInvoked");
        summary["verifySettlePortRefusal"] = Field(Result("verifySettleWindowBuy"), "portRefusal");
        summary["verifySettleNativeInvoked"] = Field(Result("verifySettleWindowBuy"), "nativeInvoked");
        summary["verifyReplayed"] = Field(Result("verifyReplay"), "replayed");
        summary["verifyBuyAfterSettle"] = Field(Result("verifyBuyAfterSettle"), "outcome");
        summary["isoOreBefore"] = isoOreBefore;
        // Truncation: the runner fails a launch whose fixture lookups were truncated and marks the large-base cost
        // inconclusive when its search was.
        summary["fixtureScanTruncated"] = fixtureScanTruncated;
        summary["largeBaseScanTruncated"] = largeBaseScanTruncated;
        summary["largeBaseGridsScanned"] = largeBaseGridsScanned;
        cfg.WriteEvent("w2Summary", null, summary);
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
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------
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
