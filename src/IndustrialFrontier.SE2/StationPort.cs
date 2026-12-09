using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

// R01 E3 (ADR-010 decision 4): the engine-free port seam for physical station trades. PLAYER BUILD: listed in
// PluginSources.props for both configurations. Nothing here names a native API. The retail adapter that
// implements IPortInventory is N1 work and only after spike W1/S2 proves the facts this contract assumes; until
// then the contract tests drive it with fakes. Types here deliberately do not reuse the Dev-only Fixture* names.

/// <summary>One stack in the port as the native adapter read it. Amount is the exact FixedPoint value as a decimal.</summary>
public sealed record PortStack(string DefinitionId, decimal Amount, bool HasMetadata);

/// <summary>
/// Definition facts for the Exchange's one item, read from the live definition object. Present even when the
/// port holds none of it, so a buy into an empty port can be prechecked. MaxStackAmount is the most units one
/// stack may hold (null: unknown). FitsFilter: the container's item filter admits the item. UnitVolume is null only
/// for a container the adapter positively read as mass-only (PortObservation.MassOnly; spike S2: SE2 capacity is mass
/// only); otherwise null is an unknown fact and the read is invalid.
/// Quantum is the smallest amount of a Divisible item the engine stores (null: unknown). R01 N1b allows a Divisible
/// item only when it is exactly ProvenQuantum, the 1e-6 FixedPoint step S2 measured for iron ore; orders stay whole
/// units. It is ignored for an indivisible item, whose stacks must be whole.
/// </summary>
public sealed record PortItemTraits(string DefinitionId, bool Stackable, bool Divisible, decimal UnitMass, decimal? UnitVolume,
    decimal? MaxStackAmount, bool FitsFilter, decimal? Quantum = null)
{
    /// <summary>FixedPoint.PLACES (spike S2): the decimal places of the one Divisible quantum R01 trades.</summary>
    public const int ProvenPlaces = 6;

    /// <summary>The one Divisible quantum R01 trades, 10^-ProvenPlaces (spike S2, exact for iron ore).</summary>
    public const decimal ProvenQuantum = 0.000001m;

    /// <summary>True when amount is a whole number (indivisible) or a whole number of ProvenQuantum (Divisible).</summary>
    public bool OnQuantum(decimal amount) =>
        Divisible ? decimal.Round(amount, ProvenPlaces) == amount : decimal.Truncate(amount) == amount;
}

/// <summary>
/// Whether any OTHER writer of the item can touch the port during the trade (ADR-010 decision 4, port eligibility
/// rule (a)). Isolated: the adapter verified, in this continuation, that nothing else can add or remove the item
/// (for example no connected conveyor port, or conveyor access verified off). Shared: another writer may be active.
/// Unknown: the adapter cannot tell. Only Isolated may trade; a matching net delta alone never proves conservation.
/// </summary>
public enum PortWriters { Unknown, Isolated, Shared }

/// <summary>
/// The bound port container at one instant, read inside the trade's synchronous server-scene continuation.
/// Stacks lists EVERY stack in the container, of every item. SlotLimit is the container's stack-slot count (null:
/// unknown). OnServerScene is the adapter's own answer to "am I on the server scene thread" at read time.
/// MassOnly is the adapter's positive fact that the container has no volume limit (R01 N1b, spike S2). Then
/// VolumeCurrent, VolumeMax and the item's UnitVolume are all null; otherwise all three must be known. A null volume
/// without MassOnly is an unknown fact, never "no limit", so the read is invalid (AGENTS.md: unknown never authorizes).
/// NoStackLimit is the adapter's positive fact (R01 N1c, spike W1b-L) that the container has no stack-slot limit and the
/// item no per-stack maximum: SE2 cargo containers read MaxStacks null and a stackable item has no per-definition stack
/// cap, so only mass limits a buy. Then SlotLimit and the item's MaxStackAmount are both null. Without it, null stack
/// facts stay unknown and a buy refuses (StackLimitUnknown).
/// </summary>
public sealed record PortObservation(string PortKey, IReadOnlyList<PortStack> Stacks, decimal MassCurrent, decimal MassMax,
    decimal? VolumeCurrent, decimal? VolumeMax, int? SlotLimit, PortItemTraits? Item, PortWriters Writers, bool OnServerScene,
    bool MassOnly = false, bool NoStackLimit = false)
{
    public decimal Amount(string definitionId) =>
        Stacks.Where(s => string.Equals(s.DefinitionId, definitionId, StringComparison.Ordinal)).Sum(s => s.Amount);
}

public sealed record PortRead(PortObservation? Observation, string? Failure)
{
    public static PortRead Unavailable(string failure) => new(null, failure);
}

/// <summary>The ONE native effect of a station trade: add (a player Buy) or remove (a player Sell) whole units of one item.</summary>
public sealed record PortMove(string PortKey, string ItemDefinitionId, long Units, bool Add)
{
    public long Signed => Add ? Units : -Units;

    public static PortMove For(StationOrder order) =>
        new(order.PortKey, order.ItemDefinitionId, order.Units, order.Side == TradeSide.Buy);
}

/// <summary>
/// Native seam for one bound port. Observe must only read. Apply performs the ONE native effect of a move that
/// passed PortPreflight and returns the engine's reported moved amount; an exception means the outcome is unknown.
/// Both run on the server scene thread inside LedgerSessionState's writer lock, in one synchronous continuation,
/// so no other project path (another station trade, the Dev fixture path) can interleave on the same port.
/// </summary>
public interface IPortInventory
{
    PortRead Observe(string portKey, string itemDefinitionId);
    decimal Apply(PortMove move);
}

/// <summary>
/// The host's presence fact for one trade (ADR-010 decision 6): the distance from the player's character, or the
/// grid they control, to the port block, measured on the server scene in the trade's continuation (spike S4). The
/// ledger stores no positions; the fact is used once and dropped. PortKey binds the fact to the port it measured.
/// </summary>
public sealed record StationPresence(string PortKey, double DistanceMeters)
{
    public const double MaxTradeDistanceMeters = 50;
}

public enum PortRefusal
{
    None, Unavailable, WrongPort, NotServerScene, WritersUnknown, NotIsolated, ItemUnknown, NotStackable, Divisible,
    InvalidObservation, Metadata, FractionalQuantity, FilterRejects, StaleInventory, InsufficientUnits,
    InsufficientMass, InsufficientVolume, StackLimitUnknown, InsufficientSlots,
    // The engine reported nothing moved and a second read shows the port exactly as before: a clean no-op.
    NothingMoved
}

/// <summary>
/// Exact prechecks before the one native effect. Wider than the ADR-008 fixture preflight, as R01 E3 plans it: the
/// port may hold zero, one or several stacks of the item; a buy must fit by mass, by volume (unless the container is
/// mass only) and into FREE stack slots (merging into a partly filled stack is not relied on: the inspected native
/// path can hit a stack limit after it has debited, so it is only relaxed after spike S2 proves it). Unknown facts
/// refuse; they never authorize. R01 N1b: a Divisible item with exactly the proven 1e-6 quantum may hold fractional
/// stacks; BeforeUnits is the floor of the exact total and ExpectedBeforeUnits is matched against it, while the order
/// still moves whole units, so a sell of every whole unit leaves the fraction behind.
/// </summary>
public static class PortPreflight
{
    public static (PortRefusal Refusal, long BeforeUnits) Check(PortObservation? observation, PortMove move, long expectedBeforeUnits)
    {
        ArgumentNullException.ThrowIfNull(move);
        // Extreme adapter values (a sum or slot count past decimal range) are an invalid read, never an exception.
        try { return Checked(observation, move, expectedBeforeUnits); }
        catch (OverflowException) { return (PortRefusal.InvalidObservation, -1); }
    }

    private static (PortRefusal Refusal, long BeforeUnits) Checked(PortObservation? observation, PortMove move, long expectedBeforeUnits)
    {
        if (observation is null) return (PortRefusal.Unavailable, -1);
        if (!string.Equals(observation.PortKey, move.PortKey, StringComparison.Ordinal)) return (PortRefusal.WrongPort, -1);
        if (!observation.OnServerScene) return (PortRefusal.NotServerScene, -1);
        if (observation.Writers == PortWriters.Shared) return (PortRefusal.NotIsolated, -1);
        if (observation.Writers != PortWriters.Isolated) return (PortRefusal.WritersUnknown, -1);
        var item = observation.Item;
        if (item is null || !string.Equals(item.DefinitionId, move.ItemDefinitionId, StringComparison.Ordinal))
            return (PortRefusal.ItemUnknown, -1);
        if (!item.Stackable) return (PortRefusal.NotStackable, -1);
        // Ore and other divisible items need an exact quantum proven by spike S2 (ADR-010 decision 2): only 1e-6.
        if (item.Divisible && item.Quantum != PortItemTraits.ProvenQuantum) return (PortRefusal.Divisible, -1);
        if (!Sane(observation)) return (PortRefusal.InvalidObservation, -1);
        var stacks = Stacks(observation, move.ItemDefinitionId);
        if (stacks.Any(s => s.HasMetadata)) return (PortRefusal.Metadata, -1);
        if (stacks.Any(s => !item.OnQuantum(s.Amount))) return (PortRefusal.FractionalQuantity, -1);
        if (!item.FitsFilter) return (PortRefusal.FilterRejects, -1);
        // Whole units only: a Divisible item's fraction is never traded and stays in the port.
        if (WholeUnits(observation.Amount(move.ItemDefinitionId)) is not { } before)
            return (PortRefusal.InvalidObservation, -1);
        if (before != expectedBeforeUnits) return (PortRefusal.StaleInventory, before);
        // A known stack limit must be sane for both sides: verification checks every item stack against it after the
        // move, so a stack already over it would quarantine a correct sell.
        if (item.MaxStackAmount is { } limit && (limit < 1 || decimal.Truncate(limit) != limit || stacks.Any(s => s.Amount > limit)))
            return (PortRefusal.InvalidObservation, before);
        if (!move.Add) return move.Units > before ? (PortRefusal.InsufficientUnits, before) : (PortRefusal.None, before);

        // A buy adds units: mass, volume (unless mass only) and free slots.
        if (!Product(move.Units, item.UnitMass, out var mass)) return (PortRefusal.InvalidObservation, before);
        // Exact sums: a total rounded past 28 significant digits is an invalid read, not a fit.
        if (!Sum(observation.MassCurrent, mass, out var massAfter)) return (PortRefusal.InvalidObservation, before);
        if (massAfter > observation.MassMax) return (PortRefusal.InsufficientMass, before);
        if (item.UnitVolume is { } unitVolume)
        {
            // Sane (above) guarantees both volumes are known when the unit volume is.
            if (!Product(move.Units, unitVolume, out var volume) || !Sum(observation.VolumeCurrent!.Value, volume, out var volumeAfter))
                return (PortRefusal.InvalidObservation, before);
            if (volumeAfter > observation.VolumeMax!.Value) return (PortRefusal.InsufficientVolume, before);
        }
        // R01 N1c: a container positively read as having no stack limit is limited by mass alone (checked above).
        if (observation.NoStackLimit) return (PortRefusal.None, before);
        if (item.MaxStackAmount is not { } stackMax || observation.SlotLimit is not { } slots) return (PortRefusal.StackLimitUnknown, before);
        var free = slots - observation.Stacks.Count;
        var needed = (move.Units + stackMax - 1) / stackMax;
        return decimal.Truncate(needed) > free ? (PortRefusal.InsufficientSlots, before) : (PortRefusal.None, before);
    }

    internal static long? WholeUnits(decimal amount) => amount is >= 0 and <= FrontierMarket.MaxQuantity
        ? (long)decimal.Floor(amount) : null;

    internal static PortStack[] Stacks(PortObservation observation, string definitionId) =>
        observation.Stacks.Where(s => string.Equals(s.DefinitionId, definitionId, StringComparison.Ordinal)).ToArray();

    // checked and exact: a rounded product would let the verification accept a delta the preflight never computed.
    internal static bool Product(long units, decimal per, out decimal product)
    {
        product = 0m;
        try { product = checked(units * per); }
        catch (OverflowException) { return false; }
        return ExactTransferArithmetic.Product(units, per, product);
    }

    // checked and exact, as TransferPreflight does: decimal + rounds silently once the result needs more than 28 digits.
    internal static bool Sum(decimal left, decimal right, out decimal sum)
    {
        sum = 0m;
        try { sum = checked(left + right); }
        catch (OverflowException) { return false; }
        return ExactTransferArithmetic.Sum(left, right, sum);
    }

    private static bool Sane(PortObservation o) =>
        o.Stacks is not null && o.Stacks.All(s => s is not null && s.DefinitionId is { Length: > 0 } && s.Amount > 0) &&
        o.MassCurrent >= 0 && o.MassMax >= o.MassCurrent && o.Item!.UnitMass > 0 && Volumes(o) &&
        (o.SlotLimit is null || o.SlotLimit >= 0 && o.Stacks.Count <= o.SlotLimit) &&
        // NoStackLimit claims both stack facts are absent; a known slot or stack limit beside it is a contradiction.
        (!o.NoStackLimit || o.SlotLimit is null && o.Item!.MaxStackAmount is null);

    // A container read as mass-only has all three volume facts null; any other has all three known and sane. Anything
    // else (a mix, or null volumes the adapter did not positively read as mass-only) is an invalid read.
    private static bool Volumes(PortObservation o) => o.MassOnly
        ? o.VolumeCurrent is null && o.VolumeMax is null && o.Item!.UnitVolume is null
        : o.VolumeCurrent is { } current && o.VolumeMax is { } max && o.Item!.UnitVolume is { } unit &&
          current >= 0 && max >= current && unit > 0;
}

/// <summary>
/// Exact-delta reconciliation after the one native effect. The engine reported exactly Units moved; the port is
/// still the same, still isolated and still read on the server scene; the item total moved by exactly the signed
/// units; every other item's stacks are identical; mass and volume moved by exactly Units times the unit values (a
/// mass-only port must read no volume both times); capacity, slots and item traits are unchanged; no item stack
/// carries metadata, an amount off the item's quantum (any fraction of an indivisible item) or more than the stack
/// limit. Anything else is not a verified effect and quarantines.
/// </summary>
public static class PortVerification
{
    public static IReadOnlyList<string> Check(PortObservation before, PortObservation? after, PortMove move, decimal? moved)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(move);
        var failures = new List<string>();
        if (moved != move.Units) failures.Add("movedAmount");
        if (after is null) { failures.Add("afterUnavailable"); return failures; }
        if (!string.Equals(after.PortKey, before.PortKey, StringComparison.Ordinal)) failures.Add("portKey");
        if (!after.OnServerScene) failures.Add("serverScene");
        if (after.Writers != PortWriters.Isolated) failures.Add("writers");
        if (after.Item != before.Item) failures.Add("itemTraits");
        if (after.Stacks is null || after.Stacks.Any(s => s is null)) { failures.Add("stacks"); return failures; }
        var item = move.ItemDefinitionId;
        if (after.Amount(item) != before.Amount(item) + move.Signed) failures.Add("targetDelta");
        var stacks = PortPreflight.Stacks(after, item);
        if (stacks.Any(s => s.HasMetadata)) failures.Add("targetMetadata");
        // On the quantum of the traits read BEFORE the move (a traits change is its own failure above).
        if (stacks.Any(s => s.Amount <= 0 || before.Item?.OnQuantum(s.Amount) != true)) failures.Add("targetFractional");
        if (before.Item?.MaxStackAmount is { } stackMax && stacks.Any(s => s.Amount > stackMax)) failures.Add("stackLimit");
        if (!Others(before, item).SequenceEqual(Others(after, item))) failures.Add("otherStacks");
        var unitMass = before.Item?.UnitMass ?? 0m;
        // Exact: the after value must equal before + delta with no rounding (ExactTransferArithmetic), not merely compare
        // equal to a rounded decimal sum.
        if (!PortPreflight.Product(move.Signed, unitMass, out var mass) ||
            !ExactTransferArithmetic.Sum(before.MassCurrent, mass, after.MassCurrent))
            failures.Add("massDelta");
        if (!VolumeExact(before, after, move)) failures.Add("volumeDelta");
        if (after.MassMax != before.MassMax || after.VolumeMax != before.VolumeMax || after.SlotLimit != before.SlotLimit ||
            after.MassOnly != before.MassOnly || after.NoStackLimit != before.NoStackLimit)
            failures.Add("capacity");
        if (after.SlotLimit is { } slots && after.Stacks.Count > slots) failures.Add("slots");
        return failures;
    }

    /// <summary>
    /// True only when the engine reported zero moved AND the second read is identical to the first: same port, still
    /// isolated and on the server scene, every stack (order-insensitive), mass, volume, capacity and traits. Isolation
    /// matters: on a shared port a no-op could be masked by another writer moving the same units the other way.
    /// </summary>
    public static bool NothingMoved(PortObservation before, PortObservation? after, decimal? moved)
    {
        ArgumentNullException.ThrowIfNull(before);
        if (moved != 0m || after is null || after.Stacks is null || after.Stacks.Any(s => s is null)) return false;
        return string.Equals(after.PortKey, before.PortKey, StringComparison.Ordinal) && after.OnServerScene &&
            after.Writers == PortWriters.Isolated && before.Writers == PortWriters.Isolated && after.Item == before.Item &&
            after.MassCurrent == before.MassCurrent && after.MassMax == before.MassMax &&
            after.VolumeCurrent == before.VolumeCurrent && after.VolumeMax == before.VolumeMax && after.SlotLimit == before.SlotLimit &&
            after.MassOnly == before.MassOnly && after.NoStackLimit == before.NoStackLimit &&
            Ordered(before.Stacks).SequenceEqual(Ordered(after.Stacks));
    }

    // Known volumes move by exactly Units times the unit volume. A mass-only port (no volumes and no unit volume before)
    // must read no volume after either: a volume appearing or vanishing is not a verified effect.
    private static bool VolumeExact(PortObservation before, PortObservation after, PortMove move)
    {
        if (before.MassOnly || before.VolumeCurrent is not { } current || before.Item?.UnitVolume is not { } unitVolume)
            return before.MassOnly && before.VolumeCurrent is null && before.Item?.UnitVolume is null &&
                after.MassOnly && after.VolumeCurrent is null;
        return after.VolumeCurrent is { } next && PortPreflight.Product(move.Signed, unitVolume, out var volume) &&
            ExactTransferArithmetic.Sum(current, volume, next);
    }

    private static IEnumerable<PortStack> Ordered(IEnumerable<PortStack> stacks) =>
        stacks.OrderBy(s => s.DefinitionId, StringComparer.Ordinal).ThenBy(s => s.Amount).ThenBy(s => s.HasMetadata);

    private static IEnumerable<PortStack> Others(PortObservation observation, string item) =>
        Ordered(observation.Stacks.Where(s => !string.Equals(s.DefinitionId, item, StringComparison.Ordinal)));
}

/// <summary>
/// Outcome of one station trade. Replayed: the order's receipt was already in the journal; no port I/O was made
/// and nothing was published (an Uncertain recorded outcome replays as StationUncertain, never acceptance).
/// Admission is StationExchange.Admit's classification when the order got that far.
/// </summary>
public sealed record StationTradeResult(LedgerCommandRefusal Refusal, string? Error, LedgerSnapshot? Snapshot,
    StationReceipt? Receipt, bool Replayed, bool NativeInvoked, PortObservation? Before, PortObservation? After,
    IReadOnlyList<string> VerificationFailures, PortRefusal PortRefusal = PortRefusal.None,
    StationAdmissionKind? Admission = null)
{
    public bool Accepted => Refusal == LedgerCommandRefusal.None;

    /// <summary>
    /// The reason code and the raw port facts behind a refusal, added by the host after the ledger decided (null: accepted,
    /// replayed, or the host could not measure). Never used to decide anything.
    /// </summary>
    public PortRefusalDiagnostics? Diagnostics { get; init; }
}

/// <summary>
/// Outcome of "Acknowledge and resume" (LedgerSessionState.AcknowledgeUncertain, R01 N1e). Receipt is the acknowledged
/// Uncertain receipt with its resolution. Replayed: it already carried that resolution, so nothing was published.
/// Resumed: the published ledger is Active again; false when another witness or a recovery journal keeps the quarantine.
/// It never refunds or compensates: CanCommitPayment is always false.
/// </summary>
public sealed record StationAcknowledgeResult(LedgerCommandRefusal Refusal, string? Error, LedgerSnapshot? Snapshot,
    StationReceipt? Receipt, bool Replayed, bool Resumed)
{
    public bool Accepted => Refusal == LedgerCommandRefusal.None;
    public bool CanCommitPayment => false;
}
