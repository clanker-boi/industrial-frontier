using System.Text.Json;

namespace IndustrialFrontier.Core;

public static class SaveCodec
{
    public const int SchemaVersion = 1;
    private sealed record Envelope(int Version, ExchangeState State);
    // Missing constructor arguments otherwise default to zero/null, which can
    // turn an incomplete save into a plausible but silently impoverished world.
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        RespectRequiredConstructorParameters = true
    };

    public static string Encode(ExchangeState state)
    {
        Validate(state);
        return JsonSerializer.Serialize(new Envelope(SchemaVersion, state),
            new JsonSerializerOptions { WriteIndented = true });
    }

    public static ExchangeState Decode(string json)
    {
        // Select the schema before interpreting its state. Future versions may
        // have entirely different fields; preserve the existing version error.
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Null)
            throw new InvalidDataException("Missing save envelope.");
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("Version", out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var schema))
            throw new JsonException("Missing or invalid save schema.");
        if (schema != SchemaVersion)
            throw new InvalidDataException("Unsupported save schema.");
        var envelope = root.Deserialize<Envelope>(ReadOptions)
            ?? throw new InvalidDataException("Missing save envelope.");
        Validate(envelope.State);
        return envelope.State;
    }

    private static void Validate(ExchangeState? state)
    {
        if (state is null || state.Tick < 0 || state.PlayerCargo < 0 ||
            state.StationStock < 0 || state.PlayerCredits < 0 || state.StationCredits < 0 ||
            state.ConsumptionPerTick < 0 || state.Receipts is null)
            throw new InvalidDataException("Invalid exchange state.");
        var ids = new HashSet<Guid>();
        foreach (var receipt in state.Receipts)
            if (receipt is null || receipt.CommandId == Guid.Empty || receipt.Units <= 0 ||
                receipt.UnitPrice < 2m || receipt.UnitPrice > 50m || !ids.Add(receipt.CommandId))
                throw new InvalidDataException("Invalid receipt history.");
    }
}
