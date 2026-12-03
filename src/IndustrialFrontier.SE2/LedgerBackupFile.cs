namespace IndustrialFrontier.SE2;

/// <summary>Publishes complete sidecar bytes via a same-directory rename. The host owns path and writer ordering.</summary>
public static class LedgerBackupFile
{
    public static void WriteAtomically(string destination, ReadOnlySpan<byte> bytes)
    {
        destination = Path.GetFullPath(destination);
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".if-ledger-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite: true);
            created = false;
        }
        finally
        {
            if (created) File.Delete(temporary);
        }
    }
}
