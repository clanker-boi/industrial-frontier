using System.Globalization;
using System.Text.RegularExpressions;

namespace IndustrialFrontier.SE2.Plugin;

// DEV BUILD ONLY (Configuration=Dev): the opt-in positional storage inspection (IF_R00_STORAGE_BLOCK) used by the playtest and ledger drivers.
// Listed only in the Dev item group of PluginSources.props; never part of the Player plugin.

// Diagnostic coordinates and definitions, NOT durable world/entity identifiers.
// Local evidence establishes correspondence for the tested stationary fixture only.
public sealed record StorageItem(string DefinitionId, string DefinitionName, decimal Amount);
public sealed record StorageCandidate(
    string GridKey, string BlockDefinitionId, string BlockDefinitionName,
    string BlockPosition, string BlockOrientation, int InventorySlot,
    string InventoryDefinitionId, string InventoryDefinitionName,
    decimal MassCurrent, decimal MassMax, bool LootGenerated, IReadOnlyList<StorageItem> Items,
    string? GridWorldPosition = null, string? GridRuntimeHandle = null, string? BlockRuntimeHandle = null)
{
    public string Key => $"{GridKey}/{BlockPosition}/{BlockDefinitionId}/{InventorySlot}";
}

/// <summary>Bounds captured data; not a wall-clock or native traversal budget.</summary>
public sealed record StorageReadLimits(int MaxGrids = 128, int MaxBlocks = 20_000,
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
    StorageCandidate? Selected, IReadOnlyList<StorageCandidate> FirstCandidates,
    IReadOnlyList<string>? SelectedGridComponents = null, IReadOnlyList<string>? SelectedBlockComponents = null)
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
            Selected.Items.Take(MaxSummarizedItems).Select(i => $"{i.DefinitionName} {i.Amount.ToString(CultureInfo.InvariantCulture)}"));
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
        candidates.OrderBy(c => c.LootGenerated).ThenBy(c => c.GridKey, StringComparer.Ordinal)
            .ThenBy(c => c.BlockPosition, StringComparer.Ordinal).ThenBy(c => c.BlockDefinitionId, StringComparer.Ordinal)
            .ThenBy(c => c.InventorySlot).ToArray();
    public const string LootSelector = "@loot";
    public static StorageCandidate? Select(IReadOnlyList<StorageCandidate> ordered, string? selector)
    {
        if (string.IsNullOrEmpty(selector)) return ordered.FirstOrDefault();
        if (selector == LootSelector) return ordered.FirstOrDefault(c => c.LootGenerated && c.Items.Count > 0);
        if (!selector.Contains('/'))
            return ordered.FirstOrDefault(c => c.BlockDefinitionName.Contains(selector, StringComparison.OrdinalIgnoreCase));
        var matches = ordered.Where(c => string.Equals(c.Key, selector, StringComparison.Ordinal)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
    public static StorageInspection Build(int gridCount, IEnumerable<StorageCandidate> candidates, string? blockNameFilter, string? threadName)
    {
        var ordered = Order(candidates);
        var selected = Select(ordered, blockNameFilter);
        var key = blockNameFilter?.Contains('/') == true ? blockNameFilter : selected?.Key;
        var ambiguous = key is not null && ordered.Count(c => string.Equals(c.Key, key, StringComparison.Ordinal)) > 1;
        return new StorageInspection(ambiguous ? StorageInspection.AmbiguousSelection : null, true, threadName,
            gridCount, ordered.Count, blockNameFilter, ambiguous ? null : selected, ordered.Take(MaxListed).ToArray());
    }
    private const int MaxListed = StorageInspection.MaxListedCandidates;
    public static string GridKey(int blockCount, (double X, double Y, double Z)? world)
    {
        var at = "unplaced";
        if (world is { } w)
        {
            if (!double.IsFinite(w.X) || !double.IsFinite(w.Y) || !double.IsFinite(w.Z)) throw new InvalidDataException("Non-finite grid position.");
            at = string.Join(",", Math.Round(w.X).ToString("0", CultureInfo.InvariantCulture),
                Math.Round(w.Y).ToString("0", CultureInfo.InvariantCulture), Math.Round(w.Z).ToString("0", CultureInfo.InvariantCulture));
        }
        return string.Create(CultureInfo.InvariantCulture, $"grid[{blockCount}@{at}]");
    }
    public static string Position(int x, int y, int z) => string.Create(CultureInfo.InvariantCulture, $"{x},{y},{z}");
    public static string PrecisePosition((double X, double Y, double Z)? world)
    {
        if (world is not { } w) return "unplaced";
        if (!double.IsFinite(w.X) || !double.IsFinite(w.Y) || !double.IsFinite(w.Z)) throw new InvalidDataException("Non-finite grid position.");
        return string.Create(CultureInfo.InvariantCulture, $"{w.X:F3},{w.Y:F3},{w.Z:F3}");
    }
}
public sealed record StorageComparison(bool BothPresent, bool KeyMatched, bool DefinitionsMatched,
    bool PositionMatched, bool ContentsMatched, bool? RuntimeHandlesMatched)
{
    // Diagnostic correspondence, not durable identity, owner authentication or write authority.
    public bool IdentityMatched => BothPresent && KeyMatched && DefinitionsMatched;
    public bool Persisted => IdentityMatched && PositionMatched && ContentsMatched;
}
public static class StorageIdentity
{
    // The inspected retail surfaces exposed no durable grid/block IDs. This is NOT proof that
    // the entire engine has none. Positional correspondence cannot identify moving/replaced grids.
    public const string Scheme = "positional";
    public static StorageComparison Compare(StorageCandidate? baseline, StorageCandidate? observed)
    {
        if (baseline is null || observed is null) return new(false, false, false, false, false, null);
        var key = KnownKey(baseline) && KnownKey(observed) && string.Equals(baseline.Key, observed.Key, StringComparison.Ordinal);
        var definitions = KnownId(baseline.BlockDefinitionId) && KnownId(baseline.InventoryDefinitionId) &&
            string.Equals(baseline.BlockDefinitionId, observed.BlockDefinitionId, StringComparison.Ordinal) &&
            string.Equals(baseline.InventoryDefinitionId, observed.InventoryDefinitionId, StringComparison.Ordinal) && baseline.LootGenerated == observed.LootGenerated;
        var position = KnownPosition(baseline.GridWorldPosition) && KnownPosition(observed.GridWorldPosition) &&
            string.Equals(baseline.GridWorldPosition, observed.GridWorldPosition, StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(baseline.BlockOrientation) && !baseline.BlockOrientation.Any(char.IsControl) &&
            string.Equals(baseline.BlockOrientation, observed.BlockOrientation, StringComparison.Ordinal);
        var contents = KnownContents(baseline) && KnownContents(observed) && baseline.MassCurrent == observed.MassCurrent &&
            baseline.MassMax == observed.MassMax && baseline.Items.SequenceEqual(observed.Items);
        bool? handles = string.IsNullOrWhiteSpace(baseline.GridRuntimeHandle) || string.IsNullOrWhiteSpace(observed.GridRuntimeHandle) ||
            string.IsNullOrWhiteSpace(baseline.BlockRuntimeHandle) || string.IsNullOrWhiteSpace(observed.BlockRuntimeHandle)
            ? null : baseline.GridRuntimeHandle == observed.GridRuntimeHandle && baseline.BlockRuntimeHandle == observed.BlockRuntimeHandle;
        return new(true, key, definitions, position, contents, handles);
    }
    private static bool KnownId(string? value) => Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty;
    private static bool KnownKey(StorageCandidate value) => value.InventorySlot >= 0 &&
        value.GridKey is { Length: < 256 } && Regex.IsMatch(value.GridKey, @"\Agrid\[[1-9][0-9]*@-?[0-9]+,-?[0-9]+,-?[0-9]+\]\z", RegexOptions.CultureInvariant) &&
        value.BlockPosition is { Length: < 128 } && Regex.IsMatch(value.BlockPosition, @"\A-?[0-9]+,-?[0-9]+,-?[0-9]+\z", RegexOptions.CultureInvariant);
    private static bool KnownPosition(string? value)
    {
        if (value is not { Length: > 0 and < 256 }) return false;
        var parts = value.Split(',');
        return parts.Length == 3 && parts.All(p => Regex.IsMatch(p, @"\A-?[0-9]+\.[0-9]{3}\z", RegexOptions.CultureInvariant) &&
            double.TryParse(p, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number));
    }
    private static bool KnownContents(StorageCandidate value) => value.MassCurrent >= 0 && value.MassMax >= value.MassCurrent &&
        value.Items is { Count: <= 16_384 } && value.Items.All(i => i is not null && KnownId(i.DefinitionId) && i.Amount >= 0);
}
