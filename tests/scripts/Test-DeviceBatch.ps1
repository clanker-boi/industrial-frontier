# Synthetic scheduler/identity tests only: never invoke SE2 or a process launcher.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../../scripts/DeviceBatch.Core.ps1')
function Assert-Batch([bool]$Condition, [string]$Reason) { if (-not $Condition) { throw $Reason } }
function Case([string]$Id, [string[]]$Depends=@(), [int]$Reserve=10) {
    [pscustomobject]@{ Id=$Id; DependsOn=$Depends; ReserveSeconds=$Reserve }
}
$cases = @((Case compile), (Case targeted @('compile')), (Case save @('compile')), (Case load @('save')))
$context = [pscustomobject]@{ Invoked=(New-Object 'Collections.Generic.List[string]'); Checkpoints=0 }
$checkpoint = { param($rows) $context.Checkpoints++; Assert-Batch (@($rows).Count -gt 0) 'Empty checkpoint.' }
$execute = {
    param($case)
    $context.Invoked.Add($case.Id)
    if ($case.Id -eq 'targeted') { return (New-DeviceCaseResult Failed 'KnownBudgetRefusal') }
    return (New-DeviceCaseResult Passed 'Synthetic')
}
$result = Invoke-DeviceBatchPlan $cases $execute { $true } { 0 } $checkpoint 100
Assert-Batch (($context.Invoked -join ',') -ceq 'compile,targeted,save,load') 'Ordinary failure blocked unrelated work.'
Assert-Batch ($result[1].Status -ceq 'Failed' -and $result[3].Status -ceq 'Passed' -and $context.Checkpoints -eq 8) 'Pre/post checkpoints missing.'
Write-Host 'PASS: ordinary failure retains evidence and independent scenarios continue.'

$context.Invoked.Clear()
$failedDependency = { param($case) $context.Invoked.Add($case.Id); New-DeviceCaseResult Failed 'FixtureFailure' }
$blocked = Invoke-DeviceBatchPlan $cases $failedDependency { $true } { 0 } $checkpoint 100
Assert-Batch ($context.Invoked.Count -eq 1 -and $blocked[1].Status -ceq 'Blocked' -and $blocked[3].Status -ceq 'Blocked') 'Failed dependency did not block descendants.'
$aborted = Invoke-DeviceBatchPlan $cases { param($case) New-DeviceCaseResult Aborted 'Isolation' $true } { $true } { 0 } $checkpoint 100
Assert-Batch (@($aborted | Where-Object { $_.Status -ne 'Aborted' }).Count -eq 0) 'Safety failure did not stop the whole batch.'
$unknown = Invoke-DeviceBatchPlan $cases { throw 'Private path must not be exported.' } { $true } { 0 } $checkpoint 100
Assert-Batch ($unknown[0].Reason -ceq 'UnclassifiedExecutorFailure' -and $unknown[1].Status -ceq 'Aborted') 'Unclassified failure was assumed safe.'
Write-Host 'PASS: dependency failures are scoped; safety and unknown failures abort globally.'

$context.Invoked.Clear()
$resumed = Invoke-DeviceBatchPlan $cases $execute { $true } { 0 } $checkpoint 100 -Previous $result
Assert-Batch ($context.Invoked.Count -eq 0 -and $resumed[1].Status -ceq 'Failed') 'Resume repeated a pass or failed case.'
$small = Invoke-DeviceBatchPlan $cases $execute { $true } { 0 } $checkpoint 5
Assert-Batch ($small[0].Status -ceq 'Deferred' -and $small[1].Status -ceq 'Blocked') 'Budget admission failed.'
$context.Invoked.Clear()
$finished = Invoke-DeviceBatchPlan $cases $execute { $true } { 0 } $checkpoint 100 -Previous $small
Assert-Batch ($context.Invoked.Count -eq 4) 'Deferred cases cannot resume in a later window.'
Write-Host 'PASS: budget deferral and resume preserve completed outcomes without automatic retries.'

# An interruption leaves the durable InProgress row, not an absent case eligible for retry.
$context.Invoked.Clear()
$partial = @($result[0], [pscustomobject]@{ Id='targeted'; Status='InProgress'; Reason='ExecutionStarted'; SafetyFailure=$false; Evidence=$null })
$interrupted = Invoke-DeviceBatchPlan $cases $execute { $true } { 0 } $checkpoint 100 -Previous $partial
Assert-Batch ($context.Invoked.Count -eq 0) 'An interrupted case was silently rerun.'
Assert-Batch ($interrupted[1].Reason -ceq 'InterruptedCaseRequiresReview' -and $interrupted[2].Status -ceq 'Aborted') 'Interruption did not stop the window.'
$again = Invoke-DeviceBatchPlan $cases $execute { $true } { 0 } $checkpoint 100 -Previous $interrupted
Assert-Batch ($again[1].Reason -ceq 'InterruptedCaseRequiresReview') 'Resume erased the original interruption reason.'

# Failure to write the pre-execution checkpoint forbids the side effect entirely.
$context.Invoked.Clear(); $threw=$false
try { $null=Invoke-DeviceBatchPlan $cases $execute { $true } { 0 } { throw 'Checkpoint unavailable' } 100 } catch { $threw=$true }
Assert-Batch ($threw -and $context.Invoked.Count -eq 0) 'Execution happened without a durable pre-checkpoint.'

# Simulate losing the process before the final checkpoint. The last stored row stays InProgress.
$disk = [pscustomobject]@{ Writes=0; Rows=@() }
$persist = {
    param($rows)
    $disk.Writes++
    if ($disk.Writes -eq 2) { throw 'Simulated final checkpoint failure' }
    $disk.Rows=@($rows | ConvertTo-Json -Depth 10 | ConvertFrom-Json)
}
$context.Invoked.Clear(); $threw=$false
try { $null=Invoke-DeviceBatchPlan $cases $execute { $true } { 0 } $persist 100 } catch { $threw=$true }
Assert-Batch ($threw -and $context.Invoked.Count -eq 1 -and $disk.Rows[0].Status -ceq 'InProgress') 'Unknown execution outcome was lost.'
$context.Invoked.Clear()
$afterCrash=Invoke-DeviceBatchPlan $cases $execute { $true } { 0 } $checkpoint 100 -Previous $disk.Rows
Assert-Batch ($context.Invoked.Count -eq 0 -and $afterCrash[0].Status -ceq 'Aborted') 'Crash recovery automatically repeated an effect.'

# Resume checkpoints must retain successful independent cases later in the plan.
$independent=@((Case early), (Case later))
$prior=@([pscustomobject]@{ Id='early'; Status='Deferred'; Reason='WindowBudget'; SafetyFailure=$false; Evidence=$null },
    [pscustomobject]@{ Id='later'; Status='Passed'; Reason='AlreadyDone'; SafetyFailure=$false; Evidence=@{ retained=42 } })
$retainsTail={ param($rows) Assert-Batch (@($rows | Where-Object { $_.Id -eq 'later' -and $_.Status -eq 'Passed' }).Count -eq 1) 'Resume erased later evidence.' }
$null=Invoke-DeviceBatchPlan $independent { New-DeviceCaseResult Passed 'Synthetic' } { $true } { 0 } $retainsTail 100 -Previous $prior
Write-Host 'PASS: in-flight checkpoints prevent silent retries, persistence failures stop execution, and resume preserves the full evidence set.'

$badPrior=@([pscustomobject]@{ Id='load'; Status='Passed'; Reason='Invalid'; SafetyFailure=$false; Evidence=$null })
$threw=$false
try { $null=Invoke-DeviceBatchPlan $cases $execute { $true } { 0 } $checkpoint 100 -Previous $badPrior } catch { $threw=$true }
Assert-Batch $threw 'A passed case without passed dependencies was trusted.'
$invalidPass=Invoke-DeviceBatchPlan $cases { New-DeviceCaseResult Passed 'UnsafePass' $true } { $true } { 0 } $checkpoint 100
Assert-Batch ($invalidPass[0].Status -ceq 'Aborted') 'Contradictory safety evidence was accepted as Passed.'
$badClock=Invoke-DeviceBatchPlan $cases $execute { $true } { [double]::NaN } $checkpoint 100
Assert-Batch ($badClock[0].Status -ceq 'Aborted') 'Invalid admission clock was accepted.'

$preconditions = Invoke-DeviceBatchPlan @((Case offline), (Case game)) { param($case) New-DeviceCaseResult Passed 'Synthetic' } `
    { param($case) $case.Id -ne 'game' } { 0 } $checkpoint 100
Assert-Batch ($preconditions[0].Status -ceq 'Passed' -and $preconditions[1].Status -ceq 'Blocked') 'Active game precondition interfered with offline work.'
foreach ($bad in @(@((Case duplicate),(Case duplicate)), @((Case dependent @('missing'))))) {
    $threw=$false
    try { $null=Invoke-DeviceBatchPlan $bad $execute { $true } { 0 } $checkpoint 100 } catch { $threw=$true }
    Assert-Batch $threw 'Invalid plan was accepted.'
}
$environment = [pscustomobject]@{
    capturedUtc='old'; appId='test'; steamBuildId='123'
    runtime=[ordered]@{ tfm='net9.0'; frameworks=@('runtime-test') }
    assemblies=@([pscustomobject]@{ file='Fake.dll'; sha256='abc'; assemblyVersion='1'; fileVersion='1' })
    sdks=@('10.0.100'); installedRuntimes=@('runtime 9.0.0')
}
$before = Get-DeviceIdentityText -Commit ('a'*40) -Environment $environment
$environment.capturedUtc = 'later'
Assert-Batch ($before -ceq (Get-DeviceIdentityText -Commit ('a'*40) -Environment $environment)) 'Timestamp defeats resume.'
$environment.assemblies[0].sha256='changed'
Assert-Batch ($before -cne (Get-DeviceIdentityText -Commit ('a'*40) -Environment $environment)) 'Changed game bytes reused results.'
$environment.assemblies[0].sha256='abc'
Assert-Batch ($before -cne (Get-DeviceIdentityText -Commit ('b'*40) -Environment $environment)) 'Changed source reused results.'
$private = Join-Path ([IO.Path]::GetTempPath()) ('if-batch-synthetic-' + [guid]::NewGuid().ToString('N'))
try {
    $repository = Join-Path $private 'repo'
    $game = Join-Path $private 'game'
    $path = Get-DeviceWindowDirectory $repository $game ('a'*32)
    New-Item -ItemType Directory -Path $path -Force | Out-Null
    Assert-Batch ($path -ceq (Get-DeviceWindowDirectory $repository $game ('a'*32))) 'Existing batch directory cannot resume.'
    $rejected=$false
    try { $null=Get-DeviceWindowDirectory $game $game ('a'*32) } catch { $rejected=$true }
    Assert-Batch $rejected 'Batch may write inside game installation.'
} finally { if (Test-Path -LiteralPath $private) { Remove-Item -LiteralPath $private -Recurse -Force } }
$errors=$null; $tokens=$null
$null=[Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot '../../scripts/Test-DeviceWindow.ps1'),[ref]$tokens,[ref]$errors)
Assert-Batch (@($errors).Count -eq 0) 'Device-window launcher does not parse in this shell.'

# Regression: piping a native command into Select-Object -First stops it before it sets
# $LASTEXITCODE (-1 on Windows PowerShell 5.1, unset under StrictMode on PowerShell 7), which
# blocked the real launcher's source check. Capture the full output, then check the exit code.
Assert-Batch ((Get-DeviceNativeFirstLine @('', ' abc ', 'def') 0) -ceq 'abc') 'First native line not selected.'
foreach ($bad in @(@{ Output=@('abc'); Code=1 }, @{ Output=@('abc'); Code=-1 }, @{ Output=@(); Code=0 }, @{ Output=$null; Code=0 })) {
    $rejected=$false
    try { $null=Get-DeviceNativeFirstLine $bad.Output $bad.Code } catch { $rejected=$true }
    Assert-Batch $rejected 'Failed or empty native output was accepted.'
}
$scriptRoot = Join-Path $PSScriptRoot '../../scripts'
foreach ($file in Get-ChildItem -LiteralPath $scriptRoot -Filter '*.ps1') {
    $parseErrors=$null; $parseTokens=$null
    $ast=[Management.Automation.Language.Parser]::ParseFile($file.FullName,[ref]$parseTokens,[ref]$parseErrors)
    $pipelines=$ast.FindAll({ param($node) $node -is [Management.Automation.Language.PipelineAst] }, $true)
    foreach ($pipeline in $pipelines) {
        $elements=@($pipeline.PipelineElements)
        if ($elements.Count -lt 2) { continue }
        $first=$elements[0]
        $native = $first -is [Management.Automation.Language.CommandAst] -and $first.InvocationOperator -eq 'Ampersand'
        $stops = @($elements | Select-Object -Skip 1 | Where-Object {
            $_ -is [Management.Automation.Language.CommandAst] -and $_.GetCommandName() -in @('Select-Object','select') -and
            $_.Extent.Text -match '-First\b' })
        Assert-Batch (-not ($native -and $stops.Count)) "$($file.Name) pipes an & invocation into Select-Object -First."
    }
}
$repositoryRoot = Join-Path $PSScriptRoot '../..'
if (Get-Command git -CommandType Application -ErrorAction SilentlyContinue) {
    $strictHead = & {
        Set-StrictMode -Version Latest
        $output = @(& git -C $repositoryRoot rev-parse HEAD)
        Get-DeviceNativeFirstLine -Output $output -ExitCode $LASTEXITCODE -What 'git rev-parse'
    }
    Assert-Batch ($strictHead -cmatch '^[0-9a-f]{40}$') 'Strict-mode source check cannot read the checkout head.'
}
Write-Host 'PASS: native output is captured whole before exit-code checks.'
Write-Host 'PASS: preconditions, invalid plans, stable fingerprints, resume paths and launcher syntax checked.'

# The production batch plan, not only a synthetic example, must preserve dependencies.
$plan=Get-DeviceWindowPlan
Assert-Batch (($plan.Id -join ',') -ceq 'api-catalog,retail-compile,default-off,targeted-cycle,empty-world-read,save-cycle,saved-process-b') 'Unexpected integrated profile.'
$profileRows=Invoke-DeviceBatchPlan $plan {
    param($case)
    if($case.Id -eq 'targeted-cycle') { return (New-DeviceCaseResult Failed 'SyntheticTargetRefusal') }
    New-DeviceCaseResult Passed 'Synthetic' $false ([pscustomobject]@{runId=('a'*32)})
} { $true } { 0 } { param($rows) } 3600
Assert-Batch (($profileRows | Where-Object Id -eq 'save-cycle').Status -eq 'Passed') 'Target failure blocked independent save.'
Assert-Batch (($profileRows | Where-Object Id -eq 'saved-process-b').Status -eq 'Passed') 'Target failure blocked dependent saved process.'
Assert-Batch ((Get-DevicePassedRunId $profileRows 'retail-compile') -ceq ('a'*32)) 'Prepared build ID was lost.'
$profileRows=Invoke-DeviceBatchPlan $plan {
    param($case)
    if($case.Id -eq 'save-cycle') { return (New-DeviceCaseResult Failed 'SyntheticSaveRefusal') }
    New-DeviceCaseResult Passed 'Synthetic' $false ([pscustomobject]@{runId=('a'*32)})
} { $true } { 0 } { param($rows) } 3600
Assert-Batch (($profileRows | Where-Object Id -eq 'saved-process-b').Status -eq 'Blocked') 'Unaccepted save entered process B.'
$refused=$false; try { $null=Get-DevicePassedRunId $profileRows 'save-cycle' } catch { $refused=$true }
Assert-Batch $refused 'Failed predecessor reused.'
Write-Host 'PASS: real seven-case profile keeps save independent of read failures; process B requires accepted Save and compile.'

# A launch-gate refusal or stop is Blocked and resumes; anything not clean, a focus violation above all, stays a safety stop.
$run = '0123456789abcdef0123456789abcdef'
$refusal = [pscustomobject]@{ runId=$run; gameStarted=$false; reason='HIDDEN LAUNCH REFUSED: test' }
Assert-Batch (Test-DeviceGateRefusal $refusal $run 0) 'A clean gate refusal was not recognized.'
Assert-Batch (-not (Test-DeviceGateRefusal $refusal $run 1)) 'A refusal with a game running was accepted.'
Assert-Batch (-not (Test-DeviceGateRefusal $refusal ('f' * 32) 0)) 'A refusal of another run was accepted.'
Assert-Batch (-not (Test-DeviceGateRefusal ([pscustomobject]@{ runId=$run; gameStarted=$true; reason=$refusal.reason }) $run 0)) 'A started game was accepted as refused.'
Assert-Batch (-not (Test-DeviceGateRefusal ([pscustomobject]@{ runId=$run; gameStarted=$false; reason='other' }) $run 0)) 'Another failure was accepted as a refusal.'
function New-StopController([hashtable]$Change = @{}) {
    $fields = @{ runId=$run; timedOut=$false; finished=$false; stoppedProcessCount=2; foreignProcessCount=0; crashReporterCount=0; protectedProcessCount=0
        cleanupVerified=$true; focusViolation=$false; focusEvidenceComplete=$true; focusOwnedSamples=0; focusGuardOwnedDetections=0; launchGate=@{ stopReason='in use' } }
    foreach ($key in $Change.Keys) { $fields[$key] = $Change[$key] }
    return ($fields | ConvertTo-Json -Depth 5 | ConvertFrom-Json)
}
Assert-Batch (Test-DeviceGateStop (New-StopController) $run 0) 'A clean gate stop was not recognized.'
Assert-Batch (-not (Test-DeviceGateStop (New-StopController) $run 1)) 'A gate stop with a game left was accepted.'
foreach ($change in @(@{ focusViolation=$true }, @{ focusOwnedSamples=1 }, @{ focusGuardOwnedDetections=1 }, @{ focusEvidenceComplete=$false }, @{ timedOut=$true }, @{ cleanupVerified=$false }, @{ cleanupVerified=$null },
        @{ foreignProcessCount=1 }, @{ crashReporterCount=1 }, @{ protectedProcessCount=1 }, @{ focusViolation=$null }, @{ runId='x' },
        @{ launchGate=$null }, @{ launchGate=@{ stopReason=$null } })) {
    Assert-Batch (-not (Test-DeviceGateStop (New-StopController $change) $run 0)) ('An unclean gate stop was accepted: ' + ($change.Keys -join ','))
}
$context.Invoked.Clear()
$gated = Invoke-DeviceBatchPlan $cases { param($case) if ($case.Id -eq 'save') { return (New-DeviceCaseResult Blocked 'HiddenLaunchStopped') }; New-DeviceCaseResult Passed 'Synthetic' } { $true } { 0 } $checkpoint 100
Assert-Batch ($gated[1].Status -ceq 'Passed' -and $gated[2].Status -ceq 'Blocked' -and $gated[3].Reason -ceq 'DependencyNotPassed') 'A gate stop ended the batch.'
$resumedGate = Invoke-DeviceBatchPlan $cases { param($case) $context.Invoked.Add($case.Id); New-DeviceCaseResult Passed 'Synthetic' } { $true } { 0 } $checkpoint 100 -Previous $gated
Assert-Batch (($context.Invoked -join ',') -ceq 'save,load' -and $resumedGate[3].Status -ceq 'Passed') 'A gate stop did not resume.'
$window = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../../scripts/Test-DeviceWindow.ps1') -Raw
Assert-Batch ($window.Contains('$null = Assert-SE2HiddenLaunchAllowed -MinIdleMinutes $MinIdleMinutes -AllowLockedSession:$AllowLockedSession') -and $window.Contains('$parameters.AllowLockedSession=[bool]$AllowLockedSession') -and $window.Contains('$parameters.MinIdleMinutes=$MinIdleMinutes')) 'The device window does not ask the gate or pass the idle minimum on.'
Assert-Batch ($window.IndexOf('Test-DeviceGateStop') -gt 0 -and $window.IndexOf('Test-DeviceGateStop') -lt $window.IndexOf("'ProcessIsolationOrCleanupFailure'")) 'The gate stop is judged after the safety stop.'
Write-Host 'PASS: launch-gate refusals and stops are Blocked and resume; focus violations stay a safety stop.'
