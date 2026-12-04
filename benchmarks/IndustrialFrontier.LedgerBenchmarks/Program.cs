using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2;

if (args is not [var samplesText, var warmupText] || !int.TryParse(samplesText, out var samples) ||
    !int.TryParse(warmupText, out var warmup) || samples is < 21 or > 401 || warmup is < 5 or > 100)
{
    Console.Error.WriteLine("Usage: Measure-LedgerCodec.ps1 [-Samples 21..401] [-Warmup 5..100]");
    return 2;
}

Console.WriteLine($"Runtime {RuntimeInformation.FrameworkDescription}; {RuntimeInformation.OSDescription}; " +
    $"{RuntimeInformation.ProcessArchitecture}; {(GCSettings.IsServerGC ? "server" : "workstation")} GC.");
Console.WriteLine($"{samples} samples and {warmup} warmups per operation after fixture checks. Times and current-thread allocations per call.");
Console.WriteLine("| Fixture | UTF-8 bytes | Operation | Calls/sample | Time median (ms) | Time p95 (ms) | Alloc median (B) | Alloc p95 (B) |");
Console.WriteLine("| --- | ---: | --- | ---: | ---: | ---: | ---: | ---: |");

RunCanonical("Tiny", WorldLedger.Create(0, FrontierState.Fixture()), 500, 2_000);
RunCanonical("Medium", WorldLedger.Create(512, WideState(512)), 100_000, 200_000);
var wide = WideState(FrontierMarket.MaxReceipts);
RunCanonical("Wide state", WorldLedger.Create(long.MaxValue, wide), 900_000, 1_200_000);

// The recovery journal carries a second wide state in Before. Leave one receipt slot and set
// balances so the synthetic pending buy is valid.
var before = WideState(FrontierMarket.MaxReceipts - 1) with { Cargo = 0 };
before.Stations[0] = before.Stations[0] with { Credits = 0m };
var binding = new RecoveryBinding(new Guid("0b7d3e91-5c2a-4f86-b14e-7a9d2c6e3f58"),
    "iron-unit", "player-hold", "station-hold", 1, 7);
var intent = new FrontierTrade(new Guid("c4e8a2b6-71d0-4f39-a5e2-9b3c6d18f047"), before.Location, TradeSide.Buy, 1);
var journal = FrontierRecovery.BeginNext(FrontierRecovery.Prepare(before, before.WorldId, intent, binding));
Require(journal.Phase == RecoveryPhase.SourcePending, "Expected a SourcePending journal.");
var widest = WorldLedger.Create(long.MaxValue, wide, journal, WorldLedgerMode.Quarantined);
var widestBytes = RunCanonical("Wide state + journal", widest, 1_800_000, 2_400_000);

// Padding retains valid JSON syntax and exercises parsing and canonical-byte comparison at the
// exact size cap. It does not create a valid ledger. The same input with one more byte exercises
// the size-only reject and the adapter's passthrough quarantine.
var atCap = Pad(widestBytes, WorldLedgerCodec.MaxPayloadBytes);
Measure("At cap, noncanonical", atCap.Length, "Decode (Corrupt)", 1, () => WorldLedgerCodec.Decode(atCap),
    result => Require(result is { Status: WorldLedgerDecodeStatus.Corrupt, Ledger: null }, "Expected noncanonical rejection."));
var aboveCap = Pad(widestBytes, WorldLedgerCodec.MaxPayloadBytes + 1);
Measure("Cap + 1", aboveCap.Length, "Decode (Oversize)", 256, () => WorldLedgerCodec.Decode(aboveCap),
    result => Require(result is { Status: WorldLedgerDecodeStatus.Oversize, Ledger: null }, "Expected oversize rejection."));
var persisted = Encoding.UTF8.GetString(aboveCap);
Require(persisted.Length == aboveCap.Length, "The oversize fixture must be ASCII and exercise the text size check.");
Measure("Cap + 1", aboveCap.Length, "Session Init (Quarantined)", 256, () =>
{
    var session = new LedgerSessionState(isServer: true);
    session.Init(persisted);
    return session.Capture();
}, snapshot => Require(snapshot is { InitStatus: WorldLedgerDecodeStatus.Oversize, Mode: LedgerSessionMode.Quarantined,
    Ledger: null, Payload: null } && snapshot.Text == persisted, "Expected unchanged oversize quarantine."));

Console.WriteLine("At cap and cap + 1 have no encodable or validatable ledger object. Fixture construction and result checks are outside timing.");
return 0;

byte[] RunCanonical(string fixture, WorldLedger ledger, int minBytes, int maxBytes)
{
    var payload = WorldLedgerCodec.Encode(ledger);
    Require(payload.Length >= minBytes && payload.Length <= maxBytes, $"{fixture} encoded to unexpected size {payload.Length}.");
    var decoded = WorldLedgerCodec.Decode(payload);
    ConfirmDecoded(decoded);
    Require(WorldLedgerCodec.Encode(decoded.Ledger!).AsSpan().SequenceEqual(payload), $"{fixture} did not round-trip.");

    Measure(fixture, payload.Length, "Encode", 1, () => WorldLedgerCodec.Encode(ledger),
        result => Require(result.AsSpan().SequenceEqual(payload), $"{fixture} encoded differently."));
    Measure(fixture, payload.Length, "Decode", 1, () => WorldLedgerCodec.Decode(payload), ConfirmDecoded);
    Measure(fixture, payload.Length, "Validate", 1, () =>
    {
        WorldLedgerCodec.Validate(ledger);
        return true;
    }, static _ => { });
    return payload;

    void ConfirmDecoded(WorldLedgerDecodeResult result)
    {
        Require(result.IsValid && result.Ledger is { } value && value.WorldBindingId == ledger.WorldBindingId &&
            value.Revision == ledger.Revision && value.Mode == ledger.Mode &&
            value.State.Stations.Length == ledger.State.Stations.Length && value.State.Receipts.Length == ledger.State.Receipts.Length &&
            value.Pending?.Phase == ledger.Pending?.Phase && value.Pending?.Before.Receipts.Length == ledger.Pending?.Before.Receipts.Length,
            $"{fixture} returned the wrong status or fixture shape.");
    }
}

void Measure<T>(string fixture, int bytes, string operation, int batch, Func<T> run, Action<T> check)
{
    var elapsed = new double[samples];
    var allocated = new double[samples];
    for (var i = -warmup; i < samples; i++)
    {
        T result = default!;
        var beforeBytes = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        for (var call = 0; call < batch; call++) result = run();
        var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var afterBytes = GC.GetAllocatedBytesForCurrentThread();
        check(result);

        if (i < 0) continue;
        elapsed[i] = ms / batch;
        allocated[i] = (double)(afterBytes - beforeBytes) / batch;
    }
    Array.Sort(elapsed);
    Array.Sort(allocated);
    var p95 = (int)Math.Ceiling(samples * 0.95) - 1;
    var row = string.Create(CultureInfo.InvariantCulture,
        $"| {fixture} | {bytes} | {operation} | {batch} | {Median(elapsed):F6} | {elapsed[p95]:F6} | {Median(allocated):F0} | {allocated[p95]:F0} |");
    Console.WriteLine(row);
}

static double Median(double[] values) => (values[(values.Length - 1) / 2] + values[values.Length / 2]) / 2;

static FrontierState WideState(int receipts)
{
    const decimal money = 999_999_999_999.9900000000000000m;
    // The default JSON encoder emits each of these 80 CJK code units as a six-byte escape.
    var stationName = new string('\u754C', 80);
    var stations = Enumerable.Range(0, 32).Select(i => new FrontierStation(
        i.ToString("D2", CultureInfo.InvariantCulture).PadRight(40, 'x'), stationName,
        FrontierMarket.MaxQuantity, FrontierMarket.MaxQuantity, money, FrontierMarket.MaxQuantity,
        999_999.99m, 0.25m, FrontierMarket.MaxQuantity)).ToArray();
    var world = FrontierState.FixtureWorld;
    return new(world, long.MaxValue, stations[0].Id, FrontierMarket.MaxQuantity, FrontierMarket.MaxQuantity,
        money, long.MaxValue, stations, Enumerable.Range(0, receipts).Select(i => new FrontierReceipt(world,
            new(new Guid(i + 1, 0, 0x4000, 0x80, 0, 0, 0, 0, 0, 0, 0), stations[^1].Id, TradeSide.Sell,
                FrontierMarket.MaxUnitsPerTrade), long.MaxValue, money)).ToArray());
}

static byte[] Pad(byte[] canonical, int length)
{
    var padded = new byte[length];
    padded.AsSpan().Fill((byte)' ');
    canonical.CopyTo(padded, 0);
    return padded;
}

static void Require(bool condition, string error)
{
    if (!condition) throw new InvalidOperationException(error);
}
