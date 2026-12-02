using System.Text.Json;
using IndustrialFrontier.Core;
using Xunit;
namespace IndustrialFrontier.Core.Tests;

public sealed class RecoveryLabTests
{
    private sealed class Stop : Exception { }
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "if recovery lab " + Guid.NewGuid().ToString("N"));
        public Fixture(TradeSide side = TradeSide.Buy) => RecoveryLab.Initialize(Root, side);
        public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }
    public static IEnumerable<object[]> Cuts() => Enum.GetValues<TradeSide>().SelectMany(side =>
        Enum.GetValues<RecoveryCut>().Select(cut => new object[] { side, cut }));

    [Theory]
    [MemberData(nameof(Cuts))]
    public void DiskRestartMatrixConservativelyResolvesEveryCut(TradeSide side, RecoveryCut cut)
    {
        using var fixture = new Fixture(side);
        var initial = RecoveryLab.Inspect(fixture.Root);
        Assert.Throws<Stop>(() => RecoveryLab.Run(fixture.Root, point => { if (point == cut) throw new Stop(); }));
        var unknown = cut is RecoveryCut.AfterSourcePending or RecoveryCut.AfterDestinationPending;
        Assert.Equal(unknown ? RecoveryPhase.Quarantined : RecoveryPhase.Committed, RecoveryLab.Run(fixture.Root));
        var after = RecoveryLab.Inspect(fixture.Root);
        if (unknown)
        {
            Assert.Empty(after.Ledger.Receipts);
            Assert.Equal(initial.Ledger.Credits, after.Ledger.Credits);
            Assert.Equal("NoDurableOperationEvidence", after.Journal.Reason);
            Assert.Equal(cut == RecoveryCut.AfterSourcePending ? 0 : 1, after.Inventory.Witnesses.Length);
        }
        else
        {
            var proposal = FrontierMarket.Trade(initial.Ledger, initial.Marker.World, initial.Journal.Intent);
            Assert.Equal(FrontierSaveCodec.Encode(proposal.State), FrontierSaveCodec.Encode(after.Ledger));
            Assert.Single(after.Ledger.Receipts);
            Assert.Equal(2, after.Inventory.Witnesses.Length);
            Assert.Equal(after.Ledger.Cargo, after.Inventory.PlayerUnits);
            Assert.Equal(after.Ledger.Stations.Single(s => s.Id == after.Journal.Intent.StationId).Stock, after.Inventory.StationUnits);
        }
        var bytes = File.ReadAllText(Path.Combine(fixture.Root, "host.json"));
        RecoveryLab.Run(fixture.Root);
        Assert.Equal(bytes, File.ReadAllText(Path.Combine(fixture.Root, "host.json")));
    }

    [Theory]
    [InlineData(LabWriteBoundary.BeforePromote)]
    [InlineData(LabWriteBoundary.AfterPromote)]
    public void LedgerAndCommittedJournalAreReplacedTogether(LabWriteBoundary boundary)
    {
        using var fixture = new Fixture();
        Assert.Throws<Stop>(() => RecoveryLab.Run(fixture.Root, point => { if (point == RecoveryCut.AfterDestinationAck) throw new Stop(); }));
        var state = RecoveryLab.Inspect(fixture.Root);
        var proposal = FrontierRecovery.Commit(state.Journal, state.Ledger);
        using (var disk = new LabDisk(fixture.Root))
            Assert.Throws<Stop>(() => disk.CommitHost(state.Marker, state.Host.Revision, proposal.State, proposal.Journal,
                point => { if (point == boundary) throw new Stop(); }));
        var observed = RecoveryLab.Inspect(fixture.Root);
        Assert.Equal(boundary == LabWriteBoundary.BeforePromote ? RecoveryPhase.CargoTransferred : RecoveryPhase.Committed, observed.Journal.Phase);
        Assert.Equal(boundary == LabWriteBoundary.BeforePromote ? 0 : 1, observed.Ledger.Receipts.Length);
        Assert.Equal(RecoveryPhase.Committed, RecoveryLab.Run(fixture.Root));
        Assert.Single(RecoveryLab.Inspect(fixture.Root).Ledger.Receipts);
    }

    [Fact]
    public void OnlyOneWriterAndNoStaleRevisionCommit()
    {
        using var fixture = new Fixture(); var state = RecoveryLab.Inspect(fixture.Root);
        using var first = new LabDisk(fixture.Root);
        Assert.Throws<IOException>(() => { using var second = new LabDisk(fixture.Root); });
        first.CommitHost(state.Marker, state.Host.Revision, state.Ledger, state.Journal);
        Assert.Throws<InvalidOperationException>(() => first.CommitHost(state.Marker, state.Host.Revision, state.Ledger, state.Journal));
    }

    [Fact]
    public void UnknownOperationDoesNotRetryEvenWhenQuantitiesLookUnchanged()
    {
        using var fixture = new Fixture();
        Assert.Throws<Stop>(() => RecoveryLab.Run(fixture.Root, p => { if (p == RecoveryCut.AfterSourcePending) throw new Stop(); }));
        var before = RecoveryLab.Inspect(fixture.Root);
        Assert.Equal(before.Ledger.Cargo, before.Inventory.PlayerUnits);
        Assert.Equal(RecoveryPhase.Quarantined, RecoveryLab.Run(fixture.Root));
        Assert.Empty(RecoveryLab.Inspect(fixture.Root).Inventory.Witnesses);
    }

    [Fact]
    public void AnAppliedOperationWithoutItsWitnessDoesNotPayOrRepeat()
    {
        using var fixture = new Fixture();
        Assert.Throws<Stop>(() => RecoveryLab.Run(fixture.Root, p => { if (p == RecoveryCut.AfterSourceEffect) throw new Stop(); }));
        var state = RecoveryLab.Inspect(fixture.Root);
        using (var disk = new LabDisk(fixture.Root)) disk.Write("inventory.json", state.Inventory with { Witnesses = [] });
        Assert.Equal(RecoveryPhase.Quarantined, RecoveryLab.Run(fixture.Root));
        var after = RecoveryLab.Inspect(fixture.Root);
        Assert.Equal(state.Inventory.StationUnits, after.Inventory.StationUnits);
        Assert.Empty(after.Ledger.Receipts);
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("epoch")]
    [InlineData("ledger")]
    public void CorruptOrInconsistentCheckpointIsNeverReset(string kind)
    {
        using var fixture = new Fixture(); var state = RecoveryLab.Inspect(fixture.Root);
        var path = Path.Combine(fixture.Root, "host.json");
        var host = kind == "epoch" ? state.Host with { Epoch = Guid.NewGuid() } : kind == "ledger"
            ? state.Host with { Ledger = FrontierSaveCodec.Encode(state.Ledger with { Credits = state.Ledger.Credits + 1 }) } : state.Host;
        var json = JsonSerializer.Serialize(host, LabDisk.Json);
        if (kind == "duplicate") json = json.Replace("\"Version\": 1", "\"Version\": 1, \"Version\": 1", StringComparison.Ordinal);
        File.WriteAllText(path, json);
        Assert.Throws<InvalidDataException>(() => RecoveryLab.Inspect(fixture.Root));
        Assert.Equal(json, File.ReadAllText(path));
    }

    [Fact]
    public void InitializationNeverOverwritesExistingDirectory()
    {
        using var fixture = new Fixture(); var file = Path.Combine(fixture.Root, "host.json"); var before = File.ReadAllText(file);
        Assert.Throws<IOException>(() => RecoveryLab.Initialize(fixture.Root, TradeSide.Sell));
        Assert.Equal(before, File.ReadAllText(file));
    }
}
