using System.Text.Json;
using System.Text.RegularExpressions;
using IndustrialFrontier.SE2.LedgerDriver;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// R01 W2 integration window (docs/releases/R01.md "W2 must verify"): the driver's W2Survey and W2Verify spike modes, the
/// Dev-only provider accessor the W2 probe drives, and the probe's write guards. The retail probe itself is never compiled
/// here; these checks read its source.
/// </summary>
public sealed class LedgerW2GuardTests
{
    private static readonly string Report = Path.Combine(Path.GetTempPath(), "if-w2", "ledger-observations.jsonl");

    [Fact]
    public void W2SpikeFollowsTheSurveyAndVerifyRulesAndOnlyTheSurveyInitializes()
    {
        var run = Guid.NewGuid();
        var own = "-start:IF-R00-" + run.ToString("N");
        string[] Args(string start, params string[] extra) => ["-allowMultiple", "-hiddenWindow", start, .. extra];
        bool Valid(string start, string? spike, bool initialize, int steps = 0, bool fill = false, string? extra = null, bool fixture = false,
            string? declare = null, string? plant = null) =>
            LedgerDriverConfig.IsValidSpike(extra is null ? Args(start) : Args(start, extra), spike, run, steps, fill, initialize, plant, null,
                null, false, fixture, declare);

        Assert.True(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW2Survey, initialize: true));
        // A spike saves exactly when it is a survey: the trading W2Verify never overwrites the survey's save.
        var save = "IF-R00-" + run.ToString("N");
        Assert.True(LedgerDriverConfig.IsValidSpikeSave(LedgerDriverConfig.SpikeW2Survey, save));
        Assert.True(LedgerDriverConfig.IsValidSpikeSave(LedgerDriverConfig.SpikeW2Verify, null));
        Assert.True(LedgerDriverConfig.IsValidSpikeSave(null, save));
        Assert.False(LedgerDriverConfig.IsValidSpikeSave(LedgerDriverConfig.SpikeW2Verify, save));
        Assert.False(LedgerDriverConfig.IsValidSpikeSave(LedgerDriverConfig.SpikeW1bVerify, save));
        Assert.False(LedgerDriverConfig.IsValidSpikeSave(LedgerDriverConfig.SpikeW2Survey, null));
        Assert.True(Valid(own, LedgerDriverConfig.SpikeW2Verify, initialize: false));
        // The survey always initializes the fresh world's ledger; the verify never does; no other spike may.
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW2Survey, initialize: false));
        Assert.False(Valid(own, LedgerDriverConfig.SpikeW2Verify, initialize: true));
        foreach (var other in new[] { LedgerDriverConfig.SpikeSurvey, LedgerDriverConfig.SpikeAnchorSurvey, LedgerDriverConfig.SpikeW1bSurvey })
            Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, other, initialize: true));
        // The same start split as every spike pair: the survey only on a fresh SurvivalNOFTUE world, the verify only on its own save.
        Assert.False(Valid(own, LedgerDriverConfig.SpikeW2Survey, initialize: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW2Verify, initialize: false));
        Assert.False(Valid("-start:IF-R00-" + Guid.NewGuid().ToString("N"), LedgerDriverConfig.SpikeW2Verify, initialize: false));
        Assert.False(Valid("-startContent:EmptyWorld", LedgerDriverConfig.SpikeW2Survey, initialize: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW2Survey, initialize: true, extra: "-enableMultiplayer"));
        Assert.False(Valid(own, LedgerDriverConfig.SpikeW2Verify, initialize: false, extra: "-EnableMultiplayer"));
        // Nothing else runs beside it.
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW2Survey, initialize: true, steps: 1));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW2Survey, initialize: true, fill: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW2Survey, initialize: true, fixture: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW2Survey, initialize: true, declare: "Withhold"));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW2Survey, initialize: true, plant: "Oversize"));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, "w2survey", initialize: true));

        Assert.True(LedgerDriverConfig.IsSurveySpike(LedgerDriverConfig.SpikeW2Survey));
        Assert.False(LedgerDriverConfig.IsSurveySpike(LedgerDriverConfig.SpikeW2Verify));
        Assert.True(LedgerDriverConfig.IsW2Spike(LedgerDriverConfig.SpikeW2Survey));
        Assert.True(LedgerDriverConfig.IsW2Spike(LedgerDriverConfig.SpikeW2Verify));
        Assert.False(LedgerDriverConfig.IsW2Spike(LedgerDriverConfig.SpikeW1bSurvey));
        Assert.False(LedgerDriverConfig.IsW1bSpike(LedgerDriverConfig.SpikeW2Survey));
        Assert.False(LedgerDriverConfig.IsAnchorSpike(LedgerDriverConfig.SpikeW2Verify));

        var parsed = LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":true,\"Spike\":\"W2Survey\"}}", Report);
        Assert.Equal(LedgerDriverConfig.SpikeW2Survey, parsed!.Spike);
        Assert.ThrowsAny<JsonException>(() => LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":true,\"Spike\":\"W2Survey\",\"Trade\":true}}", Report));
        // The contract tests never link the retail probe: its factory is a replaceable seam returning nothing by default.
        Assert.Null(LedgerW2Probes.Create(LedgerDriverConfig.ForContract(Report, 0, spike: LedgerDriverConfig.SpikeW2Survey), null!, null, () => { }));
    }

    [Fact]
    public void TheDriverRoutesOnlyW2SpikesToTheW2Probe()
    {
        var plugin = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.LedgerDriver", "LedgerDriverPlugin.cs"));
        Assert.Contains("lock (gate) probe = spikeProbe ??= LedgerDriverConfig.IsW2Spike(cfg.Spike)\n                ? LedgerW2Probes.Create(cfg, state, server, () => StartSave(server))",
            plugin.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        // The driver's Initialize runs before the spike branch, so the W2 survey starts with an Active ledger.
        Assert.True(plugin.IndexOf("state.InitializeForWorld(context", StringComparison.Ordinal) <
            plugin.IndexOf("LedgerW2Probes.Create(cfg, state, server", StringComparison.Ordinal));
        var tests = File.ReadAllText(Path.Combine(Repo(), "tests", "IndustrialFrontier.SE2.ContractTests", "IndustrialFrontier.SE2.ContractTests.csproj"));
        Assert.DoesNotContain("LedgerW2Probe", tests);
    }

    [Fact]
    public void W2ProbeWritesOnlyInSurveyThroughItsAdaptersAndTheProductHost()
    {
        var root = Repo();
        var probe = File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.LedgerDriver", "LedgerW2Probe.Dev.cs")).ReplaceLineEndings("\n");
        Assert.DoesNotMatch(new Regex(@"HarmonyLib|System\.Reflection|BindingFlags|GetField\(|GetMethod\(|Activator\.|SaveGame|Steam|HttpClient|Socket|-enableMultiplayer"), probe);
        // No direct engine write in the probe: grids, blocks, inventories, credits and transforms change only through the
        // two Dev adapters.
        Assert.DoesNotMatch(new Regex(@"GridsNeedSupport\s*=[^=>]|SetGridMotion\(|AddBlockToGrid\(|new GridBuilder\(|\.RemoveBlock\(|AddItem\w*\(|RemoveItem\w*\(|TryAdd\w*\(|TryRemove\w*\(|Transfer\w*\(|ModifyCredits|\.Data\.Teleport\(|RequestConnect|RequestDisconnect|TrySetPilot|\.OB<"), probe);
        Assert.Equal(["LedgerSpikeNative.Deposit(", "LedgerSpikeNative.SpawnBlocks("],
            Regex.Matches(probe, @"LedgerSpikeNative\.\w+\(").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["DevCharacterPlacement.Teleport("], Regex.Matches(probe, @"DevCharacterPlacement\.\w+\(").Select(m => m.Value).Distinct().ToArray());
        // Port writes only through the host's trade (one write inside BoundPort.Apply): the probe never calls Apply, and the
        // raw reader is used for its read members only.
        Assert.DoesNotMatch(new Regex(@"\.Apply\(|raw\.(Add|Remove)\(|\.PortFor\([^)]*\)\??\.Apply"), probe);
        Assert.Equal(["raw.DisplayName(", "raw.PhysicallyLinked(", "raw.ReachableInventories("],
            Regex.Matches(probe, @"\braw\.\w+\(").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray());
        // The provider is the Dev panel's (never named here), and the host is the product's, built the product's way.
        Assert.DoesNotContain("RetailExchangePortProvider", probe);
        Assert.Contains("private readonly IExchangePortProvider provider = LifecyclePlugin.DevExchangeProvider;", probe);
        Assert.Single(Regex.Matches(probe, @"ExchangeHost\.ForProvider\(provider, Report\)"));
        Assert.DoesNotMatch(new Regex(@"new ExchangeHost\("), probe);

        // Every probe world write sits in the SURVEY WRITES region, every method there starts with the Survey guard, and the
        // region is entered only through SurveyTimeline, which is called only behind the Survey mode.
        var start = probe.IndexOf("// ==== SURVEY WRITES", StringComparison.Ordinal);
        var end = probe.IndexOf("// ==== END SURVEY WRITES", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        var region = probe[start..end];
        foreach (Match write in Regex.Matches(probe, @"(LedgerSpikeNative|DevCharacterPlacement)\.\w+\("))
            Assert.InRange(write.Index, start, end);
        string[] writers = ["SurveyTimeline", "Spawn", "BlocksFor", "TeleportNearIso", "TeleportToLargeBase", "Seed"];
        var declared = Regex.Matches(region, @"\n    private [\w<>?.,\s]+? (\w+)\([^)]*\)\n    \{");
        var guarded = Regex.Matches(region, @"\n    private [\w<>?.,\s]+? (\w+)\([^)]*\)\n    \{\n\s*if \(!Survey\b[^)]*\) return( null)?;");
        Assert.Equal(writers, declared.Select(m => m.Groups[1].Value).ToArray());
        Assert.Equal(writers, guarded.Select(m => m.Groups[1].Value).ToArray());
        var outside = probe[..start] + probe[end..];
        Assert.Equal(2, Regex.Matches(outside, @"\bSurveyTimeline\(\)").Count);
        Assert.Equal(2, Regex.Matches(outside, @"if \(Survey\) SurveyTimeline\(\);").Count);
        foreach (var name in writers.Skip(1))
            Assert.DoesNotMatch(new Regex(@"(?<![\w.])" + name + @"\("), outside);
        // The ore seeds go only into the linked and the dynamic port, never into the isolated trade port.
        Assert.Single(Regex.Matches(probe, @"LedgerSpikeNative\.Deposit\("));
        Assert.Contains("foreach (var name in new[] { LinkPort, DynamicPort })", region, StringComparison.Ordinal);

        // The forced bind (a Dev lever for the trade-time refusals) binds only the foundry, only to the linked or the dynamic
        // port, only in the survey's timeline, and only after the real bind of that port went through the host.
        Assert.Equal(2, Regex.Matches(probe, @"ForcedBind\(""").Count);
        Assert.Contains("Step(\"forcedLinked\", () => ForcedBind(\"forcedBindLinked\", Foundry, linkKey));", region, StringComparison.Ordinal);
        Assert.Contains("Step(\"forcedDynamic\", () => ForcedBind(\"forcedBindDynamic\", Foundry, dynamicKey));", region, StringComparison.Ordinal);
        Assert.True(region.IndexOf("Bind(\"bindLinked\"", StringComparison.Ordinal) < region.IndexOf("ForcedBind(\"forcedBindLinked\"", StringComparison.Ordinal));
        Assert.True(region.IndexOf("Bind(\"bindDynamic\"", StringComparison.Ordinal) < region.IndexOf("ForcedBind(\"forcedBindDynamic\"", StringComparison.Ordinal));
        Assert.Single(Regex.Matches(probe, @"state\.BindPort\("));
        // The verify mode reaches no probe write: its timeline only reads, submits through the host and completes.
        var verify = probe[probe.IndexOf("private void VerifyTimeline()", StringComparison.Ordinal)..];
        verify = verify[..verify.IndexOf("\n    }\n", StringComparison.Ordinal)];
        Assert.StartsWith("private void VerifyTimeline()\n    {\n        if (!Verify ||", verify);
        Assert.DoesNotMatch(new Regex(@"ForcedBind\(|Spawn\(|Teleport|LedgerSpikeNative"), verify);
    }

    [Fact]
    public void TheW2ProviderAccessorIsDevOnlyAndTheBlockStateWriteStaysInTheAdapter()
    {
        var root = Repo();
        var sources = Directory.GetFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]")).ToArray();
        string[] Naming(string pattern) => sources.Where(f => Regex.IsMatch(File.ReadAllText(f), pattern))
            .Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray();
        // The accessor lives in the Dev-only panel partial and only the Dev-only driver's W2 and W3 probes read it.
        Assert.Equal(["LedgerW2Probe.Dev.cs", "LedgerW3Probe.Dev.cs", "LifecyclePlugin.LedgerPanel.Dev.cs"], Naming(@"\bDevExchangeProvider\b"));
        var dev = File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin", "LifecyclePlugin.LedgerPanel.Dev.cs"));
        Assert.Contains("internal static IExchangePortProvider DevExchangeProvider => RetailExchangePortProvider.Instance;", dev, StringComparison.Ordinal);
        var props = File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin", "PluginSources.props"));
        var devGroup = props.IndexOf("<ItemGroup Condition=\"'$(Configuration)' == 'Dev'\">", StringComparison.Ordinal);
        Assert.True(devGroup > 0);
        Assert.DoesNotContain("LifecyclePlugin.LedgerPanel.Dev.cs", props[..devGroup]);
        Assert.DoesNotContain("LedgerW2", props);
        // Unbuilt and damaged blocks are placed through the block object builder only in the Dev spike adapter.
        Assert.Equal(["LedgerSpikeNative.Dev.cs"], Naming(@"OB<CubeBlockComponent, CubeBlockObjectBuilder>|\.HealthIntegrity\s*=[^=]|\.BuildProgress\s*=[^=]"));
        var native = File.ReadAllText(sources.Single(f => f.EndsWith("LedgerSpikeNative.Dev.cs", StringComparison.Ordinal)));
        Assert.Single(Regex.Matches(native, @"builder\.SetMotionType\(motion\)"));
        Assert.Contains("SpawnBlocks(server, gridPrefab, position, forward, up, debugName, BodyArgs.Motion.Static,", native, StringComparison.Ordinal);
        // The Player package policy forbids the W2 probe, its placement helper and the Dev provider accessor, so a Player build
        // containing any fails. v0.2.0: the retail provider and its native reader are Player product types, so they pass.
        var policy = File.ReadAllText(Path.Combine(root, "scripts", "SE2.PlayerPackage.ps1"));
        var forbidden = Regex.Match(policy, @"\$script:IFForbiddenTypes = '([^']+)'");
        Assert.True(forbidden.Success);
        foreach (var type in new[] { "LedgerW2Probe", "LedgerW2Probes", "DevCharacterPlacement", "LedgerCaptureThread", "IFixtureInventory" })
            Assert.Matches(new Regex(forbidden.Groups[1].Value), type);
        foreach (var type in new[] { "RetailExchangePortProvider", "ExchangePortNative" })
            Assert.DoesNotMatch(new Regex(forbidden.Groups[1].Value), type);
        var members = Regex.Match(policy, @"\$script:IFForbiddenMembers = '([^']+)'");
        Assert.True(members.Success);
        Assert.Matches(new Regex(members.Groups[1].Value), "DevExchangeProvider");
        Assert.DoesNotMatch(new Regex(forbidden.Groups[1].Value), "ExchangePortAdapter");
        Assert.DoesNotMatch(new Regex(forbidden.Groups[1].Value), "ExchangeHost");
    }

    private static string Repo()
    {
        var directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Plugin")))
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException();
        return directory;
    }
}
