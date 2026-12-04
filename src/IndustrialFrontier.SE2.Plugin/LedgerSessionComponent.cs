using IndustrialFrontier.Core;
using Keen.Game2.Game.RuntimeSystems.GameSessions;
using Keen.Game2.Simulation;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Services.GameSessions;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.Library.Reflection;
using Keen.VRage.Multiplayer;

namespace IndustrialFrontier.SE2.Plugin;

/// <summary>User-facing texts. Logged only for now: no UI, never an engine-log warning.</summary>
public static class LedgerMessages
{
    public const string Uninitialized = LedgerSessionState.MissingLedgerWarning;
    public const string Rejected =
        "Industrial Frontier could not read this world's saved data, so it is read-only. Saving keeps that data unchanged; update the mod or load another save.";

    public const string Quarantined =
        "Industrial Frontier is holding this world's data in quarantine for review, so it is read-only. Nothing is deleted; saving keeps it.";

    public static string? For(LedgerSessionMode mode) => mode switch
    {
        LedgerSessionMode.Uninitialized => Uninitialized,
        LedgerSessionMode.Rejected => Rejected,
        LedgerSessionMode.Quarantined => Quarantined,
        _ => null
    };
}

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

/// <summary>
/// DEFAULT OFF. Until an explicit TryEnable, the indexer adds no component and no ledger exists.
/// Only the guarded, test-only ledger driver calls TryEnable today; this is not a player toggle.
/// </summary>
public static class LedgerRuntime
{
    private static readonly object Gate = new();
    private static bool enabled;
    private static ILedgerSessionObserver? observer;
    private static string? fixtureKey;
    private static FixtureWriteGrant? fixtureGrant;

    public static bool Enabled
    {
        get { lock (Gate) return enabled; }
    }

    internal static ILedgerSessionObserver? Observer
    {
        get { lock (Gate) return observer; }
    }

    /// <summary>
    /// ADR-008 physical fixture writes: null (off) unless the enabled test driver explicitly requested writes
    /// for one exact fixture key. The grant is minted for the FIRST ledger session that asks and is bound to
    /// that session generation: any other session (a reload, another world) gets null for the rest of the
    /// process. Nothing in the production plugin requests or uses one.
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

    public static void Disable()
    {
        lock (Gate)
        {
            enabled = false;
            observer = null;
            fixtureKey = null;
            fixtureGrant = null;
        }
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

/// <summary>
/// Supported session-configuration entry (proven by the SessionMarker probe): called after native
/// session components are declared and before the saved snapshot is applied. Server only.
/// </summary>
[MetadataIndexer]
public sealed class LedgerSessionIndexer : MetadataIndexerBase<LedgerSessionIndexer>, ISessionConfigurator
{
    public void ConfigureSession(SessionBuilder sessionBuilder)
    {
        if (!LedgerRuntime.Enabled || sessionBuilder is null || !sessionBuilder.IsServer) return;
        try
        {
            // The snapshot Apply step matches saved state by object-builder TYPE and replaces
            // this empty instance; without a save the component initializes from it (Missing).
            ref var components = ref sessionBuilder.SessionComponents;
            components.WithComponent<LedgerSessionComponent>(new IndustrialFrontierLedgerObjectBuilder());
        }
        catch (Exception ex)
        {
            LedgerRuntime.Notify("sessionConfigure", o => o.LedgerFailed("sessionConfigure", ex));
            throw; // an enabled world must not silently run without its ledger component
        }
    }
}

/// <summary>
/// Server session component persisted by the native "sessioncomponents" snapshot. [Init] classifies
/// the saved payload, OnSessionLoaded marks commands ready, [Serializer] writes the pre-encoded
/// snapshot. Touches no inventory, funds, permissions or other game state.
/// </summary>
public sealed class LedgerSessionComponent : SessionComponent
{
    // Written once in [Init]; read by OnSessionLoaded and the serializer.
    private volatile LedgerSessionState? state;
    internal LedgerSessionState? ReadyState => state is { IsReady: true } ready ? ready : null;

    [Init]
    private void Init(IndustrialFrontierLedgerObjectBuilder ob)
    {
        Init(); // base SessionComponent [Init], mirroring the native template
        try
        {
            // The indexer adds this component only to the server session builder.
            var multiplayerAtLoad = GameFeatureConfig.MultiplayerEnabled;
            var created = new LedgerSessionState(true, WorldLedgerCodec.MaxPayloadBytes,
                () => ClassifyAuthority(Session, multiplayerAtLoad));
            var payload = ob?.Payload;
            if (string.IsNullOrEmpty(payload) && LedgerRuntime.Observer is ILedgerFixturePlanter planter)
                payload = planter.PlantForMissingLedger();
            var status = created.Init(payload);
            state = created;
            LedgerRuntime.Notify("ledgerInit", o => o.LedgerInitialized(created, status));
        }
        catch (Exception ex)
        {
            // Leave state null: the serializer then fails loudly instead of saving an empty ledger.
            LedgerRuntime.Notify("ledgerInit", o => o.LedgerFailed("ledgerInit", ex));
        }
    }

    protected override void OnSessionLoaded()
    {
        base.OnSessionLoaded();
        var current = state;
        if (current is null) return;
        current.MarkReady();
        LedgerRuntime.Notify("ledgerReady", o => o.LedgerReady(current, Session));
    }

    protected override void OnBeforeSessionUnloaded()
    {
        state?.EndSession();
        base.OnBeforeSessionUnloaded();
    }

    internal static LedgerAuthorityEnvironment ClassifyAuthority(Session? session, bool multiplayerAtLoad = false)
    {
        if (session is null || session.IsUnloading) return LedgerAuthorityEnvironment.Unknown;
        if (session.TryGet<IServerGameSessionProvider>() is GameSessionDedicatedServerComponent)
            return LedgerAuthorityEnvironment.DedicatedServer;
        var inProcessHost = session.TryGet<IHostedGameSessionProvider>() is not null &&
            session.TryGet<IInProcessClientProvider>() is not null;
        var multiplayer = multiplayerAtLoad || GameFeatureConfig.MultiplayerEnabled;
        if (inProcessHost)
            return multiplayer ? LedgerAuthorityEnvironment.ListenServer : LedgerAuthorityEnvironment.SinglePlayer;
        return multiplayer ? LedgerAuthorityEnvironment.Multiplayer : LedgerAuthorityEnvironment.Unknown;
    }

    [Serializer]
    private void Serialize(IndustrialFrontierLedgerObjectBuilder ob)
    {
        ArgumentNullException.ThrowIfNull(ob);
        var current = state ?? throw new InvalidOperationException("Ledger session state was never initialized.");
        // Record which managed thread the engine captures on. ADR-008's goods/payment/receipt coupling holds
        // only if this is the server scene thread; DEV-002's harness fails a run where it is not.
        var thread = new LedgerCaptureThread(Environment.CurrentManagedThreadId, Thread.CurrentThread.Name, IsServerSceneThread(Session));
        // One volatile read of an immutable pre-encoded snapshot: no encoding, locks or awaits. No writer lock
        // by design: see LedgerSessionState.Capture for why the scene-thread fact, not a lock, is what matters.
        var snapshot = current.Capture();
        ob.Payload = snapshot.Text ?? throw new InvalidDataException("Ledger snapshot has no string payload.");
        LedgerRuntime.Notify("captureCalled", o => o.LedgerCaptured(snapshot, thread));
    }

    private static bool IsServerSceneThread(Session? session)
    {
        try { return session?.Scene?.IsCurrentThreadDCS() == true; }
        catch (Exception) { return false; } // a failed probe is "not proven", never a save failure
    }
}
