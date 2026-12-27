# SE2.HiddenLaunchGate.ps1: a hidden launch is refused while the PC is in use or when the game could take the foreground.
# Starts no game and changes no window.
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.HiddenLaunchGate.ps1')
function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }

# ---- ancestry ----
$t = [DateTime]::new(2026, 1, 1, 12, 0, 0)
function New-Row([int]$Id, [int]$Parent, [string]$Name, $Created) {
    [pscustomobject]@{ ProcessId = $Id; ParentProcessId = $Parent; Name = $Name; CreationDate = $Created }
}
$rows = @((New-Row 10 1 'explorer.exe' $t), (New-Row 20 10 'WindowsTerminal.exe' $t.AddMinutes(1)),
    (New-Row 30 20 'shell.exe' $t.AddMinutes(2)), (New-Row 40 30 'pwsh.exe' $t.AddMinutes(3)), (New-Row 50 10 'browser.exe' $t.AddMinutes(4)))
$chain = Get-SE2ProcessAncestry $rows 40
Assert-True ($chain.complete -and ($chain.pids -join ',') -ceq '40,30,20,10') ('Wrong ancestry: ' + ($chain.pids -join ','))
$gone = Get-SE2ProcessAncestry @($rows | Where-Object ProcessId -NE 30) 40
Assert-True (-not $gone.complete -and ($gone.pids -join ',') -ceq '40') 'A missing parent must leave the ancestry incomplete.'
$reused = Get-SE2ProcessAncestry @($rows[0], $rows[1], (New-Row 30 20 'other.exe' $t.AddMinutes(9)), $rows[3]) 40
Assert-True (-not $reused.complete -and ($reused.pids -join ',') -ceq '40') 'A parent younger than its child is a reused PID.'
$loop = Get-SE2ProcessAncestry @((New-Row 1 2 'a.exe' $t), (New-Row 2 1 'b.exe' $t)) 1
Assert-True (-not $loop.complete) 'A parent loop must end and be incomplete.'
Assert-True (-not (Get-SE2ProcessAncestry @() 40).complete) 'No process list is incomplete.'

# ---- foreground rule ----
foreach ($case in @(
        @(20, 'WindowsTerminal', $chain, 'ancestor'), @(30, 'shell', $chain, 'ancestor'), @(99, 'WindowsTerminal', $chain, 'terminal'),
        @(98, 'conhost', $chain, 'terminal'), @(0, '', $chain, 'none'), @(50, 'browser', $chain, 'other'), @(10, 'explorer', $chain, 'ancestor'),
        @(97, 'explorer', $chain, 'other'), @(96, 'cmd', $chain, 'terminal'), @(96, 'powershell', $chain, 'terminal'), @(96, 'pwsh', $chain, 'terminal'),
        @(96, 'Code', $chain, 'terminal'), @(96, 'alacritty', $chain, 'terminal'),
        @(50, 'browser', $gone, 'unknown'), @(50, '', $chain, 'unknown'))) {
    $relation = Get-SE2ForegroundRelation $case[0] $case[1] $case[2]
    Assert-True ($relation -ceq $case[3]) ("Foreground {0} '{1}': expected {2}, got {3}" -f $case[0], $case[1], $case[3], $relation)
}
foreach ($relation in 'ancestor', 'terminal', 'none', 'unknown', 'somethingNew') {
    Assert-True ([bool](Get-SE2ForegroundRefusal $relation $false)) "Without the lock '$relation' must be refused."
    Assert-True ($null -eq (Get-SE2ForegroundRefusal $relation $true)) "With the lock held '$relation' may go ahead."
}
Assert-True ($null -eq (Get-SE2ForegroundRefusal 'other' $false)) 'Another program in the foreground may go ahead.'

# ---- idle rule ----
foreach ($seconds in -1, 0, 60, 299.9) { Assert-True ([bool](Get-SE2IdleRefusal $seconds 5)) "$seconds s idle must be refused." }
Assert-True ($null -eq (Get-SE2IdleRefusal 300 5)) 'Five idle minutes must be enough.'

# ---- notification state: a gamepad is no input for Windows, so a full-screen program must refuse by itself ----
foreach ($state in 0, 2, 3, 4, 7, 8, -1) { Assert-True ([bool](Get-SE2NotificationRefusal $state)) "Notification state $state must be refused." }
foreach ($state in 1, 5, 6) { Assert-True ($null -eq (Get-SE2NotificationRefusal $state)) "Notification state $state may go ahead." }

# ---- locked PC ----
foreach ($case in @(@('LockApp', 5, $true), @('LogonUI', 5, $true), @('browser', 1, $true), @('', 1, $true), @('browser', 5, $false), @('', 5, $false))) {
    Assert-True ((Test-SE2LockedSession $case[0] $case[1]) -eq $case[2]) ('Wrong lock state for: ' + ($case -join ','))
}
Assert-True ([bool](Get-SE2LockedRefusal $true $false) -and $null -eq (Get-SE2LockedRefusal $true $true) -and $null -eq (Get-SE2LockedRefusal $false $false)) 'A locked PC is refused unless the switch allows it.'

# ---- lock timeout rule ----
foreach ($case in @(@(200000, 300, 900), @(1200000, 300, 900), @(0, 300, 60), @(-1, 300, 60), @(2147483647, -1, 60), @(2147483647, 2147400, 900))) {
    Assert-True ([bool](Get-SE2LockTimeoutRefusal $case[0] $case[1] $case[2] $false)) ('Lock timeout must be refused: ' + ($case -join ','))
    Assert-True ($null -eq (Get-SE2LockTimeoutRefusal $case[0] $case[1] $case[2] $true)) 'A held lock does not depend on the timeout.'
}
Assert-True ($null -eq (Get-SE2LockTimeoutRefusal 1200001 300 900 $false)) 'A timeout beyond the idle time plus the start may go ahead.'
Assert-True ($null -eq (Get-SE2LockTimeoutRefusal 2147483647 4000 900 $false)) 'The usual timeout may go ahead.'

# ---- rules together ----
$good = @{ inputTick = 5; idleSeconds = 400; relation = 'other'; lockTimeoutMs = 2147483647; notificationState = 5; locked = $false }
Assert-True (@(Get-SE2ConditionRefusals $good $false 900).Count -eq 0) 'Safe conditions must pass.'
foreach ($bad in @(@('relation', 'terminal', 0), @('lockTimeoutMs', 200000, 0), @('notificationState', 3, 1), @('locked', $true, 1))) {
    $changed = $good.Clone(); $changed[$bad[0]] = $bad[1]
    Assert-True (@(Get-SE2ConditionRefusals $changed $false 900).Count -eq 1) ($bad[0] + ' must refuse on its own.')
    Assert-True (@(Get-SE2ConditionRefusals $changed $true 900).Count -eq $bad[2]) ($bad[0] + ' with the lock held.')
}

# The switch lifts the lock-screen rule and nothing else.
$lockedPc = $good.Clone(); $lockedPc.locked = $true; $lockedPc.notificationState = 1
Assert-True (@(Get-SE2ConditionRefusals $lockedPc $false 900 $true).Count -eq 0) 'An allowed locked session must pass.'
foreach ($bad in @(@('relation', 'terminal'), @('relation', 'none'), @('lockTimeoutMs', 200000), @('idleSeconds', -1), @('notificationState', 3))) {
    $changed = $lockedPc.Clone(); $changed[$bad[0]] = $bad[1]
    Assert-True (@(Get-SE2ConditionRefusals $changed $false 900 $true).Count -eq 1) ($bad[0] + ' must still refuse with the switch.')
}

# ---- read-only ----
$source = Get-Content -LiteralPath (Join-Path $repo 'scripts/SE2.HiddenLaunchGate.ps1') -Raw
$imports = @([regex]::Matches($source, 'DllImport\("(\w+)\.dll"\)\] private static extern \w+ (\w+)\(') | ForEach-Object { $_.Groups[1].Value + '.' + $_.Groups[2].Value } | Sort-Object)
Assert-True (([regex]::Matches($source, 'DllImport')).Count -eq 7 -and
    ($imports -join ',') -ceq 'kernel32.GetTickCount,kernel32.GetTickCount64,shell32.SHQueryUserNotificationState,user32.GetForegroundWindow,user32.GetLastInputInfo,user32.GetWindowThreadProcessId,user32.SystemParametersInfo') ('Gate imports beyond its allowlist: ' + ($imports -join ','))
# SystemParametersInfo can also write: only the one read (0x2000), once, without an update flag.
Assert-True (([regex]::Matches($source, 'SystemParametersInfo\(')).Count -eq 2 -and $source.Contains('SystemParametersInfo(GetForegroundLockTimeout, 0, out value, 0)') -and
    $source.Contains('GetForegroundLockTimeout = 0x2000;') -and -not $source.Contains('0x2001')) 'The gate may only read the lock timeout.'
foreach ($file in 'scripts/SE2.HiddenLaunchGate.ps1', 'probes/visible-check/Invoke-VisibleCheck.ps1') {
    Assert-True (-not (Get-Content -LiteralPath (Join-Path $repo $file) -Raw).Contains('Environment.TickCount')) ($file + ': the .NET tick count is not the input clock.')
}

# ---- wiring: every script that starts a hidden game asks the gate right before the start ----
function Test-GateBeforeStart([string]$Text) {
    $gateAt = $Text.IndexOf('Assert-SE2HiddenLaunchAllowed')
    $startAt = $Text.IndexOf('[Diagnostics.Process]::Start($start)')
    return ($gateAt -ge 0 -and $startAt -gt $gateAt)
}
$hidden = @(Get-ChildItem -LiteralPath (Join-Path $repo 'scripts'), (Join-Path $repo 'probes'), (Join-Path $repo 'packaging') -Recurse -Filter '*.ps1' -File |
    Where-Object { $text = Get-Content -LiteralPath $_.FullName -Raw; $text.Contains("'-hiddenWindow'") -and $text.Contains('[Diagnostics.Process]::Start($start)') })
Assert-True ((@($hidden | ForEach-Object { $_.Name } | Sort-Object) -join ',') -ceq
    'Invoke-VisibleCheck.ps1,Run-HarmonyProbe.ps1,Run-LaunchFlagProbe.ps1,Test-SE2Lifecycle.ps1') ('Hidden launchers changed: ' + (@($hidden | ForEach-Object { $_.Name }) -join ','))
foreach ($file in $hidden) {
    $text = Get-Content -LiteralPath $file.FullName -Raw
    Assert-True (Test-GateBeforeStart $text) ($file.Name + ' starts a hidden game without the gate.')
    Assert-True (-not (Test-GateBeforeStart ($text -replace 'Assert-SE2HiddenLaunchAllowed', 'Skipped'))) 'The wiring check missed a missing gate.'
}
# -AllowLockedSession: a plain switch in every launcher (off by default), passed to the gate, with the owner's permission named.
foreach ($file in @($hidden | ForEach-Object { $_.FullName }) + (Join-Path $repo 'scripts/Test-DeviceWindow.ps1')) {
    $errors = $null; $tokens = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile($file, [ref]$tokens, [ref]$errors)
    $parameter = @($ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -ceq 'AllowLockedSession' })
    $text = Get-Content -LiteralPath $file -Raw
    Assert-True ($parameter.Count -eq 1 -and $parameter[0].StaticType -eq [switch] -and $null -eq $parameter[0].DefaultValue) ($file + ': -AllowLockedSession must be a switch without a default.')
    Assert-True ($text.Contains("Needs the owner's permission") -and $text -match 'Assert-SE2HiddenLaunchAllowed[^\r\n]* -AllowLockedSession:\$AllowLockedSession') ($file + ': the switch must name the permission and reach the gate.')
}
$launcher = (Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw) -replace "`r`n", "`n"
Assert-True ($launcher.Contains("            if (`$focusHit) { break }`n") -and
    $launcher.Contains("            if (`$null -eq `$worldLoadedAt) {`n                `$gateStop = Get-SE2HiddenLaunchStop `$launchGate `$foregroundGuard`n                if (`$gateStop) { break }")) 'The launch loop must keep asking the gate until the world has loaded.'
$violationAt = $launcher.IndexOf('if (-not $Observe) { throw $focusViolation }')
$stopAt = $launcher.IndexOf("    if (`$gateStop) { throw ('HIDDEN LAUNCH STOPPED: '")
Assert-True ($violationAt -gt 0 -and $stopAt -gt $violationAt) 'A gate stop must fail every launch, after the focus violation check.'
Assert-True ($launcher.Contains('[ValidateRange(1, 240)][int]$MinIdleMinutes = 5')) 'The idle minimum is 5 minutes by default and cannot be 0.'
Assert-True ($launcher.Contains("`$controllerResult['launchGate'] = Get-SE2LaunchGateRecord `$launchGate `$gateStop")) 'The gate record belongs in the controller result.'
# The probes: gate and focus monitor before the start, both asked in the loop, the violation reported first.
foreach ($path in 'probes/harmony/Run-HarmonyProbe.ps1', 'probes/launch-flags/Run-LaunchFlagProbe.ps1') {
    $text = Get-Content -LiteralPath (Join-Path $repo $path) -Raw
    $last = -1
    foreach ($needle in '$launchGate = Assert-SE2HiddenLaunchAllowed', '$focusMonitor = Start-SE2FocusMonitor', '[Diagnostics.Process]::Start($start)', '$focusMonitor.AddOwned($process.Id)',
        '$focusMonitor.AddOwned([int]$c.ProcessId)', 'if ($focusMonitor.AnyForeground([int[]]@($owned))) { $focusHit = $true; break }',
        'if ($null -eq $loadedAt) { $gateStop = Get-SE2HiddenLaunchStop $launchGate; if ($gateStop) { break } }', '$focusRaw = Stop-SE2FocusMonitor $focusMonitor',
        'if ($focusViolation) { throw $focusViolation }', "if (`$gateStop) { throw ('HIDDEN LAUNCH STOPPED: '") {
        $at = $text.IndexOf($needle)
        Assert-True ($at -gt $last) ($path + ' misses or misplaces: ' + $needle)
        $last = $at
    }
}

# ---- live, read-only ----
if ($env:OS -eq 'Windows_NT') {
    Initialize-SE2HiddenLaunchGate
    # Against kernel32 itself, not the .NET count, which differs by the time the PC slept.
    Add-Type -TypeDefinition 'public static class IFGateTestClock { [System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern uint GetTickCount(); }'
    $before = [long][IFGateTestClock]::GetTickCount(); $gateNow = [IFHiddenLaunchGate]::Now(); $after = [long][IFGateTestClock]::GetTickCount()
    Assert-True ($after -lt $before -or ($gateNow -ge $before -and $gateNow -le $after)) "The gate clock is not GetTickCount: $before, $gateNow, $after"
    $max = [double]1e12
    foreach ($case in @(@(5000, 2000, $max, 3000), @(5000, 5000, $max, 0), @(1000, 4294966296, $max, 2000), @(2147483648, 1, $max, 2147483647),
            @(5000, 5001, $max, -1), @(4226030000, 1000, $max, -1), @(5000, 0, $max, -1), @(5000, -1, $max, -1), @(1000, 4026531840, 1000, -1))) {
        $got = [IFHiddenLaunchGate]::AgeMs($case[0], $case[1], $case[2])
        Assert-True ($got -eq $case[3]) ("Age of tick {1} at {0}: expected {2}, got {3}" -f $case[0], $case[1], $case[3], $got)
    }
    $live = Get-SE2ProcessAncestry @(Get-CimInstance Win32_Process -Property ProcessId, ParentProcessId, Name, CreationDate) $PID
    Assert-True (@($live.pids)[0] -eq $PID) 'The live ancestry must start at this process.'
    $read = Read-SE2LaunchConditions $live
    Assert-True ($read.lockTimeoutMs -ge -1 -and $read.notificationState -ge 0 -and $read.notificationState -le 7 -and
        ($read.idleSeconds -eq -1 -or ($read.idleSeconds -ge 0 -and $read.idleSeconds * 1000 -le [IFHiddenLaunchGate]::UptimeMs()))) 'The live conditions do not read.'
    # The two outcomes a live call can have: a refusal that names the gate, or a complete state.
    $state = $null
    try { $state = Assert-SE2HiddenLaunchAllowed -MinIdleMinutes 240 } catch { Assert-True ($_.Exception.Message.StartsWith('HIDDEN LAUNCH REFUSED: ')) $_.Exception.Message }
    if ($state) { Assert-True ($state.start.relation -ceq 'other' -and $state.start.idleSeconds -ge 14400) 'The gate let an unsafe state through.' }

    # The recheck, with the live reading replaced.
    $script:fake = $good.Clone(); $script:fake.clock = 1000; $script:fake.inputTick = 500
    function Read-SE2LaunchConditions { param([hashtable]$Ancestry) return $script:fake.Clone() }
    function New-State { return @{ ancestry = $live; start = $script:fake.Clone(); lockHeld = $false; allowLockedSession = $false; inputTickChanged = $false; inputChangedAfterMs = $null; checks = 0 } }
    $state = New-State
    Assert-True ($null -eq (Get-SE2HiddenLaunchStop $state)) 'Unchanged conditions must not stop a launch.'
    $record = Get-SE2LaunchGateRecord $state $null
    Assert-True ($record.startChecks -eq 1 -and -not $record.inputTickChanged -and $null -eq $record.inputChangedAfterMs -and $null -eq $record.stopReason) 'A quiet start must be recorded as such.'
    $script:fake.relation = 'terminal'
    Assert-True ([bool](Get-SE2HiddenLaunchStop $state ([pscustomobject]@{ LastLockHeld = $false; LockSuccesses = 9 }))) 'An earlier lock success must not count as held.'
    Assert-True ($null -eq (Get-SE2HiddenLaunchStop $state ([pscustomobject]@{ LastLockHeld = $true }))) 'A held lock covers a terminal in front.'
    $script:fake.relation = 'other'; $script:fake.notificationState = 3
    Assert-True ([bool](Get-SE2HiddenLaunchStop $state ([pscustomobject]@{ LastLockHeld = $true }))) 'A full-screen program must stop the launch.'
    $script:fake.notificationState = 5; $script:fake.locked = $true
    Assert-True ((Get-SE2HiddenLaunchStop $state ([pscustomobject]@{ LastLockHeld = $true })) -clike '*locked*') 'Locking the PC during the start must stop the launch.'
    $state.allowLockedSession = $true
    Assert-True ($null -eq (Get-SE2HiddenLaunchStop $state) -and (Get-SE2LaunchGateRecord $state $null).allowLockedSession) 'The switch holds in the recheck and is recorded.'
    $script:fake.locked = $false; $script:fake.inputTick = 5700
    $stop = Get-SE2HiddenLaunchStop $state ([pscustomobject]@{ LastLockHeld = $true })
    $record = Get-SE2LaunchGateRecord $state $stop
    Assert-True ($record.inputTickChanged -and $record.inputChangedAfterMs -eq 4700 -and $record.stopReason -ceq $stop) 'New input must stop the launch and be recorded with its time.'
}
Write-Host 'PASS: hidden launches are refused while the PC is in use or when the game could take the foreground, at every start site.'
