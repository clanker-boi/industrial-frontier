using System.Globalization;
using IndustrialFrontier.Core;

internal static class FrontierWorkbench
{
    private static readonly Guid DemoBuy = new("64b6ce2b-ff4a-4dc8-b0d8-74482131d507");
    private static readonly Guid DemoSell = new("5cf24dd2-28a1-48cb-a62a-7e6bde75cd2d");

    public static int Run(bool demo)
    {
        var state = FrontierState.Fixture();
        void Status()
        {
            Console.WriteLine(FormattableString.Invariant(
                $"FRONTIER Tick {state.Tick} | At {state.Location} | Cargo {state.Cargo}/{state.CargoCapacity} | Credits {state.Credits:F2} | Consumed {state.Consumed} | Receipts {state.Receipts.Length}"));
        }
        void Markets()
        {
            foreach (var station in state.Stations)
                Console.WriteLine(FormattableString.Invariant(
                    $"{station.Id}: stock {station.Stock}/{station.Capacity}, budget {station.Credits:F2}, bid {FrontierMarket.Bid(station):F2}, ask {FrontierMarket.Ask(station):F2}, demand {station.ConsumptionPerTick}/tick"));
            Console.WriteLine("Bid/ask show the next unit; larger orders use marginal prices. Travel takes 4 simulation ticks.");
        }
        bool Apply(FrontierResult result)
        {
            if (!result.Success) { Console.WriteLine("REJECTED: " + result.Error); return false; }
            state = result.State;
            if (result.Receipt is { } receipt)
                Console.WriteLine(FormattableString.Invariant(
                    $"RECEIPT {receipt.Intent.CommandId:D} {receipt.Intent.Side} {receipt.Intent.Units} at {receipt.Intent.StationId}: {receipt.Total:F2} CR (tick {receipt.Tick})"));
            Status();
            return true;
        }

        Console.WriteLine("Industrial Frontier: two-market preview. SIMULATED cargo, travel and credits; no SE2 writes.");
        if (demo)
        {
            Status();
            var buy = new FrontierTrade(DemoBuy, "quarry", TradeSide.Buy, 20);
            if (!Apply(FrontierMarket.Trade(state, state.WorldId, buy))) return 1;
            if (!Apply(FrontierMarket.Travel(state, "foundry"))) return 1;
            var sell = new FrontierTrade(DemoSell, "foundry", TradeSide.Sell, 20);
            if (!Apply(FrontierMarket.Trade(state, state.WorldId, sell))) return 1;
            state = FrontierSaveCodec.Decode(FrontierSaveCodec.Encode(state), state.WorldId);
            var replay = FrontierMarket.Trade(state, state.WorldId, sell);
            if (!replay.Success || !ReferenceEquals(state, replay.State) || state.Receipts.Length != 2 ||
                state.Cargo != 0 || state.Credits <= 1_000m || state.Consumed != 24) return 1;
            Console.WriteLine("FRONTIER DEMO PASS: buy -> haul -> sell -> save/reload -> duplicate replay; finite funds conserved.");
            return 0;
        }
        Console.WriteLine("markets | status | quote buy|sell <units> | buy|sell <units> [command-guid] | travel <station> | advance <ticks> | receipts | save <path> | load <path> | quit");
        Status(); Markets();
        while (true)
        {
            Console.Write("frontier> ");
            var line = Console.ReadLine();
            if (line is null) return 0;
            var parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0) continue;
            var command = parts[0].ToLowerInvariant();
            var argument = parts.Length == 2 ? parts[1] : "";
            if (command == "quit") return 0;
            try
            {
                switch (command)
                {
                    case "status": Status(); break;
                    case "markets": Markets(); break;
                    case "travel": Apply(FrontierMarket.Travel(state, argument)); break;
                    case "advance" when long.TryParse(argument, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks):
                        Apply(FrontierMarket.Advance(state, ticks)); break;
                    case "buy":
                    case "sell":
                        var tradeArgs = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (tradeArgs.Length is < 1 or > 2 || !long.TryParse(tradeArgs[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var units))
                            throw new ArgumentException("Use buy|sell <units> [command-guid].");
                        var id = tradeArgs.Length == 2 ? Guid.Parse(tradeArgs[1]) : Guid.NewGuid();
                        Apply(FrontierMarket.Trade(state, state.WorldId, new(id, state.Location,
                            command == "buy" ? TradeSide.Buy : TradeSide.Sell, units)));
                        break;
                    case "quote":
                        var quoteArgs = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (quoteArgs.Length != 2 || (quoteArgs[0] != "buy" && quoteArgs[0] != "sell") ||
                            !long.TryParse(quoteArgs[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var quoteUnits))
                            throw new ArgumentException("Use quote buy|sell <units>.");
                        var quote = FrontierMarket.Quote(state, state.Location, quoteArgs[0] == "buy" ? TradeSide.Buy : TradeSide.Sell, quoteUnits);
                        Console.WriteLine(quote.Success ? FormattableString.Invariant($"QUOTE {quote.Total:F2} CR; no reservation or mutation.") : "REJECTED: " + quote.Error);
                        break;
                    case "receipts":
                        foreach (var receipt in state.Receipts)
                            Console.WriteLine(FormattableString.Invariant($"{receipt.Intent.CommandId:D} {receipt.Intent.Side} {receipt.Intent.Units} {receipt.Intent.StationId} {receipt.Total:F2}"));
                        break;
                    case "save" when argument.Length > 0:
                        Save(argument, state); Console.WriteLine("Saved frontier preview."); break;
                    case "load" when argument.Length > 0:
                        // Decode and validate completely before replacing the live state.
                        state = FrontierSaveCodec.Decode(File.ReadAllText(argument), state.WorldId); Status(); break;
                    default: Console.WriteLine("Unknown command or invalid arguments."); break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                FormatException or OverflowException or System.Text.Json.JsonException)
            { Console.WriteLine("REJECTED: " + ex.Message); }
        }
    }

    private static void Save(string suppliedPath, FrontierState state)
    {
        var json = FrontierSaveCodec.Encode(state);
        var path = Path.GetFullPath(suppliedPath);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, json); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
