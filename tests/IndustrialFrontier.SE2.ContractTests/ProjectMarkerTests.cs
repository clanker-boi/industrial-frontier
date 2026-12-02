using System.Text.Json;
using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

// Original detached fixtures. Host facts are supplied by tests: no real SE2 authority is claimed.
public sealed class ProjectMarkerTests
{
    private static readonly Guid World = new("f8b0c388-e05a-43f2-9be1-b6e342575cb6");
    private static readonly Guid Marker = new("0b1cf77e-4243-424e-a5d1-1ef3e1b4962e");
    private static readonly Guid Session = new("4d1adab5-e931-49f6-b748-82f13c4b64a2");
    private static readonly Guid FirstId = new("d0fb945e-cf55-4963-a8e5-020850e0929e");
    private static ProjectMarkerCheckpoint Fresh() => ProjectMarkerModel.New(World, Marker);
    private static ProjectMarkerHostFacts Host => new(World, Session, 3, true, true, true,
        true, true, true, false, TransferPermission.Allowed);
    private static ProjectMarkerCommand First => new(FirstId, World, Marker, Session, 3, 0, 8);
    private static ProjectMarkerDecision Execute(ProjectMarkerCheckpoint? state = null,
        ProjectMarkerCommand? command = null, ProjectMarkerHostFacts? host = null) =>
        ProjectMarkerModel.Apply(state ?? Fresh(), command ?? First, host ?? Host);

    private static void Denied(ProjectMarkerRefusal reason, ProjectMarkerDecision decision,
        ProjectMarkerCheckpoint original)
    {
        Assert.Equal(reason, decision.Refusal);
        Assert.False(decision.ModelAccepted);
        Assert.False(decision.NativeMutationEnabled);
        Assert.False(decision.CanCommitPhysicalPayment);
        Assert.Null(decision.Receipt);
        Assert.NotNull(decision.Checkpoint);
        Assert.Equal(ProjectMarkerCodec.Encode(original), ProjectMarkerCodec.Encode(decision.Checkpoint!));
    }

    [Fact]
    public void DetachedUpdateAndReplayAfterReloadNeverDoubleApply()
    {
        var before = Fresh();
        var first = Execute(before);
        Assert.True(first.ModelAccepted);
        Assert.False(first.IsReplay);
        Assert.False(first.NativeMutationEnabled);
        Assert.False(first.CanCommitPhysicalPayment);
        Assert.Equal(0, before.Value);
        Assert.Empty(before.Receipts);
        Assert.Equal(8, first.Checkpoint!.Value);
        Assert.Equal(1, first.Checkpoint.Revision);
        Assert.Equal(FirstId, first.Receipt!.CommandId);
        var decoded = ProjectMarkerCodec.Decode(ProjectMarkerCodec.Encode(first.Checkpoint), World, Marker);
        var secondSession = Guid.NewGuid();
        var context = Host with { SessionId = secondSession, Generation = 0 };
        var replayCommand = First with { SessionId = secondSession, Generation = 0 };
        var replay = Execute(decoded, replayCommand, context);
        Assert.True(replay.ModelAccepted);
        Assert.True(replay.IsReplay);
        Assert.Equal(first.Receipt, replay.Receipt);
        Assert.Equal(ProjectMarkerCodec.Encode(decoded), ProjectMarkerCodec.Encode(replay.Checkpoint!));
        var advance = Execute(decoded, new(Guid.NewGuid(), World, Marker, secondSession, 0, 1, 9), context);
        Assert.True(advance.ModelAccepted);
        Assert.Equal(2, advance.Checkpoint!.Revision);
        Assert.Equal(9, advance.Checkpoint.Value);
        Assert.Equal(2, advance.Checkpoint.Receipts.Length);
    }

    [Fact]
    public void AllHostAdmissionFactsFailClosedBeforeAnyModelEffect()
    {
        var state = Fresh();
        Denied(ProjectMarkerRefusal.UnverifiedWorld, Execute(state, host: Host with { WorldBindingVerified = false }), state);
        Denied(ProjectMarkerRefusal.StaleSession, Execute(state, host: Host with { CurrentSession = false }), state);
        Denied(ProjectMarkerRefusal.UnverifiedAuthority, Execute(state, host: Host with { AuthoritativeServer = false }), state);
        Denied(ProjectMarkerRefusal.UnverifiedAuthority, Execute(state, host: Host with { SinglePlayerHost = false }), state);
        Denied(ProjectMarkerRefusal.UnverifiedIdentity, Execute(state, host: Host with { TrustedLocalIdentity = false }), state);
        Denied(ProjectMarkerRefusal.UnverifiedOrdering, Execute(state, host: Host with { WriterAndSaveExclusionVerified = false }), state);
        Denied(ProjectMarkerRefusal.SaveInProgress, Execute(state, host: Host with { SaveInProgress = true }), state);
        Denied(ProjectMarkerRefusal.UnknownAccess, Execute(state, host: Host with { MarkerAccess = TransferPermission.Unknown }), state);
        Denied(ProjectMarkerRefusal.AccessDenied, Execute(state, host: Host with { MarkerAccess = TransferPermission.Denied }), state);
        Denied(ProjectMarkerRefusal.UnknownAccess, Execute(state, host: Host with { MarkerAccess = (TransferPermission)200 }), state);
    }

    [Fact]
    public void WrongWorldMarkerAndSessionCannotReachReplayOrMutation()
    {
        var state = Execute().Checkpoint!;
        Denied(ProjectMarkerRefusal.WorldMismatch, Execute(state, First with { WorldId = Guid.NewGuid() }), state);
        Denied(ProjectMarkerRefusal.WorldMismatch, Execute(state, host: Host with { WorldId = Guid.NewGuid() }), state);
        Denied(ProjectMarkerRefusal.MarkerMismatch, Execute(state, First with { MarkerId = Guid.NewGuid() }), state);
        Denied(ProjectMarkerRefusal.StaleSession, Execute(state, First with { Generation = 2 }), state);
        Denied(ProjectMarkerRefusal.StaleSession, Execute(state, First with { SessionId = Guid.NewGuid() }), state);
        Denied(ProjectMarkerRefusal.StaleSession, Execute(state, host: Host with { Generation = 4 }), state);
    }

    [Fact]
    public void DuplicateIdWithChangedValueOrRevisionIsAConflict()
    {
        var state = Execute().Checkpoint!;
        Denied(ProjectMarkerRefusal.ConflictingCommand, Execute(state, First with { NewValue = 9 }), state);
        Denied(ProjectMarkerRefusal.ConflictingCommand, Execute(state, First with { ExpectedRevision = 1 }), state);
        Denied(ProjectMarkerRefusal.StaleRevision, Execute(state, First with { CommandId = Guid.NewGuid() }), state);
        Assert.Equal(8, state.Value);
    }

    [Fact]
    public void InvalidCommandsAndInvalidStoredSnapshotsAreNotAccepted()
    {
        var state = Fresh();
        foreach (var cmd in new[]
        {
            First with { CommandId = Guid.Empty }, First with { WorldId = Guid.Empty },
            First with { MarkerId = Guid.Empty }, First with { SessionId = Guid.Empty },
            First with { Generation = -1 }, First with { ExpectedRevision = -1 },
            First with { NewValue = -1 }, First with { NewValue = ProjectMarkerModel.MaxValue + 1 }
        })
            Denied(ProjectMarkerRefusal.InvalidCommand, Execute(state, cmd), state);
        Assert.Equal(ProjectMarkerRefusal.InvalidCheckpoint, ProjectMarkerModel.Apply(
            state with { Value = 7 }, First, Host).Refusal);
        Assert.Equal(ProjectMarkerRefusal.InvalidCheckpoint, ProjectMarkerModel.Apply(
            state with { Schema = 99 }, First, Host).Refusal);
        Assert.Equal(ProjectMarkerRefusal.InvalidCheckpoint, ProjectMarkerModel.Apply(null, First, Host).Refusal);
    }

    [Fact]
    public void ExactJournalCapacityRefusesRatherThanForgettingEarlierIds()
    {
        var current = Fresh();
        for (var i = 0; i < ProjectMarkerModel.MaxReceipts; i++)
        {
            var command = new ProjectMarkerCommand(Guid.NewGuid(), World, Marker, Session, 3, i, i + 1);
            var result = Execute(current, command);
            Assert.True(result.ModelAccepted);
            current = result.Checkpoint!;
        }
        Denied(ProjectMarkerRefusal.JournalFull, Execute(current,
            new(Guid.NewGuid(), World, Marker, Session, 3, current.Revision, 99)), current);
        var first = current.Receipts[0];
        var replay = Execute(current, new(first.CommandId, World, Marker, Session, 3,
            first.ExpectedRevision, first.NewValue));
        Assert.True(replay.IsReplay);
        Assert.True(replay.ModelAccepted);
    }

    [Fact]
    public void StrictSaveRoundTripAndCrossWorldOrMarkerLoadRefusal()
    {
        var state = Execute().Checkpoint!;
        var saved = ProjectMarkerCodec.Encode(state);
        var restored = ProjectMarkerCodec.Decode(saved, World, Marker);
        Assert.Equal(saved, ProjectMarkerCodec.Encode(restored));
        Assert.Throws<InvalidDataException>(() => ProjectMarkerCodec.Decode(saved, Guid.NewGuid(), Marker));
        Assert.Throws<InvalidDataException>(() => ProjectMarkerCodec.Decode(saved, World, Guid.NewGuid()));
        Assert.Throws<InvalidDataException>(() => ProjectMarkerCodec.Decode(saved, Guid.Empty, Marker));
        Assert.Throws<InvalidDataException>(() => ProjectMarkerCodec.Decode(saved, World, Guid.Empty));
        Assert.Throws<InvalidDataException>(() => ProjectMarkerCodec.Decode(null, World, Marker));
        Assert.Throws<InvalidDataException>(() => ProjectMarkerCodec.Decode("", World, Marker));
        Assert.Throws<InvalidDataException>(() => ProjectMarkerCodec.Decode(
            new string('x', ProjectMarkerCodec.MaxJsonChars + 1), World, Marker));
    }

    [Fact]
    public void UnknownMissingDuplicateOrWrongTypedFieldsFailInsteadOfDefaulting()
    {
        var saved = ProjectMarkerCodec.Encode(Execute().Checkpoint!);
        var cases = new[]
        {
            saved.Replace("\"Schema\":1", "\"Schema\":2"),
            saved.Replace("\"Schema\":1,", ""),
            saved.Replace("\"Value\":8,", ""),
            saved.Replace("\"WorldId\":", "\"Unknown\":0,\"WorldId\":"),
            saved.Replace("\"Schema\":1,", "\"Schema\":1,\"Schema\":1,"),
            saved.Replace("\"Value\":8,", "\"Value\":\"8\","),
            saved.Replace("\"ResultRevision\":1", "\"ResultRevision\":1,\"ResultRevision\":1"),
            saved.Replace("\"Receipts\":[", "\"Receipts\":null,\"Receipts\":[")
        };
        foreach (var bad in cases)
        {
            Assert.NotEqual(saved, bad);
            Assert.ThrowsAny<Exception>(() => ProjectMarkerCodec.Decode(bad, World, Marker));
        }
        Assert.ThrowsAny<JsonException>(() => ProjectMarkerCodec.Decode("{bad json", World, Marker));
    }

    [Fact]
    public void TamperedReceiptHistoryAndMismatchedFinalValueAreRejected()
    {
        var state = Execute().Checkpoint!;
        Assert.False(ProjectMarkerCodec.IsValid(state with { Value = 7 }));
        Assert.False(ProjectMarkerCodec.IsValid(state with { Revision = 2 }));
        Assert.False(ProjectMarkerCodec.IsValid(state with { Receipts = [] }));
        Assert.False(ProjectMarkerCodec.IsValid(state with { Receipts = [state.Receipts[0] with { ResultRevision = 2 }] }));
        Assert.False(ProjectMarkerCodec.IsValid(state with { Receipts = [state.Receipts[0] with { CommandId = Guid.Empty }] }));
        Assert.False(ProjectMarkerCodec.IsValid(state with { Receipts = [state.Receipts[0] with { WorldId = Guid.NewGuid() }] }));
        Assert.Throws<InvalidDataException>(() => ProjectMarkerCodec.Encode(state with { Value = 7 }));
    }

    [Fact]
    public void LoadedSnapshotIsDetachedAndOlderCopiesAreForksNotDurableWitnesses()
    {
        var first = Execute().Checkpoint!;
        var oldJson = ProjectMarkerCodec.Encode(first);
        var newer = Execute(first, new(Guid.NewGuid(), World, Marker, Session, 3, 1, 33)).Checkpoint!;
        var copiedOld = ProjectMarkerCodec.Decode(oldJson, World, Marker);
        Assert.Equal(8, copiedOld.Value);
        Assert.Equal(33, newer.Value);
        // No monotonic native checkpoint anchor has been verified; an old copy remains a valid fork.
        Assert.Equal(1, copiedOld.Revision);
        copiedOld.Receipts[0] = copiedOld.Receipts[0] with { NewValue = 7 };
        Assert.Equal(8, first.Value);
        Assert.Equal(8, first.Receipts[0].NewValue);
        Assert.False(ProjectMarkerCodec.IsValid(copiedOld));
    }

    [Fact]
    public void NoNativeMutationOrPaymentIsEnabledEvenWithAllHypotheticalFactsTrue()
    {
        var first = Execute();
        Assert.True(first.ModelAccepted);
        Assert.False(first.NativeMutationEnabled);
        Assert.False(first.CanCommitPhysicalPayment);
        var second = Execute(first.Checkpoint);
        Assert.True(second.IsReplay);
        Assert.False(second.NativeMutationEnabled);
        Assert.False(second.CanCommitPhysicalPayment);
    }
}
