using System.Text.Json.Serialization;

namespace IndustrialFrontier.Core;

/// <summary>
/// One station's physical port (R01, ADR-010). PortKey is the host's durable block identity for the
/// player-chosen container (R01 spike S1), never a position or a runtime handle. BoundAtRevision is the
/// ledger revision that published the binding; a rebind publishes a new revision.
/// </summary>
public sealed record PortBinding(string StationId, string PortKey, long BoundAtRevision);

/// <summary>
/// The optional Exchange section of world-ledger schema v3 (R01 phase E2, ADR-010). It exists only once the
/// player has set up the Frontier Exchange in an enabled world; until then WorldLedger.Exchange is null and
/// omitted, so the payload is the v2 body with Version 3.
/// - ItemDefinitionId: the one commodity every station trades (R01 Q2).
/// - Ports: at most one binding per station; a station without a binding cannot trade yet.
/// - Clock: the economy tick period and catch-up bound (R01 Q7).
/// - Paused: "disable for new actions" (DESIGN 6.3). Board and receipts stay readable, trades and ticks stop.
/// - Receipts: the station receipt journal, last, omitted while null and never empty once present. It is a
///   ring of StationExchange.MaxReceipts; StationExchange.Append drops the oldest (R01 Q8).
/// </summary>
public sealed record WorldExchange(
    string ItemDefinitionId, PortBinding[] Ports, EconomyClock Clock, bool Paused,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StationReceipt[]? Receipts = null)
{
    /// <summary>A freshly set-up Exchange: no bindings, no receipts, the default clock, not paused.</summary>
    public static WorldExchange Create(string itemDefinitionId, EconomyClock? clock = null) =>
        new(itemDefinitionId, [], clock ?? EconomyClock.Default, false);

    /// <summary>
    /// Structural check used by the world-ledger codec. Throws InvalidDataException. Station receipts are
    /// checked by StationExchange.Validate, and each must name this Exchange's commodity.
    /// </summary>
    public static void Validate(WorldExchange? exchange, FrontierState state, long ledgerRevision)
    {
        FrontierMarket.Validate(state);
        if (exchange is null) return;
        if (!Guid.TryParseExact(exchange.ItemDefinitionId, "D", out var item) || item == Guid.Empty ||
            exchange.Ports is null || exchange.Clock is null || exchange.Clock.Check() is not null ||
            exchange.Ports.Length > state.Stations.Length)
            throw new InvalidDataException("Invalid exchange.");
        var stations = new HashSet<string>(StringComparer.Ordinal);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var port in exchange.Ports)
        {
            if (port is null || !state.Stations.Any(s => s.Id == port.StationId) || !stations.Add(port.StationId) ||
                !StationExchange.IsKey(port.PortKey) || !keys.Add(port.PortKey) ||
                port.BoundAtRevision < 1 || port.BoundAtRevision > ledgerRevision)
                throw new InvalidDataException("Invalid port binding.");
        }
        StationExchange.Validate(exchange.Receipts, state, ledgerRevision);
        if (exchange.Receipts?.Any(r => r.Order.ItemDefinitionId != exchange.ItemDefinitionId || !BoundAt(exchange.Ports, r)) == true)
            throw new InvalidDataException("Invalid station receipt.");
    }

    // R01 N1a (deferred from E3): a receipt's PortKey must be its station's binding at the receipt's revision. Bindings are
    // never removed, so a station with a receipt is bound. Only the current binding is stored: a receipt published at or
    // after BoundAtRevision must name it; an older receipt was made under an earlier binding of the same station (a
    // rebind publishes a new BoundAtRevision) whose key the ledger no longer holds, so only its station is checked.
    private static bool BoundAt(PortBinding[] ports, StationReceipt receipt)
    {
        var binding = ports.FirstOrDefault(p => p.StationId == receipt.Order.StationId);
        return binding is not null &&
            (receipt.Revision < binding.BoundAtRevision || string.Equals(binding.PortKey, receipt.Order.PortKey, StringComparison.Ordinal));
    }
}
