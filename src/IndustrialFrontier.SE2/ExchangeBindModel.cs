using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

// R01 N1 binding: the Exchange tab's "Set up ports" workflow, engine-free. PLAYER BUILD: listed in PluginSources.props.
// The panel owns it on the UI thread; the host (IExchangeBindHost) owns every measurement and write.

/// <summary>
/// What the panel captured for the set-up section. Enabled is the IFExchangeTrading opt-in. Survey is the host's last
/// survey with its age, or null while none was measured yet for the open view (pending).
/// </summary>
internal sealed record ExchangeBindInput(WorldLedger? Ledger, Guid SessionGeneration, PortBindSurveyRead? Survey, bool Enabled,
    bool Available, LedgerCommandRefusal Blocked)
{
    internal static readonly ExchangeBindInput Empty = new(null, Guid.Empty, null, false, false, LedgerCommandRefusal.NotReady);
}

internal sealed record ExchangeBindStation(string Id, string Name, string? PortKey);

/// <summary>One listed container and its verdict for the selected station. Refusal is the player message, if any.</summary>
internal sealed record ExchangeBindRow(string PortKey, string Label, bool Eligible, string? Refusal,
    PortRefusalDiagnostics? Diagnostics = null, string? PlainReason = null);

internal enum ExchangeBindStage { None, ConfirmSetUp, ConfirmBind, Submitting }

/// <param name="milliseconds">A monotonic millisecond clock for the completion timeout (default Environment.TickCount64).</param>
internal sealed class ExchangeBindModel(Func<long>? milliseconds = null)
{
    private readonly Func<long> clock = milliseconds ?? (static () => Environment.TickCount64);
    private long submittedAt;
    private ExchangeBindInput input = ExchangeBindInput.Empty;
    private ExchangeSetUpRequest? setUp;
    private PortBindRequest? bind;
    private WorldExchange? offeredExchange; // the Exchange as the panel showed it when the confirmation was offered
    private PortStatus? offeredStatus; // the crate's status the bind confirmation was worded for

    /// <summary>
    /// Shown when a bind came back stale but the binding state is unchanged (an economy tick or a trade published a
    /// revision), and the same bind is offered again.
    /// </summary>
    internal const string LedgerMovedOn =
        "The ledger updated just as you applied, so nothing was bound. The port and station are unchanged: select Apply again.";

    public IReadOnlyList<ExchangeBindStation> Stations { get; private set; } = [];
    /// <summary>Only the containers that would bind right now. A refused container is never listed here (owner decision:
    /// "if I can't choose them, they should not be in the list"); the server-side refusal stays the authority at bind time.</summary>
    public IReadOnlyList<ExchangeBindRow> Candidates { get; private set; } = [];

    /// <summary>The nearby containers that cannot be ports, each with its reason in plain words. Read-only, never pickable.
    /// Empty while the session is still settling (the settle message is shown instead).</summary>
    public IReadOnlyList<ExchangeBindRow> Hidden { get; private set; } = [];

    /// <summary>The first minute after loading: what the host reads about a crate is not trusted yet, so nothing can be bound until then.</summary>
    public bool Settling => Visible && !SetUpRequired && Survey is { Settling: true };

    /// <summary>"Checking connections… Ready in 34 s.", counted down from the survey's session age and the list's age.</summary>
    public string SettlingText => PortStatusText.Checking(SettleSecondsLeft is { } left
        ? Math.Max(1, (int)Math.Ceiling(left)) : null);

    private double? SettleSecondsLeft => Survey is { SettleWindowSeconds: { } window, SessionAgeSeconds: { } age }
        ? window - age - input.Survey!.AgeSeconds : null;

    /// <summary>The one small line above the read-only list, or empty when nothing is hidden.</summary>
    public string HiddenSummary => Hidden.Count == 0 ? string.Empty : Hidden.Count == 1
        ? "1 nearby container can't be a port."
        : FormattableString.Invariant($"{Hidden.Count} nearby containers can't be ports.");

    public bool HiddenExpanded { get; private set; }

    public void ToggleHidden() => HiddenExpanded = !HiddenExpanded;

    /// <summary>The expanded "Why?" text: one line per hidden container with its reason.</summary>
    public string HiddenText => !HiddenExpanded || Hidden.Count == 0 ? string.Empty
        : string.Join(Environment.NewLine, Hidden.Select(r => $"{r.Label}: {r.PlainReason}"));
    public string? SelectedStationId { get; private set; }
    public string? SelectedPortKey { get; private set; }
    public ExchangeBindStage Stage { get; private set; }
    public string Prompt { get; private set; } = string.Empty;
    public string Status { get; private set; } = string.Empty;

    private PortRefusalDiagnostics? lastRefusal; // the last bind the host refused (a completion), until the player moves on

    /// <summary>
    /// The facts behind the refusal the panel is showing: the last refused bind, else the selected container's own verdict.
    /// Null when nothing is refused. Read-only.
    /// </summary>
    public PortRefusalDiagnostics? CurrentDiagnostics => lastRefusal ?? SelectedCandidate?.Diagnostics;

    /// <summary>The refusal on show plus every hidden container's, for "Copy diagnostics" (at most 6 blocks).</summary>
    public IReadOnlyList<PortRefusalDiagnostics> CopyableDiagnostics => new[] { lastRefusal }
        .Concat(Hidden.Select(h => h.Diagnostics)).Where(d => d is not null).Select(d => d!).Take(6).ToArray();

    /// <summary>"Reason: &lt;code&gt;" for the refusal the panel is showing, or empty.</summary>
    public string ReasonLine => CurrentDiagnostics is { } d ? "Reason: " + d.Code : string.Empty;

    /// <summary>
    /// The section shows only with the Exchange opt-in on, a native host installed and a ledger loaded. The production
    /// default host is unavailable, so a Player build shows nothing until N1c lands.
    /// </summary>
    public bool Visible => input is { Enabled: true, Available: true, Ledger: not null };

    public string? ReadOnlyReason => !Visible ? null : ExchangeRefusalMessages.ForLedger(input.Blocked) ??
        (input.SessionGeneration == Guid.Empty ? ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.NotReady) : null);

    public bool SetUpRequired => Visible && input.Ledger!.Exchange is null;

    /// <summary>No survey was measured yet since the view opened (or the bindings changed): one is on its way.</summary>
    public bool SurveyPending => Visible && !SetUpRequired && input.Survey is null;

    /// <summary>The host could not list nearby containers (it failed or returned nothing), as opposed to listing none.</summary>
    public bool SurveyUnavailable => Visible && !SetUpRequired && input.Survey is { Survey: null };

    /// <summary>When the list shown was measured; empty while none is shown. The host re-measures it every few seconds.</summary>
    public string SurveyAge => !Visible || SetUpRequired || input.Survey is not { } read ? string.Empty
        : read.AgeSeconds <= 0 ? "Nearby containers listed just now."
        : FormattableString.Invariant($"Nearby containers listed {read.AgeSeconds} s ago.");

    private PortBindSurvey? Survey => input.Survey?.Survey;

    private bool Editable => Visible && ReadOnlyReason is null && input.Ledger!.Mode == WorldLedgerMode.Active &&
        Stage == ExchangeBindStage.None;

    public bool CanSetUp => Editable && input.Ledger!.Exchange is null;

    public ExchangeBindStation? SelectedStation => Stations.FirstOrDefault(s => s.Id == SelectedStationId);

    public ExchangeBindRow? SelectedCandidate => Candidates.FirstOrDefault(c => c.PortKey == SelectedPortKey);

    public bool CanBind => Editable && SelectedStation is { PortKey: null } && SelectedCandidate is { Eligible: true };

    public bool CanRebind => Editable && SelectedStation is { PortKey: not null } && SelectedCandidate is { Eligible: true };

    public void Apply(ExchangeBindInput updated)
    {
        if (updated == input) return;
        var previous = input;
        input = updated;
        if (previous.SessionGeneration != updated.SessionGeneration ||
            previous.Ledger?.WorldBindingId != updated.Ledger?.WorldBindingId)
        {
            Reset();
            lastRefusal = null;
            SelectedStationId = null;
            SelectedPortKey = null;
            Status = string.Empty;
        }

        Stations = updated.Ledger is { Exchange: { } exchange } ledger
            ? ledger.State.Stations.Select(s => new ExchangeBindStation(s.Id, Label(s.Name, s.Id),
                exchange.Ports.FirstOrDefault(p => p.StationId == s.Id)?.PortKey)).ToArray()
            : [];
        if (SelectedStation is null) SelectedStationId = Stations.FirstOrDefault()?.Id;
        Evaluate();

        // The economy publishes a revision every period (tick, prices, stock), and a trade publishes one too (receipts).
        // When nothing the confirmation depends on changed, carry the request to the new revision instead of cancelling it: the panel now shows this revision,
        // the candidate was just re-evaluated against it, and the host still re-measures and rechecks on submit.
        if (updated.Ledger is { } current && BindingStateUnchanged(offeredExchange, current))
        {
            if (Stage == ExchangeBindStage.ConfirmSetUp && setUp is { } offeredSetUp && current.Revision > offeredSetUp.ExpectedRevision)
                setUp = offeredSetUp with { ExpectedRevision = current.Revision };
            if (Stage == ExchangeBindStage.ConfirmBind && bind is { } offeredBind && current.Revision > offeredBind.ExpectedRevision)
                bind = offeredBind with { ExpectedRevision = current.Revision };
        }

        var stale = Stage switch
        {
            ExchangeBindStage.ConfirmSetUp => !Visible || ReadOnlyReason is not null || setUp?.ExpectedRevision != updated.Ledger?.Revision ||
                updated.Ledger?.Exchange is not null,
            ExchangeBindStage.ConfirmBind => !Visible || ReadOnlyReason is not null || bind?.ExpectedRevision != updated.Ledger?.Revision ||
                SelectedCandidate is not { Eligible: true } || bind!.PortKey != SelectedPortKey || bind.StationId != SelectedStationId,
            _ => false
        };
        if (stale)
        {
            Status = Stage == ExchangeBindStage.ConfirmSetUp
                ? "The Exchange changed. Review it again before setting it up."
                : "The Exchange changed. Review the port again before confirming.";
            Reset();
        }
        else if (Stage == ExchangeBindStage.ConfirmBind)
        {
            // The confirmation says whether the port will trade. If that changed, it must be read and confirmed again;
            // if only its details did (another linked block's name), the wording follows.
            if (SameStatus(offeredStatus, SelectedStatus)) Prompt = BindPrompt();
            else
            {
                Reset();
                Status = CrateChanged;
            }
        }
    }

    private const string CrateChanged = "The crate's connections changed. Review the port again before confirming.";

    private PortStatus? SelectedStatus => Survey?.Find(SelectedPortKey) is { } candidate ? StatusOf(candidate) : null;

    private static bool SameStatus(PortStatus? a, PortStatus? b) => (a?.Kind, a?.Reason) == (b?.Kind, b?.Reason);

    public void SelectStation(string? stationId)
    {
        if (Stage != ExchangeBindStage.None || stationId == SelectedStationId || Stations.All(s => s.Id != stationId)) return;
        SelectedStationId = stationId;
        SelectedPortKey = null;
        lastRefusal = null;
        Status = string.Empty;
        Evaluate();
    }

    public void SelectCandidate(string? portKey)
    {
        if (Stage != ExchangeBindStage.None) return;
        SelectedPortKey = Candidates.Any(c => c.PortKey == portKey) ? portKey : null;
        lastRefusal = null;
        Status = string.Empty;
    }

    public void OfferSetUp()
    {
        if (!CanSetUp) return;
        setUp = new(input.SessionGeneration, input.Ledger!.Revision);
        offeredExchange = input.Ledger.Exchange;
        Stage = ExchangeBindStage.ConfirmSetUp;
        Status = string.Empty;
        Prompt = "Set up the Frontier Exchange in this world? The stations will trade iron ore. Next, bind a cargo " +
            "container as each station's port.";
    }

    public void OfferBind()
    {
        if (!CanBind && !CanRebind) return;
        var station = SelectedStation!;
        var candidate = SelectedCandidate!;
        bind = new(input.SessionGeneration, input.Ledger!.Revision, station.Id, candidate.PortKey, station.PortKey);
        offeredExchange = input.Ledger.Exchange;
        Stage = ExchangeBindStage.ConfirmBind;
        Status = string.Empty;
        offeredStatus = SelectedStatus;
        Prompt = BindPrompt();
    }

    private string BindPrompt()
    {
        var station = SelectedStation!;
        var name = NameOf(SelectedPortKey!);
        var prompt = station.PortKey is null
            ? $"Bind {name} as the port of {station.Name}? Keep it free of conveyors: trades move iron ore in and out of it."
            : $"Rebind {station.Name} to {name}? The old container is no longer its port; anything in it stays where it is.";
        // Bound is not Ready: say so before the player commits (ADR-010 amendment 9).
        return SelectedStatus is { Kind: not PortStatusKind.Ready } paused ? prompt + " " + PortStatusText.ForPort(paused) : prompt;
    }

    public void Cancel()
    {
        if (Stage is ExchangeBindStage.ConfirmSetUp or ExchangeBindStage.ConfirmBind) Reset();
    }

    public ExchangeSetUpRequest? BeginSetUp()
    {
        if (Stage != ExchangeBindStage.ConfirmSetUp || setUp is null) return null;
        Stage = ExchangeBindStage.Submitting;
        submittedAt = clock();
        Prompt = string.Empty;
        Status = "Setting up the Exchange…";
        return setUp;
    }

    public PortBindRequest? BeginBind()
    {
        if (Stage != ExchangeBindStage.ConfirmBind || bind is null) return null;
        Stage = ExchangeBindStage.Submitting;
        submittedAt = clock();
        Prompt = string.Empty;
        Status = bind.Rebind ? "Rebinding the port…" : "Binding the port…";
        return bind;
    }

    /// <summary>
    /// Called on the panel's refresh tick. A set-up or bind whose completion has not arrived within
    /// <see cref="ExchangeTabModel.CompletionTimeoutMilliseconds"/> stops waiting and asks the player to check the refreshed
    /// Exchange. Nothing is resubmitted. A completion that arrives later no longer matches and is ignored; the refreshed
    /// ledger shows what happened, and a new request is checked against the current revision. Returns whether anything changed.
    /// </summary>
    public bool Expire()
    {
        if (Stage != ExchangeBindStage.Submitting ||
            clock() - submittedAt < ExchangeTabModel.CompletionTimeoutMilliseconds) return false;
        var setUpTimedOut = setUp is not null;
        Reset();
        Status = setUpTimedOut
            ? "No set-up outcome was received in time. Check the refreshed Exchange."
            : "No binding outcome was received in time. Check the station's port in the refreshed list.";
        return true;
    }

    public void CompleteSetUp(ExchangeSetUpRequest submitted, LedgerCommandResult? result)
    {
        if (Stage != ExchangeBindStage.Submitting || !ReferenceEquals(setUp, submitted)) return;
        Reset();
        Status = result switch
        {
            null => "No set-up outcome was received. Check the refreshed Exchange.",
            { Accepted: true } => "The Frontier Exchange is set up. Bind a port to each station.",
            { Refusal: LedgerCommandRefusal.StaleRevision } => "The Exchange changed. Review it again before setting it up.",
            _ => ExchangeRefusalMessages.ForLedger(result.Refusal, result.Error)!
        };
    }

    public void CompleteBind(PortBindRequest submitted, PortBindResult? result)
    {
        if (Stage != ExchangeBindStage.Submitting || !ReferenceEquals(bind, submitted)) return;
        var offered = offeredExchange;
        var status = offeredStatus;
        Reset();
        lastRefusal = result is { Accepted: false, Diagnostics: { } refused } ? refused : null;
        // Refused only because a revision (an economy tick or a trade) published between Apply and the server scene, and the panel (refreshed
        // before this completion) still shows the same bindings and an eligible selection: offer the same bind again at
        // the current revision. Nothing is resubmitted without the player's Apply.
        if (result is { Refusal: LedgerCommandRefusal.StaleRevision, Accepted: false } && input.Ledger is { } current &&
            current.Revision > submitted.ExpectedRevision && BindingStateUnchanged(offered, current) && Editable &&
            SelectedStationId == submitted.StationId && SelectedPortKey == submitted.PortKey &&
            SelectedStation?.PortKey == submitted.ReplacesPortKey && SelectedCandidate is { Eligible: true } &&
            SameStatus(status, SelectedStatus))
        {
            bind = submitted with { ExpectedRevision = current.Revision };
            offeredExchange = offered;
            offeredStatus = status;
            Prompt = BindPrompt();
            Stage = ExchangeBindStage.ConfirmBind;
            Status = LedgerMovedOn;
            return;
        }
        var station = Stations.FirstOrDefault(s => s.Id == submitted.StationId)?.Name ?? submitted.StationId;
        Status = result switch
        {
            null => "No binding outcome was received. Check the station's port in the refreshed list.",
            { Accepted: true, Binding: { } binding } when binding.StationId == submitted.StationId && binding.PortKey == submitted.PortKey =>
                $"{(result.Rebound ? "Rebound" : "Bound")} {station} to {NameOf(submitted.PortKey)}.",
            { Accepted: true } => "Check the station's port in the refreshed list.",
            { Refusal: LedgerCommandRefusal.StaleRevision } => "The Exchange changed. Review the port again before confirming.",
            _ => ExchangeRefusalMessages.ForBindResult(result)!
        };
        if (result is { Accepted: true }) SelectedPortKey = null;
    }

    private void Reset()
    {
        setUp = null;
        bind = null;
        offeredExchange = null;
        offeredStatus = null;
        Stage = ExchangeBindStage.None;
        Prompt = string.Empty;
    }

    /// <summary>
    /// Whether the binding state is unchanged since the confirmation was offered: the ledger is still active with nothing
    /// pending, and the Exchange is still absent (set-up) or has the same commodity, pause state and port bindings.
    /// Ticks, prices, stock and receipts (economy ticks and trades) may differ; none of them decides a set-up or a bind.
    /// </summary>
    private static bool BindingStateUnchanged(WorldExchange? offered, WorldLedger current) =>
        current is { Mode: WorldLedgerMode.Active, Pending: null } && (offered, current.Exchange) switch
        {
            (null, null) => true,
            ({ } before, { } now) => before.ItemDefinitionId == now.ItemDefinitionId && before.Paused == now.Paused &&
                before.Ports.SequenceEqual(now.Ports),
            _ => false
        };

    private void Evaluate()
    {
        var survey = Survey;
        if (input.Ledger is not { Exchange: not null } ledger || SelectedStation is not { } station || survey?.Candidates is not { } listed)
        {
            Candidates = [];
            Hidden = [];
            HiddenExpanded = false;
            SelectedPortKey = null;
            return;
        }

        var rows = listed.Where(c => c is not null).OrderBy(c => c.DistanceMeters).ThenBy(c => c.PortKey, StringComparer.Ordinal)
            .Select(c =>
            {
                // A key listed twice is ambiguous: Find refuses it, so the row says so.
                var verdict = PortBindRules.Evaluate(ledger, station.Id, station.PortKey, survey.Find(c.PortKey), survey);
                var distance = double.IsFinite(c.DistanceMeters) ? FormattableString.Invariant($"{c.DistanceMeters:N0} m") : "distance unknown";
                var name = $"{Label(c.DisplayName, "Container")} · {distance}";
                return new ExchangeBindRow(c.PortKey, $"{name} · {PortBindRules.ContentsLabel(c.Contents)}" + (verdict.Eligible ? StatusSuffix(c) : ""), verdict.Eligible,
                    verdict.Eligible ? null : Words(verdict.Refusal, c, station, survey),
                    verdict.Eligible ? null : verdict.Diagnostics,
                    verdict.Eligible ? null : PlainWords(verdict.Refusal, c, station, survey));
            }).ToArray();
        Candidates = rows.Where(r => r.Eligible).ToArray();
        // While settling nothing can be bound: the settle message, not a list of refusals.
        Hidden = survey.Settling ? [] : rows.Where(r => !r.Eligible).ToArray();
        if (Hidden.Count == 0) HiddenExpanded = false;
        if (SelectedCandidate is null) SelectedPortKey = null;
    }

    // What the crate's status would be as a port, from the survey's own facts. Only asked of a crate that can be bound, so
    // of a settled survey: it is never "checking".
    private static PortStatus StatusOf(PortBindCandidate candidate) => PortStatus.From(PortStatusFacts.From(
        PortBindRules.Writers(candidate), candidate.Conveyor, settling: false, secondsLeft: null));

    // Only a crate that could trade now is "eligible"; the others bind as a paused port.
    private static string StatusSuffix(PortBindCandidate candidate) =>
        StatusOf(candidate).Kind == PortStatusKind.Ready ? " · eligible" : " · trading paused";

    // The one message for a refusal, with what the survey knows: the crate's links, the other port's distance, the names.
    private string? Words(PortBindRefusal refusal, PortBindCandidate candidate, ExchangeBindStation station, PortBindSurvey survey) =>
        refusal switch
        {
            PortBindRefusal.TooClose => ExchangeRefusalMessages.TooClose((candidate.BoundPortDistances ?? new Dictionary<string, double?>())
                .Where(d => d.Key != station.PortKey && d.Value is < PortBindFacts.MinPortSeparationMeters)
                .Select(d => d.Value).DefaultIfEmpty(null).Min()),
            PortBindRefusal.AlreadyBound => ExchangeRefusalMessages.AlreadyBound(
                Stations.FirstOrDefault(s => s.PortKey == candidate.PortKey)?.Name),
            // The current port's name is only known when it is one of the nearby containers.
            PortBindRefusal.CurrentPortNotEmpty => ExchangeRefusalMessages.CurrentPortNotEmpty(station.Name,
                survey.Find(station.PortKey)?.DisplayName is { } crate ? Label(crate, "container") : null),
            _ => ExchangeRefusalMessages.ForBind(refusal)
        };

    // The "Why?" list's line: the full words where section 4.5 has them, else the short reason.
    private string PlainWords(PortBindRefusal refusal, PortBindCandidate candidate, ExchangeBindStation station, PortBindSurvey survey) =>
        refusal is PortBindRefusal.NotStatic or PortBindRefusal.LootContainer or PortBindRefusal.TooClose or
            PortBindRefusal.AlreadyBound or PortBindRefusal.TooFar or PortBindRefusal.CurrentPortNotEmpty
            ? Words(refusal, candidate, station, survey)! : ExchangeRefusalMessages.PlainBindReason(refusal);

    private string NameOf(string portKey) =>
        Survey?.Find(portKey) is { } candidate ? Label(candidate.DisplayName, "the container") : "the container";

    private static string Label(string? name, string fallback)
    {
        var label = new string((name ?? string.Empty).Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return label.Length == 0 ? fallback : label.Length > 64 ? label[..64] : label;
    }
}
