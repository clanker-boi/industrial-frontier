# Synthetic project-DLL fixtures only; never build, load a DLL or launch SE2.
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '../../scripts/SE2.Common.ps1')
. (Join-Path $PSScriptRoot '../../scripts/SE2.SaveGuard.ps1')
. (Join-Path $PSScriptRoot '../../scripts/SE2.PreparedBuild.ps1')
. (Join-Path $PSScriptRoot '../../scripts/SE2.MarkerSmoke.ps1')
function Check-Prepared([bool]$condition,[string]$why) { if (-not $condition) { throw $why } }
function Refuses-Prepared([scriptblock]$action) {
    $caught=$false; try { $null=& $action } catch { $caught=$true }
    Check-Prepared $caught 'Unsafe prepared build was accepted.'
}
$base=Join-Path ([IO.Path]::GetTempPath()) ('if-prepared-' + [guid]::NewGuid().ToString('N'))
$revision='a'*40
$names=@('IndustrialFrontier.Core.dll','IndustrialFrontier.SE2.Plugin.dll','IndustrialFrontier.SE2.Playtest.dll')
function New-PreparedFixture {
    $id=[guid]::NewGuid().ToString('N')
    $root=Join-Path $base ('artifacts/se2-playtests/'+$id)
    $deploy=Join-Path $root 'deploy'
    New-Item -ItemType Directory -Path $deploy -Force | Out-Null
    $id | Set-Content -LiteralPath (Join-Path $root 'disposable.marker') -Encoding ascii
    foreach($name in $names) { ('synthetic '+$name) | Set-Content -LiteralPath (Join-Path $deploy $name) -Encoding ascii }
    $info=[pscustomobject]@{
        capturedUtc='old'; sourceRevision=$revision; sourceDirty=$false; retailCompile='passed'
        appId='1133870'; steamBuildId='test'; runtime=[ordered]@{tfm='net9.0'; frameworks=@('test')}
        assemblies=@([pscustomobject]@{file='Game2.Simulation.dll';sha256=('A'*64)})
        files=@($names | ForEach-Object { [pscustomobject]@{name=$_;sha256=(Get-FileHash -LiteralPath (Join-Path $deploy $_) -Algorithm SHA256).Hash} })
    }
    $fixture=[pscustomobject]@{Id=$id;Root=$root;Deploy=$deploy;Info=$info}
    Write-PreparedFixture $fixture
    return $fixture
}
function Write-PreparedFixture($fixture) {
    $fixture.Info | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $fixture.Root 'build-info.json') -Encoding utf8
}
function Read-PreparedFixture($fixture) { Read-SE2PreparedBuild $base $fixture.Id $revision $fixture.Info }
try {
    $f=New-PreparedFixture
    $source=Read-PreparedFixture $f
    $destination=Join-Path $base 'copy'; New-Item -ItemType Directory -Path $destination | Out-Null
    Copy-SE2PreparedBuild $source $destination
    Check-Prepared (@(Get-ChildItem -LiteralPath $destination -File).Count -eq 3) 'Wrong project DLL count.'
    foreach($entry in $source.Files) { Check-Prepared ((Get-FileHash -LiteralPath (Join-Path $destination $entry.name)).Hash -ceq $entry.sha256) 'Prepared bytes changed.' }
    Refuses-Prepared { Copy-SE2PreparedBuild $source $destination }
    $current=$f.Info | ConvertTo-Json -Depth 12 | ConvertFrom-Json
    $current.capturedUtc='later'
    $null=Read-SE2PreparedBuild $base $f.Id $revision $current
    $current.runtime.tfm='different'; Refuses-Prepared { Read-SE2PreparedBuild $base $f.Id $revision $current }
    $current=$f.Info | ConvertTo-Json -Depth 12 | ConvertFrom-Json
    $current.assemblies[0].sha256='B'*64; Refuses-Prepared { Read-SE2PreparedBuild $base $f.Id $revision $current }
    Refuses-Prepared { Read-SE2PreparedBuild $base $f.Id ('b'*40) $f.Info }
    Write-Host 'PASS: exact-source/game/runtime reuse; three allowlisted project DLLs; timestamp does not invalidate reuse.'
    foreach($mutation in @(
        {param($f) $f.Info.sourceDirty=$true},
        {param($f) $f.Info.sourceDirty='false'},
        {param($f) $f.Info.retailCompile='not-run'},
        {param($f) $f.Info.files=@($f.Info.files[0],$f.Info.files[0],$f.Info.files[2])},
        {param($f) $f.Info.files[0].sha256='C'*64}
    )) { $f=New-PreparedFixture; & $mutation $f; Write-PreparedFixture $f; Refuses-Prepared { Read-PreparedFixture $f } }
    $f=New-PreparedFixture; 'changed' | Add-Content -LiteralPath (Join-Path $f.Deploy $names[0]); Refuses-Prepared { Read-PreparedFixture $f }
    $f=New-PreparedFixture; 'unexpected' | Set-Content -LiteralPath (Join-Path $f.Deploy 'Game2.Simulation.dll'); Refuses-Prepared { Read-PreparedFixture $f }
    $f=New-PreparedFixture; Remove-Item -LiteralPath (Join-Path $f.Deploy $names[1]); Refuses-Prepared { Read-PreparedFixture $f }
    $f=New-PreparedFixture; $source=Read-PreparedFixture $f
    'later change' | Add-Content -LiteralPath (Join-Path $f.Deploy $names[0])
    $destination=Join-Path $base 'late-copy'; New-Item -ItemType Directory -Path $destination | Out-Null
    Refuses-Prepared { Copy-SE2PreparedBuild $source $destination }
    Write-Host 'PASS: dirty/false-string/missing/duplicate/extra/changed build evidence and changed bytes refused.'
    $f=New-PreparedFixture
    $outside=Join-Path $base 'outside'; New-Item -ItemType Directory -Path $outside | Out-Null
    $held=Join-Path $f.Root 'held'
    # A scanner holding a just-written file refuses the directory rename for a moment.
    Invoke-SE2SharingRetry { [IO.Directory]::Move($f.Deploy, $held) }
    if($env:OS -eq 'Windows_NT') { New-Item -ItemType Junction -Path $f.Deploy -Target $outside | Out-Null }
    else { New-Item -ItemType SymbolicLink -Path $f.Deploy -Target $outside | Out-Null }
    try { Refuses-Prepared { Read-PreparedFixture $f } } finally { [IO.Directory]::Delete($f.Deploy) }
    $launcher=Get-Content -LiteralPath (Join-Path $PSScriptRoot '../../scripts/Test-SE2Lifecycle.ps1') -Raw
    foreach($name in @('Read-SE2PreparedBuild','Copy-SE2PreparedBuild','preparedBuildRun')) {
        Check-Prepared ($launcher.Contains($name)) 'Prepared-build guard is not wired to the real launcher.'
    }
    Check-Prepared ((Get-SE2AssemblyNames) -contains 'VRage.Multiplayer') 'A retail Playtest reference is missing from fingerprints.'
    # Regression: Get-SE2BuildInfo returns ordered dictionaries, Get-SE2Environment/JSON returns
    # objects. The identity must not depend on that representation or on assembly order.
    $live=[ordered]@{ appId='1133870'; steamBuildId='test'; runtime=[ordered]@{tfm='net9.0'}
        assemblies=@(([ordered]@{file='VRage.Library.dll';sha256=('B'*64)}), ([ordered]@{file='Game2.Client.dll';sha256=('C'*64)}))
    }
    $roundTrip=$live | ConvertTo-Json -Depth 8 | ConvertFrom-Json
    Check-Prepared ((Get-SE2PreparedIdentity $live) -ceq (Get-SE2PreparedIdentity $roundTrip)) 'Dictionary and JSON build identities differ.'
    Check-Prepared ((Get-SE2PreparedIdentity $live).IndexOf('Game2.Client.dll') -lt (Get-SE2PreparedIdentity $live).IndexOf('VRage.Library.dll')) 'Dictionary assemblies were not sorted.'
    $identity = Get-SE2PreparedIdentity $live
    $sessionRoot = Join-Path $base 'session-marker'
    $sessionDeploy = Join-Path $sessionRoot 'deploy'
    $sessionStage = Join-Path $base 'session-marker-stage'
    New-Item -ItemType Directory -Path $sessionDeploy, $sessionStage | Out-Null
    $sessionDll = Join-Path $sessionDeploy 'IndustrialFrontier.SE2.SessionMarker.dll'
    Set-Content -LiteralPath $sessionDll -Value 'synthetic session marker'
    $sessionManifest = Join-Path $sessionRoot 'marker-build-info.json'
    function Write-SessionManifest($kind = 'compile-only-private-session-marker', $package = $null, $files = $null) {
        if ($null -eq $files) { $files = @(@{ name='IndustrialFrontier.SE2.SessionMarker.dll'; sha256=(Get-FileHash -LiteralPath $sessionDll).Hash }) }
        @{ schema=1; kind=$kind; sourceRevision=$revision; sourceDirty=$false; noLaunch=$true; package=$package
            game=$roundTrip; files=@($files) } | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $sessionManifest
    }
    Write-SessionManifest
    Refuses-Prepared { Copy-SE2SessionMarkerSmokeBuild $sessionManifest ('b'*40) $identity $sessionStage }
    Refuses-Prepared { Copy-SE2SessionMarkerSmokeBuild $sessionManifest $revision 'wrong-game' $sessionStage }
    $sessionNames = @(Copy-SE2SessionMarkerSmokeBuild $sessionManifest $revision $identity $sessionStage)
    Check-Prepared ($sessionNames.Count -eq 1 -and $sessionNames[0] -ceq 'IndustrialFrontier.SE2.SessionMarker.dll') 'Session marker stage must contain exactly the one verified DLL.'
    Check-Prepared ((Get-FileHash -LiteralPath (Join-Path $sessionStage $sessionNames[0])).Hash -ceq (Get-FileHash -LiteralPath $sessionDll).Hash) 'Session marker staged bytes differ.'
    Remove-Item -LiteralPath (Join-Path $sessionStage $sessionNames[0])
    Write-SessionManifest -kind 'compile-only-private-marker'
    Refuses-Prepared { Copy-SE2SessionMarkerSmokeBuild $sessionManifest $revision $identity $sessionStage }
    Write-SessionManifest -package 'Lib.Harmony/2.4.3'
    Refuses-Prepared { Copy-SE2SessionMarkerSmokeBuild $sessionManifest $revision $identity $sessionStage }
    Write-SessionManifest -files @(@{ name='IndustrialFrontier.SE2.SessionMarker.dll'; sha256=('A'*12) })
    Refuses-Prepared { Copy-SE2SessionMarkerSmokeBuild $sessionManifest $revision $identity $sessionStage }
    Write-SessionManifest
    Set-Content -LiteralPath (Join-Path $sessionDeploy '0Harmony.dll') -Value 'extra'
    Refuses-Prepared { Copy-SE2SessionMarkerSmokeBuild $sessionManifest $revision $identity $sessionStage }
    Remove-Item -LiteralPath (Join-Path $sessionDeploy '0Harmony.dll')
    Add-Content -LiteralPath $sessionDll -Value 'changed'
    Refuses-Prepared { Copy-SE2SessionMarkerSmokeBuild $sessionManifest $revision $identity $sessionStage }
    Write-Host 'PASS: session marker manifest pins kind, source, game identity, no package and the one full DLL hash.'
    $windowSource=Get-Content -LiteralPath (Join-Path $PSScriptRoot '../../scripts/Test-DeviceWindow.ps1') -Raw
    Check-Prepared (-not ($windowSource -match 'File\]::Replace\([^)]*\$null\)')) 'File.Replace receives $null, which PowerShell converts to an empty path.'
    Check-Prepared ($windowSource.Contains('Publish-SE2File $temporary $reportPath')) 'Checkpoint publication bypasses the bounded retry.'
    $replaceProbe=Join-Path $base 'replace-probe'
    New-Item -ItemType Directory -Path $replaceProbe -Force | Out-Null
    $target=Join-Path $replaceProbe 'target.json'; $next=Join-Path $replaceProbe 'next.tmp'
    'old' | Set-Content -LiteralPath $next
    Publish-SE2File $next $target
    'new' | Set-Content -LiteralPath $next
    Publish-SE2File $next $target
    Check-Prepared ((Get-Content -LiteralPath $target -Raw).Trim() -ceq 'new' -and -not (Test-Path -LiteralPath $next)) 'Checkpoint replace pattern failed.'
    if($env:OS -eq 'Windows_NT') {
        # Held briefly: the holder lets go during the first wait.
        'brief' | Set-Content -LiteralPath $next
        $state=@{ Waits=0; Holder=[IO.File]::Open($target,'Open','Read','Read') }
        try { Publish-SE2File $next $target -Wait { param($ms) $state.Waits++; $state.Holder.Dispose(); Start-Sleep -Milliseconds $ms } }
        finally { $state.Holder.Dispose() }
        Check-Prepared ($state.Waits -ge 1 -and (Get-Content -LiteralPath $target -Raw).Trim() -ceq 'brief') 'A briefly held destination was not replaced.'
        # Held past the limit: a clear failure, with both files untouched.
        'late' | Set-Content -LiteralPath $next
        $state=@{ Waits=0 }; $failure=$null
        $holder=[IO.File]::Open($target,'Open','Read','Read')
        try { Publish-SE2File $next $target -Wait { param($ms) $state.Waits++ } } catch { $failure=$_ } finally { $holder.Dispose() }
        Check-Prepared ($null -ne $failure -and $state.Waits -eq 6) 'A held destination must fail after the retry budget.'
        Check-Prepared ((Get-Content -LiteralPath $target -Raw).Trim() -ceq 'brief' -and (Get-Content -LiteralPath $next -Raw).Trim() -ceq 'late') 'A refused replace changed a file.'
    }
    Write-Host 'PASS: linked deployment rejected; actual launcher reuse and complete reference fingerprint wired.'
} finally { if(Test-Path -LiteralPath $base) { Remove-Item -LiteralPath $base -Recurse -Force } }
