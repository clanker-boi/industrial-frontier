<#
Owner-run local release fallback (R00.5 phase 7). Builds the player release against the REAL local Space Engineers 2
install, checks it, and creates a DRAFT GitHub release with gh. It never publishes a release: the owner reviews the
draft and publishes it by hand, which triggers .github/workflows/release-verify.yml.

The hosted route is .github/workflows/release.yml (reference stubs). Both routes use the same build, metadata and
packaging steps (scripts/SE2.ReleaseBuild.ps1), so they produce the same zip layout. See
docs/releases/R00.5-INSTALLABLE.md ("Release flow").

  1. Preflight: tag vMAJOR.MINOR.PATCH; clean checkout exactly at the tag; ci.yml green at that commit
     (gh run list --commit); no release exists yet for the tag.
  2. Resolves the installed game (Resolve-SE2Installation): Game2 folder, Steam build id, VRage.Core version.
  3. Builds IndustrialFrontier.SE2.Plugin in Player configuration, deterministic (ContinuousIntegrationBuild).
  4. Reads the plugin metadata: player flavor and configuration, no InternalsVisibleTo, IF.BuiltAgainstGame and
     IF.SteamBuild equal to the install, and the release-readiness guard (IF.PlayerLedgerDeclare=on-saved-entry,
     set by phase 4; Get-IFReleaseReadinessViolations). The guard is never skipped or relaxed.
  5. Stages the package, writes build-info.json (retailCompile passed, playerSmoke not-run) and SHA256SUMS.txt,
     zips it and writes <zip>.sha256.
  6. Runs tests/scripts/Test-PlayerBuild.ps1 and tests/scripts/Test-PlayerPackage.ps1 -Package <zip> -Release.
  7. gh release create <tag> <zip> <zip>.sha256 --draft --verify-tag. Nothing else is uploaded.

-WhatIf (dry run): runs every step except the upload. Preflight failures and a failed readiness guard are reported
as "would refuse" instead of stopping, so the zip can still be built and checked with Test-PlayerPackage.ps1; the
-Release check then reports the guard's result. The dry-run zip goes to a folder ending in "-dry-run" and is never
a release: the script prints the gh command it would run and uploads nothing.

Writes only our own files to -OutDir (default .local/release/<tag>, git-ignored). Never copies, lists or prints the
game folder. Never launches the game.
#>
param(
    [Parameter(Mandatory = $true)][string]$Tag,
    [string]$OutDir,
    # The retail Game2 folder or its Steam library; found through Steam when omitted.
    [string]$Game2Dir,
    [string]$SteamDir,
    [string]$DotNet = 'dotnet',
    [string]$PackageTemplateDir,
    # The GitHub repository for gh (OWNER/NAME); gh's default for this checkout when omitted.
    [string]$Repository,
    [switch]$WhatIf
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'SE2.Common.ps1')
. (Join-Path $PSScriptRoot 'SE2.ReleaseBuild.ps1')
if (-not $PackageTemplateDir) { $PackageTemplateDir = Join-Path $repo 'packaging/player' }
$mode = if ($WhatIf) { 'DRY RUN (-WhatIf): nothing is uploaded' } else { 'RELEASE: creates a draft GitHub release' }
Write-Host "Publish-IFRelease $Tag - $mode"

if ($Tag -cnotmatch '^v(?<mod>\d+\.\d+\.\d+)$') { throw "Release tag '$Tag' is not vMAJOR.MINOR.PATCH." }
$modVersion = $Matches['mod']
$repoArgs = @(); if ($Repository) { $repoArgs = @('--repo', $Repository) }
$blockers = New-Object System.Collections.Generic.List[string]
function Add-Blocker([string]$Why) {
    if (-not $WhatIf) { throw "Refusing to release ${Tag}: $Why" }
    $blockers.Add($Why)
    Write-Warning "Would refuse: $Why"
}
function Invoke-Quiet([scriptblock]$Command) {
    # Native commands whose failure is an answer, not an error (PS 5.1 turns redirected stderr into errors).
    $ErrorActionPreference = 'Continue'
    $output = @(& $Command 2>$null | ForEach-Object { "$_" })
    return [pscustomobject]@{ Code = $LASTEXITCODE; Output = $output }
}

# ---- 1. Preflight ------------------------------------------------------------------------------------------------
$sourceCommit = (Invoke-IFNative 'git rev-parse' { git -C $repo rev-parse HEAD }) | Select-Object -First 1
$dirty = @(Invoke-IFNative 'git status' { git -C $repo status --porcelain --untracked-files=normal })
if ($dirty.Count -gt 0) { Add-Blocker "the checkout has $($dirty.Count) uncommitted or untracked change(s); release from a clean checkout." }
$tagged = Invoke-Quiet { git -C $repo rev-parse -q --verify "refs/tags/$Tag^{commit}" }
if ($tagged.Code -ne 0 -or $tagged.Output.Count -eq 0) { Add-Blocker "tag $Tag does not exist in this checkout." }
elseif ($tagged.Output[0] -cne $sourceCommit) { Add-Blocker "HEAD ($sourceCommit) is not at tag $Tag ($($tagged.Output[0]))." }
$gh = Get-Command gh -ErrorAction SilentlyContinue
if (-not $gh) { Add-Blocker 'the GitHub CLI (gh) is not installed or not on PATH.' }
else {
    $runs = Invoke-Quiet { gh run list @repoArgs --commit $sourceCommit --workflow ci.yml --limit 20 --json status,conclusion,databaseId,event }
    $latest = $null
    if ($runs.Code -eq 0) { $latest = @(($runs.Output -join "`n") | ConvertFrom-Json | Where-Object { $_.status -eq 'completed' }) | Select-Object -First 1 }
    if ($runs.Code -ne 0) { Add-Blocker "could not read ci.yml runs for $sourceCommit with gh." }
    elseif ($null -eq $latest) { Add-Blocker "no completed ci.yml run exists for $sourceCommit; push the tag and wait for CI." }
    elseif ($latest.conclusion -ne 'success') { Add-Blocker "the latest completed ci.yml run for $sourceCommit ($($latest.databaseId)) concluded '$($latest.conclusion)', not success." }
    else { Write-Host "CI: ci.yml run $($latest.databaseId) succeeded at $sourceCommit." }
    $existing = Invoke-Quiet { gh release view $Tag @repoArgs --json tagName,isDraft }
    if ($existing.Code -eq 0) { Add-Blocker "a GitHub release for $Tag already exists; delete the old draft first or use a new tag." }
}

# ---- 2. Installed game -----------------------------------------------------------------------------------------
$installation = Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir
$steamBuildId = [string]$installation.SteamBuildId
if ($steamBuildId -notmatch '^\d{1,12}$') { throw 'The Steam app manifest has no numeric build id for the installed game.' }
$vrageCore = Join-Path $installation.Game2Dir 'VRage.Core.dll'
if (-not (Test-Path -LiteralPath $vrageCore -PathType Leaf)) { throw 'VRage.Core.dll is missing from the installed game.' }
$gameVersion = [Reflection.AssemblyName]::GetAssemblyName($vrageCore).Version.ToString()
Write-Host "Installed game: Steam build $steamBuildId, VRage.Core $gameVersion."
$pin = Get-Content -LiteralPath (Join-Path $repo 'release/se2-reference.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ([string]$pin.steamBuildId -cne $steamBuildId -or [string]$pin.gameVersion -cne $gameVersion) {
    Write-Warning "The installed game (Steam $steamBuildId, $gameVersion) differs from release/se2-reference.json (Steam $($pin.steamBuildId), $($pin.gameVersion)). This local release records the installed build."
}

if (-not $OutDir) { $OutDir = Join-Path $repo ('.local/release/' + $Tag + $(if ($WhatIf) { '-dry-run' } else { '' })) }
$OutDir = [IO.Path]::GetFullPath($OutDir)
if (Test-Path -LiteralPath $OutDir) { throw "OutDir already exists: $OutDir" }
$work = Join-Path ([IO.Path]::GetTempPath()) ('if-publish-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work, $OutDir | Out-Null
$succeeded = $false
try {
    # ---- 3. Player build against the local install -------------------------------------------------------------
    $build = Join-Path $work 'build'
    $pluginDll = Invoke-IFPlayerReleaseBuild -RepositoryRoot $repo -Game2Dir $installation.Game2Dir -SteamBuildId $steamBuildId -OutputDir $build -DotNet $DotNet

    # ---- 4. Plugin metadata and the release-readiness guard -----------------------------------------------------
    $policyTool = Build-IFAssemblyPolicyTool $DotNet $repo (Join-Path $work 'policy')
    $dump = Get-IFAssemblyDump $DotNet $policyTool $pluginDll
    if ($null -eq $dump) { throw 'The built plugin is not a managed assembly.' }
    $problems = @(Get-IFPluginReleaseMetadataProblems $dump $gameVersion $steamBuildId 'the installed game')
    if ($problems.Count -gt 0) { throw ("The Player plugin failed its metadata check:" + [Environment]::NewLine + (($problems | ForEach-Object { "  - $_" }) -join [Environment]::NewLine)) }
    $readiness = @(Get-IFReleaseReadinessViolations $dump)
    foreach ($violation in $readiness) { Add-Blocker "release-readiness guard: $violation" }

    # ---- 5. Package ---------------------------------------------------------------------------------------------
    # Compiled against the real install: retailCompile passed. The hidden player-package smoke is a separate,
    # owner-run step (docs/releases/R00.5-INSTALLABLE.md, phase 7), so playerSmoke is not-run here.
    $checks = [ordered]@{ packagePolicy = 'passed'; retailCompile = 'passed'; playerSmoke = 'not-run' }
    $package = New-IFPlayerReleasePackage -RepositoryRoot $repo -BuildDir $build -TemplateDir $PackageTemplateDir -StageDir (Join-Path $work 'package') -OutDir $OutDir `
        -ModVersion $modVersion -Tag $Tag -SourceCommit $sourceCommit -SteamBuildId $steamBuildId -GameVersion $gameVersion -Checks $checks

    # ---- 6. Player checks ---------------------------------------------------------------------------------------
    & (Join-Path $repo 'tests/scripts/Test-PlayerBuild.ps1') -DotNet $DotNet
    $packageTest = Join-Path $repo 'tests/scripts/Test-PlayerPackage.ps1'
    & $packageTest -Package $package.Zip -DotNet $DotNet -Tool $policyTool
    $guard = 'passed'
    try { & $packageTest -Package $package.Zip -Release -DotNet $DotNet -Tool $policyTool }
    catch {
        # Only the readiness guard may fail here (the plain check above passed); in a release it is fatal.
        if (-not $WhatIf -or $_.Exception.Message -notmatch 'not release-ready') { throw }
        $guard = 'BLOCKED'
        Write-Warning "Release check (-Release) refused the package, as the readiness guard requires: $($_.Exception.Message)"
    }

    # ---- 7. Draft release ---------------------------------------------------------------------------------------
    $hash = Get-IFSha256 $package.Zip
    $notes = "Industrial Frontier $modVersion for Space Engineers 2 (Steam build $steamBuildId, game $gameVersion; minimum $gameVersion)." +
        "`n`nBuilt by the owner-run local release script against the installed game (retail compile). Review before publishing." +
        "`n`nSHA-256 ($($package.ZipName)): $hash"
    $ghArgs = @('release', 'create', $Tag, $package.Zip, $package.Checksum) + $repoArgs + @('--draft', '--verify-tag', '--title', "Industrial Frontier $modVersion", '--notes', $notes)
    Write-Host ''
    Write-Host "Package:   $($package.Zip)"
    Write-Host "SHA-256:   $hash"
    Write-Host "Game:      Steam build $steamBuildId, $gameVersion"
    Write-Host "Readiness: $guard"
    if ($WhatIf) {
        Write-Host "What if: gh release create $Tag $($package.ZipName) $($package.ZipName).sha256 --draft --verify-tag (not run)."
        if ($blockers.Count -gt 0) {
            Write-Host "DRY RUN: a release of $Tag would be REFUSED now ($($blockers.Count) reason(s)):" -ForegroundColor Yellow
            foreach ($why in $blockers) { Write-Host "  - $why" -ForegroundColor Yellow }
        } else {
            Write-Host "DRY RUN: every check passed; a release of $Tag would create the draft above." -ForegroundColor Green
        }
        Write-Host 'This dry-run zip is for inspection only. Never upload it.'
    } else {
        & gh @ghArgs
        if ($LASTEXITCODE -ne 0) { throw 'gh release create failed.' }
        Write-Host "Draft release $Tag created with $($package.ZipName) and its checksum. Review it on GitHub and publish it by hand."
    }
    $succeeded = $true
} finally {
    if (-not $succeeded -and -not $WhatIf -and (Test-Path -LiteralPath $OutDir)) { Remove-Item -LiteralPath $OutDir -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
}
