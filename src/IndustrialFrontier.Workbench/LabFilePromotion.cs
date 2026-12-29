using System.Security.Cryptography;

// Workbench-only disk publication. Never retries a trade, native inventory effect, or
// unknown filesystem outcome. The caller keeps its cooperating-writer lease held.
internal sealed record LabPromotionHooks(Action<string, string>? Replace = null,
    Action<int>? Delay = null, bool? Windows = null);

internal sealed class LabPromotionException : IOException
{
    internal string Reason { get; }
    internal int Attempts { get; }
    internal LabPromotionException(string reason, int attempts, Exception cause)
        : base($"Checkpoint publication stopped: {reason}; attempts={attempts}; " +
               $"HResult=0x{cause.HResult:X8}. Staged data is retained when present; no automatic restoration.", cause)
    {
        Reason = reason;
        Attempts = attempts;
        HResult = cause.HResult;
    }
}

internal static class LabFilePromotion
{
    internal const int MaxAttempts = 7;
    private const long MaxBytes = 8_388_608;

    // Windows ReplaceFile documents 1175 as retaining both original names. 1176/1177
    // can move/delete names: NEVER retry them or clean up their staged bytes.
    // https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-replacefilew
    internal static bool Retryable(IOException error, bool windows) => windows &&
        ((uint)error.HResult & 0xFFFF0000u) == 0x80070000u &&
        (error.HResult & 0xFFFF) is 32 or 33 or 1175;

    internal static int Replace(string staged, string destination, LabPromotionHooks? hooks = null)
    {
        var replace = hooks?.Replace ?? ((string source, string target) => File.Replace(source, target, null));
        var delay = hooks?.Delay ?? ((int milliseconds) => Thread.Sleep(milliseconds));
        var windows = hooks?.Windows ?? OperatingSystem.IsWindows();
        var sourceIdentity = Fingerprint(staged);
        var targetIdentity = Fingerprint(destination);
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            // A retry is permitted only while the exact proposed and old bytes still exist.
            // Read failures, external changes, missing files and links are refusals, not success.
            try
            {
                if (Fingerprint(staged) != sourceIdentity || Fingerprint(destination) != targetIdentity)
                    throw new IOException("Checkpoint files changed during publication.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { throw new LabPromotionException("FilesChangedOrUnreadable", attempt - 1, error); }
            try
            {
                replace(staged, destination);
                return attempt;
            }
            catch (IOException error)
            {
                if (!Retryable(error, windows))
                    throw new LabPromotionException("UnclassifiedPublicationFailure", attempt, error);
                if (attempt == MaxAttempts)
                    throw new LabPromotionException("RetryBudgetExhausted", attempt, error);
                delay(25 * attempt); // Bounded: 25 + 50 + ... + 150 = 525 ms; no endless lock loop.
            }
        }
        throw new InvalidOperationException("Unreachable publication state.");
    }

    // First publication of a file: there is no destination to replace yet. A scanner that has just seen the
    // staged file refuses the move with a sharing violation; the same move is tried within the same budget.
    internal static void Create(string staged, string destination, LabPromotionHooks? hooks = null)
    {
        var move = hooks?.Replace ?? ((string source, string target) => File.Move(source, target));
        var delay = hooks?.Delay ?? ((int milliseconds) => Thread.Sleep(milliseconds));
        var windows = hooks?.Windows ?? OperatingSystem.IsWindows();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                move(staged, destination);
                return;
            }
            catch (IOException error) when (Retryable(error, windows))
            {
                if (attempt == MaxAttempts)
                    throw new LabPromotionException("RetryBudgetExhausted", attempt, error);
                delay(25 * attempt);
            }
        }
    }

    private static (long Length, string Hash) Fingerprint(string path)
    {
        LabDisk.Physical(path);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var length = input.Length;
        if (length > MaxBytes) throw new IOException("Checkpoint file exceeds its size bound.");
        var hash = Convert.ToHexString(SHA256.HashData(input));
        if (input.Length != length) throw new IOException("Checkpoint length changed during read.");
        return (length, hash);
    }
}
