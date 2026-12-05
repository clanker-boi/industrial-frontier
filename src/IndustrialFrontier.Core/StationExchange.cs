using System.Text.Json.Serialization;

namespace IndustrialFrontier.Core;

/// <summary>
/// One player order against a station's physical port container (R01 groundwork, docs/releases/R01.md).
/// Side is the PLAYER's side, as in FrontierTrade: Sell moves goods OUT of the port container into the
/// station's stock and pays the project account; Buy moves goods from the station's stock INTO the port
/// container and charges the project account. Credits are SIMULATED project-ledger credits, never money.
/// LimitTotal is the player's price guard: the least a Sell may pay, the most a Buy may cost. PortKey and
/// ItemDefinitionId record which binding and item the host used; ExpectedBeforeUnits is the port quantity
/// the host observed when the player confirmed. One OrderId names exactly one order forever.
/// </summary>
public sealed record StationOrder(Guid OrderId, string StationId, TradeSide Side, long Units, decimal LimitTotal,
    string PortKey, string ItemDefinitionId, long ExpectedBeforeUnits);

/// <summary>
/// Durable witness of one station order. Applied: the host verified the exact native delta and the account
/// moved by Total. Uncertain: the native effect could not be verified, the account did not move and the
/// ledger is quarantined (ADR-008 rule). AfterUnits is null for Uncertain. Tick is the economy tick the
/// price was taken at; Revision is the ledger revision that published the receipt.
/// </summary>
public sealed record StationReceipt(StationOrder Order, FixtureOutcome Outcome, long BeforeUnits, long? AfterUnits,
    decimal Total, long Tick, long Revision);

public sealed record StationSettlement(FrontierState State, StationReceipt? Receipt, string? Error)
{
    [JsonIgnore] public bool Success => Error is null;
}

/// <summary>
/// Pure, engine-free ledger side of a physical station trade. Prices come from FrontierMarket's marginal
/// curve, so the bid/ask spread and split-order rules are the same as the simulated market. Unlike
/// FrontierMarket.Trade it never touches the simulated trader's Cargo or Location: the goods are the host's
/// observed port quantity, and presence at the station is a host fact. Nothing here performs I/O; the host
/// supplies the observed quantity before the effect and decides Applied versus Uncertain after it.
/// Not wired into the world ledger codec yet: schema v3 (R01 plan, phase E2) adds the journal.
/// </summary>
public static class StationExchange
{
    public const int MaxReceipts = 4_096;
    public const int MaxKeyLength = 256;

    /// <summary>Signed change of the port container: Sell takes goods out, Buy puts goods in.</summary>
    public static long PortDelta(StationOrder order) => order.Side == TradeSide.Buy ? order.Units : -order.Units;

    public static string? CheckOrder(StationOrder? order)
    {
        if (order is null) return "An order is required.";
        if (order.OrderId == Guid.Empty) return "An order ID is required.";
        if (string.IsNullOrEmpty(order.StationId)) return "A station is required.";
        if (!Enum.IsDefined(order.Side)) return "Side must be Buy or Sell.";
        if (order.Units is < 1 or > FrontierMarket.MaxUnitsPerTrade)
            return $"Units must be 1..{FrontierMarket.MaxUnitsPerTrade}.";
        if (order.LimitTotal <= 0m || order.LimitTotal > FrontierMarket.MaxCredits ||
            decimal.Round(order.LimitTotal, 2) != order.LimitTotal)
            return "Price limit must be positive whole cents.";
        if (!Key(order.PortKey)) return "A port key is required.";
        if (!Guid.TryParseExact(order.ItemDefinitionId, "D", out var item) || item == Guid.Empty)
            return "An item definition ID is required.";
        if (order.ExpectedBeforeUnits is < 0 or > FrontierMarket.MaxQuantity) return "Expected quantity is out of range.";
        return null;
    }

    /// <summary>Replay classification by order ID, whatever the recorded outcome was.</summary>
    public static (FixtureReplay Kind, StationReceipt? Receipt) Lookup(IReadOnlyList<StationReceipt>? receipts, StationOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        var previous = receipts?.FirstOrDefault(r => r.Order.OrderId == order.OrderId);
        if (previous is null) return (FixtureReplay.None, null);
        return previous.Order == order ? (FixtureReplay.Replay, previous) : (FixtureReplay.Conflict, previous);
    }

    /// <summary>
    /// The verified-success ledger state for an order whose live port quantity was observedBeforeUnits. The
    /// caller has already checked replay. Refuses a stale quantity, a crossed price limit, stock, capacity and
    /// credit limits, a full journal and an ID already used by a simulated trade. A refusal returns the
    /// original state.
    /// </summary>
    public static StationSettlement Settle(FrontierState state, IReadOnlyList<StationReceipt>? receipts,
        StationOrder order, long observedBeforeUnits, long nextRevision)
    {
        FrontierMarket.Validate(state);
        StationSettlement Reject(string error) => new(state, null, error);
        if (CheckOrder(order) is { } invalid) return Reject(invalid);
        if (Lookup(receipts, order).Kind != FixtureReplay.None) return Reject("Order ID already has a receipt.");
        if (state.Receipts.Any(r => r.Intent.CommandId == order.OrderId))
            return Reject("Order ID already belongs to a simulated trade.");
        if ((receipts?.Count ?? 0) >= MaxReceipts)
            return Reject("Station receipt journal is full; trading disabled rather than dropping replay protection.");
        if (nextRevision < 1 || (receipts is { Count: > 0 } && nextRevision <= receipts[^1].Revision))
            return Reject("Receipt revision must increase.");
        var station = state.Stations.FirstOrDefault(s => s.Id == order.StationId);
        if (station is null) return Reject("Unknown station.");
        if (observedBeforeUnits != order.ExpectedBeforeUnits) return Reject("Port quantity changed since it was observed.");
        var after = observedBeforeUnits + PortDelta(order);
        if (after < 0) return Reject("Port container has insufficient units.");
        if (after > FrontierMarket.MaxQuantity) return Reject("Port quantity limit exceeded.");

        var quote = FrontierMarket.Quote(state, order.StationId, order.Side, order.Units);
        if (!quote.Success) return Reject(quote.Error!);
        var buy = order.Side == TradeSide.Buy;
        if (buy && quote.Total > order.LimitTotal) return Reject("Price rose above your limit.");
        if (!buy && quote.Total < order.LimitTotal) return Reject("Price fell below your limit.");
        if (buy && quote.Total > state.Credits) return Reject("Project account has insufficient credits.");
        if (buy && quote.Total > FrontierMarket.MaxCredits - station.Credits) return Reject("Station credit capacity exceeded.");
        if (!buy && quote.Total > station.Credits) return Reject("Station has insufficient credits.");
        if (!buy && quote.Total > FrontierMarket.MaxCredits - state.Credits) return Reject("Project account credit capacity exceeded.");

        var updated = station with
        {
            Stock = buy ? station.Stock - order.Units : station.Stock + order.Units,
            Credits = buy ? station.Credits + quote.Total : station.Credits - quote.Total
        };
        var next = state with
        {
            Credits = buy ? state.Credits - quote.Total : state.Credits + quote.Total,
            Stations = state.Stations.Select(s => s.Id == station.Id ? updated : s).ToArray()
        };
        var receipt = new StationReceipt(order, FixtureOutcome.Applied, observedBeforeUnits, after, quote.Total, state.Tick, nextRevision);
        return new(next, receipt, null);
    }

    /// <summary>
    /// The receipt to publish when the native effect of a settled order cannot be verified: same order, total,
    /// tick and revision, no after quantity. The account and station do not move.
    /// </summary>
    public static StationReceipt Uncertain(StationReceipt settled)
    {
        ArgumentNullException.ThrowIfNull(settled);
        if (settled.Outcome != FixtureOutcome.Applied) throw new ArgumentException("Only a settled receipt can become Uncertain.", nameof(settled));
        return settled with { Outcome = FixtureOutcome.Uncertain, AfterUnits = null };
    }

    /// <summary>Structural journal check for a future codec. Null means no station activity yet.</summary>
    public static void Validate(IReadOnlyList<StationReceipt>? receipts, FrontierState state, long ledgerRevision)
    {
        FrontierMarket.Validate(state);
        if (receipts is null) return;
        if (receipts.Count is < 1 or > MaxReceipts) throw new InvalidDataException("Invalid station journal.");
        var ids = new HashSet<Guid>(state.Receipts.Select(r => r.Intent.CommandId));
        var lastRevision = 0L;
        foreach (var receipt in receipts)
        {
            if (receipt is null || CheckOrder(receipt.Order) is not null || !ids.Add(receipt.Order.OrderId) ||
                !state.Stations.Any(s => s.Id == receipt.Order.StationId) || !Enum.IsDefined(receipt.Outcome) ||
                receipt.BeforeUnits != receipt.Order.ExpectedBeforeUnits || receipt.Tick < 0 || receipt.Tick > state.Tick ||
                receipt.Revision <= lastRevision || receipt.Revision > ledgerRevision ||
                receipt.Total <= 0m || receipt.Total > FrontierMarket.MaxCredits || decimal.Round(receipt.Total, 2) != receipt.Total ||
                (receipt.Order.Side == TradeSide.Buy ? receipt.Total > receipt.Order.LimitTotal : receipt.Total < receipt.Order.LimitTotal))
                throw new InvalidDataException("Invalid station receipt.");
            var consistent = receipt.Outcome == FixtureOutcome.Applied
                ? receipt.AfterUnits == receipt.BeforeUnits + PortDelta(receipt.Order) &&
                  receipt.AfterUnits is >= 0 and <= FrontierMarket.MaxQuantity
                : receipt.AfterUnits is null;
            if (!consistent) throw new InvalidDataException("Invalid station receipt.");
            lastRevision = receipt.Revision;
        }
    }

    private static bool Key(string? value) => value is { Length: > 0 and <= MaxKeyLength } &&
        !value.Any(char.IsControl) && !value.Any(char.IsWhiteSpace);
}
