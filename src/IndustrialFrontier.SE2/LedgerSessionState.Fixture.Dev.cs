using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

// DEV BUILD ONLY in the plugin: linked from PluginSources.props only for Configuration=Dev. The shared
// IndustrialFrontier.SE2 contract assembly compiles it for the contract tests.
public sealed partial class LedgerSessionState
{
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
    /// Internal: the grant and this entry are reachable only from the Dev ledger runtime/plugin, the guarded
    /// test driver (InternalsVisibleTo, Dev only) and the contract tests. The Player plugin does not compile
    /// this file, so it has no fixture write path (its only physical write is the R01 station trade, LedgerSessionState.Station.cs).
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
            // One ID, one operation: the codec refuses a fixture operation ID that matches a station order, so refuse
            // here rather than throw from the trial encode's validation.
            if (ledger.Exchange?.Receipts?.Any(r => r.Order.OrderId == intent.OperationId) == true)
                return Refused(LedgerCommandRefusal.OperationConflict, "Operation ID already belongs to a station order.");
            if (ledger.Revision == long.MaxValue) return Refused(LedgerCommandRefusal.RevisionExhausted);

            // As for station trades: every other command is refused while the fixture's native calls run, so a re-entrant
            // engine callback cannot publish a snapshot this operation then overwrites.
            nativeEffectInProgress = true;
            try
            {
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
            finally { nativeEffectInProgress = false; }
        }
    }
}
