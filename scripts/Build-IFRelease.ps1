<#
Release build against reference stubs. Run by .github/workflows/release.yml after the "release" environment
approval; also runnable locally against a stub folder from scripts/Publish-RefStubs.ps1 -Verify.

  1. Checks the stub folder: exactly the plugin's GameAssembly stubs plus ref-stubs.json, for the Steam build pinned in
     release/se2-reference.json, every stub metadata only (no IL bodies, resources or field data), identities as
     recorded, and a recorded passed real-vs-stub verification.
  2. Builds the Player plugin against only those stubs (IFReferenceStubs=true), deterministic.
  3. Reads the plugin metadata (tests/IndustrialFrontier.AssemblyPolicy): IF.Flavor=player, configuration Player, no
     InternalsVisibleTo, IF.BuiltAgainstGame / IF.SteamBuild equal to the pin (R00.5 phase 6), and the release
     guard: IF.PlayerLedgerDeclare=on-saved-entry, which R00.5 phase 4 sets (PluginSources.props). A plugin without
     it fails closed, so no Player release can be built while a world's existing ledger could be dropped on save.
  4. Stages the player package (our two DLLs, the phase 7 launcher and README, LICENSE.txt, build-info.json,
     SHA256SUMS.txt), zips it reproducibly as IndustrialFrontier-<mod>-se2-<game>.zip (entry times = the
     commit's committer time; see Write-IFReproducibleZip) and writes <zip>.sha256.
  5. Runs tests/scripts/Test-PlayerBuild.ps1 and tests/scripts/Test-PlayerPackage.ps1 -Package <zip> -Release.

Outputs only our files to -OutDir. Never copies, lists or prints the stub folder's contents.
#>
param(
    [Parameter(Mandatory = $true)][string]$RefStubDir,
    [Parameter(Mandatory = $true)][string]$Tag,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string]$DotNet = 'dotnet',
    # Player-facing files from R00.5 phase 7 (launch.cmd, README.txt, optional Launch-IndustrialFrontier.ps1, NOTICE.txt).
    [string]$PackageTemplateDir
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'SE2.RefStubs.ps1')
# Build, metadata and packaging steps shared with the owner-run scripts/Publish-IFRelease.ps1 (same zip layout).
. (Join-Path $PSScriptRoot 'SE2.ReleaseBuild.ps1')
if (-not $PackageTemplateDir) { $PackageTemplateDir = Join-Path $repo 'packaging/player' }

if ($Tag -cnotmatch '^v(?<mod>[0-9]+\.[0-9]+\.[0-9]+)\z') { throw "Release tag '$Tag' is not vMAJOR.MINOR.PATCH." }
$modVersion = $Matches['mod']
$pin = Get-IFReleaseGamePin $repo
$steamBuildId = [string]$pin.steamBuildId
$gameVersion = [string]$pin.gameVersion
$names = @(Get-IFGameReferenceList $repo)
$sourceCommit = (Invoke-IFNative 'git rev-parse' { git -C $repo rev-parse HEAD }) | Select-Object -First 1
$RefStubDir = [IO.Path]::GetFullPath($RefStubDir)
$OutDir = [IO.Path]::GetFullPath($OutDir)
if (Test-Path -LiteralPath $OutDir) { throw "OutDir already exists: $OutDir" }
$work = Join-Path ([IO.Path]::GetTempPath()) ('if-release-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work, $OutDir | Out-Null
try {
    # ---- 1. Stub folder ------------------------------------------------------------------------------------------
    $stubTool = Build-IFRefStubTool $DotNet $repo (Join-Path $work 'stubtool')
    $violations = @(Get-IFRefStubFolderViolations -Directory $RefStubDir -ExpectedNames $names -SteamBuildId $steamBuildId -GameVersion $gameVersion -DotNet $DotNet -Tool $stubTool)
    if ($violations.Count -gt 0) { throw ("The reference-stub folder failed its check:" + [Environment]::NewLine + (($violations | ForEach-Object { "  - $_" }) -join [Environment]::NewLine)) }
    Write-Host "Reference stubs: $($names.Count) metadata-only assemblies for Steam build $steamBuildId ($gameVersion)."

    # ---- 2. Player build against the stubs -------------------------------------------------------------------------
    $build = Join-Path $work 'build'
    $pluginDll = Invoke-IFPlayerReleaseBuild -RepositoryRoot $repo -Game2Dir $RefStubDir -SteamBuildId $steamBuildId -GameVersion $gameVersion -ModVersion $modVersion -OutputDir $build -DotNet $DotNet -ReferenceStubs

    # ---- 3. Plugin metadata ----------------------------------------------------------------------------------------
    $policyTool = Build-IFAssemblyPolicyTool $DotNet $repo (Join-Path $work 'policy')
    $dump = Get-IFAssemblyDump $DotNet $policyTool $pluginDll
    if ($null -eq $dump) { throw 'The built plugin is not a managed assembly.' }
    # R00.5 phase 6 embeds IF.BuiltAgainstGame / IF.SteamBuild from VRage.Core in Game2Dir (the stubs) and
    # IFSteamBuild; both must equal the pin.
    $problems = @(Get-IFPluginReleaseMetadataProblems $dump $gameVersion $steamBuildId)
    # Release guard (R00.5 phase 4, fail closed): see Get-IFReleaseReadinessViolations in SE2.PlayerPackage.ps1.
    $problems += @(Get-IFReleaseReadinessViolations $dump)
    if ($problems.Count -gt 0) { throw ("The Player plugin failed its metadata check:" + [Environment]::NewLine + (($problems | ForEach-Object { "  - $_" }) -join [Environment]::NewLine)) }

    # ---- 4. Package ------------------------------------------------------------------------------------------------
    # Built against the reference stubs, not a retail install: stubCompile passed, retailCompile not run.
    # playerSmoke stays not-run: a hosted runner cannot start the game.
    $checks = [ordered]@{ packagePolicy = 'passed'; retailCompile = 'not-run'; stubCompile = 'passed'; playerSmoke = 'not-run' }
    $package = New-IFPlayerReleasePackage -RepositoryRoot $repo -BuildDir $build -TemplateDir $PackageTemplateDir -StageDir (Join-Path $work 'package') -OutDir $OutDir `
        -ModVersion $modVersion -Tag $Tag -SourceCommit $sourceCommit -SteamBuildId $steamBuildId -GameVersion $gameVersion -Checks $checks `
        -SourceDateEpoch (Get-IFSourceDateEpoch $repo $sourceCommit)
    $zipName = $package.ZipName
    $zip = $package.Zip
    $checksum = $package.Checksum

    # ---- 5. Existing player checks ---------------------------------------------------------------------------------
    & (Join-Path $repo 'tests/scripts/Test-PlayerBuild.ps1') -DotNet $DotNet
    $packageTest = Join-Path $repo 'tests/scripts/Test-PlayerPackage.ps1'
    if (-not (Test-Path -LiteralPath $packageTest -PathType Leaf)) { throw 'tests/scripts/Test-PlayerPackage.ps1 (R00.5 phase 2) is required before a release can be built.' }
    & $packageTest -Package $zip -Release -DotNet $DotNet

    Write-Host "Release package: $zipName"
    Write-Host "SHA-256: $(Get-IFSha256 $zip)"
    if ($env:GITHUB_OUTPUT) {
        Add-Content -LiteralPath $env:GITHUB_OUTPUT -Value "zip=$zip" -Encoding utf8
        Add-Content -LiteralPath $env:GITHUB_OUTPUT -Value "checksum=$checksum" -Encoding utf8
        Add-Content -LiteralPath $env:GITHUB_OUTPUT -Value "mod_version=$modVersion" -Encoding utf8
    }
} catch {
    if (Test-Path -LiteralPath $OutDir) { Remove-Item -LiteralPath $OutDir -Recurse -Force -ErrorAction SilentlyContinue }
    throw
} finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
}
