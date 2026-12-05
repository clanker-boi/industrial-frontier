using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// ADR-009 phase 2 contract tests. A fake adapter with one host and two simulated clients over an in-memory
/// transport that can duplicate, drop, delay and reorder. Phase 2 must not change R00 behavior: every intent
/// that reaches the ledger is still refused and nothing publishes.
/// </summary>
public sealed class LedgerSessionAdapterTests
{
    private const long Revision = 5;
    private static readonly LedgerAuthorityEnvironment[] Environments = Enum.GetValues<LedgerAuthorityEnvironment>();

    [Fact]
    public void NoAdapterOrTheNullAdapterKeepsTheSessionClassification()
    {
        foreach (var environment in Environments)
        {
            foreach (var candidates in new IReadOnlyList<ILedgerSessionAdapter?>?[] { null, [], [null], [NullLedgerSessionAdapter.Instance] })
            {
                var selection = LedgerSessionAdapters.Select(environment, candidates);
                Assert.Equal(LedgerAdapterStatus.None, selection.Status);
                Assert.Equal(environment, selection.Environment);
                Assert.Null(selection.Adapter);
            }
        }
        var none = NullLedgerSessionAdapter.Instance;
        Assert.False(none.TryReceive(out _, out _));
        Assert.False(none.TryResolve(new("null", 1), out _));
        Assert.False(LedgerSessionAdapters.IsPermitted(none, Player("steam", "1"), new("station", "quarry")));
    }

    [Theory]
    [InlineData(LedgerAuthorityEnvironment.SinglePlayer, LedgerCommandRefusal.RemoteCallerUnsupported)]
    [InlineData(LedgerAuthorityEnvironment.ListenServer, LedgerCommandRefusal.RemoteCallerUnsupported)]
    [InlineData(LedgerAuthorityEnvironment.Multiplayer, LedgerCommandRefusal.RemoteCallerUnsupported)]
    [InlineData(LedgerAuthorityEnvironment.DedicatedServer, LedgerCommandRefusal.DedicatedRemoteUnsupported)]
    [InlineData(LedgerAuthorityEnvironment.Unknown, LedgerCommandRefusal.RemoteCallerUnsupported)]
    public void AnAdmittedIntentIsStillRefusedByTodaysGateAndPublishesNothing(LedgerAuthorityEnvironment environment,
        LedgerCommandRefusal expected)
    {
        var session = Load(environment);
        var network = new FakeLedgerNetwork(environment == LedgerAuthorityEnvironment.Unknown
            ? LedgerAuthorityEnvironment.ListenServer : environment);
        var alice = network.Connect(Player("steam", "1001"));
        var selection = LedgerSessionAdapters.Select(network.Adapter.AttestedEnvironment, [network.Adapter]);
        Assert.Equal(LedgerAdapterStatus.Active, selection.Status);
        var admission = LedgerSessionAdapters.Admit(selection, alice, Intent(session, "advance"));
        Assert.Equal(LedgerCommandRefusal.None, admission.Refusal);
        Assert.Equal(LedgerCallerSource.RemoteClient, admission.Context.Caller.Source);

        var before = session.Capture();
        Assert.Equal(expected, session.Advance(admission.Context, 1).Refusal);
        Assert.Same(before, session.Capture());
    }

    [Fact]
    public void WithoutAnActiveAdapterReceivedIntentsKeepTodaysRefusals()
    {
        var network = new FakeLedgerNetwork(LedgerAuthorityEnvironment.ListenServer);
        var alice = network.Connect(Player("steam", "1001"));
        var intent = Intent(Load(), "advance");
        Assert.Equal(LedgerCommandRefusal.RemoteCallerUnsupported,
            LedgerSessionAdapters.Admit(LedgerSessionAdapters.Select(LedgerAuthorityEnvironment.ListenServer, []), alice, intent).Refusal);
        network.Adapter.Server = false;
        var client = LedgerSessionAdapters.Select(LedgerAuthorityEnvironment.ListenServer, [network.Adapter]);
        Assert.Equal(LedgerAdapterStatus.NotServer, client.Status);
        Assert.Equal(LedgerCommandRefusal.NotServer, LedgerSessionAdapters.Admit(client, alice, intent).Refusal);
    }

    [Fact]
    public void TwoAdaptersMismatchedIncompleteOrStaleAdaptersGiveUnknown()
    {
        var first = new FakeLedgerNetwork(LedgerAuthorityEnvironment.ListenServer).Adapter;
        var second = new FakeLedgerNetwork(LedgerAuthorityEnvironment.ListenServer, "other").Adapter;
        AssertUnknown(LedgerAdapterStatus.MultipleCandidates, LedgerSessionAdapters.Select(LedgerAuthorityEnvironment.ListenServer, [first, second]));
        AssertUnknown(LedgerAdapterStatus.MultipleCandidates,
            LedgerSessionAdapters.Select(LedgerAuthorityEnvironment.ListenServer, [first, NullLedgerSessionAdapter.Instance, second]));
        AssertUnknown(LedgerAdapterStatus.EnvironmentMismatch, LedgerSessionAdapters.Select(LedgerAuthorityEnvironment.SinglePlayer, [first]));
        AssertUnknown(LedgerAdapterStatus.EnvironmentMismatch, LedgerSessionAdapters.Select(LedgerAuthorityEnvironment.DedicatedServer, [first]));

        first.Capabilities = LedgerAdapterCapabilities.All & ~LedgerAdapterCapabilities.PermissionFacts;
        AssertUnknown(LedgerAdapterStatus.IncompleteAdapter, LedgerSessionAdapters.Select(LedgerAuthorityEnvironment.ListenServer, [first]));
        first.Capabilities = LedgerAdapterCapabilities.All;
        first.Id = "Not Valid";
        AssertUnknown(LedgerAdapterStatus.IncompleteAdapter, LedgerSessionAdapters.Select(LedgerAuthorityEnvironment.ListenServer, [first]));
        first.Id = "fake";
        first.Live = false; // adapter removed or session ending
        AssertUnknown(LedgerAdapterStatus.SessionNotLive, LedgerSessionAdapters.Select(LedgerAuthorityEnvironment.ListenServer, [first]));

        var unknown = LedgerSessionAdapters.Select(LedgerAuthorityEnvironment.ListenServer, [first, second]);
        Assert.Equal(LedgerCommandRefusal.UnknownAuthorityEnvironment,
            LedgerSessionAdapters.Admit(unknown, new("fake", 1), Intent(Load(), "advance")).Refusal);
    }

    [Fact]
    public void ThePlayerComesFromTheSenderNeverFromThePayload()
    {
        var session = Load();
        var network = new FakeLedgerNetwork(LedgerAuthorityEnvironment.ListenServer);
        var alice = network.Connect(Player("steam", "1001"));
        var bob = network.Connect(Player("steam", "2002"));
        var forged = Intent(session, "trade", "player=steam:2002", "caller=LocalHost", "identity=42");
        network.Send(alice, forged);

        var selection = network.Select();
        Assert.True(network.Adapter.TryReceive(out var sender, out var received));
        var admission = LedgerSessionAdapters.Admit(selection, sender, received);
        Assert.Equal(LedgerCommandRefusal.None, admission.Refusal);
        Assert.Equal(Player("steam", "1001"), admission.Player);
        Assert.NotEqual(Player("steam", "2002"), admission.Player);
        Assert.Equal(alice.Connection, admission.Context.Caller.RemoteClientId);
        Assert.Null(admission.Context.Caller.LocalIdentity);
        Assert.Equal(Player("steam", "2002"), LedgerSessionAdapters.Admit(selection, bob, forged).Player);
    }

    [Fact]
    public void UnboundReconnectedAndForeignSendersAreRefused()
    {
        var session = Load();
        var network = new FakeLedgerNetwork(LedgerAuthorityEnvironment.ListenServer);
        var selection = network.Select();
        var intent = Intent(session, "advance");
        var alice = network.Connect(Player("steam", "1001"));

        Assert.Equal(LedgerCommandRefusal.UnknownCaller, LedgerSessionAdapters.Admit(selection, new("fake", 999), intent).Refusal);
        Assert.Equal(LedgerCommandRefusal.UnauthenticatedCaller,
            LedgerSessionAdapters.Admit(selection, new("other", alice.Connection), intent).Refusal);

        var reconnected = network.Reconnect(alice);
        Assert.Equal(LedgerCommandRefusal.UnknownCaller, LedgerSessionAdapters.Admit(selection, alice, intent).Refusal);
        Assert.Equal(LedgerCommandRefusal.UnknownCaller, LedgerSessionAdapters.Admit(selection, reconnected, intent).Refusal);
        network.Bind(reconnected, Player("steam", "1001"));
        var admitted = LedgerSessionAdapters.Admit(selection, reconnected, intent);
        Assert.Equal(LedgerCommandRefusal.None, admitted.Refusal);
        Assert.Equal(Player("steam", "1001"), admitted.Player);

        Assert.Equal(LedgerCommandRefusal.DomainRejected, LedgerSessionAdapters.Admit(selection, reconnected, null).Refusal);
        Assert.Equal(LedgerCommandRefusal.DomainRejected,
            LedgerSessionAdapters.Admit(selection, reconnected, intent with { OperationId = Guid.Empty }).Refusal);
    }

    [Fact]
    public void DuplicatedDroppedDelayedAndReorderedIntentsFromTwoClientsNeverPublish()
    {
        var session = Load(LedgerAuthorityEnvironment.ListenServer);
        var network = new FakeLedgerNetwork(LedgerAuthorityEnvironment.ListenServer);
        var alice = network.Connect(Player("steam", "1001"));
        var bob = network.Connect(Player("steam", "2002"));
        var a1 = Intent(session, "advance");
        var a2 = Intent(session, "travel", "foundry");
        var b1 = Intent(session, "trade", "quarry", "Buy", "1");
        network.Send(alice, a1, duplicate: true);
        network.Send(bob, b1, delay: true);
        network.Send(alice, a2, drop: true);
        network.Reorder();

        var before = session.Capture();
        var selection = network.Select();
        var delivered = new List<(LedgerTransportSender Sender, LedgerIntent Intent)>();
        while (network.Adapter.TryReceive(out var sender, out var intent))
        {
            delivered.Add((sender, intent!));
            var admission = LedgerSessionAdapters.Admit(selection, sender, intent);
            Assert.Equal(LedgerCommandRefusal.None, admission.Refusal);
            var refusal = session.Advance(admission.Context, 1).Refusal;
            network.Adapter.Reply(sender, new(intent!.OperationId, refusal, session.Capture().Revision));
        }
        Assert.Equal(3, delivered.Count); // a1 twice, b1 after the delay; a2 dropped
        Assert.Equal(2, delivered.Count(d => d.Intent.OperationId == a1.OperationId));
        Assert.Contains(delivered, d => d.Intent.OperationId == b1.OperationId && d.Sender == bob);
        Assert.DoesNotContain(delivered, d => d.Intent.OperationId == a2.OperationId);
        Assert.Same(before, session.Capture());
        Assert.All(network.Replies, r => Assert.Equal(LedgerCommandRefusal.RemoteCallerUnsupported, r.Reply.Refusal));
        Assert.All(network.Replies, r => Assert.Equal(Revision, r.Reply.Revision));
        Assert.Empty(network.Notices);
    }

    [Fact]
    public void PermissionFailsClosed()
    {
        var network = new FakeLedgerNetwork(LedgerAuthorityEnvironment.ListenServer);
        var owner = Player("steam", "1001");
        var station = new LedgerProjectBinding("station", "quarry");
        network.Adapter.Permissions[(owner, station)] = LedgerPermissionDecision.Allowed;
        network.Adapter.Permissions[(Player("steam", "2002"), station)] = LedgerPermissionDecision.Denied;
        Assert.True(LedgerSessionAdapters.IsPermitted(network.Adapter, owner, station));
        Assert.False(LedgerSessionAdapters.IsPermitted(network.Adapter, Player("steam", "2002"), station));
        Assert.False(LedgerSessionAdapters.IsPermitted(network.Adapter, Player("steam", "3003"), station));
        Assert.False(LedgerSessionAdapters.IsPermitted(network.Adapter, owner, new("account", "host")));
        Assert.False(LedgerSessionAdapters.IsPermitted(network.Adapter, default, station));
    }

    [Theory]
    [InlineData("steam", "76561198000000000", true)]
    [InlineData("se2-online", "Player_01.a-b", true)]
    [InlineData("Steam", "1", false)]
    [InlineData("1steam", "1", false)]
    [InlineData("", "1", false)]
    [InlineData("steam", "", false)]
    [InlineData("steam", "has space", false)]
    [InlineData("steam", "a:b", false)]
    [InlineData("averyveryveryveryverylongnamespace", "1", false)]
    public void PlayerIdsAreNamespacedAndStrict(string ns, string local, bool valid)
    {
        Assert.Equal(valid, LedgerPlayerId.TryCreate(ns, local, out var player));
        if (!valid) { Assert.True(player.IsEmpty); return; }
        Assert.Equal(ns + ":" + local, player.ToString());
        Assert.Equal(ns, player.Namespace);
        Assert.True(LedgerPlayerId.TryParse(player.Value, out var parsed));
        Assert.Equal(player, parsed);
    }

    [Fact]
    public void IntentsAreBounded()
    {
        var good = new LedgerIntent(Guid.NewGuid(), "advance", [], Guid.NewGuid(), Revision);
        Assert.Null(good.Check());
        Assert.NotNull((good with { OperationId = Guid.Empty }).Check());
        Assert.NotNull((good with { Action = "" }).Check());
        Assert.NotNull((good with { Action = "do-it" }).Check());
        Assert.NotNull((good with { Arguments = null! }).Check());
        Assert.NotNull((good with { Arguments = new string[LedgerIntent.MaxArguments + 1] }).Check());
        Assert.NotNull((good with { Arguments = ["line\nbreak"] }).Check());
        Assert.NotNull((good with { Arguments = [new string('x', LedgerIntent.MaxTextLength + 1)] }).Check());
        Assert.NotNull((good with { SessionGeneration = Guid.Empty }).Check());
        Assert.NotNull((good with { ExpectedRevision = -2 }).Check());
        Assert.Null((good with { ExpectedRevision = -1 }).Check()); // Initialize observes the missing snapshot
    }

    private static void AssertUnknown(LedgerAdapterStatus status, LedgerAdapterSelection selection)
    {
        Assert.Equal(status, selection.Status);
        Assert.Equal(LedgerAuthorityEnvironment.Unknown, selection.Environment);
        Assert.Null(selection.Adapter);
    }

    private static LedgerPlayerId Player(string ns, string local) =>
        LedgerPlayerId.TryCreate(ns, local, out var player) ? player : throw new ArgumentException("Bad test player.");

    private static LedgerIntent Intent(LedgerSessionState session, string action, params string[] arguments) =>
        new(Guid.NewGuid(), action, arguments, session.SessionGeneration, session.Capture().Revision);

    private static LedgerSessionState Load(LedgerAuthorityEnvironment environment = LedgerAuthorityEnvironment.SinglePlayer)
    {
        var session = new LedgerSessionState(true, environment: environment);
        session.Init(WorldLedgerCodec.Encode(WorldLedger.Create(Revision, FrontierState.Fixture())));
        session.MarkReady();
        return session;
    }
}

/// <summary>In-memory host plus clients. Faults apply per send: duplicate, drop, delay (to the end of the queue), and a queue reversal.</summary>
internal sealed class FakeLedgerNetwork
{
    private readonly List<(LedgerTransportSender Sender, LedgerIntent Intent)> queue = [];
    private readonly List<(LedgerTransportSender Sender, LedgerIntent Intent)> delayed = [];
    private ulong nextConnection = 1;

    public FakeLedgerNetwork(LedgerAuthorityEnvironment environment, string id = "fake") => Adapter = new(this, environment, id);

    public FakeLedgerSessionAdapter Adapter { get; }
    public Dictionary<LedgerTransportSender, LedgerPlayerId> Bindings { get; } = [];
    public List<(LedgerTransportSender Sender, LedgerIntentReply Reply)> Replies { get; } = [];
    public List<(Guid Generation, long Revision)> Notices { get; } = [];

    public LedgerAdapterSelection Select() => LedgerSessionAdapters.Select(Adapter.AttestedEnvironment, [Adapter]);

    public LedgerTransportSender Connect(LedgerPlayerId player)
    {
        var sender = new LedgerTransportSender(Adapter.Id, nextConnection++);
        Bindings[sender] = player;
        return sender;
    }

    /// <summary>A reconnect gets a new connection handle that is NOT bound until the identity service rebinds it.</summary>
    public LedgerTransportSender Reconnect(LedgerTransportSender old)
    {
        Bindings.Remove(old);
        return new(Adapter.Id, nextConnection++);
    }

    public void Bind(LedgerTransportSender sender, LedgerPlayerId player) => Bindings[sender] = player;

    public void Send(LedgerTransportSender sender, LedgerIntent intent, bool duplicate = false, bool drop = false, bool delay = false)
    {
        if (drop) return;
        var target = delay ? delayed : queue;
        target.Add((sender, intent));
        if (duplicate) target.Add((sender, intent));
    }

    public void Reorder() => queue.Reverse();

    public bool TryDequeue(out LedgerTransportSender sender, out LedgerIntent? intent)
    {
        if (queue.Count == 0 && delayed.Count > 0) { queue.AddRange(delayed); delayed.Clear(); }
        if (queue.Count == 0) { sender = default; intent = null; return false; }
        (sender, intent) = queue[0];
        queue.RemoveAt(0);
        return true;
    }
}

internal sealed class FakeLedgerSessionAdapter(FakeLedgerNetwork network, LedgerAuthorityEnvironment environment, string id) : ILedgerSessionAdapter
{
    public string Id { get; set; } = id;
    public LedgerAdapterCapabilities Capabilities { get; set; } = LedgerAdapterCapabilities.All;
    public bool Server { get; set; } = true;
    public bool Live { get; set; } = true;
    public Dictionary<(LedgerPlayerId, LedgerProjectBinding), LedgerPermissionDecision> Permissions { get; } = [];

    public LedgerAdapterDescriptor Descriptor => new(Id, new Version(0, 1), Capabilities);
    public bool IsAuthoritativeServer => Server;
    public LedgerAuthorityEnvironment AttestedEnvironment => environment;
    public bool IsSessionLive => Live;

    public bool TryResolve(LedgerTransportSender sender, out LedgerPlayerId player) =>
        network.Bindings.TryGetValue(sender, out player);

    public LedgerPermissionDecision Check(LedgerPlayerId player, LedgerProjectBinding binding) =>
        Permissions.TryGetValue((player, binding), out var decision) ? decision : LedgerPermissionDecision.Unknown;

    public bool TryReceive(out LedgerTransportSender sender, out LedgerIntent? intent) => network.TryDequeue(out sender, out intent);
    public void Reply(LedgerTransportSender sender, LedgerIntentReply reply) => network.Replies.Add((sender, reply));
    public void NotifyRevision(Guid sessionGeneration, long revision) => network.Notices.Add((sessionGeneration, revision));
}
