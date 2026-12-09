using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;

namespace IndustrialFrontier.SE2.LedgerDriver;

// DEV/TEST ONLY. The mount-point-aware block layout first written for the B1 FlightSeed ship (LedgerVisibleProbe), shared
// with the scenario builder (LedgerScenarioProbe): each block sits flush against an earlier one, never overlaps one, and
// shares a face with mount points on both sides (mirrors CubeBlockComponent.CanConnectBlock), so the grid never splits a
// block off. Reads block definitions only; it spawns nothing. No Harmony, no patching, no reflection.
internal static class DevShipLayout
{
    /// <summary>One planned block: its cell (0.25 m units), orientation and turned bounds (max-inclusive) on the grid.</summary>
    internal readonly record struct Part(string Name, PrefabDefinition Prefab, IntegerOrientation Orientation, Vector3I Cell, BoundingBoxI Box);

    /// <summary>One block to place: flush against <paramref name="Anchor"/> on <paramref name="Side"/>, or at
    /// <paramref name="At"/>, or at cell 0 when neither is given. A null orientation (a missing definition) fails the plan.</summary>
    internal readonly record struct Request(string Name, PrefabDefinition Prefab, IntegerOrientation? Orientation, string? Anchor,
        Base6Directions.Direction Side, Vector3I? At = null);

    /// <summary>Lays out the requests in order. Null, with the failures in <paramref name="detail"/> under the
    /// <paramref name="key"/> prefix, when any block cannot be placed.</summary>
    internal static List<Part>? Plan(IReadOnlyList<Request> requests, Dictionary<string, object?> detail, string key)
    {
        var placed = new List<Part>();
        var failures = new List<string>();
        var relocated = new List<string>();
        foreach (var (name, prefab, orientation, anchor, side, at) in requests)
        {
            if (orientation is not { } turn || RotatedBounds(prefab, turn) is not { } bounds) { failures.Add(name + ":definition"); continue; }
            var anchorPart = placed.FindIndex(p => p.Name == anchor);
            var cell = at ?? (anchor is null ? Vector3I.Zero : anchorPart >= 0 ? Flush(placed, placed[anchorPart].Box, side, bounds) : null);
            if (cell is not { } c) { failures.Add(name + ":place"); continue; }
            var part = new Part(name, prefab, turn, c, Shift(bounds, c));
            if (placed.Any(p => Overlaps(p.Box, part.Box))) { failures.Add(name + ":overlap"); continue; }
            if (placed.Count > 0 && !Joined(part, placed))
            {
                // The preferred face has no mount point on one side (the grid would split the block off): try every face of
                // every placed part, in order, and keep the first that both overlaps nothing and mounts.
                Part? moved = null;
                foreach (var other in placed)
                {
                    foreach (var face in Base6Directions.EnumDirections)
                    {
                        if (Flush(placed, other.Box, face, bounds) is not { } free) continue;
                        var trial = new Part(name, prefab, turn, free, Shift(bounds, free));
                        if (Joined(trial, placed)) { moved = trial; break; }
                    }
                    if (moved is not null) break;
                }
                if (moved is not { } found) { failures.Add(name + ":mount"); continue; }
                part = found;
                relocated.Add(name);
            }
            placed.Add(part);
        }
        detail[key + "Parts"] = placed.Count;
        detail[key + "Failures"] = failures.ToArray();
        detail[key + "Relocated"] = relocated.ToArray();
        detail[key + "Cells"] = placed.Select(p => $"{p.Name}@{p.Cell.X},{p.Cell.Y},{p.Cell.Z}").ToArray();
        return failures.Count == 0 ? placed : null;
    }

    /// <summary>The block's cell bounds (max-inclusive) turned by an orientation about cell 0, as the grid places it.</summary>
    internal static BoundingBoxI? RotatedBounds(PrefabDefinition prefab, IntegerOrientation orientation)
    {
        var definition = prefab.Get().Definition.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>();
        if (definition is null) return null;
        var a = definition.BoundingBox.Min * orientation;
        var b = definition.BoundingBox.Max * orientation;
        return new BoundingBoxI(Vector3I.Min(a, b), Vector3I.Max(a, b));
    }

    /// <summary>An orientation that makes the thruster push the grid toward <paramref name="force"/>, from its definition's
    /// thrust direction; null when the prefab has no thruster definition.</summary>
    internal static IntegerOrientation? Thrusting(PrefabDefinition prefab, Base6Directions.Direction force)
    {
        var thruster = prefab.Get().Definition.TryGetDefinition<ThrusterComponent, ThrusterDefinition>();
        if (thruster is null) return null;
        for (var f = 0; f < 6; f++)
            for (var u = 0; u < 6; u++)
            {
                var (forward, up) = ((Base6Directions.Direction)f, (Base6Directions.Direction)u);
                var (fv, uv) = (forward.GetIntVector(), up.GetIntVector());
                if (fv.X * uv.X + fv.Y * uv.Y + fv.Z * uv.Z != 0) continue;
                var turn = new IntegerOrientation(forward, up);
                if (turn.TransformDirection(thruster.ThrustDirection) == force) return turn;
            }
        return null;
    }

    /// <summary>The cell that puts a part's bounds flush against the anchor's on one side, centred on the other two axes, moved
    /// outward until it overlaps nothing placed.</summary>
    internal static Vector3I? Flush(List<Part> placed, BoundingBoxI anchor, Base6Directions.Direction side, BoundingBoxI bounds)
    {
        var axis = side.GetIntVector();
        static int Along(int dir, int amin, int amax, int lmin, int lmax) =>
            dir > 0 ? amax + 1 - lmin : dir < 0 ? amin - 1 - lmax : (int)Math.Floor((amin + amax - lmin - lmax) / 2.0);
        var cell = new Vector3I(Along(axis.X, anchor.Min.X, anchor.Max.X, bounds.Min.X, bounds.Max.X),
            Along(axis.Y, anchor.Min.Y, anchor.Max.Y, bounds.Min.Y, bounds.Max.Y),
            Along(axis.Z, anchor.Min.Z, anchor.Max.Z, bounds.Min.Z, bounds.Max.Z));
        for (var step = 0; step < 32; step++)
        {
            var box = Shift(bounds, cell);
            if (!placed.Any(p => Overlaps(p.Box, box))) return cell;
            cell += axis;
        }
        return null;
    }

    /// <summary>True when the part shares a face with some placed part and both have a mount point on it, the test the grid's
    /// own connectivity makes (CubeBlockComponent.CanConnectBlock, both ways); a block that fails it is split off.</summary>
    internal static bool Joined(Part part, List<Part> placed) =>
        placed.Any(other => Base6Directions.EnumDirections.Any(face =>
            Mounts(part, other.Box, face) && Mounts(other, part.Box, Base6Directions.GetOppositeDirection(face))));

    /// <summary>Mirrors CubeBlockComponent.CanConnectBlock on a planned part: a mount group on the part's face toward
    /// <paramref name="direction"/>, turned by its orientation, moved by its cell and one step out, touches the other box.</summary>
    internal static bool Mounts(Part part, BoundingBoxI other, Base6Directions.Direction direction)
    {
        var definition = part.Prefab.Get().Definition.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>();
        if (definition is null || !definition.MountPointsGroupsPerDirection.TryGetValue(part.Orientation.TransformDirectionInverse(direction), out var groups))
            return false;
        var turn = new MatrixI(part.Orientation);
        var offset = part.Cell + direction.GetIntVector();
        foreach (var group in groups)
        {
            var a = Vector3I.Transform(group.GroupBoundingBox.Min, in turn);
            var b = Vector3I.Transform(group.GroupBoundingBox.Max, in turn);
            if (Overlaps(new BoundingBoxI(Vector3I.Min(a, b) + offset, Vector3I.Max(a, b) + offset), other)) return true;
        }
        return false;
    }

    internal static BoundingBoxI Shift(BoundingBoxI box, Vector3I cell) => new(box.Min + cell, box.Max + cell);

    internal static bool Overlaps(BoundingBoxI a, BoundingBoxI b) =>
        a.Min.X <= b.Max.X && b.Min.X <= a.Max.X && a.Min.Y <= b.Max.Y && b.Min.Y <= a.Max.Y && a.Min.Z <= b.Max.Z && b.Min.Z <= a.Max.Z;
}
