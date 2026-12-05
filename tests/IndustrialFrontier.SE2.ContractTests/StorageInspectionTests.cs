using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class StorageInspectionTests
{
    internal static readonly ItemDefinition Iron = new() { DebugNameShort = "IronOre_Item" };
    internal static readonly ItemDefinition Ice = new() { DebugNameShort = "IceOreItem" };
    private static readonly CubeBlockDefinition Cargo = new() { DebugNameShort = "CargoContainer250_CargoContainersFunctionalBlockDefinition" };
    private static readonly CubeBlockDefinition Battery = new() { DebugNameShort = "Battery50_BatteriesPowerableBlockDefinition" };
    private static readonly InventoryDefinition CargoInventory = new() { DebugNameShort = "CargoContainer250_InventoryDefinition" };

    internal static Entity Grid(double x, params (CubeBlockDefinition Definition, int X, InventoryComponent[] Inventories)[] blocks)
    {
        var grid = new CubeGridComponent();
        foreach (var (definition, bx, inventories) in blocks)
        {
            var block = new CubeBlockComponent { Definition = definition, AABB = new BoundingBoxI { Min = new Vector3I(bx, 0, 0) } };
            _ = new Entity { Components = [block, .. inventories] };
            grid.Blocks.Add(block);
        }
        return new Entity
        {
            Components = [grid, new WorldTransformComponent { WorldTransform = new WorldTransform { Position = new Vector3D(x, 0.4, -0.6) } }]
        };
    }

    internal static InventoryComponent Inventory(bool loot = false, params ItemStack[] items) =>
        new(items) { Definition = CargoInventory, IsLootGenerated = loot, Mass = (FixedPoint.FromRaw(1050_000000), FixedPoint.FromRaw(12_500000)) };

    private static ItemStack Stack(ItemDefinition definition, long raw) => new(definition, FixedPoint.FromRaw(raw));

    private static StorageInspection Run(Session server, string? selector = null)
    {
        StorageInspection? result = null;
        StorageInspector.Schedule(server, selector, r => result = r);
        server.Scene.Pump();
        return Assert.IsType<StorageInspection>(result);
    }

    [Fact]
    public void InspectionIsDeferredToTheServerSceneThread()
    {
        var server = new Session();
        server.Entities.Add(Grid(10, (Cargo, 1, [Inventory(false, Stack(Iron, 64_000000))])));
        StorageInspection? result = null;
        StorageInspector.Schedule(server, null, r => result = r);
        Assert.Null(result);
        Assert.Equal(0, server.EntityQueries);
        Assert.Equal(1, server.Scene.Pending);
        server.Scene.Pump();
        Assert.NotNull(result);
        Assert.Null(result.Failure);
        Assert.True(result.OnServerSceneThread);
        Assert.Equal(1, server.EntityQueries);
    }

    [Fact]
    public void RefusesToReadOffTheSynchronizedThread()
    {
        var server = new Session();
        server.Entities.Add(Grid(10, (Cargo, 1, [Inventory()])));
        StorageInspection? result = null;
        StorageInspector.Schedule(server, null, r => result = r);
        server.Scene.PumpUnsynchronized();
        Assert.Equal(StorageInspector.NotOnServerSceneThread, result!.Failure);
        Assert.Equal(0, server.EntityQueries);
    }

    [Fact]
    public void SkipsAnUnloadingSession()
    {
        var server = new Session();
        StorageInspection? result = null;
        StorageInspector.Schedule(server, null, r => result = r);
        server.IsUnloading = true;
        server.Scene.Pump();
        Assert.Equal(StorageInspector.SessionUnloading, result!.Failure);
        Assert.Equal(0, server.EntityQueries);
    }

    [Fact]
    public void ReportsExactNativeQuantitiesAndIdentifiers()
    {
        var server = new Session();
        server.Entities.Add(Grid(10.4, (Cargo, 3, [Inventory(false, Stack(Iron, 64_000000), Stack(Ice, 1_250001))])));
        var selected = Run(server).Selected!;
        Assert.Equal("grid[1@10,0,-1]", selected.GridKey);
        Assert.Equal("3,0,0", selected.BlockPosition);
        Assert.Equal(Cargo.Guid.ToString("D"), selected.BlockDefinitionId);
        Assert.Equal(CargoInventory.Guid.ToString("D"), selected.InventoryDefinitionId);
        Assert.Equal(1050m, selected.MassMax);
        Assert.Equal(12.5m, selected.MassCurrent);
        Assert.Equal(
            [new StorageItem(Iron.Guid.ToString("D"), "IronOre_Item", 64m), new StorageItem(Ice.Guid.ToString("D"), "IceOreItem", 1.250001m)],
            selected.Items);
        Assert.Equal($"grid[1@10,0,-1]/3,0,0/{Cargo.Guid:D}/0", selected.Key);
    }

    [Fact]
    public void SelectionIsIndependentOfEnumerationOrderAndPrefersSavedContents()
    {
        Entity[] grids =
        [
            Grid(5, (Cargo, 0, [Inventory(loot: true, Stack(Iron, 1))])),
            Grid(20, (Battery, 2, [Inventory()]), (Cargo, 1, [Inventory(), Inventory()])),
            Grid(-7, (Battery, 0, [Inventory()]))
        ];
        var forward = new Session();
        forward.Entities.AddRange(grids);
        var backward = new Session();
        backward.Entities.AddRange(grids.Reverse());
        var a = Run(forward);
        var b = Run(backward);
        Assert.Equal(a.Selected!.Key, b.Selected!.Key);
        Assert.Equal(a.FirstCandidates.Select(c => c.Key), b.FirstCandidates.Select(c => c.Key));
        Assert.False(a.Selected!.LootGenerated);
        Assert.True(a.FirstCandidates[^1].LootGenerated);
        Assert.Equal(3, a.GridCount);
        Assert.Equal(5, a.CandidateCount);
    }

    [Fact]
    public void SelectorsMatchBlockNameOrExactKey()
    {
        var server = new Session();
        server.Entities.Add(Grid(1, (Battery, 0, [Inventory()]), (Cargo, 4, [Inventory(), Inventory()])));
        Assert.Equal("Battery50_BatteriesPowerableBlockDefinition", Run(server).Selected!.BlockDefinitionName);
        var byName = Run(server, "cargocontainer").Selected!;
        Assert.Equal(Cargo.Guid.ToString("D"), byName.BlockDefinitionId);
        Assert.Equal(0, byName.InventorySlot);
        var key = byName.Key[..^1] + "1";
        Assert.Equal(1, Run(server, key).Selected!.InventorySlot);
        var none = Run(server, "grid[9@0,0,0]/0,0,0/x/0");
        Assert.Null(none.Selected);
        Assert.Contains("none selected", none.Summary());
    }

    [Fact]
    public void ReportsNoGridsWithoutFailing()
    {
        var result = Run(new Session());
        Assert.Null(result.Failure);
        Assert.Equal(0, result.GridCount);
        Assert.Null(result.Selected);
    }

    [Fact]
    public void ExceptionsNeverEscapeIntoTheGameQueue()
    {
        var server = new Session();
        server.Entities.Add(Grid(1, (Cargo, 0, [Inventory()])));
        StorageInspector.Schedule(server, null, _ => throw new InvalidOperationException("observer bug"));
        server.Scene.Pump();

        var broken = new Session();
        broken.Entities.Add(new Entity { Components = [new CubeGridComponent(), new CubeGridComponent()] });
        StorageInspection? result = null;
        StorageInspector.Schedule(broken, null, r => result = r);
        broken.Scene.Pump();
        Assert.Equal(nameof(InvalidOperationException), result!.Failure);
    }

    // Source-level guard in addition to the read-only doubles above.
    [Theory]
    [InlineData("StorageInspector.Dev.cs")]
    [InlineData("StorageSnapshot.Dev.cs")]
    [InlineData("LifecyclePlugin.cs")]
    [InlineData("LifecyclePlugin.Dev.cs")]
    public void ProductionSourceNamesNoInventoryMutationApi(string file)
    {
        var directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Plugin")))
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException();
        var source = File.ReadAllText(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Plugin", file));
        string[] denied = ["AddItem", "RemoveItem", "RemoveAllItems", "TransferBy", "TransferByDefAsync", "SpawnItems",
            "SetItemMetadata", "GetWritePtr", "SetData(", "ModifyCredits", "SaveGame"];
        Assert.DoesNotContain(denied, token => source.Contains(token, StringComparison.Ordinal));
    }
}
