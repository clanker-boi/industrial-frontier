using System.Text;
using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class MarkerFixtureCodecTests
{
    private static readonly Guid Fixture = new("8d5f7ef6-bdf7-423d-9dd8-e3e89c0b4b39");
    private static readonly Guid Nonce = new("074f3c4e-24c6-4fa7-b39c-5a7be11e8b68");
    private static byte[] Saved() => MarkerFixtureCodec.Freeze(MarkerFixtureCodec.New(Fixture, Nonce, 1));

    [Fact]
    public void FixtureEncodesAndLoadsAcrossDetachedProcessesWithoutPretendingToBeWorldIdentity()
    {
        var bytes = Saved();
        var fromAnotherProcess = MarkerFixtureCodec.Read(bytes.ToArray(), Fixture, Nonce);
        Assert.True(fromAnotherProcess.IsAccepted);
        Assert.Equal(1, fromAnotherProcess.Record!.SaveSequence);
        Assert.False(fromAnotherProcess.CanAuthorizeNativeMutation);
        Assert.Equal(MarkerFixtureCodec.Kind, fromAnotherProcess.Record.Kind);
        Assert.Equal(bytes, MarkerFixtureCodec.Freeze(fromAnotherProcess.Record));
    }

    [Fact]
    public void WrongSourceFixtureOrNonceNeverCountsAsAccepted()
    {
        Assert.Equal(MarkerFixtureReadStatus.WrongFixture,
            MarkerFixtureCodec.Read(Saved(), Guid.NewGuid(), Nonce).Status);
        Assert.Equal(MarkerFixtureReadStatus.WrongFixture,
            MarkerFixtureCodec.Read(Saved(), Fixture, Guid.NewGuid()).Status);
        Assert.Equal(MarkerFixtureReadStatus.Corrupt,
            MarkerFixtureCodec.Read(Saved(), Guid.Empty, Nonce).Status);
        Assert.Equal(MarkerFixtureReadStatus.Corrupt,
            MarkerFixtureCodec.Read(Saved(), Fixture, Guid.Empty).Status);
        Assert.Equal(MarkerFixtureReadStatus.Missing,
            MarkerFixtureCodec.Read(null, Fixture, Nonce).Status);
    }

    [Fact]
    public void SchemaAndSequenceRefusalsAreStrict()
    {
        var bytes = Saved();
        var text = Encoding.UTF8.GetString(bytes);
        Assert.Equal(MarkerFixtureReadStatus.Corrupt,
            MarkerFixtureCodec.Read(Encoding.UTF8.GetBytes(text.Replace("\"Schema\":1", "\"Schema\":2")), Fixture, Nonce).Status);
        Assert.Equal(MarkerFixtureReadStatus.Corrupt,
            MarkerFixtureCodec.Read(Encoding.UTF8.GetBytes(text.Replace("\"SaveSequence\":1", "\"SaveSequence\":0")), Fixture, Nonce).Status);
        Assert.Throws<InvalidDataException>(() => MarkerFixtureCodec.New(Fixture, Nonce, 0));
        Assert.Throws<InvalidDataException>(() => MarkerFixtureCodec.New(Fixture, Nonce, 33));
        Assert.Throws<InvalidDataException>(() => MarkerFixtureCodec.New(Guid.Empty, Nonce, 1));
        Assert.Throws<InvalidDataException>(() => MarkerFixtureCodec.New(Fixture, Guid.Empty, 1));
    }

    [Fact]
    public void MissingUnknownDuplicateMalformedWrongTypedFieldsFailClosed()
    {
        var text = Encoding.UTF8.GetString(Saved());
        foreach (var bad in new[]
        {
            text.Replace("\"Schema\":1,", ""),
            text.Replace("\"SaveSequence\":1", "\"SaveSequence\":null"),
            text.Replace("\"SaveSequence\":1", "\"SaveSequence\":\"1\""),
            text.Replace("\"Schema\":1,", "\"Unknown\":2,\"Schema\":1,"),
            text.Replace("\"Schema\":1,", "\"Schema\":1,\"Schema\":1,"),
            text.Replace("\"Nonce\":", "\"Nonce\":\"bad\", \"Nonce\":"),
            "{\"bad\":", "[]", "null"
        })
            Assert.Equal(MarkerFixtureReadStatus.Corrupt,
                MarkerFixtureCodec.Read(Encoding.UTF8.GetBytes(bad), Fixture, Nonce).Status);
        Assert.Equal(MarkerFixtureReadStatus.Corrupt,
            MarkerFixtureCodec.Read([0xff, 0xfe], Fixture, Nonce).Status);
        Assert.Equal(MarkerFixtureReadStatus.Corrupt,
            MarkerFixtureCodec.Read([], Fixture, Nonce).Status);
    }

    [Fact]
    public void BoundedReaderStopsAtFirstOversizeByteWithoutConsumingUnboundedStream()
    {
        using var allowed = new MemoryStream(Saved());
        Assert.Equal(Saved(), MarkerFixtureCodec.ReadBounded(allowed));
        using var tooBig = new MemoryStream(new byte[MarkerFixtureCodec.MaxPayloadBytes + 1000]);
        Assert.Throws<InvalidDataException>(() => MarkerFixtureCodec.ReadBounded(tooBig));
        Assert.InRange(tooBig.Position, 0, MarkerFixtureCodec.MaxPayloadBytes + 1);
        Assert.Equal(MarkerFixtureReadStatus.Corrupt,
            MarkerFixtureCodec.Read(new byte[MarkerFixtureCodec.MaxPayloadBytes + 1], Fixture, Nonce).Status);
    }

    [Fact]
    public void FrozenBytesDoNotChangeWhenCallerMutatesOrCopiesBuffer()
    {
        var first = Saved();
        var second = first.ToArray();
        second[0] = 0;
        Assert.Equal(MarkerFixtureReadStatus.Matched,
            MarkerFixtureCodec.Read(first, Fixture, Nonce).Status);
        Assert.Equal(MarkerFixtureReadStatus.Corrupt,
            MarkerFixtureCodec.Read(second, Fixture, Nonce).Status);
    }
}
