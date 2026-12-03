using IndustrialFrontier.SE2;
using IndustrialFrontier.SE2.MarkerPlaytest;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.Game2.Simulation.RuntimeSystems.Serialization;
using Keen.VRage.Core.Worlds;
using Keen.VRage.DCS.Builders;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

[CollectionDefinition("Isolated marker proof", DisableParallelization = true)]
public sealed class IsolatedMarkerProofCollection { }

[Collection("Isolated marker proof")]
public sealed class MarkerProofNativeSourceTests
{
    private static readonly Guid Fixture = new("ba8953fb-43c9-4129-81f4-3064b641076c");
    private static readonly Guid Nonce = new("4fa09c08-3a09-4a0e-a4ad-47433bf17145");

    [Fact]
    public void DefaultOffDoesNotAttachListenerToAnyBuilder()
    {
        MarkerProofPlugin.ClearForContract();
        var server = new EntityBuilder();
        var client = new EntityBuilder();
        MarkerProofPlugin.AttachForContract(ref server, true);
        MarkerProofPlugin.AttachForContract(ref client, false);
        Assert.Empty(server.Types);
        Assert.Empty(client.Types);
        Assert.False(MarkerProofPlugin.Enabled);
        Assert.Null(MarkerProofPlugin.LastReadStatus);
    }

    [Fact]
    public void ExplicitOptInHooksOnlyServerBuilderAndNeverAddsNativeMutator()
    {
        MarkerProofPlugin.SetForContract(Fixture, Nonce);
        try
        {
            var server = new EntityBuilder();
            var client = new EntityBuilder();
            MarkerProofPlugin.AttachForContract(ref client, false);
            Assert.Empty(client.Types);
            MarkerProofPlugin.AttachForContract(ref server, true);
            Assert.Equal(typeof(MarkerProofListener), Assert.Single(server.Types));
            Assert.Equal(1, MarkerProofPlugin.ServerBuilderAttachments);
            Assert.True(MarkerProofPlugin.Enabled);
        }
        finally { MarkerProofPlugin.ClearForContract(); }
    }

    [Fact]
    public async Task ListenerWritesOnlyFixedNameAndCapturesDeterministicPrivateNonce()
    {
        MarkerProofPlugin.SetForContract(Fixture, Nonce);
        try
        {
            var port = new FakeMarkerContainer();
            await new MarkerProofListener().OnGameSaving(
                new EntityContainerSerializer<WorldSessionSaveGameMetaData>(port));
            Assert.Equal("if-marker", port.WriteName);
            Assert.NotNull(port.WrittenStream);
            var saved = port.WrittenStream!.ToArray();
            Assert.InRange(saved.Length, 1, MarkerFixtureCodec.MaxPayloadBytes);
            Assert.True(MarkerFixtureCodec.Read(saved, Fixture, Nonce).IsAccepted);
            Assert.False(MarkerFixtureCodec.Read(saved, Fixture, Nonce).CanAuthorizeNativeMutation);
        }
        finally { MarkerProofPlugin.ClearForContract(); }
    }

    [Fact]
    public async Task ListenerOnlyStagesReadAndRejectsWrongNonceAndMissingFile()
    {
        MarkerProofPlugin.SetForContract(Fixture, Nonce);
        try
        {
            var payload = MarkerFixtureCodec.Freeze(MarkerFixtureCodec.New(Fixture, Nonce, 1));
            var port = new FakeMarkerContainer { ReadFile = payload };
            await new MarkerProofListener().OnGameLoading(
                new EntityContainerDeserializer<WorldSessionSaveGameMetaData>(port));
            Assert.Equal("if-marker", port.ReadName);
            Assert.Equal("Matched", MarkerProofPlugin.LastReadStatus);
            port.ReadFile = null;
            await new MarkerProofListener().OnGameLoading(
                new EntityContainerDeserializer<WorldSessionSaveGameMetaData>(port));
            Assert.Equal("Missing", MarkerProofPlugin.LastReadStatus);
            port.ReadFile = MarkerFixtureCodec.Freeze(MarkerFixtureCodec.New(Guid.NewGuid(), Nonce, 1));
            await new MarkerProofListener().OnGameLoading(
                new EntityContainerDeserializer<WorldSessionSaveGameMetaData>(port));
            Assert.Equal("WrongFixture", MarkerProofPlugin.LastReadStatus);
        }
        finally { MarkerProofPlugin.ClearForContract(); }
    }

    [Fact]
    public async Task BrokenNativeStreamNeverCrashesWorldLoadButSaveFailsClosed()
    {
        MarkerProofPlugin.SetForContract(Fixture, Nonce);
        try
        {
            var port = new FakeMarkerContainer { FailRead = true };
            await new MarkerProofListener().OnGameLoading(
                new EntityContainerDeserializer<WorldSessionSaveGameMetaData>(port));
            Assert.Equal("Rejected", MarkerProofPlugin.LastReadStatus);
            port.FailWrite = true;
            await Assert.ThrowsAsync<IOException>(async () =>
                await new MarkerProofListener().OnGameSaving(
                    new EntityContainerSerializer<WorldSessionSaveGameMetaData>(port)));
            Assert.False(MarkerFixtureCodec.Read(null, Fixture, Nonce).IsAccepted);
        }
        finally { MarkerProofPlugin.ClearForContract(); }
    }

    [Fact]
    public async Task OversizeOrMalformedNativePayloadDoesNotBreakWorldLoad()
    {
        MarkerProofPlugin.SetForContract(Fixture, Nonce);
        try
        {
            var port = new FakeMarkerContainer { ReadFile = new byte[MarkerFixtureCodec.MaxPayloadBytes + 100] };
            await new MarkerProofListener().OnGameLoading(
                new EntityContainerDeserializer<WorldSessionSaveGameMetaData>(port));
            Assert.Equal("Rejected", MarkerProofPlugin.LastReadStatus);
            port.ReadFile = System.Text.Encoding.UTF8.GetBytes("{bad}");
            await new MarkerProofListener().OnGameLoading(
                new EntityContainerDeserializer<WorldSessionSaveGameMetaData>(port));
            Assert.Equal("Corrupt", MarkerProofPlugin.LastReadStatus);
        }
        finally { MarkerProofPlugin.ClearForContract(); }
    }

    [Fact]
    public async Task LateReadFromPriorLoadCannotReplaceNextWorldOrDisposedStatus()
    {
        MarkerProofPlugin.SetForContract(Fixture, Nonce);
        try
        {
            var previous = new Keen.VRage.Library.Threading.Task<Stream?>();
            var oldContainer = new FakeMarkerContainer { PendingRead = previous };
            var first = new MarkerProofListener().OnGameLoading(
                new EntityContainerDeserializer<WorldSessionSaveGameMetaData>(oldContainer));
            Assert.Equal("ReadPending", MarkerProofPlugin.LastReadStatus);
            var payload = MarkerFixtureCodec.Freeze(MarkerFixtureCodec.New(Fixture, Nonce, 1));
            var newContainer = new FakeMarkerContainer { ReadFile = payload };
            await new MarkerProofListener().OnGameLoading(
                new EntityContainerDeserializer<WorldSessionSaveGameMetaData>(newContainer));
            Assert.Equal("Matched", MarkerProofPlugin.LastReadStatus);
            // Old async completion returns after new world has already loaded.
            previous.Awaiter.Complete(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{broken")));
            await first;
            Assert.Equal("Matched", MarkerProofPlugin.LastReadStatus);
        }
        finally { MarkerProofPlugin.ClearForContract(); }

        MarkerProofPlugin.SetForContract(Fixture, Nonce);
        var delayed = new Keen.VRage.Library.Threading.Task<Stream?>();
        var port = new FakeMarkerContainer { PendingRead = delayed };
        var pending = new MarkerProofListener().OnGameLoading(
            new EntityContainerDeserializer<WorldSessionSaveGameMetaData>(port));
        Assert.Equal("ReadPending", MarkerProofPlugin.LastReadStatus);
        MarkerProofPlugin.ClearForContract();
        delayed.Awaiter.Complete(new MemoryStream(MarkerFixtureCodec.Freeze(
            MarkerFixtureCodec.New(Fixture, Nonce, 1))));
        await pending;
        Assert.Null(MarkerProofPlugin.LastReadStatus);
    }

    [Fact]
    public void MarkerListenerEntrypointsDoNotCaptureComponentInstanceAcrossAwait()
    {
        foreach (var methodName in new[] { "OnGameSaving", "OnGameLoading" })
        {
            var m = typeof(MarkerProofListener).GetMethod(methodName)!;
            Assert.Empty(m.GetCustomAttributes(typeof(System.Runtime.CompilerServices.AsyncStateMachineAttribute), false));
            Assert.Equal(typeof(Keen.VRage.Library.Threading.Task), m.ReturnType);
        }
    }
}
