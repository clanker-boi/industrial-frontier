using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using IndustrialFrontier.Core;
using Xunit;
using Xunit.Abstractions;

namespace IndustrialFrontier.Core.Tests;

// World-ledger schema v3 (R01 phase E2, ADR-010): the optional Exchange section, the v2 -> v3 migration and
// the v2 reader's "update the mod" rule.
public sealed class WorldLedgerExchangeTests(ITestOutputHelper output)
{
    private const string Item = "248b2687-a9c6-4806-8c55-d0fe4ba65784";
    private static readonly Guid Simulated = new("5d1f7c0e-3a52-4b8e-9c61-2f04d8a7b913");
    // Station order IDs are bound to their revision (StationExchange.NewOrderId).
    private static readonly Guid SellId = StationExchange.NewOrderId(5, 0x8f17c2d4a6b80e31UL);
    private static readonly Guid BuyId = StationExchange.NewOrderId(6, 0xa5e81f70c9d3b624UL);

    private static byte[] Golden(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Golden", name));
    private static string Text(WorldLedger ledger) => Encoding.UTF8.GetString(WorldLedgerCodec.Encode(ledger));
    private static WorldLedgerDecodeStatus Status(string json) => WorldLedgerCodec.Decode(Encoding.UTF8.GetBytes(json)).Status;

    // The deterministic ledger frozen in world-ledger-v3-exchange.json: a simulated trade, two bound ports and
    // two settled station orders (a sell to the foundry, then a buy from the quarry) at revisions 6 and 7.
    private static WorldLedger ExchangeLedger()
    {
        var state = FrontierState.Fixture();
        state = FrontierMarket.Trade(state, state.WorldId, new(Simulated, "quarry", TradeSide.Buy, 20)).State;
        var sell = StationExchange.Settle(state, null,
            new(SellId, "foundry", TradeSide.Sell, 20, 200m, "foundry-port", Item, 20, 5), 20, 6);
        Assert.True(sell.Success, sell.Error);
        var buy = StationExchange.Settle(sell.State, [sell.Receipt!],
            new(BuyId, "quarry", TradeSide.Buy, 10, 200m, "quarry-port", Item, 0, 6), 0, 7);
        Assert.True(buy.Success, buy.Error);
        var exchange = WorldExchange.Create(Item) with
        {
            Ports = [new("quarry", "quarry-port", 4), new("foundry", "foundry-port", 5)],
            Receipts = [sell.Receipt!, buy.Receipt!]
        };
        return WorldLedger.Create(7, buy.State, exchange: exchange);
    }

    // R01 N1e: the deterministic ledger frozen in world-ledger-v3-acknowledged.json. The same two orders, but the quarry
    // buy's effect went Uncertain at revision 7 (the account and station did not move), and the host acknowledged it at
    // revision 8, so the ledger is Active again.
    private static WorldLedger AcknowledgedLedger()
    {
        var exchanged = ExchangeLedger();
        var receipts = exchanged.Exchange!.Receipts!;
        var witness = StationExchange.Uncertain(receipts[1]);
        var quarantined = exchanged with
        {
            // The buy is undone: an Uncertain receipt moves neither the account nor the station.
            State = exchanged.State with
            {
                Credits = exchanged.State.Credits + receipts[1].Total,
                Stations = [.. exchanged.State.Stations.Select(s => s.Id == "quarry"
                    ? s with { Stock = s.Stock + receipts[1].Order.Units, Credits = s.Credits - receipts[1].Total } : s)]
            },
            Mode = WorldLedgerMode.Quarantined,
            Exchange = exchanged.Exchange with { Receipts = [receipts[0], witness] }
        };
        var acknowledged = StationExchange.Acknowledge(quarantined.Exchange!.Receipts, "quarry", BuyId, quarantined.Mode,
            quarantined.Revision, quarantined.State.Tick);
        Assert.Equal(StationAcknowledgement.Resolved, acknowledged.Kind);
        return WorldLedger.Create(8, quarantined.State, exchange: quarantined.Exchange with { Receipts = acknowledged.Journal });
    }

    [Fact]
    public void FrozenExchangeGoldenRoundTripsByteForByte()
    {
        var golden = Golden("world-ledger-v3-exchange.json");
        Assert.Equal(golden, WorldLedgerCodec.Encode(ExchangeLedger()));
        var decoded = WorldLedgerCodec.Decode(golden);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, decoded.Status);
        Assert.Equal(golden, WorldLedgerCodec.Encode(decoded.Ledger!));
        var exchange = decoded.Ledger!.Exchange!;
        Assert.Equal(Item, exchange.ItemDefinitionId);
        Assert.Equal(["quarry", "foundry"], exchange.Ports.Select(p => p.StationId));
        Assert.Equal([SellId, BuyId], exchange.Receipts!.Select(r => r.Order.OrderId));
        Assert.All(exchange.Receipts!, r => Assert.Equal(StationExchange.HostAccountId, r.AccountId));
        Assert.Equal(EconomyClock.Default, exchange.Clock);
        Assert.False(exchange.Paused);
        // The section follows every v2 member, so a v3 payload is the v2 body plus one trailing member.
        var text = Encoding.UTF8.GetString(golden);
        Assert.Contains("""
                        "Mode":"Active","Exchange":{"ItemDefinitionId":
                        """, text);
        Assert.Contains("""
                        "Clock":{"PeriodMilliseconds":60000,"MaxCatchUpTicks":10},"Paused":false,"Receipts":[{"Order":
                        """, text);
        Assert.EndsWith("""
                        "Revision":7,"AccountId":"host"}]}}
                        """, text);
    }

    [Fact]
    public void ANewlySetUpExchangeOmitsReceiptsAndAWorldWithoutOneOmitsTheSection()
    {
        var state = FrontierState.Fixture();
        var none = Text(WorldLedger.Create(1, state));
        Assert.DoesNotContain("\"Exchange\"", none);
        var setUp = Text(WorldLedger.Create(1, state, exchange: WorldExchange.Create(Item) with { Paused = true }));
        Assert.EndsWith($$$"""
                          "Exchange":{"ItemDefinitionId":"{{{Item}}}","Ports":[],"Clock":{"PeriodMilliseconds":60000,"MaxCatchUpTicks":10},"Paused":true}}
                          """, setUp);
        Assert.DoesNotContain("Receipts\":null", setUp);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, Status(setUp));
        // Null and absent are the same canonical value, so an explicit null is not canonical.
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(none.Replace("\"Mode\":\"Active\"}", "\"Mode\":\"Active\",\"Exchange\":null}")));
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(setUp.Replace("\"Paused\":true}", "\"Paused\":true,\"Receipts\":null}")));
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(setUp.Replace("\"Paused\":true}", "\"Paused\":true,\"Receipts\":[]}")));
    }

    [Fact]
    public void CreateCopiesTheCallersArrays()
    {
        var ports = new PortBinding[] { new("quarry", "quarry-port", 1) };
        var ledger = WorldLedger.Create(1, FrontierState.Fixture(), exchange: WorldExchange.Create(Item) with { Ports = ports });
        ports[0] = new("quarry", "other-port", 1);
        Assert.Equal("quarry-port", ledger.Exchange!.Ports[0].PortKey);
    }

    [Theory]
    [InlineData(1, "active")]
    [InlineData(1, "fixture-receipts")]
    [InlineData(2, "active")]
    [InlineData(2, "pending")]
    [InlineData(2, "fixture-receipts")]
    public void AnOlderPayloadThatCarriesAnExchangeIsCorruptNotSilentlyUpgraded(int version, string name)
    {
        // Take the real Exchange member from the v3 golden and graft it onto an older body.
        var exchange = JsonNode.Parse(Golden("world-ledger-v3-exchange.json"))!["Exchange"]!.ToJsonString();
        var old = Encoding.UTF8.GetString(Golden($"world-ledger-v{version}-{name}.json"));
        Assert.EndsWith("}", old);
        var grafted = old[..^1] + ",\"Exchange\":" + exchange + "}";
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(grafted));
        // Without the grafted member, the same body relabelled as v3 is valid: the member alone is the problem.
        Assert.Equal(WorldLedgerDecodeStatus.Valid, Status(old.Replace($"\"Version\":{version},", "\"Version\":3,")));
    }

    [Fact]
    public void VersionTwoToThreeMigrationReturnsANewObjectAndLeavesItsInputUnchanged()
    {
        var input = JsonNode.Parse(Golden("world-ledger-v2-pending.json"))!.AsObject();
        var before = input.ToJsonString();
        var migrated = WorldLedgerCodec.Migrations[1].Upgrade(input);
        Assert.Equal(2, WorldLedgerCodec.Migrations[1].FromVersion);
        Assert.NotSame(input, migrated);
        Assert.Equal(before, input.ToJsonString());
        Assert.Equal(before.Replace("\"Version\":2,", "\"Version\":3,"), migrated.ToJsonString());
        input["Exchange"] = new JsonObject();
        Assert.Throws<InvalidDataException>(() => WorldLedgerCodec.Migrations[1].Upgrade(input));
    }

    [Fact]
    public void VersionThreePayloadIsAnUpdateCaseForTheVersionTwoReaderNeverCorrupt()
    {
        // The v2 reader's rule, frozen from the shipped R00.5 codec (WorldLedgerCodec at Version 2): Kind, then
        // Version as an Int32, then "Version > 2 => FutureVersion" BEFORE any body field is read. The session maps
        // FutureVersion to Rejected/UpdateRequired: read-only, saved unchanged, "Please update the mod".
        foreach (var name in new[] { "active", "pending", "fixture-receipts", "exchange" })
        {
            using var document = JsonDocument.Parse(Golden($"world-ledger-v3-{name}.json"));
            using var members = document.RootElement.EnumerateObject();
            Assert.True(members.MoveNext());
            Assert.Equal("Kind", members.Current.Name);
            Assert.Equal(WorldLedgerCodec.Kind, members.Current.Value.GetString());
            Assert.True(members.MoveNext());
            Assert.Equal("Version", members.Current.Name);
            Assert.True(members.Current.Value.TryGetInt32(out var version));
            Assert.True(version > 2);
        }
        var next = Encoding.UTF8.GetString(Golden("world-ledger-v3-exchange.json"))
            .Replace("\"Version\":3,", $"\"Version\":{WorldLedgerCodec.Version + 1},");
        Assert.Equal(WorldLedgerDecodeStatus.FutureVersion, Status(next));
        Assert.Equal(WorldLedgerDecodeStatus.FutureVersion, Status(next.Replace("\"Exchange\"", "\"SomethingNew\"")));
    }

    public static TheoryData<string, string> BadExchanges() => new()
    {
        { "unknown commodity", """{"ItemDefinitionId":"not-a-guid",""" },
        { "empty commodity", """{"ItemDefinitionId":"00000000-0000-0000-0000-000000000000",""" },
        { "two ports for one station", "\"StationId\":\"foundry\",\"PortKey\":\"foundry-port\"|\"StationId\":\"quarry\",\"PortKey\":\"foundry-port\"" },
        { "one port for two stations", "\"PortKey\":\"foundry-port\"|\"PortKey\":\"quarry-port\"" },
        { "unknown station", "\"StationId\":\"foundry\",\"PortKey\"|\"StationId\":\"nowhere\",\"PortKey\"" },
        { "bad port key", "\"PortKey\":\"foundry-port\"|\"PortKey\":\"foundry port\"" },
        { "bound in the future", "\"BoundAtRevision\":5|\"BoundAtRevision\":8" },
        { "bound at zero", "\"BoundAtRevision\":5|\"BoundAtRevision\":0" },
        { "clock too fast", "\"PeriodMilliseconds\":60000|\"PeriodMilliseconds\":999" },
        { "no catch-up", "\"MaxCatchUpTicks\":10|\"MaxCatchUpTicks\":0" },
        { "missing clock", ",\"Clock\":{\"PeriodMilliseconds\":60000,\"MaxCatchUpTicks\":10}|" },
        { "missing paused", ",\"Paused\":false|" },
        { "paused as a number", "\"Paused\":false|\"Paused\":0" },
        { "unknown member", "\"Paused\":false|\"Paused\":false,\"Extra\":0" },
        { "receipt for another commodity", "\"ItemDefinitionId\":\"" + Item + "\",\"ExpectedBeforeUnits\":0|\"ItemDefinitionId\":\"" + Guid.Empty.ToString().Replace('0', '1') + "\",\"ExpectedBeforeUnits\":0" },
        { "receipt without an account", "\"AccountId\":\"host\"}]|\"AccountId\":\"\"}]" },
        { "receipts out of order", "\"Revision\":6,|\"Revision\":8," },
        { "receipt at another revision", "\"ExpectedRevision\":6}|\"ExpectedRevision\":5}" },
        { "order ID not bound to its revision", BuyId + "|e2b84f07-6c1a-4d93-a5e8-1f70c9d3b624" },
        { "simulated trade reusing a station order ID", Simulated + "|" + SellId },
        // R01 N1a: a receipt's PortKey must be its station's binding at the receipt's revision.
        { "receipt naming another station's port", "\"PortKey\":\"foundry-port\",\"ItemDefinitionId\"|\"PortKey\":\"quarry-port\",\"ItemDefinitionId\"" },
        { "receipt naming an unbound port", "\"PortKey\":\"quarry-port\",\"ItemDefinitionId\"|\"PortKey\":\"quarry-port-2\",\"ItemDefinitionId\"" },
        { "receipt for an unbound station", ",{\"StationId\":\"foundry\",\"PortKey\":\"foundry-port\",\"BoundAtRevision\":5}]|]" },
    };

    [Theory]
    [MemberData(nameof(BadExchanges))]
    public void InvalidExchangeSectionsAreCorrupt(string why, string edit)
    {
        var json = Text(ExchangeLedger());
        var parts = edit.Split('|');
        string edited;
        if (parts.Length == 1)
        {
            // A whole new prefix for the Exchange object.
            var at = json.IndexOf("\"Exchange\":", StringComparison.Ordinal) + "\"Exchange\":".Length;
            var end = json.IndexOf("\"Ports\"", at, StringComparison.Ordinal);
            edited = json[..at] + parts[0] + json[end..];
        }
        else
        {
            Assert.True(json.Contains(parts[0], StringComparison.Ordinal), why);
            var index = json.IndexOf(parts[0], StringComparison.Ordinal);
            edited = json[..index] + parts[1] + json[(index + parts[0].Length)..];
        }
        Assert.NotEqual(json, edited);
        Assert.True(WorldLedgerDecodeStatus.Corrupt == Status(edited), why);
    }

    [Fact]
    public void AReceiptOlderThanItsStationsBindingKeepsTheKeyItWasMadeUnder()
    {
        // R01 N1a: a rebind publishes a new BoundAtRevision; receipts before it name the earlier binding's key, which the
        // ledger no longer holds. Rebinding the foundry at revision 7 leaves its revision-6 receipt valid.
        var ledger = ExchangeLedger();
        var exchange = ledger.Exchange!;
        var rebound = ledger with
        {
            Exchange = exchange with { Ports = [exchange.Ports[0], new("foundry", "foundry-port-2", 7)] }
        };
        Assert.Equal(WorldLedgerDecodeStatus.Valid, WorldLedgerCodec.Decode(WorldLedgerCodec.Encode(rebound)).Status);
        // At or after the binding's revision the receipt must name the current key.
        var forged = rebound with { Exchange = rebound.Exchange! with { Ports = [exchange.Ports[0], new("foundry", "foundry-port-2", 6)] } };
        Assert.Throws<InvalidDataException>(() => WorldLedgerCodec.Validate(forged));
    }

    [Fact]
    public void AStationOrderCannotReuseAFixtureOperationId()
    {
        var ledger = ExchangeLedger();
        var fixture = new FixtureReceipt(new(SellId, "fixture-1", Item, FixtureDirection.Deposit, 1, 1m, 0),
            FixtureOutcome.Applied, 0, 1, 1m, 1);
        Assert.Throws<InvalidDataException>(() => WorldLedgerCodec.Encode(ledger with { FixtureReceipts = [fixture] }));
        var distinct = fixture with { Intent = fixture.Intent with { OperationId = Guid.NewGuid() } };
        Assert.Equal(WorldLedgerDecodeStatus.Valid,
            WorldLedgerCodec.Decode(WorldLedgerCodec.Encode(ledger with { FixtureReceipts = [distinct] })).Status);
    }

    [Fact]
    public void AnUncertainStationReceiptRoundTripsInAQuarantinedLedger()
    {
        var ledger = ExchangeLedger();
        var receipts = ledger.Exchange!.Receipts!;
        var quarantined = ledger with
        {
            Mode = WorldLedgerMode.Quarantined,
            Exchange = ledger.Exchange with { Receipts = [receipts[0], StationExchange.Uncertain(receipts[1])] }
        };
        var bytes = WorldLedgerCodec.Encode(quarantined);
        var decoded = WorldLedgerCodec.Decode(bytes);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, decoded.Status);
        Assert.Equal(FixtureOutcome.Uncertain, decoded.Ledger!.Exchange!.Receipts![1].Outcome);
        Assert.Null(decoded.Ledger.Exchange.Receipts[1].AfterUnits);
        Assert.Equal(bytes, WorldLedgerCodec.Encode(decoded.Ledger));
    }

    // ---- R01 N1e: the optional StationReceipt.Resolution member (ADR-010 amendment 3), no version bump ----------

    [Fact]
    public void FrozenAcknowledgedGoldenRoundTripsByteForByte()
    {
        var golden = Golden("world-ledger-v3-acknowledged.json");
        Assert.Equal(golden, WorldLedgerCodec.Encode(AcknowledgedLedger()));
        var decoded = WorldLedgerCodec.Decode(golden);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, decoded.Status);
        Assert.Equal(golden, WorldLedgerCodec.Encode(decoded.Ledger!));
        Assert.Equal(WorldLedgerMode.Active, decoded.Ledger!.Mode);
        var receipts = decoded.Ledger.Exchange!.Receipts!;
        Assert.Null(receipts[0].Resolution);
        Assert.Equal((FixtureOutcome.Uncertain, (long?)null), (receipts[1].Outcome, receipts[1].AfterUnits));
        Assert.Equal(new StationResolution(8, 0, StationExchange.HostAccountId), receipts[1].Resolution);
        // Still version 3, and the member is the receipt's last, after AccountId; an unresolved receipt has none.
        var text = Encoding.UTF8.GetString(golden);
        Assert.StartsWith("""{"Kind":"industrial-frontier-world","Version":3,""", text);
        Assert.EndsWith("""
                        "Revision":7,"AccountId":"host","Resolution":{"Revision":8,"Tick":0,"AccountId":"host"}}]}}
                        """, text);
        Assert.Equal(1, text.Split("\"Resolution\"").Length - 1);
    }

    [Fact]
    public void EveryFrozenGoldenIsUnchangedByTheOptionalMember()
    {
        // A receipt without a resolution encodes exactly as before N1e, so no frozen golden carries the member and each
        // still decodes and re-encodes byte for byte (the canonical-bytes rule for v1, v2 and v3 alike).
        var visited = 0;
        foreach (var version in new[] { 1, 2, 3 })
        foreach (var name in new[] { "active", "pending", "fixture-receipts", "exchange" })
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Golden", $"world-ledger-v{version}-{name}.json");
            if (version < 3 && name == "exchange") continue; // the Exchange exists only in v3
            var golden = File.ReadAllBytes(path);
            visited++;
            Assert.DoesNotContain("Resolution", Encoding.UTF8.GetString(golden));
            var decoded = WorldLedgerCodec.Decode(golden);
            Assert.Equal(WorldLedgerDecodeStatus.Valid, decoded.Status);
            if (version == WorldLedgerCodec.Version) Assert.Equal(golden, WorldLedgerCodec.Encode(decoded.Ledger!));
        }
        Assert.Equal(10, visited);
        // Clearing the resolution gives exactly the receipt an encoder from before N1e wrote: the member is all that differs.
        var ledger = AcknowledgedLedger();
        var cleared = Text(ledger with
        {
            Exchange = ledger.Exchange! with { Receipts = [.. ledger.Exchange.Receipts!.Select(r => r with { Resolution = null })] }
        });
        Assert.Equal(Text(ledger).Replace(""","Resolution":{"Revision":8,"Tick":0,"AccountId":"host"}""", ""), cleared);
    }

    // A MODEL of the v3 reader from before N1e, not that build itself: the receipt members it knew, frozen from
    // StationExchange.cs at fc7aa3f, read with that codec's strict rules (unmapped members disallowed, constructor
    // parameters required). The current codec keeps the same rules, which the last two asserts below check.
    private sealed record PreN1eStationReceipt(StationOrder Order, FixtureOutcome Outcome, long BeforeUnits, long? AfterUnits,
        decimal Total, long Tick, long Revision, string AccountId);

    private static readonly JsonSerializerOptions PreN1eOptions = new()
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        Converters =
        {
            new System.Text.Json.Serialization.JsonStringEnumConverter<TradeSide>(allowIntegerValues: false),
            new System.Text.Json.Serialization.JsonStringEnumConverter<FixtureOutcome>(allowIntegerValues: false)
        }
    };

    [Fact]
    public void OlderReadersClassifyAResolvedPayloadSafely()
    {
        var golden = Golden("world-ledger-v3-acknowledged.json");
        // 1. Every released reader (v0.1.x, schema v2) checks Kind and then Version > 2 before the body: FutureVersion,
        //    held read-only and saved unchanged ("Please update the mod"), never Corrupt.
        using (var document = JsonDocument.Parse(golden))
        {
            using var members = document.RootElement.EnumerateObject();
            Assert.True(members.MoveNext());
            Assert.Equal(("Kind", WorldLedgerCodec.Kind), (members.Current.Name, members.Current.Value.GetString()));
            Assert.True(members.MoveNext());
            Assert.Equal("Version", members.Current.Name);
            Assert.True(members.Current.Value.TryGetInt32(out var version) && version > 2);
        }
        // 2. An unreleased v3 reader from before N1e reads every receipt WITHOUT a resolution, and refuses (Corrupt) the
        //    one that carries it: its session holds such a world read-only and captures the bytes unchanged.
        var receipts = JsonNode.Parse(golden)!["Exchange"]!["Receipts"]!.AsArray();
        Assert.NotNull(receipts[0].Deserialize<PreN1eStationReceipt>(PreN1eOptions));
        Assert.Throws<JsonException>(() => receipts[1].Deserialize<PreN1eStationReceipt>(PreN1eOptions));
        var withoutResolution = receipts[1]!.DeepClone().AsObject();
        withoutResolution.Remove("Resolution");
        Assert.NotNull(withoutResolution.Deserialize<PreN1eStationReceipt>(PreN1eOptions));
        // The current codec keeps that same strict rule for any member it does not know, inside a receipt or a resolution.
        var text = Encoding.UTF8.GetString(golden);
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(text.Replace("\"Resolution\"", "\"Resolution2\"")));
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(text.Replace("\"Tick\":0,\"AccountId\":\"host\"}}", "\"Tick\":0,\"AccountId\":\"host\",\"Extra\":0}}")));
    }

    public static TheoryData<string, string> BadResolutions() => new()
    {
        { "explicit null", "\"AccountId\":\"host\"},{|\"AccountId\":\"host\",\"Resolution\":null},{" },
        { "on an Applied receipt", "\"AccountId\":\"host\"},{|\"AccountId\":\"host\",\"Resolution\":{\"Revision\":8,\"Tick\":0,\"AccountId\":\"host\"}},{" },
        { "at the receipt's revision", "\"Resolution\":{\"Revision\":8|\"Resolution\":{\"Revision\":7" },
        { "after the ledger", "\"Resolution\":{\"Revision\":8|\"Resolution\":{\"Revision\":9" },
        { "a future tick", "\"Tick\":0,\"AccountId\":\"host\"}}|\"Tick\":1,\"AccountId\":\"host\"}}" },
        { "a negative tick", "\"Tick\":0,\"AccountId\":\"host\"}}|\"Tick\":-1,\"AccountId\":\"host\"}}" },
        { "no account", "\"Tick\":0,\"AccountId\":\"host\"}}|\"Tick\":0,\"AccountId\":\"\"}}" },
        { "a null account", "\"Tick\":0,\"AccountId\":\"host\"}}|\"Tick\":0,\"AccountId\":null}}" },
        { "missing tick", "\"Revision\":8,\"Tick\":0,|\"Revision\":8," },
        { "missing revision", "{\"Revision\":8,\"Tick\":0,|{\"Tick\":0," },
        { "an empty resolution", "{\"Revision\":8,\"Tick\":0,\"AccountId\":\"host\"}|{}" },
        { "a string revision", "\"Resolution\":{\"Revision\":8|\"Resolution\":{\"Revision\":\"8\"" },
        { "non-canonical spacing", "\"Resolution\":{|\"Resolution\": {" },
        { "members out of order", "{\"Revision\":8,\"Tick\":0,|{\"Tick\":0,\"Revision\":8," },
    };

    [Theory]
    [MemberData(nameof(BadResolutions))]
    public void InvalidResolutionsAreCorrupt(string why, string edit)
    {
        var json = Encoding.UTF8.GetString(Golden("world-ledger-v3-acknowledged.json"));
        var parts = edit.Split('|');
        Assert.True(json.Contains(parts[0], StringComparison.Ordinal), why);
        var index = json.IndexOf(parts[0], StringComparison.Ordinal);
        var edited = json[..index] + parts[1] + json[(index + parts[0].Length)..];
        Assert.NotEqual(json, edited);
        Assert.True(WorldLedgerDecodeStatus.Corrupt == Status(edited), why);
    }

    [Fact]
    public void AFullRingOfResolvedUncertainReceiptsWithMaximumKeysEncodesUnderTheCap()
    {
        // The widest N1e case: every one of the 1,024 receipts is an acknowledged Uncertain receipt with 256-character
        // port and account keys, on the largest ledger the codec tests know. Receipts take every other revision so each
        // acknowledgement has a revision of its own after its receipt.
        var key = new string('k', StationExchange.MaxKeyLength);
        const decimal money = 999_999_999_999.99m;
        var largest = WorldLedgerCodecTests.MaxPendingLedger();
        var station = largest.State.Stations[0].Id;
        var receipts = Enumerable.Range(0, StationExchange.MaxReceipts).Select(i =>
        {
            var revision = long.MaxValue - 2 - 2L * StationExchange.MaxReceipts + 2L * i;
            var order = new StationOrder(StationExchange.NewOrderId(revision, ulong.MaxValue - (ulong)i), station, TradeSide.Buy,
                FrontierMarket.MaxUnitsPerTrade, money, key, Item, FrontierMarket.MaxQuantity - FrontierMarket.MaxUnitsPerTrade,
                revision);
            return new StationReceipt(order, FixtureOutcome.Uncertain, order.ExpectedBeforeUnits, null, money, long.MaxValue,
                revision + 1, key, new(revision + 2, long.MaxValue, key));
        }).ToArray();
        var exchange = WorldExchange.Create(Item) with
        {
            Ports = largest.State.Stations.Select((s, i) => new PortBinding(s.Id, $"{i:D2}" + key[2..], long.MaxValue)).ToArray(),
            Receipts = receipts
        };
        var ledger = largest with { Exchange = exchange };
        var bytes = WorldLedgerCodec.Encode(ledger);
        // Measured 3,450,782 bytes (cap 4,194,304).
        output.WriteLine($"Full ring of resolved Uncertain receipts: payload {bytes.Length} of {WorldLedgerCodec.MaxPayloadBytes}.");
        Assert.True(bytes.Length <= WorldLedgerCodec.MaxPayloadBytes);
        var decoded = WorldLedgerCodec.Decode(bytes);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, decoded.Status);
        Assert.Equal(bytes, WorldLedgerCodec.Encode(decoded.Ledger!));
    }

    [Fact]
    public void AFullRingWithMaximumKeysOnTheLargestLedgerEncodesUnderTheCap()
    {
        // The widest station receipt: 40-character station ID, 256-character port and account keys, maximum
        // numbers, on the largest ledger the codec tests know (32 maximum stations, a full simulated journal and
        // a SourcePending recovery journal carrying a second full snapshot).
        var key = new string('k', StationExchange.MaxKeyLength);
        const decimal money = 999_999_999_999.99m;
        var largest = WorldLedgerCodecTests.MaxPendingLedger();
        var station = largest.State.Stations[0].Id;
        var receipts = Enumerable.Range(0, StationExchange.MaxReceipts).Select(i =>
        {
            var revision = long.MaxValue - 1 - StationExchange.MaxReceipts + i;
            var order = new StationOrder(StationExchange.NewOrderId(revision, ulong.MaxValue - (ulong)i), station, TradeSide.Buy,
                FrontierMarket.MaxUnitsPerTrade, money, key, Item, FrontierMarket.MaxQuantity - FrontierMarket.MaxUnitsPerTrade,
                revision);
            return new StationReceipt(order, FixtureOutcome.Applied, order.ExpectedBeforeUnits, FrontierMarket.MaxQuantity,
                money, long.MaxValue, order.ExpectedRevision + 1, key);
        }).ToArray();
        var exchange = WorldExchange.Create(Item) with
        {
            Ports = largest.State.Stations.Select((s, i) => new PortBinding(s.Id, $"{i:D2}" + key[2..], long.MaxValue)).ToArray(),
            Receipts = receipts
        };
        var ledger = largest with { Exchange = exchange };
        var bytes = WorldLedgerCodec.Encode(ledger);
        var section = bytes.Length - WorldLedgerCodec.Encode(largest).Length;
        // Measured 1,035,815 bytes for the section and 3,105,694 for the payload (cap 4,194,304).
        output.WriteLine($"Full 1,024-receipt Exchange section: {section} bytes; payload {bytes.Length} of {WorldLedgerCodec.MaxPayloadBytes}.");
        Assert.True(bytes.Length <= WorldLedgerCodec.MaxPayloadBytes);
        var decoded = WorldLedgerCodec.Decode(bytes);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, decoded.Status);
        Assert.Equal(bytes, WorldLedgerCodec.Encode(decoded.Ledger!));
    }
}
