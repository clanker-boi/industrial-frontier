using System.Text.Json.Serialization;

namespace IndustrialFrontier.Core;

/// <summary>Deposit adds goods to the fixture container and charges the project account; Withdraw removes and pays.</summary>
public enum FixtureDirection { Deposit, Withdraw }

/// <summary>Applied: verified exact native delta. Uncertain: the native effect could not be verified; the ledger is quarantined.</summary>
public enum FixtureOutcome { Applied, Uncertain }

/// <summary>
/// One physical fixture operation (ADR-008). Units are whole items of ONE stackable definition already
/// present in the explicitly selected fixture container. UnitPrice is SIMULATED project-ledger credits.
/// ExpectedBeforeUnits is the quantity the caller observed; a different live quantity refuses.
/// </summary>
public sealed record FixtureIntent(Guid OperationId, string FixtureKey, string ItemDefinitionId,
    FixtureDirection Direction, long Units, decimal UnitPrice, long ExpectedBeforeUnits);

/// <summary>
/// Durable operation witness carried in the SAME world-ledger payload as the project account, so the
/// native save captures it with the inventories. AfterUnits is null for an Uncertain outcome.
/// Total is Units * UnitPrice; it moved the project account only for Applied.
/// </summary>
public sealed record FixtureReceipt(FixtureIntent Intent, FixtureOutcome Outcome, long BeforeUnits, long? AfterUnits,
    decimal Total, long Revision);

public enum FixtureReplay { None, Replay, Conflict }

public sealed record FixtureSettlement(FrontierState State, FixtureReceipt? Receipt, string? Error)
{
    [JsonIgnore] public bool Success => Error is null;
}

/// <summary>
/// Pure, engine-free ledger side of a physical fixture exchange. It never touches native state: the host
/// supplies the observed quantity before the effect and decides Applied versus Uncertain after it.
/// </summary>
public static class FixtureExchange
{
    public const int MaxUnits = 10_000;
    public const int MaxReceipts = 4_096;
    public const int MaxKeyLength = 256;
    public const decimal MaxUnitPrice = 1_000_000m;

    public static long Signed(FixtureIntent intent) =>
        intent.Direction == FixtureDirection.Deposit ? intent.Units : -intent.Units;

    /// <summary>Project-account delta: a deposit (goods in) is a purchase, a withdrawal (goods out) is a sale.</summary>
    public static decimal Payment(FixtureIntent intent) =>
        intent.Direction == FixtureDirection.Deposit ? -Total(intent) : Total(intent);

    public static decimal Total(FixtureIntent intent) => intent.Units * intent.UnitPrice;

    public static string? CheckIntent(FixtureIntent? intent)
    {
        if (intent is null) return "An operation is required.";
        if (intent.OperationId == Guid.Empty) return "An operation ID is required.";
        if (!Key(intent.FixtureKey)) return "A fixture key is required.";
        if (!Guid.TryParseExact(intent.ItemDefinitionId, "D", out var item) || item == Guid.Empty)
            return "An item definition ID is required.";
        if (!Enum.IsDefined(intent.Direction)) return "Direction must be Deposit or Withdraw.";
        if (intent.Units is < 1 or > MaxUnits) return $"Units must be 1..{MaxUnits}.";
        if (intent.UnitPrice <= 0m || intent.UnitPrice > MaxUnitPrice || decimal.Round(intent.UnitPrice, 2) != intent.UnitPrice)
            return "Unit price must be positive whole cents.";
        if (intent.ExpectedBeforeUnits is < 0 or > FrontierMarket.MaxQuantity) return "Expected quantity is out of range.";
        return null;
    }

    /// <summary>An operation ID names exactly one intent forever, whatever its outcome was.</summary>
    public static (FixtureReplay Kind, FixtureReceipt? Receipt) Lookup(IReadOnlyList<FixtureReceipt>? receipts, FixtureIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        var previous = receipts?.FirstOrDefault(r => r.Intent.OperationId == intent.OperationId);
        if (previous is null) return (FixtureReplay.None, null);
        return previous.Intent == intent ? (FixtureReplay.Replay, previous) : (FixtureReplay.Conflict, previous);
    }

    /// <summary>
    /// The verified-success ledger state for an intent whose live quantity was observedBefore. The caller
    /// has already checked replay; this refuses a stale quantity, a full journal and credit limits.
    /// </summary>
    public static FixtureSettlement Settle(FrontierState state, IReadOnlyList<FixtureReceipt>? receipts,
        FixtureIntent intent, long observedBeforeUnits, long nextRevision)
    {
        FrontierMarket.Validate(state);
        FixtureSettlement Reject(string error) => new(state, null, error);
        if (CheckIntent(intent) is { } invalid) return Reject(invalid);
        if (Lookup(receipts, intent).Kind != FixtureReplay.None) return Reject("Operation ID already has a receipt.");
        if ((receipts?.Count ?? 0) >= MaxReceipts)
            return Reject("Fixture receipt journal is full; writes disabled rather than dropping replay protection.");
        if (observedBeforeUnits != intent.ExpectedBeforeUnits) return Reject("Fixture quantity changed since it was observed.");
        var after = observedBeforeUnits + Signed(intent);
        if (after < 0) return Reject("Fixture has insufficient units.");
        if (after > FrontierMarket.MaxQuantity) return Reject("Fixture quantity limit exceeded.");
        var total = Total(intent);
        if (intent.Direction == FixtureDirection.Deposit && total > state.Credits)
            return Reject("Project account has insufficient credits.");
        if (intent.Direction == FixtureDirection.Withdraw && total > FrontierMarket.MaxCredits - state.Credits)
            return Reject("Project account credit capacity exceeded.");
        var receipt = new FixtureReceipt(intent, FixtureOutcome.Applied, observedBeforeUnits, after, total, nextRevision);
        return new(state with { Credits = state.Credits + Payment(intent) }, receipt, null);
    }

    /// <summary>The receipt recorded when the native effect cannot be verified. The account does not move.</summary>
    public static FixtureReceipt Uncertain(FixtureIntent intent, long observedBeforeUnits, long nextRevision) =>
        new(intent, FixtureOutcome.Uncertain, observedBeforeUnits, null, Total(intent), nextRevision);

    /// <summary>Structural journal check used by the world-ledger codec. Null means no fixture activity yet.</summary>
    public static void Validate(IReadOnlyList<FixtureReceipt>? receipts, long ledgerRevision)
    {
        if (receipts is null) return;
        if (receipts.Count is < 1 or > MaxReceipts) throw new InvalidDataException("Invalid fixture journal.");
        var ids = new HashSet<Guid>();
        var lastRevision = 0L;
        foreach (var receipt in receipts)
        {
            if (receipt is null || CheckIntent(receipt.Intent) is not null || !ids.Add(receipt.Intent.OperationId) ||
                !Enum.IsDefined(receipt.Outcome) || receipt.Total != Total(receipt.Intent) ||
                receipt.Revision <= lastRevision || receipt.Revision > ledgerRevision ||
                receipt.BeforeUnits != receipt.Intent.ExpectedBeforeUnits)
                throw new InvalidDataException("Invalid fixture receipt.");
            var consistent = receipt.Outcome == FixtureOutcome.Applied
                ? receipt.AfterUnits == receipt.BeforeUnits + Signed(receipt.Intent) && receipt.AfterUnits >= 0
                : receipt.AfterUnits is null;
            if (!consistent) throw new InvalidDataException("Invalid fixture receipt.");
            lastRevision = receipt.Revision;
        }
    }

    private static bool Key(string? value) => value is { Length: > 0 and <= MaxKeyLength } &&
        !value.Any(char.IsControl) && !value.Any(char.IsWhiteSpace);
}
