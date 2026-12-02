using System.Text.Json;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class TargetedStorageTests
{
    private readonly CubeBlockDefinition cargo = new() { DebugNameShort = "Crate100" };
    private static ItemStack Stack(long raw = 1_000000) => new(StorageInspectionTests.Iron, FixedPoint.FromRaw(raw));
    private static InventoryComponent Inventory(params ItemStack[] items) => StorageInspectionTests.Inventory(false, items);
    private Entity Grid(double x, params InventoryComponent[] inventories) => StorageInspectionTests.Grid(x, (cargo, 0, inventories));
    private string Key(int x, int slot = 0) => $"grid[1@{x},0,-1]/0,0,0/{cargo.Guid:D}/{slot}";
    private static StorageInspection Run(Session server, string? key, StorageReadLimits limits)
    {
        StorageInspection? result = null;
        StorageInspector.Schedule(server, key, value => result = value, limits: limits);
        server.Scene.Pump();
        return Assert.IsType<StorageInspection>(result);
    }

    [Fact]
    public void ExactTargetDoesNotSpendCaptureBudgetsOnUnrelatedGrids()
    {
        var server = new Session();
        server.Entities.Add(StorageInspectionTests.Grid(20, (cargo, 0, [Inventory(Stack(), Stack())]),
            (cargo, 1, [Inventory(Stack(), Stack())])));
        server.Entities.Add(Grid(10, Inventory(Stack(1))));
        var limits = new StorageReadLimits(MaxGrids: 2, MaxBlocks: 1, MaxInventories: 1, MaxItemStacks: 1);
        var result = Run(server, Key(10), limits);
        Assert.Null(result.Failure);
        Assert.Equal(Key(10), result.Selected!.Key);
        Assert.Equal(0.000001m, Assert.Single(result.Selected.Items).Amount);
        Assert.Equal(new StorageReadStatistics("ExactTarget", 2, 1, 1, 1, 1), result.Statistics);
        Assert.Equal(StorageInspector.LimitExceeded, Run(server, null, limits).Failure);
    }

    [Fact]
    public void ExactSlotDoesNotReadUnrelatedInventoryItems()
    {
        var server = new Session();
        // A malformed unused item would throw if the wrong inventory were described.
        server.Entities.Add(Grid(10, Inventory(new ItemStack(null!, FixedPoint.FromRaw(1))), Inventory(Stack(1))));
        var result = Run(server, Key(10, 1), new(1, 1, 1, 1));
        Assert.Null(result.Failure);
        Assert.Equal(1, result.Selected!.InventorySlot);
        Assert.Single(result.Selected.Items);
    }

    [Fact]
    public void ExactBlockDoesNotReadOtherBlockInventories()
    {
        var server = new Session();
        server.Entities.Add(StorageInspectionTests.Grid(10,
            (cargo, 2, [Inventory(new ItemStack(null!, FixedPoint.FromRaw(1)))]),
            (cargo, 3, [Inventory(Stack())])));
        var key = $"grid[2@10,0,-1]/3,0,0/{cargo.Guid:D}/0";
        var result = Run(server, key, new(1, 2, 1, 1));
        Assert.Null(result.Failure);
        Assert.Equal(key, result.Selected!.Key);
    }

    [Fact]
    public void ExactMatchStillScansForALaterCollision()
    {
        var server = new Session();
        server.Entities.AddRange([Grid(10.1, Inventory(Stack())), Grid(10.4, Inventory(Stack(2)))]);
        var result = Run(server, Key(10), new(2, 2, 2, 2));
        Assert.Equal(StorageInspection.AmbiguousSelection, result.Failure);
        Assert.Null(result.Selected);
        Assert.Equal(2, result.CandidateCount);
    }

    [Fact]
    public void FindingTargetDoesNotBypassTheUnchangedGridLimit()
    {
        var server = new Session();
        server.Entities.AddRange([Grid(10, Inventory(Stack())), Grid(20, Inventory())]);
        var result = Run(server, Key(10), new(MaxGrids: 1));
        Assert.Equal(new StorageLimitViolation("MaxGrids", 1, 2), result.LimitViolation);
        Assert.Equal(2, result.Statistics!.GridsVisited);
        Assert.Null(result.Selected);
        Assert.Empty(result.FirstCandidates);
    }

    [Theory]
    [InlineData("MaxGrids")]
    [InlineData("MaxBlocks")]
    [InlineData("MaxInventories")]
    [InlineData("MaxItemStacks")]
    public void EveryBudgetReportsItsNameAndFirstRejectedCount(string budget)
    {
        var server = new Session();
        StorageReadLimits limits;
        if (budget == "MaxGrids" || budget == "MaxBlocks")
        {
            server.Entities.AddRange([Grid(10, Inventory()), Grid(20, Inventory())]);
            limits = budget == "MaxGrids" ? new(MaxGrids: 1) : new(MaxBlocks: 1);
        }
        else
        {
            server.Entities.Add(Grid(10, Inventory(Stack()), Inventory(Stack())));
            limits = budget == "MaxInventories" ? new(MaxInventories: 1) : new(MaxItemStacks: 1);
        }
        var result = Run(server, null, limits);
        Assert.Equal(StorageInspector.LimitExceeded, result.Failure);
        Assert.Equal(new StorageLimitViolation(budget, 1, 2), result.LimitViolation);
        Assert.NotNull(result.Statistics);
        Assert.Null(result.Selected);
        Assert.Empty(result.FirstCandidates);
        Assert.Equal(0, result.GridCount);
        Assert.Equal(0, result.CandidateCount);
        Assert.Contains(budget, result.Summary());
        Assert.Contains("observed at least 2", result.Summary());
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(result));
        Assert.Equal(budget, json.RootElement.GetProperty("LimitViolation").GetProperty("Budget").GetString());
    }

    [Fact]
    public void ExactGridBlockCountMustMatchNotJustItsPosition()
    {
        var server = new Session();
        server.Entities.Add(StorageInspectionTests.Grid(10, (cargo, 0, [Inventory(Stack())]), (cargo, 1, [Inventory()])));
        var result = Run(server, Key(10), new(1, 2, 2, 2));
        Assert.Null(result.Failure);
        Assert.Null(result.Selected);
        Assert.Empty(result.FirstCandidates);
    }

    [Fact]
    public void LimitsHaveNotBeenRaisedToHideTheRetailFailure()
    {
        Assert.Equal(new StorageReadLimits(128, 20_000, 4_096, 16_384), StorageReadLimits.Default);
    }
}
