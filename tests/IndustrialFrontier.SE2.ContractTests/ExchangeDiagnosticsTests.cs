using IndustrialFrontier.Core;
using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// Player-safe Exchange diagnostics: a refusal carries its reason code and the raw facts, the text forms are bounded and
/// culture invariant, and the verbose decision log writes once per change (or per repeat interval) per subject.
/// </summary>
public sealed class ExchangeDiagnosticsTests
{
    private static readonly PortConveyorFacts Unregistered = new(true, false, 0, false, null, null);

    private static WorldLedger Ledger() =>
        WorldLedger.Create(3, FrontierState.Fixture(), exchange: WorldExchange.Create(FakePort.Item) with { Ports = [] });

    private static PortBindEligibility Refuse(PortBindCandidate candidate, double? age = 12.3) =>
        PortBindRules.Evaluate(Ledger(), "quarry", null, candidate,
            new PortBindSurvey([candidate], null) { Settling = true, SessionAgeSeconds = age, SettleWindowSeconds = 60 });

    [Fact]
    public void ARefusalCarriesTheConveyorFactsTheSettleTimerAndTheDistance()
    {
        var candidate = ExchangeBindingTests.Candidate("k1") with { IsLootContainer = null, ConveyorConnected = null, Conveyor = Unregistered };
        var verdict = Refuse(candidate);
        Assert.Equal(PortBindRefusal.LootUnknown, verdict.Refusal);
        var d = Assert.IsType<PortRefusalDiagnostics>(verdict.Diagnostics);
        Assert.Equal("LootUnknown", d.Code);
        Assert.Equal("k1", d.PortKey);
        Assert.True(d.IsStatic);
        Assert.Equal(Unregistered, d.Conveyor);
        Assert.True(d.Settling);
        Assert.Equal(12.3, d.SessionAgeSeconds);
        Assert.Equal(60, d.SettleWindowSeconds);
        Assert.Equal(12, d.DistanceMeters);
    }

    [Fact]
    public void EveryPlainRefusalHasItsCodeAndAnEligibleBindHasNone()
    {
        var notStatic = Refuse(ExchangeBindingTests.Candidate("k2") with { IsStatic = false });
        Assert.Equal("NotStatic", notStatic.Diagnostics!.Code);
        Assert.False(notStatic.Diagnostics.IsStatic);
        var good = ExchangeBindingTests.Candidate("k3");
        var ledger = Ledger();
        var ok = PortBindRules.Evaluate(ledger, "quarry", null, good, ExchangeBindingTests.Survey(good));
        Assert.True(ok.Eligible);
        Assert.Null(ok.Diagnostics);
    }

    [Fact]
    public void TheLineAndTheBlockAreBoundedInvariantAndNameTheReasonAndTheFacts()
    {
        var d = Refuse(ExchangeBindingTests.Candidate("k1") with { IsLootContainer = null, ConveyorConnected = null, Conveyor = Unregistered }).Diagnostics!;
        var line = d.ToLine();
        Assert.Contains("LootUnknown", line);
        Assert.Contains("registered no", line);
        Assert.Contains("hasConnectedSystems no", line);
        Assert.Contains("connectedSystems 0", line);
        Assert.Contains("settling yes", line);
        Assert.Contains("age 12.3 s", line);
        Assert.DoesNotContain('\n', line);
        var block = d.ToBlock("0.2.2");
        Assert.Contains("Reason: LootUnknown", block);
        Assert.Contains("Version: 0.2.2", block);
        Assert.Contains("registered: no", block);
        Assert.Contains("session age: 12.3 s", block);
        Assert.True(block.Length <= PortRefusalDiagnostics.MaxBlockLength);
        var hostile = d with { PortKey = new string('x', 5000) + "\r\nInjected" };
        Assert.True(hostile.ToBlock(new string('v', 5000)).Length <= PortRefusalDiagnostics.MaxBlockLength);
        Assert.DoesNotContain("\nInjected", hostile.ToBlock("1"));
    }

    [Fact]
    public void UnknownFactsReadUnknownNotNo()
    {
        var d = new PortRefusalDiagnostics("LootUnknown", null, null, null, null, new PortConveyorFacts(null, null, null, null, null, null), false, null, null, null);
        var block = d.ToBlock("");
        Assert.Contains("Container: unknown", block);
        Assert.Contains("Version: unknown", block);
        Assert.Contains("registered: unknown", block);
        Assert.Contains("session age: unknown", block);
    }

    [Fact]
    public void TheDecisionLogWritesOncePerChangeAndAgainAfterTheRepeatInterval()
    {
        long now = 0;
        var lines = new List<string>();
        var on = true;
        var log = new ExchangeDecisionLog(lines.Add, () => on, () => now);
        Assert.True(log.Log("p1", "a"));
        Assert.False(log.Log("p1", "a"));
        now += 29_000;
        Assert.False(log.Log("p1", "a"));
        Assert.True(log.Log("p1", "b"));
        Assert.True(log.Log("p2", "b"));
        now += 31_000;
        Assert.True(log.Log("p1", "b"));
        on = false;
        Assert.False(log.Log("p1", "c"));
        Assert.Equal(["a", "b", "b", "b"], lines);
    }

    [Fact]
    public void TheDecisionLogIsBoundedAndSurvivesAThrowingSinkOrSwitch()
    {
        var count = 0;
        var log = new ExchangeDecisionLog(_ => count++, () => true, () => 0);
        for (var i = 0; i < ExchangeDecisionLog.MaxSubjects * 3; i++) Assert.True(log.Log("s" + i, "x"));
        Assert.Equal(ExchangeDecisionLog.MaxSubjects * 3, count);
        Assert.False(new ExchangeDecisionLog(_ => throw new InvalidOperationException(), () => true).Log("a", "b"));
        Assert.False(new ExchangeDecisionLog(_ => { }, () => throw new InvalidOperationException()).Log("a", "b"));
        Assert.False(log.Log("", "x"));
    }

    [Fact]
    public void TheCheckAndBindLinesBucketTheDistanceAndNameTheOutcome()
    {
        var candidate = ExchangeBindingTests.Candidate("k1") with { DistanceMeters = 12.4, ConveyorConnected = null, Conveyor = Unregistered };
        var check = ExchangeDecisionLines.Check(candidate, settling: true);
        Assert.Contains("port check k1", check);
        Assert.Contains("near 20 m", check);
        Assert.Contains("registered no", check);
        Assert.Equal(check, ExchangeDecisionLines.Check(candidate with { DistanceMeters = 19.9 }, true));
        var request = new PortBindRequest(Guid.NewGuid(), 3, "quarry", "k1", null);
        Assert.Contains("no outcome", ExchangeDecisionLines.Bind(request, null));
        var refused = new PortBindResult(LedgerCommandRefusal.PortIneligible, PortBindRefusal.LootUnknown, null, null, null, false);
        Assert.Contains("LootUnknown", ExchangeDecisionLines.Bind(request, refused));
    }
}
