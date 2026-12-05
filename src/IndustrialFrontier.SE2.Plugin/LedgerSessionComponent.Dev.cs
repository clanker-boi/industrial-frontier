using IndustrialFrontier.Core;
using Keen.VRage.Core.Game.Systems;

namespace IndustrialFrontier.SE2.Plugin;

// DEV BUILD ONLY (Configuration=Dev, IF_DEV_HOOKS). Listed only in the Dev item group of PluginSources.props,
// so the Player plugin has no observer, no fixture planter and no physical-write grant.

/// <summary>
/// TEST-ONLY fixture seam, used by the guarded ledger driver (EDGE-013) to plant a deterministic
/// payload without editing a binary save. Consulted only when an opt-in observer implements it AND
/// the world's saved payload is Missing (null or empty), so it can never replace saved ledger data.
/// The planted string then follows the normal Init classification and serializer path.
/// </summary>
public interface ILedgerFixturePlanter
{
    string? PlantForMissingLedger();
}

/// <summary>
/// The managed thread a [Serializer] capture ran on, recorded inside Serialize itself. OnServerSceneThread is
/// the engine's own Scene.IsCurrentThreadDCS() answer for the component's session at that instant.
/// </summary>
public readonly record struct LedgerCaptureThread(int ManagedThreadId, string? Name, bool OnServerSceneThread);

/// <summary>Test-driver hooks. Callbacks never alter the ledger contract; their failures are contained.</summary>
public interface ILedgerSessionObserver
{
    void LedgerInitialized(LedgerSessionState state, WorldLedgerDecodeStatus status);
    void LedgerReady(LedgerSessionState state, Session? server);
    void LedgerCaptured(LedgerSnapshot snapshot, LedgerCaptureThread thread);
    void LedgerFailed(string phase, Exception error);
}

public static partial class LedgerRuntime
{
    private static ILedgerSessionObserver? observer;
    private static string? fixtureKey;
    private static FixtureWriteGrant? fixtureGrant;

    internal static ILedgerSessionObserver? Observer
    {
        get { lock (Gate) return observer; }
    }

    /// <summary>
    /// ADR-008 physical fixture writes: null (off) unless the enabled test driver explicitly requested writes
    /// for one exact fixture key. The grant is minted for the FIRST ledger session that asks and is bound to
    /// that session generation: any other session (a reload, another world) gets null for the rest of the
    /// process. Dev build only: the Player plugin has no grant, no fixture command and no physical write.
    /// </summary>
    internal static FixtureWriteGrant? FixtureGrantFor(LedgerSessionState? state)
    {
        lock (Gate)
        {
            if (!enabled || fixtureKey is null || state is null) return null;
            fixtureGrant ??= FixtureWriteGrant.TryCreate(fixtureKey, state.SessionGeneration);
            return fixtureGrant is not null && fixtureGrant.SessionGeneration == state.SessionGeneration ? fixtureGrant : null;
        }
    }

    internal static bool TryGrantFixtureWrites(string? key)
    {
        lock (Gate)
        {
            if (!enabled || fixtureKey is not null || !FixtureWriteGrant.IsExactKey(key)) return false;
            fixtureKey = key;
            return true;
        }
    }

    internal static bool TryEnable(ILedgerSessionObserver? sessionObserver)
    {
        lock (Gate)
        {
            if (enabled) return false;
            enabled = true;
            observer = sessionObserver;
            return true;
        }
    }

    static partial void ResetDevHooks()
    {
        observer = null;
        fixtureKey = null;
        fixtureGrant = null;
    }

    internal static void Notify(string phase, Action<ILedgerSessionObserver> callback)
    {
        var target = Observer;
        if (target is null) return;
        try { callback(target); }
        catch (Exception ex)
        {
            try { target.LedgerFailed(phase, ex); } catch (Exception) { /* never escape into the engine */ }
        }
    }
}

public sealed partial class LedgerSessionIndexer
{
    static partial void NotifyConfigureFailed(Exception error) =>
        LedgerRuntime.Notify("sessionConfigure", o => o.LedgerFailed("sessionConfigure", error));
}

public sealed partial class LedgerSessionComponent
{
    partial void PlantForMissingLedger(ref string? payload)
    {
        if (LedgerRuntime.Observer is ILedgerFixturePlanter planter) payload = planter.PlantForMissingLedger();
    }

    partial void NotifyInitialized(LedgerSessionState created, WorldLedgerDecodeStatus status) =>
        LedgerRuntime.Notify("ledgerInit", o => o.LedgerInitialized(created, status));

    partial void NotifyReady(LedgerSessionState current) =>
        LedgerRuntime.Notify("ledgerReady", o => o.LedgerReady(current, Session));

    // Record which managed thread the engine captures on, from inside Serialize. ADR-008's goods/payment/receipt
    // coupling holds only if this is the server scene thread; DEV-002's harness fails a run where it is not.
    partial void NotifyCaptured(LedgerSnapshot snapshot)
    {
        if (LedgerRuntime.Observer is null) return;
        var thread = new LedgerCaptureThread(Environment.CurrentManagedThreadId, Thread.CurrentThread.Name, IsServerSceneThread(Session));
        LedgerRuntime.Notify("captureCalled", o => o.LedgerCaptured(snapshot, thread));
    }

    partial void NotifyFailed(string phase, Exception error) =>
        LedgerRuntime.Notify(phase, o => o.LedgerFailed(phase, error));

    private static bool IsServerSceneThread(Session? session)
    {
        try { return session?.Scene?.IsCurrentThreadDCS() == true; }
        catch (Exception) { return false; } // a failed probe is "not proven", never a save failure
    }
}
