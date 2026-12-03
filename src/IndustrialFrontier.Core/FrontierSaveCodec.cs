using System.Text.Json;
using System.Text.Json.Serialization;

namespace IndustrialFrontier.Core;

/// <summary>Separate preview format; does not reinterpret or migrate the existing R00 saves.</summary>
public static class FrontierSaveCodec
{
    public const string Kind = "industrial-frontier-market-preview";
    private sealed record Envelope(string Kind, int Version, FrontierState State);
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<TradeSide>(allowIntegerValues: false) }
    };

    public static string Encode(FrontierState state)
    {
        FrontierMarket.Validate(state);
        return JsonSerializer.Serialize(new Envelope(Kind, 1, state), Options);
    }

    public static FrontierState Decode(string json, Guid expectedWorld)
    {
        if (expectedWorld == Guid.Empty) throw new ArgumentException("An explicit world is required.", nameof(expectedWorld));
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Kind", out var kind) ||
                kind.ValueKind != JsonValueKind.String || kind.GetString() != Kind ||
                !root.TryGetProperty("Version", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var number) || number != 1)
                throw new InvalidDataException("Unsupported frontier save format.");
            RejectDuplicateProperties(root);
            var envelope = JsonSerializer.Deserialize<Envelope>(json, Options)
                ?? throw new InvalidDataException("Missing frontier save.");
            if (envelope.State is null) throw new InvalidDataException("Missing frontier state.");
            FrontierMarket.Validate(envelope.State);
            if (envelope.State.WorldId != expectedWorld) throw new InvalidDataException("Wrong world.");
            return envelope.State;
        }
        catch (JsonException ex) { throw new InvalidDataException("Malformed or incomplete frontier save.", ex); }
    }

    internal static void RejectDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate frontier save field.");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var child in element.EnumerateArray()) RejectDuplicateProperties(child);
    }
}
