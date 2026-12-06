using System.Text.Json;
using System.Text.RegularExpressions;
using IndustrialFrontier.SE2.LedgerDriver;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>R01 W1 spike window (docs/integration/R01-SPIKES.md): the driver's Spike field and its launch guard.</summary>
public sealed class LedgerSpikeGuardTests
{
    private static readonly string Report = Path.Combine(Path.GetTempPath(), "if-spike", "ledger-observations.jsonl");

    [Fact]
    public void SpikeRunsAloneOnlyInAFreshFixtureWorldOrItsOwnRunSave()
    {
        var run = Guid.NewGuid();
        var own = "-start:IF-R00-" + run.ToString("N");
        string[] Args(string start, params string[] extra) => ["-allowMultiple", "-hiddenWindow", start, .. extra];
        bool Valid(string[] args, string? spike, int steps = 0, bool fill = false, bool initialize = false, string? plant = null,
            string? panel = null, string? ui = null, bool perf = false, bool fixture = false, string? declare = null) =>
            LedgerDriverConfig.IsValidSpike(args, spike, run, steps, fill, initialize, plant, panel, ui, perf, fixture, declare);

        var fresh = Args(LedgerDriverConfig.FixtureContentStart);
        Assert.True(Valid(fresh, null));
        Assert.True(Valid(fresh, LedgerDriverConfig.SpikeSurvey));
        Assert.True(Valid(Args(own), LedgerDriverConfig.SpikeVerify));
        // Survey writes, so it never runs on a save; Verify only reads its own run's save.
        Assert.False(Valid(Args(own), LedgerDriverConfig.SpikeSurvey));
        Assert.False(Valid(fresh, LedgerDriverConfig.SpikeVerify));
        Assert.False(Valid(Args("-start:IF-R00-" + Guid.NewGuid().ToString("N")), LedgerDriverConfig.SpikeVerify));
        Assert.False(Valid(Args("-startContent:EmptyWorld"), LedgerDriverConfig.SpikeSurvey));
        Assert.False(Valid(Args("-startContent:ClassicSurvival"), LedgerDriverConfig.SpikeSurvey));
        Assert.False(Valid(["-hiddenWindow"], LedgerDriverConfig.SpikeSurvey));
        Assert.False(Valid(Args(LedgerDriverConfig.FixtureContentStart, own), LedgerDriverConfig.SpikeSurvey));
        Assert.False(Valid(fresh, "survey"));
        Assert.False(Valid(fresh, "Exercise"));
        Assert.False(Valid(Args(LedgerDriverConfig.FixtureContentStart, "-enableMultiplayer"), LedgerDriverConfig.SpikeSurvey));
        Assert.False(Valid(Args(LedgerDriverConfig.FixtureContentStart, "-ENABLEMULTIPLAYER"), LedgerDriverConfig.SpikeSurvey));
        // Nothing else runs beside a spike.
        Assert.False(Valid(fresh, LedgerDriverConfig.SpikeSurvey, steps: 1));
        Assert.False(Valid(fresh, LedgerDriverConfig.SpikeSurvey, fill: true));
        Assert.False(Valid(fresh, LedgerDriverConfig.SpikeSurvey, initialize: true));
        Assert.False(Valid(fresh, LedgerDriverConfig.SpikeSurvey, plant: "Oversize"));
        Assert.False(Valid(fresh, LedgerDriverConfig.SpikeSurvey, panel: "Absent"));
        Assert.False(Valid(fresh, LedgerDriverConfig.SpikeSurvey, ui: "Probe"));
        Assert.False(Valid(fresh, LedgerDriverConfig.SpikeSurvey, perf: true));
        Assert.False(Valid(fresh, LedgerDriverConfig.SpikeSurvey, fixture: true));
        Assert.False(Valid(fresh, LedgerDriverConfig.SpikeSurvey, declare: "Probe"));
    }

    [Fact]
    public void AnchorSpikeFollowsTheSurveyAndVerifyRules()
    {
        var run = Guid.NewGuid();
        var own = "-start:IF-R00-" + run.ToString("N");
        bool Valid(string start, string spike, int steps = 0) =>
            LedgerDriverConfig.IsValidSpike(["-hiddenWindow", start], spike, run, steps, false, false, null, null, null, false, false, null);
        Assert.True(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeAnchorSurvey));
        Assert.True(Valid(own, LedgerDriverConfig.SpikeAnchorVerify));
        Assert.False(Valid(own, LedgerDriverConfig.SpikeAnchorSurvey));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeAnchorVerify));
        Assert.False(Valid("-startContent:EmptyWorld", LedgerDriverConfig.SpikeAnchorSurvey));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeAnchorSurvey, steps: 1));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, "anchorSurvey"));
        Assert.True(LedgerDriverConfig.IsAnchorSpike(LedgerDriverConfig.SpikeAnchorVerify));
        Assert.False(LedgerDriverConfig.IsAnchorSpike(LedgerDriverConfig.SpikeSurvey));
    }

    [Fact]
    public void AnchorProbeOnlySpawnsAndNeverChangesTheWorldSupportOverride()
    {
        var driver = Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.LedgerDriver");
        var probe = File.ReadAllText(Path.Combine(driver, "LedgerAnchorProbe.Dev.cs"));
        Assert.DoesNotMatch(new Regex(@"HarmonyLib|System\.Reflection|BindingFlags|GetField\(|GetMethod\(|Activator\.|SaveGame|Steam|HttpClient|Socket"), probe);
        // The world-wide support override is read, never written; no motion override, no direct builder or grafting
        // here (the one attach goes through LedgerSpikeNative.AttachPort), and no inventory change.
        Assert.DoesNotMatch(new Regex(@"GridsNeedSupport\s*=[^=>]|SetGridMotion\(|AddBlockToGrid\(|new GridBuilder\(|TryAdd\w*\(|TryRemove\w*\(|Transfer\w*\(|ModifyCredits"), probe);
        Assert.Equal(["LedgerSpikeNative.AttachPort(", "LedgerSpikeNative.SpawnOrientedPort("],
            Regex.Matches(probe, @"LedgerSpikeNative\.\w+\(").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray());
        // Every write sits in Spawn, and Spawn runs only in Survey.
        var spawn = probe[probe.IndexOf("private void Spawn(", StringComparison.Ordinal)..probe.IndexOf("private void Sample(", StringComparison.Ordinal)];
        Assert.Equal(Regex.Matches(probe, @"LedgerSpikeNative\.").Count, Regex.Matches(spawn, @"LedgerSpikeNative\.").Count);
        Assert.Matches(new Regex(@"if \(Survey\) Step\(""spawn"""), probe);
        Assert.Single(Regex.Matches(probe, @"Step\(""spawn"""));
        // Timing: the sample window (2 s ticks) covers the engine's worst-case one-shot anchor test plus the margin.
        var worst = Regex.Match(probe, @"AnchorTestWorstSeconds = (\d+) \+ (\d+) \+ (\d+);");
        var margin = Regex.Match(probe, @"AnchorTestMarginSeconds = (\d+);");
        var window = Regex.Match(probe, @"WindowTicks = (\d+);");
        Assert.True(worst.Success && margin.Success && window.Success);
        var worstSeconds = int.Parse(worst.Groups[1].Value) + int.Parse(worst.Groups[2].Value) + int.Parse(worst.Groups[3].Value);
        Assert.Equal(39, worstSeconds);
        Assert.True(2 * int.Parse(window.Groups[1].Value) >= worstSeconds + int.Parse(margin.Groups[1].Value));
        // AddBlockToGrid does not check overlap (an overlapping add crashed the server thread), so the attach cell keeps
        // the whole block beyond the station's highest X cell, and a read-only check of every station block skips B on
        // any shared cell before the one AttachPort call.
        Assert.Single(Regex.Matches(probe, @"new Vector3I\(before\.OwnMaxX \+ 1 - lo\.X, before\.FrontMinY - lo\.Y, before\.FrontMinZ - lo\.Z\)"));
        var guard = probe.IndexOf("var blocker = FirstOverlap(target, boxMin, boxMax);", StringComparison.Ordinal);
        var skip = probe.IndexOf("attach[\"skipped\"] = \"B skipped: overlap\";", StringComparison.Ordinal);
        var call = probe.IndexOf("LedgerSpikeNative.AttachPort(", StringComparison.Ordinal);
        Assert.True(guard > 0 && skip > guard && call > skip);
        Assert.Single(Regex.Matches(probe, @"LedgerSpikeNative\.AttachPort\("));
        Assert.Contains("if (before.OursFound)", probe, StringComparison.Ordinal);
        // AddBlockToGrid appears only in the native wrapper.
        var native = File.ReadAllText(Path.Combine(driver, "LedgerSpikeNative.Dev.cs"));
        Assert.Single(Regex.Matches(native, @"GridBuilder\.AddBlockToGrid\("));
    }

    [Fact]
    public void SpikeFieldParsesStrictly()
    {
        var run = Guid.NewGuid();
        var parsed = LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Spike\":\"Survey\"}}", Report);
        Assert.Equal(LedgerDriverConfig.SpikeSurvey, parsed!.Spike);
        Assert.Null(LedgerDriverConfig.ParseForContract($"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false}}", Report)!.Spike);
        Assert.ThrowsAny<JsonException>(() => LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Spike\":\"Survey\",\"Spawn\":true}}", Report));
    }

    [Fact]
    public void SpikeProbeIsRetailOnlyAndWritesOnlyThroughItsAdapter()
    {
        var root = Repo();
        var driver = Path.Combine(root, "src", "IndustrialFrontier.SE2.LedgerDriver");
        var probe = File.ReadAllText(Path.Combine(driver, "LedgerSpikeProbe.Dev.cs"));
        var native = File.ReadAllText(Path.Combine(driver, "LedgerSpikeNative.Dev.cs"));
        var forbidden = new Regex(@"HarmonyLib|System\.Reflection|BindingFlags|GetField\(|GetMethod\(|Activator\.|SaveGame|Steam|HttpClient|Socket");
        Assert.DoesNotMatch(forbidden, probe);
        Assert.DoesNotMatch(forbidden, native);
        // Survey-only writes: every adapter call in the probe sits behind the Survey mode.
        Assert.Contains("LedgerSpikeNative.Credit(", probe);
        Assert.Matches(new Regex(@"if \(Survey\)\s*\{\s*LedgerSpikeNative\.Credit\("), probe);
        Assert.Matches(new Regex(@"if \(Survey\)\s*\{\s*Step\(""S2"", \(\) => RunS2\(crateInventory\)\);\s*Step\(""S8"", \(\) => RunS8Spawn\(character\)\);"), probe);
        Assert.Matches(new Regex(@"if \(Survey && since == 2\) Step\(""S8"", RunS8Inspect\);"), probe);
        // The contract tests never compile the retail spike sources; they only see the factory seam.
        var tests = File.ReadAllText(Path.Combine(root, "tests", "IndustrialFrontier.SE2.ContractTests", "IndustrialFrontier.SE2.ContractTests.csproj"));
        Assert.DoesNotContain("LedgerSpike", tests);
        Assert.Null(LedgerSpikeProbes.Create(LedgerDriverConfig.ForContract(Report, 0, spike: LedgerDriverConfig.SpikeSurvey), null, () => { }));
    }

    private static string Repo()
    {
        var directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Plugin")))
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException();
        return directory;
    }
}
