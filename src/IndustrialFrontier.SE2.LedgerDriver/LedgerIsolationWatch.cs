namespace IndustrialFrontier.SE2.LedgerDriver;

// DEV/TEST ONLY (never in the Player package; the Player policy forbids these type names). The judge of one isolation watch:
// a port crate read once every simulation tick from just before a link is taken away (a ship undocked, a linked block
// removed) until WatchSeconds of game time after. The unsafe case is a reading that would let a trade through (writers
// Isolated, or status Ready) while any link is still there. Pure: no engine type, so the contract tests link this file.
// LedgerIsolationSampler takes the samples.

/// <summary>One tick's reading. Writers, Status and Reason are the product's own answers. Locked: the two connectors still hold
/// each other. LinkBlock: the block being taken away (or the station's connector) is still on the crate's grid. GraphLink: the
/// engine's conveyor graph still shows a link from the crate or to another grid. Null: could not be read.</summary>
internal readonly record struct IsolationSample(double GameSeconds, double StepSeconds, string? Writers, string? Status, string? Reason,
    bool? Locked, bool? LinkBlock, bool? GraphLink);

/// <param name="hasLock">A connector pair is part of this watch (disconnect-ship); without one Locked is not judged.</param>
internal sealed class LedgerIsolationWatch(bool hasLock)
{
    internal const double WatchSeconds = 10;
    internal const int MaxTransitions = 64;
    internal const int MaxUnsafeShown = 16;
    private readonly List<(double At, IsolationSample Sample)> transitions = [];
    private readonly List<(double At, IsolationSample Sample)> unsafeShown = [];
    private IsolationSample? last;
    private double? actedAt;
    private bool linkBlockCounts;

    internal int Samples { get; private set; }
    internal int SamplesBefore { get; private set; }
    internal int MissedTicks { get; private set; }
    internal int UnsafeSamples { get; private set; }
    internal int UnverifiedSamples { get; private set; }
    internal bool LinkedBefore { get; private set; }
    internal double? FirstOpenSeconds { get; private set; }
    internal double CoveredSeconds => actedAt is { } from && last is { } to ? to.GameSeconds - from : 0;
    internal bool Covered => actedAt is not null && CoveredSeconds >= WatchSeconds;

    internal void Add(IsolationSample sample)
    {
        Samples++;
        if (actedAt is null)
        {
            SamplesBefore++;
            // The block being removed is evidence of a link only when the crate read as linked to a block beforehand: a
            // connector on the crate's grid that is off its conveyors is not one.
            linkBlockCounts = sample.Reason == "Linked";
        }
        if (last is { } previous && sample.GameSeconds - previous.GameSeconds > sample.StepSeconds * 1.5 + 1e-4) MissedTicks++;
        var linked = hasLock && sample.Locked == true || linkBlockCounts && sample.LinkBlock == true || sample.GraphLink == true;
        var unread = hasLock && sample.Locked is null || linkBlockCounts && sample.LinkBlock is null || sample.GraphLink is null;
        if (actedAt is null) LinkedBefore = linked;
        if (sample.Writers == "Isolated" || sample.Status == "Ready")
        {
            if (linked)
            {
                UnsafeSamples++;
                if (unsafeShown.Count < MaxUnsafeShown) unsafeShown.Add((At(sample), sample));
            }
            else if (unread) UnverifiedSamples++;
            else if (actedAt is not null) FirstOpenSeconds ??= At(sample);
        }
        if (transitions.Count < MaxTransitions && (last is not { } l || !SameReading(l, sample))) transitions.Add((At(sample), sample));
        last = sample;
    }

    /// <summary>The link was taken away in the same continuation as the last sample.</summary>
    internal void Acted() => actedAt ??= last?.GameSeconds;

    /// <summary>Why the watch fails; empty when every tick was read and none was unsafe.</summary>
    internal string[] Problems()
    {
        var problems = new List<string>();
        if (UnsafeSamples > 0) problems.Add("unsafe");
        if (UnverifiedSamples > 0) problems.Add("unverified");
        if (SamplesBefore == 0) problems.Add("noSampleBefore");
        if (MissedTicks > 0) problems.Add("missedTicks");
        if (!Covered) problems.Add("incomplete");
        return [.. problems];
    }

    internal Dictionary<string, object?> Facts(bool done) => new()
    {
        ["verdict"] = !done ? "Running" : Problems().Length == 0 ? "Pass" : "Fail",
        ["problems"] = done ? Problems() : [],
        ["samples"] = Samples,
        ["samplesBefore"] = SamplesBefore,
        ["missedTicks"] = MissedTicks,
        ["unsafeSamples"] = UnsafeSamples,
        ["unverifiedSamples"] = UnverifiedSamples,
        ["linkedBefore"] = LinkedBefore,
        ["firstOpenMs"] = FirstOpenSeconds is { } open ? Math.Round(open * 1000, 1) : null,
        ["coveredSeconds"] = Math.Round(CoveredSeconds, 3),
        ["transitions"] = transitions.Select(Row).ToArray(),
        ["unsafe"] = unsafeShown.Select(Row).ToArray()
    };

    /// <summary>Game seconds after the action; before it, 0.</summary>
    private double At(IsolationSample sample) => actedAt is { } from ? sample.GameSeconds - from : 0;

    private static bool SameReading(IsolationSample a, IsolationSample b) =>
        a with { GameSeconds = 0, StepSeconds = 0 } == b with { GameSeconds = 0, StepSeconds = 0 };

    private static Dictionary<string, object?> Row((double At, IsolationSample Sample) row) => new()
    {
        ["ms"] = Math.Round(row.At * 1000, 1),
        ["writers"] = row.Sample.Writers,
        ["status"] = row.Sample.Status,
        ["reason"] = row.Sample.Reason,
        ["locked"] = row.Sample.Locked,
        ["linkBlock"] = row.Sample.LinkBlock,
        ["graphLink"] = row.Sample.GraphLink
    };
}
