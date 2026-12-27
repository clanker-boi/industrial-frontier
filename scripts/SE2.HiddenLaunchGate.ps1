# Gate for hidden game launches: refuses one that could take the foreground or that would run while the PC is in use.
# Read-only (imports: GetForegroundWindow, GetWindowThreadProcessId, GetLastInputInfo). It reads no window title and
# changes nothing. It adds a refusal before the launch; SE2.FocusMonitor.ps1 stays the check during it, unchanged.
#
# Why (4.1.1.97 runs, December 27; see docs/STATUS.md): the hidden game activates its window about 0.5 s after creating
# it in every launch. Windows moves the foreground only if the game may set it. A process started from the foreground
# program may, so a runner that descends from the foreground terminal passes that on. LSFW_LOCK stops it, but Windows
# can refuse the lock. Recorded launches with a refused lock: 4 of 4 took the foreground when the terminal was in front,
# 0 of 42 when another program was.
#
# Rules, before every hidden launch:
#   1. No keyboard or mouse input for the minimum idle time.
#   2. Without a held foreground lock: refuse when the foreground program is an ancestor of this runner, is a terminal
#      host, is missing, or when the ancestry cannot be read to its root (unknown counts as unsafe).
# Until the world has loaded, the launch loop asks again: new input, or rule 2, stops the launch.
$script:SE2HiddenLaunchIdleMinutes = 5
$script:SE2TerminalHosts = @('WindowsTerminal', 'OpenConsole', 'conhost')
$script:SE2AncestryRoots = @('explorer.exe', 'services.exe', 'svchost.exe')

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
    public static int ForegroundPid()
    {
        IntPtr window = GetForegroundWindow();
        if (window == IntPtr.Zero) return 0;
        uint pid; GetWindowThreadProcessId(window, out pid); return (int)pid;
    }
    // The tick of the last keyboard or mouse input, or -1 when Windows does not say.
    public static long LastInputTick()
    {
        var info = new LastInput(); info.size = (uint)Marshal.SizeOf(typeof(LastInput));
        return GetLastInputInfo(ref info) ? (long)info.tick : -1;
    }
    // Both ticks are 32-bit and wrap together.
    public static double SecondsSince(long tick) { return unchecked((uint)Environment.TickCount - (uint)tick) / 1000.0; }
}
'@
}

# Pure: walks parent links from ProcessId up to a desktop or service root. Processes: ProcessId, ParentProcessId, Name,
# CreationDate. A parent that is gone, or that is younger than its child (a reused PID), leaves the ancestry incomplete.
function Get-SE2ProcessAncestry {
    param([object[]]$Processes, [int]$ProcessId)
    $byId = @{}
    foreach ($item in @($Processes)) { $byId[[int]$item.ProcessId] = $item }
    $pids = [Collections.Generic.List[int]]::new()
    $current = $byId[$ProcessId]
    while ($current) {
        if ($script:SE2AncestryRoots -contains [string]$current.Name) { return @{ pids = $pids.ToArray(); complete = $true } }
        if ($pids.Contains([int]$current.ProcessId)) { break }
        $pids.Add([int]$current.ProcessId)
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

# Pure: $null when the launch may go ahead, otherwise the reason it may not.
function Get-SE2ForegroundRefusal {
    param([string]$Relation, [bool]$LockHeld)
    if ($LockHeld -or $Relation -ceq 'other') { return $null }
    $why = switch -CaseSensitive ($Relation) {
        'ancestor' { 'this runner was started from the program in the foreground' }
        'terminal' { 'a terminal is in the foreground' }
        'none' { 'no program is in the foreground' }
        default { 'it is unknown whether this runner was started from the program in the foreground' }
    }
    return ($why + ' and Windows refused the foreground lock, so the hidden game could take the foreground')
}
function Get-SE2IdleRefusal {
    param([double]$IdleSeconds, [int]$MinIdleMinutes)
    # Negative: Windows did not report the last input.
    if ($IdleSeconds -ge 60 * $MinIdleMinutes) { return $null }
    if ($IdleSeconds -lt 0) { return 'the time of the last keyboard or mouse input is unknown' }
    return ('the PC was used ' + [int][Math]::Floor($IdleSeconds) + ' s ago (needs ' + $MinIdleMinutes + ' idle minutes)')
}

function Read-SE2ForegroundRelation {
    param([hashtable]$Ancestry)
    $foreground = [IFHiddenLaunchGate]::ForegroundPid()
    $name = ''
    if ($foreground -gt 0) { try { $name = (Get-Process -Id $foreground -ErrorAction Stop).ProcessName } catch { } }
    return Get-SE2ForegroundRelation $foreground $name $Ancestry
}

# Throws unless a hidden launch may start now. Returns the state Get-SE2HiddenLaunchStop compares against.
function Assert-SE2HiddenLaunchAllowed {
    param([bool]$LockHeld, [ValidateRange(1, 240)][int]$MinIdleMinutes = $script:SE2HiddenLaunchIdleMinutes)
    if ($env:OS -ne 'Windows_NT') { throw 'HIDDEN LAUNCH REFUSED: the gate needs Windows.' }
    Initialize-SE2HiddenLaunchGate
    $ancestry = Get-SE2ProcessAncestry @(Get-CimInstance Win32_Process -Property ProcessId, ParentProcessId, Name, CreationDate) $PID
    $tick = [IFHiddenLaunchGate]::LastInputTick()
    $idle = $(if ($tick -ge 0) { [IFHiddenLaunchGate]::SecondsSince($tick) } else { -1 })
    $relation = Read-SE2ForegroundRelation $ancestry
    $reasons = @(@((Get-SE2IdleRefusal $idle $MinIdleMinutes), (Get-SE2ForegroundRefusal $relation $LockHeld)) | Where-Object { $_ })
    if ($reasons.Count) { throw ('HIDDEN LAUNCH REFUSED: ' + ($reasons -join '; ') + '. The game was not started.') }
    return @{ ancestry = $ancestry; inputTick = $tick; idleSeconds = [Math]::Round($idle, 1); relation = $relation; lockHeld = $LockHeld }
}

# During the start, before the world has loaded: the reason to stop the launch now, or $null.
function Get-SE2HiddenLaunchStop {
    param([hashtable]$State, [bool]$LockHeld)
    if ([IFHiddenLaunchGate]::LastInputTick() -ne $State.inputTick) { return 'the PC is in use again' }
    return Get-SE2ForegroundRefusal (Read-SE2ForegroundRelation $State.ancestry) $LockHeld
}
