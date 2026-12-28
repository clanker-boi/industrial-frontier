using System.Diagnostics;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Utils;

namespace IndustrialFrontier.SE2.LedgerDriver;

// DEV/TEST ONLY (never in the Player package; the Player policy forbids this type name). Reads every named port crate of one
// grid once per simulation tick while the Visible/Snapshot probe takes a link away (disconnect-ship, remove-block), and hands
// each reading to LedgerIsolationWatch. It writes nothing to the world.
//
// Timing: each sample queues the next through the engine's update queue (run once a frame) and from there onto the server
// scene, the same two steps a product trade takes, so a sample sees what a trade in that tick would see. A continuation
// never re-queues itself on the scene directly: the scene drains its queue until empty, so that would never return. The
// game clock proves the coverage: a step longer than one tick is counted as missed and fails the watch.
internal sealed class LedgerIsolationSampler
{
    internal const int MaxCrates = 4;
    private static readonly TimeSpan WallLimit = TimeSpan.FromSeconds(60);

    internal sealed record Crate(string Name, string Key, InventoryComponent Inventory);

    private readonly LedgerDriverConfig cfg;
    private readonly Session server;
    private readonly IExchangePortProvider provider;
    private readonly string itemDefinitionId;
    private readonly long seq;
    private readonly string op;
    private readonly CubeGridComponent grid;
    private readonly CubeBlockComponent linkBlock;
    private readonly (ConnectorComponent Station, ConnectorComponent Ship)? pair;
    private readonly (Crate Crate, LedgerIsolationWatch Watch)[] crates;
    private readonly Stopwatch wall = Stopwatch.StartNew();
    private string? error;
    private volatile bool done;

    /// <summary>Server scene: takes the sample before the action. The caller then acts and calls <see cref="Acted"/> in the
    /// same continuation.</summary>
    internal LedgerIsolationSampler(LedgerDriverConfig cfg, Session server, IExchangePortProvider provider, string itemDefinitionId, long seq,
        string op, CubeGridComponent grid, CubeBlockComponent linkBlock, (ConnectorComponent Station, ConnectorComponent Ship)? pair, IReadOnlyList<Crate> crates)
    {
        (this.cfg, this.server, this.provider, this.itemDefinitionId, this.seq, this.op) = (cfg, server, provider, itemDefinitionId, seq, op);
        (this.grid, this.linkBlock, this.pair) = (grid, linkBlock, pair);
        this.crates = crates.Take(MaxCrates).Select(c => (c, new LedgerIsolationWatch(pair is not null))).ToArray();
        Sample();
    }

    /// <summary>Server scene, right after the action: reads again in the same tick, then once every tick.</summary>
    internal void Acted()
    {
        foreach (var (_, watch) in crates) watch.Acted();
        Sample();
        Queue();
    }

    internal void Stop(string reason)
    {
        if (done) return;
        error ??= reason;
        Finish();
    }

    /// <summary>Server scene: the state file's isolationWatch.</summary>
    internal Dictionary<string, object?> Facts()
    {
        var finished = done;
        var rows = crates.Select(c =>
        {
            var facts = c.Watch.Facts(finished);
            facts["block"] = c.Crate.Name;
            return facts;
        }).ToArray();
        return new Dictionary<string, object?>
        {
            ["seq"] = seq,
            ["op"] = op,
            ["done"] = finished,
            ["verdict"] = !finished ? "Running" : error is null && crates.All(c => c.Watch.Problems().Length == 0) ? "Pass" : "Fail",
            ["error"] = error,
            ["crates"] = rows
        };
    }

    private void Queue()
    {
        if (done) return;
        try
        {
            if (!VRageCore.HasValue) { Stop("NoCore"); return; }
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                if (done) return;
                try { server.Scene.MoveToDCS().OnCompleted(Next); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { Stop(ex.GetType().Name); }
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Stop(ex.GetType().Name); }
    }

    private void Next()
    {
        if (done) return;
        try
        {
            if (server.IsUnloading) { Stop("SessionUnloading"); return; }
            Sample();
            if (crates.All(c => c.Watch.Covered)) { Finish(); return; }
            if (wall.Elapsed > WallLimit) { Stop("TimedOut"); return; }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Stop(ex.GetType().Name); return; }
        Queue();
    }

    private void Sample()
    {
        var time = server.TryGet<IGameTime>() ?? throw new InvalidOperationException("No game time.");
        var locked = pair is { } p ? Read(() => Holds(p.Station, p.Ship) || Holds(p.Ship, p.Station)) : null;
        var present = Read(() =>
        {
            var found = false;
            grid.VisitAllBlocksWithComponent<CubeBlockComponent>(b => found |= ReferenceEquals(b, linkBlock), includeSubgrids: false);
            return found;
        });
        foreach (var (crate, watch) in crates)
        {
            string? writers = null;
            PortStatus? status = null;
            try { writers = provider.PortFor(server, crate.Key)?.Observe(crate.Key, itemDefinitionId).Observation?.Writers.ToString(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            try { status = provider.StatusFor(server, crate.Key); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            watch.Add(new IsolationSample(time.FrameTime.TotalSeconds, time.DeltaTime.TotalSeconds, writers, status?.Kind.ToString(),
                status?.Reason.ToString(), locked, present, LedgerPortFacts.AnyLink(crate.Inventory)));
        }
    }

    /// <summary>True when this connector is locked to that one.</summary>
    internal static bool Holds(ConnectorComponent own, ConnectorComponent other) => own.IsConnected && ReferenceEquals(own.ConnectedEntity, other.Entity);

    private static bool? Read(Func<bool> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private void Finish()
    {
        if (done) return;
        done = true;
        var facts = Facts();
        cfg.WriteEvent("isolationWatch", (string?)facts["verdict"] == "Pass" ? null : error ?? "WatchFailed", facts);
    }
}
