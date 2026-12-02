using System.Globalization;

namespace IndustrialFrontier.SE2.Plugin;

// Game-independent result of one read-only storage inspection (DEV-002a).
// Identity is positional: grid world position + block count, grid-local block coordinates,
// definition GUIDs and inventory slot. Retail 4.0.0.3169 has no persistent per-entity identifier
// for grids or blocks (see StorageIdentity), so this key is the primary identity and the runtime
// entity handles are recorded as observations only.

public sealed record StorageItem(string DefinitionId, string DefinitionName, decimal Amount);

public sealed record StorageCandidate(
    string GridKey,
    string BlockDefinitionId,
    string BlockDefinitionName,
    string BlockPosition,
    string BlockOrientation,
    int InventorySlot,
    string InventoryDefinitionId,
    string InventoryDefinitionName,
    decimal MassCurrent,
    decimal MassMax,
    bool LootGenerated,
    IReadOnlyList<StorageItem> Items,
    string? GridWorldPosition = null,
    string? GridRuntimeHandle = null,
    string? BlockRuntimeHandle = null)
{
    public string Key => $"{GridKey}/{BlockPosition}/{BlockDefinitionId}/{InventorySlot}";
}

public sealed record StorageInspection(
    string? Failure,
    bool OnServerSceneThread,
    string? ThreadName,
    int GridCount,
    int CandidateCount,
    string? SelectionFilter,
    StorageCandidate? Selected,
    IReadOnlyList<StorageCandidate> FirstCandidates,
    IReadOnlyList<string>? SelectedGridComponents = null,
    IReadOnlyList<string>? SelectedBlockComponents = null)
{
    public const int MaxListedCandidates = 48;

    public static StorageInspection Failed(string failure, bool onServerSceneThread = false, string? threadName = null) =>
        new(failure, onServerSceneThread, threadName, 0, 0, null, null, []);

    public string Summary()
    {
        if (Failure is not null) return $"Storage inspection failed: {Failure}.";
        if (Selected is null)
            return $"Storage inspection on server scene thread: {GridCount} grid(s), {CandidateCount} storage inventory(ies), none selected.";
        var items = Selected.Items.Count == 0
            ? "empty"
            : string.Join(", ", Selected.Items.Select(i =>
                $"{i.DefinitionName} {i.Amount.ToString(CultureInfo.InvariantCulture)}"));
        return $"Storage inspection on server scene thread: {GridCount} grid(s), {CandidateCount} storage inventory(ies); " +
            $"selected {Selected.BlockDefinitionName} at {Selected.GridKey}/{Selected.BlockPosition} " +
            $"inventory {Selected.InventoryDefinitionName}{(Selected.LootGenerated ? " (encounter loot)" : "")}: {items}.";
    }
}

public static class StorageSelection
{
    // Deterministic order independent of game enumeration order. Inventories whose contents come
    // from the save (not encounter loot rolled at load) sort first.
    public static IReadOnlyList<StorageCandidate> Order(IEnumerable<StorageCandidate> candidates) =>
        candidates
            .OrderBy(c => c.LootGenerated)
            .ThenBy(c => c.GridKey, StringComparer.Ordinal)
            .ThenBy(c => c.BlockPosition, StringComparer.Ordinal)
            .ThenBy(c => c.BlockDefinitionId, StringComparer.Ordinal)
            .ThenBy(c => c.InventorySlot)
            .ToArray();

    // Selects state that a fresh content load re-rolls: the first non-empty encounter-loot inventory.
    public const string LootSelector = "@loot";

    // Selector: null/empty = first ordered candidate; "@loot" = first non-empty loot inventory;
    // containing '/' = exact candidate Key; otherwise the first ordered candidate whose block
    // definition name contains it.
    public static StorageCandidate? Select(IReadOnlyList<StorageCandidate> ordered, string? selector) =>
        string.IsNullOrEmpty(selector) ? ordered.FirstOrDefault()
        : selector == LootSelector ? ordered.FirstOrDefault(c => c.LootGenerated && c.Items.Count > 0)
        : selector.Contains('/') ? ordered.FirstOrDefault(c => string.Equals(c.Key, selector, StringComparison.Ordinal))
        : ordered.FirstOrDefault(c => c.BlockDefinitionName.Contains(selector, StringComparison.OrdinalIgnoreCase));

    public static StorageInspection Build(int gridCount, IEnumerable<StorageCandidate> candidates,
        string? blockNameFilter, string? threadName)
    {
        var ordered = Order(candidates);
        return new StorageInspection(null, true, threadName, gridCount, ordered.Count, blockNameFilter,
            Select(ordered, blockNameFilter), ordered.Take(StorageInspection.MaxListedCandidates).ToArray());
    }

    public static string GridKey(int blockCount, (double X, double Y, double Z)? world, int duplicate = 1)
    {
        var at = world is { } w
            ? Position((int)Math.Round(w.X), (int)Math.Round(w.Y), (int)Math.Round(w.Z))
            : "unplaced";
        return duplicate > 1
            ? string.Create(CultureInfo.InvariantCulture, $"grid[{blockCount}@{at}#{duplicate}]")
            : string.Create(CultureInfo.InvariantCulture, $"grid[{blockCount}@{at}]");
    }

    public static string Position(int x, int y, int z) =>
        string.Create(CultureInfo.InvariantCulture, $"{x},{y},{z}");

    // Millimetre world position, compared exactly across save/load.
    public static string PrecisePosition((double X, double Y, double Z)? world) =>
        world is { } w
            ? string.Create(CultureInfo.InvariantCulture, $"{w.X:F3},{w.Y:F3},{w.Z:F3}")
            : "unplaced";
}

public sealed record StorageComparison(
    bool BothPresent,
    bool KeyMatched,
    bool DefinitionsMatched,
    bool PositionMatched,
    bool ContentsMatched,
    bool? RuntimeHandlesMatched)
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
