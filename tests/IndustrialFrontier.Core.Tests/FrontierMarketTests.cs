using System.Text.Json.Nodes;
using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.Core.Tests;

public sealed class FrontierMarketTests
{
    private static FrontierTrade Intent(TradeSide side, long units, string station = "quarry", Guid? id = null) =>
        new(id ?? Guid.NewGuid(), station, side, units);
    private static FrontierState Accepted(FrontierResult result)
    {
        Assert.Null(result.Error);
        FrontierMarket.Validate(result.State);
        return result.State;
    }
    private static void Rejected(FrontierState state, FrontierResult result)
    {
        Assert.False(result.Success);
        Assert.NotNull(result.Error);
        Assert.Null(result.Receipt);
        Assert.Same(state, result.State);
    }
    private static decimal Money(FrontierState state) => state.Credits + state.Stations.Sum(s => s.Credits);
    private static long Materials(FrontierState state) => state.Cargo + state.Consumed + state.Stations.Sum(s => s.Stock);

    [Fact]
    public void BuyHaulSellIsProfitableAndConservesFiniteMoneyAndMaterials()
    {
        var before = FrontierState.Fixture();
        var buy = FrontierMarket.Trade(before, before.WorldId, Intent(TradeSide.Buy, 20));
        var carried = Accepted(buy);
        Assert.Equal(20, carried.Cargo);
        Assert.Equal(300, before.Stations[0].Stock);
        var arrival = Accepted(FrontierMarket.Travel(carried, "foundry"));
        Assert.Equal(4, arrival.Tick);
        Assert.Equal(24, arrival.Consumed);
        var after = Accepted(FrontierMarket.Trade(arrival, arrival.WorldId, Intent(TradeSide.Sell, 20, "foundry")));
        Assert.Equal(0, after.Cargo);
        Assert.True(after.Credits > before.Credits);
        Assert.Equal(Money(before), Money(after));
        Assert.Equal(Materials(before), Materials(after));
        Assert.Equal(2, after.Receipts.Length);
    }

    [Theory]
    [InlineData(1, 1)] [InlineData(40, 20)] [InlineData(100, 100)] [InlineData(300, 80)] [InlineData(900, 100)]
    public void SameMarketRoundTripNeverCreatesMoney(int stock, int units)
    {
        var before = FrontierState.Fixture() with { Credits = 1_000_000m };
        before = before with { Stations = [before.Stations[0] with { Stock = stock }, before.Stations[1]] };
        var bought = Accepted(FrontierMarket.Trade(before, before.WorldId, Intent(TradeSide.Buy, units)));
        var after = Accepted(FrontierMarket.Trade(bought, before.WorldId, Intent(TradeSide.Sell, units)));
        Assert.True(after.Credits < before.Credits);
        Assert.Equal(before.Stations[0].Stock, after.Stations[0].Stock);
        Assert.Equal(Money(before), Money(after));
    }

    [Fact]
    public void SplitAndBatchTradesUseTheSameMarginalPrices()
    {
        var before = FrontierState.Fixture();
        var batch = Accepted(FrontierMarket.Trade(before, before.WorldId, Intent(TradeSide.Buy, 20)));
        var split = before;
        for (var n = 0; n < 20; n++) split = Accepted(FrontierMarket.Trade(split, split.WorldId, Intent(TradeSide.Buy, 1)));
        Assert.Equal(batch.Credits, split.Credits);
        Assert.Equal(batch.Stations[0].Credits, split.Stations[0].Credits);
        var soldBatch = Accepted(FrontierMarket.Trade(batch, batch.WorldId, Intent(TradeSide.Sell, 20)));
        for (var n = 0; n < 20; n++) split = Accepted(FrontierMarket.Trade(split, split.WorldId, Intent(TradeSide.Sell, 1)));
        Assert.Equal(soldBatch.Credits, split.Credits);
    }

    [Theory]
    [InlineData(0)] [InlineData(-1)] [InlineData(10001)] [InlineData(long.MaxValue)]
    public void InvalidTradeQuantityIsAtomic(long units)
    {
        var state = FrontierState.Fixture();
        Rejected(state, FrontierMarket.Trade(state, state.WorldId, Intent(TradeSide.Buy, units)));
    }

    [Fact]
    public void RejectsWrongWorldRemoteTradeAndEmptyCommand()
    {
        var state = FrontierState.Fixture();
        Rejected(state, FrontierMarket.Trade(state, Guid.NewGuid(), Intent(TradeSide.Buy, 1)));
        Rejected(state, FrontierMarket.Trade(state, state.WorldId, Intent(TradeSide.Buy, 1, "foundry")));
        Rejected(state, FrontierMarket.Trade(state, state.WorldId, Intent(TradeSide.Buy, 1, id: Guid.Empty)));
        Rejected(state, FrontierMarket.Trade(state, state.WorldId, Intent((TradeSide)99, 1)));
    }

    [Fact]
    public void InsufficientStockFundsAndCapacityAreAtomic()
    {
        var state = FrontierState.Fixture();
        Rejected(state, FrontierMarket.Trade(state, state.WorldId, Intent(TradeSide.Buy, 301)));
        Rejected(state, FrontierMarket.Trade(state, state.WorldId, Intent(TradeSide.Buy, 101)));
        Rejected(state, FrontierMarket.Trade(state, state.WorldId, Intent(TradeSide.Sell, 1)));
        var poor = state with { Credits = 0 };
        Rejected(poor, FrontierMarket.Trade(poor, poor.WorldId, Intent(TradeSide.Buy, 1)));
        var full = state with { Cargo = 1, Stations = [state.Stations[0] with { Stock = 1000 }, state.Stations[1]] };
        Rejected(full, FrontierMarket.Trade(full, full.WorldId, Intent(TradeSide.Sell, 1)));
        var broke = state with { Cargo = 1, Stations = [state.Stations[0] with { Credits = 0 }, state.Stations[1]] };
        Rejected(broke, FrontierMarket.Trade(broke, broke.WorldId, Intent(TradeSide.Sell, 1)));
        var overflow = state with { Stations = [state.Stations[0] with { Credits = FrontierMarket.MaxCredits }, state.Stations[1]] };
        Rejected(overflow, FrontierMarket.Trade(overflow, overflow.WorldId, Intent(TradeSide.Buy, 1)));
    }

    [Fact]
    public void DuplicateReplaySurvivesReloadAndTravelWithoutReapplying()
    {
        var before = FrontierState.Fixture();
        var intent = Intent(TradeSide.Buy, 20);
        var paid = FrontierMarket.Trade(before, before.WorldId, intent);
        var away = Accepted(FrontierMarket.Travel(Accepted(paid), "foundry"));
        var loaded = FrontierSaveCodec.Decode(FrontierSaveCodec.Encode(away), before.WorldId);
        var replay = FrontierMarket.Trade(loaded, loaded.WorldId, intent);
        Assert.True(replay.Success);
        Assert.Same(loaded, replay.State);
        Assert.Equal(paid.Receipt, replay.Receipt);
        Rejected(loaded, FrontierMarket.Trade(loaded, loaded.WorldId, intent with { Units = 21 }));
        Rejected(loaded, FrontierMarket.Trade(loaded, loaded.WorldId, intent with { Side = TradeSide.Sell }));
        Rejected(loaded, FrontierMarket.Trade(loaded, loaded.WorldId, intent with { StationId = "foundry" }));
        Rejected(loaded, FrontierMarket.Trade(loaded, Guid.NewGuid(), intent));
    }

    [Fact]
    public void FiniteDemandRaisesPricesAndRecordsEveryConsumedUnit()
    {
        var before = FrontierState.Fixture();
        var after = Accepted(FrontierMarket.Advance(before, 5));
        Assert.True(FrontierMarket.Bid(after.Stations[1]) > FrontierMarket.Bid(before.Stations[1]));
        Assert.Equal(Money(before), Money(after));
        Assert.Equal(Materials(before), Materials(after));
        var empty = Accepted(FrontierMarket.Advance(after, long.MaxValue - after.Tick));
        Assert.All(empty.Stations, s => Assert.Equal(0, s.Stock));
        Assert.Equal(Materials(before), Materials(empty));
        Rejected(empty, FrontierMarket.Advance(empty, 1));
        Rejected(before, FrontierMarket.Advance(before, -1));
    }

    [Fact]
    public void TravelIsAtomicAndHasExplicitTimeCost()
    {
        var state = FrontierState.Fixture();
        Rejected(state, FrontierMarket.Travel(state, "nowhere"));
        Rejected(state, FrontierMarket.Travel(state, "quarry"));
        var end = state with { Tick = long.MaxValue };
        Rejected(end, FrontierMarket.Travel(end, "foundry"));
        Assert.Equal("foundry", Accepted(FrontierMarket.Travel(state, "foundry")).Location);
    }

    [Fact]
    public void RandomizedScenarioConservesMoneyAndExplicitMaterialSink()
    {
        var state = FrontierState.Fixture();
        var money = Money(state);
        var materials = Materials(state);
        var random = new Random(424242);
        for (var step = 0; step < 600; step++)
        {
            var previous = state;
            var result = random.Next(4) switch
            {
                0 => FrontierMarket.Trade(state, state.WorldId, Intent(TradeSide.Buy, random.Next(1, 30), state.Location)),
                1 => FrontierMarket.Trade(state, state.WorldId, Intent(TradeSide.Sell, random.Next(1, 30), state.Location)),
                2 => FrontierMarket.Travel(state, state.Location == "quarry" ? "foundry" : "quarry"),
                _ => FrontierMarket.Advance(state, random.Next(0, 10))
            };
            if (result.Success) state = Accepted(result); else Rejected(previous, result);
            if (step % 25 == 0) state = FrontierSaveCodec.Decode(FrontierSaveCodec.Encode(state), state.WorldId);
            Assert.Equal(money, Money(state));
            Assert.Equal(materials, Materials(state));
        }
    }

    [Fact]
    public void ReceiptCapacityNeverEvictsReplayProtection()
    {
        var state = FrontierState.Fixture();
        var receipts = Enumerable.Range(0, FrontierMarket.MaxReceipts)
            .Select(_ => new FrontierReceipt(state.WorldId, Intent(TradeSide.Buy, 1), 0, 4m)).ToArray();
        state = state with { Receipts = receipts };
        Rejected(state, FrontierMarket.Trade(state, state.WorldId, Intent(TradeSide.Buy, 1)));
        Assert.Same(state, FrontierMarket.Trade(state, state.WorldId, receipts[0].Intent).State);
    }

    [Fact]
    public void SaveIsWorldScopedAndDoesNotChangeOldR00Codec()
    {
        var state = FrontierState.Fixture();
        var text = FrontierSaveCodec.Encode(state);
        Assert.Equal(text, FrontierSaveCodec.Encode(FrontierSaveCodec.Decode(text, state.WorldId)));
        Assert.Throws<InvalidDataException>(() => FrontierSaveCodec.Decode(text, Guid.NewGuid()));
        Assert.Throws<InvalidDataException>(() => FrontierSaveCodec.Decode(SaveCodec.Encode(ExchangeState.Fixture()), state.WorldId));
        Assert.Equal(100, SaveCodec.Decode(SaveCodec.Encode(ExchangeState.Fixture())).PlayerCargo);
    }

    [Theory]
    [InlineData("Cargo")] [InlineData("Credits")] [InlineData("WorldId")] [InlineData("Receipts")]
    [InlineData("Stations")] [InlineData("Consumed")]
    public void MissingRequiredStateFieldsAreRejected(string property)
    {
        var state = FrontierState.Fixture();
        var json = JsonNode.Parse(FrontierSaveCodec.Encode(state))!;
        json["State"]!.AsObject().Remove(property);
        Assert.Throws<InvalidDataException>(() => FrontierSaveCodec.Decode(json.ToJsonString(), state.WorldId));
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("{\"Kind\":\"industrial-frontier-market-preview\",\"Version\":999}")]
    [InlineData("{\"Kind\":\"industrial-frontier-market-preview\",\"Version\":1,\"State\":null}")]
    public void CorruptOrFutureSavesAreRejected(string json) =>
        Assert.Throws<InvalidDataException>(() => FrontierSaveCodec.Decode(json, FrontierState.FixtureWorld));

    [Fact]
    public void DuplicateJsonFieldsAndUnknownEnumAreRejected()
    {
        var state = Accepted(FrontierMarket.Trade(FrontierState.Fixture(), FrontierState.FixtureWorld, Intent(TradeSide.Buy, 1)));
        var text = FrontierSaveCodec.Encode(state);
        Assert.Throws<InvalidDataException>(() => FrontierSaveCodec.Decode(text.Replace("\"Tick\": 0", "\"Tick\": 0, \"Tick\": 1"), state.WorldId));
        Assert.Throws<InvalidDataException>(() => FrontierSaveCodec.Decode(text.Replace("\"Buy\"", "\"Teleport\""), state.WorldId));
        Assert.Throws<InvalidDataException>(() => FrontierSaveCodec.Decode(text.Replace("\"Buy\"", "0"), state.WorldId));
    }
}
