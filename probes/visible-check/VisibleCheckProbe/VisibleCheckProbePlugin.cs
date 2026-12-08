using Keen.VRage.Core;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Core.Plugins;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Filesystem.StorageManagers;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.EngineComponents;
using KeenTask = Keen.VRage.Library.Threading.Task;

namespace IndustrialFrontier.VisibleCheckProbe;

/// <summary>
/// Test-only capture companion for the v0.2.0 visible hands-on check (probes/visible-check/README.md). It loads beside the
/// unmodified Player plugin and never touches the ledger, the world or input. Inert unless IF_VCHECK_DIR is set (only
/// Invoke-VisibleCheck.ps1 sets it). The driver asks for frames with request files in that directory:
///   fh-enable.request       RenderSystem.SetFrameHistoryEnabled(true);
///   still-NAME.request      the main render target's TakeScreenshotAsync, i.e. &lt;-appData&gt;/vcheck/NAME.png.
///                           Optional content "WxH" sets the size (default 1280x720);
///   gif-NAME.request        RenderSystem.DumpFrameHistoryAnim into &lt;-appData&gt;/Temp/FrameHistory/vcheck-NAME.gif.
/// Both captures read the game's own render target, never the desktop or another window. Each request is renamed to
/// .taken once seen, so it runs once. NAME is [a-z0-9-]{1,40}. Everything runs on the engine update queue.
/// Public API only: no Harmony, no patching, no reflection. The log is vcheck-&lt;pid&gt;.log in the same directory.
/// </summary>
public sealed class VisibleCheckProbePlugin : IPlugin, IDisposable
{
    private static readonly object Gate = new();
    private readonly string? dir;
    private readonly string? logPath;
    private readonly Timer? timer;
    private readonly List<(string Name, KeenTask Task)> stills = [];
    private int queued;
    private volatile bool disposed;

    public VisibleCheckProbePlugin(PluginHost host)
    {
        dir = Environment.GetEnvironmentVariable("IF_VCHECK_DIR");
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) { dir = null; return; }
        logPath = Path.Combine(dir, "vcheck-" + Environment.ProcessId + ".log");
        Write("ctor");
        timer = new Timer(_ => Pump(), null, TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(250));
    }

    private void Pump()
    {
        if (disposed || dir is null || !VRageCore.HasValue || Interlocked.CompareExchange(ref queued, 1, 0) != 0) return;
        var requests = new List<(string Kind, string Name, string Body)>();
        try
        {
            foreach (var path in Directory.GetFiles(dir, "*.request"))
            {
                var file = Path.GetFileNameWithoutExtension(path);
                var dash = file.IndexOf('-');
                var kind = dash < 0 ? file : file[..dash];
                var name = dash < 0 ? "" : file[(dash + 1)..];
                string body;
                try
                {
                    body = File.ReadAllText(path).Trim();
                    File.Move(path, Path.ChangeExtension(path, ".taken"), overwrite: true);
                }
                catch (IOException) { continue; }
                if (kind == "fh" && name == "enable") requests.Add((kind, name, body));
                else if (kind is "still" or "gif" && IsValidName(name)) requests.Add((kind, name, body));
                else Write("refused request " + file);
            }
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                try { if (!disposed) Tick(requests); }
                catch (Exception ex) { Write("tick failed: " + ex.GetType().Name + ": " + ex.Message); }
                finally { Interlocked.Exchange(ref queued, 0); }
            });
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref queued, 0);
            Write("pump failed: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    // Engine update queue.
    private void Tick(List<(string Kind, string Name, string Body)> requests)
    {
        for (var i = stills.Count - 1; i >= 0; i--)
        {
            var (name, task) = stills[i];
            if (!task.IsCompleted) continue;
            stills.RemoveAt(i);
            try { task.GetAwaiter().GetResult(); Write("still " + name + " done"); }
            catch (Exception ex) { Write("still " + name + " failed: " + ex.GetType().Name + ": " + ex.Message); }
        }
        if (requests.Count == 0) return;
        var render = EngineComponent.TryGet<RenderEngineComponent>();
        if (render is null)
        {
            Write("no render engine; dropped " + requests.Count + " request(s)");
            return;
        }
        foreach (var (kind, name, body) in requests)
        {
            try
            {
                switch (kind)
                {
                    case "fh":
                        render.RenderContracts.GetRenderSystem().SetFrameHistoryEnabled(true);
                        Write("frame history enabled");
                        break;
                    case "still":
                        var size = ParseSize(body);
                        var handle = new FileHandleWritable(RootPath.AppData, "vcheck/" + name + ".png");
                        handle.CreateDirectories();
                        stills.Add((name, render.RenderContracts.GetMainTarget().TakeScreenshotAsync(handle, size)));
                        Write("still " + name + " requested " + size.X + "x" + size.Y);
                        break;
                    case "gif":
                        var gif = TempStorageManager.Instance.GetFileHandleWritable("FrameHistory/vcheck-" + name + ".gif");
                        render.RenderContracts.GetRenderSystem().DumpFrameHistoryAnim(gif);
                        Write("gif " + name + " requested Temp/FrameHistory/vcheck-" + name + ".gif");
                        break;
                }
            }
            catch (Exception ex) { Write(kind + " " + name + " failed: " + ex.GetType().Name + ": " + ex.Message); }
        }
    }

    private static Vector2I ParseSize(string body)
    {
        var parts = body.Split('x');
        if (parts.Length == 2 && int.TryParse(parts[0], out var w) && int.TryParse(parts[1], out var h) &&
            w is >= 320 and <= 3840 && h is >= 200 and <= 2160)
            return new Vector2I(w, h);
        return new Vector2I(1280, 720);
    }

    private static bool IsValidName(string name) =>
        name.Length is >= 1 and <= 40 && name.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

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
