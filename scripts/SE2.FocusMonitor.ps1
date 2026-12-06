# EDGE-017 focus monitor. Read-only: while an owned game process runs, a background thread samples
# GetForegroundWindow + GetWindowThreadProcessId every 25 ms. It never changes focus, z-order or any window
# (the separate SE2.ForegroundGuard.ps1 is the only part that acts). Any sample whose foreground window
# belongs to an owned PID is a constraint violation (the game popped up or took focus) and fails the launch.
#
# Evidence, kept in the controller result and never in a commit:
#   - a change log: one event each time the foreground window or its PID changes, with the time (ms since the
#     monitor started), the first sample index, the PID, the process name and the window class. It is the raw,
#     lossless PID and time sequence: every sample up to the next event had the same foreground.
#   - at each sample that hits an owned PID: the window's class, IsWindowVisible and IsIconic.
# Window titles are never read (privacy). No screenshots.

$script:SE2FocusIntervalMs = 25
# Caps keep a ping-pong from filling memory; an over-cap log is incomplete evidence and fails the launch.
$script:SE2FocusEventCap = 20000
$script:SE2FocusOwnedDetailCap = 200

function Initialize-SE2FocusMonitor {
    if ('IFFocusMonitor' -as [type]) { return }
    # C# 5 only: Windows PowerShell 5.1 compiles this too.
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
public sealed class IFFocusEvent
{
    public long ms { get; set; }
    public int sample { get; set; }
    public int pid { get; set; }
    public string process { get; set; }
    public string windowClass { get; set; }
}
public sealed class IFFocusOwnedDetail
{
    public long ms { get; set; }
    public int sample { get; set; }
    public int pid { get; set; }
    public string windowClass { get; set; }
    public bool visible { get; set; }
    public bool iconic { get; set; }
}
public sealed class IFFocusMonitor : IDisposable
{
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    private readonly object gate = new object();
    private readonly List<IFFocusEvent> events = new List<IFFocusEvent>();
    private readonly List<IFFocusOwnedDetail> ownedDetails = new List<IFFocusOwnedDetail>();
    private readonly HashSet<int> owned = new HashSet<int>();
    private readonly ManualResetEvent stopping = new ManualResetEvent(false);
    private readonly Stopwatch clock = new Stopwatch();
    private readonly int intervalMs;
    private readonly int eventCap;
    private readonly int detailCap;
    private Thread thread;
    private int samples;
    private int liveOwnedSamples;
    private bool eventsTruncated;
    private IntPtr lastWindow = new IntPtr(-1);
    private int lastPid = -1;
    public IFFocusMonitor(int intervalMs, int eventCap, int detailCap)
    {
        this.intervalMs = intervalMs; this.eventCap = eventCap; this.detailCap = detailCap;
    }
    public int IntervalMs { get { return intervalMs; } }
    public void AddOwned(int pid) { if (pid > 0) lock (gate) owned.Add(pid); }
    public void Start()
    {
        if (thread != null) return;
        clock.Start();
        thread = new Thread(Run);
        thread.IsBackground = true;
        thread.Name = "IF focus monitor";
        thread.Start();
    }
    private static string ClassOf(IntPtr window)
    {
        if (window == IntPtr.Zero) return null;
        var name = new StringBuilder(256);
        return GetClassName(window, name, name.Capacity) > 0 ? name.ToString() : null;
    }
    private static string ProcessOf(int pid)
    {
        if (pid <= 0) return null;
        try { using (var p = Process.GetProcessById(pid)) return p.ProcessName; } catch { return null; }
    }
    private void Run()
    {
        do
        {
            int pid = 0;
            IntPtr window = GetForegroundWindow();
            if (window != IntPtr.Zero)
            {
                uint id;
                GetWindowThreadProcessId(window, out id);
                pid = (int)id;
            }
            long ms = clock.ElapsedMilliseconds;
            bool changed = window != lastWindow || pid != lastPid;
            // Names and classes are looked up outside the lock and only on a change (or an owned hit).
            string process = changed ? ProcessOf(pid) : null;
            bool isOwned;
            lock (gate) isOwned = pid > 0 && owned.Contains(pid);
            string windowClass = (changed || isOwned) ? ClassOf(window) : null;
            bool visible = isOwned && IsWindowVisible(window);
            bool iconic = isOwned && IsIconic(window);
            lock (gate)
            {
                int index = samples++;
                if (changed)
                {
                    if (events.Count < eventCap)
                        events.Add(new IFFocusEvent { ms = ms, sample = index, pid = pid, process = process, windowClass = windowClass });
                    else eventsTruncated = true;
                    lastWindow = window; lastPid = pid;
                }
                if (isOwned)
                {
                    liveOwnedSamples++;
                    if (ownedDetails.Count < detailCap)
                        ownedDetails.Add(new IFFocusOwnedDetail { ms = ms, sample = index, pid = pid, windowClass = windowClass, visible = visible, iconic = iconic });
                }
            }
        } while (!stopping.WaitOne(intervalMs));
    }
    public int SampleCount { get { lock (gate) return samples; } }
    public int LiveOwnedSamples { get { lock (gate) return liveOwnedSamples; } }
    public bool EventsTruncated { get { lock (gate) return eventsTruncated; } }
    public IFFocusEvent[] Events() { lock (gate) return events.ToArray(); }
    public IFFocusOwnedDetail[] OwnedDetails() { lock (gate) return ownedDetails.ToArray(); }
    // True if any sample so far had one of these PIDs in the foreground (PIDs may be added after the sample).
    public bool AnyForeground(int[] pids)
    {
        var set = new HashSet<int>(pids ?? new int[0]);
        set.Remove(0);
        lock (gate)
        {
            if (liveOwnedSamples > 0) return true;
            foreach (var e in events) if (set.Contains(e.pid)) return true;
            return false;
        }
    }
    public void Stop()
    {
        stopping.Set();
        if (thread != null) thread.Join(5000);
        clock.Stop();
    }
    public void Dispose() { Stop(); }
}
'@
}

function Start-SE2FocusMonitor {
    Initialize-SE2FocusMonitor
    $monitor = New-Object IFFocusMonitor $script:SE2FocusIntervalMs, $script:SE2FocusEventCap, $script:SE2FocusOwnedDetailCap
    $monitor.Start()
    return $monitor
}

# Stops the monitor and returns its raw evidence: the change log, owned-sample details and the sample count.
function Stop-SE2FocusMonitor {
    param($Monitor)
    $Monitor.Stop()
    return [ordered]@{
        intervalMs = $Monitor.IntervalMs
        sampleCount = $Monitor.SampleCount
        liveOwnedSamples = $Monitor.LiveOwnedSamples
        eventsTruncated = $Monitor.EventsTruncated
        events = @($Monitor.Events())
        ownedDetails = @($Monitor.OwnedDetails())
    }
}

function Get-SE2FocusValue($Item, [string]$Name) {
    if ($Item -is [Collections.IDictionary]) { return $Item[$Name] }
    $property = $Item.PSObject.Properties[$Name]
    if ($property) { return $property.Value }
    return $null
}

# Pure: summarises the change log against the final owned PID set. PID 0 = no foreground window. Each event
# holds from its sample index up to the next event's (the last one up to SampleCount). LiveOwnedSamples are the
# owned hits the sampler saw itself; GuardOwnedDetections are the foreground guard's (SE2.ForegroundGuard.ps1),
# which polls on its own and may catch and undo a steal between two monitor samples. Either one is a violation.
function Get-SE2FocusSummary {
    param([object[]]$Events, [int]$SampleCount, [int[]]$OwnedPids, [int]$IntervalMs = $script:SE2FocusIntervalMs,
        [int]$LiveOwnedSamples = 0, [int]$GuardOwnedDetections = 0, [switch]$EventsTruncated)
    $owned = @{}
    foreach ($id in @($OwnedPids)) { if ($id -gt 0) { $owned[[int]$id] = $true } }
    $malformed = $false
    # Every event needs whole-number sample, pid and ms; a missing or non-numeric one is malformed, never 0.
    $valid = [Collections.Generic.List[object]]::new()
    foreach ($item in @($Events)) {
        if ($null -eq $item) { $malformed = $true; continue }
        $fields = @('sample', 'pid', 'ms') | ForEach-Object { Get-SE2FocusValue $item $_ }
        if (@($fields | Where-Object { -not ($_ -is [int] -or $_ -is [long]) }).Count) { $malformed = $true; continue }
        $valid.Add($item)
    }
    # Stable order: by sample, then time. Two events on one sample index are malformed (the sampler logs at most one).
    $ordered = @($valid | Sort-Object { [long](Get-SE2FocusValue $_ 'sample') }, { [long](Get-SE2FocusValue $_ 'ms') })
    for ($i = 1; $i -lt $ordered.Count; $i++) {
        if ((Get-SE2FocusValue $ordered[$i] 'sample') -eq (Get-SE2FocusValue $ordered[$i - 1] 'sample')) { $malformed = $true }
    }
    $ownedSamples = 0
    $nullSamples = 0
    $hitPids = @{}
    $distinct = @{}
    $firstOwnedMs = $null
    for ($i = 0; $i -lt $ordered.Count; $i++) {
        $id = [int](Get-SE2FocusValue $ordered[$i] 'pid')
        $from = [int](Get-SE2FocusValue $ordered[$i] 'sample')
        $to = $(if ($i + 1 -lt $ordered.Count) { [int](Get-SE2FocusValue $ordered[$i + 1] 'sample') } else { $SampleCount })
        if ($from -lt 0 -or $to -lt $from -or $to -gt $SampleCount) { $malformed = $true; continue }
        $run = $to - $from
        if ($run -eq 0) { continue }
        if ($id -eq 0) { $nullSamples += $run; continue }
        $distinct[$id] = $true
        if ($owned.ContainsKey($id)) {
            $ownedSamples += $run
            $hitPids[$id] = $true
            if ($null -eq $firstOwnedMs) { $firstOwnedMs = [long](Get-SE2FocusValue $ordered[$i] 'ms') }
        }
    }
    if ($ordered.Count -and [int](Get-SE2FocusValue $ordered[0] 'sample') -ne 0) { $malformed = $true }
    if ($SampleCount -gt 0 -and -not $ordered.Count) { $malformed = $true }
    # A sampler hit on a PID the final set lacks still counts (it was owned when sampled).
    if ($LiveOwnedSamples -gt $ownedSamples) { $ownedSamples = $LiveOwnedSamples }
    $complete = -not $EventsTruncated -and -not $malformed
    return [ordered]@{
        focusIntervalMs = $IntervalMs
        focusSamples = $SampleCount
        focusOwnedSamples = $ownedSamples
        focusNullForegroundSamples = $nullSamples
        focusDistinctForegroundPids = $distinct.Count
        focusOwnedPidsSeen = @($hitPids.Keys | Sort-Object)
        focusFirstOwnedSecond = $(if ($null -ne $firstOwnedMs) { [Math]::Round($firstOwnedMs / 1000.0, 2) } else { $null })
        focusForegroundChanges = $ordered.Count
        focusGuardOwnedDetections = $GuardOwnedDetections
        focusEvidenceComplete = $complete
        focusViolation = ($ownedSamples -gt 0 -or $GuardOwnedDetections -gt 0 -or -not $complete)
    }
}

# The controller-result detail: the raw change log and owned-sample details. Kept out of case checks.
function Get-SE2FocusDetail {
    param($Raw)
    return [ordered]@{
        focusEvents = @(@($Raw.events) | ForEach-Object { [ordered]@{ ms = (Get-SE2FocusValue $_ 'ms'); sample = (Get-SE2FocusValue $_ 'sample')
            pid = (Get-SE2FocusValue $_ 'pid'); process = (Get-SE2FocusValue $_ 'process'); windowClass = (Get-SE2FocusValue $_ 'windowClass') } })
        focusOwnedDetails = @(@($Raw.ownedDetails) | ForEach-Object { [ordered]@{ ms = (Get-SE2FocusValue $_ 'ms'); sample = (Get-SE2FocusValue $_ 'sample')
            pid = (Get-SE2FocusValue $_ 'pid'); windowClass = (Get-SE2FocusValue $_ 'windowClass')
            visible = (Get-SE2FocusValue $_ 'visible'); iconic = (Get-SE2FocusValue $_ 'iconic') } })
        focusEventsTruncated = [bool]$Raw.eventsTruncated
    }
}

function Get-SE2FocusViolationMessage {
    param($Summary)
    if (-not $Summary -or -not $Summary.focusViolation) { return $null }
    if (-not $Summary.focusEvidenceComplete) {
        return ('CONSTRAINT VIOLATION: the focus evidence is incomplete (' + $Summary.focusForegroundChanges +
            ' foreground changes recorded). Focus cannot be shown clean; this launch FAILS.')
    }
    return ('CONSTRAINT VIOLATION: an owned SpaceEngineers2 window was in the foreground for ' +
        $Summary.focusOwnedSamples + ' of ' + $Summary.focusSamples + ' samples (' + $Summary.focusIntervalMs +
        ' ms apart, first at ' + $Summary.focusFirstOwnedSecond + ' s; foreground guard detections: ' +
        $Summary.focusGuardOwnedDetections + '). The game popped up or took focus; this launch FAILS.')
}
