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
/// InitializeForWorld. Rejected: unreadable payload (Corrupt, FutureVersion, WrongKind,
/// WorldMismatch), read-only, captured unchanged. Quarantined: a valid ledger holding a journal or
/// the quarantine flag, or an Oversize payload held read-only and captured unchanged (ADR-007).
/// Client: never authoritative, read-only, captured unchanged.
/// </summary>
public enum LedgerSessionMode { Unloaded, Uninitialized, Active, Quarantined, Rejected, Client }

public enum LedgerCommandRefusal
{
    None, NotLoaded, NotServer, NotReady, Uninitialized, Rejected, Quarantined, AlreadyInitialized,
    InvalidWorld, DomainRejected, PayloadTooLarge, RevisionExhausted,
    UnknownCaller, UnauthenticatedCaller, RemoteCallerUnsupported, DedicatedRemoteUnsupported, DedicatedServerUnsupported,
    MultiplayerUnsupported, UnknownAuthorityEnvironment, StaleSessionGeneration, StaleRevision,
    FixtureWritesDisabled, FixtureUnavailable, FixtureRejected, OperationConflict, FixtureUncertain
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
        byte[]? payload, string? text)
    {
        Mode = mode;
        InitStatus = initStatus;
        Ledger = ledger;
        this.payload = payload;
        Text = text;
    }

    public LedgerSessionMode Mode { get; }
    public WorldLedgerDecodeStatus InitStatus { get; }
    public WorldLedger? Ledger { get; }
    // Explicit: a null array must stay null, not become an empty ReadOnlyMemory.
    public ReadOnlyMemory<byte>? Payload => payload is null ? default(ReadOnlyMemory<byte>?) : new ReadOnlyMemory<byte>(payload);
    public string? Text { get; }
    public long Revision => Ledger?.Revision ?? -1;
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
/// Command authority applies to the simulated ledger. Native save ordering, writer exclusion
/// and physical-effect authority require separate evidence.
/// </summary>
public sealed class LedgerSessionState
{
    public const string MissingLedgerWarning =
        "If this world used Industrial Frontier before, its data was lost when it was saved without the mod; load a save made with it.";

    private readonly object writer = new();
    private readonly bool server;
    private readonly int maxPayloadBytes;
    private readonly Func<LedgerAuthorityEnvironment> authorityEnvironment;
    private volatile LedgerSnapshot? current;
    private volatile bool ready;
    private bool ended;

    public LedgerSessionState(bool isServer, int maxPayloadBytes = WorldLedgerCodec.MaxPayloadBytes,
        LedgerAuthorityEnvironment environment = LedgerAuthorityEnvironment.Unknown)
        : this(isServer, maxPayloadBytes, () => environment) { }

    internal LedgerSessionState(bool isServer, int maxPayloadBytes, Func<LedgerAuthorityEnvironment> authorityEnvironment)
    {
        if (maxPayloadBytes is < 1 or > WorldLedgerCodec.MaxPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(maxPayloadBytes));
        server = isServer;
        this.maxPayloadBytes = maxPayloadBytes;
        this.authorityEnvironment = authorityEnvironment;
    }

    public LedgerSessionMode Mode => current?.Mode ?? LedgerSessionMode.Unloaded;
    public bool IsReady => ready;
    public Guid SessionGeneration { get; } = Guid.NewGuid();

    /// <summary>From [Init] with the object builder's string payload. Runs once; a second call throws.</summary>
    public WorldLedgerDecodeStatus Init(string? text)
    {
        if (!LedgerPayloadText.TryGetBytes(text, out var bytes))
            return Load(text!.Length > WorldLedgerCodec.MaxPayloadBytes
                ? WorldLedgerDecodeStatus.Oversize : WorldLedgerDecodeStatus.Corrupt, null, text);
        return Load(null, bytes, text ?? string.Empty);
    }

    public WorldLedgerDecodeStatus Init(byte[]? bytes)
    {
        var copy = bytes?.ToArray() ?? [];
        return Load(null, copy, LedgerPayloadText.TryGetText(copy, out var text) ? text : null);
    }

    /// <summary>From OnSessionLoaded. Commands are refused before this, even on a valid ledger.</summary>
    public void MarkReady()
    {
        lock (writer)
        {
            if (current is null) throw new InvalidOperationException("Ledger session state was never initialized.");
            if (ended) throw new InvalidOperationException("Ledger session has ended.");
            ready = true;
        }
    }

    /// <summary>Invalidate queued commands while retaining the last snapshot for capture.</summary>
    public void EndSession()
    {
        lock (writer)
        {
            ended = true;
            ready = false;
        }
    }

    /// <summary>
    /// From [Serializer]. One volatile read of an immutable snapshot; the same revision always
    /// yields the same bytes. Throws if Init never ran: a save must not silently omit the ledger.
    /// Deliberately takes no writer lock. ApplyFixture runs its whole native effect and publication inside
    /// ONE synchronous server-scene continuation, so a capture on that same scene thread cannot observe the
    /// window between the native effect and the publish. A capture on another thread could; a lock would
    /// not fix that (the engine captures the inventory itself, outside this lock) and could deadlock against
    /// engine locks held during the native effect. ADR-008's coupling claim is therefore conditional on the
    /// measured fact that capture runs on the server scene thread (DEV-002 records it per capture).
    /// </summary>
    public LedgerSnapshot Capture() =>
        current ?? throw new InvalidOperationException("Ledger session state was never initialized.");

    /// <summary>The explicit user choice after MissingLedgerWarning: mint a fresh ledger at revision 0.</summary>
    public LedgerCommandResult InitializeForWorld(LedgerCommandContext context, Guid worldId, FrontierState? seed = null)
    {
        lock (writer)
        {
            var snapshot = current;
            var refusal = Gate(snapshot, LedgerSessionMode.Uninitialized, context);
            if (refusal != LedgerCommandRefusal.None) return Refuse(refusal, snapshot);
            WorldLedger ledger;
            try
            {
                var state = seed ?? FrontierState.Fixture(worldId);
                if (worldId == Guid.Empty || state.WorldId != worldId) throw new InvalidDataException("Wrong world.");
                ledger = WorldLedger.Create(0, state);
            }
            catch (InvalidDataException) { return Refuse(LedgerCommandRefusal.InvalidWorld, snapshot); }
            return Publish(snapshot!, ledger, null);
        }
    }

    public LedgerCommandResult Trade(LedgerCommandContext context, FrontierTrade intent) =>
        Execute(context, state => FrontierMarket.Trade(state, state.WorldId, intent));

    public LedgerCommandResult Travel(LedgerCommandContext context, string destination) =>
        Execute(context, state => FrontierMarket.Travel(state, destination));

    public LedgerCommandResult Advance(LedgerCommandContext context, long ticks) =>
        Execute(context, state => FrontierMarket.Advance(state, ticks));

    /// <summary>
    /// ADR-008 physical fixture operation. Under the writer lock and in the caller's ONE synchronous
    /// server-scene continuation: authority and revision gate, default-off grant, replay lookup, native
    /// read, exact preflight, account settlement, trial-encode of BOTH possible next snapshots, the single
    /// native effect, a second native read, exact-delta verification, then publication. A verified effect
    /// publishes the receipt and account change at revision + 1. An unverified one publishes a quarantine
    /// with an Uncertain receipt; it is never retried, compensated or refunded. A replay of a recorded
    /// operation ID makes no native call and publishes nothing; if that recorded outcome was Uncertain the
    /// replay reports FixtureUncertain, never acceptance. An engine-reported zero move whose second read is
    /// identical to the first is a clean NothingMoved refusal: no receipt, no revision, no quarantine.
    /// Internal: the grant and this entry are reachable only from the ledger runtime/plugin, the guarded
    /// test driver (InternalsVisibleTo) and the contract tests.
    /// </summary>
    internal FixtureCommandResult ApplyFixture(LedgerCommandContext context, FixtureWriteGrant? grant, FixtureIntent intent,
        IFixtureInventory inventory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        lock (writer)
        {
            var snapshot = current;
            FixtureCommandResult Refused(LedgerCommandRefusal refusal, string? error = null, FixtureObservation? before = null,
                FixtureRefusal fixture = FixtureRefusal.None) =>
                new(refusal, error ?? refusal.ToString(), snapshot, null, false, false, before, null, [], fixture);
            var refusal = Gate(snapshot, LedgerSessionMode.Active, context);
            if (refusal != LedgerCommandRefusal.None) return Refused(refusal);
            if (grant is null || intent is null || !grant.Allows(intent.FixtureKey, SessionGeneration))
                return Refused(LedgerCommandRefusal.FixtureWritesDisabled);
            if (FixtureExchange.CheckIntent(intent) is { } invalid) return Refused(LedgerCommandRefusal.DomainRejected, invalid);
            var ledger = snapshot!.Ledger!;
            var (replay, previous) = FixtureExchange.Lookup(ledger.FixtureReceipts, intent);
            if (replay == FixtureReplay.Replay)
                return previous!.Outcome == FixtureOutcome.Uncertain
                    ? new(LedgerCommandRefusal.FixtureUncertain, "This operation's recorded outcome is Uncertain; it is never re-run.",
                        snapshot, previous, true, false, null, null, [])
                    : new(LedgerCommandRefusal.None, null, snapshot, previous, true, false, null, null, []);
            if (replay == FixtureReplay.Conflict) return Refused(LedgerCommandRefusal.OperationConflict);
            if (ledger.Revision == long.MaxValue) return Refused(LedgerCommandRefusal.RevisionExhausted);

            var read = inventory.Observe(intent.ItemDefinitionId);
            if (read.Observation is not { } before) return Refused(LedgerCommandRefusal.FixtureUnavailable, read.Failure);
            var (check, beforeUnits) = FixturePreflight.Check(before, intent);
            if (check != FixtureRefusal.None)
                return Refused(LedgerCommandRefusal.FixtureRejected, check.ToString(), before, check);
            var next = ledger.Revision + 1;
            var settled = FixtureExchange.Settle(ledger.State, ledger.FixtureReceipts, intent, beforeUnits, next);
            if (!settled.Success) return Refused(LedgerCommandRefusal.DomainRejected, settled.Error, before);
            var journal = ledger.FixtureReceipts ?? [];
            var applied = TryEncode(ledger with { Revision = next, State = settled.State, FixtureReceipts = [.. journal, settled.Receipt!] },
                snapshot.InitStatus);
            var uncertain = TryEncode(ledger with
            {
                Revision = next, Mode = WorldLedgerMode.Quarantined,
                FixtureReceipts = [.. journal, FixtureExchange.Uncertain(intent, beforeUnits, next)]
            }, snapshot.InitStatus);
            if (applied is null || uncertain is null) return Refused(LedgerCommandRefusal.PayloadTooLarge, null, before);

            // Point of no return: from here on exactly one of the two pre-encoded snapshots is published, unless the
            // engine verifiably moved nothing (NothingMoved), which publishes neither.
            decimal? moved = null;
            FixtureObservation? after = null;
            IReadOnlyList<string> failures;
            try
            {
                moved = inventory.Apply(intent);
                after = inventory.Observe(intent.ItemDefinitionId).Observation;
                failures = FixtureVerification.Check(before, after, intent, moved);
            }
            catch (Exception ex)
            {
                failures = ["nativeException:" + ex.GetType().Name];
            }
            if (failures.Count != 0 && FixtureVerification.NothingMoved(before, after, moved))
                return new(LedgerCommandRefusal.FixtureRejected, FixtureRefusal.NothingMoved.ToString(), snapshot, null, false, true,
                    before, after, failures, FixtureRefusal.NothingMoved);
            if (failures.Count == 0)
            {
                current = applied;
                return new(LedgerCommandRefusal.None, null, applied, settled.Receipt, false, true, before, after, []);
            }
            current = uncertain;
            return new(LedgerCommandRefusal.FixtureUncertain, "Fixture effect could not be verified; ledger quarantined.", uncertain,
                uncertain.Ledger!.FixtureReceipts![^1], false, true, before, after, failures);
        }
    }

    private LedgerCommandResult Execute(LedgerCommandContext context, Func<FrontierState, FrontierResult> transition)
    {
        lock (writer)
        {
            var snapshot = current;
            var refusal = Gate(snapshot, LedgerSessionMode.Active, context);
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
    private LedgerCommandResult Publish(LedgerSnapshot previous, WorldLedger ledger, FrontierReceipt? receipt)
    {
        var next = TryEncode(ledger, previous.InitStatus);
        if (next is null) return Refuse(LedgerCommandRefusal.PayloadTooLarge, previous);
        current = next;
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

    private LedgerCommandRefusal Gate(LedgerSnapshot? snapshot, LedgerSessionMode required, LedgerCommandContext context)
    {
        if (snapshot is null) return LedgerCommandRefusal.NotLoaded;
        if (!server) return LedgerCommandRefusal.NotServer;
        if (ended) return LedgerCommandRefusal.StaleSessionGeneration;
        if (!ready) return LedgerCommandRefusal.NotReady;
        var authority = LedgerCommandAuthority.Check(context, authorityEnvironment(), SessionGeneration, snapshot.Revision);
        if (authority != LedgerCommandRefusal.None) return authority;
        if (snapshot.Mode == required) return LedgerCommandRefusal.None;
        return snapshot.Mode switch
        {
            LedgerSessionMode.Rejected => LedgerCommandRefusal.Rejected,
            LedgerSessionMode.Uninitialized => LedgerCommandRefusal.Uninitialized,
            // An Oversize payload has no decoded ledger: it is quarantined, never re-initialized over.
            LedgerSessionMode.Quarantined when required == LedgerSessionMode.Active || snapshot.Ledger is null =>
                LedgerCommandRefusal.Quarantined,
            _ => LedgerCommandRefusal.AlreadyInitialized
        };
    }

    private WorldLedgerDecodeStatus Load(WorldLedgerDecodeStatus? forced, byte[]? bytes, string? text)
    {
        lock (writer)
        {
            if (current is not null) throw new InvalidOperationException("Ledger session state is already initialized.");
            var decoded = forced is null ? WorldLedgerCodec.Decode(bytes) : new(forced.Value, null);
            var status = decoded.Status;
            current = !server ? new(LedgerSessionMode.Client, status, decoded.Ledger, bytes, text) : status switch
            {
                WorldLedgerDecodeStatus.Missing => new(LedgerSessionMode.Uninitialized, status, null, [], string.Empty),
                WorldLedgerDecodeStatus.Valid => Loaded(decoded.Ledger!, bytes!, text),
                // ADR-007: too large to decode safely, but possibly real data. Held read-only and
                // captured unchanged, exactly like Rejected, under the reviewable Quarantined mode.
                WorldLedgerDecodeStatus.Oversize => new(LedgerSessionMode.Quarantined, status, null, bytes, text),
                _ => new(LedgerSessionMode.Rejected, status, null, bytes, text)
            };
            return status;
        }
    }

    private LedgerSnapshot Loaded(WorldLedger ledger, byte[] bytes, string? text)
    {
        if (ledger.Pending is null || authorityEnvironment() != LedgerAuthorityEnvironment.SinglePlayer)
            return new(ModeOf(ledger), WorldLedgerDecodeStatus.Valid, ledger, bytes, text);
        // The journal travelled in the same snapshot, so its own save epoch is the checkpoint.
        // No evidence is supplied: a Pending effect is quarantined, never re-run.
        var recovered = FrontierRecovery.Recover(ledger.Pending, ledger.WorldBindingId, ledger.Pending.Binding.SaveEpoch);
        var quarantined = ledger with { Pending = recovered, Mode = WorldLedgerMode.Quarantined };
        if (quarantined == ledger) return new(LedgerSessionMode.Quarantined, WorldLedgerDecodeStatus.Valid, ledger, bytes, text);
        // Persist the quarantine at the next revision. If that cannot be encoded, keep the original
        // bytes: the next load recovers the same journal into the same quarantine again.
        var next = ledger.Revision < long.MaxValue
            ? TryEncode(quarantined with { Revision = ledger.Revision + 1 }, WorldLedgerDecodeStatus.Valid) : null;
        return next ?? new(LedgerSessionMode.Quarantined, WorldLedgerDecodeStatus.Valid, ledger, bytes, text);
    }

    private static LedgerSessionMode ModeOf(WorldLedger ledger) =>
        ledger.Pending is not null || ledger.Mode == WorldLedgerMode.Quarantined
            ? LedgerSessionMode.Quarantined : LedgerSessionMode.Active;

    private static LedgerCommandResult Refuse(LedgerCommandRefusal refusal, LedgerSnapshot? snapshot, string? error = null) =>
        new(refusal, error ?? refusal.ToString(), snapshot, null);
}
