using IndustrialFrontier.Core;
using Keen.Game2.Game.RuntimeSystems.GameSessions;
using Keen.Game2.Simulation;
using Keen.VRage.Core;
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

    /// <summary>R00 review finding 7: a ledger from a newer mod build is an "update" case, not "could not read".</summary>
    public const string UpdateRequired =
        "This world was saved by a newer version of Industrial Frontier, so it is read-only here. Please update the mod. Saving keeps that data unchanged.";

    public static string? For(LedgerSessionMode mode) => mode switch
    {
        LedgerSessionMode.Uninitialized => Uninitialized,
        LedgerSessionMode.Rejected => Rejected,
        LedgerSessionMode.Quarantined => Quarantined,
        _ => null
    };

    public static string? For(LedgerSnapshot snapshot) =>
        snapshot.Mode == LedgerSessionMode.Rejected && snapshot.InitStatus == WorldLedgerDecodeStatus.FutureVersion
            ? UpdateRequired : For(snapshot.Mode);
}

/// <summary>
/// DEFAULT OFF. Until an explicit TryEnable, the indexer adds no component and no ledger exists.
/// The Player build has no enable path yet (R00.5 phase 3/4 adds the per-world opt-in); only the
/// guarded, test-only ledger driver enables it, through the Dev-only LedgerRuntime.Dev.cs part.
/// </summary>
public static partial class LedgerRuntime
{
    private static readonly object Gate = new();
    private static bool enabled;
    private static GameCompatibility? compatibility;
    private static volatile bool allowUntestedBuild;

    public static bool Enabled
    {
        get { lock (Gate) return enabled; }
    }

    /// <summary>
    /// R00.5 phase 6: this plugin's embedded IF.BuiltAgainstGame / IF.TestedOnGame metadata against the running
    /// VRage.Core version. Computed once per process and never throws; an unreadable version gives Unknown.
    /// </summary>
    public static GameCompatibility Compatibility
    {
        get
        {
            lock (Gate)
                return compatibility ??= GameCompatibilityCheck.FromAssembly(typeof(LedgerRuntime).Assembly, RunningGameVersion());
        }
    }

    /// <summary>
    /// The player's "Allow on untested build" opt-in (owner decision Q3), off by default. Merge point: the
    /// settings.json loader (PR #50 / phase 4 Settings tab) sets it from CompatibilitySettings.FromSection.
    /// </summary>
    public static bool AllowUntestedBuild
    {
        get => allowUntestedBuild;
        set => allowUntestedBuild = value;
    }

    /// <summary>Ledger commands pause on an untested build unless the player opted in. Reading never pauses.</summary>
    public static bool CommandsPaused => Compatibility.CommandsPaused(AllowUntestedBuild);

    public static string? CompatibilityBanner => Compatibility.Banner(AllowUntestedBuild);

    private static Version? RunningGameVersion()
    {
        try { return typeof(VRageCore).Assembly.GetName().Version; }
        catch (Exception) { return null; } // never crash the game over a version read; Unknown pauses commands
    }

    public static void Disable()
    {
        lock (Gate)
        {
            enabled = false;
            ResetDevHooks();
        }
    }

    // Dev only (LedgerSessionComponent.Dev.cs): clears the observer and the fixture grant. Called under Gate.
    static partial void ResetDevHooks();
}

/// <summary>
/// Supported session-configuration entry (proven by the SessionMarker probe): called after native
/// session components are declared and before the saved snapshot is applied. Server only.
/// </summary>
[MetadataIndexer]
public sealed partial class LedgerSessionIndexer : MetadataIndexerBase<LedgerSessionIndexer>, ISessionConfigurator
{
    public void ConfigureSession(SessionBuilder sessionBuilder)
    {
        WithheldServerSession(sessionBuilder);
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
            NotifyConfigureFailed(ex);
            throw; // an enabled world must not silently run without its ledger component
        }
    }

    static partial void NotifyConfigureFailed(Exception error);

    // Dev only (R00.5 phase 3 opt-in spike, LedgerSessionComponent.Dev.cs): while the ledger is disabled, the guarded
    // driver may remember a server builder so a saved ledger entry can declare the component late. No body, so no
    // call, in Player.
    static partial void WithheldServerSession(SessionBuilder? sessionBuilder);
}

/// <summary>
/// Server session component persisted by the native "sessioncomponents" snapshot. [Init] classifies
/// the saved payload, OnSessionLoaded marks commands ready, [Serializer] writes the pre-encoded
/// snapshot. Touches no inventory, funds, permissions or other game state.
/// </summary>
public sealed partial class LedgerSessionComponent : SessionComponent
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
                () => ClassifyAuthority(Session, multiplayerAtLoad))
            {
                // Untested game build: commands pause, reading and capture stay as loaded (phase 6, Q3).
                CommandsPaused = () => LedgerRuntime.CommandsPaused
            };
            var payload = ob?.Payload;
            if (string.IsNullOrEmpty(payload)) PlantForMissingLedger(ref payload);
            var status = created.Init(payload);
            state = created;
            NotifyInitialized(created, status);
        }
        catch (Exception ex)
        {
            // Leave state null: the serializer then fails loudly instead of saving an empty ledger.
            NotifyFailed("ledgerInit", ex);
        }
    }

    protected override void OnSessionLoaded()
    {
        base.OnSessionLoaded();
        var current = state;
        if (current is null) return;
        current.MarkReady();
        NotifyReady(current);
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
        // One volatile read of an immutable pre-encoded snapshot: no encoding, locks or awaits. No writer lock
        // by design: see LedgerSessionState.Capture for why the scene-thread fact, not a lock, is what matters.
        var snapshot = current.Capture();
        ob.Payload = snapshot.Text ?? throw new InvalidDataException("Ledger snapshot has no string payload.");
        NotifyCaptured(snapshot);
    }

    // Test-driver hooks, implemented only in the Dev build (LedgerSessionComponent.Dev.cs). In the Player
    // build these partial methods have no body, so the compiler removes every call and its arguments.
    partial void PlantForMissingLedger(ref string? payload);
    partial void NotifyInitialized(LedgerSessionState created, WorldLedgerDecodeStatus status);
    partial void NotifyReady(LedgerSessionState current);
    partial void NotifyCaptured(LedgerSnapshot snapshot);
    partial void NotifyFailed(string phase, Exception error);
}
