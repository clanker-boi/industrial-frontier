# Compile-only private SESSION-COMPONENT marker. NEVER launches SE2, installs a game plugin,
# or copies any engine assemblies. No Harmony and no NuGet package dependencies: the only
# staged file is the project DLL. Sibling of Build-SE2Marker.ps1 (left unchanged).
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
function Assert-SessionMarkerPhysicalPath {
    param([string]$Path)
    for ($part = [IO.Path]::GetFullPath($Path); $part; $part = [IO.Path]::GetDirectoryName($part)) {
        if (([IO.File]::Exists($part) -or [IO.Directory]::Exists($part)) -and
            (([IO.File]::GetAttributes($part) -band [IO.FileAttributes]::ReparsePoint) -ne 0)) {
            throw 'Session marker stage/cache paths must not follow reparse points.'
        }
        if (-not [IO.Path]::GetDirectoryName($part)) { break }
    }
}
if ($env:OS -ne 'Windows_NT') { throw 'Retail plugin compilation requires Windows.' }
$installation = Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir
$revision = (& git -C $repo rev-parse HEAD)
if ($LASTEXITCODE -ne 0 -or $revision -notmatch '^[0-9a-f]{40}$') { throw 'Source revision unavailable.' }
$dirty = @(& git -C $repo status --porcelain)
if ($LASTEXITCODE -ne 0 -or $dirty.Count -ne 0) { throw 'A clean exact checkout is required for session marker compilation.' }
$projectDir = Join-Path $repo 'src/IndustrialFrontier.SE2.SessionMarker'
$project = Join-Path $projectDir 'IndustrialFrontier.SE2.SessionMarker.csproj'
# Defence in depth: the probe must stay patch-free.
$sources = @(Get-ChildItem -LiteralPath $projectDir -File -Recurse -Include '*.cs', '*.csproj' |
    Where-Object { $_.FullName -notmatch '[\\/](obj|bin)[\\/]' })
# The linked EDGE-003 disposable-save source is compiled in too, so it is scanned too.
$sources += @(Get-Item -LiteralPath (Join-Path $repo 'src/IndustrialFrontier.SE2.Playtest/DisposableSave.cs'))
if (@($sources | Where-Object { (Get-Content -LiteralPath $_.FullName -Raw) -match 'HarmonyLib|Lib\.Harmony|0Harmony|PackageReference|MonoMod' }).Count) {
    throw 'The session marker must not reference Harmony or any package. No build.'
}
$root = Get-SE2StagePath -StageDir (Join-Path $repo ('artifacts/se2-marker-builds/' + [Guid]::NewGuid().ToString('N'))) -GameRoot $installation.GameRoot
$build = Join-Path $root 'build'
$deploy = Join-Path $root 'deploy'
Assert-SessionMarkerPhysicalPath $build
Assert-SessionMarkerPhysicalPath $deploy
New-Item -ItemType Directory -Path $build, $deploy -Force | Out-Null
$gameIdentity = Get-SE2BuildInfo -Installation $installation
$names = @('IndustrialFrontier.SE2.SessionMarker.dll')
# No packages are expected; an ignored private cache still avoids touching the global one.
$privatePackages = Join-Path $repo '.local/nuget-packages'
Assert-SessionMarkerPhysicalPath $privatePackages
$priorPackages = $env:NUGET_PACKAGES
$env:NUGET_PACKAGES = $privatePackages
Push-Location $repo
try {
    & $DotNet restore $project "-p:Game2Dir=$($installation.Game2Dir)" --packages $privatePackages
    if ($LASTEXITCODE -ne 0) { throw 'Isolated session marker restore failed.' }
    & $DotNet build $project -c Release "-p:Game2Dir=$($installation.Game2Dir)" -o $build --no-incremental --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Session marker retail compile failed. This does NOT authorize a game launch.' }
} finally {
    Pop-Location
    if ([string]::IsNullOrEmpty($priorPackages)) { Remove-Item Env:NUGET_PACKAGES -ErrorAction SilentlyContinue }
    else { $env:NUGET_PACKAGES = $priorPackages }
}
$builtDlls = @(Get-ChildItem -LiteralPath $build -Filter '*.dll' -File)
if (@($builtDlls | Where-Object { $names -cnotcontains $_.Name }).Count -gt 0) {
    throw 'Unknown dependency (game, Harmony or package DLL) in session marker output. No deploy package created.'
}
foreach ($name in $names) {
    if (-not (Test-Path -LiteralPath (Join-Path $build $name) -PathType Leaf)) {
        throw "Expected session marker output missing: $name. No deploy package created."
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
    kind = 'compile-only-private-session-marker'
    sourceRevision = $revision
    sourceDirty = $false
    game = $gameIdentity
    package = $null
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
Write-Host 'Private session marker compiled against the installed retail game; NO LAUNCH occurred.'
Write-Host "Source SHA: $revision"
Write-Host "Manifest: $(Join-Path $root 'marker-build-info.json')"
Write-Host "Staged files: $deploy"
Write-Host 'This is NOT evidence that the indexer ran or that the record survived Save/Reload.'
