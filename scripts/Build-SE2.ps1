<#
Build the read-only R00 prototype against a legitimate local retail Steam installation.
By default only builds and stages our own DLLs. -Launch starts SE2 with the staged plugin.
#>
param(
    [string]$Game2Dir = $env:SE2_GAME2_DIR,
    [string]$StageDir,
    [string]$ToolkitDir = (Join-Path $env:USERPROFILE 'prototype-engineers-skill'),
    [switch]$Launch
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (-not $Game2Dir) {
    $finder = Join-Path $ToolkitDir 'prototype-engineers/scripts/find-game.ps1'
    if (-not (Test-Path $finder)) {
        throw 'Supply -Game2Dir pointing to your installed Game2 directory, or install the official PrototypeEngineers toolkit and specify -ToolkitDir.'
    }
    $line = & powershell -NoProfile -File $finder | Select-Object -First 1
    if ($LASTEXITCODE -ne 0 -or $line -notmatch '^Steam\|') { throw "Steam discovery failed: $line" }
    $Game2Dir = ($line -split '\|')[1]
}
$Game2Dir = (Resolve-Path -LiteralPath $Game2Dir).Path
$exe = Join-Path $Game2Dir 'SpaceEngineers2.exe'
$simulation = Join-Path $Game2Dir 'Game2.Simulation.dll'
if (-not (Test-Path $exe) -or -not (Test-Path $simulation)) { throw 'Expected retail Game2 folder with executable and Game2.Simulation.dll.' }
if ($Launch -and (Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue)) { throw 'Close Space Engineers 2 before launching another instance.' }
$version = (Get-Item $simulation).VersionInfo.FileVersion
Write-Host "Game build: $version"
$stage = if ($StageDir) { [IO.Path]::GetFullPath($StageDir) } else { Join-Path $repo ('artifacts/se2/' + [Guid]::NewGuid().ToString('N')) }
if (Test-Path $stage) { throw 'Stage directory must be new, to prevent stale or unintended artifact contents.' }
$build = Join-Path $stage 'build'
$deploy = Join-Path $stage 'deploy'
$project = Join-Path $repo 'src/IndustrialFrontier.SE2.Plugin/IndustrialFrontier.SE2.Plugin.csproj'
Push-Location $repo
try {
    & dotnet build $project -c Release "-p:Game2Dir=$Game2Dir" -o $build
    if ($LASTEXITCODE -ne 0) { throw 'Plugin compilation failed. Record the game version and compiler errors in issue #1.' }
} finally { Pop-Location }
New-Item -ItemType Directory -Force $deploy | Out-Null
# Explicit allowlist; do not copy game or third-party DLLs.
foreach ($name in @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll')) {
    Copy-Item -LiteralPath (Join-Path $build $name) -Destination $deploy
}
$plugin = Join-Path $deploy 'IndustrialFrontier.SE2.Plugin.dll'
$manifest = [ordered]@{
    gameFileVersion = $version
    gameSimulationSha256 = (Get-FileHash -LiteralPath $simulation -Algorithm SHA256).Hash
    files = @(Get-ChildItem -LiteralPath $deploy -File | Sort-Object Name | ForEach-Object { [ordered]@{ name = $_.Name; sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash } })
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $deploy 'build-info.json') -Encoding utf8
Write-Host "Staged plugin: $plugin"
Write-Host "Log directory: $env:APPDATA\SpaceEngineers2\IndustrialFrontier"
Write-Host "Launch option: -plugins:`"$plugin`""
if ($Launch) {
    Start-Process -FilePath $exe -WorkingDirectory $Game2Dir -ArgumentList "`"-plugins:$plugin`""
}
