using System.Globalization;
using System.Text;

namespace IndustrialFrontier.SE2.SessionMarker;

/// <summary>
/// Engine-free proof record persisted through the native "sessioncomponents" snapshot.
/// Diagnostic only: NOT world identity, ownership, authority or a trading ledger.
/// </summary>
public sealed record SessionMarkerRecord(Guid FixtureId, Guid Nonce, int SaveSequence);

public enum SessionMarkerDecodeStatus { Missing, Valid, Corrupt }

/// <summary>
/// Compact, strict "v1|&lt;fixture N&gt;|&lt;nonce N&gt;|&lt;seq&gt;" codec within the existing
/// 4096-byte private proof-record discipline. Decoding never throws.
/// </summary>
public static class SessionMarkerRecordCodec
{
    public const string Version = "v1";
    public const int MaxPayloadBytes = 4096;
    public const int MaxSaveSequence = 32;

    public static bool IsValid(SessionMarkerRecord? record) =>
        record is not null && record.FixtureId != Guid.Empty && record.Nonce != Guid.Empty &&
        record.SaveSequence is >= 1 and <= MaxSaveSequence;

    public static string Encode(SessionMarkerRecord record)
    {
        if (!IsValid(record)) throw new InvalidDataException("Invalid session marker record.");
        var payload = string.Join('|', Version, record.FixtureId.ToString("N"), record.Nonce.ToString("N"),
            record.SaveSequence.ToString(CultureInfo.InvariantCulture));
        if (Encoding.UTF8.GetByteCount(payload) > MaxPayloadBytes)
            throw new InvalidDataException("Session marker payload exceeds limit.");
        return payload;
    }

    public static SessionMarkerDecodeStatus TryDecode(string? payload, out SessionMarkerRecord? record)
    {
        record = null;
        if (payload is null) return SessionMarkerDecodeStatus.Missing;
        if (payload.Length is 0 or > MaxPayloadBytes || Encoding.UTF8.GetByteCount(payload) > MaxPayloadBytes)
            return SessionMarkerDecodeStatus.Corrupt;
        var parts = payload.Split('|');
        if (parts.Length != 4 || !string.Equals(parts[0], Version, StringComparison.Ordinal) ||
            !Guid.TryParseExact(parts[1], "N", out var fixture) ||
            !Guid.TryParseExact(parts[2], "N", out var nonce) ||
            parts[3].Length is 0 or > 2 || !parts[3].All(char.IsAsciiDigit) || parts[3][0] == '0' ||
            !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var seq))
            return SessionMarkerDecodeStatus.Corrupt;
        var candidate = new SessionMarkerRecord(fixture, nonce, seq);
        if (!IsValid(candidate) || !string.Equals(Encode(candidate), payload, StringComparison.Ordinal))
            return SessionMarkerDecodeStatus.Corrupt;
        record = candidate;
        return SessionMarkerDecodeStatus.Valid;
    }
}
