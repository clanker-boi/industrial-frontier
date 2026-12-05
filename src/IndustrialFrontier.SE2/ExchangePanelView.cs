using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

/// <summary>Display facts captured by the host. A null quantity or distance means it was not observed.</summary>
public sealed record ExchangePortView(string StationId, string PortKey, long? ObservedUnits, double? DistanceMeters);

public sealed record ExchangeBoardRow(StationView Station, string Bid, string Ask, string Port, string Distance);

/// <summary>Exactly what the player confirmed. The host must still verify the binding, inventory and authority.</summary>
public sealed record ExchangeConfirmation(Guid SessionGeneration, long ExpectedRevision, string StationId,
    string PortKey, TradeSide Side, long Units, long ExpectedBeforeUnits, decimal LimitTotal);

public sealed record ExchangeQuoteView(decimal? Total, string QuoteText, string? ConfirmText,
    ExchangeConfirmation? Confirmation, string? Refusal);

/// <summary>Engine-free read model of one published Exchange snapshot.</summary>
public sealed record ExchangePanelView(long Tick, decimal Credits, IReadOnlyList<ExchangeBoardRow> Rows,
    IReadOnlyList<string> Receipts)
{
    public const int MaxDisplayedReceipts = 50;

    /// <summary>Formats station rows and the newest receipts from the revision-ordered station journal.</summary>
    public static ExchangePanelView Format(FrontierState state, IReadOnlyList<ExchangePortView> ports,
        IReadOnlyList<StationReceipt>? receipts)
    {
        var board = MarketBoard.View(state);
        var rows = board.Stations.Select(station =>
        {
            var port = ports.FirstOrDefault(p => p.StationId == station.Id);
            var display = station with { Name = StationLabel(station.Name, station.Id) };
            return new ExchangeBoardRow(display, Price(station.Bid), Price(station.Ask), PortLabel(port), Distance(port?.DistanceMeters));
        }).ToArray();
        var names = board.Stations.ToDictionary(station => station.Id, station => station.Name, StringComparer.Ordinal);
        var journal = receipts ?? [];
        var lines = journal.Skip(Math.Max(0, journal.Count - MaxDisplayedReceipts)).Reverse()
            .Select(receipt => ReceiptText.Line(receipt, names.GetValueOrDefault(receipt.Order.StationId, receipt.Order.StationId)))
            .ToArray();
        return new(board.Tick, board.Credits, Array.AsReadOnly(rows), Array.AsReadOnly(lines));
    }

    /// <summary>
    /// Preview the exact marginal quote. Confirmation retains the quoted maximum (buy) or minimum (sell),
    /// along with the observed quantity and snapshot identity. A later snapshot requires a new confirmation.
    /// </summary>
    public static ExchangeQuoteView Preview(FrontierState state, string stationId, TradeSide side, long units,
        ExchangePortView? port, Guid sessionGeneration, long revision, LedgerCommandRefusal blocked = LedgerCommandRefusal.None)
    {
        var quote = FrontierMarket.Quote(state, stationId, side, units);
        if (quote.Error is { } error)
            return new(null, string.Empty, null, null, ExchangeRefusalMessages.ForDomain(error));

        var station = state.Stations.First(candidate => candidate.Id == stationId);
        var buying = side == TradeSide.Buy;
        var label = buying ? "Buy" : "Sell";
        var direction = buying ? "from" : "to";
        var amount = Price(quote.Total);
        var quoteText = FormattableString.Invariant($"{label} {units:N0} units {direction} {StationLabel(station.Name, station.Id)} for {amount}.");
        ExchangeQuoteView Refused(string message) => new(quote.Total, quoteText, null, null, message);

        if (ExchangeRefusalMessages.ForLedger(blocked) is { } reason) return Refused(reason);
        if (sessionGeneration == Guid.Empty || revision < 0)
            return Refused(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.NotReady)!);
        if (revision == long.MaxValue)
            return Refused(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.RevisionExhausted)!);
        if (port is null || port.StationId != stationId || port.PortKey is not { Length: > 0 and <= StationExchange.MaxKeyLength } ||
            port.PortKey.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
            return Refused(ExchangeRefusalMessages.PortNotBound);
        if (port.ObservedUnits is not long observedUnits || observedUnits is < 0 or > FrontierMarket.MaxQuantity)
            return Refused(ExchangeRefusalMessages.PortUnavailable);

        var limit = buying ? $"Pay at most {amount}." : $"Receive at least {amount}.";
        return new(quote.Total, quoteText, $"{quoteText} {limit}",
            new(sessionGeneration, revision, stationId, port.PortKey, side, units, observedUnits, quote.Total), null);
    }

    private static string Price(decimal? value) => value is { } amount
        ? FormattableString.Invariant($"{amount:N2} cr") : "Unavailable";

    private static string PortLabel(ExchangePortView? port)
    {
        if (port is null) return "No port bound";
        return port.ObservedUnits is long units && units is >= 0 and <= FrontierMarket.MaxQuantity
            ? FormattableString.Invariant($"Port holds {units:N0} units") : "Port quantity unavailable";
    }

    private static string StationLabel(string name, string stationId)
    {
        var label = new string(name.Select(character => char.IsControl(character) ? ' ' : character).ToArray()).Trim();
        return label.Length == 0 ? stationId : label;
    }

    private static string Distance(double? meters) => meters switch
    {
        >= 0 and < 1_000 => FormattableString.Invariant($"{meters:N0} m"),
        >= 1_000 and < double.PositiveInfinity => FormattableString.Invariant($"{meters / 1_000:N1} km"),
        _ => "Distance unavailable"
    };
}
