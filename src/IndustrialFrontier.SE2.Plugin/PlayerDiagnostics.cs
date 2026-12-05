using System.Reflection;

namespace IndustrialFrontier.SE2.Plugin;

/// <summary>
/// R00.5 phase 5: the thin plugin side of player diagnostics. It supplies the real disk, the real folders and
/// this machine's sanitizer context to the engine-free core (DiagnosticsSettings, DiagnosticsLog,
/// BugReportComposer, LedgerDiagnosticsView), and nothing else. BCL only, so it also compiles against the
/// original doubles.
///
/// NOT WIRED YET. Nothing calls this class. The Diagnostics tab and the "Save bug report" button belong in the
/// panel, and the panel's access path (environment variables, F3, the enable gate) is phase 4's to replace; the
/// session log stays the R00 lifecycle log until the harness reads the rotated logs. See
/// docs/releases/R00.5-INSTALLABLE.md, "Phase status".
/// </summary>
internal static class PlayerDiagnostics
{
    internal const string UnknownValue = "unknown";

    internal static string AppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    internal static DiagnosticsPaths DefaultPaths() => DiagnosticsPaths.UnderAppData(AppData);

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
    internal static string? FindGameLog(IDiagnosticsFileSystem files, string appData)
    {
        var folder = Path.Combine(appData, "SpaceEngineers2", "Temp", "Logs");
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
        var composer = new BugReportComposer(files, DefaultPaths(), new DiagnosticsSanitizer(MachineContext()));
        return composer.Compose(snapshot, FindGameLog(files, AppData));
    });
}
