using System.Text;
using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.Core.Tests;

public sealed class WorldLedgerBackupTests
{
    private static readonly Guid World = FrontierState.FixtureWorld;
    private static readonly DateTimeOffset WrittenAt = new(2026, 12, 3, 17, 30, 0, TimeSpan.Zero);
    private static byte[] Golden(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Golden", name));
    private static byte[] BackupGolden() => Golden("world-ledger-backup-v1.json");

    [Fact]
    public void FrozenVersionOneBackupKeepsTheExactWorldPayload()
    {
        var sidecar = BackupGolden();
        var payload = Golden("world-ledger-v1-active.json");
        var decoded = WorldLedgerBackupCodec.Decode(sidecar, World);
        Assert.Equal(WorldLedgerBackupStatus.Valid, decoded.Status);
        var backup = Assert.IsType<WorldLedgerBackup>(decoded.Backup);
        Assert.Equal(1, backup.Version);
        Assert.Equal(3, backup.Revision);
        Assert.Equal(World, backup.WorldBindingId);
        Assert.Equal(WrittenAt, backup.WrittenUtc);
        Assert.Equal(payload, backup.Payload.ToArray());
        Assert.Equal(sidecar, WorldLedgerBackupCodec.Encode(backup));
        Assert.Equal(sidecar, WorldLedgerBackupCodec.Encode(payload, WrittenAt.ToOffset(TimeSpan.FromHours(-5))));
    }

    [Theory]
    [InlineData("\"Version\":1,", "\"Version\":2,", WorldLedgerBackupStatus.FutureVersion)]
    [InlineData("\"Version\":1,", "\"Version\":1,\"Version\":1,", WorldLedgerBackupStatus.Corrupt)]
    [InlineData("\"Revision\":3,\"WrittenUtc\"", "\"Revision\":4,\"WrittenUtc\"", WorldLedgerBackupStatus.Corrupt)]
    [InlineData("17:30:00Z", "17:30:00+00:00", WorldLedgerBackupStatus.Corrupt)]
    [InlineData("\"Cargo\":20", "\"Cargo\":21", WorldLedgerBackupStatus.HashMismatch)]
    [InlineData("\"Payload\":", "\"Extra\":false,\"Payload\":", WorldLedgerBackupStatus.Corrupt)]
    public void DecodeRejectsTamperedSidecars(string current, string replacement, WorldLedgerBackupStatus expected)
    {
        var json = Encoding.UTF8.GetString(BackupGolden());
        Assert.Contains(current, json);
        var result = WorldLedgerBackupCodec.Decode(Encoding.UTF8.GetBytes(json.Replace(current, replacement)), World);
        Assert.Equal(expected, result.Status);
        Assert.Null(result.Backup);
    }

    [Fact]
    public void DecodeRequiresAnExpectedWorldAndAppliesTheEntireSidecarCap()
    {
        Assert.Equal(WorldLedgerBackupStatus.Missing, WorldLedgerBackupCodec.Decode(null, World).Status);
        Assert.Equal(WorldLedgerBackupStatus.WorldMismatch, WorldLedgerBackupCodec.Decode(BackupGolden(), Guid.Empty).Status);
        Assert.Equal(WorldLedgerBackupStatus.WorldMismatch, WorldLedgerBackupCodec.Decode(BackupGolden(), Guid.NewGuid()).Status);
        Assert.Equal(WorldLedgerBackupStatus.Oversize, WorldLedgerBackupCodec.Decode(new byte[WorldLedgerBackupCodec.MaxBackupBytes + 1], World).Status);
        Assert.Equal(WorldLedgerBackupStatus.Corrupt, WorldLedgerBackupCodec.Decode(new byte[WorldLedgerBackupCodec.MaxBackupBytes], World).Status);
        Assert.Throws<InvalidDataException>(() => WorldLedgerBackupCodec.Encode("{}"u8, WrittenAt));
    }

    [Theory]
    [InlineData(WorldLedgerDecodeStatus.Corrupt)]
    [InlineData(WorldLedgerDecodeStatus.FutureVersion)]
    [InlineData(WorldLedgerDecodeStatus.Oversize)]
    [InlineData(WorldLedgerDecodeStatus.WrongKind)]
    [InlineData(WorldLedgerDecodeStatus.WorldMismatch)]
    public void WorldRejectionsCannotOfferAnOtherwiseValidBackup(WorldLedgerDecodeStatus status)
    {
        var result = WorldLedgerLoadPolicy.Select(new(status, null), World, BackupGolden());
        Assert.Equal(WorldLedgerLoadSource.Rejected, result.Source);
        Assert.Null(result.RestoreOffer);
    }

    [Theory]
    [InlineData("world-ledger-v1-active.json")]
    [InlineData("world-ledger-v1-pending.json")]
    public void ExistingWorldPayloadHasPriorityEvenWhenQuarantined(string fixture)
    {
        var result = WorldLedgerLoadPolicy.Select(WorldLedgerCodec.Decode(Golden(fixture)), World, BackupGolden());
        Assert.Equal(WorldLedgerLoadSource.WorldPayload, result.Source);
        Assert.Null(result.RestoreOffer);
    }

    [Fact]
    public void MissingWorldOffersOnlyAMatchingValidBackup()
    {
        var missing = WorldLedgerCodec.Decode(null);
        Assert.Equal(WorldLedgerLoadSource.RestoreOffered, WorldLedgerLoadPolicy.Select(missing, World, BackupGolden()).Source);
        Assert.Equal(WorldLedgerLoadSource.Uninitialized, WorldLedgerLoadPolicy.Select(missing, Guid.NewGuid(), BackupGolden()).Source);
        Assert.Equal(WorldLedgerLoadSource.Uninitialized, WorldLedgerLoadPolicy.Select(missing, World, "{}"u8.ToArray()).Source);
        Assert.Equal(WorldLedgerLoadSource.Uninitialized, WorldLedgerLoadPolicy.Select(missing, World, null).Source);
    }
}
