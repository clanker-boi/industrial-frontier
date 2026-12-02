using IndustrialFrontier.Core;
using Xunit;
namespace IndustrialFrontier.Core.Tests;

public sealed class RecoveryLabGuardTests
{
    [Fact]
    public void CommittedReceiptCannotHideAnInventoryRollback()
    {
        var path = Path.Combine(Path.GetTempPath(), "if-lab-rollback-" + Guid.NewGuid().ToString("N"));
        try
        {
            RecoveryLab.Initialize(path, TradeSide.Buy);
            var initial = RecoveryLab.Inspect(path);
            Assert.Equal(RecoveryPhase.Committed, RecoveryLab.Run(path));
            var committedBytes = File.ReadAllText(Path.Combine(path, "host.json"));
            using (var disk = new LabDisk(path)) disk.Write("inventory.json", initial.Inventory);
            Assert.Throws<InvalidDataException>(() => RecoveryLab.Run(path));
            Assert.Equal(committedBytes, File.ReadAllText(Path.Combine(path, "host.json")));
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [Fact]
    public void UnknownTemporaryFileIsNotPromotedAsRecoveryState()
    {
        var path = Path.Combine(Path.GetTempPath(), "if-lab-orphan-" + Guid.NewGuid().ToString("N"));
        try
        {
            RecoveryLab.Initialize(path, TradeSide.Buy);
            var orphan = Path.Combine(path, "host.json.orphan.tmp");
            File.WriteAllText(orphan, "{broken future state");
            Assert.Equal(RecoveryPhase.Committed, RecoveryLab.Run(path));
            Assert.Equal("{broken future state", File.ReadAllText(orphan));
            Assert.Single(RecoveryLab.Inspect(path).Ledger.Receipts);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
}
