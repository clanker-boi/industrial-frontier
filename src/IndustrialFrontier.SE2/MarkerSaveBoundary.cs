using System.Text.Json;

namespace IndustrialFrontier.SE2;

/// <summary>
/// A host-fact fixture: the native adapter must establish each fact from game-owned state.
/// Constructing this record is NOT proof of authority, world identity or writer exclusion.
/// </summary>
public sealed record MarkerSaveCaptureContext(Guid WorldId, Guid MarkerId, Guid SessionId, long Generation,
    bool CurrentGameServer, bool LocalSinglePlayer, bool TrustedWorldBinding,
    bool InsideNativeCapture, bool ExcludesConcurrentWriters);

public enum MarkerSaveRefusal
{
    None, MissingState, InvalidState, MissingContext, UnverifiedWorld, WrongBinding,
    StaleSession, UnsupportedHost, NotInNativeCapture, UnverifiedWriterExclusion,
    InvalidCapture, FileWriteFailed, FileReadPending, StaleLoad, MissingFile,
    FileReadFailed, InvalidFile, RestoreNotReady, UnverifiedRestoreOrdering
}

public sealed record MarkerSaveCapture(MarkerSaveRefusal Refusal, string? Json,
    Guid WorldId, Guid MarkerId, Guid SessionId, long Generation, long Revision)
{
    public bool ReadyForFileWrite => Refusal == MarkerSaveRefusal.None && Json is not null;
    // Writing a file is not proof of a native save commit or the game save barrier.
    public bool NativeCommitVerified => false;
    public bool CanCommitPayment => false;
}

public sealed record MarkerSaveFileResult(MarkerSaveRefusal Refusal, bool FileWriteReturned, string? FailureType)
{
    public bool NativeCommitVerified => false;
    public bool CanCommitPayment => false;
}

// The port models a file IN the native save container; no sidecar files or game DLLs.
// A future installed-game adapter must translate the real Keen task/file APIs.
public interface IMarkerSaveContainerPort
{
    System.Threading.Tasks.Task WriteAsync(string fileName, string json, CancellationToken cancellationToken);
    System.Threading.Tasks.Task<string?> ReadAsync(string fileName, CancellationToken cancellationToken);
}

/// <summary>
/// Detached synchronous-capture and asynchronous-file-write contract. The capture MUST be invoked
/// by the native save listener BEFORE its first await, immediately following native snapshot
/// capture, and only once real exclusion from other writers has been proven. This class cannot
/// establish that proof and does not register itself with SE2.
/// </summary>
public static class MarkerSaveBoundary
{
    public const string ContainerFileName = "industrial-frontier.marker.v1.json";

    public static MarkerSaveCapture CaptureBeforeAwait(ProjectMarkerCheckpoint? state,
        MarkerSaveCaptureContext? context)
    {
        static MarkerSaveCapture Deny(MarkerSaveRefusal reason) =>
            new(reason, null, Guid.Empty, Guid.Empty, Guid.Empty, -1, -1);
        if (state is null) return Deny(MarkerSaveRefusal.MissingState);
        if (!ProjectMarkerCodec.IsValid(state)) return Deny(MarkerSaveRefusal.InvalidState);
        if (context is null) return Deny(MarkerSaveRefusal.MissingContext);
        if (context.WorldId == Guid.Empty || context.MarkerId == Guid.Empty || !context.TrustedWorldBinding)
            return Deny(MarkerSaveRefusal.UnverifiedWorld);
        if (context.WorldId != state.WorldId || context.MarkerId != state.MarkerId)
            return Deny(MarkerSaveRefusal.WrongBinding);
        if (context.SessionId == Guid.Empty || context.Generation < 0)
            return Deny(MarkerSaveRefusal.StaleSession);
        if (!context.CurrentGameServer || !context.LocalSinglePlayer)
            return Deny(MarkerSaveRefusal.UnsupportedHost);
        if (!context.InsideNativeCapture)
            return Deny(MarkerSaveRefusal.NotInNativeCapture);
        if (!context.ExcludesConcurrentWriters)
            return Deny(MarkerSaveRefusal.UnverifiedWriterExclusion);
        // All snapshot input is serialized NOW, before the native listener's first await.
        // No callback may retain the mutable receipts array and read it after suspension.
        try
        {
            // Defensive array copy prevents a later modification of the caller's receipt
            // array from changing the payload. This does not replace the native write barrier.
            var frozen = ProjectMarkerCodec.Clone(state);
            if (!ProjectMarkerCodec.IsValid(frozen))
                return Deny(MarkerSaveRefusal.InvalidState);
            return new(MarkerSaveRefusal.None, ProjectMarkerCodec.Encode(frozen),
                context.WorldId, context.MarkerId, context.SessionId, context.Generation, frozen.Revision);
        }
        catch (InvalidDataException) { return Deny(MarkerSaveRefusal.InvalidState); }
    }

    public static async System.Threading.Tasks.Task<MarkerSaveFileResult> WriteCapturedAsync(
        MarkerSaveCapture? capture, IMarkerSaveContainerPort port,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(port);
        if (capture is null || !capture.ReadyForFileWrite ||
            capture.WorldId == Guid.Empty || capture.MarkerId == Guid.Empty ||
            capture.SessionId == Guid.Empty || capture.Generation < 0 || capture.Revision < 0 ||
            capture.Json!.Length > ProjectMarkerCodec.MaxJsonChars)
            return new(MarkerSaveRefusal.InvalidCapture, false, null);
        try
        {
            // The capture record is a public DTO. Validate again at the port boundary
            // so constructing one manually cannot bypass structural checks.
            var decoded = ProjectMarkerCodec.Decode(capture.Json, capture.WorldId, capture.MarkerId);
            if (decoded.Revision != capture.Revision)
                return new(MarkerSaveRefusal.InvalidCapture, false, null);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or FormatException)
        {
            return new(MarkerSaveRefusal.InvalidCapture, false, null);
        }
        try
        {
            await port.WriteAsync(ContainerFileName, capture.Json!, cancellationToken).ConfigureAwait(false);
            // This means only that a container write returned. Native CommitAsync has not
            // necessarily happened; do not call it a durable receipt or a saved game.
            return new(MarkerSaveRefusal.None, true, null);
        }
        catch (Exception ex)
        {
            return new(MarkerSaveRefusal.FileWriteFailed, false, ex.GetType().Name);
        }
    }
}

public sealed record MarkerLoadTicket(Guid CallId, Guid CoreEntityInstance, long Generation);
public sealed record MarkerNativeRestoreFacts(Guid CoreEntityInstance, long Generation,
    Guid WorldId, Guid MarkerId, bool CurrentGameServer, bool LocalSinglePlayer,
    bool TrustedWorldBinding, bool NativeRestoreCompleted, bool WriterAndRestoreOrderingVerified);
public enum MarkerReadStageStatus { Staged, Missing, ReadFailed, Oversize, IgnoredStale, DuplicateCompletion }
public sealed record MarkerRestoreInspection(MarkerSaveRefusal Refusal,
    ProjectMarkerCheckpoint? ProposedCheckpoint)
{
    public bool HasValidatedProposal => Refusal == MarkerSaveRefusal.None && ProposedCheckpoint is not null;
    // Resolving a detached payload is not a native session attachment or live mutation.
    public bool CanInstallInNativeSession => false;
    public bool CanCommitPayment => false;
}

/// <summary>
/// A load listener runs BEFORE native entities and session components are restored. Its async
/// read can finish at any later point. Stage a bounded payload, then inspect it ONLY after a
/// verified current server/world and completed native restore are supplied. Nothing is
/// installed in a live world by this class; absent/corrupt saves never become fresh accounts.
/// </summary>
public sealed class MarkerLoadStager
{
    private readonly object gate = new();
    private MarkerLoadTicket? active;
    private MarkerReadStageStatus? completed;
    private string? payload;

    public MarkerLoadTicket Begin(Guid coreEntityInstance, long generation)
    {
        if (coreEntityInstance == Guid.Empty || generation < 0)
            throw new ArgumentException("A valid current core entity and generation are required.");
        lock (gate)
        {
            active = new MarkerLoadTicket(Guid.NewGuid(), coreEntityInstance, generation);
            completed = null;
            payload = null;
            return active;
        }
    }

    public void Invalidate()
    {
        lock (gate)
        {
            active = null;
            completed = null;
            payload = null;
        }
    }

    public MarkerReadStageStatus Complete(MarkerLoadTicket? ticket, string? json,
        Exception? error = null)
    {
        lock (gate)
        {
            if (active is null || ticket != active)
                return MarkerReadStageStatus.IgnoredStale;
            if (completed is not null)
                return MarkerReadStageStatus.DuplicateCompletion;
            if (error is not null)
                completed = MarkerReadStageStatus.ReadFailed;
            else if (json is null)
                completed = MarkerReadStageStatus.Missing;
            else if (json.Length is 0 or > ProjectMarkerCodec.MaxJsonChars)
                completed = MarkerReadStageStatus.Oversize;
            else
            {
                payload = json;
                completed = MarkerReadStageStatus.Staged;
            }
            return completed.Value;
        }
    }

    public async System.Threading.Tasks.Task<MarkerReadStageStatus> ReadIntoStageAsync(
        MarkerLoadTicket ticket, IMarkerSaveContainerPort port,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(port);
        try
        {
            var data = await port.ReadAsync(MarkerSaveBoundary.ContainerFileName, cancellationToken)
                .ConfigureAwait(false);
            return Complete(ticket, data);
        }
        catch (Exception ex) { return Complete(ticket, null, ex); }
    }

    public MarkerRestoreInspection Inspect(MarkerLoadTicket? ticket, MarkerNativeRestoreFacts? facts)
    {
        static MarkerRestoreInspection Deny(MarkerSaveRefusal reason) => new(reason, null);
        lock (gate)
        {
            if (active is null || ticket != active || facts is null ||
                facts.CoreEntityInstance != active.CoreEntityInstance ||
                facts.Generation != active.Generation)
                return Deny(MarkerSaveRefusal.StaleLoad);
            if (!facts.CurrentGameServer || !facts.LocalSinglePlayer)
                return Deny(MarkerSaveRefusal.UnsupportedHost);
            if (facts.WorldId == Guid.Empty || facts.MarkerId == Guid.Empty ||
                !facts.TrustedWorldBinding)
                return Deny(MarkerSaveRefusal.UnverifiedWorld);
            if (!facts.NativeRestoreCompleted) return Deny(MarkerSaveRefusal.RestoreNotReady);
            if (!facts.WriterAndRestoreOrderingVerified)
                return Deny(MarkerSaveRefusal.UnverifiedRestoreOrdering);
            if (completed is null) return Deny(MarkerSaveRefusal.FileReadPending);
            if (completed == MarkerReadStageStatus.Missing)
                return Deny(MarkerSaveRefusal.MissingFile);
            if (completed != MarkerReadStageStatus.Staged || payload is null)
                return Deny(completed == MarkerReadStageStatus.ReadFailed
                    ? MarkerSaveRefusal.FileReadFailed : MarkerSaveRefusal.InvalidFile);
            try
            {
                var state = ProjectMarkerCodec.Decode(payload, facts.WorldId, facts.MarkerId);
                return new(MarkerSaveRefusal.None, state);
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or FormatException)
            {
                return Deny(MarkerSaveRefusal.InvalidFile);
            }
        }
    }
}
