using System.Globalization;
using System.Text.RegularExpressions;

namespace IndustrialFrontier.SE2;

// R01 N1b: the host's durable key for a container port (ADR-010 decision 1, spike S1 fallback: bind by grid plus block
// cell on static grids, re-verified on load). PLAYER BUILD: listed in PluginSources.props for both configurations.
// Engine-free and Player-safe: no native type, and no Storage* name (scripts/SE2.PlayerPackage.ps1 forbids them).

/// <summary>
/// The parts of a port key. GridX..GridZ: the static grid's world position rounded to whole metres. CellX..CellZ: the
/// block's cell inside the grid. BlockDefinitionId: the block definition GUID (a TYPE, shared by every block of that
/// type, so it is never the identity on its own). Slot: the inventory index on the block. No block count: by design a
/// count would change whenever the player builds on the grid, which must not unbind the port. Not yet proven (W1):
/// that the grid position and block cell stay stable when the player builds, removes blocks, or splits or merges the
/// grid, and that the raw position drifts less than EdgeMarginMeters across save and load. If either fails, the port
/// reads as missing and trades refuse: safe, but the binding breaks.
/// </summary>
public readonly record struct PortAddress(long GridX, long GridY, long GridZ, int CellX, int CellY, int CellZ,
    Guid BlockDefinitionId, int Slot);

/// <summary>
/// Formats and parses <c>port1/&lt;gridX,gridY,gridZ&gt;/&lt;cellX,cellY,cellZ&gt;/&lt;blockDefGuid&gt;/&lt;slot&gt;</c>.
/// One canonical string per address: invariant culture, no leading zeros or plus signs, no "-0", a lower-case "D"
/// GUID. A grid coordinate within EdgeMarginMeters of a half metre is refused, so float noise across save and load
/// can never round one read to x and the next to x + 1. Coordinates are bounded so every value stays exact in a double.
/// </summary>
public static class PortKey
{
    public const string Prefix = "port1";
    /// <summary>A grid coordinate this close to a .5 boundary has no stable rounding and is refused.</summary>
    public const double EdgeMarginMeters = 0.001;
    /// <summary>The largest grid coordinate magnitude, in metres (far beyond any SE2 world, and exact in a double).</summary>
    public const long MaxGridMeters = 1_000_000_000_000;
    public const int MaxSlot = 255;

    private static readonly Regex Shape = new(
        @"\Aport1/(?<g>-?(?:0|[1-9][0-9]{0,12}),-?(?:0|[1-9][0-9]{0,12}),-?(?:0|[1-9][0-9]{0,12}))" +
        @"/(?<c>-?(?:0|[1-9][0-9]{0,9}),-?(?:0|[1-9][0-9]{0,9}),-?(?:0|[1-9][0-9]{0,9}))" +
        @"/(?<d>[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})/(?<s>0|[1-9][0-9]{0,2})\z",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

    /// <summary>
    /// The key for a block, or null when a grid coordinate is not finite, lies within EdgeMarginMeters of a half metre,
    /// or is out of range, or the definition GUID is empty, or the slot is outside 0..MaxSlot.
    /// </summary>
    public static string? TryFormat(double gridX, double gridY, double gridZ, int cellX, int cellY, int cellZ,
        Guid blockDefinitionId, int slot)
    {
        if (!Round(gridX, out var x) || !Round(gridY, out var y) || !Round(gridZ, out var z)) return null;
        return Format(new PortAddress(x, y, z, cellX, cellY, cellZ, blockDefinitionId, slot));
    }

    /// <summary>The canonical key of an address, or null when it is out of range.</summary>
    public static string? Format(PortAddress address)
    {
        if (!InRange(address)) return null;
        return string.Create(CultureInfo.InvariantCulture,
            $"{Prefix}/{address.GridX},{address.GridY},{address.GridZ}/{address.CellX},{address.CellY},{address.CellZ}/{address.BlockDefinitionId:D}/{address.Slot}");
    }

    /// <summary>Parses a canonical key. Anything else (another prefix, padding, "-0", upper case, extra parts) fails.</summary>
    public static bool TryParse(string? key, out PortAddress address)
    {
        address = default;
        if (key is null || key.Length > 256) return false;
        var match = Shape.Match(key);
        if (!match.Success) return false;
        var grid = match.Groups["g"].Value.Split(',');
        var cell = match.Groups["c"].Value.Split(',');
        if (!long.TryParse(grid[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var gx) ||
            !long.TryParse(grid[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var gy) ||
            !long.TryParse(grid[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var gz) ||
            !int.TryParse(cell[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var cx) ||
            !int.TryParse(cell[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var cy) ||
            !int.TryParse(cell[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var cz) ||
            !Guid.TryParseExact(match.Groups["d"].Value, "D", out var definition) ||
            !int.TryParse(match.Groups["s"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var slot))
            return false;
        var parsed = new PortAddress(gx, gy, gz, cx, cy, cz, definition, slot);
        // Round trip: rejects "-0" and anything else the shape lets through but Format would not write.
        if (!string.Equals(Format(parsed), key, StringComparison.Ordinal)) return false;
        address = parsed;
        return true;
    }

    private static bool InRange(PortAddress a) =>
        // Comparisons, not Math.Abs: Math.Abs(long.MinValue) throws.
        a.GridX is >= -MaxGridMeters and <= MaxGridMeters && a.GridY is >= -MaxGridMeters and <= MaxGridMeters &&
        a.GridZ is >= -MaxGridMeters and <= MaxGridMeters &&
        a.BlockDefinitionId != Guid.Empty && a.Slot is >= 0 and <= MaxSlot;

    private static bool Round(double meters, out long rounded)
    {
        rounded = 0;
        if (!double.IsFinite(meters)) return false;
        var fraction = Math.Abs(meters - Math.Truncate(meters));
        if (Math.Abs(fraction - 0.5) < EdgeMarginMeters) return false;
        // Away from the edge every midpoint rule agrees; AwayFromZero is explicit. -0.4 rounds to 0, never "-0".
        // The range applies to the rounded metre (the value the key holds), checked before the cast to long.
        var whole = Math.Round(meters, MidpointRounding.AwayFromZero);
        if (whole < -MaxGridMeters || whole > MaxGridMeters) return false;
        rounded = (long)whole;
        return true;
    }
}
