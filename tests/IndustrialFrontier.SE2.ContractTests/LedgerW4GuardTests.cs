using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2.LedgerDriver;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// R01 W4 two-station loop (docs/releases/R01-WRAPUP.md item A1): the driver's W4Survey and W4Copy spike modes and the W4
/// probe's write guards. The retail probe itself is never compiled here; these checks read its source.
/// </summary>
public sealed class LedgerW4GuardTests
{
    private static readonly string Report = Path.Combine(Path.GetTempPath(), "if-w4", "ledger-observations.jsonl");

    [Fact]
    public void W4SpikesFollowTheSurveySplitAndOnlyTheSurveyInitializesAndSaves()
    {
        var run = Guid.NewGuid();
        var own = "-start:IF-R00-" + run.ToString("N");
        var save = "IF-R00-" + run.ToString("N");
        string[] Args(string start, params string[] extra) => ["-allowMultiple", "-hiddenWindow", start, .. extra];
        bool Valid(string start, string? spike, bool initialize, int steps = 0, bool fill = false, string? extra = null, bool fixture = false,
            string? declare = null, string? plant = null, bool perf = false) =>
            LedgerDriverConfig.IsValidSpike(extra is null ? Args(start) : Args(start, extra), spike, run, steps, fill, initialize, plant, null,
                null, perf, fixture, declare);

        const string survey = LedgerDriverConfig.SpikeW4Survey;
        const string copy = LedgerDriverConfig.SpikeW4Copy;
        Assert.Equal("W4Survey", survey);
        Assert.Equal("W4Copy", copy);
        Assert.True(Valid(LedgerDriverConfig.FixtureContentStart, survey, initialize: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, survey, initialize: false));
        Assert.False(Valid(own, survey, initialize: true));
        Assert.False(Valid("-startContent:EmptyWorld", survey, initialize: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, survey, initialize: true, extra: "-enableMultiplayer"));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, survey, initialize: true, steps: 1));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, survey, initialize: true, fill: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, survey, initialize: true, fixture: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, survey, initialize: true, perf: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, survey, initialize: true, declare: "Withhold"));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, survey, initialize: true, plant: "Oversize"));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, "w4survey", initialize: true));
        Assert.True(LedgerDriverConfig.IsValidSpikeSave(survey, save));
        Assert.False(LedgerDriverConfig.IsValidSpikeSave(survey, null));
        // The copy runs only on this run's own save (the runner copies the survey save under the new run's name), never
        // initializes and never saves.
        Assert.True(Valid(own, copy, initialize: false));
        Assert.False(Valid(own, copy, initialize: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, copy, initialize: false));
        Assert.False(Valid("-start:IF-R00-" + Guid.NewGuid().ToString("N"), copy, initialize: false));
        Assert.False(Valid(own, copy, initialize: false, extra: "-EnableMultiplayer"));
        Assert.False(Valid(own, copy, initialize: false, steps: 1));
        Assert.True(LedgerDriverConfig.IsValidSpikeSave(copy, null));
        Assert.False(LedgerDriverConfig.IsValidSpikeSave(copy, save));
        Assert.True(LedgerDriverConfig.IsSurveySpike(survey));
        Assert.False(LedgerDriverConfig.IsSurveySpike(copy));
        foreach (var spike in new[] { survey, copy })
        {
            Assert.True(LedgerDriverConfig.IsW4Spike(spike));
            Assert.False(LedgerDriverConfig.IsW3Spike(spike));
            Assert.False(LedgerDriverConfig.IsW2Spike(spike));
        }
        foreach (var other in new[] { LedgerDriverConfig.SpikeW3Survey, LedgerDriverConfig.SpikeW2Survey, LedgerDriverConfig.SpikeSurvey, "w4copy", null })
            Assert.False(LedgerDriverConfig.IsW4Spike(other));
        Assert.Equal([LedgerDriverConfig.SpikeW2Survey, LedgerDriverConfig.SpikeW3Survey, survey],
            ((string[])[LedgerDriverConfig.SpikeSurvey, LedgerDriverConfig.SpikeVerify, LedgerDriverConfig.SpikeAnchorSurvey, LedgerDriverConfig.SpikeW1bSurvey,
                LedgerDriverConfig.SpikeW2Survey, LedgerDriverConfig.SpikeW2Verify, LedgerDriverConfig.SpikeW3Survey, LedgerDriverConfig.SpikeW3Perf,
                LedgerDriverConfig.SpikeW3Kill, LedgerDriverConfig.SpikeW3Reload, survey, copy])
                .Where(s => LedgerDriverConfig.IsInitializingSpike(s)).ToArray());

        var parsed = LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Spike\":\"W4Copy\"}}", Report);
        Assert.Equal(copy, parsed!.Spike);
        Assert.ThrowsAny<JsonException>(() => LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Spike\":\"W4Copy\",\"Haul\":true}}", Report));
        // The contract tests never link the retail probe: its factory is a replaceable seam returning nothing by default.
        Assert.Null(LedgerW4Probes.Create(LedgerDriverConfig.ForContract(Report, 0, spike: survey), null!, null, () => { }));
    }

    [Fact]
    public void TheDriverRoutesOnlyW4SpikesToTheW4Probe()
    {
        var plugin = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.LedgerDriver", "LedgerDriverPlugin.cs")).ReplaceLineEndings("\n");
        Assert.Contains("if (LedgerDriverConfig.IsW4Spike(cfg.Spike))\n                lock (gate) probe = spikeProbe ??= LedgerW4Probes.Create(cfg, state, server, () => StartSave(server));\n" +
            "            else if (LedgerDriverConfig.IsW3Spike(cfg.Spike))", plugin, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(plugin, @"LedgerW4Probes\.Create\("));
        Assert.Single(Regex.Matches(plugin, @"new LedgerW4Probe\("));
        Assert.True(plugin.IndexOf("state.InitializeForWorld(context", StringComparison.Ordinal) <
            plugin.IndexOf("LedgerW4Probes.Create(cfg, state, server", StringComparison.Ordinal));
        // W4 asserts consumption: its world starts from the real fixture market, never the consumption-zeroed script seed.
        // (The visible check's seed starts from it too: its Foundry bid must recover after the delivery.)
        // (So does the generic scenario builder: a scenario's market is the real fixture market.)
        Assert.Contains("var seed = LedgerDriverConfig.IsW4Spike(cfg.Spike) || LedgerDriverConfig.IsVisibleSpike(cfg.Spike) ||\n" +
            "                LedgerDriverConfig.IsScenarioSpike(cfg.Spike)\n" +
            "                ? FrontierState.Fixture(worldId) : LedgerDriverScript.Seed(worldId, cfg.Fill);\n" +
            "            var result = state.InitializeForWorld(context, worldId, seed);", plugin, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(plugin, @"state\.InitializeForWorld\(context, worldId,"));
        Assert.True(FrontierState.Fixture(Guid.NewGuid()).Stations.Single(s => s.Id == "foundry").ConsumptionPerTick > 0);
        var tests =File.ReadAllText(Path.Combine(Repo(), "tests", "IndustrialFrontier.SE2.ContractTests", "IndustrialFrontier.SE2.ContractTests.csproj"));
        Assert.DoesNotContain("LedgerW4Probe", tests);
    }

    [Fact]
    public void W4ProbeWritesOnlyInSurveyThroughItsAdaptersAndTheProductHost()
    {
        var probe = Probe();
        Assert.DoesNotMatch(new Regex(@"HarmonyLib|System\.Reflection|BindingFlags|GetField\(|GetMethod\(|Activator\.|SaveGame|Steam|HttpClient|Socket|-enableMultiplayer"), probe);
        // No direct engine write in the probe: grids, blocks, inventories and transforms change only through the two Dev adapters.
        Assert.DoesNotMatch(new Regex(@"GridsNeedSupport\s*=[^=>]|SetGridMotion\(|AddBlockToGrid\(|new GridBuilder\(|\.RemoveBlock\(|AddItem\w*\(|RemoveItem\w*\(|TryAdd\w*\(|TryRemove\w*\(|Transfer\w*\(|ModifyCredits|\.Data\.Teleport\(|RequestConnect|RequestDisconnect|TrySetPilot|\.OB<|\.Enabled\s*=[^=]|TryConnect\(|TryDisconnect\(|RequestDeath|RequestRespawn|RequestCharacterSpawnAsync|DoDamage"), probe);
        Assert.Equal(["LedgerSpikeNative.Deposit(", "LedgerSpikeNative.SpawnBlocks(", "LedgerSpikeNative.Withdraw("],
            Regex.Matches(probe, @"(?<!new )LedgerSpikeNative\.\w+\(").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray());
        // Block lists use collection literals of the adapter's spawn record, never another adapter type.
        Assert.Empty(Regex.Matches(probe, @"new LedgerSpikeNative\.\w+\("));
        // The far site is read from the planet's analytic shape sample only: no voxel storage write or edit.
        Assert.DoesNotMatch(new Regex(@"VoxelStorage\w*\.Write|WriteRange|ModifyVoxel|VoxelOperation|CutOut|FillShape"), probe);
        Assert.Equal(["DevCharacterPlacement.Teleport("],
            Regex.Matches(probe, @"DevCharacterPlacement\.\w+\(").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray());
        // No port write of the probe's own: the ports move only inside the ledger's trade command.
        Assert.Empty(Regex.Matches(probe, @"\w+\.Apply\("));
        // The provider is the Dev panel's; the one host is the product's.
        Assert.DoesNotContain("RetailExchangePortProvider", probe);
        Assert.Contains("private readonly IExchangePortProvider provider = LifecyclePlugin.DevExchangeProvider;", probe);
        Assert.Equal(["ExchangeHost.ForProvider(provider, Report)"], Regex.Matches(probe, @"ExchangeHost\.ForProvider\([^;]*?\)").Select(m => m.Value).ToArray());
        Assert.DoesNotMatch(new Regex(@"new ExchangeHost\("), probe);
        // No settings write, no forced bind, no direct ledger command: set-up, both binds and every trade (the ring fill's
        // included) are the host's.
        Assert.DoesNotMatch(new Regex(@"PlayerDiagnostics\.Settings\s*=[^=]|SaveSettings|settings\.json|File\.Write|ForcedBind|BindPort\(|LedgerCaller|LedgerCommandContext|ApplyStationTrade|state\.\w*(SetUp|Bind|Trade|Acknowledge|Initialize)\w*\("), probe);
        Assert.Single(Regex.Matches(probe, @"host\.SubmitBind\("));
        Assert.Single(Regex.Matches(probe, @"host\.SubmitSetUp\("));
        Assert.Equal(["host!.Submit(", "host.Submit("], Regex.Matches(probe, @"host!?\.Submit\(").Select(m => m.Value).ToArray());
        // The economy tick is the product scheduler's own TryTick (idempotent), called at one place.
        Assert.Single(Regex.Matches(probe, @"\.TryTick\("));
        Assert.Contains("if (Component()?.EconomyScheduler is not { } scheduler) return;", probe, StringComparison.Ordinal);

        // Every probe world write sits in the SURVEY WRITES region, every method there starts with the Survey guard, and the
        // region is entered only through SurveyTimeline, which is called only behind the Survey mode.
        var start = probe.IndexOf("// ==== SURVEY WRITES", StringComparison.Ordinal);
        var end = probe.IndexOf("// ==== END SURVEY WRITES", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        var region = probe[start..end];
        foreach (Match write in Regex.Matches(probe, @"(LedgerSpikeNative|DevCharacterPlacement)\.\w+\("))
            Assert.InRange(write.Index, start, end);
        string[] writers = ["SurveyTimeline", "Spawn", "BlocksFor", "TeleportTo", "HaulWithdraw", "HaulDeposit", "SeedStationRoom", "FillQuarryPort", "FillRing", "FillNext"];
        ProbeSourceScan.AssertSurveyRegion(probe, writers, "", 1);
        // The haul stand-in takes the bought units out of the quarry port and puts the same number into the foundry port;
        // the seeds go only into the foundry port (station room) and the quarry port (port room), after the loop.
        Assert.Single(Regex.Matches(probe, @"LedgerSpikeNative\.Withdraw\("));
        Assert.Contains("var port = FindPort(QuarryPort);\n        var before = Ore(port);\n        var withdrawn = ore is not null && port is { } hit && before is >= HaulUnits\n" +
            "            ? LedgerSpikeNative.Withdraw(hit.Inventory, ore, HaulUnits)",
            region, StringComparison.Ordinal);
        Assert.Equal(3, Regex.Matches(probe, @"LedgerSpikeNative\.Deposit\(").Count);
        Assert.Contains("Field(withdrawal, \"delta\") is decimal change && change == -HaulUnits;\n" +
            "        var deposited = ore is not null && port is { } hit && before is not null && hauled\n" +
            "            ? LedgerSpikeNative.Deposit(hit.Inventory, ore, HaulUnits)",
            region, StringComparison.Ordinal);
        Assert.Contains("var port = FindPort(FoundryPort);\n        stationRoomUnits =", region, StringComparison.Ordinal);
        Assert.Contains("var port = FindPort(QuarryPort);\n        var item = Exchange?.ItemDefinitionId;", region, StringComparison.Ordinal);
        var order = new[] { "Step(\"buyQuarry\"", "Step(\"haulWithdraw\", HaulWithdraw);", "Step(\"bindFoundry\"", "Step(\"haulDeposit\", HaulDeposit);",
            "Step(\"sellFoundry\"", "Step(\"seedStationRoom\", SeedStationRoom);", "Step(\"fillRing\", FillRing);", "Step(\"fillQuarryPort\", FillQuarryPort);" }
            .Select(s => region.IndexOf(s, StringComparison.Ordinal)).ToArray();
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order().ToArray(), order);
        // The ring fill (a Dev lever, stated in the report) is a chain of one-unit quarry trades through the probe's own host,
        // one in flight at a time, stopping on the first refusal other than a stale revision (retried a bounded number of times).
        var masked = ProbeSourceScan.Mask(probe);
        var fill = ProbeSourceScan.Method(masked, "FillNext").Body(probe);
        Assert.Contains("new StationOrder(StationExchange.NewOrderId(ledger.Revision, nonce++), Quarry, side, 1, limit, key,", fill, StringComparison.Ordinal);
        Assert.Contains("host.Submit(new ExchangeConfirmation(state.SessionGeneration, order), () => true, result => OnServerScene(\"fillRing\", () =>", fill, StringComparison.Ordinal);
        Assert.Contains("if (result is { Receipt.Outcome: FixtureOutcome.Applied, Replayed: false })", fill, StringComparison.Ordinal);
        Assert.Contains("else if (result?.Refusal == LedgerCommandRefusal.StaleRevision && ++ringFillStale <= FillStaleRetries) FillNext();", fill, StringComparison.Ordinal);
        Assert.Contains("if (receipts >= StationExchange.MaxReceipts && lastFillSide == TradeSide.Sell) { EndFill(null); return; }", fill, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(fill, @"(?<![\w.])FillNext\(\)").Count);
        Assert.Contains("if (!fillInFlight) FillNext();", ProbeSourceScan.Method(masked, "FillRing").Body(probe), StringComparison.Ordinal);

        // The copy reaches no probe write: its timeline only reads, submits one host trade and completes.
        var body = probe[probe.IndexOf("private void CopyTimeline()", StringComparison.Ordinal)..];
        body = body[..body.IndexOf("\n    }\n", StringComparison.Ordinal)];
        Assert.StartsWith("private void CopyTimeline()\n    {\n        if (!Copy ||", body);
        Assert.DoesNotMatch(new Regex(@"Spawn\w*\(|Teleport|LedgerSpikeNative|DevCharacterPlacement|Seed\w*\(|Haul\w*\(|Fill\w*\(|ApplyStationTrade|Bind\("), body);
        Assert.Single(Regex.Matches(probe, @"if \(Survey\) SurveyTimeline\(\);\n\s+else CopyTimeline\(\);"));
        // The refusal helpers outside the region only submit through the host.
        foreach (var helper in new[] { "RefuseCredits", "RefuseStationRoom" })
        {
            var text = ProbeSourceScan.Method(ProbeSourceScan.Mask(probe), helper).Body(probe);
            Assert.DoesNotMatch(new Regex(@"LedgerSpikeNative|DevCharacterPlacement|Fill\w*\("), text);
            Assert.Contains("Trade(\"" + char.ToLowerInvariant(helper[0]) + helper[1..] + "\"", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheW4ProbeIsDevOnlyAndForbiddenInThePlayerPackage()
    {
        var root = Repo();
        var props = File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin", "PluginSources.props"));
        Assert.DoesNotContain("LedgerW4", props);
        var policy = File.ReadAllText(Path.Combine(root, "scripts", "SE2.PlayerPackage.ps1"));
        var forbidden = Regex.Match(policy, @"\$script:IFForbiddenTypes = '([^']+)'");
        Assert.True(forbidden.Success);
        foreach (var type in new[] { "LedgerW4Probe", "LedgerW4Probes" })
            Assert.Matches(new Regex(forbidden.Groups[1].Value), type);
        Assert.DoesNotMatch(new Regex(forbidden.Groups[1].Value), "LedgerW4ProbeX");
        Assert.EndsWith(".Dev.cs", Directory.GetFiles(Path.Combine(root, "src", "IndustrialFrontier.SE2.LedgerDriver"), "LedgerW4Probe*.cs").Single(), StringComparison.Ordinal);
    }

    /// <summary>The W4 harness compares refusal texts and market facts with copies; each copy must stay equal to Core's
    /// (derived here by running Core) and to the probe's constants.</summary>
    [Fact]
    public void HarnessPinsMatchCoreAndTheProbe()
    {
        var smoke = File.ReadAllText(Path.Combine(Repo(), "scripts", "SE2.LedgerSmoke.ps1"));
        string Pinned(string name) =>
            Regex.Match(smoke, @"(?m)^\$script:" + name + @" = '((?:[^']|'')*)'\s*$") is { Success: true } m
                ? m.Groups[1].Value.Replace("''", "'", StringComparison.Ordinal) : throw new InvalidOperationException(name + " not found");
        long Number(string name) =>
            Regex.Match(smoke, @"(?m)^\$script:" + name + @" = (\d+)\s*$") is { Success: true } m
                ? long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : throw new InvalidOperationException(name + " not found");

        var state = FrontierState.Fixture();
        var quarry = state.Stations.Single(s => s.Id == "quarry");
        var foundry = state.Stations.Single(s => s.Id == "foundry");
        Assert.Equal(FrontierMarket.Quote(state, "foundry", TradeSide.Buy, foundry.Stock + 1).Error, Pinned("SE2W4StockMessage"));
        Assert.Equal(FrontierMarket.Quote(state, "foundry", TradeSide.Sell, foundry.Capacity - foundry.Stock + 1).Error, Pinned("SE2W4StationRoomMessage"));
        // Insufficient credits: a valid quarry buy whose quote is above the account, settled by Core.
        const long units = 200;
        var quote = FrontierMarket.Quote(state, "quarry", TradeSide.Buy, units);
        Assert.Null(quote.Error);
        Assert.True(quote.Total > state.Credits);
        var order = new StationOrder(StationExchange.NewOrderId(0, 1), "quarry", TradeSide.Buy, units, quote.Total, "station-port-1",
            "248b2687-a9c6-4806-8c55-d0fe4ba65784", 0, 0);
        Assert.Equal(Pinned("SE2W4CreditsMessage"), StationExchange.Settle(state, null, order, 0, 1).Error);

        Assert.Equal(quarry.Stock, Number("SE2W4QuarryDefaultStock"));
        Assert.Equal(foundry.Stock, Number("SE2W4FoundryDefaultStock"));
        Assert.Equal(foundry.ConsumptionPerTick, Number("SE2W4FoundryConsumption"));
        Assert.Equal(StationExchange.MaxReceipts, Number("SE2W4RingSize"));
        var probe = Probe();
        long Constant(string name) =>
            Regex.Match(probe, @"internal const (?:long|int|double) " + name + @" = (\d+);") is { Success: true } m
                ? long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : throw new InvalidOperationException(name + " not found");
        Assert.Equal(Constant("HaulUnits"), Number("SE2W4HaulUnits"));
        // The foundry site is placed beyond the required separation with room for the pad and the port's offset.
        Assert.True(Constant("FoundryForward") >= Number("SE2W4MinSeparationMeters") + 100);
        Assert.Equal(2000, Number("SE2W4MinSeparationMeters"));
        Assert.Contains("internal const string HaulLabel = \"devHaulStandIn\";", probe, StringComparison.Ordinal);
        Assert.Contains("'devHaulStandIn'", smoke, StringComparison.Ordinal);
    }

    private static string Probe() =>
        File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.LedgerDriver", "LedgerW4Probe.Dev.cs")).ReplaceLineEndings("\n");

    private static string Repo()
    {
        var directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Plugin")))
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException();
        return directory;
    }
}
