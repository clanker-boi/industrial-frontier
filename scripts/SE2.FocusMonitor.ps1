# EDGE-017 focus monitor. Read-only: while an owned game process runs, a background thread samples
# GetForegroundWindow + GetWindowThreadProcessId every 250 ms and keeps only the foreground PID. It
# never changes focus, z-order or any window. Any sample whose foreground window belongs to an owned
# PID is a constraint violation (the game popped up or took focus) and fails the launch.

$script:SE2FocusIntervalMs = 250

function Initialize-SE2FocusMonitor {
    if ('IFFocusMonitor' -as [type]) { return }
    # C# 5 only: Windows PowerShell 5.1 compiles this too.
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
public sealed class IFFocusMonitor : IDisposable
{
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    private readonly object gate = new object();
    private readonly List<int> samples = new List<int>();
    private readonly ManualResetEvent stopping = new ManualResetEvent(false);
    private readonly int intervalMs;
    private Thread thread;
    public IFFocusMonitor(int intervalMs) { this.intervalMs = intervalMs; }
    public void Start()
    {
        if (thread != null) return;
        thread = new Thread(Run);
        thread.IsBackground = true;
        thread.Name = "IF focus monitor";
        thread.Start();
    }
    private void Run()
    {
        do
        {
            int pid = 0;
            IntPtr window = GetForegroundWindow();
            if (window != IntPtr.Zero)
            {
                uint owner;
                GetWindowThreadProcessId(window, out owner);
                pid = (int)owner;
            }
            lock (gate) samples.Add(pid);
        } while (!stopping.WaitOne(intervalMs));
    }
    public int[] Snapshot() { lock (gate) return samples.ToArray(); }
    public int[] Stop()
    {
        stopping.Set();
        if (thread != null) thread.Join(5000);
        return Snapshot();
    }
    public void Dispose() { Stop(); }
}
'@
}

function Start-SE2FocusMonitor {
    Initialize-SE2FocusMonitor
    $monitor = New-Object IFFocusMonitor $script:SE2FocusIntervalMs
    $monitor.Start()
    return $monitor
}

# Pure: summarises raw foreground-PID samples against the final owned PID set. 0 = no foreground window.
function Get-SE2FocusSummary {
    param([int[]]$Samples, [int[]]$OwnedPids, [int]$IntervalMs = $script:SE2FocusIntervalMs)
    $owned = @{}
    foreach ($id in @($OwnedPids)) { if ($id -gt 0) { $owned[[int]$id] = $true } }
    $ownedSamples = 0
    $nullSamples = 0
    $hitPids = @{}
    $distinct = @{}
    $firstOwnedIndex = $null
    for ($i = 0; $i -lt @($Samples).Count; $i++) {
        $id = [int]$Samples[$i]
        if ($id -eq 0) { $nullSamples++; continue }
        $distinct[$id] = $true
        if ($owned.ContainsKey($id)) {
            $ownedSamples++
            $hitPids[$id] = $true
            if ($null -eq $firstOwnedIndex) { $firstOwnedIndex = $i }
        }
    }
    return [ordered]@{
        focusIntervalMs = $IntervalMs
        focusSamples = @($Samples).Count
        focusOwnedSamples = $ownedSamples
        focusNullForegroundSamples = $nullSamples
        focusDistinctForegroundPids = $distinct.Count
        focusOwnedPidsSeen = @($hitPids.Keys | Sort-Object)
        focusFirstOwnedSecond = $(if ($null -ne $firstOwnedIndex) { [Math]::Round($firstOwnedIndex * $IntervalMs / 1000.0, 2) } else { $null })
        focusViolation = ($ownedSamples -gt 0)
    }
}

function Get-SE2FocusViolationMessage {
    param($Summary)
    if (-not $Summary -or -not $Summary.focusViolation) { return $null }
    return ('CONSTRAINT VIOLATION: an owned SpaceEngineers2 window was in the foreground for ' +
        $Summary.focusOwnedSamples + ' of ' + $Summary.focusSamples + ' samples (' + $Summary.focusIntervalMs +
        ' ms apart, first at ' + $Summary.focusFirstOwnedSecond + ' s). The game popped up or took focus; this launch FAILS.')
}
