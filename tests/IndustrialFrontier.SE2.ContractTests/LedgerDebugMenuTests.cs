using System.Reflection;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Client.Debugging;
using Keen.Game2.Game.RuntimeSystems.GameSessions;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.DebugMenu;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Services.GameSessions;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.UI.PropertyInspector;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

[Collection("Isolated ledger runtime")]
public sealed class LedgerDebugMenuTests : IDisposable
{
    private sealed record Provider(ClientId LocalClientId) : IInProcessClientProvider;
    private readonly Session server = new();
    private readonly Session client = new();
    private readonly VRageCore engine = new();
    private readonly DebugMenuManager registry = new();
    private readonly GameCoreScene scene;
    private readonly IdentitiesSessionComponent identities = new() { LocalIdentity = 71 };
    private readonly LedgerSessionComponent ledger;

    public LedgerDebugMenuTests()
    {
        GameFeatureConfig.MultiplayerEnabled = false;
        Singleton<VRageCore>.Instance = engine;
        Singleton<DebugMenuManager>.Instance = registry;
        VRageCore.HasValue = true;
        var local = new ClientId(44);
        identities.Clients.Add(identities.LocalIdentity, local);
        server.SetService<IInProcessClientProvider>(new Provider(local));
        server.SetService<IHostedGameSessionProvider>(new GameSessionHostComponent());
        client.SetService<IInProcessClientProvider>(new Provider(local));
        server.SetService(identities);
        ledger = new() { AssignedSession = server };
        server.SessionComponents.Components = [ledger];
        var init = typeof(LedgerSessionComponent).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Single(m => m.GetCustomAttribute<InitAttribute>() is not null);
        init.Invoke(ledger, [new IndustrialFrontierLedgerObjectBuilder()]);
        ledger.MarkReadyForSimulation();
        client.SessionComponents.Components = [new DebugMenuSessionComponent()];
        scene = new GameCoreScene
        {
            GameServer = new Entity
            {
                Primary = new WorldSessionComponent { OwnedSession = server },
                // Retail tags: the host component is reachable only under its provider tags.
                Tagged = { [LedgerHostCommands.HostedProviderTag] = new GameSessionHostComponent() }
            },
            GameClient = new Entity { Primary = new WorldSessionComponent { OwnedSession = client } }
        };
        engine.Engine = new Entity { Scene = new Scene { UserObject = scene } };
        Assert.True(LedgerRuntime.TryEnable(null));
    }

    [Fact]
    public void OptInRegistersOnceAndCommandsRunOnServerScene()
    {
        using var disabled = new LifecyclePlugin(_ => { }, startTimer: false);
        disabled.QueueProbe();
        engine.UpdateQueue.Drain();
        Assert.Empty(registry.GetRegisteredObjects());

        using var enabled = new LifecyclePlugin(_ => { }, startTimer: false, ledgerDebugEnabled: true);
        enabled.QueueProbe();
        engine.UpdateQueue.Drain();
        enabled.QueueProbe();
        engine.UpdateQueue.Drain();
        Assert.Equal(1, registry.Registrations);
        var panel = Assert.IsType<LedgerDebugEntry>(Assert.Single(registry.GetRegisteredObjects()).Instance);
        Assert.Contains("Select Initialize", panel.Warning);
        Assert.All(panel.GetTypeInfo().Members, member => Assert.False(member.Accessor.CanWrite));
        Assert.Equal(2, panel.GetTypeInfo().Attributes.Count(pair => pair.Value.Values.Any(a => a is ButtonAttribute)));

        panel.AdvanceOneTick();
        PumpCommand();
        Assert.Contains("Uninitialized", panel.Status);
        panel.Initialize();
        engine.UpdateQueue.Drain();
        Assert.Equal("Uninitialized", panel.Mode);
        server.Scene.Pump();
        engine.UpdateQueue.Drain();
        Assert.Equal("Active", panel.Mode);
        Assert.Equal("0", panel.Revision);
        Assert.Contains("Quarry Exchange", panel.Station);
        Assert.Contains("Player credits 1000.00", panel.SimulatedBalances);

        panel.AdvanceOneTick();
        PumpCommand();
        Assert.Equal("1", panel.Revision);
        Assert.Contains("Advanced one simulation tick", panel.Status);
        Assert.True(registry.Refreshes >= 3);
        enabled.Dispose();
        engine.UpdateQueue.Drain();
        Assert.Empty(registry.GetRegisteredObjects());
    }

    [Theory]
    [InlineData("multiplayer")]
    [InlineData("remote player")]
    [InlineData("identity mismatch")]
    [InlineData("unsynchronized")]
    [InlineData("unload")]
    public void QueuedCommandCannotCrossTheHostGate(string change)
    {
        using var menu = new LedgerDebugMenu(_ => { });
        menu.Update(scene);
        var panel = Assert.IsType<LedgerDebugEntry>(Assert.Single(registry.GetRegisteredObjects()).Instance);
        panel.Initialize();
        engine.UpdateQueue.Drain();
        Assert.Equal(1, server.Scene.Pending);
        switch (change)
        {
            case "multiplayer": GameFeatureConfig.MultiplayerEnabled = true; break;
            case "remote player": identities.Clients.Add(72, new ClientId(45)); break;
            case "identity mismatch": identities.Clients[71] = new ClientId(45); break;
            case "unload": server.IsUnloading = true; break;
        }
        if (change == "unsynchronized") server.Scene.PumpUnsynchronized();
        else server.Scene.Pump();
        engine.UpdateQueue.Drain();
        Assert.Equal("Uninitialized", ledger.ReadyState!.Mode.ToString());
        Assert.Contains("Command refused", panel.Status);
    }

    [Fact]
    public void DedicatedRemoteAndDuplicateRegistryCasesDoNotRegister()
    {
        using var menu = new LedgerDebugMenu(_ => { });
        var ownServer = scene.GameServer;
        var ownClient = scene.GameClient;
        scene.GameServer = new Entity { Primary = new WorldSessionComponent { OwnedSession = server } };
        menu.Update(scene);
        Assert.Empty(registry.GetRegisteredObjects());
        scene.GameServer = ownServer;
        scene.GameClient = null;
        menu.Update(scene);
        Assert.Empty(registry.GetRegisteredObjects());
        scene.GameClient = ownClient;
        var other = new LedgerDebugEntry((_, _) => { });
        registry.RegisterDebugObject("Industrial Frontier", "World ledger", other);
        menu.Update(scene);
        Assert.Same(other, Assert.Single(registry.GetRegisteredObjects()).Instance);
        Assert.Equal(1, registry.Registrations);
    }

    [Fact]
    public void HostLookupUsesTheRetailProviderTagAndLogsEachCheck()
    {
        // EDGE-016 (h): retail adds GameSessionHostComponent with explicit provider tags only, so a
        // default-tag lookup finds nothing and the entry never registered.
        var log = new List<string>();
        using var menu = new LedgerDebugMenu(log.Add);
        var ownServer = scene.GameServer!;
        scene.GameServer = new Entity
        {
            Primary = ownServer.TryGet<WorldSessionComponent>(),
            Components = [new GameSessionHostComponent()]
        };
        Assert.Equal(LedgerHostCommands.HostGate.NoHostComponent, LedgerDebugMenu.Diagnose(scene));
        menu.Update(scene);
        Assert.Empty(registry.GetRegisteredObjects());
        var blocked = Assert.Single(log, line => line.StartsWith("Ledger debug host gate NoHostComponent:", StringComparison.Ordinal));
        Assert.Contains("hostTagged=False hostDefaultTag=True", blocked);

        // A different component under the provider tag is still not a host.
        scene.GameServer.Tagged[LedgerHostCommands.HostedProviderTag] = new Component();
        Assert.Equal(LedgerHostCommands.HostGate.NoHostComponent, LedgerDebugMenu.Diagnose(scene));

        scene.GameServer = ownServer;
        Assert.Equal(LedgerHostCommands.HostGate.Ready, LedgerDebugMenu.Diagnose(scene));
        menu.Update(scene);
        menu.Update(scene);
        Assert.Single(registry.GetRegisteredObjects());
        var ready = Assert.Single(log, line => line.StartsWith("Ledger debug host gate Ready:", StringComparison.Ordinal));
        Assert.Contains("hostTagged=True", ready);
        Assert.Contains("clientDebugMenu=True ledgerComponent=True ledgerReady=True", ready);
        Assert.Equal(2, log.Count(line => line.StartsWith("Ledger debug host gate", StringComparison.Ordinal)));

        GameFeatureConfig.MultiplayerEnabled = true;
        Assert.Equal(LedgerHostCommands.HostGate.Multiplayer, LedgerDebugMenu.Diagnose(scene));
        GameFeatureConfig.MultiplayerEnabled = false;
    }

    [Fact]
    public void TwoClicksOnOneDisplayedRevisionDoNotBothAdvance()
    {
        using var menu = new LedgerDebugMenu(_ => { });
        menu.Update(scene);
        var panel = Assert.IsType<LedgerDebugEntry>(Assert.Single(registry.GetRegisteredObjects()).Instance);
        panel.Initialize();
        PumpCommand();
        panel.AdvanceOneTick();
        panel.AdvanceOneTick();
        PumpCommand();
        Assert.Equal("1", panel.Revision);
        Assert.Contains("StaleRevision", panel.Status);
    }

    [Fact]
    public void ServerUnloadInvalidatesAnAlreadyQueuedCommand()
    {
        using var menu = new LedgerDebugMenu(_ => { });
        menu.Update(scene);
        var panel = Assert.IsType<LedgerDebugEntry>(Assert.Single(registry.GetRegisteredObjects()).Instance);
        panel.Initialize();
        engine.UpdateQueue.Drain();
        Assert.Equal(1, server.Scene.Pending);
        var state = ledger.ReadyState!;
        ledger.BeforeUnload();
        server.Scene.Pump();
        engine.UpdateQueue.Drain();
        Assert.Equal(LedgerSessionMode.Uninitialized, state.Mode);
        Assert.Contains("StaleSessionGeneration", panel.Status);
    }

    [Fact]
    public void NativeProvidersDistinguishAnOfflineHostFromAnUntrustedOrDedicatedContext()
    {
        Assert.Equal(LedgerAuthorityEnvironment.SinglePlayer, LedgerSessionComponent.ClassifyAuthority(server));
        Assert.Equal(LedgerAuthorityEnvironment.ListenServer, LedgerSessionComponent.ClassifyAuthority(server, multiplayerAtLoad: true));
        Assert.Equal(LedgerAuthorityEnvironment.Unknown, LedgerSessionComponent.ClassifyAuthority(client));
        var dedicated = new Session();
        dedicated.SetService<IServerGameSessionProvider>(new GameSessionDedicatedServerComponent());
        Assert.Equal(LedgerAuthorityEnvironment.DedicatedServer, LedgerSessionComponent.ClassifyAuthority(dedicated));
        var state = ledger.ReadyState!;
        var context = new LedgerCommandContext(LedgerCaller.AuthenticatedServer, state.SessionGeneration, -1);
        GameFeatureConfig.MultiplayerEnabled = true;
        Assert.Equal(LedgerCommandRefusal.MultiplayerUnsupported, state.InitializeForWorld(context, Guid.NewGuid()).Refusal);
    }

    [Fact]
    public void SharedHostQueuesCommandsWithoutTheNativeDebugMenu()
    {
        client.SessionComponents.Components = [];
        Assert.Equal(LedgerHostCommands.HostGate.NoClientDebugMenu, LedgerDebugMenu.Diagnose(scene));
        var host = Assert.IsType<LedgerHostCommands.Host>(LedgerHostCommands.FindHost(scene, out var gate));
        Assert.Equal(LedgerCommandRefusal.None, LedgerHostCommands.RefusalFor(gate));
        Assert.Same(ledger.ReadyState, LedgerHostCommands.FindState(scene));

        var feedback = new List<string>();
        LedgerHostCommands.Queue(host, LedgerHostAction.Initialize, -1, () => true, feedback.Add, _ => { });
        engine.UpdateQueue.Drain();
        Assert.Equal(LedgerSessionMode.Uninitialized, host.State.Mode);
        Assert.Equal(1, server.Scene.Pending);
        server.Scene.Pump();
        Assert.Empty(feedback);
        engine.UpdateQueue.Drain();
        Assert.Equal("World ledger initialized.", Assert.Single(feedback));
        Assert.Equal(0, host.State.Capture().Revision);
    }

    [Fact]
    public void SharedHostRefusesWritesWithAStaleSceneOrPanel()
    {
        var host = Assert.IsType<LedgerHostCommands.Host>(LedgerHostCommands.FindHost(scene, out _));
        var feedback = new List<string>();
        LedgerHostCommands.Queue(host, LedgerHostAction.Initialize, -1, () => true, feedback.Add, _ => { });
        var gameClient = scene.GameClient;
        scene.GameClient = null;
        engine.UpdateQueue.Drain();
        Assert.Equal("Command refused. StaleSessionGeneration.", Assert.Single(feedback));
        Assert.Equal(0, server.Scene.Pending);

        scene.GameClient = gameClient;
        var active = true;
        LedgerHostCommands.Queue(host, LedgerHostAction.Initialize, -1, () => active, feedback.Add, _ => { });
        engine.UpdateQueue.Drain();
        Assert.Equal(1, server.Scene.Pending);
        active = false;
        server.Scene.Pump();
        engine.UpdateQueue.Drain();
        Assert.Single(feedback);
        Assert.Equal(LedgerSessionMode.Uninitialized, host.State.Mode);
    }

    [Theory]
    [InlineData(false, LedgerCommandRefusal.MultiplayerUnsupported)]
    [InlineData(true, LedgerCommandRefusal.DedicatedServerUnsupported)]
    public void SharedHostKeepsTheLocalSnapshotAvailableInUnsupportedSessions(bool dedicated, LedgerCommandRefusal expected)
    {
        if (dedicated) server.SetService<IServerGameSessionProvider>(new GameSessionDedicatedServerComponent());
        GameFeatureConfig.MultiplayerEnabled = true;
        Assert.Null(LedgerHostCommands.FindHost(scene, out var gate));
        Assert.Equal(expected, LedgerHostCommands.RefusalFor(gate));
        Assert.Same(ledger.ReadyState, LedgerHostCommands.FindState(scene));
    }

    private void PumpCommand()
    {
        engine.UpdateQueue.Drain();
        server.Scene.Pump();
        engine.UpdateQueue.Drain();
    }

    public void Dispose()
    {
        engine.UpdateQueue.Drain();
        LedgerRuntime.Disable();
        VRageCore.HasValue = false;
        GameFeatureConfig.MultiplayerEnabled = false;
    }
}
