using System.Globalization;
using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

/// <summary>Read-only values for the panel's Diagnostics ledger view. Plain strings, invariant culture.</summary>
public sealed record LedgerDiagnosticsView(
    string Mode,
    string Revision,
    string Schema,
    string PayloadSize,
    string WorldLedgerId,
    IReadOnlyList<string> Stations,
    string Balances,
    IReadOnlyList<string> Receipts,
    string Reason)
{
    public const int MaxReceipts = 50;

    /// <summary>Formats one published snapshot. Reads only the immutable snapshot; it has no command path.</summary>
    public static LedgerDiagnosticsView Format(LedgerSnapshot? snapshot) => Format(BugReportLedger.From(snapshot));

    public static LedgerDiagnosticsView Format(BugReportLedger ledger)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        var decoded = ledger.Ledger;
        var state = decoded?.State;
        var bytes = ledger.Payload?.Length ?? 0;
        var percent = bytes * 100.0 / WorldLedgerCodec.MaxPayloadBytes;
        var stations = state?.Stations.Select(s => Inv(
            $"{s.Name}{(s.Id == state.Location ? " (here)" : string.Empty)} · stock {s.Stock}/{s.Capacity} · credits {s.Credits:0.00}")).ToArray() ?? [];
        string[] receipts = state is null ? [] : Enumerable.Reverse(state.Receipts).Take(MaxReceipts).Select(r => Inv(
            $"tick {r.Tick} · {r.Intent.Side} {r.Intent.Units} at {r.Intent.StationId} · {r.Total:0.00} CR")).ToArray();
        return new(
            ledger.Mode.ToString(),
            ledger.Revision < 0 ? "—" : Inv($"{ledger.Revision}"),
            ledger.SchemaVersion is { } schema ? Inv($"{schema} (this build reads up to {WorldLedgerCodec.Version})") : "—",
            Inv($"{bytes:N0} of {WorldLedgerCodec.MaxPayloadBytes:N0} bytes ({percent:0.0}%)"),
            decoded is null ? "—" : decoded.WorldBindingId.ToString("N")[..8],
            stations,
            state is null ? "—" : Inv($"Player credits {state.Credits:0.00} · cargo {state.Cargo}/{state.CargoCapacity} · tick {state.Tick}"),
            receipts,
            ReasonFor(ledger));
    }

    public static string ReasonFor(BugReportLedger ledger) => ledger.Mode switch
    {
        LedgerSessionMode.Rejected => ledger.InitStatus switch
        {
            WorldLedgerDecodeStatus.FutureVersion => "Saved by a newer Industrial Frontier. Update the mod.",
            WorldLedgerDecodeStatus.WrongKind => "The saved data is not an Industrial Frontier world ledger.",
            WorldLedgerDecodeStatus.WorldMismatch => "The saved ledger belongs to a different world.",
            _ => "The saved ledger could not be read (corrupt). It is kept unchanged."
        },
        LedgerSessionMode.Quarantined => ledger.InitStatus == WorldLedgerDecodeStatus.Oversize
            ? "The saved ledger is larger than the 4 MiB limit. It is held read-only and kept unchanged."
            : ledger.Ledger?.Pending is not null
                ? "An interrupted operation is held for review. Nothing is deleted."
                : "The ledger is held in quarantine for review. Nothing is deleted.",
        LedgerSessionMode.Uninitialized => "No ledger in this world yet.",
        LedgerSessionMode.Unloaded => "No ledger is loaded.",
        LedgerSessionMode.Client => "Read-only client view.",
        _ => string.Empty
    };

    private static string Inv(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
