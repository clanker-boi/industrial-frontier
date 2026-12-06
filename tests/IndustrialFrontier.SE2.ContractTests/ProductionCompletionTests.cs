using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Utils;
using Xunit;

// Backstop only. Classes touching the engine Singleton or LedgerRuntime statics must join the
// "Isolated ledger runtime" collection: a runner setting (xUnit.ParallelizeTestCollections) overrides this.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace IndustrialFrontier.SE2.ContractTests;

[Collection("Isolated ledger runtime")]
public sealed class ProductionCompletionTests
{
    private readonly VRageCore engine = new();
    private readonly GameCoreScene scene = new();
    private readonly List<string> messages = [];
    public ProductionCompletionTests()
    {
        Singleton<VRageCore>.Instance = engine;
        VRageCore.HasValue = true;
        engine.Engine = new Entity { Scene = new Scene { UserObject = scene } };
    }
    private void Attach(Session server) => scene.GameServer = new Entity
        { Primary = new WorldSessionComponent { OwnedSession = server } };
    private void Tick(LifecyclePlugin plugin)
    {
        plugin.QueueProbe();
        engine.UpdateQueue.Drain();
    }
    private void Settle(LifecyclePlugin plugin)
    {
        for (var i = 0; i <= LifecyclePlugin.InspectionSettleProbes; ++i) Tick(plugin);
    }

    [Fact]
    public void DriverPollingCannotReplaceOrAdvanceTheProductionProbe()
    {
        var server = new Session();
        Attach(server);
        using var plugin = new LifecyclePlugin(messages.Add, false, "*");
        Tick(plugin);
        for (var i = 0; i < 20; ++i) Assert.Null(LifecyclePlugin.GetCompletedStorageInspection(server));
        Assert.Equal(0, server.Scene.Pending);
        Settle(plugin);
        Assert.Equal(1, server.Scene.Pending);
        Assert.Null(LifecyclePlugin.GetCompletedStorageInspection(server));
        server.Scene.Pump();
        var completed = Assert.IsType<StorageInspection>(LifecyclePlugin.GetCompletedStorageInspection(server));
        Assert.Null(completed.Failure);
        Assert.True(completed.OnServerSceneThread);
        Assert.Same(completed, LifecyclePlugin.GetCompletedStorageInspection(server));
        Assert.Contains(messages, message => message.StartsWith("Storage inspection on server scene thread:"));
    }

    [Fact]
    public void DirectDriverInspectionDoesNotSatisfyProductionCompletion()
    {
        var server = new Session();
        StorageInspection? driverResult = null;
        StorageInspector.Schedule(server, null, result => driverResult = result);
        server.Scene.Pump();
        Assert.NotNull(driverResult);
        Assert.Null(LifecyclePlugin.GetCompletedStorageInspection(server));
    }

    [Fact]
    public void DefaultOffNeverPublishesACompletion()
    {
        var server = new Session();
        Attach(server);
        using var plugin = new LifecyclePlugin(messages.Add, false);
        Settle(plugin);
        Assert.Equal(0, server.Scene.Pending);
        Assert.Null(LifecyclePlugin.GetCompletedStorageInspection(server));
    }

    [Fact]
    public void DisposalInvalidatesCompletedAndQueuedResults()
    {
        var server = new Session();
        Attach(server);
        var plugin = new LifecyclePlugin(messages.Add, false, "*");
        Settle(plugin);
        plugin.Dispose();
        server.Scene.Pump();
        Assert.Null(LifecyclePlugin.GetCompletedStorageInspection(server));
        Assert.Equal(0, server.EntityQueries);
        using var second = new LifecyclePlugin(messages.Add, false, "*");
        Settle(second);
        server.Scene.Pump();
        Assert.NotNull(LifecyclePlugin.GetCompletedStorageInspection(server));
        second.Dispose();
        Assert.Null(LifecyclePlugin.GetCompletedStorageInspection(server));
    }

    [Fact]
    public void DetachAndSameObjectReattachCannotReuseOldCompletion()
    {
        var server = new Session();
        Attach(server);
        using var plugin = new LifecyclePlugin(messages.Add, false, "*");
        Settle(plugin);
        server.Scene.Pump();
        var first = LifecyclePlugin.GetCompletedStorageInspection(server);
        Assert.NotNull(first);
        scene.GameServer = null;
        Tick(plugin);
        Assert.Null(LifecyclePlugin.GetCompletedStorageInspection(server));
        Attach(server);
        Settle(plugin);
        Assert.Null(LifecyclePlugin.GetCompletedStorageInspection(server));
        server.Scene.Pump();
        var second = LifecyclePlugin.GetCompletedStorageInspection(server);
        Assert.NotNull(second);
        Assert.NotSame(first, second);
    }

    [Fact]
    public void NewServerDoesNotInheritAnotherServersCompletion()
    {
        var first = new Session();
        Attach(first);
        using var plugin = new LifecyclePlugin(messages.Add, false, "*");
        Settle(plugin);
        first.Scene.Pump();
        var second = new Session();
        Attach(second);
        Tick(plugin);
        Assert.Null(LifecyclePlugin.GetCompletedStorageInspection(first));
        Assert.Null(LifecyclePlugin.GetCompletedStorageInspection(second));
    }

    [Fact]
    public void ProductionRefusalsArePublishedAsFailuresNotSuccess()
    {
        var server = new Session();
        Attach(server);
        using var plugin = new LifecyclePlugin(messages.Add, false, "*");
        Settle(plugin);
        server.Scene.PumpUnsynchronized();
        var result = Assert.IsType<StorageInspection>(LifecyclePlugin.GetCompletedStorageInspection(server));
        Assert.Equal(StorageInspector.NotOnServerSceneThread, result.Failure);
    }

    [Fact]
    public void RealDriverUsesTheCompletionGateAndRecordsBothProductionObservations()
    {
        var directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Playtest")))
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException();
        var source = File.ReadAllText(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Playtest", "LifecyclePlaytestPlugin.cs"));
        Assert.Contains("return ProductionInspectionReady(server, index);", source);
        Assert.Contains("LifecyclePlugin.GetCompletedStorageInspection(server)", source);
        Assert.Contains("productionInspections = productionInspections.ToArray()", source);
        Assert.Contains("ProductionInspectionWaitTimedOut", source);
    }
}
