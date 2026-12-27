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
Assert-True ($chain.complete -and ($chain.pids -join ',') -ceq '40,30,20') ('Wrong ancestry: ' + ($chain.pids -join ','))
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
        @(98, 'conhost', $chain, 'terminal'), @(0, '', $chain, 'none'), @(50, 'browser', $chain, 'other'), @(10, 'explorer', $chain, 'other'),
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

# ---- read-only ----
$source = Get-Content -LiteralPath (Join-Path $repo 'scripts/SE2.HiddenLaunchGate.ps1') -Raw
$imports = @([regex]::Matches($source, 'DllImport\("user32\.dll"\)\] private static extern \w+ (\w+)\(') | ForEach-Object { $_.Groups[1].Value } | Sort-Object)
Assert-True (([regex]::Matches($source, 'DllImport')).Count -eq 3 -and
    ($imports -join ',') -ceq 'GetForegroundWindow,GetLastInputInfo,GetWindowThreadProcessId') ('Gate imports beyond its allowlist: ' + ($imports -join ','))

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
$launcher = (Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw) -replace "`r`n", "`n"
Assert-True ($launcher.Contains("            if (`$focusHit) { break }`n") -and
    $launcher.Contains("            if (`$null -eq `$worldLoadedAt) {`n                `$gateStop = Get-SE2HiddenLaunchStop `$launchGate (`$foregroundGuard -and `$foregroundGuard.LockSuccesses -gt 0)`n                if (`$gateStop) { break }")) 'The launch loop must keep asking the gate until the world has loaded.'
$violationAt = $launcher.IndexOf('if (-not $Observe) { throw $focusViolation }')
$stopAt = $launcher.IndexOf("    if (`$gateStop) { throw ('HIDDEN LAUNCH STOPPED: '")
Assert-True ($violationAt -gt 0 -and $stopAt -gt $violationAt) 'A gate stop must fail every launch, after the focus violation check.'
Assert-True ($launcher.Contains('[ValidateRange(1, 240)][int]$MinIdleMinutes = 5')) 'The idle minimum is 5 minutes by default and cannot be 0.'

# ---- live, read-only ----
if ($env:OS -eq 'Windows_NT') {
    Initialize-SE2HiddenLaunchGate
    $tick = [IFHiddenLaunchGate]::LastInputTick()
    Assert-True ($tick -ge -1 -and [IFHiddenLaunchGate]::SecondsSince([Environment]::TickCount) -lt 5) 'The input clock does not read.'
    $live = Get-SE2ProcessAncestry @(Get-CimInstance Win32_Process -Property ProcessId, ParentProcessId, Name, CreationDate) $PID
    Assert-True (@($live.pids)[0] -eq $PID) 'The live ancestry must start at this process.'
    # The two outcomes a live call can have: a refusal that names the gate, or a complete state.
    $state = $null
    try { $state = Assert-SE2HiddenLaunchAllowed -LockHeld $false -MinIdleMinutes 240 } catch { Assert-True ($_.Exception.Message.StartsWith('HIDDEN LAUNCH REFUSED: ')) $_.Exception.Message }
    if ($state) { Assert-True ($state.relation -ceq 'other' -and $state.idleSeconds -ge 14400) 'The gate let an unsafe state through.' }
    # Input since the start stops a launch; the foreground rule alone decides otherwise.
    $stale = @{ inputTick = -5; ancestry = $live }
    Assert-True ((Get-SE2HiddenLaunchStop $stale $true) -ceq 'the PC is in use again') 'New input must stop the launch.'
}
Write-Host 'PASS: hidden launches are refused while the PC is in use or when the game could take the foreground, at every start site.'
