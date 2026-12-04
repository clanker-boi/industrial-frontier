using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class LedgerCommandAuthorityTests
{
    private const long Revision = 5;

    [Theory]
    [InlineData(LedgerAuthorityEnvironment.SinglePlayer, LedgerCallerSource.LocalHost, true, 42L, LedgerCommandRefusal.None)]
    [InlineData(LedgerAuthorityEnvironment.SinglePlayer, LedgerCallerSource.Server, true, null, LedgerCommandRefusal.None)]
    [InlineData(LedgerAuthorityEnvironment.SinglePlayer, LedgerCallerSource.LocalHost, true, null, LedgerCommandRefusal.UnauthenticatedCaller)]
    [InlineData(LedgerAuthorityEnvironment.SinglePlayer, LedgerCallerSource.LocalHost, true, 0L, LedgerCommandRefusal.UnauthenticatedCaller)]
    [InlineData(LedgerAuthorityEnvironment.SinglePlayer, LedgerCallerSource.LocalHost, false, 42L, LedgerCommandRefusal.UnauthenticatedCaller)]
    [InlineData(LedgerAuthorityEnvironment.SinglePlayer, LedgerCallerSource.Server, false, null, LedgerCommandRefusal.UnauthenticatedCaller)]
    [InlineData(LedgerAuthorityEnvironment.SinglePlayer, LedgerCallerSource.Unknown, true, null, LedgerCommandRefusal.UnknownCaller)]
    [InlineData(LedgerAuthorityEnvironment.SinglePlayer, LedgerCallerSource.RemoteClient, true, null, LedgerCommandRefusal.RemoteCallerUnsupported)]
    [InlineData(LedgerAuthorityEnvironment.ListenServer, LedgerCallerSource.LocalHost, true, 42L, LedgerCommandRefusal.MultiplayerUnsupported)]
    [InlineData(LedgerAuthorityEnvironment.Multiplayer, LedgerCallerSource.Server, true, null, LedgerCommandRefusal.MultiplayerUnsupported)]
    [InlineData(LedgerAuthorityEnvironment.DedicatedServer, LedgerCallerSource.RemoteClient, true, null, LedgerCommandRefusal.DedicatedRemoteUnsupported)]
    [InlineData(LedgerAuthorityEnvironment.DedicatedServer, LedgerCallerSource.Server, true, null, LedgerCommandRefusal.DedicatedServerUnsupported)]
    [InlineData(LedgerAuthorityEnvironment.Unknown, LedgerCallerSource.Server, true, null, LedgerCommandRefusal.UnknownAuthorityEnvironment)]
    public void SourceAndEnvironmentTable(LedgerAuthorityEnvironment environment, LedgerCallerSource source,
        bool authenticated, long? identity, LedgerCommandRefusal expected)
    {
        var session = Load(environment);
        var context = new LedgerCommandContext(new(source, authenticated, identity,
            source == LedgerCallerSource.RemoteClient ? 27UL : null), session.SessionGeneration, Revision);
        var before = session.Capture();
        Assert.Equal(expected, session.Advance(context, 1).Refusal);
        if (expected == LedgerCommandRefusal.None)
            Assert.Equal(Revision + 1, session.Capture().Revision);
        else
            Assert.Same(before, session.Capture());
    }

    [Fact]
    public void OneContextCanOnlyPublishOnceEvenWithConcurrentWriters()
    {
        var session = Load();
        var context = ServerContext(session, Revision);
        var results = new LedgerCommandResult[2];
        Parallel.Invoke(() => results[0] = session.Advance(context, 1), () => results[1] = session.Advance(context, 1));
        Assert.Single(results, item => item.Accepted);
        Assert.Single(results, item => item.Refusal == LedgerCommandRefusal.StaleRevision);
        Assert.Equal(Revision + 1, session.Capture().Revision);
    }

    [Fact]
    public void OldSessionAndRolledBackRevisionAreBothRefused()
    {
        var prior = Load();
        var context = ServerContext(prior, Revision);
        prior.EndSession();
        Assert.Equal(LedgerCommandRefusal.StaleSessionGeneration, prior.Advance(context, 1).Refusal);

        // Reload of the exact same world and revision must not revive the old request.
        var replacement = Load();
        Assert.Equal(LedgerCommandRefusal.StaleSessionGeneration, replacement.Advance(context, 1).Refusal);
        var ahead = ServerContext(replacement, Revision + 1);
        Assert.Equal(LedgerCommandRefusal.StaleRevision, replacement.Travel(ahead, "foundry").Refusal);
        Assert.Equal(LedgerCommandRefusal.StaleRevision, replacement.Trade(ahead,
            new(Guid.NewGuid(), "quarry", TradeSide.Buy, 1)).Refusal);
        Assert.Equal(Revision, replacement.Capture().Revision);
    }

    [Fact]
    public void InitializeRequiresTheMissingSnapshotRevisionAndFreshContext()
    {
        var session = new LedgerSessionState(true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        session.Init((string?)null);
        session.MarkReady();
        var world = Guid.NewGuid();
        Assert.Equal(LedgerCommandRefusal.StaleRevision, session.InitializeForWorld(ServerContext(session, 0), world).Refusal);
        var missing = ServerContext(session, -1);
        Assert.True(session.InitializeForWorld(missing, world).Accepted);
        Assert.Equal(LedgerCommandRefusal.StaleRevision, session.InitializeForWorld(missing, world).Refusal);
        Assert.Equal(world, session.Capture().Ledger!.WorldBindingId);
    }

    private static LedgerSessionState Load(LedgerAuthorityEnvironment environment = LedgerAuthorityEnvironment.SinglePlayer)
    {
        var session = new LedgerSessionState(true, environment: environment);
        session.Init(WorldLedgerCodec.Encode(WorldLedger.Create(Revision, FrontierState.Fixture())));
        session.MarkReady();
        return session;
    }

    private static LedgerCommandContext ServerContext(LedgerSessionState state, long revision) =>
        new(LedgerCaller.AuthenticatedServer, state.SessionGeneration, revision);
}
