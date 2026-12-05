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
/// R00.5 phase 4, per-world opt-in (owner decision Q2). The component is declared on a server session only when:
///   - the world's save holds a ledger entry: the serializer reads it between ConfigureSession and the snapshot
///     Apply step and declares it late on the remembered builder (<see cref="DeclareOnSavedEntry"/>), or
///   - the player chose "Enable Industrial Frontier for this world": a one-shot arm consumed by the next server
///     configure, which the Enable flow follows with an immediate save and reload of the same world.
/// A world with neither gets nothing, saves vanilla and loads without the mod. The Dev build adds the guarded
/// driver's TryEnable (declare on every server session) and the spike's Withhold mode (LedgerSessionComponent.Dev.cs).
/// </summary>
public static partial class LedgerRuntime
{
    private static readonly object Gate = new();
    private static bool enabled;
    private static GameCompatibility? compatibility;
    private static volatile bool allowUntestedBuild;
    private static SessionBuilder? serverBuilder;
    private static bool declared;
    private static bool enableArmed;
    private static Action<string>? reportSink;

    /// <summary>Dev only: true once the guarded driver called TryEnable. Always false in Player.</summary>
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
    /// The player's "Allow on untested build" opt-in (owner decision Q3), off by default. Set at launch from
    /// settings.json (CompatibilitySettings) and by the panel's Settings tab.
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

    /// <summary>The plugin log. Declare outcomes and component failures are written here in both builds.</summary>
    internal static void SetReport(Action<string>? sink) => Volatile.Write(ref reportSink, sink);

    internal static void ClearReport(Action<string> sink) => Interlocked.CompareExchange(ref reportSink, null, sink);

    internal static void Report(string text)
    {
        try { Volatile.Read(ref reportSink)?.Invoke(text); }
        catch (Exception) { /* logging must never reach the engine */ }
    }

    /// <summary>True while an Enable arm waits for the next server configure.</summary>
    public static bool EnableArmed
    {
        get { lock (Gate) return enableArmed; }
    }

    /// <summary>Arms the one-shot declare for the next server session. Only the Enable flow calls this, just
    /// before it reloads the world it saved. Refused while already armed.</summary>
    internal static bool ArmEnable()
    {
        lock (Gate)
        {
            if (enableArmed) return false;
            enableArmed = true;
            return true;
        }
    }

    /// <summary>Clears an arm that was not consumed (the reload failed or was cancelled). True if one was set.</summary>
    internal static bool DisarmEnable()
    {
        lock (Gate)
        {
            var was = enableArmed;
            enableArmed = false;
            return was;
        }
    }

    /// <summary>
    /// ConfigureSession for a server builder: remember it for a late declaration, and say whether to declare
    /// now (the Dev driver enabled the ledger, or an Enable arm is consumed here).
    /// </summary>
    internal static bool ServerSessionConfiguring(SessionBuilder builder, out string? reason)
    {
        lock (Gate)
        {
            serverBuilder = builder;
            declared = false;
            reason = enabled ? "dev driver" : enableArmed ? "enable" : null;
            enableArmed = false;
            return reason is not null;
        }
    }

    internal static void Declare(SessionBuilder builder)
    {
        ref var components = ref builder.SessionComponents;
        // The snapshot Apply step matches saved state by object-builder TYPE and replaces this empty instance;
        // without a saved entry the component initializes from it (Missing, then Initialize).
        components.WithComponent<LedgerSessionComponent>(new IndustrialFrontierLedgerObjectBuilder());
    }

    internal static void MarkDeclared(SessionBuilder builder)
    {
        lock (Gate) if (ReferenceEquals(serverBuilder, builder)) declared = true;
    }

    /// <summary>
    /// Called from the object-builder serializer each time a saved ledger entry is read. Declares the component on
    /// the remembered server builder once. Outcome: Declared, AlreadyDeclared, NoBuilder (no load in progress),
    /// Withheld (Dev spike only) or Failed:&lt;type&gt;. Cheap, and never throws into the engine's load.
    /// </summary>
    internal static string DeclareOnSavedEntry()
    {
        string outcome;
        lock (Gate)
        {
            var withheld = false;
            WithholdSavedEntry(ref withheld);
            if (withheld) outcome = "Withheld";
            else if (serverBuilder is null) outcome = "NoBuilder";
            else if (declared) outcome = "AlreadyDeclared";
            else
            {
                try
                {
                    Declare(serverBuilder);
                    declared = true;
                    outcome = "Declared";
                }
                catch (Exception ex) { outcome = "Failed:" + ex.GetType().Name; }
            }
        }
        Report($"Saved ledger entry read: {outcome}.");
        SavedEntryOutcome(outcome);
        return outcome;
    }

    /// <summary>The server session exists now (its snapshot was applied): a later snapshot read in this process
    /// must not declare onto this builder.</summary>
    internal static void ServerSessionStarted()
    {
        lock (Gate)
        {
            serverBuilder = null;
            declared = false;
        }
    }

    public static void Disable()
    {
        lock (Gate)
        {
            enabled = false;
            serverBuilder = null;
            declared = false;
            enableArmed = false;
            ResetDevHooks();
        }
    }

    // Dev only (LedgerSessionComponent.Dev.cs): clears the observer, the fixture grant and the spike modes. Called
    // under Gate. Without a body the compiler removes each call.
    static partial void ResetDevHooks();
    static partial void WithholdSavedEntry(ref bool withheld);
    static partial void SavedEntryOutcome(string outcome);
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
        if (sessionBuilder is null || !sessionBuilder.IsServer) return;
        if (!LedgerRuntime.ServerSessionConfiguring(sessionBuilder, out var reason)) return;
        try
        {
            LedgerRuntime.Declare(sessionBuilder);
            LedgerRuntime.MarkDeclared(sessionBuilder);
            LedgerRuntime.Report($"Ledger component declared at configure ({reason}).");
        }
        catch (Exception ex)
        {
            LedgerRuntime.Report($"Ledger component declare failed at configure: {ex.GetType().Name}.");
            NotifyConfigureFailed(ex);
            throw; // a world being enabled must not silently run without its ledger component
        }
    }

    static partial void NotifyConfigureFailed(Exception error);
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
            LedgerRuntime.ServerSessionStarted();
            LedgerRuntime.Report($"Ledger loaded: {created.Mode} ({status}).");
            NotifyInitialized(created, status);
        }
        catch (Exception ex)
        {
            // Leave state null: the serializer then fails loudly instead of saving an empty ledger.
            LedgerRuntime.Report($"Ledger ledgerInit failed: {ex.GetType().Name}.");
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
