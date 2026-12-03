namespace IndustrialFrontier.Core;

public enum WorldLedgerMode { Active, Quarantined }

/// <summary>
/// The whole project-owned world state intended for ONE native session-component snapshot.
/// Engine-free envelope only: it is not a save hook, writer exclusion or proof of coupling.
/// WorldBindingId must equal State.WorldId (and Pending's world); Revision is host-monotonic.
/// </summary>
public sealed record WorldLedger(
    string Kind, int Version, Guid WorldBindingId, long Revision,
    FrontierState State, RecoveryJournal? Pending, WorldLedgerMode Mode)
{
    public static WorldLedger Create(long revision, FrontierState state, RecoveryJournal? pending = null,
        WorldLedgerMode mode = WorldLedgerMode.Active)
    {
        ArgumentNullException.ThrowIfNull(state);
        var ledger = new WorldLedger(WorldLedgerCodec.Kind, WorldLedgerCodec.Version, state.WorldId, revision, state, pending, mode);
        WorldLedgerCodec.Validate(ledger);
        return ledger;
    }
}
