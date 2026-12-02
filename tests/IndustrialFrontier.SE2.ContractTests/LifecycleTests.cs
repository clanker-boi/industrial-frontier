using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class LifecycleTests
{
    private readonly List<string> messages = [];
    private readonly VRageCore engine = new();
    private readonly GameCoreScene scene = new();

    public LifecycleTests()
    {
        Singleton<VRageCore>.Instance = engine;
        VRageCore.HasValue = false;
        engine.Engine = new Entity { Scene = new FakeScene { UserObject = scene } };
    }

    private LifecyclePlugin Create() => new(messages.Add, startTimer: false);
    private void Tick(LifecyclePlugin plugin)
    {
        plugin.QueueProbe();
        engine.UpdateQueue.Drain();
    }
    private static Entity SessionEntity(Session? session = null) => new()
    {
        Component = new WorldSessionComponent { OwnedSession = session ?? new Session() }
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
}
