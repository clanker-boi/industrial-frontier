using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace IndustrialFrontier.SE2.LedgerDriver;

// DEV/TEST ONLY (the generic scenario builder, probes/scenarios/README.md). The normalized scenario plan that
// scripts/SE2.Scenario.ps1 compiles from a scenario file (schema if-scenario/1) and writes into the run folder as
// scenario-plan.json; LedgerScenarioProbe reads it through LedgerDriverConfig.ReadScenarioPlan (Scenario and ScenarioCheck
// only). Pure: no engine type, so the contract tests link this file and test the validation. Every name, count, offset and
// amount is bounded; anything outside the bounds refuses the whole plan.
internal sealed record ScenarioPlan(string Schema, string Name, string World, string Prefix, ScenarioEntity[] Entities,
    ScenarioCharacter? Character, bool Exchange, ScenarioBinding[] Bindings, ScenarioDeposit[] Inventory, int SettleSeconds)
{
    public const string SchemaName = "if-scenario-plan/1";
    public const string WorldEmpty = "EmptyWorld";
    public const string WorldSurvival = "SurvivalNOFTUE";
    public const int MaxEntities = 16;
    public const int MaxBlocks = 64;
    public const int MaxBindings = 8;
    public const int MaxDeposits = 16;
    public const double MaxOffsetMeters = 10_000;
    public const decimal MaxUnits = 100_000;
    public const int MaxSettleSeconds = 300;
    internal static readonly string[] Prefixes = ["IF-SC-", "IF-VR-"];
    internal static readonly string[] Kinds = ["port", "pad", "ship", "grid"];
    internal static readonly string[] Facings = ["forward", "right", "back", "left"];
    internal static readonly string[] Sides = ["Forward", "Backward", "Left", "Right", "Up", "Down"];
    internal static readonly string[] Roles = ["port", "cargo", "connector", "cockpit", "battery", "gyroscope", "thruster", "block"];
    private static readonly Regex NamePattern = new("^[A-Za-z0-9]{1,24}$", RegexOptions.CultureInvariant);
    private static readonly Regex StationPattern = new("^[a-z][a-z0-9-]{0,31}$", RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 16
    };

    /// <summary>The plan, or null with the first reason in <paramref name="why"/>.</summary>
    internal static ScenarioPlan? Parse(string? text, out string why)
    {
        why = "";
        if (string.IsNullOrEmpty(text)) { why = "empty"; return null; }
        ScenarioPlan? plan;
        try { plan = JsonSerializer.Deserialize<ScenarioPlan>(text, Json); }
        catch (JsonException ex) { why = "json: " + ex.Message; return null; }
        if (plan is null) { why = "null"; return null; }
        why = plan.Problem() ?? "";
        return why.Length == 0 ? plan : null;
    }

    internal string? Problem()
    {
        if (Schema != SchemaName) return "schema";
        if (Name is null || Name.Length is 0 or > 64) return "name";
        if (World is not (WorldEmpty or WorldSurvival)) return "world";
        if (!Prefixes.Contains(Prefix)) return "prefix";
        if (Entities is not { Length: >= 1 and <= MaxEntities }) return "entities";
        if (SettleSeconds is < 0 or > MaxSettleSeconds) return "settleSeconds";
        var grids = new HashSet<string>(StringComparer.Ordinal);
        var docks = new HashSet<string>(StringComparer.Ordinal);
        var blocks = new Dictionary<string, (ScenarioEntity Entity, ScenarioBlock Block)>(StringComparer.Ordinal);
        foreach (var e in Entities)
        {
            if (e is null || !NamePattern.IsMatch(e.Name ?? "") || !grids.Add(e.Name!) || blocks.ContainsKey(e.Name!)) return "entity name " + e?.Name;
            if (!Kinds.Contains(e.Kind)) return e.Name + ": kind";
            if (e.Anchor is not null && (!grids.Contains(e.Anchor) || e.Anchor == e.Name)) return e.Name + ": anchor must name an earlier entity";
            if (!Bounded(e.Right) || !Bounded(e.Up) || !Bounded(e.Forward) || !Bounded(e.Lift) || e.DropMargin is < 0 or > 5) return e.Name + ": offset";
            if (e.Level is not null && !Entities.TakeWhile(x => !ReferenceEquals(x, e)).Any(x => x.Name == e.Level)) return e.Name + ": level must name an earlier entity";
            if (!Facings.Contains(e.Facing)) return e.Name + ": facing";
            if (e.Motion is not ("static" or "dynamic")) return e.Name + ": motion";
            if (e.Kind == "ship" && e.Motion != "dynamic") return e.Name + ": a ship is dynamic";
            if (e.Kind is "port" or "pad" && e.Motion != "static") return e.Name + ": a port or pad is static";
            if (e.Blocks is not { Length: >= 1 and <= MaxBlocks }) return e.Name + ": blocks";
            var local = new HashSet<string>(StringComparer.Ordinal);
            foreach (var b in e.Blocks)
            {
                if (b is null || !NamePattern.IsMatch(b.Name ?? "") || grids.Contains(b.Name!) || blocks.ContainsKey(b.Name!)) return e.Name + ": block name " + b?.Name;
                if (b.Prefab == Guid.Empty) return b.Name + ": prefab";
                if (!Roles.Contains(b.Role)) return b.Name + ": role";
                if (b.Anchor is not null && !local.Contains(b.Anchor)) return b.Name + ": anchor must name an earlier block of " + e.Name;
                if (!Sides.Contains(b.Side)) return b.Name + ": side";
                if (b.Thrust is not null && (!Sides.Contains(b.Thrust) || b.Role != "thruster")) return b.Name + ": thrust";
                if (b.Role == "thruster" && b.Thrust is null) return b.Name + ": a thruster needs its thrust direction";
                if (b.Cell is not null && (b.Cell.Length != 3 || b.Cell.Any(c => c is < -64 or > 64))) return b.Name + ": cell";
                local.Add(b.Name!);
                blocks[b.Name!] = (e, b);
            }
            if (e.Dock is { } dock)
            {
                if (e.Kind != "ship" || e.Surface || e.Level is not null) return e.Name + ": only a ship is docked, and its dock places it";
                if (!blocks.TryGetValue(dock, out var side) || side.Block.Role != "connector" || side.Entity.Motion != "static" || !docks.Add(dock))
                    return e.Name + ": dock must name a free connector of an earlier static grid";
                if (e.Blocks.Where(b => b.Role == "connector").ToArray() is not [var own] || own.Prefab != side.Block.Prefab)
                    return e.Name + ": a docked ship has exactly one connector, of the dock's type";
            }
            if (e.Kind == "port" && e.Blocks.Count(b => b.Role == "port") != 1) return e.Name + ": a port entity has exactly one port block";
            if (e.Kind == "pad" && !e.Blocks.Any(b => b.Role == "connector")) return e.Name + ": a pad has a connector";
        }
        if (Character is { } c)
        {
            if (c.Anchor is not null && !grids.Contains(c.Anchor)) return "character anchor";
            if (!Bounded(c.Right) || !Bounded(c.Up) || !Bounded(c.Forward)) return "character offset";
            if (c.Seat is not null && (!blocks.TryGetValue(c.Seat, out var seat) || seat.Block.Role != "cockpit")) return "character seat must name a cockpit block";
        }
        if (Bindings is not { Length: <= MaxBindings }) return "bindings";
        if (Bindings.Length > 0 && !Exchange) return "bindings need the Exchange";
        var bound = new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in Bindings)
        {
            if (b is null || !StationPattern.IsMatch(b.Station ?? "")) return "binding station " + b?.Station;
            if (!blocks.TryGetValue(b.Block ?? "", out var port) || port.Block.Role != "port" || !bound.Add(b.Block!)) return "binding block " + b.Block;
        }
        if (Inventory is not { Length: <= MaxDeposits }) return "inventory";
        foreach (var d in Inventory)
        {
            if (d is null || !blocks.ContainsKey(d.Block ?? "")) return "inventory block " + d?.Block;
            if (d.Item == Guid.Empty || d.Units <= 0 || d.Units > MaxUnits) return d.Block + ": inventory item or units";
        }
        return null;
    }

    private static bool Bounded(double value) => double.IsFinite(value) && Math.Abs(value) <= MaxOffsetMeters;

    internal string GridName(ScenarioEntity entity) => Prefix + entity.Name;
    internal string BlockName(ScenarioBlock block) => Prefix + block.Name;
}

/// <summary>One grid. Its site is its anchor's site (the character at load for none) plus the offsets along the scenario
/// frame (right, up, forward). Surface: on a SurvivalNOFTUE world the site drops to the planet's surface. Lift raises the grid
/// origin above the site; Level copies the resting height of an earlier ship's origin (a dock pad level with that ship's
/// connector). A dynamic grid on a surface world is dropped from DropMargin above the highest ground under its footprint.
/// Dock: the ship is built locked to that connector instead, and its anchor, offsets and facing are not used.</summary>
internal sealed record ScenarioEntity(string Name, string Kind, string? Anchor, double Right, double Up, double Forward, bool Surface,
    double Lift, string? Level, string Facing, string Motion, bool? Dampeners, double DropMargin, bool Owned, bool Isolated,
    ScenarioBlock[] Blocks, string? Dock = null);

/// <summary>One block, laid out by DevShipLayout: flush against Anchor on Side, or at Cell, or at cell 0. Thrust: the
/// direction a thruster pushes the grid (its orientation follows from the definition).</summary>
internal sealed record ScenarioBlock(string Name, Guid Prefab, string Role, string? Anchor, string Side, string? Thrust, int[]? Cell);

/// <summary>The character's spot: the anchor's site plus the offsets; optionally seated in a cockpit block.</summary>
internal sealed record ScenarioCharacter(string? Anchor, double Right, double Up, double Forward, string? Seat);

/// <summary>A port bound to a station through the product ExchangeHost, after the settle window. A station listed again is
/// rebound: the later entry replaces the port the station has then.</summary>
internal sealed record ScenarioBinding(string Station, string Block);

/// <summary>An inventory seed (disposable fixture worlds only): Units of Item deposited into Block's first inventory.</summary>
internal sealed record ScenarioDeposit(string Block, Guid Item, decimal Units);
