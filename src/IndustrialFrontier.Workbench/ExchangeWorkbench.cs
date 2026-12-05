using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using IndustrialFrontier.Core;

/// <summary>A FAKE port container bound to one station: a whole-unit count, nothing native.</summary>
internal sealed record ExchangePort(string StationId, string PortKey, long Units);

/// <summary>
/// Workbench state for the R01 station exchange (docs/releases/R01.md, task E7). Market is the Core ledger
/// state; Ports and Hold are simulated physical inventories standing in for the bound port containers and the
/// player's ship. Receipts is the station journal (null until the first order). Revision counts publishes;
/// ElapsedMilliseconds is the host's simulation clock. Quarantined is true once an Uncertain receipt exists.
/// </summary>
internal sealed record ExchangeLab(FrontierState Market, ExchangePort[] Ports, long Hold, StationReceipt[]? Receipts,
    long Revision, long ElapsedMilliseconds, EconomyClock Clock, bool Quarantined);

/// <summary>
/// Headless end-to-end run of StationExchange, MarketBoard, ReceiptText and EconomyClock against fake ports.
/// Each order follows the ADR-008 shape on fakes: replay lookup, port read, Settle, trial encode of both the
/// Applied and the Uncertain outcome, one port effect, a second read, an exact-delta check, then publish.
/// Not a retail capability: no SE2, no native inventory, no schema v3. Credits are simulated.
/// </summary>
internal static class ExchangeWorkbench
{
    public const string Kind = "industrial-frontier-station-exchange-preview";
    /// <summary>Placeholder item definition for the one simulated commodity (not a game definition).</summary>
    public const string Commodity = "6a1f3c52-0d4e-4b7a-9c28-5e93f0b1d7a4";
    private const string Help = "board | status | quote buy|sell <station> <units> | buy|sell <station> <units> [limit=<cr>] [id=<guid>] [expect=<units>] | replay <guid|prefix> | deposit|withdraw <station> <units> | wait <seconds> | haul <from> <to> <units> [ticks] | fault conveyor <units>|drop|none | receipts | save <path> | load <path> | quit";
    private static readonly Guid DemoBuy = new("0c7e9f2a-6b1d-4e53-a8f4-2d9b7c31e605");
    private static readonly Guid DemoSell = new("9b42d6e1-3f8a-4c07-b5e2-71a0c4d98f36");
    private static readonly Guid DemoGuard = new("e5d13a7c-82f9-4b60-9e1d-c3a7f5024b18");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters =
        {
            new JsonStringEnumConverter<TradeSide>(allowIntegerValues: false),
            new JsonStringEnumConverter<FixtureOutcome>(allowIntegerValues: false)
        }
    };
    private sealed record Envelope(string Kind, int Version, ExchangeLab State);

    private enum FaultKind { None, Conveyor, Drop }
    private readonly record struct Fault(FaultKind Kind, long Units);

    public static ExchangeLab Fixture() => new(FrontierState.Fixture(),
        [new("quarry", "port:quarry-01", 0), new("foundry", "port:foundry-01", 0)], 0, null, 0, 0, EconomyClock.Default, false);

    public static int Run(bool demo)
    {
        Console.WriteLine("Industrial Frontier: station exchange preview. FAKE port containers, SIMULATED credits; no SE2 writes.");
        if (demo) return Demo();
        var lab = Fixture();
        var fault = new Fault(FaultKind.None, 0);
        Console.WriteLine(Help);
        Status(lab); Board(lab);
        while (true)
        {
            Console.Write("exchange> ");
            var line = Console.ReadLine();
            if (line is null) return 0;
            var parts = line.Trim().Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            var verb = parts[0].ToLowerInvariant();
            var argument = parts.Length == 2 ? parts[1] : "";
            var args = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (verb == "quit") return 0;
            try
            {
                switch (verb)
                {
                    case "help": Console.WriteLine(Help); break;
                    case "status": Status(lab); break;
                    case "board": Board(lab); break;
                    case "receipts":
                        foreach (var receipt in lab.Receipts ?? []) Console.WriteLine(Line(lab, receipt));
                        break;
                    case "quote" when args.Length == 3:
                    {
                        var side = Side(args[0]);
                        var port = Port(lab, args[1]);
                        var quote = FrontierMarket.Quote(lab.Market, args[1], side, Count(args[2]));
                        Console.WriteLine(quote.Success
                            ? Inv($"QUOTE {side} {args[2]} at {args[1]}: {quote.Total:F2} cr; confirm with limit={quote.Total:F2} expect={port.Units}. No reservation.")
                            : "REJECTED: " + quote.Error);
                        break;
                    }
                    case "buy" or "sell" when args.Length >= 2:
                    {
                        var order = Order(lab, verb == "buy" ? TradeSide.Buy : TradeSide.Sell, args);
                        if (order is null) break;
                        lab = Submit(lab, order, ref fault);
                        break;
                    }
                    case "replay" when args.Length == 1:
                    {
                        lab = Submit(lab, Recorded(lab, args[0]).Order, ref fault);
                        break;
                    }
                    case "deposit" or "withdraw" when args.Length == 2:
                        lab = Move(lab, args[0], verb == "deposit" ? Count(args[1]) : -Count(args[1]));
                        break;
                    case "wait" when args.Length == 1:
                        lab = Wait(lab, long.Parse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture));
                        break;
                    case "haul" when args.Length is 3 or 4:
                    {
                        var ticks = args.Length == 4 ? long.Parse(args[3], NumberStyles.Integer, CultureInfo.InvariantCulture) : FrontierMarket.TravelTicks;
                        var haul = MarketBoard.Haul(lab.Market, args[0], args[1], Count(args[2]), ticks);
                        Console.WriteLine(haul.Success
                            ? Inv($"HAUL buy {haul.Units} at {haul.From} {haul.BuyTotal:F2} cr, {haul.TravelTicks} ticks, sell at {haul.To} {haul.SellTotal:F2} cr: profit {haul.Profit:F2} cr. Estimate only.")
                            : "REJECTED: " + haul.Error);
                        break;
                    }
                    case "fault" when args.Length >= 1:
                        fault = args switch
                        {
                            ["conveyor", var units] => new(FaultKind.Conveyor, long.Parse(units, NumberStyles.Integer, CultureInfo.InvariantCulture)),
                            ["drop"] => new(FaultKind.Drop, 0),
                            ["none"] => new(FaultKind.None, 0),
                            _ => throw new ArgumentException("Use fault conveyor <signed units> | drop | none.")
                        };
                        Console.WriteLine($"FAULT armed for the next port effect: {fault.Kind}.");
                        break;
                    case "save" when argument.Length > 0:
                        Save(argument, lab); Console.WriteLine("Saved exchange preview."); break;
                    case "load" when argument.Length > 0:
                        lab = Decode(File.ReadAllText(argument)); Status(lab); break;
                    default: Console.WriteLine("Unknown command or invalid arguments."); break;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
                FormatException or OverflowException or JsonException)
            { Console.WriteLine("REJECTED: " + ex.Message); }
        }
    }

    private static int Demo()
    {
        var lab = Fixture();
        var fault = new Fault(FaultKind.None, 0);
        Status(lab); Board(lab);
        lab = Submit(lab, Order(lab, TradeSide.Buy, ["quarry", "20", "id=" + DemoBuy])!, ref fault);
        lab = Move(lab, "quarry", -20);
        lab = Wait(lab, 240);
        lab = Move(lab, "foundry", 20);
        var sell = Order(lab, TradeSide.Sell, ["foundry", "20", "id=" + DemoSell])!;
        lab = Submit(lab, sell, ref fault);
        lab = Decode(Encode(lab));
        var replay = Submit(lab, sell, ref fault);
        var guard = Submit(lab, Order(lab, TradeSide.Buy, ["quarry", "1", "limit=0.01", "id=" + DemoGuard])!, ref fault);
        if (!ReferenceEquals(lab, replay) || !ReferenceEquals(lab, guard) || lab.Receipts is not { Length: 2 } ||
            lab.Receipts.Any(r => r.Outcome != FixtureOutcome.Applied) || lab.Hold != 0 || lab.Ports.Any(p => p.Units != 0) ||
            lab.Market.Tick != 4 || lab.Revision != 3 || lab.Market.Credits <= 1_000m || Money(lab) != 21_000m || Goods(lab) != 340)
        {
            Console.WriteLine("EXCHANGE DEMO FAIL");
            return 1;
        }
        Board(lab);
        Console.WriteLine("EXCHANGE DEMO PASS: buy into port -> withdraw -> 240 s clock (4 ticks) -> deposit -> sell from port -> save/reload -> replay; limit guard refused; credits and goods conserved.");
        return 0;
    }

    /// <summary>The ADR-008 order sequence against a fake port. Returns the same instance on replay or refusal.</summary>
    private static ExchangeLab Submit(ExchangeLab lab, StationOrder order, ref Fault fault)
    {
        var (kind, previous) = StationExchange.Lookup(lab.Receipts, order);
        if (kind == FixtureReplay.Replay) { Console.WriteLine("REPLAY " + Line(lab, previous!)); return lab; }
        if (kind == FixtureReplay.Conflict) return Refuse(lab, "Order ID already used for a different order.");
        if (lab.Quarantined) return Refuse(lab, "Ledger quarantined by an Uncertain receipt; trading stopped.");
        var port = lab.Ports.FirstOrDefault(p => p.StationId == order.StationId);
        if (port is null) return Refuse(lab, "Unknown station.");
        if (port.PortKey != order.PortKey || order.ItemDefinitionId != Commodity) return Refuse(lab, "Order names a different port or item.");

        var observed = port.Units; // first port read
        var settlement = StationExchange.Settle(lab.Market, lab.Receipts, order, observed, checked(lab.Revision + 1));
        if (!settlement.Success) return Refuse(lab, settlement.Error!);
        var settled = settlement.Receipt!;
        var applied = Publish(lab, settlement.State, settled);
        var witness = Publish(lab, lab.Market, StationExchange.Uncertain(settled)) with { Quarantined = true };
        try { _ = Encode(applied); _ = Encode(witness); } // trial encode BEFORE the effect: no effect without a publishable outcome
        catch (InvalidDataException ex) { return Refuse(lab, "Trial encode failed: " + ex.Message); }

        var expected = settled.AfterUnits!.Value;
        var actual = fault.Kind switch // the one port effect, with an optional injected race
        {
            FaultKind.Drop => observed,
            // Clamp the displacement first so an extreme injected value cannot overflow.
            FaultKind.Conveyor => expected + Math.Clamp(fault.Units, -expected, FrontierMarket.MaxQuantity - expected),
            _ => expected
        };
        fault = new(FaultKind.None, 0);
        var ports = WithUnits(lab.Ports, order.StationId, actual); // second port read is `actual`
        if (actual == expected)
        {
            var next = applied with { Ports = ports };
            Console.WriteLine("RECEIPT " + Line(next, settled));
            Status(next);
            return next;
        }
        var quarantined = witness with { Ports = ports };
        Console.WriteLine(Inv($"UNCERTAIN port read {actual}, expected {expected}. ") + Line(quarantined, quarantined.Receipts![^1]));
        Status(quarantined);
        return quarantined;
    }

    private static ExchangeLab Publish(ExchangeLab lab, FrontierState market, StationReceipt receipt) => lab with
    {
        Market = market,
        Receipts = [.. lab.Receipts ?? [], receipt],
        Revision = receipt.Revision
    };

    private static ExchangeLab Refuse(ExchangeLab lab, string error)
    {
        Console.WriteLine("REJECTED: " + error);
        return lab;
    }

    /// <summary>A recorded order by full GUID or by a unique prefix of its 32 hex digits (receipts show 8).</summary>
    private static StationReceipt Recorded(ExchangeLab lab, string text)
    {
        var receipts = lab.Receipts ?? [];
        if (Guid.TryParse(text, out var id))
            return receipts.FirstOrDefault(r => r.Order.OrderId == id)
                ?? throw new ArgumentException("No station receipt with that order ID.");
        var prefix = text.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
        if (prefix.Length is < 4 or > 32 || !prefix.All(Uri.IsHexDigit))
            throw new ArgumentException("Use a full order GUID or at least 4 hex digits of it.");
        var matches = receipts.Where(r => r.Order.OrderId.ToString("N").StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new ArgumentException("No station receipt with that order ID."),
            _ => throw new ArgumentException("Order ID prefix is ambiguous; give more digits or the full GUID.")
        };
    }

    private static StationOrder? Order(ExchangeLab lab, TradeSide side, string[] args)
    {
        var port = Port(lab, args[0]);
        var units = Count(args[1]);
        decimal? limit = null;
        Guid id = Guid.NewGuid();
        var expect = port.Units;
        foreach (var option in args[2..])
        {
            var pair = option.Split('=', 2);
            if (pair.Length != 2) throw new ArgumentException("Options are limit=<cr>, id=<guid> and expect=<units>.");
            switch (pair[0])
            {
                case "limit": limit = decimal.Parse(pair[1], NumberStyles.Number, CultureInfo.InvariantCulture); break;
                case "id": id = Guid.Parse(pair[1]); break;
                case "expect": expect = long.Parse(pair[1], NumberStyles.Integer, CultureInfo.InvariantCulture); break;
                default: throw new ArgumentException("Options are limit=<cr>, id=<guid> and expect=<units>.");
            }
        }
        if (limit is null)
        {
            // Default limit: the quote the player would see now, as the panel's confirm button sends it.
            var quote = FrontierMarket.Quote(lab.Market, args[0], side, units);
            if (!quote.Success) { Refuse(lab, quote.Error!); return null; }
            limit = quote.Total;
        }
        return new(id, args[0], side, units, limit.Value, port.PortKey, Commodity, expect);
    }

    /// <summary>A vanilla move between the ship hold and a port: not a ledger command, so no publish.</summary>
    private static ExchangeLab Move(ExchangeLab lab, string stationId, long delta)
    {
        var port = Port(lab, stationId);
        if (delta < 0 && port.Units < -delta) return Refuse(lab, "Port holds fewer units.");
        if (delta > 0 && lab.Hold < delta) return Refuse(lab, "Hold has fewer units.");
        if (port.Units + delta > FrontierMarket.MaxQuantity || lab.Hold - delta > FrontierMarket.MaxQuantity)
            return Refuse(lab, "Inventory limit exceeded.");
        var next = lab with { Ports = WithUnits(lab.Ports, stationId, port.Units + delta), Hold = lab.Hold - delta };
        Console.WriteLine(Inv($"MOVED {Math.Abs(delta)} {(delta > 0 ? "hold -> port" : "port -> hold")} at {stationId} (vanilla move, no ledger change)."));
        Status(next);
        return next;
    }

    /// <summary>Host simulation time passes; EconomyClock decides the due ticks, bounded per call.</summary>
    private static ExchangeLab Wait(ExchangeLab lab, long seconds)
    {
        if (seconds is < 0 or > 315_360_000) return Refuse(lab, "Seconds must be 0..315360000.");
        var elapsed = checked(lab.ElapsedMilliseconds + seconds * 1_000);
        var next = lab with { ElapsedMilliseconds = elapsed };
        if (lab.Quarantined)
        {
            Console.WriteLine("CLOCK moved; ledger quarantined, so no economy ticks apply.");
            Status(next);
            return next;
        }
        var due = lab.Clock.TicksDue(lab.Market.Tick, elapsed);
        if (due > 0)
        {
            var advanced = FrontierMarket.Advance(lab.Market, due);
            if (!advanced.Success) return Refuse(lab, advanced.Error!);
            next = next with { Market = advanced.State, Revision = checked(lab.Revision + 1) };
        }
        // TicksDue is capped per call; the backlog shown is the uncapped remainder.
        var remaining = Math.Max(0L, elapsed / next.Clock.PeriodMilliseconds - next.Market.Tick);
        Console.WriteLine(Inv($"CLOCK +{seconds}s: {due} tick(s) applied{(remaining > 0 ? $", {remaining} more due (catch-up bound {lab.Clock.MaxCatchUpTicks})" : "")}."));
        Status(next);
        return next;
    }

    private static void Status(ExchangeLab lab) => Console.WriteLine(Inv(
        $"EXCHANGE r{lab.Revision} t{lab.Market.Tick} | Elapsed {lab.ElapsedMilliseconds / 1000}s, next tick at {lab.Clock.NextDueAt(lab.Market.Tick) / 1000}s | Hold {lab.Hold} | Ports {string.Join(", ", lab.Ports.Select(p => $"{p.StationId}={p.Units}"))} | Credits {lab.Market.Credits:F2} | Consumed {lab.Market.Consumed} | Receipts {lab.Receipts?.Length ?? 0}{(lab.Quarantined ? " | QUARANTINED" : "")}"));

    private static void Board(ExchangeLab lab)
    {
        foreach (var view in MarketBoard.View(lab.Market).Stations)
            Console.WriteLine(Inv(
                $"{view.Id} ({view.Name}): {view.Demand}, stock {view.Stock}/{view.Capacity} target {view.TargetStock}, bid {Price(view.Bid)}, ask {Price(view.Ask)}, wanted {view.WantedUnits}, budget {view.Credits:F2}, port holds {Port(lab, view.Id).Units}"));
        Console.WriteLine("Bid/ask are the next unit; orders use marginal prices. One economy tick per 60 s of simulation time.");
    }

    private static string Line(ExchangeLab lab, StationReceipt receipt) =>
        ReceiptText.Line(receipt, lab.Market.Stations.First(s => s.Id == receipt.Order.StationId).Name);

    private static string Price(decimal? price) => price is { } value ? value.ToString("F2", CultureInfo.InvariantCulture) : "none";
    private static string Inv(FormattableString text) => FormattableString.Invariant(text);

    private static TradeSide Side(string text) => text switch
    {
        "buy" => TradeSide.Buy,
        "sell" => TradeSide.Sell,
        _ => throw new ArgumentException("Side must be buy or sell.")
    };

    private static long Count(string text)
    {
        var units = long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        if (units is < 1 or > FrontierMarket.MaxQuantity) throw new ArgumentException("Units must be positive.");
        return units;
    }

    private static ExchangePort Port(ExchangeLab lab, string stationId) =>
        lab.Ports.FirstOrDefault(p => p.StationId == stationId) ?? throw new ArgumentException("Unknown station.");

    private static ExchangePort[] WithUnits(ExchangePort[] ports, string stationId, long units) =>
        ports.Select(p => p.StationId == stationId ? p with { Units = units } : p).ToArray();

    internal static decimal Money(ExchangeLab lab) => lab.Market.Credits + lab.Market.Stations.Sum(s => s.Credits);
    internal static long Goods(ExchangeLab lab) =>
        lab.Hold + lab.Ports.Sum(p => p.Units) + lab.Market.Stations.Sum(s => s.Stock) + lab.Market.Consumed;

    public static string Encode(ExchangeLab lab)
    {
        Validate(lab);
        return JsonSerializer.Serialize(new Envelope(Kind, 1, lab), Options);
    }

    public static ExchangeLab Decode(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Kind", out var kind) ||
                kind.ValueKind != JsonValueKind.String || kind.GetString() != Kind ||
                !root.TryGetProperty("Version", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var number) || number != 1)
                throw new InvalidDataException("Unsupported exchange save format.");
            RejectDuplicates(root);
            var envelope = JsonSerializer.Deserialize<Envelope>(json, Options) ?? throw new InvalidDataException("Missing exchange save.");
            Validate(envelope.State);
            return envelope.State;
        }
        catch (JsonException ex) { throw new InvalidDataException("Malformed or incomplete exchange save.", ex); }
    }

    private static void Validate(ExchangeLab? lab)
    {
        if (lab?.Market is null || lab.Ports is null || lab.Clock is null) throw new InvalidDataException("Incomplete exchange state.");
        FrontierMarket.Validate(lab.Market);
        if (lab.Clock.Check() is not null || lab.Revision < 0 || lab.ElapsedMilliseconds < 0 ||
            lab.Hold is < 0 or > FrontierMarket.MaxQuantity ||
            lab.Market.Tick > lab.ElapsedMilliseconds / lab.Clock.PeriodMilliseconds)
            throw new InvalidDataException("Invalid exchange clock or inventory.");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (lab.Ports.Length != lab.Market.Stations.Length ||
            lab.Market.Stations.Any(s => lab.Ports.Count(p => p?.StationId == s.Id) != 1) ||
            lab.Ports.Any(p => p.PortKey is not { Length: > 0 and <= StationExchange.MaxKeyLength } ||
                p.PortKey.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) || !keys.Add(p.PortKey) ||
                p.Units is < 0 or > FrontierMarket.MaxQuantity))
            throw new InvalidDataException("Invalid exchange ports.");
        StationExchange.Validate(lab.Receipts, lab.Market, lab.Revision);
        if (lab.Receipts is not null && lab.Receipts.Any(r => r.Order.ItemDefinitionId != Commodity ||
            r.Order.PortKey != lab.Ports.First(p => p.StationId == r.Order.StationId).PortKey))
            throw new InvalidDataException("Receipt names a different port or item.");
        if (lab.Quarantined != (lab.Receipts?.Any(r => r.Outcome == FixtureOutcome.Uncertain) ?? false))
            throw new InvalidDataException("Quarantine flag disagrees with the journal.");
    }

    private static void RejectDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate exchange save field.");
                RejectDuplicates(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var child in element.EnumerateArray()) RejectDuplicates(child);
    }

    private static void Save(string suppliedPath, ExchangeLab lab)
    {
        var json = Encode(lab);
        var path = Path.GetFullPath(suppliedPath);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, json); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
