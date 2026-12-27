using IndustrialFrontier.Core;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Library.Utils;

namespace IndustrialFrontier.SE2.Plugin;

/// <summary>
/// R01 N1d: the host behind the Exchange tab's two seams (<see cref="IExchangePanelHost"/>, N2b, and
/// <see cref="IExchangeBindHost"/>, N1 binding). PLAYER BUILD: listed in PluginSources.props for both configurations,
/// constructed only for an available <see cref="IExchangePortProvider"/>: the retail one in the plugin (v0.2.0). Nothing is
/// read or submitted unless the world is enabled (a loaded ledger host), IFExchangeTrading is on and the build is not paused.
///
/// Threading. Every submission takes the LedgerHostCommands route: <see cref="LedgerHostCommands.Dispatch"/> onto the
/// engine queue (resolve the host, compare the session generation), then that session's Scene.MoveToDCS(). On the
/// server scene, behind IsCurrentThreadDCS(), it re-checks maySubmit, the opt-in and the untested-build pause, resolves
/// the authenticated caller there, reads the provider's facts and calls the ledger command once, with the generation
/// and revision the panel showed. The ledger's own gate decides; the host adds no write authority. Completion runs at
/// most once, after the port facts were refreshed, and null means the outcome could not be established.
///
/// Reads. CapturePorts and CaptureBindCandidates run on the engine queue and only return what an earlier server-scene
/// refresh measured for the same session generation and the same bindings; each call queues at most one refresh. The
/// bound ports are read on every refresh (about once a second while a world is loaded): a key resolve per port. The bind
/// survey (a 50 m scan, 5 to 9 ms next to a large base in W2) runs only while the panel's bind view is open
/// (SetBindViewOpen) and the panel keeps asking: once when the view opens or the player asks to refresh, otherwise at
/// most once per <see cref="SurveyInterval"/>. In between the panel shows the last survey with its age.
///
/// Economy. An accepted Set up, and an accepted Acknowledge that leaves the ledger Active (a replay included, since its
/// first response may have been lost), wake the tick (LedgerRuntime.WakeEconomy, idempotent): its in-memory gate cannot
/// see either change. A bind or rebind does not change the tick (ADR-010 amendment 4) and does not wake it.
/// </summary>
internal sealed class ExchangeHost : IExchangePanelHost, IExchangeBindHost
{
    /// <summary>
    /// The provider of a build without the retail reader (the contract-test doubles): no host, read-only panel. The plugin
    /// (Player and Dev, v0.2.0) replaces it with the retail provider in LifecyclePlugin.SelectRetailExchangeProvider
    /// (ExchangePortNative.cs); this host's gates still apply to it.
    /// </summary>
    internal static IExchangePortProvider FallbackProvider => UnavailableExchangePortProvider.Instance;

    /// <summary>A refresh pending longer than this is presumed dropped (an unloading session); another may be queued.</summary>
    internal static readonly TimeSpan RefreshStuckAfter = TimeSpan.FromSeconds(30);

    /// <summary>A bind survey is measured only while the panel asked for one within this window.</summary>
    internal static readonly TimeSpan SurveyWantedFor = TimeSpan.FromSeconds(5);

    /// <summary>
    /// While the bind view stays open, a survey is re-measured at most this often. Opening the view, a refresh request or
    /// a change of bindings measures one at the next refresh instead.
    /// </summary>
    internal static readonly TimeSpan SurveyInterval = TimeSpan.FromSeconds(5);

    /// <summary>The bound-port summary is logged when it changes, and at most once per this interval.</summary>
    internal static readonly TimeSpan PortSummaryInterval = TimeSpan.FromSeconds(30);

    // Epoch: the cacheEpoch its refresh started in (see cacheEpoch).
    private sealed record PortCache(Guid Generation, PortBinding[] Bindings, IReadOnlyList<ExchangePortObservation> Ports, long Epoch,
        IReadOnlyList<ExchangePortStatus>? Statuses = null);

    // View: the bind-view epoch it was measured for, so a survey from before a close is never shown after a reopen.
    private sealed record SurveyCache(Guid Generation, PortBinding[] Bindings, PortBindSurvey? Survey, long MeasuredAt, long View,
        long Epoch);

    private sealed record Refresh(LedgerHostCommands.Host Host, long QueuedAt);

    private readonly IExchangePortProvider provider;
    private readonly Action<string> report;
    private readonly Func<bool> tradingEnabled;
    private readonly Func<bool> exchangePaused;
    private readonly Action wake;
    private readonly Func<long> clock;
    // Verbose-only decision lines (one per port check and bind decision, rate limited by ExchangeDecisionLog).
    private readonly ExchangeDecisionLog decisions;
    private PortCache? ports;
    private SurveyCache? survey;
    private Refresh? refreshing;
    private long surveyWantedAt; // clock of the panel's last survey read; 0: never asked
    private long bindView; // even: the bind view is closed; odd: open. Each open or close adds one (the epoch).
    private int surveyRequested; // 1: measure a survey at the next refresh, whatever the interval
    // Raised whenever reads stop (trading off, paused, untested). Every cache records the epoch its refresh started in and
    // is shown only while that is still the epoch, so a refresh that passed ReadsAllowed() before a stop can never put its
    // facts back afterwards, however its write interleaves with the clear.
    private long cacheEpoch;
    private string? portSummary; // the last LOGGED bound-port read summary
    private long portSummaryAt; // clock when it was logged; 0: never

    /// <summary>
    /// The host for an available provider, or null: the panel then keeps its unavailable defaults. The plugin passes the
    /// retail provider (or <see cref="FallbackProvider"/> without the reader) and the plugin log, nothing else.
    /// </summary>
    internal static ExchangeHost? ForProvider(IExchangePortProvider provider, Action<string> report) =>
        Available(provider) ? new ExchangeHost(provider, report) : null;

    /// <summary>
    /// The gates are the IFExchangeTrading opt-in and the untested-build Exchange pause (LedgerRuntime.ExchangePaused: R01
    /// D2, which "Allow on untested build" does not lift), and the wake is LedgerRuntime.WakeEconomy. Only the contract
    /// tests (IF_CONTRACT_TESTS, never a shipped build) can substitute them.
    /// </summary>
#if IF_CONTRACT_TESTS
    internal ExchangeHost(IExchangePortProvider provider, Action<string> report, Func<bool>? tradingEnabled = null,
        Func<bool>? exchangePaused = null, Action? wake = null, Func<long>? milliseconds = null, Action<string>? verbose = null)
#else
    internal ExchangeHost(IExchangePortProvider provider, Action<string> report)
#endif
    {
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
        this.report = report ?? throw new ArgumentNullException(nameof(report));
#if IF_CONTRACT_TESTS
        this.tradingEnabled = tradingEnabled ?? (() => PlayerDiagnostics.Settings.IFExchangeTrading);
        this.exchangePaused = exchangePaused ?? (() => LedgerRuntime.ExchangePaused);
        this.wake = wake ?? LedgerRuntime.WakeEconomy;
        clock = milliseconds ?? (static () => Environment.TickCount64);
        decisions = verbose is null ? SessionDecisionLog(clock) : new ExchangeDecisionLog(verbose, static () => true, clock);
#else
        this.tradingEnabled = () => PlayerDiagnostics.Settings.IFExchangeTrading;
        this.exchangePaused = () => LedgerRuntime.ExchangePaused;
        this.wake = LedgerRuntime.WakeEconomy;
        clock = static () => Environment.TickCount64;
        decisions = SessionDecisionLog(clock);
#endif
    }

    // The player's session log, at its Verbose level: written only while the panel's "Verbose logging" is on.
    private static ExchangeDecisionLog SessionDecisionLog(Func<long> clock) => new(
        line => PlayerDiagnostics.SessionLog?.Write(line, DiagnosticsLogLevel.Verbose),
        static () => PlayerDiagnostics.SessionLog?.Verbose == true, clock);

    public bool IsTradingAvailable => Available(provider);

    public bool IsBindingAvailable => Available(provider);

    private static bool Available(IExchangePortProvider? provider)
    {
        try { return provider?.IsAvailable == true; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    // Native reads only while the player opted in, the build is tested (D2) and the adapter is present.
    private bool ReadsAllowed() => tradingEnabled() && !exchangePaused() && Available(provider);

    // Reads stopped: a new epoch makes every cache measured so far (or still being measured) unreadable, then drops them.
    private void StopReads()
    {
        Interlocked.Increment(ref cacheEpoch);
        Volatile.Write(ref ports, null);
        Volatile.Write(ref survey, null);
        Volatile.Write(ref portSummary, null); // the first read after a restart is logged again (rate limit permitting)
    }

    // ---- Reads (engine queue) ---------------------------------------------------------------------------------------

    public IReadOnlyList<ExchangePortObservation> CapturePorts(WorldLedger ledger, Guid sessionGeneration)
    {
        if (ledger?.Exchange is not { } exchange || sessionGeneration == Guid.Empty) return [];
        if (!ReadsAllowed())
        {
            // Trading off or paused: drop what was measured, so turning it back on never shows old port facts.
            StopReads();
            return [];
        }
        QueueRefresh(sessionGeneration);
        var cached = Volatile.Read(ref ports);
        // Only facts measured in this epoch, for this session generation and these exact bindings: a stop, rebind or
        // reload drops them.
        return cached is not null && cached.Epoch == Volatile.Read(ref cacheEpoch) && cached.Generation == sessionGeneration &&
            cached.Bindings.SequenceEqual(exchange.Ports)
            ? cached.Ports : [];
    }

    // Engine queue, right after CapturePorts (which queues the refresh): the same cache under the same conditions.
    public IReadOnlyList<ExchangePortStatus> CapturePortStatuses(WorldLedger ledger, Guid sessionGeneration)
    {
        if (ledger?.Exchange is not { } exchange || sessionGeneration == Guid.Empty || !ReadsAllowed()) return [];
        var cached = Volatile.Read(ref ports);
        return cached is not null && cached.Epoch == Volatile.Read(ref cacheEpoch) && cached.Generation == sessionGeneration &&
            cached.Bindings.SequenceEqual(exchange.Ports)
            ? cached.Statuses ?? [] : [];
    }

    public void SetBindViewOpen(bool open)
    {
        // Only the state is recorded here (any thread). A survey measured for an earlier epoch is never shown again.
        while (true)
        {
            var view = Volatile.Read(ref bindView);
            if (IsOpen(view) == open) return;
            if (Interlocked.CompareExchange(ref bindView, view + 1, view) != view) continue;
            Volatile.Write(ref survey, null);
            Volatile.Write(ref surveyRequested, open ? 1 : 0);
            return;
        }
    }

    public void RequestBindSurvey()
    {
        if (IsOpen(Volatile.Read(ref bindView))) Volatile.Write(ref surveyRequested, 1);
    }

    private static bool IsOpen(long view) => (view & 1) != 0;

    public PortBindSurveyRead? CaptureBindCandidates(WorldLedger ledger, Guid sessionGeneration)
    {
        var view = Volatile.Read(ref bindView);
        if (!IsOpen(view) || ledger is null || sessionGeneration == Guid.Empty) return null;
        var exchange = ledger.Exchange ?? PortBindRules.NoExchange; // surveyed before set-up too: the first bind does both
        if (!ReadsAllowed())
        {
            StopReads();
            return null;
        }
        var now = clock();
        // A survey is kept fresh only while the panel keeps asking: after a gap the old one is not shown again.
        var wantedBefore = Interlocked.Exchange(ref surveyWantedAt, now);
        QueueRefresh(sessionGeneration);
        if (wantedBefore == 0 || now - wantedBefore >= (long)SurveyWantedFor.TotalMilliseconds) return null;
        var cached = Volatile.Read(ref survey);
        return cached is not null && cached.Epoch == Volatile.Read(ref cacheEpoch) && cached.View == view &&
            cached.Generation == sessionGeneration && cached.Bindings.SequenceEqual(exchange.Ports)
            ? new PortBindSurveyRead(cached.Survey, (int)Math.Clamp((now - cached.MeasuredAt) / 1000, 0, int.MaxValue))
              { Measurement = cached.MeasuredAt }
            : null;
    }

    // Engine queue (the panel's Compose). At most one refresh per host is pending; one presumed dropped is replaced.
    private void QueueRefresh(Guid sessionGeneration)
    {
        try
        {
            var selected = LedgerHostCommands.FindHost(CurrentScene(), out _);
            if (selected is null || selected.State.SessionGeneration != sessionGeneration) return;
            var now = clock();
            var pending = Volatile.Read(ref refreshing);
            if (pending is not null && pending.Host == selected && now - pending.QueuedAt < (long)RefreshStuckAfter.TotalMilliseconds)
                return;
            var ticket = new Refresh(selected, now);
            if (Interlocked.CompareExchange(ref refreshing, ticket, pending) != pending) return;
            // A refresh presumed dropped also drops the facts it would have replaced: they are at least 30 s old.
            if (pending is not null)
            {
                Volatile.Write(ref ports, null);
                Volatile.Write(ref survey, null);
            }
            try
            {
                selected.Server.Scene.MoveToDCS().OnCompleted(() =>
                {
                    try { if (OnServerScene(selected)) RefreshOnServerScene(selected, maySurvey: true); }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { report($"Exchange port refresh failed ({ex.GetType().Name})."); }
                    finally { Interlocked.CompareExchange(ref refreshing, null, ticket); }
                });
            }
            catch
            {
                Interlocked.CompareExchange(ref refreshing, null, ticket);
                throw;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { report($"Exchange port refresh not queued ({ex.GetType().Name})."); }
    }

    // Server scene only. Read-only: observes each bound port and, when one is due (SurveyDue), the bind survey. The
    // refresh after a command passes maySurvey false: a Bind has just measured its own, and a second scan in the same
    // continuation would double the hitch; the next periodic refresh measures one if the bindings changed.
    private void RefreshOnServerScene(LedgerHostCommands.Host selected, bool maySurvey)
    {
        // The epoch is read BEFORE the gate: a stop after this point raises it, so what this refresh writes is never shown.
        var epoch = Volatile.Read(ref cacheEpoch);
        if (!ReadsAllowed()) return;
        var generation = selected.State.SessionGeneration;
        var ledger = selected.State.Capture().Ledger;
        if (ledger is null)
        {
            if (Publish(ref ports, new PortCache(generation, [], [], epoch), epoch)) Publish(ref survey, null, epoch);
            return;
        }
        // Before set-up there is no bound port to read, but the nearby crates are still surveyed for the first bind.
        var exchange = ledger.Exchange ?? PortBindRules.NoExchange;
        var observed = new List<ExchangePortObservation>(exchange.Ports.Length);
        var statuses = new List<ExchangePortStatus>(exchange.Ports.Length);
        foreach (var binding in exchange.Ports)
        {
            if (Read(() => provider.StatusFor(selected.Server, binding.PortKey), "port status") is { } status)
                statuses.Add(new(binding.StationId, binding.PortKey, status));
            var read = Read(() => provider.PortFor(selected.Server, binding.PortKey)?.Observe(binding.PortKey, exchange.ItemDefinitionId),
                "port read");
            if (read?.Observation is not { } observation || observation.PortKey != binding.PortKey) continue;
            var presence = Read(() => provider.MeasurePresence(selected.Server, binding.PortKey), "presence");
            observed.Add(new(binding.StationId, observation, presence?.PortKey == binding.PortKey ? presence.DistanceMeters : null));
            if (decisions.Enabled)
                decisions.Log(binding.PortKey, ExchangeDecisionLines.Bound(binding.StationId, binding.PortKey, observation.Writers));
        }
        if (!Publish(ref ports, new PortCache(generation, exchange.Ports, observed.ToArray(), epoch, statuses.ToArray()), epoch)) return;
        if (ledger.Exchange is not null) ReportPortSummary(FormattableString.Invariant(
            $"Exchange ports read: {observed.Count} of {exchange.Ports.Length} bound; writers {(observed.Count == 0 ? "none" : string.Join(",", observed.Select(o => o.Observation.Writers)))}."),
            epoch);
        if (!maySurvey || !SurveyDue(generation, exchange.Ports, out var view)) return;
        var measured = Read(() => provider.SurveyBindCandidates(selected.Server, exchange), "bind survey");
        if (measured is not null && decisions.Enabled)
            foreach (var candidate in measured.Candidates ?? [])
                if (candidate is not null) decisions.Log(candidate.PortKey, ExchangeDecisionLines.Check(candidate, measured.Settling));
        // Measured for the bind-view epoch read before the scan: a close or reopen meanwhile makes it unreadable.
        Publish(ref survey, new SurveyCache(generation, exchange.Ports, measured, clock(), view, epoch), epoch);
    }

    // Re-check before the write: a refresh that started before a stop never overwrites what a later epoch wrote (the stamp
    // already hides it from readers; this keeps it from replacing a fresh cache). Only replaces the value it saw.
    private bool Publish<T>(ref T? field, T? value, long epoch) where T : class
    {
        var seen = Volatile.Read(ref field);
        if (Volatile.Read(ref cacheEpoch) != epoch) return false;
        return ReferenceEquals(Interlocked.CompareExchange(ref field, value, seen), seen);
    }

    // Server scene only (refreshes are serialized). Player-visible evidence that the reader works and when a port changes
    // state: logged when the summary differs from the last one logged, at most once per PortSummaryInterval. A change
    // inside the interval is logged by the first refresh after it, if it still holds. Nothing from a stopped epoch.
    private void ReportPortSummary(string summary, long epoch)
    {
        if (epoch != Volatile.Read(ref cacheEpoch) || summary == Volatile.Read(ref portSummary)) return;
        var now = clock();
        var last = Volatile.Read(ref portSummaryAt);
        if (last != 0 && now - last < (long)PortSummaryInterval.TotalMilliseconds) return;
        if (!Publish(ref portSummary, summary, epoch)) return;
        // A stop that cleared the summary just before this write must not leave it set: the first read after a restart
        // is logged again.
        if (Volatile.Read(ref cacheEpoch) != epoch) { Interlocked.CompareExchange(ref portSummary, null, summary); return; }
        Volatile.Write(ref portSummaryAt, now == 0 ? 1 : now);
        report(summary);
    }

    // Server scene. A survey is due only while the bind view is open and the panel asked within SurveyWantedFor, and then
    // only when the player asked for one (opening the view counts), none is held for this view, session and bindings, or
    // the one held is SurveyInterval old.
    private bool SurveyDue(Guid generation, PortBinding[] bindings, out long view)
    {
        view = Volatile.Read(ref bindView);
        var now = clock();
        var wanted = Volatile.Read(ref surveyWantedAt);
        if (!IsOpen(view) || wanted == 0 || now - wanted >= (long)SurveyWantedFor.TotalMilliseconds) return false;
        var requested = Interlocked.Exchange(ref surveyRequested, 0) != 0;
        var cached = Volatile.Read(ref survey);
        var current = cached is not null && cached.Epoch == Volatile.Read(ref cacheEpoch) && cached.View == view && cached.Generation == generation &&
            cached.Bindings.SequenceEqual(bindings) && now - cached.MeasuredAt < (long)SurveyInterval.TotalMilliseconds;
        return requested || !current;
    }

    // A provider call that throws is an unknown fact (null), never an exception into the ledger command or the engine.
    private T? Read<T>(Func<T?> read, string what) where T : class
    {
        try { return read(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            report($"Exchange {what} unavailable ({ex.GetType().Name}).");
            return null;
        }
    }

    // ---- Submissions ------------------------------------------------------------------------------------------------

    public void Submit(ExchangeConfirmation confirmation, Func<bool> maySubmit, Action<StationTradeResult?> completed) =>
        Run(confirmation?.SessionGeneration ?? Guid.Empty, maySubmit, completed,
            refusal => new StationTradeResult(refusal, refusal.ToString(), null, null, false, false, null, null, []),
            (selected, caller) =>
            {
                var order = confirmation!.Order;
                // Facts are measured here and passed in; the ledger admits replays and conflicts BEFORE it uses them, so
                // a missing port or presence never blocks the answer to a retry. A port with no adapter reads as unavailable.
                var port = Read(() => provider.PortFor(selected.Server, order.PortKey), "port") ?? MissingPort.Instance;
                var presence = Read(() => provider.MeasurePresence(selected.Server, order.PortKey), "presence");
                var traded = selected.State.ApplyStationTrade(
                    new LedgerCommandContext(caller, confirmation.SessionGeneration, order.ExpectedRevision), order, presence, port);
                return WithTradeDiagnostics(selected, order, traded);
            },
            _ => false);

    // Server scene. A refused trade carries its reason code and the port's raw facts (read after the decision, only for a
    // refusal): the panel shows the code and "Copy diagnostics" copies the block. Nothing here changes the result's outcome.
    private StationTradeResult WithTradeDiagnostics(LedgerHostCommands.Host selected, StationOrder order, StationTradeResult result)
    {
        if (result.Accepted || result.Replayed) return result;
        PortRefusalDiagnostics diagnostics;
        try
        {
            var conveyor = Read(() => provider.ConveyorFacts(selected.Server, order.PortKey), "conveyor facts");
            var code = result.PortRefusal != PortRefusal.None ? result.PortRefusal.ToString() : result.Refusal.ToString();
            diagnostics = new PortRefusalDiagnostics(code, order.PortKey, null, null, null, conveyor, false, null, null, null, "trade");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return result; }
        if (decisions.Enabled) decisions.Log("trade", diagnostics.ToLine());
        return result with { Diagnostics = diagnostics };
    }

    public void Acknowledge(ExchangeAcknowledgement acknowledgement, Func<bool> maySubmit,
        Action<StationAcknowledgeResult?> completed) =>
        Run(acknowledgement?.SessionGeneration ?? Guid.Empty, maySubmit, completed,
            refusal => new StationAcknowledgeResult(refusal, refusal.ToString(), null, null, false, false),
            (selected, caller) => selected.State.AcknowledgeUncertain(
                new LedgerCommandContext(caller, acknowledgement!.SessionGeneration, acknowledgement.ExpectedRevision),
                acknowledgement.StationId, acknowledgement.OrderId),
            // Leaving quarantine re-opens the tick, which the gate re-checks only once a period otherwise. A replay that
            // finds the ledger Active wakes it too: the first response may have been lost, and a wake is idempotent.
            result => result is { Accepted: true, Resumed: true });

    // Server scene. The commodity and the economy tick's own clock (FrameTime): set-up anchors the economy clock at it,
    // so no time before the set-up is caught up (ADR-010 amendment 7). Null with the reason when either is unreadable.
    private ExchangeSetUpFacts? ReadSetUpFacts(LedgerHostCommands.Host selected, out string? unreadable)
    {
        unreadable = null;
        var item = Read(() => provider.CommodityDefinitionId(selected.Server), "commodity definition");
        if (string.IsNullOrEmpty(item)) unreadable = "The commodity definition could not be read.";
        else if (new EconomyTickHost(selected.Server).TryReadElapsedSimulationMilliseconds(out var elapsed))
            return new(item, elapsed);
        else unreadable = "The game clock could not be read.";
        return null;
    }

    public void SubmitSetUp(ExchangeSetUpRequest request, Func<bool> maySubmit, Action<LedgerCommandResult?> completed) =>
        Run(request?.SessionGeneration ?? Guid.Empty, maySubmit, completed,
            refusal => new LedgerCommandResult(refusal, refusal.ToString(), null, null),
            (selected, caller) => ReadSetUpFacts(selected, out var unreadable) is { } facts
                ? ExchangeBindCommands.SetUp(selected.State, caller, request!, facts.ItemDefinitionId, facts.ElapsedSimulationMilliseconds)
                : new LedgerCommandResult(LedgerCommandRefusal.NotReady, unreadable, null, null),
            // The tick's gate cannot see the new Exchange until it next runs (ADR-010 amendment 4).
            result => result.Accepted);

    public void SubmitBind(PortBindRequest request, Func<bool> maySubmit, Action<PortBindResult?> completed) =>
        Run(request?.SessionGeneration ?? Guid.Empty, maySubmit, completed,
            refusal => new PortBindResult(refusal, PortBindRefusal.None, refusal.ToString(), null, null, false),
            (selected, caller) =>
            {
                // A FRESH survey on the server scene, never the panel's. No ledger: the ledger command refuses, unmeasured.
                var ledger = selected.State.Capture().Ledger;
                var fresh = ledger is null ? null : Read(
                    () => provider.SurveyBindCandidates(selected.Server, ledger.Exchange ?? PortBindRules.NoExchange), "bind survey");
                // The first bind of a world also sets the Exchange up (ADR-010 amendment 11).
                ExchangeSetUpFacts? setUp = null;
                if (ledger is { Exchange: null })
                {
                    setUp = ReadSetUpFacts(selected, out var unreadable);
                    if (setUp is null)
                        return new PortBindResult(LedgerCommandRefusal.NotReady, PortBindRefusal.None, unreadable, null, null, false);
                }
                var bound = ExchangeBindCommands.Bind(selected.State, caller, request!, fresh, setUp);
                if (decisions.Enabled) decisions.Log("bind", ExchangeDecisionLines.Bind(request!, bound));
                return bound;
            },
            // A set-up is new to the tick's gate, as in SubmitSetUp; a plain bind or rebind is not.
            result => result is { Accepted: true, SetUp: true });

    private void Run<TResult>(Guid sessionGeneration, Func<bool> maySubmit, Action<TResult?> completed,
        Func<LedgerCommandRefusal, TResult> refuse, Func<LedgerHostCommands.Host, LedgerCaller, TResult> execute,
        Func<TResult, bool> wakeAfter)
        where TResult : class
    {
        ArgumentNullException.ThrowIfNull(maySubmit);
        ArgumentNullException.ThrowIfNull(completed);
        var done = 0;
        void Complete(TResult? result)
        {
            if (Interlocked.Exchange(ref done, 1) != 0) return;
            try { completed(result); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { report($"Exchange completion failed ({ex.GetType().Name})."); }
        }

        LedgerHostCommands.Dispatch(() =>
        {
            // Engine queue: the cheap refusals, and the host this command is bound to.
            var refusal = Refusal(maySubmit);
            LedgerHostCommands.Host? selected = null;
            if (refusal == LedgerCommandRefusal.None)
            {
                selected = LedgerHostCommands.FindHost(CurrentScene(), out var gate);
                refusal = selected is null ? LedgerHostCommands.RefusalFor(gate)
                    : sessionGeneration == Guid.Empty || selected.State.SessionGeneration != sessionGeneration
                        ? LedgerCommandRefusal.StaleSessionGeneration
                        : LedgerCommandRefusal.None;
            }
            if (refusal != LedgerCommandRefusal.None || selected is null)
            {
                Complete(refuse(refusal == LedgerCommandRefusal.None ? LedgerCommandRefusal.NotReady : refusal));
                return;
            }

            selected.Server.Scene.MoveToDCS().OnCompleted(() =>
            {
                TResult? result;
                try
                {
                    var onScene = LedgerCommandRefusal.None;
                    if (selected.Server.IsUnloading) result = refuse(LedgerCommandRefusal.StaleSessionGeneration);
                    else if (!selected.Server.Scene.IsCurrentThreadDCS()) result = refuse(LedgerCommandRefusal.NotReady);
                    else if ((onScene = Refusal(maySubmit)) != LedgerCommandRefusal.None) result = refuse(onScene);
                    else
                    {
                        // The caller is resolved here, on the server scene; the client UI contributes no identity.
                        result = execute(selected, LedgerHostCommands.ResolveCaller(selected.Server, selected.Client));
                        if (wakeAfter(result)) Wake();
                        try { RefreshOnServerScene(selected, maySurvey: false); }
                        catch (Exception ex) when (ex is not OutOfMemoryException) { report($"Exchange port refresh failed ({ex.GetType().Name})."); }
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // The command may have published: the outcome is unknown, never a refusal and never retried.
                    report($"Exchange command outcome unavailable ({ex.GetType().Name}).");
                    result = null;
                }
                Complete(result);
            });
        }, report, () => Complete(null));
    }

    private LedgerCommandRefusal Refusal(Func<bool> maySubmit)
    {
        if (!maySubmit() || !tradingEnabled() || !Available(provider)) return LedgerCommandRefusal.NotReady;
        return exchangePaused() ? LedgerCommandRefusal.UntestedGameBuild : LedgerCommandRefusal.None;
    }

    private void Wake()
    {
        try { wake(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { report($"Economy wake failed ({ex.GetType().Name})."); }
    }

    private static bool OnServerScene(LedgerHostCommands.Host selected) =>
        !selected.Server.IsUnloading && selected.Server.Scene.IsCurrentThreadDCS();

    private static GameCoreScene? CurrentScene() =>
        VRageCore.HasValue ? Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject as GameCoreScene : null;

    /// <summary>The port of a key no container answers to: every read is unavailable, and it never moves anything.</summary>
    private sealed class MissingPort : IPortInventory
    {
        public static MissingPort Instance { get; } = new();

        public PortRead Observe(string portKey, string itemDefinitionId) => PortRead.Unavailable("Port container not found.");

        public decimal Apply(PortMove move) => throw new InvalidOperationException("No port container to move items in.");
    }
}
