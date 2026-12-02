using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

// Original detached arithmetic fixtures, NOT game assembly substitutes or proof of native behavior.
public sealed class TransferPreflightTests
{
    private static readonly Guid Definition = new("61cebde2-48b0-4793-a2bd-bf92402a8e97");
    private static readonly TransferReadStamp Stamp = new(new("486268fd-8426-4c9d-bc53-b9d1ef4226ae"), 1, 10);
    private static TransferInventoryRead Source => new("source", Stamp, true, Definition, 20m, 40m, 200m, 1, true, 10);
    private static TransferInventoryRead Target => new("target", Stamp, true, Definition, 0m, 0m, 200m, 0, true, 10);
    private static TransferItemRules Item => new(Definition, 0.25m, 2m, true);
    private static TransferAccess Access => new(TransferPermission.Allowed, TransferPermission.Allowed, TransferPermission.Allowed);
    private static TransferPreflightResult Review(decimal? quantity = 10m, TransferInventoryRead? source = null,
        TransferInventoryRead? target = null, TransferItemRules? item = null, TransferAccess? access = null) =>
        TransferPreflight.Review(quantity, item ?? Item, source ?? Source, target ?? Target, Stamp, access ?? Access);
    private static void Denied(TransferRefusal reason, TransferPreflightResult result)
    {
        Assert.Equal(reason, result.Refusal); Assert.Null(result.Expectation);
        Assert.False(result.CandidateForReview); Assert.False(result.NativeExecutionEnabled);
    }
    [Fact]
    public void ValidArithmeticYieldsOnlyAReviewCandidateNeverNativeExecution()
    {
        var result = Review(); Assert.True(result.CandidateForReview); Assert.False(result.NativeExecutionEnabled);
        Assert.Equal(10m, result.Expectation!.Amount); Assert.Equal(20m, result.Expectation.MovedMass);
        Assert.Equal(20m, Source.Units); Assert.Equal(0m, Target.Units);
    }
    [Fact]
    public void ExplicitFractionalAmountMustBeExactlyRepresentable()
    {
        Assert.True(Review(0.25m).CandidateForReview);
        Denied(TransferRefusal.UnrepresentableQuantity, Review(0.1m));
        Denied(TransferRefusal.UnrepresentableQuantity, Review(source: Source with { Units = 19.9m }));
        Denied(TransferRefusal.MissingQuantity, Review(null));
    }
    [Theory]
    [InlineData(0)] [InlineData(-1)] [InlineData(1_000_000_000_001)]
    public void InvalidAmountsRefuse(long amount) => Denied(TransferRefusal.InvalidQuantity, Review(amount));
    [Fact]
    public void SourceMassAndSlotCapacityAreIndependentConstraints()
    {
        Denied(TransferRefusal.InsufficientSource, Review(21));
        Denied(TransferRefusal.InsufficientMass, Review(target: Target with { Mass = 190 }));
        Denied(TransferRefusal.InsufficientSlots, Review(target: Target with { Stacks = 10 }));
        Denied(TransferRefusal.InsufficientSlots, Review(target: Target with { Stacks = 10, Units = 5, Mass = 10 }));
        Denied(TransferRefusal.UnknownSlotLimit, Review(target: Target with { SlotLimitKnown = false }));
        Assert.True(Review(target: Target with { SlotLimit = null }).CandidateForReview);
        Denied(TransferRefusal.InvalidObservation, Review(source: Source with { Mass = 1 }));
    }
    [Fact]
    public void NonStackableAndUnknownDefinitionRulesStayUnsupported()
    {
        Denied(TransferRefusal.NonStackableNotSupported, Review(item: Item with { Stackable = false }));
        Denied(TransferRefusal.UnknownRepresentation, Review(item: Item with { Stackable = null }));
        Denied(TransferRefusal.UnknownRepresentation, Review(item: Item with { Quantum = null }));
        Denied(TransferRefusal.UnknownRepresentation, Review(item: Item with { UnitMass = null }));
        Denied(TransferRefusal.UnknownRepresentation, Review(item: Item with { Quantum = 0 }));
        Denied(TransferRefusal.UnknownRepresentation, Review(item: Item with { UnitMass = -1 }));
        Denied(TransferRefusal.DefinitionMismatch, Review(item: Item with { Definition = Guid.NewGuid() }));
    }
    [Fact]
    public void OverflowAndDecimalUnderflowCannotBecomeAFreeMassTransfer()
    {
        Denied(TransferRefusal.ArithmeticFailure, Review(item: Item with { UnitMass = decimal.MaxValue }));
        Denied(TransferRefusal.ArithmeticFailure, Review(0.25m, item: Item with { UnitMass = 0.0000000000000000000000000001m }));
    }
    [Theory]
    [InlineData(TransferPermission.Unknown)] [InlineData(TransferPermission.Denied)]
    public void SourceAndDestinationPermissionsAreSeparatelyRequired(TransferPermission permission)
    {
        var reason = permission == TransferPermission.Denied ? TransferRefusal.AccessDenied : TransferRefusal.UnknownPermission;
        Denied(reason, Review(access: Access with { Source = permission }));
        Denied(reason, Review(access: Access with { Destination = permission }));
    }
    [Fact]
    public void BlockAccessIsNotAnItemAcceptanceFilter()
    {
        Denied(TransferRefusal.ItemFilterDenied, Review(access: Access with { ItemFilter = TransferPermission.Denied }));
        Denied(TransferRefusal.UnknownItemFilter, Review(access: Access with { ItemFilter = TransferPermission.Unknown }));
        Denied(TransferRefusal.InvalidObservation, Review(access: Access with { Source = (TransferPermission)99 }));
    }
    [Fact]
    public void BothReadsMustBeCompleteAndBelongToTheExpectedCurrentReadBatch()
    {
        Denied(TransferRefusal.IncompleteObservation, Review(source: Source with { Complete = false }));
        Denied(TransferRefusal.IncompleteObservation, Review(target: Target with { Complete = false }));
        Denied(TransferRefusal.StaleObservation, Review(source: Source with { Stamp = Stamp with { Generation = 2 } }));
        Denied(TransferRefusal.StaleObservation, Review(target: Target with { Stamp = Stamp with { Batch = 11 } }));
        Denied(TransferRefusal.StaleObservation, Review(source: Source with { Stamp = Stamp with { Session = Guid.NewGuid() } }));
        Denied(TransferRefusal.SameInventory, Review(target: Target with { Key = "source" }));
        Denied(TransferRefusal.DefinitionMismatch, Review(target: Target with { Definition = Guid.NewGuid() }));
    }
    [Fact]
    public void ReportedDebitBeforeSlotFailureIsBlockedAndNeverMistakenForAnUnchangedRejection()
    {
        var full = Target with { Stacks = 10 };
        Denied(TransferRefusal.InsufficientSlots, Review(target: full));
        // Model the reported bad ordering with an original fixture: debit then discover full slots.
        var actualSource = Source.Units - 10m; var actualTarget = full.Units; var returned = 0m;
        var before = new TransferExpectation(Source, full, 10m, 20m);
        var afterStamp = Stamp with { Batch = 11 };
        var result = TransferPreflight.InspectReturn(before, true, returned,
            Source with { Stamp = afterStamp, Units = actualSource, Mass = 20 }, full with { Stamp = afterStamp, Units = actualTarget });
        Assert.Equal(TransferObservedOutcome.Quarantine, result.Outcome);
        Assert.Equal("ZeroReturnWithInventoryChange", result.Reason);
        Assert.False(result.CanCommitPayment); Assert.False(result.CanRetryTransfer);
    }
    [Theory]
    [InlineData(0, 20, 0, TransferObservedOutcome.NoDeltaObserved)]
    [InlineData(10, 10, 10, TransferObservedOutcome.ExactDeltaObserved)]
    [InlineData(5, 15, 5, TransferObservedOutcome.Quarantine)]
    [InlineData(0, 10, 0, TransferObservedOutcome.Quarantine)]
    [InlineData(10, 10, 0, TransferObservedOutcome.Quarantine)]
    [InlineData(10, 20, 10, TransferObservedOutcome.Quarantine)]
    [InlineData(-1, 20, 0, TransferObservedOutcome.Quarantine)]
    public void ReadbackIsDiagnosticOnlyNotDurableOperationEvidence(decimal returned, decimal source, decimal target, TransferObservedOutcome outcome)
    {
        var stamp = Stamp with { Batch = 11 };
        var result = TransferPreflight.InspectReturn(Review().Expectation, true, returned,
            Source with { Stamp = stamp, Units = source, Mass = source * 2 },
            Target with { Stamp = stamp, Units = target, Mass = target * 2, Stacks = target == 0 ? 0 : 1 });
        Assert.Equal(outcome, result.Outcome);
        Assert.False(result.CanCommitPayment); Assert.False(result.CanRetryTransfer);
    }
    [Fact]
    public void InterruptedOrDifferentSessionReadbacksNeverResolveTheOutcome()
    {
        var before = Review().Expectation;
        var stamp = Stamp with { Batch = 11 };
        var source = Source with { Stamp = stamp, Units = 10, Mass = 20 };
        var target = Target with { Stamp = stamp, Units = 10, Mass = 20, Stacks = 1 };
        Assert.Equal(TransferObservedOutcome.Quarantine, TransferPreflight.InspectReturn(before, false, 10, source, target).Outcome);
        Assert.Equal(TransferObservedOutcome.Quarantine, TransferPreflight.InspectReturn(before, true, null, source, target).Outcome);
        Assert.Equal(TransferObservedOutcome.Quarantine, TransferPreflight.InspectReturn(before, true, 10, source with { Complete = false }, target).Outcome);
        Assert.Equal(TransferObservedOutcome.Quarantine, TransferPreflight.InspectReturn(before, true, 10, source with { Stamp = Stamp }, target).Outcome);
        Assert.Equal(TransferObservedOutcome.Quarantine, TransferPreflight.InspectReturn(before, true, 10, source with { Stamp = stamp with { Generation = 2 } }, target).Outcome);
        Assert.Equal(TransferObservedOutcome.Quarantine, TransferPreflight.InspectReturn(before, true, 10, source, target with { Key = "replacement" }).Outcome);
    }
}
