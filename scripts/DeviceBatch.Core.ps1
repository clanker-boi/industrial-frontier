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
    # capturedUtc is evidence metadata, NOT identity: including it would defeat every resume.
    $identity = [ordered]@{
        sourceCommit=$Commit; planVersion='device-window-v1'; appId=$Environment.appId
        steamBuildId=$Environment.steamBuildId; runtime=$Environment.runtime
        assemblies=@($Environment.assemblies | Sort-Object file | ForEach-Object {
            [ordered]@{ file=$_.file; sha256=$_.sha256; assemblyVersion=$_.assemblyVersion; fileVersion=$_.fileVersion }
        })
        sdks=@($Environment.sdks | Sort-Object)
        installedRuntimes=@($Environment.installedRuntimes | Sort-Object)
    }
    return ($identity | ConvertTo-Json -Depth 16 -Compress)
}

function Get-DeviceWindowDirectory {
    param([string]$RepositoryRoot, [string]$GameRoot, [string]$BatchId)
    if ($BatchId -cnotmatch '^[0-9a-f]{32}$') { throw 'Invalid batch ID.' }
    $root = [IO.Path]::GetFullPath((Join-Path $RepositoryRoot ('artifacts/device-windows/' + $BatchId))).TrimEnd([char[]]@('\','/'))
    $game = [IO.Path]::GetFullPath($GameRoot).TrimEnd([char[]]@('\','/'))
    if ($root -eq $game -or $root.StartsWith($game + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Batch data cannot be inside the game installation.'
    }
    # The caller checks physical ancestors and fresh-vs-resume existence separately.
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
    $prior = @{}
    foreach ($record in $Previous) {
        if (-not $ids.ContainsKey($record.Id) -or $prior.ContainsKey($record.Id) -or
            $record.Status -cnotin @('Passed','Failed','Blocked','Deferred','Aborted')) { throw 'Invalid previous batch result.' }
        $prior[$record.Id] = $record
    }
    $results = New-Object 'Collections.Generic.List[object]'
    $done = @{}
    $aborted = @($Previous | Where-Object { $_.SafetyFailure -or $_.Status -eq 'Aborted' }).Count -gt 0
    foreach ($case in $Cases) {
        if ($prior.ContainsKey($case.Id) -and $prior[$case.Id].Status -in @('Passed','Failed')) {
            $record = $prior[$case.Id]
        } else {
            $outcome = $null
            if ($aborted) { $outcome = New-DeviceCaseResult Aborted 'SafetyStop' $true }
            elseif (@($case.DependsOn | Where-Object { $done[$_].Status -ne 'Passed' }).Count) {
                $outcome = New-DeviceCaseResult Blocked 'DependencyNotPassed'
            } elseif ((& $ElapsedSeconds) + $case.ReserveSeconds -gt $BudgetSeconds) {
                $outcome = New-DeviceCaseResult Deferred 'WindowBudget'
            } else {
                try {
                    $permission = & $CanStart $case
                    if ($permission -isnot [bool]) { throw 'CanStart must return one Boolean.' }
                    if (-not $permission) { $outcome = New-DeviceCaseResult Blocked 'PreconditionNotMet' }
                    else { $outcome = & $Execute $case }
                    if ($null -eq $outcome -or $outcome -is [array] -or
                        $outcome.Status -cnotin @('Passed','Failed','Blocked','Deferred','Aborted') -or
                        $outcome.SafetyFailure -isnot [bool]) { throw 'Invalid executor result.' }
                } catch {
                    $outcome = New-DeviceCaseResult Aborted 'UnclassifiedExecutorFailure' $true
                }
            }
            if ($outcome.SafetyFailure -or $outcome.Status -eq 'Aborted') { $aborted = $true }
            $record = [pscustomobject]@{
                Id = $case.Id; Status = $outcome.Status; Reason = $outcome.Reason
                SafetyFailure = [bool]$outcome.SafetyFailure; Evidence = $outcome.Evidence
            }
        }
        $results.Add($record)
        $done[$case.Id] = $record
        & $Checkpoint @($results.ToArray())
    }
    return ,$results.ToArray()
}
