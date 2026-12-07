using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2;
using IndustrialFrontier.SE2.LedgerDriver;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Game.RuntimeSystems.GameSessions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Services.GameSessions;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.Multiplayer;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// In-memory stand-in for the ONE fixture container. Models the inspected native paths for a stackable,
/// indivisible item without metadata: all-or-nothing add into the existing stack, exact remove. Faults
/// can be injected to prove that anything other than the exact requested delta quarantines.
/// </summary>
internal sealed class FakeFixture : IFixtureInventory
{
    public const string Key = "grid[1052@8309,-10000,-276972]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0";
    public const string Item = "248b2687-a9c6-4806-8c55-d0fe4ba65784";
    public const string Other = "11111111-2222-4333-8444-555555555555";

    public List<FixtureStack> Stacks { get; } = [new(Item, 1, false)];
    public decimal UnitMass { get; set; } = 88;
    public decimal MassMax { get; set; } = 1050;
    public bool Stackable { get; set; } = true;
    public bool FitsFilter { get; set; } = true;
    public string ObservedKey { get; set; } = Key;
    public int Applies { get; private set; }
    public int Observes { get; private set; }
    public string? Unavailable { get; set; }
    public Func<FixtureIntent, decimal>? Fault { get; set; }
    public bool FailAfterRead { get; set; }

    public decimal Units => Stacks.Where(s => s.DefinitionId == Item).Sum(s => s.Amount);

    private decimal MassCurrent => Stacks.Sum(s => s.Amount * (s.DefinitionId == Item ? UnitMass : 10));

    public FixtureRead Observe(string itemDefinitionId)
    {
        Observes++;
        if (Unavailable is not null) return FixtureRead.Unavailable(Unavailable);
        if (FailAfterRead && Applies > 0) return FixtureRead.Unavailable("SessionUnloading");
        var target = Stacks.Any(s => s.DefinitionId == itemDefinitionId)
            ? new FixtureItemTraits(itemDefinitionId, Stackable, false, UnitMass, FitsFilter)
            : null;
        return new(new FixtureObservation(ObservedKey, Stacks.ToArray(), MassCurrent, MassMax, target, "Fake DCS"), null);
    }

    public decimal Apply(FixtureIntent intent)
    {
        Applies++;
        if (Fault is not null) return Fault(intent);
        return Move(intent.Direction == FixtureDirection.Deposit ? intent.Units : -intent.Units);
    }

    public decimal Move(decimal signed)
    {
        var index = Stacks.FindIndex(s => s.DefinitionId == Item);
        var next = Stacks[index].Amount + signed;
        if (next == 0) Stacks.RemoveAt(index);
        else Stacks[index] = Stacks[index] with { Amount = next };
        return Math.Abs(signed);
    }
}

[Collection("Isolated ledger runtime")]
public sealed class FixtureCommandTests
{
    private static readonly Guid OpA = new("a0000000-0000-4000-8000-00000000000a");
    private static readonly Guid OpB = new("b0000000-0000-4000-8000-00000000000b");

    private static FixtureIntent Deposit(long units = 5, long before = 1, Guid? id = null) =>
        new(id ?? OpA, FakeFixture.Key, FakeFixture.Item, FixtureDirection.Deposit, units, 12.50m, before);

    private static FixtureIntent Withdraw(long units = 2, long before = 6, Guid? id = null) =>
        new(id ?? OpB, FakeFixture.Key, FakeFixture.Item, FixtureDirection.Withdraw, units, 12.50m, before);

    // A grant is bound to the one live session generation it was issued for.
    private static FixtureWriteGrant GrantFor(LedgerSessionState session) =>
        FixtureWriteGrant.TryCreate(FakeFixture.Key, session.SessionGeneration)!;

    private static LedgerSessionState Active(long revision = 0, FixtureReceipt[]? receipts = null, decimal credits = 1_000m,
        int max = WorldLedgerCodec.MaxPayloadBytes)
    {
        var session = new LedgerSessionState(true, max, LedgerAuthorityEnvironment.SinglePlayer);
        var state = FrontierState.Fixture() with { Credits = credits };
        session.Init(Encoding.UTF8.GetString(WorldLedgerCodec.Encode(WorldLedger.Create(revision, state, fixtureReceipts: receipts))));
        session.MarkReady();
        Assert.Equal(LedgerSessionMode.Active, session.Mode);
        return session;
    }

    private static LedgerCommandContext Context(LedgerSessionState session, LedgerCaller? caller = null) =>
        new(caller ?? LedgerCaller.AuthenticatedServer, session.SessionGeneration, session.Capture().Revision);

    [Fact]
    public void WritesAreDefaultOffWithoutAGrantForTheExactKey()
    {
        var session = Active();
        var fixture = new FakeFixture();
        var before = session.Capture();
        var noGrant = session.ApplyFixture(Context(session), null, Deposit(), fixture);
        Assert.Equal(LedgerCommandRefusal.FixtureWritesDisabled, noGrant.Refusal);
        var otherKey = FixtureWriteGrant.TryCreate(FakeFixture.Key.Replace("/0", "/1"), session.SessionGeneration)!;
        Assert.Equal(LedgerCommandRefusal.FixtureWritesDisabled, session.ApplyFixture(Context(session), otherKey, Deposit(), fixture).Refusal);
        Assert.Same(before, session.Capture());
        Assert.Equal(0, fixture.Observes + fixture.Applies);
        Assert.Equal(1, fixture.Units);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Crate100")]
    [InlineData("grid[0@1,2,3]/1,2,3/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")]
    [InlineData("grid[1052@8309,-10000,-276972]/-26,16,31/F34DCA2C-CE6C-480F-9FCB-961BA22FF805/0")]
    [InlineData("grid[1052@8309,-10000,-276972]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0 ")]
    [InlineData("grid[1052@8309,-10000,-276972]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0\n")]
    [InlineData("grid[1052@unplaced]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")]
    public void GrantNeedsOneExactPositionalKey(string? key)
    {
        var generation = Guid.NewGuid();
        Assert.Null(FixtureWriteGrant.TryCreate(key, generation));
        Assert.False(FixtureWriteGrant.TryCreate(FakeFixture.Key, generation)!.Allows(key, generation));
    }

    [Fact]
    public void RuntimeGrantIsOffUnlessEnabledAndOnlyOnce()
    {
        try
        {
            var first = Active();
            LedgerRuntime.Disable();
            Assert.False(LedgerRuntime.TryGrantFixtureWrites(FakeFixture.Key));
            Assert.Null(LedgerRuntime.FixtureGrantFor(first));
            Assert.True(LedgerRuntime.TryEnable(null));
            Assert.Null(LedgerRuntime.FixtureGrantFor(first));
            Assert.False(LedgerRuntime.TryGrantFixtureWrites("Crate100"));
            Assert.True(LedgerRuntime.TryGrantFixtureWrites(FakeFixture.Key));
            Assert.False(LedgerRuntime.TryGrantFixtureWrites(FakeFixture.Key));
            var grant = LedgerRuntime.FixtureGrantFor(first)!;
            Assert.True(grant.Allows(FakeFixture.Key, first.SessionGeneration));
            Assert.Same(grant, LedgerRuntime.FixtureGrantFor(first));
            Assert.Null(LedgerRuntime.FixtureGrantFor(null));
            // Bound to the first session: a reload or another world in the same process never gets one.
            var second = Active();
            Assert.Null(LedgerRuntime.FixtureGrantFor(second));
            Assert.False(grant.Allows(FakeFixture.Key, second.SessionGeneration));
            LedgerRuntime.Disable();
            Assert.Null(LedgerRuntime.FixtureGrantFor(first));
        }
        finally { LedgerRuntime.Disable(); }
    }

    [Fact]
    public void GrantIssuedForOneSessionCannotWriteAnotherWorld()
    {
        var issued = Active();
        var other = Active();
        var fixture = new FakeFixture();
        var stale = GrantFor(issued);
        Assert.Null(FixtureWriteGrant.TryCreate(FakeFixture.Key, Guid.Empty));
        Assert.Equal(LedgerCommandRefusal.FixtureWritesDisabled, other.ApplyFixture(Context(other), stale, Deposit(), fixture).Refusal);

        // The same world saved and reloaded is a new session generation: the old grant does not carry over.
        var reloaded = new LedgerSessionState(true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        reloaded.Init(issued.Capture().Text);
        reloaded.MarkReady();
        Assert.Equal(LedgerCommandRefusal.FixtureWritesDisabled, reloaded.ApplyFixture(Context(reloaded), stale, Deposit(), fixture).Refusal);
        Assert.Equal(0, fixture.Observes + fixture.Applies);
        Assert.True(issued.ApplyFixture(Context(issued), stale, Deposit(), fixture).Accepted);
    }

    [Fact]
    public void ReplayOfAnUncertainReceiptReportsUncertainAndNeverReRuns()
    {
        // An Active ledger can carry an Uncertain receipt (for example after a reviewed restoration).
        var receipt = FixtureExchange.Uncertain(Deposit(), 1, 1);
        var session = Active(revision: 1, receipts: [receipt]);
        var fixture = new FakeFixture();
        var before = session.Capture();
        var result = session.ApplyFixture(Context(session), GrantFor(session), Deposit(), fixture);
        Assert.Equal(LedgerCommandRefusal.FixtureUncertain, result.Refusal);
        Assert.False(result.Accepted);
        Assert.True(result.Replayed);
        Assert.False(result.NativeInvoked);
        Assert.Equal(FixtureOutcome.Uncertain, result.Receipt!.Outcome);
        Assert.Same(before, session.Capture());
        Assert.Equal(0, fixture.Observes + fixture.Applies);

        // An Applied receipt still replays as an accepted no-op.
        var applied = new FixtureReceipt(Deposit(), FixtureOutcome.Applied, 1, 6, 62.50m, 1);
        var clean = Active(revision: 1, receipts: [applied]);
        var replay = clean.ApplyFixture(Context(clean), GrantFor(clean), Deposit(), fixture);
        Assert.True(replay.Accepted);
        Assert.True(replay.Replayed);
        Assert.Equal(0, fixture.Observes + fixture.Applies);
    }

    [Fact]
    public void EngineReportingNothingMovedWithAnUnchangedContainerIsACleanRefusal()
    {
        var session = Active();
        var fixture = new FakeFixture { Fault = _ => 0m };
        var before = session.Capture();
        var result = session.ApplyFixture(Context(session), GrantFor(session), Deposit(), fixture);
        Assert.Equal(LedgerCommandRefusal.FixtureRejected, result.Refusal);
        Assert.Equal(FixtureRefusal.NothingMoved, result.FixtureRefusal);
        Assert.True(result.NativeInvoked);
        Assert.Null(result.Receipt);
        Assert.Same(before, session.Capture());
        Assert.Equal(LedgerSessionMode.Active, session.Mode);
        Assert.Equal(1, fixture.Units);

        // Zero reported but the container changed anyway is NOT a no-op: it quarantines.
        var moved = Active();
        var sneaky = new FakeFixture();
        sneaky.Fault = _ => { sneaky.Move(5); return 0m; };
        var uncertain = moved.ApplyFixture(Context(moved), GrantFor(moved), Deposit(), sneaky);
        Assert.Equal(LedgerCommandRefusal.FixtureUncertain, uncertain.Refusal);
        Assert.Equal(LedgerSessionMode.Quarantined, moved.Mode);
        Assert.False(FixtureVerification.NothingMoved(sneaky.Observe(FakeFixture.Item).Observation!, null, 0m));
    }

    public static TheoryData<LedgerCallerSource, bool> Callers() => new()
    {
        { LedgerCallerSource.Unknown, true },
        { LedgerCallerSource.RemoteClient, true },
        { LedgerCallerSource.RemoteClient, false },
        { LedgerCallerSource.Server, false },
        { LedgerCallerSource.LocalHost, false }
    };

    [Theory]
    [MemberData(nameof(Callers))]
    public void AuthorityGateRunsBeforeAnyNativeRead(LedgerCallerSource source, bool authenticated)
    {
        var session = Active();
        var fixture = new FakeFixture();
        var caller = new LedgerCaller(source, authenticated, RemoteClientId: source == LedgerCallerSource.RemoteClient ? 7UL : null);
        var result = session.ApplyFixture(Context(session, caller), GrantFor(session), Deposit(), fixture);
        Assert.False(result.Accepted);
        Assert.Equal(0, fixture.Observes + fixture.Applies);
    }

    [Fact]
    public void StaleRevisionGenerationAndInactiveModesRefuseWithoutNativeAccess()
    {
        var session = Active(3);
        var fixture = new FakeFixture();
        var stale = new LedgerCommandContext(LedgerCaller.AuthenticatedServer, session.SessionGeneration, 2);
        Assert.Equal(LedgerCommandRefusal.StaleRevision, session.ApplyFixture(stale, GrantFor(session), Deposit(), fixture).Refusal);
        var generation = new LedgerCommandContext(LedgerCaller.AuthenticatedServer, Guid.NewGuid(), 3);
        Assert.Equal(LedgerCommandRefusal.StaleSessionGeneration, session.ApplyFixture(generation, GrantFor(session), Deposit(), fixture).Refusal);
        var uninitialized = new LedgerSessionState(true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        uninitialized.Init((string?)null);
        uninitialized.MarkReady();
        Assert.False(uninitialized.ApplyFixture(new(LedgerCaller.AuthenticatedServer, uninitialized.SessionGeneration, 0), GrantFor(uninitialized),
            Deposit(), fixture).Accepted);
        var multiplayer = new LedgerSessionState(true, environment: LedgerAuthorityEnvironment.Multiplayer);
        multiplayer.Init(Encoding.UTF8.GetString(WorldLedgerCodec.Encode(WorldLedger.Create(0, FrontierState.Fixture()))));
        multiplayer.MarkReady();
        Assert.False(multiplayer.ApplyFixture(new(LedgerCaller.AuthenticatedServer, multiplayer.SessionGeneration, 0), GrantFor(multiplayer),
            Deposit(), fixture).Accepted);
        Assert.Equal(0, fixture.Observes + fixture.Applies);
    }

    [Fact]
    public void AppliedOperationReconcilesGoodsCreditsReceiptAndRevisionExactly()
    {
        var session = Active();
        var fixture = new FakeFixture();
        var result = session.ApplyFixture(Context(session), GrantFor(session), Deposit(), fixture);
        Assert.True(result.Accepted, result.Error);
        Assert.False(result.Replayed);
        Assert.True(result.NativeInvoked);
        Assert.Equal(1, fixture.Applies);
        Assert.Equal(6, fixture.Units);
        Assert.Equal(1, result.Before!.Amount(FakeFixture.Item));
        Assert.Equal(6, result.After!.Amount(FakeFixture.Item));
        Assert.Equal(result.Before.MassCurrent + 5 * 88, result.After.MassCurrent);
        var ledger = session.Capture().Ledger!;
        Assert.Equal(1, ledger.Revision);
        Assert.Equal(937.50m, ledger.State.Credits);
        Assert.Equal([new FixtureReceipt(Deposit(), FixtureOutcome.Applied, 1, 6, 62.50m, 1)], ledger.FixtureReceipts!);
        Assert.Equal(session.Capture().Payload!.Value.ToArray(), WorldLedgerCodec.Encode(ledger));

        var withdraw = session.ApplyFixture(Context(session), GrantFor(session), Withdraw(), fixture);
        Assert.True(withdraw.Accepted, withdraw.Error);
        Assert.Equal(4, fixture.Units);
        Assert.Equal(2, session.Capture().Revision);
        Assert.Equal(962.50m, session.Capture().Ledger!.State.Credits);
    }

    [Fact]
    public void ReplayIsAnAcceptedNoOpAndConflictingReuseRefuses()
    {
        var session = Active();
        var fixture = new FakeFixture();
        Assert.True(session.ApplyFixture(Context(session), GrantFor(session), Deposit(), fixture).Accepted);
        var applied = session.Capture();
        var observes = fixture.Observes;

        var replay = session.ApplyFixture(Context(session), GrantFor(session), Deposit(), fixture);
        Assert.True(replay.Accepted);
        Assert.True(replay.Replayed);
        Assert.False(replay.NativeInvoked);
        Assert.Equal(1, replay.Receipt!.Revision);
        Assert.Same(applied, session.Capture());
        Assert.Equal(observes, fixture.Observes);
        Assert.Equal(1, fixture.Applies);

        var conflict = session.ApplyFixture(Context(session), GrantFor(session), Deposit(4), fixture);
        Assert.Equal(LedgerCommandRefusal.OperationConflict, conflict.Refusal);
        Assert.Same(applied, session.Capture());
        Assert.Equal(6, fixture.Units);
    }

    public static TheoryData<string, FixtureRefusal> PreflightCases() => new()
    {
        { "stale", FixtureRefusal.StaleInventory },
        { "insufficientUnits", FixtureRefusal.InsufficientUnits },
        { "capacity", FixtureRefusal.InsufficientCapacity },
        { "missing", FixtureRefusal.TargetMissing },
        { "notStackable", FixtureRefusal.NotStackable },
        { "metadata", FixtureRefusal.Metadata },
        { "multiple", FixtureRefusal.MultipleStacks },
        { "filter", FixtureRefusal.FilterRejects },
        { "fractional", FixtureRefusal.FractionalQuantity },
        { "wrongKey", FixtureRefusal.WrongFixture }
    };

    [Theory]
    [MemberData(nameof(PreflightCases))]
    public void PreflightRefusalsNeverCallTheNativeEffect(string scenario, FixtureRefusal expected)
    {
        var session = Active();
        var fixture = new FakeFixture();
        var intent = Deposit();
        switch (scenario)
        {
            case "stale": intent = Deposit(before: 2); break;
            case "insufficientUnits": intent = Withdraw(2, 1); break;
            case "capacity": intent = Deposit(11); break;
            case "missing": fixture.Stacks.Clear(); fixture.Stacks.Add(new(FakeFixture.Other, 1, false)); break;
            case "notStackable": fixture.Stackable = false; break;
            case "metadata": fixture.Stacks[0] = fixture.Stacks[0] with { HasMetadata = true }; break;
            case "multiple": fixture.Stacks.Add(new(FakeFixture.Item, 1, false)); intent = Deposit(before: 2); break;
            case "filter": fixture.FitsFilter = false; break;
            case "fractional": fixture.Stacks[0] = fixture.Stacks[0] with { Amount = 1.5m }; break;
            case "wrongKey": fixture.ObservedKey = FakeFixture.Key.Replace("/0", "/1"); break;
        }
        var before = session.Capture();
        var result = session.ApplyFixture(Context(session), GrantFor(session), intent, fixture);
        Assert.Equal(LedgerCommandRefusal.FixtureRejected, result.Refusal);
        Assert.Equal(expected, result.FixtureRefusal);
        Assert.Equal(0, fixture.Applies);
        Assert.Same(before, session.Capture());
    }

    [Fact]
    public void CapacityBoundaryIsExact()
    {
        var session = Active();
        var fixture = new FakeFixture();
        Assert.True(session.ApplyFixture(Context(session), GrantFor(session), Deposit(10), fixture).Accepted); // 88 + 880 <= 1050
        Assert.Equal(11, fixture.Units);
    }

    [Fact]
    public void UnavailableFixtureAndInsufficientCreditsRefuse()
    {
        var session = Active(credits: 62.49m);
        var fixture = new FakeFixture();
        Assert.Equal(LedgerCommandRefusal.DomainRejected, session.ApplyFixture(Context(session), GrantFor(session), Deposit(), fixture).Refusal);
        fixture.Unavailable = "FixtureNotFound";
        var unavailable = session.ApplyFixture(Context(session), GrantFor(session), Deposit(), fixture);
        Assert.Equal(LedgerCommandRefusal.FixtureUnavailable, unavailable.Refusal);
        Assert.Equal("FixtureNotFound", unavailable.Error);
        Assert.Equal(0, fixture.Applies);
    }

    public static TheoryData<string, string> FaultCases() => new()
    {
        { "partial", "movedAmount" },
        { "duplicate", "targetDelta" },
        { "lost", "targetDelta" },
        { "otherStack", "otherStacks" },
        { "throw", "nativeException:InvalidOperationException" },
        { "afterUnavailable", "afterUnavailable" }
    };

    [Theory]
    [MemberData(nameof(FaultCases))]
    public void AnythingButTheExactDeltaQuarantinesWithAnUncertainReceipt(string scenario, string failure)
    {
        var session = Active();
        var fixture = new FakeFixture();
        fixture.Fault = scenario switch
        {
            "partial" => _ => fixture.Move(4),
            "duplicate" => _ => { fixture.Move(10); return 5; },
            "lost" => _ => 5,
            "otherStack" => _ => { fixture.Stacks.Add(new(FakeFixture.Other, 1, false)); return fixture.Move(5); },
            "throw" => _ => throw new InvalidOperationException(),
            _ => null
        };
        fixture.FailAfterRead = scenario == "afterUnavailable";
        var result = session.ApplyFixture(Context(session), GrantFor(session), Deposit(), fixture);
        Assert.Equal(LedgerCommandRefusal.FixtureUncertain, result.Refusal);
        Assert.Contains(failure, result.VerificationFailures);
        Assert.True(result.NativeInvoked);
        var snapshot = session.Capture();
        Assert.Equal(LedgerSessionMode.Quarantined, snapshot.Mode);
        Assert.Equal(1, snapshot.Revision);
        Assert.Equal(1_000m, snapshot.Ledger!.State.Credits);
        Assert.Equal(FixtureOutcome.Uncertain, snapshot.Ledger.FixtureReceipts!.Single().Outcome);
        Assert.Null(snapshot.Ledger.FixtureReceipts!.Single().AfterUnits);

        // Quarantine is sticky and survives a save/reload; nothing retries the operation.
        var applies = fixture.Applies;
        Assert.False(session.ApplyFixture(Context(session), GrantFor(session), Deposit(), fixture).Accepted);
        var reloaded = new LedgerSessionState(true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        reloaded.Init(snapshot.Text);
        reloaded.MarkReady();
        Assert.Equal(LedgerSessionMode.Quarantined, reloaded.Mode);
        Assert.False(reloaded.ApplyFixture(new(LedgerCaller.AuthenticatedServer, reloaded.SessionGeneration, 1), GrantFor(reloaded), Deposit(), fixture).Accepted);
        Assert.Equal(applies, fixture.Applies);
    }

    [Fact]
    public void PayloadThatCannotHoldTheNextSnapshotRefusesBeforeTheEffect()
    {
        var bytes = WorldLedgerCodec.Encode(WorldLedger.Create(0, FrontierState.Fixture())).Length;
        var session = Active(max: bytes + 64);
        var fixture = new FakeFixture();
        var result = session.ApplyFixture(Context(session), GrantFor(session), Deposit(), fixture);
        Assert.Equal(LedgerCommandRefusal.PayloadTooLarge, result.Refusal);
        Assert.Equal(0, fixture.Applies);
        Assert.Equal(1, fixture.Units);
    }

    [Fact]
    public void InvalidIntentsAreDomainRejected()
    {
        var session = Active();
        var fixture = new FakeFixture();
        Assert.Equal(LedgerCommandRefusal.DomainRejected,
            session.ApplyFixture(Context(session), GrantFor(session), Deposit() with { Units = 0 }, fixture).Refusal);
        Assert.Equal(LedgerCommandRefusal.DomainRejected,
            session.ApplyFixture(Context(session), GrantFor(session), Deposit() with { UnitPrice = 0.001m }, fixture).Refusal);
        Assert.Equal(0, fixture.Observes);
    }

    [Fact]
    public void VerificationChecksEveryReconciliationTerm()
    {
        var fixture = new FakeFixture();
        var before = fixture.Observe(FakeFixture.Item).Observation!;
        fixture.Move(5);
        var after = fixture.Observe(FakeFixture.Item).Observation!;
        Assert.Empty(FixtureVerification.Check(before, after, Deposit(), 5));
        Assert.Contains("movedAmount", FixtureVerification.Check(before, after, Deposit(), 5.5m));
        Assert.Contains("massDelta", FixtureVerification.Check(before, after with { MassCurrent = after.MassCurrent + 1 }, Deposit(), 5));
        Assert.Contains("massMax", FixtureVerification.Check(before, after with { MassMax = 2000 }, Deposit(), 5));
        Assert.Contains("fixtureKey", FixtureVerification.Check(before, after with { FixtureKey = "x" }, Deposit(), 5));
        Assert.Contains("targetMetadata", FixtureVerification.Check(before,
            after with { Stacks = [new(FakeFixture.Item, 6, true)] }, Deposit(), 5));
        Assert.Contains("targetStacks", FixtureVerification.Check(before,
            after with { Stacks = [new(FakeFixture.Item, 3, false), new(FakeFixture.Item, 3, false)] }, Deposit(), 5));

        // Withdrawing the whole stack leaves no stack at all.
        var all = new FakeFixture();
        var full = all.Observe(FakeFixture.Item).Observation!;
        all.Move(-1);
        Assert.Empty(FixtureVerification.Check(full, all.Observe(FakeFixture.Item).Observation, Withdraw(1, 1), 1));
    }
}

/// <summary>
/// The test-only driver end to end against original doubles: opt-in grant, script events, the native
/// save capture of receipts with the account, save/reload replay and a forced stop before any save.
/// The fake container stands in for the native world snapshot (it is saved and restored with the payload).
/// </summary>
[Collection("Isolated ledger runtime")]
public sealed class FixtureDriverTests : IDisposable
{
    private static readonly Guid OpA = new("a0000000-0000-4000-8000-00000000000a");
    private static readonly Guid OpW = new("b0000000-0000-4000-8000-00000000000b");
    private static readonly Guid OpD = new("d0000000-0000-4000-8000-00000000000d");
    private readonly string report = Path.Combine(Path.GetTempPath(), "if-fixture-" + Guid.NewGuid().ToString("N") + ".jsonl");
    private bool captureOffScene;

    public void Dispose()
    {
        LedgerDriverRuntime.Deactivate();
        LedgerRuntime.Disable();
        LedgerFixtureProbes.Factory = (_, _, _) => null;
        try { File.Delete(report); } catch (IOException) { }
    }

    private List<JsonElement> Events() => File.Exists(report)
        ? File.ReadAllLines(report).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList()
        : [];

    private static FixtureOperationInput Op(Guid id, FixtureDirection direction, long units, long before, bool stale = false) =>
        new(id, direction, units, 12.50m, before, stale);

    private sealed class SyncProbe(Action run) : ILedgerUiProbe
    {
        public void Start() => run();
        public void Dispose() { }
    }

    /// <summary>One launch: driver activation, Init from the saved payload, the fixture script, optionally a save.</summary>
    private (string? Saved, List<JsonElement> Events) Launch(string? payload, FakeFixture fixture, bool allowWrites, bool save,
        params FixtureOperationInput[] operations)
    {
        LedgerDriverRuntime.Deactivate();
        LedgerRuntime.Disable();
        File.Delete(report);
        var script = new FixtureScriptInput(FakeFixture.Key, FakeFixture.Item, allowWrites, operations);
        var cfg = LedgerDriverConfig.ForContract(report, 0, initialize: payload is null, fixture: script);
        LedgerFixtureProbes.Factory = (c, state, done) => new SyncProbe(() =>
        {
            FixtureScript.Run(c, state, LedgerRuntime.FixtureGrantFor(state), fixture, "Fake DCS", true);
            done();
        });
        Assert.True(LedgerDriverRuntime.TryActivate(cfg));
        var session = new Session();
        session.SetService<IHostedGameSessionProvider>(new GameSessionHostComponent());
        session.SetService<IInProcessClientProvider>(new ClientProvider());
        var component = new LedgerSessionComponent { AssignedSession = session };
        InvokeLedger<InitAttribute>(component, new IndustrialFrontierLedgerObjectBuilder { Payload = payload });
        component.MarkReadyForSimulation();
        string? saved = null;
        if (save)
        {
            // The native save captures on the server scene thread (the DEV-002 measured fact).
            var ob = new IndustrialFrontierLedgerObjectBuilder();
            session.Scene.MoveToDCS().OnCompleted(() => InvokeLedger<SerializerAttribute>(component, ob));
            if (captureOffScene) session.Scene.PumpUnsynchronized();
            else session.Scene.Pump();
            saved = ob.Payload;
        }
        return (saved, Events());
    }

    private static void InvokeLedger<TAttribute>(LedgerSessionComponent component, IndustrialFrontierLedgerObjectBuilder ob)
        where TAttribute : Attribute
    {
        var method = typeof(LedgerSessionComponent).GetMethods(System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly)
            .Single(m => m.GetCustomAttributes(typeof(TAttribute), false).Length != 0);
        try { method.Invoke(component, [ob]); }
        catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is not null) { throw ex.InnerException; }
    }

    private sealed class ClientProvider : IInProcessClientProvider
    {
        public ClientId LocalClientId => new(1);
    }

    private static string[] Phases(List<JsonElement> events) => events.Select(e => e.GetProperty("phase").GetString()!).ToArray();
    private static JsonElement[] Ops(List<JsonElement> events) =>
        events.Where(e => e.GetProperty("phase").GetString()!.StartsWith("fixture", StringComparison.Ordinal) &&
            e.TryGetProperty("index", out _)).ToArray();

    [Fact]
    public void WithoutTheOptInEveryOperationIsRefusedAndNothingMoves()
    {
        var fixture = new FakeFixture();
        var (saved, events) = Launch(null, fixture, allowWrites: false, save: true, Op(OpA, FixtureDirection.Deposit, 5, 1));
        Assert.DoesNotContain("fixtureGrant", Phases(events));
        var op = Ops(events).Single();
        Assert.Equal("fixtureRefused", op.GetProperty("phase").GetString());
        Assert.Equal("FixtureWritesDisabled", op.GetProperty("errorType").GetString());
        Assert.Equal(0, fixture.Applies);
        Assert.Equal(1, fixture.Units);
        Assert.DoesNotContain("FixtureReceipts", saved);
    }

    [Fact]
    public void CaptureRecordsItsManagedThreadAndFailsAFixtureRunOffTheSceneThread()
    {
        var (_, onScene) = Launch(null, new FakeFixture(), true, true, Op(OpA, FixtureDirection.Deposit, 5, 1));
        var capture = onScene.Single(e => e.GetProperty("phase").GetString() == "captureCalled");
        Assert.True(capture.GetProperty("onServerSceneThread").GetBoolean());
        Assert.Equal(Environment.CurrentManagedThreadId, capture.GetProperty("managedThreadId").GetInt32());
        Assert.Equal(Environment.CurrentManagedThreadId,
            onScene.First(e => e.GetProperty("phase").GetString() == "fixtureObserved").GetProperty("managedThreadId").GetInt32());
        Assert.DoesNotContain("captureThreadFailed", Phases(onScene));

        captureOffScene = true;
        var (saved, offScene) = Launch(null, new FakeFixture(), true, true, Op(OpA, FixtureDirection.Deposit, 5, 1));
        Assert.NotNull(saved); // the save itself is never failed by the probe
        Assert.False(offScene.Single(e => e.GetProperty("phase").GetString() == "captureCalled").GetProperty("onServerSceneThread").GetBoolean());
        var failed = offScene.Single(e => e.GetProperty("phase").GetString() == "captureThreadFailed");
        Assert.Equal("NotOnServerSceneThread", failed.GetProperty("errorType").GetString());
    }

    [Fact]
    public void MutationSaveReloadAndForcedStopReconcileWithoutDuplication()
    {
        // L1: apply A (+5) and W (-2) among replay, conflict and refusal probes, then save.
        var world = new FakeFixture();
        var (save1, l1) = Launch(null, world, true, true,
            Op(OpA, FixtureDirection.Deposit, 5, 1),
            Op(OpA, FixtureDirection.Deposit, 5, 1),
            Op(OpA, FixtureDirection.Deposit, 4, 1),
            Op(Guid.NewGuid(), FixtureDirection.Withdraw, 1, 1),
            Op(Guid.NewGuid(), FixtureDirection.Withdraw, 1, 6, stale: true),
            Op(Guid.NewGuid(), FixtureDirection.Withdraw, 7, 6),
            Op(Guid.NewGuid(), FixtureDirection.Deposit, 6, 6),
            Op(OpW, FixtureDirection.Withdraw, 2, 6));
        Assert.Contains("fixtureGrant", Phases(l1));
        Assert.Equal(["fixtureApplied", "fixtureReplayed", "fixtureRefused", "fixtureRefused", "fixtureRefused", "fixtureRefused",
            "fixtureRefused", "fixtureApplied"], Ops(l1).Select(e => e.GetProperty("phase").GetString()!).ToArray());
        Assert.Equal(["OperationConflict", "FixtureRejected", "StaleRevision", "FixtureRejected", "FixtureRejected"],
            Ops(l1).Skip(2).Take(5).Select(e => e.GetProperty("errorType").GetString()!).ToArray());
        Assert.Equal(["StaleInventory", "InsufficientUnits", "InsufficientCapacity"],
            Ops(l1).Where(e => e.GetProperty("errorType").GetString() == "FixtureRejected")
                .Select(e => e.GetProperty("fixtureRefusal").GetString()!).ToArray());
        Assert.Equal(2, world.Applies);
        Assert.Equal(4, world.Units);
        var ledger1 = WorldLedgerCodec.Decode(Encoding.UTF8.GetBytes(save1!)).Ledger!;
        Assert.Equal(2, ledger1.Revision);
        Assert.Equal(962.50m, ledger1.State.Credits);
        Assert.Equal(2, ledger1.FixtureReceipts!.Length);
        var savedWorld = world.Stacks.ToArray(); // the native save captures the container in the same snapshot

        // L2: reload; replays of A and W are no-ops.
        var (_, l2) = Launch(save1, world, true, false, Op(OpA, FixtureDirection.Deposit, 5, 1), Op(OpW, FixtureDirection.Withdraw, 2, 6));
        Assert.All(Ops(l2), e => Assert.Equal("fixtureReplayed", e.GetProperty("phase").GetString()));
        Assert.Equal(2, world.Applies);
        Assert.Equal(4, world.Units);

        // P1: D (+3) applies in memory, then the process is killed before any save: world and payload revert.
        var (_, p1) = Launch(save1, world, true, false, Op(OpD, FixtureDirection.Deposit, 3, 4));
        Assert.Equal("fixtureApplied", Ops(p1).Single().GetProperty("phase").GetString());
        Assert.Equal(7, world.Units);
        world.Stacks.Clear();
        world.Stacks.AddRange(savedWorld);

        // P2: reload the last save; D applies exactly once, a second replay is a no-op, then save.
        var (save2, p2) = Launch(save1, world, true, true, Op(OpD, FixtureDirection.Deposit, 3, 4), Op(OpD, FixtureDirection.Deposit, 3, 4));
        Assert.Equal(["fixtureApplied", "fixtureReplayed"], Ops(p2).Select(e => e.GetProperty("phase").GetString()!).ToArray());
        Assert.Equal(7, world.Units);
        var ledger2 = WorldLedgerCodec.Decode(Encoding.UTF8.GetBytes(save2!)).Ledger!;
        Assert.Equal(3, ledger2.Revision);
        Assert.Equal(925.00m, ledger2.State.Credits);
        Assert.Equal(3, ledger2.FixtureReceipts!.Length);

        // P3: reload; every replay is a no-op and the totals still reconcile.
        var (_, p3) = Launch(save2, world, true, false, Op(OpD, FixtureDirection.Deposit, 3, 4), Op(OpA, FixtureDirection.Deposit, 5, 1));
        Assert.All(Ops(p3), e => Assert.Equal("fixtureReplayed", e.GetProperty("phase").GetString()));
        Assert.Equal(7, world.Units);
        Assert.Equal(1 + 5 - 2 + 3, (int)world.Units);
        Assert.Equal(1_000m - 62.50m + 25m - 37.50m, ledger2.State.Credits);
        var observed = p3.Last(e => e.GetProperty("phase").GetString() == "fixtureObserved");
        Assert.Equal(7, observed.GetProperty("targetUnits").GetDecimal());
        Assert.Equal(3, observed.GetProperty("receipts").GetArrayLength());
        Assert.Equal("fixtureDone", Phases(p3).Last(p => p.StartsWith("fixture", StringComparison.Ordinal)));
    }

    [Fact]
    public void FixtureGuardAdmitsOnlyAWellFormedSoloScript()
    {
        var appData = Path.Combine(Path.GetTempPath(), "appdata");
        string[] Launch(string start, params string[] extra) => ["-allowMultiple", "-hiddenWindow", "-forceDisableCrashReporting",
            start, "-appData:" + appData, .. extra];
        string[] Args(params string[] extra) => Launch("-startContent:SurvivalNOFTUE", extra);
        var good = new FixtureScriptInput(FakeFixture.Key, FakeFixture.Item, true, [Op(OpA, FixtureDirection.Deposit, 5, 1)]);
        var run = Guid.NewGuid();
        var own = "IF-R00-" + run.ToString("N");
        // The EDGE-003 crate exists only in SurvivalNOFTUE: that content is admitted for a fixture script
        // and nothing else, and a fixture script never runs on EmptyWorld (no grids) or another save.
        Assert.True(LedgerDriverConfig.IsGuardedLaunch(Args(), Path.GetFullPath(appData), fixtureWorld: true));
        Assert.False(LedgerDriverConfig.IsGuardedLaunch(Args(), Path.GetFullPath(appData)));
        Assert.False(LedgerDriverConfig.IsGuardedLaunch(Launch("-startContent:ClassicSurvival"), Path.GetFullPath(appData), fixtureWorld: true));
        Assert.True(LedgerDriverConfig.IsRunBoundStart(Args(), run, own, fixtureWorld: true));
        Assert.False(LedgerDriverConfig.IsRunBoundStart(Args(), run, own));
        Assert.True(LedgerDriverConfig.IsValidFixture(Launch("-start:" + own), good, 0, false, null, null, null, false));
        Assert.False(LedgerDriverConfig.IsValidFixture(Launch("-startContent:EmptyWorld"), good, 0, false, null, null, null, false));
        Assert.True(LedgerDriverConfig.IsValidFixture(Launch("-startContent:EmptyWorld"), null, 0, false, null, null, null, false));
        Assert.True(LedgerDriverConfig.IsValidFixture(Args(), null, 3, true, null, null, null, false));
        Assert.True(LedgerDriverConfig.IsValidFixture(Args(), good, 0, false, null, null, null, false));
        Assert.False(LedgerDriverConfig.IsValidFixture(Args(), good, 1, false, null, null, null, false));
        Assert.False(LedgerDriverConfig.IsValidFixture(Args(), good, 0, true, null, null, null, false));
        Assert.False(LedgerDriverConfig.IsValidFixture(Args(), good, 0, false, "Oversize", null, null, false));
        Assert.False(LedgerDriverConfig.IsValidFixture(Args(), good, 0, false, null, "Absent", null, false));
        Assert.False(LedgerDriverConfig.IsValidFixture(Args(), good, 0, false, null, null, "Probe", false));
        Assert.False(LedgerDriverConfig.IsValidFixture(Args(), good, 0, false, null, null, null, true));
        Assert.False(LedgerDriverConfig.IsValidFixture(Args("-enableMultiplayer"), good, 0, false, null, null, null, false));
        Assert.False(LedgerDriverConfig.IsValidFixture(Args(), good with { Key = "Crate100" }, 0, false, null, null, null, false));
        Assert.False(LedgerDriverConfig.IsValidFixture(Args(), good with { ItemDefinitionId = "ammo" }, 0, false, null, null, null, false));
        Assert.False(LedgerDriverConfig.IsValidFixture(Args(), good with { Operations = [] }, 0, false, null, null, null, false));
        Assert.False(LedgerDriverConfig.IsValidFixture(Args(), good with
        {
            Operations = Enumerable.Repeat(good.Operations[0], LedgerDriverConfig.MaxFixtureOperations + 1).ToArray()
        }, 0, false, null, null, null, false));
        Assert.False(LedgerDriverConfig.IsValidFixture(Args(), good with { Operations = [Op(OpA, FixtureDirection.Deposit, 0, 1)] },
            0, false, null, null, null, false));
        Assert.False(LedgerDriverConfig.IsValidFixture(Args(), good with
        {
            Operations = [Op(OpA, FixtureDirection.Deposit, 1, 1) with { UnitPrice = 1.001m }]
        }, 0, false, null, null, null, false));
    }

    [Fact]
    public void FixtureConfigParsesStrictlyWithNamedDirections()
    {
        var run = Guid.NewGuid();
        var json = "{\"RunId\":\"" + run + "\",\"Steps\":0,\"Fill\":false,\"Initialize\":true,\"Fixture\":{\"Key\":\"" +
            FakeFixture.Key + "\",\"ItemDefinitionId\":\"" + FakeFixture.Item + "\",\"AllowWrites\":true,\"Operations\":[{\"OperationId\":\"" +
            OpA + "\",\"Direction\":\"Deposit\",\"Units\":5,\"UnitPrice\":12.50,\"ExpectedBefore\":1}]}}";
        var parsed = LedgerDriverConfig.ParseForContract(json, report)!;
        Assert.True(parsed.Fixture!.AllowWrites);
        Assert.Equal(FixtureDirection.Deposit, parsed.Fixture.Operations.Single().Direction);
        Assert.False(parsed.Fixture.Operations.Single().StaleRevision);
        Assert.Null(LedgerDriverConfig.ParseForContract($"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false}}", report)!.Fixture);
        Assert.ThrowsAny<JsonException>(() => LedgerDriverConfig.ParseForContract(json.Replace("\"Deposit\"", "0"), report));
        Assert.ThrowsAny<JsonException>(() => LedgerDriverConfig.ParseForContract(json.Replace("\"AllowWrites\"", "\"Allow\""), report));
        Assert.ThrowsAny<JsonException>(() => LedgerDriverConfig.ParseForContract(json.Replace("\"ExpectedBefore\":1", "\"ExpectedBefore\":1,\"X\":1"), report));
    }

    private static string Repo()
    {
        var directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Plugin")))
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException();
        return directory;
    }

    [Fact]
    public void OnlyTheTestDriverAdapterNamesNativeInventoryMutation()
    {
        var root = Repo();
        var files = new[] { "IndustrialFrontier.SE2", "IndustrialFrontier.SE2.Plugin", "IndustrialFrontier.SE2.LedgerDriver", "IndustrialFrontier.Core" }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(root, "src", d), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToArray();
        var mutation = new Regex(@"\b(AddItem\w*|RemoveItem\w*|TransferBy\w*|SpawnItem\w*|SetItemMetadata|GetWritePtr|ModifyCredits)\s*\(");
        var naming = files.Where(f => mutation.IsMatch(File.ReadAllText(f))).Select(f => Path.GetFileName(f)).ToArray();
        Assert.Equal(["ExchangePortNative.cs", "LedgerFixtureProbe.cs", "LedgerSpikeNative.Dev.cs"], naming.Order().ToArray());
        // R01 W1 spike adapter (test driver, Dev only): its exact native call set, nothing else.
        var spike = File.ReadAllText(files.Single(f => f.EndsWith("LedgerSpikeNative.Dev.cs")));
        Assert.Equal(["AddItemByDef(", "ModifyCredits(", "RemoveItemByDef("], mutation.Matches(spike).Select(m => m.Value.Replace(" ", "")).Distinct().Order().ToArray());
        Assert.Contains("allowPartial: false", spike);
        Assert.DoesNotMatch(new Regex(@"RemoveAllItems|SaveGame|System\.Reflection|BindingFlags|HarmonyLib|Steam"), spike);
        var adapter = File.ReadAllText(files.Single(f => f.EndsWith("LedgerFixtureProbe.cs")));
        Assert.Equal(["AddItemByDef(", "RemoveItemByDef("], mutation.Matches(adapter).Select(m => m.Value.Replace(" ", "")).Distinct().Order().ToArray());
        Assert.Contains("allowPartial: false", adapter);
        Assert.DoesNotMatch(new Regex(@"RemoveAllItems|SaveGame|System\.Reflection|BindingFlags|HarmonyLib|Steam"), adapter);
        // R01 N1c retail Exchange port adapter (Player since v0.2.0): the two exact writes, nothing else, and no reflection or patching.
        var exchange = File.ReadAllText(files.Single(f => f.EndsWith("ExchangePortNative.cs")));
        Assert.Equal(["AddItemByDef(", "RemoveItemByDef("], mutation.Matches(exchange).Select(m => m.Value.Replace(" ", "")).Distinct().Order().ToArray());
        Assert.Contains("allowPartial: false", exchange);
        Assert.DoesNotMatch(new Regex(@"RemoveAllItems|SaveGame|System\.Reflection|BindingFlags|HarmonyLib|Steam"), exchange);

        // The grant is requested only by the driver, only on the explicit opt-in.
        var requesters = files.Where(f => File.ReadAllText(f).Contains("TryGrantFixtureWrites(", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f)).Order().ToArray();
        Assert.Equal(["LedgerDriverPlugin.cs", "LedgerSessionComponent.Dev.cs"], requesters);
        Assert.Contains("cfg.Fixture is { AllowWrites: true }", File.ReadAllText(files.Single(f => f.EndsWith("LedgerDriverPlugin.cs"))));

        // A grant is minted only through the runtime's guarded grant path (the type's own declaration aside).
        var minters = files.Where(f => File.ReadAllText(f).Contains("FixtureWriteGrant.TryCreate(", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f)).Order().ToArray();
        Assert.Equal(["LedgerSessionComponent.Dev.cs"], minters);
        // The physical effect entry is called only by the test driver's fixture script.
        var appliers = files.Where(f => File.ReadAllText(f).Contains(".ApplyFixture(", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f)).Order().ToArray();
        Assert.Equal(["LedgerDriverScript.cs"], appliers);
        // Grant creation and the effect entry are internal; the production plugin opens internals to the
        // test driver only, and the shared SE2 assembly to the contract tests only.
        var command = File.ReadAllText(files.Single(f => f.EndsWith("FixtureInventoryCommand.Dev.cs")));
        Assert.Contains("internal static FixtureWriteGrant? TryCreate(", command);
        Assert.DoesNotMatch(new Regex(@"public\s+static\s+FixtureWriteGrant\?\s+TryCreate"), command);
        Assert.Contains("internal FixtureCommandResult ApplyFixture(", File.ReadAllText(files.Single(f => f.EndsWith("LedgerSessionState.Fixture.Dev.cs"))));
        Assert.DoesNotContain("ApplyFixture(", File.ReadAllText(files.Single(f => f.EndsWith("LedgerSessionState.cs"))));
        Assert.Contains("internal static bool TryEnable(", File.ReadAllText(files.Single(f => f.EndsWith("LedgerSessionComponent.Dev.cs"))));
        Assert.Contains("internal static LedgerCaller AuthenticatedServer", File.ReadAllText(files.Single(f => f.EndsWith("LedgerCommandAuthority.cs"))));
        string[] Visible(string file) => Regex.Matches(File.ReadAllText(Path.Combine(root, "src", file)),
            "InternalsVisibleTo Include=\"([^\"]+)\"").Select(m => m.Groups[1].Value).Order().ToArray();
        // R00.5: the plugin's friend assembly is declared only in the Dev item group of its explicit source list.
        Assert.Empty(Visible("IndustrialFrontier.SE2.Plugin/IndustrialFrontier.SE2.Plugin.csproj"));
        Assert.Equal(["IndustrialFrontier.SE2.LedgerDriver"], Visible("IndustrialFrontier.SE2.Plugin/PluginSources.props"));
        var devGroup = Regex.Match(File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin", "PluginSources.props")),
            @"<ItemGroup Condition=""'\$\(Configuration\)' == 'Dev'"">(.*?)</ItemGroup>", RegexOptions.Singleline);
        Assert.True(devGroup.Success);
        Assert.Contains("InternalsVisibleTo Include=\"IndustrialFrontier.SE2.LedgerDriver\"", devGroup.Groups[1].Value);
        Assert.Equal(["IndustrialFrontier.SE2.ContractTests"], Visible("IndustrialFrontier.SE2/IndustrialFrontier.SE2.csproj"));

        // The retail adapter is never compiled into the contract tests.
        var project = File.ReadAllText(Path.Combine(root, "tests", "IndustrialFrontier.SE2.ContractTests", "IndustrialFrontier.SE2.ContractTests.csproj"));
        Assert.DoesNotContain("LedgerFixtureProbe.cs", project);
    }
}
