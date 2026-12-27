using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using IndustrialFrontier.Core;

// A disposable, file-backed SIMULATION of host/game persistence. Never a native adapter.
public enum RecoveryCut { AfterPrepare, AfterSourcePending, AfterSourceEffect, AfterSourceAck,
    AfterDestinationPending, AfterDestinationEffect, AfterDestinationAck, AfterCommit }
public enum LabWriteBoundary { BeforePromote, AfterPromote }
internal sealed record LabMarker(string Kind, int Version, Guid World, Guid Epoch);
internal sealed record LabHost(int Version, long Revision, Guid World, Guid Epoch, string Ledger, string Journal);
internal sealed record LabInventory(int Version, Guid World, Guid Epoch, long PlayerUnits, long PlayerVersion,
    long StationUnits, long StationVersion, InventoryEvidence[] Witnesses);
internal sealed record LabState(LabMarker Marker, LabHost Host, FrontierState Ledger, RecoveryJournal Journal, LabInventory Inventory);

// One cooperating writer, bounded strict reads, sibling temporary file + flush + replacement.
// Directory durability, hostile-local-user races, native saves and network filesystems are NOT certified.
internal sealed class LabDisk : IDisposable
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<InventoryLeg>(allowIntegerValues: false),
            new JsonStringEnumConverter<InventoryOutcome>(allowIntegerValues: false) }
    };
    private readonly string root;
    private readonly FileStream lease;
    internal LabDisk(string directory, bool create = false)
    {
        root = Path.GetFullPath(directory);
        Physical(root);
        if (create)
        {
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("Use a new, empty lab path.");
            Directory.CreateDirectory(root);
        }
        else if (!Directory.Exists(root)) throw new IOException("Recovery lab does not exist.");
        var path = Path.Combine(root, "writer.lock"); Physical(path);
        lease = new FileStream(path, create ? FileMode.CreateNew : FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
    private string PathFor(string name)
    {
        if (name is not ("marker.json" or "host.json" or "inventory.json")) throw new ArgumentException("Unknown lab file.");
        var path = Path.Combine(root, name); Physical(path); return path;
    }
    internal static void Physical(string path)
    {
        for (var current = Path.GetFullPath(path); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            if (new FileInfo(current).LinkTarget is not null ||
                ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0))
                throw new IOException("Lab paths cannot traverse links.");
    }
    internal T Read<T>(string name) where T : class
    {
        var path = PathFor(name);
        if (new FileInfo(path).Length > 8_388_608) throw new InvalidDataException("Lab file is too large.");
        var json = File.ReadAllText(path);
        using var document = JsonDocument.Parse(json);
        RejectDuplicates(document.RootElement);
        return JsonSerializer.Deserialize<T>(json, Json) ?? throw new InvalidDataException("Missing lab data.");
    }
    private static void RejectDuplicates(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!seen.Add(property.Name)) throw new InvalidDataException("Duplicate lab field.");
                RejectDuplicates(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array) foreach (var child in value.EnumerateArray()) RejectDuplicates(child);
    }
    internal void Write<T>(string name, T value, Action<LabWriteBoundary>? interrupt = null,
        LabPromotionHooks? promotion = null)
    {
        var destination = PathFor(name);
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, Json));
        if (bytes.Length > 8_388_608) throw new InvalidDataException("Lab file is too large.");
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var publicationStarted = false;
        var published = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { output.Write(bytes); output.Flush(flushToDisk: true); }
            interrupt?.Invoke(LabWriteBoundary.BeforePromote);
            Physical(destination);
            publicationStarted = true;
            if (File.Exists(destination)) LabFilePromotion.Replace(temporary, destination, promotion);
            else LabFilePromotion.Create(temporary, destination);
            published = true;
            interrupt?.Invoke(LabWriteBoundary.AfterPromote);
        }
        finally
        {
            // A replacement failure can leave either name changed. Preserve staged evidence;
            // never delete it or use delete/copy fallbacks to manufacture a successful commit.
            if ((!publicationStarted || published) && File.Exists(temporary)) File.Delete(temporary);
        }
    }
    internal LabHost CommitHost(LabMarker marker, long expectedRevision, FrontierState ledger,
        RecoveryJournal journal, Action<LabWriteBoundary>? interrupt = null)
    {
        var current = Read<LabHost>("host.json");
        RecoveryLab.ValidateHost(marker, current);
        if (current.Revision != expectedRevision || expectedRevision == long.MaxValue)
            throw new InvalidOperationException("Stale host revision; reload before retrying.");
        var next = new LabHost(1, expectedRevision + 1, marker.World, marker.Epoch,
            FrontierSaveCodec.Encode(ledger), RecoverySaveCodec.Encode(journal));
        RecoveryLab.ValidateHost(marker, next);
        Write("host.json", next, interrupt);
        return next;
    }
    public void Dispose() => lease.Dispose(); // Do not delete a lock file and create competing lock inodes.
}

internal static class RecoveryLab
{
    internal const string Kind = "industrial-frontier-disposable-recovery-lab";
    internal static void Initialize(string directory, TradeSide side)
    {
        if (!Enum.IsDefined(side)) throw new ArgumentException("Buy or Sell required.");
        using var disk = new LabDisk(directory, create: true);
        var marker = new LabMarker(Kind, 1, Guid.NewGuid(), Guid.NewGuid());
        var state = FrontierState.Fixture(marker.World);
        if (side == TradeSide.Sell) state = state with { Location = "foundry", Cargo = 20 };
        var journal = FrontierRecovery.Prepare(state, marker.World, new(Guid.NewGuid(), state.Location, side, 10),
            new(marker.Epoch, "lab-ore", "lab-player", "lab-station", 0, 0));
        var host = new LabHost(1, 0, marker.World, marker.Epoch, FrontierSaveCodec.Encode(state), RecoverySaveCodec.Encode(journal));
        var inventory = new LabInventory(1, marker.World, marker.Epoch, state.Cargo, 0,
            state.Stations.Single(s => s.Id == state.Location).Stock, 0, []);
        disk.Write("inventory.json", inventory); disk.Write("host.json", host);
        // Publish the marker last. Partial initialization is not an openable lab.
        disk.Write("marker.json", marker);
    }
    internal static (FrontierState Ledger, RecoveryJournal Journal) ValidateHost(LabMarker marker, LabHost host)
    {
        if (marker.Kind != Kind || marker.Version != 1 || marker.World == Guid.Empty || marker.Epoch == Guid.Empty ||
            host.Version != 1 || host.Revision < 0 || host.World != marker.World || host.Epoch != marker.Epoch)
            throw new InvalidDataException("Lab identity/version mismatch.");
        var ledger = FrontierSaveCodec.Decode(host.Ledger, marker.World);
        var journal = RecoverySaveCodec.Decode(host.Journal, marker.World, marker.Epoch);
        var expected = journal.Phase == RecoveryPhase.Committed
            ? FrontierMarket.Trade(journal.Before, marker.World, journal.Intent).State : journal.Before;
        if (FrontierSaveCodec.Encode(expected) != FrontierSaveCodec.Encode(ledger))
            throw new InvalidDataException("Ledger and journal are not one consistent checkpoint.");
        return (ledger, journal);
    }
    private static LabState Read(LabDisk disk)
    {
        var marker = disk.Read<LabMarker>("marker.json"); var host = disk.Read<LabHost>("host.json");
        var (ledger, journal) = ValidateHost(marker, host);
        var inventory = disk.Read<LabInventory>("inventory.json");
        if (inventory.Version != 1 || inventory.World != marker.World || inventory.Epoch != marker.Epoch ||
            inventory.PlayerUnits < 0 || inventory.StationUnits < 0 || inventory.PlayerVersion < 0 || inventory.StationVersion < 0 ||
            inventory.Witnesses is null || inventory.Witnesses.Length > 2 ||
            inventory.Witnesses.Any(w => w is null || w.Effect is null || !Enum.IsDefined(w.Outcome) || !Enum.IsDefined(w.Effect.Leg)) ||
            inventory.Witnesses.Select(w => w.Effect.Leg).Distinct().Count() != inventory.Witnesses.Length)
            throw new InvalidDataException("Invalid simulated inventory document.");
        if (journal.Phase == RecoveryPhase.Committed &&
            (inventory.PlayerUnits != ledger.Cargo || inventory.StationUnits != ledger.Stations.Single(s => s.Id == journal.Intent.StationId).Stock ||
             inventory.Witnesses.Length != 2 || !inventory.Witnesses.Contains(journal.SourceEvidence!) ||
             !inventory.Witnesses.Contains(journal.DestinationEvidence!) ||
             inventory.PlayerVersion != journal.Binding.PlayerInventoryVersion + 1 ||
             inventory.StationVersion != journal.Binding.StationInventoryVersion + 1))
            throw new InvalidDataException("Committed fake inventory differs from the ledger; no automatic restoration.");
        return new(marker, host, ledger, journal, inventory);
    }
    internal static LabState Inspect(string directory) { using var disk = new LabDisk(directory); return Read(disk); }

    private static InventoryEvidence Apply(LabDisk disk, LabMarker marker, InventoryEffect effect)
    {
        var inventory = disk.Read<LabInventory>("inventory.json");
        if (inventory.World != marker.World || inventory.Epoch != marker.Epoch || effect.WorldId != marker.World || effect.SaveEpoch != marker.Epoch)
            throw new InvalidDataException("Simulated inventory world mismatch.");
        var existing = inventory.Witnesses.SingleOrDefault(w => w.Effect.Leg == effect.Leg);
        if (existing is not null)
        {
            if (existing.Effect != effect) throw new InvalidDataException("Conflicting simulated operation.");
            return existing;
        }
        var player = effect.InventoryId == "lab-player";
        if (!player && effect.InventoryId != "lab-station") throw new InvalidDataException("Unknown lab inventory.");
        var units = player ? inventory.PlayerUnits : inventory.StationUnits;
        var version = player ? inventory.PlayerVersion : inventory.StationVersion;
        if (units != effect.ExpectedUnits || version != effect.ExpectedVersion)
            return new(effect, InventoryOutcome.RejectedUnchanged, units, version);
        var after = checked(units + effect.Delta);
        if (after < 0 || version == long.MaxValue) return new(effect, InventoryOutcome.RejectedUnchanged, units, version);
        var evidence = new InventoryEvidence(effect, InventoryOutcome.Applied, after, version + 1);
        var updated = player ? inventory with { PlayerUnits = after, PlayerVersion = version + 1 }
            : inventory with { StationUnits = after, StationVersion = version + 1 };
        // This atomic fake inventory+witness operation is an EXPLICIT simulated capability.
        // The retail adapter has NOT demonstrated it.
        disk.Write("inventory.json", updated with { Witnesses = [.. inventory.Witnesses, evidence] });
        return evidence;
    }
    internal static RecoveryPhase Run(string directory, Action<RecoveryCut>? interrupt = null)
    {
        using var disk = new LabDisk(directory);
        var state = Read(disk);
        var host = state.Host; var journal = state.Journal; var ledger = state.Ledger;
        void Save(RecoveryJournal next, FrontierState? nextLedger = null)
        {
            host = disk.CommitHost(state.Marker, host.Revision, nextLedger ?? ledger, next);
            ledger = nextLedger ?? ledger; journal = next;
        }
        if (journal.Phase == RecoveryPhase.Prepared) interrupt?.Invoke(RecoveryCut.AfterPrepare);
        while (true)
        {
            switch (journal.Phase)
            {
                case RecoveryPhase.Prepared:
                case RecoveryPhase.SourceDebited:
                    var source = journal.Phase == RecoveryPhase.Prepared;
                    Save(FrontierRecovery.BeginNext(journal));
                    interrupt?.Invoke(source ? RecoveryCut.AfterSourcePending : RecoveryCut.AfterDestinationPending);
                    var evidence = Apply(disk, state.Marker, FrontierRecovery.GetPendingEffect(journal));
                    interrupt?.Invoke(source ? RecoveryCut.AfterSourceEffect : RecoveryCut.AfterDestinationEffect);
                    Save(FrontierRecovery.Acknowledge(journal, evidence));
                    interrupt?.Invoke(source ? RecoveryCut.AfterSourceAck : RecoveryCut.AfterDestinationAck);
                    break;
                case RecoveryPhase.SourcePending:
                case RecoveryPhase.DestinationPending:
                    var pending = FrontierRecovery.GetPendingEffect(journal);
                    var native = disk.Read<LabInventory>("inventory.json");
                    var witness = native.Witnesses.SingleOrDefault(w => w.Effect.CommandId == pending.CommandId && w.Effect.Leg == pending.Leg);
                    // Absence is uncertainty, NOT permission to re-apply the pending operation.
                    Save(FrontierRecovery.Recover(journal, state.Marker.World, state.Marker.Epoch, witness));
                    break;
                case RecoveryPhase.CargoTransferred:
                    var commit = FrontierRecovery.Commit(journal, ledger);
                    Save(commit.Journal, commit.State);
                    if (commit.Error is not null) return journal.Phase;
                    interrupt?.Invoke(RecoveryCut.AfterCommit);
                    break;
                case RecoveryPhase.Committed:
                    if (FrontierRecovery.Commit(journal, ledger).Error is not null) throw new InvalidDataException("Committed receipt mismatch.");
                    return journal.Phase;
                default: return journal.Phase; // Cancelled/quarantined are not retried automatically.
            }
        }
    }
}

internal static class RecoveryWorkbench
{
    public static int Run(string[] args)
    {
        try
        {
            if (args.Length == 3 && args[0] == "init" && args[2] is "buy" or "sell")
            {
                RecoveryLab.Initialize(args[1], args[2] == "buy" ? TradeSide.Buy : TradeSide.Sell);
                Console.WriteLine("Disposable recovery lab initialized. All inventories are simulated."); return 0;
            }
            if (args.Length == 2 && args[0] == "status")
            {
                var state = RecoveryLab.Inspect(args[1]);
                Console.WriteLine(JsonSerializer.Serialize(new { phase=state.Journal.Phase.ToString(), revision=state.Host.Revision,
                    cargo=state.Ledger.Cargo, credits=state.Ledger.Credits, receipts=state.Ledger.Receipts.Length,
                    playerUnits=state.Inventory.PlayerUnits, stationUnits=state.Inventory.StationUnits,
                    witnesses=state.Inventory.Witnesses.Length, reason=state.Journal.Reason })); return 0;
            }
            if (args.Length is 2 or 4 && args[0] == "run")
            {
                RecoveryCut? cut = null;
                if (args.Length == 4)
                {
                    if (args[2] != "--crash-at" || !Enum.TryParse<RecoveryCut>(args[3], out var parsed) || !Enum.IsDefined(parsed))
                        throw new ArgumentException("Unknown interruption point.");
                    cut = parsed;
                }
                var phase = RecoveryLab.Run(args[1], point => { if (point == cut) Environment.Exit(75); });
                Console.WriteLine($"Recovery lab: {phase}. All cargo is simulated.");
                return phase == RecoveryPhase.Committed ? 0 : 2;
            }
            Console.Error.WriteLine("--recovery init <new-directory> buy|sell | status <directory> | run <directory> [--crash-at <RecoveryCut>]");
            return 64;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException or OverflowException)
        { Console.Error.WriteLine("Recovery lab refused: " + ex.Message); return 2; }
    }
}
