namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// In-memory file system for player-diagnostics tests. It records every path opened for reading and every
/// path written, created or deleted, so tests can prove where diagnostics look and what they change. It
/// never touches the real disk.
/// </summary>
internal sealed class FakeDiagnosticsFileSystem : IDiagnosticsFileSystem
{
    private readonly Dictionary<string, (byte[] Content, DateTime Written)> files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> directories = new(StringComparer.OrdinalIgnoreCase);
    private DateTime clock = new(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);

    public List<string> Reads { get; } = [];
    public List<string> Writes { get; } = [];
    public List<string> Deletes { get; } = [];
    public List<string> CreatedDirectories { get; } = [];
    /// <summary>Extra paths ListFiles returns for a folder, as if a hostile or broken listing leaked them.</summary>
    public Dictionary<string, string[]> InjectedListings { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<string> AllFiles => files.Keys;

    public void Seed(string path, string text) => Seed(path, System.Text.Encoding.UTF8.GetBytes(text));

    public void Seed(string path, byte[] content)
    {
        clock = clock.AddSeconds(1);
        files[Key(path)] = (content, clock);
    }

    public byte[] Content(string path) => files[Key(path)].Content;
    public string Text(string path) => System.Text.Encoding.UTF8.GetString(Content(path));

    public bool FileExists(string path) => files.ContainsKey(Key(path));
    public bool DirectoryExists(string path) => directories.Contains(Key(path)) ||
        files.Keys.Any(f => DiagnosticsPaths.IsInside(path, f));

    public IReadOnlyList<string> ListFiles(string directory, string searchPattern)
    {
        var dir = Key(directory);
        var pattern = "^" + System.Text.RegularExpressions.Regex.Escape(searchPattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        var found = files.Keys.Where(f => string.Equals(Path.GetDirectoryName(f), dir, StringComparison.OrdinalIgnoreCase) &&
            System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        return [.. found, .. InjectedListings.GetValueOrDefault(dir, [])];
    }

    public long GetLength(string path) => files[Key(path)].Content.Length;
    public DateTime GetLastWriteTimeUtc(string path) => files[Key(path)].Written;

    public Stream OpenRead(string path)
    {
        Reads.Add(Key(path));
        if (!files.TryGetValue(Key(path), out var file)) throw new FileNotFoundException(path);
        return new MemoryStream(file.Content, writable: false);
    }

    public Stream OpenWrite(string path, bool createNew)
    {
        if (createNew && FileExists(path)) throw new IOException("exists");
        Writes.Add(Key(path));
        return new Capture(this, Key(path), []);
    }

    public Stream OpenAppend(string path)
    {
        Writes.Add(Key(path));
        return new Capture(this, Key(path), files.TryGetValue(Key(path), out var file) ? file.Content : []);
    }

    public void CreateDirectory(string path)
    {
        CreatedDirectories.Add(Key(path));
        directories.Add(Key(path));
    }

    public void DeleteFile(string path)
    {
        Deletes.Add(Key(path));
        files.Remove(Key(path));
    }

    public List<(string Source, string Destination)> Moves { get; } = [];
    /// <summary>When set, the next MoveFile throws, as a locked or full disk would.</summary>
    public bool FailNextMove { get; set; }

    public void MoveFile(string source, string destination, bool overwrite)
    {
        if (FailNextMove)
        {
            FailNextMove = false;
            throw new IOException("fake move failure");
        }
        if (!files.TryGetValue(Key(source), out var file)) throw new FileNotFoundException(source);
        if (!overwrite && FileExists(destination)) throw new IOException("exists");
        Moves.Add((Key(source), Key(destination)));
        files.Remove(Key(source));
        files[Key(destination)] = file;
    }

    private static string Key(string path) => Path.GetFullPath(path);

    private sealed class Capture(FakeDiagnosticsFileSystem owner, string path, byte[] existing) : MemoryStream
    {
        public override void Flush()
        {
            base.Flush();
            Store();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Store();
            base.Dispose(disposing);
        }

        private void Store() => owner.Seed(path, [.. existing, .. ToArray()]);
    }
}
