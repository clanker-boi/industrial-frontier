using System.Text.RegularExpressions;
using IndustrialFrontier.SE2.LedgerDriver;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>The isolation watch's verdict (LedgerIsolationWatch): it fails on one tick that would let a trade through while a
/// link is still there, and on any tick it cannot vouch for. The sampler itself needs the game; its source is checked.</summary>
public sealed class LedgerIsolationWatchTests
{
    private const double Tick = 1.0 / 60;

    private static IsolationSample Docked(int tick) => new(tick * Tick, Tick, "Unknown", "Paused", "ConnectedGrid", true, true, true);
    private static IsolationSample Free(int tick) => new(tick * Tick, Tick, "Isolated", "Ready", "None", false, true, false);

    /// <summary>A docked sample, the undock, the same tick again and then every tick to <paramref name="last"/>.</summary>
    private static LedgerIsolationWatch Undock(Func<int, IsolationSample?> after, int last = 601, bool hasLock = true, IsolationSample? before = null)
    {
        var watch = new LedgerIsolationWatch(hasLock);
        watch.Add(before ?? Docked(0));
        watch.Acted();
        for (var tick = 0; tick <= last; tick++)
            if (after(tick) is { } sample) watch.Add(sample);
        return watch;
    }

    [Fact]
    public void ACleanUndockPassesAndSaysWhenThePortOpened()
    {
        // The lock goes at once; the conveyor graph follows two ticks later, and the port stays closed until then.
        var watch = Undock(t => t < 2 ? Docked(t) with { Locked = false } : Free(t));
        Assert.Empty(watch.Problems());
        Assert.True(watch.LinkedBefore);
        Assert.Equal(2 * Tick, watch.FirstOpenSeconds!.Value, 6);
        var facts = watch.Facts(done: true);
        Assert.Equal("Pass", facts["verdict"]);
        Assert.Equal(3, ((Dictionary<string, object?>[])facts["transitions"]!).Length);
        Assert.Equal("Running", watch.Facts(done: false)["verdict"]);
    }

    [Theory]
    [InlineData("Isolated", "Paused")]
    [InlineData("Unknown", "Ready")]
    public void OneTickThatWouldAllowATradeWhileALinkIsLeftFails(string writers, string status)
    {
        // Each kind of link on its own: the connector lock, then the engine's graph.
        foreach (var (locked, graph) in new[] { (true, false), (false, true) })
        {
            var watch = Undock(t => t == 1 ? new(Tick, Tick, writers, status, "None", locked, true, graph) : Free(t));
            Assert.Equal(["unsafe"], watch.Problems());
            Assert.Equal(1, watch.UnsafeSamples);
            Assert.Single((Dictionary<string, object?>[])watch.Facts(done: true)["unsafe"]!);
        }
    }

    [Fact]
    public void ARemovedBlockCountsAsALinkOnlyWhenTheCrateWasLinkedToOne()
    {
        var linked = new IsolationSample(0, Tick, "Shared", "Paused", "Linked", null, true, true);
        var early = Undock(t => Free(t) with { Locked = null, LinkBlock = t < 1 }, hasLock: false, before: linked);
        Assert.Equal(["unsafe"], early.Problems());
        var clean = Undock(t => Free(t) with { Locked = null, LinkBlock = false }, hasLock: false, before: linked);
        Assert.Empty(clean.Problems());
        // A connector off the crate's conveyors stays on the grid after the undock and is no link.
        Assert.Empty(Undock(t => Free(t)).Problems());
    }

    [Fact]
    public void AnUnreadLinkAMissedTickOrAShortWatchFails()
    {
        Assert.Equal(["unverified"], Undock(t => t == 3 ? Free(t) with { GraphLink = null } : Free(t)).Problems());
        Assert.Equal(["unverified"], Undock(t => t == 3 ? Free(t) with { Locked = null } : Free(t)).Problems());
        Assert.Equal(["missedTicks"], Undock(t => t == 5 ? null : Free(t)).Problems());
        Assert.Equal(["incomplete"], Undock(t => Free(t), last: 300).Problems());
        Assert.Contains("incomplete", new LedgerIsolationWatch(true).Problems());
        // A closed port with an unread link is safe: nothing could be traded.
        Assert.Empty(Undock(t => t == 3 ? Docked(t) with { GraphLink = null } : Free(t)).Problems());
    }

    [Fact]
    public void TheSamplerWritesNothingAndIsDevOnly()
    {
        var driver = Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.LedgerDriver");
        var sampler = File.ReadAllText(Path.Combine(driver, "LedgerIsolationSampler.Dev.cs"));
        Assert.DoesNotMatch(new Regex(@"LedgerSpikeNative|DevCharacterPlacement|HarmonyLib|System\.Reflection|RequestConnect|RequestDisconnect|TryConnect|TryDisconnect|RemoveBlock|SpawnBlocks|ExchangeHost|\.Submit"), sampler);
        // It re-queues only through the engine's update queue: a scene continuation that re-queued itself would never drain.
        Assert.Single(Regex.Matches(sampler, @"MoveToDCS\(\)"));
        Assert.Matches(new Regex(@"UpdateQueue\.Enqueue\(\(\) =>\s*\{\s*if \(done\) return;\s*try \{ server\.Scene\.MoveToDCS\(\)"), sampler);
        Assert.DoesNotContain("LedgerIsolation", File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.Plugin", "PluginSources.props")));
        var policy = File.ReadAllText(Path.Combine(Repo(), "scripts", "SE2.PlayerPackage.ps1"));
        var types = new Regex(Regex.Match(policy, @"\$script:IFForbiddenTypes = '([^']+)'").Groups[1].Value);
        foreach (var type in new[] { "LedgerIsolationWatch", "LedgerIsolationSampler", "IsolationSample" }) Assert.Matches(types, type);
    }

    private static string Repo()
    {
        var directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Plugin")))
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException();
        return directory;
    }
}
