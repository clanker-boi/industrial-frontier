namespace IndustrialFrontier.Core;

public enum ClaimPlace { Quarry, Foundry, SafeField, IronRidge }
public enum ClaimOwner { None, Player, Rival }
public enum ClaimAction { Travel, Survey, Mine, Claim, Access, Wait, Buy, Sell }
public sealed record ClaimIntent(Guid CommandId, ClaimAction Action, string Target, long Units);
public sealed record ClaimReceipt(Guid WorldId, ClaimIntent Intent, long TickBefore, long TickAfter, string Message);
public sealed record ClaimContest(ClaimOwner Owner, long? PlayerStarted, int PlayerProgress,
    long? RivalStarted, int RivalProgress, bool AccessBought);

// Authored, engine-independent campaign fixture. Cargo, mining, travel and beacons are simulated.
// Public records/arrays are model data, not a client trust boundary. Execute never mutates input.
public sealed record ClaimState(FrontierState Market, ClaimPlace Location, bool RidgeSurveyed,
    long SafeRemaining, long RidgeRemaining, string RivalId, decimal RivalCredits, long RivalSupplies,
    decimal CharterCredits, long ConstructionUnits, ClaimContest Contest, ClaimReceipt[] Commands)
{
    public static readonly Guid FixtureWorld = new("23e4af5a-deb9-4280-b511-dc153b4942d9");
    public static ClaimState Fixture(Guid? world = null) => new(FrontierState.Fixture(world ?? FixtureWorld),
        ClaimPlace.Quarry, false, 80, 240, ClaimCampaign.RivalId, 320m, 10, 0m, 0,
        new(ClaimOwner.None, null, 0, null, 0, false), []);
}
public sealed record ClaimResult(ClaimState State, ClaimReceipt? Receipt, string? Error)
{
    public bool Success => Error is null;
}

public static class ClaimCampaign
{
    public const string RivalId = "meridian-prospecting";
    public const string RivalName = "Meridian Prospecting";
    public const int RivalStartTick = 8;
    public const int ClaimTicks = 6;
    public const long ClaimMaterials = 10;
    public const decimal ClaimFee = 200m;
    public const decimal AccessFee = 150m;
    public const int MaxWait = 4096;
    public const int MaxCommands = 2048;
    public const decimal TotalCredits = 21_320m;
    public const long TotalMaterials = 670;

    public static string PlaceId(ClaimPlace place) => place switch
    {
        ClaimPlace.Quarry => "quarry", ClaimPlace.Foundry => "foundry",
        ClaimPlace.SafeField => "safe", ClaimPlace.IronRidge => "ridge",
        _ => throw new ArgumentOutOfRangeException(nameof(place))
    };
    public static ClaimPlace? ParsePlace(string? value) => value switch
    {
        "quarry" => ClaimPlace.Quarry, "foundry" => ClaimPlace.Foundry,
        "safe" => ClaimPlace.SafeField, "ridge" => ClaimPlace.IronRidge, _ => null
    };
    public static int TravelCost(ClaimPlace from, ClaimPlace to)
    {
        if (!Enum.IsDefined(from) || !Enum.IsDefined(to)) throw new ArgumentOutOfRangeException(nameof(to));
        if (from == to) return 0;
        return (from, to) switch
        {
            (ClaimPlace.Quarry, ClaimPlace.SafeField) or (ClaimPlace.SafeField, ClaimPlace.Quarry) => 1,
            (ClaimPlace.Quarry, ClaimPlace.IronRidge) or (ClaimPlace.IronRidge, ClaimPlace.Quarry) => 2,
            (ClaimPlace.SafeField, ClaimPlace.IronRidge) or (ClaimPlace.IronRidge, ClaimPlace.SafeField) => 3,
            (ClaimPlace.Foundry, ClaimPlace.IronRidge) or (ClaimPlace.IronRidge, ClaimPlace.Foundry) => 3,
            _ => 4
        };
    }
    public static decimal Credits(ClaimState state) => state.Market.Credits +
        state.Market.Stations.Sum(s => s.Credits) + state.RivalCredits + state.CharterCredits;
    public static decimal Materials(ClaimState state) => (decimal)state.Market.Cargo +
        state.Market.Stations.Sum(s => (decimal)s.Stock) + state.Market.Consumed +
        state.SafeRemaining + state.RidgeRemaining + state.RivalSupplies + state.ConstructionUnits;
    public static bool RidgeAccessible(ClaimState state) => state.RidgeSurveyed &&
        (state.Contest.Owner == ClaimOwner.Player || state.Contest.AccessBought);

    private static bool ValidIntent(ClaimIntent intent) => Enum.IsDefined(intent.Action) && intent.Target is not null &&
        intent.Action switch
        {
            ClaimAction.Travel => intent.Units == 0 && ParsePlace(intent.Target) is not null,
            ClaimAction.Survey or ClaimAction.Claim or ClaimAction.Access => intent.Units == 0 && intent.Target == "ridge",
            ClaimAction.Mine => intent.Units is >= 1 and <= 100 && intent.Target is "safe" or "ridge",
            ClaimAction.Wait => intent.Units is >= 1 and <= MaxWait && intent.Target == "",
            ClaimAction.Buy or ClaimAction.Sell => intent.Units is >= 1 and <= FrontierMarket.MaxUnitsPerTrade && intent.Target is "quarry" or "foundry",
            _ => false
        };

    public static void Validate(ClaimState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Market is null || state.Contest is null || state.Commands is null || state.Commands.Length > MaxCommands)
            throw new InvalidDataException("Incomplete claim campaign.");
        FrontierMarket.Validate(state.Market);
        var fixture = FrontierState.Fixture(state.Market.WorldId);
        if (state.Market.CargoCapacity != 100 || state.Market.Stations.Length != 2 ||
            !state.Market.Stations.Select(s => s with { Stock = 0, Credits = 0 }).SequenceEqual(
                fixture.Stations.Select(s => s with { Stock = 0, Credits = 0 })) ||
            !Enum.IsDefined(state.Location) || state.RivalId != RivalId ||
            state.SafeRemaining is < 0 or > 80 || state.RidgeRemaining is < 0 or > 240 ||
            state.RivalCredits < 0 || state.RivalCredits > TotalCredits || decimal.Round(state.RivalCredits, 2) != state.RivalCredits ||
            Credits(state) != TotalCredits || Materials(state) != TotalMaterials)
            throw new InvalidDataException("Invalid campaign configuration or conservation totals.");
        if (state.Location is ClaimPlace.Quarry or ClaimPlace.Foundry && state.Market.Location != PlaceId(state.Location))
            throw new InvalidDataException("Market and campaign locations disagree.");
        var c = state.Contest;
        bool Progress(long? start, int progress) => start is null ? progress == 0 :
            start >= 0 && start <= state.Market.Tick && progress is >= 1 and <= ClaimTicks;
        if (!Enum.IsDefined(c.Owner) || !Progress(c.PlayerStarted, c.PlayerProgress) || !Progress(c.RivalStarted, c.RivalProgress) ||
            (c.PlayerStarted is not null && !state.RidgeSurveyed) ||
            (c.RivalStarted is not null && c.RivalStarted < RivalStartTick) ||
            state.RivalSupplies != (c.RivalStarted is null ? ClaimMaterials : 0) ||
            state.ConstructionUnits != ClaimMaterials * ((c.PlayerStarted is null ? 0 : 1) + (c.RivalStarted is null ? 0 : 1)) ||
            state.CharterCredits != ClaimFee * ((c.PlayerStarted is null ? 0 : 1) + (c.RivalStarted is null ? 0 : 1)) ||
            (c.AccessBought && (c.Owner != ClaimOwner.Rival || !state.RidgeSurveyed)) ||
            (c.Owner == ClaimOwner.None && (c.PlayerProgress == ClaimTicks || c.RivalProgress == ClaimTicks)) ||
            (c.Owner == ClaimOwner.Player && c.PlayerProgress != ClaimTicks) ||
            (c.Owner == ClaimOwner.Rival && c.RivalProgress != ClaimTicks))
            throw new InvalidDataException("Invalid claim ownership, funding or progress.");
        var commands = new Dictionary<Guid, ClaimReceipt>();
        long end = 0;
        foreach (var receipt in state.Commands)
        {
            if (receipt is null || receipt.Intent is null || receipt.WorldId != state.Market.WorldId ||
                receipt.Intent.CommandId == Guid.Empty || !commands.TryAdd(receipt.Intent.CommandId, receipt) ||
                !ValidIntent(receipt.Intent) || receipt.TickBefore != end || receipt.TickAfter <= receipt.TickBefore ||
                receipt.TickAfter > state.Market.Tick || string.IsNullOrWhiteSpace(receipt.Message) ||
                receipt.Message.Length > 400 || receipt.Message.Any(char.IsControl))
                throw new InvalidDataException("Invalid campaign command history.");
            end = receipt.TickAfter;
        }
        if (end != state.Market.Tick) throw new InvalidDataException("Campaign clock is not backed by commands.");
        var trades = state.Commands.Where(r => r.Intent.Action is ClaimAction.Buy or ClaimAction.Sell).ToArray();
        if (trades.Length != state.Market.Receipts.Length || state.Market.Receipts.Any(r =>
            !commands.TryGetValue(r.Intent.CommandId, out var command) ||
            command.Intent.Action != (r.Intent.Side == TradeSide.Buy ? ClaimAction.Buy : ClaimAction.Sell) ||
            command.Intent.Target != r.Intent.StationId || command.Intent.Units != r.Intent.Units || command.TickBefore != r.Tick))
            throw new InvalidDataException("Market and campaign receipts disagree.");
    }

    public static ClaimResult Execute(ClaimState state, Guid expectedWorld, ClaimIntent intent)
    {
        Validate(state);
        ArgumentNullException.ThrowIfNull(intent);
        ClaimResult Refuse(string message) => new(state, null, message);
        if (expectedWorld != state.Market.WorldId) return Refuse("Wrong campaign world.");
        if (intent.CommandId == Guid.Empty) return Refuse("A command ID is required.");
        var previous = state.Commands.FirstOrDefault(c => c.Intent.CommandId == intent.CommandId);
        if (previous is not null)
            return previous.Intent == intent ? new(state, previous, null) : Refuse("Command ID belongs to a different intent.");
        if (!ValidIntent(intent)) return Refuse("Invalid campaign command or quantity.");
        if (state.Commands.Length == MaxCommands) return Refuse("Campaign journal is full; no replay protection is discarded.");
        var next = state;
        long duration = 1;
        string message;
        switch (intent.Action)
        {
            case ClaimAction.Travel:
                var destination = ParsePlace(intent.Target)!.Value;
                if (destination == state.Location) return Refuse("Already at that location.");
                duration = TravelCost(state.Location, destination);
                next = state with { Location = destination };
                if (destination is ClaimPlace.Quarry or ClaimPlace.Foundry)
                    next = next with { Market = next.Market with { Location = PlaceId(destination) } };
                message = $"Arrived at {intent.Target}.";
                break;
            case ClaimAction.Wait:
                duration = intent.Units; message = $"Waited {intent.Units} simulation ticks."; break;
            case ClaimAction.Survey:
                if (state.Location != ClaimPlace.IronRidge) return Refuse("Visit Iron Ridge to survey it.");
                if (state.RidgeSurveyed) return Refuse("Iron Ridge is already surveyed.");
                next = state with { RidgeSurveyed = true };
                message = "Surveyed Iron Ridge: 240 initial units, extraction 20/tick; a completed claim or access agreement is required.";
                break;
            case ClaimAction.Mine:
                if (PlaceId(state.Location) != intent.Target) return Refuse("Visit the requested deposit first.");
                if (state.Location == ClaimPlace.IronRidge && !RidgeAccessible(state))
                    return Refuse("Ridge access denied: survey, then complete your claim or buy access from its rival owner.");
                var safe = state.Location == ClaimPlace.SafeField;
                var remaining = safe ? state.SafeRemaining : state.RidgeRemaining;
                if (intent.Units > remaining) return Refuse("Deposit has insufficient remaining material.");
                if (intent.Units > state.Market.CargoCapacity - state.Market.Cargo) return Refuse("Player cargo is full.");
                var rate = safe ? 5 : 20;
                duration = (intent.Units + rate - 1) / rate;
                next = state with
                {
                    SafeRemaining = safe ? remaining - intent.Units : state.SafeRemaining,
                    RidgeRemaining = safe ? state.RidgeRemaining : remaining - intent.Units,
                    Market = state.Market with { Cargo = state.Market.Cargo + intent.Units }
                };
                message = $"Mined {intent.Units} units at {intent.Target}; deposit is finite.";
                break;
            case ClaimAction.Claim:
                if (state.Location != ClaimPlace.IronRidge || !state.RidgeSurveyed) return Refuse("Visit and survey Iron Ridge first.");
                if (state.Contest.Owner != ClaimOwner.None || state.Contest.PlayerStarted is not null)
                    return Refuse("The ridge is already owned or your claim is already funded.");
                if (state.Market.Cargo < ClaimMaterials || state.Market.Credits < ClaimFee)
                    return Refuse("Claim needs 10 cargo units and 200 credits.");
                next = state with
                {
                    Market = state.Market with { Cargo = state.Market.Cargo - ClaimMaterials, Credits = state.Market.Credits - ClaimFee },
                    CharterCredits = state.CharterCredits + ClaimFee, ConstructionUnits = state.ConstructionUnits + ClaimMaterials,
                    Contest = state.Contest with { PlayerStarted = state.Market.Tick }
                };
                message = "Funded a six-tick claim: 10 materials consumed by the beacon, 200 credits paid to the charter. No refund on losing.";
                break;
            case ClaimAction.Access:
                if (state.Location != ClaimPlace.IronRidge || !state.RidgeSurveyed) return Refuse("Visit and survey Iron Ridge first.");
                if (state.Contest.Owner != ClaimOwner.Rival || state.Contest.AccessBought)
                    return Refuse("Access can be purchased once from the rival after it owns the ridge.");
                if (state.Market.Credits < AccessFee) return Refuse("Access agreement needs 150 credits.");
                next = state with { Market = state.Market with { Credits = state.Market.Credits - AccessFee },
                    RivalCredits = state.RivalCredits + AccessFee, Contest = state.Contest with { AccessBought = true } };
                message = "Paid Meridian 150 credits for permanent extraction access to this finite deposit. Ownership stays with Meridian.";
                break;
            case ClaimAction.Buy:
            case ClaimAction.Sell:
                if (state.Location is not (ClaimPlace.Quarry or ClaimPlace.Foundry) || PlaceId(state.Location) != intent.Target)
                    return Refuse("Visit that market before trading.");
                var trade = FrontierMarket.Trade(state.Market, expectedWorld, new(intent.CommandId, intent.Target,
                    intent.Action == ClaimAction.Buy ? TradeSide.Buy : TradeSide.Sell, intent.Units));
                if (!trade.Success) return Refuse(trade.Error!);
                next = state with { Market = trade.State };
                message = FormattableString.Invariant($"{intent.Action} {intent.Units} at {intent.Target}: {trade.Receipt!.Total:F2} credits.");
                break;
            default: return Refuse("Unsupported campaign command.");
        }
        var advanced = Advance(next, duration);
        if (advanced is null) return Refuse("Campaign clock or consumption capacity exceeded.");
        next = advanced;
        if (state.Contest.RivalStarted is null && next.Contest.RivalStarted is not null)
            message += " Meridian funded its claim from 200 credits and 10 materials.";
        if (state.Contest.Owner != next.Contest.Owner) message += $" Iron Ridge owner is now {next.Contest.Owner}.";
        var receipt = new ClaimReceipt(expectedWorld, intent, state.Market.Tick, next.Market.Tick, message);
        next = next with { Commands = [.. state.Commands, receipt] };
        Validate(next);
        return new(next, receipt, null);
    }

    // Rival advances on the common simulation clock, not wall time or player wealth. No free
    // resources, replenishment, retaliation scaling or instant capture of the player's property.
    private static ClaimState? Advance(ClaimState state, long ticks)
    {
        var market = FrontierMarket.Advance(state.Market, ticks);
        if (!market.Success) return null;
        var next = state with { Market = market.State };
        for (long index = 1; index <= ticks && next.Contest.Owner == ClaimOwner.None; index++)
        {
            var tick = state.Market.Tick + index;
            var contest = next.Contest;
            if (contest.RivalStarted is null && tick >= RivalStartTick && next.RivalCredits >= ClaimFee && next.RivalSupplies >= ClaimMaterials)
            {
                next = next with { RivalCredits = next.RivalCredits - ClaimFee, RivalSupplies = next.RivalSupplies - ClaimMaterials,
                    CharterCredits = next.CharterCredits + ClaimFee, ConstructionUnits = next.ConstructionUnits + ClaimMaterials };
                contest = contest with { RivalStarted = tick };
            }
            if (contest.PlayerStarted is not null) contest = contest with { PlayerProgress = contest.PlayerProgress + 1 };
            if (contest.RivalStarted is not null) contest = contest with { RivalProgress = contest.RivalProgress + 1 };
            if (contest.PlayerProgress == ClaimTicks || contest.RivalProgress == ClaimTicks)
            {
                var playerWins = contest.PlayerProgress == ClaimTicks &&
                    (contest.RivalProgress < ClaimTicks || contest.PlayerStarted <= contest.RivalStarted);
                contest = contest with { Owner = playerWins ? ClaimOwner.Player : ClaimOwner.Rival };
            }
            next = next with { Contest = contest };
        }
        return next;
    }
}
