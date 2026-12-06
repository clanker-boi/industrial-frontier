using IndustrialFrontier.Core;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Library.Utils;

namespace IndustrialFrontier.SE2.Plugin;

/// <summary>
/// R01 N1d: the host behind the Exchange tab's two seams (<see cref="IExchangePanelHost"/>, N2b, and
/// <see cref="IExchangeBindHost"/>, N1 binding). PLAYER BUILD: listed in PluginSources.props for both configurations,
/// but constructed only for an available <see cref="IExchangePortProvider"/>, and production's is unavailable until N1c.
///
/// Threading. Every submission takes the LedgerHostCommands route: <see cref="LedgerHostCommands.Dispatch"/> onto the
/// engine queue (resolve the host, compare the session generation), then that session's Scene.MoveToDCS(). On the
/// server scene, behind IsCurrentThreadDCS(), it re-checks maySubmit, the opt-in and the untested-build pause, resolves
/// the authenticated caller there, reads the provider's facts and calls the ledger command once, with the generation
/// and revision the panel showed. The ledger's own gate decides; the host adds no write authority. Completion runs at
/// most once, after the port facts were refreshed, and null means the outcome could not be established.
///
/// Reads. CapturePorts and CaptureBindCandidates run on the engine queue and only return what an earlier server-scene
/// refresh measured for the same session generation and the same bindings; each call queues at most one refresh.
///
/// Economy. An accepted Set up, and an accepted Acknowledge that leaves the ledger Active (a replay included, since its
/// first response may have been lost), wake the tick (LedgerRuntime.WakeEconomy, idempotent): its in-memory gate cannot
/// see either change. A bind or rebind does not change the tick (ADR-010 amendment 4) and does not wake it.
/// </summary>
internal sealed class ExchangeHost : IExchangePanelHost, IExchangeBindHost
{
    /// <summary>The provider production installs. N1c replaces it; until then the panel stays read-only.</summary>
    internal static IExchangePortProvider ProductionProvider => UnavailableExchangePortProvider.Instance;

    /// <summary>A refresh pending longer than this is presumed dropped (an unloading session); another may be queued.</summary>
    internal static readonly TimeSpan RefreshStuckAfter = TimeSpan.FromSeconds(30);

    /// <summary>A bind survey is measured only while the panel asked for one within this window.</summary>
    internal static readonly TimeSpan SurveyWantedFor = TimeSpan.FromSeconds(5);

    private sealed record PortCache(Guid Generation, PortBinding[] Bindings, IReadOnlyList<ExchangePortObservation> Ports);

    private sealed record SurveyCache(Guid Generation, PortBinding[] Bindings, PortBindSurvey? Survey);

    private sealed record Refresh(LedgerHostCommands.Host Host, long QueuedAt);

    private readonly IExchangePortProvider provider;
    private readonly Action<string> report;
    private readonly Func<bool> tradingEnabled;
    private readonly Func<bool> commandsPaused;
    private readonly Action wake;
    private PortCache? ports;
    private SurveyCache? survey;
    private Refresh? refreshing;
    private long surveyWantedAt; // Environment.TickCount64 of the panel's last survey read; 0: never asked

    /// <summary>
    /// The host for an available provider, or null: the panel then keeps its unavailable defaults. Production passes
    /// <see cref="ProductionProvider"/> and the plugin log, nothing else.
    /// </summary>
    internal static ExchangeHost? ForProvider(IExchangePortProvider provider, Action<string> report) =>
        Available(provider) ? new ExchangeHost(provider, report) : null;

    /// <summary>
    /// The gates are the IFExchangeTrading opt-in and the untested-build pause, and the wake is LedgerRuntime.WakeEconomy.
    /// Only the contract tests (IF_CONTRACT_TESTS, never a shipped build) can substitute them.
    /// </summary>
#if IF_CONTRACT_TESTS
    internal ExchangeHost(IExchangePortProvider provider, Action<string> report, Func<bool>? tradingEnabled = null,
        Func<bool>? commandsPaused = null, Action? wake = null)
#else
    internal ExchangeHost(IExchangePortProvider provider, Action<string> report)
#endif
    {
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
        this.report = report ?? throw new ArgumentNullException(nameof(report));
#if IF_CONTRACT_TESTS
        this.tradingEnabled = tradingEnabled ?? (() => PlayerDiagnostics.Settings.IFExchangeTrading);
        this.commandsPaused = commandsPaused ?? (() => LedgerRuntime.CommandsPaused);
        this.wake = wake ?? LedgerRuntime.WakeEconomy;
#else
        this.tradingEnabled = () => PlayerDiagnostics.Settings.IFExchangeTrading;
        this.commandsPaused = () => LedgerRuntime.CommandsPaused;
        this.wake = LedgerRuntime.WakeEconomy;
#endif
    }

    public bool IsTradingAvailable => Available(provider);

    public bool IsBindingAvailable => Available(provider);

    private static bool Available(IExchangePortProvider? provider)
    {
        try { return provider?.IsAvailable == true; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    // Native reads only while the player opted in, the build is not paused and the adapter is present.
    private bool ReadsAllowed() => tradingEnabled() && !commandsPaused() && Available(provider);

    // ---- Reads (engine queue) ---------------------------------------------------------------------------------------

    public IReadOnlyList<ExchangePortObservation> CapturePorts(WorldLedger ledger, Guid sessionGeneration)
    {
        if (ledger?.Exchange is not { } exchange || sessionGeneration == Guid.Empty || !ReadsAllowed()) return [];
        QueueRefresh(sessionGeneration);
        var cached = Volatile.Read(ref ports);
        // Only facts measured for this session generation and these exact bindings: a rebind or reload drops them.
        return cached is not null && cached.Generation == sessionGeneration && cached.Bindings.SequenceEqual(exchange.Ports)
            ? cached.Ports : [];
    }

    public PortBindSurvey? CaptureBindCandidates(WorldLedger ledger, Guid sessionGeneration)
    {
        if (ledger?.Exchange is not { } exchange || sessionGeneration == Guid.Empty || !ReadsAllowed()) return null;
        var now = Environment.TickCount64;
        // A survey is kept fresh only while the panel keeps asking: after a gap the old one is not shown again.
        var wantedBefore = Interlocked.Exchange(ref surveyWantedAt, now);
        QueueRefresh(sessionGeneration);
        if (wantedBefore == 0 || now - wantedBefore >= (long)SurveyWantedFor.TotalMilliseconds) return null;
        var cached = Volatile.Read(ref survey);
        return cached is not null && cached.Generation == sessionGeneration && cached.Bindings.SequenceEqual(exchange.Ports)
            ? cached.Survey : null;
    }

    // Engine queue (the panel's Compose). At most one refresh per host is pending; one presumed dropped is replaced.
    private void QueueRefresh(Guid sessionGeneration)
    {
        try
        {
            var selected = LedgerHostCommands.FindHost(CurrentScene(), out _);
            if (selected is null || selected.State.SessionGeneration != sessionGeneration) return;
            var now = Environment.TickCount64;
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
                    try { if (OnServerScene(selected)) RefreshOnServerScene(selected); }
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

    // Server scene only. Read-only: observes each bound port and, while the panel wants one, the bind survey.
    private void RefreshOnServerScene(LedgerHostCommands.Host selected)
    {
        if (!ReadsAllowed()) return;
        var generation = selected.State.SessionGeneration;
        var exchange = selected.State.Capture().Ledger?.Exchange;
        if (exchange is null)
        {
            Volatile.Write(ref ports, new PortCache(generation, [], []));
            Volatile.Write(ref survey, new SurveyCache(generation, [], null));
            return;
        }
        var observed = new List<ExchangePortObservation>(exchange.Ports.Length);
        foreach (var binding in exchange.Ports)
        {
            var read = Read(() => provider.PortFor(selected.Server, binding.PortKey)?.Observe(binding.PortKey, exchange.ItemDefinitionId),
                "port read");
            if (read?.Observation is not { } observation || observation.PortKey != binding.PortKey) continue;
            var presence = Read(() => provider.MeasurePresence(selected.Server, binding.PortKey), "presence");
            observed.Add(new(binding.StationId, observation, presence?.PortKey == binding.PortKey ? presence.DistanceMeters : null));
        }
        Volatile.Write(ref ports, new PortCache(generation, exchange.Ports, observed.ToArray()));
        var wanted = Volatile.Read(ref surveyWantedAt);
        if (wanted != 0 && Environment.TickCount64 - wanted < (long)SurveyWantedFor.TotalMilliseconds)
            Volatile.Write(ref survey, new SurveyCache(generation, exchange.Ports,
                Read(() => provider.SurveyBindCandidates(selected.Server, exchange), "bind survey")));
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
                return selected.State.ApplyStationTrade(
                    new LedgerCommandContext(caller, confirmation.SessionGeneration, order.ExpectedRevision), order, presence, port);
            },
            _ => false);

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

    public void SubmitSetUp(ExchangeSetUpRequest request, Func<bool> maySubmit, Action<LedgerCommandResult?> completed) =>
        Run(request?.SessionGeneration ?? Guid.Empty, maySubmit, completed,
            refusal => new LedgerCommandResult(refusal, refusal.ToString(), null, null),
            (selected, caller) =>
            {
                var item = Read(() => provider.CommodityDefinitionId(selected.Server), "commodity definition");
                return string.IsNullOrEmpty(item)
                    ? new LedgerCommandResult(LedgerCommandRefusal.NotReady, "The commodity definition could not be read.", null, null)
                    : ExchangeBindCommands.SetUp(selected.State, caller, request!, item);
            },
            // The tick's gate cannot see the new Exchange until it next runs (ADR-010 amendment 4).
            result => result.Accepted);

    public void SubmitBind(PortBindRequest request, Func<bool> maySubmit, Action<PortBindResult?> completed) =>
        Run(request?.SessionGeneration ?? Guid.Empty, maySubmit, completed,
            refusal => new PortBindResult(refusal, PortBindRefusal.None, refusal.ToString(), null, null, false),
            (selected, caller) =>
            {
                // A FRESH survey on the server scene, never the panel's. No exchange: the ledger refuses, unmeasured.
                var exchange = selected.State.Capture().Ledger?.Exchange;
                var fresh = exchange is null ? null
                    : Read(() => provider.SurveyBindCandidates(selected.Server, exchange), "bind survey");
                return ExchangeBindCommands.Bind(selected.State, caller, request!, fresh);
            },
            _ => false);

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
                        try { RefreshOnServerScene(selected); }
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
        return commandsPaused() ? LedgerCommandRefusal.UntestedGameBuild : LedgerCommandRefusal.None;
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
