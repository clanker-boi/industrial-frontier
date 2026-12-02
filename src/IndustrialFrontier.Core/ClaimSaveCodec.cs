using System.Text.Json;
using System.Text.Json.Serialization;

namespace IndustrialFrontier.Core;

// A separate SIMULATED campaign format, not a native checkpoint or a migration of preview saves.
public static class ClaimSaveCodec
{
    public const string Kind = "industrial-frontier-first-claim-preview";
    public const int MaxCharacters = 2_097_152;
    private sealed record Envelope(string Kind, int Version, ClaimState State);
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<ClaimPlace>(allowIntegerValues: false),
            new JsonStringEnumConverter<ClaimOwner>(allowIntegerValues: false),
            new JsonStringEnumConverter<ClaimAction>(allowIntegerValues: false),
            new JsonStringEnumConverter<TradeSide>(allowIntegerValues: false) }
    };
    public static string Encode(ClaimState state)
    {
        ClaimCampaign.Validate(state);
        var json = JsonSerializer.Serialize(new Envelope(Kind, 1, state), Options);
        if (json.Length > MaxCharacters) throw new InvalidDataException("Claim save is too large.");
        return json;
    }
    public static ClaimState Decode(string json, Guid expectedWorld)
    {
        if (expectedWorld == Guid.Empty) throw new ArgumentException("An explicit campaign world is required.", nameof(expectedWorld));
        if (json is null || json.Length > MaxCharacters) throw new InvalidDataException("Claim save is missing or too large.");
        try
        {
            using var document = JsonDocument.Parse(json);
            RejectDuplicates(document.RootElement);
            var envelope = JsonSerializer.Deserialize<Envelope>(json, Options) ?? throw new InvalidDataException("Missing claim save.");
            if (envelope.Kind != Kind || envelope.Version != 1 || envelope.State is null)
                throw new InvalidDataException("Unsupported claim save format.");
            ClaimCampaign.Validate(envelope.State);
            if (envelope.State.Market.WorldId != expectedWorld) throw new InvalidDataException("Wrong campaign world.");
            return envelope.State;
        }
        catch (JsonException ex) { throw new InvalidDataException("Malformed or incomplete claim save.", ex); }
    }
    private static void RejectDuplicates(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!seen.Add(property.Name)) throw new InvalidDataException("Duplicate claim save field.");
                RejectDuplicates(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) RejectDuplicates(item);
    }
}
