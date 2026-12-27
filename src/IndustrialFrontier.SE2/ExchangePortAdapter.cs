using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

// R01 N1c: the engine-free half of the retail Exchange port provider. PLAYER BUILD: listed in PluginSources.props for
// both configurations. Every decision the provider makes lives here, behind IExchangePortWorld, so the contract tests
// drive it with fakes: key resolution (exactly one match, never a cached handle), the isolation verdict (reachable
// inventories, the post-load settle window, unknown refuses), the mass-only capacity facts, the Apply-time re-check, the
// presence distance and the bind survey. The plugin's ExchangePortNative.cs is the ONE file that reads the game for it.
// Facts from docs/integration/R01-SPIKES.md, "W1b results" (retail build 26536832).

/// <summary>A world position in metres.</summary>
public readonly record struct PortPoint(double X, double Y, double Z)
{
    public double DistanceTo(PortPoint other)
    {
        double dx = X - other.X, dy = Y - other.Y, dz = Z - other.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);
}

/// <summary>
/// One inventory slot of one block, as the native world read it in the current call. Handle is the native inventory: it
/// is valid only inside the call that returned it and is never stored. GridPosition is the grid entity's world position,
/// Cell the block's AABB.Min cell (the cell PortKey uses), BlockPosition the world position of that cell (null: unread).
/// GridStatic: the grid's motion type is Static (null: unread).
/// </summary>
public sealed record PortSlot(object Handle, PortPoint GridPosition, int CellX, int CellY, int CellZ, Guid BlockDefinitionId,
    int Slot, bool? GridStatic, PortPoint? BlockPosition)
{
    /// <summary>The slot's PortKey, or null when it has none (a grid coordinate near a half metre, out of range).</summary>
    public string? Key => PortKey.TryFormat(GridPosition.X, GridPosition.Y, GridPosition.Z, CellX, CellY, CellZ, BlockDefinitionId, Slot);
}

/// <summary>A bounded native scan. Truncated: a limit stopped it, so a slot it did not return may still exist.</summary>
public sealed record PortScan(IReadOnlyList<PortSlot> Slots, bool Truncated)
{
    public static PortScan Incomplete { get; } = new([], true);
}

/// <summary>What the native world read in one container. MaxStacks null: the container has no stack-count limit.</summary>
public sealed record PortContents(IReadOnlyList<PortStack> Stacks, decimal MassCurrent, decimal MassMax, int? MaxStacks);

/// <summary>An item definition's facts, read from the live definition (no container involved).</summary>
public sealed record PortItemDefinition(string DefinitionId, bool Stackable, bool Divisible, decimal UnitMass);

/// <summary>
/// The native reads and the two native writes the retail port provider needs, for one server session, used only on its
/// server scene thread inside one synchronous continuation. Implemented by the plugin's ExchangePortNative (the ONE
/// file that names these game APIs) and by fakes in the contract tests. Every read returns null for a fact it cannot
/// read; any member may throw, which the callers treat as unknown.
/// </summary>
public interface IExchangePortWorld
{
    /// <summary>The engine's own answer: Scene.IsCurrentThreadDCS() and the session is not unloading.</summary>
    bool OnServerScene();

    /// <summary>
    /// How long this session has run since the provider first saw it (at or after its load), or null when unknown: the
    /// smaller of the wall-clock and the game-time (pause-aware) ages, so a paused or stalled load never counts as
    /// settled. Used for the post-load settle window: cross-grid conveyor links, and grids streaming in, come back only
    /// some seconds after a load (W1b I c).
    /// </summary>
    TimeSpan? SessionAge();

    /// <summary>
    /// The block at cell (cellX, cellY, cellZ) of every grid whose position <paramref name="gridMatches"/> accepts, one
    /// entry per inventory slot of that block (any motion type, any block type). Bounded by maxGrids.
    /// </summary>
    PortScan SlotsAtCell(Func<PortPoint, bool> gridMatches, int cellX, int cellY, int cellZ, int maxGrids);

    /// <summary>
    /// Every inventory slot of every block whose block definition is in <paramref name="blockDefinitions"/>, on grids
    /// that may hold a block within <paramref name="radiusMeters"/> of <paramref name="center"/>. Bounded by the limits;
    /// it may also return slots farther away (the caller filters by BlockPosition).
    /// </summary>
    PortScan SlotsNear(PortPoint center, double radiusMeters, IReadOnlySet<Guid> blockDefinitions, int maxGrids, int maxBlocks);

    /// <summary>The local player's character position (LocalIdentity, single player), or null unless exactly one matches.</summary>
    PortPoint? LocalPlayerPosition();

    /// <summary>The container's stacks, mass and stack-count limit, or null.</summary>
    PortContents? Contents(object handle);

    /// <summary>
    /// The number of other inventories this one's conveyor graph reaches, in either direction, counting at most
    /// <paramref name="cap"/>. Null when unknown: no conveyor system, the inventory not registered in it (for example
    /// just after a split), the walk failed, or none reached while the grid's conveyor system is linked to another grid's
    /// (a cross-grid link that may be latent, W1b I c). Zero means none reachable (W1b I a: the count excludes the start).
    /// </summary>
    int? ReachableInventories(object handle, int cap);

    /// <summary>
    /// D2's physical test: true when the container's conveyor nodes connect, by any built edge or cross-grid link, to a
    /// node owned by another block, whether or not that part is enabled (an unbuilt, damaged or switched-off sorter or
    /// conveyor still counts; the reachability walk skips those). False when none does. Null when unknown: no conveyor
    /// system, the inventory not registered, or the walk failed or hit its bound.
    /// </summary>
    bool? PhysicallyLinked(object handle);

    /// <summary>
    /// The raw conveyor facts of the container, for diagnostics only (no decision reads them): whether it has a conveyor
    /// system, is registered in it, how many other systems are linked to that system, the engine's connected-systems flag
    /// flag, and the two verdict inputs. Null when the world cannot report them. Read-only and bounded.
    /// </summary>
    PortConveyorFacts? ConveyorFacts(object handle) => null;

    /// <summary>The engine's IsLootGenerated flag, or null.</summary>
    bool? IsLootGenerated(object handle);

    /// <summary>Whether the container's static and dynamic item filters admit the item, or null.</summary>
    bool? FitsFilter(object handle, string itemDefinitionId);

    /// <summary>The block's display name for the panel, or null.</summary>
    string? DisplayName(object handle);

    /// <summary>The live item definition, or null when it does not resolve.</summary>
    PortItemDefinition? ItemDefinition(string itemDefinitionId);

    /// <summary>The ONE add: all or nothing (allowPartial false). Returns the engine's reported amount.</summary>
    decimal Add(object handle, string itemDefinitionId, long units);

    /// <summary>The ONE remove: an exact amount. Returns the engine's reported removed amount.</summary>
    decimal Remove(object handle, string itemDefinitionId, long units);
}

/// <summary>The engine-free decisions of the retail port provider (R01 N1c). Stateless; every call re-reads the world.</summary>
public static class ExchangePorts
{
    /// <summary>D5: iron ore, the one Exchange commodity (W1b L: stackable, divisible, 1 kg a unit; the only "ironore").</summary>
    public const string IronOreDefinitionId = "cb651320-76fb-413d-bdde-c46f35b7180d";

    /// <summary>
    /// D2 "cargo blocks only": the block definitions of the game's cargo family, the six *_CargoContainersFunctional
    /// BlockDefinition entries of build 26536832 (a block's Definition.Guid is that functional definition; the EDGE-003
    /// Crate100 key carries the Crate100 one). W1b saw the first five in the world; CargoContainer750 is the same family.
    /// </summary>
    public static IReadOnlyDictionary<Guid, string> CargoBlocks { get; } = new Dictionary<Guid, string>
    {
        [new("8ced36e2-2819-4ad7-a01d-5cbb65308368")] = "CargoContainer150",
        [new("9bc551c6-54eb-4064-84b6-62ed87018dec")] = "CargoContainer250",
        [new("080a80fc-435e-46d7-89c0-8c4b38113f28")] = "CargoContainer750",
        [new("f34dca2c-ce6c-480f-9fcb-961ba22ff805")] = "Crate100",
        [new("0e8f2c3a-5089-416c-9ea4-a1a7d2b283a2")] = "Barrel125",
        [new("76aba69b-779d-4559-ac0a-620818ded328")] = "Locker200"
    };

    private static readonly HashSet<Guid> CargoSet = [.. CargoBlocks.Keys];

    /// <summary>
    /// After a load, cross-grid conveyor links read as absent for a while (W1b I c: none 6 s after load, all back about
    /// 40 s after, one run). Until a session is this old (wall clock AND game time), "nothing reachable" is unknown, never
    /// isolated, and "no container at the key" is unknown, never missing. Generous on purpose: it only delays trading.
    /// </summary>
    public static readonly TimeSpan SettleWindow = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The raw conveyor facts of the container behind a bound key, for a refusal's diagnostics. Null when the key does not
    /// resolve to exactly one static container or the world cannot read them. Read-only; never throws.
    /// </summary>
    public static PortConveyorFacts? ConveyorFactsFor(IExchangePortWorld world, string portKey)
    {
        ArgumentNullException.ThrowIfNull(world);
        try
        {
            if (!world.OnServerScene()) return null;
            return Resolve(world, portKey).Slot is { } slot ? world.ConveyorFacts(slot.Handle) : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    /// <summary>
    /// The player-facing status of one bound port (PortStatus.cs), read only; no decision reads it. Null off the server
    /// scene or when the key could not be looked up at all. Never throws.
    /// </summary>
    public static PortStatus? StatusFor(IExchangePortWorld world, string portKey)
    {
        ArgumentNullException.ThrowIfNull(world);
        try
        {
            if (!world.OnServerScene()) return null;
            var resolved = Resolve(world, portKey);
            var settling = StillSettling(world);
            double? left = settling && Safe(() => world.SessionAge()) is { } age ? (SettleWindow - age).TotalSeconds : null;
            if (resolved.Missing) return PortStatus.From(new(PortWriters.Unknown, Missing: true));
            if (resolved.Slot is not { } slot)
                return PortStatus.From(new(PortWriters.Unknown, Settling: settling, SettleSecondsLeft: left,
                    NotStationary: resolved is { Matches: 1, GridStatic: false }, Duplicate: resolved.Matches > 1));
            var writers = Isolation(world, slot.Handle);
            var conveyor = writers == PortWriters.Isolated ? null : Safe(() => world.ConveyorFacts(slot.Handle));
            return PortStatus.From(PortStatusFacts.From(writers, conveyor, settling, left));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    /// <summary>Bounds of every native scan. The grid walk is the whole scene's grid list (W1b: 79 grids).</summary>
    public const int MaxGrids = 512;

    public const int MaxBlocks = 10_000;

    /// <summary>The survey lists at most this many candidates, nearest first.</summary>
    public const int MaxCandidates = 64;

    /// <summary>Reachability is only asked "any at all": the walk stops after this many.</summary>
    public const int ReachCap = 1;

    /// <summary>
    /// The live commodity definition id (D5), or null when iron ore does not resolve or no longer looks like the
    /// stackable, divisible item W1b measured (an update that changed it must not be set up blind).
    /// </summary>
    public static string? CommodityDefinitionId(IExchangePortWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (!world.OnServerScene()) return null;
        var item = world.ItemDefinition(IronOreDefinitionId);
        return item is { Stackable: true, Divisible: true, UnitMass: > 0 } &&
            string.Equals(item.DefinitionId, IronOreDefinitionId, StringComparison.Ordinal) ? IronOreDefinitionId : null;
    }

    /// <summary>
    /// The result of resolving one key. Matches counts the slots whose key equals it, on any grid (static or not, or
    /// unread). Slot is set only for exactly one match on a complete scan whose grid reads static. Missing (the port is
    /// gone, so a rebind may proceed, D4) only for no match at all on a complete scan once the session has settled: a
    /// port that is still there but no longer usable (its grid turned dynamic or unread), a truncated scan, or a grid
    /// that may not have streamed in yet is Unknown, never Missing.
    /// </summary>
    public sealed record Resolution(PortSlot? Slot, int Matches, bool Complete, bool Settled = true, bool? GridStatic = null)
    {
        public bool Missing => Complete && Settled && Matches == 0;
    }

    /// <summary>
    /// Resolves a bound key (W1b K): scans the grids whose position rounds to the key's grid metres, takes the block at
    /// the key's cell, and keeps slots whose cell, block definition and slot index match. After a split two grids can
    /// share a position, so it requires exactly one match on a complete scan, and that match's grid must read static. A
    /// key whose block is not in the cargo family never resolves. Nothing is cached: every call scans again.
    /// </summary>
    public static Resolution Resolve(IExchangePortWorld world, string? portKey)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (!PortKey.TryParse(portKey, out var address) || !CargoSet.Contains(address.BlockDefinitionId)) return new(null, 0, false);
        // A grid matches when its position formats to the same key with the key's own cell, definition and slot, so the
        // rounding (and its half-metre refusal) is exactly PortKey's.
        var scan = world.SlotsAtCell(g => string.Equals(PortKey.TryFormat(g.X, g.Y, g.Z, address.CellX, address.CellY, address.CellZ,
                address.BlockDefinitionId, address.Slot), portKey, StringComparison.Ordinal),
            address.CellX, address.CellY, address.CellZ, MaxGrids);
        if (scan?.Slots is null) return new(null, 0, false);
        var matches = scan.Slots.Where(s => s is not null && string.Equals(s.Key, portKey, StringComparison.Ordinal)).Take(2).ToArray();
        var complete = !scan.Truncated;
        var slot = complete && matches.Length == 1 && matches[0].GridStatic == true ? matches[0] : null;
        return new(slot, matches.Length, complete, complete && matches.Length == 0 ? Settled(world) : true,
            matches.Length == 1 ? matches[0].GridStatic : null);
    }

    /// <summary>The binding-scoped port for one key, or null when no container answers to it exactly once.</summary>
    public static IPortInventory? PortFor(IExchangePortWorld world, string portKey)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (!world.OnServerScene()) return null;
        return Resolve(world, portKey).Slot is null ? null : new BoundPort(world, portKey);
    }

    /// <summary>
    /// The isolation verdict (D2, W1b I): Shared when the conveyor graph reaches any other inventory, or when the container
    /// is physically linked to any other block's conveyor node (lead decision: under D2 any physical link refuses, enabled
    /// or not); Isolated only when neither holds AND the session is past the settle window; Unknown otherwise (no conveyor
    /// system, unregistered, a failed walk, or "none" too soon after a load). The connected-systems flag never makes a port
    /// isolated (it misses same-grid links); the native reader uses it only to demote "none reachable" to unknown.
    /// </summary>
    public static PortWriters Isolation(IExchangePortWorld world, object handle)
    {
        int? reach;
        try { reach = world.ReachableInventories(handle, ReachCap); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { reach = null; }
        if (reach is null or < 0) return PortWriters.Unknown;
        if (reach > 0) return PortWriters.Shared;
        bool? linked;
        try { linked = world.PhysicallyLinked(handle); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { linked = null; }
        if (linked is null) return PortWriters.Unknown;
        if (linked == true) return PortWriters.Shared;
        return Settled(world) ? PortWriters.Isolated : PortWriters.Unknown;
    }

    /// <summary>True only when the session's age reads at least <see cref="SettleWindow"/>; unknown is not settled.</summary>
    private static bool Settled(IExchangePortWorld world)
    {
        try { return world.SessionAge() is { } age && age >= SettleWindow; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    /// <summary>
    /// True only while the session's age reads below <see cref="SettleWindow"/>. An unreadable age is not settling: it
    /// would never end, so the panel says the conveyor status is unknown instead of checking forever.
    /// </summary>
    private static bool StillSettling(IExchangePortWorld world)
    {
        try { return world.SessionAge() is { } age && age < SettleWindow; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    /// <summary>
    /// Reads one container as a PortObservation, or a failure. Mass only (SE2 has no volume: MassOnly). NoStackLimit only
    /// when the container reads MaxStacks null and the item is stackable (no per-definition stack cap exists, W1b L);
    /// otherwise the slot facts stay unknown and a buy refuses. Item facts null when the definition or the filter cannot
    /// be read.
    /// </summary>
    internal static PortRead Read(IExchangePortWorld world, PortSlot slot, string portKey, string itemDefinitionId)
    {
        var contents = world.Contents(slot.Handle);
        if (contents?.Stacks is null) return PortRead.Unavailable("Port contents could not be read.");
        var definition = string.IsNullOrEmpty(itemDefinitionId) ? null : world.ItemDefinition(itemDefinitionId);
        var fits = definition is null ? null : world.FitsFilter(slot.Handle, itemDefinitionId);
        var unlimited = contents.MaxStacks is null && definition is { Stackable: true };
        PortItemTraits? traits = definition is not null && fits is { } admits &&
            string.Equals(definition.DefinitionId, itemDefinitionId, StringComparison.Ordinal)
            ? new PortItemTraits(definition.DefinitionId, definition.Stackable, definition.Divisible, definition.UnitMass,
                UnitVolume: null, MaxStackAmount: null, admits,
                Quantum: definition.Divisible ? PortItemTraits.ProvenQuantum : null)
            : null;
        return new PortRead(new PortObservation(portKey, contents.Stacks.ToArray(), contents.MassCurrent, contents.MassMax,
            VolumeCurrent: null, VolumeMax: null, SlotLimit: unlimited ? null : contents.MaxStacks, traits,
            Isolation(world, slot.Handle), world.OnServerScene(), MassOnly: true, NoStackLimit: unlimited), null);
    }

    /// <summary>The distance from the local player's character to the port block's AABB.Min cell (S4, W1b P), or null.</summary>
    public static StationPresence? MeasurePresence(IExchangePortWorld world, string portKey)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (!world.OnServerScene()) return null;
        if (Resolve(world, portKey).Slot?.BlockPosition is not { IsFinite: true } block) return null;
        if (world.LocalPlayerPosition() is not { IsFinite: true } player) return null;
        var meters = player.DistanceTo(block);
        return double.IsFinite(meters) ? new StationPresence(portKey, meters) : null;
    }

    /// <summary>Starts the settle clock: reading the session age is what starts it. True when the clock is running (the game
    /// time was readable); false when it could not be read yet.</summary>
    public static bool StartSettleClock(IExchangePortWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        return world.SessionAge() is not null;
    }

    /// <summary>
    /// The bind survey (D1, D2, D4): every cargo-family container whose block is within 50 m of the local player (at most
    /// MaxCandidates, nearest first), with its facts, and the state of each bound port. Bound ports are resolved by key, not
    /// from the nearby scan, so a port elsewhere is found or reported Missing (Resolution.Missing) or Unknown.
    /// Null when the player position cannot be read, or the nearby scan failed or was truncated (a partial list could
    /// hide a duplicate key or the container the player is looking for; the survey is unavailable this refresh).
    /// </summary>
    public static PortBindSurvey? SurveyBindCandidates(IExchangePortWorld world, WorldExchange exchange)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(exchange);
        if (!world.OnServerScene()) return null;
        if (world.LocalPlayerPosition() is not { IsFinite: true } player) return null;
        var scan = world.SlotsNear(player, PortBindSurvey.MaxCandidateDistanceMeters, CargoSet, MaxGrids, MaxBlocks);
        if (scan?.Slots is null || scan.Truncated) return null;

        // Each bound port once: its state (D4) and its position (the 2 km separation).
        var states = new Dictionary<string, CurrentPortState>(StringComparer.Ordinal);
        var positions = new Dictionary<string, PortPoint?>(StringComparer.Ordinal);
        foreach (var binding in exchange.Ports ?? [])
        {
            if (binding?.PortKey is not { } key || states.ContainsKey(key)) continue;
            var resolved = Resolve(world, key);
            positions[key] = resolved.Slot?.BlockPosition is { IsFinite: true } p ? p : null;
            states[key] = resolved switch
            {
                { Missing: true } => CurrentPortState.Missing,
                { Slot: { } slot } => world.Contents(slot.Handle)?.Stacks switch
                {
                    null => CurrentPortState.Unknown,
                    // "Nothing there" is only trusted once settled, like Isolated and Missing. Before ADR-010 amendment 9
                    // the new crate's own Isolated verdict implied that; now this is the check.
                    { Count: 0 } => Settled(world) ? CurrentPortState.Empty : CurrentPortState.Unknown,
                    _ => CurrentPortState.Occupied
                },
                _ => CurrentPortState.Unknown
            };
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var duplicate = new HashSet<string>(StringComparer.Ordinal);
        var near = new List<(PortSlot Slot, string Key, double Meters)>();
        foreach (var slot in scan.Slots)
        {
            if (slot is null || !CargoSet.Contains(slot.BlockDefinitionId) || slot.Key is not { } key) continue;
            if (slot.BlockPosition is not { IsFinite: true } at) continue;
            var meters = player.DistanceTo(at);
            if (!double.IsFinite(meters) || meters > PortBindSurvey.MaxCandidateDistanceMeters) continue;
            // Two slots with one key (grids sharing a position after a split) cannot be told apart: list neither.
            if (!seen.Add(key)) { duplicate.Add(key); continue; }
            near.Add((slot, key, meters));
        }
        var candidates = near.Where(n => !duplicate.Contains(n.Key)).OrderBy(n => n.Meters).ThenBy(n => n.Key, StringComparer.Ordinal)
            .Take(MaxCandidates)
            .Select(n => Candidate(world, n.Slot, n.Key, n.Meters, positions))
            .ToArray();
        var age = Safe(() => world.SessionAge());
        return new PortBindSurvey(candidates, states)
        {
            Settling = StillSettling(world),
            SessionAgeSeconds = age is { } t ? Math.Round(t.TotalSeconds, 1) : null,
            SettleWindowSeconds = SettleWindow.TotalSeconds
        };
    }

    private static PortBindCandidate Candidate(IExchangePortWorld world, PortSlot slot, string key, double meters,
        IReadOnlyDictionary<string, PortPoint?> bound)
    {
        var isolation = Isolation(world, slot.Handle);
        bool? conveyor = isolation switch { PortWriters.Shared => true, PortWriters.Isolated => false, _ => null };
        var here = slot.BlockPosition!.Value;
        var distances = bound.ToDictionary(b => b.Key, b => b.Value is { } other && double.IsFinite(here.DistanceTo(other))
            ? here.DistanceTo(other) : (double?)null, StringComparer.Ordinal);
        var name = Safe(() => world.DisplayName(slot.Handle));
        return new PortBindCandidate(key, string.IsNullOrWhiteSpace(name) ? CargoBlocks[slot.BlockDefinitionId] : name, meters,
            slot.GridStatic, IsCargoBlock: true, conveyor, Safe(() => world.IsLootGenerated(slot.Handle)),
            Safe(() => world.Contents(slot.Handle))?.Stacks?.ToArray(), distances,
            isolation == PortWriters.Isolated ? null : Safe(() => world.ConveyorFacts(slot.Handle)));
    }

    private static T? Safe<T>(Func<T?> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return default; }
    }

    /// <summary>
    /// The binding-scoped port. Holds only the world (a session reference) and the key: Observe and Apply each resolve the
    /// key again. Apply moves at most once per instance, and only after re-observing: the fresh read must be identical to
    /// the last Observe this instance returned (still isolated, on the server scene) and pass the preflight again. If not,
    /// it moves nothing and reports 0; the session's second read then decides (a clean NothingMoved, or a quarantine
    /// when the port no longer reads as it did).
    /// </summary>
    internal sealed class BoundPort(IExchangePortWorld world, string boundKey) : IPortInventory
    {
        private PortObservation? observed;
        private int applied;

        public PortRead Observe(string portKey, string itemDefinitionId)
        {
            if (!string.Equals(portKey, boundKey, StringComparison.Ordinal)) return PortRead.Unavailable("Port key does not match this port.");
            observed = null;
            var (read, _) = Fresh(itemDefinitionId);
            observed = read.Observation;
            return read;
        }

        public decimal Apply(PortMove move)
        {
            ArgumentNullException.ThrowIfNull(move);
            if (Interlocked.Exchange(ref applied, 1) != 0) throw new InvalidOperationException("A port moves items at most once per trade.");
            var last = observed;
            observed = null;
            PortSlot slot;
            try
            {
                if (last is null || !string.Equals(move.PortKey, boundKey, StringComparison.Ordinal) ||
                    move.Units is < 1 or > FrontierMarket.MaxQuantity || last.Item is null ||
                    !string.Equals(last.Item.DefinitionId, move.ItemDefinitionId, StringComparison.Ordinal))
                    return 0m;
                // Single-writer assumption (W1b S): re-read inside the same continuation, isolation included; any change
                // refuses with no effect.
                var (read, found) = Fresh(move.ItemDefinitionId);
                if (read.Observation is not { } fresh || found is null || !PortVerification.NothingMoved(last, fresh, 0m)) return 0m;
                if (PortPreflight.WholeUnits(fresh.Amount(move.ItemDefinitionId)) is not { } before ||
                    PortPreflight.Check(fresh, move, before).Refusal != PortRefusal.None)
                    return 0m;
                slot = found;
            }
            // Nothing has moved yet: a failed re-read is a refusal with no effect, never an unknown outcome.
            catch (Exception ex) when (ex is not OutOfMemoryException) { return 0m; }
            // The one native effect. An exception from here on is an unknown outcome and propagates (the session quarantines).
            return move.Add
                ? world.Add(slot.Handle, move.ItemDefinitionId, move.Units)
                : world.Remove(slot.Handle, move.ItemDefinitionId, move.Units);
        }

        private (PortRead Read, PortSlot? Slot) Fresh(string itemDefinitionId)
        {
            if (!world.OnServerScene()) return (PortRead.Unavailable("Not on the server scene."), null);
            var resolved = Resolve(world, boundKey);
            if (resolved.Slot is not { } slot)
                return (PortRead.Unavailable(resolved.Missing ? "Port container not found." : "Port container could not be resolved exactly once."), null);
            return (Read(world, slot, boundKey, itemDefinitionId), slot);
        }
    }
}

/// <summary>
/// Starts a session's settle clock as early as the game time can be read: Ensure() is called at load and again on later
/// scheduler ticks (and the survey reads the clock lazily anyway), until one call starts it. Not started is logged once at
/// Verbose, never swallowed. Idempotent and thread safe; the start itself is the supplied function (true: started).
/// </summary>
public sealed class SettleClockStarter(Func<bool> tryStart, Action<string> verbose)
{
    private int started;
    private int logged;

    public bool Started => Volatile.Read(ref started) == 1;

    public bool Ensure()
    {
        if (Started) return true;
        bool ok;
        try { ok = tryStart(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ok = false;
            Note($"Exchange settle clock not started ({ex.GetType().Name}); it will start at the next tick or survey.");
        }
        if (ok)
        {
            Volatile.Write(ref started, 1);
            return true;
        }
        Note("Exchange settle clock not started: the game time could not be read at load; it will start at the next tick or survey.");
        return false;
    }

    private void Note(string text)
    {
        if (Interlocked.Exchange(ref logged, 1) != 0) return;
        try { verbose(text); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }
}

/// <summary>
/// The time since the provider first saw each session (the settle window's clock). Keys are compared by reference and
/// held weakly, so an unloaded session is dropped (the game makes a new Session per world load). Two clocks: a monotonic
/// wall-clock millisecond counter (Environment.TickCount64 in the plugin) and the session's game time (pause-aware); the
/// age is the smaller of the two, and null when the game time cannot be read. Fakes in tests.
/// </summary>
public sealed class SessionAgeClock(Func<long> nowMilliseconds)
{
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Start> firstSeen = new();

    private sealed class Start(long wallMilliseconds, TimeSpan gameTime)
    {
        public long WallMilliseconds { get; } = wallMilliseconds;
        public TimeSpan GameTime { get; } = gameTime;
    }

    /// <summary>
    /// The age of <paramref name="session"/>, given its current game time; the first call for a session starts both
    /// clocks at zero. Null when the game time is unknown.
    /// </summary>
    public TimeSpan? Age(object session, TimeSpan? gameTime)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (gameTime is not { } game) return null;
        var now = nowMilliseconds();
        var start = firstSeen.GetValue(session, _ => new Start(now, game));
        var wall = TimeSpan.FromMilliseconds(Math.Max(0, now - start.WallMilliseconds));
        var played = game - start.GameTime;
        if (played < TimeSpan.Zero) played = TimeSpan.Zero;
        return wall < played ? wall : played;
    }
}
