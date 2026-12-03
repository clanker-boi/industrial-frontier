using IndustrialFrontier.Core;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Worlds;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Diagnostics;
using Keen.VRage.Library.Filesystem.StorageManagers;
using Keen.VRage.Library.Reflection;
using Keen.VRage.Library.Utils;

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

/// <summary>Test-driver hooks. Callbacks never alter the ledger contract; their failures are contained.</summary>
public interface ILedgerSessionObserver
{
    void LedgerInitialized(LedgerSessionState state, WorldLedgerDecodeStatus status);
    void LedgerReady(LedgerSessionState state, Session? server);
    void LedgerCaptured(LedgerSnapshot snapshot);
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

    public static bool Enabled
    {
        get { lock (Gate) return enabled; }
    }

    internal static ILedgerSessionObserver? Observer
    {
        get { lock (Gate) return observer; }
    }

    public static bool TryEnable(ILedgerSessionObserver? sessionObserver)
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
public sealed class LedgerSessionComponent : SessionComponent, IWorldLoadedListener
{
    // Written once in [Init]; commands wait for post-transition file binding.
    private volatile LedgerSessionState? state;
    private readonly LedgerSidecar sidecar = new(ReportBackup, action => _ = Task.Run(action));
    private ContainerId? requestedContainer;
    private volatile string? requestedContainerName;
    private bool bindingRequested;
    private bool bindingResolved;
    private ContainerId? offeredContainer;
    private int generation;
    private int loaded;
    private int unloading;

    [Init]
    private void Init(IndustrialFrontierLedgerObjectBuilder ob)
    {
        Init(); // base SessionComponent [Init], mirroring the native template
        try
        {
            // The indexer adds this component only to the server session builder.
            var created = new LedgerSessionState(true, WorldLedgerCodec.MaxPayloadBytes, sidecar.Published,
                offer => OfferIsCurrent() && sidecar.Retire(offer),
                offer => OfferIsCurrent() && sidecar.Confirm(offer));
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

    public void OnWorldLoaded()
    {
        if (state is null || Interlocked.Exchange(ref loaded, 1) != 0) return;
        try { RefreshBinding(initial: true); }
        catch (Exception ex)
        {
            sidecar.Unbind();
            FinishBinding(Volatile.Read(ref generation), true, null, "Unknown", null, ex.GetType().Name);
        }
    }

    protected override void OnBeforeSessionUnloaded()
    {
        Volatile.Write(ref unloading, 1);
        Interlocked.Increment(ref generation);
        sidecar.Unbind();
        base.OnBeforeSessionUnloaded();
    }

    private WorldSessionComponent? FindCurrentWorld()
    {
        if (Volatile.Read(ref unloading) != 0 || Session is null || Session.IsUnloading || !VRageCore.HasValue) return null;
        var engine = Singleton<VRageCore>.Instance.Engine;
        var world = (engine?.Scene?.UserObject as GameCoreScene)?.GameServer?.TryGet<WorldSessionComponent>();
        return world is not null && ReferenceEquals(world.OwnedSession, Session) ? world : null;
    }

    private bool OfferIsCurrent()
    {
        try { return offeredContainer is { } id && Equals(FindCurrentWorld()?.SaveContainerId, id); }
        catch (Exception ex)
        {
            ReportBackup(new("backupBinding", "Unknown", Result: ex.GetType().Name));
            return false;
        }
    }

    // Called at transition completion or on the engine update queue after snapshot capture.
    private void RefreshBinding(bool initial)
    {
        var world = FindCurrentWorld();
        var id = world?.SaveContainerId;
        if (!initial && Equals(id, requestedContainer) && (bindingRequested || (bindingResolved && !sidecar.IsSuspended))) return;
        requestedContainer = id;
        requestedContainerName = id?.Name;
        bindingRequested = true;
        bindingResolved = false;
        sidecar.Unbind();
        var request = Interlocked.Increment(ref generation);
        if (id is not { } containerId || world is null)
        {
            FinishBinding(request, initial, null, "Unbound", null, null);
            return;
        }
        _ = ResolveContainer(world, containerId, request, initial);
    }

    private async Task ResolveContainer(WorldSessionComponent world, ContainerId id, int request, bool initial)
    {
        string? path = null;
        var kind = "Unknown";
        WorldLedgerBackupDecodeResult? decoded = null;
        string? error = null;
        try
        {
            // A new manual save assigns its ID before capture, but the engine's metadata
            // file may not exist until the save completes. Never await this from [Serializer].
            if (!initial) await world.WaitForSavingToFinish();
            var container = await SaveHelper.TryGetSaveAsync(id);
            if (container is { } save)
            {
                kind = save.IsExternal ? "External" : "Local";
                if (!save.IsExternal)
                {
                    // The path resolver requires an existing file. Anchor on the engine's
                    // container metadata when the sidecar has yet to be created.
                    var handle = await save.GetFileHandleAsync(".container-info");
                    var parent = Path.GetDirectoryName(handle.GetAbsolutePath());
                    path = Path.Combine(parent ?? throw new IOException("Container path unavailable."), LedgerSidecar.FileName);
                    LedgerSidecar.ValidatePath(path);
                    if (initial) decoded = WorldLedgerBackupCodec.DecodeContainerBackup(LedgerSidecar.Read(path));
                }
            }
        }
        catch (Exception ex)
        {
            path = null;
            error = ex.GetType().Name;
        }

        DispatchBackup(() =>
        {
            if (request != Volatile.Read(ref generation)) return;
            var activeWorld = FindCurrentWorld();
            if (!ReferenceEquals(activeWorld, world) || !Equals(activeWorld?.SaveContainerId, id))
            {
                RefreshBinding(initial);
                return;
            }
            FinishBinding(request, initial, path, kind, decoded, error);
        });
    }

    private void FinishBinding(int request, bool initial, string? path, string kind,
        WorldLedgerBackupDecodeResult? decoded, string? error)
    {
        if (request != Volatile.Read(ref generation) || Volatile.Read(ref unloading) != 0 ||
            state is not { } current || Session?.IsUnloading == true) return;
        bindingRequested = false;
        bindingResolved = path is not null;
        ReportBackup(new("backupBinding", kind, Result: bindingResolved ? "Resolved" : error ?? "Unavailable"));
        if (path is not null) sidecar.Bind(path);
        if (!initial) return;
        if (decoded?.Backup is { } backup)
        {
            ReportBackup(LedgerSidecar.FromBackup("backupFound", backup));
            if (current.OfferContainerBackup(backup))
            {
                offeredContainer = requestedContainer;
                ReportBackup(LedgerSidecar.FromBackup("restoreOffered", backup));
            }
            else if (current.Capture().Ledger is { } ledger && ledger.WorldBindingId != backup.WorldBindingId)
                ReportBackup(LedgerSidecar.FromBackup("backupWorldMismatch", backup));
        }
        else if (decoded is not null) ReportBackup(new("backupRead", kind, Result: decoded.Status.ToString()));
        current.MarkReady();
        LedgerRuntime.Notify("ledgerReady", o => o.LedgerReady(current, Session));
    }

    private static void DispatchBackup(Action action)
    {
        try
        {
            if (VRageCore.HasValue) Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                try { action(); }
                catch (Exception ex) { ReportBackup(new("backupDispatchFailed", Result: ex.GetType().Name)); }
            });
        }
        catch (Exception ex) { ReportBackup(new("backupDispatchFailed", Result: ex.GetType().Name)); }
    }

    private static void ReportBackup(LedgerBackupObservation observation)
    {
        LedgerRuntime.Notify(observation.Phase, o => (o as ILedgerBackupObserver)?.LedgerBackupObserved(observation));
        if (observation.Phase == "backupWorldMismatch")
        {
            try { Log.Default.WriteLine(LogSeverity.Info, "Industrial Frontier ignored a backup with a different world ID."); }
            catch (Exception) { /* Diagnostics must not change load behavior. */ }
        }
    }

    [Serializer]
    private void Serialize(IndustrialFrontierLedgerObjectBuilder ob)
    {
        ArgumentNullException.ThrowIfNull(ob);
        var current = state ?? throw new InvalidOperationException("Ledger session state was never initialized.");
        // One volatile read of an immutable pre-encoded snapshot: no encoding, locks or awaits.
        var snapshot = current.Capture();
        ob.Payload = snapshot.Text ?? throw new InvalidDataException("Ledger snapshot has no string payload.");
        LedgerRuntime.Notify("captureCalled", o => o.LedgerCaptured(snapshot));
        if (snapshot.Ledger is null || !current.IsReady) return;
        try
        {
            // Save-as publishes its target before native capture. Pause the old destination
            // immediately while the update queue resolves the new one.
            if (FindCurrentWorld() is { } world &&
                !string.Equals(world.SaveContainerId?.Name, requestedContainerName, StringComparison.Ordinal))
                sidecar.SuspendWrites();
        }
        catch (Exception ex)
        {
            sidecar.SuspendWrites();
            ReportBackup(new("backupBinding", "Unknown", Result: ex.GetType().Name));
        }
        DispatchBackup(() =>
        {
            if (FindCurrentWorld() is null) return;
            RefreshBinding(initial: false);
            sidecar.Captured(snapshot);
        });
    }
}
