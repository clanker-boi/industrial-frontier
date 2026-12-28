using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

// R01 N1 binding: the host seam for setting up the Exchange and binding ports, in the style of IExchangePanelHost
// (N2b). PLAYER BUILD: listed in PluginSources.props for both configurations. The production default is
// UnavailableExchangeBindHost. R01 N1d's ExchangeHost (plugin) implements both seams over an IExchangePortProvider;
// N1c implements the retail provider after the W1b probes.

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

/// <summary>
/// The last bind survey the host measured, and how many whole seconds ago. Survey null: the host tried and nothing could
/// be measured. A null <see cref="PortBindSurveyRead"/> (from CaptureBindCandidates) means no survey was measured yet for
/// this view, session and bindings: one is pending.
/// </summary>
public sealed record PortBindSurveyRead(PortBindSurvey? Survey, int AgeSeconds)
{
    /// <summary>Which completed measurement this is: two with the same facts differ here.</summary>
    public long Measurement { get; init; }

    /// <summary>Keeps the previous survey object while the facts are unchanged, so the panel's lists stay put.</summary>
    public PortBindSurveyRead Reusing(PortBindSurvey? previous) =>
        previous is not null && PortBindSurvey.SameFacts(previous, Survey) ? this with { Survey = previous } : this;
}

/// <summary>Host seam for Exchange set-up and port binding. Every write runs on the server scene.</summary>
public interface IExchangeBindHost
{
    /// <summary>Whether the native host is installed. Read from both the engine queue and the server scene.</summary>
    bool IsBindingAvailable { get; }

    /// <summary>
    /// The panel's set-up and bind view (the Exchange tab of an open panel) was shown (true) or hidden (false). The bind
    /// survey is measured only while it is shown: once as soon as it opens, then at most once per the host's survey
    /// interval. Hiding it stops the survey and drops the last result. Any thread; only records the state.
    /// </summary>
    void SetBindViewOpen(bool open);

    /// <summary>
    /// The player asked to refresh the list: while the view is open, the next refresh measures a survey whatever the
    /// interval. Ignored while it is closed. Any thread; only records the request.
    /// </summary>
    void RequestBindSurvey();

    /// <summary>
    /// The last survey of the containers within 50 m of the player and the state of each bound port, measured on the
    /// server scene for this world and session (D1, D2), with its age. The UI host calls this on the engine queue, and
    /// only while the bind view is open. Null while the view is closed or no survey was measured yet (pending). A
    /// container whose facts cannot be read is listed with unknown (null) facts or left out, never guessed.
    /// </summary>
    PortBindSurveyRead? CaptureBindCandidates(WorldLedger ledger, Guid sessionGeneration);

    /// <summary>
    /// On the server scene, recheck maySubmit and the same authority and settings as a trade, then set up the Exchange
    /// with the commodity's live item definition (D5: iron ore) at the displayed revision, anchoring the economy clock at
    /// the simulation time read there (<see cref="ExchangeBindCommands.SetUp"/>; no reading: refused NotReady). Publish the snapshot before invoking completed once, or pass null
    /// when the outcome is unknown. The host (R01 N1d, ExchangeHost) wakes the economy tick after an accepted set-up,
    /// before completing; the panel does not.
    /// </summary>
    void SubmitSetUp(ExchangeSetUpRequest request, Func<bool> maySubmit, Action<LedgerCommandResult?> completed);

    /// <summary>
    /// On the server scene, recheck maySubmit and the same authority and settings as a trade, measure a FRESH survey
    /// (never the panel's), then bind or rebind (<see cref="ExchangeBindCommands.Bind"/>). In a world with no Exchange
    /// the same command sets it up first, from the item definition and clock read now (ADR-010 amendment 11), and the
    /// host wakes the economy tick. No port I/O beyond the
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
    /// Set up the Exchange for the commodity itemDefinitionId (the host's live iron-ore definition, D5), anchoring the
    /// economy clock at elapsedSimulationMilliseconds, the host's simulation clock read on the server scene now.
    /// </summary>
    public static LedgerCommandResult SetUp(LedgerSessionState state, LedgerCaller caller, ExchangeSetUpRequest request,
        string itemDefinitionId, long elapsedSimulationMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(request);
        return state.SetUpExchange(new(caller, request.SessionGeneration, request.ExpectedRevision), itemDefinitionId,
            elapsedSimulationMilliseconds);
    }

    /// <summary>Bind or rebind from the host's fresh survey.</summary>
    public static PortBindResult Bind(LedgerSessionState state, LedgerCaller caller, PortBindRequest request, PortBindSurvey? survey,
        ExchangeSetUpFacts? setUp = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(request);
        return state.BindStationPort(new(caller, request.SessionGeneration, request.ExpectedRevision), request.StationId,
            request.PortKey, request.ReplacesPortKey, survey, setUp);
    }
}

/// <summary>The production default: no native host, so nothing is listed and every submission refuses NotReady.</summary>
internal sealed class UnavailableExchangeBindHost : IExchangeBindHost
{
    public static UnavailableExchangeBindHost Instance { get; } = new();

    private UnavailableExchangeBindHost() { }

    public bool IsBindingAvailable => false;

    public void SetBindViewOpen(bool open) { }

    public void RequestBindSurvey() { }

    public PortBindSurveyRead? CaptureBindCandidates(WorldLedger ledger, Guid sessionGeneration) => null;

    public void SubmitSetUp(ExchangeSetUpRequest request, Func<bool> maySubmit, Action<LedgerCommandResult?> completed) =>
        completed(new LedgerCommandResult(LedgerCommandRefusal.NotReady, null, null, null));

    public void SubmitBind(PortBindRequest request, Func<bool> maySubmit, Action<PortBindResult?> completed) =>
        completed(new PortBindResult(LedgerCommandRefusal.NotReady, PortBindRefusal.None, null, null, null, false));
}
