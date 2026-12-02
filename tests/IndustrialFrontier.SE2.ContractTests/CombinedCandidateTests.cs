using IndustrialFrontier.SE2.Plugin;
using IndustrialFrontier.SE2.Playtest;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Core.Game.Systems;
using Xunit;
namespace IndustrialFrontier.SE2.ContractTests;
public sealed class CombinedCandidateTests
{
    private static StorageInspection Observation(string key = "grid[1@10,0,-1]") => new(null, true, "test", 1, 1, null,
        new(key, Guid.NewGuid().ToString("D"), "Crate", "0,0,0", "Up", 0, Guid.NewGuid().ToString("D"),
            "inventory", 1, 10, false, []), []);
    [Fact] public void ActualDriverRequiresProductionNotOnlyItsOwnRead()
    {
        var driver = Observation();
        Assert.False(LifecyclePlaytestPlugin.ProductionMatches(null, driver, true));
        Assert.False(LifecyclePlaytestPlugin.ProductionMatches(StorageInspection.Failed("refused"), driver, true));
        Assert.False(LifecyclePlaytestPlugin.ProductionMatches(driver with { OnServerSceneThread = false }, driver, true));
        Assert.False(LifecyclePlaytestPlugin.ProductionMatches(driver with { Selected = null }, driver, true));
        Assert.False(LifecyclePlaytestPlugin.ProductionMatches(driver with { Selected = driver.Selected! with { InventorySlot = 1 } }, driver, true));
        Assert.True(LifecyclePlaytestPlugin.ProductionMatches(driver, driver, true));
    }
    [Fact] public void EmptyWorldStillRequiresARealSuccessfulProductionRead()
    {
        var empty = new StorageInspection(null, true, "test", 0, 0, null, null, []);
        Assert.True(LifecyclePlaytestPlugin.ProductionMatches(empty, empty, false));
        Assert.False(LifecyclePlaytestPlugin.ProductionMatches(empty, empty, true));
        Assert.False(LifecyclePlaytestPlugin.ProductionMatches(null, empty, false));
    }
    [Fact] public void TargetedReadsKeepPreciseSaveEvidenceAndScopedDiagnostics()
    {
        var definition = new CubeBlockDefinition { DebugNameShort = "Crate100" };
        var server = new Session();
        server.Entities.Add(StorageInspectionTests.Grid(10.125, (definition, 0, new[] { StorageInspectionTests.Inventory() })));
        server.Entities.Add(StorageInspectionTests.Grid(200, (definition, 0, new[] { StorageInspectionTests.Inventory() })));
        StorageInspection? result = null;
        var key = $"grid[1@10,0,-1]/0,0,0/{definition.Guid:D}/0";
        StorageInspector.Schedule(server, key, value => result = value, limits: new(MaxBlocks: 1));
        server.Scene.Pump();
        Assert.Null(result!.Failure);
        Assert.Equal(key, result.Selected!.Key);
        Assert.Equal("10.125,0.400,-0.600", result.Selected.GridWorldPosition);
        Assert.NotEmpty(result.SelectedGridComponents!);
        Assert.Equal("ExactTarget", result.Statistics!.Scope);
        Assert.Equal(2, result.Statistics.GridsVisited);
        Assert.Equal(1, result.Statistics.BlocksCaptured);
    }
}
