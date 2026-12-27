namespace IndustrialFrontier.SE2;

/// <summary>
/// When the current click or key press on the panel began. A held key repeats its KeyDown, and each repeat can click a
/// button again: repeats keep the time of the first press, so only a release and a new press counts as a new gesture.
/// </summary>
/// <param name="milliseconds">The same monotonic clock the order form uses (default Environment.TickCount64).</param>
internal sealed class ConfirmGesture(Func<long>? milliseconds = null)
{
    private readonly Func<long> clock = milliseconds ?? (static () => Environment.TickCount64);
    private readonly HashSet<int> held = [];

    public long StartedAt { get; private set; }

    public void KeyDown(int key)
    {
        if (held.Add(key)) StartedAt = clock();
    }

    public void KeyUp(int key) => held.Remove(key);

    public void PointerDown() => StartedAt = clock();
}
