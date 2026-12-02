using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class StorageSafetyTests
{
    private readonly CubeBlockDefinition cargo = new() { DebugNameShort = "Crate100" };
    private static ItemStack Stack(long raw = 1_000000) => new(StorageInspectionTests.Iron, FixedPoint.FromRaw(raw));
    private Entity Grid(double x, params InventoryComponent[] inventories) =>
        StorageInspectionTests.Grid(x, (cargo, 0, inventories));
    private static InventoryComponent Inventory(params ItemStack[] items) => StorageInspectionTests.Inventory(false, items);

    private static StorageInspection Run(Session server, string? selector = null, StorageReadLimits? limits = null)
    {
        StorageInspection? result = null;
        StorageInspector.Schedule(server, selector, r => result = r, limits: limits);
        server.Scene.Pump();
        return Assert.IsType<StorageInspection>(result);
    }

    private static void AssertRefused(StorageInspection result, string reason)
    {
        Assert.Equal(reason, result.Failure);
        Assert.Null(result.Selected);
        Assert.Empty(result.FirstCandidates);
    }

    [Fact]
    public void CancellationBeforeDispatchDoesNotQueryEntities()
    {
        var server = new Session();
        server.Entities.Add(Grid(10, Inventory(Stack())));
        var current = true;
        StorageInspection? result = null;
        StorageInspector.Schedule(server, null, r => result = r, () => current);
        current = false;
        server.Scene.Pump();
        AssertRefused(Assert.IsType<StorageInspection>(result), StorageInspector.RequestExpired);
        Assert.Equal(0, server.EntityQueries);
    }

    [Fact]
    public void CancellationDuringCollectionDiscardsPartialResults()
    {
        var server = new Session();
        server.Entities.AddRange([Grid(10, Inventory(Stack())), Grid(20, Inventory(Stack()))]);
        var checks = 0;
        StorageInspection? result = null;
        StorageInspector.Schedule(server, null, r => result = r, () => ++checks < 3);
        server.Scene.Pump();
        AssertRefused(Assert.IsType<StorageInspection>(result), StorageInspector.RequestExpired);
    }

    [Fact]
    public void GridLimitFailsWithoutPartialSelection()
    {
        var server = new Session();
        server.Entities.AddRange([Grid(10, Inventory()), Grid(20, Inventory())]);
        AssertRefused(Run(server, limits: new(MaxGrids: 1)), StorageInspector.LimitExceeded);
    }

    [Fact]
    public void BlockBudgetAppliesAcrossGrids()
    {
        var server = new Session();
        server.Entities.AddRange([Grid(10, Inventory()), Grid(20, Inventory())]);
        AssertRefused(Run(server, limits: new(MaxBlocks: 1)), StorageInspector.LimitExceeded);
        Assert.Null(Run(server, limits: new(MaxBlocks: 2)).Failure);
    }

    [Fact]
    public void InventoryLimitFailsWithoutPartialSelection()
    {
        var server = new Session();
        server.Entities.Add(Grid(10, Inventory(), Inventory()));
        AssertRefused(Run(server, limits: new(MaxInventories: 1)), StorageInspector.LimitExceeded);
    }

    [Fact]
    public void ItemStackBudgetAppliesAcrossInventories()
    {
        var server = new Session();
        server.Entities.Add(Grid(10, Inventory(Stack()), Inventory(Stack())));
        AssertRefused(Run(server, limits: new(MaxItemStacks: 1)), StorageInspector.LimitExceeded);
    }

    [Fact]
    public void ExactlyAtAllLimitsRetainsExactQuantityAndReadOnlyItems()
    {
        var server = new Session();
        server.Entities.Add(Grid(10, Inventory(Stack(1))));
        var result = Run(server, limits: new(1, 1, 1, 1));
        Assert.Null(result.Failure);
        var selected = Assert.IsType<StorageCandidate>(result.Selected);
        Assert.Equal(0.000001m, Assert.Single(selected.Items).Amount);
        var writableView = Assert.IsAssignableFrom<IList<StorageItem>>(selected.Items);
        Assert.Throws<NotSupportedException>(() => writableView.Clear());
        Assert.Single(selected.Items);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(257)]
    public void InvalidLimitsAreRejectedBeforeScheduling(int maxGrids)
    {
        var server = new Session();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            StorageInspector.Schedule(server, null, _ => { }, limits: new(MaxGrids: maxGrids)));
        Assert.Equal(0, server.Scene.Pending);
        Assert.Equal(0, server.EntityQueries);
    }

    [Fact]
    public void CollidingExactKeysNeverChooseAnEnumerationDependentInventory()
    {
        var key = $"grid[1@10,0,-1]/0,0,0/{cargo.Guid:D}/0";
        Entity[] grids = [Grid(10.1, Inventory(Stack())), Grid(10.4, Inventory(Stack(9_000000)))];
        foreach (var order in new[] { grids, grids.Reverse().ToArray() })
        {
            var server = new Session();
            server.Entities.AddRange(order);
            var result = Run(server, key);
            Assert.Equal(StorageInspection.AmbiguousSelection, result.Failure);
            Assert.Null(result.Selected);
            Assert.Equal(2, result.CandidateCount);
            Assert.All(result.FirstCandidates, candidate => Assert.Equal(key, candidate.Key));
            Assert.Null(StorageSelection.Select(result.FirstCandidates, key));
        }
    }

    [Fact]
    public void DiscoveryAlsoRefusesACollidingSelectedKey()
    {
        var server = new Session();
        server.Entities.AddRange([Grid(10.1, Inventory()), Grid(10.4, Inventory())]);
        var result = Run(server);
        Assert.Equal(StorageInspection.AmbiguousSelection, result.Failure);
        Assert.Null(result.Selected);
    }

    [Fact]
    public void UnrelatedCollisionDoesNotPreventAUniqueExactSelection()
    {
        var server = new Session();
        server.Entities.AddRange([Grid(10.1, Inventory()), Grid(10.4, Inventory()), Grid(20, Inventory(Stack()))]);
        var key = $"grid[1@20,0,-1]/0,0,0/{cargo.Guid:D}/0";
        var result = Run(server, key);
        Assert.Null(result.Failure);
        Assert.Equal(key, result.Selected!.Key);
    }

    [Fact]
    public void DistantCoordinatesDoNotOverflowInt32()
    {
        Assert.Equal("grid[1@3000000000,-3000000000,0]", StorageSelection.GridKey(1, (3_000_000_000d, -3_000_000_000d, 0d)));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NonFiniteGridCoordinatesAreRejected(double value)
    {
        Assert.Throws<InvalidDataException>(() => StorageSelection.GridKey(1, (value, 0d, 0d)));
    }

    [Fact]
    public void SummaryTruncationDoesNotTruncateTheSnapshot()
    {
        var server = new Session();
        server.Entities.Add(Grid(10, Inventory(Enumerable.Range(0, 18).Select(_ => Stack()).ToArray())));
        var result = Run(server);
        Assert.Equal(18, result.Selected!.Items.Count);
        Assert.Contains("2 more stack(s) omitted from summary", result.Summary());
    }
}
