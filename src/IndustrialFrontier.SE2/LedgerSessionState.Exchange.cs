using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

// R01 N1a: the engine-free Exchange commands (ADR-010 decisions 1, 6 and 9). PLAYER BUILD: listed in PluginSources.props
// for both configurations. Nothing here names a native API: the host measures the port and passes PortBindFacts. The
// plugin wiring (bind flow, retail fact source) is later N1 work.

/// <summary>What the host knows about a station's CURRENT port when it asks to rebind (ADR-010 amendment, N1a).</summary>
public enum CurrentPortState
{
    /// <summary>The host could not tell. Refuses a rebind.</summary>
    Unknown,
    /// <summary>The bound container exists and holds no item stacks at all.</summary>
    Empty,
    /// <summary>The bound container can no longer be found (destroyed, ground down, or its grid gone).</summary>
    Missing,
    /// <summary>The bound container exists and holds at least one item stack.</summary>
    Occupied
}

/// <summary>
/// The host's facts about one candidate port, measured on the server scene in the bind's continuation. The ledger
/// stores none of them; they are used once and dropped (ADR-010 decision 6).
/// - PortKey binds the facts to the port they describe.
/// - IsStatic: the container's grid is static (spike S1: bind on static grids only).
/// - Writers: the isolation verdict (port eligibility rule (a)); only Isolated may bind.
/// - PlayerDistanceMeters: from the player's character, or the grid they control, to the port block.
/// - OtherPortDistances: the distance from this port to each port bound to ANOTHER station, keyed by that port's
///   PortKey; a null value (or no entry) means the host could not find that port. Null or empty when no other station
///   is bound. The ledger, which knows the bindings, decides which entries it needs; extra entries are ignored.
/// - CurrentPortKey and CurrentPort: for a rebind, the key of the station's current port as the host measured it, and
///   that port's state. CurrentPortKey must equal the current binding, so the state is never read from the new port.
///   Both are ignored for a first bind.
/// </summary>
public sealed record PortBindFacts(string PortKey, bool IsStatic, PortWriters Writers, double PlayerDistanceMeters,
    IReadOnlyDictionary<string, double?>? OtherPortDistances, string? CurrentPortKey, CurrentPortState CurrentPort)
{
    /// <summary>The player must be within this distance of the port to bind it, as for a trade.</summary>
    public const double MaxBindDistanceMeters = StationPresence.MaxTradeDistanceMeters;
    /// <summary>Two stations' ports must be at least this far apart, so the loop needs a haul.</summary>
    public const double MinPortSeparationMeters = 2_000;
}

/// <summary>What the host reads so a first bind can also set up the Exchange: the commodity's live item definition and the
/// simulation clock, as for SetUpExchange.</summary>
public sealed record ExchangeSetUpFacts(string ItemDefinitionId, long ElapsedSimulationMilliseconds);

/// <summary>
/// The outcome of BindStationPort. BindRefusal is set when Refusal is PortIneligible. Binding is the station's binding
/// after an accepted command; Rebound says it replaced an earlier one.
/// </summary>
public sealed record PortBindResult(LedgerCommandRefusal Refusal, PortBindRefusal BindRefusal, string? Error,
    LedgerSnapshot? Snapshot, PortBinding? Binding, bool Rebound, PortRefusalDiagnostics? Diagnostics = null,
    bool SetUp = false)
{
    public bool Accepted => Refusal == LedgerCommandRefusal.None;
}

public sealed partial class LedgerSessionState
{
    /// <summary>
    /// Sets up the Frontier Exchange in an Active, enabled world: one commodity, no bindings, the default clock, not
    /// paused, at the next revision. Refuses (publishing nothing) when an Exchange already exists, the item ID is not
    /// a definition GUID in canonical lower-case form, or the clock reading is out of range. The usual gate applies
    /// first: lifecycle, caller, environment, untested build, revision and quarantine.
    /// elapsedSimulationMilliseconds is the host's simulation clock now (the economy tick's own clock, IEconomyTickHost).
    /// The economy clock is ANCHORED here (ADR-010 amendment 7): in the same publish, the ledger Tick moves forward,
    /// without consumption, to the tick the clock is in, so time before the set-up is never caught up and the first
    /// tick falls on the next period boundary. A Tick already at or past it is left alone. No new ledger state: the
    /// anchor is the Tick itself.
    /// </summary>
    public LedgerCommandResult SetUpExchange(LedgerCommandContext context, string itemDefinitionId, long elapsedSimulationMilliseconds) =>
        ExecuteLedger(context, ledger => SetUpChecks(ledger, itemDefinitionId, elapsedSimulationMilliseconds));

    // SetUpExchange's checks and next ledger, shared with the first bind (ADR-010 amendment 11).
    private static (LedgerCommandRefusal, string?, WorldLedger?) SetUpChecks(WorldLedger ledger, string itemDefinitionId,
        long elapsedSimulationMilliseconds)
    {
        if (ledger.Exchange is not null) return Refusal(LedgerCommandRefusal.ExchangeAlreadySetUp);
        // Canonical lower-case "D" form only: every order and receipt must name the item with the same exact string.
        if (!Guid.TryParseExact(itemDefinitionId, "D", out var item) || item == Guid.Empty ||
            !string.Equals(item.ToString("D"), itemDefinitionId, StringComparison.Ordinal))
            return Refusal(LedgerCommandRefusal.DomainRejected, "An item definition ID is required.");
        if (elapsedSimulationMilliseconds is < 0 or > EconomyScheduler.MaxPlausibleElapsedMilliseconds)
            return Refusal(LedgerCommandRefusal.DomainRejected, "The game clock reading is out of range.");
        var exchange = WorldExchange.Create(itemDefinitionId);
        var anchor = elapsedSimulationMilliseconds / exchange.Clock.PeriodMilliseconds;
        var anchored = FrontierMarket.SkipAhead(ledger.State, Math.Max(0, anchor - ledger.State.Tick));
        if (!anchored.Success) return Refusal(LedgerCommandRefusal.DomainRejected, anchored.Error);
        return Next(ledger with { State = anchored.State, Exchange = exchange });
    }

    /// <summary>
    /// "Disable for new actions" (DESIGN 6.3): trades and ticks stop while Paused; the board and receipts stay
    /// readable, and binding stays allowed. Setting the value it already has is accepted and publishes nothing.
    /// </summary>
    public LedgerCommandResult SetExchangePaused(LedgerCommandContext context, bool paused) =>
        ExecuteLedger(context, ledger =>
        {
            if (ledger.Exchange is not { } exchange) return Refusal(LedgerCommandRefusal.ExchangeNotSetUp);
            return exchange.Paused == paused ? (LedgerCommandRefusal.None, null, null) : Next(ledger with { Exchange = exchange with { Paused = paused } });
        }, tradingCommand: false);

    /// <summary>
    /// Binds a station to a port container (ADR-010 decisions 1 and 6), or rebinds it, at the next revision; the binding
    /// records that revision as BoundAtRevision. Refuses, publishing nothing, when: no Exchange; an unknown station or
    /// an invalid key; the key is already a binding; the facts are missing, name another port (or, for a rebind, another
    /// current port) or hold an invalid value; the grid is not static; the port is not Isolated (Unknown refuses too); the
    /// player is over 50 m away; any other station's bound port is missing, or this port is under 2 km from it; or, for a
    /// rebind, the current port is neither empty nor missing. No other station bound: the separation does not apply.
    /// </summary>
    public LedgerCommandResult BindPort(LedgerCommandContext context, string stationId, string portKey, PortBindFacts? facts) =>
        ExecuteLedger(context, ledger => BindChecks(ledger, stationId, portKey, facts));

    /// <summary>
    /// R01 N1 binding: the player's Bind (replacesPortKey null) or Rebind (replacesPortKey = the current port the player
    /// saw) of the station to the container portKey, decided from the host's fresh survey under the writer lock. The
    /// usual gate comes first, exactly as for SetUpExchange and BindPort: lifecycle, session generation, caller and
    /// environment, untested build, revision and quarantine. Then: an Exchange, a known station, the bind-time rules
    /// (<see cref="PortBindRules.Evaluate"/>: D1, D2, D4, the 2 km separation; a refusal is PortIneligible with its
    /// <see cref="PortBindRefusal"/>), and N1a's BindPort checks again on the facts the rules produced. Accepted: the
    /// binding records the next revision as BoundAtRevision. Every refusal publishes nothing. No port I/O: the survey
    /// was measured by the host. Binding does not change the economy tick, so it does not wake it.
    /// With no Exchange and setUp given (ADR-010 amendment 11), the same command also sets the Exchange up, anchoring the
    /// economy clock: one publish for both, and a refused bind sets nothing up. The result's SetUp says it did.
    /// </summary>
    public PortBindResult BindStationPort(LedgerCommandContext context, string stationId, string portKey, string? replacesPortKey,
        PortBindSurvey? survey, ExchangeSetUpFacts? setUp = null)
    {
        var settingUp = false;
        var bindRefusal = PortBindRefusal.None;
        PortRefusalDiagnostics? diagnostics = null;
        var rebound = false;
        var result = ExecuteLedger(context, ledger =>
        {
            settingUp = false;
            if (ledger.Exchange is null)
            {
                if (setUp is null) return Refusal(LedgerCommandRefusal.ExchangeNotSetUp);
                var (refusal, error, next) = SetUpChecks(ledger, setUp.ItemDefinitionId, setUp.ElapsedSimulationMilliseconds);
                if (next is null) return Refusal(refusal, error);
                ledger = next;
                settingUp = true;
            }
            if (stationId is null || !ledger.State.Stations.Any(s => string.Equals(s.Id, stationId, StringComparison.Ordinal)))
                return Refusal(LedgerCommandRefusal.DomainRejected, "Unknown station.");
            var verdict = PortBindRules.Evaluate(ledger, stationId, replacesPortKey, survey?.Find(portKey), survey);
            if (!verdict.Eligible)
            {
                bindRefusal = verdict.Refusal;
                diagnostics = verdict.Diagnostics;
                return Refusal(LedgerCommandRefusal.PortIneligible, verdict.Refusal.ToString());
            }
            rebound = verdict.Rebind;
            return BindChecks(ledger, stationId, portKey, verdict.Facts);
        });
        var binding = result.Accepted
            ? result.Snapshot?.Ledger?.Exchange?.Ports.FirstOrDefault(p => string.Equals(p.StationId, stationId, StringComparison.Ordinal))
            : null;
        return new(result.Refusal, bindRefusal, result.Error, result.Snapshot, binding, result.Accepted && rebound, diagnostics,
            result.Accepted && settingUp);
    }

    // N1a's bind checks against the current ledger (see BindPort).
    private static (LedgerCommandRefusal, string?, WorldLedger?) BindChecks(WorldLedger ledger, string stationId, string portKey,
        PortBindFacts? facts)
    {
        if (ledger.Exchange is not { } exchange) return Refusal(LedgerCommandRefusal.ExchangeNotSetUp);
        if (!ledger.State.Stations.Any(s => string.Equals(s.Id, stationId, StringComparison.Ordinal)))
            return Refusal(LedgerCommandRefusal.DomainRejected, "Unknown station.");
        if (!IsPortKey(portKey)) return Refusal(LedgerCommandRefusal.DomainRejected, "A port key is required.");
        if (exchange.Ports.Any(p => string.Equals(p.PortKey, portKey, StringComparison.Ordinal)))
            return Refusal(LedgerCommandRefusal.PortAlreadyBound);
        var current = exchange.Ports.FirstOrDefault(p => string.Equals(p.StationId, stationId, StringComparison.Ordinal));
        var others = exchange.Ports.Where(p => !ReferenceEquals(p, current)).ToArray();
        if (facts is null || !string.Equals(facts.PortKey, portKey, StringComparison.Ordinal) || !Enum.IsDefined(facts.Writers) ||
            !Enum.IsDefined(facts.CurrentPort) || !Distance(facts.PlayerDistanceMeters) ||
            (current is not null && !string.Equals(facts.CurrentPortKey, current.PortKey, StringComparison.Ordinal)) ||
            others.Any(p => Separation(facts, p) is { } measured && !Distance(measured)))
            return Refusal(LedgerCommandRefusal.PortFactsUnknown);
        if (!facts.IsStatic) return Refusal(LedgerCommandRefusal.PortNotStatic);
        if (facts.Writers != PortWriters.Isolated) return Refusal(LedgerCommandRefusal.PortNotIsolated);
        if (facts.PlayerDistanceMeters > PortBindFacts.MaxBindDistanceMeters) return Refusal(LedgerCommandRefusal.PortTooFar);
        // Every other station's bound port must be found and at least 2 km away. One missing port refuses, whatever
        // the others measure.
        if (others.Any(p => Separation(facts, p) is null)) return Refusal(LedgerCommandRefusal.OtherPortMissing);
        if (others.Any(p => Separation(facts, p) < PortBindFacts.MinPortSeparationMeters))
            return Refusal(LedgerCommandRefusal.PortTooClose);
        if (current is not null && facts.CurrentPort is not (CurrentPortState.Empty or CurrentPortState.Missing))
            return Refusal(LedgerCommandRefusal.PortNotEmpty);
        if (ledger.Revision == long.MaxValue) return Refusal(LedgerCommandRefusal.RevisionExhausted);
        var binding = new PortBinding(stationId, portKey, ledger.Revision + 1);
        PortBinding[] ports = current is null
            ? [.. exchange.Ports, binding]
            : exchange.Ports.Select(p => ReferenceEquals(p, current) ? binding : p).ToArray();
        return Next(ledger with { Exchange = exchange with { Ports = ports } });
    }

    // One Exchange command under the writer lock: the usual gate (Active required, revision checked), then the command's
    // own checks against the current ledger. It returns a refusal, or the next ledger (Revision not yet raised), or
    // neither for an accepted no-op. The candidate is validated before the trial encode, so a model bug refuses instead of
    // throwing; a refusal at any step leaves the published snapshot unchanged.
    // tradingCommand (default): also refused by ExchangePaused (R01 D2); SetExchangePaused passes false.
    private LedgerCommandResult ExecuteLedger(LedgerCommandContext context,
        Func<WorldLedger, (LedgerCommandRefusal Refusal, string? Error, WorldLedger? Next)> command, bool tradingCommand = true)
    {
        lock (writer)
        {
            var snapshot = current;
            var refusal = Gate(snapshot, LedgerSessionMode.Active, context, exchange: tradingCommand);
            if (refusal != LedgerCommandRefusal.None) return Refuse(refusal, snapshot);
            var ledger = snapshot!.Ledger!;
            var (commandRefusal, error, next) = command(ledger);
            if (commandRefusal != LedgerCommandRefusal.None) return Refuse(commandRefusal, snapshot, error);
            if (next is null) return new(LedgerCommandRefusal.None, null, snapshot, null);
            if (ledger.Revision == long.MaxValue) return Refuse(LedgerCommandRefusal.RevisionExhausted, snapshot);
            next = next with { Revision = ledger.Revision + 1 };
            try { WorldLedgerCodec.Validate(next); }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
            {
                return Refuse(LedgerCommandRefusal.DomainRejected, snapshot, ex.Message);
            }
            return Publish(snapshot, next, null);
        }
    }

    private static (LedgerCommandRefusal, string?, WorldLedger?) Refusal(LedgerCommandRefusal refusal, string? error = null) =>
        (refusal, error, null);

    private static (LedgerCommandRefusal, string?, WorldLedger?) Next(WorldLedger next) => (LedgerCommandRefusal.None, null, next);

    private static bool Distance(double meters) => double.IsFinite(meters) && meters >= 0;

    private static double? Separation(PortBindFacts facts, PortBinding other) =>
        facts.OtherPortDistances is { } distances && distances.TryGetValue(other.PortKey, out var meters) ? meters : null;

    // The ledger's opaque key rule (Core StationExchange.IsKey): 1..256 chars, no control or white space. PortKey.cs is
    // the host's format for container ports; the ledger accepts any key so a native station could fill it (ADR-010).
    private static bool IsPortKey(string? key) => key is { Length: > 0 and <= StationExchange.MaxKeyLength } &&
        !key.Any(char.IsControl) && !key.Any(char.IsWhiteSpace);
}
