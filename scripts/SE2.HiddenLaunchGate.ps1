# Gate for hidden game launches: refuses one that could take the foreground or that would run while the PC is in use.
# Read-only: it reads the clock, the last input time, the foreground process, one system setting and the notification
# state. It reads no window title and changes nothing. It adds a refusal before the launch; SE2.FocusMonitor.ps1 stays the
# check during it, unchanged.
#
# Why (4.1.1.97 runs, December 27; see docs/STATUS.md): the hidden game activates its window about 0.5 s after creating
# it in every launch. Windows moves the foreground only if the game may set it. Recorded launches with a refused
# LSFW_LOCK: 4 of 4 took the foreground when the terminal that started the runner was in front, 0 of 42 when another
# program was. All four were also the second launch of their runner, so the launch order may be the cause instead.
#
# Rules, before every hidden launch. Anything that cannot be read counts as unsafe:
#   1. No keyboard or mouse input for the minimum idle time. A gamepad does not count as input for Windows, hence rule 2.
#   2. No full-screen program, presentation or Store app in front (SHQueryUserNotificationState).
#   3. Without a held foreground lock: refuse when the foreground program is an ancestor of this runner (Explorer
#      included), is a terminal or console client, is missing, or when the ancestry cannot be read to its root.
#   4. Without a held foreground lock: refuse when the foreground lock timeout could run out during the start. After that
#      much time without input, Windows lets any program take the foreground.
#   5. The PC is not locked (LockApp or LogonUI in front, or notification state 1, which a screen saver also gives): the lock
#      screen hides what is behind it, for example a terminal. -AllowLockedSession skips this rule only. It needs the owner's
#      permission: it has not been shown that the game renders, or leaves the focus alone, on a locked PC.
# "Held" means the guard's latest lock attempt succeeded. Windows refuses a repeat by the holder too (error 5), so a lock
# usually counts as held only until the next attempt, 25 ms later. That is the safe side.
# Until the world has loaded, every runner asks again: new input, or rule 2, 3, 4 or 5, stops the launch.
$script:SE2HiddenLaunchIdleMinutes = 5
# Rule 4: the longest launch timeout of the runners before the start, and a short margin while it runs.
$script:SE2StartupWindowSeconds = 900
$script:SE2RecheckWindowSeconds = 60
$script:SE2TerminalHosts = @('WindowsTerminal', 'OpenConsole', 'conhost', 'cmd', 'powershell', 'pwsh', 'Code', 'Code - Insiders', 'alacritty')
$script:SE2AncestryRoots = @('explorer.exe', 'services.exe', 'svchost.exe')
$script:SE2LockScreens = @('LockApp', 'LogonUI')
# QUNS_NOT_PRESENT (rule 5 judges it), QUNS_ACCEPTS_NOTIFICATIONS, QUNS_QUIET_TIME. Refused: 2 busy (full screen), 3 Direct3D full screen,
# 4 presentation, 7 Store app, and any value not known here.
$script:SE2QuietNotificationStates = @(1, 5, 6)

function Initialize-SE2HiddenLaunchGate {
    if ('IFHiddenLaunchGate' -as [type]) { return }
    # C# 5 only: Windows PowerShell 5.1 compiles this too.
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class IFHiddenLaunchGate
{
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint size; public uint tick; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, out uint value, uint update);
    [DllImport("kernel32.dll")] private static extern uint GetTickCount();
    [DllImport("kernel32.dll")] private static extern ulong GetTickCount64();
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    private const uint GetForegroundLockTimeout = 0x2000;
    public static int ForegroundPid()
    {
        IntPtr window = GetForegroundWindow();
        if (window == IntPtr.Zero) return 0;
        uint pid; GetWindowThreadProcessId(window, out pid); return (int)pid;
    }
    // The clock of GetLastInputInfo. Not the .NET tick count: since .NET 11 that one leaves out the time the PC slept.
    public static long Now() { return GetTickCount(); }
    public static double UptimeMs() { return GetTickCount64(); }
    // The tick of the last keyboard or mouse input, or -1 when Windows does not say.
    public static long LastInputTick()
    {
        var info = new LastInput(); info.size = (uint)Marshal.SizeOf(typeof(LastInput));
        return GetLastInputInfo(ref info) ? (long)info.tick : -1;
    }
    // Pure: ms from tick to now, both 32-bit and wrapping every 49.7 days. -1 (unknown) for a missing tick, one later
    // than now (which also covers 24.9 days and more: the two look the same) and one from before the PC started.
    public static long AgeMs(long now, long tick, double uptimeMs)
    {
        if (tick <= 0) return -1;
        int age = unchecked((int)((uint)now - (uint)tick));
        return age < 0 || age > uptimeMs ? -1 : age;
    }
    // How long after the last input Windows still refuses to let a program take the foreground, or -1 when unknown.
    public static long ForegroundLockTimeoutMs()
    {
        uint value; return SystemParametersInfo(GetForegroundLockTimeout, 0, out value, 0) ? (long)value : -1;
    }
    // QUERY_USER_NOTIFICATION_STATE, or 0 when unknown.
    public static int NotificationState() { int state; return SHQueryUserNotificationState(out state) == 0 ? state : 0; }
}
'@
}

# Pure: walks parent links from ProcessId up to a desktop or service root. Processes: ProcessId, ParentProcessId, Name,
# CreationDate. Explorer counts as an ancestor when it ends the chain. A parent that is gone, or that is younger than its
# child (a reused PID), leaves the ancestry incomplete.
function Get-SE2ProcessAncestry {
    param([object[]]$Processes, [int]$ProcessId)
    $byId = @{}
    foreach ($item in @($Processes)) { $byId[[int]$item.ProcessId] = $item }
    $pids = [Collections.Generic.List[int]]::new()
    $current = $byId[$ProcessId]
    while ($current) {
        if ($pids.Contains([int]$current.ProcessId)) { break }
        $pids.Add([int]$current.ProcessId)
        if ($script:SE2AncestryRoots -contains [string]$current.Name) { return @{ pids = $pids.ToArray(); complete = $true } }
        $parent = $byId[[int]$current.ParentProcessId]
        if (-not $parent -or $null -eq $parent.CreationDate -or $null -eq $current.CreationDate -or
            $parent.CreationDate -gt $current.CreationDate) { break }
        $current = $parent
    }
    return @{ pids = $pids.ToArray(); complete = $false }
}

# Pure: how the foreground program relates to this runner.
function Get-SE2ForegroundRelation {
    param([int]$ForegroundPid, [string]$ForegroundName, [hashtable]$Ancestry)
    if ($ForegroundPid -le 0) { return 'none' }
    if (@($Ancestry.pids) -contains $ForegroundPid) { return 'ancestor' }
    if ($script:SE2TerminalHosts -contains $ForegroundName) { return 'terminal' }
    if (-not $Ancestry.complete -or -not $ForegroundName) { return 'unknown' }
    return 'other'
}

# Pure rules: $null when the launch may go ahead, otherwise the reason it may not.
function Get-SE2IdleRefusal {
    param([double]$IdleSeconds, [int]$MinIdleMinutes)
    # Negative: the time of the last input is missing or implausible.
    if ($IdleSeconds -ge 60 * $MinIdleMinutes) { return $null }
    if ($IdleSeconds -lt 0) { return 'the time of the last keyboard or mouse input is unknown' }
    return ('the PC was used ' + [int][Math]::Floor($IdleSeconds) + ' s ago (needs ' + $MinIdleMinutes + ' idle minutes)')
}
function Get-SE2NotificationRefusal {
    param([int]$State)
    if ($script:SE2QuietNotificationStates -contains $State) { return $null }
    return ('a full-screen program or a presentation may be running (notification state ' + $State + ')')
}
function Test-SE2LockedSession {
    param([string]$ForegroundName, [int]$State)
    return ($State -eq 1 -or $script:SE2LockScreens -contains $ForegroundName)
}
function Get-SE2LockedRefusal {
    param([bool]$Locked, [bool]$AllowLockedSession)
    if (-not $Locked -or $AllowLockedSession) { return $null }
    return 'the PC is locked or shows a screen saver, which hides the program that is really in front'
}
function Get-SE2ForegroundRefusal {
    param([string]$Relation, [bool]$LockHeld)
    if ($LockHeld -or $Relation -ceq 'other') { return $null }
    $why = switch -CaseSensitive ($Relation) {
        'ancestor' { 'this runner was started from the program in the foreground' }
        'terminal' { 'a terminal is in the foreground' }
        'none' { 'no program is in the foreground' }
        default { 'it is unknown whether this runner was started from the program in the foreground' }
    }
    return ($why + ' and the foreground lock is not held, so the hidden game could take the foreground')
}
function Get-SE2LockTimeoutRefusal {
    param([long]$TimeoutMs, [double]$IdleSeconds, [int]$WindowSeconds, [bool]$LockHeld)
    if ($LockHeld) { return $null }
    if ($TimeoutMs -lt 0 -or $IdleSeconds -lt 0) { return 'it is unknown whether Windows still protects the foreground' }
    if ($TimeoutMs -gt 1000 * ($IdleSeconds + $WindowSeconds)) { return $null }
    return ('Windows protects the foreground for only ' + [int][Math]::Floor($TimeoutMs / 1000) + ' s after the last input, which could end during the start')
}

function Read-SE2LaunchConditions {
    param([hashtable]$Ancestry)
    $foreground = [IFHiddenLaunchGate]::ForegroundPid()
    $name = ''
    if ($foreground -gt 0) { try { $name = (Get-Process -Id $foreground -ErrorAction Stop).ProcessName } catch { } }
    $notification = [IFHiddenLaunchGate]::NotificationState()
    # The input tick is read before the clock, so new input in between cannot look like input from the future.
    $tick = [IFHiddenLaunchGate]::LastInputTick()
    $clock = [IFHiddenLaunchGate]::Now()
    $age = [IFHiddenLaunchGate]::AgeMs($clock, $tick, [IFHiddenLaunchGate]::UptimeMs())
    return @{ clock = $clock; inputTick = $tick; idleSeconds = $(if ($age -ge 0) { $age / 1000.0 } else { -1 })
        relation = (Get-SE2ForegroundRelation $foreground $name $Ancestry)
        lockTimeoutMs = [IFHiddenLaunchGate]::ForegroundLockTimeoutMs(); notificationState = $notification
        locked = (Test-SE2LockedSession $name $notification) }
}

# Pure: every reason, except the minimum idle time, why these conditions are unsafe.
function Get-SE2ConditionRefusals {
    param([hashtable]$Conditions, [bool]$LockHeld, [int]$WindowSeconds, [bool]$AllowLockedSession)
    return @(@((Get-SE2LockedRefusal $Conditions.locked $AllowLockedSession), (Get-SE2NotificationRefusal $Conditions.notificationState), (Get-SE2ForegroundRefusal $Conditions.relation $LockHeld),
        (Get-SE2LockTimeoutRefusal $Conditions.lockTimeoutMs $Conditions.idleSeconds $WindowSeconds $LockHeld)) | Where-Object { $_ })
}

# Throws unless a hidden launch may start now. -Guard: the running foreground guard, if this runner has one.
# -AllowLockedSession: rule 5, only with the owner's permission. Returns the state that Get-SE2HiddenLaunchStop compares against and Get-SE2LaunchGateRecord reports.
function Assert-SE2HiddenLaunchAllowed {
    param($Guard = $null, [ValidateRange(1, 240)][int]$MinIdleMinutes = $script:SE2HiddenLaunchIdleMinutes, [switch]$AllowLockedSession)
    if ($env:OS -ne 'Windows_NT') { throw 'HIDDEN LAUNCH REFUSED: the gate needs Windows.' }
    Initialize-SE2HiddenLaunchGate
    $ancestry = Get-SE2ProcessAncestry @(Get-CimInstance Win32_Process -Property ProcessId, ParentProcessId, Name, CreationDate) $PID
    $now = Read-SE2LaunchConditions $ancestry
    $held = [bool]($Guard -and $Guard.LastLockHeld)
    $reasons = @(@(Get-SE2IdleRefusal $now.idleSeconds $MinIdleMinutes) + @(Get-SE2ConditionRefusals $now $held $script:SE2StartupWindowSeconds $AllowLockedSession) | Where-Object { $_ })
    if ($reasons.Count) { throw ('HIDDEN LAUNCH REFUSED: ' + ($reasons -join '; ') + '. The game was not started.') }
    return @{ ancestry = $ancestry; start = $now; lockHeld = $held; allowLockedSession = [bool]$AllowLockedSession; inputTickChanged = $false; inputChangedAfterMs = $null; checks = 0 }
}

# During the start, before the world has loaded: the reason to stop the launch now, or $null.
function Get-SE2HiddenLaunchStop {
    param([hashtable]$State, $Guard = $null)
    $now = Read-SE2LaunchConditions $State.ancestry
    $State.checks++
    if ($now.inputTick -ne $State.start.inputTick) {
        # Kept for the first real run: input right after the window is created would mean the game's own start causes it.
        $State.inputTickChanged = $true
        if ($now.inputTick -ge 0) { $State.inputChangedAfterMs = [IFHiddenLaunchGate]::AgeMs($now.inputTick, $State.start.clock, [IFHiddenLaunchGate]::UptimeMs()) }
        return 'the last keyboard or mouse input changed: the PC is in use again'
    }
    $reasons = @(Get-SE2ConditionRefusals $now ([bool]($Guard -and $Guard.LastLockHeld)) $script:SE2RecheckWindowSeconds $State.allowLockedSession)
    if ($reasons.Count) { return ($reasons -join '; ') }
    return $null
}

# What the gate saw, for the run's result file. inputTickChanged: whether the last-input tick moved during the start;
# inputChangedAfterMs: when, counted from the gate's pass right before the start.
function Get-SE2LaunchGateRecord {
    param([hashtable]$State, [string]$StopReason)
    return [ordered]@{ idleSeconds = [Math]::Round($State.start.idleSeconds, 1); foregroundRelation = $State.start.relation
        lockHeld = $State.lockHeld; lockTimeoutMs = $State.start.lockTimeoutMs; notificationState = $State.start.notificationState
        lockedSession = $State.start.locked; allowLockedSession = $State.allowLockedSession
        startChecks = $State.checks; inputTickChanged = $State.inputTickChanged
        inputChangedAfterMs = $State.inputChangedAfterMs; stopReason = $(if ($StopReason) { $StopReason } else { $null }) }
}
