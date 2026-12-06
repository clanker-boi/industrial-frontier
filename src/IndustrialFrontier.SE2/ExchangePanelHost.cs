using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

public sealed record ExchangePortObservation(string StationId, PortObservation Observation, double? DistanceMeters);

/// <summary>Host seam for native Exchange observations and submissions.</summary>
public interface IExchangePanelHost
{
    bool IsTradingAvailable { get; }

    /// <summary>Return immutable port facts captured on the server scene for this world and session.
    /// The UI host calls this on the engine queue. Omit facts whose binding or session cannot be verified.</summary>
    IReadOnlyList<ExchangePortObservation> CapturePorts(WorldLedger ledger, Guid sessionGeneration);

    /// <summary>Enqueue the exact confirmation. Recheck maySubmit, the configuration and authoritative caller,
    /// session, port and presence on the server scene before applying it. Publish any newer observations before
    /// completing. Call completed once with the result, or null if no outcome could be established.</summary>
    void Submit(ExchangeConfirmation confirmation, Func<bool> maySubmit, Action<StationTradeResult?> completed);
}

internal sealed class UnavailableExchangePanelHost : IExchangePanelHost
{
    public static UnavailableExchangePanelHost Instance { get; } = new();

    private UnavailableExchangePanelHost() { }

    public bool IsTradingAvailable => false;

    public IReadOnlyList<ExchangePortObservation> CapturePorts(WorldLedger ledger, Guid sessionGeneration) => [];

    public void Submit(ExchangeConfirmation confirmation, Func<bool> maySubmit, Action<StationTradeResult?> completed) =>
        completed(new StationTradeResult(LedgerCommandRefusal.NotReady, null, null, null, false, false, null, null, []));
}
