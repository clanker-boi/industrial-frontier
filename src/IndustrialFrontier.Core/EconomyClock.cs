namespace IndustrialFrontier.Core;

/// <summary>
/// Maps host-supplied simulation time to whole economy ticks (R01 groundwork). Core never reads a clock:
/// the host passes the world's elapsed SIMULATION milliseconds, which pause with the game and travel in the
/// same save as the ledger (to be proven, R01 spike S3). Tick n is due once elapsed reaches n * period.
/// The ledger's own Tick is the only state, so a save and reload, or a rollback to an older save, never
/// double-applies or skips consumption: an older elapsed time simply makes nothing due until it catches up.
/// MaxCatchUpTicks bounds the work of one call; any remainder is due on the next call.
/// </summary>
public sealed record EconomyClock(long PeriodMilliseconds, long MaxCatchUpTicks)
{
    public const long MinPeriodMilliseconds = 1_000;
    public const long MaxPeriodMilliseconds = 86_400_000;
    public const long MaxCatchUpLimit = 10_000;

    /// <summary>Provisional R01 default: one economy tick per 60 s of game time, at most 10 per call.</summary>
    public static EconomyClock Default { get; } = new(60_000, 10);

    public string? Check()
    {
        if (PeriodMilliseconds is < MinPeriodMilliseconds or > MaxPeriodMilliseconds)
            return $"Period must be {MinPeriodMilliseconds}..{MaxPeriodMilliseconds} ms.";
        if (MaxCatchUpTicks is < 1 or > MaxCatchUpLimit) return $"Catch-up must be 1..{MaxCatchUpLimit} ticks.";
        return null;
    }

    /// <summary>Ticks to pass to FrontierMarket.Advance now. Zero when the ledger is at or ahead of the clock.</summary>
    public long TicksDue(long currentTick, long elapsedSimulationMilliseconds)
    {
        if (Check() is { } invalid) throw new InvalidOperationException(invalid);
        ArgumentOutOfRangeException.ThrowIfNegative(currentTick);
        ArgumentOutOfRangeException.ThrowIfNegative(elapsedSimulationMilliseconds);
        var target = elapsedSimulationMilliseconds / PeriodMilliseconds;
        return target <= currentTick ? 0 : Math.Min(target - currentTick, MaxCatchUpTicks);
    }

    /// <summary>Elapsed simulation time at which the next tick after currentTick becomes due; null past the range.</summary>
    public long? NextDueAt(long currentTick)
    {
        if (Check() is { } invalid) throw new InvalidOperationException(invalid);
        ArgumentOutOfRangeException.ThrowIfNegative(currentTick);
        return currentTick >= long.MaxValue / PeriodMilliseconds ? null : (currentTick + 1) * PeriodMilliseconds;
    }
}
