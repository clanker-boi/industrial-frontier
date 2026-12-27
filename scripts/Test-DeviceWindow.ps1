# One explicitly launched device window; no daemon, scheduling service or Actions runner.
# Without -Run, prints the plan only. No game discovery, build or launch occurs.
param(
    [switch]$Run,
    [ValidatePattern('^([0-9a-f]{40})?$')][string]$ExpectedCommit = '',
    [string]$DotNet = 'dotnet',
    [string]$Game2Dir = $env:SE2_GAME2_DIR,
    [string]$SteamDir,
    [string]$IlspyPath,
    [ValidateRange(1,180)][int]$MaxMinutes = 20,
    # Hidden launches need this many minutes without keyboard or mouse input (SE2.HiddenLaunchGate.ps1).
    [ValidateRange(1,240)][int]$MinIdleMinutes = 5,
    # Needs the owner's permission: hidden launches while the PC is locked. It has not been shown that the game
    # renders, or leaves the focus alone, on a locked PC. It relaxes only the lock-screen check; every other gate rule applies.
    [switch]$AllowLockedSession,
    [ValidatePattern('^([0-9a-f]{32})?$')][string]$ResumeBatch = ''
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DeviceBatch.Core.ps1')
$cases = Get-DeviceWindowPlan
if (-not $Run) {
    $cases | Select-Object Id, DependsOn, ReserveSeconds, Kind
    Write-Host 'Plan only. Run requires an exact ExpectedCommit and clean checkout. Only disposable fixture saves; no inventory writes in this profile.'
    return
}
if ($env:OS -ne 'Windows_NT') { throw 'Retail execution requires Windows; use plan mode or synthetic CI tests elsewhere.' }
if (-not $ExpectedCommit) { throw '-ExpectedCommit must pin the complete batch candidate.' }
$repo = Split-Path $PSScriptRoot -Parent
function Assert-DeviceSource {
    $head = @(& git -C $repo rev-parse HEAD)
    $headExit = $LASTEXITCODE
    $actual = Get-DeviceNativeFirstLine -Output $head -ExitCode $headExit -What 'git rev-parse'
    if ($actual -cne $ExpectedCommit) { throw 'Checkout does not match the batch revision.' }
    $dirty = @(& git -C $repo status --porcelain)
    if ($LASTEXITCODE -ne 0 -or $dirty.Count) { throw 'Use a clean separate worktree; do not reset another agent checkout.' }
}
Assert-DeviceSource
. (Join-Path $PSScriptRoot 'SE2.Common.ps1')
. (Join-Path $PSScriptRoot 'SE2.SaveGuard.ps1')
. (Join-Path $PSScriptRoot 'SE2.PreparedBuild.ps1')
. (Join-Path $PSScriptRoot 'SE2.HiddenLaunchGate.ps1')
$installation = Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir
$environmentJson = & (Join-Path $PSScriptRoot 'Get-SE2Environment.ps1') -Game2Dir $installation.Game2Dir -DotNet $DotNet
$environment = ($environmentJson -join [Environment]::NewLine) | ConvertFrom-Json
$identityText = Get-DeviceIdentityText -Commit $ExpectedCommit -Environment $environment
$sha = [Security.Cryptography.SHA256]::Create()
try { $fingerprint = ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($identityText)))).Replace('-','').ToLowerInvariant() }
finally { $sha.Dispose() }
$batchId = $(if ($ResumeBatch) { $ResumeBatch } else { [guid]::NewGuid().ToString('N') })
$root = Get-DeviceWindowDirectory -RepositoryRoot $repo -GameRoot $installation.GameRoot -BatchId $batchId
Assert-SE2NoReparseAncestor -Path $installation.GameRoot
Assert-SE2NoReparseAncestor -Path $root
$reportPath = Join-Path $root 'summary.json'
$previous = @()
if ($ResumeBatch) {
    Assert-SE2NoReparseAncestor -Path $reportPath
    $old = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
    if ($old.schemaVersion -ne 1 -or $old.batchId -cne $batchId -or $old.fingerprint -cne $fingerprint) {
        throw 'Cannot reuse results from another revision, game build or plan.'
    }
    $previous = @($old.results)
} else {
    if (Test-Path -LiteralPath $root) { throw 'Batch output already exists.' }
    New-Item -ItemType Directory -Path $root -Force | Out-Null
}
$caseState = @{ Records=@($previous) }
$clock = [Diagnostics.Stopwatch]::StartNew()
$writeCheckpoint = {
    param($records)
    $caseState.Records=@($records)
    $document = [ordered]@{
        schemaVersion=1; batchId=$batchId; sourceCommit=$ExpectedCommit; sourceDirty=$false
        fingerprint=$fingerprint; environment=$environment; planVersion='device-window-v2'; allowLockedSession=[bool]$AllowLockedSession
        updatedUtc=[DateTimeOffset]::UtcNow.ToString('O'); results=@($records)
    }
    $temporary = $reportPath + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    try {
        $document | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $temporary -Encoding utf8
        # PowerShell passes $null to a .NET string parameter as '', which File.Replace rejects.
        if (Test-Path -LiteralPath $reportPath) { [IO.File]::Replace($temporary, $reportPath, [NullString]::Value) }
        else { [IO.File]::Move($temporary, $reportPath) }
    } finally { if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary } }
}
$canStart = {
    param($case)
    Assert-DeviceSource
    $fresh = Get-SE2BuildInfo -Installation $installation
    if ((Get-SE2PreparedIdentity $fresh) -cne (Get-SE2PreparedIdentity $environment)) { throw 'Game changed within the batch.' }
    if ($case.Kind -ne 'Game') { return $true }
    if (@(Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue).Count) { return $false }
    # Nothing has started yet, so a gate refusal is a precondition that is not met: Blocked, and the batch can resume.
    try { $null = Assert-SE2HiddenLaunchAllowed -MinIdleMinutes $MinIdleMinutes -AllowLockedSession:$AllowLockedSession }
    catch { Write-Host ($case.Id + ': ' + $_.Exception.Message); return $false }
    return $true
}
$execute = {
    param($case)
    $raw = Join-Path $root ($case.Id + '-' + [guid]::NewGuid().ToString('N') + '.local.log')
    if ($case.Id -eq 'api-catalog') {
        try {
            $arguments = @{ Game2Dir=$installation.Game2Dir; TypePattern='BlockPermissionsComponent$|InventoryComponent$|IGameServer$|SaveSessionComponent$|WorldSessionComponent$|TerminalScreenViewModel$|PlayerCreditsData$' }
            if ($IlspyPath) { $arguments.IlspyPath=$IlspyPath }
            $types = @(& (Join-Path $PSScriptRoot 'Inspect-SE2Api.ps1') @arguments 6> $raw)
            $safeTypes = @($types | Where-Object { $_ -cmatch '^\[[A-Za-z0-9_.-]+\.dll\] (Class|Interface|Struct|Enum|Delegate) [A-Za-z0-9_.+`]+$' } | Select-Object -Unique -First 128)
            if ($safeTypes.Count -eq 0) { return (New-DeviceCaseResult Blocked 'NoRecognizedTypeMetadata') }
            return (New-DeviceCaseResult Passed 'TypeCatalogOnly' $false ([pscustomobject]@{ types=$safeTypes; missingTypesNotCapabilities=$true }))
        } catch { return (New-DeviceCaseResult Blocked 'ApiIndexerUnavailableOrFailed') }
    }
    $playtestRoot = Join-Path $repo 'artifacts/se2-playtests'
    $before = @()
    if (Test-Path -LiteralPath $playtestRoot) {
        Assert-SE2NoReparseAncestor -Path $playtestRoot
        $before = @(Get-ChildItem -LiteralPath $playtestRoot -Directory | Select-Object -ExpandProperty Name)
    }
    $parameters = @{ Game2Dir=$installation.Game2Dir; DotNet=$DotNet }
    if ($case.Kind -eq 'Game') {
        $parameters.PreparedBuild=Get-DevicePassedRunId $caseState.Records 'retail-compile'
        $parameters.MinIdleMinutes=$MinIdleMinutes
        $parameters.AllowLockedSession=[bool]$AllowLockedSession
    }
    switch ($case.Id) {
        'retail-compile' { }
        'default-off' { $parameters += @{ Run=$true; Mode='PluginOnly'; Content='EmptyWorld'; StorageBlock=''; TimeoutSeconds=300 } }
        'targeted-cycle' { $parameters += @{ Run=$true; Mode='Cycle'; Content='SurvivalNOFTUE'; RequireStorage=$true; TimeoutSeconds=300
            StorageBlock='grid[1052@8309,-10000,-276972]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0' } }
        'empty-world-read' { $parameters += @{ Run=$true; Mode='Cycle'; Content='EmptyWorld'; StorageBlock='Crate100'; TimeoutSeconds=180 } }
        'save-cycle' { $parameters += @{ Run=$true; Mode='Cycle'; Flow='Save'; Content='SurvivalNOFTUE'; RequireStorage=$true; TimeoutSeconds=480
            StorageBlock='grid[1052@8309,-10000,-276972]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0' } }
        'saved-process-b' { $parameters += @{ Run=$true; Mode='Cycle'; Flow='LoadSave'; Content='SurvivalNOFTUE'; TimeoutSeconds=360
            SaveFrom=(Get-DevicePassedRunId $caseState.Records 'save-cycle') } }
        default { throw 'Unknown built-in case.' }
    }
    $failed = $false
    try { & (Join-Path $PSScriptRoot 'Test-SE2Lifecycle.ps1') @parameters *> $raw }
    catch { $failed = $true; $_ | Out-String | Add-Content -LiteralPath $raw }
    $new = @(Get-ChildItem -LiteralPath $playtestRoot -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -notin $before })
    if ($new.Count -ne 1 -or $new[0].Name -cnotmatch '^[0-9a-f]{32}$') { return (New-DeviceCaseResult Aborted 'AmbiguousRunOwnership' $true) }
    $runRoot = $new[0].FullName
    Assert-SE2NoReparseAncestor -Path $runRoot
    $marker = Join-Path $runRoot 'disposable.marker'
    Assert-SE2NoReparseAncestor -Path $marker
    if (-not (Test-Path -LiteralPath $marker -PathType Leaf) -or (Get-Content -LiteralPath $marker -Raw).Trim() -cne $new[0].Name) {
        return (New-DeviceCaseResult Aborted 'RunMarkerMismatch' $true)
    }
    $buildPath = Join-Path $runRoot 'build-info.json'
    if (-not (Test-Path -LiteralPath $buildPath -PathType Leaf)) {
        if ($case.Kind -eq 'Build') { return (New-DeviceCaseResult Failed 'RetailCompileFailed' $false ([pscustomobject]@{ runId=$new[0].Name })) }
        return (New-DeviceCaseResult Aborted 'MissingBuildProvenance' $true)
    }
    Assert-SE2NoReparseAncestor -Path $buildPath
    $build = Get-Content -LiteralPath $buildPath -Raw | ConvertFrom-Json
    if ($build.sourceRevision -cne $ExpectedCommit -or $build.sourceDirty -ne $false -or $build.retailCompile -cne 'passed') {
        return (New-DeviceCaseResult Aborted 'BuildProvenanceMismatch' $true)
    }
    Assert-DeviceSource
    if ($case.Kind -eq 'Build') {
        return (New-DeviceCaseResult $(if ($failed) { 'Failed' } else { 'Passed' }) 'RetailCompile' $false ([pscustomobject]@{ runId=$new[0].Name; files=$build.files }))
    }
    $controllerPath = Join-Path $runRoot 'controller-result.json'
    if (-not (Test-Path -LiteralPath $controllerPath -PathType Leaf)) {
        $refusalPath = Join-Path $runRoot 'launch-refused.json'
        if ($failed -and (Test-Path -LiteralPath $refusalPath -PathType Leaf)) {
            Assert-SE2NoReparseAncestor -Path $refusalPath
            $refusal = Get-Content -LiteralPath $refusalPath -Raw | ConvertFrom-Json
            if (Test-DeviceGateRefusal $refusal $new[0].Name @(Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue).Count) {
                return (New-DeviceCaseResult Blocked 'HiddenLaunchRefused' $false ([pscustomobject]@{ runId=$new[0].Name; refusal=$refusal }))
            }
        }
        return (New-DeviceCaseResult Aborted 'MissingControllerEvidence' $true)
    }
    Assert-SE2NoReparseAncestor -Path $controllerPath
    $controller = Get-Content -LiteralPath $controllerPath -Raw | ConvertFrom-Json
    $safe = $controller.runId -ceq $new[0].Name -and $controller.finished -eq $true -and
        $controller.timedOut -eq $false -and $controller.foreignProcessCount -eq 0 -and
        $controller.crashReporterCount -eq 0 -and $controller.stoppedProcessCount -eq 0 -and
        $controller.protectedProcessCount -eq 0 -and @(Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue).Count -eq 0
    $details = [ordered]@{ runId=$new[0].Name; controller=$controller }
    foreach ($name in @('cycle-summary.json','plugin-only-summary.json','lifecycle-summary.json')) {
        $file = Join-Path $runRoot $name
        if (Test-Path -LiteralPath $file -PathType Leaf) {
            Assert-SE2NoReparseAncestor -Path $file
            $details[$name] = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
        }
    }
    if ($failed -and (Test-DeviceGateStop $controller $new[0].Name @(Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue).Count)) {
        return (New-DeviceCaseResult Blocked 'HiddenLaunchStopped' $false ([pscustomobject]$details))
    }
    if (-not $safe) { return (New-DeviceCaseResult Aborted 'ProcessIsolationOrCleanupFailure' $true ([pscustomobject]$details)) }
    if ($failed) { return (New-DeviceCaseResult Failed 'NativeAcceptanceFailed' $false ([pscustomobject]$details)) }
    return (New-DeviceCaseResult Passed 'NativeAcceptancePassed' $false ([pscustomobject]$details))
}
$results = Invoke-DeviceBatchPlan -Cases $cases -Execute $execute -CanStart $canStart -ElapsedSeconds { $clock.Elapsed.TotalSeconds } `
    -Checkpoint $writeCheckpoint -BudgetSeconds ($MaxMinutes * 60) -Previous $previous
$results | Select-Object Id, Status, Reason
Write-Host "Batch $batchId recorded. Review summary.json before sharing; local logs remain private."
if (@($results | Where-Object { $_.Status -ne 'Passed' }).Count) {
    throw "Batch $batchId is not fully passing; evidence is preserved. Do not repeat failed cases without cloud review."
}
