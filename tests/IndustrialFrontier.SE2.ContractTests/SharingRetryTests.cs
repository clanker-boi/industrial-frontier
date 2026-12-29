using System.Text.Json.Nodes;
using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>Real files and real handles. The wait is injected, so no test depends on timing to release a file.</summary>
public sealed class SharingRetryTests : IDisposable
{
    private readonly DiagnosticsPaths paths = new(Path.Combine(Path.GetTempPath(), "if-sharing-" + Guid.NewGuid().ToString("N")));

    public SharingRetryTests()
    {
        Directory.CreateDirectory(paths.Root);
        File.WriteAllText(paths.Settings, "{\"keep\": 1}");
    }

    public void Dispose() => Directory.Delete(paths.Root, true);

    // What a scanner or editor does: read the file without letting anyone replace it.
    private FileStream Hold() => new(paths.Settings, FileMode.Open, FileAccess.Read, FileShare.Read);

    [Fact]
    public void ASettingsWriteSucceedsOnceABriefHolderLetsGo()
    {
        if (!OperatingSystem.IsWindows()) return; // Sharing refusals are Windows behavior; the Windows job covers them.
        using var holder = Hold();
        var waits = 0;
        var files = new PhysicalDiagnosticsFileSystem(milliseconds =>
        {
            waits++;
            holder.Dispose();
            Thread.Sleep(milliseconds);
        });

        Assert.True(SettingsFile.TrySaveValue(files, paths, "added", JsonValue.Create(true)));

        Assert.True(waits >= 1);
        var saved = SettingsFile.TryRead(files, paths)!;
        Assert.True((bool)saved["added"]!);
        Assert.Equal(1, (int)saved["keep"]!);
        Assert.Equal([paths.Settings], Directory.GetFiles(paths.Root));
    }

    [Fact]
    public void AFileHeldPastTheLimitFailsAndKeepsTheOldSettings()
    {
        if (!OperatingSystem.IsWindows()) return;
        var before = File.ReadAllText(paths.Settings);
        var waits = new List<int>();
        var files = new PhysicalDiagnosticsFileSystem(waits.Add);
        using var holder = Hold();

        Assert.False(SettingsFile.TrySaveValue(files, paths, "added", JsonValue.Create(true)));

        Assert.Equal(SharingRetry.DelaysMs, waits);
        Assert.Equal(before, File.ReadAllText(paths.Settings));
        Assert.Equal([paths.Settings], Directory.GetFiles(paths.Root)); // the temp file was removed

        var temp = paths.Settings + ".next";
        File.WriteAllText(temp, "new");
        var error = Record.Exception(() => files.MoveFile(temp, paths.Settings, overwrite: true));
        Assert.True(error is IOException or UnauthorizedAccessException, error?.GetType().Name ?? "no exception");
        Assert.Equal("new", File.ReadAllText(temp));
    }

    [Fact]
    public void OtherFailuresAreNotRetried()
    {
        var waits = new List<int>();
        var files = new PhysicalDiagnosticsFileSystem(waits.Add);
        Assert.Throws<FileNotFoundException>(() => files.MoveFile(paths.Settings + ".absent", paths.Settings, overwrite: true));
        Assert.Empty(waits);
    }
}
