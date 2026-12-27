using System.Globalization;

namespace IndustrialFrontier.SE2;

// R02 slice 1 (docs/design/R02-PORTS-AND-SETUP.md, sections 4.5 and 5): what a port's conveyor state means for the
// player. PLAYER BUILD: listed in PluginSources.props. Engine-free. Three layers, kept apart on purpose:
//   PortStatusFacts  what was read (the isolation verdict, the settle timer, docking, linked block names),
//   PortStatus       the status kind plus one reason code plus the facts the words need,
//   PortStatusText   the words.
// Nothing here decides a bind or a trade: PortBindRules and PortPreflight do, from their own facts (G1 to G5).

/// <summary>Ready: may trade. Paused: something else can write to it. Checking: not settled yet after a load. Unknown:
/// cannot be read, so it does not trade. Missing: the bound container is gone.</summary>
public enum PortStatusKind { Ready, Paused, Checking, Unknown, Missing }

/// <summary>Why, one value per message. None goes with Ready only.</summary>
public enum PortStatusReason
{
    None,
    /// <summary>Paused: built conveyor links to other blocks (their names are in Linked when they could be read).</summary>
    Linked,
    /// <summary>Paused: the crate's conveyors are joined to another grid's (a connector, rotor, piston or hinge; which one
    /// is not told apart).</summary>
    ConnectedGrid,
    /// <summary>Checking: the post-load settle window is still running.</summary>
    Settling,
    /// <summary>Unknown: the connections could not be read.</summary>
    Unreadable,
    /// <summary>Missing: no container answers to the bound key.</summary>
    PortGone,
    /// <summary>Paused: the one container at the key is on a grid that reads not static.</summary>
    NotStationary,
    /// <summary>Paused: more than one container answers to the key.</summary>
    DuplicateKey
}

/// <summary>
/// The other blocks a crate is linked to, for the message: at most <see cref="MaxNames"/> names, plus how many more blocks
/// there are. Never empty (no names read is null instead). Compares by value, so an unchanged survey does not redraw.
/// </summary>
public sealed class PortLinkedBlocks : IEquatable<PortLinkedBlocks>
{
    public const int MaxNames = 3;
    public const int MaxNameLength = 40;

    private PortLinkedBlocks(string[] names, int more) => (Names, More) = (Array.AsReadOnly(names), more);

    public IReadOnlyList<string> Names { get; }

    public int More { get; }

    /// <summary>
    /// From one name per linked BLOCK (the caller has already removed repeats of one block; two blocks may share a name).
    /// Blank and control-character names are cleaned or counted in More. Null when no name is left to show.
    /// </summary>
    public static PortLinkedBlocks? From(IEnumerable<string?>? blockNames)
    {
        if (blockNames is null) return null;
        var names = new List<string>(MaxNames);
        var more = 0;
        foreach (var raw in blockNames)
        {
            var name = Clean(raw);
            if (name.Length == 0 || names.Count >= MaxNames) more++;
            else names.Add(name);
        }
        return names.Count == 0 ? null : new PortLinkedBlocks([.. names], more);
    }

    // Drops bidi controls, turns control and line or paragraph separator characters into spaces, and cuts to
    // MaxNameLength on a whole text element (never half a surrogate pair or an accented letter).
    private static string Clean(string? raw)
    {
        var safe = new string((raw ?? string.Empty).Where(c => !IsBidiControl(c))
            .Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c).ToArray()).Trim();
        if (safe.Length <= MaxNameLength) return safe;
        var elements = StringInfo.GetTextElementEnumerator(safe);
        var end = 0;
        while (elements.MoveNext())
        {
            var next = elements.ElementIndex + elements.GetTextElement().Length;
            if (next > MaxNameLength) break;
            end = next;
        }
        return safe[..end].TrimEnd();
    }

    private static bool IsBidiControl(char c) =>
        c is '\u061C' or '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

    public bool Equals(PortLinkedBlocks? other) => other is not null && More == other.More && Names.SequenceEqual(other.Names);

    public override bool Equals(object? obj) => Equals(obj as PortLinkedBlocks);

    public override int GetHashCode() => Names.Aggregate(More, (hash, name) => HashCode.Combine(hash, name));

    public override string ToString() => string.Join(", ", Names) + (More > 0 ? $" +{More}" : string.Empty);
}

/// <summary>
/// What the host read about one container. Writers is the adapter's isolation verdict (ExchangePorts.Isolation).
/// Missing: the bound key resolves to nothing on a settled, complete scan. Settling: the session is younger than the
/// settle window; SettleSecondsLeft is what is left of it (null: unreadable). ConnectedGrid: another grid's conveyor system
/// is joined to the crate's. Linked: the names of the blocks on the other end of its own grid's links. NotStationary,
/// Duplicate: why the bound key does not resolve to a usable container.
/// </summary>
public sealed record PortStatusFacts(PortWriters Writers, bool Missing = false, bool Settling = false,
    double? SettleSecondsLeft = null, bool ConnectedGrid = false, PortLinkedBlocks? Linked = null,
    bool NotStationary = false, bool Duplicate = false)
{
    /// <summary>
    /// From the verdict and the raw conveyor facts. ConnectedGrid is the engine's report of another grid's conveyor system
    /// joined to this one (rule 2, or a cross-grid link); connectors, rotors, pistons and hinges all set it.
    /// </summary>
    public static PortStatusFacts From(PortWriters writers, PortConveyorFacts? conveyor, bool settling, double? secondsLeft) =>
        new(writers, Settling: settling, SettleSecondsLeft: settling ? secondsLeft : null,
            ConnectedGrid: writers != PortWriters.Isolated && conveyor is { AnyLinkedSystem: true } or { ConnectedSystems: > 0 },
            Linked: conveyor?.Linked);
}

/// <summary>One port's status: the kind, the reason code and the facts the message needs.</summary>
public sealed record PortStatus(PortStatusKind Kind, PortStatusReason Reason, int? SecondsLeft = null,
    PortLinkedBlocks? Linked = null)
{
    /// <summary>
    /// The one mapping from facts to status. A duplicate, a link and a connected grid are facts that are present, so they are
    /// reported at once; "nothing there" (Ready or Missing) and "not stationary" are only trusted after the settle window.
    /// Named links come before a connected grid: they are certain and say what to remove.
    /// </summary>
    public static PortStatus From(PortStatusFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Missing) return new(PortStatusKind.Missing, PortStatusReason.PortGone);
        if (facts.Duplicate) return new(PortStatusKind.Paused, PortStatusReason.DuplicateKey);
        if (facts.NotStationary && !facts.Settling) return new(PortStatusKind.Paused, PortStatusReason.NotStationary);
        if (facts.Writers == PortWriters.Isolated) return new(PortStatusKind.Ready, PortStatusReason.None);
        if (facts.Linked is not null)
            return new(PortStatusKind.Paused, PortStatusReason.Linked, Linked: facts.Linked);
        if (facts.ConnectedGrid) return new(PortStatusKind.Paused, PortStatusReason.ConnectedGrid);
        if (facts.Writers == PortWriters.Shared)
            return new(PortStatusKind.Paused, PortStatusReason.Linked, Linked: facts.Linked);
        if (facts.Settling)
            return new(PortStatusKind.Checking, PortStatusReason.Settling, facts.SettleSecondsLeft is { } left &&
                double.IsFinite(left) ? Math.Max(1, (int)Math.Ceiling(left)) : null);
        return new(PortStatusKind.Unknown, PortStatusReason.Unreadable);
    }
}

/// <summary>The words for a status (section 4.5). Every reason has exactly one message per surface.</summary>
public static class PortStatusText
{
    public const string ConnectedGrid =
        "Trading paused. This station's conveyors are joined to another grid by a connector, rotor, piston or hinge. Undock or detach it to trade.";
    public const string NotStationary =
        "Trading paused. The port crate is on a grid that is not stationary. It can trade once that grid is a station again.";
    public const string DuplicateKey =
        "Trading paused. Two crates match this port's saved position, as can happen after a grid splits. Grind the extra one to trade.";
    public const string LinkedUnreadable =
        "Trading paused. This crate is connected to other blocks by conveyor. Remove its conveyor connections to trade.";
    public const string Unreadable =
        "Can't check this crate's connections. Trading is paused to keep your goods safe. Try a crate with nothing attached.";
    public const string PortGone = "Port not found. The crate was removed or moved. Make another crate the port.";
    public const string Ready = "Ready.";

    /// <summary>The line for a bound port.</summary>
    public static string ForPort(PortStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return status.Reason switch
        {
            PortStatusReason.None => Ready,
            PortStatusReason.Linked => status.Linked is { } linked
                ? $"Trading paused. This crate is hooked up to {Join(linked)}. Remove or grind {Those(linked)} to trade. Turning {Them(linked)} off is not enough."
                : LinkedUnreadable,
            PortStatusReason.ConnectedGrid => ConnectedGrid,
            PortStatusReason.NotStationary => NotStationary,
            PortStatusReason.DuplicateKey => DuplicateKey,
            PortStatusReason.Settling => Checking(status.SecondsLeft),
            PortStatusReason.PortGone => PortGone,
            _ => Unreadable
        };
    }

    /// <summary>
    /// The line for a nearby crate that is not offered as a port. Until slice 3 (lenient bind) a linked or unreadable
    /// crate cannot be bound, so it speaks of using the crate as a port, not of paused trading.
    /// </summary>
    public static string ForCandidate(PortStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return status.Reason switch
        {
            PortStatusReason.Linked => status.Linked is { } linked
                ? $"This crate is hooked up to {Join(linked)}. Remove or grind {Those(linked)} to use it as a port. Turning {Them(linked)} off is not enough."
                : "This crate is connected to other blocks by conveyor. Remove its conveyor connections to use it as a port.",
            PortStatusReason.ConnectedGrid => "This station's conveyors are joined to another grid by a connector, rotor, piston or hinge. Undock or detach it to use this crate as a port.",
            PortStatusReason.Unreadable => "Can't check this crate's connections. Try a crate with nothing attached.",
            _ => ForPort(status)
        };
    }

    public static string Checking(int? secondsLeft) => secondsLeft is { } seconds
        ? FormattableString.Invariant($"Checking connections… Ready in {seconds} s.") : "Checking connections…";

    private static string Those(PortLinkedBlocks linked) => Single(linked) ? "that link" : "those links";

    private static string Them(PortLinkedBlocks linked) => Single(linked) ? "it" : "them";

    private static bool Single(PortLinkedBlocks linked) => linked.Names.Count == 1 && linked.More == 0;

    private static string Join(PortLinkedBlocks linked)
    {
        var parts = linked.Names.ToList();
        if (linked.More > 0) parts.Add(FormattableString.Invariant($"{linked.More} more"));
        return parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];
    }
}
