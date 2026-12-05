using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace IndustrialFrontier.SE2;

/// <summary>
/// settings.json in the mod folder: read, and replaced atomically. A write goes to a new temporary file next to
/// it, which then replaces settings.json in one move, so a crash or a full disk never leaves a half-written
/// file. A file that exists but cannot be read or parsed is never overwritten: it may be the player's hand edit.
/// </summary>
public static class SettingsFile
{
    public const int MaxSettingsBytes = 64 * 1024;
    public const string TempMarker = ".tmp-";

    /// <summary>The parsed document, or null when the file is missing, larger than 64 KiB, unreadable or not
    /// a JSON object.</summary>
    public static JsonObject? TryRead(IDiagnosticsFileSystem files, DiagnosticsPaths paths)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(paths);
        try
        {
            if (!files.FileExists(paths.Settings) || files.GetLength(paths.Settings) > MaxSettingsBytes) return null;
            using var stream = files.OpenRead(paths.Settings);
            return JsonNode.Parse(stream) as JsonObject;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Writes the whole document: temp file first, then one replacing move. Throws IOException or
    /// UnauthorizedAccessException on failure, after removing its temp file.</summary>
    public static void WriteAtomic(IDiagnosticsFileSystem files, DiagnosticsPaths paths, JsonObject document)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(document);
        var bytes = Encoding.UTF8.GetBytes(document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        files.CreateDirectory(paths.Root);
        var temp = paths.Settings + TempMarker + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = files.OpenWrite(temp, createNew: true)) stream.Write(bytes);
            files.MoveFile(temp, paths.Settings, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { if (files.FileExists(temp)) files.DeleteFile(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Replaces one section and keeps every other section exactly as it was. Returns false, writing
    /// nothing, when settings.json exists but cannot be read or parsed, or when the write fails.</summary>
    public static bool TrySaveSection(IDiagnosticsFileSystem files, DiagnosticsPaths paths, string sectionName, JsonObject section)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);
        ArgumentNullException.ThrowIfNull(section);
        JsonObject document;
        try
        {
            if (files.FileExists(paths.Settings))
            {
                if (TryRead(files, paths) is not { } existing) return false;
                document = existing;
            }
            else document = new JsonObject();
            document[sectionName] = section;
            WriteAtomic(files, paths, document);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}

/// <summary>
/// Every settings.json section the plugin reads at launch (R00.5 phase 4): diagnostics (verbose logging, which
/// resets itself at launch unless "keep on"), compatibility ("Allow on untested build", off by default) and the
/// panel hotkey. A missing or unreadable file gives the defaults.
/// </summary>
public sealed record PlayerSettings(
    DiagnosticsSettings Diagnostics,
    CompatibilitySettings Compatibility,
    PanelHotkey Hotkey,
    bool HotkeyIsCustom,
    bool HotkeyInvalid,
    bool FileWasReadable,
    bool ResetVerbose)
{
    public static PlayerSettings Defaults { get; } = new(DiagnosticsSettings.Default, CompatibilitySettings.Default,
        PanelHotkey.Default, false, false, false, false);

    /// <summary>Reads settings.json once at launch. Writes only to apply the diagnostics verbose reset.</summary>
    public static PlayerSettings LoadForLaunch(IDiagnosticsFileSystem files, DiagnosticsPaths paths)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(paths);
        var launch = DiagnosticsSettings.LoadForLaunch(files, paths);
        var document = SettingsFile.TryRead(files, paths);
        var hotkey = PanelHotkey.FromSection(document?[PanelHotkey.SectionName] as JsonObject, out var custom, out var invalid);
        return new(launch.Settings,
            CompatibilitySettings.FromSection(document?[CompatibilitySettings.SectionName] as JsonObject),
            hotkey, custom, invalid, launch.FileWasReadable, launch.ResetVerbose);
    }

    /// <summary>Stores the "Allow on untested build" choice from the panel.</summary>
    public static bool SaveCompatibility(IDiagnosticsFileSystem files, DiagnosticsPaths paths, CompatibilitySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return SettingsFile.TrySaveSection(files, paths, CompatibilitySettings.SectionName, settings.ToSection());
    }
}
