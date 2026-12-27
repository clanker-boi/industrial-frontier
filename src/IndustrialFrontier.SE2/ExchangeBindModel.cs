using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2;

// R01 N1 binding and R02 slice 2 (the port card, one-click bind): the Exchange tab's "Set up ports" section, engine-free. PLAYER BUILD: listed in PluginSources.props.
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

/// <summary>One listed container and its verdict for the selected station. Refusal is the player message, if any.
/// Status is its live port status (PortStatus.cs).</summary>
internal sealed record ExchangeBindRow(string PortKey, string Label, bool Eligible, string? Refusal,
    PortRefusalDiagnostics? Diagnostics = null, string? PlainReason = null, PortStatus? Status = null);

internal enum ExchangeBindStage { None, Submitting }

/// <param name="milliseconds">A monotonic millisecond clock for the completion timeout (default Environment.TickCount64).</param>
internal sealed class ExchangeBindModel(Func<long>? milliseconds = null)
{
    private readonly Func<long> clock = milliseconds ?? (static () => Environment.TickCount64);
    private long submittedAt;
    private long rearmAt = long.MinValue; // a click or key press that began before this does not count
    private ExchangeBindRow? held; // the crate on the card: it stays until it cannot be picked, whatever ranks higher
    private string? heldStationId;
    private string? heldPortKey; // the station's port when the card was made
    private long? missedIn; // the one measurement so far that did not have the held crate
    private (string Station, bool Move)? shownAction; // what the button last did: a change starts the guard
    private bool stationChosen; // the player picked the station; else the card follows the first station without a port
    private ExchangeBindInput input = ExchangeBindInput.Empty;
    private PortBindRequest? bind;
    private string submittedName = string.Empty; // the crate's name as the card showed it
    private WorldExchange? offeredExchange; // the Exchange as the panel showed it when the request was made

    /// <summary>A press this soon after an outcome or a change of the card is ignored: it was aimed at what was there before.</summary>
    internal const int RepeatGuardMilliseconds = 1_000;

    /// <summary>
    /// Shown when a bind came back stale but the binding state is unchanged (an economy tick or a trade published a
    /// revision). Nothing is resubmitted.
    /// </summary>
    internal const string LedgerMovedOn =
        "The ledger updated just as you clicked, so nothing was bound. Select the button again.";

    internal const string ExchangeChanged = "The Exchange changed, so nothing was bound. Check the card and select again.";

    public IReadOnlyList<ExchangeBindStation> Stations { get; private set; } = [];
    /// <summary>
    /// Only the containers that would bind right now, in the order they are suggested (section 4.4): Ready first, then
    /// ones the player named, then empty ones, then the nearest. A refused container is never listed here (owner decision:
    /// "if I can't choose them, they should not be in the list"); the server-side refusal stays the authority at bind time.
    /// </summary>
    public IReadOnlyList<ExchangeBindRow> Candidates { get; private set; } = [];

    /// <summary>The nearby containers that cannot be ports, each with its reason in plain words. Read-only, never pickable.
    /// Empty while nothing is bindable only because the session is still settling.</summary>
    public IReadOnlyList<ExchangeBindRow> Hidden { get; private set; } = [];

    /// <summary>The first minute after loading, with no container bindable yet.</summary>
    public bool Settling => Visible && Survey is { Settling: true } && Candidates.Count == 0;

    /// <summary>"Checking connections… Ready in 34 s.", counted down from the survey's session age and the list's age.</summary>
    public string SettlingText => PortStatusText.Checking(SettleSecondsLeft is { } left
        ? Math.Max(1, (int)Math.Ceiling(left)) : null);

    private double? SettleSecondsLeft => Survey is { SettleWindowSeconds: { } window, SessionAgeSeconds: { } age }
        ? window - age - input.Survey!.AgeSeconds : null;


    /// <summary>
    /// The container the card shows: the player's choice, else the suggestion, held while it can be picked. Kept through a
    /// pending or failed survey and through one listing without it, but not bindable then. Null when there is none.
    /// </summary>
    public ExchangeBindRow? Card => held;

    // Bindable only on a listing that has the held crate and that the rules accept it from.
    private bool CardCurrent => held is not null && Candidates.Any(c => c.PortKey == held.PortKey);

    private int Others => Candidates.Count(c => c.PortKey != held?.PortKey);

    /// <summary>The card's text: the crate, its status sentence when it is not Ready, and the station it serves.</summary>
    public string CardText
    {
        get
        {
            if (Card is not { } card || SelectedStation is not { } station) return string.Empty;
            var lines = new List<string> { card.Label };
            if (card.Status is { Kind: not PortStatusKind.Ready } status) lines.Add(PortStatusText.ForPort(status));
            if (missedIn is not null && Survey?.Candidates is not null) lines.Add("Not in the last listing. Waiting for the next one.");
            lines.Add(station.PortKey is null ? $"Port for {station.Name}."
                : $"Replaces the port of {station.Name}. The old crate must be empty first.");
            return string.Join(Environment.NewLine, lines);
        }
    }

    public bool ChooserOpen { get; private set; }

    /// <summary>"Not this one? Choose another (2)", or empty when the card is the only choice.</summary>
    public string ChooseAnotherLabel => Others == 0 ? string.Empty
        : FormattableString.Invariant($"Not this one? Choose another ({Others})");

    public void ToggleChooser()
    {
        if (Stage == ExchangeBindStage.None) ChooserOpen = !ChooserOpen && Others > 0;
    }

    /// <summary>
    /// What the section says when there is no card: the nearest three refused crates with what to do about each. Empty
    /// while there is a card, while the list is pending, unreadable or settling.
    /// </summary>
    public string NoneText
    {
        get
        {
            if (Card is not null || Settling || SelectedStation is not { } station || Survey?.Candidates is null) return string.Empty;
            // The station's own port is not a fault to fix.
            var refused = Hidden.Where(r => r.PortKey != station.PortKey).Take(3).ToArray();
            if (refused.Length > 0)
                return string.Join(Environment.NewLine, refused.Select(r => $"{r.Label}: {r.PlainReason}")
                    .Prepend($"No crate here can be a port for {station.Name}."));
            return Hidden.Count > 0 ? $"{station.Name} has its port. Stand near another cargo container to move it."
                : "No containers found within 50 m. Stand near a cargo container on a static grid.";
        }
    }

    public string? SelectedStationId { get; private set; }
    public string? SelectedPortKey { get; private set; }
    public ExchangeBindStage Stage { get; private set; }
    public string Prompt { get; private set; } = string.Empty;
    public string Status { get; private set; } = string.Empty;

    private PortRefusalDiagnostics? lastRefusal; // the last bind the host refused (a completion), until the player moves on

    /// <summary>
    /// The facts behind the refusal the panel is showing: the last refused bind. Null when nothing is refused. Read-only.
    /// </summary>
    public PortRefusalDiagnostics? CurrentDiagnostics => lastRefusal;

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
    public bool SurveyPending => Visible && input.Survey is null;

    /// <summary>The host could not list nearby containers (it failed or returned nothing), as opposed to listing none.</summary>
    public bool SurveyUnavailable => Visible && input.Survey is { Survey: null };

    /// <summary>When the list shown was measured; empty while none is shown. The host re-measures it every few seconds.</summary>
    public string SurveyAge => !Visible || input.Survey is not { } read ? string.Empty
        : read.AgeSeconds <= 0 ? "Nearby containers listed just now."
        : FormattableString.Invariant($"Nearby containers listed {read.AgeSeconds} s ago.");

    private PortBindSurvey? Survey => input.Survey?.Survey;

    private bool Editable => Visible && ReadOnlyReason is null && input.Ledger!.Mode == WorldLedgerMode.Active &&
        Stage == ExchangeBindStage.None;

    public ExchangeBindStation? SelectedStation => Stations.FirstOrDefault(s => s.Id == SelectedStationId);

    /// <summary>The player's own choice from the list; null while the card shows a suggestion.</summary>
    public ExchangeBindRow? SelectedCandidate => Candidates.FirstOrDefault(c => c.PortKey == SelectedPortKey);

    public bool CanBind => Editable && SelectedStation is { PortKey: null } && CardCurrent;

    public bool CanRebind => Editable && SelectedStation is { PortKey: not null } && CardCurrent;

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
            rearmAt = long.MinValue;
            shownAction = null;
            stationChosen = false;
            ChooserOpen = false;
            SelectedStationId = null;
            Forget();
            Status = string.Empty;
        }

        Stations = updated.Ledger is { } ledger
            ? ledger.State.Stations.Select(s => new ExchangeBindStation(s.Id, Label(s.Name, s.Id),
                ledger.Exchange?.Ports.FirstOrDefault(p => p.StationId == s.Id)?.PortKey)).ToArray()
            : [];
        if (!stationChosen || SelectedStation is null)
        {
            // With a port for every station, stay where the player was.
            SelectedStationId = Stations.FirstOrDefault(s => s.PortKey is null)?.Id ??
                SelectedStation?.Id ?? Stations.FirstOrDefault()?.Id;
        }
        Evaluate();
    }

    public void SelectStation(string? stationId)
    {
        if (Stage != ExchangeBindStage.None || stationId == SelectedStationId || Stations.All(s => s.Id != stationId)) return;
        SelectedStationId = stationId;
        stationChosen = true;
        ChooserOpen = false;
        Forget();
        lastRefusal = null;
        Status = string.Empty;
        Evaluate();
    }

    public void SelectCandidate(string? portKey)
    {
        if (Stage != ExchangeBindStage.None || Candidates.FirstOrDefault(c => c.PortKey == portKey) is not { } picked) return;
        SelectedPortKey = picked.PortKey;
        held = picked;
        missedIn = null;
        ChooserOpen = false;
        lastRefusal = null;
        Status = string.Empty;
    }

    /// <summary>
    /// The card's one button: the request to bind (or move) the selected station's port to the card's crate, at the
    /// revision shown. In a world with no Exchange the host sets it up in the same command. Null, and nothing is sent,
    /// while a request is in flight, when the card cannot be bound, or for a press that began before the guard ran out.
    /// </summary>
    /// <param name="pressedAt">When the click or key press began, on this model's clock (null: now).</param>
    public PortBindRequest? Submit(long? pressedAt = null)
    {
        if (!CanBind && !CanRebind) return null;
        if ((pressedAt ?? clock()) < rearmAt) return null;
        var station = SelectedStation!;
        bind = new(input.SessionGeneration, input.Ledger!.Revision, station.Id, Card!.PortKey, station.PortKey);
        offeredExchange = input.Ledger.Exchange;
        submittedName = NameOf(bind.PortKey);
        Stage = ExchangeBindStage.Submitting;
        submittedAt = clock();
        lastRefusal = null;
        ChooserOpen = false;
        Status = bind.Rebind ? "Moving the port…"
            : input.Ledger.Exchange is null ? "Setting up the Exchange and binding your port…" : "Binding the port…";
        return bind;
    }

    /// <summary>
    /// Called on the panel's refresh tick. A bind whose completion has not arrived within
    /// <see cref="ExchangeTabModel.CompletionTimeoutMilliseconds"/> stops waiting and asks the player to check the refreshed
    /// Exchange. Nothing is resubmitted. A completion that arrives later no longer matches and is ignored; the refreshed
    /// ledger shows what happened, and a new request is checked against the current revision. Returns whether anything changed.
    /// </summary>
    public bool Expire()
    {
        if (Stage != ExchangeBindStage.Submitting ||
            clock() - submittedAt < ExchangeTabModel.CompletionTimeoutMilliseconds) return false;
        Reset();
        Rearm();
        Status = "No binding outcome was received in time. Check the station's port in the refreshed list.";
        return true;
    }

    public void CompleteBind(PortBindRequest submitted, PortBindResult? result)
    {
        if (Stage != ExchangeBindStage.Submitting || !ReferenceEquals(bind, submitted)) return;
        var offered = offeredExchange;
        Reset();
        Rearm();
        // The card catches up with what changed while the request was out; a success starts a new card.
        Status = string.Empty;
        if (result is { Accepted: true })
        {
            stationChosen = false;
            Forget();
            SelectedStationId = Stations.FirstOrDefault(s => s.PortKey is null)?.Id ?? submitted.StationId;
        }
        Evaluate();
        var changed = Status;
        lastRefusal = result is { Accepted: false, Diagnostics: { } refused } ? refused : null;
        var station = Stations.FirstOrDefault(s => s.Id == submitted.StationId)?.Name ?? submitted.StationId;
        Status = result switch
        {
            null => "No binding outcome was received. Check the station's port in the refreshed list.",
            { Accepted: true, Binding: { } binding } when binding.StationId == submitted.StationId && binding.PortKey == submitted.PortKey =>
                $"{(result.Rebound ? "Moved the port of" : "Bound")} {station} to {submittedName}.",
            { Accepted: true } => "Check the station's port in the refreshed list.",
            { Refusal: LedgerCommandRefusal.StaleRevision } => input.Ledger is { } current &&
                BindingStateUnchanged(offered, current) ? LedgerMovedOn : ExchangeChanged,
            _ => ExchangeRefusalMessages.ForBindResult(result)!
        };
        if (changed.Length > 0) Status += " " + changed;
    }

    private void Rearm() => rearmAt = clock() + RepeatGuardMilliseconds;

    private void Forget()
    {
        held = null;
        missedIn = null;
        SelectedPortKey = null;
    }

    // The card keeps its crate. It changes only when the crate is listed and refused, or missing from two listings in a
    // row; then it says so, and a press aimed at the old crate does not count.
    private void Hold(IReadOnlyList<ExchangeBindRow> rows)
    {
        if (held is null)
        {
            held = Candidates.FirstOrDefault();
            return;
        }
        if (Candidates.FirstOrDefault(c => c.PortKey == held.PortKey) is { } same)
        {
            if (held.Status?.Kind == PortStatusKind.Ready && same.Status!.Kind != PortStatusKind.Ready) Rearm();
            held = same;
            missedIn = null;
            return;
        }
        if (rows.All(r => r.PortKey != held.PortKey))
        {
            // Counted per measurement: the panel reuses the survey object while the facts are unchanged.
            var measurement = input.Survey!.Measurement;
            missedIn ??= measurement;
            if (missedIn == measurement) return;
        }
        var old = held.Label.Split(" · ")[0];
        Forget();
        held = Candidates.FirstOrDefault();
        Rearm();
        lastRefusal = null;
        Status = held is null ? $"{old} can no longer be picked."
            : $"{old} can no longer be picked. The card now shows {held.Label.Split(" · ")[0]}. Check it, then select.";
    }

    // Crates whose rows would read the same get a number, in key order, so the list can tell them apart.
    private static ExchangeBindRow[] Numbered(IReadOnlyList<ExchangeBindRow> rows)
    {
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var twins in rows.GroupBy(r => r.Label).Where(g => g.Count() > 1))
        {
            var n = 0;
            foreach (var row in twins.OrderBy(r => r.PortKey, StringComparer.Ordinal)) numbers[row.PortKey] = ++n;
        }
        return rows.Select(r =>
        {
            if (!numbers.TryGetValue(r.PortKey, out var n)) return r;
            var at = r.Label.IndexOf(" · ", StringComparison.Ordinal);
            return r with { Label = r.Label.Insert(at, FormattableString.Invariant($" ({n})")) };
        }).ToArray();
    }

    private void Reset()
    {
        bind = null;
        offeredExchange = null;
        Stage = ExchangeBindStage.None;
    }

    /// <summary>
    /// Whether the binding state is unchanged since the request was made: the ledger is still active with nothing
    /// pending, and the Exchange is still absent or has the same commodity, pause state and port bindings.
    /// Ticks, prices, stock and receipts (economy ticks and trades) may differ; none of them decides a bind.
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
        var station = SelectedStation;
        if (held is not null && (heldStationId != station?.Id || heldPortKey != station?.PortKey))
        {
            // Another station, or its port moved, without the player asking.
            Forget();
            if (Stage == ExchangeBindStage.None) Rearm();
        }
        heldStationId = station?.Id;
        heldPortKey = station?.PortKey;
        if (input.Ledger is not { } ledger || station is null || survey?.Candidates is not { } listed)
        {
            // Pending or failed: the card stays as it was, and nothing can be bound from it.
            Candidates = [];
            Hidden = [];
            ChooserOpen = false;
            if (input.Ledger is null || station is null) Forget();
            return;
        }

        // Eligibility is PortBindRules' verdict, the same function the server decides with; nothing is re-derived here.
        var judged = PortBindRules.ForBinding(ledger);
        var rows = listed.Where(c => c is not null).OrderBy(c => c.DistanceMeters).ThenBy(c => c.PortKey, StringComparer.Ordinal)
            .Select(c =>
            {
                // A key listed twice is ambiguous: Find refuses it, so the row says so.
                var verdict = PortBindRules.Evaluate(judged, station.Id, station.PortKey, survey.Find(c.PortKey), survey);
                var distance = double.IsFinite(c.DistanceMeters) ? FormattableString.Invariant($"{c.DistanceMeters:N0} m") : "distance unknown";
                var name = $"{Label(c.DisplayName, "Container")} · {distance}";
                return new ExchangeBindRow(c.PortKey, $"{name} · {PortBindRules.ContentsLabel(c.Contents)}" + (verdict.Eligible ? StatusSuffix(c) : ""), verdict.Eligible,
                    verdict.Eligible ? null : Words(verdict.Refusal, c, station, survey),
                    verdict.Eligible ? null : verdict.Diagnostics,
                    verdict.Eligible ? null : PlainWords(verdict.Refusal, c, station, survey));
            }).ToArray();
        // Section 4.4. The list is already nearest first, and these sorts keep that order among equals.
        Candidates = rows.Where(r => r.Eligible)
            .Select(r => r with { Status = StatusOf(survey.Find(r.PortKey)!) })
            .OrderByDescending(r => r.Status!.Kind == PortStatusKind.Ready)
            .ThenByDescending(r => survey.Find(r.PortKey)!.IsNamed == true)
            .ThenByDescending(r => survey.Find(r.PortKey)!.Contents is { Count: 0 })
            .ToArray();
        Candidates = Numbered(Candidates);
        // While settling every container can read "unknown": show the settle message, not a list of refusals.
        Hidden = survey.Settling && Candidates.Count == 0 ? [] : rows.Where(r => !r.Eligible).ToArray();
        if (Stage == ExchangeBindStage.None) Hold(rows);
        // Bind turned into move, or the button now acts for another station: a press aimed at the old one does not count.
        if (Stage == ExchangeBindStage.None && held is not null)
        {
            var action = (station.Id, station.PortKey is not null);
            if (shownAction is { } was && was != action) Rearm();
            shownAction = action;
        }
        if (Others == 0) ChooserOpen = false;
    }

    // What the crate's status would be as a port, from the survey's own facts.
    private PortStatus StatusOf(PortBindCandidate candidate) => PortStatus.From(PortStatusFacts.From(
        candidate.ConveyorConnected switch { true => PortWriters.Shared, false => PortWriters.Isolated, null => PortWriters.Unknown },
        candidate.Conveyor, Survey is { Settling: true }, SettleSecondsLeft));

    // Only a crate that could trade now is "eligible"; the others bind as a paused port.
    private string StatusSuffix(PortBindCandidate candidate) => StatusOf(candidate).Kind switch
    {
        PortStatusKind.Ready => " · eligible",
        PortStatusKind.Checking => " · checking connections",
        _ => " · trading paused"
    };

    // The one message for a refusal, with what the survey knows: the crate's links, the other port's distance, the names.
    private string? Words(PortBindRefusal refusal, PortBindCandidate candidate, ExchangeBindStation station, PortBindSurvey survey) =>
        refusal switch
        {
            PortBindRefusal.ConveyorConnected or PortBindRefusal.ConveyorUnknown => PortStatusText.ForCandidate(PortStatus.From(
                PortStatusFacts.From(refusal == PortBindRefusal.ConveyorConnected ? PortWriters.Shared : PortWriters.Unknown,
                    candidate.Conveyor, settling: false, secondsLeft: null))),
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
            PortBindRefusal.AlreadyBound or PortBindRefusal.TooFar or PortBindRefusal.CurrentPortNotEmpty or
            PortBindRefusal.ConveyorConnected or PortBindRefusal.ConveyorUnknown
            ? Words(refusal, candidate, station, survey)! : ExchangeRefusalMessages.PlainBindReason(refusal);

    private string NameOf(string portKey) =>
        Survey?.Find(portKey) is { } candidate ? Label(candidate.DisplayName, "the container") : "the container";

    private static string Label(string? name, string fallback)
    {
        var label = new string((name ?? string.Empty).Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return label.Length == 0 ? fallback : label.Length > 64 ? label[..64] : label;
    }
}
