using System.Globalization;

namespace IndustrialFrontier.SE2.Plugin;

// Game-independent result of one read-only storage inspection (DEV-002a).
// Identifiers are definition GUIDs plus grid-local block coordinates. They are not persistent
// entity IDs: equality across reloads of the same content world is observed determinism only.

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
    IReadOnlyList<StorageItem> Items)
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
    IReadOnlyList<StorageCandidate> FirstCandidates)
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

    // Selector: null/empty = first ordered candidate; containing '/' = exact candidate Key;
    // otherwise the first ordered candidate whose block definition name contains it.
    public static StorageCandidate? Select(IReadOnlyList<StorageCandidate> ordered, string? selector) =>
        string.IsNullOrEmpty(selector) ? ordered.FirstOrDefault()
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
}
