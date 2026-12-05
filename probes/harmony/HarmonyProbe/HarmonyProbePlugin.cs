using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using Keen.VRage.Core;
using Keen.VRage.Core.Plugins;
using Keen.VRage.DCS.Scenes;

namespace IndustrialFrontier.HarmonyProbe;

/// <summary>
/// One-off probe: does a plugin that ships 0Harmony.dll load and patch in retail SE2?
/// Inert unless IF_HPROBE_LOG_DIR is set (only the probe harness sets it).
/// Lazy mode (default) follows Keen's template: the constructor only starts a timer; the pump
/// creates the Harmony instance once the engine exists (VRageCore.HasValue).
/// IF_HPROBE_EAGER=1 touches Harmony in the constructor instead, to reproduce an early load.
/// Patch: one postfix on Scene.Tick(bool) that logs once and counts calls. Unpatched on Dispose.
/// </summary>
public sealed class HarmonyProbePlugin : IPlugin, IDisposable
{
    private const string Id = "industrialfrontier.harmonyprobe";
    private static readonly object Gate = new();
    private static string? logPath;
    private static int fired;
    private static long calls;
    private readonly Timer? timer;
    private Harmony? harmony;
    private int installed;
    private volatile bool disposed;

    public HarmonyProbePlugin(PluginHost host)
    {
        var dir = Environment.GetEnvironmentVariable("IF_HPROBE_LOG_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        logPath = Path.Combine(dir, "hprobe-" + Environment.ProcessId + ".log");
        AppDomain.CurrentDomain.AssemblyLoad += (_, e) =>
        {
            if (e.LoadedAssembly.GetName().Name == "0Harmony") Write("0Harmony assembly loaded: " + Describe(e.LoadedAssembly));
        };
        bool eager = Environment.GetEnvironmentVariable("IF_HPROBE_EAGER") == "1";
        Write($"ctor: mode={(eager ? "eager" : "lazy")} engine={VRageCore.HasValue} 0HarmonyModuleMapped={ModuleMapped()}");
        if (eager) EagerTouch();
        timer = new Timer(_ => Pump(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void EagerTouch() => Write("eager touch: Harmony " + typeof(Harmony).Assembly.GetName().Version);

    private void Pump()
    {
        try
        {
            if (disposed || !VRageCore.HasValue || Interlocked.Exchange(ref installed, 1) != 0) return;
            Write($"engine up; 0HarmonyModuleMapped={ModuleMapped()}");
            Install();
        }
        catch (Exception ex) { Write("pump failed: " + ex); }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void Install()
    {
        Write("Harmony loaded: " + Describe(typeof(Harmony).Assembly));
        var target = AccessTools.Method(typeof(Scene), nameof(Scene.Tick), new[] { typeof(bool) });
        if (target is null) { Write("PATCH TARGET MISSING: Scene.Tick(bool)"); return; }
        harmony = new Harmony(Id);
        harmony.Patch(target, postfix: new HarmonyMethod(typeof(HarmonyProbePlugin), nameof(TickPostfix)));
        Write($"patched Scene.Tick(bool); owners={string.Join(",", Harmony.GetPatchInfo(target)?.Owners.ToArray() ?? Array.Empty<string>())}");
    }

    private static void TickPostfix()
    {
        Interlocked.Increment(ref calls);
        if (Interlocked.Exchange(ref fired, 1) == 0) Write("postfix fired: Scene.Tick on thread '" + Thread.CurrentThread.Name + "'");
    }

    public void Dispose()
    {
        if (logPath is null || disposed) return;
        disposed = true;
        timer?.Dispose();
        try
        {
            if (harmony is not null) { harmony.UnpatchAll(Id); Write($"unpatched; postfix calls={Interlocked.Read(ref calls)}"); }
            else Write("dispose: nothing patched");
        }
        catch (Exception ex) { Write("unpatch failed: " + ex); }
    }

    private static string Describe(Assembly a) =>
        $"{a.GetName().Name} {a.GetName().Version} file={FileVersionInfo.GetVersionInfo(a.Location).FileVersion} " +
        $"dir={(Path.GetDirectoryName(a.Location) == Path.GetDirectoryName(typeof(HarmonyProbePlugin).Assembly.Location) ? "plugin-dir" : "other")} " +
        $"alc={System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(a)?.Name}";

    private static bool ModuleMapped()
    {
        using var p = Process.GetCurrentProcess();
        foreach (ProcessModule m in p.Modules)
            if (string.Equals(m.ModuleName, "0Harmony.dll", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static void Write(string line)
    {
        if (logPath is null) return;
        lock (Gate) File.AppendAllText(logPath, $"{DateTime.UtcNow:HH:mm:ss.fff} {line}{Environment.NewLine}");
    }
}
