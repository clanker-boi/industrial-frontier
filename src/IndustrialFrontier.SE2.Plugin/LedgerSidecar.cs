using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2.Plugin;

public sealed record LedgerBackupObservation(string Phase, string? ContainerKind = null,
    long? Revision = null, string? Sha256 = null, Guid? WorldId = null, DateTimeOffset? WrittenUtc = null,
    string? Result = null);

public interface ILedgerBackupObserver
{
    void LedgerBackupObserved(LedgerBackupObservation observation);
}

/// <summary>In-order backup publications for a single server session and its current local container.</summary>
internal sealed class LedgerSidecar(Action<LedgerBackupObservation> report, Action<Action> schedule)
{
    public const string FileName = "industrial-frontier-ledger.backup.json";

    private readonly object gate = new();
    private readonly Queue<LedgerSnapshot> pending = new();
    private LedgerSnapshot? latest;
    private LedgerSnapshot? lastQueued;
    private string? destination;
    private bool draining;
    private volatile bool suspended;
    public bool IsSuspended => suspended;

    public void Unbind()
    {
        SuspendWrites();
        lock (gate)
        {
            destination = null;
            lastQueued = pending.Count == 0 ? null : latest;
        }
    }

    public void SuspendWrites() => suspended = true;

    public void Bind(string path)
    {
        lock (gate)
        {
            destination = path;
            suspended = false;
            ScheduleDrain();
        }
    }

    public void Published(LedgerSnapshot snapshot)
    {
        lock (gate)
        {
            latest = snapshot;
            Enqueue(snapshot);
        }
    }

    // Save-as may need the latest publication even if it already reached the old slot.
    public void Captured(LedgerSnapshot snapshot)
    {
        if (snapshot.Ledger is null) return;
        lock (gate) Enqueue(latest ?? snapshot);
    }

    private void Enqueue(LedgerSnapshot snapshot)
    {
        if (!ReferenceEquals(lastQueued, snapshot))
        {
            pending.Enqueue(snapshot);
            lastQueued = snapshot;
        }
        ScheduleDrain();
    }

    private void ScheduleDrain()
    {
        if (draining || suspended || destination is null || pending.Count == 0) return;
        draining = true;
        schedule(Drain);
    }

    private void Drain()
    {
        while (true)
        {
            lock (gate)
            {
                if (suspended || destination is not { } target || !pending.TryDequeue(out var snapshot))
                {
                    draining = false;
                    return;
                }
                try
                {
                    ValidatePath(target);
                    var ledger = snapshot.Ledger!;
                    var payload = snapshot.Payload!.Value.Span;
                    var utc = DateTimeOffset.UtcNow;
                    LedgerBackupFile.WriteAtomically(target, WorldLedgerBackupCodec.Encode(payload, utc));
                    var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload));
                    report(new("backupWritten", "Local", ledger.Revision, hash, ledger.WorldBindingId, utc));
                }
                catch (Exception ex) when (IsFileFailure(ex))
                {
                    // The world ledger has already been published. A sidecar failure cannot undo it.
                    // A subsequent native capture can retry the most recent publication.
                    if (ReferenceEquals(lastQueued, snapshot)) lastQueued = null;
                    report(new("backupWriteFailed", "Local", snapshot.Revision, Result: ex.GetType().Name));
                }
            }
        }
    }

    public bool Retire(WorldLedgerBackup expected)
    {
        lock (gate)
        {
            if (suspended || destination is not { } path) return false;
            try
            {
                if (!Matches(path, expected)) return false;
                var superseded = path + ".superseded";
                if (File.Exists(superseded)) superseded = path + "." + Guid.NewGuid().ToString("N") + ".superseded";
                File.Move(path, superseded);
                report(FromBackup("backupSuperseded", expected));
                return true;
            }
            catch (Exception ex) when (IsFileFailure(ex))
            {
                report(new("backupRetireFailed", "Local", Result: ex.GetType().Name));
                return false;
            }
        }
    }

    public bool Confirm(WorldLedgerBackup expected)
    {
        lock (gate)
        {
            try { return !suspended && destination is { } path && Matches(path, expected); }
            catch (Exception ex) when (IsFileFailure(ex))
            {
                report(new("backupReadFailed", "Local", Result: ex.GetType().Name));
                return false;
            }
        }
    }

    private static bool Matches(string path, WorldLedgerBackup expected) =>
        Read(path) is { } bytes && bytes.AsSpan().SequenceEqual(WorldLedgerBackupCodec.Encode(expected));

    public static LedgerBackupObservation FromBackup(string phase, WorldLedgerBackup backup) =>
        new(phase, "Local", backup.Revision, backup.PayloadSha256, backup.WorldBindingId, backup.WrittenUtc);

    public static byte[]? Read(string path)
    {
        ValidatePath(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > WorldLedgerBackupCodec.MaxBackupBytes) throw new InvalidDataException("Sidecar exceeds limit.");
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new InvalidDataException("Sidecar changed during read.");
            return bytes;
        }
        catch (FileNotFoundException) { return null; }
    }

    public static void ValidatePath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || Path.GetFileName(path) != FileName ||
            !Directory.Exists(Path.GetDirectoryName(path)))
            throw new IOException("Sidecar requires an existing local container directory.");
        for (var part = path; part is not null; part = Path.GetDirectoryName(part))
        {
            if (new FileInfo(part).LinkTarget is not null ||
                ((File.Exists(part) || Directory.Exists(part)) &&
                 (File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) ||
                string.Equals(Path.GetFileName(part), ".backups", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Sidecar path is not a physical world container.");
        }
    }

    public static bool IsFileFailure(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
