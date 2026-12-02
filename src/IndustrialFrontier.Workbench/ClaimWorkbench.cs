using System.Globalization;
using System.Text;
using System.Text.Json;
using IndustrialFrontier.Core;

internal static class ClaimWorkbench
{
    private const string Help = "status | sites | markets | travel quarry|foundry|safe|ridge [id] | survey [id] | mine <units> [id] | claim [id] | access [id] | wait <ticks> [id] | buy|sell <units> [id] | receipts | replay <id> | save <path> | load <path> | quit";
    public static int Run(bool demo)
    {
        Console.WriteLine("Industrial Frontier: First Claim. SIMULATED world, mining, cargo, travel and ownership; no SE2 writes.");
        if (demo) return Demo();
        var state = ClaimState.Fixture();
        Console.WriteLine(Help);
        Console.WriteLine("Meridian plans to fund Iron Ridge at tick 8, then needs 6 progress ticks. Claim costs 200 credits + 10 cargo; losing spends both. Access costs 150 after Meridian owns it. Safe Field remains open.");
        Status(state); Sites(state);
        while (true)
        {
            Console.Write("claims> ");
            var line = Console.ReadLine();
            if (line is null) return 0;
            var parts = line.Trim().Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            var verb = parts[0].ToLowerInvariant(); var argument = parts.Length == 2 ? parts[1] : "";
            if (verb == "quit" && argument.Length == 0) return 0;
            try
            {
                switch (verb)
                {
                    case "help" when argument.Length == 0: Console.WriteLine(Help); continue;
                    case "status" when argument.Length == 0: Status(state); continue;
                    case "sites" when argument.Length == 0: Sites(state); continue;
                    case "markets" when argument.Length == 0:
                        foreach (var station in state.Market.Stations)
                            Console.WriteLine(FormattableString.Invariant($"{station.Id}: stock {station.Stock}, credits {station.Credits:F2}, bid {FrontierMarket.Bid(station):F2}, ask {FrontierMarket.Ask(station):F2}. Trade takes 1 tick; prices are marginal."));
                        continue;
                    case "receipts" when argument.Length == 0:
                        foreach (var receipt in state.Commands)
                            Console.WriteLine($"{receipt.Intent.CommandId:D} [{receipt.TickBefore}->{receipt.TickAfter}] {receipt.Message}");
                        continue;
                    case "save" when argument.Length > 0:
                        Save(argument, state); Console.WriteLine("Saved claim campaign."); continue;
                    case "load" when argument.Length > 0:
                        state = Load(argument, state.Market.WorldId); Status(state); continue;
                }
                ClaimIntent intent;
                if (verb == "replay")
                {
                    var id = Guid.Parse(argument);
                    intent = state.Commands.FirstOrDefault(r => r.Intent.CommandId == id)?.Intent
                        ?? throw new ArgumentException("No recorded command with that ID.");
                }
                else intent = Parse(verb, argument, state);
                var result = ClaimCampaign.Execute(state, state.Market.WorldId, intent);
                if (!result.Success) Console.WriteLine("REJECTED: " + result.Error);
                else
                {
                    var replay = ReferenceEquals(state, result.State);
                    state = result.State;
                    Console.WriteLine($"{(replay ? "REPLAY" : "RECEIPT")} {result.Receipt!.Intent.CommandId:D}: {result.Receipt.Message}");
                    Status(state);
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                ArgumentException or FormatException or OverflowException or JsonException)
            { Console.WriteLine("REJECTED: " + error.Message); }
        }
    }
    private static ClaimIntent Parse(string verb, string argument, ClaimState state)
    {
        if (verb is not ("travel" or "survey" or "mine" or "claim" or "access" or "wait" or "buy" or "sell"))
            throw new ArgumentException("Unknown campaign command. Use help.");
        var action = Enum.Parse<ClaimAction>(verb, ignoreCase: true);
        var args = argument.Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var hasValue = action is ClaimAction.Travel or ClaimAction.Mine or ClaimAction.Wait or ClaimAction.Buy or ClaimAction.Sell;
        var required = hasValue ? 1 : 0;
        if (args.Length < required || args.Length > required + 1) throw new ArgumentException("Invalid arguments. Use help; command ID is optional.");
        var id = args.Length > required ? Guid.Parse(args[^1]) : Guid.NewGuid();
        var target = action switch
        {
            ClaimAction.Travel => args[0], ClaimAction.Wait => "",
            ClaimAction.Survey or ClaimAction.Claim or ClaimAction.Access => "ridge",
            _ => ClaimCampaign.PlaceId(state.Location)
        };
        var units = hasValue && action != ClaimAction.Travel
            ? long.Parse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture) : 0;
        return new(id, action, target, units);
    }
    private static void Status(ClaimState state) => Console.WriteLine("CLAIMS " + JsonSerializer.Serialize(new
    {
        world = state.Market.WorldId, tick = state.Market.Tick, location = ClaimCampaign.PlaceId(state.Location),
        cargo = state.Market.Cargo, credits = state.Market.Credits, consumed = state.Market.Consumed,
        commands = state.Commands.Length, marketReceipts = state.Market.Receipts.Length,
        safeRemaining = state.SafeRemaining, ridgeRemaining = state.RidgeRemaining, surveyed = state.RidgeSurveyed,
        owner = state.Contest.Owner.ToString(), playerProgress = state.Contest.PlayerProgress,
        rivalProgress = state.Contest.RivalProgress, access = state.Contest.AccessBought,
        rivalCredits = state.RivalCredits, rivalSupplies = state.RivalSupplies,
        charterCredits = state.CharterCredits, constructionUnits = state.ConstructionUnits,
        totalCredits = ClaimCampaign.Credits(state), totalMaterials = ClaimCampaign.Materials(state)
    }));
    private static void Sites(ClaimState state)
    {
        Console.WriteLine($"safe: Safe Field, public, {state.SafeRemaining}/80 units, 5 units/tick. Never seized by this rival.");
        Console.WriteLine(state.RidgeSurveyed
            ? $"ridge: Iron Ridge, {state.RidgeRemaining}/240 units, 20 units/tick; owner {state.Contest.Owner}, extraction access {ClaimCampaign.RidgeAccessible(state)}."
            : "ridge: Iron Ridge survey lead; visit and survey to reveal its resource yield. Claim warning is public.");
        Console.WriteLine($"{ClaimCampaign.RivalName} [{state.RivalId}]: {state.RivalCredits.ToString("F2", CultureInfo.InvariantCulture)} credits, {state.RivalSupplies} construction materials; claim {state.Contest.RivalProgress}/6. Your claim {state.Contest.PlayerProgress}/6.");
        foreach (var place in Enum.GetValues<ClaimPlace>())
            if (place != state.Location) Console.WriteLine($"Travel to {ClaimCampaign.PlaceId(place)}: {ClaimCampaign.TravelCost(state.Location, place)} ticks.");
        Console.WriteLine("All successful actions consume ticks; failed commands, status, save/load and replay do not. No offline progression.");
    }
    private static void Save(string supplied, ClaimState state)
    {
        var json = ClaimSaveCodec.Encode(state);
        var path = Path.GetFullPath(supplied); LabDisk.Physical(path);
        var lockPath = path + ".claim-lock"; LabDisk.Physical(lockPath);
        using var lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var staged = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        // Retain staged data on failure; do not erase potentially useful publication evidence.
        using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { output.Write(Encoding.UTF8.GetBytes(json)); output.Flush(flushToDisk: true); }
        LabDisk.Physical(path);
        if (File.Exists(path)) LabFilePromotion.Replace(staged, path);
        else File.Move(staged, path);
    }
    private static ClaimState Load(string supplied, Guid expectedWorld)
    {
        var path = Path.GetFullPath(supplied); LabDisk.Physical(path);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new StreamReader(input, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
        var buffer = new char[ClaimSaveCodec.MaxCharacters + 1];
        var count = reader.ReadBlock(buffer, 0, buffer.Length);
        if (count > ClaimSaveCodec.MaxCharacters) throw new InvalidDataException("Claim save is too large.");
        return ClaimSaveCodec.Decode(new string(buffer, 0, count), expectedWorld);
    }
    private static int Demo()
    {
        foreach (var route in new[] { "secure", "negotiate", "safe" })
        {
            var state = ClaimState.Fixture();
            void Act(ClaimAction action, string target = "", long units = 0)
            {
                var result = ClaimCampaign.Execute(state, state.Market.WorldId, new(Guid.NewGuid(), action, target, units));
                if (!result.Success) throw new InvalidOperationException(result.Error);
                state = result.State; Console.WriteLine(result.Receipt!.Message);
            }
            if (route == "secure")
            {
                Act(ClaimAction.Buy, "quarry", 10); Act(ClaimAction.Travel, "ridge"); Act(ClaimAction.Survey, "ridge");
                Act(ClaimAction.Claim, "ridge"); Act(ClaimAction.Wait, units: 5); Act(ClaimAction.Mine, "ridge", 20);
            }
            else
            {
                Act(ClaimAction.Wait, units: 13);
                if (route == "negotiate")
                { Act(ClaimAction.Travel, "ridge"); Act(ClaimAction.Survey, "ridge"); Act(ClaimAction.Access, "ridge"); Act(ClaimAction.Mine, "ridge", 20); }
                else { Act(ClaimAction.Travel, "safe"); Act(ClaimAction.Mine, "safe", 20); }
            }
            Act(ClaimAction.Travel, "foundry"); Act(ClaimAction.Sell, "foundry", 20);
            state = ClaimSaveCodec.Decode(ClaimSaveCodec.Encode(state), state.Market.WorldId);
            var replay = ClaimCampaign.Execute(state, state.Market.WorldId, state.Commands[^1].Intent);
            if (!replay.Success || !ReferenceEquals(state, replay.State) || state.Market.Cargo != 0 || state.Market.Credits <= 1000m ||
                state.Contest.Owner != (route == "secure" ? ClaimOwner.Player : ClaimOwner.Rival) ||
                state.Contest.AccessBought != (route == "negotiate")) return 1;
            Status(state);
            Console.WriteLine($"CLAIMS DEMO PASS: {route}, haul/sell, save/reload and replay.");
        }
        return 0;
    }
}
