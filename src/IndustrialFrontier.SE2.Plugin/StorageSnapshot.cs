using System.Globalization;

namespace IndustrialFrontier.SE2.Plugin;

// Diagnostic coordinates/definition IDs, NOT durable world/entity identifiers. Retail has no
// persistent per-entity identifier for grids or blocks (see StorageIdentity), so the positional
// key is the best available identity; it was observed to survive save/load for grids that did
// not move. Runtime entity handles are recorded as observations only.
public sealed record StorageItem(string DefinitionId, string DefinitionName, decimal Amount);

public sealed record StorageCandidate(
    string GridKey, string BlockDefinitionId, string BlockDefinitionName,
    string BlockPosition, string BlockOrientation, int InventorySlot,
    string InventoryDefinitionId, string InventoryDefinitionName,
    decimal MassCurrent, decimal MassMax, bool LootGenerated,
    IReadOnlyList<StorageItem> Items,
    string? GridWorldPosition = null, string? GridRuntimeHandle = null, string? BlockRuntimeHandle = null)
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

public sealed record StorageInspection(
    string? Failure, bool OnServerSceneThread, string? ThreadName,
    int GridCount, int CandidateCount, string? SelectionFilter,
    StorageCandidate? Selected, IReadOnlyList<StorageCandidate> FirstCandidates,
    IReadOnlyList<string>? SelectedGridComponents = null, IReadOnlyList<string>? SelectedBlockComponents = null)
{
    public const int MaxListedCandidates = 48;
    public const int MaxSummarizedItems = 16;
    public const string AmbiguousSelection = "AmbiguousSelection";

    public static StorageInspection Failed(string failure, bool onServerSceneThread = false, string? threadName = null) =>
        new(failure, onServerSceneThread, threadName, 0, 0, null, null, []);

    public string Summary()
    {
        if (Failure is not null) return $"Storage inspection failed: {Failure}.";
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

    // Selects state that a fresh content load re-rolls: the first non-empty encounter-loot inventory.
    public const string LootSelector = "@loot";

    // Empty/name/@loot selectors are diagnostic discovery, not a stable binding.
    // An exact key must have exactly one match; never resolve a collision by enumeration order.
    public static StorageCandidate? Select(IReadOnlyList<StorageCandidate> ordered, string? selector)
    {
        if (string.IsNullOrEmpty(selector)) return ordered.FirstOrDefault();
        if (selector == LootSelector) return ordered.FirstOrDefault(c => c.LootGenerated && c.Items.Count > 0);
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

    // Millimetre world position, compared exactly across save/load.
    public static string PrecisePosition((double X, double Y, double Z)? world)
    {
        if (world is not { } w) return "unplaced";
        if (!double.IsFinite(w.X) || !double.IsFinite(w.Y) || !double.IsFinite(w.Z))
            throw new InvalidDataException("Non-finite grid position.");
        return string.Create(CultureInfo.InvariantCulture, $"{w.X:F3},{w.Y:F3},{w.Z:F3}");
    }
}

public sealed record StorageComparison(
    bool BothPresent, bool KeyMatched, bool DefinitionsMatched,
    bool PositionMatched, bool ContentsMatched, bool? RuntimeHandlesMatched)
{
    // Same physical inventory by the positional identity.
    public bool IdentityMatched => BothPresent && KeyMatched && DefinitionsMatched;

    // Same inventory, same precise grid position and orientation, same contents and mass.
    public bool Persisted => IdentityMatched && PositionMatched && ContentsMatched;
}

public static class StorageIdentity
{
    // Checked against retail 4.0.0.3169 decompiled code, then observed at runtime:
    // - grid and block object builders carry no instance GUID or entity ID;
    // - the save writer numbers entity references with fresh integers per save
    //   (EntityProxySerializationContext), so those numbers are not stable IDs;
    // - Entity.DEntity is a runtime data-column handle (index:version);
    // - mission entity IDs exist only on mission-tagged entities.
    // The positional key is therefore the primary identity. Runtime handles are observations.
    public const string Scheme = "positional";

    public static StorageComparison Compare(StorageCandidate? baseline, StorageCandidate? observed)
    {
        if (baseline is null || observed is null)
            return new StorageComparison(false, false, false, false, false, null);
        var key = string.Equals(baseline.Key, observed.Key, StringComparison.Ordinal);
        var definitions =
            string.Equals(baseline.BlockDefinitionId, observed.BlockDefinitionId, StringComparison.Ordinal) &&
            string.Equals(baseline.InventoryDefinitionId, observed.InventoryDefinitionId, StringComparison.Ordinal) &&
            baseline.LootGenerated == observed.LootGenerated;
        var position = baseline.GridWorldPosition is not null &&
            string.Equals(baseline.GridWorldPosition, observed.GridWorldPosition, StringComparison.Ordinal) &&
            string.Equals(baseline.BlockOrientation, observed.BlockOrientation, StringComparison.Ordinal);
        var contents = baseline.MassCurrent == observed.MassCurrent &&
            baseline.MassMax == observed.MassMax &&
            baseline.Items.SequenceEqual(observed.Items);
        bool? handles = baseline.GridRuntimeHandle is null || observed.GridRuntimeHandle is null
            ? null
            : string.Equals(baseline.GridRuntimeHandle, observed.GridRuntimeHandle, StringComparison.Ordinal) &&
              string.Equals(baseline.BlockRuntimeHandle, observed.BlockRuntimeHandle, StringComparison.Ordinal);
        return new StorageComparison(true, key, definitions, position, contents, handles);
    }
}
