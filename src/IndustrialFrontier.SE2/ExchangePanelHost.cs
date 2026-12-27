using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

public sealed record ExchangePortObservation(string StationId, PortObservation Observation, double? DistanceMeters);

public sealed record ExchangePortStatus(string StationId, string PortKey, PortStatus Status);

public sealed record ExchangeAcknowledgement(Guid SessionGeneration, long ExpectedRevision, string StationId, Guid OrderId);

/// <summary>Host seam for native Exchange observations and submissions.</summary>
public interface IExchangePanelHost
{
    /// <summary>Whether the native host has been installed. Read from both the engine queue and server scene.</summary>
    bool IsTradingAvailable { get; }

    /// <summary>Return immutable port facts captured on the server scene for this world and session.
    /// The UI host calls this on the engine queue. Omit facts whose binding or session cannot be verified.</summary>
    IReadOnlyList<ExchangePortObservation> CapturePorts(WorldLedger ledger, Guid sessionGeneration);

    /// <summary>The bound ports' statuses, captured with CapturePorts' facts. Includes ports with no observation (missing,
    /// still loading). Display only.</summary>
    IReadOnlyList<ExchangePortStatus> CapturePortStatuses(WorldLedger ledger, Guid sessionGeneration) => [];

    /// <summary>Enqueue the exact confirmation. Recheck maySubmit, the configuration and authoritative caller,
    /// session, port and presence on the server scene before applying it. Publish any newer observations before
    /// completing. Call completed once with the result, or null if no outcome could be established.</summary>
    void Submit(ExchangeConfirmation confirmation, Func<bool> maySubmit, Action<StationTradeResult?> completed);

    /// <summary>On the server scene, recheck maySubmit and the same authority and settings as a trade, then
    /// acknowledge the specified receipt at the displayed revision. This command performs no port I/O.
    /// Publish the resulting snapshot before invoking completed once, or pass null if the outcome is unknown.</summary>
    void Acknowledge(ExchangeAcknowledgement acknowledgement, Func<bool> maySubmit, Action<StationAcknowledgeResult?> completed);
}

internal sealed class UnavailableExchangePanelHost : IExchangePanelHost
{
    public static UnavailableExchangePanelHost Instance { get; } = new();

    private UnavailableExchangePanelHost() { }

    public bool IsTradingAvailable => false;

    public IReadOnlyList<ExchangePortObservation> CapturePorts(WorldLedger ledger, Guid sessionGeneration) => [];

    public void Submit(ExchangeConfirmation confirmation, Func<bool> maySubmit, Action<StationTradeResult?> completed) =>
        completed(new StationTradeResult(LedgerCommandRefusal.NotReady, null, null, null, false, false, null, null, []));

    public void Acknowledge(ExchangeAcknowledgement acknowledgement, Func<bool> maySubmit,
        Action<StationAcknowledgeResult?> completed) =>
        completed(new StationAcknowledgeResult(LedgerCommandRefusal.NotReady, null, null, null, false, false));
}
