using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.Core.Tests;

public sealed class EconomyClockTests
{
    private static readonly EconomyClock Clock = EconomyClock.Default;

    [Theory]
    [InlineData(0L, 0L, 0L)] [InlineData(0L, 59_999L, 0L)] [InlineData(0L, 60_000L, 1L)] [InlineData(0L, 600_000L, 10L)]
    [InlineData(0L, 6_000_000L, 10L)] [InlineData(3L, 300_000L, 2L)] [InlineData(5L, 120_000L, 0L)] [InlineData(5L, 300_000L, 0L)]
    public void TicksDueFollowsSimulationTimeWithBoundedCatchUp(long tick, long elapsed, long expected) =>
        Assert.Equal(expected, Clock.TicksDue(tick, elapsed));

    [Fact]
    public void HostLoopReachesTheClockAndNeverDoubleAppliesAcrossReload()
    {
        var state = FrontierState.Fixture();
        // A long pause (or first load of an old world) catches up in bounded steps.
        for (var call = 0; call < 10; call++)
        {
            var due = Clock.TicksDue(state.Tick, 1_800_000);
            if (due == 0) break;
            Assert.InRange(due, 1, Clock.MaxCatchUpTicks);
            state = FrontierMarket.Advance(state, due).State;
        }
        Assert.Equal(30, state.Tick);

        // "Reload" the same save: the same elapsed time and the same ledger tick make nothing due.
        var reloaded = state with { };
        Assert.Equal(0, Clock.TicksDue(reloaded.Tick, 1_800_000));
        // A rollback to an older save carries both an older tick and an older clock; nothing is skipped.
        Assert.Equal(1, Clock.TicksDue(20, 1_260_000));
    }

    [Fact]
    public void NextDueAtIsTheStartOfTheNextTick()
    {
        Assert.Equal(60_000, Clock.NextDueAt(0));
        Assert.Equal(1_860_000, Clock.NextDueAt(30));
        Assert.Null(Clock.NextDueAt(long.MaxValue / 60_000));
        Assert.Equal(0, Clock.TicksDue(30, Clock.NextDueAt(30)!.Value - 1));
        Assert.Equal(1, Clock.TicksDue(30, Clock.NextDueAt(30)!.Value));
    }

    [Fact]
    public void RejectsInvalidInputsAndSettings()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Clock.TicksDue(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Clock.TicksDue(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Clock.NextDueAt(-1));
        Assert.NotNull(new EconomyClock(999, 10).Check());
        Assert.NotNull(new EconomyClock(86_400_001, 10).Check());
        Assert.NotNull(new EconomyClock(60_000, 0).Check());
        Assert.NotNull(new EconomyClock(60_000, 10_001).Check());
        Assert.Throws<InvalidOperationException>(() => new EconomyClock(1, 1).TicksDue(0, 0));
        Assert.Null(Clock.Check());
    }
}
