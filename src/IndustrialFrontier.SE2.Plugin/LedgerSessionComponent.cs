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
        set
        {
            var was = allowUntestedBuild;
            allowUntestedBuild = value;
            // R01 N2a: the economy tick's in-memory gate cannot see the opt-in; re-check at the next callback.
            if (value && !was) WakeEconomy();
        }
    }

    /// <summary>Ledger commands pause on an untested build unless the player opted in. Reading never pauses.</summary>
    public static bool CommandsPaused => Compatibility.CommandsPaused(AllowUntestedBuild);

    /// <summary>
    /// R01 D2: Frontier Exchange trading (and its port reads) stops on any untested build, whatever "Allow on untested
    /// build" says (<see cref="GameCompatibility.ExchangePaused"/>).
    /// </summary>
    public static bool ExchangePaused => Compatibility.ExchangePaused;

    // R01 N2a: the ledger component of the live server session that runs the economy tick, if any. Set when its
    // driver starts, cleared (only by that component) when it stops.
    private static LedgerSessionComponent? economyOwner;

    // The loaded server session's ledger component: whose world the per-world trading default applies to.
    private static LedgerSessionComponent? liveOwner;

    internal static void SessionLive(LedgerSessionComponent owner) => Volatile.Write(ref liveOwner, owner);

    internal static void SessionGone(LedgerSessionComponent owner) => Interlocked.CompareExchange(ref liveOwner, null, owner);

    /// <summary>The loaded world's ledger id, or empty (no loaded ledger). Any thread.</summary>
    internal static Guid LiveWorld => Volatile.Read(ref liveOwner)?.ReadyState?.Capture().Ledger?.WorldBindingId ?? Guid.Empty;

    internal static void EconomyStarted(LedgerSessionComponent owner) => Volatile.Write(ref economyOwner, owner);

    internal static void EconomyStopped(LedgerSessionComponent owner) => Interlocked.CompareExchange(ref economyOwner, null, owner);

    /// <summary>
    /// Re-open the economy tick gate of the live session so its next periodic callback asks the scheduler at once.
    /// For changes the gate cannot observe. N2a wires only "Allow on untested build" (the setter above); the commands
    /// that set up, unpause or reconfigure the Exchange must call it when they land, or the tick waits out one
    /// re-check period. Any thread; no ledger access; a no-op without a running tick.
    /// </summary>
    internal static void WakeEconomy() => Volatile.Read(ref economyOwner)?.Wake();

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
            Volatile.Write(ref liveOwner, null);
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

    // R01 N2a economy tick: ONE scheduler and periodic driver per session (EconomyScheduler's plausibility baseline
    // lives in the instance), created in OnSessionLoaded and stopped in OnBeforeSessionUnloaded. A reload builds a
    // new component and so a new pair. Only a world with this component (a saved ledger entry or the Enable flow)
    // ever gets one: a never-enabled world has no component, no driver and no ledger access.
    private readonly object economyGate = new();
    private EconomyScheduler? economyScheduler;
    private PeriodicEconomyTickDriver? economyDriver;
    private bool economyStopped;

    internal EconomyScheduler? EconomyScheduler { get { lock (economyGate) return economyScheduler; } }
    internal PeriodicEconomyTickDriver? EconomyDriver { get { lock (economyGate) return economyDriver; } }

    /// <summary>Last periodic tick attempt, for diagnostics. Read it on the server scene thread.</summary>
    internal EconomyTickResult? LastEconomyTick => EconomyDriver?.Last;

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
                CommandsPaused = () => LedgerRuntime.CommandsPaused,
                // R01 D2: Exchange trading refuses on an untested build even with "Allow on untested build" on.
                ExchangePaused = () => LedgerRuntime.ExchangePaused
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

    /// <summary>Starts the Exchange settle window's clock at load (implemented by the retail provider file, ExchangePortNative.cs).</summary>
    partial void StartSettleClock();

    /// <summary>One more try at the settle clock's start (the economy tick calls it until it is running).</summary>
    partial void RetrySettleClock(ref bool started);

    private bool RetrySettleClockNow()
    {
        var started = true; // without the retail file (contract doubles) there is nothing to retry
        RetrySettleClock(ref started);
        return started;
    }

    protected override void OnSessionLoaded()
    {
        base.OnSessionLoaded();
        var current = state;
        if (current is null) return;
        current.MarkReady();
        LedgerRuntime.SessionLive(this);
        StartSettleClock();
        StartEconomy(current);
        NotifyReady(current);
    }

    protected override void OnBeforeSessionUnloaded()
    {
        StopEconomy();
        LedgerRuntime.SessionGone(this);
        state?.EndSession();
        base.OnBeforeSessionUnloaded();
    }

    /// <summary>
    /// Re-open the tick gate (Exchange set up or unpaused, "Allow on untested build"): the next periodic callback asks
    /// the scheduler at once instead of waiting out the re-check period. Any thread; no ledger access.
    /// </summary>
    internal void Wake() => EconomyDriver?.Wake();

    // Idempotent: OnSessionLoaded may repeat, and a stopped session never restarts. Never throws into the engine; a
    // failure leaves the world without a tick (ledger commands are unaffected) and is written to the plugin log.
    private void StartEconomy(LedgerSessionState current)
    {
        var server = Session;
        if (server is null) return;
        lock (economyGate)
        {
            if (economyStopped || economyDriver is not null) return;
            PeriodicEconomyTickDriver? driver = null;
            try
            {
                var host = new EconomyTickHost(server, RetrySettleClockNow);
                var scheduler = new EconomyScheduler(current, host, diagnostic: LedgerRuntime.Report);
                driver = new PeriodicEconomyTickDriver(scheduler, host,
                    noClockRetryCallbacks: TimerPeriodicSource.NoClockRetryCallbacks);
                driver.Start(CreatePeriodicSource(server));
                economyScheduler = scheduler;
                economyDriver = driver;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                driver?.Stop();
                LedgerRuntime.Report($"Economy tick not started: {ex.GetType().Name}.");
                return;
            }
            // Under the gate, so a concurrent StopEconomy can never leave this stopped component registered.
            LedgerRuntime.EconomyStarted(this);
        }
    }

    // Idempotent. After this no callback reaches the scheduler (the driver gates on its stopped flag, and the timer
    // subscription is disposed, so a continuation already queued does nothing).
    private void StopEconomy()
    {
        PeriodicEconomyTickDriver? driver;
        lock (economyGate)
        {
            economyStopped = true;
            driver = economyDriver;
            economyDriver = null;
            LedgerRuntime.EconomyStopped(this);
        }
        if (driver is null) return;
        try { driver.Stop(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { LedgerRuntime.Report($"Economy tick stop failed: {ex.GetType().Name}."); }
    }

    private static IEconomyPeriodicSource CreatePeriodicSource(Session server)
    {
#if IF_CONTRACT_TESTS
        // Never the real 2 s timer in the shared test process: an undisposed one keeps enqueuing into later tests' engine.
        return ContractPeriodicSource?.Invoke(server)
            ?? throw new InvalidOperationException("Contract tests must install a periodic source (ContractTestDefaults).");
#else
        return new TimerPeriodicSource(server);
#endif
    }

#if IF_CONTRACT_TESTS
    /// <summary>Contract tests only: replaces the 2 s timer source for the components they create (required there).</summary>
    internal static Func<Session, IEconomyPeriodicSource?>? ContractPeriodicSource { get; set; }
#endif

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
