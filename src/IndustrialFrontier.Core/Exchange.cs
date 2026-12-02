namespace IndustrialFrontier.Core;

public sealed record SaleReceipt(Guid CommandId, long Units, decimal UnitPrice)
{
    public decimal Total => Units * UnitPrice;
}

public sealed record ExchangeState(
    long Tick, long PlayerCargo, decimal PlayerCredits, long StationStock,
    decimal StationCredits, long ConsumptionPerTick, SaleReceipt[] Receipts)
{
    public static ExchangeState Fixture() => new(0, 100, 0m, 100, 10_000m, 5, []);
}

public sealed record SaleResult(ExchangeState State, SaleReceipt? Receipt, string? Error)
{
    public bool Success => Receipt is not null;
}

/// <summary>Single-commodity, headless reference mechanic. No physical inventory writes.</summary>
public static class Exchange
{
    public static decimal Quote(ExchangeState state) =>
        Math.Round(Math.Clamp(1000m / Math.Max(1L, state.StationStock), 2m, 50m), 2);

    public static SaleResult Sell(ExchangeState state, Guid commandId, long units)
    {
        if (commandId == Guid.Empty || units <= 0)
            return new(state, null, "A command ID and positive quantity are required.");
        var existing = Array.Find(state.Receipts, receipt => receipt.CommandId == commandId);
        if (existing is not null)
            return existing.Units == units
                ? new(state, existing, null)
                : new(state, null, "Command ID was already used for a different quantity.");
        if (units > state.PlayerCargo)
            return new(state, null, "Insufficient cargo.");

        var receipt = new SaleReceipt(commandId, units, Quote(state));
        if (receipt.Total > state.StationCredits)
            return new(state, null, "Station has insufficient credits.");
        if (units > long.MaxValue - state.StationStock ||
            receipt.Total > decimal.MaxValue - state.PlayerCredits)
            return new(state, null, "Receiving account capacity exceeded.");

        return new(state with
        {
            PlayerCargo = state.PlayerCargo - units,
            PlayerCredits = state.PlayerCredits + receipt.Total,
            StationStock = state.StationStock + units,
            StationCredits = state.StationCredits - receipt.Total,
            Receipts = [.. state.Receipts, receipt]
        }, receipt, null);
    }

    public static ExchangeState Advance(ExchangeState state, long ticks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ticks);
        var rate = state.ConsumptionPerTick;
        var consumed = rate == 0 || ticks == 0 ? 0L
            : ticks > state.StationStock / rate ? state.StationStock : ticks * rate;
        return state with { Tick = checked(state.Tick + ticks), StationStock = state.StationStock - consumed };
    }
}
