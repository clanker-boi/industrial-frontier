using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class LedgerBackupFileTests
{
    [Fact]
    public void PublishesAndReplacesCompleteBytesWithoutLeavingTempFiles()
    {
        var root = Directory.CreateTempSubdirectory("if-ledger-");
        try
        {
            var destination = Path.Combine(root.FullName, "backup.json");
            LedgerBackupFile.WriteAtomically(destination, "first payload"u8);
            Assert.Equal("first payload"u8.ToArray(), File.ReadAllBytes(destination));
            LedgerBackupFile.WriteAtomically(destination, "second"u8);
            Assert.Equal("second"u8.ToArray(), File.ReadAllBytes(destination));
            Assert.Single(root.GetFileSystemInfos());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void FailedPromotionCleansUpItsTemporaryFile()
    {
        var root = Directory.CreateTempSubdirectory("if-ledger-");
        try
        {
            var destination = root.CreateSubdirectory("backup.json");
            var error = Record.Exception(() => LedgerBackupFile.WriteAtomically(destination.FullName, "payload"u8));
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
            Assert.Equal(destination.Name, Assert.Single(root.GetFileSystemInfos()).Name);
        }
        finally { root.Delete(recursive: true); }
    }
}
