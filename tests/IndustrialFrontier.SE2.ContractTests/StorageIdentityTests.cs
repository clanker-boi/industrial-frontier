using System.Text.Json;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class StorageIdentityTests
{
    private static StorageCandidate Candidate(
        string gridPosition = "8309.125,-10000.000,-276972.500",
        decimal amount = 1m,
        string inventoryDefinition = "81a5c2bd-48ee-4085-867a-2607edd05da7",
        bool loot = false,
        string orientation = "Forward:Up",
        string? gridHandle = "10:1",
        string? blockHandle = "11:1") =>
        new("grid[1052@8309,-10000,-276972]", "f34dca2c-ce6c-480f-9fcb-961ba22ff805", "Crate100", "-26,16,31",
            orientation, 0, inventoryDefinition, "Crate100_Inventory", 88m, 1050m, loot,
            [new StorageItem("248b2687-a9c6-4806-8c55-d0fe4ba65784", "RocketLauncherAmmo", amount)],
            gridPosition, gridHandle, blockHandle);

    [Fact]
    public void TheSameInventoryAtTheSamePlaceWithTheSameContentsPersisted()
    {
        var comparison = StorageIdentity.Compare(Candidate(), Candidate());
        Assert.True(comparison.IdentityMatched);
        Assert.True(comparison.PositionMatched);
        Assert.True(comparison.ContentsMatched);
        Assert.True(comparison.Persisted);
        Assert.True(comparison.RuntimeHandlesMatched);
        Assert.Equal("positional", StorageIdentity.Scheme);
    }

    [Fact]
    public void RuntimeHandlesAreObservedButNeverDecideIdentity()
    {
        var comparison = StorageIdentity.Compare(Candidate(), Candidate(gridHandle: "7:3", blockHandle: "9:3"));
        Assert.False(comparison.RuntimeHandlesMatched);
        Assert.True(comparison.Persisted);

        Assert.Null(StorageIdentity.Compare(Candidate(gridHandle: null), Candidate()).RuntimeHandlesMatched);
    }

    [Fact]
    public void ChangedContentsKeepIdentityButDoNotPersist()
    {
        var comparison = StorageIdentity.Compare(Candidate(), Candidate(amount: 2m));
        Assert.True(comparison.IdentityMatched);
        Assert.False(comparison.ContentsMatched);
        Assert.False(comparison.Persisted);
    }

    [Fact]
    public void MovementInsideTheSameWholeMetreKeepsTheKeyButFailsThePreciseCheck()
    {
        var comparison = StorageIdentity.Compare(Candidate(), Candidate(gridPosition: "8309.126,-10000.000,-276972.500"));
        Assert.True(comparison.KeyMatched);
        Assert.True(comparison.IdentityMatched);
        Assert.False(comparison.PositionMatched);
        Assert.False(comparison.Persisted);

        Assert.False(StorageIdentity.Compare(Candidate(), Candidate(orientation: "Up:Backward")).PositionMatched);
        Assert.False(StorageIdentity.Compare(Candidate(gridPosition: null!), Candidate(gridPosition: null!)).PositionMatched);
    }

    [Fact]
    public void ADifferentInventoryOrLootFlagIsADifferentIdentity()
    {
        Assert.False(StorageIdentity.Compare(Candidate(), Candidate(inventoryDefinition: Guid.Empty.ToString("D"))).IdentityMatched);
        Assert.False(StorageIdentity.Compare(Candidate(), Candidate(loot: true)).IdentityMatched);
    }

    [Fact]
    public void AMissingSideNeverMatches()
    {
        Assert.False(StorageIdentity.Compare(null, Candidate()).BothPresent);
        Assert.False(StorageIdentity.Compare(Candidate(), null).IdentityMatched);
        Assert.False(StorageIdentity.Compare(null, null).Persisted);
    }

    // The cross-process baseline travels as JSON from process A's report into process B's control file.
    [Fact]
    public void AJsonRoundTripPreservesTheComparison()
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var baseline = JsonSerializer.Deserialize<StorageCandidate>(JsonSerializer.Serialize(Candidate(), options), options);
        var comparison = StorageIdentity.Compare(baseline, Candidate(gridHandle: "1:1"));
        Assert.True(comparison.Persisted);
    }

    [Fact]
    public void TheLootSelectorPicksTheFirstNonEmptyEncounterLootInventory()
    {
        var empty = Candidate(loot: true) with { Items = [] };
        var loot = Candidate(loot: true, gridPosition: "1.000,2.000,3.000") with { GridKey = "grid[9@1,2,3]" };
        var ordered = StorageSelection.Order([Candidate(), empty, loot]);
        Assert.Same(loot, StorageSelection.Select(ordered, StorageSelection.LootSelector));
        Assert.Null(StorageSelection.Select(StorageSelection.Order([Candidate(), empty]), StorageSelection.LootSelector));
    }

    [Fact]
    public void InspectionRecordsPrecisePositionRuntimeHandlesAndSelectedComponentTypes()
    {
        var block = new CubeBlockComponent
        {
            Definition = new CubeBlockDefinition { DebugNameShort = "Crate100" },
            AABB = new BoundingBoxI { Min = new Vector3I(-26, 16, 31) }
        };
        var inventory = StorageInspectionTests.Inventory();
        _ = new Entity { DEntity = new DEntity(11, 1), Components = [block, inventory] };
        var grid = new CubeGridComponent();
        grid.Blocks.Add(block);
        var server = new Session();
        server.Entities.Add(new Entity
        {
            DEntity = new DEntity(10, 1),
            Components = [grid, new WorldTransformComponent { WorldTransform = new WorldTransform { Position = new Vector3D(8309.1254, -10000, -276972.5) } }]
        });

        StorageInspection? result = null;
        StorageInspector.Schedule(server, "Crate", r => result = r);
        server.Scene.Pump();

        var selected = Assert.IsType<StorageCandidate>(result!.Selected);
        Assert.Equal("grid[1@8309,-10000,-276972]", selected.GridKey);
        Assert.Equal("8309.125,-10000.000,-276972.500", selected.GridWorldPosition);
        Assert.Equal("10:1", selected.GridRuntimeHandle);
        Assert.Equal("11:1", selected.BlockRuntimeHandle);
        Assert.Equal([nameof(CubeGridComponent), nameof(WorldTransformComponent)], result.SelectedGridComponents);
        Assert.Equal([nameof(CubeBlockComponent), nameof(InventoryComponent)], result.SelectedBlockComponents);
    }
}
