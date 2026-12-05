using Keen.VRage.Core;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Core.Plugins;
using Keen.VRage.Library.Filesystem.StorageManagers;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.EngineComponents;

namespace IndustrialFrontier.FrameHistoryProbe;

/// <summary>
/// One-off probe: can a plugin dump the renderer's frame-history GIF at the end of a hidden retail run?
/// Inert unless IF_FPROBE_LOG_DIR is set (only Run-LaunchFlagProbe.ps1 sets it).
/// The runner drives it with request files in that directory, so the dump happens at a known point:
///   enable.request  calls RenderSystem.SetFrameHistoryEnabled(true) (runtime path, no -enableFrameHistory);
///   dump.request    calls RenderSystem.DumpFrameHistoryAnim into the game's Temp storage,
///                   i.e. &lt;-appData&gt;/Temp/FrameHistory/if-probe-&lt;pid&gt;.gif.
/// Both run on the engine update queue. Public API only; no patching, no reflection.
/// </summary>
public sealed class FrameHistoryProbePlugin : IPlugin, IDisposable
{
    private static readonly object Gate = new();
    private readonly string? dir;
    private readonly string? logPath;
    private readonly Timer? timer;
    private int enableDone;
    private int dumpDone;
    private volatile bool disposed;

    public FrameHistoryProbePlugin(PluginHost host)
    {
        dir = Environment.GetEnvironmentVariable("IF_FPROBE_LOG_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        logPath = Path.Combine(dir, "fprobe-" + Environment.ProcessId + ".log");
        Write("ctor");
        timer = new Timer(_ => Pump(), null, TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(500));
    }

    private void Pump()
    {
        if (disposed || dir is null || !VRageCore.HasValue) return;
        try
        {
            if (Volatile.Read(ref enableDone) == 0 && File.Exists(Path.Combine(dir, "enable.request")) &&
                Interlocked.Exchange(ref enableDone, 1) == 0)
                Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() => Run("enable", () =>
                    EngineComponent.Get<RenderEngineComponent>().RenderContracts.GetRenderSystem().SetFrameHistoryEnabled(true)));
            if (Volatile.Read(ref dumpDone) == 0 && File.Exists(Path.Combine(dir, "dump.request")) &&
                Interlocked.Exchange(ref dumpDone, 1) == 0)
                Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() => Run("dump", () =>
                {
                    var handle = TempStorageManager.Instance.GetFileHandleWritable($"FrameHistory/if-probe-{Environment.ProcessId}.gif");
                    // GetAbsolutePath() throws until the file exists; the renderer logs the absolute path once written.
                    Write("dump target Temp/" + handle.Path);
                    EngineComponent.Get<RenderEngineComponent>().RenderContracts.GetRenderSystem().DumpFrameHistoryAnim(handle);
                }));
        }
        catch (Exception ex) { Write("pump failed: " + ex.GetType().Name + ": " + ex.Message); }
    }

    private void Run(string what, Action action)
    {
        if (disposed) return;
        try { action(); Write(what + " requested on thread '" + Thread.CurrentThread.Name + "'"); }
        catch (Exception ex) { Write(what + " failed: " + ex); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer?.Dispose();
        Write("dispose");
    }

    private void Write(string line)
    {
        if (logPath is null) return;
        lock (Gate) File.AppendAllText(logPath, $"{DateTime.UtcNow:HH:mm:ss.fff} {line}{Environment.NewLine}");
    }
}
