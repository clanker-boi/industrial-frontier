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
    public void SpawnSpikeFollowsTheSurveyAndVerifyRules()
    {
        var run = Guid.NewGuid();
        var own = "-start:IF-R00-" + run.ToString("N");
        bool Valid(string start, string spike, bool initialize = false) =>
            LedgerDriverConfig.IsValidSpike(["-hiddenWindow", start], spike, run, 0, false, initialize, null, null, null, false, false, null);
        Assert.True(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeSpawnSurvey));
        Assert.True(Valid(own, LedgerDriverConfig.SpikeSpawnVerify));
        Assert.False(Valid(own, LedgerDriverConfig.SpikeSpawnSurvey));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeSpawnVerify));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeSpawnSurvey, initialize: true));
        Assert.True(LedgerDriverConfig.IsValidSpikeSave(LedgerDriverConfig.SpikeSpawnSurvey, "IF-R00-x"));
        Assert.False(LedgerDriverConfig.IsValidSpikeSave(LedgerDriverConfig.SpikeSpawnVerify, "IF-R00-x"));
    }

    [Fact]
    public void SpawnProbeWritesOnlyInItsSurveyGuardedRegion()
    {
        var probe = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.LedgerDriver", "LedgerSpawnProbe.Dev.cs"));
        Assert.DoesNotMatch(new Regex(@"HarmonyLib|System\.Reflection|BindingFlags|GetField\(|GetMethod\(|Activator\.|SaveGame|Steam|HttpClient|Socket"), probe);
        Assert.DoesNotMatch(new Regex(@"GridsNeedSupport|SetGridMotion\(|AddBlockToGrid\(|new GridBuilder\(|ChangeBuildProgress|AddItem\w*\(|RemoveItem\w*\(|Transfer\w*\(|ModifyCredits"), probe);
        Assert.Equal(["LedgerSpikeNative.AttachPort(", "LedgerSpikeNative.Deposit(", "LedgerSpikeNative.Grind(", "LedgerSpikeNative.RemoveBlock(", "LedgerSpikeNative.SpawnBlocks("],
            Regex.Matches(probe, @"(?<!new )LedgerSpikeNative\.\w+\(").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray());
        var start = probe.IndexOf("// ---- SPAWN WRITES", StringComparison.Ordinal);
        var end = probe.IndexOf("// ---- END SPAWN WRITES", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        Assert.DoesNotContain("LedgerSpikeNative.", probe[..start] + probe[end..], StringComparison.Ordinal);
        // Each of the six writing members checks for the survey first.
        Assert.Equal(6, Regex.Matches(probe[start..end], @"if \(!Survey\b").Count);
        // 2 s ticks: the crates placed last still get the engine's worst-case anchor test plus the margin.
        int Value(string name) => Regex.Match(probe, name + @" = ([\d +]+);").Groups[1].Value.Split('+').Sum(int.Parse);
        Assert.True(2 * Value("WindowTicks") >= Value("AnchorTestWorstSeconds") + Value("AnchorTestMarginSeconds"));
        // The grinder's call lives in the native wrapper only.
        var native = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.LedgerDriver", "LedgerSpikeNative.Dev.cs"));
        Assert.Single(Regex.Matches(native, @"block\.ChangeBuildProgress\("));
    }

    [Fact]
    public void W1bSpikeFollowsTheSurveyAndVerifyRules()
    {
        var run = Guid.NewGuid();
        var own = "-start:IF-R00-" + run.ToString("N");
        bool Valid(string start, string spike, int steps = 0, bool fixture = false, string? declare = null, string? extra = null) =>
            LedgerDriverConfig.IsValidSpike(extra is null ? ["-hiddenWindow", start] : ["-hiddenWindow", start, extra], spike, run, steps, false, false,
                null, null, null, false, fixture, declare);
        Assert.True(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW1bSurvey));
        Assert.True(Valid(own, LedgerDriverConfig.SpikeW1bVerify));
        // The survey writes, so only a fresh fixture world; the verify only reads this run's own save.
        Assert.False(Valid(own, LedgerDriverConfig.SpikeW1bSurvey));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW1bVerify));
        Assert.False(Valid("-start:IF-R00-" + Guid.NewGuid().ToString("N"), LedgerDriverConfig.SpikeW1bVerify));
        Assert.False(Valid("-startContent:EmptyWorld", LedgerDriverConfig.SpikeW1bSurvey));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW1bSurvey, extra: "-enableMultiplayer"));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW1bSurvey, steps: 1));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW1bSurvey, fixture: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW1bSurvey, declare: "Withhold"));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, "w1bSurvey"));
        Assert.True(LedgerDriverConfig.IsSurveySpike(LedgerDriverConfig.SpikeW1bSurvey));
        Assert.False(LedgerDriverConfig.IsSurveySpike(LedgerDriverConfig.SpikeW1bVerify));
        Assert.True(LedgerDriverConfig.IsW1bSpike(LedgerDriverConfig.SpikeW1bVerify));
        Assert.False(LedgerDriverConfig.IsW1bSpike(LedgerDriverConfig.SpikeAnchorSurvey));
        Assert.False(LedgerDriverConfig.IsAnchorSpike(LedgerDriverConfig.SpikeW1bSurvey));
        var parsed = LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Spike\":\"W1bSurvey\"}}", Report);
        Assert.Equal(LedgerDriverConfig.SpikeW1bSurvey, parsed!.Spike);
        Assert.Null(LedgerSpikeProbes.Create(LedgerDriverConfig.ForContract(Report, 0, spike: LedgerDriverConfig.SpikeW1bSurvey), null, () => { }));
    }

    [Fact]
    public void W1bProbeWritesOnlyInSurveyThroughItsAdapters()
    {
        var driver = Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.LedgerDriver");
        var probe = File.ReadAllText(Path.Combine(driver, "LedgerW1bProbe.Dev.cs"));
        Assert.DoesNotMatch(new Regex(@"HarmonyLib|System\.Reflection|BindingFlags|GetField\(|GetMethod\(|Activator\.|SaveGame|Steam|HttpClient|Socket"), probe);
        // No direct engine write in the probe: grids, blocks, inventories, credits and transforms change only through the
        // two Dev adapters.
        Assert.DoesNotMatch(new Regex(@"GridsNeedSupport\s*=[^=>]|SetGridMotion\(|AddBlockToGrid\(|new GridBuilder\(|(?<!LedgerSpikeNative)\.RemoveBlock\(|AddItem\w*\(|RemoveItem\w*\(|TryAdd\w*\(|TryRemove\w*\(|Transfer\w*\(|ModifyCredits|\.Data\.Teleport\(|RequestConnect|RequestDisconnect|TrySetPilot"), probe);
        Assert.Equal(["LedgerSpikeNative.AttachPort(", "LedgerSpikeNative.Deposit(", "LedgerSpikeNative.RemoveBlock(", "LedgerSpikeNative.SpawnOrientedGrid(",
                "LedgerSpikeNative.SpawnOrientedPort(", "LedgerSpikeNative.Withdraw("],
            Regex.Matches(probe, @"LedgerSpikeNative\.\w+\(").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray());
        Assert.Single(Regex.Matches(probe, @"DevCharacterPlacement\.\w+\("));
        Assert.Contains("DevCharacterPlacement.Teleport(", probe, StringComparison.Ordinal);
        // Every write sits in the SURVEY WRITES region, every method there starts with the Survey guard, and the region is
        // entered only through SurveyTimeline, which runs only in Survey. Formatting-tolerant (ProbeSourceScan, #96).
        var start = probe.IndexOf("// ==== SURVEY WRITES", StringComparison.Ordinal);
        var end = probe.IndexOf("// ==== END SURVEY WRITES", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        var region = probe[start..end];
        foreach (Match write in Regex.Matches(probe, @"(LedgerSpikeNative|DevCharacterPlacement)\.\w+\("))
            Assert.InRange(write.Index, start, end);
        string[] writers = ["SurveyTimeline", "Op", "RecheckS2", "Spawn", "Baseline", "StackOps", "AddBlockN", "RemoveNamed", "Teleport"];
        ProbeSourceScan.AssertSurveyRegion(probe, writers, @"(0|since)", 2);
        // AddBlockToGrid does not check overlap (an overlapping add crashed the server thread in S8 follow-up 2): the one
        // attach runs only after a read-only overlap check of every block of the K grid finds the box free.
        var guard = region.IndexOf("var blocker = FirstOverlap(kGrid, boxMin, boxMax);", StringComparison.Ordinal);
        var skip = region.IndexOf("detail[\"skipped\"] = \"overlap\";", StringComparison.Ordinal);
        var call = region.IndexOf("LedgerSpikeNative.AttachPort(", StringComparison.Ordinal);
        Assert.True(guard > 0 && skip > guard && call > skip);
        Assert.Single(Regex.Matches(probe, @"LedgerSpikeNative\.AttachPort\("));
        // Removals: only named probe blocks of the probe's own K grid, never its last block.
        Assert.Single(Regex.Matches(probe, @"LedgerSpikeNative\.RemoveBlock\("));
        Assert.Contains("!string.Equals(kGrid.DebugName, KGridName, StringComparison.Ordinal) || !blockName.StartsWith(Prefix, StringComparison.Ordinal)", region, StringComparison.Ordinal);
        Assert.Contains("cube.CubeBlockStorage.CubeBlockCount <= 1", region, StringComparison.Ordinal);
        // The K blocks are spaced by the measured block extent, and the K grid is skipped when the extent is larger.
        Assert.Contains("if (size.X > Spacing || size.Y > Spacing || size.Z > Spacing)", region, StringComparison.Ordinal);
        // Timing: the survey watches the split grid past the engine's worst-case one-shot anchor test plus a margin. The
        // split (removal of X) happens at since 6; the window must leave at least the watch after it.
        var watch = Regex.Match(probe, @"SplitWatchSeconds = (\d+) \+ (\d+) \+ (\d+) \+ (\d+);");
        var window = Regex.Match(probe, @"internal const int WindowTicks = (\d+);");
        Assert.True(watch.Success && window.Success);
        var watchSeconds = Enumerable.Range(1, 4).Sum(i => int.Parse(watch.Groups[i].Value));
        Assert.Equal(54, watchSeconds);
        Assert.Matches(new Regex(@"case 6:\s*Step\(""K"", \(\) => KSample\(""afterRemoveOrigin""\)\);\s*Step\(""K"", \(\) => RemoveNamed\(BridgeName\)\);"), region);
        Assert.True(2 * (int.Parse(window.Groups[1].Value) - 6) >= watchSeconds);
    }

    [Fact]
    public void W1bTeleportWaitsForTheRaysAndThePortAndFinishReleasesEverything()
    {
        var probe = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.LedgerDriver", "LedgerW1bProbe.Dev.cs"));
        Assert.Equal([], TeleportGateProblems(probe));
        Assert.Equal([], ReleaseProblems(probe));
    }

    [Fact]
    public void W1bTeleportAndReleaseChecksRejectTheOldShapes()
    {
        var probe = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.LedgerDriver", "LedgerW1bProbe.Dev.cs")).ReplaceLineEndings("\n");
        Assert.Equal([], TeleportGateProblems(probe));
        Assert.Equal([], ReleaseProblems(probe));
        string Mutate(string from, string to)
        {
            Assert.Single(Regex.Matches(probe, Regex.Escape(from)));
            return probe.Replace(from, to, StringComparison.Ordinal);
        }
        // Teleport: the ray gate or the port check missing, or the ray gate weakened, is reported.
        Assert.Contains("rayState", string.Join(",", TeleportGateProblems(Mutate("Volatile.Read(ref rayState) != 2 || isoGrid is null || ", "isoGrid is null || "))));
        Assert.Contains("isoGrid", string.Join(",", TeleportGateProblems(Mutate("Volatile.Read(ref rayState) != 2 || isoGrid is null || ", "Volatile.Read(ref rayState) != 2 || "))));
        Assert.NotEmpty(TeleportGateProblems(Mutate("Volatile.Read(ref rayState) != 2 || isoGrid is null || ", "Volatile.Read(ref rayState) == 0 || isoGrid is null || ")));
        Assert.NotEmpty(TeleportGateProblems(Mutate("Volatile.Read(ref rayState) != 2 || isoGrid is null || ", "Volatile.Read(ref rayState) != 2 && isoGrid is null || ")));
        // Release: a kept Entity reference, the old thread-conditional unsubscribe, a Release outside the gate, an
        // unmarshalled off-scene path, or a Complete without Release is reported.
        Assert.Contains("isoGrid", string.Join(",", ReleaseProblems(Mutate("            isoGrid = null;", ""))));
        Assert.Contains("holderAtBaseline", string.Join(",", ReleaseProblems(Mutate("            holderAtBaseline = null;", ""))));
        Assert.NotEmpty(ReleaseProblems(Mutate("        ReleaseOnScene();", "        if (server.Scene.IsCurrentThreadDCS()) UnsubscribeSignals();")));
        Assert.NotEmpty(ReleaseProblems(Mutate("        ReleaseOnScene();", "        if (server.Scene.IsCurrentThreadDCS()) ReleaseOnScene();")));
        Assert.NotEmpty(ReleaseProblems(Mutate("        lock (gate)\n        {\n            UnsubscribeSignals();", "        {\n            UnsubscribeSignals();")));
        Assert.NotEmpty(ReleaseProblems(Mutate("try { server.Scene.MoveToDCS().OnCompleted(() => { try { Release(); } catch (Exception) { } }); }", "try { Release(); }")));
        Assert.NotEmpty(ReleaseProblems(Mutate("        timer?.Dispose();\n        Release();", "        timer?.Dispose();")));
        // Reformatting keeps both checks passing.
        Assert.Equal([], TeleportGateProblems(probe.Replace("    {\n", "    {   \n", StringComparison.Ordinal).Replace(" || ", "\n            || ", StringComparison.Ordinal)));
        Assert.Equal([], ReleaseProblems(probe.Replace("    {\n", "    {   \n", StringComparison.Ordinal).Replace("(gate)", "( gate )", StringComparison.Ordinal)));
    }

    /// <summary>Teleport (issue #96): like Spawn, it reads the ray results only once the physics continuation finished
    /// (rayState 2) and only toward the port Spawn placed (isoGrid). The prerequisite that writes the "Prerequisite" event
    /// must be one plain || chain holding both checks and the ray-result checks, and come before any ray result is used or
    /// the character is moved. Returns the problems found (none when gated).</summary>
    internal static List<string> TeleportGateProblems(string probe)
    {
        var problems = new List<string>();
        var masked = ProbeSourceScan.Mask(probe);
        var teleport = ProbeSourceScan.Method(masked, "Teleport");
        var raw = teleport.Body(probe);
        var body = teleport.Body(masked);
        var prerequisite = raw.IndexOf("\"Prerequisite\"", StringComparison.Ordinal);
        if (prerequisite < 0) return ["no Prerequisite event"];
        var ifs = Regex.Matches(body[..prerequisite], @"(?<![\w.])if\s*\(").Cast<Match>().ToArray();
        if (ifs.Length == 0) return ["no prerequisite if"];
        var open = ifs[^1].Index + ifs[^1].Length - 1;
        var depth = 0;
        var close = -1;
        for (var i = open; i < body.Length && close < 0; i++)
        {
            if (body[i] == '(') depth++;
            else if (body[i] == ')' && --depth == 0) close = i;
        }
        if (close < 0) return ["unbalanced prerequisite"];
        var condition = ProbeSourceScan.Squash(body[(open + 1)..close]);
        if (condition.Contains("&&", StringComparison.Ordinal)) problems.Add("prerequisite is not a plain || chain");
        var terms = condition.Split("||");
        foreach (var (term, name) in new[] { ("Volatile.Read(refrayState)!=2", "rayState"), ("isoGridisnull", "isoGrid"), ("isoSurfaceisnot{}iso", "isoSurface"),
                     ("chosenFrame<0", "chosenFrame") })
            if (!terms.Contains(term)) problems.Add("prerequisite lacks " + name);
        var then = ProbeSourceScan.Squash(body[(close + 1)..]);
        if (!Regex.IsMatch(then, @"^\{cfg\.WriteEvent\([^;]*\);return;\}")) problems.Add("prerequisite does not return");
        foreach (var use in new[] { "frameForwards[chosenFrame]", "DevCharacterPlacement.Teleport(", "Offset(iso" })
        {
            var at = body.IndexOf(use, StringComparison.Ordinal);
            if (at < 0 || at < close) problems.Add("used before the prerequisite: " + use);
        }
        return problems;
    }

    /// <summary>Release (issue #96): Finish always releases (on the scene thread, marshalled there when it runs off it),
    /// and Release unsubscribes under the gate and drops every Entity field; Complete releases too. Returns the problems.</summary>
    internal static List<string> ReleaseProblems(string probe)
    {
        var problems = new List<string>();
        var masked = ProbeSourceScan.Mask(probe);
        var fields = Regex.Matches(masked, @"private\s+(?:readonly\s+)?Entity\?\s+(\w+)\s*;").Select(m => m.Groups[1].Value).ToArray();
        if (fields.Length < 4) problems.Add("Entity fields not found: " + string.Join(",", fields));
        var release = ProbeSourceScan.Squash(ProbeSourceScan.Method(masked, "Release").Body(masked));
        if (!release.StartsWith("lock(gate){UnsubscribeSignals();", StringComparison.Ordinal)) problems.Add("Release does not unsubscribe under the gate");
        foreach (var field in fields)
            if (!release.Contains(field + "=null;", StringComparison.Ordinal)) problems.Add("Release keeps " + field);
        if (Regex.Matches(masked, @"(?<![\w.])UnsubscribeSignals\s*\(\s*\)\s*;").Count != 1) problems.Add("UnsubscribeSignals called outside Release");
        var finish = ProbeSourceScan.Squash(ProbeSourceScan.Method(masked, "Finish").Body(masked));
        if (!Regex.IsMatch(finish, @"(^|[;}])ReleaseOnScene\(\);")) problems.Add("Finish does not always release");
        var onScene = ProbeSourceScan.Squash(ProbeSourceScan.Method(masked, "ReleaseOnScene").Body(masked));
        if (!onScene.StartsWith("if(server.Scene.IsCurrentThreadDCS()){Release();return;}", StringComparison.Ordinal))
            problems.Add("ReleaseOnScene does not release directly on the scene thread");
        if (!Regex.IsMatch(onScene, @"MoveToDCS\(\)\.OnCompleted\(\(\)=>\{try\{Release\(\);\}") || Regex.Matches(onScene, @"Release\(\);").Count != 2)
            problems.Add("off the scene thread, Release is not marshalled to the scene");
        var complete = ProbeSourceScan.Squash(ProbeSourceScan.Method(masked, "Complete").Body(masked));
        if (!Regex.IsMatch(complete, @"(^|[;}])Release\(\);")) problems.Add("Complete does not release");
        return problems;
    }

    [Fact]
    public void NewNativeCallsStayInTheirDevAdapters()
    {
        var root = Repo();
        var sources = Directory.GetFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]")).ToArray();
        string[] Naming(string pattern) => sources.Where(f => Regex.IsMatch(File.ReadAllText(f), pattern))
            .Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray();
        // Block removal and the character move each have exactly one engine call site, in their Dev-only adapter.
        Assert.Equal(["LedgerSpikeNative.Dev.cs"], Naming(@"(?<!LedgerSpikeNative)\.RemoveBlock\("));
        Assert.Equal(["DevCharacterPlacement.Dev.cs"], Naming(@"(?<!DevCharacterPlacement)\.Teleport\("));
        var native = File.ReadAllText(sources.Single(f => f.EndsWith("LedgerSpikeNative.Dev.cs", StringComparison.Ordinal)));
        Assert.Single(Regex.Matches(native, @"grid\.RemoveBlock\(block\)"));
        Assert.Single(Regex.Matches(native, @"builder\.AddBlock\(cell, orientation \?\? IntegerOrientation\.Identity, block\)"));
        // The B1 FlightSeed ship: its owner and dampener state each go through one GridBuilder call, nowhere else.
        Assert.Single(Regex.Matches(native, @"builder\.SetOwner\(identity\)"));
        Assert.Single(Regex.Matches(native, @"builder\.SetDampeners\(dampening\)"));
        var placement = sources.Single(f => f.EndsWith("DevCharacterPlacement.Dev.cs", StringComparison.Ordinal));
        Assert.Contains(Path.Combine("src", "IndustrialFrontier.SE2.LedgerDriver", "DevCharacterPlacement.Dev.cs"), placement, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(File.ReadAllText(placement), @"character\.Data\.Teleport\("));
        // It never compiles into the plugin (Player or Dev), and the Player package policy forbids its type name.
        Assert.DoesNotContain("DevCharacterPlacement", File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin", "PluginSources.props")));
        var policy = File.ReadAllText(Path.Combine(root, "scripts", "SE2.PlayerPackage.ps1"));
        var forbidden = Regex.Match(policy, @"\$script:IFForbiddenTypes = '([^']+)'");
        Assert.True(forbidden.Success);
        Assert.Matches(new Regex(forbidden.Groups[1].Value), "DevCharacterPlacement");
        Assert.DoesNotMatch(new Regex(forbidden.Groups[1].Value), "DevCharacterPlacementX");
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
