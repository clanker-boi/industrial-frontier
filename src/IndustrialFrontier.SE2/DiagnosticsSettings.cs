using System.Text.Json.Nodes;

namespace IndustrialFrontier.SE2;

/// <summary>
/// The diagnostics part of %APPDATA%\SpaceEngineers2\IndustrialFrontier\settings.json. Verbose logging is
/// off by default and turns itself off again at the next launch unless KeepVerboseOn is set.
/// </summary>
public sealed record DiagnosticsSettings(bool VerboseLogging = false, bool KeepVerboseOn = false)
{
    public const string SectionName = "diagnostics";
    public const int MaxSettingsBytes = SettingsFile.MaxSettingsBytes;

    public static DiagnosticsSettings Default { get; } = new();

    /// <summary>The settings in effect for this launch, and whether the file had to be rewritten to apply the
    /// verbose reset.</summary>
    public sealed record LaunchResult(DiagnosticsSettings Settings, bool ResetVerbose, bool FileWasReadable);

    /// <summary>
    /// Reads settings.json at launch. A missing, oversized or unreadable file gives the defaults and is left
    /// untouched. When verbose logging was on without "keep on", it is switched off here and the file is
    /// rewritten, keeping every other section (such as the hotkey, phase 4) exactly as it was.
    /// </summary>
    public static LaunchResult LoadForLaunch(IDiagnosticsFileSystem files, DiagnosticsPaths paths)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(paths);
        lock (SettingsFile.WriteGate)
        {
            var document = SettingsFile.TryRead(files, paths);
            if (document is null) return new(Default, false, false);
            var stored = FromSection(document[SectionName] as JsonObject);
            if (!stored.VerboseLogging || stored.KeepVerboseOn) return new(stored, false, true);
            var effective = stored with { VerboseLogging = false };
            try { Write(files, paths, document, effective); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return new(effective, true, true);
        }
    }

    /// <summary>Stores these settings from the panel, preserving any other sections of the file. A file that
    /// exists but cannot be parsed is not overwritten (it may be the player's hand edit); this returns false.
    /// The write is atomic (<see cref="SettingsFile.WriteAtomic"/>).</summary>
    public bool Save(IDiagnosticsFileSystem files, DiagnosticsPaths paths) =>
        SettingsFile.TrySaveSection(files, paths, SectionName, ToSection());

    internal static DiagnosticsSettings FromSection(JsonObject? section)
    {
        if (section is null) return Default;
        static bool Flag(JsonObject s, string name) =>
            s[name] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
        return new(Flag(section, "verboseLogging"), Flag(section, "keepVerboseOn"));
    }

    internal JsonObject ToSection() => new()
    {
        ["verboseLogging"] = VerboseLogging,
        ["keepVerboseOn"] = KeepVerboseOn
    };

    private static void Write(IDiagnosticsFileSystem files, DiagnosticsPaths paths, JsonObject document, DiagnosticsSettings settings)
    {
        document[SectionName] = settings.ToSection();
        SettingsFile.WriteAtomic(files, paths, document);
    }
}
