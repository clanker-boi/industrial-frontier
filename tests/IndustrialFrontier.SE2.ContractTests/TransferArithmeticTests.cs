using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class TransferArithmeticTests
{
    private const decimal Tiny = 0.0000000000000000000000000001m;
    private static readonly Guid Definition = new("50b2a88f-37c1-4b11-bd98-7cac0470191a");
    private static readonly TransferReadStamp Stamp = new(new("ec47e7ae-bebc-4ed4-b28a-b8e9f473c1fe"), 1, 1);
    private static TransferInventoryRead Source => new("source", Stamp, true, Definition, 20m, 40m, 100m, 1, true, 10);
    private static TransferInventoryRead Destination => new("destination", Stamp, true, Definition, 0m, 0m, 100m, 0, true, 10);
    private static TransferPreflightResult Review(decimal amount, decimal unitMass, TransferInventoryRead? destination = null) =>
        TransferPreflight.Review(amount, new(Definition, Tiny, unitMass, true), Source, destination ?? Destination, Stamp,
            new(TransferPermission.Allowed, TransferPermission.Allowed, TransferPermission.Allowed));

    [Fact]
    public void RoundedProductCanPassReverseDivisionButMustStillBeRefused()
    {
        const decimal amount = 1.0000000000000000000000000001m;
        const decimal mass = 0.5m;
        var rounded = amount * mass;
        Assert.Equal(mass, rounded / amount); // The old reverse-division check cannot detect this loss.
        Assert.Equal(TransferRefusal.ArithmeticFailure, Review(amount, mass).Refusal);
    }
    [Fact]
    public void RepresentableTransferCannotRoundAwayFromAnExistingBalance()
    {
        Assert.Equal(20m, 20m - Tiny);
        Assert.Equal(TransferRefusal.ArithmeticFailure, Review(Tiny, 2m).Refusal);
        var stamp = Stamp with { Batch = 2 };
        var result = TransferPreflight.InspectReturn(new(Source, Destination, Tiny, Tiny * 2), true, Tiny,
            Source with { Stamp = stamp }, Destination with { Stamp = stamp, Units = Tiny, Mass = Tiny * 2, Stacks = 1 });
        Assert.Equal(TransferObservedOutcome.Quarantine, result.Outcome);
        Assert.Equal("ArithmeticFailure", result.Reason);
    }
    [Fact]
    public void RepresentableFractionStillPassesAndPreservesItsExactDeltas()
    {
        var result = Review(0.25m, 2m);
        Assert.True(result.CandidateForReview); Assert.False(result.NativeExecutionEnabled);
        var stamp = Stamp with { Batch = 2 };
        var after = TransferPreflight.InspectReturn(result.Expectation, true, 0.25m,
            Source with { Stamp = stamp, Units = 19.75m, Mass = 39.5m },
            Destination with { Stamp = stamp, Units = 0.25m, Mass = 0.5m, Stacks = 1 });
        Assert.Equal(TransferObservedOutcome.ExactDeltaObserved, after.Outcome);
        Assert.False(after.CanCommitPayment);
    }
    [Fact]
    public void DestinationQuantityLimitIsCheckedBeforeAnyEffect()
    {
        var full = Destination with { Units = TransferPreflight.MaxQuantity, Stacks = 1 };
        Assert.Equal(TransferRefusal.ArithmeticFailure, Review(1m, 2m, full).Refusal);
    }
}
