namespace IndustrialFrontier.SE2;

// ADR-009 phase 2: engine-free multiplayer seam types, the null adapter, adapter selection and intent
// admission. Nothing here is wired into the plugin, and nothing widens admission: an admitted intent is
// still a RemoteClient caller, which LedgerCommandAuthority refuses in every environment today. Phase 3 adds
// operation IDs and the journal; phase 4 adds a real adapter and the AdapterPlayer caller after its own
// evidence round. Names follow the ADR's proposals.

/// <summary>
/// A stable, namespaced player ID such as "steam:76561198000000000". Supplied by ILedgerPlayerIdentity for an
/// authenticated sender, never read from an intent payload. Namespace: lower-case letter, then up to 31
/// lower-case letters, digits or '-'. Local part: 1..96 of letters, digits, '.', '_' or '-'.
/// </summary>
public readonly record struct LedgerPlayerId
{
    private LedgerPlayerId(string value) => Value = value;

    public string? Value { get; }
    public bool IsEmpty => Value is null;
    public string Namespace => Value is null ? "" : Value[..Value.IndexOf(':')];

    public static bool TryCreate(string? ns, string? local, out LedgerPlayerId player)
    {
        player = default;
        if (!ValidNamespace(ns) || !ValidLocal(local)) return false;
        player = new LedgerPlayerId(ns + ":" + local);
        return true;
    }

    public static bool TryParse(string? value, out LedgerPlayerId player)
    {
        player = default;
        var colon = value?.IndexOf(':') ?? -1;
        return colon > 0 && TryCreate(value![..colon], value[(colon + 1)..], out player);
    }

    public override string ToString() => Value ?? "";

    private static bool ValidNamespace(string? ns) => ns is { Length: > 0 and <= 32 } && ns[0] is >= 'a' and <= 'z' &&
        ns.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

    private static bool ValidLocal(string? local) => local is { Length: > 0 and <= 96 } &&
        local.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '_' or '-');
}

[Flags]
public enum LedgerAdapterCapabilities
{
    None = 0,
    HostRole = 1,
    PlayerIdentity = 2,
    PermissionFacts = 4,
    IntentTransport = 8,
    All = HostRole | PlayerIdentity | PermissionFacts | IntentTransport
}

/// <summary>Adapter identity. Id is a short lower-case name, for example "keen-coop".</summary>
public sealed record LedgerAdapterDescriptor(string Id, Version Version, LedgerAdapterCapabilities Capabilities)
{
    public bool IsValid => Id is { Length: > 0 and <= 32 } && Id.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-') &&
        Version is not null;
}

/// <summary>Whether this process is the authoritative server, what environment it attests, and whether its session is live.</summary>
public interface ILedgerHostRole
{
    bool IsAuthoritativeServer { get; }
    LedgerAuthorityEnvironment AttestedEnvironment { get; }
    bool IsSessionLive { get; }
}

/// <summary>
/// An opaque sender handle that the transport authenticated. AdapterId names the transport that produced it;
/// Connection is the transport's own handle and changes on reconnect. Never built from an intent payload.
/// </summary>
public readonly record struct LedgerTransportSender(string AdapterId, ulong Connection);

/// <summary>Maps an authenticated sender to a player, or refuses (unbound, or reconnected and not yet rebound).</summary>
public interface ILedgerPlayerIdentity
{
    bool TryResolve(LedgerTransportSender sender, out LedgerPlayerId player);
}

/// <summary>A project object a permission is checked against, for example ("station", "quarry") or ("account", "host").</summary>
public readonly record struct LedgerProjectBinding(string Kind, string Id);

/// <summary>Unknown means the adapter cannot attest the fact; callers treat it as denied.</summary>
public enum LedgerPermissionDecision { Unknown, Allowed, Denied }

public interface ILedgerPermissionFacts
{
    LedgerPermissionDecision Check(LedgerPlayerId player, LedgerProjectBinding binding);
}

/// <summary>
/// What a client asks for: an operation ID, an action with arguments, and the generation and revision it
/// observed. It carries no identity the server trusts; anything identity-like in Arguments is just data.
/// </summary>
public sealed record LedgerIntent(Guid OperationId, string Action, string[] Arguments, Guid SessionGeneration, long ExpectedRevision)
{
    public const int MaxArguments = 16;
    public const int MaxTextLength = 256;

    public string? Check()
    {
        if (OperationId == Guid.Empty) return "An operation ID is required.";
        if (Action is not { Length: > 0 and <= 32 } || !Action.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z')))
            return "An action name is required.";
        if (Arguments is null || Arguments.Length > MaxArguments ||
            Arguments.Any(a => a is null || a.Length > MaxTextLength || a.Any(char.IsControl)))
            return "Arguments are invalid.";
        if (SessionGeneration == Guid.Empty) return "A session generation is required.";
        if (ExpectedRevision < -1) return "Expected revision is out of range.";
        return null;
    }
}

/// <summary>Server to sender: the receipt or refusal for one operation, at the revision the server holds.</summary>
public sealed record LedgerIntentReply(Guid OperationId, LedgerCommandRefusal Refusal, long Revision);

/// <summary>Client to server intents with an authenticated sender; server to client replies and revision notices.</summary>
public interface ILedgerIntentTransport
{
    bool TryReceive(out LedgerTransportSender sender, out LedgerIntent? intent);
    void Reply(LedgerTransportSender sender, LedgerIntentReply reply);
    void NotifyRevision(Guid sessionGeneration, long revision);
}

/// <summary>One multiplayer implementation. At most one is active per session.</summary>
public interface ILedgerSessionAdapter : ILedgerHostRole, ILedgerPlayerIdentity, ILedgerPermissionFacts, ILedgerIntentTransport
{
    LedgerAdapterDescriptor Descriptor { get; }
}

/// <summary>The null adapter: attests nothing, resolves nobody, delivers nothing. Selecting it equals having no adapter.</summary>
public sealed class NullLedgerSessionAdapter : ILedgerSessionAdapter
{
    public static NullLedgerSessionAdapter Instance { get; } = new();
    private NullLedgerSessionAdapter() { }

    public LedgerAdapterDescriptor Descriptor { get; } = new("null", new Version(1, 0), LedgerAdapterCapabilities.None);
    public bool IsAuthoritativeServer => false;
    public LedgerAuthorityEnvironment AttestedEnvironment => LedgerAuthorityEnvironment.Unknown;
    public bool IsSessionLive => false;

    public bool TryResolve(LedgerTransportSender sender, out LedgerPlayerId player)
    {
        player = default;
        return false;
    }

    public LedgerPermissionDecision Check(LedgerPlayerId player, LedgerProjectBinding binding) => LedgerPermissionDecision.Unknown;

    public bool TryReceive(out LedgerTransportSender sender, out LedgerIntent? intent)
    {
        sender = default;
        intent = null;
        return false;
    }

    public void Reply(LedgerTransportSender sender, LedgerIntentReply reply) { }
    public void NotifyRevision(Guid sessionGeneration, long revision) { }
}

public enum LedgerAdapterStatus { None, Active, NotServer, MultipleCandidates, EnvironmentMismatch, IncompleteAdapter, SessionNotLive }

/// <summary>
/// The adapter decision for one session. With no adapter (or only the null adapter) Environment is the
/// session's own classification, unchanged. Any ambiguity gives Unknown, which refuses every write.
/// </summary>
public sealed record LedgerAdapterSelection(LedgerAdapterStatus Status, LedgerAuthorityEnvironment Environment, ILedgerSessionAdapter? Adapter);

/// <summary>The server-side result of mapping a received intent to a command context. Refusal None means admitted.</summary>
public sealed record LedgerAdmission(LedgerCommandRefusal Refusal, LedgerPlayerId Player, LedgerCommandContext Context);

public static class LedgerSessionAdapters
{
    public static LedgerAdapterSelection Select(LedgerAuthorityEnvironment classified, IReadOnlyList<ILedgerSessionAdapter?>? candidates)
    {
        var present = candidates?.Where(a => a is not null && a.Descriptor.Capabilities != LedgerAdapterCapabilities.None)
            .Select(a => a!).ToArray() ?? [];
        if (present.Length == 0) return new(LedgerAdapterStatus.None, classified, null);
        if (present.Length > 1) return new(LedgerAdapterStatus.MultipleCandidates, LedgerAuthorityEnvironment.Unknown, null);
        var adapter = present[0];
        if (!adapter.Descriptor.IsValid || adapter.Descriptor.Capabilities != LedgerAdapterCapabilities.All)
            return new(LedgerAdapterStatus.IncompleteAdapter, LedgerAuthorityEnvironment.Unknown, null);
        if (adapter.AttestedEnvironment != classified || classified == LedgerAuthorityEnvironment.Unknown)
            return new(LedgerAdapterStatus.EnvironmentMismatch, LedgerAuthorityEnvironment.Unknown, null);
        if (!adapter.IsSessionLive) return new(LedgerAdapterStatus.SessionNotLive, LedgerAuthorityEnvironment.Unknown, null);
        if (!adapter.IsAuthoritativeServer) return new(LedgerAdapterStatus.NotServer, classified, adapter);
        return new(LedgerAdapterStatus.Active, classified, adapter);
    }

    /// <summary>
    /// ADR-009 write path steps 2 and 3. The player comes from the transport's sender, never the payload. The
    /// context carries a RemoteClient caller, so today's gate still refuses it (RemoteCallerUnsupported or
    /// DedicatedRemoteUnsupported) until phase 4 adds an evidenced AdapterPlayer caller.
    /// </summary>
    public static LedgerAdmission Admit(LedgerAdapterSelection selection, LedgerTransportSender sender, LedgerIntent? intent)
    {
        ArgumentNullException.ThrowIfNull(selection);
        LedgerAdmission Refuse(LedgerCommandRefusal refusal) => new(refusal, default, default);
        switch (selection.Status)
        {
            case LedgerAdapterStatus.None: return Refuse(LedgerCommandRefusal.RemoteCallerUnsupported);
            case LedgerAdapterStatus.NotServer: return Refuse(LedgerCommandRefusal.NotServer);
            case LedgerAdapterStatus.Active: break;
            default: return Refuse(LedgerCommandRefusal.UnknownAuthorityEnvironment);
        }
        var adapter = selection.Adapter!;
        if (sender.AdapterId != adapter.Descriptor.Id) return Refuse(LedgerCommandRefusal.UnauthenticatedCaller);
        if (intent is null || intent.Check() is not null) return Refuse(LedgerCommandRefusal.DomainRejected);
        if (!adapter.TryResolve(sender, out var player) || player.IsEmpty) return Refuse(LedgerCommandRefusal.UnknownCaller);
        var caller = new LedgerCaller(LedgerCallerSource.RemoteClient, true, RemoteClientId: sender.Connection);
        return new(LedgerCommandRefusal.None, player, new(caller, intent.SessionGeneration, intent.ExpectedRevision));
    }

    /// <summary>Permission fails closed: only an attested Allowed passes.</summary>
    public static bool IsPermitted(ILedgerPermissionFacts facts, LedgerPlayerId player, LedgerProjectBinding binding)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return !player.IsEmpty && facts.Check(player, binding) == LedgerPermissionDecision.Allowed;
    }
}
