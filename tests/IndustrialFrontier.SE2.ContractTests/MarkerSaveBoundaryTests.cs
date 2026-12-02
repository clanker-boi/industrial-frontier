using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

// The original ports are test-owned fakes. They are not Keen save container or task doubles,
// and a passing test cannot prove native registration, save atomicity or write authority.
public sealed class MarkerSaveBoundaryTests
{
    private static readonly Guid World = new("d7253430-8ad6-4cd7-8b42-aa9e9a259a11");
    private static readonly Guid Marker = new("b64b095c-37a8-4355-8395-8c9a9e87f001");
    private static readonly Guid Session = new("6f161285-f4bc-43cb-9e1a-c5fbe6cb7395");
    private static readonly Guid Entity = new("bfe1cc36-1360-4b4a-8cbb-6e3f8edb451a");

    private static MarkerSaveCaptureContext SaveFacts => new(World, Marker, Session, 2,
        true, true, true, true, true);
    private static MarkerNativeRestoreFacts LoadFacts => new(Entity, 2, World, Marker,
        true, true, true, true, true);

    private static ProjectMarkerCheckpoint Updated()
    {
        var initial = ProjectMarkerModel.New(World, Marker);
        var command = new ProjectMarkerCommand(
            new("c66e302b-32fc-4703-93ed-3fbd34450a8d"), World, Marker, Session, 2, 0, 42);
        var host = new ProjectMarkerHostFacts(World, Session, 2, true, true,
            true, true, true, true, false, TransferPermission.Allowed);
        var result = ProjectMarkerModel.Apply(initial, command, host);
        Assert.True(result.ModelAccepted);
        return result.Checkpoint!;
    }

    private sealed class Port : IMarkerSaveContainerPort
    {
        public string? Stored;
        public TaskCompletionSource<bool>? WriteGate;
        public TaskCompletionSource<string?>? ReadGate;
        public Exception? WriteError;
        public Exception? ReadError;
        public int WriteCalls;
        public int ReadCalls;
        public string? WrittenFileName;
        public string? ReadFileName;
        public async Task WriteAsync(string fileName, string json, CancellationToken cancellationToken)
        {
            WriteCalls++;
            WrittenFileName = fileName;
            if (WriteGate is not null)
                await WriteGate.Task.WaitAsync(cancellationToken);
            if (WriteError is not null) throw WriteError;
            Stored = json;
        }

        public async Task<string?> ReadAsync(string fileName, CancellationToken cancellationToken)
        {
            ReadCalls++;
            ReadFileName = fileName;
            if (ReadGate is not null)
                return await ReadGate.Task.WaitAsync(cancellationToken);
            if (ReadError is not null) throw ReadError;
            return Stored;
        }
    }

    [Fact]
    public void SaveMustBeInNativeCaptureWithExternallyEstablishedWorldAndExclusion()
    {
        var state = Updated();
        var cases = new (MarkerSaveCaptureContext?, MarkerSaveRefusal)[]
        {
            (null, MarkerSaveRefusal.MissingContext),
            (SaveFacts with { TrustedWorldBinding = false }, MarkerSaveRefusal.UnverifiedWorld),
            (SaveFacts with { WorldId = Guid.Empty }, MarkerSaveRefusal.UnverifiedWorld),
            (SaveFacts with { WorldId = Guid.NewGuid() }, MarkerSaveRefusal.WrongBinding),
            (SaveFacts with { MarkerId = Guid.NewGuid() }, MarkerSaveRefusal.WrongBinding),
            (SaveFacts with { SessionId = Guid.Empty }, MarkerSaveRefusal.StaleSession),
            (SaveFacts with { Generation = -1 }, MarkerSaveRefusal.StaleSession),
            (SaveFacts with { CurrentGameServer = false }, MarkerSaveRefusal.UnsupportedHost),
            (SaveFacts with { LocalSinglePlayer = false }, MarkerSaveRefusal.UnsupportedHost),
            (SaveFacts with { InsideNativeCapture = false }, MarkerSaveRefusal.NotInNativeCapture),
            (SaveFacts with { ExcludesConcurrentWriters = false }, MarkerSaveRefusal.UnverifiedWriterExclusion)
        };
        foreach (var (facts, refusal) in cases)
        {
            var result = MarkerSaveBoundary.CaptureBeforeAwait(state, facts);
            Assert.Equal(refusal, result.Refusal);
            Assert.False(result.ReadyForFileWrite);
            Assert.Null(result.Json);
            Assert.False(result.NativeCommitVerified);
            Assert.False(result.CanCommitPayment);
        }

        Assert.Equal(MarkerSaveRefusal.MissingState,
            MarkerSaveBoundary.CaptureBeforeAwait(null, SaveFacts).Refusal);
        Assert.Equal(MarkerSaveRefusal.InvalidState,
            MarkerSaveBoundary.CaptureBeforeAwait(state with { Value = 101 }, SaveFacts).Refusal);
    }

    [Fact]
    public async Task SavePayloadIsFrozenBeforeFirstAwaitAndWriteIsNotNativeCommit()
    {
        var state = Updated();
        var frozen = MarkerSaveBoundary.CaptureBeforeAwait(state, SaveFacts);
        Assert.True(frozen.ReadyForFileWrite);
        Assert.Equal(1, frozen.Revision);
        var port = new Port
        {
            WriteGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var pending = MarkerSaveBoundary.WriteCapturedAsync(frozen, port);
        Assert.False(pending.IsCompleted);
        // Demonstrate the original receipt array may be mutated later, without changing
        // the bytes selected by the save listener's synchronous prefix.
        state.Receipts[0] = state.Receipts[0] with { NewValue = 99 };
        Assert.False(ProjectMarkerCodec.IsValid(state));
        port.WriteGate.SetResult(true);
        var result = await pending;
        Assert.Equal(MarkerSaveRefusal.None, result.Refusal);
        Assert.True(result.FileWriteReturned);
        Assert.False(result.NativeCommitVerified);
        Assert.False(result.CanCommitPayment);
        Assert.Equal(MarkerSaveBoundary.ContainerFileName, port.WrittenFileName);
        var decoded = ProjectMarkerCodec.Decode(port.Stored, World, Marker);
        Assert.Equal(42, decoded.Value);
        Assert.Equal(42, decoded.Receipts[0].NewValue);
    }

    [Fact]
    public async Task InvalidOrForgedCaptureNeverReachesContainerPort()
    {
        var port = new Port();
        var good = MarkerSaveBoundary.CaptureBeforeAwait(Updated(), SaveFacts);
        var candidates = new MarkerSaveCapture?[]
        {
            null,
            MarkerSaveBoundary.CaptureBeforeAwait(Updated(), SaveFacts with { TrustedWorldBinding = false }),
            good with { Json = "" },
            good with { Json = "{not json" },
            good with { Json = good.Json!.Replace("\"Value\":42", "\"Value\":43") },
            good with { WorldId = Guid.NewGuid() },
            good with { Revision = -1 },
            good with { SessionId = Guid.Empty }
        };
        foreach (var candidate in candidates)
        {
            var result = await MarkerSaveBoundary.WriteCapturedAsync(candidate, port);
            Assert.Equal(MarkerSaveRefusal.InvalidCapture, result.Refusal);
            Assert.False(result.FileWriteReturned);
        }
        Assert.Equal(0, port.WriteCalls);
    }

    [Fact]
    public async Task AsynchronousWriteExceptionIsContainedAndNeverPromotedToSuccess()
    {
        var captured = MarkerSaveBoundary.CaptureBeforeAwait(Updated(), SaveFacts);
        var port = new Port { WriteError = new IOException("synthetic failure") };
        var result = await MarkerSaveBoundary.WriteCapturedAsync(captured, port);
        Assert.Equal(MarkerSaveRefusal.FileWriteFailed, result.Refusal);
        Assert.Equal(nameof(IOException), result.FailureType);
        Assert.False(result.NativeCommitVerified);
        Assert.False(result.CanCommitPayment);
        Assert.Equal(1, port.WriteCalls);
    }

    [Fact]
    public async Task CompleteNativeContainerFileCanBeStagedButNeverAutoInstalled()
    {
        var captured = MarkerSaveBoundary.CaptureBeforeAwait(Updated(), SaveFacts);
        var port = new Port();
        Assert.True((await MarkerSaveBoundary.WriteCapturedAsync(captured, port)).FileWriteReturned);
        var stage = new MarkerLoadStager();
        var ticket = stage.Begin(Entity, 2);
        Assert.Equal(MarkerReadStageStatus.Staged, await stage.ReadIntoStageAsync(ticket, port));
        Assert.Equal(MarkerSaveBoundary.ContainerFileName, port.ReadFileName);
        var proposal = stage.Inspect(ticket, LoadFacts);
        Assert.True(proposal.HasValidatedProposal);
        Assert.Equal(42, proposal.ProposedCheckpoint!.Value);
        Assert.False(proposal.CanInstallInNativeSession);
        Assert.False(proposal.CanCommitPayment);
    }

    [Fact]
    public void RestoreIsBlockedUntilVerifiedPostRestoreBarrierAndCorrectEntity()
    {
        var stage = new MarkerLoadStager();
        var ticket = stage.Begin(Entity, 2);
        Assert.Equal(MarkerReadStageStatus.Staged,
            stage.Complete(ticket, ProjectMarkerCodec.Encode(Updated())));
        var cases = new (MarkerNativeRestoreFacts?, MarkerSaveRefusal)[]
        {
            (null, MarkerSaveRefusal.StaleLoad),
            (LoadFacts with { CoreEntityInstance = Guid.NewGuid() }, MarkerSaveRefusal.StaleLoad),
            (LoadFacts with { Generation = 3 }, MarkerSaveRefusal.StaleLoad),
            (LoadFacts with { CurrentGameServer = false }, MarkerSaveRefusal.UnsupportedHost),
            (LoadFacts with { LocalSinglePlayer = false }, MarkerSaveRefusal.UnsupportedHost),
            (LoadFacts with { WorldId = Guid.Empty }, MarkerSaveRefusal.UnverifiedWorld),
            (LoadFacts with { TrustedWorldBinding = false }, MarkerSaveRefusal.UnverifiedWorld),
            (LoadFacts with { NativeRestoreCompleted = false }, MarkerSaveRefusal.RestoreNotReady),
            (LoadFacts with { WriterAndRestoreOrderingVerified = false }, MarkerSaveRefusal.UnverifiedRestoreOrdering),
            (LoadFacts with { WorldId = Guid.NewGuid() }, MarkerSaveRefusal.InvalidFile),
            (LoadFacts with { MarkerId = Guid.NewGuid() }, MarkerSaveRefusal.InvalidFile)
        };
        foreach (var (context, expected) in cases)
        {
            var result = stage.Inspect(ticket, context);
            Assert.Equal(expected, result.Refusal);
            Assert.Null(result.ProposedCheckpoint);
            Assert.False(result.CanInstallInNativeSession);
        }
    }

    [Fact]
    public async Task LateReadFromOldWorldIsIgnoredWhenNewLoadHasStarted()
    {
        var stage = new MarkerLoadStager();
        var oldTicket = stage.Begin(Entity, 1);
        var port = new Port
        {
            ReadGate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var oldRead = stage.ReadIntoStageAsync(oldTicket, port);
        Assert.False(oldRead.IsCompleted);
        var nextTicket = stage.Begin(Entity, 2);
        port.ReadGate.SetResult(ProjectMarkerCodec.Encode(Updated()));
        Assert.Equal(MarkerReadStageStatus.IgnoredStale, await oldRead);
        Assert.Equal(MarkerSaveRefusal.FileReadPending, stage.Inspect(nextTicket, LoadFacts).Refusal);
        Assert.Equal(MarkerSaveRefusal.StaleLoad, stage.Inspect(oldTicket, LoadFacts).Refusal);
        Assert.Equal(MarkerReadStageStatus.Missing, stage.Complete(nextTicket, null));
        Assert.Equal(MarkerSaveRefusal.MissingFile, stage.Inspect(nextTicket, LoadFacts).Refusal);
    }

    [Fact]
    public void AbsentCorruptOrOversizedNativeFilesDoNotBecomeFreshBalances()
    {
        var stage = new MarkerLoadStager();
        foreach (var (text, error, status, refusal) in new (string?, Exception?, MarkerReadStageStatus, MarkerSaveRefusal)[]
        {
            (null, null, MarkerReadStageStatus.Missing, MarkerSaveRefusal.MissingFile),
            ("", null, MarkerReadStageStatus.Oversize, MarkerSaveRefusal.InvalidFile),
            (new string('x', ProjectMarkerCodec.MaxJsonChars + 1), null, MarkerReadStageStatus.Oversize, MarkerSaveRefusal.InvalidFile),
            ("{corrupt", null, MarkerReadStageStatus.Staged, MarkerSaveRefusal.InvalidFile),
            (null, new IOException("read failed"), MarkerReadStageStatus.ReadFailed, MarkerSaveRefusal.FileReadFailed)
        })
        {
            var ticket = stage.Begin(Entity, 2);
            Assert.Equal(status, stage.Complete(ticket, text, error));
            var inspect = stage.Inspect(ticket, LoadFacts);
            Assert.Equal(refusal, inspect.Refusal);
            Assert.Null(inspect.ProposedCheckpoint);
            Assert.False(inspect.CanInstallInNativeSession);
        }
    }

    [Fact]
    public void DuplicateCallbackCannotReplaceFirstResultAndInvalidateRevokesTicket()
    {
        var stage = new MarkerLoadStager();
        var ticket = stage.Begin(Entity, 2);
        var good = ProjectMarkerCodec.Encode(Updated());
        Assert.Equal(MarkerReadStageStatus.Staged, stage.Complete(ticket, good));
        Assert.Equal(MarkerReadStageStatus.DuplicateCompletion, stage.Complete(ticket, "{corrupt"));
        Assert.Equal(42, stage.Inspect(ticket, LoadFacts).ProposedCheckpoint!.Value);
        stage.Invalidate();
        Assert.Equal(MarkerReadStageStatus.IgnoredStale, stage.Complete(ticket, good));
        Assert.Equal(MarkerSaveRefusal.StaleLoad, stage.Inspect(ticket, LoadFacts).Refusal);
    }

    [Fact]
    public void OldCopiedSaveIsAnIndependentForkNotAnAntiRollbackWitness()
    {
        var saved = ProjectMarkerCodec.Encode(Updated());
        var stageA = new MarkerLoadStager();
        var ticketA = stageA.Begin(Entity, 2);
        stageA.Complete(ticketA, saved);
        var first = stageA.Inspect(ticketA, LoadFacts).ProposedCheckpoint!;
        Assert.Equal(42, first.Value);
        var stageB = new MarkerLoadStager();
        var secondEntity = Guid.NewGuid();
        var ticketB = stageB.Begin(secondEntity, 0);
        stageB.Complete(ticketB, saved);
        var second = stageB.Inspect(ticketB, LoadFacts with { CoreEntityInstance = secondEntity, Generation = 0 });
        Assert.True(second.HasValidatedProposal);
        Assert.Equal(first.Value, second.ProposedCheckpoint!.Value);
        Assert.False(second.CanInstallInNativeSession);
        Assert.False(second.CanCommitPayment);
        // A copied save with a self-contained world ID cannot distinguish a fork from original.
        Assert.Equal(first.WorldId, second.ProposedCheckpoint.WorldId);
    }

    [Fact]
    public async Task SynchronousOrDeferredReadFailuresAreContained()
    {
        var stage = new MarkerLoadStager();
        var ticket = stage.Begin(Entity, 2);
        var port = new Port { ReadError = new IOException("fake") };
        Assert.Equal(MarkerReadStageStatus.ReadFailed, await stage.ReadIntoStageAsync(ticket, port));
        Assert.Equal(MarkerSaveRefusal.FileReadFailed, stage.Inspect(ticket, LoadFacts).Refusal);
    }

    [Fact]
    public void NoNativeMutationOrPaymentIsEnabledRegardlessOfProposedSnapshot()
    {
        var capture = MarkerSaveBoundary.CaptureBeforeAwait(Updated(), SaveFacts);
        Assert.True(capture.ReadyForFileWrite);
        Assert.False(capture.NativeCommitVerified);
        Assert.False(capture.CanCommitPayment);
        var stage = new MarkerLoadStager();
        var ticket = stage.Begin(Entity, 2);
        stage.Complete(ticket, capture.Json);
        var proposal = stage.Inspect(ticket, LoadFacts);
        Assert.True(proposal.HasValidatedProposal);
        Assert.False(proposal.CanInstallInNativeSession);
        Assert.False(proposal.CanCommitPayment);
    }
}
