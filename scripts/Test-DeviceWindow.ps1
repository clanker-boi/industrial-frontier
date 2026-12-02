# One explicitly launched device window; no daemon, scheduling service or Actions runner.
# Without -Run, only prints the fixed plan. No game lookup/build/launch occurs.
param(
    [switch]$Run,
    [ValidatePattern('^([0-9a-f]{40})?$')][string]$ExpectedCommit = '',
    [string]$DotNet = 'dotnet',
    [string]$Game2Dir = $env:SE2_GAME2_DIR,
    [string]$SteamDir,
    [string]$IlspyPath,
    [ValidateRange(1,180)][int]$MaxMinutes = 20,
    [ValidatePattern('^([0-9a-f]{32})?$')][string]$ResumeBatch = ''
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DeviceBatch.Core.ps1')
$cases = @(
    [pscustomobject]@{ Id='api-catalog'; DependsOn=@(); ReserveSeconds=120; Kind='Metadata' },
    [pscustomobject]@{ Id='retail-compile'; DependsOn=@(); ReserveSeconds=120; Kind='Build' },
    [pscustomobject]@{ Id='default-off'; DependsOn=@('retail-compile'); ReserveSeconds=360; Kind='Game' },
    [pscustomobject]@{ Id='targeted-cycle'; DependsOn=@('retail-compile','default-off'); ReserveSeconds=360; Kind='Game' },
    [pscustomobject]@{ Id='empty-world-read'; DependsOn=@('retail-compile','default-off'); ReserveSeconds=240; Kind='Game' }
)
if (-not $Run) {
    $cases | Select-Object Id, DependsOn, ReserveSeconds, Kind
    Write-Host 'Plan only. -Run requires an exact ExpectedCommit and a clean checkout. No save or inventory writes in this profile.'
    return
}
if ($env:OS -ne 'Windows_NT') { throw 'Retail execution requires Windows; use plan mode or synthetic CI tests elsewhere.' }
if (-not $ExpectedCommit) { throw '-ExpectedCommit must pin the complete batch candidate.' }
$repo = Split-Path $PSScriptRoot -Parent
$actual = (& git -C $repo rev-parse HEAD | Select-Object -First 1)
if ($LASTEXITCODE -ne 0 -or $actual -cne $ExpectedCommit) { throw 'Checkout does not match the batch revision.' }
$dirty = @(& git -C $repo status --porcelain)
if ($LASTEXITCODE -ne 0 -or $dirty.Count) { throw 'Use a clean separate worktree; do not reset another agent checkout.' }
. (Join-Path $PSScriptRoot 'SE2.Common.ps1')
$installation = Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir
$environmentJson = & (Join-Path $PSScriptRoot 'Get-SE2Environment.ps1') -Game2Dir $installation.Game2Dir -DotNet $DotNet
$environment = ($environmentJson -join [Environment]::NewLine) | ConvertFrom-Json
# Bind resume to exact source, game hashes/runtime and the fixed plan, not just a branch name.
$identityText = $ExpectedCommit + '|device-window-v1|' + ($environment | ConvertTo-Json -Depth 16 -Compress)
$sha = [Security.Cryptography.SHA256]::Create()
try { $fingerprint = ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($identityText)))).Replace('-','').ToLowerInvariant() }
finally { $sha.Dispose() }
$batchId = $(if ($ResumeBatch) { $ResumeBatch } else { [guid]::NewGuid().ToString('N') })
$root = Get-SE2StagePath -StageDir (Join-Path $repo ('artifacts/device-windows/' + $batchId)) -GameRoot $installation.GameRoot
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
    New-Item -ItemType Directory -Path $root | Out-Null
}
$clock = [Diagnostics.Stopwatch]::StartNew()
$state = [pscustomobject]@{ Results=@($previous) }
$writeCheckpoint = {
    param($records)
    $state.Results = @($records)
    $document = [ordered]@{
        schemaVersion=1; batchId=$batchId; sourceCommit=$ExpectedCommit; sourceDirty=$false
        fingerprint=$fingerprint; environment=$environment; planVersion='device-window-v1'
        updatedUtc=[DateTimeOffset]::UtcNow.ToString('O'); results=@($records)
    }
    $temporary = $reportPath + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    try {
        $document | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $temporary -Encoding utf8
        if (Test-Path -LiteralPath $reportPath) { [IO.File]::Replace($temporary, $reportPath, $null) }
        else { [IO.File]::Move($temporary, $reportPath) }
    } finally { if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary } }
}
$canStart = {
    param($case)
    if ($case.Kind -ne 'Game') { return $true }
    # Offline metadata/build can proceed; never interrupt an existing game to run a case.
    return (@(Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue).Count -eq 0)
}
$execute = {
    param($case)
    $raw = Join-Path $root ($case.Id + '.local.log')
    if ($case.Id -eq 'api-catalog') {
        try {
            $arguments = @{ Game2Dir=$installation.Game2Dir; TypePattern='BlockPermissionsComponent$|InventoryComponent$|IGameServer$|SaveSessionComponent$|WorldSessionComponent$|TerminalScreenViewModel$|PlayerCreditsData$' }
            if ($IlspyPath) { $arguments.IlspyPath=$IlspyPath }
            $types = @(& (Join-Path $PSScriptRoot 'Inspect-SE2Api.ps1') @arguments 6> $raw)
            # Publish type names only. This is presence evidence, NOT signatures or safe-use proof.
            $safeTypes = @($types | Where-Object { $_ -cmatch '^\[[A-Za-z0-9_.-]+\.dll\] (Class|Interface|Struct|Enum|Delegate) [A-Za-z0-9_.+`]+$' } | Select-Object -Unique -First 128)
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
    switch ($case.Id) {
        'retail-compile' { }
        'default-off' { $parameters += @{ Run=$true; Mode='PluginOnly'; Content='EmptyWorld'; StorageBlock=''; TimeoutSeconds=300 } }
        'targeted-cycle' { $parameters += @{ Run=$true; Mode='Cycle'; Content='SurvivalNOFTUE'; RequireStorage=$true; TimeoutSeconds=300
            StorageBlock='grid[1052@8309,-10000,-276972]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0' } }
        'empty-world-read' { $parameters += @{ Run=$true; Mode='Cycle'; Content='EmptyWorld'; StorageBlock='Crate100'; TimeoutSeconds=180 } }
        default { throw 'Unknown built-in case.' }
    }
    $failed = $false
    try { & (Join-Path $PSScriptRoot 'Test-SE2Lifecycle.ps1') @parameters *> $raw }
    catch { $failed = $true; $_ | Out-String | Add-Content -LiteralPath $raw }
    # Never infer PASS from exit code alone; require the underlying script's acceptance and reports.
    $new = @(Get-ChildItem -LiteralPath $playtestRoot -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -notin $before })
    if ($new.Count -ne 1 -or $new[0].Name -cnotmatch '^[0-9a-f]{32}$') {
        return (New-DeviceCaseResult Aborted 'AmbiguousRunOwnership' $true)
    }
    $runRoot = $new[0].FullName
    Assert-SE2NoReparseAncestor -Path $runRoot
    $buildPath = Join-Path $runRoot 'build-info.json'
    if ($case.Kind -eq 'Build') {
        if ($failed -or -not (Test-Path -LiteralPath $buildPath -PathType Leaf)) {
            return (New-DeviceCaseResult Failed 'RetailCompileFailed' $false ([pscustomobject]@{ runId=$new[0].Name }))
        }
        $build = Get-Content -LiteralPath $buildPath -Raw | ConvertFrom-Json
        if ($build.sourceRevision -cne $ExpectedCommit -or $build.sourceDirty -ne $false -or $build.retailCompile -cne 'passed') {
            return (New-DeviceCaseResult Aborted 'BuildProvenanceMismatch' $true)
        }
        return (New-DeviceCaseResult Passed 'RetailCompilePassed' $false ([pscustomobject]@{ runId=$new[0].Name; files=$build.files }))
    }
    $controllerPath = Join-Path $runRoot 'controller-result.json'
    if (-not (Test-Path -LiteralPath $controllerPath -PathType Leaf)) {
        return (New-DeviceCaseResult Aborted 'MissingControllerEvidence' $true)
    }
    Assert-SE2NoReparseAncestor -Path $controllerPath
    $controller = Get-Content -LiteralPath $controllerPath -Raw | ConvertFrom-Json
    $safe = $controller.finished -eq $true -and $controller.timedOut -eq $false -and
        $controller.foreignProcessCount -eq 0 -and $controller.crashReporterCount -eq 0 -and
        $controller.stoppedProcessCount -eq 0 -and @(Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue).Count -eq 0
    $details = [ordered]@{ runId=$new[0].Name; controller=$controller }
    foreach ($name in @('cycle-summary.json','plugin-only-summary.json','lifecycle-summary.json')) {
        $file = Join-Path $runRoot $name
        if (Test-Path -LiteralPath $file -PathType Leaf) {
            Assert-SE2NoReparseAncestor -Path $file
            $details[$name] = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
        }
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
    throw "Batch $batchId is not fully passing; completed evidence was preserved. Do not repeat failed cases without cloud review."
}
