using System.Text.RegularExpressions;
using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

// DEV BUILD ONLY in the plugin: linked from PluginSources.props only for Configuration=Dev (ADR-008 fixture
// mutation). The shared IndustrialFrontier.SE2 contract assembly compiles it for the contract tests.

/// <summary>One stack as the native adapter read it. Amount is the exact FixedPoint value as a decimal.</summary>
public sealed record FixtureStack(string DefinitionId, decimal Amount, bool HasMetadata);

/// <summary>Definition facts for the intent's item, read from the live definition object.</summary>
public sealed record FixtureItemTraits(string DefinitionId, bool Stackable, bool Divisible, decimal UnitMass, bool FitsFilter);

/// <summary>
/// The selected fixture container at one instant, read on the server scene thread inside the same
/// synchronous continuation as the effect. Target is null when the container holds no stack of the item.
/// </summary>
public sealed record FixtureObservation(string FixtureKey, IReadOnlyList<FixtureStack> Stacks, decimal MassCurrent,
    decimal MassMax, FixtureItemTraits? Target, string? ThreadName)
{
    public decimal Amount(string definitionId) =>
        Stacks.Where(s => string.Equals(s.DefinitionId, definitionId, StringComparison.Ordinal)).Sum(s => s.Amount);
}

public sealed record FixtureRead(FixtureObservation? Observation, string? Failure)
{
    public static FixtureRead Unavailable(string failure) => new(null, failure);
}

/// <summary>
/// Native seam. Observe must only read. Apply performs the ONE native effect for an intent that passed
/// FixturePreflight and returns the engine's reported moved amount; an exception means the outcome is unknown.
/// Both run on the server scene thread inside LedgerSessionState's writer lock.
/// </summary>
public interface IFixtureInventory
{
    FixtureRead Observe(string itemDefinitionId);
    decimal Apply(FixtureIntent intent);
}

/// <summary>
/// DEFAULT OFF. Writes need this grant, bound to ONE exact positional fixture key (the EDGE-003 key shape)
/// AND to the ONE live ledger session generation it was issued for, so it cannot outlive that world.
/// Creation is internal: only LedgerRuntime's guarded TryGrantFixtureWrites path (after the guarded test
/// driver's explicit opt-in in its private-run config) and the contract tests can mint one.
/// </summary>
public sealed class FixtureWriteGrant
{
    private static readonly Regex ExactKey = new(
        @"\Agrid\[[1-9][0-9]*@-?[0-9]+,-?[0-9]+,-?[0-9]+\]/-?[0-9]+,-?[0-9]+,-?[0-9]+/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/[0-9]\z",
        RegexOptions.CultureInvariant);

    private FixtureWriteGrant(string fixtureKey, Guid sessionGeneration)
    {
        FixtureKey = fixtureKey;
        SessionGeneration = sessionGeneration;
    }

    public string FixtureKey { get; }
    public Guid SessionGeneration { get; }

    public static bool IsExactKey(string? key) => key is { Length: <= FixtureExchange.MaxKeyLength } && ExactKey.IsMatch(key);

    internal static FixtureWriteGrant? TryCreate(string? fixtureKey, Guid sessionGeneration) =>
        IsExactKey(fixtureKey) && sessionGeneration != Guid.Empty ? new(fixtureKey!, sessionGeneration) : null;

    public bool Allows(string? fixtureKey, Guid sessionGeneration) =>
        sessionGeneration != Guid.Empty && sessionGeneration == SessionGeneration &&
        string.Equals(FixtureKey, fixtureKey, StringComparison.Ordinal);
}

public enum FixtureRefusal
{
    None, Unavailable, WrongFixture, TargetMissing, NotStackable, Metadata, MultipleStacks, FilterRejects,
    FractionalQuantity, StaleInventory, InsufficientUnits, InsufficientCapacity,
    // The engine reported nothing moved and a second read shows the container exactly as before: a clean no-op.
    NothingMoved
}

/// <summary>
/// Exact prechecks (ADR-005 step 2). Only one existing whole-unit stack of a stackable item without metadata
/// qualifies, so the inspected native add/remove paths have exactly one possible outcome.
/// </summary>
public static class FixturePreflight
{
    public static (FixtureRefusal Refusal, long BeforeUnits) Check(FixtureObservation? observation, FixtureIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (observation is null) return (FixtureRefusal.Unavailable, -1);
        if (!string.Equals(observation.FixtureKey, intent.FixtureKey, StringComparison.Ordinal)) return (FixtureRefusal.WrongFixture, -1);
        var stacks = observation.Stacks.Where(s => string.Equals(s.DefinitionId, intent.ItemDefinitionId, StringComparison.Ordinal)).ToArray();
        var traits = observation.Target;
        if (stacks.Length == 0 || traits is null || !string.Equals(traits.DefinitionId, intent.ItemDefinitionId, StringComparison.Ordinal))
            return (FixtureRefusal.TargetMissing, -1);
        if (!traits.Stackable) return (FixtureRefusal.NotStackable, -1);
        if (stacks.Length != 1) return (FixtureRefusal.MultipleStacks, -1);
        if (stacks[0].HasMetadata) return (FixtureRefusal.Metadata, -1);
        if (!traits.FitsFilter) return (FixtureRefusal.FilterRejects, -1);
        var amount = stacks[0].Amount;
        if (amount < 0 || decimal.Truncate(amount) != amount || amount > FrontierMarket.MaxQuantity ||
            traits.UnitMass <= 0 || observation.MassMax < observation.MassCurrent || observation.MassCurrent < 0)
            return (FixtureRefusal.FractionalQuantity, -1);
        var before = (long)amount;
        if (before != intent.ExpectedBeforeUnits) return (FixtureRefusal.StaleInventory, before);
        if (intent.Direction == FixtureDirection.Withdraw && intent.Units > before) return (FixtureRefusal.InsufficientUnits, before);
        if (intent.Direction == FixtureDirection.Deposit && traits.UnitMass * intent.Units > observation.MassMax - observation.MassCurrent)
            return (FixtureRefusal.InsufficientCapacity, before);
        return (FixtureRefusal.None, before);
    }
}

/// <summary>
/// Exact-delta reconciliation: the engine reported exactly Units moved, the target went from before to
/// before +/- Units, every other stack is identical, mass moved by exactly Units * UnitMass and the
/// container limit is unchanged. Anything else is not a verified effect.
/// </summary>
public static class FixtureVerification
{
    public static IReadOnlyList<string> Check(FixtureObservation before, FixtureObservation? after, FixtureIntent intent, decimal? moved)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(intent);
        var failures = new List<string>();
        if (moved != intent.Units) failures.Add("movedAmount");
        if (after is null) { failures.Add("afterUnavailable"); return failures; }
        if (!string.Equals(after.FixtureKey, before.FixtureKey, StringComparison.Ordinal)) failures.Add("fixtureKey");
        var signed = FixtureExchange.Signed(intent);
        if (after.Amount(intent.ItemDefinitionId) != before.Amount(intent.ItemDefinitionId) + signed) failures.Add("targetDelta");
        var expectedTargetStacks = before.Amount(intent.ItemDefinitionId) + signed == 0 ? 0 : 1;
        if (after.Stacks.Count(s => s.DefinitionId == intent.ItemDefinitionId) != expectedTargetStacks) failures.Add("targetStacks");
        if (after.Stacks.Any(s => s.DefinitionId == intent.ItemDefinitionId && s.HasMetadata)) failures.Add("targetMetadata");
        if (!Others(before, intent).SequenceEqual(Others(after, intent))) failures.Add("otherStacks");
        var unitMass = before.Target?.UnitMass ?? 0m;
        if (after.MassCurrent != before.MassCurrent + signed * unitMass) failures.Add("massDelta");
        if (after.MassMax != before.MassMax) failures.Add("massMax");
        return failures;
    }

    /// <summary>
    /// True only when the engine reported zero moved AND the second read is identical to the first: same key,
    /// same stacks (all of them, order-insensitive), same mass and limit. Then nothing happened natively.
    /// </summary>
    public static bool NothingMoved(FixtureObservation before, FixtureObservation? after, decimal? moved)
    {
        ArgumentNullException.ThrowIfNull(before);
        if (moved != 0m || after is null) return false;
        static IEnumerable<FixtureStack> All(FixtureObservation o) =>
            o.Stacks.OrderBy(s => s.DefinitionId, StringComparer.Ordinal).ThenBy(s => s.Amount).ThenBy(s => s.HasMetadata);
        return string.Equals(after.FixtureKey, before.FixtureKey, StringComparison.Ordinal) &&
            after.MassCurrent == before.MassCurrent && after.MassMax == before.MassMax &&
            All(before).SequenceEqual(All(after));
    }

    private static IEnumerable<FixtureStack> Others(FixtureObservation observation, FixtureIntent intent) =>
        observation.Stacks.Where(s => !string.Equals(s.DefinitionId, intent.ItemDefinitionId, StringComparison.Ordinal))
            .OrderBy(s => s.DefinitionId, StringComparer.Ordinal).ThenBy(s => s.Amount).ThenBy(s => s.HasMetadata);
}

/// <summary>Outcome of one fixture command. Replayed is an accepted no-op: no native call was made.</summary>
public sealed record FixtureCommandResult(LedgerCommandRefusal Refusal, string? Error, LedgerSnapshot? Snapshot,
    FixtureReceipt? Receipt, bool Replayed, bool NativeInvoked, FixtureObservation? Before, FixtureObservation? After,
    IReadOnlyList<string> VerificationFailures, FixtureRefusal FixtureRefusal = FixtureRefusal.None)
{
    public bool Accepted => Refusal == LedgerCommandRefusal.None;
}
