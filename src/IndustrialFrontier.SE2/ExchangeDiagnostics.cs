using System.Globalization;
using System.Text;
using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

// Player-safe Exchange diagnostics: the reason code of a bind or trade refusal and the raw facts behind it. PLAYER BUILD:
// listed in PluginSources.props for both configurations. Engine-free, read-only, small: the host measures the facts it
// already measured to decide; nothing here reads the game, writes a file, or keeps a runtime handle. Used by the bind
// rules and the trade host (to carry the facts in the existing result types), by the panel (reason code and the
// "Copy diagnostics" text) and by the verbose log (one line per port check or bind decision, rate limited).

/// <summary>
/// The raw conveyor facts of one container, as the host read them. Every member is null when it could not be read.
/// HasSystem: the inventory has a conveyor system at all. Registered: that system has the inventory in its graph (an
/// unregistered inventory is unknown, never isolated). ConnectedSystems: other grids' conveyor systems linked to this
/// one, directly or through others (0: none). AnyLinkedSystem: the engine's own connected-systems flag (a direct cross-grid link).
/// Reachable: other inventories the graph reaches (capped; 0 none). PhysicallyLinked: a built edge or link to another
/// block's conveyor node.
/// </summary>
public sealed record PortConveyorFacts(bool? HasSystem, bool? Registered, int? ConnectedSystems, bool? AnyLinkedSystem,
    int? Reachable, bool? PhysicallyLinked, PortLinkedBlocks? Linked = null);

/// <summary>
/// Why a bind or trade was refused, with the facts the decision used. Code is the refusal's own name (for example
/// CurrentPortUnknown). Every other member is a fact or null when the host could not read it. Settling: the session was
/// younger than the settle window. SessionAgeSeconds: time since the host first saw the session (the settle timer);
/// SettleWindowSeconds: the window it is compared with.
/// </summary>
public sealed record PortRefusalDiagnostics(string Code, string? PortKey, bool? IsStatic, bool? IsCargoBlock,
    bool? IsLootContainer, PortConveyorFacts? Conveyor, bool Settling, double? SessionAgeSeconds, double? SettleWindowSeconds,
    double? DistanceMeters, string Kind = "bind")
{
    /// <summary>The one-line form for the verbose log and tests. Culture invariant, no control characters.</summary>
    public string ToLine()
    {
        var text = new StringBuilder();
        text.Append(Kind).Append(" refused ").Append(Code);
        if (PortKey is not null) text.Append(" port ").Append(PortKey);
        Append(text, "static", IsStatic);
        Append(text, "cargo", IsCargoBlock);
        Append(text, "loot", IsLootContainer);
        if (DistanceMeters is { } meters) text.Append(CultureInfo.InvariantCulture, $" distance {meters:0.#} m");
        if (Conveyor is { } c)
        {
            Append(text, "conveyorSystem", c.HasSystem);
            Append(text, "registered", c.Registered);
            if (c.ConnectedSystems is { } count) text.Append(CultureInfo.InvariantCulture, $" connectedSystems {count}");
            Append(text, "hasConnectedSystems", c.AnyLinkedSystem);
            if (c.Reachable is { } reach) text.Append(CultureInfo.InvariantCulture, $" reachable {reach}");
            Append(text, "physicallyLinked", c.PhysicallyLinked);
        }
        text.Append(" settling ").Append(Settling ? "yes" : "no");
        if (SessionAgeSeconds is { } age) text.Append(CultureInfo.InvariantCulture, $" age {age:0.#} s");
        if (SettleWindowSeconds is { } window) text.Append(CultureInfo.InvariantCulture, $" window {window:0.#} s");
        return text.ToString();
    }

    /// <summary>The short block the panel's "Copy diagnostics" button copies. At most <see cref="MaxBlockLength"/> characters.</summary>
    public string ToBlock(string pluginVersion)
    {
        var lines = new List<string>
        {
            "Industrial Frontier Exchange diagnostics",
            "Version: " + (string.IsNullOrWhiteSpace(pluginVersion) ? "unknown" : Clean(pluginVersion)),
            $"Check: {Kind}",
            "Reason: " + Code,
            "Container: " + (PortKey is null ? "unknown" : Clean(PortKey)),
            $"Static grid: {Fact(IsStatic)}; cargo block: {Fact(IsCargoBlock)}; loot container: {Fact(IsLootContainer)}",
            DistanceMeters is { } meters ? string.Create(CultureInfo.InvariantCulture, $"Distance: {meters:0.#} m") : "Distance: unknown"
        };
        if (Conveyor is { } c)
        {
            lines.Add($"Conveyor system: {Fact(c.HasSystem)}; registered: {Fact(c.Registered)}; physically linked: {Fact(c.PhysicallyLinked)}");
            lines.Add(string.Create(CultureInfo.InvariantCulture,
                $"Connected systems: {(c.ConnectedSystems is { } n ? n.ToString(CultureInfo.InvariantCulture) : "unknown")}; has connected systems: {Fact(c.AnyLinkedSystem)}; reachable: {(c.Reachable is { } r ? r.ToString(CultureInfo.InvariantCulture) : "unknown")}"));
        }
        lines.Add(string.Create(CultureInfo.InvariantCulture,
            $"Settling: {(Settling ? "yes" : "no")}; session age: {(SessionAgeSeconds is { } age ? age.ToString("0.#", CultureInfo.InvariantCulture) + " s" : "unknown")}; settle window: {(SettleWindowSeconds is { } w ? w.ToString("0.#", CultureInfo.InvariantCulture) + " s" : "unknown")}"));
        var block = string.Join(Environment.NewLine, lines);
        return block.Length <= MaxBlockLength ? block : block[..MaxBlockLength];
    }

    public const int MaxBlockLength = 1024;

    private static string Fact(bool? value) => value is { } v ? (v ? "yes" : "no") : "unknown";

    private static void Append(StringBuilder text, string name, bool? value)
    {
        if (value is { } v) text.Append(' ').Append(name).Append(' ').Append(v ? "yes" : "no");
        else text.Append(' ').Append(name).Append(" unknown");
    }

    private static string Clean(string value)
    {
        var cleaned = new string(value.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return cleaned.Length > 200 ? cleaned[..200] : cleaned;
    }
}

/// <summary>
/// Rate limiter for the verbose per-port lines: a line for one subject (a port key, or "bind") is written when its text
/// changed since the last one written for that subject, or when the same text was last written at least
/// <see cref="RepeatAfter"/> ago. Bounded: it remembers at most <see cref="MaxSubjects"/> subjects. Writes only while the
/// supplied switch is on, and never throws. Thread safe.
/// </summary>
public sealed class ExchangeDecisionLog(Action<string> write, Func<bool> enabled, Func<long>? milliseconds = null)
{
    public static readonly TimeSpan RepeatAfter = TimeSpan.FromSeconds(30);
    public const int MaxSubjects = 128;

    private readonly Func<long> clock = milliseconds ?? (static () => Environment.TickCount64);
    private readonly object gate = new();
    private readonly Dictionary<string, (string Text, long At)> last = new(StringComparer.Ordinal);

    /// <summary>Whether a line would be written now (verbose on). Lets callers skip building the line.</summary>
    public bool Enabled
    {
        get
        {
            try { return enabled(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
        }
    }

    /// <summary>Writes the line unless the same line was written for this subject within the repeat interval.</summary>
    public bool Log(string subject, string text)
    {
        if (!Enabled || string.IsNullOrEmpty(subject) || text is null) return false;
        var now = clock();
        lock (gate)
        {
            if (last.TryGetValue(subject, out var seen) && seen.Text == text && now - seen.At < (long)RepeatAfter.TotalMilliseconds)
                return false;
            if (!last.ContainsKey(subject) && last.Count >= MaxSubjects) last.Clear();
            last[subject] = (text, now);
        }
        try { write(text); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
        return true;
    }
}

/// <summary>The verbose log's lines. Pure text builders: no file, no clock, no game.</summary>
public static class ExchangeDecisionLines
{
    /// <summary>One bind-survey candidate's port check. Distance is bucketed to 10 m so walking does not rewrite the line.</summary>
    public static string Check(PortBindCandidate candidate, bool settling)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var line = new StringBuilder("port check ").Append(candidate.PortKey);
        line.Append(" static ").Append(Fact(candidate.IsStatic)).Append(" cargo ").Append(Fact(candidate.IsCargoBlock))
            .Append(" loot ").Append(Fact(candidate.IsLootContainer)).Append(" conveyorConnected ").Append(Fact(candidate.ConveyorConnected));
        if (double.IsFinite(candidate.DistanceMeters))
            line.Append(CultureInfo.InvariantCulture, $" near {Math.Ceiling(candidate.DistanceMeters / 10) * 10:0} m");
        if (candidate.Conveyor is { } c)
            line.Append(" conveyor[system ").Append(Fact(c.HasSystem)).Append(" registered ").Append(Fact(c.Registered))
                .Append(" connectedSystems ").Append(c.ConnectedSystems?.ToString(CultureInfo.InvariantCulture) ?? "unknown")
                .Append(" hasConnectedSystems ").Append(Fact(c.AnyLinkedSystem))
                .Append(" reachable ").Append(c.Reachable?.ToString(CultureInfo.InvariantCulture) ?? "unknown")
                .Append(" linked ").Append(Fact(c.PhysicallyLinked)).Append(']');
        return line.Append(" settling ").Append(settling ? "yes" : "no").ToString();
    }

    /// <summary>One bound port read by the periodic refresh.</summary>
    public static string Bound(string stationId, string portKey, PortWriters writers) =>
        $"port check {portKey} bound to {stationId} writers {writers}";

    /// <summary>One bind or rebind decision.</summary>
    public static string Bind(PortBindRequest request, PortBindResult? result)
    {
        ArgumentNullException.ThrowIfNull(request);
        var head = $"bind decision station {request.StationId} port {request.PortKey}{(request.Rebind ? " (rebind)" : string.Empty)}: ";
        if (result is null) return head + "no outcome";
        if (result.Accepted) return head + "accepted";
        return head + (result.Diagnostics?.ToLine() ?? $"refused {result.Refusal}" +
            (result.BindRefusal == PortBindRefusal.None ? string.Empty : " " + result.BindRefusal));
    }

    private static string Fact(bool? value) => value is { } v ? (v ? "yes" : "no") : "unknown";
}
