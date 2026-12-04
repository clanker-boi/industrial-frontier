using IndustrialFrontier.Core;
using Keen.Game2.Client.Debugging;
using Keen.Game2.Game.RuntimeSystems.GameSessions;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.DebugMenu;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer;

namespace IndustrialFrontier.SE2.Plugin;

internal enum LedgerDebugAction { Initialize, Advance }

/// <summary>Optional local Debug Menu. The engine queue owns the registration and the server scene owns commands.</summary>
internal sealed class LedgerDebugMenu(Action<string> report) : IDisposable
{
    private const string Category = "Industrial Frontier";
    private const string Name = "World ledger";

    private sealed record Host(Session Server, Session Client, LedgerSessionState State);
    private volatile Host? host;
    private LedgerDebugEntry? entry;
    private int disposed;
    private HostGate? lastGate;

    internal void Update(GameCoreScene? scene)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        try
        {
            var candidate = FindHost(scene, out var gate);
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

    // Retail adds GameSessionHostComponent with explicit tags only (IGameSessionProvider,
    // IServerGameSessionProvider, IHostedGameSessionProvider), so Entity.TryGet<T>() with the
    // default tag never finds it (EDGE-016 case h). Look it up under the hosted-provider tag; the
    // typed lookup still requires that exact component type, so the gate itself is unchanged.
    internal const string HostedProviderTag = "IHostedGameSessionProvider";

    /// <summary>The first host check that failed, in FindHost order; Ready when every check passes.</summary>
    internal enum HostGate
    {
        Ready, LedgerDisabled, Multiplayer, NoScene, NoGameServer, NoHostComponent, NoServerSession,
        ServerUnloading, NoClientSession, ClientUnloading, SameSession, NoClientDebugMenu, NoLedgerComponent, LedgerNotReady
    }

    private static Host? FindHost(GameCoreScene? scene) => FindHost(scene, out _);

    private static Host? FindHost(GameCoreScene? scene, out HostGate gate)
    {
        gate = HostGate.Ready;
        if (!LedgerRuntime.Enabled) gate = HostGate.LedgerDisabled;
        else if (GameFeatureConfig.MultiplayerEnabled) gate = HostGate.Multiplayer;
        else if (scene is null) gate = HostGate.NoScene;
        else if (scene.GameServer is not { } serverEntity) gate = HostGate.NoGameServer;
        else if (serverEntity.TryGet<GameSessionHostComponent>(StringId.Get(HostedProviderTag)) is null) gate = HostGate.NoHostComponent;
        else if (serverEntity.TryGet<WorldSessionComponent>()?.OwnedSession is not { } server) gate = HostGate.NoServerSession;
        else if (server.IsUnloading) gate = HostGate.ServerUnloading;
        else if (scene.GameClient?.TryGet<WorldSessionComponent>()?.OwnedSession is not { } client) gate = HostGate.NoClientSession;
        else if (client.IsUnloading) gate = HostGate.ClientUnloading;
        else if (ReferenceEquals(server, client)) gate = HostGate.SameSession;
        else if (client.SessionComponents.TryGet<DebugMenuSessionComponent>() is null) gate = HostGate.NoClientDebugMenu;
        else if (server.SessionComponents.TryGet<LedgerSessionComponent>() is not { } component) gate = HostGate.NoLedgerComponent;
        else if (component.ReadyState is not { } state) gate = HostGate.LedgerNotReady;
        else return new(server, client, state);
        return null;
    }

    internal static HostGate Diagnose(GameCoreScene? scene)
    {
        FindHost(scene, out var gate);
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

    private void QueueCommand(Host selected, LedgerDebugAction action, long expectedRevision) => Dispatch(() =>
    {
        if (!ReferenceEquals(selected, host)) return;
        if (FindHost(Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject as GameCoreScene) != selected)
        {
            var refusal = GameFeatureConfig.MultiplayerEnabled
                ? LedgerCommandRefusal.MultiplayerUnsupported : LedgerCommandRefusal.StaleSessionGeneration;
            Complete(selected, action, $"Command refused. {refusal}.");
            return;
        }
        selected.Server.Scene.MoveToDCS().OnCompleted(() =>
        {
            string feedback;
            try
            {
                var context = new LedgerCommandContext(ResolveCaller(selected.Server, selected.Client),
                    selected.State.SessionGeneration, expectedRevision);
                var result = Volatile.Read(ref disposed) == 0 && LedgerRuntime.Enabled && ReferenceEquals(selected, host)
                    ? Execute(selected.State, action, context) : null;
                feedback = result switch
                {
                    { Accepted: true } when action == LedgerDebugAction.Initialize => "World ledger initialized.",
                    { Accepted: true } => "Advanced one simulation tick.",
                    null => $"Command refused. {LedgerCommandRefusal.StaleSessionGeneration}.",
                    _ => $"Command refused. {result.Refusal}."
                };
            }
            catch (Exception ex) { feedback = $"Command failed. {ex.GetType().Name}."; }

            Dispatch(() => Complete(selected, action, feedback));
        });
    });

    private void Complete(Host selected, LedgerDebugAction action, string feedback)
    {
        if (!ReferenceEquals(selected, host) || entry is null) return;
        var snapshot = selected.State.Capture();
        entry.UpdateValues(snapshot, feedback);
        Singleton<DebugMenuManager>.Instance.RefreshObjectValues(entry);
        report($"Ledger debug {action}. {feedback} Revision {snapshot.Revision}.");
    }

    // Called on the server scene. The client UI contributes no caller identity.
    private static LedgerCaller ResolveCaller(Session server, Session client)
    {
        var unauthenticated = new LedgerCaller(LedgerCallerSource.LocalHost, false);
        if (server.IsUnloading || client.IsUnloading ||
            !server.Scene.IsCurrentThreadDCS() || ReferenceEquals(server, client) ||
            server.TryGet<IInProcessClientProvider>() is not { } provider ||
            client.TryGet<IInProcessClientProvider>() is not { } clientProvider ||
            server.TryGet<IdentitiesSessionComponent>() is not { } identities)
            return unauthenticated;
        var clientId = provider.LocalClientId;
        var localIdentity = identities.LocalIdentity;
        var authenticated = !clientId.Equals(default) && clientId.Equals(clientProvider.LocalClientId) &&
            !localIdentity.Equals(default) && identities.TryGetClientFromIdentity(localIdentity) is { } mapped &&
            mapped.Equals(clientId) && identities.GetClientIds().All(id => id.Equals(clientId));
        return authenticated ? new(LedgerCallerSource.LocalHost, true, (long)localIdentity) : unauthenticated;
    }

    internal static LedgerCommandResult Execute(LedgerSessionState state, LedgerDebugAction action, LedgerCommandContext context) => action switch
    {
        LedgerDebugAction.Initialize => state.InitializeForWorld(context, Guid.NewGuid()),
        LedgerDebugAction.Advance => state.Advance(context, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    private void Detach()
    {
        var previous = entry;
        entry = null;
        host = null;
        if (previous is not null) Singleton<DebugMenuManager>.Instance.UnregisterObject(previous);
    }

    private void Dispatch(Action action, bool cleanup = false)
    {
        try
        {
            if (!VRageCore.HasValue) return;
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                if (!cleanup && Volatile.Read(ref disposed) != 0) return;
                try { action(); }
                catch (Exception ex) { report($"Ledger debug dispatch failed ({ex.GetType().Name})."); }
            });
        }
        catch (Exception ex) { report($"Ledger debug dispatch failed ({ex.GetType().Name})."); }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0) Dispatch(Detach, cleanup: true);
    }
}
