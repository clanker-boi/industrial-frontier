using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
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
        AwaitFirstDetachment,
        FirstDetachmentSettling,
        AwaitReload,
        SecondAttachmentSettling,
        AwaitSecondDetachment,
        SecondDetachmentSettling,
        ExitRequested
    }

    private sealed record Configuration(string RunId, string AppDataPath, string ResultPath, TimeSpan Timeout);
    private sealed record InputConfiguration(
        [property: JsonPropertyName("runId")] string? RunId,
        [property: JsonPropertyName("appDataPath")] string? AppDataPath,
        [property: JsonPropertyName("resultPath")] string? ResultPath,
        [property: JsonPropertyName("timeoutSeconds")] int? TimeoutSeconds);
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

        var arguments = Environment.GetCommandLineArgs();
        if (!arguments.Contains("-allowMultiple", StringComparer.Ordinal) ||
            !arguments.Contains("-hiddenWindow", StringComparer.Ordinal) ||
            !arguments.Contains("-startContent:EmptyWorld", StringComparer.Ordinal))
            throw new InvalidOperationException("Playtest guard: isolated EmptyWorld arguments required.");
        var appDataArguments = arguments.Where(a => a.StartsWith("-appData:", StringComparison.Ordinal)).ToArray();
        if (appDataArguments.Length != 1 ||
            !SamePath(Path.GetFullPath(appDataArguments[0]["-appData:".Length..].Trim('"')), appData))
            throw new InvalidOperationException("Playtest guard: isolated appData argument required.");
        var timeoutSeconds = input.TimeoutSeconds ?? 120;
        if (timeoutSeconds is < 20 or > 3600)
            throw new InvalidOperationException("Playtest guard: timeout out of range.");
        return new Configuration(runId.ToString("N"), appData, result, TimeSpan.FromSeconds(timeoutSeconds));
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
        switch ((Phase)Volatile.Read(ref phase))
        {
            case Phase.AwaitInitialAttachment when attached:
                stableClient = client;
                stableServer = server;
                ChangePhase(Phase.InitialAttachmentSettling, "initialAttached");
                break;
            case Phase.InitialAttachmentSettling:
                RequireStableAttachment(client, server);
                if (PhaseAge >= TimeSpan.FromSeconds(5))
                {
                    ChangePhase(Phase.AwaitFirstDetachment, "firstUnloadRequested");
                    app.Unload();
                }
                break;
            case Phase.AwaitFirstDetachment when detached:
                ChangePhase(Phase.FirstDetachmentSettling, "firstDetached");
                break;
            case Phase.FirstDetachmentSettling:
                RequireDetachment(detached);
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
                if (PhaseAge >= TimeSpan.FromSeconds(5))
                {
                    ChangePhase(Phase.AwaitSecondDetachment, "secondUnloadRequested");
                    app.Unload();
                }
                break;
            case Phase.AwaitSecondDetachment when detached:
                ChangePhase(Phase.SecondDetachmentSettling, "secondDetached");
                break;
            case Phase.SecondDetachmentSettling:
                RequireDetachment(detached);
                if (PhaseAge >= TimeSpan.FromSeconds(3))
                {
                    Volatile.Write(ref completed, 1);
                    Record("completed");
                    RequestExit();
                }
                break;
        }
    }

    private TimeSpan PhaseAge => elapsed.Elapsed - phaseStarted;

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
                SaveId = SaveHelper.GetContentSaveId("EmptyWorld"),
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
