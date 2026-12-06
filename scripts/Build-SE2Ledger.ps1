# Compile-only ledger package for EDGE-013: the plugin in its Dev configuration (default-off ledger
# session component plus the *.Dev.cs test seams the driver needs), Core, the separate test-only
# ledger driver, and the standalone test-only save probe (Player LateDeclare case; no project references). Dev only: the driver project refuses any other configuration (R00.5 build split). NEVER launches SE2, installs a game
# plugin or copies any engine assemblies. No Harmony and no NuGet packages. Sibling of
# Build-SE2SessionMarker.ps1 (left unchanged); the production Build-SE2.ps1 is unchanged.
param(
    [string]$Game2Dir = $env:SE2_GAME2_DIR,
    [string]$SteamDir,
    [string]$DotNet = 'dotnet',
    # R00.5 phase 6 retail check only: embed this IF.BuiltAgainstGame instead of the installed VRage.Core version,
    # so the hidden run sees an "untested game build" and must pause ledger commands. Recorded in the manifest.
    [string]$BuiltAgainstGameOverride
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'SE2.Common.ps1')
. (Join-Path $PSScriptRoot 'SE2.PreparedBuild.ps1')
$repo = Split-Path $PSScriptRoot -Parent
function Assert-LedgerPhysicalPath {
    param([string]$Path)
    for ($part = [IO.Path]::GetFullPath($Path); $part; $part = [IO.Path]::GetDirectoryName($part)) {
        if (([IO.File]::Exists($part) -or [IO.Directory]::Exists($part)) -and
            (([IO.File]::GetAttributes($part) -band [IO.FileAttributes]::ReparsePoint) -ne 0)) {
            throw 'Ledger stage/cache paths must not follow reparse points.'
        }
        if (-not [IO.Path]::GetDirectoryName($part)) { break }
    }
}
if ($env:OS -ne 'Windows_NT') { throw 'Retail plugin compilation requires Windows.' }
if ($BuiltAgainstGameOverride -and $BuiltAgainstGameOverride -notmatch '^\d+\.\d+\.\d+\.\d+$') {
    throw 'BuiltAgainstGameOverride must be a four-part game version such as 4.0.0.3000.'
}
$installation = Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir
$revision = (& git -C $repo rev-parse HEAD)
if ($LASTEXITCODE -ne 0 -or $revision -notmatch '^[0-9a-f]{40}$') { throw 'Source revision unavailable.' }
$dirty = @(& git -C $repo status --porcelain)
if ($LASTEXITCODE -ne 0 -or $dirty.Count -ne 0) { throw 'A clean exact checkout is required for ledger compilation.' }
$project = Join-Path $repo 'src/IndustrialFrontier.SE2.LedgerDriver/IndustrialFrontier.SE2.LedgerDriver.csproj'
$saveProbeProject = Join-Path $repo 'src/IndustrialFrontier.SE2.SaveProbe/IndustrialFrontier.SE2.SaveProbe.csproj'
# Defence in depth: every compiled project and linked source must stay patch- and package-free.
$sources = @()
foreach ($dir in @('src/IndustrialFrontier.Core', 'src/IndustrialFrontier.SE2.Plugin', 'src/IndustrialFrontier.SE2.LedgerDriver', 'src/IndustrialFrontier.SE2.SaveProbe')) {
    $sources += @(Get-ChildItem -LiteralPath (Join-Path $repo $dir) -File -Recurse -Include '*.cs', '*.csproj', '*.props' |
        Where-Object { $_.FullName -notmatch '[\\/](obj|bin)[\\/]' })
}
foreach ($linked in @('src/IndustrialFrontier.SE2/LedgerSessionState.cs', 'src/IndustrialFrontier.SE2/LedgerCommandAuthority.cs',
        'src/IndustrialFrontier.SE2/LedgerSessionState.Fixture.Dev.cs', 'src/IndustrialFrontier.SE2/FixtureInventoryCommand.Dev.cs',
        'src/IndustrialFrontier.SE2/GameCompatibility.cs',
        'src/IndustrialFrontier.SE2/LedgerSessionState.Station.cs', 'src/IndustrialFrontier.SE2/StationPort.cs',
        'src/IndustrialFrontier.SE2/ExactTransferArithmetic.cs', 'src/IndustrialFrontier.SE2/LedgerSessionState.Exchange.cs',
        'src/IndustrialFrontier.SE2/PortKey.cs',
        'src/IndustrialFrontier.SE2.Playtest/DisposableSave.cs',
        'src/IndustrialFrontier.SE2.SessionMarker/SessionMarkerSaveTrigger.cs')) {
    $sources += @(Get-Item -LiteralPath (Join-Path $repo $linked))
}
if (@($sources | Where-Object { (Get-Content -LiteralPath $_.FullName -Raw) -match 'HarmonyLib|Lib\.Harmony|0Harmony|PackageReference|MonoMod' }).Count) {
    throw 'The ledger package must not reference Harmony or any package. No build.'
}
$root = Get-SE2StagePath -StageDir (Join-Path $repo ('artifacts/se2-ledger-builds/' + [Guid]::NewGuid().ToString('N'))) -GameRoot $installation.GameRoot
$build = Join-Path $root 'build'
$deploy = Join-Path $root 'deploy'
Assert-LedgerPhysicalPath $build
Assert-LedgerPhysicalPath $deploy
New-Item -ItemType Directory -Path $build, $deploy -Force | Out-Null
$gameIdentity = Get-SE2BuildInfo -Installation $installation
# Explicit allowlist: production plugin + Core, the test-only driver, then the test-only save probe. No game DLLs, no Harmony.
$names = @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll', 'IndustrialFrontier.SE2.LedgerDriver.dll', 'IndustrialFrontier.SE2.SaveProbe.dll')
# No packages are expected; an ignored private cache still avoids touching the global one.
$privatePackages = Join-Path $repo '.local/nuget-packages'
Assert-LedgerPhysicalPath $privatePackages
$priorPackages = $env:NUGET_PACKAGES
$env:NUGET_PACKAGES = $privatePackages
Push-Location $repo
try {
    foreach ($restore in @($project, $saveProbeProject)) {
        & $DotNet restore $restore "-p:Game2Dir=$($installation.Game2Dir)" --packages $privatePackages
        if ($LASTEXITCODE -ne 0) { throw 'Isolated ledger restore failed.' }
    }
    # Version metadata (PluginVersion.props): the Steam build ID, and the phase 6 override when requested.
    $versionArgs = @("-p:IFSteamBuild=$($installation.SteamBuildId)")
    if ($BuiltAgainstGameOverride) { $versionArgs += "-p:IFBuiltAgainstGame=$BuiltAgainstGameOverride" }
    & $DotNet build $project -c Dev "-p:Game2Dir=$($installation.Game2Dir)" @versionArgs -o $build --no-incremental --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Ledger retail compile failed. This does NOT authorize a game launch.' }
    # The save probe references only game assemblies (Private=false), so it adds exactly one DLL to the same output.
    & $DotNet build $saveProbeProject -c Dev "-p:Game2Dir=$($installation.Game2Dir)" -o $build --no-incremental --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Save probe retail compile failed. This does NOT authorize a game launch.' }
} finally {
    Pop-Location
    if ([string]::IsNullOrEmpty($priorPackages)) { Remove-Item Env:NUGET_PACKAGES -ErrorAction SilentlyContinue }
    else { $env:NUGET_PACKAGES = $priorPackages }
}
$builtDlls = @(Get-ChildItem -LiteralPath $build -Filter '*.dll' -File)
if (@($builtDlls | Where-Object { $names -cnotcontains $_.Name }).Count -gt 0) {
    throw 'Unknown dependency (game, Harmony or package DLL) in ledger output. No deploy package created.'
}
foreach ($name in $names) {
    if (-not (Test-Path -LiteralPath (Join-Path $build $name) -PathType Leaf)) {
        throw "Expected ledger output missing: $name. No deploy package created."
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
    kind = 'compile-only-ledger-plugin'
    sourceRevision = $revision
    sourceDirty = $false
    game = $gameIdentity
    package = $null
    noLaunch = $true
    builtAgainstGameOverride = $(if ($BuiltAgainstGameOverride) { $BuiltAgainstGameOverride } else { $null })
    # Load order for "-plugins:": the production plugin first, then the test driver.
    plugins = @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.SE2.LedgerDriver.dll')
    files = @($names | ForEach-Object {
        $a = Join-Path $build $_; $b = Join-Path $deploy $_
        $hash = (Get-FileHash -LiteralPath $a -Algorithm SHA256).Hash
        if ((Get-FileHash -LiteralPath $b -Algorithm SHA256).Hash -cne $hash) {
            throw 'The staged test file hash does not match its compiled source.'
        }
        [ordered]@{ name = $_; sha256 = $hash }
    })
}
$manifest | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $root 'ledger-build-info.json') -Encoding utf8
Write-Host 'Ledger plugin package compiled against the installed retail game; NO LAUNCH occurred.'
Write-Host "Source SHA: $revision"
Write-Host "Manifest: $(Join-Path $root 'ledger-build-info.json')"
Write-Host "Staged files: $deploy"
Write-Host 'This is NOT evidence that the ledger component was discovered or survived Save/Reload.'
