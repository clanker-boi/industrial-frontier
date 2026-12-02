# Disposable save evidence/copy policy. No game launch or assembly execution.
# Requires SE2.Common.ps1. Hashes detect accidental changes, not a hostile local account.
Set-StrictMode -Version Latest

function Assert-SE2SaveCondition([bool]$Condition, [string]$Reason) {
    if (-not $Condition) { throw ('Disposable save refused: ' + $Reason) }
}
function Read-SE2GuardJson([string]$Path) {
    Assert-SE2NoReparseAncestor -Path $Path
    Assert-SE2SaveCondition (Test-Path -LiteralPath $Path -PathType Leaf) 'missing evidence file'
    Assert-SE2SaveCondition ((Get-Item -LiteralPath $Path).Length -le 16777216) 'oversized evidence file'
    return (Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -ErrorAction Stop)
}
function Test-SE2True($Value) { return ($Value -is [bool] -and $Value) }
function Test-SE2False($Value) { return ($Value -is [bool] -and -not $Value) }
function Test-SE2Zero($Value) {
    return (($Value -is [int] -or $Value -is [long]) -and $Value -eq 0)
}
function Get-SE2SaveManifest([string]$Directory) {
    $root = [IO.Path]::GetFullPath($Directory).TrimEnd([char[]]@('\','/'))
    Assert-SE2NoReparseAncestor -Path $root
    Assert-SE2SaveCondition (Test-Path -LiteralPath $root -PathType Container) 'save directory missing'
    $pending = New-Object 'Collections.Generic.Queue[string]'
    $pending.Enqueue($root)
    $files = New-Object 'Collections.Generic.List[object]'
    [long]$bytes = 0; $entries = 0
    while ($pending.Count) {
        $directory = $pending.Dequeue()
        Assert-SE2NoReparseAncestor -Path $directory
        foreach ($item in Get-ChildItem -LiteralPath $directory -Force) {
            $entries++
            Assert-SE2SaveCondition ($entries -le 8192) 'save tree entry limit'
            Assert-SE2SaveCondition (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) 'save tree contains a link'
            Assert-SE2NoReparseAncestor -Path $item.FullName
            if ($item.PSIsContainer) { $pending.Enqueue($item.FullName); continue }
            $bytes += $item.Length
            Assert-SE2SaveCondition ($files.Count -lt 4096 -and $bytes -le 4294967296) 'save byte/file limit'
            $relative = $item.FullName.Substring($root.Length + 1).Replace('\','/')
            Assert-SE2SaveCondition ($relative -notmatch '(^|/)\.\.(/|$)' -and -not [IO.Path]::IsPathRooted($relative)) 'invalid relative path'
            $files.Add([pscustomobject]@{ path=$relative; length=[long]$item.Length; sha256=(Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash })
        }
    }
    Assert-SE2SaveCondition ($files.Count -gt 0) 'empty save container'
    return ,@($files.ToArray() | Sort-Object path)
}
function Get-SE2SaveManifestText($Manifest) { return (ConvertTo-Json -InputObject @($Manifest) -Depth 6 -Compress) }

function Assert-SE2SaveEvidence {
    param([string]$RunRoot, [string]$RunId, [string]$ExpectedRevision)
    Assert-SE2SaveCondition ($RunId -cmatch '^[0-9a-f]{32}$' -and $ExpectedRevision -cmatch '^[0-9a-f]{40}$') 'invalid identity'
    Assert-SE2NoReparseAncestor -Path $RunRoot
    $marker = Join-Path $RunRoot 'disposable.marker'
    Assert-SE2NoReparseAncestor -Path $marker
    Assert-SE2SaveCondition ((Get-Content -LiteralPath $marker -Raw).Trim() -ceq $RunId) 'run marker mismatch'
    $build = Read-SE2GuardJson (Join-Path $RunRoot 'build-info.json')
    $driver = Read-SE2GuardJson (Join-Path $RunRoot 'driver-result.json')
    $controller = Read-SE2GuardJson (Join-Path $RunRoot 'controller-result.json')
    $cycle = Read-SE2GuardJson (Join-Path $RunRoot 'cycle-summary.json')
    Assert-SE2SaveCondition ($build.sourceRevision -ceq $ExpectedRevision -and (Test-SE2False $build.sourceDirty) -and $build.retailCompile -ceq 'passed') 'build provenance'
    Assert-SE2SaveCondition ($driver.schemaVersion -eq 1 -and $driver.runId -ceq $RunId -and $driver.flow -ceq 'Save' -and
        (Test-SE2True $driver.completed) -and (Test-SE2True $driver.disposed) -and -not $driver.failureType -and
        (Test-SE2True $driver.persisted) -and $driver.saveName -ceq ('IF-R00-' + $RunId)) 'driver acceptance'
    Assert-SE2SaveCondition ($controller.runId -ceq $RunId -and $controller.mode -ceq 'Cycle' -and
        (Test-SE2True $controller.finished) -and (Test-SE2False $controller.timedOut) -and (Test-SE2Zero $controller.exitCode)) 'controller acceptance'
    foreach ($name in @('foreignProcessCount','crashReporterCount','stoppedProcessCount','protectedProcessCount')) {
        Assert-SE2SaveCondition (Test-SE2Zero $controller.$name) 'process isolation or cleanup'
    }
    Assert-SE2SaveCondition ($cycle.mode -ceq 'Cycle' -and $cycle.flow -ceq 'Save' -and
        (Test-SE2Zero $cycle.exitCode) -and (Test-SE2True $cycle.cleanEngineShutdown) -and
        (Test-SE2Zero $cycle.loggedWarningsOrErrors) -and (Test-SE2True $cycle.driverPersisted) -and
        $cycle.saveResult -ceq 'Success' -and (Test-SE2True $cycle.saveContainerOnDisk) -and
        $cycle.saveFinishedLogLines -eq 1 -and $cycle.driverInspections -eq 3 -and
        $cycle.driverInspectionsOnServerSceneThread -eq 3) 'cycle/save acceptance'
    Assert-SE2SaveCondition ($driver.save.result -ceq 'Success' -and -not $driver.save.failure -and
        (Test-SE2True $driver.save.exists) -and (Test-SE2True $driver.save.onServerSceneThread)) 'native save result'
    foreach ($name in @('firstLoadVsAfterSave','firstLoadVsLoadedSave','afterSaveVsLoadedSave')) {
        Assert-SE2SaveCondition (Test-SE2True $driver.comparisons.$name.persisted) 'incomplete save comparison'
    }
    Assert-SE2SaveCondition (@($driver.inspections).Count -eq 3) 'inspection count'
    foreach ($inspection in @($driver.inspections)) {
        Assert-SE2SaveCondition ($null -ne $inspection -and -not $inspection.failure -and
            (Test-SE2True $inspection.onServerSceneThread) -and $null -ne $inspection.selected) 'inspection missing or refused'
        $selected = $inspection.selected
        Assert-SE2SaveCondition ($selected.gridWorldPosition -cmatch '^-?[0-9]+\.[0-9]{3},-?[0-9]+\.[0-9]{3},-?[0-9]+\.[0-9]{3}$' -and
            -not [string]::IsNullOrWhiteSpace($selected.blockOrientation) -and $selected.gridKey -notmatch 'unplaced') 'unknown positional evidence'
    }
    return [pscustomobject]@{ Build=$build; Driver=$driver }
}

function Write-SE2SaveAcceptance {
    param([string]$RunRoot, [string]$RunId, [string]$ExpectedRevision)
    # Call ONLY after the launcher's complete acceptance predicate has passed.
    $evidence = Assert-SE2SaveEvidence $RunRoot $RunId $ExpectedRevision
    $files = Get-SE2SaveManifest (Join-Path $RunRoot ('appdata/AppData/SaveGames/IF-R00-' + $RunId))
    $hashes = foreach ($name in @('build-info.json','driver-result.json','controller-result.json','cycle-summary.json','lifecycle-summary.json')) {
        $path = Join-Path $RunRoot $name
        Assert-SE2NoReparseAncestor -Path $path
        [pscustomobject]@{ name=$name; sha256=(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
    }
    $acceptance = [ordered]@{ schemaVersion=1; runId=$RunId; sourceRevision=$ExpectedRevision
        evidence=@($hashes); files=@($files) }
    $path = Join-Path $RunRoot 'accepted-save.json'
    Assert-SE2NoReparseAncestor -Path $path
    $stream = [IO.File]::Open($path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes(($acceptance | ConvertTo-Json -Depth 10))
        $stream.Write($bytes,0,$bytes.Length); $stream.Flush($true)
    } finally { $stream.Dispose() }
}

function Read-SE2AcceptedSave {
    param([string]$RunRoot, [string]$RunId, [string]$ExpectedRevision, $CurrentBuild)
    $evidence = Assert-SE2SaveEvidence $RunRoot $RunId $ExpectedRevision
    $acceptance = Read-SE2GuardJson (Join-Path $RunRoot 'accepted-save.json')
    Assert-SE2SaveCondition ($acceptance.schemaVersion -eq 1 -and $acceptance.runId -ceq $RunId -and
        $acceptance.sourceRevision -ceq $ExpectedRevision) 'acceptance identity'
    $names = @('build-info.json','driver-result.json','controller-result.json','cycle-summary.json','lifecycle-summary.json')
    Assert-SE2SaveCondition (@($acceptance.evidence).Count -eq $names.Count) 'evidence manifest count'
    foreach ($name in $names) {
        $matches = @($acceptance.evidence | Where-Object { $_.name -ceq $name })
        $path = Join-Path $RunRoot $name
        Assert-SE2NoReparseAncestor -Path $path
        Assert-SE2SaveCondition ($matches.Count -eq 1 -and $matches[0].sha256 -ceq (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash) 'changed evidence'
    }
    Assert-SE2SaveCondition ($evidence.Build.appId -ceq $CurrentBuild.appId -and
        $evidence.Build.steamBuildId -ceq $CurrentBuild.steamBuildId) 'game build changed'
    $old = @($evidence.Build.assemblies | Sort-Object -Property @{ Expression = { [string]$_.file } } | ForEach-Object { $_.file + ':' + $_.sha256 })
    $now = @($CurrentBuild.assemblies | Sort-Object -Property @{ Expression = { [string]$_.file } } | ForEach-Object { $_.file + ':' + $_.sha256 })
    Assert-SE2SaveCondition ($old.Count -gt 0 -and ($old -join '|') -ceq ($now -join '|')) 'game assemblies changed'
    $directory = Join-Path $RunRoot ('appdata/AppData/SaveGames/IF-R00-' + $RunId)
    $manifest = Get-SE2SaveManifest $directory
    Assert-SE2SaveCondition ((Get-SE2SaveManifestText $manifest) -ceq (Get-SE2SaveManifestText $acceptance.files)) 'save bytes changed'
    return [pscustomobject]@{ Directory=$directory; Manifest=$manifest; SaveName=$evidence.Driver.saveName; Baseline=$evidence.Driver.inspections[1].selected }
}

function Copy-SE2AcceptedSave {
    param($Source, [string]$Destination)
    Assert-SE2NoReparseAncestor -Path $Destination
    Assert-SE2SaveCondition (-not (Test-Path -LiteralPath $Destination)) 'copy destination must be new'
    Assert-SE2SaveCondition ((Get-SE2SaveManifestText (Get-SE2SaveManifest $Source.Directory)) -ceq
        (Get-SE2SaveManifestText $Source.Manifest)) 'source changed before copy'
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    # Never recursively copy an unvalidated tree. Verify each concrete file, then both trees.
    foreach ($entry in $Source.Manifest) {
        $input = Join-Path $Source.Directory $entry.path
        $output = Join-Path $Destination $entry.path
        Assert-SE2NoReparseAncestor -Path $input
        Assert-SE2NoReparseAncestor -Path $output
        New-Item -ItemType Directory -Path (Split-Path $output -Parent) -Force | Out-Null
        Copy-Item -LiteralPath $input -Destination $output -ErrorAction Stop
        Assert-SE2SaveCondition ((Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash -ceq $entry.sha256) 'copy hash mismatch'
    }
    foreach ($path in @($Source.Directory, $Destination)) {
        Assert-SE2SaveCondition ((Get-SE2SaveManifestText (Get-SE2SaveManifest $path)) -ceq
            (Get-SE2SaveManifestText $Source.Manifest)) 'copy tree mismatch'
    }
}
