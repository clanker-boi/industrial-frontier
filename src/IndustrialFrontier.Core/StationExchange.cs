using System.Text.Json.Serialization;

namespace IndustrialFrontier.Core;

/// <summary>
/// One player order against a station's physical port container (R01 groundwork, docs/releases/R01.md).
/// Side is the PLAYER's side, as in FrontierTrade: Sell moves goods OUT of the port container into the
/// station's stock and pays the project account; Buy moves goods from the station's stock INTO the port
/// container and charges the project account. Credits are SIMULATED project-ledger credits, never money.
/// LimitTotal is the player's price guard: the least a Sell may pay, the most a Buy may cost. PortKey and
/// ItemDefinitionId record which binding and item the host used; ExpectedBeforeUnits is the port quantity
/// the host observed when the player confirmed. ExpectedRevision is the ledger revision the player saw: the
/// order applies only as the very next revision, so a stale or replayed order whose receipt has left the
/// journal ring is refused instead of applied twice (ADR-010). One OrderId names exactly one order forever.
/// The order carries no identity; the host stamps the account on the receipt.
/// </summary>
public sealed record StationOrder(Guid OrderId, string StationId, TradeSide Side, long Units, decimal LimitTotal,
    string PortKey, string ItemDefinitionId, long ExpectedBeforeUnits, long ExpectedRevision);

/// <summary>
/// Durable witness of one station order. Applied: the host verified the exact native delta and the account
/// moved by Total. Uncertain: the native effect could not be verified, the account did not move and the
/// ledger is quarantined (ADR-008 rule). AfterUnits is null for Uncertain. Tick is the economy tick the
/// price was taken at; Revision is the ledger revision that published the receipt, always
/// Order.ExpectedRevision + 1. AccountId is the project account the host charged or paid: "host" in single
/// player, and the attribution a multiplayer adapter fills in later without a schema bump (ADR-009).
/// </summary>
public sealed record StationReceipt(StationOrder Order, FixtureOutcome Outcome, long BeforeUnits, long? AfterUnits,
    decimal Total, long Tick, long Revision, string AccountId);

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
/// The journal is persisted in world-ledger schema v3 (WorldExchange.Receipts) as a ring of MaxReceipts.
///
/// Journal rule (R01 Q8, ADR-010). Append keeps the newest MaxReceipts receipts and drops the oldest. This is
/// safe because Settle applies an order only at ExpectedRevision + 1: the ledger revision rises with every
/// publish, so by the time a receipt has been pushed out of the ring its order is stale and is refused,
/// never applied a second time. While the ledger is quarantined an Uncertain receipt is never dropped.
/// </summary>
public static class StationExchange
{
    public const int MaxReceipts = 1_024;
    public const int MaxKeyLength = 256;
    /// <summary>The single-player project account (R01). Multiplayer attribution is ADR-009 work.</summary>
    public const string HostAccountId = "host";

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
        if (!IsKey(order.PortKey)) return "A port key is required.";
        if (!Guid.TryParseExact(order.ItemDefinitionId, "D", out var item) || item == Guid.Empty)
            return "An item definition ID is required.";
        if (order.ExpectedBeforeUnits is < 0 or > FrontierMarket.MaxQuantity) return "Expected quantity is out of range.";
        if (order.ExpectedRevision is < 0 or long.MaxValue) return "Expected revision is out of range.";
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
    /// caller has already checked replay. Refuses an order made against another revision (nextRevision must be
    /// ExpectedRevision + 1), a stale quantity, a crossed price limit, stock, capacity and credit limits and an
    /// ID already used by a simulated trade. A full journal does not refuse: Append drops the oldest receipt.
    /// A refusal returns the original state. accountId is the host-supplied account, "host" in single player.
    /// </summary>
    public static StationSettlement Settle(FrontierState state, IReadOnlyList<StationReceipt>? receipts,
        StationOrder order, long observedBeforeUnits, long nextRevision, string accountId = HostAccountId)
    {
        FrontierMarket.Validate(state);
        StationSettlement Reject(string error) => new(state, null, error);
        if (CheckOrder(order) is { } invalid) return Reject(invalid);
        if (Lookup(receipts, order).Kind != FixtureReplay.None) return Reject("Order ID already has a receipt.");
        if (state.Receipts.Any(r => r.Intent.CommandId == order.OrderId))
            return Reject("Order ID already belongs to a simulated trade.");
        if (!IsKey(accountId)) return Reject("An account is required.");
        if (nextRevision < 1 || (receipts is { Count: > 0 } && nextRevision <= receipts[^1].Revision))
            return Reject("Receipt revision must increase.");
        if (nextRevision != order.ExpectedRevision + 1) return Reject("The ledger changed since this order was made.");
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
        var receipt = new StationReceipt(order, FixtureOutcome.Applied, observedBeforeUnits, after, quote.Total, state.Tick,
            nextRevision, accountId);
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

    /// <summary>
    /// The journal after publishing receipt: the newest MaxReceipts, oldest dropped first, never empty.
    /// Refuses (returns the journal unchanged with an Error) a receipt that is not newer than the last one, a
    /// reused order ID, or, while the ledger is quarantined, dropping an Uncertain receipt: that receipt is the
    /// quarantine's witness and must stay until the quarantine is resolved.
    /// </summary>
    public static (StationReceipt[]? Journal, string? Error) Append(IReadOnlyList<StationReceipt>? receipts,
        StationReceipt receipt, WorldLedgerMode mode)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var current = receipts?.ToArray();
        if (receipts is { Count: > 0 } && receipt.Revision <= receipts[^1].Revision)
            return (current, "Receipt revision must increase.");
        if (receipts?.Any(r => r.Order.OrderId == receipt.Order.OrderId) == true)
            return (current, "Order ID already has a receipt.");
        var all = (receipts ?? []).Append(receipt).ToArray();
        var drop = Math.Max(0, all.Length - MaxReceipts);
        if (mode == WorldLedgerMode.Quarantined && all.Take(drop).Any(r => r.Outcome == FixtureOutcome.Uncertain))
            return (current, "An Uncertain receipt cannot leave the journal while the ledger is quarantined.");
        return (all[drop..], null);
    }

    /// <summary>Structural journal check used by the world-ledger codec. Null means no station activity yet.</summary>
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
                receipt.Revision != receipt.Order.ExpectedRevision + 1 || !IsKey(receipt.AccountId) ||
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

    internal static bool IsKey(string? value) => value is { Length: > 0 and <= MaxKeyLength } &&
        !value.Any(char.IsControl) && !value.Any(char.IsWhiteSpace);
}
