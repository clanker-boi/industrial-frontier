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
/// journal ring is refused instead of applied twice (ADR-010). One OrderId names exactly one order forever,
/// and it is BOUND to its revision: its first 16 hex digits are ExpectedRevision (StationExchange.NewOrderId),
/// so an ID cannot be resubmitted with a fresher revision, even after its receipt has left the ring.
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
/// Resolution (R01 N1e, ADR-010 amendment 3) is set only on an Uncertain receipt the host player has acknowledged
/// ("Acknowledge and resume"). It is omitted while null, so a receipt without one encodes exactly as before.
/// </summary>
public sealed record StationReceipt(StationOrder Order, FixtureOutcome Outcome, long BeforeUnits, long? AfterUnits,
    decimal Total, long Tick, long Revision, string AccountId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StationResolution? Resolution = null);

/// <summary>
/// The host player's acknowledgement of one Uncertain station receipt (R01 N1e, ADR-010 decision 5 and amendment 3).
/// It records that the player saw the witness and chose to resume. It refunds, replaces or compensates nothing, and the
/// receipt's Outcome stays Uncertain, so a replay of the order still reports Uncertain. Revision is the ledger revision
/// that published the acknowledgement (always after the receipt's own), Tick the economy tick at that revision, and
/// AccountId the host-stamped account that acknowledged: "host" in single player.
/// </summary>
public sealed record StationResolution(long Revision, long Tick, string AccountId);

/// <summary>
/// What StationExchange.Acknowledge decided. Resolved: the named receipt was the station's unresolved Uncertain witness
/// and now carries a resolution. AlreadyResolved: it already carried one (an idempotent retry; nothing changes).
/// NotQuarantined: the ledger is not quarantined, or this station has no unresolved Uncertain receipt. Invalid: a bad
/// argument, or the order does not name one of this station's unresolved Uncertain receipts. RevisionExhausted: the
/// ledger revision cannot rise.
/// </summary>
public enum StationAcknowledgement { Resolved, AlreadyResolved, NotQuarantined, Invalid, RevisionExhausted }

public sealed record StationAcknowledgeOutcome(StationAcknowledgement Kind, StationReceipt[]? Journal, StationReceipt? Receipt,
    string? Error);

/// <summary>
/// How the host must treat an incoming order BEFORE any port I/O (StationExchange.Admit). Replay and Conflict
/// are decided by the journal alone, whatever the current revision, so a retry after a lost response gets its
/// original receipt back. Only a New order may go on to the native read and Settle.
/// </summary>
public enum StationAdmissionKind { New, Replay, Conflict, Stale, BeyondJournal, Invalid }

public sealed record StationAdmission(StationAdmissionKind Kind, StationReceipt? Receipt, string? Error);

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
/// never applied a second time. Because an order ID is bound to its revision, an evicted ID cannot come back
/// with a fresher revision either. While the ledger is quarantined an Uncertain receipt is never dropped.
///
/// Admission order (ADR-010, R01 "Retries and replay"): the host authenticates the caller and binds the session
/// generation, then calls Admit with NO revision check and NO port I/O. Replay returns the stored receipt and
/// Conflict refuses; the current-revision check applies only to a New order. The generic ledger gate's
/// StaleRevision check must therefore not run before Admit for station orders.
/// </summary>
public static class StationExchange
{
    public const int MaxReceipts = 1_024;
    public const int MaxKeyLength = 256;
    /// <summary>The single-player project account (R01). Multiplayer attribution is ADR-009 work.</summary>
    public const string HostAccountId = "host";

    /// <summary>Signed change of the port container: Sell takes goods out, Buy puts goods in.</summary>
    public static long PortDelta(StationOrder order) => order.Side == TradeSide.Buy ? order.Units : -order.Units;

    /// <summary>
    /// The order ID for an order made against expectedRevision: 16 hex digits of the revision, then 16 of a
    /// host-supplied non-zero nonce. A client retry must resend the identical order; a client that re-reads
    /// the ledger mints a new ID, because the old one is bound to the old revision.
    /// </summary>
    public static Guid NewOrderId(long expectedRevision, ulong nonce)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(expectedRevision);
        if (expectedRevision == long.MaxValue) throw new ArgumentOutOfRangeException(nameof(expectedRevision));
        if (nonce == 0) throw new ArgumentOutOfRangeException(nameof(nonce), "The nonce must be non-zero.");
        return Guid.ParseExact(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{expectedRevision:x16}{nonce:x16}"), "N");
    }

    /// <summary>The revision an order ID is bound to, or null when the ID is not in the bound format.</summary>
    public static long? BoundRevision(Guid orderId)
    {
        var hex = orderId.ToString("N");
        var revision = long.Parse(hex.AsSpan(0, 16), System.Globalization.NumberStyles.AllowHexSpecifier,
            System.Globalization.CultureInfo.InvariantCulture);
        var nonce = ulong.Parse(hex.AsSpan(16, 16), System.Globalization.NumberStyles.AllowHexSpecifier,
            System.Globalization.CultureInfo.InvariantCulture);
        return revision < 0 || revision == long.MaxValue || nonce == 0 ? null : revision;
    }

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
        if (BoundRevision(order.OrderId) != order.ExpectedRevision) return "The order ID is not bound to its revision.";
        return null;
    }

    /// <summary>
    /// Classifies an order before any port I/O, after the host has authenticated the caller and bound the
    /// session generation. Replay or Conflict comes from the retained journal alone, so an identical retry
    /// after a lost response gets its original receipt at any later revision. A new order must be made
    /// against currentRevision: otherwise it is Stale, or BeyondJournal when it is older than every retained
    /// receipt of a full ring, so its receipt may have been dropped and it may already have applied. Neither
    /// is ever applied. Only New may continue to the native read and Settle.
    /// </summary>
    public static StationAdmission Admit(IReadOnlyList<StationReceipt>? receipts, StationOrder? order, long currentRevision)
    {
        if (CheckOrder(order) is { } invalid) return new(StationAdmissionKind.Invalid, null, invalid);
        var (kind, previous) = Lookup(receipts, order!);
        if (kind == FixtureReplay.Replay) return new(StationAdmissionKind.Replay, previous, null);
        if (kind == FixtureReplay.Conflict)
            return new(StationAdmissionKind.Conflict, previous, "Order ID already names a different order.");
        if (order!.ExpectedRevision == currentRevision) return new(StationAdmissionKind.New, null, null);
        if (receipts is { Count: >= MaxReceipts } && order.ExpectedRevision + 1 < receipts[0].Revision)
            return new(StationAdmissionKind.BeyondJournal, null,
                "This order is older than the receipt history, so it may already have applied. Check the account and receipts.");
        return new(StationAdmissionKind.Stale, null, "The ledger changed since this order was made.");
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
    /// reused order ID, or, while the ledger is quarantined, dropping an unresolved Uncertain receipt: that receipt is
    /// the quarantine's witness and must stay until the player acknowledges it (Acknowledge). A resolved one may leave.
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
        if (mode == WorldLedgerMode.Quarantined && all.Take(drop).Any(IsUnresolved))
            return (current, "An Uncertain receipt cannot leave the journal while the ledger is quarantined.");
        return (all[drop..], null);
    }

    /// <summary>An Uncertain receipt the host player has not acknowledged: a quarantine witness.</summary>
    public static bool IsUnresolved(StationReceipt receipt) =>
        receipt is { Outcome: FixtureOutcome.Uncertain, Resolution: null };

    /// <summary>
    /// "Acknowledge and resume" (R01 N1e, ADR-010 decision 5 and amendment 3), the ledger side. A station is quarantined
    /// when the ledger is Quarantined and the journal holds an unresolved Uncertain receipt of that station. orderId must
    /// name one of them: the witness the player saw. The result's Journal is the journal with that receipt carrying a
    /// StationResolution at currentRevision + 1. Nothing else changes: no refund, no stock or credit move, and the
    /// Outcome stays Uncertain. Decided in this order, from the journal alone:
    /// 1. Invalid arguments (empty station, order ID or account, negative tick).
    /// 2. The order names this station's Uncertain receipt that already carries a resolution: AlreadyResolved, with the
    ///    journal unchanged, whatever the mode or revision (idempotent).
    /// 3. The station is not quarantined: NotQuarantined.
    /// 4. The order does not name one of this station's unresolved Uncertain receipts: Invalid.
    /// 5. currentRevision is long.MaxValue: RevisionExhausted.
    /// The caller decides whether the ledger leaves quarantine (no other witness or recovery journal left).
    /// </summary>
    public static StationAcknowledgeOutcome Acknowledge(IReadOnlyList<StationReceipt>? receipts, string? stationId, Guid orderId,
        WorldLedgerMode mode, long currentRevision, long tick, string accountId = HostAccountId)
    {
        var current = receipts?.ToArray();
        StationAcknowledgeOutcome Outcome(StationAcknowledgement kind, StationReceipt? receipt = null, string? error = null) =>
            new(kind, current, receipt, error);
        if (string.IsNullOrEmpty(stationId)) return Outcome(StationAcknowledgement.Invalid, error: "A station is required.");
        if (orderId == Guid.Empty) return Outcome(StationAcknowledgement.Invalid, error: "An order ID is required.");
        if (!IsKey(accountId)) return Outcome(StationAcknowledgement.Invalid, error: "An account is required.");
        if (tick < 0) return Outcome(StationAcknowledgement.Invalid, error: "Tick is out of range.");
        var index = current is null ? -1 : Array.FindIndex(current, r => r.Order.OrderId == orderId);
        var target = index < 0 ? null : current![index];
        var ofStation = target is not null && string.Equals(target.Order.StationId, stationId, StringComparison.Ordinal);
        if (ofStation && target!.Outcome == FixtureOutcome.Uncertain && target.Resolution is not null)
            return Outcome(StationAcknowledgement.AlreadyResolved, target);
        var quarantined = mode == WorldLedgerMode.Quarantined && current is not null &&
            current.Any(r => IsUnresolved(r) && string.Equals(r.Order.StationId, stationId, StringComparison.Ordinal));
        if (!quarantined)
            return Outcome(StationAcknowledgement.NotQuarantined, error: "This station has no Uncertain trade to acknowledge.");
        if (!ofStation || !IsUnresolved(target!))
            return Outcome(StationAcknowledgement.Invalid, error: "The order is not an unacknowledged Uncertain trade of this station.");
        if (currentRevision is < 0 or long.MaxValue) return Outcome(StationAcknowledgement.RevisionExhausted);
        var next = currentRevision + 1;
        if (next <= current![^1].Revision) return Outcome(StationAcknowledgement.Invalid, error: "Receipt revision must increase.");
        var resolved = target! with { Resolution = new(next, tick, accountId) };
        var journal = current.ToArray();
        journal[index] = resolved;
        return new(StationAcknowledgement.Resolved, journal, resolved, null);
    }

    /// <summary>Structural journal check used by the world-ledger codec. Null means no station activity yet.</summary>
    public static void Validate(IReadOnlyList<StationReceipt>? receipts, FrontierState state, long ledgerRevision)
    {
        FrontierMarket.Validate(state);
        if (receipts is null) return;
        if (receipts.Count is < 1 or > MaxReceipts) throw new InvalidDataException("Invalid station journal.");
        var ids = new HashSet<Guid>(state.Receipts.Select(r => r.Intent.CommandId));
        var resolutions = new HashSet<long>();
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
            // R01 N1e: a resolution only on an Uncertain receipt, published after it at a revision of its own (one
            // acknowledgement per publish), at a tick between the receipt's and the ledger's, by a valid account.
            if (receipt.Resolution is { } resolution &&
                (receipt.Outcome != FixtureOutcome.Uncertain || resolution.Revision <= receipt.Revision ||
                 resolution.Revision > ledgerRevision || resolution.Tick < receipt.Tick || resolution.Tick > state.Tick ||
                 !IsKey(resolution.AccountId) || !resolutions.Add(resolution.Revision)))
                throw new InvalidDataException("Invalid station receipt resolution.");
            lastRevision = receipt.Revision;
        }
        // No retained receipt was published at a revision that published an acknowledgement.
        if (receipts.Any(r => resolutions.Contains(r.Revision)))
            throw new InvalidDataException("Invalid station receipt resolution.");
    }

    internal static bool IsKey(string? value) => value is { Length: > 0 and <= MaxKeyLength } &&
        !value.Any(char.IsControl) && !value.Any(char.IsWhiteSpace);
}
