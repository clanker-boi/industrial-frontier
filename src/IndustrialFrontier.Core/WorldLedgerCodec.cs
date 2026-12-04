using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace IndustrialFrontier.Core;

public enum WorldLedgerDecodeStatus { Valid, Missing, Corrupt, Oversize, FutureVersion, WrongKind, WorldMismatch }

public sealed record WorldLedgerDecodeResult(WorldLedgerDecodeStatus Status, WorldLedger? Ledger)
{
    public bool IsValid => Status == WorldLedgerDecodeStatus.Valid;
}

/// <summary>A pure upgrade from FromVersion to FromVersion + 1. It must return a new object.</summary>
public sealed record WorldLedgerMigration(int FromVersion, Func<JsonObject, JsonObject> Upgrade);

/// <summary>
/// Canonical compact UTF-8 ledger payload. Decode(Encode(x)) re-encodes to identical bytes, and a
/// current-version payload that does not is Corrupt. Data errors return a status; never a silent reset.
/// </summary>
public static class WorldLedgerCodec
{
    public const string Kind = "industrial-frontier-world";
    public const int Version = 1;
    public const int MaxPayloadBytes = 4_194_304;

    // Ordered and contiguous: Migrations[i].FromVersion == i + 1, ending at Version - 1.
    public static IReadOnlyList<WorldLedgerMigration> Migrations { get; } = [];

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters =
        {
            new JsonStringEnumConverter<WorldLedgerMode>(allowIntegerValues: false),
            new JsonStringEnumConverter<TradeSide>(allowIntegerValues: false),
            new JsonStringEnumConverter<RecoveryPhase>(allowIntegerValues: false),
            new JsonStringEnumConverter<InventoryLeg>(allowIntegerValues: false),
            new JsonStringEnumConverter<InventoryOutcome>(allowIntegerValues: false),
            new JsonStringEnumConverter<FixtureDirection>(allowIntegerValues: false),
            new JsonStringEnumConverter<FixtureOutcome>(allowIntegerValues: false)
        }
    };

    /// <summary>Throws InvalidDataException for an invalid ledger or a payload over the cap; never truncates.</summary>
    public static byte[] Encode(WorldLedger ledger) => Encode(ledger, MaxPayloadBytes);

    /// <summary>A host may impose a TIGHTER publish limit; it can never raise the decode cap.</summary>
    public static byte[] Encode(WorldLedger ledger, int maxPayloadBytes)
    {
        if (maxPayloadBytes is < 1 or > MaxPayloadBytes) throw new ArgumentOutOfRangeException(nameof(maxPayloadBytes));
        Validate(ledger);
        var payload = JsonSerializer.SerializeToUtf8Bytes(ledger, Options);
        if (payload.Length > maxPayloadBytes) throw new InvalidDataException("World ledger payload exceeds limit.");
        return payload;
    }

    public static void Validate(WorldLedger ledger)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        if (Inspect(ledger) != WorldLedgerDecodeStatus.Valid) throw new InvalidDataException("Invalid world ledger.");
    }

    public static WorldLedgerDecodeResult Decode(byte[]? payload)
    {
        if (payload is null || payload.Length == 0) return Result(WorldLedgerDecodeStatus.Missing);
        if (payload.Length > MaxPayloadBytes) return Result(WorldLedgerDecodeStatus.Oversize);
        try
        {
            // Default reader options already reject comments, trailing commas and trailing data.
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Result(WorldLedgerDecodeStatus.Corrupt);
            FrontierSaveCodec.RejectDuplicateProperties(root);
            // Select kind, then schema, before interpreting state; future fields may differ entirely.
            if (!root.TryGetProperty("Kind", out var kind) || kind.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("Version", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var number))
                return Result(WorldLedgerDecodeStatus.Corrupt);
            if (kind.GetString() != Kind) return Result(WorldLedgerDecodeStatus.WrongKind);
            if (number > Version) return Result(WorldLedgerDecodeStatus.FutureVersion);
            if (number < 1) return Result(WorldLedgerDecodeStatus.Corrupt);
            var ledger = number == Version ? JsonSerializer.Deserialize<WorldLedger>(payload, Options)
                : Migrate(JsonNode.Parse(payload)!.AsObject(), number).Deserialize<WorldLedger>(Options);
            if (ledger is null) return Result(WorldLedgerDecodeStatus.Corrupt);
            var status = Inspect(ledger);
            if (status != WorldLedgerDecodeStatus.Valid) return Result(status);
            // Only the current version must be canonical; a migrated payload re-encodes as the new version.
            if (number == Version && !JsonSerializer.SerializeToUtf8Bytes(ledger, Options).AsSpan().SequenceEqual(payload))
                return Result(WorldLedgerDecodeStatus.Corrupt);
            return new(WorldLedgerDecodeStatus.Valid, ledger);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException or InvalidOperationException)
        {
            return Result(WorldLedgerDecodeStatus.Corrupt);
        }
    }

    private static JsonObject Migrate(JsonObject document, int from)
    {
        for (var version = from; version < Version; version++)
        {
            var step = Migrations.Count >= version ? Migrations[version - 1] : null;
            if (step is null || step.FromVersion != version) throw new InvalidDataException("Missing world ledger migration.");
            document = step.Upgrade(document);
        }
        return document;
    }

    // Structural problems are Corrupt; a structurally valid ledger bound to another world is WorldMismatch.
    private static WorldLedgerDecodeStatus Inspect(WorldLedger ledger)
    {
        if (ledger.Kind != Kind || ledger.Version != Version || ledger.WorldBindingId == Guid.Empty ||
            ledger.Revision < 0 || !Enum.IsDefined(ledger.Mode) || ledger.State is null)
            return WorldLedgerDecodeStatus.Corrupt;
        try
        {
            FrontierMarket.Validate(ledger.State);
            if (ledger.Pending is not null) FrontierRecovery.Validate(ledger.Pending);
            FixtureExchange.Validate(ledger.FixtureReceipts, ledger.Revision);
        }
        catch (InvalidDataException) { return WorldLedgerDecodeStatus.Corrupt; }
        return ledger.WorldBindingId != ledger.State.WorldId ||
            (ledger.Pending is not null && ledger.Pending.Before.WorldId != ledger.WorldBindingId)
            ? WorldLedgerDecodeStatus.WorldMismatch : WorldLedgerDecodeStatus.Valid;
    }

    private static WorldLedgerDecodeResult Result(WorldLedgerDecodeStatus status) => new(status, null);
}
