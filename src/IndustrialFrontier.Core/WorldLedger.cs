using System.Text.Json.Serialization;

namespace IndustrialFrontier.Core;

public enum WorldLedgerMode { Active, Quarantined }

/// <summary>
/// The whole project-owned world state intended for ONE native session-component snapshot.
/// Engine-free envelope only: it is not a save hook, writer exclusion or proof of coupling.
/// WorldBindingId must equal State.WorldId (and Pending's world); Revision is host-monotonic.
/// FixtureReceipts (ADR-008) is omitted while null, so a ledger without physical fixture activity
/// encodes exactly as before; once present it holds at least one receipt.
/// Exchange (schema v3, R01, ADR-010) is likewise omitted while null: a world that never set up the Frontier
/// Exchange encodes as the v2 body with Version 3.
/// </summary>
public sealed record WorldLedger(
    string Kind, int Version, Guid WorldBindingId, long Revision,
    FrontierState State, RecoveryJournal? Pending, WorldLedgerMode Mode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FixtureReceipt[]? FixtureReceipts = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldExchange? Exchange = null)
{
    public static WorldLedger Create(long revision, FrontierState state, RecoveryJournal? pending = null,
        WorldLedgerMode mode = WorldLedgerMode.Active, FixtureReceipt[]? fixtureReceipts = null, WorldExchange? exchange = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        var ledger = new WorldLedger(WorldLedgerCodec.Kind, WorldLedgerCodec.Version, state.WorldId, revision, state, pending, mode,
            fixtureReceipts?.ToArray(), exchange is null ? null : exchange with
            {
                Ports = exchange.Ports?.ToArray()!, Receipts = exchange.Receipts?.ToArray()
            });
        WorldLedgerCodec.Validate(ledger);
        return ledger;
    }
}
