using System.Diagnostics;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace IndustrialFrontier.SE2.LedgerDriver;

/// <summary>
/// ADR-008 retail fixture probe (test-only driver, never shipped, never linked into the contract tests).
/// Every 2 s, up to 60 s while grids stream in, it queues ONE server-scene continuation that reads the
/// exact fixture key; once the container is present it runs the whole <see cref="FixtureScript"/> inside
/// that same synchronous continuation, so no native or ledger state can interleave, then requests the
/// optional run-bound save. No Harmony, no patching, no reflection.
/// </summary>
internal sealed class LedgerFixtureProbe(LedgerDriverConfig cfg, LedgerSessionState ledger, Session server, Action done) : ILedgerUiProbe
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private readonly Stopwatch elapsed = new();
    private readonly object gate = new();
    private Timer? timer;
    private int disposed;
    private int queued;
    private int finished;
    private int attempts;
    private string? lastFailure;

    public void Start()
    {
        cfg.WriteEvent("fixtureProbe", null, new Dictionary<string, object?> { ["operations"] = cfg.Fixture?.Operations.Length });
        elapsed.Start();
        timer = new Timer(_ => Queue(), null, Interval, Interval);
    }

    private void Queue()
    {
        if (Volatile.Read(ref disposed) != 0 || Volatile.Read(ref finished) != 0 ||
            Interlocked.CompareExchange(ref queued, 1, 0) != 0) return;
        if (elapsed.Elapsed > Timeout)
        {
            Finish("fixtureFailed", "Timeout", lastFailure);
            Interlocked.Exchange(ref queued, 0);
            return;
        }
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
                        try { lock (gate) Attempt(); }
                        catch (Exception ex) { Finish("fixtureFailed", ex.GetType().Name, null); }
                        finally { Interlocked.Exchange(ref queued, 0); }
                    });
                }
                catch (Exception ex)
                {
                    Finish("fixtureFailed", ex.GetType().Name, null);
                    Interlocked.Exchange(ref queued, 0);
                }
            });
            submitted = true;
        }
        catch (Exception ex) { Finish("fixtureFailed", ex.GetType().Name, null); }
        finally { if (!submitted) Interlocked.Exchange(ref queued, 0); }
    }

    /// <summary>Runs on the server scene thread. Retries only while the exact container is not yet streamed in.</summary>
    private void Attempt()
    {
        if (Volatile.Read(ref disposed) != 0 || Volatile.Read(ref finished) != 0) return;
        var script = cfg.Fixture!;
        attempts++;
        var onScene = server.Scene.IsCurrentThreadDCS();
        var thread = Thread.CurrentThread.Name;
        if (!onScene) { Finish("fixtureFailed", StorageInspector.NotOnServerSceneThread, null); return; }
        if (ledger.Mode != LedgerSessionMode.Active) { lastFailure = "Ledger" + ledger.Mode; return; }
        var adapter = new FixtureInventoryAdapter(server, script.Key);
        var probe = adapter.Observe(script.ItemDefinitionId);
        if (probe.Observation is null)
        {
            lastFailure = probe.Failure;
            if (probe.Failure is FixtureInventoryAdapter.NotFound) return; // grids still streaming in
            Finish("fixtureFailed", probe.Failure, null);
            return;
        }
        cfg.WriteEvent("fixtureFound", null, new Dictionary<string, object?>
        {
            ["attempts"] = attempts,
            ["elapsedMs"] = (long)elapsed.Elapsed.TotalMilliseconds
        });
        FixtureScript.Run(cfg, ledger, LedgerRuntime.FixtureGrantFor(ledger), adapter, thread, onScene);
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        timer?.Dispose();
        done();
    }

    private void Finish(string phase, string? error, string? lastSeen)
    {
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        timer?.Dispose();
        cfg.WriteEvent(phase, error, new Dictionary<string, object?> { ["attempts"] = attempts, ["lastFailure"] = lastSeen });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        timer?.Dispose();
    }
}

/// <summary>
/// The ONLY place that names native inventory mutation (ADR-008). Observe re-selects the exact key through
/// the read-only StorageInspector on the current server-scene continuation; Apply uses the engine's own
/// supported all-or-nothing paths (AddItemByDef with allowPartial false, RemoveItemByDef with an exact
/// amount) on the inventory selected by the immediately preceding Observe of the same continuation.
/// </summary>
internal sealed class FixtureInventoryAdapter(Session server, string fixtureKey) : IFixtureInventory
{
    public const string NotFound = "FixtureNotFound";
    private InventoryComponent? selected;
    private int selectedThread;

    public FixtureRead Observe(string itemDefinitionId)
    {
        selected = null;
        if (!server.Scene.IsCurrentThreadDCS()) return FixtureRead.Unavailable(StorageInspector.NotOnServerSceneThread);
        if (server.IsUnloading) return FixtureRead.Unavailable(StorageInspector.SessionUnloading);
        var inspection = StorageInspector.Inspect(server, fixtureKey, out var inventory);
        if (inspection.Failure is { } failure) return FixtureRead.Unavailable(failure);
        if (inventory is null || inspection.Selected is null ||
            !string.Equals(inspection.Selected.Key, fixtureKey, StringComparison.Ordinal))
            return FixtureRead.Unavailable(NotFound);
        var stacks = new List<FixtureStack>();
        FixtureItemTraits? target = null;
        foreach (var stack in inventory.Items)
        {
            var id = stack.Definition.Guid.ToString("D");
            stacks.Add(new FixtureStack(id, (decimal)stack.Amount, stack.MetaData is not null));
            if (target is null && string.Equals(id, itemDefinitionId, StringComparison.Ordinal))
                target = new FixtureItemTraits(id, stack.Definition.IsStackable, stack.Definition.IsDivisible,
                    (decimal)stack.Definition.MassPerUnit, stack.Definition.CanFitInventoryFilter(inventory));
        }
        var mass = inventory.Mass;
        selected = inventory;
        selectedThread = Environment.CurrentManagedThreadId;
        return new FixtureRead(new FixtureObservation(fixtureKey, stacks.AsReadOnly(), (decimal)mass.Current, (decimal)mass.Max,
            target, Thread.CurrentThread.Name), null);
    }

    public decimal Apply(FixtureIntent intent)
    {
        var inventory = selected ?? throw new InvalidOperationException("No observed fixture inventory.");
        selected = null; // one effect per observation
        if (selectedThread != Environment.CurrentManagedThreadId || !server.Scene.IsCurrentThreadDCS() || server.IsUnloading)
            throw new InvalidOperationException("Fixture continuation changed.");
        if (!string.Equals(intent.FixtureKey, fixtureKey, StringComparison.Ordinal) || intent.Units is < 1 or > FixtureExchange.MaxUnits)
            throw new ArgumentOutOfRangeException(nameof(intent));
        ItemDefinition? definition = null;
        foreach (var stack in inventory.Items)
            if (string.Equals(stack.Definition.Guid.ToString("D"), intent.ItemDefinitionId, StringComparison.Ordinal))
            {
                definition = stack.Definition;
                break;
            }
        if (definition is null) throw new InvalidOperationException("Fixture item definition not present.");
        FixedPoint units = (int)intent.Units;
        return intent.Direction == FixtureDirection.Deposit
            ? (decimal)inventory.AddItemByDef(definition, null, units, allowPartial: false)
            : (decimal)inventory.RemoveItemByDef(definition, units).Amount;
    }
}
