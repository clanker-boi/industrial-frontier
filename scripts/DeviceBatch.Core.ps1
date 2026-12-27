# Batch scheduling and fingerprint policy. No game, process, network or filesystem reads.
Set-StrictMode -Version Latest

function New-DeviceCaseResult {
    param(
        [ValidateSet('Passed','Failed','Blocked','Deferred','Aborted')][string]$Status,
        [string]$Reason = '', [bool]$SafetyFailure = $false, $Evidence = $null
    )
    [pscustomobject]@{ Status = $Status; Reason = $Reason; SafetyFailure = $SafetyFailure; Evidence = $Evidence }
}

function Get-DeviceIdentityText {
    param([Parameter(Mandatory)][string]$Commit, [Parameter(Mandatory)]$Environment)
    # capturedUtc is evidence metadata, NOT identity. Exact source identifies this policy revision.
    $identity = [ordered]@{
        sourceCommit=$Commit; planVersion='device-window-v2'; appId=$Environment.appId
        steamBuildId=$Environment.steamBuildId; runtime=$Environment.runtime
        assemblies=@($Environment.assemblies | Sort-Object -Property @{ Expression = { [string]$_.file } } | ForEach-Object {
            [ordered]@{ file=$_.file; sha256=$_.sha256; assemblyVersion=$_.assemblyVersion; fileVersion=$_.fileVersion }
        })
        sdks=@($Environment.sdks | Sort-Object)
        installedRuntimes=@($Environment.installedRuntimes | Sort-Object)
    }
    return ($identity | ConvertTo-Json -Depth 16 -Compress)
}

# Pure check of an already captured native command result. Callers must capture the whole
# output first: piping a native command into Select-Object -First stops it early, leaving
# $LASTEXITCODE -1 on Windows PowerShell 5.1 and unset (a StrictMode error) on PowerShell 7.
function Get-DeviceNativeFirstLine {
    param([AllowNull()][object[]]$Output, [int]$ExitCode, [string]$What = 'native command')
    if ($ExitCode -ne 0) { throw "$What failed (exit $ExitCode)." }
    $lines = @($Output | Where-Object { $null -ne $_ } | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ })
    if ($lines.Count -eq 0) { throw "$What returned no output." }
    return $lines[0]
}

function Get-DeviceWindowDirectory {
    param([string]$RepositoryRoot, [string]$GameRoot, [string]$BatchId)
    if ($BatchId -cnotmatch '^[0-9a-f]{32}$') { throw 'Invalid batch ID.' }
    $root = [IO.Path]::GetFullPath((Join-Path $RepositoryRoot ('artifacts/device-windows/' + $BatchId))).TrimEnd([char[]]@('\','/'))
    $game = [IO.Path]::GetFullPath($GameRoot).TrimEnd([char[]]@('\','/'))
    if ($root -eq $game -or $root.StartsWith($game + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Batch data cannot be inside the game installation.'
    }
    return $root
}

function Invoke-DeviceBatchPlan {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][object[]]$Cases,
        [Parameter(Mandatory)][scriptblock]$Execute,
        [Parameter(Mandatory)][scriptblock]$CanStart,
        [Parameter(Mandatory)][scriptblock]$ElapsedSeconds,
        [Parameter(Mandatory)][scriptblock]$Checkpoint,
        [ValidateRange(1,10800)][int]$BudgetSeconds,
        [object[]]$Previous = @()
    )
    $ids = @{}
    foreach ($case in $Cases) {
        if ($case.Id -cnotmatch '^[a-z][a-z0-9-]{0,39}$' -or $ids.ContainsKey($case.Id) -or
            $case.ReserveSeconds -lt 1 -or $case.ReserveSeconds -gt 3600) { throw 'Invalid batch case.' }
        foreach ($dependency in @($case.DependsOn)) {
            if (-not $ids.ContainsKey($dependency)) { throw 'Dependencies must precede their case.' }
        }
        $ids[$case.Id] = $true
    }
    # Keep all prior records, not just the already-visited prefix of the resumed plan.
    # Otherwise a checkpoint early in resume could erase later completed case evidence.
    $current = @{}
    foreach ($record in $Previous) {
        if (-not $ids.ContainsKey($record.Id) -or $current.ContainsKey($record.Id) -or
            $record.Status -cnotin @('Passed','Failed','Blocked','Deferred','Aborted','InProgress') -or
            $record.SafetyFailure -isnot [bool] -or
            ($record.Status -eq 'Passed' -and $record.SafetyFailure)) { throw 'Invalid previous batch result.' }
        $current[$record.Id] = $record
    }
    foreach ($case in $Cases) {
        if ($current.ContainsKey($case.Id) -and $current[$case.Id].Status -eq 'Passed') {
            foreach ($dependency in @($case.DependsOn)) {
                if (-not $current.ContainsKey($dependency) -or $current[$dependency].Status -ne 'Passed') {
                    throw 'A passed case requires passed dependency evidence.'
                }
            }
        }
    }
    $write = {
        $rows = @($Cases | Where-Object { $current.ContainsKey($_.Id) } | ForEach-Object { $current[$_.Id] })
        # Persistence failure must propagate. Do not run a case without a successful pre-checkpoint.
        & $Checkpoint $rows
    }
    $aborted = @($Previous | Where-Object {
        $_.SafetyFailure -or $_.Status -in @('Aborted','InProgress')
    }).Count -gt 0
    $done = @{}
    foreach ($case in $Cases) {
        $prior = if ($current.ContainsKey($case.Id)) { $current[$case.Id] } else { $null }
        if ($null -ne $prior -and $prior.Status -in @('Passed','Failed','Aborted')) {
            $record = $prior
        } else {
            $outcome = $null
            if ($null -ne $prior -and $prior.Status -eq 'InProgress') {
                $outcome = New-DeviceCaseResult Aborted 'InterruptedCaseRequiresReview' $true $prior.Evidence
            } elseif ($aborted) { $outcome = New-DeviceCaseResult Aborted 'SafetyStop' $true }
            elseif (@($case.DependsOn | Where-Object { $done[$_].Status -ne 'Passed' }).Count) {
                $outcome = New-DeviceCaseResult Blocked 'DependencyNotPassed'
            } else {
                $mayExecute = $false
                try {
                    $elapsed = & $ElapsedSeconds
                    if ($elapsed -isnot [ValueType] -or $elapsed -is [bool] -or
                        [double]::IsNaN([double]$elapsed) -or [double]::IsInfinity([double]$elapsed) -or
                        [double]$elapsed -lt 0) { throw 'Invalid elapsed time.' }
                    if ([double]$elapsed + $case.ReserveSeconds -gt $BudgetSeconds) {
                        $outcome = New-DeviceCaseResult Deferred 'WindowBudget'
                    } else {
                        $permission = & $CanStart $case
                        if ($permission -isnot [bool]) { throw 'CanStart must return one Boolean.' }
                        if (-not $permission) { $outcome = New-DeviceCaseResult Blocked 'PreconditionNotMet' }
                        else { $mayExecute = $true }
                    }
                } catch { $outcome = New-DeviceCaseResult Aborted 'UnclassifiedExecutorFailure' $true }
                if ($mayExecute) {
                    $current[$case.Id] = [pscustomobject]@{
                        Id=$case.Id; Status='InProgress'; Reason='ExecutionStarted'; SafetyFailure=$false; Evidence=$null
                    }
                    & $write
                    try {
                        $outcome = & $Execute $case
                        if ($null -eq $outcome -or $outcome -is [array] -or
                            $outcome.Status -cnotin @('Passed','Failed','Blocked','Deferred','Aborted') -or
                            $outcome.SafetyFailure -isnot [bool] -or
                            ($outcome.Status -eq 'Passed' -and $outcome.SafetyFailure)) {
                            throw 'Invalid executor result.'
                        }
                    } catch { $outcome = New-DeviceCaseResult Aborted 'UnclassifiedExecutorFailure' $true }
                }
            }
            if ($outcome.SafetyFailure -or $outcome.Status -eq 'Aborted') { $aborted = $true }
            $record = [pscustomobject]@{
                Id=$case.Id; Status=$outcome.Status; Reason=$outcome.Reason
                SafetyFailure=[bool]$outcome.SafetyFailure; Evidence=$outcome.Evidence
            }
        }
        $current[$case.Id] = $record
        $done[$case.Id] = $record
        & $write
    }
    return ,@($Cases | ForEach-Object { $current[$_.Id] })
}

# Both checks below are pure and decide whether a launch-gate outcome (SE2.HiddenLaunchGate.ps1) is Blocked and may resume.
# Anything missing, malformed or not clean is not: the caller then keeps its safety stop.
function Test-DeviceExact {
    param($Item, [hashtable]$Expected)
    if ($null -eq $Item) { return $false }
    foreach ($name in $Expected.Keys) {
        $property = $Item.PSObject.Properties[$name]
        if ($null -eq $property -or $null -eq $property.Value) { return $false }
        if ($Expected[$name] -is [bool]) { if ($property.Value -isnot [bool] -or $property.Value -ne $Expected[$name]) { return $false } }
        elseif ([string]$property.Value -cne [string]$Expected[$name]) { return $false }
    }
    return $true
}
# The gate refused before the start: no game ran in this run folder and none is running.
function Test-DeviceGateRefusal {
    param($Refusal, [string]$RunId, [int]$GameProcesses)
    return ($GameProcesses -eq 0 -and (Test-DeviceExact $Refusal @{ runId=$RunId; gameStarted=$false }) -and
        [string]$Refusal.PSObject.Properties['reason'].Value -clike 'HIDDEN LAUNCH REFUSED: *')
}
# The gate stopped a start: the owned game is gone (checked again after the stop), nothing foreign ran, and the focus monitor saw no violation.
function Test-DeviceGateStop {
    param($Controller, [string]$RunId, [int]$GameProcesses)
    if ($GameProcesses -ne 0 -or -not (Test-DeviceExact $Controller @{ runId=$RunId; timedOut=$false; foreignProcessCount=0
        crashReporterCount=0; protectedProcessCount=0; cleanupVerified=$true; focusViolation=$false; focusEvidenceComplete=$true; focusOwnedSamples=0; focusGuardOwnedDetections=0 })) { return $false }
    $gate = $Controller.PSObject.Properties['launchGate']
    if ($null -eq $gate -or $null -eq $gate.Value) { return $false }
    $reason = $gate.Value.PSObject.Properties['stopReason']
    return ($null -ne $reason -and $reason.Value -is [string] -and $reason.Value.Length -gt 0)
}

function Get-DeviceWindowPlan {
    return @(
        [pscustomobject]@{ Id='api-catalog'; DependsOn=@(); ReserveSeconds=120; Kind='Metadata' },
        [pscustomobject]@{ Id='retail-compile'; DependsOn=@(); ReserveSeconds=120; Kind='Build' },
        [pscustomobject]@{ Id='default-off'; DependsOn=@('retail-compile'); ReserveSeconds=360; Kind='Game' },
        [pscustomobject]@{ Id='targeted-cycle'; DependsOn=@('retail-compile','default-off'); ReserveSeconds=360; Kind='Game' },
        [pscustomobject]@{ Id='empty-world-read'; DependsOn=@('retail-compile','default-off'); ReserveSeconds=240; Kind='Game' },
        [pscustomobject]@{ Id='save-cycle'; DependsOn=@('retail-compile','default-off'); ReserveSeconds=540; Kind='Game' },
        [pscustomobject]@{ Id='saved-process-b'; DependsOn=@('retail-compile','default-off','save-cycle'); ReserveSeconds=420; Kind='Game' }
    )
}
function Get-DevicePassedRunId {
    param([object[]]$Records,[string]$Id)
    $matchedRecords=@($Records | Where-Object { $_.Id -ceq $Id })
    if ($matchedRecords.Count -ne 1 -or $matchedRecords[0].Status -cne 'Passed' -or $matchedRecords[0].SafetyFailure -ne $false -or
        $null -eq $matchedRecords[0].Evidence -or $matchedRecords[0].Evidence.runId -cnotmatch '^[0-9a-f]{32}$') {
        throw 'A passed exact predecessor run is required.'
    }
    return [string]$matchedRecords[0].Evidence.runId
}
