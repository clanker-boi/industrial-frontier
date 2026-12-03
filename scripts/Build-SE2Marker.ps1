# Compile-only private marker listener. NEVER launches SE2, installs a game plugin, or
# copies any engine assemblies. Lib.Harmony 2.4.3 is a new pinned TEST-ONLY NuGet
# dependency: do not run on the user's PC until the dependency restore is authorized.
param(
    [string]$Game2Dir = $env:SE2_GAME2_DIR,
    [string]$SteamDir,
    [string]$DotNet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'SE2.Common.ps1')
. (Join-Path $PSScriptRoot 'SE2.PreparedBuild.ps1')
$repo = Split-Path $PSScriptRoot -Parent
function Assert-MarkerPhysicalPath {
    param([string]$Path)
    for ($part = [IO.Path]::GetFullPath($Path); $part; $part = [IO.Path]::GetDirectoryName($part)) {
        if (([IO.File]::Exists($part) -or [IO.Directory]::Exists($part)) -and
            (([IO.File]::GetAttributes($part) -band [IO.FileAttributes]::ReparsePoint) -ne 0)) {
            throw 'Marker stage/cache paths must not follow reparse points.'
        }
        if (-not [IO.Path]::GetDirectoryName($part)) { break }
    }
}
if ($env:OS -ne 'Windows_NT') { throw 'Retail plugin compilation requires Windows.' }
$installation = Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir
$revision = (& git -C $repo rev-parse HEAD)
if ($LASTEXITCODE -ne 0 -or $revision -notmatch '^[0-9a-f]{40}$') { throw 'Source revision unavailable.' }
$dirty = @(& git -C $repo status --porcelain)
if ($LASTEXITCODE -ne 0 -or $dirty.Count -ne 0) { throw 'A clean exact checkout is required for marker compilation.' }
$root = Get-SE2StagePath -StageDir (Join-Path $repo ('artifacts/se2-marker-builds/' + [Guid]::NewGuid().ToString('N'))) -GameRoot $installation.GameRoot
$build = Join-Path $root 'build'
$deploy = Join-Path $root 'deploy'
Assert-MarkerPhysicalPath $build
Assert-MarkerPhysicalPath $deploy
New-Item -ItemType Directory -Path $build, $deploy -Force | Out-Null
$gameIdentity = Get-SE2BuildInfo -Installation $installation
$names = @('IndustrialFrontier.SE2.MarkerPlaytest.dll', 'IndustrialFrontier.SE2.dll',
    'IndustrialFrontier.Core.dll', '0Harmony.dll')
$project = Join-Path $repo 'src/IndustrialFrontier.SE2.MarkerPlaytest/IndustrialFrontier.SE2.MarkerPlaytest.csproj'
# Lock the exact trusted NuGet package BY CONTENT, not merely its version.
# A local/ignored package cache avoids changing the user's global NuGet cache.
$expectedHarmonySha512 = 'L2tOzbr2fiCEkI1vZRDi10zOT7AWCkoOIGqOC/SLsTVwPSYTjgroNge90aiZSaQBfqrc/nvqNX0e9VZpM1adaw=='
$privatePackages = Join-Path $repo '.local/nuget-packages'
Assert-MarkerPhysicalPath $privatePackages
$priorPackages = $env:NUGET_PACKAGES
$env:NUGET_PACKAGES = $privatePackages
Push-Location $repo
try {
    & $DotNet restore $project "-p:Game2Dir=$($installation.Game2Dir)" --packages $privatePackages
    if ($LASTEXITCODE -ne 0) { throw 'Isolated marker NuGet restore failed.' }
    $receipt = Join-Path $privatePackages 'lib.harmony/2.4.3/lib.harmony.2.4.3.nupkg.sha512'
    if (-not (Test-Path -LiteralPath $receipt -PathType Leaf) -or
        (Get-Content -LiteralPath $receipt -Raw).Trim() -cne $expectedHarmonySha512) {
        throw 'The restored Harmony package content hash differs from the pinned fixture version. No build or launch.'
    }
    & $DotNet build $project -c Release "-p:Game2Dir=$($installation.Game2Dir)" -o $build --no-incremental --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Marker playtest retail compile failed. This does NOT authorize a game launch.' }
} finally {
    Pop-Location
    if ([string]::IsNullOrEmpty($priorPackages)) { Remove-Item Env:NUGET_PACKAGES -ErrorAction SilentlyContinue }
    else { $env:NUGET_PACKAGES = $priorPackages }
}
$builtDlls = @(Get-ChildItem -LiteralPath $build -Filter '*.dll' -File)
if (@($builtDlls | Where-Object { $names -cnotcontains $_.Name }).Count -gt 0) {
    throw 'Unknown dependency found in compiled marker output. No deploy package created.'
}
foreach ($name in $names) {
    $path = Join-Path $build $name
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Expected test-only dependency missing: $name. No deploy package created."
    }
}
$currentBuild = Get-SE2BuildInfo -Installation (Resolve-SE2Installation -Game2Dir $installation.Game2Dir -SteamDir $SteamDir)
if ((Get-SE2PreparedIdentity $currentBuild) -cne (Get-SE2PreparedIdentity $gameIdentity)) {
    throw 'Installed game changed during the test-only build.'
}
foreach ($name in $names) {
    Copy-Item -LiteralPath (Join-Path $build $name) -Destination (Join-Path $deploy $name) -ErrorAction Stop
}
$manifest = [ordered]@{
    schema = 1
    kind = 'compile-only-private-marker'
    sourceRevision = $revision
    sourceDirty = $false
    game = $gameIdentity
    package = 'Lib.Harmony/2.4.3'
    noLaunch = $true
    files = @($names | ForEach-Object {
        $a = Join-Path $build $_; $b = Join-Path $deploy $_
        $hash = (Get-FileHash -LiteralPath $a -Algorithm SHA256).Hash
        if ((Get-FileHash -LiteralPath $b -Algorithm SHA256).Hash -cne $hash) {
            throw 'The staged test file hash does not match its compiled source.'
        }
        [ordered]@{ name = $_; sha256 = $hash }
    })
}
$manifest | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $root 'marker-build-info.json') -Encoding utf8
Write-Host 'Private marker source compiled against the installed retail game; NO LAUNCH occurred.'
Write-Host "Source SHA: $revision"
Write-Host "Manifest: $(Join-Path $root 'marker-build-info.json')"
Write-Host "Staged files: $deploy"
Write-Host 'This is NOT evidence that a plugin registered or a marker survived Save/Reload.'
