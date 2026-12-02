using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace IndustrialFrontier.Core.Tests;

public sealed class SaveCodecValidationTests
{
    private const string HistoricalV1 = """
        {"Version":1,"State":{"Tick":0,"PlayerCargo":90,"PlayerCredits":100,
        "StationStock":110,"StationCredits":9900,"ConsumptionPerTick":5,
        "Receipts":[{"CommandId":"b52dce13-2a70-4c6a-90c0-4c71d9340300",
        "Units":10,"UnitPrice":10,"Total":100}]}}
        """;

    private static JsonObject FixtureSave() =>
        JsonNode.Parse(SaveCodec.Encode(ExchangeState.Fixture()))!.AsObject();

    [Theory]
    [InlineData("Tick")]
    [InlineData("PlayerCargo")]
    [InlineData("PlayerCredits")]
    [InlineData("StationStock")]
    [InlineData("StationCredits")]
    [InlineData("ConsumptionPerTick")]
    [InlineData("Receipts")]
    public void MissingStateMemberIsRejectedInsteadOfDefaulted(string member)
    {
        var save = FixtureSave();
        Assert.True(save["State"]!.AsObject().Remove(member));
        Assert.Throws<JsonException>(() => SaveCodec.Decode(save.ToJsonString()));
    }

    [Theory]
    [InlineData("Version")]
    [InlineData("State")]
    public void MissingEnvelopeMemberIsRejected(string member)
    {
        var save = FixtureSave();
        Assert.True(save.Remove(member));
        Assert.Throws<JsonException>(() => SaveCodec.Decode(save.ToJsonString()));
    }

    [Theory]
    [InlineData("CommandId")]
    [InlineData("Units")]
    [InlineData("UnitPrice")]
    public void MissingReceiptMemberIsRejected(string member)
    {
        var save = JsonNode.Parse(HistoricalV1)!.AsObject();
        Assert.True(save["State"]!["Receipts"]![0]!.AsObject().Remove(member));
        Assert.Throws<JsonException>(() => SaveCodec.Decode(save.ToJsonString()));
    }

    [Fact]
    public void CompleteVersionOneSaveWithExplicitZeroesRemainsValid()
    {
        const string json = """
            {"Version":1,"State":{"Tick":0,"PlayerCargo":0,"PlayerCredits":0,
            "StationStock":0,"StationCredits":0,"ConsumptionPerTick":0,"Receipts":[]}}
            """;
        var state = SaveCodec.Decode(json);
        Assert.Equal(0L, state.Tick);
        Assert.Equal(0L, state.PlayerCargo);
        Assert.Equal(0m, state.PlayerCredits);
        Assert.Equal(0L, state.StationStock);
        Assert.Equal(0m, state.StationCredits);
        Assert.Equal(0L, state.ConsumptionPerTick);
        Assert.Empty(state.Receipts);
        Assert.Equal(1, SaveCodec.SchemaVersion);
    }

    [Fact]
    public void HistoricalVersionOneReceiptSurvivesRoundTripAndReplay()
    {
        var state = SaveCodec.Decode(SaveCodec.Encode(SaveCodec.Decode(HistoricalV1)));
        var replay = Exchange.Sell(state, Guid.Parse("b52dce13-2a70-4c6a-90c0-4c71d9340300"), 10);
        Assert.True(replay.Success);
        Assert.Same(state, replay.State);
        Assert.Equal(100m, replay.Receipt!.Total);
        Assert.Equal(90L, replay.State.PlayerCargo);
        Assert.Equal(100m, replay.State.PlayerCredits);
        Assert.Single(replay.State.Receipts);
    }

    [Fact]
    public void DerivedReceiptTotalIsComputedNotTrustedFromJson()
    {
        var save = JsonNode.Parse(HistoricalV1)!.AsObject();
        save["State"]!["Receipts"]![0]!["Total"] = 999999m;
        var receipt = Assert.Single(SaveCodec.Decode(save.ToJsonString()).Receipts);
        Assert.Equal(100m, receipt.Total);
    }
}
