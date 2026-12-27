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

    /// <summary>One lock for every settings.json read-modify-write in this process, so two panel changes made
    /// in quick succession cannot interleave and lose one of them.</summary>
    internal static readonly object WriteGate = new();

    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        // Hand edits: comments and a trailing comma are accepted rather than discarding the whole file.
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>The parsed document, or null when the file is missing, larger than 64 KiB, unreadable, not a
    /// JSON object, or has a repeated key at any depth. Never throws for a bad file.</summary>
    public static JsonObject? TryRead(IDiagnosticsFileSystem files, DiagnosticsPaths paths)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(paths);
        try
        {
            if (!files.FileExists(paths.Settings) || files.GetLength(paths.Settings) > MaxSettingsBytes) return null;
            using var stream = files.OpenRead(paths.Settings);
            if (JsonNode.Parse(stream, documentOptions: ReadOptions) is not JsonObject document) return null;
            // JsonNode builds objects lazily, so a repeated key would only throw at the first lookup, outside
            // this try. Walk the whole tree here so every object is built (and checked) now.
            Materialize(document);
            return document;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or ArgumentException or InvalidOperationException) { return null; }
    }

    private static void Materialize(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var property in obj) Materialize(property.Value);
                break;
            case JsonArray array:
                foreach (var item in array) Materialize(item);
                break;
        }
    }

    /// <summary>Removes temp files a crashed write left next to settings.json. Call once at launch, before any
    /// write. Never throws.</summary>
    public static void DeleteStaleTempFiles(IDiagnosticsFileSystem files, DiagnosticsPaths paths)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(paths);
        lock (WriteGate)
        {
            try
            {
                var prefix = Path.GetFileName(paths.Settings) + TempMarker;
                foreach (var file in files.ListFiles(paths.Root, prefix + "*"))
                {
                    if (!DiagnosticsPaths.IsInside(paths.Root, file) ||
                        !Path.GetFileName(file).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    try { files.DeleteFile(file); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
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
            using (var stream = files.OpenWrite(temp, createNew: true))
            {
                stream.Write(bytes);
                // On disk before the move, so a power cut cannot leave settings.json pointing at empty data.
                if (stream is FileStream file) file.Flush(flushToDisk: true);
                else stream.Flush();
            }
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
        ArgumentNullException.ThrowIfNull(section);
        return TrySaveValue(files, paths, sectionName, section);
    }

    /// <summary>Replaces one top-level value (a section or a flag such as IFExchangeTrading) and keeps everything else
    /// exactly as it was. Same refusals as <see cref="TrySaveSection"/>.</summary>
    public static bool TrySaveValue(IDiagnosticsFileSystem files, DiagnosticsPaths paths, string key, JsonNode value)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        lock (WriteGate)
        {
            JsonObject document;
            try
            {
                if (files.FileExists(paths.Settings))
                {
                    if (TryRead(files, paths) is not { } existing) return false;
                    document = existing;
                }
                else document = new JsonObject();
                document[key] = value;
                WriteAtomic(files, paths, document);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }
}

/// <summary>
/// Every settings.json section the plugin reads at launch (R00.5 phase 4): diagnostics (verbose logging, which
/// resets itself at launch unless "keep on"), compatibility ("Allow on untested build", off by default) and the
/// panel hotkey. IFExchangeTrading is the player's saved trading choice; while it was never written, trading is on
/// only in worlds listed in IFExchangeTradingWorlds (R02: newly enabled worlds, ADR-010 amendment 10) and off in
/// every other world. A missing or unreadable file gives the defaults.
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
    public const string ExchangeTradingKey = "IFExchangeTrading";
    public const string ExchangeTradingWorldsKey = "IFExchangeTradingWorlds";
    /// <summary>The newest entries are kept; a world that drops off goes back to off.</summary>
    public const int MaxTradingDefaultWorlds = 256;

    /// <summary>The saved trading choice: null while the player (or a hand edit) never wrote one; a written value
    /// that is not a literal true counts as "off". A file that cannot be read also gives null, with no listed world,
    /// so trading is off; <see cref="TryReadTrading"/> reads it again before the Enable flow lists a world.</summary>
    public bool? ExchangeTradingChoice { get; init; }

    /// <summary>The saved choice as a flag (false while never written). Gates use
    /// <see cref="ExchangeTradingFor"/>, which adds the per-world default.</summary>
    public bool IFExchangeTrading
    {
        get => ExchangeTradingChoice == true;
        init => ExchangeTradingChoice = value;
    }

    /// <summary>World ledger ids enabled by R02 or later: trading defaults to on there.</summary>
    public IReadOnlyList<Guid> TradingDefaultWorlds { get; init; } = [];

    /// <summary>Whether Exchange trading is on in this world: the saved choice when there is one, else on only for a
    /// listed (newly enabled) world. A world enabled before R02 is never listed, so it stays as it was saved.</summary>
    public bool ExchangeTradingFor(Guid world) =>
        ExchangeTradingChoice ?? (world != Guid.Empty && TradingDefaultWorlds.Contains(world));

    public PlayerSettings WithTradingDefaultWorld(Guid world)
    {
        if (world == Guid.Empty || TradingDefaultWorlds.Contains(world)) return this;
        return this with { TradingDefaultWorlds = TradingDefaultWorlds.Append(world).TakeLast(MaxTradingDefaultWorlds).ToArray() };
    }

    public static PlayerSettings Defaults { get; } = new(DiagnosticsSettings.Default, CompatibilitySettings.Default,
        PanelHotkey.Default, false, false, false, false);

    /// <summary>Reads settings.json once at launch. Writes only to apply the diagnostics verbose reset.</summary>
    public static PlayerSettings LoadForLaunch(IDiagnosticsFileSystem files, DiagnosticsPaths paths)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(paths);
        SettingsFile.DeleteStaleTempFiles(files, paths);
        var launch = DiagnosticsSettings.LoadForLaunch(files, paths);
        var document = SettingsFile.TryRead(files, paths);
        var hotkey = PanelHotkey.FromSection(document?[PanelHotkey.SectionName] as JsonObject, out var custom, out var invalid);
        return new(launch.Settings,
            CompatibilitySettings.FromSection(document?[CompatibilitySettings.SectionName] as JsonObject),
            hotkey, custom, invalid, launch.FileWasReadable, launch.ResetVerbose)
        {
            ExchangeTradingChoice = TradingChoice(document),
            TradingDefaultWorlds = TradingWorlds(document)
        };
    }

    /// <summary>The saved trading keys as the file holds them now. False when the file exists but cannot be read.</summary>
    public static bool TryReadTrading(IDiagnosticsFileSystem files, DiagnosticsPaths paths,
        out bool? choice, out IReadOnlyList<Guid> worlds)
    {
        var document = SettingsFile.TryRead(files, paths);
        choice = TradingChoice(document);
        worlds = TradingWorlds(document);
        return document is not null || !files.FileExists(paths.Settings);
    }

    // An unreadable file has no document: no choice and no listed world, so trading is off.
    private static bool? TradingChoice(JsonObject? document)
    {
        if (document is null) return null;
        if (!document.ContainsKey(ExchangeTradingKey)) return null;
        return document[ExchangeTradingKey] is JsonValue flag && flag.TryGetValue<bool>(out var enabled) && enabled;
    }

    private static IReadOnlyList<Guid> TradingWorlds(JsonObject? document)
    {
        if (document?[ExchangeTradingWorldsKey] is not JsonArray array) return [];
        var worlds = new List<Guid>();
        foreach (var item in array)
            if (item is JsonValue value && value.TryGetValue<string>(out var text) && Guid.TryParse(text, out var id) && id != Guid.Empty) worlds.Add(id);
        return worlds.Count == 0 ? [] : worlds.TakeLast(MaxTradingDefaultWorlds).ToArray();
    }

    /// <summary>Stores the worlds where trading defaults to on. Never writes the choice itself.</summary>
    public static bool SaveTradingDefaultWorlds(IDiagnosticsFileSystem files, DiagnosticsPaths paths, IReadOnlyList<Guid> worlds) =>
        SettingsFile.TrySaveValue(files, paths, ExchangeTradingWorldsKey,
            new JsonArray(worlds.Select(w => (JsonNode?)JsonValue.Create(w.ToString("D"))).ToArray()));

    /// <summary>Stores the "Allow on untested build" choice from the panel.</summary>
    public static bool SaveCompatibility(IDiagnosticsFileSystem files, DiagnosticsPaths paths, CompatibilitySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return SettingsFile.TrySaveSection(files, paths, CompatibilitySettings.SectionName, settings.ToSection());
    }

    /// <summary>Stores the Frontier Exchange trading opt-in (top-level IFExchangeTrading) from the panel. Experimental,
    /// simulated credits; applies to every world once written. The per-world Enable is still required before anything is traded.</summary>
    public static bool SaveExchangeTrading(IDiagnosticsFileSystem files, DiagnosticsPaths paths, bool enabled) =>
        SettingsFile.TrySaveValue(files, paths, ExchangeTradingKey, JsonValue.Create(enabled));
}
