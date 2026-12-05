# Synthetic acceptance evidence for EDGE-017: the read-only focus monitor and the (i) UiProbe verdict.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.SaveGuard.ps1')
. (Join-Path $repo 'scripts/SE2.MarkerSmoke.ps1')
. (Join-Path $repo 'scripts/SE2.LedgerSmoke.ps1')
. (Join-Path $repo 'scripts/SE2.FocusMonitor.ps1')
function Assert-True([bool]$condition, [string]$message) { if (-not $condition) { throw $message } }

# ---- focus summary (pure) ----
$clean = Get-SE2FocusSummary -Samples @(0, 900, 900, 0, 4242) -OwnedPids @(1234, 5678)
Assert-True ($clean.focusSamples -eq 5 -and $clean.focusOwnedSamples -eq 0 -and $clean.focusNullForegroundSamples -eq 2 -and
    $clean.focusDistinctForegroundPids -eq 2 -and -not $clean.focusViolation -and $null -eq $clean.focusFirstOwnedSecond) 'Clean focus samples misread.'
Assert-True ($null -eq (Get-SE2FocusViolationMessage $clean)) 'Clean focus produced a violation.'
$stolen = Get-SE2FocusSummary -Samples @(900, 900, 5678, 900, 1234, 5678) -OwnedPids @(1234, 5678) -IntervalMs 250
Assert-True ($stolen.focusOwnedSamples -eq 3 -and $stolen.focusViolation -and $stolen.focusFirstOwnedSecond -eq 0.5 -and
    (@($stolen.focusOwnedPidsSeen) -join ',') -ceq '1234,5678') 'Owned foreground samples were not counted.'
$message = Get-SE2FocusViolationMessage $stolen
Assert-True ($message -cmatch '^CONSTRAINT VIOLATION: ' -and $message.Contains('3 of 6')) 'Focus violation is not reported prominently.'
Assert-True ((Get-SE2FocusSummary -Samples @() -OwnedPids @(1)).focusSamples -eq 0) 'Empty focus run misread.'
Assert-True ((Get-SE2FocusSummary -Samples @(0, 0) -OwnedPids @(0)).focusOwnedSamples -eq 0) 'PID 0 (no foreground window) counted as owned.'
if ($env:OS -eq 'Windows_NT') {
    # Live, read-only: the sampler must run on its own thread and stop promptly.
    $monitor = Start-SE2FocusMonitor
    Start-Sleep -Milliseconds 700
    $samples = $monitor.Stop()
    Assert-True ($samples.Count -ge 2 -and $samples.Count -le 6) ('Focus sampler did not sample every 250 ms: ' + $samples.Count)
    Assert-True ($monitor.Stop().Count -eq $samples.Count) 'Focus sampler kept running after Stop.'
}
$launcher = Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw
Assert-True ($launcher.Contains('$focusMonitor = Start-SE2FocusMonitor') -and
    $launcher.Contains('$focus = Get-SE2FocusSummary -Samples $focusMonitor.Stop() -OwnedPids @($owned)') -and
    $launcher.Contains('foreach ($key in @($focus.Keys)) { $controllerResult[$key] = $focus[$key] }') -and
    $launcher.Contains('if (-not $Observe) { throw $focusViolation }')) 'Every owned launch must record focus samples and fail on a violation.'
$monitorSource = Get-Content -LiteralPath (Join-Path $repo 'scripts/SE2.FocusMonitor.ps1') -Raw
foreach ($forbidden in @('SetForegroundWindow', 'ShowWindow', 'SetWindowPos', 'BringWindowToTop', 'SetFocus', 'keybd_event', 'SendInput', 'BitBlt', 'CopyFromScreen', 'PrintWindow')) {
    Assert-True (-not $monitorSource.Contains($forbidden)) ('Focus monitor must stay read-only: ' + $forbidden)
}
Write-Host 'PASS: the focus monitor is read-only, counts owned foreground samples and fails a launch on any.'

# ---- foreground lock (December 5 focus steal during renderer device creation) ----
. (Join-Path $repo 'scripts/SE2.ForegroundLock.ps1')
$lockSource = Get-Content -LiteralPath (Join-Path $repo 'scripts/SE2.ForegroundLock.ps1') -Raw
Assert-True (([regex]::Matches($lockSource, 'DllImport')).Count -eq 1 -and $lockSource.Contains('private static extern bool LockSetForegroundWindow(uint code);')) 'The foreground lock may import LockSetForegroundWindow only.'
foreach ($forbidden in @('ShowWindow', 'SetWindowPos', 'BringWindowToTop', 'SetFocus', 'keybd_event', 'SendInput', 'SystemParametersInfo',
        'ForegroundLockTimeout', 'Registry', 'HKCU:', 'HKLM:', 'AllowSetForegroundWindow')) {
    Assert-True (-not $lockSource.Contains($forbidden)) ('The foreground lock must not touch windows, input or settings: ' + $forbidden)
}
# The lock wraps exactly the one game start, is released in the launch's finally (and if the start throws), and is recorded.
Assert-True (([regex]::Matches($launcher, '\[Diagnostics\.Process\]::Start\(')).Count -eq 1) 'Exactly one game start site, wrapped by the lock.'
function Test-SE2LockWiring([string]$Source) {
    # Lock right before the one start, unlock if the start throws, and unlock in the launch's finally block.
    $text = $Source -replace "`r`n", "`n"
    $start = $text.IndexOf("        `$foregroundLock = Lock-SE2Foreground`n        `$process = [Diagnostics.Process]::Start(`$start)`n    } catch { Unlock-SE2Foreground `$foregroundLock; ")
    $release = $text.IndexOf("        Unlock-SE2Foreground `$foregroundLock`n        `$focus = Get-SE2FocusSummary")
    if ($start -lt 0 -or $release -lt $start) { return $false }
    $finally = $text.LastIndexOf("`n    } finally {`n", $release)
    return ($finally -gt $start -and $text.IndexOf("`n    }`n", $finally + 1) -gt $release)
}
Assert-True (Test-SE2LockWiring $launcher) 'Lock right before the game start; release it if the start throws and in the launch''s finally block.'
Assert-True (-not (Test-SE2LockWiring ($launcher.Replace('$foregroundLock = Lock-SE2Foreground', '$foregroundLock = $null')))) 'Lock wiring check missed a missing lock.'
Assert-True (-not (Test-SE2LockWiring ($launcher -replace '(?m)^        Unlock-SE2Foreground \$foregroundLock\r?\n', ''))) 'Lock wiring check missed a missing release.'
Assert-True ($launcher.Contains('foreach ($key in @($foregroundLock.Keys)) { $controllerResult[$key] = $foregroundLock[$key] }')) 'The lock outcome must be recorded in the controller result.'
Assert-True ($launcher.Contains('if (-not $Observe) { throw $focusViolation }')) 'The focus monitor must stay the backstop.'
Unlock-SE2Foreground $null
$refused = [ordered]@{ foregroundLockRequested = $true; foregroundLocked = $false; foregroundLockError = 5; foregroundLockReleased = $false }
Unlock-SE2Foreground $refused
Assert-True (-not $refused.foregroundLockReleased) 'A refused lock must not be released.'
if ($env:OS -eq 'Windows_NT') {
    # Live: take and release the lock once. A CI session may refuse it (not foreground); either outcome must be recorded.
    $record = Lock-SE2Foreground
    try {
        Assert-True ($record.foregroundLockRequested -and ($record.foregroundLocked -or $null -ne $record.foregroundLockError)) 'Lock outcome not recorded.'
    } finally { Unlock-SE2Foreground $record }
    Assert-True ($record.foregroundLockReleased -eq $record.foregroundLocked) 'A taken lock must be released.'
} else {
    $record = Lock-SE2Foreground
    Assert-True (-not $record.foregroundLocked -and $record.foregroundLockError -ceq 'NotWindows') 'Off Windows the lock is recorded as unavailable.'
}
Write-Host 'PASS: the runner locks the foreground right before the game starts, releases it after, and keeps the focus monitor as the check.'

# ---- probe config ----
$run = [guid]::NewGuid().ToString('N')
Assert-True ((New-SE2LedgerProbe -RunId $run -Ui Probe).Ui -ceq 'Probe') 'Probe config omitted Ui.'
foreach ($extra in @(@{ Steps = 1 }, @{ Initialize = $true }, @{ Fill = $true }, @{ Panel = 'Exercise' }, @{ SaveName = 'IF-R00-' + $run })) {
    $rejected = $false
    try { $null = New-SE2LedgerProbe -RunId $run -Ui Probe @extra } catch { $rejected = $true }
    Assert-True $rejected ('UI probe accepted ' + (@($extra.Keys) -join ','))
}
$rejected = $false
try { $null = New-SE2LedgerProbe -RunId $run -Ui Click } catch { $rejected = $true }
Assert-True $rejected 'UI probe accepted an unknown mode.'
Assert-True ($launcher -cmatch '\[ValidateSet\([^\r\n)]*''UiProbe''[^\r\n)]*\)\]\[string\[\]\]\$LedgerCase' -and
    $launcher -cnotmatch '\$LedgerCase = @\([^\r\n)]*''UiProbe''') 'UiProbe must be a selectable, never default, ledger case.'
Assert-True ($launcher.Contains("New-SE2LedgerProbe -RunId `$runId -Ui Probe") -and $launcher.Contains('''"phase":"ui(Done|Failed)"''')) 'UiProbe case must close on the probe terminal event.'
Write-Host 'PASS: the UI probe config carries no scripted ledger command and the case is opt-in.'

# ---- verdict ----
function Ev([string]$Phase, [hashtable]$Detail = @{}) {
    $data = @{ phase = $Phase; runId = $run; errorType = $null }
    foreach ($key in $Detail.Keys) { $data[$key] = $Detail[$key] }
    return [pscustomobject]$data
}
function Frame([string]$Name, [double]$Mean = 41.5, [double]$Max = 210) {
    Ev 'uiFrame' @{ frame = $Name; width = 1280; height = 720; mean = $Mean; variance = 900.25; minLuma = 0; maxLuma = $Max; menuOpen = $false }
}
function Tree([string]$Name, [bool]$Button) {
    Ev 'uiTree' @{ tree = $Name; nodes = 57; screenCaptured = $true; writeError = $null; attachedToTopLevel = $Button; isVisible = $Button
        buttons = $(if ($Button) { @('Advance one tick', 'Initialize world ledger') } else { @() }); ledgerTabText = $true; initializeButton = $Button }
}
function UiEvents([switch]$Blocked) {
    Ev 'pluginLoaded' @{ ledgerEnabled = $true; panel = $null; ui = 'Probe' }
    Ev 'ledgerInit' @{ status = 'Missing'; mode = 'Uninitialized' }
    Ev 'ledgerReady' @{ mode = 'Uninitialized' }
    Ev 'uiObserve' @{ ui = 'Probe' }
    Frame 'frame0'
    Ev 'uiScreen' @{ type = 'Keen.VRage.Client.DebugMenu.DebugMenuViewScreen' }
    Ev 'uiMenu' @{ componentTag = 'DebugMenuEngineComponent'; openBefore = $false; openAfterToggle = (-not $Blocked); toggleError = $null
        selectTabError = $null; screenCaptured = $true }
    Frame 'frame1'
    Tree 'tree1' (-not $Blocked)
    if ($Blocked) {
        Ev 'uiFailed' @{ errorType = 'DeveloperModeGate'; stage = 'openMenu'; mode = 'Uninitialized' }
    } else {
        Ev 'uiInvoke' @{ button = 'Initialize world ledger'; route = 'automationPeer' }
        Ev 'uiLedger' @{ step = 'initialize'; mode = 'Active'; revision = 0 }
        Frame 'frame2'
        Tree 'tree2' $true
        Ev 'uiInvoke' @{ button = 'Advance one tick'; route = 'automationPeer' }
        Ev 'uiLedger' @{ step = 'advance'; mode = 'Active'; revision = 1 }
        Ev 'uiDone' @{ mode = 'Active' }
    }
    Ev 'uiDisposed' @{ finished = $true }
}
function Check([int]$Frames = 2, [int]$Owned = 0) {
    return @{ exitCode = 0; cleanEngineShutdown = $true; loggedWarningsOrErrors = 0; worldLoads = 1
        closeWindowCount = 1; stoppedProcessCount = 0; protectedProcessCount = 0; focusSamples = 400; focusOwnedSamples = $Owned
        uiFiles = @(0..($Frames - 1) | ForEach-Object { @{ path = 'AppData/ui/frame' + $_ + '.png'; bytes = 1000 } }) }
}
$blocked = Test-SE2LedgerUiProbe (UiEvents -Blocked) $run (Check 2)
Assert-True ($blocked.status -ceq 'blocked' -and $blocked.frames.Count -eq 2 -and $blocked.failures[-1].Contains('developer-mode gate')) ('Gate evidence did not block: ' + ($blocked.failures -join ', '))
$passed = Test-SE2LedgerUiProbe (UiEvents) $run (Check 3)
Assert-True ($passed.status -ceq 'passed' -and $passed.revisions.Count -eq 2 -and $passed.frames.Count -eq 3 -and -not $passed.allFramesBlack) ('Rejected full UI evidence: ' + ($passed.failures -join ', '))
Assert-True ((Test-SE2LedgerUiProbe (UiEvents -Blocked) $run (Check 2 -Owned 1)).status -ceq 'failed') 'A focus violation was accepted as blocked.'
Assert-True ((Test-SE2LedgerUiProbe (UiEvents) $run (Check 3 -Owned 2)).status -ceq 'failed') 'A focus violation was accepted as passed.'
Assert-True ('focusOwnedSamples' -in @(Get-SE2LedgerLaunchFailures -Check (Check 2 -Owned 1) -Events @(Ev 'ledgerReady') -RunId $run)) 'Launch gate ignored focus.'
$warning = Check 2; $warning.loggedWarningsOrErrors = 1
Assert-True ((Test-SE2LedgerUiProbe (UiEvents -Blocked) $run $warning).status -ceq 'failed') 'Engine Warning was accepted as blocked.'
$polluted = @(UiEvents -Blocked); $polluted[6].openAfterToggle = $true
Assert-True ((Test-SE2LedgerUiProbe $polluted $run (Check 2)).status -ceq 'failed') 'An open menu was accepted as gate-blocked.'
$polluted = @(UiEvents -Blocked); $polluted[6].selectTabError = 'KeyNotFoundException'
Assert-True ((Test-SE2LedgerUiProbe $polluted $run (Check 2)).status -ceq 'failed') 'A missing plugin tab was accepted.'
$polluted = @(UiEvents -Blocked); $polluted[-2].errorType = 'ButtonMissing'
Assert-True ((Test-SE2LedgerUiProbe $polluted $run (Check 2)).status -ceq 'failed') 'A non-gate failure was accepted as blocked.'
$pressed = [Collections.Generic.List[object]]@(UiEvents -Blocked); $pressed.Insert(9, (Ev 'uiInvoke' @{ button = 'Initialize world ledger'; route = 'automationPeer' }))
Assert-True ((Test-SE2LedgerUiProbe @($pressed) $run (Check 2)).status -ceq 'failed') 'A press behind the closed gate was accepted.'
$polluted = @(UiEvents); $polluted[-3].revision = 2
Assert-True ((Test-SE2LedgerUiProbe $polluted $run (Check 3)).status -ceq 'failed') 'Unexpected revision after Advance was accepted.'
$polluted = @(UiEvents); $polluted[9].route = 'reflection'
Assert-True ((Test-SE2LedgerUiProbe $polluted $run (Check 3)).status -ceq 'failed') 'A non-UI press route was accepted.'
$polluted = @(UiEvents -Blocked); $polluted[4].width = 3840
Assert-True ((Test-SE2LedgerUiProbe $polluted $run (Check 2)).status -ceq 'failed') 'A frame larger than the downsample was accepted.'
Assert-True ((Test-SE2LedgerUiProbe (UiEvents -Blocked) $run (Check 1)).status -ceq 'failed') 'A frame without its file was accepted.'
Assert-True ((Test-SE2LedgerUiProbe (UiEvents -Blocked) $run (Check 3)).status -ceq 'blocked') 'An extra kept frame file was rejected.'
$tooMany = Check 2; $tooMany.uiFiles = @(0..3 | ForEach-Object { @{ path = 'x/ui/frame' + ($_ % 3) + '.png' } })
Assert-True ((Test-SE2LedgerUiProbe (UiEvents -Blocked) $run $tooMany).status -ceq 'failed') 'More than three frame files were accepted.'
$polluted = @(UiEvents -Blocked | Where-Object { $_.phase -cne 'uiDisposed' })
Assert-True ((Test-SE2LedgerUiProbe $polluted $run (Check 2)).status -ceq 'failed') 'A run missing probe disposal was accepted.'
$polluted = @(UiEvents -Blocked); $polluted[0].panel = 'Exercise'
Assert-True ((Test-SE2LedgerUiProbe $polluted $run (Check 2)).status -ceq 'failed') 'A panel probe alongside the UI probe was accepted.'
$dark = @(UiEvents -Blocked | ForEach-Object { if ($_.phase -ceq 'uiFrame') { $_.mean = 0; $_.variance = 0; $_.maxLuma = 0 }; $_ })
$darkVerdict = Test-SE2LedgerUiProbe $dark $run (Check 2)
Assert-True ($darkVerdict.status -ceq 'blocked' -and $darkVerdict.allFramesBlack) 'Black hidden-window frames are not flagged.'
Write-Host 'PASS: UiProbe blocks only on the developer-mode gate, needs real presses and revisions to pass, and fails on focus.'
