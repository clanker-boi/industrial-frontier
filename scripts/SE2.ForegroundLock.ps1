# Foreground lock for owned hidden launches (Test-SE2Lifecycle.ps1). Kept apart from SE2.FocusMonitor.ps1, which stays
# read-only and remains the check: this file only refuses other processes the right to take the foreground.

# Foreground lock. Windows lets a process that the foreground process started call SetForegroundWindow, and passes that
# right down to its children. Our runner descends from the foreground terminal, so the game inherited the right and its
# renderer brought the hidden window to the foreground once while creating the device (6-7 s after launch, December 5,
# only while the owner was idle in this terminal). LockSetForegroundWindow(LSFW_LOCK) refuses SetForegroundWindow to
# every other process until LSFW_UNLOCK. The runner takes the lock just before it starts the game and releases it in
# the launch's finally block. It changes no system setting, window, z-order or registry value. If the lock is refused
# (the runner is not allowed to take it), the launch goes ahead and the focus monitor (SE2.FocusMonitor.ps1) remains the check.
function Initialize-SE2ForegroundLock {
    if ('IFForegroundLock' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class IFForegroundLock
{
    public const uint Lock = 1;
    public const uint Unlock = 2;
    [DllImport("user32.dll", SetLastError = true)] private static extern bool LockSetForegroundWindow(uint code);
    public static int Call(uint code) { return LockSetForegroundWindow(code) ? 0 : Marshal.GetLastWin32Error() | int.MinValue; }
}
'@
}

# Returns the lock record kept in the controller result: locked, the Win32 error when refused, released later.
function Lock-SE2Foreground {
    $record = [ordered]@{ foregroundLockRequested = $true; foregroundLocked = $false; foregroundLockError = $null; foregroundLockReleased = $false }
    if ($env:OS -ne 'Windows_NT') { $record.foregroundLockError = 'NotWindows'; return $record }
    try {
        Initialize-SE2ForegroundLock
        $result = [IFForegroundLock]::Call([IFForegroundLock]::Lock)
        if ($result -eq 0) { $record.foregroundLocked = $true }
        else { $record.foregroundLockError = ($result -band 0x7FFFFFFF) }
    } catch { $record.foregroundLockError = $_.Exception.GetType().Name }
    if (-not $record.foregroundLocked) {
        Write-Host ('Foreground lock refused (' + $record.foregroundLockError + '); the focus monitor still fails the launch on any focus steal.') -ForegroundColor Yellow
    }
    return $record
}

function Unlock-SE2Foreground {
    param($Record)
    if ($null -eq $Record -or -not $Record.foregroundLocked -or $Record.foregroundLockReleased) { return }
    try { $Record.foregroundLockReleased = ([IFForegroundLock]::Call([IFForegroundLock]::Unlock) -eq 0) } catch { }
}
