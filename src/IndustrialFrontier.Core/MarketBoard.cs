using System.Globalization;
using System.Text.Json.Serialization;

namespace IndustrialFrontier.Core;

/// <summary>Stock against the station's target, coarsest first. Thresholds are stock/target ratios.</summary>
public enum DemandLevel { Critical, Shortage, Balanced, Surplus, Glut }

/// <summary>
/// What a panel or terminal shows for one station. Bid is what the station pays for the next unit a player
/// sells; Ask is what the next unit bought costs. Either is null when that side cannot trade now (no stock,
/// no room, or not enough station credits for one unit). WantedUnits is the shortfall below target that the
/// station can still pay for at its marginal bids, capped at one trade's maximum.
/// </summary>
public sealed record StationView(string Id, string Name, long Stock, long Capacity, long TargetStock,
    decimal Credits, long ConsumptionPerTick, decimal? Bid, decimal? Ask, DemandLevel Demand, long WantedUnits);

public sealed record MarketBoardView(Guid WorldId, long Tick, decimal Credits, StationView[] Stations);

/// <summary>Estimate for buying Units at From, travelling TravelTicks, and selling them at To. Not a reservation.</summary>
public sealed record HaulEstimate(string From, string To, long Units, long TravelTicks, decimal BuyTotal, decimal SellTotal,
    string? Error)
{
    public decimal Profit => SellTotal - BuyTotal;
    [JsonIgnore] public bool Success => Error is null;
}

/// <summary>
/// Read models for R01's market view. Pure functions of one immutable FrontierState: compute them off the
/// game thread from the published snapshot and cache them by ledger revision. Nothing here changes state.
/// </summary>
public static class MarketBoard
{
    public static MarketBoardView View(FrontierState state)
    {
        FrontierMarket.Validate(state);
        return new(state.WorldId, state.Tick, state.Credits, state.Stations.Select(Station).ToArray());
    }

    public static StationView Station(FrontierStation station)
    {
        ArgumentNullException.ThrowIfNull(station);
        decimal? ask = station.Stock > 0 ? FrontierMarket.Ask(station) : null;
        decimal? bid = null;
        if (station.Stock < station.Capacity)
        {
            var next = FrontierMarket.Bid(station);
            if (next <= station.Credits) bid = next;
        }
        return new(station.Id, station.Name, station.Stock, station.Capacity, station.TargetStock, station.Credits,
            station.ConsumptionPerTick, bid, ask, Demand(station), Wanted(station));
    }

    public static DemandLevel Demand(FrontierStation station)
    {
        ArgumentNullException.ThrowIfNull(station);
        // Integer ratios; Stock and TargetStock are at most FrontierMarket.MaxQuantity, so x4 cannot overflow.
        long stock = station.Stock, target = station.TargetStock;
        if (stock * 4 <= target) return DemandLevel.Critical;
        if (stock * 4 <= target * 3) return DemandLevel.Shortage;
        if (stock * 4 < target * 5) return DemandLevel.Balanced;
        if (stock < target * 2) return DemandLevel.Surplus;
        return DemandLevel.Glut;
    }

    /// <summary>Units below target the station can afford at its marginal bids, at most one trade's maximum.</summary>
    public static long Wanted(FrontierStation station)
    {
        ArgumentNullException.ThrowIfNull(station);
        var shortfall = Math.Min(Math.Max(0L, station.TargetStock - station.Stock), station.Capacity - station.Stock);
        var limit = Math.Min(shortfall, FrontierMarket.MaxUnitsPerTrade);
        decimal spent = 0m;
        long units = 0;
        while (units < limit)
        {
            var price = FrontierMarket.Price(station, station.Stock + units + 1, false);
            if (spent + price > station.Credits) break;
            spent += price;
            units++;
        }
        return units;
    }

    /// <summary>
    /// Buy Units at From now, let TravelTicks of consumption pass, then sell them at To. Uses the real quotes on
    /// a hypothetical state, with both stations' budget checks (the source's credit headroom, the destination's
    /// credits for the full sale). Ignores the project account and cargo capacity, which are host or player facts.
    /// </summary>
    public static HaulEstimate Haul(FrontierState state, string from, string to, long units, long travelTicks)
    {
        FrontierMarket.Validate(state);
        HaulEstimate Fail(string error) => new(from, to, units, travelTicks, 0m, 0m, error);
        if (from == to) return Fail("Choose two different stations.");
        if (travelTicks < 0) return Fail("Travel ticks must be nonnegative.");
        var buy = FrontierMarket.Quote(state, from, TradeSide.Buy, units);
        if (!buy.Success) return Fail(buy.Error!);
        var source = state.Stations.Single(s => s.Id == from);
        if (buy.Total > FrontierMarket.MaxCredits - source.Credits) return Fail("Source station credit capacity exceeded.");
        if (!state.Stations.Any(s => s.Id == to)) return Fail("Unknown station.");
        var arrived = FrontierMarket.Advance(state, travelTicks);
        if (!arrived.Success) return Fail(arrived.Error!);
        var sell = FrontierMarket.Quote(arrived.State, to, TradeSide.Sell, units);
        if (!sell.Success) return Fail(sell.Error!);
        // The same budget check the sale itself applies: a route the destination cannot pay for is no route.
        var destination = arrived.State.Stations.Single(s => s.Id == to);
        if (sell.Total > destination.Credits) return Fail("Destination station has insufficient credits.");
        return new(from, to, units, travelTicks, buy.Total, sell.Total, null);
    }
}

/// <summary>
/// Stable, culture-invariant one-line receipts for the panel, the diagnostics view and bug reports. The
/// "cr" amounts are simulated project-ledger credits. The short ID is 8 hex digits of the order ID: for a
/// simulated trade its first 8; for a station order the first 8 of its nonce, because a station order ID
/// starts with 16 hex digits of its ExpectedRevision (StationExchange.NewOrderId), which are nearly all zero.
/// </summary>
public static class ReceiptText
{
    public static string Line(StationReceipt receipt, string stationName)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var order = receipt.Order;
        var verb = order.Side == TradeSide.Sell ? "SOLD" : "BOUGHT";
        var preposition = order.Side == TradeSide.Sell ? "to" : "from";
        var text = string.Create(CultureInfo.InvariantCulture,
            $"r{receipt.Revision} t{receipt.Tick} {verb} {order.Units} {preposition} {Name(stationName, order.StationId)} " +
            $"for {receipt.Total:0.00} cr ({receipt.Total / order.Units:0.00}/u) port {receipt.BeforeUnits}->");
        text += receipt.AfterUnits is { } after ? after.ToString(CultureInfo.InvariantCulture) : "?";
        text += $" [{order.OrderId.ToString("N")[16..24]}]";
        if (receipt.Outcome != FixtureOutcome.Uncertain) return text;
        // R01 N1e: an acknowledged witness stays in the ring as history once the ledger has resumed.
        return receipt.Resolution is { } resolution
            ? text + string.Create(CultureInfo.InvariantCulture, $" UNCERTAIN: not settled, acknowledged r{resolution.Revision}")
            : text + " UNCERTAIN: not settled, ledger quarantined";
    }

    public static string Line(FrontierReceipt receipt, string stationName)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var intent = receipt.Intent;
        var verb = intent.Side == TradeSide.Sell ? "SOLD" : "BOUGHT";
        var preposition = intent.Side == TradeSide.Sell ? "to" : "from";
        return string.Create(CultureInfo.InvariantCulture,
            $"t{receipt.Tick} {verb} {intent.Units} {preposition} {Name(stationName, intent.StationId)} " +
            $"for {receipt.Total:0.00} cr ({receipt.Total / intent.Units:0.00}/u) simulated [{Short(intent.CommandId)}]");
    }

    private static string Short(Guid id) => id.ToString("N")[..8];

    // Station names are free text; keep a receipt on one line whatever the name holds.
    private static string Name(string? name, string fallback)
    {
        if (string.IsNullOrWhiteSpace(name)) return fallback;
        return new string(name.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
    }
}
