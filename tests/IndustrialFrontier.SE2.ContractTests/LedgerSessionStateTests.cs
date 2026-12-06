using System.Text;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

// Engine-free state machine tests. Passing them proves nothing about native session-component
// registration, save capture ordering, writer exclusion or authority.
public sealed class LedgerSessionStateTests
{
    private static readonly Guid World = FrontierState.FixtureWorld;
    private static readonly Guid Command = new("5d1f7c0e-3a52-4b8e-9c61-2f04d8a7b913");
    private static readonly RecoveryBinding Binding =
        new(new("0b7d3e91-5c2a-4f86-b14e-7a9d2c6e3f58"), "iron-unit", "player-hold", "station-hold", 1, 7);

    private static FrontierState Traded()
    {
        var state = FrontierState.Fixture();
        var result = FrontierMarket.Trade(state, World, new(Command, "quarry", TradeSide.Buy, 20));
        Assert.True(result.Success, result.Error);
        return result.State;
    }

    private static LedgerCommandContext CommandContext(LedgerSessionState session) =>
        new(LedgerCaller.AuthenticatedServer, session.SessionGeneration,
            session.Mode == LedgerSessionMode.Unloaded ? -1 : session.Capture().Revision);

    private static string Payload(WorldLedger ledger) => Encoding.UTF8.GetString(WorldLedgerCodec.Encode(ledger));
    private static string Valid(long revision = 5) => Payload(WorldLedger.Create(revision, Traded()));

    private static LedgerSessionState Loaded(string? payload, bool server = true, int max = WorldLedgerCodec.MaxPayloadBytes)
    {
        var session = new LedgerSessionState(server, max, LedgerAuthorityEnvironment.SinglePlayer);
        session.Init(payload);
        session.MarkReady();
        return session;
    }

    private static RecoveryJournal Journal(FrontierState state, bool begin)
    {
        var prepared = FrontierRecovery.Prepare(state, World, new(Guid.NewGuid(), "quarry", TradeSide.Sell, 5), Binding);
        return begin ? FrontierRecovery.BeginNext(prepared) : prepared;
    }

    public static TheoryData<string?, WorldLedgerDecodeStatus, LedgerSessionMode> TextCases()
    {
        var valid = Valid();
        return new()
        {
            { valid, WorldLedgerDecodeStatus.Valid, LedgerSessionMode.Active },
            { null, WorldLedgerDecodeStatus.Missing, LedgerSessionMode.Uninitialized },
            { "", WorldLedgerDecodeStatus.Missing, LedgerSessionMode.Uninitialized },
            { "{not json", WorldLedgerDecodeStatus.Corrupt, LedgerSessionMode.Rejected },
            { valid + " ", WorldLedgerDecodeStatus.Corrupt, LedgerSessionMode.Rejected },
            { valid[..^5] + "\ud800" + valid[^5..], WorldLedgerDecodeStatus.Corrupt, LedgerSessionMode.Rejected },
            { new string(' ', WorldLedgerCodec.MaxPayloadBytes + 1), WorldLedgerDecodeStatus.Oversize, LedgerSessionMode.Quarantined },
            { valid.Replace("\"Version\":3,", "\"Version\":4,"), WorldLedgerDecodeStatus.FutureVersion, LedgerSessionMode.Rejected },
            { FrontierSaveCodec.Encode(Traded()), WorldLedgerDecodeStatus.WrongKind, LedgerSessionMode.Rejected },
            { valid.Replace($"\"WorldBindingId\":\"{World}\"", $"\"WorldBindingId\":\"{Guid.NewGuid()}\""),
                WorldLedgerDecodeStatus.WorldMismatch, LedgerSessionMode.Rejected }
        };
    }

    [Theory]
    [MemberData(nameof(TextCases))]
    public void EachInitStatusSelectsItsMode(string? payload, WorldLedgerDecodeStatus status, LedgerSessionMode mode)
    {
        var session = new LedgerSessionState(isServer: true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        Assert.Equal(LedgerSessionMode.Unloaded, session.Mode);
        Assert.Equal(status, session.Init(payload));
        Assert.Equal(mode, session.Mode);
        Assert.Equal(status, session.Capture().InitStatus);
        Assert.Equal(status == WorldLedgerDecodeStatus.Valid, session.Capture().Ledger is not null);
    }

    [Theory]
    [MemberData(nameof(TextCases))]
    public void RejectedIsReadOnlyAndCapturesTheOriginalPayloadUnchanged(string? payload,
        WorldLedgerDecodeStatus status, LedgerSessionMode mode)
    {
        if (mode != LedgerSessionMode.Rejected) return;
        var session = Loaded(payload);
        // Phase 6 / finding 7: a ledger from a newer mod is an "update" refusal; anything else unreadable is Rejected.
        var expected = status == WorldLedgerDecodeStatus.FutureVersion ? LedgerCommandRefusal.UpdateRequired : LedgerCommandRefusal.Rejected;
        Assert.Equal(expected, session.Advance(CommandContext(session), 1).Refusal);
        Assert.Equal(expected, session.Travel(CommandContext(session), "foundry").Refusal);
        Assert.Equal(expected, session.InitializeForWorld(CommandContext(session), World).Refusal);
        var captured = session.Capture();
        Assert.Equal(status, captured.InitStatus);
        Assert.Same(payload, captured.Text);

        // Byte input passes through byte for byte, including invalid UTF-8.
        var bytes = payload is { Length: <= WorldLedgerCodec.MaxPayloadBytes } && !payload.Contains('\ud800')
            ? Encoding.UTF8.GetBytes(payload) : [0x7b, 0xff, 0xfe, 0x7d];
        var raw = new LedgerSessionState(isServer: true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        raw.Init(bytes);
        Assert.Equal(LedgerSessionMode.Rejected, raw.Mode);
        Assert.Equal(bytes, raw.Capture().Payload!.Value.ToArray());
    }

    [Fact]
    public void OversizeIsQuarantinedReadOnlyAndCapturesTheOriginalUnchanged()
    {
        // ADR-007: Oversize is held, not rejected; either way the original payload is never lost.
        var text = "{\"Kind\":\"industrial-frontier-world\",\"Version\":1,\"Pad\":\"" +
            new string('o', WorldLedgerCodec.MaxPayloadBytes) + "\"}";
        var session = Loaded(text);
        Assert.Equal(LedgerSessionMode.Quarantined, session.Mode);
        Assert.Equal(WorldLedgerDecodeStatus.Oversize, session.Capture().InitStatus);
        Assert.Null(session.Capture().Ledger);
        Assert.Equal(-1, session.Capture().Revision);
        Assert.Equal(LedgerCommandRefusal.Quarantined, session.Advance(CommandContext(session), 1).Refusal);
        Assert.Equal(LedgerCommandRefusal.Quarantined, session.Trade(CommandContext(session), new(Guid.NewGuid(), "quarry", TradeSide.Buy, 1)).Refusal);
        Assert.Equal(LedgerCommandRefusal.Quarantined, session.InitializeForWorld(CommandContext(session), World).Refusal);
        Assert.Same(text, session.Capture().Text);
        Assert.Null(session.Capture().Payload); // never converted, so never truncated

        var bytes = Encoding.UTF8.GetBytes(text);
        var raw = new LedgerSessionState(isServer: true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        Assert.Equal(WorldLedgerDecodeStatus.Oversize, raw.Init(bytes));
        Assert.Equal(LedgerSessionMode.Quarantined, raw.Mode);
        Assert.Equal(bytes, raw.Capture().Payload!.Value.ToArray());
    }

    [Fact]
    public void InvalidUtf8BytesAreCorruptAndHaveNoText()
    {
        var session = new LedgerSessionState(isServer: true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        Assert.Equal(WorldLedgerDecodeStatus.Corrupt, session.Init([0x7b, 0xc3, 0x28, 0x7d]));
        Assert.Null(session.Capture().Text);
        Assert.False(LedgerPayloadText.TryGetText([0xc3, 0x28], out _));
        Assert.False(LedgerPayloadText.TryGetBytes("\udc00", out _));
        Assert.True(LedgerPayloadText.TryGetBytes(null, out var empty));
        Assert.Empty(empty);
    }

    [Fact]
    public void RepeatedCapturesReturnIdenticalPayloadForTheSameRevision()
    {
        var session = Loaded(Valid());
        var first = session.Capture();
        Assert.Equal(Valid(), first.Text);
        for (var n = 0; n < 100; n++)
        {
            var again = session.Capture();
            Assert.Same(first, again);
            Assert.True(first.Payload!.Value.Span.SequenceEqual(again.Payload!.Value.Span));
        }
    }

    [Fact]
    public void ConcurrentPublishAndCaptureNeverTear()
    {
        var session = Loaded(Valid(0));
        const int commands = 2_000;
        using var stop = new CancellationTokenSource();
        var failures = 0;
        var readers = Enumerable.Range(0, 4).Select(_ => new Thread(() =>
        {
            long last = -1;
            while (!stop.IsCancellationRequested)
            {
                var snapshot = session.Capture();
                var decoded = WorldLedgerCodec.Decode(snapshot.Payload!.Value.ToArray());
                if (!decoded.IsValid || decoded.Ledger!.Revision != snapshot.Revision ||
                    decoded.Ledger.State.Tick != snapshot.Ledger!.State.Tick || snapshot.Revision != snapshot.Ledger.State.Tick ||
                    snapshot.Text != Encoding.UTF8.GetString(snapshot.Payload.Value.Span) || snapshot.Revision < last)
                    Interlocked.Increment(ref failures);
                last = snapshot.Revision;
            }
        })).ToArray();
        foreach (var reader in readers) reader.Start();
        for (var n = 0; n < commands; n++) Assert.True(session.Advance(CommandContext(session), 1).Accepted);
        stop.Cancel();
        foreach (var reader in readers) reader.Join();
        Assert.Equal(0, failures);
        Assert.Equal(commands, session.Capture().Revision);
    }

    [Fact]
    public void OversizePublishIsRefusedAndKeepsTheOldSnapshotAndRevision()
    {
        var payload = Valid();
        var session = Loaded(payload, max: Encoding.UTF8.GetByteCount(payload) + 10);
        var before = session.Capture();
        Assert.True(session.Travel(CommandContext(session), "foundry").Accepted); // the next receipt adds far more than 10 bytes

        var travelled = session.Capture();
        var refused = session.Trade(CommandContext(session), new(Guid.NewGuid(), "foundry", TradeSide.Sell, 1));
        Assert.Equal(LedgerCommandRefusal.PayloadTooLarge, refused.Refusal);
        Assert.Same(travelled, refused.Snapshot);
        Assert.Same(travelled, session.Capture());
        Assert.Equal(before.Revision + 1, travelled.Revision);
        Assert.Equal(before.Revision + 2, session.Advance(CommandContext(session), 1).Snapshot!.Revision);
    }

    [Fact]
    public void MissingWaitsForExplicitInitializeAndCapturesEmptyUntilThen()
    {
        Assert.Equal("If this world used Industrial Frontier before, its data was lost when it was saved without the mod; load a save made with it.",
            LedgerSessionState.MissingLedgerWarning);
        var session = new LedgerSessionState(isServer: true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        Assert.Equal(WorldLedgerDecodeStatus.Missing, session.Init((string?)null));
        Assert.Equal(LedgerCommandRefusal.NotReady, session.InitializeForWorld(CommandContext(session), World).Refusal);
        session.MarkReady();
        Assert.Equal(LedgerCommandRefusal.Uninitialized, session.Advance(CommandContext(session), 1).Refusal);

        // Uninitialized publishes "" (what the object builder stores for null), which reloads as Missing.
        var empty = session.Capture();
        Assert.Equal(string.Empty, empty.Text);
        Assert.True(empty.Payload!.Value.IsEmpty);
        Assert.Equal(-1, empty.Revision);
        Assert.Equal(WorldLedgerDecodeStatus.Missing, new LedgerSessionState(true).Init(empty.Text));

        Assert.Equal(LedgerCommandRefusal.InvalidWorld, session.InitializeForWorld(CommandContext(session), Guid.Empty).Refusal);
        Assert.Equal(LedgerCommandRefusal.InvalidWorld, session.InitializeForWorld(CommandContext(session), Guid.NewGuid(), Traded()).Refusal);
        Assert.Same(empty, session.Capture());

        var initialized = session.InitializeForWorld(CommandContext(session), World);
        Assert.True(initialized.Accepted);
        Assert.Equal(LedgerSessionMode.Active, session.Mode);
        Assert.Equal(0, session.Capture().Revision);
        Assert.Equal(LedgerCommandRefusal.AlreadyInitialized, session.InitializeForWorld(CommandContext(session), World).Refusal);
        var reloaded = new LedgerSessionState(true);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, reloaded.Init(session.Capture().Text));
        Assert.Equal(World, reloaded.Capture().Ledger!.WorldBindingId);
        Assert.Equal(1, session.Travel(CommandContext(session), "foundry").Snapshot!.Revision);
    }

    [Fact]
    public void ClientContextRefusesEverythingAndPassesThePayloadThrough()
    {
        foreach (var payload in new[] { Valid(), null })
        {
            var session = Loaded(payload, server: false);
            Assert.Equal(LedgerSessionMode.Client, session.Mode);
            Assert.Equal(LedgerCommandRefusal.NotServer, session.Advance(CommandContext(session), 1).Refusal);
            Assert.Equal(LedgerCommandRefusal.NotServer, session.Travel(CommandContext(session), "foundry").Refusal);
            Assert.Equal(LedgerCommandRefusal.NotServer, session.Trade(CommandContext(session), new(Guid.NewGuid(), "quarry", TradeSide.Buy, 1)).Refusal);
            Assert.Equal(LedgerCommandRefusal.NotServer, session.InitializeForWorld(CommandContext(session), World).Refusal);
            Assert.Equal(payload ?? string.Empty, session.Capture().Text);
        }
    }

    [Fact]
    public void RevisionsAdvanceByOneOnlyForPublishedChanges()
    {
        var session = Loaded(Valid(7));
        Assert.Equal(LedgerCommandRefusal.DomainRejected, session.Travel(CommandContext(session), "nowhere").Refusal);
        Assert.Equal(LedgerCommandRefusal.DomainRejected, session.Advance(CommandContext(session), -1).Refusal);
        Assert.Equal(7, session.Capture().Revision);

        // Replaying an existing command returns its receipt and publishes nothing.
        var replay = session.Trade(CommandContext(session), new(Command, "quarry", TradeSide.Buy, 20));
        Assert.True(replay.Accepted);
        Assert.NotNull(replay.Receipt);
        Assert.Equal(7, session.Capture().Revision);

        var revisions = new List<long>();
        revisions.Add(session.Trade(CommandContext(session), new(Guid.NewGuid(), "quarry", TradeSide.Sell, 5)).Snapshot!.Revision);
        revisions.Add(session.Travel(CommandContext(session), "foundry").Snapshot!.Revision);
        revisions.Add(session.Advance(CommandContext(session), 3).Snapshot!.Revision);
        Assert.Equal(new long[] { 8, 9, 10 }, revisions);

        var exhausted = Loaded(Valid(long.MaxValue));
        Assert.Equal(LedgerCommandRefusal.RevisionExhausted, exhausted.Advance(CommandContext(exhausted), 1).Refusal);
    }

    [Fact]
    public void LoadedPendingJournalIsQuarantinedWithoutEvidenceAndPersisted()
    {
        var state = Traded();
        var payload = Payload(WorldLedger.Create(5, state, Journal(state, begin: true)));
        var session = Loaded(payload);

        Assert.Equal(LedgerSessionMode.Quarantined, session.Mode);
        var captured = session.Capture();
        Assert.Equal(6, captured.Revision);
        Assert.Equal(WorldLedgerMode.Quarantined, captured.Ledger!.Mode);
        Assert.Equal(RecoveryPhase.Quarantined, captured.Ledger.Pending!.Phase);
        Assert.Equal("NoDurableOperationEvidence", captured.Ledger.Pending.Reason);
        // The pending effect was neither applied nor re-run.
        Assert.Equal(FrontierSaveCodec.Encode(state), FrontierSaveCodec.Encode(captured.Ledger.State));
        Assert.Equal(LedgerCommandRefusal.Quarantined, session.Advance(CommandContext(session), 1).Refusal);
        Assert.Equal(LedgerCommandRefusal.AlreadyInitialized, session.InitializeForWorld(CommandContext(session), World).Refusal);

        // Reloading the quarantined save is stable: same bytes, no further revision.
        var reloaded = Loaded(captured.Text);
        Assert.Equal(LedgerSessionMode.Quarantined, reloaded.Mode);
        Assert.Equal(captured.Text, reloaded.Capture().Text);
    }

    [Fact]
    public void AnyJournalOrQuarantinedModeLoadsQuarantined()
    {
        var state = Traded();
        var prepared = Loaded(Payload(WorldLedger.Create(2, state, Journal(state, begin: false))));
        Assert.Equal(LedgerSessionMode.Quarantined, prepared.Mode);
        Assert.Equal(RecoveryPhase.Prepared, prepared.Capture().Ledger!.Pending!.Phase);
        Assert.Equal(3, prepared.Capture().Revision);

        var noJournal = Payload(WorldLedger.Create(2, state, null, WorldLedgerMode.Quarantined));
        var sticky = Loaded(noJournal);
        Assert.Equal(LedgerSessionMode.Quarantined, sticky.Mode);
        Assert.Equal(noJournal, sticky.Capture().Text);
        Assert.Equal(LedgerCommandRefusal.Quarantined, sticky.Advance(CommandContext(sticky), 1).Refusal);
    }

    [Fact]
    public void UnsupportedSessionPreservesPendingPayloadWithoutPublishingRecovery()
    {
        var state = Traded();
        var payload = Payload(WorldLedger.Create(5, state, Journal(state, begin: true)));
        var session = new LedgerSessionState(true, environment: LedgerAuthorityEnvironment.DedicatedServer);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, session.Init(payload));
        session.MarkReady();
        Assert.Equal(LedgerSessionMode.Quarantined, session.Mode);
        Assert.Equal(5, session.Capture().Revision);
        Assert.Same(payload, session.Capture().Text);
        Assert.Equal(LedgerCommandRefusal.DedicatedServerUnsupported, session.Advance(CommandContext(session), 1).Refusal);
    }

    [Fact]
    public void LifecycleMisuseFailsLoudly()
    {
        var session = new LedgerSessionState(isServer: true, environment: LedgerAuthorityEnvironment.SinglePlayer);
        Assert.Throws<InvalidOperationException>(() => session.Capture());
        Assert.Throws<InvalidOperationException>(() => session.MarkReady());
        Assert.Equal(LedgerCommandRefusal.NotLoaded, session.Advance(CommandContext(session), 1).Refusal);
        session.Init(Valid());
        Assert.Throws<InvalidOperationException>(() => session.Init(Valid()));
        Assert.Equal(LedgerCommandRefusal.NotReady, session.Advance(CommandContext(session), 1).Refusal);
        Assert.Throws<ArgumentOutOfRangeException>(() => new LedgerSessionState(true, WorldLedgerCodec.MaxPayloadBytes + 1));
    }
}
