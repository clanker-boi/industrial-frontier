using System.Text.Json;
using IndustrialFrontier.Core;
using Xunit;
namespace IndustrialFrontier.Core.Tests;

public sealed class LabFilePromotionTests
{
    private static IOException Win32(int code) => new("Injected publication failure", unchecked((int)0x80070000) | code);

    // Stand-in for the successful publication step in the injected-fault policy tests below.
    // A real File.Replace on files written a few milliseconds earlier is not deterministic on
    // Windows: an asynchronous scanner of new files (e.g. Defender real-time protection) makes
    // ReplaceFile fail fast with ERROR_UNABLE_TO_REMOVE_REPLACED (1175) for a few ms, while
    // ordinary opens, writes and deletes of the same files wait and succeed. Such a refusal is
    // correctly retried by LabFilePromotion and would add an attempt the policy tests do not
    // inject. Real ReplaceFile behavior is covered by WindowsSharingHandleCanRelease... below.
    private static void Publish(string source, string target)
    {
        File.Copy(source, target, overwrite: true);
        File.Delete(source);
    }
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
            Publish(source, target);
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
        Assert.Equal(LabFilePromotion.MaxAttempts, calls); Assert.Equal(7, error.Attempts);
        Assert.Equal("RetryBudgetExhausted", error.Reason); Assert.Equal(new[] { 25, 50, 75, 100, 125, 150 }, waits);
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
            new((source, target) => { calls++; Publish(source, target); throw Win32(1175); }, _ => { }, true)));
        Assert.Equal(1, calls); Assert.Equal("FilesChangedOrUnreadable", error.Reason);
        Assert.Equal("new", File.ReadAllText(f.Target)); Assert.False(File.Exists(f.Source));
    }

    [Fact]
    public void WindowsSharingHandleCanReleaseWithoutRetryingADomainOperation()
    {
        if (!OperatingSystem.IsWindows()) return; // Actual sharing behavior is covered by the Windows job.
        using var f = new Files();
        using var reader = new FileStream(f.Target, FileMode.Open, FileAccess.Read, FileShare.Read);
        var refusals = new List<IOException>();
        // Real ReplaceFile and the production backoff. After the handle is released, Windows may
        // still refuse a further attempt transiently (an asynchronous scanner of the new files
        // briefly makes ReplaceFile return 32/33/1175), so the number of attempts is not fixed.
        // The contract is: the first refusal is our sharing violation, every refusal is a
        // classified retryable one, and only the file replacement is repeated, within budget.
        var attempts = LabFilePromotion.Replace(f.Source, f.Target, new(Replace: (source, target) =>
        {
            try { File.Replace(source, target, null); }
            catch (IOException error) { refusals.Add(error); reader.Dispose(); throw; }
        }));
        Assert.InRange(attempts, 2, LabFilePromotion.MaxAttempts);
        Assert.Equal(attempts - 1, refusals.Count);
        Assert.Equal(unchecked((int)0x80070020), refusals[0].HResult);
        Assert.All(refusals, error => Assert.True(LabFilePromotion.Retryable(error, true), $"0x{error.HResult:X8}"));
        Assert.Equal("new", File.ReadAllText(f.Target)); Assert.False(File.Exists(f.Source));
    }

    [Fact]
    public void ADestinationHeldPastTheBudgetFailsAndKeepsBothFiles()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = new Files(); var waits = new List<int>();
        LabPromotionException error;
        using (new FileStream(f.Target, FileMode.Open, FileAccess.Read, FileShare.Read))
            error = Assert.Throws<LabPromotionException>(() =>
                LabFilePromotion.Replace(f.Source, f.Target, new(Delay: waits.Add)));
        Assert.Equal("RetryBudgetExhausted", error.Reason);
        Assert.Equal(LabFilePromotion.MaxAttempts - 1, waits.Count);
        Assert.Equal("old", File.ReadAllText(f.Target)); Assert.Equal("new", File.ReadAllText(f.Source));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FirstPublicationWaitsForABriefHolderAndGivesUpOnALastingOne(bool released)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = new Files(); File.Delete(f.Target); var waits = 0;
        using var holder = new FileStream(f.Source, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hooks = new LabPromotionHooks(Delay: _ => { waits++; if (released) holder.Dispose(); });
        if (released)
        {
            LabFilePromotion.Create(f.Source, f.Target, hooks);
            Assert.True(waits >= 1); Assert.Equal("new", File.ReadAllText(f.Target));
        }
        else
        {
            var error = Assert.Throws<LabPromotionException>(() => LabFilePromotion.Create(f.Source, f.Target, hooks));
            Assert.Equal("RetryBudgetExhausted", error.Reason);
            Assert.Equal(LabFilePromotion.MaxAttempts - 1, waits);
            Assert.False(File.Exists(f.Target)); Assert.True(File.Exists(f.Source));
        }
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
