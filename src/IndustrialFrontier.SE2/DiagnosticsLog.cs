using System.Globalization;
using System.Text;

namespace IndustrialFrontier.SE2;

public enum DiagnosticsLogLevel { Basic, Verbose }

/// <summary>
/// The player's plugin log: one file per session in ...\IndustrialFrontier\logs\, named
/// session-&lt;UTC yyyyMMdd-HHmmss&gt;-&lt;pid&gt;.log so names sort by start time. Starting a session keeps the
/// newest <see cref="MaxSessions"/> session files (this one included) and deletes older ones. A file stops
/// growing at <see cref="MaxSessionBytes"/> with one truncation line. Verbose lines are written only while
/// verbose logging is on. Writes never throw: a full disk or a locked file silently drops the line.
/// The clock is supplied by the caller; this class reads no environment.
/// </summary>
public sealed class DiagnosticsLog
{
    public const int MaxSessions = 5;
    public const long MaxSessionBytes = 5L * 1024 * 1024;
    public const string FilePrefix = "session-";
    public const string FileExtension = ".log";
    public const string TruncatedLine = "[log truncated: this session reached the 5 MB limit]";

    private readonly object gate = new();
    private readonly IDiagnosticsFileSystem files;
    private readonly Func<DateTimeOffset> clock;
    private readonly long maxBytes;
    private long written;
    private bool truncated;
    private volatile bool verbose;

    private DiagnosticsLog(IDiagnosticsFileSystem files, string path, Func<DateTimeOffset> clock, bool verbose, long maxBytes)
    {
        this.files = files;
        Path = path;
        this.clock = clock;
        this.verbose = verbose;
        this.maxBytes = maxBytes;
    }

    public string Path { get; }
    public bool Verbose
    {
        get => verbose;
        set => verbose = value;
    }

    public static string FileNameFor(DateTimeOffset startedUtc, int processId) =>
        FilePrefix + startedUtc.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) +
        "-" + processId.ToString(CultureInfo.InvariantCulture) + FileExtension;

    /// <summary>Creates this session's file name and prunes old sessions. Deletes only session-*.log files
    /// directly inside the logs folder.</summary>
    public static DiagnosticsLog StartSession(IDiagnosticsFileSystem files, DiagnosticsPaths paths, Func<DateTimeOffset> clock,
        int processId, bool verbose, long maxBytes = MaxSessionBytes)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(clock);
        if (maxBytes < 256) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        var path = System.IO.Path.Combine(paths.Logs, FileNameFor(clock(), processId));
        var log = new DiagnosticsLog(files, path, clock, verbose, maxBytes);
        try
        {
            files.CreateDirectory(paths.Logs);
            Prune(files, paths, System.IO.Path.GetFileName(path));
            if (files.FileExists(path)) log.written = files.GetLength(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return log;
    }

    /// <summary>The session files to keep, newest first: the current one plus the newest older ones.</summary>
    public static IReadOnlyList<string> SessionFiles(IDiagnosticsFileSystem files, DiagnosticsPaths paths) =>
        files.ListFiles(paths.Logs, FilePrefix + "*" + FileExtension)
            .Where(f => DiagnosticsPaths.IsInside(paths.Logs, f) && IsSessionName(System.IO.Path.GetFileName(f)))
            .OrderByDescending(f => System.IO.Path.GetFileName(f), StringComparer.Ordinal)
            .ToArray();

    public void Write(string text, DiagnosticsLogLevel level = DiagnosticsLogLevel.Basic)
    {
        if (level == DiagnosticsLogLevel.Verbose && !verbose) return;
        var line = clock().UtcDateTime.ToString("O", CultureInfo.InvariantCulture) +
            (level == DiagnosticsLogLevel.Verbose ? " [verbose] " : " ") + text + Environment.NewLine;
        lock (gate)
        {
            if (truncated) return;
            var bytes = Encoding.UTF8.GetBytes(line);
            if (written + bytes.Length > maxBytes)
            {
                truncated = true;
                bytes = Encoding.UTF8.GetBytes(TruncatedLine + Environment.NewLine);
                if (written + bytes.Length > maxBytes + 256) return;
            }
            try
            {
                using var stream = files.OpenAppend(Path);
                stream.Write(bytes);
                written += bytes.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void Prune(IDiagnosticsFileSystem files, DiagnosticsPaths paths, string current)
    {
        var older = SessionFiles(files, paths)
            .Where(f => !string.Equals(System.IO.Path.GetFileName(f), current, StringComparison.OrdinalIgnoreCase))
            .Skip(MaxSessions - 1);
        foreach (var file in older)
        {
            try { files.DeleteFile(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool IsSessionName(string name)
    {
        // session-yyyyMMdd-HHmmss-<pid>.log
        if (!name.StartsWith(FilePrefix, StringComparison.Ordinal) || !name.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase))
            return false;
        var core = name[FilePrefix.Length..^FileExtension.Length].Split('-');
        return core.Length == 3 && core[0].Length == 8 && core[1].Length == 6 &&
            core.All(part => part.Length > 0 && part.All(char.IsAsciiDigit));
    }
}
