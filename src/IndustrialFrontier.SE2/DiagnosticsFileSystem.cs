namespace IndustrialFrontier.SE2;

/// <summary>
/// The only file operations player diagnostics use. The bug-report composer, log rotation and settings take
/// this interface so tests can prove, with a fake, which files they open and where they write.
/// </summary>
public interface IDiagnosticsFileSystem
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    /// <summary>Files directly inside <paramref name="directory"/> (not recursive) that match the pattern.</summary>
    IReadOnlyList<string> ListFiles(string directory, string searchPattern);
    long GetLength(string path);
    DateTime GetLastWriteTimeUtc(string path);
    Stream OpenRead(string path);
    /// <summary>Opens for writing. Fails when <paramref name="createNew"/> is set and the file exists.</summary>
    Stream OpenWrite(string path, bool createNew);
    Stream OpenAppend(string path);
    void CreateDirectory(string path);
    void DeleteFile(string path);
    /// <summary>Moves a file in one step, replacing the destination when <paramref name="overwrite"/> is set.
    /// Settings use it to swap a fully written temp file into place.</summary>
    void MoveFile(string source, string destination, bool overwrite);
}

/// <summary>The real disk. Reads share the file, so a game log that is still being written can be read.</summary>
public sealed class PhysicalDiagnosticsFileSystem : IDiagnosticsFileSystem
{
    public static PhysicalDiagnosticsFileSystem Instance { get; } = new();

    private readonly Action<int> wait;
    public PhysicalDiagnosticsFileSystem() : this(Thread.Sleep) { }
    internal PhysicalDiagnosticsFileSystem(Action<int> wait) => this.wait = wait;

    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);

    public IReadOnlyList<string> ListFiles(string directory, string searchPattern) =>
        Directory.Exists(directory) ? Directory.GetFiles(directory, searchPattern, SearchOption.TopDirectoryOnly) : [];

    public long GetLength(string path) => new FileInfo(path).Length;
    public DateTime GetLastWriteTimeUtc(string path) => File.GetLastWriteTimeUtc(path);

    public Stream OpenRead(string path) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public Stream OpenWrite(string path, bool createNew) =>
        new FileStream(path, createNew ? FileMode.CreateNew : FileMode.Create, FileAccess.Write, FileShare.Read);

    public Stream OpenAppend(string path) =>
        new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
    public void DeleteFile(string path) => File.Delete(path);
    public void MoveFile(string source, string destination, bool overwrite) =>
        SharingRetry.Run(() => File.Move(source, destination, overwrite), wait);
}

/// <summary>
/// Windows refuses a replacing move for a moment while another program (antivirus, the search indexer, an editor)
/// has either file open. Such a refusal changes nothing, so the same move is tried again for about 0.6 s. The
/// last refusal is then thrown unchanged. The destination is never deleted or copied over.
/// </summary>
internal static class SharingRetry
{
    internal static readonly IReadOnlyList<int> DelaysMs = [10, 20, 40, 80, 160, 320];

    public static void Run(Action move, Action<int> wait)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                move();
                return;
            }
            // Access denied, sharing violation and lock violation, as Windows reports them.
            catch (Exception ex) when (attempt < DelaysMs.Count && OperatingSystem.IsWindows() &&
                ex is IOException or UnauthorizedAccessException &&
                (uint)ex.HResult is 0x80070005 or 0x80070020 or 0x80070021)
            {
                wait(DelaysMs[attempt]);
            }
        }
    }
}

/// <summary>
/// The mod's own folder, %APPDATA%\SpaceEngineers2\IndustrialFrontier, and the folders diagnostics use inside
/// it. Diagnostics read and write only under <see cref="Root"/>; the one exception is reading the game log
/// excerpt, which the composer is given explicitly.
/// </summary>
/// <param name="LogsOverride">Dev harness only: a private folder for the session logs instead of Root\logs.</param>
public sealed record DiagnosticsPaths(string Root, string? LogsOverride = null)
{
    public const string SettingsFileName = "settings.json";

    public string Logs => LogsOverride ?? Path.Combine(Root, "logs");
    public string BugReports => Path.Combine(Root, "bug-reports");
    public string Settings => Path.Combine(Root, SettingsFileName);

    /// <summary>The default root under a given ApplicationData folder.</summary>
    public static DiagnosticsPaths UnderAppData(string appData) =>
        new(Path.Combine(appData, "SpaceEngineers2", "IndustrialFrontier"));

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or lies inside it, after
    /// normalizing "..", separators and case. A sibling such as "IndustrialFrontierOld" is not inside.</summary>
    public static bool IsInside(string folder, string path)
    {
        var root = Normalize(folder).TrimEnd('/');
        var candidate = Normalize(path);
        return candidate.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            candidate.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string path) => Path.GetFullPath(path).Replace('\\', '/');
}
