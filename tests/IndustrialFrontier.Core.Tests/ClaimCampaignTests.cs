using System.Text.Json.Nodes;
using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.Core.Tests;

public sealed class ClaimCampaignTests
{
    private static ClaimState Act(ClaimState state, ClaimAction action, string target = "", long units = 0, Guid? id = null)
    {
        var before = ClaimSaveCodec.Encode(state);
        var result = ClaimCampaign.Execute(state, state.Market.WorldId, new(id ?? Guid.NewGuid(), action, target, units));
        Assert.True(result.Success, result.Error);
        Assert.Equal(before, ClaimSaveCodec.Encode(state));
        Assert.Equal(ClaimCampaign.TotalCredits, ClaimCampaign.Credits(result.State));
        Assert.Equal((decimal)ClaimCampaign.TotalMaterials, ClaimCampaign.Materials(result.State));
        return result.State;
    }
    private static ClaimState SurveyedWithSupplies()
    {
        var state = Act(ClaimState.Fixture(), ClaimAction.Buy, "quarry", 10);
        state = Act(state, ClaimAction.Travel, "ridge");
        return Act(state, ClaimAction.Survey, "ridge");
    }
    private static void Refused(ClaimState state, ClaimIntent intent, Guid? world = null)
    {
        var json = ClaimSaveCodec.Encode(state);
        var result = ClaimCampaign.Execute(state, world ?? state.Market.WorldId, intent);
        Assert.False(result.Success);
        Assert.Null(result.Receipt);
        Assert.Same(state, result.State);
        Assert.Equal(json, ClaimSaveCodec.Encode(result.State));
    }

    [Fact]
    public void RivalWarnsThenPaysOnceAndProgressesWithoutPlayerIntervention()
    {
        var state = Act(ClaimState.Fixture(), ClaimAction.Wait, units: 7);
        Assert.Null(state.Contest.RivalStarted);
        Assert.Equal(320m, state.RivalCredits);
        state = Act(state, ClaimAction.Wait, units: 1);
        Assert.Equal(8, state.Contest.RivalStarted);
        Assert.Equal(1, state.Contest.RivalProgress);
        Assert.Equal(120m, state.RivalCredits);
        Assert.Equal(200m, state.CharterCredits);
        Assert.Equal(0, state.RivalSupplies);
        state = Act(state, ClaimAction.Wait, units: 5);
        Assert.Equal(ClaimOwner.Rival, state.Contest.Owner);
        Assert.Equal(6, state.Contest.RivalProgress);
        state = Act(state, ClaimAction.Wait, units: 1000);
        Assert.Equal(120m, state.RivalCredits);
        Assert.Equal(10, state.ConstructionUnits);
        Assert.Equal(6, state.Contest.RivalProgress);
        Assert.False(state.RidgeSurveyed);
    }

    [Fact]
    public void BankruptRivalCannotCreateAFreeClaim()
    {
        var state = ClaimState.Fixture();
        state = state with { RivalCredits = 0, Market = state.Market with { Credits = state.Market.Credits + 320m } };
        state = Act(state, ClaimAction.Wait, units: 100);
        Assert.Null(state.Contest.RivalStarted);
        Assert.Equal(ClaimOwner.None, state.Contest.Owner);
        Assert.Equal(10, state.RivalSupplies);
        Assert.Equal(0m, state.CharterCredits);
    }

    [Fact]
    public void LargeAndSingleTickAdvancesHaveTheSameConsequences()
    {
        var batch = Act(ClaimState.Fixture(), ClaimAction.Wait, units: 25);
        var single = ClaimState.Fixture();
        for (var i = 0; i < 25; i++) single = Act(single, ClaimAction.Wait, units: 1);
        Assert.Equal(batch.Contest, single.Contest);
        Assert.Equal(batch.RivalCredits, single.RivalCredits);
        Assert.Equal(batch.CharterCredits, single.CharterCredits);
        Assert.Equal(FrontierSaveCodec.Encode(batch.Market), FrontierSaveCodec.Encode(single.Market));
    }

    [Fact]
    public void EarlyClaimMineHaulSellIsACompleteFiniteCampaignLoop()
    {
        var state = SurveyedWithSupplies();
        Assert.Equal(4, state.Market.Tick);
        state = Act(state, ClaimAction.Claim, "ridge");
        Assert.Equal(0, state.Market.Cargo);
        state = Act(state, ClaimAction.Wait, units: 5);
        Assert.Equal(ClaimOwner.Player, state.Contest.Owner);
        Assert.Equal(10, state.Market.Tick);
        Assert.Equal(400m, state.CharterCredits); // Both actors paid; rival's losing investment stays spent.
        Assert.Equal(20, state.ConstructionUnits);
        state = Act(state, ClaimAction.Mine, "ridge", 20);
        Assert.Equal(220, state.RidgeRemaining);
        state = Act(state, ClaimAction.Travel, "foundry");
        state = Act(state, ClaimAction.Sell, "foundry", 20);
        Assert.Equal(0, state.Market.Cargo);
        Assert.True(state.Market.Credits > 1000m);
        Assert.Equal(2, state.Market.Receipts.Length);
    }

    [Theory]
    [InlineData(3, ClaimOwner.Player, 6)]
    [InlineData(4, ClaimOwner.Rival, 5)]
    public void RaceOrderingIsDeterministicAndLosingBeaconsAreNotRefunded(int delay, ClaimOwner winner, int playerProgress)
    {
        var state = Act(SurveyedWithSupplies(), ClaimAction.Wait, units: delay);
        state = Act(state, ClaimAction.Claim, "ridge");
        state = Act(state, ClaimAction.Wait, units: 6);
        Assert.Equal(winner, state.Contest.Owner);
        Assert.Equal(playerProgress, state.Contest.PlayerProgress);
        Assert.Equal(400m, state.CharterCredits);
        Assert.Equal(20, state.ConstructionUnits);
        Refused(state, new(Guid.NewGuid(), ClaimAction.Claim, "ridge", 0));
    }

    [Fact]
    public void RivalVictoryAllowsPaidAccessWithoutChangingOwnershipOrResettingTheRival()
    {
        var state = Act(ClaimState.Fixture(), ClaimAction.Wait, units: 13);
        state = Act(state, ClaimAction.Travel, "ridge");
        state = Act(state, ClaimAction.Survey, "ridge");
        Refused(state, new(Guid.NewGuid(), ClaimAction.Mine, "ridge", 20));
        var purchase = Guid.NewGuid();
        state = Act(state, ClaimAction.Access, "ridge", id: purchase);
        Assert.Equal(270m, state.RivalCredits);
        Assert.Equal(850m, state.Market.Credits);
        Assert.Equal(ClaimOwner.Rival, state.Contest.Owner);
        var saved = ClaimSaveCodec.Decode(ClaimSaveCodec.Encode(state), state.Market.WorldId);
        var replay = ClaimCampaign.Execute(saved, saved.Market.WorldId, new(purchase, ClaimAction.Access, "ridge", 0));
        Assert.Same(saved, replay.State);
        state = Act(replay.State, ClaimAction.Mine, "ridge", 20);
        Assert.Equal(20, state.Market.Cargo);
        Refused(state, new(Guid.NewGuid(), ClaimAction.Access, "ridge", 0));
    }

    [Fact]
    public void SafeDepositRemainsUsableWhenRivalWinsAndEventuallyExhausts()
    {
        var state = Act(ClaimState.Fixture(), ClaimAction.Wait, units: 13);
        state = Act(state, ClaimAction.Travel, "safe");
        state = Act(state, ClaimAction.Mine, "safe", 80);
        Assert.Equal(30, state.Market.Tick); // 13 + 1 travel + 16 mining
        Assert.Equal(0, state.SafeRemaining);
        Assert.False(state.RidgeSurveyed);
        Assert.Equal(ClaimOwner.Rival, state.Contest.Owner);
        Refused(state, new(Guid.NewGuid(), ClaimAction.Mine, "safe", 1));
        Assert.Equal(ClaimSaveCodec.Encode(state), ClaimSaveCodec.Encode(ClaimSaveCodec.Decode(ClaimSaveCodec.Encode(state), state.Market.WorldId)));
    }

    [Fact]
    public void CargoAndMarketLocationsCannotBeBypassed()
    {
        var state = Act(ClaimState.Fixture(), ClaimAction.Buy, "quarry", 100);
        state = Act(state, ClaimAction.Travel, "safe");
        Refused(state, new(Guid.NewGuid(), ClaimAction.Mine, "safe", 1));
        Refused(state, new(Guid.NewGuid(), ClaimAction.Sell, "quarry", 1));
        Assert.Equal(80, state.SafeRemaining);
    }

    [Theory]
    [InlineData(ClaimAction.Mine, "safe", 0)]
    [InlineData(ClaimAction.Mine, "safe", -1)]
    [InlineData(ClaimAction.Mine, "safe", 101)]
    [InlineData(ClaimAction.Wait, "", 0)]
    [InlineData(ClaimAction.Wait, "", 4097)]
    [InlineData(ClaimAction.Wait, "ridge", 1)]
    [InlineData(ClaimAction.Travel, "unknown", 0)]
    [InlineData(ClaimAction.Travel, "safe", 1)]
    [InlineData(ClaimAction.Travel, "quarry", 0)]
    [InlineData(ClaimAction.Survey, "ridge", 0)]
    [InlineData(ClaimAction.Claim, "ridge", 0)]
    [InlineData(ClaimAction.Access, "ridge", 0)]
    [InlineData(ClaimAction.Sell, "quarry", 1)]
    [InlineData((ClaimAction)999, "", 0)]
    public void InvalidOrUnavailableCommandsDoNotAdvanceTimeOrPartiallySpend(ClaimAction action, string target, long units) =>
        Refused(ClaimState.Fixture(), new(Guid.NewGuid(), action, target, units));

    [Fact]
    public void ClaimRequiresBothFiniteMoneyAndMaterial()
    {
        var empty = Act(ClaimState.Fixture(), ClaimAction.Travel, "ridge");
        empty = Act(empty, ClaimAction.Survey, "ridge");
        Refused(empty, new(Guid.NewGuid(), ClaimAction.Claim, "ridge", 0));
        var poor = SurveyedWithSupplies();
        poor = poor with { Market = poor.Market with { Credits = 0,
            Stations = poor.Market.Stations.Select((s, i) => i == 0 ? s with { Credits = s.Credits + poor.Market.Credits } : s).ToArray() } };
        Refused(poor, new(Guid.NewGuid(), ClaimAction.Claim, "ridge", 0));
    }

    [Fact]
    public void ReplayIsWorldAndFullIntentBoundAndDoesNotAdvanceRivalAgain()
    {
        var id = Guid.NewGuid();
        var state = Act(ClaimState.Fixture(), ClaimAction.Wait, units: 8, id: id);
        var replay = ClaimCampaign.Execute(state, state.Market.WorldId, new(id, ClaimAction.Wait, "", 8));
        Assert.True(replay.Success);
        Assert.Same(state, replay.State);
        Assert.Single(state.Commands);
        Refused(state, new(id, ClaimAction.Wait, "", 9));
        Refused(state, new(id, ClaimAction.Wait, "", 8), Guid.NewGuid());
        Refused(state, new(Guid.Empty, ClaimAction.Wait, "", 1));
    }

    [Fact]
    public void InvalidSavesCannotBecomeNewWorldsOrDropNestedFields()
    {
        var state = Act(ClaimState.Fixture(), ClaimAction.Wait, units: 13);
        var valid = ClaimSaveCodec.Encode(state);
        Assert.Throws<InvalidDataException>(() => ClaimSaveCodec.Decode(valid, Guid.NewGuid()));
        foreach (var edit in new Action<JsonObject>[]
        {
            root => root["Version"] = 999,
            root => root["Kind"] = "another-format",
            root => root["State"]!.AsObject().Remove("SafeRemaining"),
            root => root["State"]!["Contest"]!.AsObject().Remove("RivalProgress"),
            root => root["State"]!["RivalCredits"] = 999m,
            root => root["State"]!["RivalId"] = "another-rival",
            root => root["State"]!["SafeRemaining"] = 81,
            root => root["State"]!["Location"] = 0,
            root => root["State"]!["Contest"]!["Owner"] = "Pirates",
            root => root["State"]!["Commands"] = new JsonArray(),
            root => root["Unexpected"] = true
        })
        {
            var node = JsonNode.Parse(valid)!.AsObject(); edit(node);
            Assert.Throws<InvalidDataException>(() => ClaimSaveCodec.Decode(node.ToJsonString(), state.Market.WorldId));
        }
        Assert.Throws<InvalidDataException>(() => ClaimSaveCodec.Decode(valid.Replace("\"Version\": 1", "\"Version\": 1, \"Version\": 1", StringComparison.Ordinal), state.Market.WorldId));
        Assert.Throws<InvalidDataException>(() => ClaimSaveCodec.Decode("{}", state.Market.WorldId));
        Assert.Throws<InvalidDataException>(() => ClaimSaveCodec.Decode(new string(' ', ClaimSaveCodec.MaxCharacters + 1), state.Market.WorldId));
    }

    [Fact]
    public void SeededMixedCampaignKeepsConservationAndReplayThroughReloads()
    {
        var random = new Random(260202);
        var state = ClaimState.Fixture();
        for (var index = 0; index < 500; index++)
        {
            var action = (ClaimAction)random.Next(8);
            var target = action switch
            {
                ClaimAction.Travel => ClaimCampaign.PlaceId((ClaimPlace)random.Next(4)),
                ClaimAction.Wait => "",
                ClaimAction.Survey or ClaimAction.Claim or ClaimAction.Access => "ridge",
                _ => ClaimCampaign.PlaceId(state.Location)
            };
            var units = action is ClaimAction.Wait or ClaimAction.Mine or ClaimAction.Buy or ClaimAction.Sell ? random.Next(1, 25) : 0;
            var intent = new ClaimIntent(Guid.NewGuid(), action, target, units);
            var before = ClaimSaveCodec.Encode(state);
            var result = ClaimCampaign.Execute(state, state.Market.WorldId, intent);
            Assert.Equal(before, ClaimSaveCodec.Encode(state));
            state = result.State;
            if (result.Success) Assert.Same(state, ClaimCampaign.Execute(state, state.Market.WorldId, intent).State);
            Assert.Equal(ClaimCampaign.TotalCredits, ClaimCampaign.Credits(state));
            Assert.Equal((decimal)ClaimCampaign.TotalMaterials, ClaimCampaign.Materials(state));
            if (index % 13 == 0) state = ClaimSaveCodec.Decode(ClaimSaveCodec.Encode(state), state.Market.WorldId);
        }
    }
}
