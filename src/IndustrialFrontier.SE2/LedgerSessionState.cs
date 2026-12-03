using System.Text;
using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

/// <summary>Strict UTF-8 between the session object builder's string payload and ledger bytes.</summary>
public static class LedgerPayloadText
{
    private static readonly UTF8Encoding Strict = new(false, true);

    // Null and "" both map to empty bytes, which WorldLedgerCodec reports as Missing.
    public static bool TryGetBytes(string? text, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrEmpty(text)) return true;
        // Every char is at least one UTF-8 byte; refuse before allocating an oversize buffer.
        if (text.Length > WorldLedgerCodec.MaxPayloadBytes) return false;
        try { bytes = Strict.GetBytes(text); return true; }
        catch (EncoderFallbackException) { return false; }
    }

    public static bool TryGetText(ReadOnlySpan<byte> bytes, out string text)
    {
        text = string.Empty;
        try { text = Strict.GetString(bytes); return true; }
        catch (DecoderFallbackException) { return false; }
    }
}

/// <summary>
/// Unloaded: Init has not run. Uninitialized: no ledger in the save; waits for an explicit
/// InitializeForWorld. RestoreOffered: missing world payload with a matching backup. Rejected:
/// unreadable payload, read-only, captured unchanged. Quarantined: a ledger holding a journal
/// or the quarantine flag, or an Oversize payload held read-only and captured unchanged (ADR-007).
/// Client: never authoritative, read-only, captured unchanged.
/// </summary>
public enum LedgerSessionMode { Unloaded, Uninitialized, Active, Quarantined, Rejected, Client, RestoreOffered }

public enum LedgerCommandRefusal
{
    None, NotLoaded, NotServer, NotReady, Uninitialized, Rejected, Quarantined, AlreadyInitialized,
    InvalidWorld, DomainRejected, PayloadTooLarge, RevisionExhausted, RestoreOffered, BackupRetirementFailed, BackupUnavailable
}

/// <summary>
/// Immutable published state. Payload/Text are the exact bytes and string the session serializer
/// writes. For Rejected and Client they are the ORIGINAL input (whichever form Init received;
/// the other is null when it cannot be converted strictly). Uninitialized publishes empty, which
/// the object builder stores as "" and the next load decodes as Missing again.
/// </summary>
public sealed class LedgerSnapshot
{
    private readonly byte[]? payload;

    internal LedgerSnapshot(LedgerSessionMode mode, WorldLedgerDecodeStatus initStatus, WorldLedger? ledger,
        byte[]? payload, string? text, WorldLedgerBackup? restoreOffer = null, bool containerOffer = false)
    {
        Mode = mode;
        InitStatus = initStatus;
        Ledger = ledger;
        this.payload = payload;
        Text = text;
        RestoreOffer = restoreOffer;
        ContainerOffer = containerOffer;
    }

    public LedgerSessionMode Mode { get; }
    public WorldLedgerDecodeStatus InitStatus { get; }
    public WorldLedger? Ledger { get; }
    // Explicit: a null array must stay null, not become an empty ReadOnlyMemory.
    public ReadOnlyMemory<byte>? Payload => payload is null ? default(ReadOnlyMemory<byte>?) : new ReadOnlyMemory<byte>(payload);
    public string? Text { get; }
    public long Revision => Ledger?.Revision ?? -1;
    public WorldLedgerBackup? RestoreOffer { get; }
    internal bool ContainerOffer { get; }
    public string? RestoreCommandLabel => RestoreOffer is { } backup
        ? FormattableString.Invariant($"Restore Industrial Frontier data from backup (revision {backup.Revision}, {backup.WrittenUtc:u}, world {backup.WorldBindingId:D})")
        : null;
}

public sealed record LedgerCommandResult(LedgerCommandRefusal Refusal, string? Error, LedgerSnapshot? Snapshot,
    FrontierReceipt? Receipt)
{
    public bool Accepted => Refusal == LedgerCommandRefusal.None;
    // A SIMULATED ledger transition is not a native inventory write or payment commit.
    public bool CanCommitPayment => false;
}

/// <summary>
/// Engine-free session-component state machine for one WorldLedger. The native component calls
/// Init from [Init], MarkReady from OnSessionLoaded and Capture from [Serializer]. Commands
/// serialize on a writer lock and publish by swapping ONE volatile reference to an immutable,
/// pre-encoded snapshot. Capture reads that reference once: no encoding, locks or awaits.
///
/// Mode/journal rule: a ledger with a non-null Pending journal is always Quarantined. A loaded
/// journal is recovered WITHOUT evidence (never re-running its effect) and the quarantine is
/// published. Quarantine is sticky here, with or without a journal; clearing it requires an
/// explicit reviewed restoration this class does not provide. No command here creates a journal.
/// This proves nothing about native save ordering, writer exclusion or authority.
/// </summary>
public sealed class LedgerSessionState
{
    public const string MissingLedgerWarning =
        "If this world used Industrial Frontier before, its data was lost when it was saved without the mod; load a save made with it.";
    public const string BackupRestoreWarning = "The backup may not match the world's current cargo exactly.";

    private readonly object writer = new();
    private readonly bool server;
    private readonly int maxPayloadBytes;
    private readonly Action<LedgerSnapshot>? onPublished;
    private readonly Func<WorldLedgerBackup, bool>? retireOffer;
    private readonly Func<WorldLedgerBackup, bool>? confirmOffer;
    private volatile LedgerSnapshot? current;
    private volatile bool ready;

    public LedgerSessionState(bool isServer, int maxPayloadBytes = WorldLedgerCodec.MaxPayloadBytes)
        : this(isServer, maxPayloadBytes, null, null, null) { }

    internal LedgerSessionState(bool isServer, int maxPayloadBytes, Action<LedgerSnapshot>? onPublished,
        Func<WorldLedgerBackup, bool>? retireOffer, Func<WorldLedgerBackup, bool>? confirmOffer)
    {
        if (maxPayloadBytes is < 1 or > WorldLedgerCodec.MaxPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(maxPayloadBytes));
        server = isServer;
        this.maxPayloadBytes = maxPayloadBytes;
        this.onPublished = onPublished;
        this.retireOffer = retireOffer;
        this.confirmOffer = confirmOffer;
    }

    public LedgerSessionMode Mode => current?.Mode ?? LedgerSessionMode.Unloaded;
    public bool IsReady => ready;

    /// <summary>From [Init] with the object builder's string payload. Runs once; a second call throws.</summary>
    public WorldLedgerDecodeStatus Init(string? text) => Init(text, Guid.Empty, null);

    public WorldLedgerDecodeStatus Init(string? text, Guid expectedWorldId, byte[]? backupBytes)
    {
        if (!LedgerPayloadText.TryGetBytes(text, out var bytes))
            return Load(text!.Length > WorldLedgerCodec.MaxPayloadBytes
                ? WorldLedgerDecodeStatus.Oversize : WorldLedgerDecodeStatus.Corrupt, null, text);
        return Load(null, bytes, text ?? string.Empty, expectedWorldId, backupBytes);
    }

    public WorldLedgerDecodeStatus Init(byte[]? bytes) => Init(bytes, Guid.Empty, null);

    public WorldLedgerDecodeStatus Init(byte[]? bytes, Guid expectedWorldId, byte[]? backupBytes)
    {
        var copy = bytes?.ToArray() ?? [];
        return Load(null, copy, LedgerPayloadText.TryGetText(copy, out var text) ? text : null, expectedWorldId, backupBytes);
    }

    /// <summary>From OnSessionLoaded. Commands are refused before this, even on a valid ledger.</summary>
    public void MarkReady()
    {
        if (current is null) throw new InvalidOperationException("Ledger session state was never initialized.");
        ready = true;
    }

    /// <summary>
    /// From [Serializer]. One volatile read of an immutable snapshot; the same revision always
    /// yields the same bytes. Throws if Init never ran: a save must not silently omit the ledger.
    /// </summary>
    public LedgerSnapshot Capture() =>
        current ?? throw new InvalidOperationException("Ledger session state was never initialized.");

    /// <summary>Called before readiness with a decoded backup from the verified active container.</summary>
    internal bool OfferContainerBackup(WorldLedgerBackup backup)
    {
        lock (writer)
        {
            if (!server || ready || current?.Mode != LedgerSessionMode.Uninitialized) return false;
            current = new(LedgerSessionMode.RestoreOffered, WorldLedgerDecodeStatus.Missing, null, [], string.Empty, backup,
                containerOffer: true);
            return true;
        }
    }

    /// <summary>The explicit user choice after MissingLedgerWarning: mint a fresh ledger at revision 0.</summary>
    public LedgerCommandResult InitializeForWorld(Guid worldId, FrontierState? seed = null)
    {
        lock (writer)
        {
            var snapshot = current;
            var required = snapshot?.Mode == LedgerSessionMode.RestoreOffered
                ? LedgerSessionMode.RestoreOffered : LedgerSessionMode.Uninitialized;
            var refusal = Gate(snapshot, required);
            if (refusal != LedgerCommandRefusal.None) return Refuse(refusal, snapshot);
            WorldLedger ledger;
            try
            {
                var state = seed ?? FrontierState.Fixture(worldId);
                if (worldId == Guid.Empty || state.WorldId != worldId ||
                    (!snapshot!.ContainerOffer && snapshot.RestoreOffer is { } offer && offer.WorldBindingId != worldId))
                    throw new InvalidDataException("Wrong world.");
                ledger = WorldLedger.Create(0, state);
            }
            catch (InvalidDataException) { return Refuse(LedgerCommandRefusal.InvalidWorld, snapshot); }
            return Publish(snapshot!, ledger, null, retireBackup: true);
        }
    }

    /// <summary>Accepts the offered backup explicitly and publishes its next revision.</summary>
    public LedgerCommandResult Restore()
    {
        lock (writer)
        {
            var snapshot = current;
            var refusal = Gate(snapshot, LedgerSessionMode.RestoreOffered);
            if (refusal != LedgerCommandRefusal.None) return Refuse(refusal, snapshot);
            var backup = snapshot!.RestoreOffer!;
            if (confirmOffer is not null && !confirmOffer(backup))
                return Refuse(LedgerCommandRefusal.BackupUnavailable, snapshot);
            var ledger = backup.Ledger;
            if (ledger.Revision == long.MaxValue) return Refuse(LedgerCommandRefusal.RevisionExhausted, snapshot);
            return Publish(snapshot, RecoverPending(ledger) with { Revision = ledger.Revision + 1 }, null);
        }
    }

    public LedgerCommandResult Trade(FrontierTrade intent) =>
        Execute(state => FrontierMarket.Trade(state, state.WorldId, intent));

    public LedgerCommandResult Travel(string destination) => Execute(state => FrontierMarket.Travel(state, destination));

    public LedgerCommandResult Advance(long ticks) => Execute(state => FrontierMarket.Advance(state, ticks));

    private LedgerCommandResult Execute(Func<FrontierState, FrontierResult> transition)
    {
        lock (writer)
        {
            var snapshot = current;
            var refusal = Gate(snapshot, LedgerSessionMode.Active);
            if (refusal != LedgerCommandRefusal.None) return Refuse(refusal, snapshot);
            var ledger = snapshot!.Ledger!;
            FrontierResult result;
            try { result = transition(ledger.State); }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
            {
                return Refuse(LedgerCommandRefusal.DomainRejected, snapshot, ex.Message);
            }
            if (!result.Success) return Refuse(LedgerCommandRefusal.DomainRejected, snapshot, result.Error);
            // An idempotent replay returns the unchanged state; it publishes nothing.
            if (ReferenceEquals(result.State, ledger.State)) return new(LedgerCommandRefusal.None, null, snapshot, result.Receipt);
            if (ledger.Revision == long.MaxValue) return Refuse(LedgerCommandRefusal.RevisionExhausted, snapshot);
            return Publish(snapshot, ledger with { Revision = ledger.Revision + 1, State = result.State }, result.Receipt);
        }
    }

    // Caller holds the writer lock. A refused trial encode keeps the old snapshot, so the
    // revision number is not consumed.
    private LedgerCommandResult Publish(LedgerSnapshot previous, WorldLedger ledger, FrontierReceipt? receipt,
        bool retireBackup = false)
    {
        var next = TryEncode(ledger, previous.InitStatus);
        if (next is null) return Refuse(LedgerCommandRefusal.PayloadTooLarge, previous);
        if (retireBackup && previous.RestoreOffer is { } backup && retireOffer is not null && !retireOffer(backup))
            return Refuse(LedgerCommandRefusal.BackupRetirementFailed, previous);
        current = next;
        onPublished?.Invoke(next);
        return new(LedgerCommandRefusal.None, null, next, receipt);
    }

    private LedgerSnapshot? TryEncode(WorldLedger ledger, WorldLedgerDecodeStatus initStatus)
    {
        // Validation throws for a model bug; after it, only the size limit can fail the encode.
        WorldLedgerCodec.Validate(ledger);
        try
        {
            var bytes = WorldLedgerCodec.Encode(ledger, maxPayloadBytes);
            LedgerPayloadText.TryGetText(bytes, out var text);
            return new(ModeOf(ledger), initStatus, ledger, bytes, text);
        }
        catch (InvalidDataException) { return null; }
    }

    private LedgerCommandRefusal Gate(LedgerSnapshot? snapshot, LedgerSessionMode required)
    {
        if (snapshot is null) return LedgerCommandRefusal.NotLoaded;
        if (!server) return LedgerCommandRefusal.NotServer;
        if (!ready) return LedgerCommandRefusal.NotReady;
        if (snapshot.Mode == required) return LedgerCommandRefusal.None;
        return snapshot.Mode switch
        {
            LedgerSessionMode.Rejected => LedgerCommandRefusal.Rejected,
            LedgerSessionMode.Uninitialized => LedgerCommandRefusal.Uninitialized,
            LedgerSessionMode.RestoreOffered => LedgerCommandRefusal.RestoreOffered,
            // Oversize has no decoded ledger. It also refuses Initialize.
            LedgerSessionMode.Quarantined when required != LedgerSessionMode.Uninitialized || snapshot.Ledger is null =>
                LedgerCommandRefusal.Quarantined,
            _ => LedgerCommandRefusal.AlreadyInitialized
        };
    }

    private WorldLedgerDecodeStatus Load(WorldLedgerDecodeStatus? forced, byte[]? bytes, string? text,
        Guid expectedWorldId = default, byte[]? backupBytes = null)
    {
        lock (writer)
        {
            if (current is not null) throw new InvalidOperationException("Ledger session state is already initialized.");
            var decoded = forced is null ? WorldLedgerCodec.Decode(bytes) : new(forced.Value, null);
            var status = decoded.Status;
            if (!server)
            {
                current = new(LedgerSessionMode.Client, status, decoded.Ledger, bytes, text);
                return status;
            }
            var decision = WorldLedgerLoadPolicy.Select(decoded, expectedWorldId, backupBytes);
            current = decision.Source switch
            {
                WorldLedgerLoadSource.Uninitialized => new(LedgerSessionMode.Uninitialized, status, null, [], string.Empty),
                WorldLedgerLoadSource.RestoreOffered => new(LedgerSessionMode.RestoreOffered, status, null, [], string.Empty, decision.RestoreOffer),
                WorldLedgerLoadSource.WorldPayload => Loaded(decoded.Ledger!, bytes!, text),
                // ADR-007: preserve an Oversize payload verbatim in the reviewable Quarantined mode.
                WorldLedgerLoadSource.Rejected when status == WorldLedgerDecodeStatus.Oversize =>
                    new(LedgerSessionMode.Quarantined, status, null, bytes, text),
                _ => new(LedgerSessionMode.Rejected, status, null, bytes, text)
            };
            if (decoded.Ledger is { } loadedLedger && current.Revision > loadedLedger.Revision)
                onPublished?.Invoke(current);
            return status;
        }
    }

    private LedgerSnapshot Loaded(WorldLedger ledger, byte[] bytes, string? text)
    {
        if (ledger.Pending is null) return new(ModeOf(ledger), WorldLedgerDecodeStatus.Valid, ledger, bytes, text);
        var quarantined = RecoverPending(ledger);
        if (quarantined == ledger) return new(LedgerSessionMode.Quarantined, WorldLedgerDecodeStatus.Valid, ledger, bytes, text);
        // Persist the quarantine at the next revision. If that cannot be encoded, keep the original
        // bytes: the next load recovers the same journal into the same quarantine again.
        var next = ledger.Revision < long.MaxValue
            ? TryEncode(quarantined with { Revision = ledger.Revision + 1 }, WorldLedgerDecodeStatus.Valid) : null;
        return next ?? new(LedgerSessionMode.Quarantined, WorldLedgerDecodeStatus.Valid, ledger, bytes, text);
    }

    private static WorldLedger RecoverPending(WorldLedger ledger)
    {
        if (ledger.Pending is not { } pending) return ledger;
        // No native evidence is supplied. Preserve quarantine without re-running a pending effect.
        var recovered = FrontierRecovery.Recover(pending, ledger.WorldBindingId, pending.Binding.SaveEpoch);
        return ledger with { Pending = recovered, Mode = WorldLedgerMode.Quarantined };
    }

    private static LedgerSessionMode ModeOf(WorldLedger ledger) =>
        ledger.Pending is not null || ledger.Mode == WorldLedgerMode.Quarantined
            ? LedgerSessionMode.Quarantined : LedgerSessionMode.Active;

    private static LedgerCommandResult Refuse(LedgerCommandRefusal refusal, LedgerSnapshot? snapshot, string? error = null) =>
        new(refusal, error ?? refusal.ToString(), snapshot, null);
}
