using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

// R01 N1 binding: the host seam for setting up the Exchange and binding ports, in the style of IExchangePanelHost
// (N2b). PLAYER BUILD: listed in PluginSources.props for both configurations. The production default is
// UnavailableExchangeBindHost: no engine code exists yet. N1c implements the retail adapter after the W1b probes.

/// <summary>The player's confirmed Set up Frontier Exchange, at the revision the panel showed.</summary>
public sealed record ExchangeSetUpRequest(Guid SessionGeneration, long ExpectedRevision);

/// <summary>
/// The player's confirmed Bind (ReplacesPortKey null) or Rebind (ReplacesPortKey = the station's current port as the
/// panel showed it) of a station to the container PortKey, at the revision the panel showed.
/// </summary>
public sealed record PortBindRequest(Guid SessionGeneration, long ExpectedRevision, string StationId, string PortKey,
    string? ReplacesPortKey)
{
    public bool Rebind => ReplacesPortKey is not null;
}

/// <summary>Host seam for Exchange set-up and port binding. Every write runs on the server scene.</summary>
public interface IExchangeBindHost
{
    /// <summary>Whether the native host is installed. Read from both the engine queue and the server scene.</summary>
    bool IsBindingAvailable { get; }

    /// <summary>
    /// The containers within 50 m of the player and the state of each bound port, measured on the server scene for
    /// this world and session (D1, D2). The UI host calls this on the engine queue. Null when nothing could be measured.
    /// A container whose facts cannot be read is listed with unknown (null) facts or left out, never guessed.
    /// </summary>
    PortBindSurvey? CaptureBindCandidates(WorldLedger ledger, Guid sessionGeneration);

    /// <summary>
    /// On the server scene, recheck maySubmit and the same authority and settings as a trade, then set up the Exchange
    /// with the commodity's live item definition (D5: iron ore) at the displayed revision
    /// (<see cref="ExchangeBindCommands.SetUp"/>). Publish the snapshot before invoking completed once, or pass null
    /// when the outcome is unknown. The panel wakes the economy tick after an accepted set-up.
    /// </summary>
    void SubmitSetUp(ExchangeSetUpRequest request, Func<bool> maySubmit, Action<LedgerCommandResult?> completed);

    /// <summary>
    /// On the server scene, recheck maySubmit and the same authority and settings as a trade, measure a FRESH survey
    /// (never the panel's), then bind or rebind (<see cref="ExchangeBindCommands.Bind"/>). No port I/O beyond the
    /// read-only survey. Publish the snapshot before invoking completed once, or pass null when the outcome is unknown.
    /// </summary>
    void SubmitBind(PortBindRequest request, Func<bool> maySubmit, Action<PortBindResult?> completed);
}

/// <summary>
/// The engine-free halves of the host's submissions, so a retail adapter (N1c) and the contract fakes run the same
/// code: build the authenticated context from the request, then call the ledger command.
/// </summary>
public static class ExchangeBindCommands
{
    /// <summary>
    /// Wraps a set-up completion so an accepted set-up wakes the economy tick first (the tick's gate cannot see the new
    /// Exchange until it next runs). A refused or lost outcome does not wake it.
    /// </summary>
    public static Action<LedgerCommandResult?> WakeOnAccepted(Action<LedgerCommandResult?> completed, Action wake)
    {
        ArgumentNullException.ThrowIfNull(completed);
        ArgumentNullException.ThrowIfNull(wake);
        return result =>
        {
            if (result is { Accepted: true }) wake();
            completed(result);
        };
    }

    /// <summary>Set up the Exchange for the commodity itemDefinitionId (the host's live iron-ore definition, D5).</summary>
    public static LedgerCommandResult SetUp(LedgerSessionState state, LedgerCaller caller, ExchangeSetUpRequest request,
        string itemDefinitionId)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(request);
        return state.SetUpExchange(new(caller, request.SessionGeneration, request.ExpectedRevision), itemDefinitionId);
    }

    /// <summary>Bind or rebind from the host's fresh survey.</summary>
    public static PortBindResult Bind(LedgerSessionState state, LedgerCaller caller, PortBindRequest request, PortBindSurvey? survey)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(request);
        return state.BindStationPort(new(caller, request.SessionGeneration, request.ExpectedRevision), request.StationId,
            request.PortKey, request.ReplacesPortKey, survey);
    }
}

/// <summary>The production default: no native host, so nothing is listed and every submission refuses NotReady.</summary>
internal sealed class UnavailableExchangeBindHost : IExchangeBindHost
{
    public static UnavailableExchangeBindHost Instance { get; } = new();

    private UnavailableExchangeBindHost() { }

    public bool IsBindingAvailable => false;

    public PortBindSurvey? CaptureBindCandidates(WorldLedger ledger, Guid sessionGeneration) => null;

    public void SubmitSetUp(ExchangeSetUpRequest request, Func<bool> maySubmit, Action<LedgerCommandResult?> completed) =>
        completed(new LedgerCommandResult(LedgerCommandRefusal.NotReady, null, null, null));

    public void SubmitBind(PortBindRequest request, Func<bool> maySubmit, Action<PortBindResult?> completed) =>
        completed(new PortBindResult(LedgerCommandRefusal.NotReady, PortBindRefusal.None, null, null, null, false));
}
