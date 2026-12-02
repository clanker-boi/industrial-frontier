using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.Core.Tests;

public class ExchangeTests
{
    [Fact]
    public void SaleConservesCargoAndMoney()
    {
        var before = ExchangeState.Fixture();
        var result = Exchange.Sell(before, Guid.NewGuid(), 10);
        Assert.True(result.Success);
        var after = result.State;
        Assert.Equal(90, after.PlayerCargo);
        Assert.Equal(110, after.StationStock);
        Assert.Equal(100m, after.PlayerCredits);
        Assert.Equal(before.PlayerCredits + before.StationCredits, after.PlayerCredits + after.StationCredits);
        Assert.Equal(before.PlayerCargo + before.StationStock, after.PlayerCargo + after.StationStock);
        Assert.Equal(100, before.PlayerCargo);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(101)]
    public void InvalidQuantityDoesNotMutate(long units)
    {
        var before = ExchangeState.Fixture();
        var result = Exchange.Sell(before, Guid.NewGuid(), units);
        Assert.False(result.Success);
        Assert.Same(before, result.State);
    }

    [Fact]
    public void FiniteBudgetRejectsSale()
    {
        var before = ExchangeState.Fixture() with { StationCredits = 1m };
        var result = Exchange.Sell(before, Guid.NewGuid(), 10);
        Assert.False(result.Success);
        Assert.Same(before, result.State);
    }

    [Fact]
    public void DuplicateIntentAfterReloadIsIdempotent()
    {
        var id = Guid.NewGuid();
        var first = Exchange.Sell(ExchangeState.Fixture(), id, 10);
        var loaded = SaveCodec.Decode(SaveCodec.Encode(first.State));
        var replay = Exchange.Sell(loaded, id, 10);
        Assert.Equal(first.Receipt, replay.Receipt);
        Assert.Same(loaded, replay.State);
        Assert.Single(loaded.Receipts);
        Assert.False(Exchange.Sell(loaded, id, 11).Success);
    }

    [Fact]
    public void ConsumptionCreatesScarcityWithoutNegativeStock()
    {
        var before = ExchangeState.Fixture();
        var after = Exchange.Advance(before, 10);
        Assert.Equal(50, after.StationStock);
        Assert.Equal(10, after.Tick);
        Assert.True(Exchange.Quote(after) > Exchange.Quote(before));
        Assert.Equal(0, Exchange.Advance(after, 1000).StationStock);
        Assert.Throws<ArgumentOutOfRangeException>(() => Exchange.Advance(before, -1));
    }

    [Fact]
    public void ExtremeConsumptionDoesNotOverflow()
    {
        var before = ExchangeState.Fixture() with { StationStock = long.MaxValue, ConsumptionPerTick = long.MaxValue };
        Assert.Equal(0, Exchange.Advance(before, long.MaxValue).StationStock);
    }

    [Fact]
    public void UnknownSaveVersionIsRejected() =>
        Assert.Throws<InvalidDataException>(() => SaveCodec.Decode("{\"Version\":999}"));

    [Fact]
    public void InvalidStateCannotBeEncoded() =>
        Assert.Throws<InvalidDataException>(() => SaveCodec.Encode(ExchangeState.Fixture() with { PlayerCargo = -1 }));
}
