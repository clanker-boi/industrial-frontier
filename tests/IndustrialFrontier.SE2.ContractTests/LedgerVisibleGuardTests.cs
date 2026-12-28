using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2.LedgerDriver;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// The R01 visible real-input check (probes/visible-check/README.md): the driver's VisibleSeed and Visible spike modes, the
/// visible-launch guard, the state and request files, and the visible probe's write guards. The retail probe and its UI
/// reader are never compiled here; these checks read their source.
/// </summary>
public sealed class LedgerVisibleGuardTests
{
    private static readonly string Report = Path.Combine(Path.GetTempPath(), "if-visible", "ledger-observations.jsonl");

    [Fact]
    public void VisibleSpikesFollowTheSurveySplitAndOnlyTheSeedInitializesAndSaves()
    {
        var run = Guid.NewGuid();
        var own = "-start:IF-R00-" + run.ToString("N");
        var save = "IF-R00-" + run.ToString("N");
        bool Valid(string start, string? spike, bool initialize, int steps = 0, bool fill = false, string? extra = null, bool perf = false,
            string? declare = null) =>
            LedgerDriverConfig.IsValidSpike(extra is null ? ["-allowMultiple", start] : ["-allowMultiple", start, extra], spike, run, steps, fill,
                initialize, null, null, null, perf, false, declare);

        const string seed = LedgerDriverConfig.SpikeVisibleSeed;
        const string visible = LedgerDriverConfig.SpikeVisible;
        Assert.Equal("VisibleSeed", seed);
        Assert.Equal("Visible", visible);
        Assert.True(Valid(LedgerDriverConfig.FixtureContentStart, seed, initialize: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, seed, initialize: false));
        Assert.False(Valid(own, seed, initialize: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, seed, initialize: true, extra: "-enableMultiplayer"));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, seed, initialize: true, steps: 1));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, seed, initialize: true, fill: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, seed, initialize: true, perf: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, seed, initialize: true, declare: "Withhold"));
        Assert.True(LedgerDriverConfig.IsValidSpikeSave(seed, save));
        Assert.False(LedgerDriverConfig.IsValidSpikeSave(seed, null));
        // The visible run loads only this run's own save (a copy of the seed), never initializes and never saves.
        Assert.True(Valid(own, visible, initialize: false));
        Assert.False(Valid(own, visible, initialize: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, visible, initialize: false));
        Assert.False(Valid("-start:IF-R00-" + Guid.NewGuid().ToString("N"), visible, initialize: false));
        Assert.False(Valid(own, visible, initialize: false, extra: "-EnableMultiplayer"));
        Assert.True(LedgerDriverConfig.IsValidSpikeSave(visible, null));
        Assert.False(LedgerDriverConfig.IsValidSpikeSave(visible, save));
        Assert.True(LedgerDriverConfig.IsSurveySpike(seed));
        Assert.False(LedgerDriverConfig.IsSurveySpike(visible));
        Assert.True(LedgerDriverConfig.IsInitializingSpike(seed));
        Assert.False(LedgerDriverConfig.IsInitializingSpike(visible));
        // B1: the FlightSeed (the owner playtest seed) is gated exactly as the VisibleSeed.
        const string flight = LedgerDriverConfig.SpikeFlightSeed;
        Assert.Equal("FlightSeed", flight);
        Assert.True(Valid(LedgerDriverConfig.FixtureContentStart, flight, initialize: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, flight, initialize: false));
        Assert.False(Valid(own, flight, initialize: true));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, flight, initialize: true, extra: "-enableMultiplayer"));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, flight, initialize: true, steps: 1));
        Assert.False(Valid(LedgerDriverConfig.FixtureContentStart, flight, initialize: true, fill: true));
        Assert.True(LedgerDriverConfig.IsValidSpikeSave(flight, save));
        Assert.False(LedgerDriverConfig.IsValidSpikeSave(flight, null));
        Assert.True(LedgerDriverConfig.IsSurveySpike(flight));
        Assert.True(LedgerDriverConfig.IsInitializingSpike(flight));
        foreach (var spike in new[] { seed, visible, flight })
        {
            Assert.True(LedgerDriverConfig.IsVisibleSpike(spike));
            Assert.False(LedgerDriverConfig.IsW4Spike(spike));
            Assert.False(LedgerDriverConfig.IsW3Spike(spike));
            Assert.False(LedgerDriverConfig.IsW2Spike(spike));
        }
        foreach (var other in new[] { LedgerDriverConfig.SpikeW4Survey, LedgerDriverConfig.SpikeW4Copy, LedgerDriverConfig.SpikeSurvey, "visible", "VisibleCopy", null })
            Assert.False(LedgerDriverConfig.IsVisibleSpike(other));

        var parsed = LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Spike\":\"Visible\"}}", Report);
        Assert.Equal(visible, parsed!.Spike);
        Assert.ThrowsAny<JsonException>(() => LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Spike\":\"Visible\",\"Teleport\":true}}", Report));
        // The contract tests never link the retail probe: its factory is a replaceable seam returning nothing by default.
        Assert.Null(LedgerVisibleProbes.Create(LedgerDriverConfig.ForContract(Report, 0, spike: visible), null!, null, () => { }));
    }

    [Fact]
    public void OnlyTheVisibleSpikeLaunchesVisiblyAndOnlyWithTheVisibleFlag()
    {
        var appData = Path.Combine(Path.GetTempPath(), "appdata");
        var own = "-start:IF-R00-" + Guid.NewGuid().ToString("N");
        string[] Hidden() => ["-allowMultiple", "-hiddenWindow", "-forceDisableCrashReporting", own, "-appData:" + appData];
        string[] Shown(params string[] extra) => ["-allowMultiple", "-nosplash", "-windowed", "-forceDisableCrashReporting", own, "-appData:" + appData, .. extra];
        Assert.True(LedgerDriverConfig.IsGuardedLaunch(Hidden(), appData));
        Assert.False(LedgerDriverConfig.IsGuardedLaunch(Shown(), appData));
        Assert.True(LedgerDriverConfig.IsGuardedLaunch(Shown(), appData, visible: true));
        Assert.False(LedgerDriverConfig.IsGuardedLaunch(Hidden(), appData, visible: true));
        Assert.False(LedgerDriverConfig.IsGuardedLaunch(Shown("-HIDDENWINDOW"), appData, visible: true));
        Assert.False(LedgerDriverConfig.IsGuardedLaunch(["-allowMultiple", "-forceDisableCrashReporting", own, "-appData:" + appData], appData, visible: true));
        Assert.False(LedgerDriverConfig.IsGuardedLaunch(Shown("-startLast"), appData, visible: true));

        // The flag is exactly "1" for Visible and absent for every other run; Visible has no Debug Menu or panel-probe flag.
        Assert.True(LedgerDriverConfig.IsValidVisible(LedgerDriverConfig.SpikeVisible, "1", null, null));
        foreach (var flag in new[] { null, "", "0", "true", " 1" })
            Assert.False(LedgerDriverConfig.IsValidVisible(LedgerDriverConfig.SpikeVisible, flag, null, null));
        Assert.False(LedgerDriverConfig.IsValidVisible(LedgerDriverConfig.SpikeVisible, "1", "1", null));
        Assert.False(LedgerDriverConfig.IsValidVisible(LedgerDriverConfig.SpikeVisible, "1", null, "1"));
        foreach (var spike in new[] { null, LedgerDriverConfig.SpikeVisibleSeed, LedgerDriverConfig.SpikeW4Copy, LedgerDriverConfig.SpikeSurvey })
        {
            Assert.True(LedgerDriverConfig.IsValidVisible(spike, null, null, null));
            Assert.False(LedgerDriverConfig.IsValidVisible(spike, "1", null, null));
        }
    }

    [Fact]
    public void TheGuardedLoaderAcceptsTheVisibleRunOnlyAsTheVisibleCheckLaunchesIt()
    {
        var scratch = Path.Combine(Path.GetTempPath(), "if-visible-" + Guid.NewGuid().ToString("N"));
        try
        {
            var run = Guid.NewGuid();
            var folder = Path.Combine(scratch, "artifacts", "se2-playtests", run.ToString("N"));
            var appData = Path.Combine(folder, "appdata");
            Directory.CreateDirectory(appData);
            File.WriteAllText(Path.Combine(folder, "disposable.marker"), run.ToString("N"));
            var config = Path.Combine(folder, "ledger-probe.json");
            File.WriteAllText(config, $"{{\"RunId\":\"{run:D}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Spike\":\"Visible\"}}");
            var start = "-start:IF-R00-" + run.ToString("N");
            string[] shown = ["-allowMultiple", "-nosplash", "-windowed", "-forceDisableCrashReporting", start, "-appData:" + appData];
            string[] hidden = ["-allowMultiple", "-hiddenWindow", "-forceDisableCrashReporting", start, "-appData:" + appData];

            var loaded = LedgerDriverConfig.TryLoadGuarded(config, shown, ledgerVisible: "1");
            Assert.NotNull(loaded);
            Assert.Equal(LedgerDriverConfig.SpikeVisible, loaded!.Spike);
            Assert.Null(loaded.SaveName);
            Assert.Null(LedgerDriverConfig.TryLoadGuarded(config, shown));
            Assert.Null(LedgerDriverConfig.TryLoadGuarded(config, hidden, ledgerVisible: "1"));
            Assert.Null(LedgerDriverConfig.TryLoadGuarded(config, shown, ledgerDebug: "1", ledgerVisible: "1"));
            Assert.Null(LedgerDriverConfig.TryLoadGuarded(config, shown, ledgerPanel: "1", ledgerVisible: "1"));
            Assert.Null(LedgerDriverConfig.TryLoadGuarded(config, ["-allowMultiple", "-nosplash", "-windowed", "-forceDisableCrashReporting",
                "-start:IF-R00-" + Guid.NewGuid().ToString("N"), "-appData:" + appData], ledgerVisible: "1"));

            // The seed is an ordinary hidden survey launch: the flag refuses it.
            File.WriteAllText(config, $"{{\"RunId\":\"{run:D}\",\"Steps\":0,\"Fill\":false,\"Initialize\":true,\"SaveName\":\"IF-R00-{run:N}\",\"Spike\":\"VisibleSeed\"}}");
            string[] seed = ["-allowMultiple", "-hiddenWindow", "-forceDisableCrashReporting", LedgerDriverConfig.FixtureContentStart, "-appData:" + appData];
            Assert.NotNull(LedgerDriverConfig.TryLoadGuarded(config, seed));
            Assert.Null(LedgerDriverConfig.TryLoadGuarded(config, seed, ledgerVisible: "1"));
            Assert.Null(LedgerDriverConfig.TryLoadGuarded(config, ["-allowMultiple", "-windowed", "-forceDisableCrashReporting", LedgerDriverConfig.FixtureContentStart,
                "-appData:" + appData]));
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
    }

    [Fact]
    public void OnlyTheVisibleRunPublishesStateAndReadsRequests()
    {
        var scratch = Path.Combine(Path.GetTempPath(), "if-visible-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var report = Path.Combine(scratch, "ledger-observations.jsonl");
            var visible = LedgerDriverConfig.ForContract(report, 0, initialize: false, spike: LedgerDriverConfig.SpikeVisible);
            var seed = LedgerDriverConfig.ForContract(report, 0, spike: LedgerDriverConfig.SpikeVisibleSeed);
            var state = Path.Combine(scratch, LedgerDriverConfig.VisibleStateName);
            var request = Path.Combine(scratch, LedgerDriverConfig.VisibleRequestName);

            Assert.False(seed.WriteVisibleState("{}"));
            Assert.False(File.Exists(state));
            Assert.True(visible.WriteVisibleState("{\"seq\":1}"));
            Assert.True(visible.WriteVisibleState("{\"seq\":2}"));
            Assert.Equal("{\"seq\":2}", File.ReadAllText(state));
            Assert.False(File.Exists(state + ".tmp"));
            Assert.False(visible.WriteVisibleState(new string('x', LedgerDriverConfig.MaxVisibleStateChars + 1)));

            Assert.Null(visible.ReadVisibleRequest());
            File.WriteAllText(request, "{\"Seq\":1,\"Op\":\"haul\",\"Units\":30}");
            Assert.Equal("{\"Seq\":1,\"Op\":\"haul\",\"Units\":30}", visible.ReadVisibleRequest());
            Assert.Null(seed.ReadVisibleRequest());
            File.WriteAllText(request, new string(' ', LedgerDriverConfig.MaxVisibleRequestBytes + 1));
            Assert.Null(visible.ReadVisibleRequest());
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    [Fact]
    public void TheDriverRoutesOnlyVisibleSpikesToTheVisibleProbe()
    {
        var plugin = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.LedgerDriver", "LedgerDriverPlugin.cs")).ReplaceLineEndings("\n");
        Assert.Contains("if (LedgerDriverConfig.IsVisibleSpike(cfg.Spike))\n                lock (gate) probe = spikeProbe ??= LedgerVisibleProbes.Create(cfg, state, server, () => StartSave(server));\n" +
            "            else if (LedgerDriverConfig.IsW4Spike(cfg.Spike))", plugin, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(plugin, @"LedgerVisibleProbes\.Create\("));
        Assert.Single(Regex.Matches(plugin, @"new LedgerVisibleProbe\("));
        Assert.Single(Regex.Matches(plugin, @"Environment\.GetEnvironmentVariable\(""IF_R00_LEDGER_VISIBLE""\)"));
        Assert.True(plugin.IndexOf("state.InitializeForWorld(context", StringComparison.Ordinal) <
            plugin.IndexOf("LedgerVisibleProbes.Create(cfg, state, server", StringComparison.Ordinal));
        var tests = File.ReadAllText(Path.Combine(Repo(), "tests", "IndustrialFrontier.SE2.ContractTests", "IndustrialFrontier.SE2.ContractTests.csproj"));
        Assert.DoesNotContain("LedgerVisible", tests);
    }

    [Fact]
    public void TheVisibleProbeWritesOnlyThroughItsAdaptersBehindItsModeGuardsAndNeverTrades()
    {
        var probe = Probe();
        var ui = Ui();
        var code = ProbeSourceScan.Mask(probe);
        foreach (var source in new[] { probe, ui })
            Assert.DoesNotMatch(new Regex(@"HarmonyLib|System\.Reflection|BindingFlags|GetField\(|GetMethod\(|Activator\.|SaveGame|Steam|HttpClient|Socket|-enableMultiplayer"), source);
        // No direct engine write: grids, blocks, inventories and transforms change only through the two Dev adapters.
        Assert.DoesNotMatch(new Regex(@"GridsNeedSupport\s*=[^=>]|SetGridMotion\(|AddBlockToGrid\(|new GridBuilder\(|(?<!LedgerSpikeNative)\.RemoveBlock\(|AddItem\w*\(|RemoveItem\w*\(|TryAdd\w*\(|TryRemove\w*\(|Transfer\w*\(|ModifyCredits|\.Data\.Teleport\(|RequestConnect|RequestDisconnect|TrySetPilot|\.OB<|\.Enabled\s*=[^=]|TryConnect\(|TryDisconnect\(|RequestDeath|RequestRespawn|RequestCharacterSpawnAsync|DoDamage"), probe);
        Assert.Equal(["LedgerSpikeNative.Deposit(", "LedgerSpikeNative.Dock(", "LedgerSpikeNative.RemoveBlock(", "LedgerSpikeNative.SpawnBlocks(", "LedgerSpikeNative.Undock(",
                "LedgerSpikeNative.Withdraw("],
            Regex.Matches(probe, @"(?<!new )LedgerSpikeNative\.\w+\(").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["DevCharacterPlacement.Teleport("],
            Regex.Matches(probe, @"DevCharacterPlacement\.\w+\(").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotMatch(new Regex(@"VoxelStorage\w*\.Write|WriteRange|ModifyVoxel|VoxelOperation|CutOut|FillShape"), probe);
        Assert.Empty(Regex.Matches(probe, @"\w+\.Apply\("));
        // No host, no ledger command, no settings write: every set-up, bind and trade is the player's click on the panel.
        Assert.DoesNotMatch(new Regex(@"ExchangeHost|\.Submit\w*\(|ExchangeConfirmation|StationOrder\(|LedgerCaller|LedgerCommandContext|ApplyStationTrade|InitializeForWorld|TryTick|EconomyScheduler|state\.\w*(SetUp|Bind|Trade|Acknowledge|Initialize|Advance)\w*\("), code);
        Assert.DoesNotMatch(new Regex(@"PlayerDiagnostics\.Settings\s*=[^=]|SaveSettings|SetExchangeTrading|File\.|Directory\.|TryToggleLedgerPanel"), code);
        Assert.Contains("private readonly IExchangePortProvider provider = LifecyclePlugin.DevExchangeProvider;", probe);
        Assert.DoesNotContain("RetailExchangePortProvider", probe);
        // The state and request files go only through the config's guarded helpers.
        Assert.Single(Regex.Matches(probe, @"cfg\.WriteVisibleState\("));
        Assert.Single(Regex.Matches(probe, @"cfg\.ReadVisibleRequest\("));

        // The UI reader only reads: no input, no event, no focus, no scroll, no selection, no setter, no file, no render.
        Assert.DoesNotMatch(new Regex(@"RaiseEvent|AutomationPeer|ISelectionItemProvider|IInvokeProvider|\.Focus\(|ScrollToEnd|ScrollIntoView|\.Offset\s*=[^=]|SelectedIndex\s*=[^=]|SelectedItem\s*=[^=]|IsChecked\s*=[^=]|IsDropDownOpen\s*=[^=]|\.Text\s*=[^=]|Command\.Execute|TakeScreenshot|DumpFrame|File\.|Directory\.|TryToggleLedgerPanel|\.Close\("), ProbeSourceScan.Mask(ui));
        Assert.Contains("Dispatcher.UIThread.Post(Run, DispatcherPriority.Background);", ui, StringComparison.Ordinal);

        // Seed writes: the SURVEY WRITES region, entered only through SurveyTimeline behind the VisibleSeed mode.
        var start = probe.IndexOf("// ==== SURVEY WRITES", StringComparison.Ordinal);
        var end = probe.IndexOf("// ==== END SURVEY WRITES", StringComparison.Ordinal);
        var visibleStart = probe.IndexOf("// ==== VISIBLE WRITES", StringComparison.Ordinal);
        var visibleEnd = probe.IndexOf("// ==== END VISIBLE WRITES", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start && visibleStart > end && visibleEnd > visibleStart);
        ProbeSourceScan.AssertSurveyRegion(probe, ["SurveyTimeline", "Spawn", "SpawnFlight", "BlocksFor", "TeleportTo"], "", 1);
        Assert.Contains("private bool Survey => cfg.Spike is LedgerDriverConfig.SpikeVisibleSeed or LedgerDriverConfig.SpikeFlightSeed;", probe, StringComparison.Ordinal);
        Assert.Contains("private bool Flight => cfg.Spike == LedgerDriverConfig.SpikeFlightSeed;", probe, StringComparison.Ordinal);
        // The B1 ship and dock pads spawn only in FlightSeed: SpawnFlight checks Flight too, and is called only behind it.
        Assert.Contains("if (!Survey || !Flight) return;", probe, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(probe, @"if \(Flight\) SpawnFlight\("));
        // Visible covers the windowed Visible run and the hidden Snapshot run (the same state file and requests); only the
        // windowed run reads the panel.
        Assert.Contains("private bool Visible => LedgerDriverConfig.IsStateSpike(cfg.Spike);", probe, StringComparison.Ordinal);
        Assert.Contains("private bool Watched => cfg.Spike == LedgerDriverConfig.SpikeVisible;", probe, StringComparison.Ordinal);
        Assert.Contains("if (Watched) ui.Observe();", probe, StringComparison.Ordinal);
        Assert.Contains("if (Watched) ui.Read(panel => Write(panel));", probe, StringComparison.Ordinal);
        foreach (Match write in Regex.Matches(probe, @"(LedgerSpikeNative|DevCharacterPlacement)\.\w+\("))
            Assert.True(write.Index > start && write.Index < end || write.Index > visibleStart && write.Index < visibleEnd, write.Value);
        Assert.Single(Regex.Matches(probe[start..end], @"DevCharacterPlacement\.Teleport\("));
        Assert.DoesNotMatch(new Regex(@"Withdraw|Deposit"), probe[start..end]);

        // Visible writes: the VISIBLE WRITES region, every method starting with the Visible guard, entered only through
        // HandleRequest behind the Visible mode; the spawn never runs there.
        var masked = ProbeSourceScan.Mask(probe);
        var methods = ProbeSourceScan.Methods(masked, visibleStart, visibleEnd);
        string[] visibleWriters = ["HandleRequest", "MoveBeside", "Haul", "Teleport", "MoveItems", "RemoveBlock", "RequestDock", "FinishDock"];
        Assert.Equal(visibleWriters, methods.Select(m => m.Name).ToArray());
        Assert.All(methods, m => Assert.Equal("if(!Visible)return", m.FirstStatement));
        var outside = masked[..visibleStart] + masked[visibleEnd..];
        Assert.Single(Regex.Matches(outside, @"(?<![\w.])HandleRequest\s*\("));
        Assert.Single(Regex.Matches(outside, @"(?<![\w.])if\s*\(\s*Visible\s*\)\s*HandleRequest\s*\(\s*\)\s*;"));
        foreach (var name in visibleWriters.Skip(1))
            Assert.DoesNotMatch(new Regex(@"(?<![\w.])" + name + @"\s*\("), outside);
        var region = probe[visibleStart..visibleEnd];
        Assert.DoesNotMatch(new Regex(@"SpawnBlocks|BlocksFor|Spawn\("), region);
        Assert.Equal(2, Regex.Matches(region, @"LedgerSpikeNative\.Withdraw\(").Count);
        Assert.Equal(2, Regex.Matches(region, @"LedgerSpikeNative\.Deposit\(").Count);
        Assert.Equal(2, Regex.Matches(region, @"DevCharacterPlacement\.Teleport\(").Count);
        // One block removal, never in the seed; never a cargo container and never a grid's last block.
        Assert.Single(Regex.Matches(probe, @"LedgerSpikeNative\.RemoveBlock\("));
        var remove = ProbeSourceScan.Method(masked, "RemoveBlock").Body(probe);
        Assert.True(remove.IndexOf("ExchangePorts.CargoBlocks.ContainsKey(", StringComparison.Ordinal) is > 0 and var cargo &&
            remove.IndexOf("if (blocks < 2)", StringComparison.Ordinal) is var last && last > cargo &&
            remove.IndexOf("LedgerSpikeNative.RemoveBlock(", StringComparison.Ordinal) > last);
        // Both ways of taking a link away are watched: read before, act, read again, all in one continuation.
        var dock = ProbeSourceScan.Method(masked, "RequestDock").Body(probe);
        foreach (var (body, act) in new[] { (remove, "LedgerSpikeNative.RemoveBlock(grid, block);"), (dock, "LedgerSpikeNative.Undock(own.Part);") })
            Assert.Matches(new Regex(@"var watch = WatchIsolation\([^;]*;\s*" + Regex.Escape(act) + @"\s*watch\?\.Acted\(\);"), body);
        // A dock request is answered only from the state of both connectors, or by a timeout inside the driver's 20 s wait.
        var finish = ProbeSourceScan.Method(masked, "FinishDock").Body(probe);
        Assert.Contains("if (++request.Agreed < 2) return;", finish, StringComparison.Ordinal);
        Assert.Contains("else if (request.Wall.Elapsed > DockTimeout) error = request.Connect ? \"ConnectTimeout\" : \"DisconnectTimeout\";", finish, StringComparison.Ordinal);
        Assert.Contains("DockTimeout = TimeSpan.FromSeconds(10);", probe, StringComparison.Ordinal);
        Assert.Contains("facts[\"lastRequestSeq\"] = answeredSeq;", probe, StringComparison.Ordinal);
        Assert.Contains("if (dockRequest is null) Answer(detail);", ProbeSourceScan.Method(masked, "HandleRequest").Body(probe), StringComparison.Ordinal);
        // The generic move is bounded the same way: needs the units in the source, deposits only after an exact withdrawal.
        var move = ProbeSourceScan.Method(masked, "MoveItems").Body(probe);
        Assert.Contains("if (units is <= 0 or > MaxHaulUnits || ore is null || source is null || target is null || ReferenceEquals(source, target) ||", move, StringComparison.Ordinal);
        Assert.Contains("if (withdrawn != units || sourceAfter != sourceBefore - units)", move, StringComparison.Ordinal);
        Assert.True(move.IndexOf("WithdrawMismatch", StringComparison.Ordinal) < move.IndexOf("LedgerSpikeNative.Deposit(", StringComparison.Ordinal));
        // The haul is bounded, needs the units in the quarry port, and deposits only after an exact withdrawal.
        var haul = ProbeSourceScan.Method(masked, "Haul").Body(probe);
        Assert.Contains("if (units is <= 0 or > MaxHaulUnits || ore is null || quarry is not { } from || foundry is not { } to || quarryBefore < units || foundryBefore is null)", haul, StringComparison.Ordinal);
        Assert.Contains("var withdrawn = LedgerSpikeNative.Withdraw(from.Inventory, ore, units);", haul, StringComparison.Ordinal);
        Assert.Contains("if (withdrawn != units || quarryAfter != quarryBefore - units)", haul, StringComparison.Ordinal);
        Assert.True(haul.IndexOf("WithdrawMismatch", StringComparison.Ordinal) < haul.IndexOf("LedgerSpikeNative.Deposit(", StringComparison.Ordinal));
        Assert.Contains("var deposited = LedgerSpikeNative.Deposit(to.Inventory, ore, units);", haul, StringComparison.Ordinal);
        // Each request runs once: a sequence number at or below the last one is ignored, and the request JSON is strict.
        var handle = ProbeSourceScan.Method(masked, "HandleRequest").Body(probe);
        Assert.Contains("if (request is null || request.Seq <= lastRequestSeq) return;", handle, StringComparison.Ordinal);
        Assert.Contains("UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow", probe, StringComparison.Ordinal);
        Assert.Equal(["\"connect-ship\"", "\"disconnect-ship\"", "\"dump-port-facts\"", "\"haul\"", "\"move-items\"", "\"remove-block\"", "\"teleport\"", "\"teleport-foundry\"", "\"teleport-quarry\""],
            Regex.Matches(handle, @"case (""[\w-]+""):").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void TheVisibleProbeIsDevOnlyAndForbiddenInThePlayerPackage()
    {
        var root = Repo();
        var props = File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin", "PluginSources.props"));
        Assert.DoesNotContain("LedgerVisible", props);
        var policy = File.ReadAllText(Path.Combine(root, "scripts", "SE2.PlayerPackage.ps1"));
        var types = Regex.Match(policy, @"\$script:IFForbiddenTypes = '([^']+)'");
        Assert.True(types.Success);
        foreach (var type in new[] { "LedgerVisibleProbe", "LedgerVisibleProbes", "LedgerVisibleUi" })
            Assert.Matches(new Regex(types.Groups[1].Value), type);
        Assert.DoesNotMatch(new Regex(types.Groups[1].Value), "LedgerVisibleProbeX");
        var strings = Regex.Match(policy, @"\$script:IFForbiddenStrings = '([^']+)'");
        Assert.True(strings.Success);
        foreach (var text in new[] { "IF_R00_LEDGER_VISIBLE", LedgerDriverConfig.VisibleStateName, LedgerDriverConfig.VisibleRequestName, "if-visible-state/1", "IF_VCHECK_DIR" })
            Assert.Matches(new Regex(strings.Groups[1].Value), text);
        foreach (var name in new[] { "LedgerVisibleProbe*.cs", "LedgerVisibleUi*.cs" })
            Assert.EndsWith(".Dev.cs", Directory.GetFiles(Path.Combine(root, "src", "IndustrialFrontier.SE2.LedgerDriver"), name).Single(), StringComparison.Ordinal);
        // No product source names the visible check's flag or files.
        foreach (var project in new[] { "IndustrialFrontier.SE2.Plugin", "IndustrialFrontier.SE2", "IndustrialFrontier.Core" })
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src", project), "*.cs", SearchOption.AllDirectories)
                         .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]")))
                Assert.DoesNotMatch(new Regex(@"IF_R00_LEDGER_VISIBLE|visible-state|visible-request|LedgerVisible"), File.ReadAllText(file));
    }

    /// <summary>The external driver's pins (seed placement, haul bound) must match the probe's constants.</summary>
    [Fact]
    public void TheDriverPinsMatchTheProbe()
    {
        var probe = Probe();
        double Constant(string name) =>
            Regex.Match(probe, @"internal const (?:long|int|double) " + name + @" = ([\d_]+);") is { Success: true } m
                ? double.Parse(m.Groups[1].Value.Replace("_", "", StringComparison.Ordinal), CultureInfo.InvariantCulture) : throw new InvalidOperationException(name + " not found");
        Assert.True(Constant("FoundryForward") >= Constant("MinSeparationMeters") + 100);
        Assert.Equal(2000, Constant("MinSeparationMeters"));
        var verdicts = File.ReadAllText(Path.Combine(Repo(), "probes", "visible-check", "VisibleCheck.Verdicts.ps1"));
        double Pinned(string name) =>
            Regex.Match(verdicts, @"(?m)^\$script:" + name + @" = ([\d.]+)\s*$") is { Success: true } m
                ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : throw new InvalidOperationException(name + " not found");
        Assert.Equal(Constant("MinSeparationMeters"), Pinned("VCMinSeparationMeters"));
        Assert.True(Pinned("VCTradeUnits") <= Constant("MaxHaulUnits"));
        Assert.Equal(Constant("SeedCharacterMaxMeters"), Pinned("VCNearPortMeters"));
        // The trade fits the fixture: the quarry has the units and the account can pay for them.
        var state = FrontierState.Fixture();
        var quote = FrontierMarket.Quote(state, "quarry", TradeSide.Buy, (long)Pinned("VCTradeUnits"));
        Assert.Null(quote.Error);
        Assert.True(quote.Total < state.Credits);
    }

    private static string Probe() =>
        File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.LedgerDriver", "LedgerVisibleProbe.Dev.cs")).ReplaceLineEndings("\n");

    private static string Ui() =>
        File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.LedgerDriver", "LedgerVisibleUi.Dev.cs")).ReplaceLineEndings("\n");

    private static string Repo()
    {
        var directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Plugin")))
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException();
        return directory;
    }
}
