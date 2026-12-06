using System.Text.Json.Serialization;

namespace IndustrialFrontier.Core;

public enum TradeSide { Buy, Sell }

public sealed record FrontierStation(
    string Id, string Name, long Stock, long Capacity, decimal Credits,
    long TargetStock, decimal BasePrice, decimal Spread, long ConsumptionPerTick);

public sealed record FrontierTrade(Guid CommandId, string StationId, TradeSide Side, long Units);
public sealed record FrontierReceipt(Guid WorldId, FrontierTrade Intent, long Tick, decimal Total);

/// <summary>One commodity, one trader and finite markets. All cargo here is SIMULATED.</summary>
public sealed record FrontierState(
    Guid WorldId, long Tick, string Location, long Cargo, long CargoCapacity,
    decimal Credits, long Consumed, FrontierStation[] Stations, FrontierReceipt[] Receipts)
{
    public static readonly Guid FixtureWorld = new("eb9e495e-e96d-419f-a39f-eaf20350d62d");
    public static FrontierState Fixture(Guid? worldId = null) => new(
        worldId ?? FixtureWorld, 0, "quarry", 0, 100, 1_000m, 0,
        [new("quarry", "Quarry Exchange", 300, 1_000, 10_000m, 100, 10m, 0.10m, 1),
         new("foundry", "Foundry Exchange", 40, 1_000, 10_000m, 100, 10m, 0.10m, 5)], []);
}

public sealed record FrontierResult(FrontierState State, FrontierReceipt? Receipt, string? Error)
{
    [JsonIgnore] public bool Success => Error is null;
}
public sealed record FrontierQuote(decimal Total, string? Error)
{
    [JsonIgnore] public bool Success => Error is null;
}

/// <summary>
/// Pure authoritative-domain transitions, not a physical transaction bridge. Marginal pricing
/// charges each inventory edge: buy at pre-withdrawal stock, sell at post-deposit stock. The
/// bid/ask spread therefore cannot be bypassed by splitting an immediate same-market round trip.
/// </summary>
public static class FrontierMarket
{
    public const long MaxQuantity = 1_000_000_000_000;
    public const decimal MaxCredits = 1_000_000_000_000m;
    public const int MaxUnitsPerTrade = 10_000;
    public const int MaxReceipts = 4_096;
    public const long TravelTicks = 4;

    public static void Validate(FrontierState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.WorldId == Guid.Empty || state.Tick < 0 || state.Consumed < 0 ||
            state.Cargo < 0 || state.CargoCapacity < 0 || state.CargoCapacity > MaxQuantity ||
            state.Cargo > state.CargoCapacity || !Money(state.Credits) ||
            state.Stations is null || state.Stations.Length is < 1 or > 32 ||
            state.Receipts is null || state.Receipts.Length > MaxReceipts)
            throw new InvalidDataException("Invalid frontier state.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var station in state.Stations)
        {
            if (station is null || !Identifier(station.Id) || !ids.Add(station.Id) ||
                string.IsNullOrWhiteSpace(station.Name) || station.Name.Length > 80 ||
                station.Capacity is < 1 or > MaxQuantity || station.Stock < 0 || station.Stock > station.Capacity ||
                !Money(station.Credits) || station.TargetStock < 1 || station.TargetStock > station.Capacity ||
                station.BasePrice is < 1m or > 1_000_000m || station.Spread is < 0.01m or > 0.25m ||
                station.ConsumptionPerTick < 0 || station.ConsumptionPerTick > MaxQuantity)
                throw new InvalidDataException("Invalid frontier station.");
        }
        if (state.Location is null || !ids.Contains(state.Location))
            throw new InvalidDataException("Invalid trader location.");
        var commands = new HashSet<Guid>();
        foreach (var receipt in state.Receipts)
        {
            if (receipt is null || receipt.Intent is null || receipt.WorldId != state.WorldId ||
                receipt.Intent.CommandId == Guid.Empty || !commands.Add(receipt.Intent.CommandId) ||
                receipt.Intent.StationId is null || !ids.Contains(receipt.Intent.StationId) ||
                !Enum.IsDefined(receipt.Intent.Side) || receipt.Intent.Units is < 1 or > MaxUnitsPerTrade ||
                receipt.Tick < 0 || receipt.Tick > state.Tick || receipt.Total <= 0m || !Money(receipt.Total))
                throw new InvalidDataException("Invalid frontier receipt.");
        }
    }

    private static bool Identifier(string? value) => value is { Length: > 0 and <= 40 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    private static bool Money(decimal value) => value >= 0m && value <= MaxCredits && decimal.Round(value, 2) == value;

    public static decimal Bid(FrontierStation station) => Price(station, checked(station.Stock + 1), false);
    public static decimal Ask(FrontierStation station) => Price(station, station.Stock, true);

    // Internal so read models (MarketBoard) price one inventory edge without allocating station copies.
    internal static decimal Price(FrontierStation station, long edgeStock, bool ask)
    {
        var mid = Math.Clamp(station.BasePrice * station.TargetStock / Math.Max(1L, edgeStock),
            station.BasePrice / 5m, station.BasePrice * 5m);
        var cents = mid * (ask ? 1m + station.Spread : 1m - station.Spread) * 100m;
        return (ask ? decimal.Ceiling(cents) : decimal.Floor(cents)) / 100m;
    }

    public static FrontierQuote Quote(FrontierState state, string stationId, TradeSide side, long units)
    {
        Validate(state);
        if (!Enum.IsDefined(side) || units is < 1 or > MaxUnitsPerTrade)
            return new(0, $"Trade quantity must be 1..{MaxUnitsPerTrade} and side must be Buy or Sell.");
        var station = state.Stations.FirstOrDefault(s => s.Id == stationId);
        if (station is null) return new(0, "Unknown station.");
        if (side == TradeSide.Buy && units > station.Stock) return new(0, "Station has insufficient stock.");
        if (side == TradeSide.Sell && units > station.Capacity - station.Stock)
            return new(0, "Station cargo is full.");
        decimal total = 0;
        for (long index = 0; index < units; index++)
            total += Price(station, side == TradeSide.Buy ? station.Stock - index : station.Stock + index + 1,
                side == TradeSide.Buy);
        return new(total, null);
    }

    public static FrontierResult Trade(FrontierState state, Guid expectedWorld, FrontierTrade intent)
    {
        Validate(state);
        ArgumentNullException.ThrowIfNull(intent);
        FrontierResult Reject(string error) => new(state, null, error);
        if (expectedWorld != state.WorldId) return Reject("Wrong world.");
        if (intent.CommandId == Guid.Empty) return Reject("A command ID is required.");
        var previous = state.Receipts.FirstOrDefault(r => r.Intent.CommandId == intent.CommandId);
        if (previous is not null)
            return previous.Intent == intent ? new(state, previous, null)
                : Reject("Command ID already belongs to a different intent.");
        if (state.Receipts.Length >= MaxReceipts)
            return Reject("Receipt journal is full; trading disabled rather than dropping replay protection.");
        if (intent.StationId != state.Location) return Reject("Travel to that station before trading.");
        var quote = Quote(state, intent.StationId, intent.Side, intent.Units);
        if (!quote.Success) return Reject(quote.Error!);
        var station = state.Stations.Single(s => s.Id == intent.StationId);
        if (intent.Side == TradeSide.Buy)
        {
            if (intent.Units > state.CargoCapacity - state.Cargo) return Reject("Player cargo is full.");
            if (quote.Total > state.Credits) return Reject("Player has insufficient credits.");
            if (quote.Total > MaxCredits - station.Credits) return Reject("Station credit capacity exceeded.");
        }
        else
        {
            if (intent.Units > state.Cargo) return Reject("Player has insufficient cargo.");
            if (quote.Total > station.Credits) return Reject("Station has insufficient credits.");
            if (quote.Total > MaxCredits - state.Credits) return Reject("Player credit capacity exceeded.");
        }
        var buy = intent.Side == TradeSide.Buy;
        var updated = station with
        {
            Stock = buy ? station.Stock - intent.Units : station.Stock + intent.Units,
            Credits = buy ? station.Credits + quote.Total : station.Credits - quote.Total
        };
        var receipt = new FrontierReceipt(state.WorldId, intent, state.Tick, quote.Total);
        var next = state with
        {
            Cargo = buy ? state.Cargo + intent.Units : state.Cargo - intent.Units,
            Credits = buy ? state.Credits - quote.Total : state.Credits + quote.Total,
            Stations = state.Stations.Select(s => s.Id == station.Id ? updated : s).ToArray(),
            Receipts = [.. state.Receipts, receipt]
        };
        return new(next, receipt, null);
    }

    public static FrontierResult Advance(FrontierState state, long ticks)
    {
        Validate(state);
        if (ticks < 0) return new(state, null, "Ticks must be nonnegative.");
        if (ticks > long.MaxValue - state.Tick) return new(state, null, "Tick capacity exceeded.");
        var stations = new FrontierStation[state.Stations.Length];
        long consumed = 0;
        for (var index = 0; index < stations.Length; index++)
        {
            var station = state.Stations[index];
            var rate = station.ConsumptionPerTick;
            var used = rate == 0 || ticks == 0 ? 0L
                : ticks > station.Stock / rate ? station.Stock : ticks * rate;
            consumed = checked(consumed + used);
            stations[index] = station with { Stock = station.Stock - used };
        }
        if (consumed > long.MaxValue - state.Consumed) return new(state, null, "Consumption ledger capacity exceeded.");
        return new(state with { Tick = state.Tick + ticks, Consumed = state.Consumed + consumed, Stations = stations }, null, null);
    }

    /// <summary>
    /// Moves the economy clock (Tick) forward WITHOUT consumption: the excess of a gap beyond the catch-up cap
    /// (EconomyClock.TicksSkipped, ADR-010 decision 7). Zero ticks returns the same state, so nothing publishes.
    /// </summary>
    public static FrontierResult SkipAhead(FrontierState state, long ticks)
    {
        Validate(state);
        if (ticks < 0) return new(state, null, "Ticks must be nonnegative.");
        if (ticks > long.MaxValue - state.Tick) return new(state, null, "Tick capacity exceeded.");
        return ticks == 0 ? new(state, null, null) : new(state with { Tick = state.Tick + ticks }, null, null);
    }

    public static FrontierResult Travel(FrontierState state, string destination)
    {
        Validate(state);
        if (!state.Stations.Any(s => s.Id == destination)) return new(state, null, "Unknown destination.");
        if (destination == state.Location) return new(state, null, "Already at that station.");
        var advanced = Advance(state, TravelTicks);
        return advanced.Success ? new(advanced.State with { Location = destination }, null, null) : advanced;
    }
}
