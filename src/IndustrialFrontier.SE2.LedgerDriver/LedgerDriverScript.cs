using System.Security.Cryptography;
using System.Text;
using IndustrialFrontier.Core;

namespace IndustrialFrontier.SE2.LedgerDriver;

/// <summary>
/// Deterministic fixture payloads for EDGE-013 cases (c) and (d). Pure strings: no game state.
/// FutureVersion is a canonical current-version ledger for the run's world with the version raised by one, so
/// it decodes as FutureVersion. Oversize is a ledger-shaped string 64 KiB over the 4 MiB cap; it is never parsed.
/// Exchange (R01 N2a, the EconomyTick case only) is a valid current-version ledger at revision 0 and Tick 0 with a
/// freshly set-up Exchange (default 60 s clock, no ports), so the product economy tick has something to advance.
/// </summary>
internal static class LedgerDriverPlants
{
    public const string FutureVersion = nameof(FutureVersion);
    public const string Oversize = nameof(Oversize);
    public const string Exchange = nameof(Exchange);
    public const int OversizeChars = WorldLedgerCodec.MaxPayloadBytes + 65_536;
    /// <summary>The Exchange plant's commodity (steel plate, the W1 spike item). No port is bound, so nothing trades.</summary>
    public const string ExchangeItem = "292eba9e-e5f8-4951-8038-e476a677b584";

    public static bool IsKnown(string? plant) => plant is FutureVersion or Oversize or Exchange;

    public static string Build(string plant, Guid runId)
    {
        switch (plant)
        {
            case FutureVersion:
                var current = Encoding.UTF8.GetString(WorldLedgerCodec.Encode(WorldLedger.Create(0, FrontierState.Fixture(runId))));
                var future = current.Replace($"\"Version\":{WorldLedgerCodec.Version},",
                    $"\"Version\":{WorldLedgerCodec.Version + 1},", StringComparison.Ordinal);
                if (future == current) throw new InvalidDataException("Version field not found.");
                return future;
            case Exchange:
                return Encoding.UTF8.GetString(WorldLedgerCodec.Encode(WorldLedger.Create(0, FrontierState.Fixture(runId),
                    exchange: WorldExchange.Create(ExchangeItem, EconomyClock.Default))));
            case Oversize:
                const string head = "{\"Kind\":\"industrial-frontier-world\",\"Version\":1,\"Pad\":\"";
                const string tail = "\"}";
                return head + new string('o', OversizeChars - head.Length - tail.Length) + tail;
            default:
                throw new ArgumentOutOfRangeException(nameof(plant));
        }
    }

    /// <summary>
    /// SHA-256 (upper-case hex) and byte length of exactly what the serializer writes: the UTF-8
    /// payload bytes, or, when the snapshot has no byte form (Oversize text), the UTF-8 of its text.
    /// </summary>
    public static (string? Sha256, int? Bytes) Digest(ReadOnlyMemory<byte>? payload, string? text)
    {
        byte[]? bytes = payload?.ToArray() ?? (text is null ? null : Encoding.UTF8.GetBytes(text));
        return bytes is null ? (null, null) : (Convert.ToHexString(SHA256.HashData(bytes)), bytes.Length);
    }
}

/// <summary>
/// Deterministic SIMULATED commands against Core's model markets. Nothing here reads or writes
/// native inventories, credits or entities; a trade only advances the ledger revision.
/// </summary>
internal static class LedgerDriverScript
{
    // Receipt slots left free so every scripted trade still fits under FrontierMarket.MaxReceipts.
    public const int FillReceipts = FrontierMarket.MaxReceipts - LedgerDriverConfig.MaxSteps;

    // Consumption is zeroed so stock never drains and every scripted command is accepted.
    public static FrontierState Seed(Guid worldId, bool fill)
    {
        var state = fill ? Filled(worldId) : FrontierState.Fixture(worldId);
        return state with { Stations = state.Stations.Select(s => s with { ConsumptionPerTick = 0 }).ToArray() };
    }

    /// <summary>
    /// Near-max state for the payload-size probe: 32 stations with maximum-length identifiers and
    /// names, and FillReceipts wide synthetic receipts. Structurally valid, not an earned history.
    /// </summary>
    private static FrontierState Filled(Guid worldId)
    {
        var stations = Enumerable.Range(0, 32).Select(i => new FrontierStation(
            $"fill-station-{i:D2}".PadRight(40, 'x'), $"Fill Exchange {i:D2}".PadRight(80, '.'),
            500_000, 1_000_000, 1_000_000_000m, 500_000, 10m, 0.10m, 1)).ToArray();
        var receipts = Enumerable.Range(0, FillReceipts).Select(i => new FrontierReceipt(worldId,
            new(new($"{i + 1:x8}-f111-4000-8000-000000000000"), stations[i % stations.Length].Id,
                i % 2 == 0 ? TradeSide.Buy : TradeSide.Sell, FrontierMarket.MaxUnitsPerTrade),
            i, 999_999_999_999.99m)).ToArray();
        return new(worldId, 1_000_000_000, stations[0].Id, 0, 1_000_000, 1_000_000_000m, 0, stations, receipts);
    }

    /// <summary>Step n of a fixed advance / buy / travel / sell cycle, so cargo returns to zero.</summary>
    public static (string Command, LedgerCommandResult Result) Run(LedgerSessionState session, int step)
    {
        var snapshot = session.Capture();
        var context = new LedgerCommandContext(LedgerCaller.AuthenticatedServer, session.SessionGeneration, snapshot.Revision);
        var state = snapshot.Ledger?.State;
        if (state is null) return ("advance", session.Advance(context, 1)); // refused with the mode's reason
        switch (step % 4)
        {
            case 0: return ("advance", session.Advance(context, 1));
            case 1: return ("buy", session.Trade(context, new(Guid.NewGuid(), state.Location, TradeSide.Buy, 1)));
            case 2:
                var index = Array.FindIndex(state.Stations, s => s.Id == state.Location);
                return ("travel", session.Travel(context, state.Stations[(index + 1) % state.Stations.Length].Id));
            default: return ("sell", session.Trade(context, new(Guid.NewGuid(), state.Location, TradeSide.Sell, 1)));
        }
    }
}

/// <summary>
/// ADR-008 fixture script, engine-free: runs every configured operation through
/// <see cref="LedgerSessionState.ApplyFixture"/> in the caller's ONE synchronous server-scene continuation
/// and records exact before/after evidence. Observations: fixtureObserved (stage before / after),
/// one fixtureApplied / fixtureReplayed / fixtureRefused / fixtureUncertain per operation, then fixtureDone.
/// </summary>
internal static class FixtureScript
{
    public static void Run(LedgerDriverConfig cfg, LedgerSessionState state, FixtureWriteGrant? grant, IFixtureInventory inventory,
        string? threadName, bool onServerSceneThread)
    {
        var script = cfg.Fixture ?? throw new InvalidOperationException("No fixture script.");
        Observe(cfg, state, inventory, script, "before", threadName, onServerSceneThread);
        int applied = 0, replayed = 0, refused = 0, uncertain = 0;
        for (var index = 0; index < script.Operations.Length; index++)
        {
            var operation = script.Operations[index];
            var intent = operation.ToIntent(script);
            var snapshot = state.Capture();
            var expectedRevision = operation.StaleRevision ? snapshot.Revision + 1 : snapshot.Revision;
            var context = new LedgerCommandContext(LedgerCaller.AuthenticatedServer, state.SessionGeneration, expectedRevision);
            var result = state.ApplyFixture(context, grant, intent, inventory);
            var after = state.Capture();
            var phase = result.Accepted ? (result.Replayed ? "fixtureReplayed" : "fixtureApplied")
                : result.Refusal == LedgerCommandRefusal.FixtureUncertain ? "fixtureUncertain" : "fixtureRefused";
            switch (phase)
            {
                case "fixtureApplied": applied++; break;
                case "fixtureReplayed": replayed++; break;
                case "fixtureUncertain": uncertain++; break;
                default: refused++; break;
            }
            cfg.WriteEvent(phase, result.Accepted ? null : result.Refusal.ToString(), new Dictionary<string, object?>
            {
                ["index"] = index,
                ["operationId"] = intent.OperationId.ToString("N"),
                ["direction"] = intent.Direction.ToString(),
                ["units"] = intent.Units,
                ["unitPrice"] = intent.UnitPrice,
                ["expectedBefore"] = intent.ExpectedBeforeUnits,
                ["staleRevision"] = operation.StaleRevision,
                ["fixtureRefusal"] = result.FixtureRefusal == FixtureRefusal.None ? null : result.FixtureRefusal.ToString(),
                ["error"] = result.Error,
                ["replayed"] = result.Replayed,
                ["nativeInvoked"] = result.NativeInvoked,
                ["beforeUnits"] = result.Before?.Amount(intent.ItemDefinitionId),
                ["afterUnits"] = result.After?.Amount(intent.ItemDefinitionId),
                ["massBefore"] = result.Before?.MassCurrent,
                ["massAfter"] = result.After?.MassCurrent,
                ["receiptRevision"] = result.Receipt?.Revision,
                ["receiptOutcome"] = result.Receipt?.Outcome.ToString(),
                ["receiptBefore"] = result.Receipt?.BeforeUnits,
                ["receiptAfter"] = result.Receipt?.AfterUnits,
                ["receiptTotal"] = result.Receipt?.Total,
                ["verificationFailures"] = result.VerificationFailures.ToArray(),
                ["revisionBefore"] = snapshot.Revision,
                ["revision"] = after.Revision,
                ["mode"] = after.Mode.ToString(),
                ["credits"] = after.Ledger?.State.Credits,
                ["receipts"] = after.Ledger?.FixtureReceipts?.Length ?? 0,
                ["threadName"] = threadName,
                ["managedThreadId"] = Environment.CurrentManagedThreadId
            });
        }
        Observe(cfg, state, inventory, script, "after", threadName, onServerSceneThread);
        cfg.WriteEvent("fixtureDone", null, new Dictionary<string, object?>
        {
            ["operations"] = script.Operations.Length,
            ["applied"] = applied,
            ["replayed"] = replayed,
            ["refused"] = refused,
            ["uncertain"] = uncertain,
            ["revision"] = state.Capture().Revision,
            ["grant"] = grant is not null
        });
    }

    /// <summary>A read only: the full container contents plus the ledger's revision, credits and journal.</summary>
    public static void Observe(LedgerDriverConfig cfg, LedgerSessionState state, IFixtureInventory inventory, FixtureScriptInput script,
        string stage, string? threadName, bool onServerSceneThread)
    {
        var read = inventory.Observe(script.ItemDefinitionId);
        var snapshot = state.Capture();
        var observation = read.Observation;
        cfg.WriteEvent("fixtureObserved", read.Failure, new Dictionary<string, object?>
        {
            ["stage"] = stage,
            ["fixtureKey"] = observation?.FixtureKey,
            ["targetUnits"] = observation?.Amount(script.ItemDefinitionId),
            ["stacks"] = observation?.Stacks.Select(s => new Dictionary<string, object?>
            {
                ["definitionId"] = s.DefinitionId,
                ["amount"] = s.Amount,
                ["metadata"] = s.HasMetadata
            }).ToArray(),
            ["massCurrent"] = observation?.MassCurrent,
            ["massMax"] = observation?.MassMax,
            ["stackable"] = observation?.Target?.Stackable,
            ["divisible"] = observation?.Target?.Divisible,
            ["unitMass"] = observation?.Target?.UnitMass,
            ["fitsFilter"] = observation?.Target?.FitsFilter,
            ["revision"] = snapshot.Revision,
            ["mode"] = snapshot.Mode.ToString(),
            ["credits"] = snapshot.Ledger?.State.Credits,
            ["receipts"] = snapshot.Ledger?.FixtureReceipts?.Select(r => new Dictionary<string, object?>
            {
                ["operationId"] = r.Intent.OperationId.ToString("N"),
                ["direction"] = r.Intent.Direction.ToString(),
                ["units"] = r.Intent.Units,
                ["outcome"] = r.Outcome.ToString(),
                ["before"] = r.BeforeUnits,
                ["after"] = r.AfterUnits,
                ["total"] = r.Total,
                ["revision"] = r.Revision
            }).ToArray(),
            ["threadName"] = threadName,
            ["managedThreadId"] = Environment.CurrentManagedThreadId,
            ["onServerSceneThread"] = onServerSceneThread
        });
    }
}
