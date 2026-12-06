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
///
/// Schema history (R00 review finding 7, R00.5 phase 6, R01 phase E2):
/// - v1: the R00 envelope. ADR-008 later added the optional FixtureReceipts field WITHOUT a version bump, so
///   a pre-ADR-008 v1 reader sees an unknown member in a v1 payload that carries receipts and reports Corrupt.
/// - v2: the same shape, with FixtureReceipts part of the schema. Encode always writes v2. A v1 payload,
///   with or without receipts, migrates to v2 in memory; the stored bytes are not rewritten by decoding.
///   Every v1 reader already checks the version before the body, so it reports a v2 payload as
///   FutureVersion ("update the mod"), never Corrupt.
/// - v3: adds the optional Exchange section (R01, ADR-010), omitted while null. A v2 payload migrates by
///   changing only the version, exactly like v1 to v2, and keeps its stored bytes until a command publishes.
///   No v1 or v2 payload may carry an Exchange member: that is Corrupt, not a silent upgrade. Every v2 reader
///   checks the version before the body, so it reports any v3 payload as FutureVersion ("update the mod").
///   R01 N1e (ADR-010 amendment 3) added the optional StationReceipt.Resolution member WITHOUT a version bump, as
///   ADR-008 did for FixtureReceipts: a payload without one is byte-identical to before, so every frozen v3 golden
///   still round-trips. A v3 reader from before N1e (never released) disallows unmapped members, so it reports a
///   payload that carries a resolution as Corrupt: read-only and captured unchanged, never silently dropped.
/// Future versions must keep Kind and Version as the first two members with these names and types, so any
/// older reader can still classify them as FutureVersion before it looks at the body.
/// </summary>
public static class WorldLedgerCodec
{
    public const string Kind = "industrial-frontier-world";
    public const int Version = 3;
    public const int MaxPayloadBytes = 4_194_304;

    // v1, v2 and v3 share one body shape (v3 only adds an optional member that older versions never carry), so
    // an older payload is held to the same canonical-bytes rule as the current one: re-encoding it at its own
    // version must reproduce it exactly. Raise this when a migration changes shape.
    private const int SameShapeSinceVersion = 1;

    // Ordered and contiguous: Migrations[i].FromVersion == i + 1, ending at Version - 1.
    public static IReadOnlyList<WorldLedgerMigration> Migrations { get; } =
    [
        new(1, UpgradeV1ToV2),
        new(2, UpgradeV2ToV3)
    ];

    // v1 -> v2: only the version changes. FixtureReceipts, when present, is kept exactly as stored.
    private static JsonObject UpgradeV1ToV2(JsonObject v1)
    {
        var v2 = (JsonObject)v1.DeepClone();
        v2["Version"] = 2;
        return v2;
    }

    // v2 -> v3: only the version changes. The Exchange section did not exist before v3, so an older payload that
    // carries one was not written by any encoder: Corrupt (the caller maps InvalidDataException).
    private static JsonObject UpgradeV2ToV3(JsonObject v2)
    {
        if (v2.ContainsKey("Exchange")) throw new InvalidDataException("Exchange is not part of world ledger v2.");
        var v3 = (JsonObject)v2.DeepClone();
        v3["Version"] = 3;
        return v3;
    }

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
            // The current version must be canonical, and so must an older version of the same shape (re-encoded
            // at its own version). A migrated payload re-encodes as the new version.
            if (number >= SameShapeSinceVersion &&
                !JsonSerializer.SerializeToUtf8Bytes(ledger with { Version = number }, Options).AsSpan().SequenceEqual(payload))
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
            WorldExchange.Validate(ledger.Exchange, ledger.State, ledger.Revision);
            // One ID names one operation across every journal: simulated trades (checked by the station journal),
            // fixture operations and station orders.
            if (ledger.Exchange?.Receipts is { } station && ledger.FixtureReceipts is { } fixture &&
                station.Select(r => r.Order.OrderId).Intersect(fixture.Select(f => f.Intent.OperationId)).Any())
                return WorldLedgerDecodeStatus.Corrupt;
        }
        catch (InvalidDataException) { return WorldLedgerDecodeStatus.Corrupt; }
        return ledger.WorldBindingId != ledger.State.WorldId ||
            (ledger.Pending is not null && ledger.Pending.Before.WorldId != ledger.WorldBindingId)
            ? WorldLedgerDecodeStatus.WorldMismatch : WorldLedgerDecodeStatus.Valid;
    }

    private static WorldLedgerDecodeResult Result(WorldLedgerDecodeStatus status) => new(status, null);
}
