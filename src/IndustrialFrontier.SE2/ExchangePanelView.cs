using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

/// <summary>
/// What the port could take when it was read, for the order preview only. Units is the most whole units one buy could add
/// (0 to FrontierMarket.MaxUnitsPerTrade), or null when that could not be established. Volumes are null for a mass-only
/// port. The host's preflight at apply time stays the authority.
/// </summary>
public sealed record PortRoom(long? Units, decimal UnitMass, decimal MassFree, decimal? UnitVolume, decimal? VolumeFree)
{
    internal static PortRoom? FromObservation(string itemDefinitionId, PortObservation observation, long observedUnits)
    {
        if (observation.Item is not { } item || item.DefinitionId != itemDefinitionId) return null;
        // Capacity only: isolation and thread are the server's to judge when the order is applied.
        var room = observation with { Writers = PortWriters.Isolated, OnServerScene = true };
        PortRefusal Check(long units) => PortPreflight.Check(room,
            new PortMove(room.PortKey, itemDefinitionId, units, Add: true), observedUnits).Refusal;
        static bool Full(PortRefusal refusal) => refusal is PortRefusal.InsufficientMass or
            PortRefusal.InsufficientVolume or PortRefusal.InsufficientSlots;

        long fits = 0, over = FrontierMarket.MaxUnitsPerTrade + 1L;
        long? known = 0;
        while (over - fits > 1)
        {
            var middle = fits + (over - fits) / 2;
            var refusal = Check(middle);
            if (refusal == PortRefusal.None) fits = middle;
            else if (Full(refusal)) over = middle;
            else { known = null; break; }
        }
        try
        {
            return new(known is null ? null : fits, item.UnitMass, observation.MassMax - observation.MassCurrent,
                item.UnitVolume, observation.VolumeMax - observation.VolumeCurrent);
        }
        catch (OverflowException) { return null; }
    }
}

/// <summary>Display facts captured by the host. A null quantity or distance means it was not observed.</summary>
public sealed record ExchangePortView(string StationId, string PortKey, long? ObservedUnits, double? DistanceMeters)
{
    public PortRoom? Room { get; init; }

    /// <summary>Convert the exact native quantity using the same whole-unit policy as host preflight.</summary>
    public static ExchangePortView FromObservation(string stationId, string itemDefinitionId, PortObservation observation,
        double? distanceMeters = null)
    {
        var view = new ExchangePortView(stationId, observation.PortKey, null, distanceMeters);
        if (observation.Item?.DefinitionId != itemDefinitionId ||
            observation.Stacks is null || observation.Stacks.Any(stack => stack is null))
            return view;

        long? whole;
        try { whole = PortPreflight.WholeUnits(observation.Amount(itemDefinitionId)); }
        catch (OverflowException) { return view; }
        return view with
        {
            ObservedUnits = whole,
            Room = whole is { } units ? PortRoom.FromObservation(itemDefinitionId, observation, units) : null
        };
    }
}

public sealed record ExchangeBoardRow(StationView Station, string Bid, string Ask, string Port, string Distance);

/// <summary>The exact order to submit or retry. The host still verifies the binding, inventory and authority.</summary>
public sealed record ExchangeConfirmation(Guid SessionGeneration, StationOrder Order);

public sealed record ExchangeQuoteView(decimal? Total, string QuoteText, string? ConfirmText,
    ExchangeConfirmation? Confirmation, string? Refusal)
{
    public string? Notice { get; init; }

    /// <summary>The order's mass and volume and whether it fits, or null when the port facts do not say.</summary>
    public string? CargoText { get; init; }
}

/// <summary>Engine-free read model of one published Exchange snapshot.</summary>
public sealed record ExchangePanelView(long Tick, decimal Credits, IReadOnlyList<ExchangeBoardRow> Rows,
    IReadOnlyList<string> Receipts)
{
    public const int MaxDisplayedReceipts = 50;

    /// <summary>
    /// Formats station rows and the newest receipts from the revision-ordered station journal. portsNotRead: why the host
    /// did not read any port this time (for example trading is off), shown instead of "Port quantity unavailable" for a
    /// bound port with no observation; null when ports were read.
    /// </summary>
    public static ExchangePanelView Format(WorldLedger ledger, IReadOnlyList<ExchangePortView> ports,
        string? portsNotRead = null) =>
        Format(ledger, ports, MarketBoard.View(ledger.State), portsNotRead);

    internal static ExchangePanelView Format(WorldLedger ledger, IReadOnlyList<ExchangePortView> ports, MarketBoardView board,
        string? portsNotRead = null)
    {
        var rows = board.Stations.Select(station =>
        {
            var binding = ledger.Exchange?.Ports.FirstOrDefault(candidate => candidate.StationId == station.Id);
            var display = station with { Name = StationLabel(station.Name, station.Id) };
            if (binding is null)
                return new ExchangeBoardRow(display, BidLabel(station), AskLabel(station), "No port bound", Distance(null));

            // A binding is unique in the ledger. Multiple observations of it are ambiguous, so show no live facts.
            var observations = ports.Where(port => port.StationId == station.Id && port.PortKey == binding.PortKey)
                .Take(2).ToArray();
            var port = observations.Length == 1 ? observations[0] : null;
            var portLabel = observations.Length == 0 && portsNotRead is not null
                ? portsNotRead : PortLabel(port?.ObservedUnits);
            return new ExchangeBoardRow(display, BidLabel(station), AskLabel(station), portLabel,
                Distance(port?.DistanceMeters));
        }).ToArray();
        var names = rows.ToDictionary(row => row.Station.Id, row => row.Station.Name, StringComparer.Ordinal);
        var journal = ledger.Exchange?.Receipts ?? [];
        var lines = journal.TakeLast(MaxDisplayedReceipts).Reverse()
            .Select(receipt => ReceiptText.Line(receipt, names.GetValueOrDefault(receipt.Order.StationId,
                receipt.Order.StationId)))
            .ToArray();
        return new(board.Tick, board.Credits, Array.AsReadOnly(rows), Array.AsReadOnly(lines));
    }

    /// <summary>
    /// Preview against one ledger snapshot. Supply a new nonzero nonce for a new proposal. A retry after a lost
    /// response must submit the original order instead of generating another preview.
    /// </summary>
    public static ExchangeQuoteView Preview(WorldLedger ledger, string stationId, TradeSide side, long units,
        ExchangePortView? port, Guid sessionGeneration, ulong nonce, LedgerCommandRefusal blocked = LedgerCommandRefusal.None)
    {
        if (ExchangeRefusalMessages.ForLedger(blocked) is { } reason) return Refused(reason);
        if (ledger.Mode == WorldLedgerMode.Quarantined)
            return Refused(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.Quarantined)!);
        if (ledger.Pending is not null) return Refused(ExchangeRefusalMessages.PendingRecovery);
        if (sessionGeneration == Guid.Empty || ledger.Revision < 0)
            return Refused(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.NotReady)!);
        if (ledger.Revision == long.MaxValue)
            return Refused(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.RevisionExhausted)!);
        if (ledger.Exchange is not { } exchange) return Refused(ExchangeRefusalMessages.ExchangeNotSetUp);
        if (exchange.Paused) return Refused(ExchangeRefusalMessages.ExchangePaused);

        var state = ledger.State;
        var quote = FrontierMarket.Quote(state, stationId, side, units);
        if (quote.Error is { } error)
            return Refused(error == "Station has insufficient stock." &&
                state.Stations.FirstOrDefault(candidate => candidate.Id == stationId) is { Stock: 0 }
                ? ExchangeRefusalMessages.OutOfStock : ExchangeRefusalMessages.ForDomain(error));

        var station = state.Stations.First(candidate => candidate.Id == stationId);
        var buying = side == TradeSide.Buy;
        var label = buying ? "Buy" : "Sell";
        var direction = buying ? "from" : "to";
        var amount = Price(quote.Total);
        var quoteText = FormattableString.Invariant($"{label} {units:N0} units {direction} {StationLabel(station.Name, station.Id)} for {amount}.");
        var cargo = CargoLabel(buying, units, port);
        ExchangeQuoteView CannotConfirm(string message) =>
            new(quote.Total, quoteText, null, null, message) { CargoText = cargo };

        if (port is null || port.StationId != stationId || port.PortKey is not { Length: > 0 and <= StationExchange.MaxKeyLength } ||
            port.PortKey.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)) ||
            !exchange.Ports.Any(binding => binding.StationId == stationId && binding.PortKey == port.PortKey))
            return CannotConfirm(ExchangeRefusalMessages.PortNotBound);
        if (port.ObservedUnits is not long observedUnits || observedUnits is < 0 or > FrontierMarket.MaxQuantity)
            return CannotConfirm(ExchangeRefusalMessages.PortUnavailable);
        if (buying && port.Room?.Units is { } fits && units > fits)
            return CannotConfirm(FormattableString.Invariant($"Won't fit: the port has room for {fits:N0} more units."));
        if (nonce == 0) return CannotConfirm(ExchangeRefusalMessages.ForDomain("An order ID is required."));

        var order = new StationOrder(StationExchange.NewOrderId(ledger.Revision, nonce), stationId, side, units,
            quote.Total, port.PortKey, exchange.ItemDefinitionId, observedUnits, ledger.Revision);
        if (ledger.FixtureReceipts?.Any(receipt => receipt.Intent.OperationId == order.OrderId) == true)
            return CannotConfirm(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.OperationConflict)!);
        var settlement = StationExchange.Settle(state, exchange.Receipts, order, observedUnits, ledger.Revision + 1);
        if (settlement.Error is { } refusal) return CannotConfirm(ExchangeRefusalMessages.ForDomain(refusal));

        var limit = buying ? $"Pay at most {amount}." : $"Receive at least {amount}.";
        return new(quote.Total, quoteText, $"{quoteText} {limit}", new(sessionGeneration, order), null) { CargoText = cargo };
    }

    private static string? CargoLabel(bool buying, long units, ExchangePortView? port)
    {
        if (port?.Room is not { } room || units is < 1 or > FrontierMarket.MaxUnitsPerTrade) return null;
        if (!PortPreflight.Product(units, room.UnitMass, out var mass)) return null;
        var text = FormattableString.Invariant($"Mass {mass:#,0.######} kg");
        if (room.UnitVolume is { } unitVolume && PortPreflight.Product(units, unitVolume, out var volume))
            text += FormattableString.Invariant($" · Volume {volume:#,0.######}");
        if (!buying || room.Units is not { } fits) return text;
        return text + (units <= fits ? " · Fits in the port" : " · Won't fit in the port");
    }

    /// <summary>
    /// Re-preview an order the host refused as stale, using a fresh ledger and port observation.
    /// The caller must show the new quote and wait for explicit confirmation before submitting it.
    /// Returns null for other results, including a lost response, which must retry the original order.
    /// When the ledger has not advanced and the result contains only a notice, rerun Preview after refreshing the facts.
    /// </summary>
    public static ExchangeQuoteView? RequoteAfterStale(StationTradeResult? result, ExchangeConfirmation previous,
        WorldLedger ledger, ExchangePortView? port, Guid sessionGeneration, ulong nonce)
    {
        if (result is null || result.Refusal != LedgerCommandRefusal.StaleRevision || result.NativeInvoked || result.Replayed ||
            result.Receipt is not null)
            return null;

        if (sessionGeneration != previous.SessionGeneration)
            return Refused(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.StaleSessionGeneration)!);

        var hostLedger = result.Snapshot?.Ledger;
        if (hostLedger is not null && hostLedger.WorldBindingId != ledger.WorldBindingId)
            return Refused(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.InvalidWorld)!);

        var order = previous.Order;
        if (ledger.Revision <= order.ExpectedRevision || hostLedger is not null && ledger.Revision < hostLedger.Revision)
            return new(null, string.Empty, null, null, null) { Notice = ExchangeRefusalMessages.PricesUpdated };

        // A newer snapshot may contain a receipt or have lost replay history. Do not offer a new order in either case.
        var admission = StationExchange.Admit(ledger.Exchange?.Receipts, order, ledger.Revision);
        if (admission.Kind == StationAdmissionKind.Replay && admission.Receipt is not null)
            return Refused(ExchangeRefusalMessages.OrderAlreadyRecorded);
        if (admission.Kind != StationAdmissionKind.Stale)
            return Refused(ExchangeRefusalMessages.ForDomain(admission.Error ?? "Order ID already has a receipt."));

        var preview = Preview(ledger, order.StationId, order.Side, order.Units, port, sessionGeneration, nonce);
        return preview.Refusal is null ? preview with { Notice = ExchangeRefusalMessages.PricesUpdated } : preview;
    }

    private static ExchangeQuoteView Refused(string message) => new(null, string.Empty, null, null, message);

    private static string Price(decimal? value) => value is { } amount
        ? FormattableString.Invariant($"{amount:N2} cr") : "Unavailable";

    // MarketBoard leaves a side null when it cannot trade now: say why instead of a bare "Unavailable".
    private static string AskLabel(StationView station) => station.Ask is { } ask ? Price(ask)
        : station.Stock <= 0 ? "None (out of stock)" : "Unavailable";

    private static string BidLabel(StationView station) => station.Bid is { } bid ? Price(bid)
        : station.Stock >= station.Capacity ? "None (station full)" : "None (station out of credits)";

    private static string PortLabel(long? units) => units is >= 0 and <= FrontierMarket.MaxQuantity
        ? FormattableString.Invariant($"Port holds {units:N0} units") : "Port quantity unavailable";

    private static string StationLabel(string name, string stationId)
    {
        var label = new string(name.Select(character => char.IsControl(character) ? ' ' : character).ToArray()).Trim();
        return label.Length == 0 ? stationId : label;
    }

    private static string Distance(double? meters) => meters switch
    {
        >= 0 and < 999.5 => FormattableString.Invariant($"{meters:N0} m"),
        >= 999.5 and < double.PositiveInfinity => FormattableString.Invariant($"{meters / 1_000:N1} km"),
        _ => "Distance unavailable"
    };
}
