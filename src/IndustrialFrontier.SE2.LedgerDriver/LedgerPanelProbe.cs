using System.Reflection;
using Keen.VRage.Core;
using Keen.VRage.Core.DebugMenu;
using Keen.VRage.Library.Serialization;
using Keen.VRage.Library.UI.PropertyInspector;
using Keen.VRage.Library.Utils;

namespace IndustrialFrontier.SE2.LedgerDriver;

/// <summary>
/// EDGE-016 (h). Observes the production plugin's opt-in Debug Menu entry through the public
/// DebugMenuManager registry and, for Exercise, invokes that SAME registered object's button methods
/// (found through its own AccessibleTypeInfo ButtonAttribute metadata, as the inspector finds them)
/// and reads the values its LabelAttribute properties display. It never renders, focuses or sends
/// input to any window, so real menu rendering and mouse input stay unverified by this probe.
/// Runs on the engine update queue; every step is one Tick (500 ms timer), so waits are tick counts.
/// Observations: panelObserve, panelRegistry (count changes), panelRegistered / panelUnregistered
/// (registry events for this entry), panelValues (stage + displayed values), panelDone or
/// panelFailed, and panelDisposed.
/// </summary>
internal sealed class LedgerPanelProbe(LedgerDriverConfig cfg) : IDisposable
{
    public const string Category = "Industrial Frontier";
    public const string Name = "World ledger";
    public const string InitializeButton = "Initialize world ledger";
    public const string AdvanceButton = "Advance one tick";
    public const int RegisterTicks = 120;
    public const int ActionTicks = 40;
    public const int AbsentTicks = 30;

    // Exercise order: what each stage invokes, and the stage name its resulting values are recorded under.
    private static readonly (string Button, string Stage)[] Script =
    [
        (AdvanceButton, "advanceBeforeInitialize"),
        (InitializeButton, "initialize"),
        (AdvanceButton, "advance")
    ];

    private readonly object gate = new();
    private readonly bool exercise = cfg.Panel == LedgerDriverConfig.PanelExercise;
    private Timer? timer;
    private int queued;
    private int disposed;
    private DebugMenuManager? menu;
    private DebugMenuManager.DebugObjectAddedHandler? onAdded;
    private DebugMenuManager.DebugObjectRemovedHandler? onRemoved;
    private IAccessible? panel;
    private Dictionary<string, string?>? before;
    private int registrations;
    private int unregistrations;
    private int baseline = -1;
    private int lastCount = -1;
    private int maxCount;
    private int step = -1;
    private int waited;
    private bool finished;

    public bool Finished { get { lock (gate) return finished; } }

    public void Start()
    {
        lock (gate)
            if (timer is null && Volatile.Read(ref disposed) == 0)
                timer = new Timer(_ => Queue(), null, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));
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
                catch (Exception ex) { Fail(ex.GetType().Name, "tick"); }
                finally { Interlocked.Exchange(ref queued, 0); }
            });
            submitted = true;
        }
        catch (Exception ex) { Fail(ex.GetType().Name, "dispatch"); }
        finally { if (!submitted) Interlocked.Exchange(ref queued, 0); }
    }

    /// <summary>One step on the engine update queue (tests call it directly).</summary>
    internal void Tick()
    {
        lock (gate)
        {
            if (menu is null) Subscribe();
            var matches = Matches(menu!);
            if (matches.Count != lastCount)
            {
                lastCount = matches.Count;
                maxCount = Math.Max(maxCount, matches.Count);
                cfg.WriteEvent("panelRegistry", null, new Dictionary<string, object?>
                {
                    ["count"] = matches.Count,
                    ["sameInstance"] = panel is null ? null : matches.Count == 1 && ReferenceEquals(matches[0], panel)
                });
            }
            if (finished) return;
            if (!exercise)
            {
                if (++waited >= AbsentTicks) Done();
                return;
            }
            if (panel is null)
            {
                if (matches.Count == 1)
                {
                    panel = matches[0];
                    var (values, buttons) = Inspect(panel);
                    WriteValues("initial", values, buttons.Keys);
                    Next(values);
                }
                else if (++waited > RegisterTicks) FailLocked("NotRegistered", "awaitRegistration");
                return;
            }
            if (matches.Count != 1 || !ReferenceEquals(matches[0], panel))
            {
                FailLocked("PanelReplaced", Script[step].Stage);
                return;
            }
            var (current, _) = Inspect(panel);
            if (!Same(current, before!))
            {
                WriteValues(Script[step].Stage, current, null);
                Next(current);
            }
            else if (++waited > ActionTicks)
            {
                WriteValues(Script[step].Stage, current, null);
                FailLocked("NoPanelChange", Script[step].Stage);
            }
        }
    }

    // Records the pre-click values, then presses the next scripted button on the same instance.
    private void Next(Dictionary<string, string?> values)
    {
        if (++step >= Script.Length)
        {
            Done();
            return;
        }
        before = values;
        waited = 0;
        var (_, buttons) = Inspect(panel!);
        if (!buttons.TryGetValue(Script[step].Button, out var method))
        {
            FailLocked("ButtonMissing", Script[step].Stage);
            return;
        }
        cfg.WriteEvent("panelInvoke", null, new Dictionary<string, object?>
        {
            ["stage"] = Script[step].Stage,
            ["button"] = Script[step].Button,
            ["method"] = method.Name
        });
        try { method.Invoke(panel, null); }
        catch (TargetInvocationException ex) { FailLocked((ex.InnerException ?? ex).GetType().Name, Script[step].Stage); }
    }

    private void Subscribe()
    {
        menu = Singleton<DebugMenuManager>.Instance;
        onAdded = item =>
        {
            if (item.Category != Category || item.Name != Name) return;
            var count = Interlocked.Increment(ref registrations);
            cfg.WriteEvent("panelRegistered", null, new Dictionary<string, object?> { ["registrations"] = count });
        };
        onRemoved = item =>
        {
            if (item.Category != Category || item.Name != Name) return;
            var count = Interlocked.Increment(ref unregistrations);
            cfg.WriteEvent("panelUnregistered", null, new Dictionary<string, object?>
            {
                ["unregistrations"] = count,
                ["sameInstance"] = panel is not null && ReferenceEquals(item.Instance, panel)
            });
        };
        menu.OnObjectRegistered += onAdded;
        menu.OnObjectUnregistered += onRemoved;
        baseline = Matches(menu).Count;
        cfg.WriteEvent("panelObserve", null, new Dictionary<string, object?>
        {
            ["panel"] = cfg.Panel,
            ["registeredBeforeObserve"] = baseline
        });
    }

    private static List<IAccessible> Matches(DebugMenuManager registry)
    {
        var found = new List<IAccessible>();
        foreach (var item in registry.GetRegisteredObjects())
            if (item.Category == Category && item.Name == Name) found.Add(item.Instance);
        return found;
    }

    /// <summary>
    /// What the inspector shows: each LabelAttribute member's label and value (read through the
    /// object's own member accessor) and each ButtonAttribute method by its button text.
    /// </summary>
    internal static (Dictionary<string, string?> Values, Dictionary<string, MethodInfo> Buttons) Inspect(IAccessible item)
    {
        var info = item.GetTypeInfo();
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        var buttons = new Dictionary<string, MethodInfo>(StringComparer.Ordinal);
        foreach (var pair in info.MembersAttributes)
            foreach (var attribute in pair.Value)
            {
                if (attribute is LabelAttribute label && pair.Key is PropertyInfo or FieldInfo)
                    values[label.Text] = info[pair.Key.Name].Get(item)?.ToString();
                else if (attribute is ButtonAttribute button && pair.Key is MethodInfo method)
                    buttons[button.Content ?? method.Name] = method;
            }
        return (values, buttons);
    }

    private static bool Same(Dictionary<string, string?> a, Dictionary<string, string?> b) =>
        a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var other) && other == pair.Value);

    private void WriteValues(string stage, Dictionary<string, string?> values, IEnumerable<string>? buttons)
    {
        var detail = new Dictionary<string, object?>
        {
            ["stage"] = stage,
            ["values"] = values,
            ["waitedTicks"] = waited
        };
        if (buttons is not null) detail["buttons"] = buttons.OrderBy(b => b, StringComparer.Ordinal).ToArray();
        cfg.WriteEvent("panelValues", null, detail);
    }

    private void Done()
    {
        finished = true;
        cfg.WriteEvent("panelDone", null, Summary());
    }

    private void Fail(string errorType, string stage)
    {
        lock (gate) FailLocked(errorType, stage);
    }

    private void FailLocked(string errorType, string stage)
    {
        if (finished) return;
        finished = true;
        var detail = Summary();
        detail["stage"] = stage;
        cfg.WriteEvent("panelFailed", errorType, detail);
    }

    private Dictionary<string, object?> Summary() => new()
    {
        ["panel"] = cfg.Panel,
        ["registeredBeforeObserve"] = baseline,
        ["registrations"] = Volatile.Read(ref registrations),
        ["unregistrations"] = Volatile.Read(ref unregistrations),
        ["maxCount"] = maxCount,
        ["count"] = lastCount
    };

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
        lock (gate)
        {
            int? count = null;
            try { if (menu is not null) count = Matches(menu).Count; } catch (Exception) { }
            var detail = Summary();
            detail["countAtDispose"] = count;
            detail["finished"] = finished;
            cfg.WriteEvent("panelDisposed", null, detail);
            if (menu is not null)
            {
                if (onAdded is not null) menu.OnObjectRegistered -= onAdded;
                if (onRemoved is not null) menu.OnObjectUnregistered -= onRemoved;
            }
        }
    }
}
