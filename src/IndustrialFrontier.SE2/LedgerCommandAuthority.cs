namespace IndustrialFrontier.SE2;

public enum LedgerCallerSource { Unknown, LocalHost, Server, RemoteClient }

public enum LedgerAuthorityEnvironment { Unknown, SinglePlayer, ListenServer, DedicatedServer, Multiplayer }

/// <summary>Evidence supplied by a trusted in-process adapter, never by a client request.</summary>
public readonly record struct LedgerCaller(LedgerCallerSource Source, bool Authenticated,
    long? LocalIdentity = null, ulong? RemoteClientId = null)
{
    // Internal: only the ledger runtime/plugin, the guarded test driver and the contract tests use it.
    internal static LedgerCaller AuthenticatedServer => new(LedgerCallerSource.Server, true);
}

/// <summary>A command is bound to the live session and to the revision observed before it was queued.</summary>
public readonly record struct LedgerCommandContext(LedgerCaller Caller, Guid SessionGeneration, long ExpectedRevision);

public static class LedgerCommandAuthority
{
    public static LedgerCommandRefusal Check(LedgerCommandContext context, LedgerAuthorityEnvironment environment,
        Guid sessionGeneration, long currentRevision)
    {
        var caller = CheckCaller(context, environment, sessionGeneration);
        if (caller != LedgerCommandRefusal.None) return caller;
        return context.ExpectedRevision == currentRevision ? LedgerCommandRefusal.None : LedgerCommandRefusal.StaleRevision;
    }

    /// <summary>
    /// Every check of <see cref="Check"/> except the revision: session generation, caller source, environment and
    /// authentication. A station order (ADR-010 admission order) resolves replay and conflict from its journal
    /// AFTER this and BEFORE any revision check, so an identical retry after a lost response gets its receipt back.
    /// </summary>
    public static LedgerCommandRefusal CheckCaller(LedgerCommandContext context, LedgerAuthorityEnvironment environment,
        Guid sessionGeneration)
    {
        if (sessionGeneration == Guid.Empty || context.SessionGeneration != sessionGeneration)
            return LedgerCommandRefusal.StaleSessionGeneration;
        if (context.Caller.Source == LedgerCallerSource.RemoteClient)
            return environment == LedgerAuthorityEnvironment.DedicatedServer
                ? LedgerCommandRefusal.DedicatedRemoteUnsupported : LedgerCommandRefusal.RemoteCallerUnsupported;
        if (context.Caller.Source is not (LedgerCallerSource.LocalHost or LedgerCallerSource.Server))
            return LedgerCommandRefusal.UnknownCaller;
        if (environment is LedgerAuthorityEnvironment.ListenServer or LedgerAuthorityEnvironment.Multiplayer)
            return LedgerCommandRefusal.MultiplayerUnsupported;
        if (environment == LedgerAuthorityEnvironment.DedicatedServer)
            return LedgerCommandRefusal.DedicatedServerUnsupported;
        if (environment != LedgerAuthorityEnvironment.SinglePlayer)
            return LedgerCommandRefusal.UnknownAuthorityEnvironment;
        if (!context.Caller.Authenticated ||
            (context.Caller.Source == LedgerCallerSource.LocalHost && (context.Caller.LocalIdentity is null or 0)))
            return LedgerCommandRefusal.UnauthenticatedCaller;
        return LedgerCommandRefusal.None;
    }
}
