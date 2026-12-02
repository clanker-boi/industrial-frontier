using IndustrialFrontier.SE2.Plugin;
using Xunit;
namespace IndustrialFrontier.SE2.ContractTests;
public sealed class StorageUnknownEvidenceTests
{
    private static StorageCandidate Candidate() => new("grid[1@1,2,3]", "11111111-1111-1111-1111-111111111111", "crate", "0,0,0", "Forward:Up", 0,
        "22222222-2222-2222-2222-222222222222", "inventory", 0, 100, false, [], "1.000,2.000,3.000", "1:1", "2:1");
    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("unplaced")] [InlineData("NaN,2.000,3.000")]
    [InlineData("Infinity,2.000,3.000")] [InlineData("1,2,3")] [InlineData("1.000,2.000,3.000\n")]
    public void EqualUnknownPositionsAreNotEvidence(string? value)
    {
        var candidate=Candidate() with { GridWorldPosition=value };
        Assert.False(StorageIdentity.Compare(candidate,candidate).Persisted);
    }
    [Fact]
    public void MissingDefinitionsItemsAndTransformsFailClosed()
    {
        var valid=Candidate(); Assert.True(StorageIdentity.Compare(valid,valid).Persisted);
        StorageCandidate[] invalid=[valid with { GridKey="grid[1@unplaced]" }, valid with { BlockDefinitionId=Guid.Empty.ToString("D") },
            valid with { InventoryDefinitionId="" }, valid with { Items=null! }, valid with { BlockOrientation="" },
            valid with { MassCurrent=-1 }, valid with { InventorySlot=-1 }];
        foreach (var candidate in invalid) Assert.False(StorageIdentity.Compare(candidate,candidate).Persisted);
        Assert.Null(StorageIdentity.Compare(valid with { BlockRuntimeHandle=null },valid).RuntimeHandlesMatched);
    }
}
