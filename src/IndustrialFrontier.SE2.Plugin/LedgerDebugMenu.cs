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

    internal void Update(GameCoreScene? scene)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        try
        {
            var candidate = FindHost(scene);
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

    private static Host? FindHost(GameCoreScene? scene)
    {
        if (!LedgerRuntime.Enabled || GameFeatureConfig.MultiplayerEnabled || scene?.GameServer is not { } serverEntity ||
            serverEntity.TryGet<GameSessionHostComponent>() is null ||
            serverEntity.TryGet<WorldSessionComponent>()?.OwnedSession is not { IsUnloading: false } server ||
            scene.GameClient?.TryGet<WorldSessionComponent>()?.OwnedSession is not { IsUnloading: false } client ||
            ReferenceEquals(server, client) || client.SessionComponents.TryGet<DebugMenuSessionComponent>() is null ||
            server.SessionComponents.TryGet<LedgerSessionComponent>()?.ReadyState is not { } state)
            return null;
        return new(server, client, state);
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
