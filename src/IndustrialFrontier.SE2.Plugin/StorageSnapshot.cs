using System.Globalization;

namespace IndustrialFrontier.SE2.Plugin;

// Diagnostic coordinates/definition IDs, NOT durable world/entity identifiers.
public sealed record StorageItem(string DefinitionId, string DefinitionName, decimal Amount);

public sealed record StorageCandidate(
    string GridKey, string BlockDefinitionId, string BlockDefinitionName,
    string BlockPosition, string BlockOrientation, int InventorySlot,
    string InventoryDefinitionId, string InventoryDefinitionName,
    decimal MassCurrent, decimal MassMax, bool LootGenerated,
    IReadOnlyList<StorageItem> Items)
{
    public string Key => $"{GridKey}/{BlockPosition}/{BlockDefinitionId}/{InventorySlot}";
}

/// <summary>Bounds captured data; not a wall-clock or native traversal budget.</summary>
public sealed record StorageReadLimits(
    int MaxGrids = 128, int MaxBlocks = 20_000,
    int MaxInventories = 4_096, int MaxItemStacks = 16_384)
{
    public static StorageReadLimits Default { get; } = new();

    internal void Validate()
    {
        if (MaxGrids is < 1 or > 256 || MaxBlocks is < 1 or > 100_000 ||
            MaxInventories is < 1 or > 4_096 || MaxItemStacks is < 1 or > 16_384)
            throw new ArgumentOutOfRangeException(nameof(StorageReadLimits), "Inspection limits are outside the supported range.");
    }
}

// Counts describe work performed, not a partial inventory result. ObservedAtLeast is the
// first rejected element (limit + 1), not a claim to have counted the rest of the world.
public sealed record StorageLimitViolation(string Budget, int Limit, int ObservedAtLeast);
public sealed record StorageReadStatistics(string Scope, int GridsVisited, int GridsMatched,
    int BlocksCaptured, int InventoriesCaptured, int ItemStacksCaptured);

public sealed record StorageInspection(
    string? Failure, bool OnServerSceneThread, string? ThreadName,
    int GridCount, int CandidateCount, string? SelectionFilter,
    StorageCandidate? Selected, IReadOnlyList<StorageCandidate> FirstCandidates)
{
    public const int MaxListedCandidates = 48;
    public const int MaxSummarizedItems = 16;
    public const string AmbiguousSelection = "AmbiguousSelection";
    public StorageLimitViolation? LimitViolation { get; init; }
    public StorageReadStatistics? Statistics { get; init; }

    public static StorageInspection Failed(string failure, bool onServerSceneThread = false, string? threadName = null) =>
        new(failure, onServerSceneThread, threadName, 0, 0, null, null, []);

    public string Summary()
    {
        if (Failure is not null)
        {
            var detail = LimitViolation is { } limit
                ? string.Create(CultureInfo.InvariantCulture,
                    $" Budget {limit.Budget}: limit {limit.Limit}, observed at least {limit.ObservedAtLeast}.")
                : string.Empty;
            return $"Storage inspection failed: {Failure}." + detail;
        }
        if (Selected is null)
            return $"Storage inspection on server scene thread: {GridCount} grid(s), {CandidateCount} storage inventory(ies), none selected.";
        var items = Selected.Items.Count == 0 ? "empty" : string.Join(", ",
            Selected.Items.Take(MaxSummarizedItems).Select(i =>
                $"{i.DefinitionName} {i.Amount.ToString(CultureInfo.InvariantCulture)}"));
        if (Selected.Items.Count > MaxSummarizedItems)
            items += $"; {Selected.Items.Count - MaxSummarizedItems} more stack(s) omitted from summary";
        return $"Storage inspection on server scene thread: {GridCount} grid(s), {CandidateCount} storage inventory(ies); " +
            $"selected {Selected.BlockDefinitionName} at {Selected.GridKey}/{Selected.BlockPosition} " +
            $"inventory {Selected.InventoryDefinitionName}{(Selected.LootGenerated ? " (encounter loot)" : "")}: {items}.";
    }
}

public static class StorageSelection
{
    public static IReadOnlyList<StorageCandidate> Order(IEnumerable<StorageCandidate> candidates) =>
        candidates.OrderBy(c => c.LootGenerated)
            .ThenBy(c => c.GridKey, StringComparer.Ordinal)
            .ThenBy(c => c.BlockPosition, StringComparer.Ordinal)
            .ThenBy(c => c.BlockDefinitionId, StringComparer.Ordinal)
            .ThenBy(c => c.InventorySlot).ToArray();

    // Empty/name selectors are diagnostic discovery, not a stable binding.
    // An exact key must have exactly one match; never resolve a collision by enumeration order.
    public static StorageCandidate? Select(IReadOnlyList<StorageCandidate> ordered, string? selector)
    {
        if (string.IsNullOrEmpty(selector)) return ordered.FirstOrDefault();
        if (!selector.Contains('/'))
            return ordered.FirstOrDefault(c => c.BlockDefinitionName.Contains(selector, StringComparison.OrdinalIgnoreCase));
        var matches = ordered.Where(c => string.Equals(c.Key, selector, StringComparison.Ordinal)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    public static StorageInspection Build(int gridCount, IEnumerable<StorageCandidate> candidates,
        string? blockNameFilter, string? threadName)
    {
        var ordered = Order(candidates);
        var selected = Select(ordered, blockNameFilter);
        var key = blockNameFilter?.Contains('/') == true ? blockNameFilter : selected?.Key;
        var ambiguous = key is not null && ordered.Count(c => string.Equals(c.Key, key, StringComparison.Ordinal)) > 1;
        return new StorageInspection(ambiguous ? StorageInspection.AmbiguousSelection : null,
            true, threadName, gridCount, ordered.Count, blockNameFilter,
            ambiguous ? null : selected, ordered.Take(StorageInspection.MaxListedCandidates).ToArray());
    }

    public static string GridKey(int blockCount, (double X, double Y, double Z)? world)
    {
        var at = "unplaced";
        if (world is { } w)
        {
            if (!double.IsFinite(w.X) || !double.IsFinite(w.Y) || !double.IsFinite(w.Z))
                throw new InvalidDataException("Non-finite grid position.");
            // Do not overflow/truncate an Int32 for distant grids. Still a rounded diagnostic key.
            at = string.Join(",", Math.Round(w.X).ToString("0", CultureInfo.InvariantCulture),
                Math.Round(w.Y).ToString("0", CultureInfo.InvariantCulture),
                Math.Round(w.Z).ToString("0", CultureInfo.InvariantCulture));
        }
        return string.Create(CultureInfo.InvariantCulture, $"grid[{blockCount}@{at}]");
    }

    public static string Position(int x, int y, int z) =>
        string.Create(CultureInfo.InvariantCulture, $"{x},{y},{z}");
}
