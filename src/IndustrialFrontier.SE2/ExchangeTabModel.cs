using System.Globalization;
using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

internal sealed record ExchangeTabInput(WorldLedger? Ledger, Guid SessionGeneration,
    IReadOnlyList<ExchangePortView> Ports, bool TradingEnabled, bool TradingAvailable, LedgerCommandRefusal Blocked)
{
    internal static readonly ExchangeTabInput Empty = new(null, Guid.Empty, [], false, false, LedgerCommandRefusal.NotReady);
}

internal sealed record ExchangeLimitChange(decimal Previous, decimal Current)
{
    public bool PriceChanged => Previous != Current;

    public string Text => FormattableString.Invariant(
        $"Previous limit {Previous:N2} cr · New limit {Current:N2} cr · Price {(PriceChanged ? "changed" : "unchanged")}");
}

internal enum ExchangeAcknowledgementStage { None, OfferReport, Confirm, Submitting }

internal sealed record ExchangeUncertainReceipt(Guid OrderId, string StationId, string Text);

/// <summary>Exchange workflow state. The panel owns it on the UI thread and the host owns all native effects.</summary>
/// <param name="milliseconds">A monotonic millisecond clock for the completion timeout (default Environment.TickCount64).</param>
internal sealed class ExchangeTabModel(Func<long>? milliseconds = null)
{
    /// <summary>
    /// How long a submitted order or acknowledgement may wait for its completion. A completion can be lost (for example a
    /// dropped server queue); after this the outcome is unknown and the panel asks for an explicit retry or a refresh.
    /// </summary>
    internal const long CompletionTimeoutMilliseconds = 30_000;

    /// <summary>
    /// When the facts replace the shown proposal with a worse limit (an economy tick, or the new proposal after a refused
    /// order), only a press that begins this long after the new one is shown accepts it, so a click already on its way,
    /// the second click of a double click or a held key cannot accept a price the player has not read.
    /// </summary>
    internal const long ConfirmRearmMilliseconds = 750;
    private decimal? shown;                    // the limit of the last confirmable proposal on screen (or submitted)
    private ExchangeLimitChange? worsened;     // from the limit the player last saw as acceptable to the current one
    private long rearmAt;
    private bool closed;                       // the panel closed while an order was still held

    private readonly Func<long> clock = milliseconds ?? (static () => Environment.TickCount64);
    private long submittedAt;
    private long acknowledgedAt;
    private ExchangeTabInput input = ExchangeTabInput.Empty;
    private MarketBoardView? market;
    private ExchangeConfirmation? pending;
    private bool outcomeUnknown;
    private (ExchangeConfirmation Confirmation, StationTradeResult Result)? stale;
    private ExchangeAcknowledgement? acknowledgement;
    private (string StationId, TradeSide Side) form = (string.Empty, TradeSide.Buy);
    private ulong formNonce;

    /// <summary>The quantity text of the order form. Empty after a completed order, so another click cannot repeat it.</summary>
    public string Quantity { get; private set; } = string.Empty;

    /// <summary>Rises when the model itself sets Quantity (Max, a preset, a reset); the screen then rewrites its text box.</summary>
    public int QuantityVersion { get; private set; }

    public TradeSide Side => pending?.Order.Side ?? form.Side;

    /// <summary>The station of the held order or of the form, for the screen's station list; empty when neither.</summary>
    public string StationId => pending?.Order.StationId ?? form.StationId;

    /// <summary>Old and new limit when the facts made the shown order worse, until the player acts; otherwise null.</summary>
    public string? PriceWarning => pending is null && worsened is { } change && Quote?.Confirmation?.Order is { } order
        ? FormattableString.Invariant(
            $"Price changed from {change.Previous:N2} cr to {change.Current:N2} cr. Press {Verb(order.Side)} again to accept it.")
        : null;

    public ExchangePanelView? Board { get; private set; }
    public ExchangeQuoteView? Quote { get; private set; }
    public ExchangeLimitChange? LimitChange { get; private set; }
    public string Status { get; private set; } = string.Empty;

    /// <summary>The reason code and raw facts of the last refused order, or null (none refused, or the last order was accepted).</summary>
    public PortRefusalDiagnostics? LastDiagnostics { get; private set; }
    public bool Waiting { get; private set; }
    public bool CanEdit => ReadOnlyReason is null && pending is null;
    public bool CanConfirm => ReadOnlyReason is null && !Waiting && (pending is not null || Quote?.Confirmation is not null);
    public IReadOnlyList<ExchangeUncertainReceipt> UncertainReceipts { get; private set; } = [];
    public ExchangeAcknowledgementStage AcknowledgementStage { get; private set; }
    public string AcknowledgementStatus { get; private set; } = string.Empty;
    public ExchangeUncertainReceipt? SelectedUncertainReceipt =>
        UncertainReceipts.FirstOrDefault(receipt => receipt.OrderId == acknowledgement?.OrderId);
    public bool CanAcknowledge => input is { TradingEnabled: true, TradingAvailable: true,
        Blocked: LedgerCommandRefusal.Quarantined, Ledger.Mode: WorldLedgerMode.Quarantined } &&
        input.SessionGeneration != Guid.Empty && !Waiting &&
        AcknowledgementStage != ExchangeAcknowledgementStage.Submitting && UncertainReceipts.Count > 0;

    public string? ReadOnlyReason => ExchangeRefusalMessages.ForLedger(input.Blocked) ?? (input.Ledger switch
    {
        null => "The Exchange is unavailable until the world ledger is loaded.",
        _ when !input.TradingEnabled => "Exchange trading is off in settings (Settings tab, Frontier Exchange). Prices and receipts are read-only.",
        _ when !input.TradingAvailable => "Trading unavailable. Prices and receipts are read-only.",
        _ => null
    });

    // The host reads no port while trading is off, unavailable or paused on an untested game build
    // (ExchangeHost.ReadsAllowed; the panel reports that pause as Blocked UntestedGameBuild): say so on the board instead
    // of "Port quantity unavailable", which reads like a broken port. The ledger's own Paused flag does not stop reads.
    private static string? PortsNotRead(ExchangeTabInput input) => input switch
    {
        { TradingEnabled: false } => "Port not read while trading is off",
        { TradingAvailable: false } => "Port not read while trading is unavailable",
        { Blocked: LedgerCommandRefusal.UntestedGameBuild } => "Port not read while trading is paused on this game version",
        _ => null
    };

    public void Apply(ExchangeTabInput updated)
    {
        if (updated == input) return;
        if (input.SessionGeneration != updated.SessionGeneration ||
            input.Ledger?.WorldBindingId != updated.Ledger?.WorldBindingId)
        {
            pending = null;
            outcomeUnknown = false;
            Waiting = false;
            Reset();
            Status = string.Empty;
            ResetAcknowledgement();
            AcknowledgementStatus = string.Empty;
        }
        if (!ReferenceEquals(input.Ledger?.State, updated.Ledger?.State))
            market = updated.Ledger is { } next ? MarketBoard.View(next.State) : null;
        input = updated;
        Board = updated.Ledger is { } ledger && market is not null
            ? ExchangePanelView.Format(ledger, updated.Ports, market, PortsNotRead(updated)) : null;
        if (updated.Ledger is { Mode: WorldLedgerMode.Quarantined, Exchange.Receipts: { } journal })
        {
            var stations = Board?.Rows.ToDictionary(row => row.Station.Id, row => row.Station.Name, StringComparer.Ordinal);
            UncertainReceipts = journal.Where(receipt => receipt.Outcome == FixtureOutcome.Uncertain && receipt.Resolution is null)
                .Reverse().Select(receipt => new ExchangeUncertainReceipt(receipt.Order.OrderId, receipt.Order.StationId,
                    ReceiptText.Line(receipt, stations?.GetValueOrDefault(receipt.Order.StationId) ?? receipt.Order.StationId)))
                .ToArray();
        }
        else UncertainReceipts = [];

        // The live preview: a proposal follows the facts. A submitted or unresolved order is held exactly as it was.
        if (pending is null) Requote();

        if (AcknowledgementStage is ExchangeAcknowledgementStage.OfferReport or ExchangeAcknowledgementStage.Confirm &&
            (!CanAcknowledge || acknowledgement?.ExpectedRevision != updated.Ledger?.Revision || SelectedUncertainReceipt is null))
        {
            ResetAcknowledgement();
            AcknowledgementStatus = "The Exchange changed. Review the current receipt before acknowledging it.";
        }
    }

    /// <summary>
    /// The panel closed: forget the order form. A held order is left alone, and its form is forgotten when it completes
    /// with no panel open.
    /// </summary>
    public void Close()
    {
        if (pending is not null)
        {
            closed = true;
            return;
        }
        Reset();
        Status = string.Empty;
    }

    /// <summary>A panel screen attached.</summary>
    public void Open() => closed = false;

    private void Reset()
    {
        ClearOrder();
        form = (string.Empty, TradeSide.Buy);
    }

    // The player chose something (or confirmed): whatever is shown next is theirs, not a change under their hand.
    private void Acknowledged()
    {
        shown = null;
        worsened = null;
        rearmAt = 0;
    }

    private void ClearOrder()
    {
        Acknowledged();
        stale = null;
        Quote = null;
        LimitChange = null;
        SetQuantityText(string.Empty);
    }

    private void SetQuantityText(string text)
    {
        Quantity = text;
        QuantityVersion++;
    }

    /// <summary>The order form changed: preview it now. The same form again keeps what is shown.</summary>
    public void Preview(string stationId, TradeSide side, string? quantity, ulong nonce)
    {
        if (!CanEdit) return;
        quantity ??= string.Empty;
        if ((stationId, side) == form && quantity == Quantity && (Quote is not null || stale is not null)) return;
        if ((stationId, side) != form || quantity != Quantity)
        {
            stale = null;
            Acknowledged();
        }
        form = (stationId, side);
        Quantity = quantity;
        formNonce = nonce;
        LimitChange = null;
        Status = string.Empty;
        Requote();
    }

    /// <summary>A quantity preset.</summary>
    public void Choose(string stationId, TradeSide side, long units, ulong nonce)
    {
        if (!CanEdit) return;
        SetQuantityText(units.ToString(CultureInfo.InvariantCulture));
        form = (stationId, side);
        formNonce = nonce;
        stale = null;
        Acknowledged();
        LimitChange = null;
        Status = string.Empty;
        Requote();
    }

    /// <summary>
    /// Max: the largest quantity the preview would accept now (stock, credits, station room and port room). Every one of
    /// those only tightens as the quantity grows, so a binary search finds it. When not even one unit can trade, choose
    /// one, so the preview says why.
    /// </summary>
    public void ChooseMax(string stationId, TradeSide side, ulong nonce)
    {
        if (!CanEdit || input.Ledger is not { } ledger) return;
        var port = PortFor(stationId);
        long best = 0, over = FrontierMarket.MaxUnitsPerTrade + 1L;
        while (over - best > 1)
        {
            var middle = best + (over - best) / 2;
            if (ExchangePanelView.Preview(ledger, stationId, side, middle, port, input.SessionGeneration, nonce,
                    input.Blocked).Confirmation is null) over = middle;
            else best = middle;
        }
        Choose(stationId, side, Math.Max(1, best), nonce);
    }

    // Recompute the proposal from the form and the current facts. Runs when either changes, never per frame.
    private void Requote()
    {
        Recompute();
        // No confirmable proposal (facts awaited, port too far): the last one shown stays the comparison.
        if (Quote?.Confirmation?.Order is not { } order) return;
        var limit = order.LimitTotal;
        if (shown is { } last && limit != last)
        {
            if (Worse(order.Side, last, limit))
            {
                worsened = new(worsened?.Previous ?? last, limit);
                rearmAt = clock() + ConfirmRearmMilliseconds;
            }
            // Better again: keep the note only while it is still worse than what the player last saw as acceptable.
            else if (worsened is { } change)
                worsened = Worse(order.Side, change.Previous, limit) ? change with { Current = limit } : null;
        }
        shown = limit;
        if (worsened is not null) LimitChange = worsened;
    }

    // A buy's limit is the most to pay; a sell's is the least to receive.
    private static bool Worse(TradeSide side, decimal from, decimal to) => side == TradeSide.Buy ? to > from : to < from;

    private static string Verb(TradeSide side) => side == TradeSide.Sell ? "Sell" : "Buy";

    private void Recompute()
    {
        if (ReadOnlyReason is not null)
        {
            Quote = null;
            return;
        }
        if (stale is { } retry)
        {
            Requote(retry.Confirmation, retry.Result, formNonce);
            return;
        }
        LimitChange = null;
        if (Quantity.Length == 0 || input.Ledger is not { } ledger || form.StationId.Length == 0)
        {
            Quote = null;
            return;
        }
        if (!long.TryParse(Quantity, NumberStyles.None, CultureInfo.InvariantCulture, out var units) ||
            units is < 1 or > FrontierMarket.MaxUnitsPerTrade)
        {
            Quote = new(null, string.Empty, null, null,
                FormattableString.Invariant($"Enter a whole quantity from 1 to {FrontierMarket.MaxUnitsPerTrade}."));
            return;
        }
        var port = PortFor(form.StationId);
        Quote = CheckDistance(ExchangePanelView.Preview(ledger, form.StationId, form.Side, units, port,
            input.SessionGeneration, formNonce, input.Blocked), port);
    }

    /// <summary>Submit the shown order, or retry the held one.</summary>
    /// <param name="pressedAt">When the click or key press began, on this model's clock (null: now).</param>
    public ExchangeConfirmation? BeginConfirm(long? pressedAt = null)
    {
        if (!CanConfirm) return null;
        // A held (unknown-outcome) order is the same order again; only a new proposal needs the deliberate press.
        if (pending is null && (pressedAt ?? clock()) < rearmAt) return null;
        if (pending is null && Quote is { Confirmation: { } proposed } quote)
        {
            Quote = CheckDistance(quote, PortFor(proposed.Order.StationId));
            pending = Quote.Confirmation;
        }
        if (pending is null) return null;
        worsened = null;
        rearmAt = 0;
        shown = pending.Order.LimitTotal;
        Waiting = true;
        submittedAt = clock();
        LastDiagnostics = null;
        Status = "Submitting order…";
        return pending;
    }

    public void Complete(ExchangeConfirmation submitted, StationTradeResult? result, ulong nonce)
    {
        if (!Waiting || !ReferenceEquals(pending, submitted)) return;
        Settle(submitted, result, nonce);
        // Nothing left on screen to agree with: the next panel starts an empty form. The outcome text stays.
        if (closed && pending is null) Reset();
    }

    private void Settle(ExchangeConfirmation submitted, StationTradeResult? result, ulong nonce)
    {
        Waiting = false;
        if (result is null || result.Receipt is { } other && other.Order != submitted.Order ||
            result.Receipt is null && IsUnresolved(result))
        {
            outcomeUnknown = true;
            var reason = result is null ? null : ExchangeRefusalMessages.ForTrade(result);
            const string retry = "The order outcome is unknown. Choose Buy or Sell again to retry this same order.";
            Status = reason is null ? retry : $"{reason} {retry}";
            return;
        }

        pending = null;
        outcomeUnknown = false;
        stale = null;
        Quote = null;
        LimitChange = null;
        Status = string.Empty;
        LastDiagnostics = result.Accepted ? null : result.Diagnostics;
        if (result.Refusal == LedgerCommandRefusal.StaleRevision && !result.NativeInvoked && !result.Replayed &&
            result.Receipt is null)
        {
            formNonce = nonce;
            stale = (submitted, result);
            shown = submitted.Order.LimitTotal;
            Requote();
            return;
        }

        // A recorded order empties the form; a refused one keeps it, previewed again under a new order ID.
        formNonce = nonce;
        if (result.Receipt is not null || result.NativeInvoked) SetQuantityText(string.Empty);
        else
        {
            shown = submitted.Order.LimitTotal;
            Requote();
        }

        if (ExchangeRefusalMessages.ForTrade(result) is { } refusal)
        {
            Status = result.Replayed && result.Receipt is not null
                ? $"{ExchangeRefusalMessages.OrderAlreadyRecorded} {refusal}" : refusal;
            if (Quote?.Confirmation?.Order is { } again && again.LimitTotal != submitted.Order.LimitTotal)
                Status += FormattableString.Invariant(
                    $" Old price {submitted.Order.LimitTotal:N2} cr, new price {again.LimitTotal:N2} cr.");
            return;
        }

        Status = result.Replayed ? ExchangeRefusalMessages.OrderAlreadyRecorded
            : FormattableString.Invariant($"Order completed for {result.Receipt!.Total:N2} cr. See recent receipts.");
    }

    /// <summary>
    /// Called on the panel's refresh tick. A submission whose completion has not arrived within
    /// <see cref="CompletionTimeoutMilliseconds"/> stops waiting: an order moves to the unknown-outcome state (the player
    /// may confirm again to retry the same order; nothing is submitted automatically) and an acknowledgement to
    /// "check the refreshed receipt". A completion that arrives later no longer matches and is ignored: a retried order
    /// carries the same order id, so the station replays it instead of trading twice. Returns whether anything changed.
    /// </summary>
    public bool Expire()
    {
        var now = clock();
        var changed = false;
        if (Waiting && now - submittedAt >= CompletionTimeoutMilliseconds)
        {
            Waiting = false;
            outcomeUnknown = true;
            // The same order under a fresh reference: Complete matches by reference, so the timed-out attempt's late
            // completion is ignored and only a retry's completion is accepted.
            if (pending is { } timedOut) pending = timedOut with { };
            Status = "No order outcome was received in time. The order outcome is unknown. Choose Buy or Sell again to retry this same order.";
            changed = true;
        }
        if (AcknowledgementStage == ExchangeAcknowledgementStage.Submitting &&
            now - acknowledgedAt >= CompletionTimeoutMilliseconds)
        {
            ResetAcknowledgement();
            AcknowledgementStatus = "No acknowledgement outcome was received in time. Check the refreshed receipt.";
            changed = true;
        }
        return changed;
    }

    public void OfferAcknowledgement(Guid orderId)
    {
        if (!CanAcknowledge || input.Ledger is not { } ledger ||
            UncertainReceipts.FirstOrDefault(receipt => receipt.OrderId == orderId) is not { } selected)
            return;

        acknowledgement = new(input.SessionGeneration, ledger.Revision, selected.StationId, selected.OrderId);
        AcknowledgementStage = ExchangeAcknowledgementStage.OfferReport;
        AcknowledgementStatus = string.Empty;
    }

    public void ReviewAcknowledgement()
    {
        if (CanAcknowledge && AcknowledgementStage == ExchangeAcknowledgementStage.OfferReport)
            AcknowledgementStage = ExchangeAcknowledgementStage.Confirm;
    }

    public void CancelAcknowledgement()
    {
        if (AcknowledgementStage != ExchangeAcknowledgementStage.Submitting) ResetAcknowledgement();
    }

    public ExchangeAcknowledgement? BeginAcknowledgement()
    {
        if (!CanAcknowledge || AcknowledgementStage != ExchangeAcknowledgementStage.Confirm) return null;
        AcknowledgementStage = ExchangeAcknowledgementStage.Submitting;
        AcknowledgementStatus = "Acknowledging receipt…";
        acknowledgedAt = clock();
        return acknowledgement;
    }

    public void CompleteAcknowledgement(ExchangeAcknowledgement submitted, StationAcknowledgeResult? result)
    {
        if (AcknowledgementStage != ExchangeAcknowledgementStage.Submitting ||
            !ReferenceEquals(acknowledgement, submitted)) return;
        ResetAcknowledgement();
        AcknowledgementStatus = result switch
        {
            null => "No acknowledgement outcome was received. Check the refreshed receipt.",
            { Refusal: LedgerCommandRefusal.StaleRevision } => "The Exchange changed. Review the current receipt before acknowledging it.",
            { Accepted: false } => ExchangeRefusalMessages.ForLedger(result.Refusal, result.Error)!,
            { Receipt: { Resolution: { } } receipt } when receipt.Order.OrderId == submitted.OrderId &&
                receipt.Order.StationId == submitted.StationId =>
                AcknowledgementResult(result),
            _ => "Check the refreshed receipt for the acknowledgement."
        };
    }

    private void ResetAcknowledgement()
    {
        acknowledgement = null;
        AcknowledgementStage = ExchangeAcknowledgementStage.None;
    }

    private static string AcknowledgementResult(StationAcknowledgeResult result)
    {
        var status = result.Replayed ? "This receipt was already acknowledged." : "The receipt was acknowledged.";
        return result.Resumed ? $"{status} The ledger is active." :
            $"{status} Trading remains quarantined for safety because another uncertain receipt or recovery journal is unresolved.";
    }

    private bool IsUnresolved(StationTradeResult result) =>
        result.Accepted || result.NativeInvoked && result.PortRefusal != PortRefusal.NothingMoved ||
        outcomeUnknown && result.Admission is not (StationAdmissionKind.New or StationAdmissionKind.Stale);

    private void Requote(ExchangeConfirmation previous, StationTradeResult result, ulong nonce)
    {
        if (input.Ledger is not { } ledger || ReadOnlyReason is not null)
        {
            Status = ReadOnlyReason ?? ExchangeRefusalMessages.PricesUpdated;
            return;
        }

        var port = PortFor(previous.Order.StationId);
        var refreshed = ExchangePanelView.RequoteAfterStale(result, previous, ledger, port, input.SessionGeneration, nonce);
        Quote = refreshed is null ? null : CheckDistance(refreshed, port);
        if (Quote?.Confirmation is { } next)
            LimitChange = new ExchangeLimitChange(previous.Order.LimitTotal, next.Order.LimitTotal);

        var waitingForFacts = Quote is { Notice: not null, Confirmation: null, Refusal: null };
        // Kept until the form changes or the order is submitted, so later facts still show the old and new limit.
        stale = (previous, result);
        Status = waitingForFacts ? "Wait for the Exchange to refresh; the preview updates by itself." : string.Empty;
    }

    private ExchangePortView? PortFor(string stationId)
    {
        var binding = input.Ledger?.Exchange?.Ports.FirstOrDefault(candidate => candidate.StationId == stationId);
        if (binding is null) return null;
        var matches = input.Ports.Where(port => port.StationId == stationId && port.PortKey == binding.PortKey).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static ExchangeQuoteView CheckDistance(ExchangeQuoteView quote, ExchangePortView? port)
    {
        if (quote.Confirmation is null) return quote;
        var refusal = port?.DistanceMeters switch
        {
            >= 0 and <= StationPresence.MaxTradeDistanceMeters => LedgerCommandRefusal.None,
            > StationPresence.MaxTradeDistanceMeters and < double.PositiveInfinity => LedgerCommandRefusal.PortTooFar,
            _ => LedgerCommandRefusal.PresenceUnknown
        };
        return refusal == LedgerCommandRefusal.None ? quote : quote with
        {
            Confirmation = null,
            ConfirmText = null,
            Notice = null,
            Refusal = ExchangeRefusalMessages.ForLedger(refusal)
        };
    }
}
