namespace IndustrialFrontier.SE2;

/// <summary>
/// When the current click or key press on the panel began. A held key repeats its KeyDown, and each repeat can click a
/// button again: repeats keep the time of the first press, so only a release and a new press counts as a new gesture.
/// A confirm disables the button and focus leaves it, so the key-up may never arrive: see <see cref="FocusLost"/>.
/// </summary>
/// <param name="milliseconds">The same monotonic clock the order form uses (default Environment.TickCount64).</param>
internal sealed class ConfirmGesture(Func<long>? milliseconds = null)
{
    /// <summary>Longer than the slowest key-repeat delay and interval Windows offers (1 s and 0.4 s).</summary>
    internal const long RepeatGapMilliseconds = 1100;
    private readonly Func<long> clock = milliseconds ?? (static () => Environment.TickCount64);
    private readonly Dictionary<int, long> held = [];      // key -> its latest KeyDown
    private readonly HashSet<int> unwatched = [];          // held when focus left: the key-up may have been missed

    public long StartedAt { get; private set; }

    public void KeyDown(int key)
    {
        var now = clock();
        // Still the same press unless its release could have been missed and no repeat has arrived since.
        var repeat = held.TryGetValue(key, out var last) && (!unwatched.Contains(key) || now - last <= RepeatGapMilliseconds);
        held[key] = now;
        if (repeat) return;
        unwatched.Remove(key);
        StartedAt = now;
    }

    public void KeyUp(int key)
    {
        held.Remove(key);
        unwatched.Remove(key);
    }

    /// <summary>
    /// The confirm button lost focus. Held keys are forgotten once they stop repeating; a key still down keeps
    /// repeating, and those repeats are still refused.
    /// </summary>
    public void FocusLost() => unwatched.UnionWith(held.Keys);

    public void PointerDown() => StartedAt = clock();
}
