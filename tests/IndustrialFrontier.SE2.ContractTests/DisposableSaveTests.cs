using IndustrialFrontier.SE2.Playtest;
using Keen.Game2.Simulation.Replication;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Filesystem.StorageManagers;
using Xunit;
using GameTask = Keen.VRage.Library.Threading.Task<int>;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class DisposableSaveTests
{
    [Theory]
    [InlineData("get")]
    [InlineData("status")]
    [InlineData("register")]
    [InlineData("result")]
    [InlineData("next")]
    public void EveryContinuationBoundaryIsContained(string failure)
    {
        var task = new GameTask { ThrowGetAwaiter = failure == "get" };
        task.Awaiter.ThrowCompleted = failure == "status";
        task.Awaiter.ThrowRegistration = failure == "register";
        task.Awaiter.ThrowResult = failure == "result";
        var errors = 0;
        DisposableSave.Then(task, _ => { if (failure == "next") throw new IOException("observer"); }, _ => errors++);
        task.Awaiter.Complete(7);
        task.Awaiter.Complete(7); // A broken double may deliver twice; one terminal outcome only.
        Assert.Equal(1, errors);
    }

    [Fact]
    public void ThrowingFailureObserverDoesNotEscape()
    {
        DisposableSave.Then(GameTask.FromResult(1), _ => throw new IOException(), _ => throw new IOException());
    }

    [Fact]
    public void SynchronousAndDeferredSuccessAreEachDeliveredOnce()
    {
        foreach (var task in new[] { GameTask.FromResult(8), new GameTask() })
        {
            var count = 0;
            DisposableSave.Then(task, value => { Assert.Equal(8, value); count++; }, _ => Assert.Fail("Unexpected failure"));
            task.Awaiter.Complete(8); task.Awaiter.Complete(8);
            Assert.Equal(1, count);
        }
    }

    private sealed class Shortcut : IGameServer, SaveSessionComponent.ISaveShortcut
    {
        public Keen.VRage.Library.Threading.Task<SaveResults> Pending { get; } = new();
        public int SaveCalls;
        public bool ThrowExistence;
        public Keen.VRage.Library.Threading.Task<SaveResults> SaveGameImplementation(string? name) { SaveCalls++; return Pending; }
        public Keen.VRage.Library.Threading.Task<bool> DoesSaveExistImplementation(ContainerId id) =>
            ThrowExistence ? throw new IOException("fake existence") : Keen.VRage.Library.Threading.Task<bool>.FromResult(true);
    }

    [Fact]
    public void ExistenceThrowAfterAsyncSaveProducesOneFailure()
    {
        var server = new Session(); var shortcut = new Shortcut { ThrowExistence = true };
        server.SetSaveService(shortcut);
        var results = new List<DisposableSave.Outcome>();
        DisposableSave.Schedule(server, "IF-R00-" + new string('a', 32), results.Add);
        Assert.Equal(0, shortcut.SaveCalls);
        server.Scene.Pump();
        Assert.Equal(1, shortcut.SaveCalls);
        shortcut.Pending.Awaiter.Complete(SaveResults.Success);
        shortcut.Pending.Awaiter.Complete(SaveResults.Success);
        Assert.Equal(nameof(IOException), Assert.Single(results).Failure);
    }

    [Theory]
    [InlineData("personal-save")]
    [InlineData("../IF-R00-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("IF-R00-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n")]
    public void InvalidSaveNamesNeverQueue(string name)
    {
        var server = new Session(); DisposableSave.Outcome? result = null;
        DisposableSave.Schedule(server, name, value => result = value);
        Assert.Equal("InvalidDisposableSaveName", result!.Failure);
        Assert.Equal(0, server.Scene.Pending);
    }

    [Fact]
    public void UnloadingAndWrongThreadNeverCallSave()
    {
        foreach (var unloading in new[] { false, true })
        {
            var server = new Session { IsUnloading = unloading }; var shortcut = new Shortcut();
            server.SetSaveService(shortcut); DisposableSave.Outcome? result = null;
            DisposableSave.Schedule(server, "IF-R00-" + new string('a', 32), value => result = value);
            if (unloading) server.Scene.Pump(); else server.Scene.PumpUnsynchronized();
            Assert.Equal(0, shortcut.SaveCalls);
            Assert.Equal(unloading ? "SessionUnloading" : "NotOnServerSceneThread", result!.Failure);
        }
    }
}
