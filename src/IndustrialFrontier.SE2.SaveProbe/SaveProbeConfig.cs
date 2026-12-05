using System.Text.Json;
using System.Text.Json.Serialization;

namespace IndustrialFrontier.SE2.SaveProbe;

/// <summary>
/// Mirrors LedgerDriverConfig: entirely under an isolated disposable run directory
/// (artifacts/se2-playtests/&lt;run-guid&gt;/save-probe.json). A guard mismatch yields NO configuration, and the
/// probe then does nothing at all. The only allowed launch loads this run's own save (-start:IF-R00-&lt;RunId&gt;),
/// which the probe saves once, in place, under the same name.
/// </summary>
internal sealed class SaveProbeConfig
{
    public const string FileName = "save-probe.json";
    // The Player LateDeclare launches never load the ledger driver, so the probe reports to the per-launch
    // observation file the harness already watches for "save(Completed|Failed)".
    public const string ReportName = "ledger-observations.jsonl";

    private sealed record Input(Guid RunId, string SaveName);
    private static readonly JsonSerializerOptions Strict = new()
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public Guid RunId { get; }
    public string SaveName { get; }
    private readonly string reportFile;
    private readonly object eventGate = new();

    private SaveProbeConfig(Input input, string reportFile)
    {
        RunId = input.RunId;
        SaveName = input.SaveName;
        this.reportFile = reportFile;
    }

    /// <summary>Returns null unless every private-run guard matches. Never throws.</summary>
    public static SaveProbeConfig? TryLoadGuarded(string? configPath, IReadOnlyList<string> args)
    {
        try { return LoadGuarded(configPath, args); }
        catch (Exception) { return null; }
    }

    private static SaveProbeConfig? LoadGuarded(string? configPath, IReadOnlyList<string> args)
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
        // Validate every path separately, including the appData child: a linked appData folder could otherwise
        // redirect the save to a personal Steam profile.
        var disposableMarker = Path.Combine(root, "disposable.marker");
        var reportFile = Path.Combine(root, ReportName);
        var appData = Path.GetFullPath(Path.Combine(root, "appdata"));
        if (HasReparseAncestor(configPath) || HasReparseAncestor(disposableMarker) ||
            HasReparseAncestor(reportFile) || HasReparseAncestor(appData) || !Directory.Exists(appData))
            return null;
        var input = JsonSerializer.Deserialize<Input>(File.ReadAllText(configPath), Strict);
        if (input is null || input.RunId != folderRunId) return null;
        if (!Guid.TryParseExact(File.ReadAllText(disposableMarker).Trim(), "N", out var markerRunId) || markerRunId != folderRunId)
            return null;
        if (!IsGuardedLaunch(args, appData, input.RunId, input.SaveName)) return null;
        return new SaveProbeConfig(input, reportFile);
    }

    /// <summary>
    /// Hidden, multi-instance, crash reporting off, the one isolated appData, and exactly one start argument, which
    /// loads this run's own save: the probe can only save the world it was launched on, in place.
    /// </summary>
    internal static bool IsGuardedLaunch(IReadOnlyList<string> args, string appData, Guid runId, string? saveName)
    {
        var own = "IF-R00-" + runId.ToString("N");
        var starts = args.Where(a => a.StartsWith("-startContent:", StringComparison.Ordinal) ||
            a.StartsWith("-start:", StringComparison.Ordinal) ||
            a.Equals("-startLast", StringComparison.Ordinal)).ToArray();
        var appDataArgs = args.Where(a => a.StartsWith("-appData:", StringComparison.Ordinal)).ToArray();
        return string.Equals(saveName, own, StringComparison.Ordinal) &&
            args.Contains("-allowMultiple", StringComparer.Ordinal) &&
            args.Contains("-hiddenWindow", StringComparer.Ordinal) &&
            args.Contains("-forceDisableCrashReporting", StringComparer.Ordinal) &&
            starts.Length == 1 && starts[0] == "-start:" + own &&
            appDataArgs.Length == 1 &&
            string.Equals(Path.GetFullPath(appDataArgs[0]["-appData:".Length..].Trim('"')), appData, StringComparison.OrdinalIgnoreCase);
    }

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

    /// <summary>Ordered diagnostic observation; never inside a game save.</summary>
    internal void WriteEvent(string phase, string? errorType, IReadOnlyDictionary<string, object?>? detail = null)
    {
        try
        {
            var data = new Dictionary<string, object?>
            {
                ["phase"] = phase,
                ["errorType"] = errorType,
                ["runId"] = RunId.ToString("N"),
                ["source"] = "saveProbe"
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
