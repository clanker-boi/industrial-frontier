using Keen.Game2.Client.Debugging;
using Keen.Game2.Game.RuntimeSystems.GameSessions;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core.DebugMenu;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;
using static IndustrialFrontier.SE2.Plugin.LedgerHostCommands;

namespace IndustrialFrontier.SE2.Plugin;

// DEV BUILD ONLY (Configuration=Dev): the legacy Debug Menu entry (IF_R00_LEDGER_DEBUG, needs developer mode).
// Listed only in the Dev item group of PluginSources.props; never part of the Player plugin.

/// <summary>Optional local Debug Menu. The engine queue owns the registration and the server scene owns commands.</summary>
internal sealed class LedgerDebugMenu(Action<string> report) : IDisposable
{
    private const string Category = "Industrial Frontier";
    private const string Name = "World ledger";

    private volatile Host? host;
    private LedgerDebugEntry? entry;
    private int disposed;
    private HostGate? lastGate;

    internal void Update(GameCoreScene? scene)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        try
        {
            var candidate = FindDebugHost(scene, out var gate);
            if (gate != lastGate)
            {
                // Plugin Info file log only, never an engine-log Warning (FirstLogMessageException).
                lastGate = gate;
                report($"Ledger debug host gate {gate}: {DescribeChecks(scene)}.");
            }
            if (candidate != host) Detach();
            if (candidate is null) return;

            if (entry is null)
            {
                var menu = Singleton<DebugMenuManager>.Instance;
                // The native registry warns on a duplicate name, even when the instance differs.
                foreach (var registered in menu.GetRegisteredObjects())
                    if (registered.Category == Category && registered.Name == Name) return;
                var newEntry = new LedgerDebugEntry((action, revision) => QueueCommand(candidate, action, revision));
                newEntry.UpdateValues(candidate.State.Capture());
                host = candidate;
                entry = newEntry;
                menu.RegisterDebugObject(Category, Name, newEntry);
                report("Ledger debug menu registered for the local host.");
            }
            else if (entry.UpdateValues(candidate.State.Capture()))
                Singleton<DebugMenuManager>.Instance.RefreshObjectValues(entry);
        }
        catch (Exception ex) { report($"Ledger debug update failed ({ex.GetType().Name})."); }
    }

    private static Host? FindDebugHost(GameCoreScene? scene, out HostGate gate)
    {
        var candidate = FindHost(scene, out gate);
        if (candidate is null || HasDebugMenu(candidate)) return candidate;
        gate = HostGate.NoClientDebugMenu;
        return null;
    }

    private static bool HasDebugMenu(Host candidate) =>
        candidate.Client.SessionComponents.TryGet<DebugMenuSessionComponent>() is not null;

    internal static HostGate Diagnose(GameCoreScene? scene)
    {
        FindDebugHost(scene, out var gate);
        return gate;
    }

    /// <summary>
    /// Every host check evaluated on its own (no short circuit), for the plugin's Info file log only.
    /// hostDefaultTag records the old default-tag lookup beside the tagged one.
    /// </summary>
    internal static string DescribeChecks(GameCoreScene? scene)
    {
        var serverEntity = scene?.GameServer;
        var server = serverEntity?.TryGet<WorldSessionComponent>()?.OwnedSession;
        var client = scene?.GameClient?.TryGet<WorldSessionComponent>()?.OwnedSession;
        var component = server?.SessionComponents.TryGet<LedgerSessionComponent>();
        // Only booleans: their text is culture-invariant.
        return
            $"ledgerEnabled={LedgerRuntime.Enabled} multiplayer={GameFeatureConfig.MultiplayerEnabled} scene={scene is not null} " +
            $"gameServer={serverEntity is not null} hostTagged={serverEntity?.TryGet<GameSessionHostComponent>(StringId.Get(HostedProviderTag)) is not null} " +
            $"hostDefaultTag={serverEntity?.TryGet<GameSessionHostComponent>() is not null} serverSession={server is not null} " +
            $"serverUnloading={server?.IsUnloading} clientSession={client is not null} clientUnloading={client?.IsUnloading} " +
            $"distinct={server is not null && client is not null && !ReferenceEquals(server, client)} " +
            $"clientDebugMenu={client?.SessionComponents.TryGet<DebugMenuSessionComponent>() is not null} " +
            $"ledgerComponent={component is not null} ledgerReady={component?.ReadyState is not null}";
    }

    private void QueueCommand(Host selected, LedgerHostAction action, long expectedRevision) =>
        Queue(selected, action, expectedRevision, () => Volatile.Read(ref disposed) == 0 && ReferenceEquals(selected, host),
            feedback => Complete(selected, action, feedback), report, HasDebugMenu);

    private void Complete(Host selected, LedgerHostAction action, string feedback)
    {
        if (!ReferenceEquals(selected, host) || entry is null) return;
        var snapshot = selected.State.Capture();
        entry.UpdateValues(snapshot, feedback);
        Singleton<DebugMenuManager>.Instance.RefreshObjectValues(entry);
        report($"Ledger debug {action}. {feedback} Revision {snapshot.Revision}.");
    }

    private void Detach()
    {
        var previous = entry;
        entry = null;
        host = null;
        if (previous is not null) Singleton<DebugMenuManager>.Instance.UnregisterObject(previous);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0) Dispatch(Detach, report);
    }
}
