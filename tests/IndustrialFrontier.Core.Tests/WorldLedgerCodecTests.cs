using System.Text;
using IndustrialFrontier.Core;
using Xunit;
using Xunit.Abstractions;

namespace IndustrialFrontier.Core.Tests;

public sealed class WorldLedgerCodecTests(ITestOutputHelper output)
{
    private static readonly Guid Command = new("5d1f7c0e-3a52-4b8e-9c61-2f04d8a7b913");
    private static readonly Guid Pending = new("c4e8a2b6-71d0-4f39-a5e2-9b3c6d18f047");
    private static readonly RecoveryBinding Binding =
        new(new("0b7d3e91-5c2a-4f86-b14e-7a9d2c6e3f58"), "iron-unit", "player-hold", "station-hold", 1, 7);

    private static FrontierState Traded(Guid? world = null)
    {
        var state = FrontierState.Fixture(world);
        var result = FrontierMarket.Trade(state, state.WorldId, new(Command, "quarry", TradeSide.Buy, 20));
        Assert.True(result.Success, result.Error);
        return result.State;
    }

    private static RecoveryJournal PendingJournal(FrontierState state) => FrontierRecovery.BeginNext(
        FrontierRecovery.Prepare(state, state.WorldId, new(Pending, state.Location, TradeSide.Sell, 5), Binding));

    private static string Text(WorldLedger ledger) => Encoding.UTF8.GetString(WorldLedgerCodec.Encode(ledger));
    private static WorldLedgerDecodeStatus Status(string json) => WorldLedgerCodec.Decode(Encoding.UTF8.GetBytes(json)).Status;
    private static byte[] Golden(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Golden", name));

    // Every field at its widest valid canonical (2-decimal) value, per FrontierMarket's caps.
    internal static FrontierState MaxState(int receipts = FrontierMarket.MaxReceipts)
    {
        const decimal money = 999_999_999_999.99m;
        var stations = Enumerable.Range(0, 32).Select(i => new FrontierStation(
            $"{i:D2}".PadRight(40, 'x'), new string('<', 80), FrontierMarket.MaxQuantity, FrontierMarket.MaxQuantity,
            money, FrontierMarket.MaxQuantity, 999_999.99m, 0.25m, FrontierMarket.MaxQuantity)).ToArray();
        var world = FrontierState.FixtureWorld;
        return new(world, long.MaxValue, stations[0].Id, FrontierMarket.MaxQuantity, FrontierMarket.MaxQuantity,
            money, long.MaxValue, stations,
            Enumerable.Range(0, receipts).Select(i => new FrontierReceipt(world,
                new(new($"{i + 1:x8}-0000-4000-8000-000000000000"), stations[^1].Id, TradeSide.Sell,
                    FrontierMarket.MaxUnitsPerTrade), long.MaxValue, money)).ToArray());
    }

    [Fact]
    public void RoundTripIsByteExactCompactAndDeterministic()
    {
        var ledger = WorldLedger.Create(3, Traded());
        var bytes = WorldLedgerCodec.Encode(ledger);
        var decoded = WorldLedgerCodec.Decode(bytes);

        Assert.Equal(WorldLedgerDecodeStatus.Valid, decoded.Status);
        Assert.Equal(bytes, WorldLedgerCodec.Encode(decoded.Ledger!));
        Assert.Equal(bytes, WorldLedgerCodec.Encode(WorldLedger.Create(3, Traded())));
        var text = Encoding.UTF8.GetString(bytes);
        Assert.StartsWith("""{"Kind":"industrial-frontier-world","Version":3,"WorldBindingId":""", text);
        Assert.EndsWith("""],"Receipts":[{"WorldId":"eb9e495e-e96d-419f-a39f-eaf20350d62d","Intent":{"CommandId":"5d1f7c0e-3a52-4b8e-9c61-2f04d8a7b913","StationId":"quarry","Side":"Buy","Units":20},"Tick":0,"Total":75.86}]},"Pending":null,"Mode":"Active"}""", text);
        Assert.DoesNotContain('\n', text);
        Assert.DoesNotContain(": ", text);
    }

    [Fact]
    public void PendingNullAndPresentBothRoundTrip()
    {
        var state = Traded();
        foreach (var ledger in new[]
                 {
                     WorldLedger.Create(1, state),
                     WorldLedger.Create(2, state, PendingJournal(state), WorldLedgerMode.Quarantined)
                 })
        {
            var bytes = WorldLedgerCodec.Encode(ledger);
            var decoded = WorldLedgerCodec.Decode(bytes);
            Assert.True(decoded.IsValid);
            Assert.Equal(ledger.Pending is null, decoded.Ledger!.Pending is null);
            Assert.Equal(ledger.Mode, decoded.Ledger.Mode);
            Assert.Equal(bytes, WorldLedgerCodec.Encode(decoded.Ledger));
        }
        var pending = WorldLedgerCodec.Decode(WorldLedgerCodec.Encode(WorldLedger.Create(2, state, PendingJournal(state)))).Ledger!.Pending!;
        Assert.Equal(RecoveryPhase.SourcePending, pending.Phase);
        Assert.Equal(Binding, pending.Binding);
    }

    [Fact]
    public void MaximumStateEncodesUnderTheCap()
    {
        var state = MaxState();
        var bytes = WorldLedgerCodec.Encode(WorldLedger.Create(long.MaxValue, state));
        // Measured 1,034,937 bytes with MaxReceipts receipts and 32 stations (cap 4,194,304).
        output.WriteLine($"Max-state world ledger payload: {bytes.Length} bytes of {WorldLedgerCodec.MaxPayloadBytes}.");
        Assert.True(bytes.Length <= WorldLedgerCodec.MaxPayloadBytes);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, WorldLedgerCodec.Decode(bytes).Status);
    }

    // Pending carries a full Before snapshot, roughly doubling the payload.
    internal static WorldLedger MaxPendingLedger()
    {
        var before = MaxState(FrontierMarket.MaxReceipts - 1) with { Cargo = 0 };
        before = before with { Stations = [before.Stations[0] with { Credits = 0m }, .. before.Stations[1..]] };
        var journal = FrontierRecovery.BeginNext(FrontierRecovery.Prepare(before, before.WorldId,
            new(Pending, before.Location, TradeSide.Buy, 1), Binding));
        Assert.Equal(RecoveryPhase.SourcePending, journal.Phase);
        return WorldLedger.Create(long.MaxValue, MaxState(), journal, WorldLedgerMode.Quarantined);
    }

    [Fact]
    public void NearMaximumStateWithSourcePendingJournalEncodesUnderTheCap()
    {
        var bytes = WorldLedgerCodec.Encode(MaxPendingLedger());
        // Measured 2,069,879 bytes (cap 4,194,304).
        output.WriteLine($"Max-state + SourcePending world ledger payload: {bytes.Length} bytes of {WorldLedgerCodec.MaxPayloadBytes}.");
        Assert.True(bytes.Length <= WorldLedgerCodec.MaxPayloadBytes);
        var decoded = WorldLedgerCodec.Decode(bytes);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, decoded.Status);
        Assert.Equal(bytes, WorldLedgerCodec.Encode(decoded.Ledger!));
    }

    [Fact]
    public void OversizeLedgerThrowsOnEncodeInsteadOfTruncating()
    {
        // No valid ledger reaches 4 MiB, so exercise the cap with a tighter host publish limit.
        var ledger = WorldLedger.Create(3, Traded());
        var size = WorldLedgerCodec.Encode(ledger).Length;
        Assert.Equal(size, WorldLedgerCodec.Encode(ledger, size).Length);
        Assert.Throws<InvalidDataException>(() => WorldLedgerCodec.Encode(ledger, size - 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldLedgerCodec.Encode(ledger, WorldLedgerCodec.MaxPayloadBytes + 1));
    }

    [Fact]
    public void TrailingZeroDecimalKeepsItsScaleAndStaysByteExact()
    {
        // NOT rejected: System.Decimal keeps scale, so 75.860 decodes as a valid amount and
        // re-encodes as 75.860. Money validation is deliberately unchanged; this pins it.
        var json = Text(WorldLedger.Create(3, Traded())).Replace("\"Total\":75.86}", "\"Total\":75.860}");
        var bytes = Encoding.UTF8.GetBytes(json);
        var decoded = WorldLedgerCodec.Decode(bytes);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, decoded.Status);
        Assert.Equal(bytes, WorldLedgerCodec.Encode(decoded.Ledger!));
    }

    [Fact]
    public void NullOrEmptyIsMissing()
    {
        foreach (var payload in new[] { null, Array.Empty<byte>() })
        {
            var result = WorldLedgerCodec.Decode(payload);
            Assert.Equal(WorldLedgerDecodeStatus.Missing, result.Status);
            Assert.Null(result.Ledger);
        }
    }

    [Fact]
    public void OversizeInputIsRejectedBeforeParsing()
    {
        var payload = new byte[WorldLedgerCodec.MaxPayloadBytes + 1];
        Array.Fill(payload, (byte)' ');
        Assert.Equal(WorldLedgerDecodeStatus.Oversize, WorldLedgerCodec.Decode(payload).Status);
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, WorldLedgerCodec.Decode(payload[1..]).Status);
    }

    [Theory]
    [InlineData("""{"Kind":"industrial-frontier-world","Kind":"industrial-frontier-world",""", """{"Kind":"industrial-frontier-world",""")]
    [InlineData("""{"Revision":3,"Kind":"industrial""", """{"Kind":"industrial""")]
    [InlineData("""{"Id":"quarry","Id":"quarry",""", """{"Id":"quarry",""")]
    [InlineData("""{"Extra":0,"Kind""", """{"Kind""")]
    [InlineData("""{"Id":"quarry","Extra":0,""", """{"Id":"quarry",""")]
    [InlineData("""
                "Mode":0}
                """, """
                     "Mode":"Active"}
                     """)]
    [InlineData("""
                "Mode":"active"}
                """, """
                     "Mode":"Active"}
                     """)]
    [InlineData("""
                "Mode":"Active"}
                """, """
                     "Pending":null,"Mode":"Active"}
                     """)]
    [InlineData("""
                "Version":3.0,
                """, """
                     "Version":3,
                     """)]
    [InlineData("""
                "Version":0,
                """, """
                     "Version":3,
                     """)]
    [InlineData("""
                "Revision":-1,
                """, """
                     "Revision":3,
                     """)]
    [InlineData("""
                "Cargo":101,
                """, """
                     "Cargo":20,
                     """)]
    public void MalformedOrNonCanonicalFieldsAreCorrupt(string replacement, string original)
    {
        var json = Text(WorldLedger.Create(3, Traded()));
        Assert.Contains(original, json);
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(ReplaceFirst(json, original, replacement)));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData(" ")]
    [InlineData("\n")]
    [InlineData("x")]
    public void TrailingDataIsCorrupt(string suffix)
    {
        var json = Text(WorldLedger.Create(3, Traded()));
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(json + suffix));
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(" " + json));
    }

    [Fact]
    public void WrongKindFutureVersionAndWorldMismatchHaveTypedStatuses()
    {
        var json = Text(WorldLedger.Create(3, Traded()));
        Assert.Equal(WorldLedgerDecodeStatus.WrongKind,
            Status(json.Replace("\"industrial-frontier-world\"", "\"industrial-frontier-market-preview\"")));
        Assert.Equal(WorldLedgerDecodeStatus.FutureVersion, Status(json.Replace("\"Version\":3,", "\"Version\":4,")));
        Assert.Equal(WorldLedgerDecodeStatus.FutureVersion,
            Status("""{"Kind":"industrial-frontier-world","Version":4,"Unknown":[]}"""));
        Assert.Equal(WorldLedgerDecodeStatus.WorldMismatch, Status(json.Replace(
            $"\"WorldBindingId\":\"{FrontierState.FixtureWorld}\"", $"\"WorldBindingId\":\"{Guid.NewGuid()}\"")));
        Assert.Equal(WorldLedgerDecodeStatus.WrongKind, Status(FrontierSaveCodec.Encode(Traded())));
    }

    [Fact]
    public void InconsistentLedgersCannotBeCreatedOrEncoded()
    {
        var other = PendingJournal(Traded(Guid.NewGuid()));
        Assert.Throws<InvalidDataException>(() => WorldLedger.Create(1, Traded(), other));
        foreach (var version in new[] { 1, 2, 4 })
        {
            // Encode writes the current version only: never an older or a future one.
            var ledger = new WorldLedger(WorldLedgerCodec.Kind, version, FrontierState.FixtureWorld, 1, Traded(), null, WorldLedgerMode.Active);
            Assert.Throws<InvalidDataException>(() => WorldLedgerCodec.Encode(ledger));
        }
    }

    // Frozen chain: each v1 file was written by the v1 encoder (the -fixture-receipts one by the R00 build
    // after ADR-008, before the v2 bump); each v2 file by the R00.5 v2 encoder; each v3 file is the canonical
    // migration result of both. Never regenerate any of them.
    [Theory]
    [InlineData("active", 3L, WorldLedgerMode.Active, false, 0)]
    [InlineData("pending", 4L, WorldLedgerMode.Quarantined, true, 0)]
    [InlineData("fixture-receipts", 2L, WorldLedgerMode.Active, false, 2)]
    public void FrozenOlderGoldensMigrateToTheFrozenVersionThreeGolden(string name, long revision,
        WorldLedgerMode mode, bool pending, int fixtureReceipts)
    {
        var v1 = Golden($"world-ledger-v1-{name}.json");
        var v2 = Golden($"world-ledger-v2-{name}.json");
        var v3 = Golden($"world-ledger-v3-{name}.json");
        var fromV1 = WorldLedgerCodec.Decode(v1);
        var fromV2 = WorldLedgerCodec.Decode(v2);
        var current = WorldLedgerCodec.Decode(v3);

        Assert.Equal(WorldLedgerDecodeStatus.Valid, fromV1.Status);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, fromV2.Status);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, current.Status);
        Assert.Equal(3, fromV1.Ledger!.Version);
        Assert.Equal(3, fromV2.Ledger!.Version);
        Assert.Equal(v3, WorldLedgerCodec.Encode(fromV1.Ledger));
        Assert.Equal(v3, WorldLedgerCodec.Encode(fromV2.Ledger));
        Assert.Equal(v3, WorldLedgerCodec.Encode(current.Ledger!));
        // Nothing but the version differs: no field is dropped, added or reordered by either migration.
        Assert.Equal(Encoding.UTF8.GetString(v1).Replace("\"Version\":1,", "\"Version\":2,"), Encoding.UTF8.GetString(v2));
        Assert.Equal(Encoding.UTF8.GetString(v2).Replace("\"Version\":2,", "\"Version\":3,"), Encoding.UTF8.GetString(v3));
        foreach (var ledger in new[] { fromV1.Ledger, fromV2.Ledger, current.Ledger! })
        {
            Assert.Null(ledger.Exchange);
            Assert.Equal(revision, ledger.Revision);
            Assert.Equal(mode, ledger.Mode);
            Assert.Equal(pending, ledger.Pending is not null);
            Assert.Equal(fixtureReceipts, ledger.FixtureReceipts?.Length ?? 0);
            Assert.Equal(FrontierState.FixtureWorld, ledger.WorldBindingId);
        }
    }

    [Theory]
    [InlineData("v1")]
    [InlineData("v2")]
    public void DecodingAnOlderVersionNeverWritesBackOrChangesTheInputBytes(string version)
    {
        var old = Golden($"world-ledger-{version}-fixture-receipts.json");
        var copy = old.ToArray();
        Assert.True(WorldLedgerCodec.Decode(old).IsValid);
        Assert.Equal(copy, old);
    }

    [Theory]
    [InlineData(1, "active")]
    [InlineData(1, "fixture-receipts")]
    [InlineData(2, "active")]
    [InlineData(2, "fixture-receipts")]
    public void OlderVersionsAreHeldToTheSameStrictCanonicalRulesAsTheCurrentOne(int version, string name)
    {
        var json = Encoding.UTF8.GetString(Golden($"world-ledger-v{version}-{name}.json"));
        var tag = $"\"Version\":{version},";
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(json + " "));
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(json.Replace("{\"Kind\"", "{\"Extra\":0,\"Kind\"")));
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(json.Replace("\"Mode\":\"Active\"", "\"Mode\":\"active\"")));
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(json.Replace(tag, $"\"Version\":{version}.0,")));
        // Non-canonical whitespace or member order was Corrupt for older versions before each bump and still is.
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(json.Replace(tag, $"\"Version\": {version},")));
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(json.Replace(
            "{\"Kind\":\"industrial-frontier-world\"," + tag, "{" + tag + "\"Kind\":\"industrial-frontier-world\",")));
    }

    [Fact]
    public void VersionTwoPayloadIsAnUpdateCaseForTheVersionOneReaderNeverCorrupt()
    {
        // The v1 reader's rule, frozen from the shipped v1 codec: Kind, then Version as an Int32, then
        // "Version > 1 => FutureVersion" BEFORE any body field is read. Every v2 golden must hit that branch,
        // including the one with fixture receipts that a pre-ADR-008 v1 body parser would reject as Corrupt.
        foreach (var name in new[] { "active", "pending", "fixture-receipts" })
        {
            using var document = System.Text.Json.JsonDocument.Parse(Golden($"world-ledger-v2-{name}.json"));
            var root = document.RootElement;
            using var members = root.EnumerateObject();
            Assert.True(members.MoveNext());
            Assert.Equal("Kind", members.Current.Name);
            Assert.Equal(WorldLedgerCodec.Kind, members.Current.Value.GetString());
            Assert.True(members.MoveNext());
            Assert.Equal("Version", members.Current.Name);
            Assert.True(members.Current.Value.TryGetInt32(out var version));
            Assert.True(version > 1);
        }
        // And this build gives the same typed status for anything newer than itself.
        var next = Encoding.UTF8.GetString(Golden("world-ledger-v2-fixture-receipts.json"))
            .Replace("\"Version\":2,", $"\"Version\":{WorldLedgerCodec.Version + 1},");
        Assert.Equal(WorldLedgerDecodeStatus.FutureVersion, Status(next));
        Assert.Equal(WorldLedgerDecodeStatus.FutureVersion, Status(next.Replace("\"FixtureReceipts\"", "\"SomethingNew\"")));
    }

    [Fact]
    public void MigrationChainIsContiguousAndEndsAtTheCurrentVersion()
    {
        Assert.Equal(3, WorldLedgerCodec.Version);
        Assert.Equal(WorldLedgerCodec.Version, WorldLedgerCodec.Migrations.Count + 1);
        for (var index = 0; index < WorldLedgerCodec.Migrations.Count; index++)
            Assert.Equal(index + 1, WorldLedgerCodec.Migrations[index].FromVersion);
    }

    [Fact]
    public void VersionOneToTwoMigrationReturnsANewObjectAndLeavesItsInputUnchanged()
    {
        var input = System.Text.Json.Nodes.JsonNode.Parse(Golden("world-ledger-v1-pending.json"))!.AsObject();
        var before = input.ToJsonString();
        var output = WorldLedgerCodec.Migrations[0].Upgrade(input);
        Assert.NotSame(input, output);
        Assert.Equal(before, input.ToJsonString());
        Assert.Equal(2, (int)output["Version"]!);
        Assert.Equal(before.Replace("\"Version\":1,", "\"Version\":2,"), output.ToJsonString());
    }

    private static string ReplaceFirst(string text, string original, string replacement)
    {
        var index = text.IndexOf(original, StringComparison.Ordinal);
        return text[..index] + replacement + text[(index + original.Length)..];
    }
}
