using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using HarmonyLib;
using IndustrialFrontier.SE2;
using Keen.VRage.Core.Plugins;
using Keen.VRage.DCS.Builders;
using Keen.Game2.Game.SessionComponents;
using Keen.VRage.Library.Utils;

namespace IndustrialFrontier.SE2.MarkerPlaytest;

/// <summary>
/// A SEPARATE, opt-in, isolated playtest IPlugin. Never packaged into the normal plugin.
/// The normal plugin neither references Harmony nor this assembly.
/// </summary>
public sealed class MarkerProofPlugin : IPlugin, IDisposable
{
    private readonly Harmony? harmony;
    private readonly MethodInfo? patchedMethod;
    private readonly MethodInfo? patchPrefix;
    private static readonly object Gate = new();
    private static MarkerProofConfig? active;
    private static int disposed;
    private static int serverBuilderAttached;

    public MarkerProofPlugin(PluginHost host)
    {
        // No opt-in: do not patch anything or touch game state. Staged by a private
        // fixture only; no game or user saves are modified by simply loading this DLL.
        var path = Environment.GetEnvironmentVariable("IF_R00_MARKER_CONFIG");
        if (string.IsNullOrEmpty(path)) return;
        var cfg = MarkerProofConfig.LoadGuarded(path);
        lock (Gate)
        {
            if (active is not null) throw new InvalidOperationException("Marker probe already active.");
            active = cfg;
            disposed = 0;
            serverBuilderAttached = 0;
            lastReadStatus = null;
            readGeneration++;
        }
        try
        {
            // A hook is necessary before Entity.AsyncInstantiate: the listener cannot be
            // dynamically added after the engine's load-time scan.
            var builderType = typeof(WorldSessionComponent).Assembly.GetExportedTypes()
                .Single(x => x.Name == "GameWorldBuilder" && x.IsClass);
            var target = builderType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(m => m.Name == "CreateBaseGame" && m.GetParameters().Length >= 2 &&
                    m.GetParameters()[0].ParameterType == typeof(EntityBuilder).MakeByRefType() &&
                    m.GetParameters()[1].ParameterType == typeof(bool));
            harmony = new Harmony("industrialfrontier.marker.privatefixture");
            var prefix = typeof(MarkerProofPlugin).GetMethod(nameof(BeforeCreateBaseGame),
                BindingFlags.Static | BindingFlags.NonPublic)!;
            harmony.Patch(target, prefix: new HarmonyMethod(prefix));
            patchedMethod = target;
            patchPrefix = prefix;
            cfg.WriteEvent("hookInstalled", null);
        }
        catch (Exception ex)
        {
            cfg.WriteEvent("hookFailed", ex.GetType().Name);
            lock (Gate) { active = null; }
            throw; // only the disposable test instance can opt in
        }
    }

    // All other paths, including client world builders, remain untouched.
    private static void BeforeCreateBaseGame(ref EntityBuilder __0, bool __1)
    {
        if (!__1) return;
        MarkerProofConfig? cfg;
        lock (Gate) cfg = disposed == 0 ? active : null;
        if (cfg is null) return;
        try
        {
            // Capture a type indexed through ModuleIndexedAttributes before entity creation.
            __0.WithComponent<MarkerProofListener>();
            Interlocked.Increment(ref serverBuilderAttached);
            cfg.WriteEvent("attachedToServerBuilder", null);
        }
        catch (Exception ex)
        {
            cfg.WriteEvent("attachmentFailed", ex.GetType().Name);
            throw; // never silently accept a world without the listener in this private test
        }
    }

    public static int ServerBuilderAttachments => Volatile.Read(ref serverBuilderAttached);
    private static string? lastReadStatus;
    private static long readGeneration;
    public static string? LastReadStatus
    {
        get { lock (Gate) return disposed == 0 ? lastReadStatus : null; }
    }

    internal static long BeginRead()
    {
        lock (Gate)
        {
            if (disposed != 0 || active is null) return -1;
            var ticket = ++readGeneration;
            lastReadStatus = "ReadPending";
            return ticket;
        }
    }

    internal static bool PublishReadStatus(long ticket, string status)
    {
        lock (Gate)
        {
            if (disposed != 0 || active is null || ticket < 0 || ticket != readGeneration)
                return false;
            lastReadStatus = status;
            return true;
        }
    }

#if IF_CONTRACT_TESTS
    internal static void SetForContract(Guid fixture, Guid nonce)
    {
        lock (Gate)
        {
            active = MarkerProofConfig.ForContract(fixture, nonce);
            disposed = 0;
            serverBuilderAttached = 0;
            lastReadStatus = null;
            readGeneration++;
        }
    }

    internal static void ClearForContract()
    {
        lock (Gate) { active = null; disposed = 1; lastReadStatus = null; readGeneration++; }
    }

    internal static void AttachForContract(ref EntityBuilder builder, bool server) =>
        BeforeCreateBaseGame(ref builder, server);
#endif
    public static bool Enabled
    {
        get { lock (Gate) return disposed == 0 && active is not null; }
    }

    internal static MarkerProofConfig? Current
    {
        get { lock (Gate) return disposed == 0 ? active : null; }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref disposed, 1);
        lock (Gate)
        {
            active = null;
            lastReadStatus = null;
            readGeneration++;
        }
        try
        {
            // Remove precisely this test-only prefix, not other plugin patches.
            if (harmony is not null && patchedMethod is not null && patchPrefix is not null)
                harmony.Unpatch(patchedMethod, patchPrefix);
        }
        catch { /* Never propagate test-only cleanup errors to the game shutdown path. */ }
    }
}

/// <summary>
/// Entirely under an isolated disposable run directory. FixtureId and Nonce are intentionally
/// NOT treated as authenticated native world IDs or permission information.
/// </summary>
internal sealed class MarkerProofConfig
{
    private sealed record Input(Guid RunId, Guid FixtureId, Guid Nonce, int SaveSequence);
    private static readonly JsonSerializerOptions Strict = new()
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    public Guid RunId { get; }
    public Guid FixtureId { get; }
    public Guid Nonce { get; }
    public int SaveSequence { get; }
    private readonly string reportFile;
    private readonly object eventGate = new();

    private MarkerProofConfig(Input input, string reportFile)
    {
        RunId = input.RunId;
        FixtureId = input.FixtureId;
        Nonce = input.Nonce;
        SaveSequence = input.SaveSequence;
        this.reportFile = reportFile;
    }

    public static MarkerProofConfig LoadGuarded(string configPath)
    {
        if (!Path.IsPathFullyQualified(configPath)) throw new InvalidOperationException("Absolute private config required.");
        configPath = Path.GetFullPath(configPath);
        var root = Path.GetDirectoryName(configPath)!;
        var parent = Directory.GetParent(root);
        if (Path.GetFileName(configPath) != "marker-probe.json" ||
            !string.Equals(parent?.Name, "se2-playtests", StringComparison.Ordinal) ||
            !string.Equals(parent?.Parent?.Name, "artifacts", StringComparison.Ordinal) ||
            !Guid.TryParseExact(Path.GetFileName(root), "N", out var folderRunId))
            throw new InvalidOperationException("Only an artifacts/se2-playtests/<run-guid>/marker-probe.json fixture is permitted.");

        // Validate all paths separately, including the appData child, not merely
        // the config path's ancestors. A linked appData folder could otherwise
        // silently redirect writes to a personal Steam profile.
        RejectReparseAncestors(configPath);
        var disposableMarker = Path.Combine(root, "disposable.marker");
        var reportFile = Path.Combine(root, "marker-observations.jsonl");
        var appData = Path.GetFullPath(Path.Combine(root, "appdata"));
        RejectReparseAncestors(disposableMarker);
        RejectReparseAncestors(reportFile);
        RejectReparseAncestors(appData);
        if (!Directory.Exists(appData))
            throw new InvalidOperationException("Private appData directory must already exist.");
        var input = JsonSerializer.Deserialize<Input>(File.ReadAllText(configPath), Strict)
            ?? throw new InvalidOperationException("Invalid private marker config.");
        if (input.RunId != folderRunId) throw new InvalidOperationException("Marker run directory mismatch.");
        _ = MarkerFixtureCodec.New(input.FixtureId, input.Nonce, input.SaveSequence);
        if (!Guid.TryParseExact(File.ReadAllText(disposableMarker).Trim(),
                "N", out var markerRunId) || markerRunId != folderRunId)
            throw new InvalidOperationException("Disposable run marker mismatch.");

        var args = Environment.GetCommandLineArgs();
        var starts = args.Where(a => a.StartsWith("-startContent:", StringComparison.Ordinal) ||
            a.StartsWith("-start:", StringComparison.Ordinal) ||
            a.Equals("-startLast", StringComparison.Ordinal)).ToArray();
        if (!args.Contains("-allowMultiple", StringComparer.Ordinal) ||
            !args.Contains("-hiddenWindow", StringComparer.Ordinal) ||
            !args.Contains("-forceDisableCrashReporting", StringComparer.Ordinal) ||
            starts.Length != 1 ||
            !(starts[0] == "-startContent:EmptyWorld" ||
                (starts[0].StartsWith("-start:IF-R00-", StringComparison.Ordinal) &&
                 starts[0].Length == "-start:IF-R00-".Length + 32 &&
                 starts[0]["-start:IF-R00-".Length..].All(Uri.IsHexDigit))) ||
            args.Count(a => a.StartsWith("-appData:", StringComparison.Ordinal)) != 1 ||
            !args.Where(a => a.StartsWith("-appData:", StringComparison.Ordinal)).Any(a =>
                string.Equals(Path.GetFullPath(a["-appData:".Length..].Trim('"')), appData,
                    StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Marker probe requires the exact guarded private game launch.");
        return new MarkerProofConfig(input, reportFile);
    }

    private static void RejectReparseAncestors(string path)
    {
        for (string? scan = path; scan is not null; scan = Path.GetDirectoryName(scan))
        {
            if ((File.Exists(scan) || Directory.Exists(scan)) &&
                (File.GetAttributes(scan) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Marker probe paths must be physical.");
            if (Path.GetDirectoryName(scan) is null) break;
        }
    }

#if IF_CONTRACT_TESTS
    internal static MarkerProofConfig ForContract(Guid fixture, Guid nonce) =>
        new(new Input(Guid.NewGuid(), fixture, nonce, 1),
            Path.Combine(Path.GetTempPath(), "if-marker-test-" + Guid.NewGuid().ToString("N") + ".jsonl"));
#endif

    internal byte[] Capture() => MarkerFixtureCodec.Freeze(
        MarkerFixtureCodec.New(FixtureId, Nonce, SaveSequence));

    internal void WriteEvent(string phase, string? errorType)
    {
        try
        {
            lock (eventGate)
            {
                // Diagnostic only, never a persistence ledger and never inside a game save.
                var data = JsonSerializer.Serialize(new
                {
                    phase, errorType, runId = RunId.ToString("N"),
                    fixtureId = FixtureId.ToString("N"),
                    saveSequence = SaveSequence,
                    utc = DateTimeOffset.UtcNow
                });
                File.AppendAllText(reportFile, data + Environment.NewLine);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
