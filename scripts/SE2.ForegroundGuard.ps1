# Foreground guard for owned hidden launches (Test-SE2Lifecycle.ps1). Kept apart from SE2.FocusMonitor.ps1, which stays
# read-only and remains the check: an owned foreground sample still fails the launch and stops the batch. The guard
# only makes a steal rarer and shorter. It never touches a game window: no style, z-order, show or close calls.
#
# How the hidden game takes the foreground (verified locally, no game launch, December 5): with -hiddenWindow the game
# never calls Show, but when the swap chain is created GameWindow.OnModeChanged sets Form.TopMost, and WinForms
# implements that with a window-position call (HWND_TOPMOST/NOTOPMOST, SWP_NOMOVE | SWP_NOSIZE) without SWP_NOACTIVATE. That
# activates the hidden window (the "[GameWindow] OnActivated" engine line in every launch). Windows moves the
# foreground to it only when the game process may set the foreground; otherwise the activation stays inside the game.
# The deactivate handler sets TopMost again, so a game that got the foreground tries again when it loses it.
# WS_EX_NOACTIVATE does not help: that call still activates a window with the style, and the
# FormBorderStyle assignment made just before TopMost (UpdateStyles) rewrites the extended style anyway.
#
# So the guard works on the foreground right instead, from just before Process.Start until the launch's finally block:
#   1. LockSetForegroundWindow(LSFW_LOCK) right before the start (as since PR #71) and again on every poll (25 ms).
#      The lock is refused (error 5) while this runner may not set the foreground itself, which is the usual case; but
#      whenever a right opens that the game could use too (no foreground window, a lock timeout, an inherited start
#      right), the runner usually holds the same right and the next poll takes the lock, which refuses the game.
#      Not always: on December 27 four launches took the foreground while every lock attempt was refused. So
#      SE2.HiddenLaunchGate.ps1 refuses to start the game in that state.
#   2. It remembers the last foreground window that is not an owned process. If an owned window is ever in the
#      foreground, it calls SetForegroundWindow on that window at once, then takes the lock again, and records the
#      outcome (setForegroundOk, foregroundReturned). This give-back is best effort. Once the game holds the
#      foreground, the runner is not the foreground process, did not receive the last input and was not started by
#      the foreground process, and the game never grants it the right (Allow-SetForegroundWindow). So Windows permits the call
#      only while a system-wide right the game itself may have used is still open: an expired foreground lock
#      timeout (effectively never on a PC where it is 0x7FFFFFFF) or an inherited start right the runner also holds.
#      Otherwise SetForegroundWindow returns false and Windows may flash the target's taskbar button.
#   3. It signals its first owned detection, which wakes the launch loop. The loop then fails the launch and stops
#      the owned processes. Ending the game process is the dependable recovery: when the foreground window goes away,
#      Windows activates the next window itself.
# Every lock it takes is released in Stop. It changes no system setting, registry value or window style.
# The 25 ms poll is a request: with the default 15.6 ms timer tick, waits round to about 31 ms.
$script:SE2ForegroundGuardIntervalMs = 25
$script:SE2ForegroundGuardRestoreCap = 50
$script:SE2ForegroundGuardDetectionCap = 200

function Initialize-SE2ForegroundGuard {
    if ('IFForegroundGuard' -as [type]) { return }
    # C# 5 only: Windows PowerShell 5.1 compiles this too.
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
public sealed class IFForegroundRestore
{
    public long ms { get; set; }
    public int pid { get; set; }
    public bool targetPresent { get; set; }
    public bool setForegroundOk { get; set; }
    public bool foregroundReturned { get; set; }
    public int lockError { get; set; }
}
public sealed class IFForegroundDetection
{
    public long ms { get; set; }
    public int pid { get; set; }
}
public sealed class IFForegroundGuard : IDisposable
{
    public const uint Lock = 1;
    public const uint Unlock = 2;
    [DllImport("user32.dll", SetLastError = true)] private static extern bool LockSetForegroundWindow(uint code);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    private readonly object gate = new object();
    private readonly HashSet<int> owned = new HashSet<int>();
    private readonly HashSet<int> excluded = new HashSet<int>();
    private readonly List<IFForegroundRestore> restores = new List<IFForegroundRestore>();
    private readonly List<IFForegroundDetection> detections = new List<IFForegroundDetection>();
    private readonly ManualResetEvent stopping = new ManualResetEvent(false);
    private readonly ManualResetEvent detected = new ManualResetEvent(false);
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly int intervalMs, restoreCap, detectionCap;
    private Thread thread;
    private IntPtr lastForeign = IntPtr.Zero;
    private int ownedDetections, lockAttempts, lockSuccesses, lastLockError;
    private long firstLockMs = -1;
    private bool everLocked, lastLockHeld, released, stopped;
    public IFForegroundGuard(int intervalMs, int restoreCap, int detectionCap)
    {
        this.intervalMs = intervalMs; this.restoreCap = restoreCap; this.detectionCap = detectionCap;
    }
    public int IntervalMs { get { return intervalMs; } }
    public void AddOwned(int pid) { if (pid > 0) lock (gate) owned.Add(pid); }
    // Processes the guard must never give the foreground to: SpaceEngineers2 processes it did not start.
    public void AddExcluded(int pid) { if (pid > 0) lock (gate) excluded.Add(pid); }
    private bool IsOwned(int pid) { lock (gate) return pid > 0 && owned.Contains(pid); }
    private bool IsAcceptable(IntPtr window)
    {
        if (window == IntPtr.Zero || !IsWindow(window)) return false;
        int pid = PidOf(window);
        lock (gate) return IsAcceptableTarget(true, pid, owned, excluded);
    }
    // Pure: a give-back target must exist and belong to a process that is neither owned nor excluded.
    public static bool IsAcceptableTarget(bool windowExists, int pid, ICollection<int> ownedPids, ICollection<int> excludedPids)
    {
        return windowExists && pid > 0 && !ownedPids.Contains(pid) && !excludedPids.Contains(pid);
    }
    private static int PidOf(IntPtr window)
    {
        if (window == IntPtr.Zero) return 0;
        uint pid; GetWindowThreadProcessId(window, out pid); return (int)pid;
    }
    // 0 when locked, otherwise the Win32 error (-2 once stopped). The call is made under the gate so that Stop
    // cannot release the lock between the stopped check and a new lock.
    public int TryLock()
    {
        lock (gate)
        {
            if (stopped) return -2;
            bool ok = LockSetForegroundWindow(Lock);
            int error = ok ? 0 : Marshal.GetLastWin32Error();
            lockAttempts++;
            lastLockHeld = ok;
            if (ok) { lockSuccesses++; everLocked = true; if (firstLockMs < 0) firstLockMs = clock.ElapsedMilliseconds; }
            else lastLockError = error;
            return ok ? 0 : (error == 0 ? -1 : error);
        }
    }
    public void Start()
    {
        if (thread != null) return;
        IntPtr first = GetForegroundWindow();
        if (IsAcceptable(first)) lastForeign = first;
        thread = new Thread(Run);
        thread.IsBackground = true;
        thread.Name = "IF foreground guard";
        thread.Start();
    }
    private void Run()
    {
        while (!stopping.WaitOne(intervalMs))
        {
            IntPtr window = GetForegroundWindow();
            int pid = PidOf(window);
            if (!IsOwned(pid))
            {
                if (IsAcceptable(window)) lastForeign = window;
                TryLock();
                continue;
            }
            long ms = clock.ElapsedMilliseconds;
            bool restore;
            lock (gate)
            {
                ownedDetections++;
                if (detections.Count < detectionCap) detections.Add(new IFForegroundDetection { ms = ms, pid = pid });
                restore = restores.Count < restoreCap;
            }
            detected.Set();
            if (!restore) { TryLock(); continue; }
            IntPtr target = lastForeign;
            // Checked again now: a child PID may have become owned after the target was remembered.
            bool present = IsAcceptable(target);
            if (!present) lastForeign = IntPtr.Zero;
            bool setOk = present && SetForegroundWindow(target);
            // Lock after giving it back: a lock taken first would refuse this runner's own SetForegroundWindow too.
            int lockError = TryLock();
            IntPtr after = GetForegroundWindow();
            var record = new IFForegroundRestore { ms = ms, pid = pid, targetPresent = present, setForegroundOk = setOk,
                foregroundReturned = after != IntPtr.Zero && !IsOwned(PidOf(after)), lockError = lockError };
            lock (gate) restores.Add(record);
        }
    }
    public int OwnedDetections { get { lock (gate) return ownedDetections; } }
    // Waits up to timeoutMs for the first owned detection; true once one happened. Replaces the launch loop's sleep.
    public bool WaitDetection(int timeoutMs) { return detected.WaitOne(timeoutMs); }
    public int LockAttempts { get { lock (gate) return lockAttempts; } }
    public int LockSuccesses { get { lock (gate) return lockSuccesses; } }
    // Whether the latest attempt took the lock. Windows refuses a repeat by the holder too, which then reads as not held:
    // the launch gate wants the safe side, not the running total.
    public bool LastLockHeld { get { lock (gate) return lastLockHeld; } }
    public long FirstLockMs { get { lock (gate) return firstLockMs; } }
    public int LastLockError { get { lock (gate) return lastLockError; } }
    public bool Released { get { lock (gate) return released; } }
    public IFForegroundRestore[] Restores() { lock (gate) return restores.ToArray(); }
    public IFForegroundDetection[] Detections() { lock (gate) return detections.ToArray(); }
    public void Stop()
    {
        stopping.Set();
        if (thread != null) thread.Join(5000);
        bool unlock;
        lock (gate)
        {
            stopped = true;
            lastLockHeld = false;
            unlock = everLocked && !released;
            if (unlock) released = LockSetForegroundWindow(Unlock);
        }
    }
    public void Dispose() { Stop(); }
}
'@
}

# Creates and starts the guard. -Exclude lists PIDs it must never give the foreground to (SpaceEngineers2 processes
# the runner did not start, e.g. the owner's own game). Returns $null off Windows.
function Start-SE2ForegroundGuard {
    param([int[]]$Exclude = @())
    if ($env:OS -ne 'Windows_NT') { return $null }
    Initialize-SE2ForegroundGuard
    $guard = New-Object IFForegroundGuard $script:SE2ForegroundGuardIntervalMs, $script:SE2ForegroundGuardRestoreCap, $script:SE2ForegroundGuardDetectionCap
    foreach ($id in @($Exclude)) { $guard.AddExcluded([int]$id) }
    $guard.Start()
    return $guard
}

# The initial lock outcome, recorded as since PR #71 (foregroundLock*).
function Lock-SE2Foreground {
    param($Guard)
    $record = [ordered]@{ foregroundLockRequested = $true; foregroundLocked = $false; foregroundLockError = $null }
    if ($null -eq $Guard) { $record.foregroundLockError = $(if ($env:OS -ne 'Windows_NT') { 'NotWindows' } else { 'NoGuard' }); return $record }
    try {
        $result = $Guard.TryLock()
        if ($result -eq 0) { $record.foregroundLocked = $true } else { $record.foregroundLockError = $result }
    } catch { $record.foregroundLockError = $_.Exception.GetType().Name }
    if (-not $record.foregroundLocked) {
        Write-Host ('Foreground lock refused (' + $record.foregroundLockError + '); the guard retries every ' +
            $script:SE2ForegroundGuardIntervalMs + ' ms and the focus monitor still fails the launch on any focus steal.') -ForegroundColor Yellow
    }
    return $record
}

# Stops the guard, releases every lock it took and returns its record for the controller result.
function Stop-SE2ForegroundGuard {
    param($Guard, $LockRecord)
    $record = [ordered]@{}
    if ($LockRecord) { foreach ($key in @($LockRecord.Keys)) { $record[$key] = $LockRecord[$key] } }
    if ($null -eq $Guard) {
        $record['foregroundLockReleased'] = $false
        $record['foregroundGuardOwnedDetections'] = 0
        return $record
    }
    $Guard.Stop()
    $record['foregroundLockReleased'] = $Guard.Released
    $record['foregroundGuardIntervalMs'] = $Guard.IntervalMs
    $record['foregroundGuardLockAttempts'] = $Guard.LockAttempts
    $record['foregroundGuardLockSuccesses'] = $Guard.LockSuccesses
    $record['foregroundGuardFirstLockMs'] = $(if ($Guard.FirstLockMs -ge 0) { $Guard.FirstLockMs } else { $null })
    $record['foregroundGuardLastLockError'] = $Guard.LastLockError
    $record['foregroundGuardOwnedDetections'] = $Guard.OwnedDetections
    $record['foregroundGuardDetections'] = @($Guard.Detections() | ForEach-Object { [ordered]@{ ms = $_.ms; pid = $_.pid } })
    $record['foregroundGuardRestores'] = @($Guard.Restores() | ForEach-Object { [ordered]@{ ms = $_.ms; pid = $_.pid
        targetPresent = $_.targetPresent; setForegroundOk = $_.setForegroundOk; foregroundReturned = $_.foregroundReturned; lockError = $_.lockError } })
    return $record
}
