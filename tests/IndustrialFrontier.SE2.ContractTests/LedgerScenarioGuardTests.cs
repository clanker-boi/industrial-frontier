using System.Text.RegularExpressions;
using IndustrialFrontier.SE2.LedgerDriver;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// The generic scenario builder (probes/scenarios/README.md): the Scenario and ScenarioCheck spike rules, the scenario plan's
/// validation, the hidden Snapshot spike, and the scenario probe's write guards. The retail probe is never compiled here;
/// these checks read its source.
/// </summary>
public sealed class LedgerScenarioGuardTests
{
    private static readonly Guid Cargo = Guid.Parse("a17bf3a3-8ffc-4543-925e-3c59ffb18c1b");
    private static readonly Guid Ore = Guid.Parse("cb651320-76fb-413d-bdde-c46f35b7180d");

    [Fact]
    public void ScenarioSpikesFollowTheSurveySplitAndOnlyTheBuildSaves()
    {
        var run = Guid.NewGuid();
        var own = "-start:IF-R00-" + run.ToString("N");
        var save = "IF-R00-" + run.ToString("N");
        bool Valid(string start, string? spike, bool initialize, int steps = 0, bool fill = false, string? extra = null, bool perf = false,
            string? declare = null) =>
            LedgerDriverConfig.IsValidSpike(extra is null ? ["-allowMultiple", start] : ["-allowMultiple", start, extra], spike, run, steps, fill,
                initialize, null, null, null, perf, false, declare);

        const string build = LedgerDriverConfig.SpikeScenario;
        const string check = LedgerDriverConfig.SpikeScenarioCheck;
        Assert.Equal("Scenario", build);
        Assert.Equal("ScenarioCheck", check);
        Assert.Equal("Snapshot", LedgerDriverConfig.SpikeSnapshot);
        // The build: a fresh fixture world (planet or empty), the ledger initialized or not as the scenario declares; it saves.
        Assert.True(Valid(LedgerDriverConfig.FixtureContentStart, build, initialize: true));
        Assert.True(Valid(LedgerDriverConfig.FixtureContentStart, build, initialize: false));
        Assert.True(Valid("-startContent:EmptyWorld", build, initialize: true));
        Assert.False(Valid(own, build, initialize: true));
        Assert.False(Valid("-startContent:Other", build, initialize: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, build, initialize: true, extra: "-enableMultiplayer"));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, build, initialize: true, steps: 1));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, build, initialize: true, fill: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, build, initialize: true, perf: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, build, initialize: true, declare: "Withhold"));
        Assert.True(LedgerDriverConfig.IsValidSpikeSave(build, save));
        Assert.False(LedgerDriverConfig.IsValidSpikeSave(build, null));
        // The check and the hidden snapshot load only this run's own save (a copy), never initialize and never save.
        foreach (var verify in new[] { check, LedgerDriverConfig.SpikeSnapshot })
        {
            Assert.True(Valid(own, verify, initialize: false));
            Assert.False(Valid(own, verify, initialize: true));
            Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, verify, initialize: false));
            Assert.False(Valid("-start:IF-R00-" + Guid.NewGuid().ToString("N"), verify, initialize: false));
            Assert.False(LedgerDriverConfig.IsValidSpikeSave(verify, save));
        }
        Assert.True(LedgerDriverConfig.IsScenarioSpike(build) && LedgerDriverConfig.IsScenarioSpike(check));
        Assert.False(LedgerDriverConfig.IsScenarioSpike(LedgerDriverConfig.SpikeVisible));
        Assert.True(LedgerDriverConfig.IsStateSpike(LedgerDriverConfig.SpikeSnapshot) && LedgerDriverConfig.IsStateSpike(LedgerDriverConfig.SpikeVisible));
        Assert.False(LedgerDriverConfig.IsStateSpike(build));
    }

    private static string Plan(string entities, string extra = "") =>
        "{\"schema\":\"if-scenario-plan/1\",\"name\":\"t\",\"world\":\"EmptyWorld\",\"prefix\":\"IF-SC-\",\"entities\":[" + entities +
        "],\"character\":null,\"exchange\":true,\"bindings\":[],\"inventory\":[],\"settleSeconds\":20" + extra + "}";

    private static string Port(string name, string block, string? anchor = null, double forward = 0) =>
        "{\"name\":\"" + name + "\",\"kind\":\"port\",\"anchor\":" + (anchor is null ? "null" : "\"" + anchor + "\"") +
        ",\"right\":0,\"up\":0,\"forward\":" + forward + ",\"surface\":false,\"lift\":0,\"level\":null,\"facing\":\"forward\",\"motion\":\"static\"," +
        "\"dampeners\":null,\"dropMargin\":0,\"owned\":false,\"isolated\":false,\"blocks\":[{\"name\":\"" + block + "\",\"prefab\":\"" + Cargo +
        "\",\"role\":\"port\",\"anchor\":null,\"side\":\"Forward\",\"thrust\":null,\"cell\":null}]}";

    [Fact]
    public void TheScenarioPlanIsBoundedAndRefusesAnythingElse()
    {
        var good = Plan(Port("A", "AP") + "," + Port("B", "BP", "A", 500));
        Assert.NotNull(ScenarioPlan.Parse(good, out var why));
        Assert.Equal("", why);
        var withBinding = good[..^1] + "}";
        withBinding = withBinding.Replace("\"bindings\":[]", "\"bindings\":[{\"station\":\"quarry\",\"block\":\"AP\"}]", StringComparison.Ordinal)
            .Replace("\"inventory\":[]", "\"inventory\":[{\"block\":\"AP\",\"item\":\"" + Ore + "\",\"units\":60}]", StringComparison.Ordinal);
        var parsed = ScenarioPlan.Parse(withBinding, out why);
        Assert.True(parsed is not null, why);
        Assert.Equal("IF-SC-A", parsed!.GridName(parsed.Entities[0]));
        Assert.Equal("IF-SC-AP", parsed.BlockName(parsed.Entities[0].Blocks[0]));

        void Refused(string text, string reason)
        {
            Assert.Null(ScenarioPlan.Parse(text, out var problem));
            Assert.Contains(reason, problem, StringComparison.Ordinal);
        }
        Refused("", "empty");
        Refused(good.Replace("if-scenario-plan/1", "if-scenario-plan/2", StringComparison.Ordinal), "schema");
        Refused(good.Replace("EmptyWorld", "MyWorld", StringComparison.Ordinal), "world");
        Refused(good.Replace("IF-SC-", "MY-", StringComparison.Ordinal), "prefix");
        Refused(good[..^1] + ",\"extra\":1}", "json");
        Refused(Plan(Port("A", "AP") + "," + Port("A", "BP")), "entity name");
        Refused(Plan(Port("A", "AP") + "," + Port("B", "AP")), "block name");
        Refused(Plan(Port("A", "AP", "B") + "," + Port("B", "BP")), "anchor");
        Refused(Plan(Port("A", "AP") + "," + Port("B", "BP", "A", 20000)), "offset");
        Refused(Plan(Port("A-1", "AP")), "entity name");
        Refused(good.Replace("\"settleSeconds\":20", "\"settleSeconds\":301", StringComparison.Ordinal), "settleSeconds");
        // The same station again is a rebind to another port; the same port twice is refused.
        Refused(withBinding.Replace("{\"station\":\"quarry\",\"block\":\"AP\"}", "{\"station\":\"quarry\",\"block\":\"AP\"},{\"station\":\"quarry\",\"block\":\"AP\"}", StringComparison.Ordinal), "binding block");
        Refused(withBinding.Replace("\"exchange\":true", "\"exchange\":false", StringComparison.Ordinal), "bindings need the Exchange");
        Refused(withBinding.Replace("\"station\":\"quarry\"", "\"station\":\"Quarry!\"", StringComparison.Ordinal), "binding station");
        Refused(withBinding.Replace("{\"station\":\"quarry\",\"block\":\"AP\"}", "{\"station\":\"quarry\",\"block\":\"ZZ\"}", StringComparison.Ordinal), "binding block");
        Refused(withBinding.Replace("\"units\":60", "\"units\":100001", StringComparison.Ordinal), "units");
        Refused(withBinding.Replace("\"units\":60", "\"units\":0", StringComparison.Ordinal), "units");
        Refused(good.Replace("\"role\":\"port\"", "\"role\":\"thruster\"", StringComparison.Ordinal), "thrust");
        Refused(good.Replace("\"kind\":\"port\"", "\"kind\":\"ship\"", StringComparison.Ordinal), "a ship is dynamic");
        Refused(good.Replace("\"character\":null", "\"character\":{\"anchor\":null,\"right\":0,\"up\":0,\"forward\":0,\"seat\":\"AP\"}", StringComparison.Ordinal),
            "character seat");
        Refused(Plan(string.Join(",", Enumerable.Range(0, ScenarioPlan.MaxEntities + 1).Select(i => Port("E" + i, "P" + i)))), "entities");
    }

    [Fact]
    public void ADockedShipNamesAFreeStaticConnectorOfItsOwnType()
    {
        static string Connector(string name, string prefab = "c5d67afb-8335-4699-a14f-f40d1a2fe557") =>
            "{\"name\":\"" + name + "\",\"prefab\":\"" + prefab + "\",\"role\":\"connector\",\"anchor\":null,\"side\":\"Forward\",\"thrust\":null,\"cell\":[0,0,-5]}";
        var station = Port("A", "AP").Replace("}]}", "}," + Connector("AK") + "]}", StringComparison.Ordinal);
        string Ship(string name, string dock, string blocks) =>
            Port(name, name + "C").Replace("\"kind\":\"port\"", "\"kind\":\"ship\"", StringComparison.Ordinal).Replace("\"static\"", "\"dynamic\"", StringComparison.Ordinal)
                .Replace("\"role\":\"port\"", "\"role\":\"cargo\"", StringComparison.Ordinal).Replace("}]}", "}" + blocks + "],\"dock\":\"" + dock + "\"}", StringComparison.Ordinal);
        var ship = Ship("S", "AK", "," + Connector("SK"));
        var plan = ScenarioPlan.Parse(Plan(station + "," + ship), out var why);
        Assert.True(plan is not null, why);
        Assert.Equal("AK", plan!.Entities[1].Dock);

        void Refused(string entities, string reason)
        {
            Assert.Null(ScenarioPlan.Parse(Plan(entities), out var problem));
            Assert.Contains(reason, problem, StringComparison.Ordinal);
        }
        Refused(station + "," + Ship("S", "AP", "," + Connector("SK")), "dock must name a free connector");
        Refused(ship + "," + station, "dock must name a free connector");
        Refused(station + "," + ship + "," + Ship("T", "AK", "," + Connector("TK")), "dock must name a free connector");
        Refused(station + "," + ship + "," + Ship("T", "SK", "," + Connector("TK")), "dock must name a free connector");
        Refused(station + "," + Ship("S", "AK", ""), "exactly one connector");
        Refused(station + "," + Ship("S", "AK", "," + Connector("SK", Cargo.ToString())), "exactly one connector");
        Refused(station + "," + ship.Replace("\"surface\":false", "\"surface\":true", StringComparison.Ordinal), "only a ship is docked");
        Refused(Port("A", "AP")[..^1] + ",\"dock\":\"AP\"}", "only a ship is docked");
    }

    [Fact]
    public void TheScenarioProbeWritesOnlyInItsRegionBehindTheBuildGuardAndNeverTrades()
    {
        var probe = Probe();
        Assert.DoesNotMatch(new Regex(@"HarmonyLib|System\.Reflection|BindingFlags|GetField\(|GetMethod\(|Activator\.|SaveGame|Steam|HttpClient|Socket|-enableMultiplayer"), probe);
        Assert.DoesNotMatch(new Regex(@"GridsNeedSupport\s*=[^=>]|SetGridMotion\(|AddBlockToGrid\(|new GridBuilder\(|\.RemoveBlock\(|AddItem\w*\(|RemoveItem\w*\(|TryAdd\w*Item|TryRemove\w*\(|Transfer\w*\(|ModifyCredits|\.Data\.Teleport\(|RequestConnect|RequestDisconnect|TrySetPilot|\.OB<|\.Enabled\s*=[^=]|TryConnect\(|TryDisconnect\(|RequestDeath|RequestRespawn|RequestCharacterSpawnAsync|DoDamage"), probe);
        // Never a trade, a sale or a haul: the builder sets up and binds through the product host and does nothing else with it.
        Assert.DoesNotMatch(new Regex(@"SubmitSell|SubmitTrade|SubmitDeliver|SubmitBuy|Sell\(|ExecuteTrade|ApplySale"), probe);
        Assert.Single(Regex.Matches(probe, @"host\.SubmitSetUp\("));
        Assert.Single(Regex.Matches(probe, @"host\.SubmitBind\("));
        Assert.Contains("private bool Build => cfg.Spike == LedgerDriverConfig.SpikeScenario;", probe, StringComparison.Ordinal);
        Assert.Contains("if (plan is not null && Build && plan.Exchange) host = ExchangeHost.ForProvider(provider, Report);", probe, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(probe, @"ExchangeHost\.ForProvider\("));
        Assert.Single(Regex.Matches(probe, @"cfg\.ReadScenarioPlan\(\)"));

        var start = probe.IndexOf("// ==== SCENARIO WRITES", StringComparison.Ordinal);
        var end = probe.IndexOf("// ==== END SCENARIO WRITES", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        var masked = ProbeSourceScan.Mask(probe);
        var methods = ProbeSourceScan.Methods(masked, start, end);
        string[] writers = ["BuildTimeline", "Spawn", "DockShip", "Deposit", "MoveCharacter", "MoveBesidePort", "SeatCharacter"];
        Assert.Equal(writers, methods.Select(m => m.Name).ToArray());
        Assert.All(methods, m => Assert.Equal("if(!Build)return", m.FirstStatement));
        var outside = masked[..start] + masked[end..];
        Assert.Single(Regex.Matches(outside, @"(?<![\w.])BuildTimeline\s*\("));
        Assert.Single(Regex.Matches(outside, @"(?<![\w.])if\s*\(\s*Build\s*\)\s*BuildTimeline\s*\(\s*\)\s*;"));
        foreach (var name in writers.Skip(1))
            Assert.DoesNotMatch(new Regex(@"(?<![\w.])" + name + @"\s*\("), outside);
        // Every world write goes through the two Dev adapters, and only inside the region.
        Assert.DoesNotMatch(new Regex(@"LedgerSpikeNative\.(SpawnBlocks|Connect|Deposit|Withdraw|Seat)\(|DevCharacterPlacement\."), outside);
        var region = probe[start..end];
        Assert.Equal(2, Regex.Matches(region, @"LedgerSpikeNative\.SpawnBlocks\(").Count);
        Assert.Single(Regex.Matches(region, @"LedgerSpikeNative\.Connect\("));
        Assert.Contains("error = \"DockTimeout\";", region, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(region, @"LedgerSpikeNative\.Deposit\("));
        Assert.Single(Regex.Matches(region, @"LedgerSpikeNative\.Seat\("));
        Assert.DoesNotMatch(new Regex(@"LedgerSpikeNative\.Withdraw\("), probe);
        Assert.Equal(2, Regex.Matches(region, @"DevCharacterPlacement\.Teleport\(").Count);
    }

    [Fact]
    public void TheScenarioProbeIsDevOnlyAndForbiddenInThePlayerPackage()
    {
        var root = Repo();
        var props = File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin", "PluginSources.props"));
        Assert.DoesNotContain("LedgerScenario", props);
        Assert.DoesNotContain("DevShipLayout", props);
        var policy = File.ReadAllText(Path.Combine(root, "scripts", "SE2.PlayerPackage.ps1"));
        var types = new Regex(Regex.Match(policy, @"\$script:IFForbiddenTypes = '([^']+)'").Groups[1].Value);
        foreach (var type in new[] { "LedgerScenarioProbe", "LedgerScenarioProbes", "LedgerScenarioPlan", "ScenarioPlan", "ScenarioEntity",
                     "ScenarioBlock", "ScenarioCharacter", "ScenarioBinding", "ScenarioDeposit", "DevShipLayout" })
            Assert.Matches(types, type);
        Assert.DoesNotMatch(types, "ScenarioPlanner");
        var strings = new Regex(Regex.Match(policy, @"\$script:IFForbiddenStrings = '([^']+)'").Groups[1].Value);
        foreach (var text in new[] { LedgerDriverConfig.ScenarioPlanName, "scenario-report.json", ScenarioPlan.SchemaName, "if-scenario/1", "IF-SC-" })
            Assert.Matches(strings, text);
        foreach (var name in new[] { "LedgerScenarioProbe*.cs", "DevShipLayout*.cs" })
            Assert.EndsWith(".Dev.cs", Directory.GetFiles(Path.Combine(root, "src", "IndustrialFrontier.SE2.LedgerDriver"), name).Single(), StringComparison.Ordinal);
        foreach (var project in new[] { "IndustrialFrontier.SE2.Plugin", "IndustrialFrontier.SE2", "IndustrialFrontier.Core" })
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src", project), "*.cs", SearchOption.AllDirectories)
                         .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]")))
                Assert.DoesNotMatch(new Regex(@"LedgerScenario|scenario-plan|ScenarioPlan|DevShipLayout"), File.ReadAllText(file));
        // The plugin routes only the scenario spikes to the scenario probe, ahead of the visible probe.
        var plugin = File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.LedgerDriver", "LedgerDriverPlugin.cs"));
        Assert.Single(Regex.Matches(plugin, @"LedgerScenarioProbes\.Create\("));
        Assert.Single(Regex.Matches(plugin, @"new LedgerScenarioProbe\("));
        Assert.True(plugin.IndexOf("LedgerScenarioProbes.Create(", StringComparison.Ordinal) < plugin.IndexOf("LedgerVisibleProbes.Create(", StringComparison.Ordinal));
    }

    private static string Probe() =>
        File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.LedgerDriver", "LedgerScenarioProbe.Dev.cs")).ReplaceLineEndings("\n");

    private static string Repo()
    {
        var directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Plugin")))
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException();
        return directory;
    }
}
