using System.Text;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// R01 N1 binding: the bind-time rules (D1 list within 50 m, D2 a static, non-loot cargo block, D4 rebind only when the current port
/// is empty or missing), BindStationPort through the ledger gate, the fail-closed IExchangeBindHost default, and the
/// Exchange tab's set-up workflow against a fake host. Every refusal publishes nothing and has a player message.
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

    internal static PortBindSurvey Survey(params PortBindCandidate[] candidates) => new(candidates, null) { Settled = true };

    private static PortBindSurvey Survey(IReadOnlyDictionary<string, CurrentPortState> bound, params PortBindCandidate[] candidates) =>
        new(candidates, bound) { Settled = true };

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

    // ADR-010 amendment 9: static and loot readings are not trusted in a session's first minute, and loot is never read again
    // after the bind, so no bind is decided before the survey is settled. An unreadable age is not settled either.
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(null, false)]
    [InlineData(null, true)]
    public void ABindWaitsForTheSettleWindowWhateverTheConveyorSays(bool? connected, bool settling)
    {
        var candidate = Candidate(FakePort.QuarryPort) with { ConveyorConnected = connected };
        var survey = Survey(candidate) with { Settled = false, Settling = settling, SessionAgeSeconds = settling ? 26 : null, SettleWindowSeconds = 60 };
        Assert.Equal(PortBindRefusal.NotSettled, PortBindRules.Evaluate(Ledger(Exchange()), "quarry", null, candidate, survey).Refusal);
        Assert.Equal(PortBindRefusal.NotSettled, PortBindRules.Evaluate(Ledger(Exchange()), "quarry", null, candidate, null).Refusal);
        var session = Session(Ledger(Exchange()));
        var before = session.Capture();
        var result = session.BindStationPort(Context(session), "quarry", candidate.PortKey, null, survey);
        Assert.Equal((LedgerCommandRefusal.PortIneligible, PortBindRefusal.NotSettled), (result.Refusal, result.BindRefusal));
        Assert.Same(before, session.Capture());
        Assert.Equal(settling ? "Checking connections… Ready in 34 s." : ExchangeRefusalMessages.ForBind(PortBindRefusal.NotSettled),
            ExchangeRefusalMessages.ForBindResult(result));
        Assert.True(session.BindStationPort(Context(session), "quarry", candidate.PortKey, null, Survey(candidate)).Accepted);
    }

    // ADR-010 amendment 9: conveyor links never refuse a bind, and the facts carry the verdict as measured, not assumed.
    [Theory]
    [InlineData(true, PortWriters.Shared)]
    [InlineData(null, PortWriters.Unknown)]
    [InlineData(false, PortWriters.Isolated)]
    public void ConveyorLinksDoNotRefuseABindAndTheFactsCarryTheMeasuredVerdict(bool? connected, PortWriters expected)
    {
        var candidate = Candidate(FakePort.FoundryPort, (FakePort.QuarryPort, 2_000)) with { ConveyorConnected = connected };
        var verdict = PortBindRules.Evaluate(Ledger(Exchange(QuarryBound)), "foundry", null, candidate, Survey(candidate));
        Assert.True(verdict.Eligible);
        Assert.Equal(expected, verdict.Facts!.Writers);
        Assert.Null(verdict.Diagnostics);
        // Every other rule still refuses a linked crate.
        var moving = candidate with { IsStatic = false };
        Assert.Equal(PortBindRefusal.NotStatic, PortBindRules.Evaluate(Ledger(Exchange(QuarryBound)), "foundry", null, moving, Survey(moving)).Refusal);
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

        // No entry for the current port is unknown and refuses; no survey at all is not settled.
        Assert.Equal(PortBindRefusal.CurrentPortUnknown, PortBindRules.Evaluate(ledger, "quarry", FakePort.QuarryPort, candidate, Survey(candidate)).Refusal);
        Assert.Equal(PortBindRefusal.NotSettled, PortBindRules.Evaluate(ledger, "quarry", FakePort.QuarryPort, candidate, null).Refusal);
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
        // R01 N1d: ExchangeHost wakes the tick after an accepted set-up (ExchangeHostTests); the panel never wakes it too.
        Assert.Contains("binder.SubmitSetUp(request, maySubmit, completed)", source);
        Assert.Empty(System.Text.RegularExpressions.Regex.Matches(source, @"WakeEconomy\b"));
        Assert.Contains("PortBindSurvey.SameFacts(previous, read.Survey)", source);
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

    // ---- The Exchange tab's set-up workflow against a fake host ----------------------------------------------------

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
        public PortBindSurvey? Survey { get; set; }
        /// <summary>False: no survey measured yet (pending). AgeSeconds: how old the measured one is.</summary>
        public bool Measured { get; set; } = true;
        public int AgeSeconds { get; set; }
        public List<object> Submitted { get; } = [];

        public void SetBindViewOpen(bool open) { }

        public void RequestBindSurvey() { }

        public PortBindSurveyRead? CaptureBindCandidates(WorldLedger ledger, Guid sessionGeneration) =>
            Measured ? new(Survey, AgeSeconds) : null;

        public void SubmitSetUp(ExchangeSetUpRequest request, Func<bool> maySubmit, Action<LedgerCommandResult?> completed)
        {
            Assert.Null(pending);
            Submitted.Add(request);
            pending = () => completed(maySubmit() ? ExchangeBindCommands.SetUp(Session, LedgerCaller.AuthenticatedServer, request, Item, 0) : null);
        }

        public void SubmitBind(PortBindRequest request, Func<bool> maySubmit, Action<PortBindResult?> completed)
        {
            Assert.Null(pending);
            Submitted.Add(request);
            // The real host measures a fresh survey on the server scene; the fake uses its current one.
            pending = () => completed(maySubmit() ? ExchangeBindCommands.Bind(Session, LedgerCaller.AuthenticatedServer, request, Survey) : null);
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
        public long Now { get; set; } = 1_000;
        public ExchangeBindModel Model { get; }
        public bool Enabled { get; set; } = true;
        public LedgerCommandRefusal Blocked { get; set; }

        public void Refresh()
        {
            var ledger = Host.Session.Capture().Ledger;
            Model.Apply(new ExchangeBindInput(ledger, Host.Session.SessionGeneration,
                ledger?.Exchange is null || !Host.IsBindingAvailable ? null : Host.CaptureBindCandidates(ledger, Host.Session.SessionGeneration),
                Enabled, Host.IsBindingAvailable, Blocked));
        }

        public ExchangeSetUpRequest? ApplySetUp()
        {
            var request = Model.BeginSetUp();
            if (request is not null)
                Host.SubmitSetUp(request, () => Enabled && Host.IsBindingAvailable, result =>
                {
                    Refresh();
                    Model.CompleteSetUp(request, result);
                });
            return request;
        }

        public PortBindRequest? ApplyBind()
        {
            var request = Model.BeginBind();
            if (request is not null)
                Host.SubmitBind(request, () => Enabled && Host.IsBindingAvailable, result =>
                {
                    Refresh();
                    Model.CompleteBind(request, result);
                });
            return request;
        }
    }

    [Fact]
    public void LostSetUpTimesOutToRefreshAndALateCompletionIsIgnored()
    {
        const string timedOut = "No set-up outcome was received in time. Check the refreshed Exchange.";
        var panel = new Panel(null);
        panel.Model.OfferSetUp();
        Assert.NotNull(panel.ApplySetUp());
        var late = panel.Host.Lose();

        panel.Now += ExchangeTabModel.CompletionTimeoutMilliseconds - 1;
        Assert.False(panel.Model.Expire());
        Assert.Equal(ExchangeBindStage.Submitting, panel.Model.Stage);
        panel.Now++;
        Assert.True(panel.Model.Expire());
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);
        Assert.Equal(timedOut, panel.Model.Status);
        Assert.False(panel.Model.Expire());
        Assert.Single(panel.Host.Submitted);

        late(); // applied on the server after the timeout
        Assert.Equal(timedOut, panel.Model.Status);
        Assert.False(panel.Model.SetUpRequired);
        Assert.False(panel.Model.CanSetUp);
        Assert.Single(panel.Host.Submitted);
    }

    [Fact]
    public void LostBindTimesOutToRefreshAndALateCompletionCannotSettleANewerBind()
    {
        var panel = new Panel(WorldExchange.Create(Item));
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort) with { DistanceMeters = 20 });
        panel.Refresh();
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        panel.Model.OfferBind();
        Assert.NotNull(panel.ApplyBind());
        var late = panel.Host.Lose();

        panel.Now += ExchangeTabModel.CompletionTimeoutMilliseconds;
        Assert.True(panel.Model.Expire());
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);
        Assert.Equal("No binding outcome was received in time. Check the station's port in the refreshed list.", panel.Model.Status);
        Assert.Single(panel.Host.Submitted);

        // An explicit second bind is in flight when the first one's completion arrives.
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        panel.Model.OfferBind();
        var second = Assert.IsType<PortBindRequest>(panel.ApplyBind());
        late();
        Assert.Equal(ExchangeBindStage.Submitting, panel.Model.Stage);
        Assert.Equal(FakePort.QuarryPort, panel.Model.Stations.Single(s => s.Id == "quarry").PortKey);
        panel.Host.Finish();
        // The first bind already applied, so the second one is stale and nothing is bound twice.
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);
        Assert.Equal("The Exchange changed. Review the port again before confirming.", panel.Model.Status);
        Assert.Equal(2, panel.Host.Submitted.Count);
        Assert.Same(second, panel.Host.Submitted[1]);
        Assert.Single(panel.Host.Session.Capture().Ledger!.Exchange!.Ports, p => p.StationId == "quarry" && p.PortKey == FakePort.QuarryPort);
    }

    [Fact]
    public void TheFullFlowSetsUpBindsBothStationsAndRebindsWithAConfirmationEachTime()
    {
        var panel = new Panel(null);
        Assert.True(panel.Model.Visible);
        Assert.True(panel.Model.SetUpRequired);
        Assert.True(panel.Model.CanSetUp);
        Assert.Null(panel.ApplySetUp()); // nothing is sent before the confirmation
        panel.Model.OfferSetUp();
        Assert.Equal(ExchangeBindStage.ConfirmSetUp, panel.Model.Stage);
        Assert.Contains("iron ore", panel.Model.Prompt);
        Assert.Empty(panel.Host.Submitted);
        var setUp = panel.ApplySetUp();
        Assert.Equal(new ExchangeSetUpRequest(panel.Host.Session.SessionGeneration, 3), setUp);
        Assert.Equal(ExchangeBindStage.Submitting, panel.Model.Stage);
        panel.Host.Finish();
        Assert.Contains("is set up", panel.Model.Status);
        Assert.Equal(Item, panel.Host.Session.Capture().Ledger!.Exchange!.ItemDefinitionId);
        Assert.False(panel.Model.SetUpRequired);

        // The quarry: three containers; the linked one binds as a paused port, the loot one is refused.
        panel.Host.Survey = Survey(
            Candidate(FakePort.QuarryPort) with { DistanceMeters = 20 },
            Candidate("port-conveyor") with { ConveyorConnected = true, DistanceMeters = 5 },
            Candidate("port-loot") with { IsLootContainer = null, DistanceMeters = 8 });
        panel.Refresh();
        Assert.Equal(["quarry", "foundry"], panel.Model.Stations.Select(s => s.Id));
        Assert.Equal("quarry", panel.Model.SelectedStationId);
        Assert.Equal(["port-conveyor", FakePort.QuarryPort], panel.Model.Candidates.Select(c => c.PortKey)); // only what would bind now
        Assert.EndsWith(" · trading paused", panel.Model.Candidates[0].Label);
        Assert.EndsWith(" · eligible", panel.Model.Candidates[1].Label);
        Assert.Equal(["port-loot"], panel.Model.Hidden.Select(c => c.PortKey));
        Assert.Equal("1 nearby container can't be a port.", panel.Model.HiddenSummary);
        Assert.Equal(string.Empty, panel.Model.HiddenText); // collapsed until "Why?"
        panel.Model.ToggleHidden();
        Assert.Contains("could not confirm it is not a loot container", panel.Model.HiddenText);
        Assert.Contains("8 m", panel.Model.HiddenText);
        Assert.NotEmpty(panel.Model.CopyableDiagnostics);
        panel.Model.SelectCandidate("port-loot"); // not pickable
        Assert.Null(panel.Model.SelectedPortKey);
        Assert.False(panel.Model.CanBind);
        panel.Model.OfferBind();
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);

        panel.Model.SelectCandidate(FakePort.QuarryPort);
        Assert.True(panel.Model.CanBind);
        Assert.False(panel.Model.CanRebind);
        panel.Model.OfferBind();
        Assert.Contains("Bind Cargo port-quarry as the port of Quarry Exchange?", panel.Model.Prompt);
        Assert.Empty(panel.Host.Submitted.OfType<PortBindRequest>());
        var bind = panel.ApplyBind();
        Assert.Equal(new PortBindRequest(panel.Host.Session.SessionGeneration, 4, "quarry", FakePort.QuarryPort, null), bind);
        panel.Host.Finish();
        Assert.Equal("Bound Quarry Exchange to Cargo port-quarry.", panel.Model.Status);
        Assert.Null(panel.Model.SelectedPortKey);
        Assert.Equal(FakePort.QuarryPort, panel.Model.Stations[0].PortKey);

        // The foundry: 2 km from the quarry's port.
        panel.Host.Survey = Survey(Candidate(FakePort.FoundryPort, (FakePort.QuarryPort, 2_100)));
        panel.Refresh();
        panel.Model.SelectStation("foundry");
        panel.Model.SelectCandidate(FakePort.FoundryPort);
        panel.Model.OfferBind();
        panel.ApplyBind();
        panel.Host.Finish();
        Assert.StartsWith("Bound Foundry", panel.Model.Status);

        // Rebind the quarry once its port is empty.
        panel.Host.Survey = new PortBindSurvey([Candidate(NewKey, (FakePort.FoundryPort, 2_000))],
            new Dictionary<string, CurrentPortState> { [FakePort.QuarryPort] = CurrentPortState.Empty }) { Settled = true };
        panel.Refresh();
        panel.Model.SelectStation("quarry");
        panel.Model.SelectCandidate(NewKey);
        Assert.False(panel.Model.CanBind);
        Assert.True(panel.Model.CanRebind);
        panel.Model.OfferBind();
        Assert.StartsWith("Rebind Quarry Exchange to Cargo port-quarry-2?", panel.Model.Prompt);
        var rebind = panel.ApplyBind();
        Assert.Equal(FakePort.QuarryPort, rebind!.ReplacesPortKey);
        Assert.True(rebind.Rebind);
        panel.Host.Finish();
        Assert.Equal("Rebound Quarry Exchange to Cargo port-quarry-2.", panel.Model.Status);
        Assert.Equal([new PortBinding("quarry", NewKey, 7), new PortBinding("foundry", FakePort.FoundryPort, 6)],
            panel.Host.Session.Capture().Ledger!.Exchange!.Ports);
    }

    [Fact]
    public void ARebindOfAnOccupiedPortIsListedAsIneligibleAndCannotBeOffered()
    {
        var panel = new Panel(Exchange(QuarryBound));
        panel.Host.Survey = new PortBindSurvey([Candidate(NewKey)],
            new Dictionary<string, CurrentPortState> { [FakePort.QuarryPort] = CurrentPortState.Occupied }) { Settled = true };
        panel.Refresh();
        Assert.Empty(panel.Model.Candidates); // refused containers are never pickable
        var row = Assert.Single(panel.Model.Hidden);
        Assert.False(row.Eligible);
        Assert.StartsWith("Empty Quarry Exchange's current port", row.Refusal);
        panel.Model.SelectCandidate(NewKey);
        Assert.False(panel.Model.CanRebind);
        panel.Model.OfferBind();
        Assert.Null(panel.ApplyBind());
        Assert.Empty(panel.Host.Submitted);
    }

    [Fact]
    public void AChangeWhileConfirmingCancelsTheConfirmationWithoutSending()
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        panel.Model.OfferBind();
        Assert.Equal(ExchangeBindStage.ConfirmBind, panel.Model.Stage);

        // The container became ineligible (its grid started moving) before the player pressed Apply.
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort) with { IsStatic = false });
        panel.Refresh();
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);
        Assert.Equal("The Exchange changed. Review the port again before confirming.", panel.Model.Status);
        Assert.Null(panel.ApplyBind());

        // A conveyor was connected while confirming: still bindable, but the confirmation no longer says the truth.
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        panel.Model.OfferBind();
        Assert.DoesNotContain("paused", panel.Model.Prompt);
        PortBindCandidate Linked(string block) => Candidate(FakePort.QuarryPort) with
        {
            ConveyorConnected = true, Conveyor = new(true, true, 0, false, 1, true, PortLinkedBlocks.From([block]))
        };
        panel.Host.Survey = Survey(Linked("Sorter"));
        panel.Refresh();
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);
        Assert.Equal("The crate's connections changed. Review the port again before confirming.", panel.Model.Status);
        Assert.Null(panel.ApplyBind());
        // The crate is still selected; the new confirmation says trading is paused, and why.
        panel.Model.OfferBind();
        Assert.Equal(ExchangeBindStage.ConfirmBind, panel.Model.Stage);
        Assert.Contains("Trading paused. This crate is hooked up to Sorter.", panel.Model.Prompt);
        // Only a detail changed: the wording follows and the confirmation stays.
        panel.Host.Survey = Survey(Linked("Junction"));
        panel.Refresh();
        Assert.Equal(ExchangeBindStage.ConfirmBind, panel.Model.Stage);
        Assert.Contains("hooked up to Junction.", panel.Model.Prompt);
        Assert.DoesNotContain("Sorter", panel.Model.Prompt);
        // Another reason (a connected grid), then no link at all: a fresh confirmation each time.
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort) with { ConveyorConnected = null, Conveyor = new(true, true, 1, true, null, false) });
        panel.Refresh();
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);
        panel.Model.OfferBind();
        Assert.EndsWith(PortStatusText.ConnectedGrid, panel.Model.Prompt);
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);
        Assert.Null(panel.ApplyBind());

        // The ledger moved on (another command published) while confirming.
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        panel.Model.OfferBind();
        Assert.True(panel.Host.Session.SetExchangePaused(Context(panel.Host.Session), true).Accepted);
        panel.Refresh();
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);
        Assert.Null(panel.ApplyBind());
        Assert.Empty(panel.Host.Submitted);

        // Cancel returns to the list.
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        panel.Model.OfferBind();
        panel.Model.Cancel();
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);
        Assert.Null(panel.ApplyBind());
    }

    [Fact]
    public void ARefusedOrLostOutcomeIsReportedAndPublishesNothing()
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        panel.Model.OfferBind();
        var before = panel.Host.Session.Capture();
        panel.ApplyBind();
        // The host's fresh survey no longer lists it: the player sees why.
        panel.Host.Survey = Survey();
        panel.Host.Finish();
        Assert.Equal(ExchangeRefusalMessages.ForBind(PortBindRefusal.CandidateMissing), panel.Model.Status);
        Assert.Same(before, panel.Host.Session.Capture());

        // The opt-in is switched off between Apply and the server scene: no outcome, nothing written.
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        panel.Model.OfferBind();
        panel.ApplyBind();
        panel.Enabled = false;
        panel.Host.Finish();
        Assert.Contains("No binding outcome", panel.Model.Status);
        Assert.Same(before, panel.Host.Session.Capture());
        Assert.False(panel.Model.Visible);
    }

    [Fact]
    public void AChangeWhileConfirmingSetUpSaysToReviewTheExchange()
    {
        var panel = new Panel(null);
        panel.Model.OfferSetUp();
        Assert.Equal(ExchangeBindStage.ConfirmSetUp, panel.Model.Stage);
        panel.Blocked = LedgerCommandRefusal.UntestedGameBuild;
        panel.Refresh();
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);
        Assert.Equal("The Exchange changed. Review it again before setting it up.", panel.Model.Status);
        Assert.Null(panel.ApplySetUp());
        Assert.Empty(panel.Host.Submitted);
    }

    // v0.2.0 hands-on check: an economy tick (one revision every 60 s) landed while the player read the bind
    // confirmation, and Apply was refused "The Exchange changed". A tick changes nothing a bind depends on.
    private static void EconomyTick(FakeHost host) =>
        Assert.True(host.Session.AdvanceEconomy(Context(host.Session), 1, 0).Accepted);

    [Fact]
    public void AnEconomyTickWhileConfirmingABindKeepsTheConfirmationAtTheNewRevision()
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        panel.Model.OfferBind();
        var prompt = panel.Model.Prompt;

        EconomyTick(panel.Host);
        EconomyTick(panel.Host);
        panel.Refresh();
        Assert.Equal(ExchangeBindStage.ConfirmBind, panel.Model.Stage);
        Assert.Equal(prompt, panel.Model.Prompt);
        Assert.Equal(string.Empty, panel.Model.Status);

        var bind = Assert.IsType<PortBindRequest>(panel.ApplyBind());
        Assert.Equal(new PortBindRequest(panel.Host.Session.SessionGeneration, 5, "quarry", FakePort.QuarryPort, null), bind);
        panel.Host.Finish();
        Assert.Equal("Bound Quarry Exchange to Cargo port-quarry.", panel.Model.Status);
        Assert.Single(panel.Host.Session.Capture().Ledger!.Exchange!.Ports, p => p.StationId == "quarry");
    }

    [Fact]
    public void AnEconomyTickAfterApplyOffersTheSameBindAgainWithoutResubmitting()
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        panel.Model.OfferBind();
        var prompt = panel.Model.Prompt;
        var first = Assert.IsType<PortBindRequest>(panel.ApplyBind());

        // The tick publishes on the server scene between Apply and the bind: the ledger refuses it as stale.
        EconomyTick(panel.Host);
        panel.Host.Finish();
        Assert.Equal(ExchangeBindStage.ConfirmBind, panel.Model.Stage);
        Assert.Equal(ExchangeBindModel.LedgerMovedOn, panel.Model.Status);
        Assert.Equal(prompt, panel.Model.Prompt);
        Assert.Single(panel.Host.Submitted); // nothing is sent again without the player's Apply
        Assert.Empty(panel.Host.Session.Capture().Ledger!.Exchange!.Ports);

        var second = Assert.IsType<PortBindRequest>(panel.ApplyBind());
        Assert.Equal(first with { ExpectedRevision = 4 }, second);
        panel.Host.Finish();
        Assert.Equal("Bound Quarry Exchange to Cargo port-quarry.", panel.Model.Status);
    }

    [Fact]
    public void AStaleBindIsNotOfferedAgainAsUnchangedWhenTheCrateWasLinkedMeanwhile()
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        panel.Model.OfferBind();
        Assert.NotNull(panel.ApplyBind());
        EconomyTick(panel.Host);
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort) with { ConveyorConnected = true });
        panel.Host.Finish();
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);
        Assert.Equal("The Exchange changed. Review the port again before confirming.", panel.Model.Status);
        Assert.Null(panel.ApplyBind());
        Assert.Single(panel.Host.Submitted);
        panel.Model.OfferBind();
        Assert.EndsWith(PortStatusText.LinkedUnreadable, panel.Model.Prompt);
    }

    [Fact]
    public void ATickStillCancelsTheConfirmationWhenTheBindingsOrPauseChangedToo()
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort, (FakePort.FoundryPort, 2_100)), Candidate(FakePort.FoundryPort, (FakePort.QuarryPort, 2_100)));
        panel.Refresh();
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        panel.Model.OfferBind();

        // Another bind (the foundry's) published and a tick followed: the confirmation is reviewed again.
        var other = new PortBindRequest(panel.Host.Session.SessionGeneration, 3, "foundry", FakePort.FoundryPort, null);
        Assert.True(ExchangeBindCommands.Bind(panel.Host.Session, LedgerCaller.AuthenticatedServer, other, panel.Host.Survey).Accepted);
        EconomyTick(panel.Host);
        panel.Refresh();
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);
        Assert.Equal("The Exchange changed. Review the port again before confirming.", panel.Model.Status);

        // Paused (then a tick would follow): still stale, pausing is not an economy tick.
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        panel.Model.OfferBind();
        Assert.Equal(ExchangeBindStage.ConfirmBind, panel.Model.Stage);
        Assert.True(panel.Host.Session.SetExchangePaused(Context(panel.Host.Session), true).Accepted);
        panel.Refresh();
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);
        Assert.Null(panel.ApplyBind());
        Assert.Empty(panel.Host.Submitted);
    }

    [Fact]
    public void AStaleBindAfterABindingChangeIsNotOfferedAgain()
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort, (FakePort.FoundryPort, 2_100)), Candidate(FakePort.FoundryPort, (FakePort.QuarryPort, 2_100)));
        panel.Refresh();
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        panel.Model.OfferBind();
        panel.ApplyBind();
        var other = new PortBindRequest(panel.Host.Session.SessionGeneration, 3, "foundry", FakePort.FoundryPort, null);
        Assert.True(ExchangeBindCommands.Bind(panel.Host.Session, LedgerCaller.AuthenticatedServer, other, panel.Host.Survey).Accepted);
        panel.Host.Finish();
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);
        Assert.Equal("The Exchange changed. Review the port again before confirming.", panel.Model.Status);
        Assert.Single(panel.Host.Submitted);
    }

    [Fact]
    public void ACrateThatIsNotReadyCanBePickedAndTheConfirmationSaysWhyItWillNotTrade()
    {
        var panel = new Panel(Exchange());
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort) with { ConveyorConnected = null }) with
            { Settled = false, Settling = true, SessionAgeSeconds = 26, SettleWindowSeconds = 60 };
        panel.Refresh();
        // The settle window: nothing to pick, nothing listed as refused, and the settle message is shown.
        Assert.True(panel.Model.Settling);
        Assert.Empty(panel.Model.Candidates);
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        panel.Model.OfferBind();
        Assert.Equal(ExchangeBindStage.None, panel.Model.Stage);
        Assert.Empty(panel.Model.Hidden);
        Assert.Equal(string.Empty, panel.Model.HiddenSummary);
        Assert.Equal("Checking connections… Ready in 34 s.", panel.Model.SettlingText);

        // Settled and still unknown, or linked: pickable, and the confirmation says that trading is paused and why.
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort) with { ConveyorConnected = null });
        panel.Refresh();
        Assert.False(panel.Model.Settling);
        Assert.Empty(panel.Model.Hidden);
        Assert.EndsWith(" · trading paused", Assert.Single(panel.Model.Candidates).Label);
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        panel.Model.OfferBind();
        Assert.EndsWith(PortStatusText.Unreadable, panel.Model.Prompt);
        panel.Model.Cancel();
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort) with { ConveyorConnected = true });
        panel.Refresh();
        panel.Model.OfferBind();
        Assert.EndsWith(PortStatusText.LinkedUnreadable, panel.Model.Prompt);
        Assert.NotNull(panel.ApplyBind());
        panel.Host.Finish();
        Assert.StartsWith("Bound ", panel.Model.Status);
        // Ready: eligible, and the confirmation has nothing to warn about.
        panel = new Panel(Exchange());
        panel.Host.Survey = Survey(Candidate(FakePort.QuarryPort));
        panel.Refresh();
        Assert.EndsWith(" · eligible", Assert.Single(panel.Model.Candidates).Label);
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        panel.Model.OfferBind();
        Assert.DoesNotContain("paused", panel.Model.Prompt);
        Assert.Empty(panel.Model.Hidden);
        Assert.False(PortBindSurvey.SameFacts(Survey() with { Settling = true }, Survey()));
        Assert.False(PortBindSurvey.SameFacts(Survey() with { Settled = false }, Survey()));
    }

    [Fact]
    public void ARevisionWithoutAnExchangeKeepsTheSetUpConfirmationButASetUpCancelsIt()
    {
        var panel = new Panel(null);
        panel.Model.OfferSetUp();
        Assert.True(panel.Host.Session.Advance(Context(panel.Host.Session), 1).Accepted); // another publish, no Exchange yet
        panel.Refresh();
        Assert.Equal(ExchangeBindStage.ConfirmSetUp, panel.Model.Stage);
        Assert.Equal(new ExchangeSetUpRequest(panel.Host.Session.SessionGeneration, 4), panel.ApplySetUp());
        panel.Host.Finish();
        Assert.Contains("is set up", panel.Model.Status);

        // Set up elsewhere while confirming: stale (the Exchange now exists).
        var other = new Panel(null);
        other.Model.OfferSetUp();
        Assert.True(ExchangeBindCommands.SetUp(other.Host.Session, LedgerCaller.AuthenticatedServer,
            new(other.Host.Session.SessionGeneration, 3), Item, 0).Accepted);
        other.Refresh();
        Assert.Equal(ExchangeBindStage.None, other.Model.Stage);
        Assert.Null(other.ApplySetUp());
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

        // Not shown before set-up, nor when the section is hidden.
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
        panel.Model.SelectCandidate(FakePort.QuarryPort);
        var allowed = enabled && available && blocked == LedgerCommandRefusal.None;
        Assert.Equal(allowed, panel.Model.CanBind);
        panel.Model.OfferBind();
        if (allowed)
        {
            Assert.NotNull(panel.ApplyBind());
            Assert.Single(panel.Host.Submitted);
        }
        else
        {
            Assert.Null(panel.ApplyBind());
            Assert.Empty(panel.Host.Submitted);
        }
    }
}
