using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

/// <summary>
/// An immutable copy of the ledger for a bug report, taken from one published <see cref="LedgerSnapshot"/>.
/// It holds only what the snapshot already holds; taking it changes nothing.
/// </summary>
public sealed record BugReportLedger(LedgerSessionMode Mode, WorldLedgerDecodeStatus? InitStatus, long Revision,
    int? SchemaVersion, ReadOnlyMemory<byte>? Payload, WorldLedger? Ledger)
{
    public static BugReportLedger None { get; } = new(LedgerSessionMode.Unloaded, null, -1, null, null, null);

    public static BugReportLedger From(LedgerSnapshot? snapshot)
    {
        if (snapshot is null) return None;
        ReadOnlyMemory<byte>? payload = snapshot.Payload;
        if (payload is null && snapshot.Text is { } text) payload = Encoding.UTF8.GetBytes(text);
        // The STORED schema version: a v1 world read by a v2 build is migrated in memory (Ledger.Version is then 2),
        // but its saved bytes stay v1 until the next accepted command rewrites them.
        return new(snapshot.Mode, snapshot.InitStatus, snapshot.Revision,
            StoredSchemaVersion(payload) ?? snapshot.Ledger?.Version, payload, snapshot.Ledger);
    }

    /// <summary>The top-level "Version" number of a stored ledger payload, or null when the payload is empty,
    /// not a JSON object or has no integer Version. Reads only; never throws.</summary>
    public static int? StoredSchemaVersion(ReadOnlyMemory<byte>? payload)
    {
        if (payload is not { Length: > 0 } bytes) return null;
        try
        {
            var reader = new Utf8JsonReader(bytes.Span, new JsonReaderOptions { MaxDepth = 64 });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var isVersion = reader.ValueTextEquals("Version");
                if (!reader.Read()) return null;
                if (isVersion) return reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var v) ? v : null;
                reader.Skip();
            }
            return null;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>Everything report.json says, captured on the engine queue and composed later on a worker thread.</summary>
public sealed record BugReportSnapshot(
    DateTimeOffset CreatedUtc,
    string ModVersion,
    string Flavor,
    string SourceCommit,
    string BuiltAgainstGame,
    string RunningGame,
    string Compatibility,
    string Runtime,
    string OperatingSystem,
    string SessionType,
    BugReportLedger Ledger,
    DiagnosticsSettings Settings,
    string? PlayerNote = null);

public sealed record BugReportEntry(string Name, byte[] Content)
{
    public string Sha256 => Convert.ToHexString(SHA256.HashData(Content));
}

public sealed record BugReportResult(string ZipPath, IReadOnlyList<BugReportEntry> Entries);

/// <summary>
/// R00.5 player diagnostics: writes one sanitized zip to ...\IndustrialFrontier\bug-reports\. It holds
/// report.json, ledger.json, logs/ (this mod's own plugin logs), game-log-excerpt.txt (matching lines only)
/// and MANIFEST.txt. Every text entry passes through <see cref="DiagnosticsSanitizer"/>.
///
/// Read-only and local: it reads only files inside the mod folder plus the one game log it is handed, refuses
/// any other path, writes only inside bug-reports\, never touches the save or the ledger, and has no network.
/// </summary>
public sealed class BugReportComposer
{
    public const string ReportName = "report.json";
    public const string LedgerName = "ledger.json";
    public const string LogsFolder = "logs/";
    public const string ExcerptName = "game-log-excerpt.txt";
    public const string ManifestName = "MANIFEST.txt";
    public const int MaxExcerptLines = 500;
    public const int MaxExcerptLineChars = 2_000;
    public const int RawPrefixBytes = 4_096;
    public const int MaxNoteChars = 4_000;
    public const int MaxLegacyLogs = DiagnosticsLog.MaxSessions;
    public const string LegacyLogPattern = "lifecycle-*.log";

    public static readonly Regex ExcerptFilter = new("IndustrialFrontier|Plugin|Exception", RegexOptions.CultureInvariant);

    public static readonly IReadOnlyList<string> NeverIncluded =
    [
        "saves, world files and the ledger as stored in a save (ledger.json is decoded from the running session)",
        "screenshots",
        "the full game log (game-log-excerpt.txt holds only matching lines, at most 500)",
        "Steam IDs (SteamID64-shaped numbers and the STEAM_X:Y:Z and [U:1:n] forms are removed)",
        "other plugins' files",
        "environment variables",
        "any file outside the Industrial Frontier folder except the game log excerpt"
    ];

    /// <summary>Persona (display) names cannot be recognised in free text, so the sanitizer does not remove
    /// them; the manifest says so instead of claiming otherwise.</summary>
    public const string PersonaNotice =
        "Steam persona (display) names and other people's names are NOT detected or removed. Check the player note and the game log excerpt before you send this.";

    private readonly IDiagnosticsFileSystem files;
    private readonly DiagnosticsPaths paths;
    private readonly DiagnosticsSanitizer sanitizer;

    public BugReportComposer(IDiagnosticsFileSystem files, DiagnosticsPaths paths, DiagnosticsSanitizer sanitizer)
    {
        this.files = files ?? throw new ArgumentNullException(nameof(files));
        this.paths = paths ?? throw new ArgumentNullException(nameof(paths));
        this.sanitizer = sanitizer ?? throw new ArgumentNullException(nameof(sanitizer));
    }

    public static string ZipNameFor(DateTimeOffset createdUtc, int attempt = 1) =>
        "IF-bugreport-" + createdUtc.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) +
        (attempt > 1 ? "-" + attempt.ToString(CultureInfo.InvariantCulture) : string.Empty) + ".zip";

    /// <summary>Builds the entries and writes the zip. <paramref name="gameLogPath"/> is the current game log, or
    /// null when it was not found; it is the only file outside the mod folder this reads.</summary>
    public BugReportResult Compose(BugReportSnapshot snapshot, string? gameLogPath)
    {
        var entries = BuildEntries(snapshot, gameLogPath);
        files.CreateDirectory(paths.BugReports);
        for (var attempt = 1; attempt <= 100; attempt++)
        {
            var zipPath = Path.Combine(paths.BugReports, ZipNameFor(snapshot.CreatedUtc, attempt));
            if (files.FileExists(zipPath)) continue;
            Stream stream;
            try { stream = files.OpenWrite(zipPath, createNew: true); }
            catch (IOException) when (files.FileExists(zipPath)) { continue; }
            try
            {
                using (stream)
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
                {
                    foreach (var entry in entries)
                    {
                        var item = zip.CreateEntry(entry.Name, CompressionLevel.Optimal);
                        item.LastWriteTime = snapshot.CreatedUtc;
                        using var output = item.Open();
                        output.Write(entry.Content);
                    }
                }
            }
            catch
            {
                try { files.DeleteFile(zipPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                throw;
            }
            return new(zipPath, entries);
        }
        throw new IOException("Too many bug reports with the same timestamp.");
    }

    /// <summary>The bundle's entries in zip order, MANIFEST.txt last. Pure apart from the guarded reads.</summary>
    public IReadOnlyList<BugReportEntry> BuildEntries(BugReportSnapshot snapshot, string? gameLogPath)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var entries = new List<BugReportEntry>
        {
            Text(ReportName, Report(snapshot)),
            Text(LedgerName, Ledger(snapshot.Ledger))
        };
        foreach (var log in PluginLogs())
            entries.Add(Text(LogsFolder + Path.GetFileName(log), ReadTail(log, DiagnosticsLog.MaxSessionBytes)));
        var excerpt = gameLogPath is null ? null : Excerpt(gameLogPath);
        if (excerpt is not null) entries.Add(Text(ExcerptName, excerpt.Value.Text));
        entries.Add(Text(ManifestName, Manifest(snapshot, entries, excerpt)));
        return entries;
    }

    private BugReportEntry Text(string name, string text) => new(name, new UTF8Encoding(false).GetBytes(sanitizer.Sanitize(text)));

    private static string Report(BugReportSnapshot s)
    {
        var note = s.PlayerNote?.Trim() ?? string.Empty;
        if (note.Length > MaxNoteChars) note = note[..MaxNoteChars];
        var ledger = s.Ledger;
        var report = new JsonObject
        {
            ["kind"] = "industrial-frontier-bug-report",
            ["schemaVersion"] = 1,
            ["createdUtc"] = s.CreatedUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            ["mod"] = new JsonObject { ["version"] = s.ModVersion, ["flavor"] = s.Flavor, ["sourceCommit"] = s.SourceCommit },
            ["game"] = new JsonObject
            {
                ["builtAgainst"] = s.BuiltAgainstGame, ["running"] = s.RunningGame, ["compatibility"] = s.Compatibility
            },
            ["runtime"] = s.Runtime,
            ["os"] = s.OperatingSystem,
            ["sessionType"] = s.SessionType,
            ["ledger"] = new JsonObject
            {
                ["mode"] = ledger.Mode.ToString(),
                ["initStatus"] = ledger.InitStatus?.ToString(),
                ["revision"] = ledger.Revision,
                ["schemaVersion"] = ledger.SchemaVersion,
                ["payloadBytes"] = ledger.Payload?.Length,
                ["payloadCapBytes"] = WorldLedgerCodec.MaxPayloadBytes
            },
            ["diagnostics"] = s.Settings.ToSection(),
            ["playerNote"] = note
        };
        return report.ToJsonString(Indented) + "\n";
    }

    private static string Ledger(BugReportLedger ledger)
    {
        var payload = ledger.Payload ?? ReadOnlyMemory<byte>.Empty;
        var result = new JsonObject
        {
            ["mode"] = ledger.Mode.ToString(),
            ["initStatus"] = ledger.InitStatus?.ToString(),
            ["revision"] = ledger.Revision,
            ["schemaVersion"] = ledger.SchemaVersion,
            ["payloadBytes"] = payload.Length,
            ["payloadSha256"] = payload.Length == 0 ? null : Convert.ToHexString(SHA256.HashData(payload.Span))
        };
        if (ledger.Mode is LedgerSessionMode.Rejected or LedgerSessionMode.Quarantined)
        {
            // Unreadable or held data: never decoded here. The first 4 KiB and the hash of the whole payload.
            var prefix = payload.Span[..Math.Min(RawPrefixBytes, payload.Length)];
            result["rawPayloadPrefixBytes"] = prefix.Length;
            result["rawPayloadPrefix"] = Encoding.UTF8.GetString(prefix);
        }
        else if (ledger.Ledger is not null && payload.Length > 0)
        {
            // The payload is the canonical codec JSON; re-parse it so the bundle shows exactly what is saved.
            try { result["ledger"] = JsonNode.Parse(payload.Span); }
            catch (JsonException) { result["ledger"] = null; }
        }
        return result.ToJsonString(Indented) + "\n";
    }

    // This mod's logs only: the rotating session logs, then (until rotation is wired) the R00 lifecycle logs in
    // the mod folder root. Never recursive, never anything else.
    private IReadOnlyList<string> PluginLogs()
    {
        var sessions = DiagnosticsLog.SessionFiles(files, paths).Take(DiagnosticsLog.MaxSessions);
        var legacy = files.ListFiles(paths.Root, LegacyLogPattern)
            .Where(f => DiagnosticsPaths.IsInside(paths.Root, f))
            // Newest first by last write: the names carry a process ID, which says nothing about age.
            .OrderByDescending(f => files.GetLastWriteTimeUtc(f))
            .ThenByDescending(f => Path.GetFileName(f), StringComparer.Ordinal)
            .Take(MaxLegacyLogs);
        return [.. sessions, .. legacy];
    }

    private (string Text, int Matched, int Kept)? Excerpt(string gameLogPath)
    {
        if (!files.FileExists(gameLogPath)) return null;
        var kept = new Queue<string>();
        var matched = 0;
        using (var reader = new StreamReader(Open(gameLogPath, gameLogPath), Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            while (reader.ReadLine() is { } line)
            {
                if (!ExcerptFilter.IsMatch(line)) continue;
                matched++;
                kept.Enqueue(line.Length > MaxExcerptLineChars ? line[..MaxExcerptLineChars] + " [line cut]" : line);
                if (kept.Count > MaxExcerptLines) kept.Dequeue();
            }
        }
        var header = FormattableString.Invariant(
            $"# Lines matching {ExcerptFilter} from the current game log: {matched} matched, the last {kept.Count} kept.\n");
        return (header + string.Join("\n", kept) + (kept.Count > 0 ? "\n" : string.Empty), matched, kept.Count);
    }

    private static string Manifest(BugReportSnapshot snapshot, IReadOnlyList<BugReportEntry> entries,
        (string Text, int Matched, int Kept)? excerpt)
    {
        var text = new StringBuilder();
        text.Append("Industrial Frontier bug report\n");
        text.Append("Created (UTC): ").Append(snapshot.CreatedUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append('\n');
        text.Append("Mod: ").Append(snapshot.ModVersion).Append(' ').Append(snapshot.Flavor).Append('\n');
        text.Append("Nothing in this zip was uploaded. Send it by hand if you choose to.\n\n");
        text.Append("Files (name, bytes, SHA-256):\n");
        foreach (var entry in entries)
            text.Append(FormattableString.Invariant($"  {entry.Name}\t{entry.Content.Length}\t{entry.Sha256}\n"));
        text.Append("  ").Append(ManifestName).Append("\t(this file)\n\n");
        text.Append("Game log excerpt: ").Append(excerpt is { } e
            ? FormattableString.Invariant($"{e.Matched} matching lines, the last {e.Kept} kept.")
            : "not included (no current game log was found).").Append('\n');
        text.Append("Every text file was sanitized: user, AppData, Steam library, home and network (UNC) paths and the machine and user names were replaced with placeholders, and Steam IDs were removed.\n");
        text.Append(PersonaNotice).Append("\n\n");
        text.Append("Deliberately left out:\n");
        foreach (var item in NeverIncluded) text.Append("  - ").Append(item).Append('\n');
        return text.ToString();
    }

    private string ReadTail(string path, long maxBytes)
    {
        using var stream = Open(path, gameLogPath: null);
        var length = stream.CanSeek ? stream.Length : -1;
        if (length > maxBytes)
        {
            stream.Seek(length - maxBytes, SeekOrigin.Begin);
            using var tail = new StreamReader(stream, Encoding.UTF8);
            return "[earlier lines omitted: the file was larger than 5 MB]\n" + tail.ReadToEnd();
        }
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    // The single read gate: the mod folder (never its bug-reports), or exactly the game log handed to Compose.
    private Stream Open(string path, string? gameLogPath)
    {
        var allowed = (DiagnosticsPaths.IsInside(paths.Root, path) && !DiagnosticsPaths.IsInside(paths.BugReports, path)) ||
            (gameLogPath is not null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(gameLogPath), StringComparison.OrdinalIgnoreCase));
        if (!allowed) throw new UnauthorizedAccessException("Bug report refused to read a file outside the Industrial Frontier folder.");
        return files.OpenRead(path);
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
}
