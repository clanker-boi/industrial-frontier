using System.Reflection;

namespace IndustrialFrontier.SE2.Plugin;

/// <summary>
/// R00.5 phase 5/4: the thin plugin side of player diagnostics. It supplies the real disk, the real folders and
/// this machine's sanitizer context to the engine-free core (PlayerSettings, DiagnosticsLog, BugReportComposer,
/// LedgerDiagnosticsView), and holds what the plugin loaded at launch for the panel's Diagnostics and Settings
/// tabs. BCL only, so it also compiles against the original doubles.
///
/// The mod folder follows the game's own -appData:&lt;folder&gt; argument (which replaces
/// %APPDATA%\SpaceEngineers2): &lt;folder&gt;\IndustrialFrontier, otherwise
/// %APPDATA%\SpaceEngineers2\IndustrialFrontier.
/// </summary>
internal static class PlayerDiagnostics
{
    internal const string UnknownValue = "unknown";
    private const string AppDataArgument = "-appData:";

    internal static string AppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    /// <summary>The game's data folder: the -appData: value when the game was started with one, else
    /// %APPDATA%\SpaceEngineers2.</summary>
    internal static string GameDataFolder() => GameDataFolder(Environment.GetCommandLineArgs(), AppData);

    internal static string GameDataFolder(IReadOnlyList<string> args, string appData)
    {
        foreach (var arg in args)
        {
            if (!arg.StartsWith(AppDataArgument, StringComparison.OrdinalIgnoreCase)) continue;
            var value = arg[AppDataArgument.Length..].Trim().Trim('"');
            if (value.Length > 0 && Path.IsPathFullyQualified(value)) return Path.GetFullPath(value);
        }
        return Path.Combine(appData, "SpaceEngineers2");
    }

    internal static DiagnosticsPaths DefaultPaths() => new(Path.Combine(GameDataFolder(), "IndustrialFrontier"));

    /// <summary>What the plugin loaded at launch. Defaults until LifecyclePlugin starts its file log.</summary>
    // Replaced whole by the settings queue (a thread-pool task) and read by the engine queue, the server scene and the UI
    // thread, so every access is a volatile read or write of one immutable record.
    private static PlayerSettings currentSettings = PlayerSettings.Defaults;
    internal static PlayerSettings Settings
    {
        get => Volatile.Read(ref currentSettings);
        set => Volatile.Write(ref currentSettings, value);
    }
    internal static DiagnosticsPaths? Paths { get; set; }
    internal static DiagnosticsLog? SessionLog { get; set; }

    /// <summary>This machine's values for the sanitizer. The Steam library is the one the game runs from.</summary>
    internal static SanitizerContext MachineContext() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        AppData,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        SteamLibraryOf(AppContext.BaseDirectory) is { } library ? [library] : [],
        Environment.MachineName,
        Environment.UserName);

    /// <summary>The library root above "steamapps" in a game path, or null when the path is not in one.</summary>
    internal static string? SteamLibraryOf(string? gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory)) return null;
        var parts = gameDirectory.Replace('\\', '/').TrimEnd('/').Split('/');
        var index = Array.FindLastIndex(parts, p => p.Equals("steamapps", StringComparison.OrdinalIgnoreCase));
        if (index < 1) return null;
        var separator = gameDirectory.Contains('\\') ? "\\" : "/";
        return string.Join(separator, parts, 0, index);
    }

    /// <summary>The newest game log in %APPDATA%\SpaceEngineers2\Temp\Logs, or null. The excerpt is read from
    /// this one file only.</summary>
    internal static string? FindGameLog(IDiagnosticsFileSystem files, string appData) =>
        FindGameLogIn(files, Path.Combine(appData, "SpaceEngineers2"));

    /// <summary>The newest game log in &lt;game data folder&gt;\Temp\Logs, or null.</summary>
    internal static string? FindGameLogIn(IDiagnosticsFileSystem files, string gameDataFolder)
    {
        var folder = Path.Combine(gameDataFolder, "Temp", "Logs");
        try
        {
            return files.ListFiles(folder, "*.log")
                .Where(f => DiagnosticsPaths.IsInside(folder, f))
                .OrderByDescending(files.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Builds the report snapshot from one published ledger snapshot. Call on the engine queue; the
    /// result is immutable and safe to compose on a worker thread.</summary>
    internal static BugReportSnapshot Capture(LedgerSnapshot? ledger, string sessionType, string runningGame,
        DiagnosticsSettings settings, string? playerNote, DateTimeOffset nowUtc)
    {
        var assembly = typeof(PlayerDiagnostics).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? UnknownValue;
        var plus = informational.IndexOf('+');
        string Metadata(string key) => assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)?.Value ?? UnknownValue;
        var os = Environment.OSVersion;
        return new BugReportSnapshot(
            nowUtc,
            plus < 0 ? informational : informational[..plus],
            Metadata("IF.Flavor"),
            plus < 0 ? UnknownValue : informational[(plus + 1)..],
            Metadata("IF.BuiltAgainstGame"),
            string.IsNullOrWhiteSpace(runningGame) ? UnknownValue : runningGame,
            // Phase 6's load-time check of this plugin's IF.* metadata against the running VRage.Core.
            DescribeCompatibility(LedgerRuntime.Compatibility, LedgerRuntime.AllowUntestedBuild),
            Environment.Version.ToString(),
            FormattableString.Invariant($"{os.Platform} {os.Version.Major}.{os.Version.Minor}"),
            string.IsNullOrWhiteSpace(sessionType) ? UnknownValue : sessionType,
            BugReportLedger.From(ledger),
            settings,
            playerNote);
    }

    /// <summary>The report's compatibility line: the phase 6 verdict and whether ledger commands are paused.
    /// Versions only, never a path.</summary>
    internal static string DescribeCompatibility(GameCompatibility compatibility, bool allowUntestedBuild) =>
        $"{compatibility.State} (ledger commands {(compatibility.CommandsPaused(allowUntestedBuild) ? "paused" : "allowed")}" +
        (!compatibility.IsTested && allowUntestedBuild ? ", allow on untested build is on)" : ")");

    /// <summary>Composes and writes the zip off the engine thread. Returns the zip path for the panel.</summary>
    internal static Task<BugReportResult> SaveBugReportAsync(BugReportSnapshot snapshot) => Task.Run(() =>
    {
        var files = PhysicalDiagnosticsFileSystem.Instance;
        var composer = new BugReportComposer(files, Paths ?? DefaultPaths(), new DiagnosticsSanitizer(MachineContext()));
        return composer.Compose(snapshot, FindGameLogIn(files, GameDataFolder()));
    });

    private static readonly object SettingsQueueGate = new();
    private static Task settingsTail = Task.CompletedTask;

    /// <summary>Runs settings changes off the calling thread, one at a time and in the order they were queued,
    /// so a quick on-then-off cannot land on disk as "on". A change that throws is reported, never unobserved.
    /// Returns the task for this change.</summary>
    internal static Task QueueSettingsChange(Action change, Action<string> report)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(report);
        lock (SettingsQueueGate)
        {
            return settingsTail = settingsTail.ContinueWith(_ =>
            {
                try { change(); }
                catch (Exception ex) { report($"Settings change failed ({ex.GetType().Name})."); }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>Turns verbose logging on or off for this session and stores the choice. Returns false when
    /// settings.json could not be written (the session setting still applies).</summary>
    internal static bool SetDiagnostics(DiagnosticsSettings settings)
    {
        if (SessionLog is { } log) log.Verbose = settings.VerboseLogging;
        Settings = Settings with { Diagnostics = settings };
        return settings.Save(PhysicalDiagnosticsFileSystem.Instance, Paths ?? DefaultPaths());
    }

    /// <summary>Applies and stores the "Allow on untested build" choice.</summary>
    internal static bool SetAllowUntestedBuild(bool allow)
    {
        LedgerRuntime.AllowUntestedBuild = allow;
        var compatibility = new CompatibilitySettings(allow);
        Settings = Settings with { Compatibility = compatibility };
        return PlayerSettings.SaveCompatibility(PhysicalDiagnosticsFileSystem.Instance, Paths ?? DefaultPaths(), compatibility);
    }

    /// <summary>Whether Exchange trading is on in the loaded world: every gate reads this.</summary>
    internal static bool ExchangeTrading => Settings.ExchangeTradingFor(LedgerRuntime.LiveWorld);

    /// <summary>R02: trading defaults to on in a world the Enable flow just initialized. A saved choice still wins.
    /// The file is read again first (it may have been unreadable at launch): a saved "off" wins, and an unreadable
    /// file or a failed write keeps trading off.</summary>
    internal static bool DefaultExchangeTradingOn(Guid world)
    {
        var files = PhysicalDiagnosticsFileSystem.Instance;
        var paths = Paths ?? DefaultPaths();
        if (!PlayerSettings.TryReadTrading(files, paths, out var stored, out var worlds)) return false;
        // "Off" from either side wins: the file's, or this session's when its write failed.
        var choice = Settings.ExchangeTradingChoice == false ? false : stored ?? Settings.ExchangeTradingChoice;
        Settings = Settings with { ExchangeTradingChoice = choice };
        var updated = (Settings with { TradingDefaultWorlds = worlds }).WithTradingDefaultWorld(world);
        if (!PlayerSettings.SaveTradingDefaultWorlds(files, paths, updated.TradingDefaultWorlds)) return false;
        Settings = updated;
        return true;
    }

    /// <summary>Applies and stores the Frontier Exchange trading opt-in (experimental, simulated credits). The Exchange
    /// host reads it before every read and submission, so turning it off stops trading at once.</summary>
    internal static bool SetExchangeTrading(bool enabled)
    {
        Settings = Settings with { IFExchangeTrading = enabled };
        return PlayerSettings.SaveExchangeTrading(PhysicalDiagnosticsFileSystem.Instance, Paths ?? DefaultPaths(), enabled);
    }
}
