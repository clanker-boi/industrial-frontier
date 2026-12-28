using System.Text.RegularExpressions;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// R01 N1c: the retail Exchange port provider's engine-free decisions (ExchangePorts), driven through a fake world: key
/// resolution, the isolation verdict and settle window, the mass-only capacity facts, the Apply-time re-check, presence,
/// the bind survey, the commodity id and the session clock. Plus the guards that keep the native calls in ONE adapter.
/// </summary>
public sealed class ExchangePortAdapterTests
{
    private static readonly Guid Cargo150 = new("8ced36e2-2819-4ad7-a01d-5cbb65308368");
    private static readonly Guid Crate100 = new("f34dca2c-ce6c-480f-9fcb-961ba22ff805");
    private static readonly Guid NotCargo = new("11111111-2222-3333-4444-555555555555");
    private const string Ore = ExchangePorts.IronOreDefinitionId;
    private const string Other = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
    private static readonly PortPoint Grid = new(100.2, 50.0, -20.4);
    private const string Key = "port1/100,50,-20/1,2,3/8ced36e2-2819-4ad7-a01d-5cbb65308368/0";

    // ---- resolution ----------------------------------------------------------------------------------------------

    [Fact]
    public void AKeyResolvesToExactlyOneStaticCargoSlot()
    {
        var world = new FakePortWorld();
        var port = world.AddContainer(Grid);
        var resolved = ExchangePorts.Resolve(world, Key);
        Assert.Same(port.Handle, resolved.Slot?.Handle);
        Assert.Equal(1, resolved.Matches);
        Assert.True(resolved.Complete);
        Assert.False(resolved.Missing);
        // Nothing is cached: every resolution scans again.
        ExchangePorts.Resolve(world, Key);
        Assert.Equal(2, world.CellScans);
    }

    [Fact]
    public void TwoGridsSharingAPositionAfterASplitAreAmbiguousAndNeverResolve()
    {
        var world = new FakePortWorld();
        world.AddContainer(Grid);
        world.AddContainer(new PortPoint(100.4, 49.9, -20.1));
        var resolved = ExchangePorts.Resolve(world, Key);
        Assert.Null(resolved.Slot);
        Assert.Equal(2, resolved.Matches);
        Assert.False(resolved.Missing);
        Assert.Null(ExchangePorts.PortFor(world, Key));
    }

    [Fact]
    public void ATruncatedScanIsUnknownNotMissing()
    {
        var world = new FakePortWorld { TruncateCellScan = true };
        world.AddContainer(Grid);
        var resolved = ExchangePorts.Resolve(world, Key);
        Assert.Null(resolved.Slot);
        Assert.False(resolved.Complete);
        Assert.False(resolved.Missing);
    }

    [Fact]
    public void NoMatchOnACompleteScanIsMissing()
    {
        var world = new FakePortWorld();
        world.AddContainer(new PortPoint(300, 50, -20));
        var resolved = ExchangePorts.Resolve(world, Key);
        Assert.True(resolved.Missing);
        Assert.Null(ExchangePorts.PortFor(world, Key));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void AGridThatIsNotProvenStaticNeverResolvesButIsNotMissing(bool? isStatic)
    {
        // A port still in the world whose grid turned dynamic (or reads no motion type) is unusable, not gone: a rebind
        // must not treat it as Missing while it may still hold ore (D4).
        var world = new FakePortWorld { Player = new PortPoint(0, 0, 0) };
        world.AddContainer(Grid, isStatic: isStatic);
        var resolved = ExchangePorts.Resolve(world, Key);
        Assert.Null(resolved.Slot);
        Assert.Equal(1, resolved.Matches);
        Assert.False(resolved.Missing);
        Assert.Equal(CurrentPortState.Unknown, ExchangePorts.SurveyBindCandidates(world, Exchange(Key))!.BoundPorts![Key]);
    }

    [Fact]
    public void NoMatchBeforeTheSessionHasSettledIsUnknownNotMissing()
    {
        // A grid may not have streamed in yet just after a load.
        var world = new FakePortWorld { Age = ExchangePorts.SettleWindow - TimeSpan.FromSeconds(1) };
        Assert.False(ExchangePorts.Resolve(world, Key).Missing);
        world.Age = null;
        Assert.False(ExchangePorts.Resolve(world, Key).Missing);
        world.Age = ExchangePorts.SettleWindow;
        world.ThrowOnAge = true;
        Assert.False(ExchangePorts.Resolve(world, Key).Missing);
        world.ThrowOnAge = false;
        Assert.True(ExchangePorts.Resolve(world, Key).Missing);
    }

    [Fact]
    public void ANonCargoBlockKeyOrAMalformedKeyNeverScans()
    {
        var world = new FakePortWorld();
        world.AddContainer(Grid, block: NotCargo);
        var nonCargo = PortKey.TryFormat(Grid.X, Grid.Y, Grid.Z, 1, 2, 3, NotCargo, 0);
        Assert.NotNull(nonCargo);
        Assert.Null(ExchangePorts.Resolve(world, nonCargo).Slot);
        Assert.Null(ExchangePorts.Resolve(world, "port1/garbage").Slot);
        Assert.Null(ExchangePorts.Resolve(world, null).Slot);
        Assert.Equal(0, world.CellScans);
    }

    [Fact]
    public void TheSlotIndexAndCellArePartOfTheMatch()
    {
        var world = new FakePortWorld();
        world.AddContainer(Grid, slot: 1);
        world.AddContainer(Grid, cell: (1, 2, 4));
        Assert.True(ExchangePorts.Resolve(world, Key).Missing);
    }

    [Fact]
    public void PortForRefusesOffTheServerScene()
    {
        var world = new FakePortWorld();
        world.AddContainer(Grid);
        Assert.NotNull(ExchangePorts.PortFor(world, Key));
        world.OnScene = false;
        Assert.Null(ExchangePorts.PortFor(world, Key));
    }

    // ---- isolation -----------------------------------------------------------------------------------------------

    [Fact]
    public void IsolationComesFromTheReachableInventoryCountAndTheSettleWindow()
    {
        var world = new FakePortWorld();
        var port = world.AddContainer(Grid);
        Assert.Equal(PortWriters.Isolated, ExchangePorts.Isolation(world, port.Handle));
        port.Reach = 1;
        Assert.Equal(PortWriters.Shared, ExchangePorts.Isolation(world, port.Handle));
        port.Reach = null;
        Assert.Equal(PortWriters.Unknown, ExchangePorts.Isolation(world, port.Handle));
        port.Reach = -1;
        Assert.Equal(PortWriters.Unknown, ExchangePorts.Isolation(world, port.Handle));
        port.Reach = 0;
        port.ThrowOnReach = true;
        Assert.Equal(PortWriters.Unknown, ExchangePorts.Isolation(world, port.Handle));
        Assert.Equal(1, port.LastReachCap);
    }

    [Fact]
    public void AnyPhysicalLinkIsSharedEvenWhenNothingIsReachable()
    {
        // D2 (lead decision): a disabled, unbuilt or damaged part reaches nothing, but it is still a physical link.
        var world = new FakePortWorld();
        var port = world.AddContainer(Grid);
        port.Linked = true;
        Assert.Equal(PortWriters.Shared, ExchangePorts.Isolation(world, port.Handle));
        port.Linked = null;
        Assert.Equal(PortWriters.Unknown, ExchangePorts.Isolation(world, port.Handle));
        port.Linked = false;
        port.ThrowOnLinked = true;
        Assert.Equal(PortWriters.Unknown, ExchangePorts.Isolation(world, port.Handle));
        port.ThrowOnLinked = false;
        Assert.Equal(PortWriters.Isolated, ExchangePorts.Isolation(world, port.Handle));
        // A buy into a physically linked port refuses, and so does Apply after a link appears.
        port.Linked = true;
        Assert.Equal(PortRefusal.NotIsolated, PortPreflight.Check(Port(world).Observe(Key, Ore).Observation, Buy(1), 0).Refusal);
        AssertNoEffect((w, c) => c.Linked = true);
        AssertNoEffect((w, c) => c.Linked = null);
    }

    [Fact]
    public void NothingReachableSoonAfterALoadIsUnknownNeverIsolated()
    {
        var world = new FakePortWorld();
        var port = world.AddContainer(Grid);
        world.Age = ExchangePorts.SettleWindow - TimeSpan.FromMilliseconds(1);
        Assert.Equal(PortWriters.Unknown, ExchangePorts.Isolation(world, port.Handle));
        world.Age = null;
        Assert.Equal(PortWriters.Unknown, ExchangePorts.Isolation(world, port.Handle));
        world.ThrowOnAge = true;
        world.Age = TimeSpan.FromHours(1);
        Assert.Equal(PortWriters.Unknown, ExchangePorts.Isolation(world, port.Handle));
        world.ThrowOnAge = false;
        world.Age = ExchangePorts.SettleWindow;
        Assert.Equal(PortWriters.Isolated, ExchangePorts.Isolation(world, port.Handle));
        // A shared port is shared at any age.
        port.Reach = 3;
        world.Age = TimeSpan.Zero;
        Assert.Equal(PortWriters.Shared, ExchangePorts.Isolation(world, port.Handle));
        Assert.True(ExchangePorts.SettleWindow >= TimeSpan.FromSeconds(45), "W1b: links return about 35-40 s after a load; keep a margin.");
    }

    // ---- observation ---------------------------------------------------------------------------------------------

    [Fact]
    public void AnObservationIsMassOnlyWithNoStackLimitAndTheProvenQuantum()
    {
        var world = new FakePortWorld();
        var port = world.AddContainer(Grid);
        port.Stacks.Add(new PortStack(Ore, 10m, false));
        port.Stacks.Add(new PortStack(Other, 2m, false));
        port.MassCurrent = 30m;
        var read = Port(world).Observe(Key, Ore);
        var o = Assert.IsType<PortObservation>(read.Observation);
        Assert.Equal(Key, o.PortKey);
        Assert.Equal(2, o.Stacks.Count);
        Assert.Equal(30m, o.MassCurrent);
        Assert.Equal(16_800m, o.MassMax);
        Assert.True(o.MassOnly);
        Assert.True(o.NoStackLimit);
        Assert.Null(o.SlotLimit);
        Assert.Null(o.VolumeCurrent);
        Assert.Null(o.VolumeMax);
        Assert.Equal(PortWriters.Isolated, o.Writers);
        Assert.True(o.OnServerScene);
        Assert.Equal(new PortItemTraits(Ore, true, true, 1m, null, null, true, PortItemTraits.ProvenQuantum), o.Item);
    }

    [Fact]
    public void AStackCountLimitIsKeptSoABuyRefusesStackLimitUnknown()
    {
        var world = new FakePortWorld();
        var port = world.AddContainer(Grid);
        port.MaxStacks = 5;
        var o = Port(world).Observe(Key, Ore).Observation!;
        Assert.False(o.NoStackLimit);
        Assert.Equal(5, o.SlotLimit);
        Assert.Equal(PortRefusal.StackLimitUnknown, PortPreflight.Check(o, Buy(10), 0).Refusal);
        Assert.Equal(PortRefusal.InsufficientUnits, PortPreflight.Check(o, Sell(1), 0).Refusal);
    }

    [Fact]
    public void AnUnstackableItemNeverClaimsNoStackLimit()
    {
        var world = new FakePortWorld { Item = new PortItemDefinition(Ore, false, true, 1m) };
        world.AddContainer(Grid);
        var o = Port(world).Observe(Key, Ore).Observation!;
        Assert.False(o.NoStackLimit);
        Assert.Equal(PortRefusal.NotStackable, PortPreflight.Check(o, Buy(1), 0).Refusal);
    }

    [Fact]
    public void UnreadableFactsRefuse()
    {
        var world = new FakePortWorld();
        var port = world.AddContainer(Grid);
        var bound = Port(world);

        port.ContentsNull = true;
        Assert.Null(bound.Observe(Key, Ore).Observation);
        port.ContentsNull = false;

        world.Item = null;
        Assert.Equal(PortRefusal.ItemUnknown, PortPreflight.Check(bound.Observe(Key, Ore).Observation, Buy(1), 0).Refusal);
        world.Item = new PortItemDefinition(Other, true, true, 1m);
        Assert.Equal(PortRefusal.ItemUnknown, PortPreflight.Check(bound.Observe(Key, Ore).Observation, Buy(1), 0).Refusal);
        world.Item = FakePortWorld.IronOre;

        port.Fits = null;
        Assert.Equal(PortRefusal.ItemUnknown, PortPreflight.Check(bound.Observe(Key, Ore).Observation, Buy(1), 0).Refusal);
        port.Fits = false;
        Assert.Equal(PortRefusal.FilterRejects, PortPreflight.Check(bound.Observe(Key, Ore).Observation, Buy(1), 0).Refusal);
        port.Fits = true;

        port.Reach = 1;
        Assert.Equal(PortRefusal.NotIsolated, PortPreflight.Check(bound.Observe(Key, Ore).Observation, Buy(1), 0).Refusal);
        port.Reach = null;
        Assert.Equal(PortRefusal.WritersUnknown, PortPreflight.Check(bound.Observe(Key, Ore).Observation, Buy(1), 0).Refusal);
        port.Reach = 0;

        // Another key, or a key that no longer resolves exactly once, is no observation at all.
        Assert.Null(bound.Observe("port1/0,0,0/0,0,0/8ced36e2-2819-4ad7-a01d-5cbb65308368/0", Ore).Observation);
        world.AddContainer(Grid);
        Assert.NotNull(bound.Observe(Key, Ore).Failure);
        world.OnScene = false;
        Assert.NotNull(bound.Observe(Key, Ore).Failure);
    }

    [Fact]
    public void ABuyIsLimitedByMassAlone()
    {
        var world = new FakePortWorld();
        var port = world.AddContainer(Grid);
        port.MassCurrent = 16_000m;
        var o = Port(world).Observe(Key, Ore).Observation!;
        Assert.Equal(PortRefusal.None, PortPreflight.Check(o, Buy(800), 0).Refusal);
        Assert.Equal(PortRefusal.InsufficientMass, PortPreflight.Check(o, Buy(801), 0).Refusal);
    }

    [Fact]
    public void AFractionalOreRemainderIsNeverTraded()
    {
        var world = new FakePortWorld();
        var port = world.AddContainer(Grid);
        port.Stacks.Add(new PortStack(Ore, 5.5m, false));
        port.MassCurrent = 5.5m;
        var o = Port(world).Observe(Key, Ore).Observation!;
        Assert.Equal((PortRefusal.None, 5L), PortPreflight.Check(o, Sell(5), 5));
        Assert.Equal(PortRefusal.InsufficientUnits, PortPreflight.Check(o, Sell(6), 5).Refusal);
    }

    // ---- NoStackLimit in the shared preflight and verification ----------------------------------------------------

    [Fact]
    public void NoStackLimitBesideAKnownStackFactIsAnInvalidRead()
    {
        var o = Observation();
        Assert.Equal(PortRefusal.None, PortPreflight.Check(o, Buy(5), 0).Refusal);
        Assert.Equal(PortRefusal.InvalidObservation, PortPreflight.Check(o with { SlotLimit = 5 }, Buy(5), 0).Refusal);
        Assert.Equal(PortRefusal.InvalidObservation,
            PortPreflight.Check(o with { Item = o.Item! with { MaxStackAmount = 100m } }, Buy(5), 0).Refusal);
        Assert.Equal(PortRefusal.StackLimitUnknown, PortPreflight.Check(o with { NoStackLimit = false }, Buy(5), 0).Refusal);
    }

    [Fact]
    public void AStackLimitFactThatChangesAcrossTheMoveIsNotVerified()
    {
        var before = Observation();
        var after = before with { Stacks = [new PortStack(Ore, 5m, false)], MassCurrent = 5m };
        Assert.Empty(PortVerification.Check(before, after, Buy(5), 5m));
        Assert.Contains("capacity", PortVerification.Check(before, after with { NoStackLimit = false }, Buy(5), 5m));
        Assert.True(PortVerification.NothingMoved(before, before, 0m));
        Assert.False(PortVerification.NothingMoved(before, before with { NoStackLimit = false }, 0m));
    }

    // ---- Apply ---------------------------------------------------------------------------------------------------

    [Fact]
    public void ABuyMovesOnceAndVerifiesExactly()
    {
        var world = new FakePortWorld();
        world.AddContainer(Grid);
        var port = Port(world);
        var before = port.Observe(Key, Ore).Observation!;
        var move = Buy(25);
        Assert.Equal(PortRefusal.None, PortPreflight.Check(before, move, 0).Refusal);
        Assert.Equal(25m, port.Apply(move));
        Assert.Equal(new[] { (true, 25L) }, world.Writes);
        var after = port.Observe(Key, Ore).Observation;
        Assert.Empty(PortVerification.Check(before, after, move, 25m));
    }

    [Fact]
    public void ASellMovesOnceAndVerifiesExactly()
    {
        var world = new FakePortWorld();
        var container = world.AddContainer(Grid);
        container.Stacks.Add(new PortStack(Ore, 40m, false));
        container.MassCurrent = 40m;
        var port = Port(world);
        var before = port.Observe(Key, Ore).Observation!;
        var move = Sell(15);
        Assert.Equal(PortRefusal.None, PortPreflight.Check(before, move, 40).Refusal);
        Assert.Equal(15m, port.Apply(move));
        Assert.Equal(new[] { (false, 15L) }, world.Writes);
        Assert.Empty(PortVerification.Check(before, port.Observe(Key, Ore).Observation, move, 15m));
    }

    [Fact]
    public void ASecondApplyThrowsAndMovesNothing()
    {
        var world = new FakePortWorld();
        world.AddContainer(Grid);
        var port = Port(world);
        port.Observe(Key, Ore);
        Assert.Equal(1m, port.Apply(Buy(1)));
        port.Observe(Key, Ore);
        Assert.Throws<InvalidOperationException>(() => port.Apply(Buy(1)));
        Assert.Single(world.Writes);
    }

    [Fact]
    public void ApplyWithoutAnObservationOrForAnotherMoveMovesNothing()
    {
        var world = new FakePortWorld();
        world.AddContainer(Grid);
        Assert.Equal(0m, Port(world).Apply(Buy(1)));

        var wrongKey = Port(world);
        wrongKey.Observe(Key, Ore);
        Assert.Equal(0m, wrongKey.Apply(Buy(1) with { PortKey = "port1/0,0,0/0,0,0/8ced36e2-2819-4ad7-a01d-5cbb65308368/0" }));

        var wrongItem = Port(world);
        wrongItem.Observe(Key, Ore);
        Assert.Equal(0m, wrongItem.Apply(Buy(1) with { ItemDefinitionId = Other }));

        var zero = Port(world);
        zero.Observe(Key, Ore);
        Assert.Equal(0m, zero.Apply(Buy(1) with { Units = 0 }));
        Assert.Empty(world.Writes);
    }

    [Fact]
    public void ApplyReobservesAndAnyChangeRefusesWithNoEffect()
    {
        // Contents changed between Observe and Apply (another writer, or the player's hand).
        AssertNoEffect((world, c) => { c.Stacks.Add(new PortStack(Other, 1m, false)); c.MassCurrent += 1m; });
        // Isolation changed: a conveyor link came back.
        AssertNoEffect((world, c) => c.Reach = 1);
        AssertNoEffect((world, c) => c.Reach = null);
        // Left the server scene.
        AssertNoEffect((world, c) => world.OnScene = false);
        // A second grid now shares the key (a split): ambiguous.
        AssertNoEffect((world, c) => world.AddContainer(Grid));
        // The container is gone.
        AssertNoEffect((world, c) => world.Containers.Remove(c));
        // The re-read throws: still before any effect, so a refusal.
        AssertNoEffect((world, c) => c.ThrowOnContents = true);
        // The definition or filter changed.
        AssertNoEffect((world, c) => c.Fits = false);
        AssertNoEffect((world, c) => world.Item = world.Item! with { UnitMass = 2m });
        // Mass capacity changed.
        AssertNoEffect((world, c) => c.MassMax = 10m);
    }

    [Fact]
    public void ApplyReRunsThePreflightOnTheFreshRead()
    {
        var world = new FakePortWorld();
        var container = world.AddContainer(Grid);
        container.MassCurrent = 16_790m;
        var port = Port(world);
        port.Observe(Key, Ore);
        Assert.Equal(0m, port.Apply(Buy(11)));
        Assert.Empty(world.Writes);

        var sell = Port(world);
        sell.Observe(Key, Ore);
        Assert.Equal(0m, sell.Apply(Sell(1)));
        Assert.Empty(world.Writes);
    }

    [Fact]
    public void AnExceptionFromTheEffectPropagatesAsAnUnknownOutcome()
    {
        var world = new FakePortWorld { ThrowOnWrite = true };
        world.AddContainer(Grid);
        var port = Port(world);
        port.Observe(Key, Ore);
        Assert.Throws<IOException>(() => port.Apply(Buy(1)));
    }

    [Fact]
    public void ApplyReturnsTheEnginesReportedAmount()
    {
        var world = new FakePortWorld { ReportOverride = 0m };
        world.AddContainer(Grid);
        var port = Port(world);
        var before = port.Observe(Key, Ore).Observation!;
        Assert.Equal(0m, port.Apply(Buy(3)));
        // The fake still moved the units, so the second read is not "nothing moved": the session quarantines.
        Assert.False(PortVerification.NothingMoved(before, port.Observe(Key, Ore).Observation, 0m));
    }

    // ---- presence ------------------------------------------------------------------------------------------------

    [Fact]
    public void PresenceIsThePlayerDistanceToTheBlock()
    {
        var world = new FakePortWorld { Player = new PortPoint(103, 54, 0) };
        world.AddContainer(Grid, blockAt: new PortPoint(100, 50, 0));
        Assert.Equal(new StationPresence(Key, 5.0), ExchangePorts.MeasurePresence(world, Key));

        world.Player = null;
        Assert.Null(ExchangePorts.MeasurePresence(world, Key));
        world.Player = new PortPoint(double.NaN, 0, 0);
        Assert.Null(ExchangePorts.MeasurePresence(world, Key));
        world.Player = new PortPoint(103, 54, 0);
        world.OnScene = false;
        Assert.Null(ExchangePorts.MeasurePresence(world, Key));
        world.OnScene = true;
        world.Containers[0].BlockAt = null;
        Assert.Null(ExchangePorts.MeasurePresence(world, Key));
        world.Containers.Clear();
        Assert.Null(ExchangePorts.MeasurePresence(world, Key));
    }

    // ---- survey --------------------------------------------------------------------------------------------------

    [Fact]
    public void TheSurveyListsNearbyCargoContainersNearestFirstWithTheirFacts()
    {
        var world = new FakePortWorld { Player = new PortPoint(0, 0, 0) };
        var far = world.AddContainer(new PortPoint(10, 0, 0), blockAt: new PortPoint(30, 0, 0), block: Crate100);
        var near = world.AddContainer(new PortPoint(20, 0, 0), blockAt: new PortPoint(0, 4, 3));
        near.Name = "Ore drop";
        near.Stacks.Add(new PortStack(Ore, 2m, false));
        near.Reach = 2;
        far.Loot = true;
        near.Named = true;
        far.Name = "  ";
        world.AddContainer(new PortPoint(40, 0, 0), blockAt: new PortPoint(50.5, 0, 0)); // beyond 50 m
        world.AddContainer(new PortPoint(50, 0, 0), blockAt: new PortPoint(1, 0, 0), block: NotCargo);
        world.AddContainer(new PortPoint(60.5, 0, 0), blockAt: new PortPoint(1, 0, 0)); // no key: grid on a half metre

        var survey = ExchangePorts.SurveyBindCandidates(world, Exchange())!;
        Assert.Equal(2, survey.Candidates.Count);
        var first = survey.Candidates[0];
        Assert.Equal(5.0, first.DistanceMeters);
        Assert.Equal("Ore drop", first.DisplayName);
        Assert.True(first.IsNamed);
        Assert.True(first.IsStatic);
        Assert.True(first.IsCargoBlock);
        Assert.True(first.ConveyorConnected);
        Assert.False(first.IsLootContainer);
        Assert.Equal(new[] { new PortStack(Ore, 2m, false) }, first.Contents);
        var second = survey.Candidates[1];
        Assert.Equal("Crate100", second.DisplayName);
        Assert.False(second.ConveyorConnected);
        Assert.True(second.IsLootContainer);
        Assert.Empty(second.Contents!);
        Assert.Equal(PortBindSurvey.MaxCandidateDistanceMeters, world.LastRadius);
        Assert.Equal(ExchangePorts.CargoBlocks.Keys.Order(), world.LastBlockSet!.Order());
        Assert.False(survey.Settling);

        // Within the settle window conveyor facts are unknown and the survey says it is still settling.
        world.Age = ExchangePorts.SettleWindow - TimeSpan.FromSeconds(1);
        var early = ExchangePorts.SurveyBindCandidates(world, Exchange())!;
        Assert.True(early.Settling);
        Assert.Null(early.Candidates[1].ConveyorConnected);
        // An unreadable age never settles, so it is not reported as settling (no endless "checking conveyors"): the
        // conveyor facts stay unknown and the row says so.
        world.Age = null;
        var unreadable = ExchangePorts.SurveyBindCandidates(world, Exchange())!;
        Assert.False(unreadable.Settling);
        Assert.Null(unreadable.Candidates[1].ConveyorConnected);
    }

    [Fact]
    public void TheSurveyCarriesTheRawConveyorFactsTheSessionAgeAndTheWindowForAnUnreadableContainer()
    {
        var world = new FakePortWorld { Player = new PortPoint(0, 0, 0), Age = TimeSpan.FromSeconds(12.34) };
        var container = world.AddContainer(new PortPoint(20, 0, 0), blockAt: new PortPoint(0, 4, 3));
        container.Reach = null;
        container.Facts = new PortConveyorFacts(true, false, 0, false, null, null);
        var survey = ExchangePorts.SurveyBindCandidates(world, Exchange())!;
        Assert.Equal(12.3, survey.SessionAgeSeconds);
        Assert.Equal(ExchangePorts.SettleWindow.TotalSeconds, survey.SettleWindowSeconds);
        var candidate = survey.Candidates.Single();
        Assert.Null(candidate.ConveyorConnected);
        Assert.Equal(container.Facts, candidate.Conveyor);
        // A fact read that throws never breaks the survey; an isolated container carries none (nothing to explain).
        world.Age = TimeSpan.FromMinutes(5);
        container.Reach = 0;
        container.Linked = false;
        var settled = ExchangePorts.SurveyBindCandidates(world, Exchange())!;
        Assert.False(settled.Candidates.Single().ConveyorConnected);
        Assert.Null(settled.Candidates.Single().Conveyor);
    }

    [Fact]
    public void TheSurveyDropsDuplicateKeysAndCapsTheList()
    {
        var world = new FakePortWorld { Player = new PortPoint(0, 0, 0) };
        world.AddContainer(new PortPoint(5, 0, 0), blockAt: new PortPoint(1, 0, 0));
        world.AddContainer(new PortPoint(5.2, 0, 0), blockAt: new PortPoint(1, 0, 0));
        Assert.Empty(ExchangePorts.SurveyBindCandidates(world, Exchange())!.Candidates);

        world.Containers.Clear();
        for (var i = 0; i < ExchangePorts.MaxCandidates + 6; i++)
            world.AddContainer(new PortPoint(i * 3, 0, 0), blockAt: new PortPoint(0, 0, i * 0.5));
        var survey = ExchangePorts.SurveyBindCandidates(world, Exchange())!;
        Assert.Equal(ExchangePorts.MaxCandidates, survey.Candidates.Count);
        Assert.Equal(0.0, survey.Candidates[0].DistanceMeters);
        Assert.True(survey.Candidates.Zip(survey.Candidates.Skip(1)).All(p => p.First.DistanceMeters <= p.Second.DistanceMeters));
    }

    [Fact]
    public void TheSurveyReportsEachBoundPortStateByKey()
    {
        var world = new FakePortWorld { Player = new PortPoint(0, 0, 0) };
        var empty = world.AddContainer(new PortPoint(1000, 0, 0), blockAt: new PortPoint(1000, 0, 0));
        var full = world.AddContainer(new PortPoint(2000, 0, 0), blockAt: new PortPoint(2000, 0, 0));
        full.Stacks.Add(new PortStack(Other, 1m, false));
        var unreadable = world.AddContainer(new PortPoint(3000, 0, 0), blockAt: new PortPoint(3000, 0, 0));
        unreadable.ContentsNull = true;
        var candidate = world.AddContainer(new PortPoint(0, 0, 0), blockAt: new PortPoint(0, 3, 4));
        var missing = PortKey.TryFormat(4000, 0, 0, 1, 2, 3, Cargo150, 0)!;
        var exchange = Exchange(empty.Key, full.Key, unreadable.Key, missing);

        var survey = ExchangePorts.SurveyBindCandidates(world, exchange)!;
        Assert.Equal(CurrentPortState.Empty, survey.BoundPorts![empty.Key]);
        Assert.Equal(CurrentPortState.Occupied, survey.BoundPorts[full.Key]);
        Assert.Equal(CurrentPortState.Unknown, survey.BoundPorts[unreadable.Key]);
        Assert.Equal(CurrentPortState.Missing, survey.BoundPorts[missing]);
        var listed = Assert.Single(survey.Candidates);
        Assert.Equal(candidate.Key, listed.PortKey);
        // Block-to-block distances to each bound port; null where the port was not found.
        Assert.Equal(Math.Sqrt(1000.0 * 1000 + 9 + 16), listed.BoundPortDistances![empty.Key]!.Value, 9);
        Assert.Null(listed.BoundPortDistances[missing]);

        // A truncated scan never reports Missing.
        world.TruncateCellScan = true;
        survey = ExchangePorts.SurveyBindCandidates(world, exchange)!;
        Assert.Equal(CurrentPortState.Unknown, survey.BoundPorts![missing]);
        Assert.Equal(CurrentPortState.Unknown, survey.BoundPorts[empty.Key]);
    }

    [Fact]
    public void TheSurveyFailsClosedAndToleratesFailingReads()
    {
        var world = new FakePortWorld { Player = new PortPoint(0, 0, 0) };
        var c = world.AddContainer(new PortPoint(0, 0, 0), blockAt: new PortPoint(1, 0, 0));
        c.ThrowOnName = true;
        c.ThrowOnLoot = true;
        c.ThrowOnReach = true;
        var listed = Assert.Single(ExchangePorts.SurveyBindCandidates(world, Exchange())!.Candidates);
        Assert.Equal("CargoContainer150", listed.DisplayName);
        Assert.Null(listed.IsLootContainer);
        Assert.Null(listed.ConveyorConnected);

        world.Player = null;
        Assert.Null(ExchangePorts.SurveyBindCandidates(world, Exchange()));
        world.Player = new PortPoint(0, 0, 0);
        // A truncated nearby scan is no survey this refresh, never a partial list.
        world.TruncateNearScan = true;
        Assert.Null(ExchangePorts.SurveyBindCandidates(world, Exchange()));
        world.TruncateNearScan = false;
        Assert.NotNull(ExchangePorts.SurveyBindCandidates(world, Exchange()));
        world.NearScanNull = true;
        Assert.Null(ExchangePorts.SurveyBindCandidates(world, Exchange()));
        world.NearScanNull = false;
        world.OnScene = false;
        Assert.Null(ExchangePorts.SurveyBindCandidates(world, Exchange()));
    }

    // ---- commodity, clock, whitelist -----------------------------------------------------------------------------

    [Fact]
    public void TheCommodityIsIronOreOnlyWhileItLooksAsMeasured()
    {
        var world = new FakePortWorld();
        Assert.Equal(Ore, ExchangePorts.CommodityDefinitionId(world));
        world.Item = FakePortWorld.IronOre with { Divisible = false };
        Assert.Null(ExchangePorts.CommodityDefinitionId(world));
        world.Item = FakePortWorld.IronOre with { Stackable = false };
        Assert.Null(ExchangePorts.CommodityDefinitionId(world));
        world.Item = FakePortWorld.IronOre with { UnitMass = 0m };
        Assert.Null(ExchangePorts.CommodityDefinitionId(world));
        world.Item = FakePortWorld.IronOre with { DefinitionId = Other };
        Assert.Null(ExchangePorts.CommodityDefinitionId(world));
        world.Item = null;
        Assert.Null(ExchangePorts.CommodityDefinitionId(world));
        world.Item = FakePortWorld.IronOre;
        world.OnScene = false;
        Assert.Null(ExchangePorts.CommodityDefinitionId(world));
    }

    // Regression (bound-depot, hidden run): the settle window used to start at the FIRST survey (the first look the panel
    // took), so a bind made a minute after load still saw an age of 0 and was refused ConveyorUnknown. The ledger session
    // starts the clock at load through ExchangePorts.StartSettleClock. The two worlds below are two readers over the SAME
    // session and clock (as the load-time start and the host's survey are in the plugin).
    private static FakePortWorld ClockedWorld(SessionAgeClock clock, object session, Func<TimeSpan?> gameTime) =>
        new() { Player = new PortPoint(0, 0, 0), AgeSource = () => clock.Age(session, gameTime()) };

    [Fact]
    public void TheSettleClockStartsOnLoadSoTheFirstSurveyAMinuteLaterIsAlreadySettled()
    {
        long now = 0;
        var clock = new SessionAgeClock(() => now);
        object session = new();
        var game = TimeSpan.FromDays(8); // a saved game's clock does not start at zero
        var loader = ClockedWorld(clock, session, () => game);
        Assert.True(ExchangePorts.StartSettleClock(loader));
        now += 66_000;
        game += TimeSpan.FromSeconds(66);
        var surveyor = ClockedWorld(clock, session, () => game);
        var container = surveyor.AddContainer(new PortPoint(20, 0, 0), blockAt: new PortPoint(0, 4, 3));
        container.Reach = 0;
        container.Linked = false;
        var survey = ExchangePorts.SurveyBindCandidates(surveyor, Exchange())!;
        Assert.False(survey.Settling);
        Assert.True(survey.SessionAgeSeconds >= ExchangePorts.SettleWindow.TotalSeconds);
        Assert.False(survey.Candidates.Single().ConveyorConnected); // Isolated, so a bind is not refused ConveyorUnknown
        // Without the load-time start the first survey is the start: age 0, settling, conveyor unknown (the old behaviour).
        object other = new();
        var lazy = ClockedWorld(clock, other, () => game);
        var late = lazy.AddContainer(new PortPoint(20, 0, 0), blockAt: new PortPoint(0, 4, 3));
        late.Reach = 0;
        late.Linked = false;
        var first = ExchangePorts.SurveyBindCandidates(lazy, Exchange())!;
        Assert.True(first.Settling);
        Assert.Null(first.Candidates.Single().ConveyorConnected);
    }

    [Fact]
    public void AnUnreadableGameTimeAtLoadIsRetriedAndLoggedOnceNotSwallowed()
    {
        long now = 0;
        var clock = new SessionAgeClock(() => now);
        object session = new();
        TimeSpan? game = null; // IGameTime missing at load
        var world = ClockedWorld(clock, session, () => game);
        var lines = new List<string>();
        var starter = new SettleClockStarter(() => ExchangePorts.StartSettleClock(world), lines.Add);
        Assert.False(starter.Ensure());
        Assert.False(starter.Ensure());
        Assert.Single(lines); // one Verbose line, however many retries
        Assert.Contains("not started", lines[0]);
        Assert.False(starter.Started);
        now += 5_000;
        game = TimeSpan.FromDays(8); // the next tick reads it: the clock starts here, as early as it could
        Assert.True(starter.Ensure());
        Assert.True(starter.Started);
        now += 61_000;
        game += TimeSpan.FromSeconds(61);
        Assert.True(clock.Age(session, game) >= ExchangePorts.SettleWindow);
        var calls = 0;
        var once = new SettleClockStarter(() => { calls++; return true; }, _ => { });
        once.Ensure();
        once.Ensure();
        Assert.Equal(1, calls); // idempotent once running
        // A throwing start is logged and retried, never swallowed silently.
        var failing = new List<string>();
        var broken = new SettleClockStarter(() => throw new InvalidOperationException(), failing.Add);
        Assert.False(broken.Ensure());
        Assert.Single(failing);
    }

    [Fact]
    public void TheLedgerSessionStartsTheClockAtLoadAndTheEconomyTickRetriesIt()
    {
        // The wiring (engine-bound, so pinned by source): load starts it, the economy host retries it on its readings.
        var root = Repo();
        var plugin = Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin");
        var component = File.ReadAllText(Path.Combine(plugin, "LedgerSessionComponent.cs"));
        var loaded = component[component.IndexOf("protected override void OnSessionLoaded()", StringComparison.Ordinal)..];
        loaded = loaded[..loaded.IndexOf("}", StringComparison.Ordinal)];
        Assert.Contains("StartSettleClock();", loaded);
        Assert.Contains("new EconomyTickHost(server, RetrySettleClockNow)", component);
        Assert.Contains("onTimeRead", File.ReadAllText(Path.Combine(plugin, "EconomyTickHost.cs")));
    }

    [Fact]
    public void TheSessionClockStartsAtFirstSightPerSession()
    {
        long now = 1_000;
        var clock = new SessionAgeClock(() => now);
        object a = new(), b = new();
        var game = TimeSpan.FromHours(3); // a saved game's clock need not start at zero
        Assert.Equal(TimeSpan.Zero, clock.Age(a, game));
        now += 30_000;
        game += TimeSpan.FromSeconds(30);
        Assert.Equal(TimeSpan.FromSeconds(30), clock.Age(a, game));
        Assert.Equal(TimeSpan.Zero, clock.Age(b, game));
        // Paused: wall time runs on, game time does not, so the age does not grow.
        now += 120_000;
        Assert.Equal(TimeSpan.FromSeconds(30), clock.Age(a, game));
        // Game time ahead of the wall clock: the wall clock bounds it.
        game += TimeSpan.FromMinutes(10);
        Assert.Equal(TimeSpan.FromSeconds(150), clock.Age(a, game));
        // Unknown game time is an unknown age; clocks that run backwards never make a negative age.
        Assert.Null(clock.Age(a, null));
        now -= 1_000_000;
        Assert.Equal(TimeSpan.Zero, clock.Age(a, game));
        Assert.Equal(TimeSpan.Zero, clock.Age(b, TimeSpan.Zero));
        Assert.Throws<ArgumentNullException>(() => clock.Age(null!, game));
    }

    [Fact]
    public void TheCargoWhitelistIsTheSixCargoFamilyDefinitions()
    {
        Assert.Equal(6, ExchangePorts.CargoBlocks.Count);
        Assert.Equal("CargoContainer150", ExchangePorts.CargoBlocks[Cargo150]);
        Assert.Equal("Crate100", ExchangePorts.CargoBlocks[Crate100]);
        Assert.Equal(["Barrel125", "CargoContainer150", "CargoContainer250", "CargoContainer750", "Crate100", "Locker200"],
            ExchangePorts.CargoBlocks.Values.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("cb651320-76fb-413d-bdde-c46f35b7180d", ExchangePorts.IronOreDefinitionId);
    }

    // ---- guards --------------------------------------------------------------------------------------------------

    [Fact]
    public void OnlyTheOneAdapterNamesTheNewNativeReads()
    {
        var root = Repo();
        var files = SourceFiles(root, "IndustrialFrontier.SE2", "IndustrialFrontier.SE2.Plugin", "IndustrialFrontier.Core");
        var native = new Regex(@"\b(IterateReachableInventories|IsInventoryRegistered|TryGetCubeBlock|GetCubeBlocks|CanFitInventoryFilter|GridMotionType|GridPhysicsComponent|BodyArgs|Keen\.VRage\.Physics|ConveyorGraph|GetNodeByInventory|LinkDecoration|Multiplicity|HasConnectedSystems)\b|GetEntitiesOfType<CharacterComponent>");
        var naming = files.Where(f => native.IsMatch(File.ReadAllText(f))).Select(f => Path.GetFileName(f)).Order().ToArray();
        Assert.Equal(["ExchangePortNative.cs"], naming);
        // D2's physical test ignores the enabled flags: it follows built edges (Multiplicity) and links only.
        var reader = File.ReadAllText(files.Single(f => f.EndsWith("ExchangePortNative.cs")));
        var linked = reader[reader.IndexOf("public bool? PhysicallyLinked(object handle)", StringComparison.Ordinal)..];
        linked = linked[..linked.IndexOf("\n    }", StringComparison.Ordinal)];
        Assert.Contains("edge.Multiplicity <= 0", linked);
        Assert.Contains("node.LinkDecoration.HasValue", linked);
        Assert.DoesNotMatch(new Regex(@"IsEnabledMultiplicity\s*[<>=!]|\.IsEnabled\b"), linked);
        // The survey queries only the cells near the player, never a walk of every block.
        Assert.DoesNotContain("VisitAllBlocksWithComponent", reader);
        Assert.Contains("storage.GetCubeBlocks(query, buffer)", reader);
        // R01 W3 presence: a known-dead owned character (the corpse) is skipped before it counts toward "exactly one".
        var presence = reader[reader.IndexOf("public PortPoint? LocalPlayerPosition()", StringComparison.Ordinal)..];
        presence = presence[..presence.IndexOf("\n    }", StringComparison.Ordinal)];
        var corpse = presence.IndexOf("entity.TryGet<CharacterLifeComponent>() is { IsAlive: false }) continue;", StringComparison.Ordinal);
        Assert.True(corpse > 0 && corpse < presence.IndexOf("++matches > 1", StringComparison.Ordinal));

        // The decisions file is engine-free: no game namespace, no patching, no reflection, no file or save access.
        var adapter = File.ReadAllText(files.Single(f => f.EndsWith("ExchangePortAdapter.cs")));
        Assert.DoesNotMatch(new Regex(@"\bKeen\.|HarmonyLib|System\.Reflection|BindingFlags|SaveGame|System\.IO|File\."), adapter);
        var nativeSource = File.ReadAllText(files.Single(f => f.EndsWith("ExchangePortNative.cs")));
        Assert.DoesNotMatch(new Regex(@"HarmonyLib|System\.Reflection|BindingFlags|SaveGame|Steam|GetWritePtr|SetItemMetadata|TransferBy"), nativeSource);
        // The writes happen only in BoundPort.Apply, after the fresh identical read.
        Assert.Equal(2, Regex.Matches(adapter, @"world\.(Add|Remove)\(").Count);
        var apply = adapter[adapter.IndexOf("public decimal Apply(PortMove move)", StringComparison.Ordinal)..];
        Assert.Contains("PortVerification.NothingMoved(last, fresh, 0m)", apply);
        Assert.True(apply.IndexOf("NothingMoved(last, fresh", StringComparison.Ordinal) < apply.IndexOf("world.Add(", StringComparison.Ordinal));
    }

    [Fact]
    public void ThePlayerBuildCompilesTheNativeReaderWithVRagePhysicsOnTheStubListAndTheOptInStaysOff()
    {
        var root = Repo();
        var host = File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin", "ExchangeHost.cs"));
        Assert.Contains("FallbackProvider => UnavailableExchangePortProvider.Instance;", host);
        Assert.False(PlayerSettings.Defaults.IFExchangeTrading);
        var sources = File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin", "PluginSources.props"));
        var devGroup = sources.IndexOf("<ItemGroup Condition=\"'$(Configuration)' == 'Dev'\">", StringComparison.Ordinal);
        Assert.True(devGroup > 0);
        // v0.2.0 (after W2): the engine-free decisions and the native reader are both in the Player list, so the reader's
        // VRage.Physics reference is an ordinary GameAssembly: on the reference-stub list and in the compatibility check.
        Assert.Contains("ExchangePortAdapter.cs", sources[..devGroup]);
        Assert.Contains("<Compile Include=\"$(IFPluginDir)ExchangePortNative.cs\" />", sources[..devGroup]);
        Assert.DoesNotContain("ExchangePortNative", sources[devGroup..]);
        Assert.False(File.Exists(Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin", "ExchangePortNative.Dev.cs")));
        var project = File.ReadAllText(Path.Combine(root, "src", "IndustrialFrontier.SE2.Plugin", "IndustrialFrontier.SE2.Plugin.csproj"));
        Assert.Matches(new Regex(@"<GameAssembly Include=""[^""]*\bVRage\.Physics\b"), project);
        Assert.DoesNotContain("DevGameAssembly", project);
        Assert.DoesNotContain("<ItemGroup Condition=\"'$(Configuration)' == 'Dev'\">", project);
    }
    // ---- helpers -------------------------------------------------------------------------------------------------

    private static ExchangePorts.BoundPort Port(FakePortWorld world) =>
        Assert.IsType<ExchangePorts.BoundPort>(ExchangePorts.PortFor(world, Key));

    private static PortMove Buy(long units) => new(Key, Ore, units, Add: true);

    private static PortMove Sell(long units) => new(Key, Ore, units, Add: false);

    private static PortObservation Observation() => new(Key, [], 0m, 16_800m, null, null, null,
        new PortItemTraits(Ore, true, true, 1m, null, null, true, PortItemTraits.ProvenQuantum), PortWriters.Isolated, true,
        MassOnly: true, NoStackLimit: true);

    private static WorldExchange Exchange(params string[] keys) => WorldExchange.Create(Ore) with
    {
        Ports = [.. keys.Select((k, i) => new PortBinding($"station{i}", k, 1))]
    };

    private static void AssertNoEffect(Action<FakePortWorld, FakeContainer> change)
    {
        var world = new FakePortWorld();
        var container = world.AddContainer(Grid);
        var port = Port(world);
        Assert.NotNull(port.Observe(Key, Ore).Observation);
        change(world, container);
        Assert.Equal(0m, port.Apply(Buy(1)));
        Assert.Empty(world.Writes);
    }

    private static string[] SourceFiles(string root, params string[] projects) => projects
        .SelectMany(d => Directory.EnumerateFiles(Path.Combine(root, "src", d), "*.cs", SearchOption.AllDirectories))
        .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                    !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
        .ToArray();

    private static string Repo()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "IndustrialFrontier.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}

/// <summary>One fake container: one inventory slot of one block on one grid.</summary>
internal sealed class FakeContainer
{
    public PortConveyorFacts? Facts { get; set; }
    public object Handle { get; } = new();
    public PortPoint GridAt { get; init; }
    public (int X, int Y, int Z) Cell { get; init; } = (1, 2, 3);
    public Guid Block { get; init; }
    public int Slot { get; init; }
    public bool? IsStatic { get; init; } = true;
    public PortPoint? BlockAt { get; set; }
    public List<PortStack> Stacks { get; } = [];
    public decimal MassCurrent { get; set; }
    public decimal MassMax { get; set; } = 16_800m;
    public int? MaxStacks { get; set; }
    public int? Reach { get; set; } = 0;
    public int LastReachCap { get; set; }
    public bool? Fits { get; set; } = true;
    public bool? Loot { get; set; } = false;
    public string? Name { get; set; }
    public bool ContentsNull { get; set; }
    public bool ThrowOnContents { get; set; }
    public bool ThrowOnReach { get; set; }
    public bool? Linked { get; set; } = false;
    public bool ThrowOnLinked { get; set; }
    public bool ThrowOnName { get; set; }
    public bool? Named { get; set; }
    public bool ThrowOnLoot { get; set; }

    public PortSlot ToSlot() => new(Handle, GridAt, Cell.X, Cell.Y, Cell.Z, Block, Slot, IsStatic, BlockAt);

    public string Key => ToSlot().Key!;
}

/// <summary>A fake native world: containers on grids, a player position, the iron ore definition and a session age.</summary>
internal sealed class FakePortWorld : IExchangePortWorld
{
    public static readonly PortItemDefinition IronOre = new(ExchangePorts.IronOreDefinitionId, true, true, 1m);

    public List<FakeContainer> Containers { get; } = [];
    public bool OnScene { get; set; } = true;
    public TimeSpan? Age { get; set; } = TimeSpan.FromMinutes(5);
    public Func<TimeSpan?>? AgeSource { get; set; }
    public bool ThrowOnAge { get; set; }
    public PortPoint? Player { get; set; }
    public PortItemDefinition? Item { get; set; } = IronOre;
    public bool TruncateCellScan { get; set; }
    public bool NearScanNull { get; set; }
    public bool TruncateNearScan { get; set; }
    public bool ThrowOnWrite { get; set; }
    public decimal? ReportOverride { get; set; }
    public int CellScans { get; private set; }
    public double LastRadius { get; private set; }
    public IReadOnlySet<Guid>? LastBlockSet { get; private set; }
    public List<(bool Add, long Units)> Writes { get; } = [];

    public FakeContainer AddContainer(PortPoint grid, Guid? block = null, int slot = 0, (int, int, int)? cell = null,
        bool? isStatic = true, PortPoint? blockAt = null)
    {
        var container = new FakeContainer
        {
            GridAt = grid, Block = block ?? new Guid("8ced36e2-2819-4ad7-a01d-5cbb65308368"), Slot = slot,
            Cell = cell ?? (1, 2, 3), IsStatic = isStatic, BlockAt = blockAt ?? grid
        };
        Containers.Add(container);
        return container;
    }

    public bool OnServerScene() => OnScene;

    public TimeSpan? SessionAge() => ThrowOnAge ? throw new InvalidOperationException("age") : AgeSource is { } source ? source() : Age;

    public PortScan SlotsAtCell(Func<PortPoint, bool> gridMatches, int cellX, int cellY, int cellZ, int maxGrids)
    {
        CellScans++;
        var slots = Containers.Where(c => gridMatches(c.GridAt) && c.Cell == (cellX, cellY, cellZ)).Select(c => c.ToSlot()).ToArray();
        return new PortScan(slots, TruncateCellScan);
    }

    public PortScan SlotsNear(PortPoint center, double radiusMeters, IReadOnlySet<Guid> blockDefinitions, int maxGrids, int maxBlocks)
    {
        LastRadius = radiusMeters;
        LastBlockSet = blockDefinitions;
        if (NearScanNull) return null!;
        return new PortScan(Containers.Where(c => blockDefinitions.Contains(c.Block)).Select(c => c.ToSlot()).ToArray(), TruncateNearScan);
    }

    public PortPoint? LocalPlayerPosition() => Player;

    public PortContents? Contents(object handle)
    {
        var c = Find(handle);
        if (c.ThrowOnContents) throw new InvalidOperationException("contents");
        return c.ContentsNull ? null : new PortContents(c.Stacks.ToArray(), c.MassCurrent, c.MassMax, c.MaxStacks);
    }

    public int? ReachableInventories(object handle, int cap)
    {
        var c = Find(handle);
        c.LastReachCap = cap;
        if (c.ThrowOnReach) throw new InvalidOperationException("reach");
        return c.Reach is { } r ? Math.Min(r, cap) : null;
    }

    public PortConveyorFacts? ConveyorFacts(object handle) => Find(handle).Facts;

    public bool? PhysicallyLinked(object handle)
    {
        var c = Find(handle);
        return c.ThrowOnLinked ? throw new InvalidOperationException("linked") : c.Linked;
    }

    public bool? IsLootGenerated(object handle) => Find(handle) is { ThrowOnLoot: true } ? throw new InvalidOperationException("loot") : Find(handle).Loot;

    public bool? FitsFilter(object handle, string itemDefinitionId) => Find(handle).Fits;

    public string? DisplayName(object handle) => Find(handle) is { ThrowOnName: true } ? throw new InvalidOperationException("name") : Find(handle).Name;

    public bool? IsNamed(object handle) => Find(handle).Named;

    public PortItemDefinition? ItemDefinition(string itemDefinitionId) =>
        Item is { } item && string.Equals(itemDefinitionId, ExchangePorts.IronOreDefinitionId, StringComparison.Ordinal) ? item : null;

    public decimal Add(object handle, string itemDefinitionId, long units) => Write(handle, itemDefinitionId, units, add: true);

    public decimal Remove(object handle, string itemDefinitionId, long units) => Write(handle, itemDefinitionId, units, add: false);

    private decimal Write(object handle, string item, long units, bool add)
    {
        Writes.Add((add, units));
        if (ThrowOnWrite) throw new IOException("native write failed");
        var c = Find(handle);
        var total = c.Stacks.Where(s => s.DefinitionId == item).Sum(s => s.Amount) + (add ? units : -units);
        c.Stacks.RemoveAll(s => s.DefinitionId == item);
        if (total > 0) c.Stacks.Add(new PortStack(item, total, false));
        c.MassCurrent += (add ? units : -units) * (Item?.UnitMass ?? 1m);
        return ReportOverride ?? units;
    }

    private FakeContainer Find(object handle) => Containers.Single(c => ReferenceEquals(c.Handle, handle));
}
