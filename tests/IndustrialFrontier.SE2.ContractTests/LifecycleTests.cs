using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

[Collection("Isolated ledger runtime")]
public sealed class LifecycleTests
{
    private readonly List<string> messages = [];
    private readonly VRageCore engine = new();
    private readonly GameCoreScene scene = new();

    public LifecycleTests()
    {
        Singleton<VRageCore>.Instance = engine;
        VRageCore.HasValue = false;
        engine.Engine = new Entity { Scene = new Scene { UserObject = scene } };
    }

    // Existing inspection scenarios explicitly opt in; normal construction is tested separately.
    private LifecyclePlugin Create() => new(messages.Add, startTimer: false, storageFilter: "*");
    private void Tick(LifecyclePlugin plugin)
    {
        plugin.QueueProbe();
        engine.UpdateQueue.Drain();
    }
    private static Entity SessionEntity(Session? session = null) => new()
    {
        Primary = new WorldSessionComponent { OwnedSession = session ?? new Session() }
    };

    [Fact]
    public void BootstrapDoesNotTouchEngineAndCanRecoverWhenReady()
    {
        using var plugin = Create();
        plugin.QueueProbe();
        Assert.Equal(0, engine.UpdateQueue.Count);
        Assert.DoesNotContain(messages, s => s.StartsWith("Engine callback reached;"));
        VRageCore.HasValue = true;
        plugin.QueueProbe();
        Assert.Equal(1, engine.UpdateQueue.Count);
        Assert.DoesNotContain(messages, s => s.StartsWith("Engine callback reached;"));
        engine.UpdateQueue.Drain();
        Assert.Contains(messages, s => s.StartsWith("Engine callback reached;"));
        Assert.Contains(messages, s => s.StartsWith("Shared simulation loaded;"));
    }

    [Fact]
    public void MultipleTicksDoNotQueueDuplicateWork()
    {
        VRageCore.HasValue = true;
        using var plugin = Create();
        plugin.QueueProbe();
        plugin.QueueProbe();
        Assert.Equal(1, engine.UpdateQueue.Count);
        engine.UpdateQueue.Drain();
        plugin.QueueProbe();
        Assert.Equal(1, engine.UpdateQueue.Count);
        engine.UpdateQueue.Drain();
        Assert.Single(messages, s => s.StartsWith("Engine callback reached;"));
    }

    [Fact]
    public void ExplicitServerAttachesAndDetaches()
    {
        VRageCore.HasValue = true;
        using var plugin = Create();
        scene.GameClient = SessionEntity();
        scene.GameServer = SessionEntity();
        Tick(plugin);
        Assert.Contains("Client session attached.", messages);
        Assert.Contains("Server candidate attached (authority not verified).", messages);
        scene.GameClient = null;
        scene.GameServer = null;
        Tick(plugin);
        Assert.Contains("Client session detached.", messages);
        Assert.Contains("Server candidate detached.", messages);
    }

    [Fact]
    public void SinglePlayerFallbackSkipsClientSession()
    {
        VRageCore.HasValue = true;
        using var plugin = Create();
        var client = new Session();
        var clientEntity = SessionEntity(client);
        scene.GameClient = clientEntity;
        scene.Entities.Add(clientEntity);
        scene.Entities.Add(SessionEntity(client));
        Tick(plugin);
        Assert.DoesNotContain("Server candidate attached (authority not verified).", messages);
        scene.Entities.Add(SessionEntity());
        Tick(plugin);
        Assert.Contains("Server candidate attached (authority not verified).", messages);
    }

    [Fact]
    public void FailedDispatchDoesNotPermanentlyBlockTicks()
    {
        VRageCore.HasValue = true;
        using var plugin = Create();
        engine.UpdateQueue.FailNextEnqueue = true;
        plugin.QueueProbe();
        Assert.Contains(messages, s => s.StartsWith("Dispatch failed:"));
        Tick(plugin);
        Assert.Contains(messages, s => s.StartsWith("Engine callback reached;"));
    }

    private Session AttachWithStorage()
    {
        var server = new Session();
        server.Entities.Add(StorageInspectionTests.Grid(3, (new CubeBlockDefinition { DebugNameShort = "Crate100" }, 0,
            [StorageInspectionTests.Inventory(false, new ItemStack(StorageInspectionTests.Iron, FixedPoint.FromRaw(7_000000)))])));
        scene.GameClient = SessionEntity();
        scene.GameServer = SessionEntity(server);
        return server;
    }

    private void Settle(LifecyclePlugin plugin)
    {
        for (var i = 0; i <= LifecyclePlugin.InspectionSettleProbes; i++) Tick(plugin);
    }

    [Fact]
    public void InspectsTheGameServerOnceAfterItSettles()
    {
        VRageCore.HasValue = true;
        using var plugin = Create();
        var server = AttachWithStorage();
        for (var i = 0; i < LifecyclePlugin.InspectionSettleProbes; i++) Tick(plugin);
        Assert.Equal(0, server.Scene.Pending);
        Tick(plugin);
        Assert.Contains("Storage inspection scheduled on the server scene.", messages);
        Assert.Equal(1, server.Scene.Pending);
        Assert.DoesNotContain(messages, m => m.StartsWith("Storage inspection on server scene thread:"));
        server.Scene.Pump();
        Assert.Contains(messages, m => m.StartsWith("Storage inspection on server scene thread: 1 grid(s)") && m.EndsWith("IronOre_Item 7."));
        for (var i = 0; i < 10; i++) Tick(plugin);
        Assert.Equal(0, server.Scene.Pending);
        Assert.Single(messages, m => m == "Storage inspection scheduled on the server scene.");
        scene.GameServer = null;
        Tick(plugin);
        var reloaded = AttachWithStorage();
        Settle(plugin);
        Assert.Equal(1, reloaded.Scene.Pending);
    }

    [Fact]
    public void NeverInspectsTheFallbackServerCandidate()
    {
        VRageCore.HasValue = true;
        using var plugin = Create();
        var candidate = new Session();
        scene.GameClient = SessionEntity();
        scene.Entities.Add(SessionEntity(candidate));
        for (var i = 0; i < 10; i++) Tick(plugin);
        Assert.Contains("Server candidate attached (authority not verified).", messages);
        Assert.Equal(0, candidate.Scene.Pending);
        Assert.DoesNotContain("Storage inspection scheduled on the server scene.", messages);
    }

    [Fact]
    public void UnloadBeforeTheServerTickIsReportedAsSkipped()
    {
        VRageCore.HasValue = true;
        using var plugin = Create();
        var server = AttachWithStorage();
        Settle(plugin);
        server.IsUnloading = true;
        server.Scene.Pump();
        Assert.Contains("Storage inspection skipped: session unloading.", messages);
        Assert.DoesNotContain(messages, m => m.StartsWith("Storage inspection failed:"));
    }

    [Fact]
    public void DisposalSkipsAlreadyQueuedProbe()
    {
        VRageCore.HasValue = true;
        using var plugin = Create();
        plugin.QueueProbe();
        plugin.Dispose();
        engine.UpdateQueue.Drain();
        plugin.QueueProbe();
        Assert.Equal(0, engine.UpdateQueue.Count);
        Assert.DoesNotContain(messages, s => s.StartsWith("Engine callback reached;"));
        Assert.Single(messages, s => s == "Plugin disposed.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void DefaultOrBlankConfigurationNeverInspectsStorage(string? filter)
    {
        VRageCore.HasValue = true;
        using var plugin = new LifecyclePlugin(messages.Add, false, filter);
        var server = AttachWithStorage();
        Settle(plugin);
        Assert.Equal(0, server.Scene.Pending);
        Assert.Equal(0, server.EntityQueries);
        Assert.DoesNotContain("Storage inspection scheduled on the server scene.", messages);
    }

    [Fact]
    public void DisposingBeforeTheServerCallbackPreventsTheReadNotJustTheLog()
    {
        VRageCore.HasValue = true;
        using var plugin = Create();
        var server = AttachWithStorage();
        Settle(plugin);
        Assert.Equal(1, server.Scene.Pending);
        plugin.Dispose();
        server.Scene.Pump();
        Assert.Equal(0, server.EntityQueries);
        Assert.DoesNotContain(messages, m => m.StartsWith("Storage inspection on server scene thread:"));
    }

    [Fact]
    public void ReplacingTheServerInvalidatesAnOldQueuedInspection()
    {
        VRageCore.HasValue = true;
        using var plugin = Create();
        var oldServer = AttachWithStorage();
        Settle(plugin);
        _ = AttachWithStorage();
        Tick(plugin);
        oldServer.Scene.Pump();
        Assert.Equal(0, oldServer.EntityQueries);
        Assert.DoesNotContain(messages, m => m.StartsWith("Storage inspection on server scene thread:"));
    }

    [Fact]
    public void DetachAndReattachOfTheSameObjectUsesANewGeneration()
    {
        VRageCore.HasValue = true;
        using var plugin = Create();
        var server = AttachWithStorage();
        Settle(plugin);
        scene.GameServer = null;
        Tick(plugin);
        scene.GameServer = SessionEntity(server);
        Settle(plugin);
        Assert.Equal(2, server.Scene.Pending);
        server.Scene.Pump();
        Assert.Equal(1, server.EntityQueries);
        Assert.Single(messages, m => m.StartsWith("Storage inspection on server scene thread:"));
    }
}
