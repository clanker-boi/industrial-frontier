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

    private static string Payload(WorldLedger ledger) => Encoding.UTF8.GetString(WorldLedgerCodec.Encode(ledger));
    private static string Valid(long revision = 5) => Payload(WorldLedger.Create(revision, Traded()));

    private static LedgerSessionState Loaded(string? payload, bool server = true, int max = WorldLedgerCodec.MaxPayloadBytes)
    {
        var session = new LedgerSessionState(server, max);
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
            { valid.Replace("\"Version\":1,", "\"Version\":2,"), WorldLedgerDecodeStatus.FutureVersion, LedgerSessionMode.Rejected },
            { FrontierSaveCodec.Encode(Traded()), WorldLedgerDecodeStatus.WrongKind, LedgerSessionMode.Rejected },
            { valid.Replace($"\"WorldBindingId\":\"{World}\"", $"\"WorldBindingId\":\"{Guid.NewGuid()}\""),
                WorldLedgerDecodeStatus.WorldMismatch, LedgerSessionMode.Rejected }
        };
    }

    [Theory]
    [MemberData(nameof(TextCases))]
    public void EachInitStatusSelectsItsMode(string? payload, WorldLedgerDecodeStatus status, LedgerSessionMode mode)
    {
        var session = new LedgerSessionState(isServer: true);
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
        Assert.Equal(LedgerCommandRefusal.Rejected, session.Advance(1).Refusal);
        Assert.Equal(LedgerCommandRefusal.Rejected, session.Travel("foundry").Refusal);
        Assert.Equal(LedgerCommandRefusal.Rejected, session.InitializeForWorld(World).Refusal);
        var captured = session.Capture();
        Assert.Equal(status, captured.InitStatus);
        Assert.Same(payload, captured.Text);

        // Byte input passes through byte for byte, including invalid UTF-8.
        var bytes = payload is { Length: <= WorldLedgerCodec.MaxPayloadBytes } && !payload.Contains('\ud800')
            ? Encoding.UTF8.GetBytes(payload) : [0x7b, 0xff, 0xfe, 0x7d];
        var raw = new LedgerSessionState(isServer: true);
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
        Assert.Equal(LedgerCommandRefusal.Quarantined, session.Advance(1).Refusal);
        Assert.Equal(LedgerCommandRefusal.Quarantined, session.Trade(new(Guid.NewGuid(), "quarry", TradeSide.Buy, 1)).Refusal);
        Assert.Equal(LedgerCommandRefusal.Quarantined, session.InitializeForWorld(World).Refusal);
        Assert.Same(text, session.Capture().Text);
        Assert.Null(session.Capture().Payload); // never converted, so never truncated

        var bytes = Encoding.UTF8.GetBytes(text);
        var raw = new LedgerSessionState(isServer: true);
        Assert.Equal(WorldLedgerDecodeStatus.Oversize, raw.Init(bytes));
        Assert.Equal(LedgerSessionMode.Quarantined, raw.Mode);
        Assert.Equal(bytes, raw.Capture().Payload!.Value.ToArray());
    }

    [Fact]
    public void InvalidUtf8BytesAreCorruptAndHaveNoText()
    {
        var session = new LedgerSessionState(isServer: true);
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
        for (var n = 0; n < commands; n++) Assert.True(session.Advance(1).Accepted);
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
        Assert.True(session.Travel("foundry").Accepted); // the next receipt adds far more than 10 bytes

        var travelled = session.Capture();
        var refused = session.Trade(new(Guid.NewGuid(), "foundry", TradeSide.Sell, 1));
        Assert.Equal(LedgerCommandRefusal.PayloadTooLarge, refused.Refusal);
        Assert.Same(travelled, refused.Snapshot);
        Assert.Same(travelled, session.Capture());
        Assert.Equal(before.Revision + 1, travelled.Revision);
        Assert.Equal(before.Revision + 2, session.Advance(1).Snapshot!.Revision);
    }

    [Fact]
    public void MissingWaitsForExplicitInitializeAndCapturesEmptyUntilThen()
    {
        Assert.Equal("If this world used Industrial Frontier before, its data was lost when it was saved without the mod; load a save made with it.",
            LedgerSessionState.MissingLedgerWarning);
        var session = new LedgerSessionState(isServer: true);
        Assert.Equal(WorldLedgerDecodeStatus.Missing, session.Init((string?)null));
        Assert.Equal(LedgerCommandRefusal.NotReady, session.InitializeForWorld(World).Refusal);
        session.MarkReady();
        Assert.Equal(LedgerCommandRefusal.Uninitialized, session.Advance(1).Refusal);

        // Uninitialized publishes "" (what the object builder stores for null), which reloads as Missing.
        var empty = session.Capture();
        Assert.Equal(string.Empty, empty.Text);
        Assert.True(empty.Payload!.Value.IsEmpty);
        Assert.Equal(-1, empty.Revision);
        Assert.Equal(WorldLedgerDecodeStatus.Missing, new LedgerSessionState(true).Init(empty.Text));

        Assert.Equal(LedgerCommandRefusal.InvalidWorld, session.InitializeForWorld(Guid.Empty).Refusal);
        Assert.Equal(LedgerCommandRefusal.InvalidWorld, session.InitializeForWorld(Guid.NewGuid(), Traded()).Refusal);
        Assert.Same(empty, session.Capture());

        var initialized = session.InitializeForWorld(World);
        Assert.True(initialized.Accepted);
        Assert.Equal(LedgerSessionMode.Active, session.Mode);
        Assert.Equal(0, session.Capture().Revision);
        Assert.Equal(LedgerCommandRefusal.AlreadyInitialized, session.InitializeForWorld(World).Refusal);
        var reloaded = new LedgerSessionState(true);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, reloaded.Init(session.Capture().Text));
        Assert.Equal(World, reloaded.Capture().Ledger!.WorldBindingId);
        Assert.Equal(1, session.Travel("foundry").Snapshot!.Revision);
    }

    [Fact]
    public void ClientContextRefusesEverythingAndPassesThePayloadThrough()
    {
        foreach (var payload in new[] { Valid(), null })
        {
            var session = Loaded(payload, server: false);
            Assert.Equal(LedgerSessionMode.Client, session.Mode);
            Assert.Equal(LedgerCommandRefusal.NotServer, session.Advance(1).Refusal);
            Assert.Equal(LedgerCommandRefusal.NotServer, session.Travel("foundry").Refusal);
            Assert.Equal(LedgerCommandRefusal.NotServer, session.Trade(new(Guid.NewGuid(), "quarry", TradeSide.Buy, 1)).Refusal);
            Assert.Equal(LedgerCommandRefusal.NotServer, session.InitializeForWorld(World).Refusal);
            Assert.Equal(payload ?? string.Empty, session.Capture().Text);
        }
    }

    [Fact]
    public void RevisionsAdvanceByOneOnlyForPublishedChanges()
    {
        var session = Loaded(Valid(7));
        Assert.Equal(LedgerCommandRefusal.DomainRejected, session.Travel("nowhere").Refusal);
        Assert.Equal(LedgerCommandRefusal.DomainRejected, session.Advance(-1).Refusal);
        Assert.Equal(7, session.Capture().Revision);

        // Replaying an existing command returns its receipt and publishes nothing.
        var replay = session.Trade(new(Command, "quarry", TradeSide.Buy, 20));
        Assert.True(replay.Accepted);
        Assert.NotNull(replay.Receipt);
        Assert.Equal(7, session.Capture().Revision);

        var revisions = new List<long>();
        revisions.Add(session.Trade(new(Guid.NewGuid(), "quarry", TradeSide.Sell, 5)).Snapshot!.Revision);
        revisions.Add(session.Travel("foundry").Snapshot!.Revision);
        revisions.Add(session.Advance(3).Snapshot!.Revision);
        Assert.Equal(new long[] { 8, 9, 10 }, revisions);

        var exhausted = Loaded(Valid(long.MaxValue));
        Assert.Equal(LedgerCommandRefusal.RevisionExhausted, exhausted.Advance(1).Refusal);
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
        Assert.Equal(LedgerCommandRefusal.Quarantined, session.Advance(1).Refusal);
        Assert.Equal(LedgerCommandRefusal.AlreadyInitialized, session.InitializeForWorld(World).Refusal);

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
        Assert.Equal(LedgerCommandRefusal.Quarantined, sticky.Advance(1).Refusal);
    }

    [Fact]
    public void LifecycleMisuseFailsLoudly()
    {
        var session = new LedgerSessionState(isServer: true);
        Assert.Throws<InvalidOperationException>(() => session.Capture());
        Assert.Throws<InvalidOperationException>(() => session.MarkReady());
        Assert.Equal(LedgerCommandRefusal.NotLoaded, session.Advance(1).Refusal);
        session.Init(Valid());
        Assert.Throws<InvalidOperationException>(() => session.Init(Valid()));
        Assert.Equal(LedgerCommandRefusal.NotReady, session.Advance(1).Refusal);
        Assert.Throws<ArgumentOutOfRangeException>(() => new LedgerSessionState(true, WorldLedgerCodec.MaxPayloadBytes + 1));
    }

    private static byte[] Backup(WorldLedger ledger) =>
        WorldLedgerBackupCodec.Encode(WorldLedgerCodec.Encode(ledger),
            new DateTimeOffset(2026, 12, 3, 17, 30, 0, TimeSpan.Zero));

    [Fact]
    public void OversizeWorldStaysQuarantinedEvenWithAValidMatchingBackup()
    {
        var payload = new string(' ', WorldLedgerCodec.MaxPayloadBytes + 1);
        var session = new LedgerSessionState(true);
        Assert.Equal(WorldLedgerDecodeStatus.Oversize, session.Init(payload, World, Backup(WorldLedger.Create(9, Traded()))));
        session.MarkReady();
        var snapshot = session.Capture();
        Assert.Equal(LedgerSessionMode.Quarantined, snapshot.Mode);
        Assert.Null(snapshot.RestoreOffer);
        Assert.Same(payload, snapshot.Text);
        Assert.Equal(LedgerCommandRefusal.Quarantined, session.Restore().Refusal);
        Assert.Equal(LedgerCommandRefusal.Quarantined, session.InitializeForWorld(World).Refusal);
        Assert.Same(snapshot, session.Capture());
    }

    [Fact]
    public void ExplicitRestorePublishesTheNextRevisionAndRoundTripsThroughTheWorldSave()
    {
        var ledger = WorldLedger.Create(9, Traded());
        var backup = Backup(ledger);
        var session = new LedgerSessionState(true);
        Assert.Equal(WorldLedgerDecodeStatus.Missing, session.Init((string?)null, World, backup));
        Array.Clear(backup);
        var offer = session.Capture();
        Assert.Equal(LedgerSessionMode.RestoreOffered, offer.Mode);
        Assert.Null(offer.Ledger);
        Assert.Empty(offer.Payload!.Value.ToArray());
        Assert.Equal(string.Empty, offer.Text);
        Assert.Equal($"Restore Industrial Frontier data from backup (revision 9, 2026-12-03 17:30:00Z, world {World:D})", offer.RestoreCommandLabel);
        Assert.Contains("cargo", LedgerSessionState.BackupRestoreWarning);
        Assert.Equal(LedgerCommandRefusal.NotReady, session.Restore().Refusal);
        session.MarkReady();
        Assert.Equal(LedgerCommandRefusal.RestoreOffered, session.Advance(1).Refusal);
        Assert.Same(offer, session.Capture());

        var restored = session.Restore();
        Assert.True(restored.Accepted);
        Assert.Null(restored.Snapshot!.RestoreOffer);
        Assert.Equal(10, restored.Snapshot.Revision);
        Assert.Equal(FrontierSaveCodec.Encode(ledger.State), FrontierSaveCodec.Encode(restored.Snapshot.Ledger!.State));
        Assert.Equal(LedgerCommandRefusal.AlreadyInitialized, session.Restore().Refusal);

        var reloaded = Loaded(restored.Snapshot.Text);
        Assert.Equal(LedgerSessionMode.Active, reloaded.Mode);
        Assert.Equal(restored.Snapshot.Text, reloaded.Capture().Text);
        Assert.Equal(10, reloaded.Capture().Revision);
    }

    [Fact]
    public void HostCanInitializeFreshInsteadOfRestoring()
    {
        var session = new LedgerSessionState(true);
        session.Init((byte[]?)null, World, Backup(WorldLedger.Create(9, Traded())));
        session.MarkReady();
        Assert.Equal(LedgerCommandRefusal.InvalidWorld, session.InitializeForWorld(Guid.NewGuid()).Refusal);
        Assert.True(session.InitializeForWorld(World).Accepted);
        Assert.Equal(0, session.Capture().Revision);
        Assert.Null(session.Capture().RestoreOffer);
        Assert.Equal(0, session.Capture().Ledger!.State.Cargo);
    }

    [Theory]
    [InlineData("active", LedgerSessionMode.Active, LedgerCommandRefusal.AlreadyInitialized)]
    [InlineData("quarantined", LedgerSessionMode.Quarantined, LedgerCommandRefusal.Quarantined)]
    [InlineData("rejected", LedgerSessionMode.Rejected, LedgerCommandRefusal.Rejected)]
    [InlineData("missing", LedgerSessionMode.Client, LedgerCommandRefusal.NotServer)]
    public void RestoreNeverOverridesExistingPayloadOrGrantsClientAuthority(string input, LedgerSessionMode mode, LedgerCommandRefusal refusal)
    {
        var text = input switch
        {
            "active" => Valid(),
            "quarantined" => Payload(WorldLedger.Create(2, Traded(), mode: WorldLedgerMode.Quarantined)),
            "rejected" => "{}",
            _ => null
        };
        var session = new LedgerSessionState(isServer: mode != LedgerSessionMode.Client);
        session.Init(text, World, Backup(WorldLedger.Create(9, Traded())));
        session.MarkReady();
        var before = session.Capture();
        Assert.Equal(mode, before.Mode);
        Assert.Null(before.RestoreOffer);
        Assert.Equal(refusal, session.Restore().Refusal);
        Assert.Same(before, session.Capture());
    }

    [Theory]
    [InlineData(9, LedgerCommandRefusal.PayloadTooLarge)]
    [InlineData(long.MaxValue, LedgerCommandRefusal.RevisionExhausted)]
    public void FailedRestoreKeepsTheOffer(long revision, LedgerCommandRefusal refusal)
    {
        var ledger = WorldLedger.Create(revision, Traded());
        var session = new LedgerSessionState(true, WorldLedgerCodec.Encode(ledger).Length);
        session.Init((string?)null, World, Backup(ledger));
        session.MarkReady();
        var before = session.Capture();
        Assert.Equal(refusal, session.Restore().Refusal);
        Assert.Same(before, session.Capture());
    }

    [Fact]
    public void RestoringAPendingBackupStaysQuarantinedWithoutReplayingTheEffect()
    {
        var state = Traded();
        var ledger = WorldLedger.Create(9, state, Journal(state, begin: true));
        var session = new LedgerSessionState(true);
        session.Init((string?)null, World, Backup(ledger));
        session.MarkReady();
        Assert.True(session.Restore().Accepted);
        var restored = session.Capture();
        Assert.Equal(LedgerSessionMode.Quarantined, restored.Mode);
        Assert.Equal(10, restored.Revision);
        Assert.Equal(RecoveryPhase.Quarantined, restored.Ledger!.Pending!.Phase);
        Assert.Equal(FrontierSaveCodec.Encode(state), FrontierSaveCodec.Encode(restored.Ledger.State));
        Assert.Equal(restored.Text, Loaded(restored.Text).Capture().Text);
    }
}
