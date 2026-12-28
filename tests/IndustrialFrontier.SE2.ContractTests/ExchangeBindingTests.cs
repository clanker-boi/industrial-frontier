using System.Text;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// R01 N1 binding: the bind-time rules (D1 list within 50 m, D2 strict isolation, D4 rebind only when the current port
/// is empty or missing), BindStationPort through the ledger gate, the fail-closed IExchangeBindHost default, and the
/// port card against a fake host. Every refusal publishes nothing and has a player message.
/// </summary>
public sealed class ExchangeBindingTests
{
    private const string Item = FakePort.Item;
    private const string NewKey = "port-quarry-2";

    // ---- helpers --------------------------------------------------------------------------------------------------

    /// <summary>An eligible container (static cargo block, no conveyor, not loot, 12 m away) with the given separations.</summary>
    internal static PortBindCandidate Candidate(string key, params (string Key, double? Meters)[] bound) =>
        new(key, "Cargo " + key, 12, true, true, false, false, [],
            bound.Length == 0 ? null : bound.ToDictionary(b => b.Key, b => b.Meters));

    internal static PortBindSurvey Survey(params PortBindCandidate[] candidates) => new(candidates, null);

    private static PortBindSurvey Survey(IReadOnlyDictionary<string, CurrentPortState> bound, params PortBindCandidate[] candidates) =>
        new(candidates, bound);

    private static WorldExchange Exchange(params PortBinding[] ports) => WorldExchange.Create(Item) with { Ports = ports };

    private static WorldLedger Ledger(WorldExchange? exchange, long revision = 3) =>
        WorldLedger.Create(revision, FrontierState.Fixture(), exchange: exchange);

    private static LedgerSessionState Session(WorldLedger ledger, Func<bool>? paused = null)
    {
        var session = new LedgerSessionState(true, WorldLedgerCodec.MaxPayloadBytes, () => LedgerAuthorityEnvironment.SinglePlayer)
        {
            CommandsPaused = paused
        };
        session.Init(Encoding.UTF8.GetString(WorldLedgerCodec.Encode(ledger)));
        session.MarkReady();
        Assert.Equal(LedgerSessionMode.Active, session.Mode);
        return session;
    }

    private static LedgerCommandContext Context(LedgerSessionState session) =>
        new(LedgerCaller.AuthenticatedServer, session.SessionGeneration, session.Capture().Revision);

    private static readonly PortBinding QuarryBound = new("quarry", FakePort.QuarryPort, 1);
    private static readonly PortBinding FoundryBound = new("foundry", FakePort.FoundryPort, 2);

    // ---- PortBindRules: every refusal ------------------------------------------------------------------------------

    public static TheoryData<string, PortBindRefusal> RuleCases => new()
    {
        { "missing", PortBindRefusal.CandidateMissing },
        { "bad-key", PortBindRefusal.InvalidFacts },
        { "nan-distance", PortBindRefusal.InvalidFacts },
        { "negative-distance", PortBindRefusal.InvalidFacts },
        { "bad-separation", PortBindRefusal.InvalidFacts },
        { "bad-stack", PortBindRefusal.InvalidFacts },
        { "not-static", PortBindRefusal.NotStatic },
        { "not-cargo", PortBindRefusal.NotCargoBlock },
        { "static-unknown", PortBindRefusal.StaticUnknown },
        { "cargo-unknown", PortBindRefusal.CargoBlockUnknown },
        { "loot", PortBindRefusal.LootContainer },
        { "loot-unknown", PortBindRefusal.LootUnknown },
        { "conveyor", PortBindRefusal.ConveyorConnected },
        { "conveyor-unknown", PortBindRefusal.ConveyorUnknown },
        { "too-far", PortBindRefusal.TooFar },
        { "other-missing", PortBindRefusal.OtherPortMissing },
        { "other-absent", PortBindRefusal.OtherPortMissing },
        { "too-close", PortBindRefusal.TooClose },
        { "already-bound", PortBindRefusal.AlreadyBound },
    };

    // A first bind of the foundry with the quarry bound 2 km away, then one fact broken.
    [Theory]
    [MemberData(nameof(RuleCases))]
    public void AFirstBindRefusesEachBrokenFact(string change, PortBindRefusal expected)
    {
        var ledger = Ledger(Exchange(QuarryBound));
        var good = Candidate(FakePort.FoundryPort, (FakePort.QuarryPort, 2_000));
        Assert.True(PortBindRules.Evaluate(ledger, "foundry", null, good, Survey(good)).Eligible);

        PortBindCandidate? candidate = change switch
        {
            "missing" => null,
            "bad-key" => good with { PortKey = "bad key" },
            "nan-distance" => good with { DistanceMeters = double.NaN },
            "negative-distance" => good with { DistanceMeters = -1 },
            "bad-separation" => good with { BoundPortDistances = new Dictionary<string, double?> { [FakePort.QuarryPort] = double.PositiveInfinity } },
            "bad-stack" => good with { Contents = [new PortStack(Item, 0m, false)] },
            "not-static" => good with { IsStatic = false },
            "not-cargo" => good with { IsCargoBlock = false },
            "static-unknown" => good with { IsStatic = null },
            "cargo-unknown" => good with { IsCargoBlock = null },
            "loot" => good with { IsLootContainer = true },
            "loot-unknown" => good with { IsLootContainer = null },
            "conveyor" => good with { ConveyorConnected = true },
            "conveyor-unknown" => good with { ConveyorConnected = null },
            "too-far" => good with { DistanceMeters = 50.001 },
            "other-missing" => good with { BoundPortDistances = new Dictionary<string, double?> { [FakePort.QuarryPort] = null } },
            "other-absent" => good with { BoundPortDistances = null },
            "too-close" => good with { BoundPortDistances = new Dictionary<string, double?> { [FakePort.QuarryPort] = 1_999.999 } },
            "already-bound" => good with { PortKey = FakePort.QuarryPort },
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
        var verdict = PortBindRules.Evaluate(ledger, "foundry", null, candidate, candidate is null ? Survey() : Survey(candidate));
        Assert.Equal(expected, verdict.Refusal);
        Assert.False(verdict.Eligible);
        Assert.Null(verdict.Facts);
    }

    [Fact]
    public void AnEligibleCandidateIsListedWithinFiftyMetresAndYieldsIsolatedFacts()
    {
        var ledger = Ledger(Exchange(QuarryBound));
        var candidate = Candidate(FakePort.FoundryPort, (FakePort.QuarryPort, 2_000)) with
        {
            DistanceMeters = PortBindSurvey.MaxCandidateDistanceMeters,
            // A first bind accepts a container that already holds items (N1b): contents are display only.
            Contents = [new PortStack(Item, 0.5m, false), new PortStack(FakePort.Other, 3m, true)]
        };
        var verdict = PortBindRules.Evaluate(ledger, "foundry", null, candidate, Survey(candidate));
        Assert.True(verdict.Eligible);
        Assert.False(verdict.Rebind);
        Assert.Equal(new PortBindFacts(FakePort.FoundryPort, true, PortWriters.Isolated, 50, candidate.BoundPortDistances, null,
            CurrentPortState.Unknown), verdict.Facts);
        Assert.Equal(50, PortBindSurvey.MaxCandidateDistanceMeters);
    }

    [Fact]
    public void TheIntentMustMatchTheBinding()
    {
        var bound = Ledger(Exchange(QuarryBound));
        var unbound = Ledger(Exchange());
        var empty = new Dictionary<string, CurrentPortState> { [FakePort.QuarryPort] = CurrentPortState.Empty };
        var candidate = Candidate(NewKey);

        Assert.Equal(PortBindRefusal.StationAlreadyBound, PortBindRules.Evaluate(bound, "quarry", null, candidate, Survey(empty, candidate)).Refusal);
        Assert.Equal(PortBindRefusal.StationNotBound, PortBindRules.Evaluate(unbound, "quarry", FakePort.QuarryPort, candidate, Survey(candidate)).Refusal);
        Assert.Equal(PortBindRefusal.BindingChanged, PortBindRules.Evaluate(bound, "quarry", FakePort.FoundryPort, candidate, Survey(empty, candidate)).Refusal);
        var same = Candidate(FakePort.QuarryPort);
        Assert.Equal(PortBindRefusal.AlreadyThisPort, PortBindRules.Evaluate(bound, "quarry", FakePort.QuarryPort, same, Survey(empty, same)).Refusal);
        Assert.True(PortBindRules.Evaluate(bound, "quarry", FakePort.QuarryPort, candidate, Survey(empty, candidate)).Eligible);
    }

    [Theory]
    [InlineData(CurrentPortState.Empty, PortBindRefusal.None)]
    [InlineData(CurrentPortState.Missing, PortBindRefusal.None)]
    [InlineData(CurrentPortState.Occupied, PortBindRefusal.CurrentPortNotEmpty)]
    [InlineData(CurrentPortState.Unknown, PortBindRefusal.CurrentPortUnknown)]
    [InlineData((CurrentPortState)99, PortBindRefusal.CurrentPortUnknown)]
    public void ARebindFollowsD4(CurrentPortState state, PortBindRefusal expected)
    {
        var ledger = Ledger(Exchange(QuarryBound, FoundryBound));
        var candidate = Candidate(NewKey, (FakePort.FoundryPort, 3_000));
        var survey = Survey(new Dictionary<string, CurrentPortState> { [FakePort.QuarryPort] = state }, candidate);
        var verdict = PortBindRules.Evaluate(ledger, "quarry", FakePort.QuarryPort, candidate, survey);
        Assert.Equal(expected, verdict.Refusal);
        Assert.True(verdict.Rebind);
        if (verdict.Eligible) Assert.Equal(state, verdict.Facts!.CurrentPort);

        // No entry for the current port, or no map at all, is unknown and refuses.
        Assert.Equal(PortBindRefusal.CurrentPortUnknown, PortBindRules.Evaluate(ledger, "quarry", FakePort.QuarryPort, candidate, Survey(candidate)).Refusal);
        Assert.Equal(PortBindRefusal.CurrentPortUnknown, PortBindRules.Evaluate(ledger, "quarry", FakePort.QuarryPort, candidate, null).Refusal);
    }

    [Fact]
    public void ARebindMeasuresSeparationOnlyFromOtherStationsPorts()
    {
        // The quarry's own current port is gone; its distance is irrelevant. The foundry's port must be 2 km away.
        var ledger = Ledger(Exchange(QuarryBound, FoundryBound));
        var missing = new Dictionary<string, CurrentPortState> { [FakePort.QuarryPort] = CurrentPortState.Missing };
        var candidate = Candidate(NewKey, (FakePort.FoundryPort, 2_000), (FakePort.QuarryPort, null));
        Assert.True(PortBindRules.Evaluate(ledger, "quarry", FakePort.QuarryPort, candidate, Survey(missing, candidate)).Eligible);
        var close = candidate with { BoundPortDistances = new Dictionary<string, double?> { [FakePort.FoundryPort] = 10 } };
        Assert.Equal(PortBindRefusal.TooClose, PortBindRules.Evaluate(ledger, "quarry", FakePort.QuarryPort, close, Survey(missing, close)).Refusal);
    }

    [Fact]
    public void TheSurveyFindsOnlyAnUnambiguousCandidate()
    {
        var a = Candidate(FakePort.QuarryPort);
        Assert.Same(a, Survey(a, Candidate(FakePort.FoundryPort)).Find(FakePort.QuarryPort));
        Assert.Null(Survey(a, a with { DistanceMeters = 3 }).Find(FakePort.QuarryPort));
        Assert.Null(Survey(a).Find(null));
        Assert.Null(PortBindSurvey.Empty.Find(FakePort.QuarryPort));
        Assert.Equal("contents unknown", PortBindRules.ContentsLabel(null));
        Assert.Equal("empty", PortBindRules.ContentsLabel([]));
        Assert.Equal("1 stack", PortBindRules.ContentsLabel([new PortStack(Item, 1m, false)]));
        Assert.Equal("2 stacks", PortBindRules.ContentsLabel([new PortStack(Item, 1m, false), new PortStack(Item, 2m, false)]));
    }

    // ---- BindStationPort through the ledger ----------------------------------------------------------------------

    private static void Unchanged(LedgerSessionState session, LedgerSnapshot before, PortBindResult result,
        LedgerCommandRefusal refusal, PortBindRefusal bind = PortBindRefusal.None)
    {
        Assert.Equal(refusal, result.Refusal);
        Assert.Equal(bind, result.BindRefusal);
        Assert.False(result.Accepted);
        Assert.Null(result.Binding);
        Assert.False(result.Rebound);
        Assert.Same(before, session.Capture());
        Assert.Same(before, result.Snapshot);
        if (bind != PortBindRefusal.None) Assert.Equal(bind.ToString(), result.Error);
    }

    [Fact]
    public void BindThenSecondStationThenRebindPublishEachAtTheNextRevisionAndRoundTrip()
    {
        var session = Session(Ledger(Exchange()));
        var first = session.BindStationPort(Context(session), "quarry", FakePort.QuarryPort, null, Survey(Candidate(FakePort.QuarryPort)));
        Assert.True(first.Accepted, first.Error);
        Assert.Equal(new PortBinding("quarry", FakePort.QuarryPort, 4), first.Binding);
        Assert.False(first.Rebound);

        var foundry = Candidate(FakePort.FoundryPort, (FakePort.QuarryPort, 2_500));
        var second = session.BindStationPort(Context(session), "foundry", FakePort.FoundryPort, null, Survey(foundry));
        Assert.True(second.Accepted, second.Error);
        Assert.Equal(new PortBinding("foundry", FakePort.FoundryPort, 5), second.Binding);

        var empty = new Dictionary<string, CurrentPortState> { [FakePort.QuarryPort] = CurrentPortState.Empty };
        var moved = Candidate(NewKey, (FakePort.FoundryPort, 2_000));
        var rebind = session.BindStationPort(Context(session), "quarry", NewKey, FakePort.QuarryPort, Survey(empty, moved));
        Assert.True(rebind.Accepted, rebind.Error);
        Assert.True(rebind.Rebound);
        Assert.Equal(new PortBinding("quarry", NewKey, 6), rebind.Binding);

        // Schema v3 already holds the binding: no new member, the payload decodes to the same ledger.
        var ledger = session.Capture().Ledger!;
        Assert.Equal([new PortBinding("quarry", NewKey, 6), new PortBinding("foundry", FakePort.FoundryPort, 5)], ledger.Exchange!.Ports);
        var decoded = WorldLedgerCodec.Decode(session.Capture().Payload!.Value.ToArray());
        Assert.Equal(WorldLedgerDecodeStatus.Valid, decoded.Status);
        Assert.Equal(ledger.Exchange.Ports, decoded.Ledger!.Exchange!.Ports);
    }

    [Fact]
    public void BindingIsAllowedWhileTheExchangeIsPaused()
    {
        var session = Session(Ledger(Exchange() with { Paused = true }));
        Assert.True(session.BindStationPort(Context(session), "quarry", FakePort.QuarryPort, null, Survey(Candidate(FakePort.QuarryPort))).Accepted);
    }

    [Fact]
    public void BindStationPortRefusesWithoutAnExchangeOrAStationAndForEveryRule()
    {
        var none = Session(Ledger(null));
        var before = none.Capture();
        Unchanged(none, before, none.BindStationPort(Context(none), "quarry", FakePort.QuarryPort, null, Survey(Candidate(FakePort.QuarryPort))),
            LedgerCommandRefusal.ExchangeNotSetUp);

        var session = Session(Ledger(Exchange(QuarryBound)));
        before = session.Capture();
        var good = Candidate(FakePort.FoundryPort, (FakePort.QuarryPort, 2_000));
        Unchanged(session, before, session.BindStationPort(Context(session), "nowhere", FakePort.FoundryPort, null, Survey(good)),
            LedgerCommandRefusal.DomainRejected);
        Unchanged(session, before, session.BindStationPort(Context(session), null!, FakePort.FoundryPort, null, Survey(good)),
            LedgerCommandRefusal.DomainRejected);
        // The key the player chose is not in the host's fresh survey (moved out of range, or listed twice).
        Unchanged(session, before, session.BindStationPort(Context(session), "foundry", NewKey, null, Survey(good)),
            LedgerCommandRefusal.PortIneligible, PortBindRefusal.CandidateMissing);
        Unchanged(session, before, session.BindStationPort(Context(session), "foundry", FakePort.FoundryPort, null, null),
            LedgerCommandRefusal.PortIneligible, PortBindRefusal.CandidateMissing);
        Unchanged(session, before, session.BindStationPort(Context(session), "foundry", FakePort.FoundryPort, null, Survey(good, good)),
            LedgerCommandRefusal.PortIneligible, PortBindRefusal.CandidateMissing);
        foreach (var (candidate, refusal) in new (PortBindCandidate, PortBindRefusal)[]
        {
            (good with { IsStatic = false }, PortBindRefusal.NotStatic),
            (good with { IsCargoBlock = false }, PortBindRefusal.NotCargoBlock),
            (good with { IsLootContainer = true }, PortBindRefusal.LootContainer),
            (good with { IsLootContainer = null }, PortBindRefusal.LootUnknown),
            (good with { ConveyorConnected = true }, PortBindRefusal.ConveyorConnected),
            (good with { ConveyorConnected = null }, PortBindRefusal.ConveyorUnknown),
            (good with { DistanceMeters = 51 }, PortBindRefusal.TooFar),
            (good with { BoundPortDistances = null }, PortBindRefusal.OtherPortMissing),
            (good with { BoundPortDistances = new Dictionary<string, double?> { [FakePort.QuarryPort] = 100 } }, PortBindRefusal.TooClose),
        })
            Unchanged(session, before, session.BindStationPort(Context(session), "foundry", FakePort.FoundryPort, null, Survey(candidate)),
                LedgerCommandRefusal.PortIneligible, refusal);

        // Intent: a Bind of a bound station, a Rebind of an unbound one, and D4 on a rebind.
        var other = Candidate(NewKey, (FakePort.QuarryPort, 9_000));
        Unchanged(session, before, session.BindStationPort(Context(session), "quarry", NewKey, null, Survey(other)),
            LedgerCommandRefusal.PortIneligible, PortBindRefusal.StationAlreadyBound);
        Unchanged(session, before, session.BindStationPort(Context(session), "foundry", NewKey, FakePort.FoundryPort, Survey(other)),
            LedgerCommandRefusal.PortIneligible, PortBindRefusal.StationNotBound);
        var occupied = new Dictionary<string, CurrentPortState> { [FakePort.QuarryPort] = CurrentPortState.Occupied };
        Unchanged(session, before, session.BindStationPort(Context(session), "quarry", NewKey, FakePort.QuarryPort, Survey(occupied, Candidate(NewKey))),
            LedgerCommandRefusal.PortIneligible, PortBindRefusal.CurrentPortNotEmpty);
        Unchanged(session, before, session.BindStationPort(Context(session), "quarry", NewKey, FakePort.QuarryPort, Survey(Candidate(NewKey))),
            LedgerCommandRefusal.PortIneligible, PortBindRefusal.CurrentPortUnknown);
    }

    [Fact]
    public void BindStationPortRefusesAStaleRevisionBeforeTheRules()
    {
        var session = Session(Ledger(Exchange()));
        var before = session.Capture();
        var stale = new LedgerCommandContext(LedgerCaller.AuthenticatedServer, session.SessionGeneration, 2);
        Unchanged(session, before, session.BindStationPort(stale, "quarry", FakePort.QuarryPort, null, Survey(Candidate(FakePort.QuarryPort))),
            LedgerCommandRefusal.StaleRevision);
        // Even an ineligible container reports the gate first.
        Unchanged(session, before, session.BindStationPort(stale, "quarry", FakePort.QuarryPort, null, null), LedgerCommandRefusal.StaleRevision);
    }

    // ---- Player messages -------------------------------------------------------------------------------------------

    public static TheoryData<PortBindRefusal> BindRefusals =>
        new(Enum.GetValues<PortBindRefusal>().Where(value => value != PortBindRefusal.None));

    [Theory]
    [MemberData(nameof(BindRefusals))]
    public void EveryBindRefusalHasAPlayerMessage(PortBindRefusal refusal)
    {
        var message = ExchangeRefusalMessages.ForBind(refusal);
        Assert.False(string.IsNullOrWhiteSpace(message));
        Assert.NotEqual(ExchangeRefusalMessages.ForBind((PortBindRefusal)(-1)), message);
        Assert.Equal(message, ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.PortIneligible, refusal.ToString()));
        Assert.Equal(message, ExchangeRefusalMessages.ForBindResult(
            new PortBindResult(LedgerCommandRefusal.PortIneligible, refusal, "internal detail", null, null, false)));
        Assert.DoesNotContain(refusal.ToString(), message, StringComparison.Ordinal);
    }

    [Fact]
    public void BindMessagesAreDistinctAndOthersFallBackToTheLedgerMessage()
    {
        var messages = Enum.GetValues<PortBindRefusal>().Where(v => v != PortBindRefusal.None).Select(ExchangeRefusalMessages.ForBind).ToArray();
        Assert.Equal(messages.Length, messages.Distinct().Count());
        Assert.Null(ExchangeRefusalMessages.ForBind(PortBindRefusal.None));
        Assert.Equal(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.StaleRevision), ExchangeRefusalMessages.ForBindResult(
            new PortBindResult(LedgerCommandRefusal.StaleRevision, PortBindRefusal.None, null, null, null, false)));
        Assert.Equal(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.PortIneligible),
            ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.PortIneligible, "not a refusal"));
    }

    // ---- The host seam ---------------------------------------------------------------------------------------------

    [Fact]
    public void TheDefaultHostIsUnavailableAndRefusesEverySubmission()
    {
        var host = UnavailableExchangeBindHost.Instance;
        Assert.False(host.IsBindingAvailable);
        Assert.Null(host.CaptureBindCandidates(Ledger(Exchange()), Guid.NewGuid()));
        LedgerCommandResult? setUp = null;
        host.SubmitSetUp(new(Guid.NewGuid(), 3), () => true, r => setUp = r);
        Assert.Equal(LedgerCommandRefusal.NotReady, setUp!.Refusal);
        PortBindResult? bind = null;
        host.SubmitBind(new(Guid.NewGuid(), 3, "quarry", FakePort.QuarryPort, null), () => true, r => bind = r);
        Assert.Equal(LedgerCommandRefusal.NotReady, bind!.Refusal);
        Assert.False(bind.Accepted);
        Assert.Equal(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.NotReady), ExchangeRefusalMessages.ForBindResult(bind));
    }

    [Fact]
    public void SurveysWithTheSameFactsCompareEqualSoThePanelDoesNotRedraw()
    {
        PortBindSurvey Build(decimal amount, double? meters) => new(
            [Candidate(FakePort.FoundryPort, (FakePort.QuarryPort, meters)) with { Contents = [new PortStack(Item, amount, false)] }],
            new Dictionary<string, CurrentPortState> { [FakePort.QuarryPort] = CurrentPortState.Empty });
        Assert.True(PortBindSurvey.SameFacts(Build(5m, 5_000), Build(5m, 5_000)));
        Assert.False(PortBindSurvey.SameFacts(Build(5m, 5_000), Build(6m, 5_000)));
        Assert.False(PortBindSurvey.SameFacts(Build(5m, 5_000), Build(5m, null)));
        Assert.False(PortBindSurvey.SameFacts(Build(5m, 5_000), Build(5m, 5_000) with { BoundPorts = null }));
        Assert.False(PortBindSurvey.SameFacts(Build(5m, 5_000), null));
        Assert.True(PortBindSurvey.SameFacts(null, null));
    }

    [Fact]
    public void ThePanelDefaultsToTheUnavailableHostAndLeavesTheEconomyWakeToTheHost()
    {
        var source = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.Plugin", "LedgerPanel.cs"));
        Assert.Contains("bindHost ?? UnavailableExchangeBindHost.Instance", source);
        // R01 N1d: ExchangeHost wakes the tick after a set-up (ExchangeHostTests); the panel never wakes it too.
        Assert.Contains("binder.SubmitBind(request, maySubmit, completed)", source);
        Assert.DoesNotContain("SubmitSetUp", source); // R02 slice 2: the first bind sets up
        Assert.Empty(System.Text.RegularExpressions.Regex.Matches(source, @"WakeEconomy\b"));
        Assert.Contains("return read?.Reusing(previous);", source);
        // No container scan for a player who has not opted in, nor while the screen's Exchange tab is not shown.
        Assert.Contains("settings.IFExchangeTrading && BindViewOpen() ? CaptureBindCandidates(", source);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(source, @"\bCaptureBindCandidates\(snapshot"));
        Assert.Contains("private bool BindViewOpen() => bindViewOpen && Volatile.Read(ref model) is { IsClosing: false };", source);
        // The host hears of every show and hide; a closed screen always hides the view.
        Assert.Contains("binder.SetBindViewOpen(open)", source);
        Assert.Contains("if (!ReferenceEquals(model, source)) return;\n        SetBindView(false);", source.Replace("\r\n", "\n"));
        Assert.Contains("binder.RequestBindSurvey", source);
        var screen = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.Plugin", "LedgerPanelScreen.cs"));
        Assert.Contains("tabs.SelectionChanged += (_, _) => model?.ShowExchangeTab(ReferenceEquals(tabs.SelectedItem, exchangeTab));", screen);
        Assert.Contains("Volatile.Write(ref closeRequested, 1);\n        ShowExchangeTab(false);", screen.Replace("\r\n", "\n"));
        Assert.Contains("bindRefresh.Click += (_, _) => model?.RefreshBindCandidates();", screen);
        // Binding is gated like trading: the opt-in, the untested-build Exchange pause (R01 D2: "Allow on untested build"
        // does not lift it) and the host's availability.
        Assert.Contains("PlayerDiagnostics.Settings.IFExchangeTrading &&\n            !LedgerRuntime.ExchangePaused && (available?.Invoke() ?? exchange.IsTradingAvailable)",
            source.Replace("\r\n", "\n"));
        Assert.DoesNotContain("!LedgerRuntime.CommandsPaused && (available", source);
        Assert.Contains("_ when paused || LedgerRuntime.ExchangePaused => LedgerCommandRefusal.UntestedGameBuild,", source);
        var lifecycle = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.Plugin", "LifecyclePlugin.LedgerPanel.cs"));
        Assert.Contains("new LedgerPanel(Log, PlayerDiagnostics.Settings.Hotkey, exchangeHost, exchangeHost)", lifecycle);
        // Both builds start from the fallback and swap in the retail provider (ExchangeHostTests pins how).
        Assert.Contains("var provider = ExchangeHost.FallbackProvider;", lifecycle);
        Assert.Contains("ExchangeHost.ForProvider(provider, Log)", lifecycle);
    }

    internal static string Repo()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "IndustrialFrontier.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    // ---- The port card against a fake host (R02 slice 2: one click, at most one bind) ------------------------------

    private sealed class FakeHost : IExchangeBindHost
    {
        private Action? pending;

        public FakeHost(WorldLedger ledger)
        {
            Session = new LedgerSessionState(true, environment: LedgerAuthorityEnvironment.SinglePlayer);
            Session.Init(Encoding.UTF8.GetString(WorldLedgerCodec.Encode(ledger)));
            Session.MarkReady();
        }

        public LedgerSessionState Session { get; }
        public bool IsBindingAvailable { get; set; } = true;
        public PortBindSurvey? Survey { get => survey; set { survey = value; Measurement++; } }
        private PortBindSurvey? survey;
        public long Measurement { get; private set; }
        /// <summary>False: no survey measured yet (pending). AgeSeconds: how old the measured one is.</summary>
        public bool Measured { get; set; } = true;
        public int AgeSeconds { get; set; }
        /// <summary>The simulation clock a first bind reads.</summary>
        public long Elapsed { get; set; }
        public List<PortBindRequest> Submitted { get; } = [];
        public PortBindResult? Last { get; private set; }

        public void SetBindViewOpen(bool open) { }

        public void RequestBindSurvey() { }

        public PortBindSurveyRead? CaptureBindCandidates(WorldLedger ledger, Guid sessionGeneration) =>
            Measured ? new PortBindSurveyRead(Survey, AgeSeconds) { Measurement = Measurement } : null;

        public void SubmitSetUp(ExchangeSetUpRequest request, Func<bool> maySubmit, Action<LedgerCommandResult?> completed) =>
            throw new InvalidOperationException("The panel never sets up on its own.");

        public void SubmitBind(PortBindRequest request, Func<bool> maySubmit, Action<PortBindResult?> completed)
        {
            Assert.Null(pending);
            Submitted.Add(request);
            // The real host measures a fresh survey on the server scene; the fake uses its current one.
            pending = () => completed(Last = maySubmit()
                ? ExchangeBindCommands.Bind(Session, LedgerCaller.AuthenticatedServer, request, Survey,
                    Session.Capture().Ledger!.Exchange is null ? new ExchangeSetUpFacts(Item, Elapsed) : null)
                : null);
        }

        /// <summary>The completion is lost for now; invoking the returned action runs the request and delivers it late.</summary>
        public Action Lose()
        {
            var run = Assert.IsType<Action>(pending);
            pending = null;
            return run;
        }

        public void Finish()
        {
            Assert.NotNull(pending);
            var run = pending;
            pending = null;
            run!();
        }
    }

    private sealed class Panel
    {
        public Panel(WorldExchange? exchange)
        {
            Host = new FakeHost(Ledger(exchange));
            Model = new(() => Now);
            Refresh();
        }

        public FakeHost Host { get; }
        public long Now { get; set; } = 10_000;
        public ExchangeBindModel Model { get; }
        public bool Enabled { get; set; } = true;
        public LedgerCommandRefusal Blocked { get; set; }

        public WorldExchange? Exchange => Host.Session.Capture().Ledger!.Exchange;

        public void Refresh()
        {
            var ledger = Host.Session.Capture().Ledger;
            Model.Apply(new ExchangeBindInput(ledger, Host.Session.SessionGeneration,
                ledger is null || !Host.IsBindingAvailable ? null : Host.CaptureBindCandidates(ledger, Host.Session.SessionGeneration),
                Enabled, Host.IsBindingAvailable, Blocked));
        }

        /// <summary>The card's button, wired as the screen and panel wire it.</summary>
        public PortBindRequest? Click(long? pressedAt = null)
        {
            var request = Model.Submit(pressedAt);
            if (request is not null)
                Host.SubmitBind(request, () => Enabled && Host.IsBindingAvailable, result =>
                {
                    Refresh();
                    Model.CompleteBind(request, result);
                });
            return request;
        }

        /// <summary>Past the double-click guard.</summary>
        public void Later() => Now += ExchangeBindModel.RepeatGuardMilliseconds;
    }

    [Fact]
    public void OneClickSetsUpAndBindsAtOnce()
    {
        var panel = new Panel(null);
        panel.Host.Elapsed = 11_480 * 60_000 + 500;
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        Assert.True(panel.Model.SetUpRequired);
        Assert.Equal("quarry", panel.Model.SelectedStationId);
        Assert.Equal(FakePort.QuarryPort, panel.Model.Card!.PortKey);
        Assert.Equal(string.Join(Environment.NewLine, "Cargo port-quarry · 12 m · empty · eligible", "Port for Quarry Exchange."),
            panel.Model.CardText);
        Assert.Equal(string.Empty, panel.Model.ChooseAnotherLabel);
        Assert.Equal(string.Empty, panel.Model.NoneText);

        var request = panel.Click();
        Assert.Equal(new PortBindRequest(panel.Host.Session.SessionGeneration, 3, "quarry", FakePort.QuarryPort, null), request);
        Assert.StartsWith("Setting up the Exchange", panel.Model.Status);
        panel.Host.Finish();

        Assert.True(panel.Host.Last!.Accepted);
        Assert.True(panel.Host.Last.SetUp);
        var ledger = panel.Host.Session.Capture().Ledger!;
        Assert.Equal(4, ledger.Revision); // one publish for both
        Assert.Equal(Item, ledger.Exchange!.ItemDefinitionId);
        Assert.Equal([new PortBinding("quarry", FakePort.QuarryPort, 4)], ledger.Exchange.Ports);
        Assert.Equal("Bound Quarry Exchange to Cargo port-quarry.", panel.Model.Status);
        Assert.Equal("foundry", panel.Model.SelectedStationId); // on to the station without a port
    }

    [Fact]
    public void TheEconomyClockAnchorsOnceAtTheFirstBind()
    {
        const long period = 60_000;
        var session = Session(Ledger(null));
        var survey = Survey(Candidate(FakePort.QuarryPort));
        var first = new PortBindRequest(session.SessionGeneration, 3, "quarry", FakePort.QuarryPort, null);
        var bound = ExchangeBindCommands.Bind(session, LedgerCaller.AuthenticatedServer, first, survey, new(Item, 100 * period));
        Assert.True(bound.Accepted && bound.SetUp);
        Assert.Equal(100, session.Capture().Ledger!.State.Tick);

        // The same request again (a repeat), with a later clock: stale, nothing moves.
        var before = session.Capture();
        var repeat = ExchangeBindCommands.Bind(session, LedgerCaller.AuthenticatedServer, first, survey, new(Item, 200 * period));
        Assert.Equal(LedgerCommandRefusal.StaleRevision, repeat.Refusal);
        Assert.False(repeat.SetUp);
        Assert.Same(before, session.Capture());

        // The second station's bind, and a set-up offered for it, leave the anchor alone.
        var second = new PortBindRequest(session.SessionGeneration, 4, "foundry", FakePort.FoundryPort, null);
        var other = ExchangeBindCommands.Bind(session, LedgerCaller.AuthenticatedServer, second,
            Survey(Candidate(FakePort.FoundryPort, (FakePort.QuarryPort, 2_100))), new(Item, 300 * period));
        Assert.True(other.Accepted);
        Assert.False(other.SetUp);
        Assert.Equal(100, session.Capture().Ledger!.State.Tick);
    }

    [Fact]
    public void ARefusedFirstBindSetsNothingUp()
    {
        var session = Session(Ledger(null));
        var before = session.Capture();
        var request = new PortBindRequest(session.SessionGeneration, 3, "quarry", FakePort.QuarryPort, null);
        var loot = Candidate(FakePort.QuarryPort) with { IsLootContainer = true };
        var refused = ExchangeBindCommands.Bind(session, LedgerCaller.AuthenticatedServer, request, Survey(loot), new(Item, 0));
        Assert.Equal(LedgerCommandRefusal.PortIneligible, refused.Refusal);
        Assert.Equal(PortBindRefusal.LootContainer, refused.BindRefusal);
        Assert.False(refused.SetUp);
        Assert.Same(before, session.Capture());

        // No set-up facts (an unreadable clock never reaches the ledger as a number): the Exchange is still required.
        var without = ExchangeBindCommands.Bind(session, LedgerCaller.AuthenticatedServer, request, Survey(Candidate(FakePort.QuarryPort)));
        Assert.Equal(LedgerCommandRefusal.ExchangeNotSetUp, without.Refusal);
        var badClock = ExchangeBindCommands.Bind(session, LedgerCaller.AuthenticatedServer, request,
            Survey(Candidate(FakePort.QuarryPort)), new(Item, -1));
        Assert.Equal(LedgerCommandRefusal.DomainRejected, badClock.Refusal);
        Assert.Same(before, session.Capture());
    }

    [Fact]
    public void ADoubleClickAndARepeatSendOneRequest()
    {
        var panel = new Panel(null);
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        Assert.NotNull(panel.Click());
        Assert.Null(panel.Click()); // in flight
        Assert.False(panel.Model.CanBind);
        panel.Refresh();
        Assert.Null(panel.Click());
        panel.Host.Finish();
        Assert.Single(panel.Host.Submitted);
        Assert.Single(panel.Exchange!.Ports);
    }

    [Fact]
    public void ASecondClickRightAfterTheOutcomeDoesNotMoveThePortAgain()
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        panel.Model.SelectStation("quarry"); // the player's own choice stays selected only until a bind succeeds
        Assert.NotNull(panel.Click());
        panel.Host.Finish();

        // The card now offers to move the quarry's port to another empty crate: the second click of a double click.
        panel.Host.Survey = Survey(new Dictionary<string, CurrentPortState> { [FakePort.QuarryPort] = CurrentPortState.Empty },
            Candidate(NewKey));
        panel.Refresh();
        panel.Model.SelectStation("quarry");
        Assert.True(panel.Model.CanRebind);
        panel.Now += ExchangeBindModel.RepeatGuardMilliseconds - 1;
        Assert.Null(panel.Click());
        Assert.Single(panel.Host.Submitted);

        panel.Now++;
        Assert.NotNull(panel.Click()); // a deliberate click later does move it
        panel.Host.Finish();
        Assert.Equal("Moved the port of Quarry Exchange to Cargo port-quarry-2.", panel.Model.Status);
    }

    [Fact]
    public void TheCardSuggestsReadyThenNamedThenEmptyThenNearest()
    {
        var panel = new Panel(Exchange());
        var full = new PortStack[] { new(Item, 1m, false) };
        panel.Host.Survey = Survey(
            Candidate("near-full") with { DistanceMeters = 3, Contents = full },
            Candidate("far-empty") with { DistanceMeters = 20 },
            Candidate("far-named") with { DistanceMeters = 40, Contents = full, IsNamed = true },
            Candidate("near-empty") with { DistanceMeters = 9 },
            Candidate("linked") with { DistanceMeters = 1, ConveyorConnected = true, IsNamed = true });
        panel.Refresh();
        // The linked crate is listed only if the rules would bind it, and then after every Ready one.
        var order = panel.Model.Candidates.Select(c => c.PortKey).ToList();
        if (order.Count == 5) { Assert.Equal("linked", order[4]); order.RemoveAt(4); }
        else Assert.Equal("linked", Assert.Single(panel.Model.Hidden).PortKey);
        Assert.Equal(["far-named", "near-empty", "far-empty", "near-full"], order);
        Assert.Equal("far-named", panel.Model.Card!.PortKey);
        Assert.Equal($"Not this one? Choose another ({panel.Model.Candidates.Count - 1})", panel.Model.ChooseAnotherLabel);
        Assert.False(panel.Model.ChooserOpen);
        panel.Model.ToggleChooser();
        Assert.True(panel.Model.ChooserOpen);

        panel.Model.SelectCandidate("near-full");
        Assert.False(panel.Model.ChooserOpen);
        Assert.StartsWith("Cargo near-full · 3 m · 1 stack · eligible", panel.Model.CardText);
        panel.Refresh();
        Assert.Equal("near-full", panel.Model.Card!.PortKey);
        Assert.Equal("near-full", panel.Click()!.PortKey);
    }

    [Fact]
    public void WithNothingBindableTheNearestThreeRefusalsAreShown()
    {
        var panel = new Panel(null);
        panel.Host.Survey = Survey(
            Candidate("loot") with { DistanceMeters = 8, IsLootContainer = true },
            Candidate("ship") with { DistanceMeters = 5, IsStatic = false },
            Candidate("unsure") with { DistanceMeters = 9, IsLootContainer = null },
            Candidate("farther") with { DistanceMeters = 30, IsStatic = false });
        panel.Refresh();
        Assert.Null(panel.Model.Card);
        Assert.Equal(string.Empty, panel.Model.CardText);
        var lines = panel.Model.NoneText.Split(Environment.NewLine);
        Assert.Equal("No crate here can be a port for Quarry Exchange.", lines[0]);
        Assert.Equal(4, lines.Length);
        Assert.StartsWith("Cargo ship · 5 m · empty: ", lines[1]);
        Assert.StartsWith("Cargo loot · 8 m · empty: ", lines[2]);
        Assert.Contains("loot crate", lines[2]);
        Assert.NotEmpty(panel.Model.CopyableDiagnostics);
        Assert.Null(panel.Click());
        Assert.Empty(panel.Host.Submitted);
        Assert.Null(panel.Exchange);

        panel.Host.Survey = PortBindSurvey.Empty;
        panel.Refresh();
        Assert.StartsWith("No containers found within 50 m.", panel.Model.NoneText);
    }

    [Fact]
    public void AStationWhoseOnlyNearbyCrateIsItsPortSaysSo()
    {
        var panel = new Panel(Exchange(QuarryBound, FoundryBound));
        panel.Host.Survey = Survey(new Dictionary<string, CurrentPortState> { [FakePort.QuarryPort] = CurrentPortState.Empty },
            Candidate(FakePort.QuarryPort, (FakePort.FoundryPort, 3_000)));
        panel.Refresh();
        Assert.Equal("Quarry Exchange has its port. Stand near another cargo container to move it.", panel.Model.NoneText);
    }

    private static PortBindCandidate At(string key, double meters) => Candidate(key) with { DistanceMeters = meters };

    [Fact]
    public void TheShownCrateIsHeldWhenAnotherRanksHigher()
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(At("a", 5), At("b", 9));
        panel.Refresh();
        Assert.Equal("a", panel.Model.Card!.PortKey);
        panel.Host.Survey = Survey(At("a", 12), At("b", 3) with { IsNamed = true });
        panel.Refresh();
        Assert.Equal("b", panel.Model.Candidates[0].PortKey); // ranks first now
        Assert.Equal("a", panel.Model.Card!.PortKey);
        Assert.StartsWith("Cargo a · 12 m", panel.Model.CardText);
        Assert.Equal("Not this one? Choose another (1)", panel.Model.ChooseAnotherLabel);
        Assert.Equal("a", panel.Click()!.PortKey);
    }

    [Theory]
    [InlineData(false)] // the suggestion
    [InlineData(true)] // the player's own choice
    public void ACrateSurvivesAPendingOrFailedSurveyAndOneListingWithoutIt(bool chosen)
    {
        var panel = new Panel(Exchange());
        var both = Survey(At("a", 5), At("b", 9));
        var key = chosen ? "b" : "a";
        var other = Survey(chosen ? At("a", 5) : At("b", 9));
        panel.Host.Survey = both;
        panel.Refresh();
        if (chosen) panel.Model.SelectCandidate("b");

        panel.Host.Measured = false; // pending
        panel.Refresh();
        Assert.Equal(key, panel.Model.Card!.PortKey);
        Assert.False(panel.Model.CanBind);
        Assert.Null(panel.Click());
        panel.Host.Measured = true;
        panel.Host.Survey = null; // failed
        panel.Refresh();
        Assert.Equal(key, panel.Model.Card!.PortKey);
        Assert.False(panel.Model.CanBind);

        panel.Host.Survey = other; // one listing without it, shown for several refreshes
        panel.Refresh();
        panel.Host.AgeSeconds = 4;
        panel.Refresh();
        Assert.Equal(key, panel.Model.Card!.PortKey);
        Assert.Contains("Not in the last listing.", panel.Model.CardText);
        Assert.False(panel.Model.CanBind);
        Assert.Equal(string.Empty, panel.Model.Status);

        panel.Host.Survey = both;
        panel.Refresh();
        Assert.Equal(key, panel.Model.Card!.PortKey);
        Assert.True(panel.Model.CanBind);
        Assert.Equal(key, panel.Click()!.PortKey); // nothing changed, so no guard
    }

    [Theory]
    [InlineData(false)] // gone from two listings
    [InlineData(true)] // listed, and refused
    public void AChangedCardSaysSoAndAPressBegunBeforeItDoesNotCount(bool refused)
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(At("a", 5), At("b", 9));
        panel.Refresh();
        panel.Model.SelectCandidate("b");
        var pressedOnB = panel.Now; // the button goes down on crate b

        if (!refused)
        {
            panel.Host.Survey = Survey(At("a", 5));
            panel.Refresh();
        }
        panel.Host.Survey = refused ? Survey(At("a", 5), At("b", 9) with { IsStatic = false }) : Survey(At("a", 5));
        panel.Now += 200;
        panel.Refresh();
        Assert.Equal("a", panel.Model.Card!.PortKey);
        Assert.Equal("Cargo b can no longer be picked. The card now shows Cargo a. Check it, then select.", panel.Model.Status);

        Assert.Null(panel.Click(pressedOnB)); // released after the swap
        panel.Now += ExchangeBindModel.RepeatGuardMilliseconds - 1;
        Assert.Null(panel.Click());
        var early = panel.Now;
        panel.Now += 5_000;
        Assert.Null(panel.Click(early)); // held through the guard
        Assert.Empty(panel.Host.Submitted);

        // The chosen crate comes back: no silent switch.
        panel.Host.Survey = Survey(At("a", 5), At("b", 9));
        panel.Refresh();
        Assert.Equal("a", panel.Model.Card!.PortKey);
        Assert.Null(panel.Model.SelectedPortKey);
        Assert.Equal("a", panel.Click()!.PortKey);
    }

    [Fact]
    public void AButtonThatTurnsIntoMoveIgnoresThePressAimedAtBind()
    {
        var panel = new Panel(Exchange(QuarryBound));
        panel.Host.Survey = Survey(Candidate(FakePort.FoundryPort, (FakePort.QuarryPort, 2_100)));
        panel.Refresh();
        panel.Click();
        panel.Host.Finish();

        // The next card arrives long after the outcome: the same button now moves the foundry's port.
        panel.Now += 5_000;
        var pressed = panel.Now;
        panel.Now += 100;
        panel.Host.Survey = Survey(new Dictionary<string, CurrentPortState> { [FakePort.FoundryPort] = CurrentPortState.Empty },
            Candidate(NewKey, (FakePort.QuarryPort, 2_100)));
        panel.Refresh();
        Assert.True(panel.Model.CanRebind);
        Assert.Null(panel.Click(pressed));
        panel.Now += ExchangeBindModel.RepeatGuardMilliseconds - 1;
        Assert.Null(panel.Click());
        panel.Now++;
        Assert.NotNull(panel.Click());
    }

    [Fact]
    public void CratesThatWouldReadTheSameAreNumbered()
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(At("y", 5) with { DisplayName = "Cargo" }, At("x", 5) with { DisplayName = "Cargo" }, At("z", 9) with { DisplayName = "Cargo" });
        panel.Refresh();
        Assert.Equal(["Cargo (1) · 5 m · empty · eligible", "Cargo (2) · 5 m · empty · eligible", "Cargo · 9 m · empty · eligible"],
            panel.Model.Candidates.Select(c => c.Label));
        Assert.Equal(["x", "y", "z"], panel.Model.Candidates.Select(c => c.PortKey));
    }

    [Fact]
    public void AfterTheLastStationIsBoundThePanelStaysOnIt()
    {
        var panel = new Panel(Exchange(QuarryBound));
        panel.Host.Survey = Survey(Candidate(FakePort.FoundryPort, (FakePort.QuarryPort, 2_100)));
        panel.Refresh();
        Assert.Equal("foundry", panel.Model.SelectedStationId);
        panel.Click();
        panel.Host.Finish();
        Assert.StartsWith("Bound Foundry", panel.Model.Status);
        Assert.DoesNotContain("can no longer", panel.Model.Status);
        panel.Host.Survey = Survey(new Dictionary<string, CurrentPortState> { [FakePort.FoundryPort] = CurrentPortState.Empty },
            Candidate(FakePort.FoundryPort, (FakePort.QuarryPort, 2_100)));
        panel.Refresh();
        Assert.Equal("foundry", panel.Model.SelectedStationId);
        Assert.EndsWith("has its port. Stand near another cargo container to move it.", panel.Model.NoneText);
    }

    [Fact]
    public void TheFullFlowBindsBothStationsAndMovesAPort()
    {
        var panel = new Panel(null);
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        panel.Click();
        panel.Host.Finish();

        // The foundry: 2 km from the quarry's port. Its card is already selected.
        panel.Host.Survey = Survey(Candidate(FakePort.FoundryPort, (FakePort.QuarryPort, 2_100)));
        panel.Refresh();
        panel.Later(); // a card for another station starts the guard
        Assert.Equal("foundry", panel.Model.SelectedStationId);
        panel.Click();
        panel.Host.Finish();
        Assert.StartsWith("Bound Foundry", panel.Model.Status);

        // Move the quarry's port once it is empty.
        panel.Later();
        panel.Host.Survey = Survey(new Dictionary<string, CurrentPortState> { [FakePort.QuarryPort] = CurrentPortState.Empty },
            Candidate(NewKey, (FakePort.FoundryPort, 2_000)));
        panel.Refresh();
        panel.Model.SelectStation("quarry");
        panel.Later();
        Assert.False(panel.Model.CanBind);
        Assert.True(panel.Model.CanRebind);
        Assert.Contains("Replaces the port of Quarry Exchange. The old crate must be empty first.", panel.Model.CardText);
        var rebind = panel.Click();
        Assert.Equal(FakePort.QuarryPort, rebind!.ReplacesPortKey);
        Assert.True(rebind.Rebind);
        panel.Host.Finish();
        Assert.Equal([new PortBinding("quarry", NewKey, 6), new PortBinding("foundry", FakePort.FoundryPort, 5)], panel.Exchange!.Ports);
    }

    [Fact]
    public void ARebindOfAnOccupiedPortIsListedAsIneligibleAndCannotBeSent()
    {
        var panel = new Panel(Exchange(QuarryBound, FoundryBound));
        panel.Host.Survey = Survey(new Dictionary<string, CurrentPortState> { [FakePort.QuarryPort] = CurrentPortState.Occupied },
            Candidate(NewKey, (FakePort.FoundryPort, 3_000)));
        panel.Refresh();
        Assert.Empty(panel.Model.Candidates); // refused containers are never pickable
        var row = Assert.Single(panel.Model.Hidden);
        Assert.False(row.Eligible);
        Assert.StartsWith("Empty Quarry Exchange's current port", row.Refusal);
        panel.Model.SelectCandidate(NewKey);
        Assert.False(panel.Model.CanRebind);
        Assert.Null(panel.Click());
        Assert.Empty(panel.Host.Submitted);
    }

    [Fact]
    public void LostBindTimesOutToRefreshAndALateCompletionCannotSettleANewerBind()
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort) with { DistanceMeters = 20 });
        panel.Refresh();
        Assert.NotNull(panel.Click());
        var late = panel.Host.Lose();

        panel.Now += ExchangeTabModel.CompletionTimeoutMilliseconds - 1;
        Assert.False(panel.Model.Expire());
        Assert.Equal(ExchangeBindStage.Submitting, panel.Model.Stage);
        panel.Now++;
        Assert.True(panel.Model.Expire());
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);
        Assert.Equal("No binding outcome was received in time. Check the station's port in the refreshed list.", panel.Model.Status);
        Assert.False(panel.Model.Expire());
        Assert.Single(panel.Host.Submitted);

        // An explicit second bind is in flight when the first one's completion arrives.
        panel.Later();
        var second = Assert.IsType<PortBindRequest>(panel.Click());
        late();
        Assert.Equal(ExchangeBindStage.Submitting, panel.Model.Stage);
        Assert.Equal(FakePort.QuarryPort, panel.Model.Stations.Single(s => s.Id == "quarry").PortKey);
        panel.Host.Finish();
        // The first bind already applied, so the second one is stale and nothing is bound twice.
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);
        Assert.Equal(ExchangeBindModel.ExchangeChanged, panel.Model.Status);
        Assert.Equal(2, panel.Host.Submitted.Count);
        Assert.Same(second, panel.Host.Submitted[1]);
        Assert.Single(panel.Exchange!.Ports, p => p.StationId == "quarry" && p.PortKey == FakePort.QuarryPort);
    }

    [Fact]
    public void ARefusedOrLostOutcomeIsReportedAndPublishesNothing()
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        var before = panel.Host.Session.Capture();
        panel.Click();
        // The host's fresh survey no longer lists it: the player sees why.
        panel.Host.Survey = Survey();
        panel.Host.Finish();
        Assert.Equal(ExchangeRefusalMessages.ForBind(PortBindRefusal.CandidateMissing), panel.Model.Status);
        Assert.Equal("Reason: CandidateMissing", panel.Model.ReasonLine);
        Assert.Same(before, panel.Host.Session.Capture());

        // The opt-in is switched off between the click and the server scene: no outcome, nothing written.
        panel.Later();
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        panel.Click();
        panel.Enabled = false;
        panel.Host.Finish();
        Assert.Contains("No binding outcome", panel.Model.Status);
        Assert.Same(before, panel.Host.Session.Capture());
        Assert.False(panel.Model.Visible);
    }

    // v0.2.0 hands-on check: an economy tick (one revision every 60 s) can publish at any moment.
    private static void EconomyTick(FakeHost host) =>
        Assert.True(host.Session.AdvanceEconomy(Context(host.Session), 1, 0).Accepted);

    [Fact]
    public void AnEconomyTickBeforeTheClickIsCarriedByTheRequest()
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        EconomyTick(panel.Host);
        panel.Refresh();
        Assert.Equal(4, panel.Click()!.ExpectedRevision);
        panel.Host.Finish();
        Assert.Equal("Bound Quarry Exchange to Cargo port-quarry.", panel.Model.Status);
    }

    [Fact]
    public void AnEconomyTickAfterTheClickBindsNothingAndResubmitsNothing()
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        panel.Click();
        EconomyTick(panel.Host);
        panel.Host.Finish();
        Assert.Equal(ExchangeBindModel.LedgerMovedOn, panel.Model.Status);
        Assert.Single(panel.Host.Submitted);
        Assert.Empty(panel.Exchange!.Ports);

        panel.Later();
        panel.Click();
        panel.Host.Finish();
        Assert.Equal("Bound Quarry Exchange to Cargo port-quarry.", panel.Model.Status);
    }

    // Holds under either bind rule: a crate that cannot trade is either not offered, or offered with its status said.
    [Theory]
    [InlineData(null, true)] // inside the settle window
    [InlineData(null, false)] // settled and still unreadable
    [InlineData(true, false)] // linked
    public void ACrateThatCannotTradeIsNeverCalledEligible(bool? connected, bool settling)
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort) with { ConveyorConnected = connected }) with { Settling = settling };
        panel.Refresh();
        if (panel.Model.Card is { } card)
        {
            Assert.DoesNotContain(" · eligible", card.Label);
            Assert.Contains(PortStatusText.ForPort(card.Status!), panel.Model.CardText);
            return;
        }
        Assert.Null(panel.Click());
        Assert.Equal(settling, panel.Model.Settling);
        if (settling)
        {
            Assert.Empty(panel.Model.Hidden);
            Assert.StartsWith("Checking connections…", panel.Model.SettlingText);
        }
        else Assert.StartsWith("No crate here can be a port", panel.Model.NoneText);
    }

    [Fact]
    public void OnceSettledTheCrateIsOfferedAsEligible()
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        Assert.False(panel.Model.Settling);
        Assert.EndsWith(" · eligible", panel.Model.Card!.Label);
        Assert.Empty(panel.Model.Hidden);
        Assert.False(PortBindSurvey.SameFacts(Survey() with { Settling = true }, Survey()));
    }

    [Fact]
    public void AFailedSurveyIsToldApartFromAnEmptyOne()
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = null;
        panel.Refresh();
        Assert.True(panel.Model.SurveyUnavailable);
        Assert.False(panel.Model.SurveyPending);
        Assert.Empty(panel.Model.Candidates);
        Assert.Equal(string.Empty, panel.Model.NoneText);
        panel.Host.Survey = PortBindSurvey.Empty;
        panel.Refresh();
        Assert.False(panel.Model.SurveyUnavailable);
        Assert.Empty(panel.Model.Candidates);
    }

    [Fact]
    public void APendingSurveyIsToldApartAndTheLastOneShowsItsAge()
    {
        var panel = new Panel(Exchange());
        panel.Host.Measured = false;
        panel.Refresh();
        Assert.True(panel.Model.SurveyPending);
        Assert.False(panel.Model.SurveyUnavailable);
        Assert.Equal(string.Empty, panel.Model.SurveyAge);
        Assert.Empty(panel.Model.Candidates);

        panel.Host.Measured = true;
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        Assert.False(panel.Model.SurveyPending);
        Assert.Equal("Nearby containers listed just now.", panel.Model.SurveyAge);
        Assert.Single(panel.Model.Candidates);

        // Between surveys the same list stays, with its age.
        panel.Host.AgeSeconds = 3;
        panel.Refresh();
        Assert.Equal("Nearby containers listed 3 s ago.", panel.Model.SurveyAge);
        Assert.Single(panel.Model.Candidates);

        // Not shown when the section is hidden.
        panel.Enabled = false;
        panel.Refresh();
        Assert.Equal(string.Empty, panel.Model.SurveyAge);
        Assert.False(panel.Model.SurveyPending);
    }

    [Theory]
    [InlineData(true, true, LedgerCommandRefusal.None)] // the control: visible and unblocked, the bind is offered
    [InlineData(false, true, LedgerCommandRefusal.None)]
    [InlineData(true, false, LedgerCommandRefusal.None)]
    [InlineData(true, true, LedgerCommandRefusal.UntestedGameBuild)]
    [InlineData(true, true, LedgerCommandRefusal.Quarantined)]
    public void TheSectionIsHiddenOrReadOnlyUnlessOptedInAvailableAndUnblocked(bool enabled, bool available, LedgerCommandRefusal blocked)
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Enabled = enabled;
        panel.Host.IsBindingAvailable = available;
        panel.Blocked = blocked;
        panel.Refresh();
        Assert.Equal(enabled && available, panel.Model.Visible);
        if (panel.Model.Visible) Assert.Equal(ExchangeRefusalMessages.ForLedger(blocked), panel.Model.ReadOnlyReason);
        var allowed = enabled && available && blocked == LedgerCommandRefusal.None;
        Assert.Equal(allowed, panel.Model.CanBind);
        Assert.Equal(allowed, panel.Click() is not null);
        Assert.Equal(allowed ? 1 : 0, panel.Host.Submitted.Count);
    }
}
