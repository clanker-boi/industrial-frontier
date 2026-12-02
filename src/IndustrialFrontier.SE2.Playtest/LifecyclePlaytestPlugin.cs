using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Plugins;
using Keen.VRage.Core.Worlds;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;
using SystemTask = System.Threading.Tasks.Task;

namespace IndustrialFrontier.SE2.Playtest;

/// <summary>
/// Opt-in controller for a separately launched, guarded disposable process.
/// Never include this assembly in a normal plugin deployment.
/// </summary>
public sealed class LifecyclePlaytestPlugin : IPlugin, IDisposable
{
    private enum Phase
    {
        AwaitInitialAttachment,
        InitialAttachmentSettling,
        AwaitFirstReturn,
        FirstReturnSettling,
        AwaitReload,
        SecondAttachmentSettling,
        AwaitSecondReturn,
        SecondReturnSettling,
        ExitRequested
    }

    private sealed record Configuration(string RunId, string AppDataPath, string ResultPath, TimeSpan Timeout, bool MenuTransition,
        string Content, string? StorageBlock, bool RequireStorage);

    // Shipped content worlds the guarded driver may load into its private appData.
    private static readonly string[] AllowedContent = ["EmptyWorld", "SurvivalNOFTUE", "ClassicSurvival"];
    private sealed record InputConfiguration(
        [property: JsonPropertyName("runId")] string? RunId,
        [property: JsonPropertyName("appDataPath")] string? AppDataPath,
        [property: JsonPropertyName("resultPath")] string? ResultPath,
        [property: JsonPropertyName("timeoutSeconds")] int? TimeoutSeconds,
        [property: JsonPropertyName("transition")] string? Transition,
        [property: JsonPropertyName("content")] string? Content,
        [property: JsonPropertyName("storageBlock")] string? StorageBlock,
        [property: JsonPropertyName("requireStorage")] bool? RequireStorage);
    private sealed record Event(string Phase, DateTimeOffset Utc);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly Configuration configuration;
    private readonly ConcurrentQueue<Event> events = new();
    private readonly object fileGate = new();
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private readonly Timer timer;
    private IGameApp? app;
    private Session? stableClient;
    private Session? stableServer;
    private TimeSpan phaseStarted;
    private string? failureType;
    private string? loadFailureType;
    private int phase;
    private int queued;
    private int disposed;
    private int completed;
    private int exitRequested;
    private int loadCompleted;
    private bool engineSeen;
    private bool reloadCompletionRecorded;
    private Entity? menuBeforeReturn;
    private Entity? reachedMenu;
    private FieldInfo? transitionFlag;
    private PropertyInfo? transitionFlagIsSet;
    private readonly StorageInspection?[] inspections = new StorageInspection?[2];
    private readonly StorageInspection?[] productionInspections = new StorageInspection?[2];
    private readonly int[] inspectionAttempts = new int[2];
    private readonly bool[] inspectionAccepted = new bool[2];
    private int inspectionPending;
    private TimeSpan lastInspectionRequest = TimeSpan.MinValue / 2;
    private int inspectionsMatch = -1;
    private int identityMatch = -1;
    private bool comparisonRecorded;

    public LifecyclePlaytestPlugin(PluginHost host)
    {
        // All guard checks and the first report write precede any engine access.
        configuration = ReadAndValidateConfiguration();
        events.Enqueue(new Event("constructed", DateTimeOffset.UtcNow));
        WriteResult();
        timer = new Timer(_ => QueueTick(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1));
    }

    private static Configuration ReadAndValidateConfiguration()
    {
        var supplied = Environment.GetEnvironmentVariable("IF_R00_PLAYTEST_CONFIG");
        if (string.IsNullOrWhiteSpace(supplied) || !Path.IsPathRooted(supplied))
            throw new InvalidOperationException("Playtest guard: explicit configuration required.");
        var configPath = Path.GetFullPath(supplied);
        var directory = Path.GetDirectoryName(configPath)
            ?? throw new InvalidOperationException("Playtest guard: configuration directory missing.");
        var runDirectory = new DirectoryInfo(directory);
        if (!Guid.TryParse(runDirectory.Name, out var directoryId) ||
            runDirectory.Parent?.Name != "se2-playtests" ||
            runDirectory.Parent.Parent?.Name != "artifacts")
            throw new InvalidOperationException("Playtest guard: disposable directory required.");
        RejectReparseAncestors(configPath);
        var marker = Path.Combine(directory, "disposable.marker");
        RejectReparseAncestors(marker);
        if (!File.Exists(marker) || !Guid.TryParse(File.ReadAllText(marker).Trim(), out var markerId) ||
            markerId != directoryId)
            throw new InvalidOperationException("Playtest guard: matching disposable marker required.");

        var input = JsonSerializer.Deserialize<InputConfiguration>(File.ReadAllText(configPath))
            ?? throw new InvalidOperationException("Playtest guard: invalid configuration.");
        if (!Guid.TryParse(input.RunId, out var runId) || runId != directoryId ||
            string.IsNullOrWhiteSpace(input.AppDataPath) || string.IsNullOrWhiteSpace(input.ResultPath))
            throw new InvalidOperationException("Playtest guard: configuration mismatch.");
        var appData = Path.GetFullPath(input.AppDataPath);
        var result = Path.GetFullPath(input.ResultPath);
        if (!SamePath(appData, Path.Combine(directory, "appdata")) ||
            !SamePath(result, Path.Combine(directory, "driver-result.json")))
            throw new InvalidOperationException("Playtest guard: private data and result paths required.");
        RejectReparseAncestors(appData);
        RejectReparseAncestors(result);
        RejectReparseAncestors(result + ".tmp");

        var content = input.Content ?? "EmptyWorld";
        if (!AllowedContent.Contains(content, StringComparer.Ordinal))
            throw new InvalidOperationException("Playtest guard: unsupported content world.");
        var arguments = Environment.GetCommandLineArgs();
        if (!arguments.Contains("-allowMultiple", StringComparer.Ordinal) ||
            !arguments.Contains("-hiddenWindow", StringComparer.Ordinal) ||
            !arguments.Contains("-startContent:" + content, StringComparer.Ordinal) ||
            arguments.Count(a => a.StartsWith("-startContent:", StringComparison.Ordinal)) != 1)
            throw new InvalidOperationException("Playtest guard: isolated content-world arguments required.");
        var appDataArguments = arguments.Where(a => a.StartsWith("-appData:", StringComparison.Ordinal)).ToArray();
        if (appDataArguments.Length != 1 ||
            !SamePath(Path.GetFullPath(appDataArguments[0]["-appData:".Length..].Trim('"')), appData))
            throw new InvalidOperationException("Playtest guard: isolated appData argument required.");
        var timeoutSeconds = input.TimeoutSeconds ?? 120;
        if (timeoutSeconds is < 20 or > 3600)
            throw new InvalidOperationException("Playtest guard: timeout out of range.");
        var menu = (input.Transition ?? "menu") switch
        {
            "menu" => true,
            "unload" => false,
            _ => throw new InvalidOperationException("Playtest guard: transition must be menu or unload.")
        };
        var storageBlock = string.IsNullOrWhiteSpace(input.StorageBlock) ? null : input.StorageBlock.Trim();
        if (storageBlock is { Length: > 200 })
            throw new InvalidOperationException("Playtest guard: storage block filter too long.");
        return new Configuration(runId.ToString("N"), appData, result, TimeSpan.FromSeconds(timeoutSeconds), menu,
            content, storageBlock, input.RequireStorage ?? false);
    }

    private static bool SamePath(string left, string right) =>
        string.Equals(left.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            right.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private static void RejectReparseAncestors(string path)
    {
        for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Playtest guard: physical paths required.");
        }
    }

    private void QueueTick()
    {
        if (Volatile.Read(ref disposed) != 0) return;
        // Watchdog covers the cycle only; a slow exit after completion is the controller's concern.
        if (elapsed.Elapsed >= configuration.Timeout && Volatile.Read(ref completed) == 0 &&
            Volatile.Read(ref exitRequested) == 0)
            MarkFailure(nameof(TimeoutException));
        if (Interlocked.CompareExchange(ref queued, 1, 0) != 0) return;
        var submitted = false;
        try
        {
            if (!VRageCore.HasValue) return;
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                try
                {
                    if (Volatile.Read(ref disposed) == 0) Tick();
                }
                catch (Exception ex)
                {
                    MarkFailure(ex.GetType().Name);
                    try { RequestExit(); }
                    catch (Exception exitError) { MarkFailure(exitError.GetType().Name); }
                }
                finally { Interlocked.Exchange(ref queued, 0); }
            });
            submitted = true;
        }
        catch (Exception ex) { MarkFailure(ex.GetType().Name); }
        finally
        {
            if (!submitted) Interlocked.Exchange(ref queued, 0);
        }
    }

    // Engine queue only. Never inspect or control another process/session.
    private void Tick()
    {
        if (!engineSeen)
        {
            engineSeen = true;
            Record("engineCallback");
        }
        if (Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject is not GameCoreScene scene) return;
        app ??= scene.Engine.Components.OfType<IGameApp>().SingleOrDefault();
        if (app is null) return;
        if (Volatile.Read(ref failureType) is not null)
        {
            RequestExit();
            return;
        }

        var clientEntity = scene.GameClient;
        var client = clientEntity?.TryGet<WorldSessionComponent>()?.OwnedSession;
        var server = scene.GameServer?.TryGet<WorldSessionComponent>()?.OwnedSession;
        if (server is null)
        {
            foreach (Entity candidate in scene.Entities)
            {
                if (ReferenceEquals(candidate, clientEntity)) continue;
                var session = candidate.TryGet<WorldSessionComponent>()?.OwnedSession;
                if (session is null || ReferenceEquals(session, client)) continue;
                server = session;
                break;
            }
        }
        var attached = client is not null && server is not null;
        var detached = client is null && server is null;
        var mode = configuration.MenuTransition ? "Menu" : "Unload";
        switch ((Phase)Volatile.Read(ref phase))
        {
            case Phase.AwaitInitialAttachment when attached:
                stableClient = client;
                stableServer = server;
                ChangePhase(Phase.InitialAttachmentSettling, "initialAttached");
                break;
            case Phase.InitialAttachmentSettling:
                RequireStableAttachment(client, server);
                if (!InspectionReady(scene, server!, 0)) break;
                if (PhaseAge >= ReturnAfter && RequestReturn(scene, "first" + mode + "Requested"))
                    Volatile.Write(ref phase, (int)Phase.AwaitFirstReturn);
                break;
            case Phase.AwaitFirstReturn when Returned(scene, detached):
                ChangePhase(Phase.FirstReturnSettling, configuration.MenuTransition ? "firstMenuReached" : "firstDetached");
                break;
            case Phase.FirstReturnSettling:
                RequireReturned(scene, detached);
                if (PhaseAge >= TimeSpan.FromSeconds(3))
                {
                    ChangePhase(Phase.AwaitReload, "reloadRequested");
                    _ = ReloadAsync(app);
                }
                break;
            case Phase.AwaitReload:
                if (Volatile.Read(ref loadFailureType) is { } error)
                {
                    MarkFailure(error);
                    RequestExit();
                    break;
                }
                if (Volatile.Read(ref loadCompleted) == 0) break;
                if (!reloadCompletionRecorded)
                {
                    reloadCompletionRecorded = true;
                    Record("reloadCompleted");
                }
                if (attached)
                {
                    stableClient = client;
                    stableServer = server;
                    ChangePhase(Phase.SecondAttachmentSettling, "secondAttached");
                }
                break;
            case Phase.SecondAttachmentSettling:
                RequireStableAttachment(client, server);
                if (!InspectionReady(scene, server!, 1)) break;
                CompareInspections();
                if (PhaseAge >= ReturnAfter && RequestReturn(scene, "second" + mode + "Requested"))
                    Volatile.Write(ref phase, (int)Phase.AwaitSecondReturn);
                break;
            case Phase.AwaitSecondReturn when Returned(scene, detached):
                ChangePhase(Phase.SecondReturnSettling, configuration.MenuTransition ? "secondMenuReached" : "secondDetached");
                break;
            case Phase.SecondReturnSettling:
                RequireReturned(scene, detached);
                if (PhaseAge >= TimeSpan.FromSeconds(3))
                {
                    Volatile.Write(ref completed, 1);
                    Record("completed");
                    RequestExit();
                }
                break;
        }
    }

    // DEV-002a: read-only storage inspection per loaded world, on the retail GameServer session's
    // own scene thread (StorageInspector). Content worlds stream grids in after load, so with
    // RequireStorage the inspection repeats every 2 s (up to 60 s) until the selector matches.
    // Returns true only after the driver and any opted-in production probe have completed.
    private bool InspectionReady(GameCoreScene scene, Session server, int index)
    {
        if (Volatile.Read(ref inspectionPending) != 0) return false;
        var done = Volatile.Read(ref inspections[index]);
        if (done is not null)
        {
            if (done.Failure is not null) throw new InvalidOperationException("Storage inspection failed.");
            if (!configuration.RequireStorage || done.Selected is not null)
            {
                if (!inspectionAccepted[index])
                {
                    inspectionAccepted[index] = true;
                    Record(index == 0 ? "firstInspectionAccepted" : "secondInspectionAccepted");
                }
                return ProductionInspectionReady(server, index);
            }
            if (PhaseAge >= TimeSpan.FromSeconds(60))
                throw new InvalidOperationException("No storage block selected.");
        }
        if (PhaseAge < TimeSpan.FromSeconds(2) || elapsed.Elapsed - lastInspectionRequest < TimeSpan.FromSeconds(2))
            return false;
        var gameServer = scene.GameServer?.TryGet<WorldSessionComponent>()?.OwnedSession;
        if (!ReferenceEquals(gameServer, server))
            throw new InvalidOperationException("Server candidate is not the GameServer session.");
        lastInspectionRequest = elapsed.Elapsed;
        if (inspectionAttempts[index]++ == 0)
            Record(index == 0 ? "firstInspectionRequested" : "secondInspectionRequested");
        Volatile.Write(ref inspectionPending, 1);
        StorageInspector.Schedule(server, configuration.StorageBlock, result =>
        {
            Volatile.Write(ref inspections[index], result);
            Volatile.Write(ref inspectionPending, 0);
        });
        return false;
    }

    // Five engine probes are NOT guaranteed to run within nine wall-clock seconds during streaming.
    // Observe the production plugin's actual completion; never trigger it on the driver's behalf.
    private bool ProductionInspectionReady(Session server, int index)
    {
        if (configuration.StorageBlock is null) return true; // Production is deliberately off.
        var result = LifecyclePlugin.GetCompletedStorageInspection(server);
        if (result is null)
        {
            if (PhaseAge >= TimeSpan.FromSeconds(60))
            {
                Record(index == 0 ? "firstProductionInspectionWaitTimedOut" : "secondProductionInspectionWaitTimedOut");
                throw new TimeoutException("Production inspection did not complete in the bounded wait.");
            }
            return false;
        }
        if (productionInspections[index] is null)
        {
            productionInspections[index] = result;
            Record(index == 0 ? "firstProductionInspectionCompleted" : "secondProductionInspectionCompleted");
        }
        if (result.Failure is not null || !result.OnServerSceneThread ||
            (configuration.RequireStorage && result.Selected is null))
            throw new InvalidOperationException("Production inspection failed or did not select the required target.");
        return true;
    }

    // Observation only. Retail content worlds are placed procedurally per load (grid world positions
    // differ) and encounter loot is rolled per load, so a fresh content reload is not expected to
    // reproduce identity or contents. Stable identity needs a save/reload test (not done here).
    private void CompareInspections()
    {
        if (comparisonRecorded) return;
        comparisonRecorded = true;
        var first = inspections[0]!.Selected;
        var second = inspections[1]!.Selected;
        var identity = first is null ? second is null :
            second is not null && first.Key == second.Key &&
            first.InventoryDefinitionId == second.InventoryDefinitionId &&
            first.LootGenerated == second.LootGenerated;
        var contents = identity && (first is null || first.Items.SequenceEqual(second!.Items));
        Volatile.Write(ref identityMatch, identity ? 1 : 0);
        Volatile.Write(ref inspectionsMatch, contents ? 1 : 0);
        Record(identity ? "identityMatched" : "identityDiffered");
        Record(contents ? "contentsMatched" : "contentsDiffered");
    }

    // Menu mode uses the ordinary main-menu transition (IGameApp.Disconnect). Unload mode tears
    // down the sessions without building a menu.
    private bool RequestReturn(GameCoreScene scene, string eventName)
    {
        if (!configuration.MenuTransition)
        {
            phaseStarted = elapsed.Elapsed;
            Record(eventName);
            app!.Unload();
            return true;
        }
        // Disconnect throws from an async void method if another transition is still running.
        if (IsTransitioning()) return false;
        menuBeforeReturn = scene.MainMenu;
        reachedMenu = null;
        phaseStarted = elapsed.Elapsed;
        Record(eventName);
        app!.Disconnect();
        return true;
    }

    // Menu completion signal: sessions gone, a NEW main-menu entity installed by this transition,
    // and the game's own transition flag cleared (it is cleared after "Disconnect() - END").
    private bool Returned(GameCoreScene scene, bool detached)
    {
        if (!detached) return false;
        if (!configuration.MenuTransition) return true;
        var menu = scene.MainMenu;
        if (menu is null || ReferenceEquals(menu, menuBeforeReturn) || IsTransitioning()) return false;
        reachedMenu = menu;
        return true;
    }

    private void RequireReturned(GameCoreScene scene, bool detached)
    {
        RequireDetachment(detached);
        if (configuration.MenuTransition && !ReferenceEquals(scene.MainMenu, reachedMenu))
            throw new InvalidOperationException("Playtest main menu changed before its settle interval.");
    }

    // Read-only reflection over the retail GameAppComponent's private transition flag. Test-only.
    private bool IsTransitioning()
    {
        if (transitionFlag is null || transitionFlagIsSet is null)
        {
            transitionFlag = app!.GetType().GetField("_isTransitioning", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException("GameAppComponent transition flag not found.");
            transitionFlagIsSet = transitionFlag.FieldType.GetProperty("IsSet")
                ?? throw new MissingMemberException("Transition flag IsSet not found.");
        }
        return (bool)transitionFlagIsSet.GetValue(transitionFlag.GetValue(app))!;
    }

    private TimeSpan PhaseAge => elapsed.Elapsed - phaseStarted;

    // A minimum settle interval only; ProductionInspectionReady supplies the actual completion gate.
    private static readonly TimeSpan ReturnAfter = TimeSpan.FromSeconds(9);

    private void ChangePhase(Phase next, string eventName)
    {
        Volatile.Write(ref phase, (int)next);
        phaseStarted = elapsed.Elapsed;
        Record(eventName);
    }

    private void RequireStableAttachment(Session? client, Session? server)
    {
        if (!ReferenceEquals(client, stableClient) || !ReferenceEquals(server, stableServer))
            throw new InvalidOperationException("Playtest attachment changed before its settle interval.");
    }

    private static void RequireDetachment(bool detached)
    {
        if (!detached) throw new InvalidOperationException("Playtest session reappeared unexpectedly.");
    }

    private async SystemTask ReloadAsync(IGameApp game)
    {
        try
        {
            await game.LoadGameAsync(new WorldLoadArgs
            {
                SaveId = SaveHelper.GetContentSaveId(configuration.Content),
                OverrideDisplayName = "IF-R00-Disposable-" + configuration.RunId,
                EnableAutosave = false,
                // Leave PlayMission unset like the -startContent path. An explicit false switches
                // the content world into mission editing, which logs a vanilla missing-localization
                // warning ("Mode: Editing"); any warning makes the Release DiagnosticReporter throw
                // inside VRageCore.Dispose, before plugins are disposed.
                SkipDebugMenuWarning = true,
                SkipNewerSaveWarning = true
            });
            Volatile.Write(ref loadCompleted, 1);
        }
        catch (Exception ex) { Interlocked.CompareExchange(ref loadFailureType, ex.GetType().Name, null); }
    }

    private void MarkFailure(string type)
    {
        if (Volatile.Read(ref disposed) != 0 ||
            Interlocked.CompareExchange(ref failureType, type, null) is not null) return;
        try { Record("failed"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void RequestExit()
    {
        if (app is null || Interlocked.Exchange(ref exitRequested, 1) != 0) return;
        Volatile.Write(ref phase, (int)Phase.ExitRequested);
        try { Record("exitRequested"); }
        finally { app.ExitGame(); }
    }

    private void Record(string name)
    {
        lock (fileGate)
        {
            events.Enqueue(new Event(name, DateTimeOffset.UtcNow));
            WriteResult();
        }
    }

    private void WriteResult()
    {
        var report = new
        {
            schemaVersion = 1,
            runId = configuration.RunId,
            runtime = Environment.Version.ToString(),
            processId = Environment.ProcessId,
            phase = ((Phase)Volatile.Read(ref phase)).ToString(),
            completed = Volatile.Read(ref completed) != 0,
            failureType = Volatile.Read(ref failureType),
            disposed = Volatile.Read(ref disposed) != 0,
            content = configuration.Content,
            storageBlockFilter = configuration.StorageBlock,
            identityMatch = Volatile.Read(ref identityMatch) switch { 1 => (bool?)true, 0 => false, _ => null },
            inspectionsMatch = Volatile.Read(ref inspectionsMatch) switch { 1 => (bool?)true, 0 => false, _ => null },
            inspectionAttempts = inspectionAttempts.ToArray(),
            inspections = inspections.ToArray(),
            productionInspections = productionInspections.ToArray(),
            events = events.ToArray()
        };
        var temporary = configuration.ResultPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(report, JsonOptions), new UTF8Encoding(false));
        File.Move(temporary, configuration.ResultPath, overwrite: true);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        timer.Dispose();
        try { Record("driverDisposed"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
