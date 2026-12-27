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
function New-FocusEvent([long]$Ms, [int]$Sample, [int]$ProcessId, [string]$Process = 'proc', [string]$Class = 'Cls') {
    [pscustomobject]@{ ms = $Ms; sample = $Sample; pid = $ProcessId; process = $Process; windowClass = $Class }
}
$cleanEvents = @((New-FocusEvent 0 0 0), (New-FocusEvent 25 1 900), (New-FocusEvent 75 3 0), (New-FocusEvent 100 4 4242))
$clean = Get-SE2FocusSummary -Events $cleanEvents -SampleCount 5 -OwnedPids @(1234, 5678)
Assert-True ($clean.focusSamples -eq 5 -and $clean.focusOwnedSamples -eq 0 -and $clean.focusNullForegroundSamples -eq 2 -and
    $clean.focusDistinctForegroundPids -eq 2 -and -not $clean.focusViolation -and $null -eq $clean.focusFirstOwnedSecond -and
    $clean.focusEvidenceComplete -and $clean.focusForegroundChanges -eq 4) 'Clean focus samples misread.'
Assert-True ($null -eq (Get-SE2FocusViolationMessage $clean)) 'Clean focus produced a violation.'
# Out of order on input: the summary sorts by sample index. Owned runs 2, 4 and 5 (the last to SampleCount 6).
$stolenEvents = @((New-FocusEvent 100 4 1234), (New-FocusEvent 0 0 900), (New-FocusEvent 50 2 5678), (New-FocusEvent 75 3 900), (New-FocusEvent 125 5 5678))
$stolen = Get-SE2FocusSummary -Events $stolenEvents -SampleCount 6 -OwnedPids @(1234, 5678) -IntervalMs 25
Assert-True ($stolen.focusOwnedSamples -eq 3 -and $stolen.focusViolation -and $stolen.focusFirstOwnedSecond -eq 0.05 -and
    (@($stolen.focusOwnedPidsSeen) -join ',') -ceq '1234,5678') 'Owned foreground samples were not counted.'
$message = Get-SE2FocusViolationMessage $stolen
Assert-True ($message -cmatch '^CONSTRAINT VIOLATION: ' -and $message.Contains('3 of 6') -and $message.Contains('25 ms apart')) 'Focus violation is not reported prominently.'
# A long run: few events, many samples.
$long = Get-SE2FocusSummary -Events @((New-FocusEvent 0 0 900), (New-FocusEvent 9000 360 1234), (New-FocusEvent 9025 361 900)) -SampleCount 4000 -OwnedPids @(1234)
Assert-True ($long.focusOwnedSamples -eq 1 -and $long.focusFirstOwnedSecond -eq 9 -and $long.focusSamples -eq 4000) 'A one-sample steal in a long run was misread.'
$empty = Get-SE2FocusSummary -Events @() -SampleCount 0 -OwnedPids @(1)
Assert-True ($empty.focusSamples -eq 0 -and $empty.focusEvidenceComplete -and -not $empty.focusViolation) 'Empty focus run misread.'
Assert-True ((Get-SE2FocusSummary -Events @((New-FocusEvent 0 0 0)) -SampleCount 2 -OwnedPids @(0)).focusOwnedSamples -eq 0) 'PID 0 (no foreground window) counted as owned.'
# The guard can catch and undo a steal between two monitor samples: that alone is still a violation.
$guarded = Get-SE2FocusSummary -Events $cleanEvents -SampleCount 5 -OwnedPids @(1234) -GuardOwnedDetections 1
Assert-True ($guarded.focusViolation -and $guarded.focusOwnedSamples -eq 0 -and $guarded.focusGuardOwnedDetections -eq 1 -and
    (Get-SE2FocusViolationMessage $guarded).Contains('foreground guard detections: 1')) 'A guard detection must fail the launch.'
# A live owned hit on a PID missing from the final set still counts.
$live = Get-SE2FocusSummary -Events $cleanEvents -SampleCount 5 -OwnedPids @(1234) -LiveOwnedSamples 2
Assert-True ($live.focusViolation -and $live.focusOwnedSamples -eq 2) 'A live owned sample was dropped.'
# Incomplete evidence fails: a truncated log, a log that does not start at sample 0, samples with no log, an index past the end.
foreach ($case in @(
        @{ Events = $cleanEvents; SampleCount = 5; Truncated = $true },
        @{ Events = @((New-FocusEvent 25 1 900)); SampleCount = 5; Truncated = $false },
        @{ Events = @(); SampleCount = 5; Truncated = $false },
        @{ Events = @((New-FocusEvent 0 0 900), (New-FocusEvent 25 9 900)); SampleCount = 5; Truncated = $false },
        @{ Events = @((New-FocusEvent 0 0 900), (New-FocusEvent 50 2 1234), (New-FocusEvent 51 2 900)); SampleCount = 5; Truncated = $false },
        @{ Events = @((New-FocusEvent 0 0 900), [pscustomobject]@{ ms = 25; sample = 1; process = 'p'; windowClass = 'c' }); SampleCount = 5; Truncated = $false },
        @{ Events = @([pscustomobject]@{ ms = 0; sample = '0'; pid = 900; process = 'p'; windowClass = 'c' }); SampleCount = 5; Truncated = $false })) {
    $partial = Get-SE2FocusSummary -Events $case.Events -SampleCount $case.SampleCount -OwnedPids @(1234) -EventsTruncated:$case.Truncated
    Assert-True ($partial.focusViolation -and -not $partial.focusEvidenceComplete -and
        (Get-SE2FocusViolationMessage $partial).Contains('focus evidence is incomplete')) 'Incomplete focus evidence passed.'
}
# The controller-result detail: names and classes, never titles; owned samples carry visible and iconic.
$detail = Get-SE2FocusDetail ([ordered]@{ events = $stolenEvents; eventsTruncated = $false
    ownedDetails = @([pscustomobject]@{ ms = 50; sample = 2; pid = 5678; windowClass = 'WindowsForms10.Window.8.app.0.1'; visible = $false; iconic = $false }) })
Assert-True (@($detail.focusEvents).Count -eq 5 -and @($detail.focusOwnedDetails).Count -eq 1 -and -not $detail.focusEventsTruncated) 'Focus detail lost events.'
Assert-True ((@($detail.focusEvents[0].Keys) -join ',') -ceq 'ms,sample,pid,process,windowClass') 'Focus events must hold time, sample, PID, process and class only.'
Assert-True ((@($detail.focusOwnedDetails[0].Keys) -join ',') -ceq 'ms,sample,pid,windowClass,visible,iconic') 'Owned details must hold class, visible and iconic.'
$json = [ordered]@{ a = 1; focusEvents = $detail.focusEvents } | ConvertTo-Json -Depth 6
Assert-True ($json.Contains('"windowClass":  "Cls"') -or $json.Contains('"windowClass": "Cls"')) 'Focus detail does not survive the controller-result JSON.'
if ($env:OS -eq 'Windows_NT') {
    # Live, read-only: the sampler must run on its own thread, log the first foreground and stop promptly.
    $monitor = Start-SE2FocusMonitor
    Start-Sleep -Milliseconds 400
    $raw = Stop-SE2FocusMonitor $monitor
    Assert-True ($raw.sampleCount -ge 5 -and $raw.sampleCount -le 40) ('Focus sampler did not sample every 25 ms: ' + $raw.sampleCount)
    Assert-True (@($raw.events).Count -ge 1 -and $raw.events[0].sample -eq 0 -and $raw.intervalMs -eq 25) 'Focus sampler did not log the first foreground.'
    $summary = Get-SE2FocusSummary -Events $raw.events -SampleCount $raw.sampleCount -OwnedPids @() -IntervalMs $raw.intervalMs -EventsTruncated:$raw.eventsTruncated
    Assert-True ($summary.focusEvidenceComplete -and -not $summary.focusViolation) 'A live run with no owned PID must be clean.'
    Start-Sleep -Milliseconds 100
    Assert-True ($monitor.SampleCount -eq $raw.sampleCount) 'Focus sampler kept running after Stop.'
}
$launcher = Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw
Assert-True ($launcher.Contains('$focusMonitor = Start-SE2FocusMonitor') -and
    $launcher.Contains('$focusRaw = Stop-SE2FocusMonitor $focusMonitor') -and
    $launcher.Contains('$focus = Get-SE2FocusSummary -Events $focusRaw.events -SampleCount $focusRaw.sampleCount -OwnedPids @($owned)') -and
    $launcher.Contains("-GuardOwnedDetections `$foregroundRecord['foregroundGuardOwnedDetections']") -and
    $launcher.Contains('foreach ($key in @($focus.Keys)) { $controllerResult[$key] = $focus[$key] }') -and
    $launcher.Contains('foreach ($key in @($focusDetail.Keys)) { $controllerResult[$key] = $focusDetail[$key] }') -and
    $launcher.Contains('$controllerResult | ConvertTo-Json -Depth 6 |') -and
    $launcher.Contains('if (-not $Observe) { throw $focusViolation }')) 'Every owned launch must record focus evidence and fail on a violation.'
# The launch ends on the first live hit from either the monitor or the guard.
Assert-True (($launcher -replace "`r`n", "`n").Contains("            if (`$focusMonitor.AnyForeground([int[]]@(`$owned)) -or (`$foregroundGuard -and `$foregroundGuard.OwnedDetections -gt 0)) { `$focusHit = `$true }`n            if (`$focusHit) { break }")) 'A live owned hit must end the launch at once.'
# The loop waits on the guard instead of sleeping, so a detection ends the launch within one guard poll.
Assert-True (($launcher -replace "`r`n", "`n").Contains("            if (`$foregroundGuard) {`n                if (`$foregroundGuard.WaitDetection(500)) { `$focusHit = `$true; break }`n            } else { Start-Sleep -Milliseconds 500 }")) 'A guard detection must wake the launch loop.'
# Owned PIDs reach both threads as soon as they are known.
Assert-True ($launcher.Contains('$focusMonitor.AddOwned($process.Id)') -and $launcher.Contains('$foregroundGuard.AddOwned($process.Id)') -and
    $launcher.Contains('$focusMonitor.AddOwned([int]$child.ProcessId)') -and $launcher.Contains('$foregroundGuard.AddOwned([int]$child.ProcessId)')) 'Owned PIDs must reach the monitor and the guard.'
# The change log and owned details stay in the controller result, out of case checks.
Assert-True ($launcher.Contains('if ($launch.Focus) { foreach ($key in @($launch.Focus.Keys)) { $check[$key] = $launch.Focus[$key] } }') -and
    -not $launcher.Contains('Focus = $focusDetail')) 'The focus change log must stay out of case checks.'
$monitorSource = Get-Content -LiteralPath (Join-Path $repo 'scripts/SE2.FocusMonitor.ps1') -Raw
foreach ($forbidden in @('SetForegroundWindow', 'LockSetForegroundWindow', 'ShowWindow', 'SetWindowPos', 'SetWindowLong', 'BringWindowToTop', 'SetFocus',
        'keybd_event', 'SendInput', 'PostMessage', 'SendMessage', 'GetWindowText', 'BitBlt', 'CopyFromScreen', 'PrintWindow')) {
    Assert-True (-not $monitorSource.Contains($forbidden)) ('Focus monitor must stay read-only and never read titles: ' + $forbidden)
}
Write-Host 'PASS: the focus monitor is read-only, logs foreground changes without titles, and fails a launch on any owned sample or guard detection.'

# ---- foreground guard (the hidden window's TopMost activation during swap chain creation) ----
. (Join-Path $repo 'scripts/SE2.ForegroundGuard.ps1')
$guardSource = Get-Content -LiteralPath (Join-Path $repo 'scripts/SE2.ForegroundGuard.ps1') -Raw
Assert-True ($guardSource.Contains('detected.Set();') -and $guardSource.Contains('return detected.WaitOne(timeoutMs);')) 'The guard must signal its first detection.'
$imports = @([regex]::Matches($guardSource, 'DllImport\("user32\.dll"[^\]]*\)\] private static extern \w+ (\w+)\(') | ForEach-Object { $_.Groups[1].Value } | Sort-Object)
Assert-True (([regex]::Matches($guardSource, 'DllImport')).Count -eq 5 -and
    ($imports -join ',') -ceq 'GetForegroundWindow,GetWindowThreadProcessId,IsWindow,LockSetForegroundWindow,SetForegroundWindow') ('Guard imports beyond its allowlist: ' + ($imports -join ','))
foreach ($forbidden in @('ShowWindow', 'SetWindowPos', 'SetWindowLong', 'BringWindowToTop', 'SetFocus', 'SetActiveWindow', 'keybd_event', 'SendInput',
        'SystemParametersInfo', 'ForegroundLockTimeout', 'Registry', 'HKCU:', 'HKLM:', 'AllowSetForegroundWindow', 'AttachThreadInput',
        'PostMessage', 'SendMessage', 'GetWindowText', 'Stop-Process', 'Kill(')) {
    Assert-True (-not $guardSource.Contains($forbidden)) ('The guard must not touch game windows, input or settings: ' + $forbidden)
}
# It only ever gives the foreground to the last window that was not an owned process, and gives it back before it locks.
Assert-True (([regex]::Matches($guardSource, '(?<!Lock)SetForegroundWindow\(')).Count -eq 2 -and $guardSource.Contains('SetForegroundWindow(target)') -and
    $guardSource.Contains('IntPtr target = lastForeign;') -and $guardSource.Contains('if (!IsOwned(pid))') -and
    $guardSource.Contains('if (IsAcceptable(window)) lastForeign = window;') -and $guardSource.Contains('bool present = IsAcceptable(target);') -and
    $guardSource.Contains('bool setOk = present && SetForegroundWindow(target);')) 'The guard may only restore the last acceptable foreground window, checked again at restore.'
Assert-True ($guardSource.Contains('if (!restore) { TryLock(); continue; }')) 'Past the restore cap the guard must keep locking.'
Assert-True ($guardSource.Contains('if (stopped) return -2;') -and $guardSource.Contains('stopped = true;')) 'The guard must never lock again after Stop.'
Assert-True ($guardSource.IndexOf('SetForegroundWindow(target)') -lt $guardSource.IndexOf('int lockError = TryLock();')) 'Restore must come before the lock (a lock refuses its own owner too).'
Assert-True ($guardSource.Contains('restore = restores.Count < restoreCap;') -and $guardSource.Contains('unlock = everLocked && !released;')) 'Restores are capped and every lock taken is released.'
Assert-True (([regex]::Matches($launcher, '\[Diagnostics\.Process\]::Start\(')).Count -eq 1) 'Exactly one game start site, wrapped by the guard.'
function Test-SE2GuardWiring([string]$Source) {
    # Guard, lock and launch gate right before the one start, stop if the start throws, and stop in the launch's finally block
    # before the focus summary, so the guard's detections reach the verdict.
    $text = $Source -replace "`r`n", "`n"
    $start = $text.IndexOf("        `$foregroundGuard = Start-SE2ForegroundGuard -Exclude @(`$protected)`n        `$foregroundLock = Lock-SE2Foreground `$foregroundGuard`n        `$launchGate = Assert-SE2HiddenLaunchAllowed -Guard `$foregroundGuard -MinIdleMinutes `$MinIdleMinutes -AllowLockedSession:`$AllowLockedSession`n        `$process = [Diagnostics.Process]::Start(`$start)`n    } catch { `$null = Stop-SE2ForegroundGuard `$foregroundGuard `$foregroundLock; `$focusMonitor.Stop()`n")
    $release = $text.IndexOf("            `$foregroundRecord = Stop-SE2ForegroundGuard `$foregroundGuard `$foregroundLock`n            `$focusRaw = Stop-SE2FocusMonitor `$focusMonitor")
    if ($start -lt 0 -or $release -lt $start) { return $false }
    # The outer finally holds an inner try (process cleanup) whose own finally stops both threads, so a throw in the
    # cleanup cannot leave them running.
    $finally = $text.LastIndexOf("`n    } finally {`n        try {`n", $release)
    $inner = $text.LastIndexOf("`n        } finally {`n", $release)
    return ($finally -gt $start -and $inner -gt $finally -and $text.IndexOf("`n    }`n", $finally + 1) -gt $release)
}
Assert-True (Test-SE2GuardWiring $launcher) 'Guard right before the game start; stop it if the start throws and in the launch''s finally block.'
Assert-True (-not (Test-SE2GuardWiring ($launcher.Replace('$foregroundLock = Lock-SE2Foreground $foregroundGuard', '$foregroundLock = $null')))) 'Guard wiring check missed a missing lock.'
Assert-True (-not (Test-SE2GuardWiring ($launcher.Replace('$foregroundGuard = Start-SE2ForegroundGuard -Exclude @($protected)', '$foregroundGuard = $null')))) 'Guard wiring check missed a missing guard.'
Assert-True (-not (Test-SE2GuardWiring ($launcher.Replace('$foregroundGuard = Start-SE2ForegroundGuard -Exclude @($protected)', '$foregroundGuard = Start-SE2ForegroundGuard')))) 'Guard wiring check missed missing exclusions.'
Assert-True (-not (Test-SE2GuardWiring ($launcher -replace '(?m)^\s+\$foregroundRecord = Stop-SE2ForegroundGuard .*\r?\n', ''))) 'Guard wiring check missed a missing release.'
Assert-True (-not (Test-SE2GuardWiring ($launcher.Replace("        } finally {`n            # Both threads stop", "        }`n        if (`$true) {`n            # Both threads stop").Replace("        } finally {`r`n            # Both threads stop", "        }`r`n        if (`$true) {`r`n            # Both threads stop")))) 'Guard wiring check missed a missing inner finally.'
Assert-True ($launcher.Contains('foreach ($key in @($foregroundRecord.Keys)) { $controllerResult[$key] = $foregroundRecord[$key] }')) 'The guard record must be in the controller result.'
$noGuard = Stop-SE2ForegroundGuard $null ([ordered]@{ foregroundLockRequested = $true; foregroundLocked = $false; foregroundLockError = 5 })
Assert-True (-not $noGuard.foregroundLockReleased -and $noGuard.foregroundGuardOwnedDetections -eq 0 -and $noGuard.foregroundLockError -eq 5) 'A missing guard must still record the lock outcome.'
if ($env:OS -eq 'Windows_NT') {
    # Live, no owned PID: the guard only retries the lock. A session that may not set the foreground refuses it (5).
    $guard = Start-SE2ForegroundGuard
    $lock = Lock-SE2Foreground $guard
    Start-Sleep -Milliseconds 250
    $record = Stop-SE2ForegroundGuard $guard $lock
    Assert-True ($record.foregroundLockRequested -and ($record.foregroundLocked -or $null -ne $record.foregroundLockError)) 'Lock outcome not recorded.'
    Assert-True ($record.foregroundGuardLockAttempts -ge 3 -and $record.foregroundGuardOwnedDetections -eq 0 -and @($record.foregroundGuardRestores).Count -eq 0) ('The guard did not retry the lock: ' + $record.foregroundGuardLockAttempts)
    # A release is only possible after a lock; a taken lock may already be dropped by Windows on a click (unlock then fails).
    Assert-True (-not $record.foregroundLockReleased -or $record.foregroundGuardLockSuccesses -gt 0) 'A lock was released that was never taken.'
    Assert-True ($guard.TryLock() -eq -2) 'A stopped guard must refuse to lock.'
    # The launch gate reads the latest attempt, not the running total: a refused repeat after a success is not held.
    $single = New-Object IFForegroundGuard 25, 1, 1
    foreach ($attempt in 1..3) { $code = $single.TryLock(); Assert-True ($single.LastLockHeld -eq ($code -eq 0)) "LastLockHeld must follow attempt $attempt ($code)." }
    $single.Stop()
    Assert-True (-not $single.LastLockHeld) 'A stopped guard holds no lock.'
    Assert-True ($record.foregroundGuardIntervalMs -eq 25) 'The guard must poll every 25 ms.'
    Assert-True (-not $guard.WaitDetection(0)) 'A guard with no owned PID must not signal a detection.'
    # Pure target rule: the give-back never goes to an owned or excluded process, a missing window or PID 0.
    $ownedSet = [int[]]@(10, 11); $excludedSet = [int[]]@(20)
    Assert-True ([IFForegroundGuard]::IsAcceptableTarget($true, 30, $ownedSet, $excludedSet)) 'A foreign window must be an acceptable target.'
    foreach ($bad in @(@($true, 10), @($true, 11), @($true, 20), @($true, 0), @($false, 30))) {
        Assert-True (-not [IFForegroundGuard]::IsAcceptableTarget([bool]$bad[0], [int]$bad[1], $ownedSet, $excludedSet)) ('Unacceptable restore target accepted: ' + ($bad -join ','))
    }
} else {
    Assert-True ($null -eq (Start-SE2ForegroundGuard)) 'Off Windows there is no guard.'
    $record = Lock-SE2Foreground $null
    Assert-True (-not $record.foregroundLocked -and $record.foregroundLockError -ceq 'NotWindows') 'Off Windows the lock is recorded as unavailable.'
}
Write-Host 'PASS: the guard locks the foreground before the game starts, retries every 25 ms, gives a stolen foreground back, releases its locks, and the monitor stays the check.'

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
