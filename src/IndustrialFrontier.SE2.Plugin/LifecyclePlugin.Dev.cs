using System.Runtime.CompilerServices;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core.Game.Systems;

namespace IndustrialFrontier.SE2.Plugin;

// DEV BUILD ONLY (Configuration=Dev, IF_DEV_HOOKS). Listed only in the Dev item group of PluginSources.props.
// The legacy Debug Menu entry (IF_R00_LEDGER_DEBUG), the opt-in positional storage inspection
// (IF_R00_STORAGE_BLOCK), its process-local handoff to the playtest driver and the private log folder
// (IF_R00_LOG_DIR) are test tools. The Player plugin has none of them.
public sealed partial class LifecyclePlugin
{
    private readonly LedgerDebugMenu? ledgerDebug;
    private readonly string? storageFilter;
    private Session? inspectedServer;
    private int serverStableProbes;
    private long inspectionGeneration;
    private StorageCompletion? storageCompletion;
    internal const int InspectionSettleProbes = 5;

    // Process-local diagnostic handoff to the separately loaded test driver. Weak keys do not
    // keep old game sessions alive. No game entity is read by this completion accessor.
    private static readonly ConditionalWeakTable<Session, StorageCompletion> Completions = new();
    private static readonly object CompletionGate = new();
    private sealed class StorageCompletion
    {
        private StorageInspection? result;
        private int invalidated;
        public void Invalidate() => Interlocked.Exchange(ref invalidated, 1);
        public void Complete(StorageInspection value) => Volatile.Write(ref result, value);
        public StorageInspection? Read()
        {
            var snapshot = Volatile.Read(ref result);
            return Volatile.Read(ref invalidated) == 0 ? snapshot : null;
        }
    }

    /// <summary>
    /// Null means no current completed PRODUCTION observation, never success. The test driver's
    /// own StorageInspector.Schedule calls cannot satisfy this gate. This is not authority.
    /// </summary>
    public static StorageInspection? GetCompletedStorageInspection(Session server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return Completions.TryGetValue(server, out var completion) ? completion.Read() : null;
    }

    internal LifecyclePlugin(Action<string> writeLog, bool startTimer, string? storageFilter = null, bool ledgerDebugEnabled = false)
        : this(writeLog)
    {
        this.storageFilter = string.IsNullOrWhiteSpace(storageFilter) ? null : storageFilter.Trim();
        if (ledgerDebugEnabled) ledgerDebug = new LedgerDebugMenu(Log);
        timer = Start(startTimer);
    }

    private static string? DevStorageFilterFromEnvironment() => Environment.GetEnvironmentVariable("IF_R00_STORAGE_BLOCK");

    private static bool DevLedgerDebugFromEnvironment() =>
        Environment.GetEnvironmentVariable("IF_R00_LEDGER_DEBUG") == "1" &&
        Environment.GetEnvironmentVariable("IF_R00_LEDGER_PANEL") != "1" &&
        !Environment.GetCommandLineArgs().Contains("-enableMultiplayer", StringComparer.OrdinalIgnoreCase);

    static partial void OverrideLogFolder(ref string? folder)
    {
        var logOverride = Environment.GetEnvironmentVariable("IF_R00_LOG_DIR");
        if (!string.IsNullOrWhiteSpace(logOverride)) folder = Path.GetFullPath(logOverride);
    }

    partial void ProbeLedgerDebug(GameCoreScene? scene) => ledgerDebug?.Update(scene);

    partial void ServerChanged()
    {
        Interlocked.Increment(ref inspectionGeneration);
        Volatile.Read(ref storageCompletion)?.Invalidate();
        Volatile.Write(ref storageCompletion, null);
        inspectedServer = null;
    }

    partial void ProbeStorage(GameCoreScene? scene, Session? server, bool serverChanged)
    {
        serverStableProbes = server is not null && !serverChanged
            ? Math.Min(serverStableProbes + 1, InspectionSettleProbes) : 0;

        // Empty/unset filter means no storage inspection in normal gameplay. '*' explicitly
        // requests discovery. Name filters are diagnostic; use an exact unambiguous key to repeat.
        var gameServer = scene?.GameServer?.TryGet<WorldSessionComponent>()?.OwnedSession;
        if (storageFilter is not null && server is not null && ReferenceEquals(server, gameServer) &&
            !ReferenceEquals(inspectedServer, server) && serverStableProbes >= InspectionSettleProbes)
        {
            inspectedServer = server;
            var generation = Volatile.Read(ref inspectionGeneration);
            bool IsCurrent() => Volatile.Read(ref disposed) == 0 &&
                Volatile.Read(ref inspectionGeneration) == generation &&
                ReferenceEquals(Volatile.Read(ref lastServer), server);
            var completion = new StorageCompletion();
            Volatile.Write(ref storageCompletion, completion);
            lock (CompletionGate)
            {
                Completions.Remove(server);
                Completions.Add(server, completion);
            }
            Log("Storage inspection scheduled on the server scene.");
            StorageInspector.Schedule(server, storageFilter == "*" ? null : storageFilter, result =>
            {
                if (!IsCurrent()) return;
                Log(result.Failure == StorageInspector.SessionUnloading
                    ? "Storage inspection skipped: session unloading." : result.Summary());
                // Publish only after its real log has completed, and only for the current generation.
                if (IsCurrent()) completion.Complete(result);
            }, IsCurrent);
        }
    }

    partial void DisposeDevHooks()
    {
        Interlocked.Increment(ref inspectionGeneration);
        Volatile.Read(ref storageCompletion)?.Invalidate();
        ledgerDebug?.Dispose();
    }
}
