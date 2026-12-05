using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Library.Filesystem.StorageManagers;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.EngineComponents;

namespace IndustrialFrontier.SE2.LedgerDriver;

/// <summary>
/// Opt-in (FrameHistory) visual evidence for a guarded run: the renderer's own frame-history ring
/// (docs/development/DEBUG-INTERACTION.md, "Frame-history GIFs"). At world load it calls RenderSystem.SetFrameHistoryEnabled(true); on request it
/// calls DumpFrameHistoryAnim into TempStorageManager, i.e. &lt;-appData&gt;/Temp/FrameHistory/if-&lt;pid&gt;-&lt;name&gt;.gif. The ring
/// holds downsampled frames of the game's final composited render target (about 10 s at 512 wide), so a GIF never contains
/// the desktop or another window. The encode is asynchronous; the engine's Render12 log line
/// "[FrameHistory] Wrote N-frame GIF (WxH) to &lt;path&gt;" marks a finished file. Public API only: no patching, no reflection.
/// The runner's end-of-case request (frame-history-end.request) dumps "end"; the Visual panel probe dumps named points.
/// Observations: frameHistoryEnabled, gifRequested, frameHistoryError.
/// </summary>
internal sealed class LedgerFrameHistory(LedgerDriverConfig cfg) : ILedgerUiProbe
{
    public const string FolderName = "FrameHistory";
    public const string EndName = "end";
    private const string WroteMarker = "[FrameHistory] Wrote ";
    private const string NoFramesMarker = "[FrameHistory] No frames captured yet";
    private const string IgnoredMarker = "DumpFrameHistoryAnim ignored";
    private static LedgerFrameHistory? active;

    private readonly object gate = new();
    private readonly HashSet<string> requested = new(StringComparer.Ordinal);
    private Timer? timer;
    private int queued;
    private int disposed;
    private bool enabled;
    private bool endRequested;

    /// <summary>The process's one recorder, for the Visual panel probe.</summary>
    public static LedgerFrameHistory? Active => Volatile.Read(ref active);

    public bool Enabled { get { lock (gate) return enabled; } }

    public void Start()
    {
        lock (gate)
        {
            if (timer is not null || Volatile.Read(ref disposed) != 0) return;
            Interlocked.CompareExchange(ref active, this, null);
            timer = new Timer(_ => Queue(), null, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));
        }
    }

    private void Queue()
    {
        if (Volatile.Read(ref disposed) != 0 || Interlocked.CompareExchange(ref queued, 1, 0) != 0) return;
        var submitted = false;
        try
        {
            if (!VRageCore.HasValue) return;
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                try { if (Volatile.Read(ref disposed) == 0) Tick(); }
                catch (Exception ex) { Error(ex.GetType().Name, "tick"); }
                finally { Interlocked.Exchange(ref queued, 0); }
            });
            submitted = true;
        }
        catch (Exception ex) { Error(ex.GetType().Name, "dispatch"); }
        finally { if (!submitted) Interlocked.Exchange(ref queued, 0); }
    }

    // Engine update queue.
    private void Tick()
    {
        lock (gate)
        {
            if (!enabled)
            {
                // World load: the loaded server session exists (the same lookup as the withheld-save path).
                if (Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject is not GameCoreScene scene ||
                    scene.GameServer?.TryGet<WorldSessionComponent>()?.OwnedSession is null) return;
                var render = EngineComponent.TryGet<RenderEngineComponent>();
                if (render is null) return;
                render.RenderContracts.GetRenderSystem().SetFrameHistoryEnabled(true);
                enabled = true;
                cfg.WriteEvent("frameHistoryEnabled", null, new Dictionary<string, object?> { ["folder"] = "Temp/" + FolderName });
                return;
            }
            if (!endRequested && cfg.FrameHistoryEndRequested())
            {
                endRequested = true;
                RequestLocked(EndName);
            }
        }
    }

    /// <summary>The file name a dump of <paramref name="name"/> writes in this process.</summary>
    public static string FileFor(string name) => "if-" + Environment.ProcessId + "-" + name + ".gif";

    /// <summary>Engine update queue only. Starts one asynchronous dump; returns the file name, or null if refused.</summary>
    public string? Request(string name)
    {
        lock (gate) return RequestLocked(name);
    }

    private string? RequestLocked(string name)
    {
        if (!IsValidName(name) || !enabled || !requested.Add(name))
        {
            Error(enabled ? "GifRefused" : "NotEnabled", name);
            return null;
        }
        var file = FileFor(name);
        var handle = TempStorageManager.Instance.GetFileHandleWritable(FolderName + "/" + file);
        var before = ReadRenderLog();
        var baseline = (Count(before, NoFramesMarker), Count(before, IgnoredMarker));
        lock (pendingGate) pending[file] = baseline;
        EngineComponent.Get<RenderEngineComponent>().RenderContracts.GetRenderSystem().DumpFrameHistoryAnim(handle);
        // GetAbsolutePath() throws until the file exists, so the event carries the relative path only.
        cfg.WriteEvent("gifRequested", null, new Dictionary<string, object?>
        {
            ["name"] = name,
            ["file"] = "Temp/" + FolderName + "/" + file,
            ["noFramesBefore"] = baseline.Item1,
            ["ignoredBefore"] = baseline.Item2
        });
        return file;
    }

    public enum GifState { Pending, Written, NoFrames, Ignored }

    private readonly object pendingGate = new();
    private readonly Dictionary<string, (int NoFrames, int Ignored)> pending = new(StringComparer.Ordinal);

    /// <summary>
    /// Reads this process's Render12 log: Written once the engine logged the finished file, NoFrames or Ignored if it
    /// logged a new refusal after the request, else Pending. Any thread; the log is opened for shared read.
    /// </summary>
    public GifState Poll(string file, out string? wroteLine)
    {
        wroteLine = null;
        (int NoFrames, int Ignored) baseline;
        lock (pendingGate) if (!pending.TryGetValue(file, out baseline)) return GifState.Pending;
        var lines = ReadRenderLog();
        foreach (var line in lines)
        {
            var at = line.IndexOf(WroteMarker, StringComparison.Ordinal);
            if (at >= 0 && line.EndsWith(Path.DirectorySeparatorChar + file, StringComparison.OrdinalIgnoreCase))
            {
                wroteLine = line[at..];
                return GifState.Written;
            }
        }
        if (Count(lines, NoFramesMarker) > baseline.NoFrames) return GifState.NoFrames;
        if (Count(lines, IgnoredMarker) > baseline.Ignored) return GifState.Ignored;
        return GifState.Pending;
    }

    internal static bool IsValidName(string name) =>
        name.Length is >= 1 and <= 40 && name.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

    private List<string> ReadRenderLog()
    {
        var lines = new List<string>();
        try
        {
            var logs = Path.Combine(cfg.AppData, "Temp", "Logs");
            if (!Directory.Exists(logs)) return lines;
            foreach (var path in Directory.GetFiles(logs, "SpaceEngineers2_*_" + Environment.ProcessId + "_Render12.log"))
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                    if (line.Contains("[FrameHistory]", StringComparison.Ordinal) || line.Contains(IgnoredMarker, StringComparison.Ordinal))
                        lines.Add(line);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return lines;
    }

    private static int Count(List<string> lines, string marker) => lines.Count(l => l.Contains(marker, StringComparison.Ordinal));

    private void Error(string errorType, string where) =>
        cfg.WriteEvent("frameHistoryError", errorType, new Dictionary<string, object?> { ["where"] = where });

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        Timer? stopping;
        lock (gate)
        {
            stopping = timer;
            timer = null;
        }
        stopping?.Dispose();
        Interlocked.CompareExchange(ref active, null, this);
    }
}
