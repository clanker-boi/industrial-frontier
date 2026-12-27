using IndustrialFrontier.Core;
using Keen.VRage.Core.Game.Systems;

namespace IndustrialFrontier.SE2.Plugin;

// R01 N1d: the ONE piece of the Exchange host that names the game. PLAYER BUILD: listed in PluginSources.props for both
// configurations. ExchangeHost (N1d) owns dispatch, authority, gating, caching and the economy wake; a provider only
// measures. The plugin selects the retail provider (ExchangePortNative.cs, both builds since v0.2.0); the doubles keep the
// unavailable one (docs/releases/R01.md, "Host wiring (phase N1d)").

/// <summary>
/// The native facts the Exchange host needs, for one server session. ExchangePortNative.cs implements it. Contract:
/// - <see cref="IsAvailable"/> is a per-process capability (the retail adapter is compiled in and its API matched), read
///   once when the panel is created and again before every submission, from the engine queue or the server scene. It
///   must be cheap and must not touch a session. False means the host is never constructed: read-only, as today.
/// - Every other member is called ONLY on <paramref name="server"/>'s server scene thread (the host checks
///   Scene.IsCurrentThreadDCS() first), synchronously, inside the host's one continuation. None may post work, block,
///   or keep a runtime handle past the call. Each may throw; the host treats a throw as "unknown" (null), reports it
///   once per call site and never retries a submission.
/// - A fact the provider cannot read is null or an unknown value, never a guess (AGENTS.md: unknown never authorizes).
/// </summary>
internal interface IExchangePortProvider
{
    /// <summary>Whether the retail adapter is present. Any thread; no session access; never throws.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// The live item definition id of the Exchange commodity, iron ore (owner decision D5), in the form the ledger and
    /// <see cref="PortItemTraits.DefinitionId"/> use. Null when the definition cannot be read. Used only by Set up.
    /// </summary>
    string? CommodityDefinitionId(Session server);

    /// <summary>
    /// The binding-scoped port adapter for one bound <paramref name="portKey"/> (PortKey.cs, <c>port1/...</c>), or null
    /// when no container answers to the key. Its <see cref="IPortInventory.Observe"/> must only read and must report every
    /// fact of the <see cref="PortObservation"/> contract (StationPort.cs), including the isolation verdict, from the
    /// engine's own answer at that instant. Observe is also called outside a trade, read-only, to refresh the panel's
    /// port facts. <see cref="IPortInventory.Apply"/> is called at most once per trade, only by
    /// LedgerSessionState.ApplyStationTrade after PortPreflight, and returns the engine's reported moved amount.
    /// </summary>
    IPortInventory? PortFor(Session server, string portKey);

    /// <summary>
    /// The distance from the local player's character, or the grid they control, to the block behind
    /// <paramref name="portKey"/> (spike S4), with <see cref="StationPresence.PortKey"/> equal to the key measured.
    /// Null when either position cannot be read. Never cached across calls.
    /// </summary>
    StationPresence? MeasurePresence(Session server, string portKey);

    /// <summary>
    /// The bind survey (owner decisions D1, D2, D4; ExchangeBinding.cs): every container within
    /// <see cref="PortBindSurvey.MaxCandidateDistanceMeters"/> of the player with its facts, and the state of each port
    /// in <paramref name="exchange"/>.Ports. Null when nothing could be measured. Bounded: the host calls it only while the
    /// panel's bind view is open (opt-in on, Exchange set up), once when it opens or the player refreshes and otherwise at
    /// most once per ExchangeHost.SurveyInterval (5 s), and once per Bind. Never while the panel or its Exchange tab is closed.
    /// </summary>
    PortBindSurvey? SurveyBindCandidates(Session server, WorldExchange exchange);

    /// <summary>
    /// The raw conveyor facts of the container behind <paramref name="portKey"/>, for a refused trade's diagnostics only.
    /// Null when unreadable. Read-only; called only after a refusal.
    /// </summary>
    PortConveyorFacts? ConveyorFacts(Session server, string portKey) => null;

    /// <summary>The bound port's status for the panel (PortStatus.cs), also for a port that cannot be observed (missing,
    /// still loading). Display only. Null when unreadable.</summary>
    PortStatus? StatusFor(Session server, string portKey) => null;
}

/// <summary>
/// The fallback provider (doubles, and any build without the retail reader): not available, so <see cref="ExchangeHost.ForProvider"/> builds no host and the
/// panel keeps its unavailable defaults (read-only, "trading unavailable"). Its members are never reached, and fail closed.
/// </summary>
internal sealed class UnavailableExchangePortProvider : IExchangePortProvider
{
    public static UnavailableExchangePortProvider Instance { get; } = new();

    private UnavailableExchangePortProvider() { }

    public bool IsAvailable => false;

    public string? CommodityDefinitionId(Session server) => null;

    public IPortInventory? PortFor(Session server, string portKey) => null;

    public StationPresence? MeasurePresence(Session server, string portKey) => null;

    public PortBindSurvey? SurveyBindCandidates(Session server, WorldExchange exchange) => null;
}
