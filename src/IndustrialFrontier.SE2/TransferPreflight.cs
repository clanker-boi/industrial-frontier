namespace IndustrialFrontier.SE2;

public enum TransferPermission { Unknown, Denied, Allowed }
public enum TransferRefusal
{
    None, MissingQuantity, InvalidQuantity, InvalidObservation, IncompleteObservation,
    StaleObservation, SameInventory, DefinitionMismatch, UnknownRepresentation,
    UnrepresentableQuantity, NonStackableNotSupported, UnknownPermission, AccessDenied,
    UnknownItemFilter, ItemFilterDenied, InsufficientSource, InsufficientMass,
    UnknownSlotLimit, InsufficientSlots, ArithmeticFailure
}
// Project-owned read correlation, NOT a native inventory revision or a durable entity/world ID.
public sealed record TransferReadStamp(Guid Session, long Generation, long Batch);
public sealed record TransferInventoryRead(string Key, TransferReadStamp Stamp, bool Complete,
    Guid Definition, decimal Units, decimal Mass, decimal MassLimit, int Stacks,
    bool SlotLimitKnown, int? SlotLimit);
// Quantum and mass must come from a verified exact conversion. Never guess the FixedPoint scale.
public sealed record TransferItemRules(Guid Definition, decimal? Quantum, decimal? UnitMass, bool? Stackable);
public sealed record TransferAccess(TransferPermission Source, TransferPermission Destination, TransferPermission ItemFilter);
public sealed record TransferExpectation(TransferInventoryRead Source, TransferInventoryRead Destination,
    decimal Amount, decimal MovedMass);
public sealed record TransferPreflightResult(TransferRefusal Refusal, TransferExpectation? Expectation)
{
    public bool CandidateForReview => Refusal == TransferRefusal.None && Expectation is not null;
    // Arithmetic eligibility is neither authentication nor permission to call a native mutator.
    public bool NativeExecutionEnabled => false;
}
public enum TransferObservedOutcome { NoDeltaObserved, ExactDeltaObserved, Quarantine }
public sealed record TransferOutcomeReport(TransferObservedOutcome Outcome, string Reason)
{
    // Post-read quantities are health diagnostics, never a durable operation witness.
    public bool CanCommitPayment => false;
    public bool CanRetryTransfer => false;
}

/// <summary>
/// Pure, deliberately conservative adapter policy for BRIDGE-FACTS-004. No VRAGE references,
/// registration guesses or mutation API. Trusted identity, real access checks, snapshot/save
/// synchronization and project persistence must be established separately before native writes.
/// </summary>
public static class TransferPreflight
{
    public const decimal MaxQuantity = 1_000_000_000_000m;
    public const int MaxStacks = 1_000_000;

    private static bool StampValid(TransferReadStamp? stamp) => stamp is not null && stamp.Session != Guid.Empty &&
        stamp.Generation >= 0 && stamp.Batch >= 0;
    private static bool Valid(TransferInventoryRead? read) => read is not null &&
        read.Key is { Length: > 0 and <= 256 } && !read.Key.Any(char.IsControl) && StampValid(read.Stamp) &&
        read.Definition != Guid.Empty && read.Units is >= 0 and <= MaxQuantity && read.Mass >= 0 &&
        read.MassLimit >= read.Mass && read.Stacks is >= 0 and <= MaxStacks &&
        (read.Units == 0 || read.Stacks > 0) &&
        (read.SlotLimit is null || read.SlotLimit is >= 0 and <= MaxStacks && read.Stacks <= read.SlotLimit);

    public static TransferPreflightResult Review(decimal? explicitAmount, TransferItemRules? item,
        TransferInventoryRead? source, TransferInventoryRead? destination, TransferReadStamp? expected,
        TransferAccess? access)
    {
        static TransferPreflightResult Refuse(TransferRefusal reason) => new(reason, null);
        if (explicitAmount is null) return Refuse(TransferRefusal.MissingQuantity);
        if (explicitAmount is <= 0 or > MaxQuantity) return Refuse(TransferRefusal.InvalidQuantity);
        if (!Valid(source) || !Valid(destination) || !StampValid(expected) || item is null || access is null ||
            !Enum.IsDefined(access.Source) || !Enum.IsDefined(access.Destination) || !Enum.IsDefined(access.ItemFilter))
            return Refuse(TransferRefusal.InvalidObservation);
        if (!source!.Complete || !destination!.Complete) return Refuse(TransferRefusal.IncompleteObservation);
        if (source.Stamp != expected || destination!.Stamp != expected) return Refuse(TransferRefusal.StaleObservation);
        if (source.Key == destination.Key) return Refuse(TransferRefusal.SameInventory);
        if (item.Definition == Guid.Empty || item.Definition != source.Definition || item.Definition != destination.Definition)
            return Refuse(TransferRefusal.DefinitionMismatch);
        if (item.Quantum is null or <= 0 or > MaxQuantity || item.UnitMass is null or <= 0 || item.Stackable is null)
            return Refuse(TransferRefusal.UnknownRepresentation);
        if (item.Stackable != true) return Refuse(TransferRefusal.NonStackableNotSupported);
        if (access.Source == TransferPermission.Denied || access.Destination == TransferPermission.Denied)
            return Refuse(TransferRefusal.AccessDenied);
        if (access.Source != TransferPermission.Allowed || access.Destination != TransferPermission.Allowed)
            return Refuse(TransferRefusal.UnknownPermission);
        if (access.ItemFilter == TransferPermission.Denied) return Refuse(TransferRefusal.ItemFilterDenied);
        if (access.ItemFilter != TransferPermission.Allowed) return Refuse(TransferRefusal.UnknownItemFilter);
        var amount = explicitAmount.Value;
        try
        {
            if (amount % item.Quantum.Value != 0 || source.Units % item.Quantum.Value != 0 || destination.Units % item.Quantum.Value != 0)
                return Refuse(TransferRefusal.UnrepresentableQuantity);
            if (source.Units < amount) return Refuse(TransferRefusal.InsufficientSource);
            var movedMass = checked(amount * item.UnitMass.Value);
            if (movedMass <= 0 || !ExactTransferArithmetic.Product(amount, item.UnitMass.Value, movedMass))
                return Refuse(TransferRefusal.ArithmeticFailure);
            if (source.Mass < movedMass) return Refuse(TransferRefusal.InvalidObservation);
            if (movedMass > destination.MassLimit - destination.Mass) return Refuse(TransferRefusal.InsufficientMass);
            if (destination.Units + amount > MaxQuantity || !ExactDeltas(source, destination, amount, movedMass))
                return Refuse(TransferRefusal.ArithmeticFailure);
            if (!destination.SlotLimitKnown) return Refuse(TransferRefusal.UnknownSlotLimit);
            // Require a spare slot even when a merge appears possible: the reported native path
            // can hit ItemCount==StackMax only AFTER debiting the source. Relax only after proof.
            if (destination.Stacks == MaxStacks || destination.SlotLimit is { } limit && destination.Stacks >= limit)
                return Refuse(TransferRefusal.InsufficientSlots);
            return new(TransferRefusal.None, new(source, destination, amount, movedMass));
        }
        catch (OverflowException) { return Refuse(TransferRefusal.ArithmeticFailure); }
    }

    private static bool ExactDeltas(TransferInventoryRead source, TransferInventoryRead destination, decimal amount, decimal mass) =>
        ExactTransferArithmetic.Sum(source.Units, -amount, source.Units - amount) &&
        ExactTransferArithmetic.Sum(destination.Units, amount, destination.Units + amount) &&
        ExactTransferArithmetic.Sum(source.Mass, -mass, source.Mass - mass) &&
        ExactTransferArithmetic.Sum(destination.Mass, mass, destination.Mass + mass);

    public static TransferOutcomeReport InspectReturn(TransferExpectation? before, bool completedNormally,
        decimal? returnedAmount, TransferInventoryRead? sourceAfter, TransferInventoryRead? destinationAfter)
    {
        static TransferOutcomeReport Unknown(string reason) => new(TransferObservedOutcome.Quarantine, reason);
        if (before is null || !Valid(before.Source) || !Valid(before.Destination) || before.Amount is <= 0 or > MaxQuantity ||
            before.MovedMass <= 0 || !Valid(sourceAfter) || !Valid(destinationAfter) ||
            !before.Source.Complete || !before.Destination.Complete || !sourceAfter!.Complete || !destinationAfter!.Complete)
            return Unknown("IncompleteObservation");
        var old = before.Source.Stamp;
        var observed = sourceAfter!.Stamp;
        if (before.Destination.Stamp != old || observed.Session != old.Session || observed.Generation != old.Generation ||
            observed.Batch <= old.Batch || observed != destinationAfter!.Stamp ||
            before.Source.Key != sourceAfter.Key || before.Destination.Key != destinationAfter.Key ||
            before.Source.Key == before.Destination.Key || before.Source.Definition != before.Destination.Definition ||
            before.Source.Definition != sourceAfter.Definition || before.Destination.Definition != destinationAfter.Definition)
            return Unknown("StaleOrDifferentInventory");
        if (!completedNormally || returnedAmount is null) return Unknown("CallOutcomeUnknown");
        try
        {
            var unchanged = sourceAfter.Units == before.Source.Units && destinationAfter.Units == before.Destination.Units &&
                sourceAfter.Mass == before.Source.Mass && destinationAfter.Mass == before.Destination.Mass &&
                sourceAfter.Stacks == before.Source.Stacks && destinationAfter.Stacks == before.Destination.Stacks;
            if (returnedAmount == 0 && unchanged)
                return new(TransferObservedOutcome.NoDeltaObserved, "ZeroReturnAndNoSelectedDeltaObserved");
            if (returnedAmount == 0) return Unknown("ZeroReturnWithInventoryChange");
            if (returnedAmount != before.Amount) return Unknown("PartialOrUnexpectedReturn");
            if (!ExactDeltas(before.Source, before.Destination, before.Amount, before.MovedMass)) return Unknown("ArithmeticFailure");
            if (sourceAfter.Units != before.Source.Units - before.Amount || destinationAfter.Units != before.Destination.Units + before.Amount ||
                sourceAfter.Mass != before.Source.Mass - before.MovedMass || destinationAfter.Mass != before.Destination.Mass + before.MovedMass)
                return Unknown("ReturnedAmountDisagreesWithReadback");
            return new(TransferObservedOutcome.ExactDeltaObserved, "ExactSelectedDeltaObservedNotACommitOrDurableWitness");
        }
        catch (OverflowException) { return Unknown("ArithmeticFailure"); }
    }
}
