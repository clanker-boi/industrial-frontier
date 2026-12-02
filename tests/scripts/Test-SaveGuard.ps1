# Synthetic evidence and file fixtures. Never loads game assemblies or starts the game.
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '../../scripts/SE2.Common.ps1')
. (Join-Path $PSScriptRoot '../../scripts/SE2.SaveGuard.ps1')
function Check([bool]$condition,[string]$why) { if (-not $condition) { throw $why } }
function Refuses([scriptblock]$action) { $caught=$false; try { $null=& $action } catch { $caught=$true }; Check $caught 'Invalid evidence/copy was accepted.' }
$base=Join-Path ([IO.Path]::GetTempPath()) ('if-save-guard-' + [guid]::NewGuid().ToString('N'))
$revision='a'*40
function New-Fixture {
    $id=[guid]::NewGuid().ToString('N'); $root=Join-Path $base $id
    $save=Join-Path $root ('appdata/AppData/SaveGames/IF-R00-' + $id)
    New-Item -ItemType Directory -Path (Join-Path $save 'nested') -Force | Out-Null
    'fake save bytes' | Set-Content -LiteralPath (Join-Path $save 'nested/data.bin') -Encoding ascii
    $id | Set-Content -LiteralPath (Join-Path $root 'disposable.marker') -Encoding ascii
    $build=[pscustomobject]@{ sourceRevision=$revision; sourceDirty=$false; retailCompile='passed'; appId='test'; steamBuildId='123'; assemblies=@([pscustomobject]@{ file='Fake.dll'; sha256='ABC' }) }
    $candidate=[pscustomobject]@{ key='grid[1@1,2,3]/0,0,0/test/0'; gridKey='grid[1@1,2,3]'; gridWorldPosition='1.000,2.000,3.000'; blockOrientation='Forward:Up' }
    $inspection=[pscustomobject]@{ failure=$null; onServerSceneThread=$true; selected=$candidate }
    $driver=[pscustomobject]@{ schemaVersion=1; runId=$id; flow='Save'; completed=$true; disposed=$true; failureType=$null; persisted=$true
        saveName=('IF-R00-'+$id); save=[pscustomobject]@{ result='Success'; failure=$null; exists=$true; onServerSceneThread=$true }
        inspections=@($inspection,$inspection,$inspection)
        comparisons=[pscustomobject]@{ firstLoadVsAfterSave=[pscustomobject]@{ persisted=$true }; firstLoadVsLoadedSave=[pscustomobject]@{ persisted=$true }; afterSaveVsLoadedSave=[pscustomobject]@{ persisted=$true } } }
    $controller=[pscustomobject]@{ runId=$id; mode='Cycle'; finished=$true; timedOut=$false; exitCode=0; foreignProcessCount=0; crashReporterCount=0; stoppedProcessCount=0; protectedProcessCount=0 }
    $cycle=[pscustomobject]@{ mode='Cycle'; flow='Save'; exitCode=0; cleanEngineShutdown=$true; loggedWarningsOrErrors=0; driverPersisted=$true; saveResult='Success'; saveContainerOnDisk=$true; saveFinishedLogLines=1; driverInspections=3; driverInspectionsOnServerSceneThread=3 }
    $fixture=[pscustomobject]@{ Id=$id; Root=$root; Save=$save; Build=$build; Driver=$driver; Controller=$controller; Cycle=$cycle }
    Write-Fixture $fixture
    '{}' | Set-Content -LiteralPath (Join-Path $root 'lifecycle-summary.json') -Encoding utf8
    return $fixture
}
function Write-Fixture($f) {
    foreach ($pair in @(@('build-info.json',$f.Build),@('driver-result.json',$f.Driver),@('controller-result.json',$f.Controller),@('cycle-summary.json',$f.Cycle))) {
        $pair[1] | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $f.Root $pair[0]) -Encoding utf8
    }
}
function Accept($f) { Write-SE2SaveAcceptance $f.Root $f.Id $revision }
function Read-Accepted($f) { Read-SE2AcceptedSave $f.Root $f.Id $revision $f.Build }
try {
    $f=New-Fixture; Refuses { Read-Accepted $f }; Accept $f
    $source=Read-Accepted $f; $copy=Join-Path $base 'copy'
    Copy-SE2AcceptedSave $source $copy
    Check ((Get-SE2SaveManifestText (Get-SE2SaveManifest $copy)) -ceq (Get-SE2SaveManifestText $source.Manifest)) 'Copied save differs.'
    Refuses { Copy-SE2AcceptedSave $source $copy }
    Write-Host 'PASS: only accepted evidence is reusable; hashed nested copy and new-only destination.'
    $mutations=@(
        {param($f) $f.Build.sourceDirty=$true},
        {param($f) $f.Driver.disposed=$false},
        {param($f) $f.Driver.completed='true'},
        {param($f) $f.Controller.finished=$false},
        {param($f) $f.Controller.timedOut=$true},
        {param($f) $f.Controller.exitCode=1},
        {param($f) $f.Controller.foreignProcessCount=1},
        {param($f) $f.Controller.crashReporterCount=1},
        {param($f) $f.Controller.stoppedProcessCount=1},
        {param($f) $f.Controller.protectedProcessCount=1},
        {param($f) $f.Cycle.cleanEngineShutdown=$false},
        {param($f) $f.Cycle.loggedWarningsOrErrors=1},
        {param($f) $f.Cycle.saveFinishedLogLines=0},
        {param($f) $f.Driver.comparisons.firstLoadVsLoadedSave.persisted=$false},
        {param($f) $f.Driver.inspections[1].selected.gridWorldPosition='unplaced'}
    )
    foreach ($change in $mutations) { $f=New-Fixture; & $change $f; Write-Fixture $f; Refuses { Accept $f } }
    Write-Host 'PASS: 15 missing/contradictory/unsafe acceptance cases rejected before a seal.'
    $f=New-Fixture; Accept $f
    'changed save' | Add-Content -LiteralPath (Join-Path $f.Save 'nested/data.bin')
    Refuses { Read-Accepted $f }
    $f=New-Fixture; Accept $f
    ' ' | Add-Content -LiteralPath (Join-Path $f.Root 'lifecycle-summary.json')
    Refuses { Read-Accepted $f }
    $f=New-Fixture; Accept $f
    $other=$f.Build | ConvertTo-Json -Depth 8 | ConvertFrom-Json; $other.assemblies[0].sha256='CHANGED'
    Refuses { Read-SE2AcceptedSave $f.Root $f.Id $revision $other }
    Refuses { Read-SE2AcceptedSave $f.Root $f.Id ('b'*40) $f.Build }
    Write-Host 'PASS: changed source, game, evidence or save bytes cannot be reused.'
    $f=New-Fixture
    $outside=Join-Path $base 'outside'; New-Item -ItemType Directory -Path $outside -Force | Out-Null
    'private' | Set-Content -LiteralPath (Join-Path $outside 'outside.txt')
    $link=Join-Path $f.Save 'link'
    if ($env:OS -eq 'Windows_NT') { New-Item -ItemType Junction -Path $link -Target $outside | Out-Null }
    else { New-Item -ItemType SymbolicLink -Path $link -Target $outside | Out-Null }
    try { Refuses { Get-SE2SaveManifest $f.Save } }
    finally { [IO.Directory]::Delete($link) }
    Check (Test-Path -LiteralPath (Join-Path $outside 'outside.txt')) 'Link test touched its target.'
    Write-Host 'PASS: nested links/junctions are refused without traversing their contents.'
    $script=Join-Path $PSScriptRoot '../../scripts/Test-SE2Lifecycle.ps1'
    $tokens=$null; $errors=$null
    $null=[Management.Automation.Language.Parser]::ParseFile($script,[ref]$tokens,[ref]$errors)
    Check (@($errors).Count -eq 0) 'Launcher syntax failure.'
    $text=Get-Content -LiteralPath $script -Raw
    foreach ($name in @('Read-SE2AcceptedSave','Copy-SE2AcceptedSave','Write-SE2SaveAcceptance')) { Check ($text.Contains($name)) 'Guard is not wired to launcher.' }
    Check (-not $text.Contains('Copy-Item -LiteralPath $sourceSave')) 'Unchecked recursive source copy remains.'
} finally { if (Test-Path -LiteralPath $base) { Remove-Item -LiteralPath $base -Recurse -Force } }
