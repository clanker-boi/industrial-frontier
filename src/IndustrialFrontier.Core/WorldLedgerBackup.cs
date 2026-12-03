using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace IndustrialFrontier.Core;

public sealed record WorldLedgerBackup
{
    internal WorldLedgerBackup(WorldLedger ledger, DateTimeOffset writtenUtc, string payloadSha256, byte[] payload)
    {
        Ledger = ledger;
        WrittenUtc = writtenUtc;
        PayloadSha256 = payloadSha256;
        Payload = payload;
    }

    public int Version => WorldLedgerBackupCodec.Version;
    public Guid WorldBindingId => Ledger.WorldBindingId;
    public long Revision => Ledger.Revision;
    public DateTimeOffset WrittenUtc { get; }
    public string PayloadSha256 { get; }
    public ReadOnlyMemory<byte> Payload { get; }
    public WorldLedger Ledger { get; }
}

public enum WorldLedgerBackupStatus { Valid, Missing, Corrupt, Oversize, FutureVersion, WorldMismatch, HashMismatch }

public sealed record WorldLedgerBackupDecodeResult(WorldLedgerBackupStatus Status, WorldLedgerBackup? Backup);

/// <summary>Canonical UTF-8. The nested ledger is stored verbatim and the cap covers the entire sidecar.</summary>
public static class WorldLedgerBackupCodec
{
    public const string Kind = "industrial-frontier-world-backup";
    public const int Version = 1;
    public const int MaxBackupBytes = WorldLedgerCodec.MaxPayloadBytes;

    /// <summary>Wraps an already-published world payload. Time is supplied by the host.</summary>
    public static byte[] Encode(ReadOnlySpan<byte> worldPayload, DateTimeOffset writtenUtc)
    {
        if (worldPayload.Length > MaxBackupBytes) throw new InvalidDataException("Backup payload exceeds limit.");
        var payload = worldPayload.ToArray();
        var ledger = WorldLedgerCodec.Decode(payload).Ledger;
        if (ledger is null || !WorldLedgerCodec.Encode(ledger).AsSpan().SequenceEqual(payload))
            throw new InvalidDataException("Backup requires a current canonical world payload.");
        return Encode(new(ledger, writtenUtc.ToUniversalTime(), Hash(payload), payload));
    }

    public static byte[] Encode(WorldLedgerBackup backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        var output = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(output))
        {
            writer.WriteStartObject();
            writer.WriteString("Kind", Kind);
            writer.WriteNumber("Version", backup.Version);
            writer.WriteString("WorldBindingId", backup.WorldBindingId);
            writer.WriteNumber("Revision", backup.Revision);
            writer.WriteString("WrittenUtc", backup.WrittenUtc.UtcDateTime);
            writer.WriteString("PayloadSha256", backup.PayloadSha256);
            writer.WritePropertyName("Payload");
            writer.WriteRawValue(backup.Payload.Span);
            writer.WriteEndObject();
        }
        if (output.WrittenCount > MaxBackupBytes) throw new InvalidDataException("World ledger backup exceeds limit.");
        return output.WrittenSpan.ToArray();
    }

    public static WorldLedgerBackupDecodeResult Decode(byte[]? bytes, Guid expectedWorldId) =>
        DecodeBound(bytes, expectedWorldId);

    /// <summary>For callers that already verified the file belongs to the loaded save container.</summary>
    public static WorldLedgerBackupDecodeResult DecodeContainerBackup(byte[]? bytes) => DecodeBound(bytes, null);

    private static WorldLedgerBackupDecodeResult DecodeBound(byte[]? bytes, Guid? expectedWorldId)
    {
        if (bytes is null || bytes.Length == 0) return Failure(WorldLedgerBackupStatus.Missing);
        if (bytes.Length > MaxBackupBytes) return Failure(WorldLedgerBackupStatus.Oversize);
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            FrontierSaveCodec.RejectDuplicateProperties(root);
            if (root.GetProperty("Kind").GetString() != Kind) return Failure(WorldLedgerBackupStatus.Corrupt);
            var version = root.GetProperty("Version").GetInt32();
            if (version > Version) return Failure(WorldLedgerBackupStatus.FutureVersion);
            if (version != Version) return Failure(WorldLedgerBackupStatus.Corrupt);

            var worldId = root.GetProperty("WorldBindingId").GetGuid();
            if (worldId == Guid.Empty || (expectedWorldId is { } expected && worldId != expected))
                return Failure(WorldLedgerBackupStatus.WorldMismatch);
            var revision = root.GetProperty("Revision").GetInt64();
            var writtenUtc = root.GetProperty("WrittenUtc").GetDateTimeOffset();
            var payload = Encoding.UTF8.GetBytes(root.GetProperty("Payload").GetRawText());
            var hash = Hash(payload);
            if (hash != root.GetProperty("PayloadSha256").GetString())
                return Failure(WorldLedgerBackupStatus.HashMismatch);

            var ledger = WorldLedgerCodec.Decode(payload).Ledger;
            if (ledger is null || ledger.Revision != revision)
                return Failure(WorldLedgerBackupStatus.Corrupt);
            if (ledger.WorldBindingId != worldId) return Failure(WorldLedgerBackupStatus.WorldMismatch);
            var backup = new WorldLedgerBackup(ledger, writtenUtc, hash, payload);
            return bytes.AsSpan().SequenceEqual(Encode(backup))
                ? new(WorldLedgerBackupStatus.Valid, backup)
                : Failure(WorldLedgerBackupStatus.Corrupt);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException or
            InvalidOperationException or InvalidDataException or KeyNotFoundException)
        {
            return Failure(WorldLedgerBackupStatus.Corrupt);
        }
    }

    private static string Hash(ReadOnlySpan<byte> payload) => Convert.ToHexStringLower(SHA256.HashData(payload));
    private static WorldLedgerBackupDecodeResult Failure(WorldLedgerBackupStatus status) => new(status, null);
}

public enum WorldLedgerLoadSource { WorldPayload, Uninitialized, RestoreOffered, Rejected }

public sealed record WorldLedgerLoadDecision(WorldLedgerLoadSource Source, WorldLedgerBackup? RestoreOffer = null);

public static class WorldLedgerLoadPolicy
{
    public static WorldLedgerLoadDecision Select(WorldLedgerDecodeResult world, Guid expectedWorldId, byte[]? backupBytes)
    {
        if (world.IsValid) return new(WorldLedgerLoadSource.WorldPayload);
        if (world.Status != WorldLedgerDecodeStatus.Missing) return new(WorldLedgerLoadSource.Rejected);
        var backup = WorldLedgerBackupCodec.Decode(backupBytes, expectedWorldId).Backup;
        return backup is not null
            ? new(WorldLedgerLoadSource.RestoreOffered, backup)
            : new(WorldLedgerLoadSource.Uninitialized);
    }
}
