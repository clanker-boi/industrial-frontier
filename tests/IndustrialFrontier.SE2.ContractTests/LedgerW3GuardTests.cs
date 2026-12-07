using System.Text.Json;
using System.Text.RegularExpressions;
using IndustrialFrontier.SE2.LedgerDriver;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// R01 W3 acceptance window: the driver's W3Survey, W3Perf, W3Kill and W3Reload spike modes and the W3 probe's write
/// guards. The retail probe itself is never compiled here; these checks read its source.
/// </summary>
public sealed class LedgerW3GuardTests
{
    private static readonly string Report = Path.Combine(Path.GetTempPath(), "if-w3", "ledger-observations.jsonl");
    private static readonly string[] Readers = [LedgerDriverConfig.SpikeW3Perf, LedgerDriverConfig.SpikeW3Kill, LedgerDriverConfig.SpikeW3Reload];

    [Fact]
    public void W3SpikesFollowTheSurveySplitAndOnlyTheSurveyInitializesAndSaves()
    {
        var run = Guid.NewGuid();
        var own = "-start:IF-R00-" + run.ToString("N");
        var save = "IF-R00-" + run.ToString("N");
        string[] Args(string start, params string[] extra) => ["-allowMultiple", "-hiddenWindow", start, .. extra];
        bool Valid(string start, string? spike, bool initialize, int steps = 0, bool fill = false, string? extra = null, bool fixture = false,
            string? declare = null, string? plant = null) =>
            LedgerDriverConfig.IsValidSpike(extra is null ? Args(start) : Args(start, extra), spike, run, steps, fill, initialize, plant, null,
                null, false, fixture, declare);

        Assert.True(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW3Survey, initialize: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW3Survey, initialize: false));
        Assert.False(Valid(own, LedgerDriverConfig.SpikeW3Survey, initialize: true));
        Assert.False(Valid("-startContent:EmptyWorld", LedgerDriverConfig.SpikeW3Survey, initialize: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW3Survey, initialize: true, extra: "-enableMultiplayer"));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW3Survey, initialize: true, steps: 1));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW3Survey, initialize: true, fill: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW3Survey, initialize: true, fixture: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW3Survey, initialize: true, declare: "Withhold"));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, LedgerDriverConfig.SpikeW3Survey, initialize: true, plant: "Oversize"));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, "w3survey", initialize: true));
        Assert.True(LedgerDriverConfig.IsValidSpikeSave(LedgerDriverConfig.SpikeW3Survey, save));
        Assert.False(LedgerDriverConfig.IsValidSpikeSave(LedgerDriverConfig.SpikeW3Survey, null));
        foreach (var reader in Readers)
        {
            // Perf, Kill and Reload run only on this run's own save, never initialize and never save.
            Assert.True(Valid(own, reader, initialize: false));
            Assert.False(Valid(own, reader, initialize: true));
            Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, reader, initialize: false));
            Assert.False(Valid("-start:IF-R00-" + Guid.NewGuid().ToString("N"), reader, initialize: false));
            Assert.False(Valid(own, reader, initialize: false, extra: "-EnableMultiplayer"));
            Assert.False(Valid(own, reader, initialize: false, steps: 1));
            Assert.True(LedgerDriverConfig.IsValidSpikeSave(reader, null));
            Assert.False(LedgerDriverConfig.IsValidSpikeSave(reader, save));
            Assert.False(LedgerDriverConfig.IsSurveySpike(reader));
            Assert.True(LedgerDriverConfig.IsW3Spike(reader));
            Assert.False(LedgerDriverConfig.IsW2Spike(reader));
            Assert.False(LedgerDriverConfig.IsInitializingSpike(reader));
        }
        Assert.True(LedgerDriverConfig.IsSurveySpike(LedgerDriverConfig.SpikeW3Survey));
        Assert.True(LedgerDriverConfig.IsW3Spike(LedgerDriverConfig.SpikeW3Survey));
        Assert.False(LedgerDriverConfig.IsW3Spike(LedgerDriverConfig.SpikeW2Survey));
        Assert.False(LedgerDriverConfig.IsW2Spike(LedgerDriverConfig.SpikeW3Survey));
        Assert.Equal([LedgerDriverConfig.SpikeW2Survey, LedgerDriverConfig.SpikeW3Survey],
            ((string[])[LedgerDriverConfig.SpikeSurvey, LedgerDriverConfig.SpikeVerify, LedgerDriverConfig.SpikeAnchorSurvey, LedgerDriverConfig.SpikeW1bSurvey,
                LedgerDriverConfig.SpikeW2Survey, LedgerDriverConfig.SpikeW2Verify, LedgerDriverConfig.SpikeW3Survey, .. Readers])
                .Where(s => LedgerDriverConfig.IsInitializingSpike(s)).ToArray());

        var parsed = LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Spike\":\"W3Kill\"}}", Report);
        Assert.Equal(LedgerDriverConfig.SpikeW3Kill, parsed!.Spike);
        Assert.ThrowsAny<JsonException>(() => LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Spike\":\"W3Kill\",\"Kill\":true}}", Report));
        // The contract tests never link the retail probe: its factory is a replaceable seam returning nothing by default.
        Assert.Null(LedgerW3Probes.Create(LedgerDriverConfig.ForContract(Report, 0, spike: LedgerDriverConfig.SpikeW3Survey), null!, null, () => { }));
    }

    [Fact]
    public void TheDriverRoutesOnlyW3SpikesToTheW3Probe()
    {
        var plugin = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.LedgerDriver", "LedgerDriverPlugin.cs")).ReplaceLineEndings("\n");
        Assert.Contains("if (LedgerDriverConfig.IsW3Spike(cfg.Spike))\n                lock (gate) probe = spikeProbe ??= LedgerW3Probes.Create(cfg, state, server, () => StartSave(server));",
            plugin, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(plugin, @"LedgerW3Probes\.Create\("));
        Assert.True(plugin.IndexOf("state.InitializeForWorld(context", StringComparison.Ordinal) <
            plugin.IndexOf("LedgerW3Probes.Create(cfg, state, server", StringComparison.Ordinal));
        // The save follows the probe's done only when the run has a save name (only W3Survey may have one).
        var tests = File.ReadAllText(Path.Combine(Repo(), "tests", "IndustrialFrontier.SE2.ContractTests", "IndustrialFrontier.SE2.ContractTests.csproj"));
        Assert.DoesNotContain("LedgerW3Probe", tests);
    }

    [Fact]
    public void W3ProbeWritesOnlyInSurveyThroughItsAdaptersAndTheProductHost()
    {
        var probe = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.LedgerDriver", "LedgerW3Probe.Dev.cs")).ReplaceLineEndings("\n");
        Assert.DoesNotMatch(new Regex(@"HarmonyLib|System\.Reflection|BindingFlags|GetField\(|GetMethod\(|Activator\.|SaveGame|Steam|HttpClient|Socket|-enableMultiplayer"), probe);
        // No direct engine write in the probe: grids, blocks, inventories, power, connectors, life and transforms change only
        // through the two Dev adapters.
        Assert.DoesNotMatch(new Regex(@"GridsNeedSupport\s*=[^=>]|SetGridMotion\(|AddBlockToGrid\(|new GridBuilder\(|\.RemoveBlock\(|AddItem\w*\(|RemoveItem\w*\(|TryAdd\w*\(|TryRemove\w*\(|Transfer\w*\(|ModifyCredits|\.Data\.Teleport\(|RequestConnect|RequestDisconnect|TrySetPilot|\.OB<|\.Enabled\s*=[^=]|TryConnect\(|TryDisconnect\(|(?<!DevCharacterPlacement)\.RequestDeath\(|RequestCharacterSpawnAsync|DoDamage"), probe);
        Assert.Equal(["LedgerSpikeNative.AttachPort(", "LedgerSpikeNative.Connect(", "LedgerSpikeNative.Deposit(", "LedgerSpikeNative.SetEnabled(",
                "LedgerSpikeNative.SpawnBlocks(", "LedgerSpikeNative.SpawnOrientedPort("],
            Regex.Matches(probe, @"LedgerSpikeNative\.\w+\(").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["DevCharacterPlacement.RequestDeath(", "DevCharacterPlacement.RequestRespawn(", "DevCharacterPlacement.Teleport("],
            Regex.Matches(probe, @"DevCharacterPlacement\.\w+\(").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray());
        // Port writes only through a host's trade. The one Apply in the probe is the quarantine wrapper passing the host's
        // own Apply through unchanged; the raw reader is used for its read members only.
        Assert.Equal(["port.Apply(move)"], Regex.Matches(probe, @"\w+\.Apply\([^)]*\)").Select(m => m.Value).ToArray());
        Assert.Contains("var moved = port.Apply(move);\n                applied = true;\n                return moved;", probe, StringComparison.Ordinal);
        Assert.Equal(["raw.PhysicallyLinked(", "raw.ReachableInventories(", "raw.SessionAge("],
            Regex.Matches(probe, @"\braw\.\w+\(").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray());
        // The provider is the Dev panel's; the hosts are the product's: the probe's, and the quarantine host over the wrapper.
        Assert.DoesNotContain("RetailExchangePortProvider", probe);
        Assert.Contains("private readonly IExchangePortProvider provider = LifecyclePlugin.DevExchangeProvider;", probe);
        Assert.Equal(["ExchangeHost.ForProvider(new VerificationLiar(provider), Report)", "ExchangeHost.ForProvider(provider, Report)"],
            Regex.Matches(probe, @"ExchangeHost\.ForProvider\([^;]*?Report\)").Select(m => m.Value).Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotMatch(new Regex(@"new ExchangeHost\("), probe);
        // The opt-in is flipped only in memory, only by the perf windows, and always restored on.
        Assert.Single(Regex.Matches(probe, @"PlayerDiagnostics\.Settings\s*=[^=]"));
        Assert.Contains("private static void SetTrading(bool on) => PlayerDiagnostics.Settings = PlayerDiagnostics.Settings with { IFExchangeTrading = on };", probe);
        Assert.DoesNotMatch(new Regex(@"SaveSettings|settings\.json|File\.Write"), probe);
        Assert.Equal(["SetTrading(WindowTrading[index])", "SetTrading(true)"],
            Regex.Matches(probe, @"(?<!void )SetTrading\([^)]*\)").Select(m => m.Value).ToArray());

        // Every probe world write sits in the SURVEY WRITES region, every method there starts with the Survey guard, and the
        // region is entered only through SurveyTimeline, which is called only behind the Survey mode.
        var start = probe.IndexOf("// ==== SURVEY WRITES", StringComparison.Ordinal);
        var end = probe.IndexOf("// ==== END SURVEY WRITES", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        var region = probe[start..end];
        foreach (Match write in Regex.Matches(probe, @"(LedgerSpikeNative|DevCharacterPlacement)\.\w+\("))
            Assert.InRange(write.Index, start, end);
        string[] writers = ["SurveyTimeline", "Spawn", "BlocksFor", "Seed", "SeedShip", "SwitchOff", "AttachDockConnector", "SpawnShip", "ConnectShip",
            "SpawnLoad", "SpawnBase", "TeleportNearIso", "Die", "Respawn"];
        ProbeSourceScan.AssertSurveyRegion(probe, writers, "", 1);
        // The ore seeds go only into the dock port and the ship's cargo, never into the isolated trade port.
        Assert.Equal(2, Regex.Matches(probe, @"LedgerSpikeNative\.Deposit\(").Count);
        Assert.Contains("[\"seed:\" + DockPort] = ore is not null && ports.TryGetValue(DockPort, out var hit)", region, StringComparison.Ordinal);
        Assert.Contains("[\"seed:\" + ShipCargo] = ore is not null && ports.TryGetValue(ShipCargo, out var hit)", region, StringComparison.Ordinal);

        // The forced binds (Dev levers, stated in the report) bind only the foundry, to the dock port (while it is still a
        // lone isolated container) and to the large base's port, only in the survey's timeline.
        Assert.Equal(2, Regex.Matches(probe, @"ForcedBind\(""").Count);
        Assert.Contains("Step(\"forcedDock\", () => ForcedBind(\"forcedBindDock\", Foundry, dockKey));", region, StringComparison.Ordinal);
        Assert.Contains("Step(\"forcedBase\", () => ForcedBind(\"forcedBindBase\", Foundry, baseKey));", region, StringComparison.Ordinal);
        Assert.True(region.IndexOf("Step(\"dockBefore\", DockBefore);", StringComparison.Ordinal) < region.IndexOf("ForcedBind(\"forcedBindDock\"", StringComparison.Ordinal));
        Assert.True(region.IndexOf("ForcedBind(\"forcedBindDock\"", StringComparison.Ordinal) < region.IndexOf("Step(\"attachConnector\", AttachDockConnector);", StringComparison.Ordinal));
        Assert.Single(Regex.Matches(probe, @"state\.BindPort\("));

        // Perf, Kill and Reload reach no probe write: their timelines only read, measure, submit through a host and complete.
        foreach (var timeline in new[] { "PerfTimeline", "KillTimeline", "ReloadTimeline" })
        {
            var mode = timeline[..^"Timeline".Length];
            var body = probe[probe.IndexOf("private void " + timeline + "()", StringComparison.Ordinal)..];
            body = body[..body.IndexOf("\n    }\n", StringComparison.Ordinal)];
            Assert.StartsWith("private void " + timeline + "()\n    {\n        if (!" + mode + " ||", body);
            Assert.DoesNotMatch(new Regex(@"ForcedBind\(|Spawn\w*\(|Teleport|LedgerSpikeNative|DevCharacterPlacement|Seed\w*\(|SwitchOff|Attach|Connect|Die\(|Respawn"), body);
            Assert.Single(Regex.Matches(probe, @"else if \(" + mode + @"\) " + timeline + @"\(\);|else " + timeline + @"\(\);"));
        }
        // The killed order and its repeat after the reload use the same fixed nonce.
        Assert.Equal(2, Regex.Matches(probe, @"fixedNonce: KillNonce\)").Count);
    }

    [Fact]
    public void TheW3ProbeIsDevOnlyAndForbiddenInThePlayerPackage()
    {
        var root = Repo();
        var props = File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin", "PluginSources.props"));
        Assert.DoesNotContain("LedgerW3", props);
        var policy = File.ReadAllText(Path.Combine(root, "scripts", "SE2.PlayerPackage.ps1"));
        var forbidden = Regex.Match(policy, @"\$script:IFForbiddenTypes = '([^']+)'");
        Assert.True(forbidden.Success);
        foreach (var type in new[] { "LedgerW3Probe", "LedgerW3Probes", "DevCharacterPlacement" })
            Assert.Matches(new Regex(forbidden.Groups[1].Value), type);
        Assert.DoesNotMatch(new Regex(forbidden.Groups[1].Value), "LedgerW3ProbeX");
        // The new native calls (power switch, connector lock) live only in the Dev spike adapter; the death and respawn
        // requests only in the Dev placement helper.
        var sources = Directory.GetFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]")).ToArray();
        string[] Naming(string pattern) => sources.Where(f => Regex.IsMatch(File.ReadAllText(f), pattern))
            .Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["LedgerSpikeNative.Dev.cs"], Naming(@"\.TryConnect\("));
        Assert.Equal(["DevCharacterPlacement.Dev.cs"], Naming(@"\.RequestDeath\(\)|RequestCharacterSpawnAsync\("));
    }

    /// <summary>Issue #96: the W3 harness compares the Uncertain case's preview refusal with the player's Quarantined text,
    /// and NeverEnabled excludes only the exact trading-on host notice; both copies must stay equal to the product's.</summary>
    [Fact]
    public void HarnessTextPinsMatchTheProduct()
    {
        var smoke = File.ReadAllText(Path.Combine(Repo(), "scripts", "SE2.LedgerSmoke.ps1"));
        string Pinned(string name) =>
            Regex.Match(smoke, @"(?m)^\$script:" + name + @" = '((?:[^']|'')*)'\s*$") is { Success: true } m
                ? m.Groups[1].Value.Replace("''", "'", StringComparison.Ordinal) : throw new InvalidOperationException(name + " not found");
        Assert.Equal(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.Quarantined), Pinned("SE2ExchangeQuarantinedMessage"));
        var panel = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.Plugin", "LifecyclePlugin.LedgerPanel.cs"));
        Assert.Contains("$\"Exchange host: retail port reader; trading {(PlayerDiagnostics.Settings.IFExchangeTrading ? \"on\" : \"off\")} in settings.\"",
            panel, StringComparison.Ordinal);
        Assert.Equal("Exchange host: retail port reader; trading on in settings.", Pinned("SE2TradingOnHostNotice"));
    }

    private static string Repo()
    {
        var directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Plugin")))
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException();
        return directory;
    }
}
