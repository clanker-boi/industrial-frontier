using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2.LedgerDriver;

/// <summary>
/// Deterministic SIMULATED commands against Core's model markets. Nothing here reads or writes
/// native inventories, credits or entities; a trade only advances the ledger revision.
/// </summary>
internal static class LedgerDriverScript
{
    // Receipt slots left free so every scripted trade still fits under FrontierMarket.MaxReceipts.
    public const int FillReceipts = FrontierMarket.MaxReceipts - LedgerDriverConfig.MaxSteps;

    // Consumption is zeroed so stock never drains and every scripted command is accepted.
    public static FrontierState Seed(Guid worldId, bool fill)
    {
        var state = fill ? Filled(worldId) : FrontierState.Fixture(worldId);
        return state with { Stations = state.Stations.Select(s => s with { ConsumptionPerTick = 0 }).ToArray() };
    }

    /// <summary>
    /// Near-max state for the payload-size probe: 32 stations with maximum-length identifiers and
    /// names, and FillReceipts wide synthetic receipts. Structurally valid, not an earned history.
    /// </summary>
    private static FrontierState Filled(Guid worldId)
    {
        var stations = Enumerable.Range(0, 32).Select(i => new FrontierStation(
            $"fill-station-{i:D2}".PadRight(40, 'x'), $"Fill Exchange {i:D2}".PadRight(80, '.'),
            500_000, 1_000_000, 1_000_000_000m, 500_000, 10m, 0.10m, 1)).ToArray();
        var receipts = Enumerable.Range(0, FillReceipts).Select(i => new FrontierReceipt(worldId,
            new(new($"{i + 1:x8}-f111-4000-8000-000000000000"), stations[i % stations.Length].Id,
                i % 2 == 0 ? TradeSide.Buy : TradeSide.Sell, FrontierMarket.MaxUnitsPerTrade),
            i, 999_999_999_999.99m)).ToArray();
        return new(worldId, 1_000_000_000, stations[0].Id, 0, 1_000_000, 1_000_000_000m, 0, stations, receipts);
    }

    /// <summary>Step n of a fixed advance / buy / travel / sell cycle, so cargo returns to zero.</summary>
    public static (string Command, LedgerCommandResult Result) Run(LedgerSessionState session, int step)
    {
        var state = session.Capture().Ledger?.State;
        if (state is null) return ("advance", session.Advance(1)); // refused with the mode's reason
        switch (step % 4)
        {
            case 0: return ("advance", session.Advance(1));
            case 1: return ("buy", session.Trade(new(Guid.NewGuid(), state.Location, TradeSide.Buy, 1)));
            case 2:
                var index = Array.FindIndex(state.Stations, s => s.Id == state.Location);
                return ("travel", session.Travel(state.Stations[(index + 1) % state.Stations.Length].Id));
            default: return ("sell", session.Trade(new(Guid.NewGuid(), state.Location, TradeSide.Sell, 1)));
        }
    }
}
