using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

/// <summary>Player guidance for the Exchange. Unknown diagnostics are not shown to the player.</summary>
public static class ExchangeRefusalMessages
{
    public const string PortNotBound = "Bind a port to this station before confirming an order.";
    public const string PortUnavailable = "The port quantity could not be read. Check the port and refresh the Exchange.";
    public const string PortBindingChanged = "The port binding changed. Select the station and review a new quote.";
    public const string ExchangeNotSetUp = "Set up the Frontier Exchange for this world before placing an order.";
    public const string ExchangePaused = "The Exchange is paused. Resume trading before placing an order.";
    public const string PendingRecovery = "The ledger has an operation pending recovery. Save a bug report and do not place another order.";
    public const string PricesUpdated = "Exchange prices may have changed. Review the new quote and confirm it again.";
    public const string OutOfStock = "The station is out of stock. Stations only restock when players sell to them: sell to it first or buy from another station.";
    // R02 section 4.5: what is wrong, then what to do.
    public const string CrateNotStatic = "This crate is on a ship. Ports must be on a station grid. Build the crate on your station.";
    public const string CrateIsLoot = "This is a found loot crate. Build your own cargo crate for the port.";
    public const string CrateTooFar = "Walk closer. You must be within 50 m of the crate.";
    public const string OrderAlreadyRecorded = "This order already has a receipt. Check recent receipts for its outcome.";

    private const string Unknown = "The Exchange could not complete the order. Check recent receipts and refresh the Exchange.";
    private const string PreflightRejected = "The port did not pass the transfer checks. Check the binding, filter and contents.";
    private const string CheckReceipts = "This order may already have been applied. Check the balance and recent receipts before placing another order.";
    private const string Quarantined = "The Exchange is quarantined. Save a bug report for review before resuming trades.";
    private const string Uncertain = "The port transfer could not be verified. No credits moved and the Exchange is quarantined. Save a bug report and do not retry this order.";
    private const string PortChanged = "The port quantity changed. Check the port and review a new quote.";
    private const string PortFull = "The port cannot hold that quantity. Make room or buy fewer units.";
    private const string PortShort = "The port does not hold enough units. Deposit more or sell fewer.";
    private const string PortIneligible = "That container cannot be a port. Choose another cargo container.";
    private const string JournalFull = "The receipt journal is full. Trading is paused to preserve earlier orders.";

    public static string? ForLedger(LedgerCommandRefusal reason, string? detail = null) => reason switch
    {
        LedgerCommandRefusal.None => null,
        LedgerCommandRefusal.NotLoaded or LedgerCommandRefusal.NotReady => "The ledger is not ready. Wait for the world to finish loading.",
        LedgerCommandRefusal.NotServer => "The Exchange must run on the world host.",
        LedgerCommandRefusal.Uninitialized => "Initialize this world's ledger before using the Exchange.",
        LedgerCommandRefusal.Rejected => "The ledger could not be read. It is held read-only. Save a bug report for review.",
        LedgerCommandRefusal.Quarantined => Quarantined,
        LedgerCommandRefusal.AlreadyInitialized => "This world's ledger is already initialized. Open the Exchange again.",
        LedgerCommandRefusal.InvalidWorld => "The ledger does not match this world. Reopen the Exchange in the correct world.",
        LedgerCommandRefusal.DomainRejected => ForDomain(detail),
        LedgerCommandRefusal.PayloadTooLarge => "The ledger is too large to record this order. The port was left unchanged.",
        LedgerCommandRefusal.RevisionExhausted => "The ledger has reached its revision limit and is read-only.",
        LedgerCommandRefusal.UnknownCaller or LedgerCommandRefusal.UnauthenticatedCaller => "The Exchange could not verify the local player. Reopen the world as its host.",
        LedgerCommandRefusal.RemoteCallerUnsupported => "Remote players cannot trade through this Exchange. Use a single-player world.",
        LedgerCommandRefusal.DedicatedRemoteUnsupported or LedgerCommandRefusal.DedicatedServerUnsupported => "Trading is unavailable on dedicated servers. Use a single-player world.",
        LedgerCommandRefusal.MultiplayerUnsupported => "Trading is unavailable in multiplayer. Use a single-player world.",
        LedgerCommandRefusal.UnknownAuthorityEnvironment => "The Exchange could not verify a single-player host. Trading is unavailable.",
        LedgerCommandRefusal.StaleSessionGeneration => "The world session changed. Reopen the Exchange and review a new quote.",
        LedgerCommandRefusal.StaleRevision => PricesUpdated,
        LedgerCommandRefusal.FixtureWritesDisabled => "This port is not authorized for trading. Check the Exchange binding.",
        LedgerCommandRefusal.FixtureUnavailable => PortUnavailable,
        LedgerCommandRefusal.FixtureRejected => ForPreflight(detail),
        LedgerCommandRefusal.OperationConflict => "This order ID belongs to a different order. Check recent receipts before placing a new one.",
        LedgerCommandRefusal.FixtureUncertain => Uncertain,
        LedgerCommandRefusal.UpdateRequired => "Update Industrial Frontier. This world was saved by a newer version of the mod.",
        // R01 D2: "Allow on untested build" does not lift this one.
        LedgerCommandRefusal.UntestedGameBuild => "Trading is off on this untested game build, even with \"Allow on untested build\" on. Update Industrial Frontier for this game build.",
        LedgerCommandRefusal.ExchangeNotSetUp => ExchangeNotSetUp,
        LedgerCommandRefusal.ExchangePaused => ExchangePaused,
        LedgerCommandRefusal.PortNotBound => PortNotBound,
        LedgerCommandRefusal.PortUnavailable => PortUnavailable,
        LedgerCommandRefusal.PortRejected => Enum.TryParse<PortRefusal>(detail, out var port) && detail == port.ToString()
            ? ForPort(port) ?? PreflightRejected : PreflightRejected,
        LedgerCommandRefusal.PresenceUnknown => "The Exchange could not verify your distance from the port. Move closer and check again.",
        LedgerCommandRefusal.OutOfRange or LedgerCommandRefusal.PortTooFar =>
            FormattableString.Invariant($"Move within {StationPresence.MaxTradeDistanceMeters:G} m of the port and try again."),
        LedgerCommandRefusal.OrderBeyondJournal => CheckReceipts,
        LedgerCommandRefusal.StationUncertain => Uncertain,
        LedgerCommandRefusal.NativeEffectInProgress => "Another trade is in progress. Wait for it to finish, then review a new quote.",
        LedgerCommandRefusal.ExchangeAlreadySetUp => "This world's Exchange is already set up. Refresh the Exchange.",
        LedgerCommandRefusal.PortFactsUnknown => PortUnavailable,
        LedgerCommandRefusal.PortNotStatic => CrateNotStatic,
        LedgerCommandRefusal.PortNotIsolated => PortStatusText.LinkedUnreadable,
        LedgerCommandRefusal.PortTooClose => TooClose(null),
        LedgerCommandRefusal.OtherPortMissing => "Another station's port could not be found. Restore its binding before choosing this port.",
        LedgerCommandRefusal.PortNotEmpty => CurrentPortNotEmpty(null, null),
        LedgerCommandRefusal.PortAlreadyBound => AlreadyBound(null),
        // R01 N1e: "Acknowledge and resume" on a station with no unacknowledged Uncertain trade.
        LedgerCommandRefusal.StationNotQuarantined => "This station has no Uncertain trade to acknowledge. Refresh the Exchange.",
        // R01 N1 binding: the bind-time rules refused the container (detail: the PortBindRefusal name).
        LedgerCommandRefusal.PortIneligible => Enum.TryParse<PortBindRefusal>(detail, out var bind) && detail == bind.ToString()
            ? ForBind(bind) ?? PortIneligible : PortIneligible,
        _ => Unknown
    };

    /// <summary>Use the typed bind refusal from the bind result when available.</summary>
    public static string? ForBindResult(PortBindResult result) => result.Refusal == LedgerCommandRefusal.PortIneligible
        ? ForBind(result.BindRefusal) ?? PortIneligible
        : ForLedger(result.Refusal, result.Error);

    /// <summary>A short plain-words reason a nearby container is not offered as a port (the panel's "Why?" list).</summary>
    public static string PlainBindReason(PortBindRefusal reason) => reason switch
    {
        PortBindRefusal.NotStatic => "not on a stationary grid",
        PortBindRefusal.StaticUnknown => "could not confirm it is on a stationary grid",
        PortBindRefusal.NotCargoBlock => "not a cargo container",
        PortBindRefusal.CargoBlockUnknown => "could not confirm it is a cargo container",
        PortBindRefusal.LootContainer => "a loot container",
        PortBindRefusal.LootUnknown => "could not confirm it is not a loot container",
        PortBindRefusal.ConveyorConnected => "linked to another conveyor system",
        PortBindRefusal.ConveyorUnknown => "could not confirm it has no conveyor connections",
        PortBindRefusal.TooFar => "too far away",
        PortBindRefusal.TooClose => "too close to the other station's port",
        PortBindRefusal.OtherPortMissing => "the other station's port could not be checked",
        PortBindRefusal.AlreadyBound => "already a station's port",
        PortBindRefusal.AlreadyThisPort => "already this station's port",
        PortBindRefusal.CurrentPortNotEmpty => "this station's current port is not empty",
        PortBindRefusal.CurrentPortUnknown => "this station's current port could not be checked",
        PortBindRefusal.CandidateMissing or PortBindRefusal.InvalidFacts => "could not be checked",
        _ => "cannot be a port right now"
    };

    /// <summary>R01 N1 binding: why a container cannot become, or replace, a station's port (D1, D2, D4).</summary>
    public static string? ForBind(PortBindRefusal reason) => reason switch
    {
        PortBindRefusal.None => null,
        PortBindRefusal.CandidateMissing => "That container is no longer listed. Move within 50 m of it, wait for the list to refresh and choose it again.",
        PortBindRefusal.InvalidFacts => "The container could not be checked. Refresh the list and try again.",
        PortBindRefusal.StationAlreadyBound => "This station already has a port. Use Rebind to replace it.",
        PortBindRefusal.StationNotBound => "This station has no port yet. Use Bind to choose one.",
        PortBindRefusal.BindingChanged => "The station's port changed. Review the station again before rebinding.",
        PortBindRefusal.AlreadyThisPort => "That container is already this station's port.",
        PortBindRefusal.AlreadyBound => AlreadyBound(null),
        PortBindRefusal.NotStatic => CrateNotStatic,
        PortBindRefusal.NotCargoBlock => "Only cargo containers can be ports. Choose a cargo container.",
        PortBindRefusal.StaticUnknown => "The Exchange could not confirm the container is on a static grid. Choose another container.",
        PortBindRefusal.CargoBlockUnknown => "The Exchange could not confirm this is a cargo container. Choose another container.",
        PortBindRefusal.LootContainer => CrateIsLoot,
        PortBindRefusal.LootUnknown => "The Exchange could not confirm this is not a loot container. Choose another cargo container.",
        // Without the crate's facts (a server refusal): the generic status words. The bind list uses the facts.
        PortBindRefusal.ConveyorConnected => PortStatusText.ForCandidate(new(PortStatusKind.Paused, PortStatusReason.Linked)),
        PortBindRefusal.ConveyorUnknown => PortStatusText.ForCandidate(new(PortStatusKind.Unknown, PortStatusReason.Unreadable)),
        PortBindRefusal.TooFar => CrateTooFar,
        PortBindRefusal.OtherPortMissing => ForLedger(LedgerCommandRefusal.OtherPortMissing),
        PortBindRefusal.TooClose => ForLedger(LedgerCommandRefusal.PortTooClose),
        PortBindRefusal.CurrentPortNotEmpty => CurrentPortNotEmpty(null, null),
        PortBindRefusal.CurrentPortUnknown => "The Exchange could not confirm the current port is empty or missing. Empty it and refresh the list.",
        _ => PortIneligible
    };

    /// <summary>"Another station's port is 1.2 km away." Rounded down, so it never reads as far enough.</summary>
    public static string TooClose(double? meters) => (meters switch
    {
        >= 0 and < 1_000 => FormattableString.Invariant($"Another station's port is {Math.Floor(meters.Value):0} m away."),
        >= 1_000 and < double.PositiveInfinity => FormattableString.Invariant($"Another station's port is {Math.Floor(meters.Value / 100) / 10:0.0} km away."),
        _ => "Another station's port is too close."
    }) + " Ports must be at least 2 km apart.";

    public static string AlreadyBound(string? stationName) => string.IsNullOrWhiteSpace(stationName)
        ? "This crate is already a station's port." : $"This crate is already the port for {stationName}.";

    public static string CurrentPortNotEmpty(string? stationName, string? crateName) =>
        "Empty " + (string.IsNullOrWhiteSpace(stationName) ? "the" : stationName + "'s") + " current port" +
        (string.IsNullOrWhiteSpace(crateName) ? "" : $" ({crateName})") + " first, then switch.";

    /// <summary>Use the typed port refusal from the trade result when available.</summary>
    public static string? ForTrade(StationTradeResult result) => result.Refusal == LedgerCommandRefusal.PortRejected
        ? ForPort(result.PortRefusal) ?? ForLedger(result.Refusal, result.Error)
        : ForLedger(result.Refusal, result.Error);

    public static string? ForPort(PortRefusal reason) => reason switch
    {
        PortRefusal.None => null,
        PortRefusal.Unavailable or PortRefusal.InvalidObservation => PortUnavailable,
        PortRefusal.WrongPort => PortBindingChanged,
        PortRefusal.NotServerScene => "The port must be checked by the world host.",
        // The board's words (PortStatus.cs). A trade refusal carries no link names; the board row under it does.
        PortRefusal.WritersUnknown => PortStatusText.Unreadable,
        PortRefusal.NotIsolated => PortStatusText.LinkedUnreadable,
        PortRefusal.ItemUnknown => "The port could not identify the Exchange commodity. Check the station setup.",
        PortRefusal.NotStackable => "The selected item cannot stack. Choose a supported commodity.",
        PortRefusal.Divisible or PortRefusal.FractionalQuantity => "The port could not verify the quantity for this commodity. Check the port contents and review a new quote.",
        PortRefusal.Metadata => "The port contains customized items. Use items without custom data.",
        PortRefusal.FilterRejects => "The port filter does not accept this commodity. Check the port settings.",
        PortRefusal.StaleInventory => PortChanged,
        PortRefusal.InsufficientUnits => PortShort,
        PortRefusal.InsufficientMass => "The port cannot hold that much mass. Make room or buy fewer units.",
        PortRefusal.InsufficientVolume => "The port cannot hold that much volume. Make room or buy fewer units.",
        PortRefusal.StackLimitUnknown => "The Exchange could not verify the port's free slots. Check the port and refresh the Exchange.",
        PortRefusal.InsufficientSlots => "The port does not have enough free slots. Make room or buy fewer units.",
        PortRefusal.NothingMoved => "Nothing moved and no credits changed. Check the port before placing a new order.",
        _ => PreflightRejected
    };

    /// <summary>Player-side transfer preflight guidance. Success has no refusal message.</summary>
    public static string? ForTransfer(TransferRefusal reason) => reason switch
    {
        TransferRefusal.None => null,
        TransferRefusal.MissingQuantity or TransferRefusal.InvalidQuantity => "Enter a valid quantity before reviewing the order.",
        TransferRefusal.InvalidObservation or TransferRefusal.IncompleteObservation => PortUnavailable,
        TransferRefusal.StaleObservation => PortChanged,
        TransferRefusal.SameInventory => "The transfer needs two different inventories. Check the port binding.",
        TransferRefusal.DefinitionMismatch => "The port item does not match the station's commodity. Check its contents.",
        TransferRefusal.UnknownRepresentation or TransferRefusal.UnrepresentableQuantity => "The port could not verify an exact quantity for this commodity. Try a different quantity or item.",
        TransferRefusal.NonStackableNotSupported => "The selected item cannot stack. Choose a supported commodity.",
        TransferRefusal.UnknownPermission => "The Exchange could not verify inventory access. Check the port permissions.",
        TransferRefusal.AccessDenied => "You do not have access to both inventories. Check the port permissions.",
        TransferRefusal.UnknownItemFilter => "The Exchange could not verify the item filter. Check the port settings.",
        TransferRefusal.ItemFilterDenied => "The item filter does not accept this commodity. Check the port settings.",
        TransferRefusal.InsufficientSource => "The source inventory does not hold enough units. Trade fewer units or check its contents.",
        TransferRefusal.InsufficientMass => "The destination cannot hold that much mass. Make room or trade fewer units.",
        TransferRefusal.UnknownSlotLimit => "The Exchange could not verify the destination's free slots. Check the port and refresh the Exchange.",
        TransferRefusal.InsufficientSlots => "The destination does not have enough free slots. Make room or trade fewer units.",
        TransferRefusal.ArithmeticFailure => "The Exchange could not verify the transfer quantity or mass. Review a new quote.",
        _ => PreflightRejected
    };

    /// <summary>Accepts Player preflight names and legacy fixture diagnostics without a Dev-source dependency.</summary>
    public static string ForPreflight(string? reason)
    {
        if (Enum.TryParse<TransferRefusal>(reason, out var refusal) && reason == refusal.ToString() &&
            ForTransfer(refusal) is { } guidance)
            return guidance;

        return reason switch
        {
            "Unavailable" => PortUnavailable,
            "WrongFixture" => PortBindingChanged,
            "TargetMissing" => "The expected commodity could not be found in the port. Check its contents.",
            "NotStackable" => "The selected item cannot stack. Choose a supported commodity.",
            "Metadata" => "The port contains customized items. Use items without custom data.",
            "MultipleStacks" => "The port has multiple stacks of this item. Combine them before trading.",
            "FilterRejects" => "The port filter does not accept this commodity. Check the port settings.",
            "FractionalQuantity" => "The port quantity or capacity could not be verified in whole units. Check the port contents.",
            "StaleInventory" => PortChanged,
            "InsufficientUnits" => PortShort,
            "InsufficientCapacity" => PortFull,
            "NothingMoved" => "Nothing moved and no credits changed. Check the port before placing a new order.",
            _ => PreflightRejected
        };
    }

    /// <summary>Translate the Core domain refusals without exposing raw exception or native diagnostic text.</summary>
    public static string ForDomain(string? reason) => reason switch
    {
        "An order is required." or "An operation is required." => "Select a station and review a quote before placing an order.",
        "An order ID is required." or "An operation ID is required." or "The order ID is not bound to its revision." => "The order could not be identified. Refresh the Exchange and review a new quote.",
        "A station is required." or "Unknown station." => "Select a station on the Exchange board.",
        "Side must be Buy or Sell." or "Direction must be Deposit or Withdraw." => "Choose whether to buy or sell.",
        var text when text == $"Units must be 1..{FrontierMarket.MaxUnitsPerTrade}." ||
            text == $"Trade quantity must be 1..{FrontierMarket.MaxUnitsPerTrade} and side must be Buy or Sell." =>
            FormattableString.Invariant($"Choose Buy or Sell and enter between 1 and {FrontierMarket.MaxUnitsPerTrade:N0} whole units."),
        var text when text == $"Units must be 1..{FixtureExchange.MaxUnits}." =>
            FormattableString.Invariant($"Enter between 1 and {FixtureExchange.MaxUnits:N0} whole units."),
        "Price limit must be positive whole cents." or "Unit price must be positive whole cents." => "Use a positive price in whole cents. Review the quote again.",
        "A port key is required." or "A fixture key is required." => PortNotBound,
        "An item definition ID is required." => "The Exchange commodity could not be identified. Check the station setup.",
        "The order is not for the Exchange's commodity." => "The Exchange commodity changed. Select the station and review a new quote.",
        "Invalid exchange." => "The Exchange settings could not be read. Check the station setup and save a bug report if the problem persists.",
        "Invalid port binding." => PortBindingChanged,
        "Expected quantity is out of range." => PortUnavailable,
        "Expected revision is out of range." or "The ledger changed since this order was made." or "Receipt revision must increase." => PricesUpdated,
        "Order ID already has a receipt." or "Operation ID already has a receipt." or "Order ID already belongs to a simulated trade." or
            "This order is older than the receipt history, so it may already have applied. Check the account and receipts." => CheckReceipts,
        "Order ID already names a different order." => ForLedger(LedgerCommandRefusal.OperationConflict)!,
        "Station receipt journal is full; trading disabled rather than dropping replay protection." or
            "Fixture receipt journal is full; writes disabled rather than dropping replay protection." => JournalFull,
        "An account is required." => "The project account could not be verified. Reopen the Exchange as the world host.",
        "An Uncertain receipt cannot leave the journal while the ledger is quarantined." => Quarantined,
        "Port quantity changed since it was observed." or "Fixture quantity changed since it was observed." => PortChanged,
        "Port container has insufficient units." or "Fixture has insufficient units." => PortShort,
        "Port quantity limit exceeded." or "Fixture quantity limit exceeded." => PortFull,
        "Station has insufficient stock." => "The station has too little stock. Buy fewer units or use another station.",
        "Station cargo is full." => "The station has no room for that sale. Sell fewer units or use another station.",
        "Price rose above your limit." => "The buy price rose above your maximum. Review a new quote before buying.",
        "Price fell below your limit." => "The sell price fell below your minimum. Review a new quote before selling.",
        "Project account has insufficient credits." => "The project account cannot afford this order. Buy fewer units.",
        "Station credit capacity exceeded." => "The station cannot hold the credits for this order. Buy fewer units or use another station.",
        "Station has insufficient credits." => "The station cannot pay for this order. Sell fewer units or use another station.",
        "Project account credit capacity exceeded." => "The project account cannot hold the credits for this order. Sell fewer units.",
        _ => Unknown
    };
}
