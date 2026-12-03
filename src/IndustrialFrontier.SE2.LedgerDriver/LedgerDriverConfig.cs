using System.Text.Json;
using System.Text.Json.Serialization;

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
    private sealed record Input(Guid RunId, int Steps, bool Fill, bool Initialize, string? SaveName = null,
        string? Plant = null, string? Choose = null, Guid? ExpectedWorldId = null);
    private static readonly JsonSerializerOptions Strict = new()
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public Guid RunId { get; }
    public int Steps { get; }
    public bool Fill { get; }
    public bool Initialize { get; }
    public string? SaveName { get; }
    public string? Plant { get; }
    public string? Choose { get; }
    public Guid? ExpectedWorldId { get; }
    private readonly string reportFile;
    private readonly object eventGate = new();

    private LedgerDriverConfig(Input input, string reportFile)
    {
        RunId = input.RunId;
        Steps = input.Steps;
        Fill = input.Fill;
        Initialize = input.Initialize;
        SaveName = input.SaveName;
        Plant = input.Plant;
        Choose = input.Choose;
        ExpectedWorldId = input.ExpectedWorldId;
        this.reportFile = reportFile;
    }

    /// <summary>Returns null unless every private-run guard matches. Never throws.</summary>
    public static LedgerDriverConfig? TryLoadGuarded(string? configPath, IReadOnlyList<string> args)
    {
        try { return LoadGuarded(configPath, args); }
        catch (Exception) { return null; }
    }

    private static LedgerDriverConfig? LoadGuarded(string? configPath, IReadOnlyList<string> args)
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
        if (!IsGuardedLaunch(args, appData) || !IsRunBoundStart(args, input.RunId, input.SaveName)) return null;
        if (!IsValidPlant(args, input.Plant, input.Fill, input.Initialize)) return null;
        if (!IsValidChoice(input.Choose, input.Initialize, input.Fill, input.Plant)) return null;
        return new LedgerDriverConfig(input, reportFile);
    }

    internal static bool IsGuardedLaunch(IReadOnlyList<string> args, string appData)
    {
        var starts = args.Where(a => a.StartsWith("-startContent:", StringComparison.Ordinal) ||
            a.StartsWith("-start:", StringComparison.Ordinal) ||
            a.Equals("-startLast", StringComparison.Ordinal)).ToArray();
        var appDataArgs = args.Where(a => a.StartsWith("-appData:", StringComparison.Ordinal)).ToArray();
        return args.Contains("-allowMultiple", StringComparer.Ordinal) &&
            args.Contains("-hiddenWindow", StringComparer.Ordinal) &&
            args.Contains("-forceDisableCrashReporting", StringComparer.Ordinal) &&
            starts.Length == 1 &&
            (starts[0] == "-startContent:EmptyWorld" ||
                (starts[0].StartsWith("-start:IF-R00-", StringComparison.Ordinal) &&
                 starts[0].Length == "-start:IF-R00-".Length + 32 &&
                 starts[0]["-start:IF-R00-".Length..].All(Uri.IsHexDigit))) &&
            appDataArgs.Length == 1 &&
            string.Equals(Path.GetFullPath(appDataArgs[0]["-appData:".Length..].Trim('"')), appData,
                StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Binds the single start argument and optional save name to this run directory: the start is
    /// EmptyWorld or exactly IF-R00-&lt;RunId&gt;, and any save is exactly IF-R00-&lt;RunId&gt;.
    /// </summary>
    internal static bool IsRunBoundStart(IReadOnlyList<string> args, Guid runId, string? saveName)
    {
        var own = "IF-R00-" + runId.ToString("N");
        var starts = args.Where(a => a.StartsWith("-startContent:", StringComparison.Ordinal) ||
            a.StartsWith("-start:", StringComparison.Ordinal)).ToArray();
        if (starts.Length != 1) return false;
        if (saveName is not null && !string.Equals(saveName, own, StringComparison.Ordinal)) return false;
        return starts[0] == "-startContent:EmptyWorld" || starts[0] == "-start:" + own;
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

    internal static bool IsValidChoice(string? choose, bool initialize, bool fill, string? plant) =>
        choose is null || (!initialize && plant is null &&
            (choose == "Initialize" || (choose == "Restore" && !fill)));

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

#if IF_CONTRACT_TESTS
    internal static LedgerDriverConfig ForContract(string reportFile, int steps, bool fill = false,
        bool initialize = true, string? saveName = null, string? plant = null, Guid? runId = null,
        string? choose = null, Guid? expectedWorldId = null) =>
        new(new Input(runId ?? Guid.NewGuid(), steps, fill, initialize, saveName, plant, choose, expectedWorldId), reportFile);

    internal static LedgerDriverConfig? ParseForContract(string json, string reportFile)
    {
        var input = JsonSerializer.Deserialize<Input>(json, Strict);
        return input is null ? null : new(input, reportFile);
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
