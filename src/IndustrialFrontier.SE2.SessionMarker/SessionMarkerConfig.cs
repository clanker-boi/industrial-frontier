using System.Text.Json;
using System.Text.Json.Serialization;

namespace IndustrialFrontier.SE2.SessionMarker;

/// <summary>
/// Entirely under an isolated disposable run directory. Same private fixture contract as the
/// retired native-listener marker probe (artifacts/se2-playtests/&lt;run-guid&gt;/marker-probe.json),
/// but a guard mismatch yields NO configuration rather than an exception: the probe then
/// does nothing at all. FixtureId and Nonce are NOT authenticated native world IDs.
/// </summary>
internal sealed class SessionMarkerConfig
{
    // SaveName is optional: present only for the saving launch (run A), and then only as
    // IF-R00-<this RunId> from -startContent:EmptyWorld. The loading launch (run B) omits it.
    private sealed record Input(Guid RunId, Guid FixtureId, Guid Nonce, int SaveSequence, string? SaveName = null);
    private static readonly JsonSerializerOptions Strict = new()
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public Guid RunId { get; }
    public Guid FixtureId { get; }
    public Guid Nonce { get; }
    public int SaveSequence { get; }
    /// <summary>Disposable save this launch must write, or null when it must not save.</summary>
    public string? SaveName { get; }
    private readonly string reportFile;
    private readonly object eventGate = new();

    private SessionMarkerConfig(Input input, string reportFile)
    {
        RunId = input.RunId;
        FixtureId = input.FixtureId;
        Nonce = input.Nonce;
        SaveSequence = input.SaveSequence;
        SaveName = input.SaveName;
        this.reportFile = reportFile;
    }

    public SessionMarkerRecord FreshRecord() => new(FixtureId, Nonce, SaveSequence);

    /// <summary>Returns null unless every private-run guard matches. Never throws.</summary>
    public static SessionMarkerConfig? TryLoadGuarded(string? configPath, IReadOnlyList<string> args)
    {
        try { return LoadGuarded(configPath, args); }
        catch (Exception) { return null; }
    }

    private static SessionMarkerConfig? LoadGuarded(string? configPath, IReadOnlyList<string> args)
    {
        if (string.IsNullOrEmpty(configPath) || !Path.IsPathFullyQualified(configPath)) return null;
        configPath = Path.GetFullPath(configPath);
        var root = Path.GetDirectoryName(configPath)!;
        var parent = Directory.GetParent(root);
        if (Path.GetFileName(configPath) != "marker-probe.json" ||
            !string.Equals(parent?.Name, "se2-playtests", StringComparison.Ordinal) ||
            !string.Equals(parent?.Parent?.Name, "artifacts", StringComparison.Ordinal) ||
            !Guid.TryParseExact(Path.GetFileName(root), "N", out var folderRunId))
            return null;

        // Validate every path separately, including the appData child: a linked appData
        // folder could otherwise redirect writes to a personal Steam profile.
        var disposableMarker = Path.Combine(root, "disposable.marker");
        var reportFile = Path.Combine(root, "marker-observations.jsonl");
        var appData = Path.GetFullPath(Path.Combine(root, "appdata"));
        if (HasReparseAncestor(configPath) || HasReparseAncestor(disposableMarker) ||
            HasReparseAncestor(reportFile) || HasReparseAncestor(appData) ||
            !Directory.Exists(appData))
            return null;
        var input = JsonSerializer.Deserialize<Input>(File.ReadAllText(configPath), Strict);
        if (input is null || input.RunId != folderRunId ||
            !SessionMarkerRecordCodec.IsValid(new SessionMarkerRecord(input.FixtureId, input.Nonce, input.SaveSequence)))
            return null;
        if (!Guid.TryParseExact(File.ReadAllText(disposableMarker).Trim(), "N", out var markerRunId) ||
            markerRunId != folderRunId)
            return null;
        if (!IsGuardedLaunch(args, appData) || !IsRunBoundStart(args, input.RunId, input.SaveName)) return null;
        return new SessionMarkerConfig(input, reportFile);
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
    /// Binds the single start argument to this run directory: a saving launch starts the
    /// EmptyWorld content and names exactly IF-R00-&lt;RunId&gt;; a loading launch starts exactly
    /// that save and must not save again under its own name.
    /// </summary>
    internal static bool IsRunBoundStart(IReadOnlyList<string> args, Guid runId, string? saveName)
    {
        var own = "IF-R00-" + runId.ToString("N");
        var starts = args.Where(a => a.StartsWith("-startContent:", StringComparison.Ordinal) ||
            a.StartsWith("-start:", StringComparison.Ordinal)).ToArray();
        if (starts.Length != 1) return false;
        if (saveName is not null)
            return string.Equals(saveName, own, StringComparison.Ordinal) &&
                starts[0] == "-startContent:EmptyWorld";
        return starts[0] == "-startContent:EmptyWorld" || starts[0] == "-start:" + own;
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

#if IF_CONTRACT_TESTS
    internal static SessionMarkerConfig ForContract(Guid fixture, Guid nonce, string reportFile, string? saveName = null) =>
        new(new Input(Guid.NewGuid(), fixture, nonce, 1, saveName), reportFile);
#endif

    /// <summary>
    /// Ordered diagnostic observation; never a persistence ledger and never inside a game save.
    /// </summary>
    internal void WriteEvent(string phase, string? errorType, IReadOnlyDictionary<string, object?>? detail = null)
    {
        try
        {
            var data = new Dictionary<string, object?>
            {
                ["phase"] = phase,
                ["errorType"] = errorType,
                ["runId"] = RunId.ToString("N"),
                ["fixtureId"] = FixtureId.ToString("N"),
                ["saveSequence"] = SaveSequence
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
