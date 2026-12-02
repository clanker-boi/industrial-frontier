namespace IndustrialFrontier.Core;

// Engine-independent protocol MODEL. No native adapter or persistent store is provided here.
// A host must prove authorization, exclusive reservations, world/save binding and durable
// operation evidence before using these decisions to perform real inventory writes.
public enum RecoveryPhase
{
    Prepared, SourcePending, SourceDebited, DestinationPending,
    CargoTransferred, Committed, Cancelled, Quarantined
}
public enum InventoryLeg { SourceDebit, DestinationCredit }
public enum InventoryOutcome { Applied, RejectedUnchanged, Unknown }

public sealed record RecoveryBinding(
    Guid SaveEpoch, string CommodityId, string PlayerInventoryId, string StationInventoryId,
    long PlayerInventoryVersion, long StationInventoryVersion);

public sealed record InventoryEffect(
    Guid WorldId, Guid SaveEpoch, Guid CommandId, InventoryLeg Leg,
    string InventoryId, string CommodityId, long ExpectedUnits, long ExpectedVersion, long Delta);

// Evidence must come from a trusted, durable adapter operation record, not client input or
// an inferred balance difference. Equal quantities alone NEVER establish which operation ran.
public sealed record InventoryEvidence(
    InventoryEffect Effect, InventoryOutcome Outcome, long ObservedUnits, long ObservedVersion);

public sealed record RecoveryJournal(
    FrontierState Before, FrontierTrade Intent, RecoveryBinding Binding, RecoveryPhase Phase,
    InventoryEvidence? SourceEvidence, InventoryEvidence? DestinationEvidence, string? Reason);

public sealed record RecoveryCommit(RecoveryJournal Journal, FrontierState State, string? Error);

public static class FrontierRecovery
{
    public static RecoveryJournal Prepare(FrontierState state, Guid world, FrontierTrade intent, RecoveryBinding binding)
    {
        FrontierMarket.Validate(state);
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(binding);
        if (state.Receipts.Any(r => r.Intent.CommandId == intent.CommandId))
            throw new InvalidOperationException("Command already has a receipt; use its existing outcome.");
        var proposal = FrontierMarket.Trade(state, world, intent);
        if (!proposal.Success) throw new InvalidOperationException(proposal.Error);
        // Snapshot the arrays; callers cannot change the proposal by replacing entries in state.
        var frozen = state with { Stations = state.Stations.ToArray(), Receipts = state.Receipts.ToArray() };
        var journal = new RecoveryJournal(frozen, intent, binding, RecoveryPhase.Prepared, null, null, null);
        Validate(journal);
        return journal;
    }

    // Host contract: persist this returned Pending journal BEFORE invoking GetPendingEffect's
    // external operation. A crash with Pending must reconcile, never blindly reissue the delta.
    public static RecoveryJournal BeginNext(RecoveryJournal journal)
    {
        Validate(journal);
        return journal.Phase switch
        {
            RecoveryPhase.Prepared => journal with { Phase = RecoveryPhase.SourcePending },
            RecoveryPhase.SourceDebited => journal with { Phase = RecoveryPhase.DestinationPending },
            _ => throw new InvalidOperationException("No new inventory effect is permitted in this phase.")
        };
    }

    public static InventoryEffect GetPendingEffect(RecoveryJournal journal)
    {
        Validate(journal);
        return journal.Phase switch
        {
            RecoveryPhase.SourcePending => Effect(journal, InventoryLeg.SourceDebit),
            RecoveryPhase.DestinationPending => Effect(journal, InventoryLeg.DestinationCredit),
            _ => throw new InvalidOperationException("Only a persisted Pending phase has an inventory effect.")
        };
    }

    public static RecoveryJournal Acknowledge(RecoveryJournal journal, InventoryEvidence evidence)
    {
        var expected = GetPendingEffect(journal);
        ArgumentNullException.ThrowIfNull(evidence);
        if (evidence.Effect != expected || !Enum.IsDefined(evidence.Outcome))
            return Quarantine(journal, "MismatchedOperationEvidence");
        if (evidence.Outcome == InventoryOutcome.Unknown)
            return Quarantine(journal, "UnknownInventoryOutcome");
        if (evidence.Outcome == InventoryOutcome.RejectedUnchanged)
        {
            if (evidence.ObservedUnits != expected.ExpectedUnits || evidence.ObservedVersion != expected.ExpectedVersion)
                return Quarantine(journal, "ContradictoryRejectionEvidence");
            // After a debit, rejection of the credit leaves cargo in escrow. Do NOT add it back
            // speculatively: compensation would be another independently fallible physical write.
            return journal.Phase == RecoveryPhase.SourcePending
                ? journal with { Phase = RecoveryPhase.Cancelled, Reason = "SourceRejectedWithoutChange" }
                : Quarantine(journal, "DestinationRejectedAfterDebit");
        }
        if (!AppliedMatches(evidence, expected)) return Quarantine(journal, "ContradictoryAppliedEvidence");
        return journal.Phase == RecoveryPhase.SourcePending
            ? journal with { Phase = RecoveryPhase.SourceDebited, SourceEvidence = evidence }
            : journal with { Phase = RecoveryPhase.CargoTransferred, DestinationEvidence = evidence };
    }

    public static RecoveryJournal Recover(RecoveryJournal journal, Guid world, Guid saveEpoch,
        InventoryEvidence? durableEvidence = null)
    {
        Validate(journal);
        if (journal.Before.WorldId != world || journal.Binding.SaveEpoch != saveEpoch)
            throw new InvalidOperationException("World/save checkpoint mismatch; recovery is disabled.");
        if (journal.Phase is RecoveryPhase.SourcePending or RecoveryPhase.DestinationPending)
            return durableEvidence is null ? Quarantine(journal, "NoDurableOperationEvidence")
                : Acknowledge(journal, durableEvidence);
        // Quarantine is terminal here, even if evidence becomes available later. Explicit reviewed
        // restoration/reconciliation belongs to the host, not an automatic retry or rollback.
        if (durableEvidence is not null) throw new InvalidOperationException("Unexpected evidence outside a Pending phase.");
        return journal;
    }

    // Return the ledger and Committed journal together. A real host must atomically persist BOTH,
    // retaining the prior journal if that commit fails. Core does not claim filesystem durability.
    public static RecoveryCommit Commit(RecoveryJournal journal, FrontierState current)
    {
        Validate(journal);
        FrontierMarket.Validate(current);
        if (journal.Phase is not (RecoveryPhase.CargoTransferred or RecoveryPhase.Committed))
            return new(journal, current, "Cargo transfer has not been fully acknowledged.");
        var proposal = FrontierMarket.Trade(journal.Before, journal.Before.WorldId, journal.Intent);
        if (journal.Phase == RecoveryPhase.Committed)
        {
            var receipt = current.Receipts.FirstOrDefault(r => r.Intent.CommandId == journal.Intent.CommandId);
            return current.WorldId == journal.Before.WorldId && receipt == proposal.Receipt
                ? new(journal, current, null)
                : new(Quarantine(journal, "CommittedReceiptMissingOrChanged"), current, "Committed receipt cannot be reconciled.");
        }
        if (!SameState(journal.Before, current))
            return new(Quarantine(journal, "LedgerChangedWhileReserved"), current, "Reserved ledger changed; no payment was applied.");
        return new(journal with { Phase = RecoveryPhase.Committed }, proposal.State, null);
    }

    public static void Validate(RecoveryJournal journal)
    {
        ArgumentNullException.ThrowIfNull(journal);
        if (journal.Before is null || journal.Intent is null || journal.Binding is null || !Enum.IsDefined(journal.Phase))
            throw new InvalidDataException("Incomplete recovery journal.");
        FrontierMarket.Validate(journal.Before);
        var binding = journal.Binding;
        if (binding.SaveEpoch == Guid.Empty || !Id(binding.CommodityId) || !Id(binding.PlayerInventoryId) ||
            !Id(binding.StationInventoryId) || binding.PlayerInventoryId == binding.StationInventoryId ||
            binding.PlayerInventoryVersion is < 0 or long.MaxValue || binding.StationInventoryVersion is < 0 or long.MaxValue ||
            journal.Before.Receipts.Any(r => r.Intent.CommandId == journal.Intent.CommandId) ||
            !FrontierMarket.Trade(journal.Before, journal.Before.WorldId, journal.Intent).Success)
            throw new InvalidDataException("Invalid recovery intent or binding.");
        var source = journal.SourceEvidence;
        var destination = journal.DestinationEvidence;
        if ((source is not null && !AppliedMatches(source, Effect(journal, InventoryLeg.SourceDebit))) ||
            (destination is not null && (!AppliedMatches(destination, Effect(journal, InventoryLeg.DestinationCredit)) || source is null)))
            throw new InvalidDataException("Invalid stored operation evidence.");
        var validPhase = journal.Phase switch
        {
            RecoveryPhase.Prepared or RecoveryPhase.SourcePending or RecoveryPhase.Cancelled => source is null && destination is null,
            RecoveryPhase.SourceDebited or RecoveryPhase.DestinationPending => source is not null && destination is null,
            RecoveryPhase.CargoTransferred or RecoveryPhase.Committed => source is not null && destination is not null,
            RecoveryPhase.Quarantined => true,
            _ => false
        };
        var terminalReason = journal.Phase is RecoveryPhase.Cancelled or RecoveryPhase.Quarantined;
        if (!validPhase || (terminalReason ? string.IsNullOrWhiteSpace(journal.Reason) || journal.Reason.Length > 120 : journal.Reason is not null))
            throw new InvalidDataException("Recovery phase/evidence mismatch.");
    }

    private static InventoryEffect Effect(RecoveryJournal journal, InventoryLeg leg)
    {
        var station = journal.Before.Stations.Single(s => s.Id == journal.Intent.StationId);
        var player = (leg == InventoryLeg.SourceDebit) == (journal.Intent.Side == TradeSide.Sell);
        return new(journal.Before.WorldId, journal.Binding.SaveEpoch, journal.Intent.CommandId, leg,
            player ? journal.Binding.PlayerInventoryId : journal.Binding.StationInventoryId,
            journal.Binding.CommodityId, player ? journal.Before.Cargo : station.Stock,
            player ? journal.Binding.PlayerInventoryVersion : journal.Binding.StationInventoryVersion,
            leg == InventoryLeg.SourceDebit ? -journal.Intent.Units : journal.Intent.Units);
    }

    private static bool AppliedMatches(InventoryEvidence evidence, InventoryEffect effect) =>
        evidence.Effect == effect && evidence.Outcome == InventoryOutcome.Applied &&
        evidence.ObservedUnits == effect.ExpectedUnits + effect.Delta &&
        evidence.ObservedVersion == effect.ExpectedVersion + 1;

    private static bool SameState(FrontierState first, FrontierState second) =>
        first == second with { Stations = first.Stations, Receipts = first.Receipts } &&
        first.Stations.SequenceEqual(second.Stations) && first.Receipts.SequenceEqual(second.Receipts);

    private static bool Id(string? value) => value is { Length: > 0 and <= 160 } && !value.Any(char.IsControl);
    private static RecoveryJournal Quarantine(RecoveryJournal journal, string reason) =>
        journal with { Phase = RecoveryPhase.Quarantined, Reason = reason };
}
