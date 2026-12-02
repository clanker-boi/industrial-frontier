# Synthetic scheduler tests only: never invoke SE2, a build or a process launcher.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../../scripts/DeviceBatch.Core.ps1')
function Assert-Batch([bool]$Condition, [string]$Reason) { if (-not $Condition) { throw $Reason } }
function Case([string]$Id, [string[]]$Depends=@(), [int]$Reserve=10) {
    [pscustomobject]@{ Id=$Id; DependsOn=$Depends; ReserveSeconds=$Reserve }
}
$cases = @((Case compile), (Case targeted @('compile')), (Case save @('compile')), (Case load @('save')))
$context = [pscustomobject]@{ Invoked=(New-Object 'Collections.Generic.List[string]'); Checkpoints=0; Seconds=0 }
$checkpoint = { param($rows) $context.Checkpoints++; Assert-Batch (@($rows).Count -gt 0) 'Empty checkpoint.' }
$execute = {
    param($case)
    $context.Invoked.Add($case.Id)
    if ($case.Id -eq 'targeted') { return (New-DeviceCaseResult Failed 'KnownBudgetRefusal') }
    return (New-DeviceCaseResult Passed 'Synthetic')
}
$result = Invoke-DeviceBatchPlan $cases $execute { $true } { 0 } $checkpoint 100
Assert-Batch (($context.Invoked -join ',') -ceq 'compile,targeted,save,load') 'Ordinary failure blocked unrelated work.'
Assert-Batch ($result[1].Status -ceq 'Failed' -and $result[3].Status -ceq 'Passed' -and $context.Checkpoints -eq 4) 'Results not independently recorded.'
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
Write-Host 'PASS: budget deferral and resume preserve successful and failed outcomes without automatic retries.'

$preconditions = Invoke-DeviceBatchPlan @((Case offline), (Case game)) { param($case) New-DeviceCaseResult Passed 'Synthetic' } `
    { param($case) $case.Id -ne 'game' } { 0 } $checkpoint 100
Assert-Batch ($preconditions[0].Status -ceq 'Passed' -and $preconditions[1].Status -ceq 'Blocked') 'Active game precondition interfered with offline work.'
foreach ($bad in @(@((Case duplicate),(Case duplicate)), @((Case dependent @('missing'))))) {
    $threw=$false
    try { $null=Invoke-DeviceBatchPlan $bad $execute { $true } { 0 } $checkpoint 100 } catch { $threw=$true }
    Assert-Batch $threw 'Invalid plan was accepted.'
}
$errors=$null; $tokens=$null
$null=[Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot '../../scripts/Test-DeviceWindow.ps1'),[ref]$tokens,[ref]$errors)
Assert-Batch (@($errors).Count -eq 0) 'Device-window launcher does not parse in this shell.'
Write-Host 'PASS: preconditions, invalid plans and real launcher syntax checked.'
