using System.Text.Json;
using IndustrialFrontier.Core;
using Xunit;
namespace IndustrialFrontier.Core.Tests;

public sealed class LabFilePromotionTests
{
    private static IOException Win32(int code) => new("Injected publication failure", unchecked((int)0x80070000) | code);
    private sealed class Files : IDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "if promotion " + Guid.NewGuid().ToString("N"));
        internal string Source => Path.Combine(Root, "next.tmp");
        internal string Target => Path.Combine(Root, "host.json");
        internal Files() { Directory.CreateDirectory(Root); File.WriteAllText(Source, "new"); File.WriteAllText(Target, "old"); }
        public void Dispose() => Directory.Delete(Root, true);
    }

    [Theory]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(1175)]
    public void RetryOnlyKnownWindowsRefusalsWithUnchangedFiles(int code)
    {
        using var f = new Files(); var calls = 0; var delays = new List<int>();
        var count = LabFilePromotion.Replace(f.Source, f.Target, new((source, target) =>
        {
            if (++calls <= 2) throw Win32(code);
            File.Replace(source, target, null);
        }, delays.Add, true));
        Assert.Equal(3, count); Assert.Equal(3, calls); Assert.Equal(new[] { 25, 50 }, delays);
        Assert.Equal("new", File.ReadAllText(f.Target)); Assert.False(File.Exists(f.Source));
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(112, true)]
    [InlineData(1176, true)]
    [InlineData(1177, true)]
    [InlineData(1175, false)]
    public void UnknownPartialAndNonWindowsErrorsAreNeverRetried(int code, bool windows)
    {
        using var f = new Files(); var calls = 0;
        var error = Assert.Throws<LabPromotionException>(() => LabFilePromotion.Replace(f.Source, f.Target,
            new((_, _) => { calls++; throw Win32(code); }, _ => Assert.Fail("Unexpected retry"), windows)));
        Assert.Equal(1, calls); Assert.Equal(Win32(code).HResult, error.HResult);
        Assert.Equal("UnclassifiedPublicationFailure", error.Reason);
        Assert.Equal("old", File.ReadAllText(f.Target)); Assert.Equal("new", File.ReadAllText(f.Source));
        Assert.DoesNotContain(f.Root, error.Message);
    }

    [Fact]
    public void PermanentContentionHasAFiniteBudgetAndKeepsBothFiles()
    {
        using var f = new Files(); var calls = 0; var waits = new List<int>();
        var error = Assert.Throws<LabPromotionException>(() => LabFilePromotion.Replace(f.Source, f.Target,
            new((_, _) => { calls++; throw Win32(1175); }, waits.Add, true)));
        Assert.Equal(LabFilePromotion.MaxAttempts, calls); Assert.Equal(4, error.Attempts);
        Assert.Equal("RetryBudgetExhausted", error.Reason); Assert.Equal(new[] { 25, 50, 75 }, waits);
        Assert.Equal("old", File.ReadAllText(f.Target)); Assert.Equal("new", File.ReadAllText(f.Source));
    }

    [Theory]
    [InlineData("source-change")]
    [InlineData("target-change")]
    [InlineData("source-missing")]
    [InlineData("target-missing")]
    public void ChangedOrMissingBytesStopBeforeASecondPublication(string change)
    {
        using var f = new Files(); var calls = 0;
        var error = Assert.Throws<LabPromotionException>(() => LabFilePromotion.Replace(f.Source, f.Target,
            new((_, _) => { calls++; throw Win32(1175); }, _ =>
            {
                switch (change)
                {
                    case "source-change": File.WriteAllText(f.Source, "different"); break;
                    case "target-change": File.WriteAllText(f.Target, "different"); break;
                    case "source-missing": File.Delete(f.Source); break;
                    case "target-missing": File.Delete(f.Target); break;
                }
            }, true)));
        Assert.Equal(1, calls); Assert.Equal("FilesChangedOrUnreadable", error.Reason);
    }

    [Fact]
    public void FailureAfterPromotionDoesNotRepeatReplacement()
    {
        using var f = new Files(); var calls = 0;
        var error = Assert.Throws<LabPromotionException>(() => LabFilePromotion.Replace(f.Source, f.Target,
            new((source, target) => { calls++; File.Replace(source, target, null); throw Win32(1175); }, _ => { }, true)));
        Assert.Equal(1, calls); Assert.Equal("FilesChangedOrUnreadable", error.Reason);
        Assert.Equal("new", File.ReadAllText(f.Target)); Assert.False(File.Exists(f.Source));
    }

    [Fact]
    public void WindowsSharingHandleCanReleaseWithoutRetryingADomainOperation()
    {
        if (!OperatingSystem.IsWindows()) return; // Actual sharing behavior is covered by the Windows job.
        using var f = new Files();
        using var reader = new FileStream(f.Target, FileMode.Open, FileAccess.Read, FileShare.Read);
        var waits = 0;
        var attempts = LabFilePromotion.Replace(f.Source, f.Target,
            new(Delay: _ => { waits++; reader.Dispose(); }));
        Assert.Equal(2, attempts); Assert.Equal(1, waits); Assert.Equal("new", File.ReadAllText(f.Target));
    }

    [Fact]
    public void DiskWritePreservesStagedBytesAfterAmbiguousReplacementFailure()
    {
        var root = Path.Combine(Path.GetTempPath(), "if failed lab " + Guid.NewGuid().ToString("N"));
        try
        {
            RecoveryLab.Initialize(root, TradeSide.Sell);
            var state = RecoveryLab.Inspect(root); var hostPath = Path.Combine(root, "host.json");
            var proposed = state.Host with { Revision = state.Host.Revision + 1 };
            using (var disk = new LabDisk(root))
                Assert.Throws<LabPromotionException>(() => disk.Write("host.json", proposed,
                    promotion: new((_, target) => { File.Delete(target); throw Win32(1176); }, _ => { }, true)));
            Assert.False(File.Exists(hostPath));
            var staged = Assert.Single(Directory.GetFiles(root, "host.json.*.tmp"));
            Assert.Equal(proposed, JsonSerializer.Deserialize<LabHost>(File.ReadAllText(staged), LabDisk.Json));
            Assert.Throws<FileNotFoundException>(() => RecoveryLab.Run(root));
            Assert.True(File.Exists(staged)); // No automatic restoration from an uncertain file.
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void AccessDeniedAndMissingFilesDoNotBecomeRetryableByLowWordAlone()
    {
        Assert.False(LabFilePromotion.Retryable(new IOException("plain errno", 32), true));
        Assert.False(LabFilePromotion.Retryable(new IOException("other facility", unchecked((int)0x80040020)), true));
        Assert.False(LabFilePromotion.Retryable(Win32(5), true));
        using var f = new Files(); File.Delete(f.Source); var called = false;
        Assert.Throws<FileNotFoundException>(() => LabFilePromotion.Replace(f.Source, f.Target,
            new((_, _) => called = true)));
        Assert.False(called); Assert.Equal("old", File.ReadAllText(f.Target));
    }
}
