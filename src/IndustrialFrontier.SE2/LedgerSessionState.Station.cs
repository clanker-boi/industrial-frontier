using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

// R01 E3: the PLAYER-build physical write path for station trades (ADR-010 decision 4). Listed in PluginSources.props
// for both configurations. Scoped to ports bound in a world whose ledger has an Exchange section. Nothing calls it
// yet: N1 wires the binding-scoped retail IPortInventory after spike W1 proves the facts it reports.
public sealed partial class LedgerSessionState
{
    // True while a station trade's native effect and second read run. The writer lock is re-entrant (Monitor), so a
    // synchronous engine callback on the same thread could otherwise reach a command, publish, and then be
    // overwritten by the outer trade's pre-encoded snapshot. Gate refuses every command while it is set.
    private bool nativeEffectInProgress;

    /// <summary>
    /// One station order through a bound port, under the writer lock and inside the caller's ONE synchronous
    /// server-scene continuation. Order (ADR-010 "Admission order", ADR-008 operation order):
    /// 1. Lifecycle, session generation, caller and environment. NO revision check yet.
    /// 2. StationExchange.Admit from the journal alone, with no port I/O: an identical retained order is a Replay
    ///    (its receipt comes back at any later revision, even while quarantined or paused; an Uncertain one replays
    ///    as StationUncertain); a different order under a retained ID is a Conflict. Then, for a new order only:
    ///    quarantine, Stale / BeyondJournal (an evicted ID is bound to its old revision, so it can only be refused),
    ///    the context revision, Exchange paused, binding, ID reuse across journals, and the host's presence fact.
    /// 3. Native read, then the exact PortPreflight, which requires an isolated port (no other writer of the item).
    /// 4. StationExchange.Settle, the ring Append, and a trial encode of BOTH next snapshots (Applied, and
    ///    Quarantined with an Uncertain receipt). Either failing refuses before any native effect.
    /// 5. The one native effect, a second read, PortVerification. Verified: publish Applied at revision + 1.
    ///    Engine-reported zero with an identical, still isolated second read: a clean NothingMoved refusal, nothing
    ///    published. Anything else, including an exception: publish the quarantine. Never retried or refunded.
    /// An untested game build (CommandsPaused) refuses before step 2, replays included: the receipt stays in the journal
    /// and is answered once the player allows the build. Every command is refused while the native effect runs.
    /// The context's ExpectedRevision must equal the order's for a new order; a replay ignores it, because a client
    /// that re-read the ledger still resends the identical order (ADR-009). Internal: the Player plugin calls it
    /// from its own host-command path only; the contract tests see it through InternalsVisibleTo.
    /// </summary>
    internal StationTradeResult ApplyStationTrade(LedgerCommandContext context, StationOrder? order, StationPresence? presence,
        IPortInventory port)
    {
        ArgumentNullException.ThrowIfNull(port);
        lock (writer)
        {
            var snapshot = current;
            StationAdmissionKind? admitted = null;
            StationTradeResult Refused(LedgerCommandRefusal refusal, string? error = null, PortObservation? before = null,
                PortRefusal portRefusal = PortRefusal.None) =>
                new(refusal, error ?? refusal.ToString(), snapshot, null, false, false, before, null, [], portRefusal, admitted);

            // 1. Caller and generation. A quarantined ledger may still answer replays from its journal.
            var refusal = Gate(snapshot, LedgerSessionMode.Active, context, checkRevision: false, exchange: true);
            var quarantined = refusal == LedgerCommandRefusal.Quarantined && snapshot?.Ledger is not null;
            if (refusal != LedgerCommandRefusal.None && !quarantined) return Refused(refusal);
            var ledger = snapshot!.Ledger!;
            var exchange = ledger.Exchange;
            if (exchange is null)
                return Refused(quarantined ? LedgerCommandRefusal.Quarantined : LedgerCommandRefusal.ExchangeNotSetUp);

            // 2. Replay and conflict first, from the journal alone.
            var admission = StationExchange.Admit(exchange.Receipts, order, ledger.Revision);
            admitted = admission.Kind;
            switch (admission.Kind)
            {
                case StationAdmissionKind.Invalid:
                    return Refused(LedgerCommandRefusal.DomainRejected, admission.Error);
                case StationAdmissionKind.Replay when admission.Receipt!.Outcome == FixtureOutcome.Uncertain:
                    return new(LedgerCommandRefusal.StationUncertain,
                        "This order's recorded outcome is Uncertain; it is never re-run.", snapshot, admission.Receipt,
                        true, false, null, null, [], PortRefusal.None, admitted);
                case StationAdmissionKind.Replay:
                    return new(LedgerCommandRefusal.None, null, snapshot, admission.Receipt, true, false, null, null, [],
                        PortRefusal.None, admitted);
                case StationAdmissionKind.Conflict:
                    return Refused(LedgerCommandRefusal.OperationConflict, admission.Error);
            }
            if (quarantined) return Refused(LedgerCommandRefusal.Quarantined);
            if (admission.Kind == StationAdmissionKind.BeyondJournal)
                return Refused(LedgerCommandRefusal.OrderBeyondJournal, admission.Error);
            if (admission.Kind != StationAdmissionKind.New) return Refused(LedgerCommandRefusal.StaleRevision, admission.Error);
            if (context.ExpectedRevision != order!.ExpectedRevision) return Refused(LedgerCommandRefusal.StaleRevision);
            if (exchange.Paused) return Refused(LedgerCommandRefusal.ExchangePaused);
            if (!string.Equals(order.ItemDefinitionId, exchange.ItemDefinitionId, StringComparison.Ordinal))
                return Refused(LedgerCommandRefusal.DomainRejected, "The order is not for the Exchange's commodity.");
            var binding = exchange.Ports.FirstOrDefault(p => string.Equals(p.StationId, order.StationId, StringComparison.Ordinal));
            if (binding is null || !string.Equals(binding.PortKey, order.PortKey, StringComparison.Ordinal))
                return Refused(LedgerCommandRefusal.PortNotBound);
            // One ID, one operation: the codec refuses a station order ID that matches a fixture operation, so refuse
            // here rather than fail the trial encode. Settle checks the simulated journal.
            if (ledger.FixtureReceipts?.Any(r => r.Intent.OperationId == order.OrderId) == true)
                return Refused(LedgerCommandRefusal.OperationConflict, "Order ID already belongs to a fixture operation.");
            if (ledger.State.Receipts.Any(r => r.Intent.CommandId == order.OrderId))
                return Refused(LedgerCommandRefusal.OperationConflict, "Order ID already belongs to a simulated trade.");
            if (presence is null || !string.Equals(presence.PortKey, order.PortKey, StringComparison.Ordinal) ||
                !double.IsFinite(presence.DistanceMeters) || presence.DistanceMeters < 0)
                return Refused(LedgerCommandRefusal.PresenceUnknown);
            if (presence.DistanceMeters > StationPresence.MaxTradeDistanceMeters) return Refused(LedgerCommandRefusal.OutOfRange);
            if (ledger.Revision == long.MaxValue) return Refused(LedgerCommandRefusal.RevisionExhausted);

            // From the first native read to the end, every other command is refused (Gate): an engine callback during
            // ANY port call would otherwise publish a snapshot that this trade then overwrites.
            nativeEffectInProgress = true;
            try
            {
                // 3. Native read and exact preflight.
                var move = PortMove.For(order);
                PortRead read;
                try { read = port.Observe(order.PortKey, order.ItemDefinitionId); }
                catch (Exception ex) { return Refused(LedgerCommandRefusal.PortUnavailable, "nativeException:" + ex.GetType().Name); }
                // Defence in depth: nothing may have published during the read. If something did, nothing has moved yet,
                // so refuse cleanly rather than settle against a snapshot that is no longer current.
                if (!ReferenceEquals(current, snapshot))
                    return Refused(LedgerCommandRefusal.StaleRevision, "The ledger changed during the port read.");
                if (read?.Observation is not { } before) return Refused(LedgerCommandRefusal.PortUnavailable, read?.Failure);
                var (check, beforeUnits) = PortPreflight.Check(before, move, order.ExpectedBeforeUnits);
                if (check != PortRefusal.None) return Refused(LedgerCommandRefusal.PortRejected, check.ToString(), before, check);

                // 4. Settlement, the ring, and both possible next snapshots.
                var next = ledger.Revision + 1;
                var settled = StationExchange.Settle(ledger.State, exchange.Receipts, order, beforeUnits, next);
                if (!settled.Success) return Refused(LedgerCommandRefusal.DomainRejected, settled.Error, before);
                var witness = StationExchange.Uncertain(settled.Receipt!);
                var (appliedJournal, appliedError) = StationExchange.Append(exchange.Receipts, settled.Receipt!, ledger.Mode);
                // Appended under the CURRENT mode: the new witness is the newest receipt and is never dropped, and an Active
                // ledger may let an older, already resolved Uncertain receipt leave a full ring.
                var (uncertainJournal, uncertainError) = StationExchange.Append(exchange.Receipts, witness, ledger.Mode);
                if (appliedError is not null || uncertainError is not null)
                    return Refused(LedgerCommandRefusal.DomainRejected, appliedError ?? uncertainError, before);
                var applied = TryEncode(ledger with
                {
                    Revision = next, State = settled.State, Exchange = exchange with { Receipts = appliedJournal }
                }, snapshot.InitStatus);
                var uncertain = TryEncode(ledger with
                {
                    Revision = next, Mode = WorldLedgerMode.Quarantined, Exchange = exchange with { Receipts = uncertainJournal }
                }, snapshot.InitStatus);
                if (applied is null || uncertain is null) return Refused(LedgerCommandRefusal.PayloadTooLarge, null, before);

                // 5. Point of no return: exactly one of the two snapshots is published, unless the engine verifiably moved
                // nothing (NothingMoved), which publishes neither.
                decimal? moved = null;
                PortObservation? after = null;
                List<string> failures;
                try
                {
                    moved = port.Apply(move);
                    after = port.Observe(order.PortKey, order.ItemDefinitionId)?.Observation;
                    failures = [.. PortVerification.Check(before, after, move, moved)];
                }
                catch (Exception ex)
                {
                    // ADR-008: an exception is never NothingMoved, even if a later read looked unchanged.
                    failures = ["nativeException:" + ex.GetType().Name];
                }
                // Defence in depth: both pre-encoded snapshots extend the snapshot this trade started from. If anything
                // published meanwhile, the effect may have run but cannot be recorded as Applied over it: quarantine.
                var lostUpdate = !ReferenceEquals(current, snapshot);
                if (lostUpdate) failures.Add("ledgerChanged");
                else if (failures.Count != 0 && PortVerification.NothingMoved(before, after, moved))
                    return new(LedgerCommandRefusal.PortRejected, PortRefusal.NothingMoved.ToString(), snapshot, null, false, true,
                        before, after, failures, PortRefusal.NothingMoved, admitted);
                if (failures.Count == 0)
                {
                    current = applied;
                    return new(LedgerCommandRefusal.None, null, applied, settled.Receipt, false, true, before, after, [],
                        PortRefusal.None, admitted);
                }
                if (lostUpdate) uncertain = QuarantineOver(current, witness) ?? uncertain;
                current = uncertain;
                return new(LedgerCommandRefusal.StationUncertain, "Port effect could not be verified; ledger quarantined.", uncertain,
                    witness, false, true, before, after, failures, PortRefusal.None, admitted);
            }
            finally { nativeEffectInProgress = false; }
        }
    }

    /// <summary>
    /// "Acknowledge and resume" (R01 N1e, ADR-010 decision 5 and amendment 3): the host player resolves a station whose
    /// Uncertain trade quarantined the ledger. orderId names the Uncertain receipt the player was shown. Engine-free: no
    /// port I/O, no presence, and allowed while the Exchange is paused. Under the writer lock, in this order:
    /// 1. Lifecycle, session generation, caller, environment and an untested game build (CommandsPaused), with NO
    ///    revision check yet. A quarantined ledger is what this command is for, so Quarantined does not refuse unless the
    ///    ledger could not be decoded (Oversize).
    /// 2. ExchangeNotSetUp, an unknown station.
    /// 3. StationExchange.Acknowledge from the journal: a receipt that already carries a resolution is answered as an
    ///    idempotent replay at any revision, publishing nothing (a retry after a lost response gets it back).
    /// 4. Then, for a new acknowledgement only: StaleRevision, StationNotQuarantined (the ledger is not quarantined or the
    ///    station has no unacknowledged Uncertain trade), DomainRejected when the order is not one of them, then
    ///    RevisionExhausted and the trial encode.
    /// Accepted: the receipt gains a StationResolution at revision + 1. No refund, compensation, stock or credit change;
    /// the Outcome stays Uncertain, so replaying the original order still reports StationUncertain. The ledger returns to
    /// Active only when no unacknowledged Uncertain station receipt, Uncertain fixture receipt or recovery journal is left;
    /// otherwise the resolution is recorded and the ledger stays Quarantined (Resumed false). Every refusal leaves the
    /// published snapshot unchanged. The panel (N2b) must offer "Save bug report" before it calls this (R01.md).
    /// </summary>
    public StationAcknowledgeResult AcknowledgeUncertain(LedgerCommandContext context, string stationId, Guid orderId)
    {
        lock (writer)
        {
            var snapshot = current;
            StationAcknowledgeResult Refused(LedgerCommandRefusal refusal, string? error = null) =>
                new(refusal, error ?? refusal.ToString(), snapshot, null, false, false);

            // 1. Caller, generation and untested build (D2: the Exchange gate too). A quarantined, decoded ledger continues.
            var refusal = Gate(snapshot, LedgerSessionMode.Active, context, checkRevision: false, exchange: true);
            var quarantined = refusal == LedgerCommandRefusal.Quarantined && snapshot?.Ledger is not null;
            if (refusal != LedgerCommandRefusal.None && !quarantined) return Refused(refusal);
            var ledger = snapshot!.Ledger!;

            // 2. Exchange and station.
            if (ledger.Exchange is not { } exchange) return Refused(LedgerCommandRefusal.ExchangeNotSetUp);
            if (!ledger.State.Stations.Any(s => string.Equals(s.Id, stationId, StringComparison.Ordinal)))
                return Refused(LedgerCommandRefusal.DomainRejected, "Unknown station.");

            // 3. The journal decides replay first, whatever the revision.
            var outcome = StationExchange.Acknowledge(exchange.Receipts, stationId, orderId, ledger.Mode, ledger.Revision,
                ledger.State.Tick);
            if (outcome.Kind == StationAcknowledgement.AlreadyResolved)
                return new(LedgerCommandRefusal.None, null, snapshot, outcome.Receipt, true,
                    snapshot.Mode == LedgerSessionMode.Active);

            // 4. A new acknowledgement.
            if (context.ExpectedRevision != ledger.Revision) return Refused(LedgerCommandRefusal.StaleRevision);
            switch (outcome.Kind)
            {
                case StationAcknowledgement.NotQuarantined:
                    return Refused(LedgerCommandRefusal.StationNotQuarantined, outcome.Error);
                case StationAcknowledgement.Invalid:
                    return Refused(LedgerCommandRefusal.DomainRejected, outcome.Error);
                case StationAcknowledgement.RevisionExhausted:
                    return Refused(LedgerCommandRefusal.RevisionExhausted);
            }
            var resume = ledger.Pending is null &&
                ledger.FixtureReceipts?.Any(r => r.Outcome == FixtureOutcome.Uncertain) != true &&
                !outcome.Journal!.Any(StationExchange.IsUnresolved);
            var next = ledger with
            {
                Revision = ledger.Revision + 1,
                Mode = resume ? WorldLedgerMode.Active : WorldLedgerMode.Quarantined,
                Exchange = exchange with { Receipts = outcome.Journal }
            };
            LedgerSnapshot? published;
            try { published = TryEncode(next, snapshot.InitStatus); }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
            {
                return Refused(LedgerCommandRefusal.DomainRejected, ex.Message);
            }
            if (published is null) return Refused(LedgerCommandRefusal.PayloadTooLarge);
            current = published;
            return new(LedgerCommandRefusal.None, null, published, outcome.Receipt, false,
                published.Mode == LedgerSessionMode.Active);
        }
    }

    // The quarantine built on whatever is current, so an intervening write is kept beside the witness. Null when it
    // cannot be built; the caller then publishes the pre-encoded quarantine, losing the intervening write but never the
    // witness of goods that may have moved.
    private LedgerSnapshot? QuarantineOver(LedgerSnapshot? latest, StationReceipt witness)
    {
        if (latest?.Ledger is not { Exchange: { } exchange } ledger || ledger.Revision == long.MaxValue) return null;
        if (exchange.Receipts?.Any(r => r.Order.OrderId == witness.Order.OrderId) == true) return null;
        var revision = ledger.Revision + 1;
        var (journal, error) = StationExchange.Append(exchange.Receipts, witness,
            WorldLedgerMode.Quarantined);
        if (error is not null) return null;
        try
        {
            return TryEncode(ledger with
            {
                Revision = revision, Mode = WorldLedgerMode.Quarantined, Exchange = exchange with { Receipts = journal }
            }, latest.InitStatus);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { return null; }
    }
}
