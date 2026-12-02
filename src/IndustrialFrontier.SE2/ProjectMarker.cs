using System.Text.Json;
using System.Text.Json.Serialization;

namespace IndustrialFrontier.SE2;

// Detached rehearsal of a project record. It is NOT a game SessionComponent, object builder,
// native save hook, permission source or physical-effect authorization.
public sealed record ProjectMarkerReceipt(Guid CommandId, Guid WorldId, Guid MarkerId,
    long ExpectedRevision, int NewValue, long ResultRevision);
public sealed record ProjectMarkerCheckpoint(int Schema, Guid WorldId, Guid MarkerId,
    long Revision, int Value, ProjectMarkerReceipt[] Receipts);
public sealed record ProjectMarkerCommand(Guid CommandId, Guid WorldId, Guid MarkerId,
    Guid SessionId, long Generation, long ExpectedRevision, int NewValue);

// Values must be obtained from verified host code, NEVER from user/network command payload.
// This record cannot itself establish that any asserted property is trustworthy.
public sealed record ProjectMarkerHostFacts(Guid WorldId, Guid SessionId, long Generation,
    bool CurrentSession, bool WorldBindingVerified, bool AuthoritativeServer,
    bool SinglePlayerHost, bool TrustedLocalIdentity, bool WriterAndSaveExclusionVerified,
    bool SaveInProgress, TransferPermission MarkerAccess);

public enum ProjectMarkerRefusal
{
    None, InvalidCheckpoint, InvalidCommand, UnverifiedWorld, WorldMismatch,
    StaleSession, UnverifiedAuthority, UnverifiedIdentity, UnverifiedOrdering,
    SaveInProgress, UnknownAccess, AccessDenied, MarkerMismatch,
    ConflictingCommand, StaleRevision, JournalFull
}

public sealed record ProjectMarkerDecision(ProjectMarkerRefusal Refusal,
    ProjectMarkerCheckpoint? Checkpoint, ProjectMarkerReceipt? Receipt, bool IsReplay)
{
    public bool ModelAccepted => Refusal == ProjectMarkerRefusal.None;
    // No native entity, session, synchronization or write API is attached to this model.
    public bool NativeMutationEnabled => false;
    public bool CanCommitPhysicalPayment => false;
}

/// <summary>
/// Pure command admission and revision/replay rules for a future native marker. The local test
/// facts are deliberately constructed: their existence is not retail authority evidence.
/// </summary>
public static class ProjectMarkerModel
{
    public const int MaxValue = 1_000_000;
    public const int MaxReceipts = 512;

    public static ProjectMarkerCheckpoint New(Guid worldId, Guid markerId)
    {
        if (worldId == Guid.Empty || markerId == Guid.Empty)
            throw new ArgumentException("Non-empty trusted fixture IDs are required.");
        return new(ProjectMarkerCodec.SchemaVersion, worldId, markerId, 0, 0, []);
    }

    public static ProjectMarkerDecision Apply(ProjectMarkerCheckpoint? snapshot,
        ProjectMarkerCommand? command, ProjectMarkerHostFacts? host)
    {
        static ProjectMarkerDecision Refuse(ProjectMarkerRefusal reason, ProjectMarkerCheckpoint? state) =>
            new(reason, state is null ? null : ProjectMarkerCodec.Clone(state), null, false);
        if (!ProjectMarkerCodec.IsValid(snapshot)) return new(ProjectMarkerRefusal.InvalidCheckpoint, null, null, false);
        var current = snapshot!;
        if (command is null || command.CommandId == Guid.Empty || command.WorldId == Guid.Empty ||
            command.MarkerId == Guid.Empty || command.SessionId == Guid.Empty ||
            command.Generation < 0 || command.ExpectedRevision < 0 ||
            command.NewValue is < 0 or > MaxValue)
            return Refuse(ProjectMarkerRefusal.InvalidCommand, current);
        if (host is null || host.WorldId == Guid.Empty || !host.WorldBindingVerified)
            return Refuse(ProjectMarkerRefusal.UnverifiedWorld, current);
        if (current.WorldId != host.WorldId || command.WorldId != host.WorldId)
            return Refuse(ProjectMarkerRefusal.WorldMismatch, current);
        if (!host.CurrentSession || host.SessionId == Guid.Empty || host.Generation < 0 ||
            host.SessionId != command.SessionId || host.Generation != command.Generation)
            return Refuse(ProjectMarkerRefusal.StaleSession, current);
        if (!host.AuthoritativeServer || !host.SinglePlayerHost)
            return Refuse(ProjectMarkerRefusal.UnverifiedAuthority, current);
        if (!host.TrustedLocalIdentity)
            return Refuse(ProjectMarkerRefusal.UnverifiedIdentity, current);
        if (!host.WriterAndSaveExclusionVerified)
            return Refuse(ProjectMarkerRefusal.UnverifiedOrdering, current);
        if (host.SaveInProgress) return Refuse(ProjectMarkerRefusal.SaveInProgress, current);
        if (host.MarkerAccess == TransferPermission.Denied)
            return Refuse(ProjectMarkerRefusal.AccessDenied, current);
        if (host.MarkerAccess != TransferPermission.Allowed)
            return Refuse(ProjectMarkerRefusal.UnknownAccess, current);
        if (command.MarkerId != current.MarkerId)
            return Refuse(ProjectMarkerRefusal.MarkerMismatch, current);

        // Replay check precedes revision check: a previously accepted intent must be inert after reload.
        foreach (var previous in current.Receipts)
        {
            if (previous.CommandId != command.CommandId) continue;
            if (previous.WorldId != command.WorldId || previous.MarkerId != command.MarkerId ||
                previous.ExpectedRevision != command.ExpectedRevision || previous.NewValue != command.NewValue)
                return Refuse(ProjectMarkerRefusal.ConflictingCommand, current);
            return new(ProjectMarkerRefusal.None, ProjectMarkerCodec.Clone(current), previous, true);
        }
        if (command.ExpectedRevision != current.Revision)
            return Refuse(ProjectMarkerRefusal.StaleRevision, current);
        if (current.Receipts.Length >= MaxReceipts)
            return Refuse(ProjectMarkerRefusal.JournalFull, current);
        var revision = current.Revision + 1;
        var receipt = new ProjectMarkerReceipt(command.CommandId, current.WorldId, current.MarkerId,
            command.ExpectedRevision, command.NewValue, revision);
        var receipts = new ProjectMarkerReceipt[current.Receipts.Length + 1];
        Array.Copy(current.Receipts, receipts, current.Receipts.Length);
        receipts[^1] = receipt;
        return new(ProjectMarkerRefusal.None, current with
        {
            Revision = revision, Value = command.NewValue, Receipts = receipts
        }, receipt, false);
    }
}

/// <summary>
/// Validates a hypothetical project snapshot payload, NOT a native/registered SE2 wire format.
/// Actual save coupling requires a verified engine serializer and shared checkpoint barrier.
/// </summary>
public static class ProjectMarkerCodec
{
    public const int SchemaVersion = 1;
    public const int MaxJsonChars = 131_072;
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false
    };

    public static ProjectMarkerCheckpoint Clone(ProjectMarkerCheckpoint state) =>
        state with { Receipts = state.Receipts.ToArray() };

    public static bool IsValid(ProjectMarkerCheckpoint? state)
    {
        if (state is null || state.Schema != SchemaVersion || state.WorldId == Guid.Empty ||
            state.MarkerId == Guid.Empty || state.Revision < 0 ||
            state.Revision > ProjectMarkerModel.MaxReceipts ||
            state.Value is < 0 or > ProjectMarkerModel.MaxValue || state.Receipts is null ||
            state.Receipts.Length != state.Revision)
            return false;
        if (state.Revision == 0 && state.Value != 0) return false;
        var ids = new HashSet<Guid>();
        for (var i = 0; i < state.Receipts.Length; i++)
        {
            var r = state.Receipts[i];
            if (r is null || r.CommandId == Guid.Empty || !ids.Add(r.CommandId) ||
                r.WorldId != state.WorldId || r.MarkerId != state.MarkerId ||
                r.ExpectedRevision != i || r.ResultRevision != i + 1 ||
                r.NewValue is < 0 or > ProjectMarkerModel.MaxValue)
                return false;
        }
        return state.Revision == 0 || state.Value == state.Receipts[^1].NewValue;
    }

    public static string Encode(ProjectMarkerCheckpoint state)
    {
        if (!IsValid(state)) throw new InvalidDataException("Invalid project marker checkpoint.");
        var json = JsonSerializer.Serialize(state);
        if (json.Length > MaxJsonChars) throw new InvalidDataException("Project marker checkpoint exceeds limit.");
        return json;
    }

    public static ProjectMarkerCheckpoint Decode(string? json, Guid expectedWorldId, Guid expectedMarkerId)
    {
        if (json is null || json.Length is 0 or > MaxJsonChars)
            throw new InvalidDataException("Empty or oversized project marker checkpoint.");
        if (expectedWorldId == Guid.Empty || expectedMarkerId == Guid.Empty)
            throw new InvalidDataException("Missing externally established project world/marker binding.");
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
        RejectDuplicateProperties(document.RootElement);
        var state = document.RootElement.Deserialize<ProjectMarkerCheckpoint>(ReadOptions);
        if (!IsValid(state)) throw new InvalidDataException("Invalid project marker checkpoint.");
        if (state!.WorldId != expectedWorldId || state.MarkerId != expectedMarkerId)
            throw new InvalidDataException("Project marker belongs to another world or marker.");
        return Clone(state);
    }

    private static void RejectDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate JSON field.");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray()) RejectDuplicateProperties(item);
        }
    }
}
