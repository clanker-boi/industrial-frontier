using IndustrialFrontier.SE2;
using IndustrialFrontier.SE2.Plugin;
using IndustrialFrontier.Core;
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

    [Fact]
    public void UnboundPublicationsDrainInOrderAndLatestCaptureFollowsTheNewBinding()
    {
        var root = Directory.CreateTempSubdirectory("if-ledger-");
        try
        {
            var work = new Queue<Action>();
            var revisions = new List<long>();
            var sidecar = new LedgerSidecar(o =>
            {
                if (o.Phase == "backupWritten") revisions.Add(o.Revision!.Value);
            }, work.Enqueue);
            var state = new LedgerSessionState(true, WorldLedgerCodec.MaxPayloadBytes, snapshot =>
            {
                sidecar.Published(snapshot);
            }, null, null);
            state.Init((byte[]?)null);
            state.MarkReady();
            Assert.True(state.InitializeForWorld(FrontierState.FixtureWorld).Accepted);
            Assert.True(state.Advance(1).Accepted);
            Assert.True(state.Advance(1).Accepted);
            Assert.Empty(work);

            var first = Path.Combine(root.CreateSubdirectory("first").FullName, LedgerSidecar.FileName);
            sidecar.Bind(first);
            Assert.Single(work);
            work.Dequeue()();
            Assert.Equal(new long[] { 0, 1, 2 }, revisions);
            Assert.Equal(2, WorldLedgerBackupCodec.DecodeContainerBackup(File.ReadAllBytes(first)).Backup!.Revision);

            var second = Path.Combine(root.CreateSubdirectory("second").FullName, LedgerSidecar.FileName);
            sidecar.Unbind();
            sidecar.Captured(state.Capture());
            Assert.Empty(work);
            sidecar.Bind(second);
            work.Dequeue()();
            Assert.Equal(2, WorldLedgerBackupCodec.DecodeContainerBackup(File.ReadAllBytes(second)).Backup!.Revision);
        }
        finally { root.Delete(recursive: true); }
    }
}
