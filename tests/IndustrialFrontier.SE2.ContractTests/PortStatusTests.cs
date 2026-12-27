using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class PortStatusTests
{
    private static readonly PortPoint Grid = new(100, 50, -20);

    private static PortLinkedBlocks Names(params string?[] names) => PortLinkedBlocks.From(names)!;

    private static PortConveyorFacts Facts(int connected = 0, PortLinkedBlocks? linked = null) =>
        new(true, true, connected, connected > 0, 1, true, linked);

    public static TheoryData<PortWriters, int, bool, PortStatusKind, PortStatusReason> Mapping => new()
    {
        { PortWriters.Isolated, 0, false, PortStatusKind.Ready, PortStatusReason.None },
        { PortWriters.Shared, 0, false, PortStatusKind.Paused, PortStatusReason.Linked },
        // Something linked is reported at once, even while settling.
        { PortWriters.Shared, 0, true, PortStatusKind.Paused, PortStatusReason.Linked },
        { PortWriters.Shared, 1, false, PortStatusKind.Paused, PortStatusReason.ConnectedGrid },
        { PortWriters.Unknown, 1, false, PortStatusKind.Paused, PortStatusReason.ConnectedGrid },
        { PortWriters.Unknown, 1, true, PortStatusKind.Paused, PortStatusReason.ConnectedGrid },
        { PortWriters.Unknown, 0, true, PortStatusKind.Checking, PortStatusReason.Settling },
        { PortWriters.Unknown, 0, false, PortStatusKind.Unknown, PortStatusReason.Unreadable }
    };

    [Theory]
    [MemberData(nameof(Mapping))]
    public void EachSetOfFactsMapsToOneStatus(PortWriters writers, int connectedSystems, bool settling, PortStatusKind kind,
        PortStatusReason reason)
    {
        var status = PortStatus.From(PortStatusFacts.From(writers, Facts(connectedSystems), settling, 33.2));
        Assert.Equal(kind, status.Kind);
        Assert.Equal(reason, status.Reason);
        Assert.Equal(kind == PortStatusKind.Checking ? 34 : null, status.SecondsLeft);
    }

    [Fact]
    public void AMissingPortWinsOverEveryOtherFact() =>
        Assert.Equal(new PortStatus(PortStatusKind.Missing, PortStatusReason.PortGone),
            PortStatus.From(new(PortWriters.Shared, Missing: true, Settling: true, ConnectedGrid: true)));

    public static TheoryData<PortStatusReason> Reasons => new(Enum.GetValues<PortStatusReason>());

    [Theory]
    [MemberData(nameof(Reasons))]
    public void EveryReasonHasExactlyOneMessageOfItsOwn(PortStatusReason reason)
    {
        var all = Enum.GetValues<PortStatusReason>().Select(r => PortStatusText.ForPort(new(PortStatusKind.Unknown, r))).ToArray();
        Assert.Equal(all.Length, all.Distinct().Count());
        Assert.False(string.IsNullOrWhiteSpace(PortStatusText.ForPort(new(PortStatusKind.Unknown, reason))));
        Assert.False(string.IsNullOrWhiteSpace(PortStatusText.ForCandidate(new(PortStatusKind.Unknown, reason))));
    }

    [Fact]
    public void TheWordsAreTheDesignsWords()
    {
        PortStatus Paused(PortLinkedBlocks? linked) => new(PortStatusKind.Paused, PortStatusReason.Linked, Linked: linked);
        Assert.Equal("Trading paused. This crate is hooked up to Connector 2 and Conveyor Junction. Remove or grind those links to trade. Turning them off is not enough.",
            PortStatusText.ForPort(Paused(Names("Connector 2", "Conveyor Junction"))));
        Assert.Equal("Trading paused. This crate is hooked up to Sorter. Remove or grind that link to trade. Turning it off is not enough.",
            PortStatusText.ForPort(Paused(Names("Sorter"))));
        Assert.Contains("hooked up to A, B, C and 2 more.", PortStatusText.ForPort(Paused(Names("A", "B", "C", "D", "E"))));
        Assert.Equal(PortStatusText.LinkedUnreadable, PortStatusText.ForPort(Paused(null)));
        Assert.Equal("Checking connections… Ready in 34 s.",
            PortStatusText.ForPort(new(PortStatusKind.Checking, PortStatusReason.Settling, 34)));
    }

    [Fact]
    public void LinkedBlocksAreBoundedCleanedAndCompareByValue()
    {
        var names = Names("  A\n", null, "", new string('x', 99), "B", "C");
        Assert.Equal(["A", new string('x', PortLinkedBlocks.MaxNameLength), "B"], names.Names);
        Assert.Equal(3, names.More);
        Assert.Null(PortLinkedBlocks.From([null, " "]));
        Assert.Null(PortLinkedBlocks.From(null));
        Assert.Equal(Names("A", "B"), Names("A", "B"));
        Assert.NotEqual(Names("A"), Names("A", "A"));
        Assert.Equal(Facts(linked: Names("A")), Facts(linked: Names("A")));
    }

    [Fact]
    public void TheBoundPortsStatusFollowsTheWorld()
    {
        var world = new FakePortWorld { Age = TimeSpan.FromSeconds(26) };
        var container = world.AddContainer(Grid);
        var key = container.Key;
        Assert.Equal(new PortStatus(PortStatusKind.Checking, PortStatusReason.Settling, 34), ExchangePorts.StatusFor(world, key));
        world.Age = ExchangePorts.SettleWindow;
        Assert.Equal(PortStatusKind.Ready, ExchangePorts.StatusFor(world, key)!.Kind);
        container.Linked = true;
        container.Facts = Facts(linked: Names("Sorter"));
        Assert.Equal(new PortStatus(PortStatusKind.Paused, PortStatusReason.Linked, Linked: Names("Sorter")),
            ExchangePorts.StatusFor(world, key));
        container.Facts = Facts(connected: 1);
        Assert.Equal(PortStatusReason.ConnectedGrid, ExchangePorts.StatusFor(world, key)!.Reason);
        world.Containers.Clear();
        Assert.Equal(PortStatusKind.Missing, ExchangePorts.StatusFor(world, key)!.Kind);
        world.Age = TimeSpan.FromSeconds(1);
        Assert.Equal(PortStatusKind.Checking, ExchangePorts.StatusFor(world, key)!.Kind);
        world.OnScene = false;
        Assert.Null(ExchangePorts.StatusFor(world, key));
        Assert.Empty(world.Writes);
    }

    [Theory]
    [InlineData(PortWriters.Shared)]
    [InlineData(PortWriters.Unknown)]
    public void NamedLinksComeBeforeAConnectedGrid(PortWriters writers)
    {
        var status = PortStatus.From(PortStatusFacts.From(writers, Facts(connected: 1, linked: Names("Sorter")), false, null));
        Assert.Equal(PortStatusReason.Linked, status.Reason);
        Assert.Contains("Sorter", PortStatusText.ForPort(status));
    }

    [Fact]
    public void AConnectedGridIsNotCalledADockedShip()
    {
        Assert.Contains("connector, rotor, piston or hinge", PortStatusText.ConnectedGrid);
        Assert.DoesNotContain("ship", PortStatusText.ForCandidate(new(PortStatusKind.Paused, PortStatusReason.ConnectedGrid)));
    }

    [Theory]
    [InlineData(PortRefusal.WritersUnknown, PortStatusText.Unreadable)]
    [InlineData(PortRefusal.NotIsolated, PortStatusText.LinkedUnreadable)]
    public void ATradeRefusalUsesTheStatusWords(PortRefusal refusal, string words) =>
        Assert.Equal(words, ExchangeRefusalMessages.ForPort(refusal));

    [Fact]
    public void TheLedgersIsolationRefusalUsesTheStatusWords() =>
        Assert.Equal(PortStatusText.LinkedUnreadable,
            ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.PortNotIsolated));

    [Fact]
    public void AMovingGridAndADuplicateKeyHaveTheirOwnReasons()
    {
        var world = new FakePortWorld { Age = TimeSpan.FromMinutes(5) };
        var key = world.AddContainer(Grid).Key;
        world.Containers.Clear();
        world.AddContainer(Grid, isStatic: false);
        Assert.Equal(new PortStatus(PortStatusKind.Paused, PortStatusReason.NotStationary), ExchangePorts.StatusFor(world, key));
        world.Age = TimeSpan.FromSeconds(1);
        Assert.Equal(PortStatusKind.Checking, ExchangePorts.StatusFor(world, key)!.Kind);
        world.AddContainer(Grid);
        Assert.Equal(new PortStatus(PortStatusKind.Paused, PortStatusReason.DuplicateKey), ExchangePorts.StatusFor(world, key));
        // An unread motion type stays unreadable.
        world.Containers.Clear();
        world.Age = TimeSpan.FromMinutes(5);
        world.AddContainer(Grid, isStatic: null);
        Assert.Equal(PortStatusReason.Unreadable, ExchangePorts.StatusFor(world, key)!.Reason);
    }

    [Fact]
    public void NamesAreCutOnAWholeTextElementAndCarryNoSeparatorOrBidiControls()
    {
        var head = new string('x', PortLinkedBlocks.MaxNameLength - 1);
        Assert.Equal([head], Names(head + "\U0001F600").Names);
        Assert.Equal([head], Names(head + "e\u0301").Names);
        Assert.Equal(["a b c d"], Names("a\u2028b\u2029c\u202E\u2066 \u200Fd\u061C").Names);
        Assert.Null(PortLinkedBlocks.From(["\u202E\u2069"]));
    }

    public static TheoryData<PortBindRefusal> BindRefusals =>
        new(Enum.GetValues<PortBindRefusal>().Where(r => r != PortBindRefusal.None));

    [Theory]
    [MemberData(nameof(BindRefusals))]
    public void EveryBindRefusalHasOneMessage(PortBindRefusal refusal)
    {
        var message = ExchangeRefusalMessages.ForBind(refusal);
        Assert.False(string.IsNullOrWhiteSpace(message));
        Assert.NotEqual(ExchangeRefusalMessages.ForBind((PortBindRefusal)(-1)), message);
    }

    [Fact]
    public void TheRefusalWordsNameWhatTheyKnow()
    {
        Assert.Equal("Another station's port is 1.2 km away. Ports must be at least 2 km apart.", ExchangeRefusalMessages.TooClose(1_290));
        Assert.Equal("Another station's port is 800 m away. Ports must be at least 2 km apart.", ExchangeRefusalMessages.TooClose(800.9));
        Assert.StartsWith("Another station's port is 1.9 km away.", ExchangeRefusalMessages.TooClose(1_999.9));
        Assert.StartsWith("Another station's port is too close.", ExchangeRefusalMessages.TooClose(null));
        Assert.Equal("This crate is already the port for Station B.", ExchangeRefusalMessages.AlreadyBound("Station B"));
        Assert.Equal("Empty Station A's current port (Small Cargo Container) first, then switch.",
            ExchangeRefusalMessages.CurrentPortNotEmpty("Station A", "Small Cargo Container"));
    }
}
