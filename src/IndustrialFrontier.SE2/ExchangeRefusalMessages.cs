using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

/// <summary>Player guidance for the Exchange. Unknown diagnostics are not shown to the player.</summary>
public static class ExchangeRefusalMessages
{
    public const string PortNotBound = "Bind a port to this station before confirming an order.";
    public const string PortUnavailable = "The port quantity could not be read. Check the port and refresh the Exchange.";

    private const string Unknown = "The Exchange could not complete the order. Check recent receipts and refresh the Exchange.";
    private const string Refresh = "The Exchange changed. Refresh it and review a new quote.";
    private const string CheckReceipts = "This order may already have been applied. Check the balance and recent receipts before placing another order.";
    private const string Quarantined = "The Exchange is quarantined. Save a bug report for review before resuming trades.";
    private const string Uncertain = "The port transfer could not be verified. No credits moved and the Exchange is quarantined. Save a bug report and do not retry this order.";
    private const string PortChanged = "The port quantity changed. Check the port and review a new quote.";
    private const string PortFull = "The port cannot hold that quantity. Make room or buy fewer units.";
    private const string PortShort = "The port does not hold enough units. Deposit more or sell fewer.";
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
        LedgerCommandRefusal.StaleRevision => Refresh,
        LedgerCommandRefusal.FixtureWritesDisabled => "This port is not authorized for trading. Check the Exchange binding.",
        LedgerCommandRefusal.FixtureUnavailable => PortUnavailable,
        LedgerCommandRefusal.FixtureRejected => ForPreflight(detail),
        LedgerCommandRefusal.OperationConflict => "This order ID belongs to a different order. Check recent receipts before placing a new one.",
        LedgerCommandRefusal.FixtureUncertain => Uncertain,
        LedgerCommandRefusal.UpdateRequired => "Update Industrial Frontier. This world was saved by a newer version of the mod.",
        LedgerCommandRefusal.UntestedGameBuild => "Trading is paused on this untested game build. See the panel's Settings tab.",
        _ => Unknown
    };

    /// <summary>Accepts the ADR-008 preflight reason name without linking the Dev-only fixture writer into Player.</summary>
    public static string ForPreflight(string? reason) => reason switch
    {
        "Unavailable" => PortUnavailable,
        "WrongFixture" => "The port binding changed. Select the station and review a new quote.",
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
        _ => "The port did not pass the transfer checks. Check the binding, filter and contents."
    };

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
        "Expected quantity is out of range." => PortUnavailable,
        "Expected revision is out of range." or "The ledger changed since this order was made." or "Receipt revision must increase." => Refresh,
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
