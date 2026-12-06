using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2.LedgerDriver;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Game.RuntimeSystems.GameSessions;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Services.GameSessions;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// R01 N2a: the retail economy tick host, its 2 s timer source and the ledger component's driver lifecycle, compiled
/// from the production sources against original doubles. Proves project logic only: not that the retail scene runs
/// MoveToDCS continuations on the server scene thread or that FrameTime survives a reload (spike S3 and the hidden
/// EconomyTick lifecycle case do).
/// </summary>
[Collection("Isolated ledger runtime")]
public sealed class EconomyTickHostTests : IDisposable
{
    private readonly VRageCore engine = new();

    public EconomyTickHostTests()
    {
        Singleton<VRageCore>.Instance = engine;
        VRageCore.HasValue = true;
    }

    public void Dispose()
    {
        LedgerSessionComponent.ContractPeriodicSource = null;
        VRageCore.HasValue = false;
        LedgerRuntime.Disable();
    }

    private sealed class FakeGameTime : IGameTime
    {
        public DateTime CurrentGameTime => DateTime.UnixEpoch + FrameTime;
        public TimeSpan DeltaTime => TimeSpan.FromMilliseconds(16);
        public TimeSpan FrameTime { get; set; }
    }

    private sealed class FakePeriodic : IEconomyPeriodicSource
    {
        public Action? Callback { get; private set; }
        public int Subscriptions { get; private set; }
        public int Disposed { get; private set; }

        public IDisposable Subscribe(Action callback)
        {
            Subscriptions++;
            Callback = callback;
            return new Subscription(this);
        }

        private sealed class Subscription(FakePeriodic owner) : IDisposable
        {
            public void Dispose()
            {
                owner.Disposed++;
                owner.Callback = null;
            }
        }
    }

    private sealed class FixtureClientProvider : IInProcessClientProvider
    {
        public ClientId LocalClientId => new(1);
    }

    private static (Session Server, FakeGameTime Time) Server(long frameMs = 688_814_122)
    {
        var server = new Session();
        var time = new FakeGameTime { FrameTime = TimeSpan.FromMilliseconds(frameMs) };
        server.SetService<IGameTime>(time);
        return (server, time);
    }

    private static string Repo()
    {
        var directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Plugin")))
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException();
        return directory;
    }

    private static string PluginSource(string file) =>
        File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.Plugin", file));

    // ---------- EconomyTickHost ----------

    [Fact]
    public void HostIsServerSceneOnlyOnTheSceneThreadOfALiveSession()
    {
        var (server, _) = Server();
        var host = new EconomyTickHost(server);
        Assert.False(host.IsServerScene);
        Assert.False(host.TryReadElapsedSimulationMilliseconds(out var off));
        Assert.Equal(0, off);

        bool? onScene = null, unloading = null;
        long read = -1;
        server.Scene.MoveToDCS().OnCompleted(() =>
        {
            onScene = host.IsServerScene;
            host.TryReadElapsedSimulationMilliseconds(out read);
        });
        server.Scene.Pump();
        Assert.True(onScene);
        Assert.Equal(688_814_122, read);

        server.IsUnloading = true;
        server.Scene.MoveToDCS().OnCompleted(() => unloading = host.IsServerScene || host.TryReadElapsedSimulationMilliseconds(out _));
        server.Scene.Pump();
        Assert.False(unloading);
    }

    [Fact]
    public void HostHasNoClockWithoutGameTimeOrWithANegativeFrameTime()
    {
        var bare = new Session();
        var host = new EconomyTickHost(bare);
        bool? read = null;
        bare.Scene.MoveToDCS().OnCompleted(() => read = host.TryReadElapsedSimulationMilliseconds(out _));
        bare.Scene.Pump();
        Assert.False(read);

        var (server, time) = Server();
        time.FrameTime = TimeSpan.FromMilliseconds(-1);
        var negative = new EconomyTickHost(server);
        server.Scene.MoveToDCS().OnCompleted(() => read = negative.TryReadElapsedSimulationMilliseconds(out _));
        server.Scene.Pump();
        Assert.False(read);
    }

    [Fact]
    public void HostPostsThroughTheEngineQueueAndRunsWorkOnlyOnTheServerScene()
    {
        var (server, _) = Server();
        var host = new EconomyTickHost(server);
        var runs = 0;
        var sawScene = false;

        VRageCore.HasValue = false;
        Assert.False(host.TryPostToServerScene(() => runs++));
        VRageCore.HasValue = true;

        Assert.True(host.TryPostToServerScene(() => { runs++; sawScene = host.IsServerScene; }));
        Assert.Equal(0, runs);
        Assert.Equal(1, engine.UpdateQueue.Count);
        engine.UpdateQueue.Drain();
        Assert.Equal(0, runs);
        Assert.Equal(1, server.Scene.Pending);
        // A continuation run off the scene thread must not run the work.
        server.Scene.PumpUnsynchronized();
        Assert.Equal(0, runs);

        Assert.True(host.TryPostToServerScene(() => { runs++; sawScene = host.IsServerScene; }));
        engine.UpdateQueue.Drain();
        server.Scene.Pump();
        Assert.Equal(1, runs);
        Assert.True(sawScene);

        // Unloading: refused up front, and work already queued is dropped.
        Assert.True(host.TryPostToServerScene(() => runs++));
        engine.UpdateQueue.Drain();
        server.IsUnloading = true;
        server.Scene.Pump();
        Assert.False(host.TryPostToServerScene(() => runs++));
        Assert.Equal(1, runs);

        // An engine queue fault is a refusal, never an exception into the caller.
        server.IsUnloading = false;
        engine.UpdateQueue.FailNextEnqueue = true;
        Assert.False(host.TryPostToServerScene(() => runs++));
    }

    // ---------- TimerPeriodicSource ----------

    private static TimerPeriodicSource.Subscription Subscribe(Session server, Action callback) =>
        Assert.IsType<TimerPeriodicSource.Subscription>(new TimerPeriodicSource(server, Timeout.InfiniteTimeSpan).Subscribe(callback));

    [Fact]
    public void TimerSourceRunsTheCallbackOnlyOnTheServerSceneOneAtATime()
    {
        var (server, _) = Server();
        var runs = 0;
        var onScene = false;
        using var subscription = Subscribe(server, () => { runs++; onScene = server.Scene.IsCurrentThreadDCS(); });

        Assert.True(subscription.QueueOnce());
        Assert.False(subscription.QueueOnce()); // single flight: one continuation pending
        Assert.Equal(1, engine.UpdateQueue.Count);
        Assert.Equal(0, runs); // the timer thread never runs the callback
        engine.UpdateQueue.Drain();
        Assert.Equal(0, runs); // nor does the engine queue
        server.Scene.Pump();
        Assert.Equal(1, runs);
        Assert.True(onScene);

        // Off the scene thread the continuation completes without the callback, and frees the slot.
        Assert.True(subscription.QueueOnce());
        engine.UpdateQueue.Drain();
        server.Scene.PumpUnsynchronized();
        Assert.Equal(1, runs);
        Assert.True(subscription.QueueOnce());
        engine.UpdateQueue.Drain();
        server.Scene.Pump();
        Assert.Equal(2, runs);
    }

    [Fact]
    public void TimerSourceStopsAtDisposeAndAtUnload()
    {
        var (server, _) = Server();
        var runs = 0;
        var subscription = Subscribe(server, () => runs++);

        Assert.True(subscription.QueueOnce());
        engine.UpdateQueue.Drain();
        subscription.Dispose();
        subscription.Dispose(); // idempotent
        Assert.True(subscription.Disposed);
        server.Scene.Pump(); // already queued: does nothing after Dispose
        Assert.Equal(0, runs);
        Assert.False(subscription.QueueOnce());
        Assert.Equal(0, engine.UpdateQueue.Count);

        var second = Subscribe(server, () => runs++);
        Assert.True(second.QueueOnce());
        server.IsUnloading = true;
        engine.UpdateQueue.Drain(); // the engine-queue hop sees the unload and never reaches the scene
        Assert.Equal(0, server.Scene.Pending);
        Assert.False(second.QueueOnce());
        server.IsUnloading = false;
        Assert.True(second.QueueOnce()); // the dropped hop freed the slot
        engine.UpdateQueue.Drain();
        server.IsUnloading = true;
        server.Scene.Pump();
        Assert.Equal(0, runs);
        second.Dispose();
    }

    [Fact]
    public void TimerSourceReclaimsAContinuationTheEngineNeverRan()
    {
        var (server, _) = Server();
        var runs = 0;
        using var subscription = Subscribe(server, () => runs++);
        var stuck = (long)TimerPeriodicSource.Subscription.StuckAfter.TotalMilliseconds;
        Assert.True(subscription.QueueOnce(1_000));
        engine.UpdateQueue.Drain();
        // The scene drops the continuation (never pumps it). Within the window the slot stays taken.
        Assert.False(subscription.QueueOnce(1_000 + stuck - 1));
        Assert.Equal(0, engine.UpdateQueue.Count);
        // Past it, the next timer tick queues again instead of stalling the economy until reload.
        Assert.True(subscription.QueueOnce(1_000 + stuck));
        Assert.Equal(1, engine.UpdateQueue.Count);
        Assert.False(subscription.QueueOnce(1_000 + stuck + 2_000));
        engine.UpdateQueue.Drain();
        server.Scene.Pump(); // both continuations run on the scene; the driver gate makes the extra one harmless
        Assert.Equal(2, runs);
        Assert.True(subscription.QueueOnce(1_000 + stuck + 4_000));
    }

    [Fact]
    public void TimerSourceContainsEngineAndCallbackFaults()
    {
        var (server, _) = Server();
        using var subscription = Subscribe(server, () => throw new InvalidOperationException("callback"));
        engine.UpdateQueue.FailNextEnqueue = true;
        Assert.False(subscription.QueueOnce());
        Assert.True(subscription.QueueOnce()); // the failed enqueue freed the slot
        engine.UpdateQueue.Drain();
        server.Scene.Pump(); // a throwing callback stays inside the continuation
        Assert.True(subscription.QueueOnce());

        VRageCore.HasValue = false;
        engine.UpdateQueue.Drain();
        server.Scene.Pump();
        Assert.False(subscription.QueueOnce());
        VRageCore.HasValue = true;
        Assert.True(subscription.QueueOnce());
    }

    [Fact]
    public void TimerCallbackNeverTouchesTheLedgerOffTheServerScene()
    {
        // Source contract: the timer thread only enqueues; the engine queue only hops to the scene; the callback (the
        // driver, the only ledger path) is invoked exactly once in the source, behind IsCurrentThreadDCS().
        var source = PluginSource("EconomyTickHost.cs");
        var timer = source[source.IndexOf("internal sealed class TimerPeriodicSource", StringComparison.Ordinal)..];
        Assert.Contains("timer = new Timer(_ => QueueOnce(), null, interval, interval);", timer);
        Assert.Single(Regex.Matches(timer, @"\bcallback\(\)"));
        Assert.Matches(new Regex(@"if \(!Disposed && !server\.IsUnloading && server\.Scene\.IsCurrentThreadDCS\(\)\) callback\(\);"), timer);
        string Body(string name)
        {
            var start = timer.IndexOf(name, StringComparison.Ordinal);
            var end = timer.IndexOf("\n        }", start, StringComparison.Ordinal);
            return timer[start..end];
        }
        foreach (var offScene in new[] { Body("internal bool QueueOnce()"), Body("private void OnEngineQueue()") })
        {
            Assert.DoesNotMatch(new Regex(@"callback|Ledger(?!Runtime\.Report\()|state\b|TryGet|IGameTime|FrameTime|Economy(?!TickHost\.Report| tick continuation)"), offScene);
        }
        // The host runs posted work behind the same check.
        Assert.Single(Regex.Matches(source, @"\bwork\(\)"));
        Assert.Contains("if (!server.IsUnloading && server.Scene.IsCurrentThreadDCS()) work();", source);
        // FrameTime is read only behind IsServerScene.
        Assert.Contains("if (!IsServerScene || server.TryGet<IGameTime>() is not { } time) return false;", source);
        Assert.Single(Regex.Matches(source, @"TryGet<IGameTime>"));
    }

    // ---------- LedgerSessionComponent lifecycle ----------

    private static void Invoke<TAttribute>(LedgerSessionComponent component, IndustrialFrontierLedgerObjectBuilder? ob)
        where TAttribute : Attribute
    {
        var method = typeof(LedgerSessionComponent).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Single(m => m.GetCustomAttribute<TAttribute>(false) is not null);
        try { method.Invoke(component, [ob]); }
        catch (TargetInvocationException ex) when (ex.InnerException is not null) { throw ex.InnerException; }
    }

    private static LedgerSessionComponent Component(Session server, string? payload)
    {
        server.SetService<IHostedGameSessionProvider>(new GameSessionHostComponent());
        server.SetService<IInProcessClientProvider>(new FixtureClientProvider());
        var component = new LedgerSessionComponent { AssignedSession = server };
        Invoke<InitAttribute>(component, new IndustrialFrontierLedgerObjectBuilder { Payload = payload });
        return component;
    }

    private static string ExchangePayload() => LedgerDriverPlants.Build(LedgerDriverPlants.Exchange, Guid.NewGuid());

    [Fact]
    public void SessionLoadStartsOneDriverAndUnloadStopsItIdempotently()
    {
        var periodic = new FakePeriodic();
        LedgerSessionComponent.ContractPeriodicSource = _ => periodic;
        var (server, _) = Server();
        var component = Component(server, ExchangePayload());
        Assert.Null(component.EconomyDriver); // not before the session is loaded

        component.MarkReadyForSimulation();
        var driver = Assert.IsType<PeriodicEconomyTickDriver>(component.EconomyDriver);
        Assert.NotNull(component.EconomyScheduler);
        Assert.Equal(1, periodic.Subscriptions);
        component.MarkReadyForSimulation(); // repeated load: same driver, no second subscription
        Assert.Same(driver, component.EconomyDriver);
        Assert.Equal(1, periodic.Subscriptions);

        component.Wake(); // any thread, no ledger access
        component.BeforeUnload();
        Assert.Null(component.EconomyDriver);
        Assert.Null(component.LastEconomyTick);
        Assert.Equal(1, periodic.Disposed);
        component.BeforeUnload(); // idempotent
        driver.Stop();
        Assert.Equal(1, periodic.Disposed);
        Assert.Null(driver.OnCallback());
        component.Wake(); // after unload: a no-op
        Assert.Equal(1, periodic.Subscriptions);
    }

    [Fact]
    public void RuntimeWakeReachesOnlyTheLiveSessionAndTheUntestedBuildOptInWakesIt()
    {
        LedgerSessionComponent.ContractPeriodicSource = _ => new FakePeriodic();
        var (server, _) = Server();
        var component = Component(server, ExchangePayload());
        component.MarkReadyForSimulation();
        LedgerRuntime.WakeEconomy();
        LedgerRuntime.AllowUntestedBuild = true;
        LedgerRuntime.AllowUntestedBuild = false;
        component.BeforeUnload();
        LedgerRuntime.WakeEconomy(); // no live session: a no-op
        var source = PluginSource("LedgerSessionComponent.cs");
        Assert.Matches(new Regex(@"if \(value && !was\) WakeEconomy\(\);"), source);
    }

    [Fact]
    public void EachSessionBuildsItsOwnScheduler()
    {
        LedgerSessionComponent.ContractPeriodicSource = _ => new FakePeriodic();
        var first = Component(Server().Server, ExchangePayload());
        first.MarkReadyForSimulation();
        first.BeforeUnload();
        var reload = Component(Server().Server, ExchangePayload());
        reload.MarkReadyForSimulation();
        Assert.NotNull(reload.EconomyScheduler);
        Assert.NotSame(first.EconomyScheduler, reload.EconomyScheduler);
        reload.BeforeUnload();
        // No static or shared scheduler: the only construction site is the per-session StartEconomy.
        var source = PluginSource("LedgerSessionComponent.cs");
        Assert.Single(Regex.Matches(source, @"new EconomyScheduler\("));
        Assert.DoesNotMatch(new Regex(@"static[^\n;]*(EconomyScheduler|PeriodicEconomyTickDriver)"), source);
    }

    [Fact]
    public void ANeverEnabledWorldCreatesNoDriverAndTouchesNoLedger()
    {
        // Default off: the indexer declares no component, so nothing below can run.
        LedgerRuntime.Disable();
        var builder = new SessionBuilder { IsServer = true };
        new LedgerSessionIndexer().ConfigureSession(builder);
        Assert.Empty(builder.SessionComponents.Types);

        // A component whose Init failed has no ledger state and never starts a driver.
        var subscribed = 0;
        LedgerSessionComponent.ContractPeriodicSource = _ => { subscribed++; return new FakePeriodic(); };
        var orphan = new LedgerSessionComponent { AssignedSession = Server().Server };
        orphan.MarkReadyForSimulation();
        orphan.BeforeUnload();
        Assert.Null(orphan.EconomyDriver);
        Assert.Equal(0, subscribed);

        // No Session: no driver either.
        var detached = Component(Server().Server, ExchangePayload());
        detached.AssignedSession = null;
        detached.MarkReadyForSimulation();
        Assert.Null(detached.EconomyDriver);
        Assert.Equal(0, subscribed);

        // Only LedgerSessionComponent builds the tick: no other plugin source constructs it.
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.Plugin"), "*.cs"))
        {
            var text = File.ReadAllText(file);
            var name = Path.GetFileName(file);
            if (name is "LedgerSessionComponent.cs") continue;
            Assert.DoesNotContain("new PeriodicEconomyTickDriver(", text);
            Assert.DoesNotContain("new EconomyScheduler(", text);
            if (name is not "EconomyTickHost.cs") Assert.DoesNotContain("new TimerPeriodicSource(", text);
        }
    }

    [Fact]
    public void AWorldWithoutAnExchangeRunsTheDriverButNeverWrites()
    {
        var periodic = new FakePeriodic();
        LedgerSessionComponent.ContractPeriodicSource = _ => periodic;
        var (server, time) = Server();
        var component = Component(server, null); // no saved entry: Inactive, no Exchange
        component.MarkReadyForSimulation();
        var before = component.ReadyState!.Capture();
        for (var i = 0; i < 3; i++)
        {
            time.FrameTime += TimeSpan.FromMinutes(1);
            server.Scene.MoveToDCS().OnCompleted(() => periodic.Callback!());
            server.Scene.Pump();
        }
        var after = component.ReadyState!.Capture();
        Assert.Equal(before.Revision, after.Revision);
        Assert.NotEqual(EconomyTickOutcome.Advanced, component.LastEconomyTick?.Outcome);
        component.BeforeUnload();
    }

    // ---------- CommandsPaused, through the real host and timer source ----------

    [Fact]
    public void NoTickWhileCommandsArePausedAndTheOptInWakeResumesIt()
    {
        var paused = true;
        var (server, time) = Server(1_000_000);
        var state = new LedgerSessionState(true, WorldLedgerCodec.MaxPayloadBytes, LedgerAuthorityEnvironment.SinglePlayer)
        {
            CommandsPaused = () => paused
        };
        state.Init(ExchangePayload());
        state.MarkReady();
        var host = new EconomyTickHost(server);
        // Wall time tracks FrameTime 1:1 (real-time play) so the plausibility guard stays quiet.
        var scheduler = new EconomyScheduler(state, host, () => (long)time.FrameTime.TotalMilliseconds);
        var driver = new PeriodicEconomyTickDriver(scheduler, host);
        driver.Start(new TimerPeriodicSource(server, Timeout.InfiniteTimeSpan));
        var subscription = (TimerPeriodicSource.Subscription)typeof(PeriodicEconomyTickDriver)
            .GetField("subscription", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(driver)!;

        void Second(long ms)
        {
            time.FrameTime += TimeSpan.FromMilliseconds(ms);
            Assert.True(subscription.QueueOnce());
            engine.UpdateQueue.Drain();
            server.Scene.Pump();
        }

        var startTick = state.Capture().Ledger!.State.Tick;
        var startRevision = state.Capture().Revision;
        for (var i = 0; i < 6; i++) Second(60_000);
        Assert.Equal(startTick, state.Capture().Ledger!.State.Tick);
        Assert.Equal(startRevision, state.Capture().Revision);
        Assert.Equal(LedgerCommandRefusal.UntestedGameBuild, driver.Last!.LedgerRefusal);

        paused = false;
        driver.Wake(); // what LedgerRuntime.AllowUntestedBuild = true does for the live session
        Second(2_000);
        Assert.Equal(EconomyTickOutcome.Advanced, driver.Last!.Outcome);
        var advanced = state.Capture().Ledger!.State.Tick;
        Assert.True(advanced > startTick);
        // A long pause never turns into more than the catch-up cap of consumption in one publish.
        Assert.True(driver.Last.TicksApplied <= EconomyClock.Default.MaxCatchUpTicks);
        // A continuation already queued when the driver stops does nothing, and no new one is queued.
        time.FrameTime += TimeSpan.FromMinutes(5);
        Assert.True(subscription.QueueOnce());
        engine.UpdateQueue.Drain();
        driver.Stop();
        driver.Stop();
        Assert.True(subscription.Disposed);
        server.Scene.Pump();
        Assert.False(subscription.QueueOnce());
        Assert.Equal(advanced, state.Capture().Ledger!.State.Tick);
    }

    [Fact]
    public void TheTwoSecondSourceRetriesAMissingClockOnEveryCallback()
    {
        // The driver's default no-clock retry (60 callbacks) assumes about 60 Hz; at 2 s per callback it would be 2 min.
        Assert.Equal(0, TimerPeriodicSource.NoClockRetryCallbacks);
        Assert.Contains("noClockRetryCallbacks: TimerPeriodicSource.NoClockRetryCallbacks", PluginSource("LedgerSessionComponent.cs"));

        var bare = new Session(); // no IGameTime: no clock
        var state = new LedgerSessionState(true, WorldLedgerCodec.MaxPayloadBytes, LedgerAuthorityEnvironment.SinglePlayer);
        state.Init(ExchangePayload());
        state.MarkReady();
        var host = new EconomyTickHost(bare);
        var driver = new PeriodicEconomyTickDriver(new EconomyScheduler(state, host), host,
            noClockRetryCallbacks: TimerPeriodicSource.NoClockRetryCallbacks);
        var periodic = new FakePeriodic();
        driver.Start(periodic);
        var results = new List<EconomyTickResult?>();
        for (var i = 0; i < 3; i++)
        {
            bare.Scene.MoveToDCS().OnCompleted(() => results.Add(driver.OnCallback()));
            bare.Scene.Pump();
        }
        Assert.All(results, r => Assert.Equal(EconomyTickRefusal.ClockUnavailable, r?.Refusal));
        Assert.Equal(0, state.Capture().Revision);
        driver.Stop();

        Assert.Throws<ArgumentOutOfRangeException>(() => new PeriodicEconomyTickDriver(new EconomyScheduler(state, host), host, noClockRetryCallbacks: -1));
    }

    // ---------- the Dev EconomyTick case: driver config guard ----------

    [Fact]
    public void EconomyCaseRunsAloneInAFreshEmptyWorldOrItsOwnRunSave()
    {
        var run = Guid.NewGuid();
        var own = "IF-R00-" + run.ToString("N");
        string[] Args(string start, params string[] extra) => ["-allowMultiple", "-hiddenWindow", start, .. extra];
        bool Valid(string[] args, string? economy, string? save = null, string? plant = null, int steps = 0, bool fill = false,
            bool initialize = false, string? panel = null, string? ui = null, bool perf = false, bool fixture = false,
            string? declare = null, string? spike = null) =>
            LedgerDriverConfig.IsValidEconomy(args, economy, run, steps, fill, initialize, save, plant, panel, ui, perf, fixture, declare, spike);

        var fresh = Args("-startContent:EmptyWorld");
        var reload = Args("-start:" + own);
        Assert.True(Valid(fresh, null));
        Assert.True(Valid(fresh, LedgerDriverConfig.EconomyFresh, own, LedgerDriverPlants.Exchange));
        Assert.True(Valid(reload, LedgerDriverConfig.EconomyReload));
        // The Exchange plant exists only for the Fresh case.
        Assert.False(Valid(fresh, null, plant: LedgerDriverPlants.Exchange));
        Assert.False(Valid(fresh, LedgerDriverConfig.EconomyFresh, own));
        Assert.False(Valid(fresh, LedgerDriverConfig.EconomyFresh, null, LedgerDriverPlants.Exchange));
        Assert.False(Valid(fresh, LedgerDriverConfig.EconomyFresh, "IF-R00-" + Guid.NewGuid().ToString("N"), LedgerDriverPlants.Exchange));
        Assert.False(Valid(Args(LedgerDriverConfig.FixtureContentStart), LedgerDriverConfig.EconomyFresh, own, LedgerDriverPlants.Exchange));
        Assert.False(Valid(reload, LedgerDriverConfig.EconomyFresh, own, LedgerDriverPlants.Exchange));
        // Reload only loads its own run's save, never saves and never plants.
        Assert.False(Valid(fresh, LedgerDriverConfig.EconomyReload));
        Assert.False(Valid(Args("-start:IF-R00-" + Guid.NewGuid().ToString("N")), LedgerDriverConfig.EconomyReload));
        Assert.False(Valid(reload, LedgerDriverConfig.EconomyReload, own));
        Assert.False(Valid(reload, LedgerDriverConfig.EconomyReload, plant: LedgerDriverPlants.Exchange));
        Assert.False(Valid(Args("-start:" + own, "-startContent:EmptyWorld"), LedgerDriverConfig.EconomyReload));
        Assert.False(Valid(["-hiddenWindow"], LedgerDriverConfig.EconomyReload));
        Assert.False(Valid(reload, "reload"));
        Assert.False(Valid(Args("-start:" + own, "-EnableMultiplayer"), LedgerDriverConfig.EconomyReload));
        // Nothing else runs beside it.
        var f = LedgerDriverConfig.EconomyFresh;
        var x = LedgerDriverPlants.Exchange;
        Assert.False(Valid(fresh, f, own, x, steps: 1));
        Assert.False(Valid(fresh, f, own, x, fill: true));
        Assert.False(Valid(fresh, f, own, x, initialize: true));
        Assert.False(Valid(fresh, f, own, x, panel: "Absent"));
        Assert.False(Valid(fresh, f, own, x, ui: "Probe"));
        Assert.False(Valid(fresh, f, own, x, perf: true));
        Assert.False(Valid(fresh, f, own, x, fixture: true));
        Assert.False(Valid(fresh, f, own, x, declare: "Probe"));
        Assert.False(Valid(fresh, f, own, x, spike: LedgerDriverConfig.SpikeSurvey));
    }

    [Fact]
    public void EconomyFieldParsesStrictlyAndTheExchangePlantIsAValidActiveLedger()
    {
        var report = Path.Combine(Path.GetTempPath(), "if-economy", "ledger-observations.jsonl");
        var run = Guid.NewGuid();
        var parsed = LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Economy\":\"Reload\"}}", report);
        Assert.Equal(LedgerDriverConfig.EconomyReload, parsed!.Economy);
        Assert.Null(LedgerDriverConfig.ParseForContract($"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false}}", report)!.Economy);
        Assert.ThrowsAny<JsonException>(() => LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Economy\":\"Fresh\",\"Tick\":1}}", report));

        Assert.True(LedgerDriverPlants.IsKnown(LedgerDriverPlants.Exchange));
        var state = new LedgerSessionState(true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        state.Init(ExchangePayload());
        var snapshot = state.Capture();
        Assert.Equal(0, snapshot.Revision);
        Assert.NotNull(snapshot.Ledger!.Exchange);
        Assert.Equal(0, snapshot.Ledger.State.Tick);
        Assert.Equal(EconomyClock.Default, snapshot.Ledger.Exchange!.Clock);
    }

    [Fact]
    public void EconomyProbeIsRetailOnlyAndReadOnly()
    {
        var root = Repo();
        var probe = File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.LedgerDriver", "LedgerEconomyProbe.Dev.cs"));
        Assert.DoesNotMatch(new Regex(@"HarmonyLib|System\.Reflection|BindingFlags|Activator\.|Steam|HttpClient|Socket|Inventory|Credit|Submit|TryApply|AdvanceEconomy|\.Wake\(|TryTick|Spawn"), probe);
        Assert.Contains("server.Scene.MoveToDCS().OnCompleted(", probe);
        Assert.Contains("if (!server.Scene.IsCurrentThreadDCS()) { Finish(\"economyFailed\", \"NotOnServerSceneThread\"); return; }", probe);
        var tests = File.ReadAllText(Path.Combine(root, "tests", "IndustrialFrontier.SE2.ContractTests", "IndustrialFrontier.SE2.ContractTests.csproj"));
        Assert.DoesNotContain("LedgerEconomyProbe", tests);
        var report = Path.Combine(Path.GetTempPath(), "if-economy", "ledger-observations.jsonl");
        var state = new LedgerSessionState(true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        Assert.Null(LedgerEconomyProbes.Create(LedgerDriverConfig.ForContract(report, 0, economy: LedgerDriverConfig.EconomyReload), state, null, () => { }));
    }
}
