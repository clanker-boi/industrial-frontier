<#
Build the PLAYER plugin (Configuration=Player: no test seams, no fixture write path (only the R01 station trade, scoped to bound ports), no
InternalsVisibleTo) against a local retail game. Compilation checks public API signatures,
not runtime behavior. Never stage into the game installation. The Dev flavor is built by
Build-SE2Ledger.ps1 (with the driver) and Test-SE2Lifecycle.ps1 (with the playtest plugin).
#>
param(
    [string]$Game2Dir = $env:SE2_GAME2_DIR,
    [string]$SteamDir,
    [string]$StageDir,
    [string]$ToolkitDir,
    [string]$IlspyPath,
    [string]$DotNet = 'dotnet',
    [switch]$IndexApi,
    [switch]$Launch
)
. (Join-Path $PSScriptRoot 'SE2.Common.ps1')
$repo = Split-Path $PSScriptRoot -Parent
if ($Launch -and $env:OS -ne 'Windows_NT') { throw 'Retail SE2 launch requires Windows.' }
if ($Launch -and (Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue)) {
    throw 'Close Space Engineers 2 normally before launching another instance.'
}
if ($Launch) { $steamExecutable = Get-SE2SteamExecutable -SteamDir $SteamDir }
$installation = Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir
$Game2Dir = $installation.Game2Dir
if (-not $StageDir) { $StageDir = Join-Path $repo ('artifacts/se2/' + [Guid]::NewGuid().ToString('N')) }
$stage = Get-SE2StagePath -StageDir $StageDir -GameRoot $installation.GameRoot
$manifest = Get-SE2BuildInfo -Installation $installation
if (Get-Command git -ErrorAction SilentlyContinue) {
    $manifest['sourceRevision'] = (& git -C $repo rev-parse HEAD)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot record source revision.' }
    $manifest['sourceDirty'] = [bool]@(& git -C $repo status --porcelain)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot record source status.' }
}
if ($manifest.runtime.tfm -ne 'net9.0') {
    throw 'Installed runtime differs from plugin target net9.0. Inspect the runtime and API before changing the project.'
}
if ($IndexApi) {
    if ($ToolkitDir) {
        $api = Join-Path $ToolkitDir 'prototype-engineers/scripts/api-search.ps1'
        if (-not (Test-Path -LiteralPath $api -PathType Leaf)) { throw 'Toolkit API script missing.' }
        # Toolkit scripts use exit. A child shell prevents terminating this build.
        $shell = (Get-Process -Id $PID).Path
        & $shell -NoProfile -ExecutionPolicy Bypass -File $api -Game2Dir $Game2Dir -Type 'IPlugin$|PluginHost$|GameCoreScene$|WorldSessionComponent$'
        if ($LASTEXITCODE -ne 0) { throw 'Toolkit API indexing failed.' }
    } else {
        & (Join-Path $PSScriptRoot 'Inspect-SE2Api.ps1') -Game2Dir $Game2Dir -IlspyPath $IlspyPath
    }
}
$build = Join-Path $stage 'build'
$deploy = Join-Path $stage 'deploy'
New-Item -ItemType Directory -Path $stage | Out-Null
$infoPath = Join-Path $stage 'build-info.json'
$manifest | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $infoPath -Encoding utf8
$project = Join-Path $repo 'src/IndustrialFrontier.SE2.Plugin/IndustrialFrontier.SE2.Plugin.csproj'
Push-Location $repo
try {
    & $DotNet build $project -c Player "-p:Game2Dir=$Game2Dir" "-p:IFSteamBuild=$($installation.SteamBuildId)" -o $build --no-incremental
    if ($LASTEXITCODE -ne 0) { throw 'Retail compilation failed. Inspect installed signatures and record compiler errors in issue #1.' }
    $manifest['retailCompile'] = 'passed'
    $manifest['configuration'] = 'Player'
    $manifest['sdk'] = (& $DotNet --version)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot record build SDK.' }
} catch {
    $manifest['retailCompile'] = 'failed'
    $manifest | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $infoPath -Encoding utf8
    throw
} finally { Pop-Location }
New-Item -ItemType Directory -Path $deploy | Out-Null
# Explicit allowlist; no game DLLs, test doubles, PDBs, or third-party binaries.
$files = @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll')
foreach ($name in $files) {
    Copy-Item -LiteralPath (Join-Path $build $name) -Destination $deploy
}
$manifest['files'] = @($files | ForEach-Object {
    [ordered]@{ name = $_; sha256 = (Get-FileHash -LiteralPath (Join-Path $deploy $_) -Algorithm SHA256).Hash }
})
$manifest | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $infoPath -Encoding utf8
$plugin = Join-Path $deploy 'IndustrialFrontier.SE2.Plugin.dll'
Write-Host "Steam build: $($installation.SteamBuildId); runtime: $($manifest.runtime.tfm)"
Write-Host "Build report: $infoPath"
Write-Host "Staged plugin: $plugin"
Write-Host ('Launch argument (quote the entire argument): "-plugins:' + $plugin + '"')
if ($Launch) {
    # Starting the game EXE directly can make Steam relaunch it without arguments.
    Start-Process -FilePath $steamExecutable -WindowStyle Hidden -ArgumentList ('-applaunch 1133870 "-plugins:' + $plugin + '"')
}
