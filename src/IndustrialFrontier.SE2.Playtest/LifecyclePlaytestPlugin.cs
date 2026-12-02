using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Plugins;
using Keen.VRage.Core.Worlds;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Filesystem.StorageManagers;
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

    // Reload: content -> menu -> content again (DEV-002a).
    // Save: content -> inspect -> manual save to IF-R00-<runId> -> inspect -> menu -> load that save -> inspect.
    // LoadSave: a separate process started with -start:<save> -> inspect -> compare with a baseline from the saving process.
    private enum Flow { Reload, Save, LoadSave }

    private sealed record Configuration(string RunId, string AppDataPath, string ResultPath, TimeSpan Timeout, bool MenuTransition,
        string Content, string? StorageBlock, bool RequireStorage, Flow Flow, string? SaveName, StorageCandidate? Baseline);

    private static readonly Regex DisposableSaveName = new("^IF-R00-[0-9a-f]{32}$", RegexOptions.CultureInvariant);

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
        [property: JsonPropertyName("requireStorage")] bool? RequireStorage,
        [property: JsonPropertyName("flow")] string? Flow,
        [property: JsonPropertyName("saveName")] string? SaveName,
        [property: JsonPropertyName("baseline")] StorageCandidate? Baseline);
    private sealed record Event(string Phase, DateTimeOffset Utc);

    // The cross-process baseline is a camelCase StorageCandidate copied from process A's report.
    private static readonly JsonSerializerOptions InputJsonOptions = new() { PropertyNameCaseInsensitive = true };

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
    // 0 = first load, 1 = after the disposable save (Save flow), 2 = second load.
    private static readonly string[] InspectionNames = ["firstLoad", "afterSave", "secondLoad"];
    private readonly StorageInspection?[] inspections = new StorageInspection?[3];
    private readonly StorageInspection?[] productionInspections = new StorageInspection?[3];
    private readonly int[] inspectionAttempts = new int[3];
    private readonly bool[] inspectionAccepted = new bool[3];
    private readonly TimeSpan[] inspectionStarted = new TimeSpan[3];
    private int inspectionPending;
    private TimeSpan lastInspectionRequest = TimeSpan.MinValue / 2;
    private int inspectionsMatch = -1;
    private int identityMatch = -1;
    private int persisted = -1;
    private readonly ConcurrentDictionary<string, StorageComparison> comparisons = new();
    private DisposableSave.Outcome? saveOutcome;
    private int savePending;
    private int saveAttempts;
    private bool saveAccepted;
    private TimeSpan lastSaveRequest = TimeSpan.MinValue / 2;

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

        var input = JsonSerializer.Deserialize<InputConfiguration>(File.ReadAllText(configPath), InputJsonOptions)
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
        var flow = (input.Flow ?? "reload") switch
        {
            "reload" => Flow.Reload,
            "save" => Flow.Save,
            "loadSave" => Flow.LoadSave,
            _ => throw new InvalidOperationException("Playtest guard: flow must be reload, save or loadSave.")
        };
        var saveName = input.SaveName;
        var arguments = Environment.GetCommandLineArgs();
        if (!arguments.Contains("-allowMultiple", StringComparer.Ordinal) ||
            !arguments.Contains("-hiddenWindow", StringComparer.Ordinal))
            throw new InvalidOperationException("Playtest guard: isolated hidden-window arguments required.");
        var contentArguments = arguments.Count(a => a.StartsWith("-startContent:", StringComparison.Ordinal));
        var saveArguments = arguments.Where(a => a.StartsWith("-start:", StringComparison.Ordinal)).ToArray();
        if (arguments.Contains("-startLast", StringComparer.Ordinal))
            throw new InvalidOperationException("Playtest guard: -startLast is not allowed.");
        if (flow == Flow.LoadSave)
        {
            // Process B: only a disposable save that the controller copied into this private appData.
            if (saveName is null || !DisposableSaveName.IsMatch(saveName) || contentArguments != 0 ||
                saveArguments.Length != 1 || saveArguments[0] != "-start:" + saveName)
                throw new InvalidOperationException("Playtest guard: isolated disposable-save arguments required.");
            if (input.Baseline is null || input.RequireStorage != true ||
                !string.Equals(input.StorageBlock, input.Baseline.Key, StringComparison.Ordinal))
                throw new InvalidOperationException("Playtest guard: a baseline selected by its exact key is required.");
        }
        else
        {
            if (saveArguments.Length != 0 || contentArguments != 1 ||
                !arguments.Contains("-startContent:" + content, StringComparer.Ordinal))
                throw new InvalidOperationException("Playtest guard: isolated content-world arguments required.");
            if (flow == Flow.Save && (saveName != "IF-R00-" + runId.ToString("N") || input.RequireStorage != true))
                throw new InvalidOperationException("Playtest guard: the save flow writes only IF-R00-<runId> and requires storage.");
            if (flow == Flow.Reload && saveName is not null)
                throw new InvalidOperationException("Playtest guard: the reload flow does not save.");
        }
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
            content, storageBlock, input.RequireStorage ?? false, flow, saveName, input.Baseline);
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
                if (configuration.Flow == Flow.Save)
                {
                    if (!SaveReady(scene, server!) || !InspectionReady(scene, server!, 1)) break;
                    Compare("firstLoadVsAfterSave", inspections[0]!.Selected, inspections[1]!.Selected);
                }
                if (configuration.Flow == Flow.LoadSave)
                    Compare("baselineVsLoadedSave", configuration.Baseline, inspections[0]!.Selected, primary: true);
                if (PhaseAge >= ReturnAfter && RequestReturn(scene, "first" + mode + "Requested"))
                    Volatile.Write(ref phase, (int)Phase.AwaitFirstReturn);
                break;
            case Phase.AwaitFirstReturn when Returned(scene, detached):
                ChangePhase(Phase.FirstReturnSettling, configuration.MenuTransition ? "firstMenuReached" : "firstDetached");
                break;
            case Phase.FirstReturnSettling:
                RequireReturned(scene, detached);
                if (PhaseAge >= TimeSpan.FromSeconds(3) && configuration.Flow == Flow.LoadSave)
                {
                    Volatile.Write(ref completed, 1);
                    Record("completed");
                    RequestExit();
                    break;
                }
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
                if (!InspectionReady(scene, server!, 2)) break;
                if (configuration.Flow == Flow.Save)
                {
                    Compare("firstLoadVsLoadedSave", inspections[0]!.Selected, inspections[2]!.Selected);
                    Compare("afterSaveVsLoadedSave", inspections[1]!.Selected, inspections[2]!.Selected, primary: true);
                }
                else
                    Compare("firstLoadVsSecondLoad", inspections[0]!.Selected, inspections[2]!.Selected, primary: true);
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
    // Returns true once an accepted result is recorded.
    private bool InspectionReady(GameCoreScene scene, Session server, int index)
    {
        if (Volatile.Read(ref inspectionPending) != 0) return false;
        var name = InspectionNames[index];
        var done = Volatile.Read(ref inspections[index]);
        if (done is not null)
        {
            if (done.Failure is not null) throw new InvalidOperationException("Storage inspection failed.");
            if (!configuration.RequireStorage || done.Selected is not null)
            {
                if (!inspectionAccepted[index])
                {
                    inspectionAccepted[index] = true;
                    Record(name + "InspectionAccepted");
                }
                return ProductionInspectionReady(server, index);
            }
            if (elapsed.Elapsed - inspectionStarted[index] >= TimeSpan.FromSeconds(60))
                throw new InvalidOperationException("No storage block selected.");
        }
        if (PhaseAge < TimeSpan.FromSeconds(2) || elapsed.Elapsed - lastInspectionRequest < TimeSpan.FromSeconds(2))
            return false;
        var gameServer = scene.GameServer?.TryGet<WorldSessionComponent>()?.OwnedSession;
        if (!ReferenceEquals(gameServer, server))
            throw new InvalidOperationException("Server candidate is not the GameServer session.");
        lastInspectionRequest = elapsed.Elapsed;
        if (inspectionAttempts[index]++ == 0)
        {
            inspectionStarted[index] = elapsed.Elapsed;
            Record(name + "InspectionRequested");
        }
        Volatile.Write(ref inspectionPending, 1);
        StorageInspector.Schedule(server, Selector(index), result =>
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
                Record(InspectionNames[index] + "ProductionInspectionWaitTimedOut");
                throw new TimeoutException("Production inspection did not complete in the bounded wait.");
            }
            return false;
        }
        if (productionInspections[index] is null)
        {
            productionInspections[index] = result;
            Record(InspectionNames[index] + "ProductionInspectionCompleted");
        }
        if (!ProductionMatches(result, inspections[index]!, configuration.RequireStorage))
            throw new InvalidOperationException("Production inspection failed or did not select the required target.");
        return true;
    }

    // Shared with hosted tests: the driver cannot turn a missing, failed or different-target
    // production result into a pass. AfterSave reuses the session's one production result;
    // its own driver inspection remains a separate fresh read.
    internal static bool ProductionMatches(StorageInspection? production, StorageInspection driver, bool requireStorage) =>
        production is not null && production.Failure is null && production.OnServerSceneThread &&
        driver.Failure is null && driver.OnServerSceneThread &&
        (!requireStorage || (production.Selected is not null && driver.Selected is not null &&
            string.Equals(production.Selected.Key, driver.Selected.Key, StringComparison.Ordinal)));

    // Save flow: after the first selection, follow that exact block. The Reload flow keeps the
    // configured selector because a fresh content load re-places most grids.
    private string? Selector(int index) =>
        index > 0 && configuration.Flow == Flow.Save && inspections[0]?.Selected is { } first
            ? first.Key
            : configuration.StorageBlock;

    // Save flow: one manual save to IF-R00-<runId> in the private appData, retried only while
    // another save (an autosave) is in progress. Accepted only on Success plus existence.
    private bool SaveReady(GameCoreScene scene, Session server)
    {
        if (saveAccepted) return true;
        if (Volatile.Read(ref savePending) != 0) return false;
        var outcome = Volatile.Read(ref saveOutcome);
        if (outcome is not null)
        {
            if (outcome.Failure is null && outcome.Result == "Success" && outcome.Exists == true && outcome.OnServerSceneThread)
            {
                saveAccepted = true;
                phaseStarted = elapsed.Elapsed;
                Record("saveCompleted");
                return true;
            }
            if (outcome.Failure is not null || outcome.Result != "FailureSaveInProgress" || saveAttempts >= 5)
                throw new InvalidOperationException("Disposable save failed.");
            Volatile.Write(ref saveOutcome, null);
        }
        if (elapsed.Elapsed - lastSaveRequest < TimeSpan.FromSeconds(2)) return false;
        var gameServer = scene.GameServer?.TryGet<WorldSessionComponent>()?.OwnedSession;
        if (!ReferenceEquals(gameServer, server))
            throw new InvalidOperationException("Server candidate is not the GameServer session.");
        lastSaveRequest = elapsed.Elapsed;
        if (saveAttempts++ == 0) Record("saveRequested");
        Volatile.Write(ref savePending, 1);
        DisposableSave.Schedule(server, configuration.SaveName!, result =>
        {
            Volatile.Write(ref saveOutcome, result);
            Volatile.Write(ref savePending, 0);
        });
        return false;
    }

    // Comparisons use StorageIdentity (positional identity; runtime handles observed only).
    // A fresh content reload re-places grids and re-rolls loot, so only save-based comparisons
    // are expected to persist. The primary comparison feeds identityMatch/inspectionsMatch/persisted.
    private void Compare(string name, StorageCandidate? baseline, StorageCandidate? observed, bool primary = false)
    {
        if (comparisons.ContainsKey(name)) return;
        var comparison = StorageIdentity.Compare(baseline, observed);
        comparisons[name] = comparison;
        if (primary)
        {
            Volatile.Write(ref identityMatch, comparison.IdentityMatched ? 1 : 0);
            Volatile.Write(ref inspectionsMatch, comparison.IdentityMatched && comparison.ContentsMatched ? 1 : 0);
            Volatile.Write(ref persisted, comparison.Persisted ? 1 : 0);
        }
        Record(name + (comparison.Persisted ? "Persisted" : comparison.IdentityMatched ? "IdentityMatched" : "Differed"));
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

    // Leaves room for the project plugin's own inspection (5 probes after attach) before leaving.
    // Probes slow down while a freshly started process streams the world in; the single-load
    // LoadSave flow has no inspection retries to absorb that, so it waits longer.
    private TimeSpan ReturnAfter => TimeSpan.FromSeconds(configuration.Flow == Flow.LoadSave ? 25 : 9);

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
            var fromSave = configuration.Flow == Flow.Save;
            await game.LoadGameAsync(new WorldLoadArgs
            {
                // Save flow: load the disposable save written by this process (not the content world).
                SaveId = fromSave ? new ContainerId(configuration.SaveName!) : SaveHelper.GetContentSaveId(configuration.Content),
                OverrideDisplayName = fromSave ? null : "IF-R00-Disposable-" + configuration.RunId,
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
            flow = configuration.Flow.ToString(),
            saveName = configuration.SaveName,
            identityScheme = StorageIdentity.Scheme,
            storageBlockFilter = configuration.StorageBlock,
            saveAttempts,
            save = Volatile.Read(ref saveOutcome),
            persisted = Volatile.Read(ref persisted) switch { 1 => (bool?)true, 0 => false, _ => null },
            comparisons = new SortedDictionary<string, StorageComparison>(comparisons),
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
