using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

// R01 N1 binding: the engine-free bind-time rules for choosing a station's port container (ADR-010 amendment 1 and
// amendment 4; owner design calls D1, D2 and D4). PLAYER BUILD: listed in PluginSources.props for both configurations.
// Nothing here names a native API. The host measures each nearby container and reports the facts below; the rules
// decide. The retail adapter that measures them is N1c, after the W1b in-game probes.

/// <summary>
/// One container the host found near the player, measured on the server scene. The ledger stores none of these facts.
/// - PortKey: the container's durable key (PortKey.cs, `port1/...`). DisplayName: the block's name, display only.
/// - DistanceMeters: from the player's character, or the grid they control, to the block (D1: listed within 50 m).
/// - IsStatic: the block's grid is static (null: the host cannot tell). IsCargoBlock: the block is a cargo container
///   (null: the host cannot tell; D2: cargo blocks only). Unknown refuses, like every fact below.
/// - ConveyorConnected: the port adapter's isolation verdict on the container: true Shared, false Isolated, null Unknown.
///   It never refuses a bind (ADR-010 amendment 9): anything but false binds a port whose trading is paused.
/// - IsLootContainer: the block is a loot container (null: the host cannot tell). D2: false only.
/// - Contents: every stack in the container (null: the host could not read it). Display only: a first bind accepts a
///   container that already holds items (R01 N1b).
/// - Conveyor: the raw conveyor facts behind ConveyorConnected, read only for a container whose isolation is not
///   Isolated (null: not read). Diagnostics only: no rule uses it.
/// - BoundPortDistances: the distance from this container to each port bound to a station, keyed by that port's key.
///   A null value, or no entry, means the host could not find that port. The rules use only the ports bound to OTHER
///   stations; extra entries are ignored.
/// </summary>
public sealed record PortBindCandidate(string PortKey, string DisplayName, double DistanceMeters, bool? IsStatic,
    bool? IsCargoBlock, bool? ConveyorConnected, bool? IsLootContainer, IReadOnlyList<PortStack>? Contents,
    IReadOnlyDictionary<string, double?>? BoundPortDistances, PortConveyorFacts? Conveyor = null);

/// <summary>
/// The host's answer to "which containers can the player bind here". Candidates: the containers within
/// <see cref="MaxCandidateDistanceMeters"/> of the player (D1), each at most once. BoundPorts: the state of each port
/// bound to a station, keyed by its PortKey (Empty, Missing, Occupied or Unknown; no entry is Unknown). A rebind reads
/// the station's current port state from here (D4), never from the new container.
/// </summary>
public sealed record PortBindSurvey(IReadOnlyList<PortBindCandidate> Candidates,
    IReadOnlyDictionary<string, CurrentPortState>? BoundPorts)
{
    /// <summary>D1: the host lists containers within this distance of the player; the rules refuse any farther.</summary>
    public const double MaxCandidateDistanceMeters = PortBindFacts.MaxBindDistanceMeters;

    public static PortBindSurvey Empty { get; } = new([], null);

    /// <summary>
    /// True while the session is younger than the host's settle window (ExchangePorts.SettleWindow): "nothing connected"
    /// is not trusted yet, so an unlinked container's ConveyorConnected stays unknown until then, and an empty current
    /// port stays Unknown (no rebind). The panel says it is still checking. False when the session's age cannot be read:
    /// the panel then says so, never an endless check.
    /// </summary>
    public bool Settling { get; init; }

    /// <summary>
    /// True only when the session's age read at least the settle window. No bind is allowed otherwise: a grid's static
    /// state and a container's loot flag are not trusted in a session's first minute, and loot is never read again after
    /// the bind. Not the opposite of Settling: an unreadable age is neither.
    /// </summary>
    public bool Settled { get; init; }

    /// <summary>The settle timer: seconds since the host first saw the session (null: unreadable). Diagnostics only; not part of SameFacts.</summary>
    public double? SessionAgeSeconds { get; init; }

    /// <summary>The settle window the age is compared with, in seconds (null: not reported). Diagnostics only.</summary>
    public double? SettleWindowSeconds { get; init; }

    /// <summary>
    /// Whether two surveys report the same facts, compared field by field (records hold lists and dictionaries, which
    /// compare by reference). The panel keeps the previous survey when nothing changed, so it does not redraw. While
    /// settling, a survey with another session age is different: the countdown is computed from it and its own age.
    /// </summary>
    public static bool SameFacts(PortBindSurvey? a, PortBindSurvey? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Settling != b.Settling || a.Settled != b.Settled || !SameMap(a.BoundPorts, b.BoundPorts)) return false;
        if (a.Settling && a.SessionAgeSeconds != b.SessionAgeSeconds) return false;
        if (a.Candidates is null || b.Candidates is null) return a.Candidates is null && b.Candidates is null;
        return a.Candidates.Count == b.Candidates.Count && a.Candidates.Zip(b.Candidates).All(p => SameCandidate(p.First, p.Second));
    }

    private static bool SameCandidate(PortBindCandidate? a, PortBindCandidate? b) =>
        ReferenceEquals(a, b) || a is not null && b is not null &&
        a with { Contents = null, BoundPortDistances = null } == b with { Contents = null, BoundPortDistances = null } &&
        (a.Contents is null ? b.Contents is null : b.Contents is not null && a.Contents.SequenceEqual(b.Contents)) &&
        SameMap(a.BoundPortDistances, b.BoundPortDistances);

    private static bool SameMap<TValue>(IReadOnlyDictionary<string, TValue>? a, IReadOnlyDictionary<string, TValue>? b) =>
        ReferenceEquals(a, b) || a is not null && b is not null && a.Count == b.Count &&
        a.All(pair => b.TryGetValue(pair.Key, out var other) && EqualityComparer<TValue>.Default.Equals(pair.Value, other));

    /// <summary>The candidate with this key, or null when there is none or more than one (an ambiguous survey).</summary>
    public PortBindCandidate? Find(string? portKey)
    {
        if (portKey is null || Candidates is null) return null;
        var matches = Candidates.Where(c => c is not null && string.Equals(c.PortKey, portKey, StringComparison.Ordinal))
            .Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
}

/// <summary>Why a container cannot become (or replace) a station's port. Every value has a player message.</summary>
public enum PortBindRefusal
{
    None,
    /// <summary>The container is not listed exactly once in the host's survey (out of range, removed, or listed twice).</summary>
    CandidateMissing,
    /// <summary>The host's facts are malformed: an invalid key or distance, or unreadable stacks.</summary>
    InvalidFacts,
    /// <summary>Bind was asked for a station that already has a port: it needs a rebind.</summary>
    StationAlreadyBound,
    /// <summary>Rebind was asked for a station with no port: it needs a first bind.</summary>
    StationNotBound,
    /// <summary>Rebind named a current port that is not the station's binding (the panel was out of date).</summary>
    BindingChanged,
    /// <summary>The container is already this station's port.</summary>
    AlreadyThisPort,
    /// <summary>The container is already another station's port.</summary>
    AlreadyBound,
    /// <summary>The container's grid is not static.</summary>
    NotStatic,
    /// <summary>D2: the block is not a cargo container.</summary>
    NotCargoBlock,
    /// <summary>D2: the block is a loot container.</summary>
    LootContainer,
    /// <summary>D2: the host cannot tell whether the block is a loot container. Unknown refuses.</summary>
    LootUnknown,
    /// <summary>D1: the player is farther than 50 m from the container.</summary>
    TooFar,
    /// <summary>Another station's port could not be found, so the 2 km separation cannot be measured.</summary>
    OtherPortMissing,
    /// <summary>The container is under 2 km from another station's port.</summary>
    TooClose,
    /// <summary>D4: a rebind while the station's current port still holds items.</summary>
    CurrentPortNotEmpty,
    /// <summary>D4: a rebind while the host cannot tell whether the current port is empty or missing. Unknown refuses.</summary>
    CurrentPortUnknown,
    /// <summary>The host cannot tell whether the container's grid is static. Unknown refuses.</summary>
    StaticUnknown,
    /// <summary>D2: the host cannot tell whether the block is a cargo container. Unknown refuses.</summary>
    CargoBlockUnknown,
    /// <summary>The session is younger than the settle window (or its age cannot be read), so the readings are not trusted yet.</summary>
    NotSettled
}

/// <summary>The verdict on one candidate for one station. Facts is the N1a fact set BindPort re-checks, when eligible.</summary>
public sealed record PortBindEligibility(PortBindRefusal Refusal, bool Rebind, PortBindFacts? Facts,
    PortRefusalDiagnostics? Diagnostics = null)
{
    public bool Eligible => Refusal == PortBindRefusal.None;
}

/// <summary>
/// The bind-time rules (ADR-010 amendment 4). Pure: the same ledger, survey and request always give the same verdict,
/// so the panel can label the list and the session can decide under its writer lock with the same function.
/// </summary>
public static class PortBindRules
{
    /// <summary>
    /// Whether the candidate can become the station's port. replacesPortKey is the player's intent: null for a first
    /// bind, else the current port the player saw, for a rebind. The ledger must have an Exchange and know the station
    /// (the session refuses those before this). Checks, in order: the candidate (present, well-formed), the intent
    /// against the binding, the key is not already bound, then D2 (static, a cargo block, not a loot container;
    /// unknown refuses), the survey is settled, D1 (within 50 m), the 2 km separation from every OTHER station's port (a missing one
    /// refuses), and D4 for a rebind (the current port is empty or missing; unknown refuses).
    /// Conveyor links are NOT a bind check (ADR-010 amendment 9): the verdict is carried in the facts, and the port trades
    /// only while the trade itself measures it Isolated.
    /// </summary>
    public static PortBindEligibility Evaluate(WorldLedger ledger, string stationId, string? replacesPortKey,
        PortBindCandidate? candidate, PortBindSurvey? survey)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        var exchange = ledger.Exchange ?? throw new ArgumentException("The ledger has no Exchange.", nameof(ledger));
        var rebind = replacesPortKey is not null;
        PortBindEligibility Refuse(PortBindRefusal refusal) =>
            new(refusal, rebind, null, PortBindDiagnostics.For(refusal, candidate, survey));

        if (candidate is null) return Refuse(PortBindRefusal.CandidateMissing);
        if (!WellFormed(candidate)) return Refuse(PortBindRefusal.InvalidFacts);

        var current = exchange.Ports.FirstOrDefault(p => string.Equals(p.StationId, stationId, StringComparison.Ordinal));
        if (!rebind && current is not null) return Refuse(PortBindRefusal.StationAlreadyBound);
        if (rebind && current is null) return Refuse(PortBindRefusal.StationNotBound);
        if (rebind && !string.Equals(current!.PortKey, replacesPortKey, StringComparison.Ordinal))
            return Refuse(PortBindRefusal.BindingChanged);

        var owner = exchange.Ports.FirstOrDefault(p => string.Equals(p.PortKey, candidate.PortKey, StringComparison.Ordinal));
        if (owner is not null)
            return Refuse(ReferenceEquals(owner, current) ? PortBindRefusal.AlreadyThisPort : PortBindRefusal.AlreadyBound);

        switch (candidate.IsStatic)
        {
            case false: return Refuse(PortBindRefusal.NotStatic);
            case null: return Refuse(PortBindRefusal.StaticUnknown);
        }
        switch (candidate.IsCargoBlock)
        {
            case false: return Refuse(PortBindRefusal.NotCargoBlock);
            case null: return Refuse(PortBindRefusal.CargoBlockUnknown);
        }
        switch (candidate.IsLootContainer)
        {
            case true: return Refuse(PortBindRefusal.LootContainer);
            case null: return Refuse(PortBindRefusal.LootUnknown);
        }
        // The readings above are only trusted once settled. The isolation rule used to imply this (ADR-010 amendment 9).
        if (survey is not { Settled: true }) return Refuse(PortBindRefusal.NotSettled);
        if (candidate.DistanceMeters > PortBindFacts.MaxBindDistanceMeters) return Refuse(PortBindRefusal.TooFar);

        var others = exchange.Ports.Where(p => !ReferenceEquals(p, current)).ToArray();
        double? Separation(PortBinding other) => candidate.BoundPortDistances is { } distances &&
            distances.TryGetValue(other.PortKey, out var meters) ? meters : null;
        if (others.Any(p => Separation(p) is null)) return Refuse(PortBindRefusal.OtherPortMissing);
        if (others.Any(p => Separation(p) < PortBindFacts.MinPortSeparationMeters)) return Refuse(PortBindRefusal.TooClose);

        var state = CurrentPortState.Unknown;
        if (current is not null)
        {
            state = survey?.BoundPorts is { } bound && bound.TryGetValue(current.PortKey, out var measured) &&
                Enum.IsDefined(measured) ? measured : CurrentPortState.Unknown;
            if (state == CurrentPortState.Occupied) return Refuse(PortBindRefusal.CurrentPortNotEmpty);
            if (state is not (CurrentPortState.Empty or CurrentPortState.Missing)) return Refuse(PortBindRefusal.CurrentPortUnknown);
        }

        // The verdict as measured, never assumed: bound does not mean isolated. The trade asks the port adapter for its own
        // verdict before and after the move (PortPreflight, PortVerification).
        var facts = new PortBindFacts(candidate.PortKey, candidate.IsStatic == true, Writers(candidate), candidate.DistanceMeters,
            candidate.BoundPortDistances, current?.PortKey, state);
        return new(PortBindRefusal.None, rebind, facts);
    }

    /// <summary>The isolation verdict the survey measured for this container (see PortBindCandidate.ConveyorConnected).</summary>
    public static PortWriters Writers(PortBindCandidate candidate) =>
        candidate.ConveyorConnected switch { true => PortWriters.Shared, false => PortWriters.Isolated, null => PortWriters.Unknown };

    /// <summary>A short, culture-invariant summary of what the host read in the container, for the panel list.</summary>
    public static string ContentsLabel(IReadOnlyList<PortStack>? contents) => contents switch
    {
        null => "contents unknown",
        { Count: 0 } => "empty",
        { Count: 1 } => "1 stack",
        var stacks => FormattableString.Invariant($"{stacks.Count:N0} stacks")
    };

    private static bool WellFormed(PortBindCandidate candidate) =>
        candidate.PortKey is { Length: > 0 and <= StationExchange.MaxKeyLength } key &&
        !key.Any(char.IsControl) && !key.Any(char.IsWhiteSpace) &&
        double.IsFinite(candidate.DistanceMeters) && candidate.DistanceMeters >= 0 &&
        (candidate.BoundPortDistances is null ||
            candidate.BoundPortDistances.Values.All(d => d is null || double.IsFinite(d.Value) && d.Value >= 0)) &&
        (candidate.Contents is null || candidate.Contents.All(s => s is not null && !string.IsNullOrEmpty(s.DefinitionId) && s.Amount > 0));
}

/// <summary>Builds the diagnostics a bind refusal carries: its code and the facts the verdict was decided from.</summary>
public static class PortBindDiagnostics
{
    public static PortRefusalDiagnostics For(PortBindRefusal refusal, PortBindCandidate? candidate, PortBindSurvey? survey) =>
        new(refusal.ToString(), candidate?.PortKey, candidate?.IsStatic, candidate?.IsCargoBlock, candidate?.IsLootContainer,
            candidate?.Conveyor, survey?.Settling ?? false, survey?.SessionAgeSeconds, survey?.SettleWindowSeconds,
            candidate is { } c && double.IsFinite(c.DistanceMeters) ? c.DistanceMeters : null);
}
