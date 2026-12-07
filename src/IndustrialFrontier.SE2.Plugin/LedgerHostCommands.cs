using Keen.Game2.Game.RuntimeSystems.GameSessions;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer;

namespace IndustrialFrontier.SE2.Plugin;

internal enum LedgerHostAction { Initialize, Advance }

/// <summary>Resolves the local ledger host on the engine queue and authenticates writes on the server scene.</summary>
internal static class LedgerHostCommands
{
    // Retail registers GameSessionHostComponent with explicit provider tags (EDGE-016).
    internal const string HostedProviderTag = "IHostedGameSessionProvider";

    internal sealed record Host(Session Server, Session Client, LedgerSessionState State);

    internal enum HostGate
    {
        Ready, Multiplayer, DedicatedServer, NoScene, NoGameServer, NoHostComponent,
        NoServerSession, ServerUnloading, NoClientSession, ClientUnloading, SameSession,
        NoClientDebugMenu, NoLedgerComponent, LedgerNotReady, UnknownAuthorityEnvironment
    }

    // R00.5 phase 4: no global enable gate. A world has a ledger exactly when its server session has the
    // component (a saved entry, or the Enable flow); NoLedgerComponent is the panel's "not enabled" state.
    internal static Host? FindHost(GameCoreScene? scene, out HostGate gate)
    {
        var serverEntity = scene?.GameServer;
        var server = serverEntity?.TryGet<WorldSessionComponent>()?.OwnedSession;
        var environment = LedgerSessionComponent.ClassifyAuthority(server);
        if (environment == LedgerAuthorityEnvironment.DedicatedServer) gate = HostGate.DedicatedServer;
        else if (GameFeatureConfig.MultiplayerEnabled) gate = HostGate.Multiplayer;
        else if (scene is null) gate = HostGate.NoScene;
        else if (serverEntity is null) gate = HostGate.NoGameServer;
        else if (serverEntity.TryGet<GameSessionHostComponent>(StringId.Get(HostedProviderTag)) is null) gate = HostGate.NoHostComponent;
        else if (server is null) gate = HostGate.NoServerSession;
        else if (server.IsUnloading) gate = HostGate.ServerUnloading;
        else if (scene.GameClient?.TryGet<WorldSessionComponent>()?.OwnedSession is not { } client) gate = HostGate.NoClientSession;
        else if (client.IsUnloading) gate = HostGate.ClientUnloading;
        else if (ReferenceEquals(server, client)) gate = HostGate.SameSession;
        else if (server.SessionComponents.TryGet<LedgerSessionComponent>() is not { } component) gate = HostGate.NoLedgerComponent;
        else if (component.ReadyState is not { } state) gate = HostGate.LedgerNotReady;
        else if (environment != LedgerAuthorityEnvironment.SinglePlayer) gate = HostGate.UnknownAuthorityEnvironment;
        else
        {
            gate = HostGate.Ready;
            return new(server, client, state);
        }
        return null;
    }

    // Display may read local server state even when the host gate prevents mutation.
    internal static LedgerSessionState? FindState(GameCoreScene? scene)
    {
        var server = scene?.GameServer?.TryGet<WorldSessionComponent>()?.OwnedSession;
        return server is { IsUnloading: false }
            ? server.SessionComponents.TryGet<LedgerSessionComponent>()?.ReadyState : null;
    }

    internal static LedgerCommandRefusal RefusalFor(HostGate gate) => gate switch
    {
        HostGate.Ready => LedgerCommandRefusal.None,
        HostGate.Multiplayer => LedgerCommandRefusal.MultiplayerUnsupported,
        HostGate.DedicatedServer => LedgerCommandRefusal.DedicatedServerUnsupported,
        HostGate.NoLedgerComponent => LedgerCommandRefusal.NotLoaded,
        HostGate.LedgerNotReady => LedgerCommandRefusal.NotReady,
        HostGate.ServerUnloading or HostGate.ClientUnloading => LedgerCommandRefusal.StaleSessionGeneration,
        _ => LedgerCommandRefusal.UnknownAuthorityEnvironment
    };

    internal static void Queue(Host selected, LedgerHostAction action, long expectedRevision,
        Func<bool> isActive, Action<string> complete, Action<string> report,
        Func<Host, bool>? engineEligibility = null) => Dispatch(() =>
    {
        if (!isActive()) return;
        var current = FindHost(Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject as GameCoreScene, out var gate);
        if (current != selected || engineEligibility?.Invoke(selected) == false)
        {
            var refusal = gate is HostGate.Multiplayer or HostGate.DedicatedServer
                ? RefusalFor(gate) : LedgerCommandRefusal.StaleSessionGeneration;
            complete(Refused(refusal));
            return;
        }
        selected.Server.Scene.MoveToDCS().OnCompleted(() =>
        {
            string feedback;
            try
            {
                var context = new LedgerCommandContext(ResolveCaller(selected.Server, selected.Client),
                    selected.State.SessionGeneration, expectedRevision);
                var result = isActive() ? Execute(selected.State, action, context) : null;
                feedback = result switch
                {
                    { Accepted: true } when action == LedgerHostAction.Initialize => "World ledger initialized.",
                    { Accepted: true } => "Advanced one simulation tick.",
                    null => Refused(LedgerCommandRefusal.StaleSessionGeneration),
                    _ => Refused(result.Refusal)
                };
            }
            catch (Exception ex) { feedback = $"Command failed. {ex.GetType().Name}."; }

            Dispatch(() => { if (isActive()) complete(feedback); }, report);
        });
    }, report);

    private static string Refused(LedgerCommandRefusal refusal) => refusal switch
    {
        LedgerCommandRefusal.UntestedGameBuild => "Command paused. This game build is untested; the world data is unchanged.",
        LedgerCommandRefusal.UpdateRequired => "Command refused. This world was saved by a newer Industrial Frontier; please update the mod.",
        _ => $"Command refused. {refusal}."
    };

    // Called on the server scene. The client UI contributes no caller identity.
    internal static LedgerCaller ResolveCaller(Session server, Session client)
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

    /// <summary>The Player build's answer to Advance: never executed there, whatever the caller (ADR-010 amendment 7).</summary>
    internal const string DevOnlyAdvance = "Advance one tick is a Dev build control.";

    private static LedgerCommandResult Execute(LedgerSessionState state, LedgerHostAction action, LedgerCommandContext context) => action switch
    {
        LedgerHostAction.Initialize => state.InitializeForWorld(context, Guid.NewGuid()),
#if IF_DEV_HOOKS
        // R00 debug control: consumes stock and moves prices outside the economy clock (ADR-010 amendment 7).
        LedgerHostAction.Advance => state.Advance(context, 1),
#else
        LedgerHostAction.Advance => new LedgerCommandResult(LedgerCommandRefusal.Rejected, DevOnlyAdvance, null, null),
#endif
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    internal static void Dispatch(Action action, Action<string> report, Action? failed = null)
    {
        void Fail(Exception ex)
        {
            report($"Ledger host dispatch failed ({ex.GetType().Name}).");
            failed?.Invoke();
        }

        try
        {
            if (!VRageCore.HasValue)
            {
                failed?.Invoke();
                return;
            }
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                try { action(); }
                catch (Exception ex) { Fail(ex); }
            });
        }
        catch (Exception ex) { Fail(ex); }
    }
}
