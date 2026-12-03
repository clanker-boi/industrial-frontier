using System.Reflection;
using System.Text.Json;
using IndustrialFrontier.SE2.Playtest;
using IndustrialFrontier.SE2.SessionMarker;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Annotations;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// Project logic of the saving launch only: run binding of the start argument and the one
/// disposable save request. Not evidence that the retail save shortcut or snapshot works.
/// </summary>
[Collection("Isolated session marker")]
public sealed class SessionMarkerSaveTriggerTests : IDisposable
{
    private static readonly Guid Fixture = new("0f4f2d0e-7a8b-4c55-9d1e-3b6a2c1f9e10");
    private static readonly Guid Nonce = new("a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d");
    private const string SaveName = "IF-R00-0123456789abcdef0123456789abcdef";
    private readonly string report = Path.Combine(Path.GetTempPath(), "if-session-save-" + Guid.NewGuid().ToString("N") + ".jsonl");
    private TimeSpan clock;
    private readonly List<Action<DisposableSave.Outcome>> requests = [];

    public void Dispose()
    {
        SessionMarkerRuntime.SetForContract(null);
        try { File.Delete(report); } catch (IOException) { }
    }

    private SessionMarkerConfig Config(string? saveName = SaveName) =>
        SessionMarkerConfig.ForContract(Fixture, Nonce, report, saveName);

    private SessionMarkerSaveTrigger Trigger(bool throwOnSchedule = false) =>
        new(Config().WriteEvent, SaveName, (name, completed) =>
        {
            Assert.Equal(SaveName, name);
            if (throwOnSchedule) throw new IOException("schedule");
            requests.Add(completed);
        }, () => clock, startTimer: false);

    private List<JsonElement> Events() => File.Exists(report)
        ? File.ReadAllLines(report).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList()
        : [];

    private string[] Phases() => Events().Select(e => e.GetProperty("phase").GetString()!).ToArray();

    private static DisposableSave.Outcome Result(string? result, bool exists = true, string? failure = null, bool onScene = true) =>
        new(failure, result, onScene, "Scene", exists, 1.5);

    [Fact]
    public void StartArgumentIsBoundToThisRunDirectory()
    {
        var run = Guid.NewGuid();
        var own = "IF-R00-" + run.ToString("N");
        string[] Args(string start) => ["-allowMultiple", "-hiddenWindow", "-forceDisableCrashReporting", start, "-appData:x"];
        Assert.True(SessionMarkerConfig.IsRunBoundStart(Args("-startContent:EmptyWorld"), run, own));
        Assert.False(SessionMarkerConfig.IsRunBoundStart(Args("-startContent:EmptyWorld"), run, "IF-R00-" + Guid.NewGuid().ToString("N")));
        Assert.False(SessionMarkerConfig.IsRunBoundStart(Args("-start:" + own), run, own)); // a load never saves under its name
        Assert.True(SessionMarkerConfig.IsRunBoundStart(Args("-start:" + own), run, null));
        Assert.False(SessionMarkerConfig.IsRunBoundStart(Args("-start:IF-R00-" + Guid.NewGuid().ToString("N")), run, null));
        Assert.False(SessionMarkerConfig.IsRunBoundStart(Args("-startContent:SurvivalNOFTUE"), run, own));
        Assert.False(SessionMarkerConfig.IsRunBoundStart(
            Args("-startContent:EmptyWorld").Append("-start:" + own).ToArray(), run, null));
    }

    [Fact]
    public void WaitsToSettleThenRequestsExactlyOneAcceptedSave()
    {
        var trigger = Trigger();
        Assert.False(trigger.Step());
        Assert.Empty(requests);
        clock = SessionMarkerSaveTrigger.Settle;
        Assert.False(trigger.Step());
        Assert.False(trigger.Step()); // pending: no second request
        Assert.Single(requests);
        requests[0](Result("Success"));
        Assert.True(trigger.Step());
        Assert.True(trigger.Finished);
        Assert.Equal(new[] { "saveRequested", "saveCompleted" }, Phases());
        var completed = Events()[1];
        Assert.Equal(SaveName, completed.GetProperty("saveName").GetString());
        Assert.Equal(1, completed.GetProperty("attempts").GetInt32());
        Assert.True(completed.GetProperty("exists").GetBoolean());
        Assert.True(trigger.Step());
        Assert.Single(requests);
    }

    [Fact]
    public void RetriesOnlyWhileAnotherSaveIsInProgress()
    {
        var trigger = Trigger();
        for (var attempt = 1; attempt <= SessionMarkerSaveTrigger.MaxAttempts; attempt++)
        {
            clock += SessionMarkerSaveTrigger.Settle;
            Assert.False(trigger.Step());
            Assert.Equal(attempt, requests.Count);
            requests[^1](Result("FailureSaveInProgress", exists: false));
        }
        clock += SessionMarkerSaveTrigger.RetrySpacing;
        Assert.True(trigger.Step());
        Assert.Equal(new[] { "saveRequested", "saveFailed" }, Phases());
        Assert.Equal("SaveResultFailureSaveInProgress", Events()[1].GetProperty("errorType").GetString());
    }

    [Theory]
    [InlineData("FailureUnknown", true, null, true, "SaveResultFailureUnknown")]
    [InlineData("Success", false, null, true, "SaveResultSuccess")]
    [InlineData("Success", true, null, false, "SaveResultSuccess")]
    [InlineData(null, false, "NoSaveShortcut", true, "NoSaveShortcut")]
    public void AnyOtherOutcomeIsATerminalFailure(string? result, bool exists, string? failure, bool onScene, string errorType)
    {
        var trigger = Trigger();
        clock = SessionMarkerSaveTrigger.Settle;
        trigger.Step();
        requests[0](Result(result, exists, failure, onScene));
        Assert.True(trigger.Step());
        Assert.Equal("saveFailed", Phases()[^1]);
        Assert.Equal(errorType, Events()[^1].GetProperty("errorType").GetString());
        Assert.Single(requests);
    }

    [Fact]
    public void DeadlineAndSchedulingErrorsAreTerminalFailures()
    {
        var late = Trigger();
        clock = SessionMarkerSaveTrigger.Deadline;
        Assert.True(late.Step());
        Assert.Equal("TimeoutException", Events()[^1].GetProperty("errorType").GetString());

        clock = SessionMarkerSaveTrigger.Settle;
        var broken = Trigger(throwOnSchedule: true);
        Assert.True(broken.Step());
        Assert.Equal(new[] { "saveFailed", "saveRequested", "saveFailed" }, Phases());
        Assert.Equal("IOException", Events()[^1].GetProperty("errorType").GetString());
    }

    [Fact]
    public void OnlyAnInitializedSavingLaunchStartsTheSave()
    {
        // No opt-in, or a loading launch (no SaveName): nothing at all.
        var component = new SessionMarkerComponent { AssignedSession = new Session() };
        component.MarkReadyForSimulation();
        SessionMarkerRuntime.SetForContract(Config(saveName: null));
        component.MarkReadyForSimulation();
        Assert.False(SessionMarkerRuntime.SaveStarted);
        Assert.Empty(Events());

        // Saving launch whose component never initialized: fail visibly, never save.
        SessionMarkerRuntime.SetForContract(Config());
        new SessionMarkerComponent { AssignedSession = new Session() }.MarkReadyForSimulation();
        Assert.False(SessionMarkerRuntime.SaveStarted);
        Assert.Equal("SessionMarkerNotInitialized", Events()[^1].GetProperty("errorType").GetString());

        var ready = new SessionMarkerComponent { AssignedSession = new Session() };
        var init = typeof(SessionMarkerComponent).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Single(m => m.GetCustomAttribute<InitAttribute>(false) is not null);
        init.Invoke(ready, [new SessionMarkerObjectBuilder()]);
        ready.MarkReadyForSimulation();
        Assert.True(SessionMarkerRuntime.SaveStarted);
        Assert.False(SessionMarkerRuntime.TryStartSave(SessionMarkerRuntime.Current!, new Session())); // once per process
        SessionMarkerRuntime.Deactivate();
        Assert.False(SessionMarkerRuntime.SaveStarted);
    }
}
