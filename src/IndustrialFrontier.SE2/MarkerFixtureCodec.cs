using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IndustrialFrontier.SE2;

/// <summary>
/// A small proof-of-persistence payload for a private, disposable SE2 test world.
/// This is NOT world identity, ownership, a game save registration, or a trading ledger.
/// </summary>
public sealed record MarkerFixtureRecord(
    string Kind, int Schema, Guid FixtureId, Guid Nonce, int SaveSequence);

public enum MarkerFixtureReadStatus
{
    Matched, Missing, Corrupt, WrongFixture
}

public sealed record MarkerFixtureRead(MarkerFixtureReadStatus Status, MarkerFixtureRecord? Record)
{
    public bool IsAccepted => Status == MarkerFixtureReadStatus.Matched;
    public bool CanAuthorizeNativeMutation => false;
}

/// <summary>
/// Deterministic, byte-bounded proof payload. A copy of the same private fixture is expected to
/// preserve the originating FixtureId and Nonce across new PROCESS IDs and appData roots.
/// Never use this FixtureId to claim that two native worlds share an authenticated identity.
/// </summary>
public static class MarkerFixtureCodec
{
    public const string Kind = "industrial-frontier-private-fixture";
    public const int Schema = 1;
    public const int MaxPayloadBytes = 4096;
    public const int MaxSaveSequence = 32;

    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Strict = new()
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false
    };

    public static MarkerFixtureRecord New(Guid fixtureId, Guid nonce, int saveSequence)
    {
        var record = new MarkerFixtureRecord(Kind, Schema, fixtureId, nonce, saveSequence);
        if (!IsValid(record)) throw new InvalidDataException("Invalid disposable marker fixture.");
        return record;
    }

    public static bool IsValid(MarkerFixtureRecord? record) =>
        record is not null && record.Kind == Kind && record.Schema == Schema &&
        record.FixtureId != Guid.Empty && record.Nonce != Guid.Empty &&
        record.SaveSequence is >= 1 and <= MaxSaveSequence;

    public static byte[] Freeze(MarkerFixtureRecord record)
    {
        if (!IsValid(record)) throw new InvalidDataException("Invalid marker fixture payload.");
        var payload = Utf8.GetBytes(JsonSerializer.Serialize(record, Strict));
        if (payload.Length is 0 or > MaxPayloadBytes)
            throw new InvalidDataException("Disposable marker payload exceeds limit.");
        return payload;
    }

    public static MarkerFixtureRead Read(byte[]? data, Guid expectedFixture, Guid expectedNonce)
    {
        if (data is null) return new(MarkerFixtureReadStatus.Missing, null);
        if (expectedFixture == Guid.Empty || expectedNonce == Guid.Empty ||
            data.Length is 0 or > MaxPayloadBytes)
            return new(MarkerFixtureReadStatus.Corrupt, null);
        try
        {
            var json = Utf8.GetString(data);
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new(MarkerFixtureReadStatus.Corrupt, null);
            // JSON can legally duplicate fields; prohibit this before binding to typed values.
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in doc.RootElement.EnumerateObject())
                if (!names.Add(property.Name)) return new(MarkerFixtureReadStatus.Corrupt, null);
            var record = doc.RootElement.Deserialize<MarkerFixtureRecord>(Strict);
            if (!IsValid(record)) return new(MarkerFixtureReadStatus.Corrupt, null);
            if (record!.FixtureId != expectedFixture || record.Nonce != expectedNonce)
                return new(MarkerFixtureReadStatus.WrongFixture, null);
            return new(MarkerFixtureReadStatus.Matched, record);
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or FormatException)
        {
            return new(MarkerFixtureReadStatus.Corrupt, null);
        }
    }

    /// <summary>Reads no more than MaxPayloadBytes + 1 bytes, even from an untrusted stream.</summary>
    public static byte[] ReadBounded(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var output = new MemoryStream(MaxPayloadBytes);
        var buffer = new byte[512];
        while (true)
        {
            var left = MaxPayloadBytes + 1 - (int)output.Length;
            if (left <= 0) throw new InvalidDataException("Marker fixture file too large.");
            var read = stream.Read(buffer, 0, Math.Min(left, buffer.Length));
            if (read == 0) return output.ToArray();
            output.Write(buffer, 0, read);
            if (output.Length > MaxPayloadBytes)
                throw new InvalidDataException("Marker fixture file too large.");
        }
    }
}
