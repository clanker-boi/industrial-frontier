using System.Text.Json;
using System.Text.Json.Serialization;
using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2.LedgerDriver;

/// <summary>
/// Mirrors SessionMarkerConfig: entirely under an isolated disposable run directory
/// (artifacts/se2-playtests/&lt;run-guid&gt;/ledger-probe.json). A guard mismatch yields NO
/// configuration, and the driver then does nothing at all, so the ledger stays default-off.
/// </summary>
internal sealed class LedgerDriverConfig
{
    public const int MaxSteps = 256;
    public const string FileName = "ledger-probe.json";
    public const string ReportName = "ledger-observations.jsonl";

    // Steps: simulated Core commands after load. Fill: seed a near-max ledger on Initialize.
    // Initialize: perform the explicit InitializeForWorld when the save has no ledger (Missing).
    // SaveName: optional, only IF-R00-<RunId>. A loading launch may save under it again, which
    // overwrites the loaded disposable save (the launcher snapshots it between cycles).
    // Plant: optional, FutureVersion or Oversize. Only with -startContent:EmptyWorld, without Fill
    // or Initialize: the fresh world's Missing payload is replaced by a deterministic fixture
    // (LedgerDriverPlants) through ILedgerFixturePlanter, so no binary save is ever edited.
    // Panel: optional, Exercise or Absent (EDGE-016). Only on -startContent:EmptyWorld with Steps 0 and
    // no Fill, Initialize, SaveName or Plant. Exercise requires IF_R00_LEDGER_DEBUG=1 and invokes the
    // registered Debug Menu object's own button methods (LedgerPanelProbe); Absent requires the flag
    // unset and only observes the registry. Neither issues a ledger command of its own.
    // Ui: Probe (Debug Menu), Panel (mod screen), or PanelAbsent (mod screen disabled). Each
    // requires IF_R00_LEDGER_DEBUG=1. Panel additionally requires IF_R00_LEDGER_PANEL=1 and a
    // run-bound save for the post-close metadata check. Other UI probes do not save.
    // Fixture (ADR-008): optional physical fixture script. Only with Steps 0 and no Fill, Plant, Panel, Ui
    // or Perf, single-player, on a fresh SurvivalNOFTUE world (the only content with the EDGE-003 crate;
    // EmptyWorld has no grids) or this run's own save. AllowWrites is the explicit
    // opt-in that requests the default-off write grant for the ONE exact Key; without it every operation
    // is refused FixtureWritesDisabled. Operations may repeat an OperationId on purpose (replay, conflict).
    // Declare (R00.5 phase 3 opt-in spike, docs/integration/OPTIN-SPIKE-RESULT.md): optional. Withhold loads the
    // plugins but never enables the ledger, so the component is not declared for the session (Steps 0; an
    // optional SaveName saves the loaded world once).
    // OnSavedEntry also leaves it disabled and observes the product's declare-on-saved-entry (phase 4): the component
    // is added to the server session builder only when the engine reads a saved ledger entry. EnableFlow (phase 4)
    // leaves it disabled, observes, and starts the product Enable flow (save, arm, reload, initialize, save) on this
    // run's own save (SaveName required, Steps 0). None allows Fill, Initialize, a plant, panel, UI, performance or
    // fixture probe.
    // Spike (R01 W1, docs/integration/R01-SPIKES.md): optional, Survey or Verify. Runs alone (Steps 0, no Fill,
    // Initialize, plant, panel, UI, performance, fixture or declare), single-player, on a fresh SurvivalNOFTUE world
    // (Survey only, the disposable world it may mutate) or this run's own save (Verify only, read-only).
    // AnchorSurvey and AnchorVerify (R01 S8 follow-up) follow the same rules as Survey and Verify.
    // W1bSurvey and W1bVerify (R01 W1b, the W1b case) follow the same rules as Survey and Verify.
    // W2Survey and W2Verify (R01 W2, the W2 case) follow the same rules, with one difference: W2Survey REQUIRES Initialize
    // (the fresh world needs an Active ledger for the Exchange) and every other spike forbids it. W2Verify trades through
    // the product ExchangeHost on this run's own save but never saves.
    // W3Survey, W3Perf, W3Kill and W3Reload (R01 W3, the W3 case) follow the same split: W3Survey is the survey (fresh
    // SurvivalNOFTUE world, REQUIRES Initialize like W2Survey, saves); W3Perf, W3Kill and W3Reload run on this run's own
    // save, trade or measure through the product ExchangeHost and never save (W3Kill is stopped by the runner after its
    // applied trade, so nothing it did may reach the save).
    // W4Survey and W4Copy (R01 W4, the W4 case: the two-station loop) follow the same split: W4Survey is the survey (fresh
    // SurvivalNOFTUE world, REQUIRES Initialize, saves); W4Copy runs on this run's own save (a COPY of the survey's), trades
    // through the product ExchangeHost and never saves.
    // VisibleSeed and Visible (the R01 visible real-input check, probes/visible-check/README.md, never in a default set) follow
    // the same split: VisibleSeed is the survey (fresh SurvivalNOFTUE world, REQUIRES Initialize, places W4's two ports 2.3 km
    // apart with the character beside the quarry port, saves); Visible loads this run's own save (a COPY of the seed) in a
    // VISIBLE window (-windowed, never -hiddenWindow, and only with IF_R00_LEDGER_VISIBLE=1; every other launch keeps
    // -hiddenWindow and the flag unset), never saves, issues no ledger command and builds no host: it only publishes the
    // ledger, ports and panel layout for the external driver (visible-state.json) and runs the Dev teleport and haul
    // stand-ins that driver requests (visible-request.json). Every trade, bind and set-up is the player's click on the panel.
    // FlightSeed (the B1 owner playtest seed, probes/visible-check/OWNER-PLAYTEST.md, never in a default set) is a survey
    // like VisibleSeed (same probe, same ports) that also gives each port a dock connector and parks one small player-owned
    // ship near the quarry port; it saves. Its save is only ever loaded by the released Player package, by hand.
    // Scenario and ScenarioCheck (the generic scenario builder, probes/scenarios/README.md, never in a default set) follow the
    // same split: Scenario is the survey (a fresh EmptyWorld or SurvivalNOFTUE world; Initialize exactly when the plan's
    // ledger is Active) that builds the run folder's scenario-plan.json, records it and saves; ScenarioCheck loads this run's
    // own save (a COPY), re-reads the plan, records it and never saves. Snapshot is the Visible probe's state file and Dev
    // requests on this run's own save, hidden (-hiddenWindow, no UI read), never saved.
    // Economy (R01 N2a, the EconomyTick case): optional, Fresh or Reload. Runs alone (Steps 0, no Fill, Initialize, panel,
    // UI, performance, fixture, declare or spike), single-player, and issues no ledger command: it only samples the
    // product economy tick (FrameTime, Tick, revision, the driver's last result) on the server scene. Fresh needs the
    // Exchange plant on a fresh EmptyWorld and this run's own save; Reload loads that save, unplanted and unsaved.
    // The Exchange plant exists only for Fresh.
    // FrameHistory (opt-in, Test-SE2Lifecycle.ps1 -FrameHistoryGif): turn on the renderer's own frame-history ring at world
    // load and dump it as a GIF into this run's -appData Temp/FrameHistory on request (LedgerFrameHistory). It reads only
    // the game's render target, never the desktop. Ui "Visual" (the PanelVisual case) requires it.
    private sealed record Input(Guid RunId, int Steps, bool Fill, bool Initialize, string? SaveName = null,
        string? Plant = null, string? Panel = null, string? Ui = null, bool Perf = false, FixtureScriptInput? Fixture = null,
        string? Declare = null, bool FrameHistory = false, string? Spike = null, string? Economy = null);
    private static readonly JsonSerializerOptions Strict = new()
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<FixtureDirection>(allowIntegerValues: false) }
    };

    public Guid RunId { get; }
    public int Steps { get; }
    public bool Fill { get; }
    public bool Initialize { get; }
    public string? SaveName { get; }
    public string? Plant { get; }
    public string? Panel { get; }
    public string? Ui { get; }
    public bool Perf { get; }
    public FixtureScriptInput? Fixture { get; }
    public string? Declare { get; }
    public bool FrameHistory { get; }
    public string? Spike { get; }
    public const string SpikeSurvey = "Survey";
    public const string SpikeVerify = "Verify";
    public const string SpikeAnchorSurvey = "AnchorSurvey";
    public const string SpikeAnchorVerify = "AnchorVerify";
    public const string SpikeW1bSurvey = "W1bSurvey";
    public const string SpikeW1bVerify = "W1bVerify";
    public const string SpikeW2Survey = "W2Survey";
    public const string SpikeW2Verify = "W2Verify";
    public const string SpikeW3Survey = "W3Survey";
    public const string SpikeW3Perf = "W3Perf";
    public const string SpikeW3Kill = "W3Kill";
    public const string SpikeW3Reload = "W3Reload";
    public const string SpikeW4Survey = "W4Survey";
    public const string SpikeW4Copy = "W4Copy";
    public const string SpikeVisibleSeed = "VisibleSeed";
    public const string SpikeVisible = "Visible";
    /// <summary>R02 spawned-port spike (docs/integration/R02-SPAWNED-PORT-SPIKE.md): the same split as Survey and Verify.</summary>
    public const string SpikeSpawnSurvey = "SpawnSurvey";
    public const string SpikeSpawnVerify = "SpawnVerify";
    /// <summary>The B1 owner playtest seed (probes/visible-check/OWNER-PLAYTEST.md): VisibleSeed's two ports, each with a
    /// dock connector, plus one small player-owned ship parked near the quarry port. A survey like VisibleSeed.</summary>
    public const string SpikeFlightSeed = "FlightSeed";
    /// <summary>The generic scenario builder (probes/scenarios/README.md): builds the run folder's scenario-plan.json into a
    /// fresh disposable EmptyWorld or SurvivalNOFTUE world, records it and saves. Initialize follows the plan's ledger.</summary>
    public const string SpikeScenario = "Scenario";
    /// <summary>Loads this run's own save (a COPY of the Scenario save), re-reads the same plan, records it, never saves.</summary>
    public const string SpikeScenarioCheck = "ScenarioCheck";
    /// <summary>The hidden snapshot run (Invoke-VisibleCheck.ps1 -Action Hidden): the Visible probe's state file and Dev
    /// requests on this run's own save, with -hiddenWindow and no UI read. Never saves.</summary>
    public const string SpikeSnapshot = "Snapshot";
    /// <summary>The run-folder file the scenario compiler writes for Scenario and ScenarioCheck.</summary>
    public const string ScenarioPlanName = "scenario-plan.json";
    public const int MaxScenarioPlanBytes = 256 * 1024;
    /// <summary>The run-folder file the Visible probe publishes (atomically replaced) for the external visible driver.</summary>
    public const string VisibleStateName = "visible-state.json";
    /// <summary>The run-folder file the external visible driver writes to request one Dev stand-in (teleport or haul).</summary>
    public const string VisibleRequestName = "visible-request.json";
    public const int MaxVisibleRequestBytes = 4096;
    public const int MaxVisibleStateChars = 1 << 20;
    internal static bool IsSurveySpike(string? spike) =>
        spike is SpikeSurvey or SpikeAnchorSurvey or SpikeW1bSurvey or SpikeW2Survey or SpikeW3Survey or SpikeW4Survey or SpikeVisibleSeed or SpikeFlightSeed or
        SpikeScenario or SpikeSpawnSurvey;
    internal static bool IsSpawnSpike(string? spike) => spike is SpikeSpawnSurvey or SpikeSpawnVerify;
    internal static bool IsW2Spike(string? spike) => spike is SpikeW2Survey or SpikeW2Verify;
    internal static bool IsW3Spike(string? spike) => spike is SpikeW3Survey or SpikeW3Perf or SpikeW3Kill or SpikeW3Reload;
    internal static bool IsW4Spike(string? spike) => spike is SpikeW4Survey or SpikeW4Copy;
    internal static bool IsVisibleSpike(string? spike) => spike is SpikeVisibleSeed or SpikeVisible or SpikeFlightSeed or SpikeSnapshot;
    internal static bool IsScenarioSpike(string? spike) => spike is SpikeScenario or SpikeScenarioCheck;
    /// <summary>The spikes that publish visible-state.json and take visible-request.json: Visible (windowed) and Snapshot (hidden).</summary>
    internal static bool IsStateSpike(string? spike) => spike is SpikeVisible or SpikeSnapshot;
    /// <summary>The spikes whose fresh world the driver initializes (an Active ledger for the Exchange): only these, always.</summary>
    internal static bool IsInitializingSpike(string? spike) => spike is SpikeW2Survey or SpikeW3Survey or SpikeW4Survey or SpikeVisibleSeed or SpikeFlightSeed;
    /// <summary>A spike saves exactly when it is a survey: a Verify (W2Verify trades) must never overwrite the survey's save.</summary>
    internal static bool IsValidSpikeSave(string? spike, string? saveName) => spike is null || IsSurveySpike(spike) == saveName is not null;
    internal static bool IsAnchorSpike(string? spike) => spike is SpikeAnchorSurvey or SpikeAnchorVerify;
    internal static bool IsW1bSpike(string? spike) => spike is SpikeW1bSurvey or SpikeW1bVerify;
    public string? Economy { get; }
    public const string EconomyFresh = "Fresh";
    public const string EconomyReload = "Reload";
    public const string DeclareWithhold = "Withhold";
    public const string DeclareOnSavedEntry = "OnSavedEntry";
    // R00.5 phase 4: observe the product's "Enable Industrial Frontier for this world" flow on this run's own save.
    public const string DeclareEnableFlow = "EnableFlow";
    public const string PerfSignalName = "ledger-perf-start.marker";
    /// <summary>The runner's end-of-case GIF request, beside the observations; it holds this run's id.</summary>
    public const string FrameHistorySignalName = "frame-history-end.request";
    /// <summary>The validated isolated appData folder (the run folder's appdata child).</summary>
    public string AppData { get; }
    private readonly string reportFile;
    private readonly object eventGate = new();

    private LedgerDriverConfig(Input input, string reportFile, string appData)
    {
        RunId = input.RunId;
        Steps = input.Steps;
        Fill = input.Fill;
        Initialize = input.Initialize;
        SaveName = input.SaveName;
        Plant = input.Plant;
        Panel = input.Panel;
        Ui = input.Ui;
        Perf = input.Perf;
        Fixture = input.Fixture;
        Declare = input.Declare;
        FrameHistory = input.FrameHistory;
        Spike = input.Spike;
        Economy = input.Economy;
        AppData = appData;
        this.reportFile = reportFile;
    }

    /// <summary>Returns null unless every private-run guard matches. Never throws.</summary>
    public static LedgerDriverConfig? TryLoadGuarded(string? configPath, IReadOnlyList<string> args, string? ledgerDebug = null,
        string? ledgerPanel = null, string? ledgerVisible = null)
    {
        try { return LoadGuarded(configPath, args, ledgerDebug, ledgerPanel, ledgerVisible); }
        catch (Exception) { return null; }
    }

    private static LedgerDriverConfig? LoadGuarded(string? configPath, IReadOnlyList<string> args, string? ledgerDebug, string? ledgerPanel,
        string? ledgerVisible)
    {
        if (string.IsNullOrEmpty(configPath) || !Path.IsPathFullyQualified(configPath)) return null;
        configPath = Path.GetFullPath(configPath);
        var root = Path.GetDirectoryName(configPath)!;
        var parent = Directory.GetParent(root);
        if (Path.GetFileName(configPath) != FileName ||
            !string.Equals(parent?.Name, "se2-playtests", StringComparison.Ordinal) ||
            !string.Equals(parent?.Parent?.Name, "artifacts", StringComparison.Ordinal) ||
            !Guid.TryParseExact(Path.GetFileName(root), "N", out var folderRunId))
            return null;

        // Validate every path separately, including the appData child: a linked appData
        // folder could otherwise redirect writes to a personal Steam profile.
        var disposableMarker = Path.Combine(root, "disposable.marker");
        var reportFile = Path.Combine(root, ReportName);
        var appData = Path.GetFullPath(Path.Combine(root, "appdata"));
        if (HasReparseAncestor(configPath) || HasReparseAncestor(disposableMarker) ||
            HasReparseAncestor(reportFile) || HasReparseAncestor(appData) ||
            !Directory.Exists(appData))
            return null;
        var input = JsonSerializer.Deserialize<Input>(File.ReadAllText(configPath), Strict);
        if (input is null || input.RunId != folderRunId || input.Steps is < 0 or > MaxSteps) return null;
        if (!Guid.TryParseExact(File.ReadAllText(disposableMarker).Trim(), "N", out var markerRunId) ||
            markerRunId != folderRunId)
            return null;
        var fixtureWorld = input.Fixture is not null || input.Spike is not null;
        if (!IsValidVisible(input.Spike, ledgerVisible, ledgerDebug, ledgerPanel)) return null;
        if (!IsGuardedLaunch(args, appData, fixtureWorld, input.Spike == SpikeVisible) ||
            !IsRunBoundStart(args, input.RunId, input.SaveName, fixtureWorld))
            return null;
        if (!IsValidPlant(args, input.Plant, input.Fill, input.Initialize)) return null;
        if (!IsValidPanel(args, input.Panel, ledgerDebug, input.Steps, input.Fill, input.Initialize, input.SaveName, input.Plant)) return null;
        if (!IsValidUi(args, input.Ui, ledgerDebug, input.Steps, input.Fill, input.Initialize, input.SaveName, input.Plant, input.Panel, ledgerPanel)) return null;
        if (input.Perf && !IsValidPerf(args, ledgerPanel, ledgerDebug, input.Steps, input.Fill, input.Initialize,
                input.SaveName, input.Plant, input.Panel, input.Ui)) return null;
        if (!IsValidFixture(args, input.Fixture, input.Steps, input.Fill, input.Plant, input.Panel, input.Ui, input.Perf)) return null;
        if (!IsValidDeclare(args, input.Declare, input.Steps, input.Fill, input.Initialize, input.SaveName, input.Plant,
                input.Panel, input.Ui, input.Perf, input.Fixture is not null)) return null;
        if (!IsValidFrameHistory(input.Ui, input.FrameHistory)) return null;
        if (!IsValidSpike(args, input.Spike, input.RunId, input.Steps, input.Fill, input.Initialize, input.Plant, input.Panel, input.Ui,
                input.Perf, input.Fixture is not null, input.Declare)) return null;
        if (!IsValidSpikeSave(input.Spike, input.SaveName)) return null;
        if (!IsValidEconomy(args, input.Economy, input.RunId, input.Steps, input.Fill, input.Initialize, input.SaveName, input.Plant,
                input.Panel, input.Ui, input.Perf, input.Fixture is not null, input.Declare, input.Spike)) return null;
        return new LedgerDriverConfig(input, reportFile, appData);
    }

    public const string FixtureContentStart = "-startContent:SurvivalNOFTUE";

    /// <summary>
    /// The fresh-content start a launch may use: EmptyWorld, or SurvivalNOFTUE only for a fixture script.
    /// </summary>
    internal static bool IsFreshStart(string start, bool fixtureWorld) =>
        start == "-startContent:EmptyWorld" || (fixtureWorld && start == FixtureContentStart);

    /// <summary>
    /// The visible flag (IF_R00_LEDGER_VISIBLE) is exactly "1" for the Visible spike and unset for every other run; a visible
    /// run also has neither the Debug Menu nor the panel-probe flag, so the shipped panel and its hotkey are the only UI.
    /// </summary>
    internal static bool IsValidVisible(string? spike, string? ledgerVisible, string? ledgerDebug, string? ledgerPanel) =>
        spike == SpikeVisible
            ? ledgerVisible == "1" && ledgerDebug is null && ledgerPanel is null
            : ledgerVisible is null;

    /// <summary>
    /// Every guarded launch has -allowMultiple, -forceDisableCrashReporting, one start and this run's -appData. A hidden run
    /// (every run but the Visible spike) has -hiddenWindow; the visible run has -windowed and never -hiddenWindow.
    /// </summary>
    internal static bool IsGuardedLaunch(IReadOnlyList<string> args, string appData, bool fixtureWorld = false, bool visible = false)
    {
        var starts = args.Where(a => a.StartsWith("-startContent:", StringComparison.Ordinal) ||
            a.StartsWith("-start:", StringComparison.Ordinal) ||
            a.Equals("-startLast", StringComparison.Ordinal)).ToArray();
        var appDataArgs = args.Where(a => a.StartsWith("-appData:", StringComparison.Ordinal)).ToArray();
        return args.Contains("-allowMultiple", StringComparer.Ordinal) &&
            (visible
                ? !args.Contains("-hiddenWindow", StringComparer.OrdinalIgnoreCase) && args.Contains("-windowed", StringComparer.Ordinal)
                : args.Contains("-hiddenWindow", StringComparer.Ordinal)) &&
            args.Contains("-forceDisableCrashReporting", StringComparer.Ordinal) &&
            starts.Length == 1 &&
            (IsFreshStart(starts[0], fixtureWorld) ||
                (starts[0].StartsWith("-start:IF-R00-", StringComparison.Ordinal) &&
                 starts[0].Length == "-start:IF-R00-".Length + 32 &&
                 starts[0]["-start:IF-R00-".Length..].All(Uri.IsHexDigit))) &&
            appDataArgs.Length == 1 &&
            string.Equals(Path.GetFullPath(appDataArgs[0]["-appData:".Length..].Trim('"')), appData,
                StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Binds the single start argument and optional save name to this run directory: the start is
    /// EmptyWorld (or SurvivalNOFTUE for a fixture script) or exactly IF-R00-&lt;RunId&gt;, and any save is
    /// exactly IF-R00-&lt;RunId&gt;.
    /// </summary>
    internal static bool IsRunBoundStart(IReadOnlyList<string> args, Guid runId, string? saveName, bool fixtureWorld = false)
    {
        var own = "IF-R00-" + runId.ToString("N");
        var starts = args.Where(a => a.StartsWith("-startContent:", StringComparison.Ordinal) ||
            a.StartsWith("-start:", StringComparison.Ordinal)).ToArray();
        if (starts.Length != 1) return false;
        if (saveName is not null && !string.Equals(saveName, own, StringComparison.Ordinal)) return false;
        return IsFreshStart(starts[0], fixtureWorld) || starts[0] == "-start:" + own;
    }

    /// <summary>
    /// A plant is a known fixture name, only on a fresh EmptyWorld start and never combined with
    /// Fill or Initialize, so it can only ever stand in for a Missing payload of a new world.
    /// </summary>
    internal static bool IsValidPlant(IReadOnlyList<string> args, string? plant, bool fill, bool initialize)
    {
        if (plant is null) return true;
        if (!LedgerDriverPlants.IsKnown(plant) || fill || initialize) return false;
        var starts = args.Where(a => a.StartsWith("-startContent:", StringComparison.Ordinal) ||
            a.StartsWith("-start:", StringComparison.Ordinal)).ToArray();
        return starts.Length == 1 && starts[0] == "-startContent:EmptyWorld";
    }

    public const string PanelExercise = "Exercise";
    public const string PanelAbsent = "Absent";

    /// <summary>
    /// A panel probe is Exercise (debug flag exactly "1") or Absent (flag unset), only on a fresh
    /// single-player EmptyWorld start, and never with scripted steps, Fill, Initialize, a save or a plant:
    /// the panel's own buttons are then the only route to a ledger command in that process.
    /// </summary>
    internal static bool IsValidPanel(IReadOnlyList<string> args, string? panel, string? ledgerDebug, int steps,
        bool fill, bool initialize, string? saveName, string? plant)
    {
        if (panel is null) return true;
        var flagMatches = panel switch
        {
            PanelExercise => ledgerDebug == "1",
            PanelAbsent => ledgerDebug is null,
            _ => false
        };
        if (!flagMatches || steps != 0 || fill || initialize || saveName is not null || plant is not null) return false;
        if (args.Contains("-enableMultiplayer", StringComparer.OrdinalIgnoreCase)) return false;
        var starts = args.Where(a => a.StartsWith("-startContent:", StringComparison.Ordinal) ||
            a.StartsWith("-start:", StringComparison.Ordinal)).ToArray();
        return starts.Length == 1 && starts[0] == "-startContent:EmptyWorld";
    }

    public const string UiProbe = "Probe";
    public const string UiPanel = "Panel";
    public const string UiPanelAbsent = "PanelAbsent";
    /// <summary>Opens the mod panel, visits every tab and scrolls Diagnostics, dumping a GIF at each point. No command, no save.</summary>
    public const string UiVisual = "Visual";
    /// <summary>Checks that the open panel turns the HUD toolbar input context off and the hotkey path still closes it. No command, no save.</summary>
    public const string UiInput = "Input";

    /// <summary>
    /// UI probes use a fresh single-player EmptyWorld without scripted steps, Fill, Initialize,
    /// a plant or a registry-only probe. The screen's buttons are the sole path to ledger commands.
    /// </summary>
    internal static bool IsValidUi(IReadOnlyList<string> args, string? ui, string? ledgerDebug, int steps,
        bool fill, bool initialize, string? saveName, string? plant, string? panel, string? ledgerPanel = null)
    {
        if (ui is null) return true;
        var modeAdmitted = ui switch
        {
            UiPanel => ledgerPanel == "1" && saveName is not null,
            UiProbe or UiPanelAbsent => ledgerPanel is null && saveName is null,
            UiVisual or UiInput => ledgerPanel == "1" && saveName is null,
            _ => false
        };
        if (!modeAdmitted || ledgerDebug != "1" || panel is not null) return false;
        if (steps != 0 || fill || initialize || plant is not null) return false;
        if (args.Contains("-enableMultiplayer", StringComparer.OrdinalIgnoreCase)) return false;
        var starts = args.Where(a => a.StartsWith("-startContent:", StringComparison.Ordinal) ||
            a.StartsWith("-start:", StringComparison.Ordinal)).ToArray();
        return starts.Length == 1 && starts[0] == "-startContent:EmptyWorld";
    }

    /// <summary>Frame history may accompany any guarded run; the Visual panel probe exists only to record it.</summary>
    internal static bool IsValidFrameHistory(string? ui, bool frameHistory) => ui != UiVisual || frameHistory;

    private static bool HasReparseAncestor(string path)
    {
        for (string? scan = path; scan is not null; scan = Path.GetDirectoryName(scan))
        {
            if ((File.Exists(scan) || Directory.Exists(scan)) &&
                (File.GetAttributes(scan) & FileAttributes.ReparsePoint) != 0)
                return true;
            if (Path.GetDirectoryName(scan) is null) break;
        }
        return false;
    }

    internal static bool IsValidPerf(IReadOnlyList<string> args, string? ledgerPanel, string? ledgerDebug, int steps,
        bool fill, bool initialize, string? saveName, string? plant, string? panel, string? ui) =>
        ledgerPanel == "1" && ledgerDebug is null && steps == 0 && !fill && !initialize &&
        saveName is null && plant is null && panel is null && ui is null &&
        args.Contains("-startContent:EmptyWorld", StringComparer.Ordinal) &&
        !args.Contains("-enableMultiplayer", StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Opt-in spike: Withhold runs no steps; OnSavedEntry may. Either may save its own run save. Neither combines
    /// with Fill, Initialize, a plant, panel, UI, performance or fixture probe, or multiplayer.
    /// </summary>
    internal static bool IsValidDeclare(IReadOnlyList<string> args, string? declare, int steps, bool fill, bool initialize,
        string? saveName, string? plant, string? panel, string? ui, bool perf, bool fixture)
    {
        if (declare is null) return true;
        if (declare is not (DeclareWithhold or DeclareOnSavedEntry or DeclareEnableFlow)) return false;
        if (fill || initialize || plant is not null || panel is not null || ui is not null || perf || fixture) return false;
        if (declare == DeclareWithhold && steps != 0) return false;
        // EnableFlow runs no steps and needs this run's own save: the flow saves it in place and reloads it.
        if (declare == DeclareEnableFlow && (steps != 0 || saveName is null)) return false;
        return !args.Contains("-enableMultiplayer", StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// R01 W1 spike probe: Survey (may mutate) only on a fresh SurvivalNOFTUE world, Verify (read-only) only on this
    /// run's own save. Either runs alone and never in multiplayer. The Anchor, W1b and W2 pairs follow the same split;
    /// W2Survey alone requires Initialize, and W2Verify trades through the product host without saving.
    /// </summary>
    internal static bool IsValidSpike(IReadOnlyList<string> args, string? spike, Guid runId, int steps, bool fill, bool initialize,
        string? plant, string? panel, string? ui, bool perf, bool fixture, string? declare)
    {
        if (spike is null) return true;
        if (spike is not (SpikeSurvey or SpikeVerify or SpikeAnchorSurvey or SpikeAnchorVerify or SpikeW1bSurvey or SpikeW1bVerify or
                SpikeW2Survey or SpikeW2Verify or SpikeW3Survey or SpikeW3Perf or SpikeW3Kill or SpikeW3Reload or SpikeW4Survey or SpikeW4Copy or
                SpikeVisibleSeed or SpikeVisible or SpikeFlightSeed or SpikeScenario or SpikeScenarioCheck or SpikeSnapshot or
                SpikeSpawnSurvey or SpikeSpawnVerify))
            return false;
        // Only W2Survey, W3Survey, W4Survey, VisibleSeed and FlightSeed initialize the fresh world's ledger, and they always do;
        // Scenario initializes it exactly when its plan's ledger is Active (the compiler sets Initialize from the plan).
        if (spike != SpikeScenario && initialize != IsInitializingSpike(spike)) return false;
        if (steps != 0 || fill || plant is not null || panel is not null || ui is not null || perf || fixture ||
            declare is not null) return false;
        if (args.Contains("-enableMultiplayer", StringComparer.OrdinalIgnoreCase)) return false;
        var starts = args.Where(a => a.StartsWith("-startContent:", StringComparison.Ordinal) ||
            a.StartsWith("-start:", StringComparison.Ordinal)).ToArray();
        if (starts.Length != 1) return false;
        if (spike == SpikeScenario) return starts[0] == FixtureContentStart || starts[0] == "-startContent:EmptyWorld";
        return IsSurveySpike(spike)
            ? starts[0] == FixtureContentStart
            : starts[0] == "-start:IF-R00-" + runId.ToString("N");
    }

    /// <summary>
    /// R01 N2a EconomyTick probe: read-only sampling of the product economy tick. Fresh: the Exchange plant on a fresh
    /// EmptyWorld, saving this run's own save. Reload: that save, with no plant and no save. Runs alone, single-player.
    /// The Exchange plant is admitted only here.
    /// </summary>
    internal static bool IsValidEconomy(IReadOnlyList<string> args, string? economy, Guid runId, int steps, bool fill,
        bool initialize, string? saveName, string? plant, string? panel, string? ui, bool perf, bool fixture, string? declare,
        string? spike)
    {
        if (economy is null) return plant != LedgerDriverPlants.Exchange;
        if (economy is not (EconomyFresh or EconomyReload)) return false;
        if (steps != 0 || fill || initialize || panel is not null || ui is not null || perf || fixture || declare is not null ||
            spike is not null) return false;
        if (args.Contains("-enableMultiplayer", StringComparer.OrdinalIgnoreCase)) return false;
        var own = "IF-R00-" + runId.ToString("N");
        var starts = args.Where(a => a.StartsWith("-startContent:", StringComparison.Ordinal) ||
            a.StartsWith("-start:", StringComparison.Ordinal)).ToArray();
        if (starts.Length != 1) return false;
        return economy == EconomyFresh
            ? plant == LedgerDriverPlants.Exchange && saveName == own && starts[0] == "-startContent:EmptyWorld"
            : plant is null && saveName is null && starts[0] == "-start:" + own;
    }

    public const int MaxFixtureOperations = 16;

    /// <summary>
    /// A fixture script names one exact positional key and one item definition, holds 1..16 well-formed
    /// operations, and runs alone: no scripted Core steps, Fill, plant, panel, UI or performance probe,
    /// and never multiplayer. The start is a fresh SurvivalNOFTUE world or this run's own save, never EmptyWorld.
    /// </summary>
    internal static bool IsValidFixture(IReadOnlyList<string> args, FixtureScriptInput? fixture, int steps, bool fill,
        string? plant, string? panel, string? ui, bool perf)
    {
        if (fixture is null) return true;
        if (steps != 0 || fill || plant is not null || panel is not null || ui is not null || perf) return false;
        if (args.Contains("-enableMultiplayer", StringComparer.OrdinalIgnoreCase)) return false;
        if (!FixtureWriteGrant.IsExactKey(fixture.Key)) return false;
        if (fixture.Operations is not { Length: >= 1 and <= MaxFixtureOperations }) return false;
        if (fixture.Operations.Any(o => o is null || FixtureExchange.CheckIntent(o.ToIntent(fixture)) is not null)) return false;
        var starts = args.Where(a => a.StartsWith("-startContent:", StringComparison.Ordinal) ||
            a.StartsWith("-start:", StringComparison.Ordinal)).ToArray();
        return starts.Length == 1 && (starts[0] == FixtureContentStart || starts[0].StartsWith("-start:IF-R00-", StringComparison.Ordinal));
    }

    internal bool NativeSaveSignalReady() => SignalReady(PerfSignalName);

    /// <summary>
    /// Visible spike only: the external driver's request file in this run folder (at most MaxVisibleRequestBytes), or null.
    /// Never follows a reparse point.
    /// </summary>
    internal string? ReadVisibleRequest()
    {
        if (!IsStateSpike(Spike)) return null;
        try
        {
            var path = Path.Combine(Path.GetDirectoryName(reportFile)!, VisibleRequestName);
            if (HasReparseAncestor(path) || !File.Exists(path) || new FileInfo(path).Length > MaxVisibleRequestBytes) return null;
            return File.ReadAllText(path);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Visible spike only: replaces visible-state.json in this run folder atomically (a temporary sibling, then a move), so
    /// the external driver never reads a half-written file. At most MaxVisibleStateChars. Never follows a reparse point.
    /// </summary>
    internal bool WriteVisibleState(string json)
    {
        if (!IsStateSpike(Spike) || json.Length > MaxVisibleStateChars) return false;
        try
        {
            var path = Path.Combine(Path.GetDirectoryName(reportFile)!, VisibleStateName);
            var temporary = path + ".tmp";
            if (HasReparseAncestor(path) || HasReparseAncestor(temporary)) return false;
            File.WriteAllText(temporary, json);
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Scenario and ScenarioCheck only: the scenario compiler's plan file in this run folder (at most MaxScenarioPlanBytes),
    /// or null. Never follows a reparse point.
    /// </summary>
    internal string? ReadScenarioPlan()
    {
        if (!IsScenarioSpike(Spike)) return null;
        try
        {
            var path = Path.Combine(Path.GetDirectoryName(reportFile)!, ScenarioPlanName);
            if (HasReparseAncestor(path) || !File.Exists(path) || new FileInfo(path).Length > MaxScenarioPlanBytes) return null;
            return File.ReadAllText(path);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>True once the runner asked for the end-of-case GIF of THIS run (FrameHistory runs only).</summary>
    internal bool FrameHistoryEndRequested() => FrameHistory && SignalReady(FrameHistorySignalName);

    private bool SignalReady(string name)
    {
        var path = Path.Combine(Path.GetDirectoryName(reportFile)!, name);
        if (HasReparseAncestor(path) || !File.Exists(path)) return false;
        return Guid.TryParseExact(File.ReadAllText(path).Trim(), "N", out var run) && run == RunId;
    }

#if IF_CONTRACT_TESTS
    internal static LedgerDriverConfig ForContract(string reportFile, int steps, bool fill = false,
        bool initialize = true, string? saveName = null, string? plant = null, Guid? runId = null, string? panel = null,
        string? ui = null, string? appData = null, FixtureScriptInput? fixture = null, string? declare = null, bool frameHistory = false,
        string? spike = null, string? economy = null) =>
        new(new Input(runId ?? Guid.NewGuid(), steps, fill, initialize, saveName, plant, panel, ui, false, fixture, declare, frameHistory, spike, economy), reportFile,
            appData ?? Path.Combine(Path.GetDirectoryName(reportFile)!, "appdata"));

    internal static LedgerDriverConfig? ParseForContract(string json, string reportFile)
    {
        var input = JsonSerializer.Deserialize<Input>(json, Strict);
        return input is null ? null : new(input, reportFile, Path.Combine(Path.GetDirectoryName(reportFile)!, "appdata"));
    }
#endif

    /// <summary>
    /// Ordered diagnostic observation; never a persistence ledger and never inside a game save.
    /// Same line format as the SessionMarker observations.
    /// </summary>
    internal void WriteEvent(string phase, string? errorType, IReadOnlyDictionary<string, object?>? detail = null)
    {
        try
        {
            var data = new Dictionary<string, object?>
            {
                ["phase"] = phase,
                ["errorType"] = errorType,
                ["runId"] = RunId.ToString("N")
            };
            if (detail is not null)
                foreach (var (key, value) in detail) data[key] = value;
            data["utc"] = DateTimeOffset.UtcNow;
            lock (eventGate)
                File.AppendAllText(reportFile, JsonSerializer.Serialize(data) + Environment.NewLine);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>One scripted fixture operation. StaleRevision deliberately presents a wrong expected revision.</summary>
internal sealed record FixtureOperationInput(Guid OperationId, FixtureDirection Direction, long Units, decimal UnitPrice,
    long ExpectedBefore, bool StaleRevision = false)
{
    public FixtureIntent ToIntent(FixtureScriptInput script) =>
        new(OperationId, script.Key, script.ItemDefinitionId, Direction, Units, UnitPrice, ExpectedBefore);
}

/// <summary>The ADR-008 fixture script in ledger-probe.json.</summary>
internal sealed record FixtureScriptInput(string Key, string ItemDefinitionId, bool AllowWrites, FixtureOperationInput[] Operations);
