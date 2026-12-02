using System.Text.Json;
using System.Text.Json.Serialization;

namespace IndustrialFrontier.Core;

// Serializes the protocol MODEL only. This is not a native save hook or durable disk journal.
public static class RecoverySaveCodec
{
    public const string Kind = "industrial-frontier-recovery-model";
    private sealed record Envelope(string Kind, int Version, RecoveryJournal Journal);
    private static readonly JsonSerializerOptions Options = new()
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters =
        {
            new JsonStringEnumConverter<TradeSide>(allowIntegerValues: false),
            new JsonStringEnumConverter<RecoveryPhase>(allowIntegerValues: false),
            new JsonStringEnumConverter<InventoryLeg>(allowIntegerValues: false),
            new JsonStringEnumConverter<InventoryOutcome>(allowIntegerValues: false)
        }
    };

    public static string Encode(RecoveryJournal journal)
    {
        FrontierRecovery.Validate(journal);
        return JsonSerializer.Serialize(new Envelope(Kind, 1, journal), Options);
    }

    public static RecoveryJournal Decode(string json, Guid expectedWorld, Guid expectedSaveEpoch)
    {
        if (expectedWorld == Guid.Empty || expectedSaveEpoch == Guid.Empty)
            throw new ArgumentException("Explicit world and save-checkpoint identities are required.");
        if (json is null || json.Length > 4_194_304) throw new InvalidDataException("Recovery document is missing or too large.");
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Kind", out var kind) ||
                kind.ValueKind != JsonValueKind.String || kind.GetString() != Kind ||
                !root.TryGetProperty("Version", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var number) || number != 1)
                throw new InvalidDataException("Unsupported recovery document.");
            RejectDuplicates(root);
            var envelope = JsonSerializer.Deserialize<Envelope>(json, Options)
                ?? throw new InvalidDataException("Missing recovery journal.");
            if (envelope.Journal is null) throw new InvalidDataException("Missing recovery journal.");
            FrontierRecovery.Validate(envelope.Journal);
            if (envelope.Journal.Before.WorldId != expectedWorld || envelope.Journal.Binding.SaveEpoch != expectedSaveEpoch)
                throw new InvalidDataException("Wrong world or save checkpoint.");
            return envelope.Journal;
        }
        catch (JsonException ex) { throw new InvalidDataException("Malformed or incomplete recovery document.", ex); }
    }

    private static void RejectDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var fields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!fields.Add(property.Name)) throw new InvalidDataException("Duplicate recovery field.");
                RejectDuplicates(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var child in element.EnumerateArray()) RejectDuplicates(child);
    }
}
