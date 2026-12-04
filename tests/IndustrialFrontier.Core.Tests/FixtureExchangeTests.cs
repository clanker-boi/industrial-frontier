using System.Text;
using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.Core.Tests;

public sealed class FixtureExchangeTests
{
    private const string Key = "grid[1052@8309,-10000,-276972]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0";
    private const string Item = "248b2687-a9c6-4806-8c55-d0fe4ba65784";
    private static readonly Guid OpA = new("a0000000-0000-4000-8000-00000000000a");
    private static readonly Guid OpB = new("b0000000-0000-4000-8000-00000000000b");

    private static FixtureIntent Deposit(long units = 5, long before = 1, Guid? id = null) =>
        new(id ?? OpA, Key, Item, FixtureDirection.Deposit, units, 12.50m, before);

    private static FixtureIntent Withdraw(long units = 2, long before = 6, Guid? id = null) =>
        new(id ?? OpB, Key, Item, FixtureDirection.Withdraw, units, 12.50m, before);

    private static string Text(WorldLedger ledger) => Encoding.UTF8.GetString(WorldLedgerCodec.Encode(ledger));
    private static WorldLedgerDecodeStatus Status(string json) => WorldLedgerCodec.Decode(Encoding.UTF8.GetBytes(json)).Status;

    [Fact]
    public void DepositChargesAndWithdrawalPaysExactlyUnitsTimesPrice()
    {
        var state = FrontierState.Fixture();
        var deposit = FixtureExchange.Settle(state, null, Deposit(), 1, 1);
        Assert.True(deposit.Success, deposit.Error);
        Assert.Equal(937.50m, deposit.State.Credits);
        Assert.Equal(new FixtureReceipt(Deposit(), FixtureOutcome.Applied, 1, 6, 62.50m, 1), deposit.Receipt);

        var withdraw = FixtureExchange.Settle(deposit.State, [deposit.Receipt!], Withdraw(), 6, 2);
        Assert.True(withdraw.Success, withdraw.Error);
        Assert.Equal(962.50m, withdraw.State.Credits);
        Assert.Equal(4, withdraw.Receipt!.AfterUnits);
        Assert.Equal(state with { Credits = 962.50m }, withdraw.State);
    }

    [Fact]
    public void SettlementRefusesStaleQuantityInsufficientUnitsCreditsAndReplay()
    {
        var state = FrontierState.Fixture();
        Assert.False(FixtureExchange.Settle(state, null, Deposit(), 2, 1).Success);
        Assert.False(FixtureExchange.Settle(state, null, Withdraw(7, 6), 6, 1).Success);
        Assert.False(FixtureExchange.Settle(state with { Credits = 62.49m }, null, Deposit(), 1, 1).Success);
        Assert.False(FixtureExchange.Settle(state with { Credits = FrontierMarket.MaxCredits }, null, Withdraw(), 6, 1).Success);
        var first = FixtureExchange.Settle(state, null, Deposit(), 1, 1);
        var again = FixtureExchange.Settle(first.State, [first.Receipt!], Deposit(), 1, 2);
        Assert.False(again.Success);
        Assert.Equal(first.State, again.State);
    }

    [Fact]
    public void LookupSeparatesExactReplayFromConflictingReuse()
    {
        var receipt = FixtureExchange.Settle(FrontierState.Fixture(), null, Deposit(), 1, 1).Receipt!;
        Assert.Equal(FixtureReplay.Replay, FixtureExchange.Lookup([receipt], Deposit()).Kind);
        Assert.Equal(FixtureReplay.Replay, FixtureExchange.Lookup([receipt], Deposit() with { UnitPrice = 12.5m }).Kind);
        Assert.Equal(FixtureReplay.Conflict, FixtureExchange.Lookup([receipt], Deposit(4)).Kind);
        Assert.Equal(FixtureReplay.Conflict, FixtureExchange.Lookup([receipt], Deposit() with { ExpectedBeforeUnits = 2 }).Kind);
        Assert.Equal(FixtureReplay.None, FixtureExchange.Lookup([receipt], Withdraw()).Kind);
        Assert.Equal(FixtureReplay.None, FixtureExchange.Lookup(null, Deposit()).Kind);
    }

    [Theory]
    [InlineData(0, 12.50, 0)]
    [InlineData(10_001, 12.50, 0)]
    [InlineData(1, 0, 0)]
    [InlineData(1, 12.505, 0)]
    [InlineData(1, 1_000_000.01, 0)]
    [InlineData(1, 12.50, -1)]
    public void IntentChecksBounds(long units, double price, long before)
    {
        var intent = Deposit(units, before) with { UnitPrice = (decimal)price };
        Assert.NotNull(FixtureExchange.CheckIntent(intent));
    }

    [Fact]
    public void IntentRequiresIdentifiers()
    {
        Assert.Null(FixtureExchange.CheckIntent(Deposit()));
        Assert.NotNull(FixtureExchange.CheckIntent(Deposit() with { OperationId = Guid.Empty }));
        Assert.NotNull(FixtureExchange.CheckIntent(Deposit() with { FixtureKey = "" }));
        Assert.NotNull(FixtureExchange.CheckIntent(Deposit() with { FixtureKey = "a b" }));
        Assert.NotNull(FixtureExchange.CheckIntent(Deposit() with { ItemDefinitionId = "RocketLauncherAmmo" }));
        Assert.NotNull(FixtureExchange.CheckIntent(Deposit() with { ItemDefinitionId = Guid.Empty.ToString("D") }));
        Assert.NotNull(FixtureExchange.CheckIntent(Deposit() with { Direction = (FixtureDirection)7 }));
        Assert.NotNull(FixtureExchange.CheckIntent(null));
    }

    [Fact]
    public void UncertainReceiptDoesNotMoveCreditsAndHasNoAfter()
    {
        var receipt = FixtureExchange.Uncertain(Deposit(), 1, 1);
        Assert.Equal(FixtureOutcome.Uncertain, receipt.Outcome);
        Assert.Null(receipt.AfterUnits);
        FixtureExchange.Validate([receipt], 1);
    }

    [Fact]
    public void LedgerWithoutReceiptsEncodesExactlyAsBefore()
    {
        var text = Text(WorldLedger.Create(0, FrontierState.Fixture()));
        Assert.DoesNotContain("FixtureReceipts", text);
        Assert.EndsWith("\"Pending\":null,\"Mode\":\"Active\"}", text);
    }

    [Fact]
    public void ReceiptsRoundTripByteExactInTheSamePayload()
    {
        var first = FixtureExchange.Settle(FrontierState.Fixture(), null, Deposit(), 1, 1);
        var second = FixtureExchange.Settle(first.State, [first.Receipt!], Withdraw(), 6, 2);
        var ledger = WorldLedger.Create(2, second.State, fixtureReceipts: [first.Receipt!, second.Receipt!]);
        var bytes = WorldLedgerCodec.Encode(ledger);
        var decoded = WorldLedgerCodec.Decode(bytes);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, decoded.Status);
        Assert.Equal(bytes, WorldLedgerCodec.Encode(decoded.Ledger!));
        Assert.Equal([first.Receipt!, second.Receipt!], decoded.Ledger!.FixtureReceipts!);
        var text = Encoding.UTF8.GetString(bytes);
        Assert.Contains("\"Direction\":\"Deposit\"", text);
        Assert.Contains("\"Outcome\":\"Applied\"", text);
        Assert.Contains("\"Pending\":null,\"Mode\":\"Active\",\"FixtureReceipts\":[{", text);
    }

    [Fact]
    public void InvalidJournalsAreCorrupt()
    {
        var first = FixtureExchange.Settle(FrontierState.Fixture(), null, Deposit(), 1, 1);
        var valid = Text(WorldLedger.Create(1, first.State, fixtureReceipts: [first.Receipt!]));
        Assert.Equal(WorldLedgerDecodeStatus.Valid, Status(valid));
        string Mutate(string from, string to)
        {
            var changed = valid.Replace(from, to, StringComparison.Ordinal);
            Assert.NotEqual(valid, changed);
            return changed;
        }
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(Mutate("\"FixtureReceipts\":[{", "\"FixtureReceipts\":[],\"X\":[{")));
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(Mutate("\"AfterUnits\":6", "\"AfterUnits\":7")));
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(Mutate("\"Total\":62.50", "\"Total\":62.51")));
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(Mutate("\"BeforeUnits\":1", "\"BeforeUnits\":2")));
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(Mutate("\"Outcome\":\"Applied\"", "\"Outcome\":\"Uncertain\"")));
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(Mutate("\"Direction\":\"Deposit\"", "\"Direction\":0")));
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(Mutate("\"Revision\":1,\"State\"", "\"Revision\":0,\"State\"")));
        var empty = valid[..valid.IndexOf(",\"FixtureReceipts\"", StringComparison.Ordinal)] + ",\"FixtureReceipts\":[]}";
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, Status(empty));
    }

    [Fact]
    public void JournalRejectsDuplicatesAndNonIncreasingRevisions()
    {
        var a = FixtureExchange.Settle(FrontierState.Fixture(), null, Deposit(), 1, 1).Receipt!;
        var b = new FixtureReceipt(Withdraw(), FixtureOutcome.Applied, 6, 4, 25m, 2);
        FixtureExchange.Validate([a, b], 2);
        Assert.Throws<InvalidDataException>(() => FixtureExchange.Validate([a, a with { Revision = 2 }], 2));
        Assert.Throws<InvalidDataException>(() => FixtureExchange.Validate([b, a], 2));
        Assert.Throws<InvalidDataException>(() => FixtureExchange.Validate([a, b], 1));
        Assert.Throws<InvalidDataException>(() => FixtureExchange.Validate([], 1));
        Assert.Throws<InvalidDataException>(() => FixtureExchange.Validate([a with { AfterUnits = null }], 1));
        Assert.Throws<InvalidDataException>(() => WorldLedger.Create(0, FrontierState.Fixture(), fixtureReceipts: [a]));
    }

    [Fact]
    public void JournalCapacityRefusesInsteadOfDroppingReplayProtection()
    {
        var receipts = Enumerable.Range(1, FixtureExchange.MaxReceipts).Select(i => new FixtureReceipt(
            Deposit(1, 1, new Guid($"{i:x8}-0000-4000-8000-000000000000")), FixtureOutcome.Applied, 1, 2, 12.50m, i)).ToArray();
        FixtureExchange.Validate(receipts, FixtureExchange.MaxReceipts);
        var full = FixtureExchange.Settle(FrontierState.Fixture(), receipts, Withdraw(1, 1, OpB), 1, FixtureExchange.MaxReceipts + 1);
        Assert.False(full.Success);
        Assert.Contains("full", full.Error);
    }
}
