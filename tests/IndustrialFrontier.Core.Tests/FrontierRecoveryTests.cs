using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.Core.Tests;

public sealed class FrontierRecoveryTests
{
    private static readonly Guid Epoch = new("2902fcf0-7229-4dc4-bdb0-d678a8ac8c9a");
    private static readonly Guid Command = new("96e261c9-cd99-4d42-9936-d5cf6761d950");
    private static readonly RecoveryBinding Binding = new(Epoch, "iron-unit", "player-hold", "station-hold", 1, 7);

    private static RecoveryJournal Prepared(TradeSide side = TradeSide.Buy)
    {
        var state = FrontierState.Fixture() with { Cargo = side == TradeSide.Sell ? 20 : 0 };
        return FrontierRecovery.Prepare(state, state.WorldId, new(Command, state.Location, side, 10), Binding);
    }

    private static RecoveryJournal Reload(RecoveryJournal journal) =>
        RecoverySaveCodec.Decode(RecoverySaveCodec.Encode(journal), journal.Before.WorldId, Epoch);

    // Original fake port. Its durable operation records and revision-CAS semantics are explicit
    // MODEL ASSUMPTIONS, not an assertion that SE2 exposes them. No native types or methods.
    private sealed class FakeInventoryPort
    {
        public Dictionary<string, (long Units, long Version)> Cells { get; } = new(StringComparer.Ordinal);
        private readonly Dictionary<(Guid, InventoryLeg), InventoryEvidence> witnesses = [];
        public bool KeepWitnesses { get; set; } = true;
        public int AppliedCount { get; private set; }

        public FakeInventoryPort(RecoveryJournal journal)
        {
            Cells[Binding.PlayerInventoryId] = (journal.Before.Cargo, Binding.PlayerInventoryVersion);
            Cells[Binding.StationInventoryId] = (journal.Before.Stations.Single(s => s.Id == journal.Intent.StationId).Stock,
                Binding.StationInventoryVersion);
        }

        public InventoryEvidence Apply(InventoryEffect effect)
        {
            var id = (effect.CommandId, effect.Leg);
            if (witnesses.TryGetValue(id, out var previous))
            {
                if (previous.Effect != effect) throw new InvalidOperationException("Conflicting operation identity.");
                return previous;
            }
            var before = Cells[effect.InventoryId];
            if (before.Units != effect.ExpectedUnits || before.Version != effect.ExpectedVersion)
                return new(effect, InventoryOutcome.RejectedUnchanged, before.Units, before.Version);
            var after = (Units: checked(before.Units + effect.Delta), Version: checked(before.Version + 1));
            if (after.Units < 0) throw new InvalidOperationException("Fake inventory underflow.");
            Cells[effect.InventoryId] = after;
            AppliedCount++;
            var proof = new InventoryEvidence(effect, InventoryOutcome.Applied, after.Units, after.Version);
            if (KeepWitnesses) witnesses[id] = proof;
            return proof;
        }

        public InventoryEvidence? Find(InventoryEffect effect) =>
            witnesses.TryGetValue((effect.CommandId, effect.Leg), out var proof) ? proof : null;
    }

    private static RecoveryJournal ApplyNext(RecoveryJournal journal, FakeInventoryPort port)
    {
        journal = Reload(FrontierRecovery.BeginNext(journal)); // Write-ahead checkpoint in fake store.
        return Reload(FrontierRecovery.Acknowledge(journal, port.Apply(FrontierRecovery.GetPendingEffect(journal))));
    }

    public static IEnumerable<object[]> CrashCases()
    {
        foreach (var side in new[] { TradeSide.Buy, TradeSide.Sell })
            for (var boundary = 0; boundary < 8; boundary++) yield return [side, boundary];
    }

    [Theory]
    [MemberData(nameof(CrashCases))]
    public void RestartAtEveryProtocolBoundaryNeverRepeatsAnInventoryDelta(TradeSide side, int boundary)
    {
        var journal = Prepared(side);
        var original = journal.Before;
        var ledger = original;
        var port = new FakeInventoryPort(journal);
        if (boundary >= 1) journal = FrontierRecovery.BeginNext(journal);
        InventoryEvidence? source = null;
        if (boundary >= 2) source = port.Apply(FrontierRecovery.GetPendingEffect(journal));
        if (boundary >= 3) journal = FrontierRecovery.Acknowledge(journal, source!);
        if (boundary >= 4) journal = FrontierRecovery.BeginNext(journal);
        InventoryEvidence? destination = null;
        if (boundary >= 5) destination = port.Apply(FrontierRecovery.GetPendingEffect(journal));
        if (boundary >= 6) journal = FrontierRecovery.Acknowledge(journal, destination!);
        if (boundary >= 7)
        {
            var committed = FrontierRecovery.Commit(journal, ledger);
            Assert.Null(committed.Error);
            (journal, ledger) = (committed.Journal, committed.State); // One fake atomic record.
        }
        journal = Reload(journal);
        ledger = FrontierSaveCodec.Decode(FrontierSaveCodec.Encode(ledger), original.WorldId);
        var proof = journal.Phase is RecoveryPhase.SourcePending or RecoveryPhase.DestinationPending
            ? port.Find(FrontierRecovery.GetPendingEffect(journal)) : null;
        journal = FrontierRecovery.Recover(journal, original.WorldId, Epoch, proof);
        if (boundary is 1 or 4)
        {
            // Write-ahead record alone cannot prove the native operation was never invoked.
            Assert.Equal(RecoveryPhase.Quarantined, journal.Phase);
            Assert.Empty(ledger.Receipts);
            Assert.Equal(original.Credits, ledger.Credits);
            Assert.Equal(boundary == 1 ? 0 : 1, port.AppliedCount);
            return;
        }
        if (journal.Phase == RecoveryPhase.Prepared) journal = ApplyNext(journal, port);
        if (journal.Phase == RecoveryPhase.SourceDebited) journal = ApplyNext(journal, port);
        var result = FrontierRecovery.Commit(journal, ledger);
        Assert.Null(result.Error);
        Assert.Equal(RecoveryPhase.Committed, result.Journal.Phase);
        Assert.Equal(2, port.AppliedCount);
        Assert.Single(result.State.Receipts);
        Assert.Equal(result.State.Cargo, port.Cells[Binding.PlayerInventoryId].Units);
        Assert.Equal(result.State.Stations[0].Stock, port.Cells[Binding.StationInventoryId].Units);
        Assert.Equal(original.Cargo + original.Stations[0].Stock,
            port.Cells[Binding.PlayerInventoryId].Units + port.Cells[Binding.StationInventoryId].Units);
        Assert.Equal(original.Credits + original.Stations.Sum(s => s.Credits),
            result.State.Credits + result.State.Stations.Sum(s => s.Credits));
        var expected = FrontierMarket.Trade(original, original.WorldId, journal.Intent);
        Assert.Equal(FrontierSaveCodec.Encode(expected.State), FrontierSaveCodec.Encode(result.State));
        var replay = FrontierRecovery.Commit(Reload(result.Journal), result.State);
        Assert.Null(replay.Error);
        Assert.Same(result.State, replay.State);
        Assert.Equal(2, port.AppliedCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MatchingQuantitiesWithoutDurableEvidenceAreNotProof(bool afterDebit)
    {
        var journal = Prepared();
        var port = new FakeInventoryPort(journal) { KeepWitnesses = false };
        if (afterDebit) journal = ApplyNext(journal, port);
        journal = Reload(FrontierRecovery.BeginNext(journal));
        port.Apply(FrontierRecovery.GetPendingEffect(journal));
        var unknown = FrontierRecovery.Recover(journal, journal.Before.WorldId, Epoch);
        Assert.Equal(RecoveryPhase.Quarantined, unknown.Phase);
        Assert.Equal("NoDurableOperationEvidence", unknown.Reason);
        Assert.Throws<InvalidOperationException>(() => FrontierRecovery.BeginNext(unknown));
        var denied = FrontierRecovery.Commit(unknown, journal.Before);
        Assert.NotNull(denied.Error);
        Assert.Empty(denied.State.Receipts);
        Assert.Same(unknown, FrontierRecovery.Recover(unknown, journal.Before.WorldId, Epoch));
    }

    [Fact]
    public void SourceRejectionCancelsButDestinationRejectionDoesNotInventCompensation()
    {
        var source = FrontierRecovery.BeginNext(Prepared());
        var effect = FrontierRecovery.GetPendingEffect(source);
        var cancelled = FrontierRecovery.Acknowledge(source,
            new(effect, InventoryOutcome.RejectedUnchanged, effect.ExpectedUnits, effect.ExpectedVersion));
        Assert.Equal(RecoveryPhase.Cancelled, Reload(cancelled).Phase);
        var journal = Prepared();
        var port = new FakeInventoryPort(journal);
        journal = FrontierRecovery.BeginNext(ApplyNext(journal, port));
        effect = FrontierRecovery.GetPendingEffect(journal);
        var blocked = FrontierRecovery.Acknowledge(journal,
            new(effect, InventoryOutcome.RejectedUnchanged, effect.ExpectedUnits, effect.ExpectedVersion));
        Assert.Equal(RecoveryPhase.Quarantined, blocked.Phase);
        Assert.Equal("DestinationRejectedAfterDebit", blocked.Reason);
        Assert.Equal(1, port.AppliedCount);
        Assert.NotNull(FrontierRecovery.Commit(blocked, journal.Before).Error);
    }

    [Theory]
    [InlineData("world")]
    [InlineData("epoch")]
    [InlineData("command")]
    [InlineData("inventory")]
    [InlineData("commodity")]
    [InlineData("delta")]
    [InlineData("version")]
    [InlineData("leg")]
    public void EvidenceIsBoundToTheCompleteOperation(string field)
    {
        var journal = FrontierRecovery.BeginNext(Prepared());
        var effect = FrontierRecovery.GetPendingEffect(journal);
        var changed = field switch
        {
            "world" => effect with { WorldId = Guid.NewGuid() },
            "epoch" => effect with { SaveEpoch = Guid.NewGuid() },
            "command" => effect with { CommandId = Guid.NewGuid() },
            "inventory" => effect with { InventoryId = "other" },
            "commodity" => effect with { CommodityId = "other" },
            "delta" => effect with { Delta = effect.Delta - 1 },
            "version" => effect with { ExpectedVersion = effect.ExpectedVersion + 1 },
            _ => effect with { Leg = InventoryLeg.DestinationCredit }
        };
        var evidence = new InventoryEvidence(changed, InventoryOutcome.Applied,
            effect.ExpectedUnits + effect.Delta, effect.ExpectedVersion + 1);
        Assert.Equal("MismatchedOperationEvidence", FrontierRecovery.Acknowledge(journal, evidence).Reason);
    }

    [Theory]
    [InlineData(InventoryOutcome.Applied, 1, 0)]
    [InlineData(InventoryOutcome.Applied, 0, 1)]
    [InlineData(InventoryOutcome.RejectedUnchanged, 1, 0)]
    [InlineData(InventoryOutcome.Unknown, 0, 0)]
    public void ContradictoryOrUnknownOutcomesQuarantine(InventoryOutcome outcome, long unitsOffset, long versionOffset)
    {
        var journal = FrontierRecovery.BeginNext(Prepared());
        var effect = FrontierRecovery.GetPendingEffect(journal);
        var applied = outcome == InventoryOutcome.Applied;
        var evidence = new InventoryEvidence(effect, outcome,
            effect.ExpectedUnits + (applied ? effect.Delta : 0) + unitsOffset,
            effect.ExpectedVersion + (applied ? 1 : 0) + versionOffset);
        Assert.Equal(RecoveryPhase.Quarantined, FrontierRecovery.Acknowledge(journal, evidence).Phase);
    }

    [Fact]
    public void ConcurrentLedgerChangesPreventPaymentAndInputIsNotMutated()
    {
        var journal = Prepared();
        var before = FrontierSaveCodec.Encode(journal.Before);
        var port = new FakeInventoryPort(journal);
        journal = ApplyNext(ApplyNext(journal, port), port);
        var advanced = FrontierMarket.Advance(journal.Before, 1).State;
        var result = FrontierRecovery.Commit(journal, advanced);
        Assert.NotNull(result.Error);
        Assert.Equal("LedgerChangedWhileReserved", result.Journal.Reason);
        Assert.Same(advanced, result.State);
        Assert.Empty(result.State.Receipts);
        Assert.Equal(before, FrontierSaveCodec.Encode(journal.Before));
    }

    [Fact]
    public void InventoryRevisionConflictDoesNotAdvanceOrPay()
    {
        var journal = FrontierRecovery.BeginNext(Prepared());
        var port = new FakeInventoryPort(journal);
        var effect = FrontierRecovery.GetPendingEffect(journal);
        port.Cells[effect.InventoryId] = (effect.ExpectedUnits, effect.ExpectedVersion + 2);
        var blocked = FrontierRecovery.Acknowledge(journal, port.Apply(effect));
        Assert.Equal(RecoveryPhase.Quarantined, blocked.Phase);
        Assert.Equal(0, port.AppliedCount);
    }

    [Fact]
    public void CommittedJournalWithRolledBackLedgerDoesNotReplayPayment()
    {
        var journal = Prepared();
        var port = new FakeInventoryPort(journal);
        var result = FrontierRecovery.Commit(ApplyNext(ApplyNext(journal, port), port), journal.Before);
        var rolledBack = FrontierRecovery.Commit(Reload(result.Journal), journal.Before);
        Assert.NotNull(rolledBack.Error);
        Assert.Equal("CommittedReceiptMissingOrChanged", rolledBack.Journal.Reason);
        Assert.Empty(rolledBack.State.Receipts);
        Assert.Equal(2, port.AppliedCount);
    }

    [Fact]
    public void WrongWorldCheckpointAndPrematureCommitAreRejected()
    {
        var journal = Prepared();
        Assert.Throws<InvalidOperationException>(() => FrontierRecovery.Recover(journal, Guid.NewGuid(), Epoch));
        Assert.Throws<InvalidOperationException>(() => FrontierRecovery.Recover(journal, journal.Before.WorldId, Guid.NewGuid()));
        Assert.NotNull(FrontierRecovery.Commit(journal, journal.Before).Error);
        Assert.Throws<InvalidOperationException>(() => FrontierRecovery.GetPendingEffect(journal));
    }

    [Fact]
    public void SerializationRejectsMissingUnknownDuplicateInvalidAndCrossWorldData()
    {
        var journal = Prepared();
        var json = RecoverySaveCodec.Encode(journal);
        Assert.Equal(json, RecoverySaveCodec.Encode(Reload(journal)));
        string[] bad =
        [
            json.Replace("\"Version\":1", "\"Version\":999", StringComparison.Ordinal),
            json.Replace("\"Version\":1", "\"Version\":1,\"Version\":1", StringComparison.Ordinal),
            json.Insert(1, "\"unexpected\":true,"),
            json.Replace("\"Phase\":\"Prepared\"", "\"Phase\":\"Committed\"", StringComparison.Ordinal),
            json.Replace("\"Phase\":\"Prepared\"", "\"Phase\":0", StringComparison.Ordinal),
            "{\"Kind\":\"industrial-frontier-recovery-model\",\"Version\":1,\"Journal\":{}}"
        ];
        foreach (var document in bad)
            Assert.Throws<InvalidDataException>(() => RecoverySaveCodec.Decode(document, journal.Before.WorldId, Epoch));
        Assert.Throws<InvalidDataException>(() => RecoverySaveCodec.Decode(json, Guid.NewGuid(), Epoch));
        Assert.Throws<InvalidDataException>(() => RecoverySaveCodec.Decode(json, journal.Before.WorldId, Guid.NewGuid()));
    }

    [Fact]
    public void DuplicateCommandAndInvalidBindingCannotPrepareAnotherTransfer()
    {
        var journal = Prepared();
        var traded = FrontierMarket.Trade(journal.Before, journal.Before.WorldId, journal.Intent).State;
        Assert.Throws<InvalidOperationException>(() => FrontierRecovery.Prepare(traded, traded.WorldId, journal.Intent, Binding));
        Assert.Throws<InvalidDataException>(() => FrontierRecovery.Prepare(journal.Before, journal.Before.WorldId,
            journal.Intent, Binding with { StationInventoryId = Binding.PlayerInventoryId }));
        Assert.Throws<InvalidDataException>(() => FrontierRecovery.Prepare(journal.Before, journal.Before.WorldId,
            journal.Intent, Binding with { PlayerInventoryVersion = long.MaxValue }));
    }
}
