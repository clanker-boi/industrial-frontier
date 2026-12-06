<#
Owner-run local release fallback (R00.5 phase 7). Builds the player release against the REAL local Space Engineers 2
install, checks it, and creates a DRAFT GitHub release with gh. It never publishes a release: the owner reviews the
draft and publishes it by hand, which triggers .github/workflows/release-verify.yml.

The hosted route is .github/workflows/release.yml (reference stubs). Both routes use the same build, metadata and
packaging steps (scripts/SE2.ReleaseBuild.ps1), so they produce the same zip layout. See
docs/releases/R00.5-INSTALLABLE.md ("Release flow").

  1. Preflight: tag vMAJOR.MINOR.PATCH; clean checkout exactly at the tag; the tag on GitHub (-Remote) names the
     same commit; that commit is on main there; ci.yml green at that commit (gh run list --commit); no release
     exists yet for the tag.
  2. Resolves the installed game (Resolve-SE2Installation): Game2 folder, Steam build id, VRage.Core version. It
     must equal release/se2-reference.json unless -AllowGameMismatch says to release for the installed build.
  3. Builds IndustrialFrontier.SE2.Plugin in Player configuration, deterministic, from a FRESH detached worktree of
     that commit (git worktree add --detach), so no git-ignored file in this checkout (a .csproj.user, a stray
     Directory.Build.rsp, old obj/) can reach the build. Every IF* property is passed on the command line.
  4. Reads the plugin metadata: player flavor and configuration, no InternalsVisibleTo, IF.BuiltAgainstGame and
     IF.SteamBuild equal to the install, and the release-readiness guard (IF.PlayerLedgerDeclare=on-saved-entry,
     set by phase 4; Get-IFReleaseReadinessViolations). The guard is never skipped or relaxed.
  5. Stages the package, writes build-info.json (retailCompile passed, playerSmoke not-run) and SHA256SUMS.txt,
     zips it reproducibly (entry times = the commit's committer time) and writes <zip>.sha256.
  6. Runs the fresh tree's tests/scripts/Test-PlayerBuild.ps1 and Test-PlayerPackage.ps1 -Package <zip> -Release.
  7. gh release create <tag> <zip> <zip>.sha256 --draft --verify-tag. Nothing else is uploaded.

-WhatIf (dry run): runs every step except the upload. Preflight failures and a failed readiness guard are reported
as "would refuse" instead of stopping, so the zip can still be built and checked. The dry-run zip goes to a folder
ending in "-dry-run" and its build-info.json says "dryRun": true, which Test-PlayerPackage.ps1 -Release (and so
release-verify.yml) refuses: a dry-run zip can never pass as a release. The script prints the gh command it would
run and uploads nothing.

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
    # Player-facing files; the fresh worktree's packaging/player when omitted.
    [string]$PackageTemplateDir,
    # The GitHub repository for gh (OWNER/NAME); gh's default for this checkout when omitted.
    [string]$Repository,
    # The git remote that is GitHub (its tag and main are checked).
    [string]$Remote = 'origin',
    # Release for an installed game that differs from release/se2-reference.json, on purpose.
    [switch]$AllowGameMismatch,
    [switch]$WhatIf
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'SE2.Common.ps1')
. (Join-Path $PSScriptRoot 'SE2.ReleaseBuild.ps1')
$mode = if ($WhatIf) { 'DRY RUN (-WhatIf): nothing is uploaded' } else { 'RELEASE: creates a draft GitHub release' }
Write-Host "Publish-IFRelease $Tag - $mode"

if ($Tag -cnotmatch '^v(?<mod>[0-9]+\.[0-9]+\.[0-9]+)\z') { throw "Release tag '$Tag' is not vMAJOR.MINOR.PATCH." }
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
# The tag that matters is GitHub's: a local tag can be moved or never pushed.
$remoteTag = Invoke-Quiet { git -C $repo ls-remote $Remote "refs/tags/$Tag" "refs/tags/$Tag^{}" }
if ($remoteTag.Code -ne 0) { Add-Blocker "could not read tag $Tag from remote '$Remote' (git ls-remote)." }
else {
    $remoteCommit = Resolve-IFRemoteTagCommit $remoteTag.Output $Tag
    if (-not $remoteCommit) { Add-Blocker "tag $Tag does not exist on remote '$Remote'; push it first." }
    elseif ($remoteCommit -cne $sourceCommit) { Add-Blocker "tag $Tag on remote '$Remote' names $remoteCommit, not HEAD ($sourceCommit)." }
    else { Write-Host "Tag: $Tag on '$Remote' names HEAD." }
}
# Only a commit on main is released.
$fetchMain = Invoke-Quiet { git -C $repo fetch -q --no-tags $Remote "+refs/heads/main:refs/remotes/$Remote/main" }
if ($fetchMain.Code -ne 0) { Add-Blocker "could not fetch main from remote '$Remote'." }
else {
    $onMain = Invoke-Quiet { git -C $repo merge-base --is-ancestor $sourceCommit "refs/remotes/$Remote/main" }
    if ($onMain.Code -eq 1) { Add-Blocker "HEAD ($sourceCommit) is not on main at remote '$Remote'; release only a merged commit." }
    elseif ($onMain.Code -ne 0) { Add-Blocker "could not check whether HEAD is on main (git merge-base exit $($onMain.Code))." }
    else { Write-Host "Main: HEAD is on $Remote/main." }
}
$gh = Get-Command gh -ErrorAction SilentlyContinue
if (-not $gh) { Add-Blocker 'the GitHub CLI (gh) is not installed or not on PATH.' }
else {
    # The same gate as release.yml (Get-IFCiGateProblems): push runs on main or the tag only, all finished and green.
    $runs = Invoke-Quiet { gh run list @repoArgs --commit $sourceCommit --workflow ci.yml --limit 50 --json status,conclusion,databaseId,event,headBranch }
    if ($runs.Code -ne 0) { Add-Blocker "could not read ci.yml runs for $sourceCommit with gh." }
    else {
        $ciProblems = @(Get-IFCiGateProblems (($runs.Output -join "`n") | ConvertFrom-Json) $Tag $sourceCommit)
        foreach ($problem in $ciProblems) { Add-Blocker "CI gate: $problem" }
        if ($ciProblems.Count -eq 0) { Write-Host "CI: every ci.yml push run on main or $Tag succeeded at $sourceCommit." }
    }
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
    $mismatch = "the installed game (Steam $steamBuildId, $gameVersion) differs from release/se2-reference.json (Steam $($pin.steamBuildId), $($pin.gameVersion))"
    if ($AllowGameMismatch) { Write-Warning "$mismatch. -AllowGameMismatch: this local release records the installed build." }
    else { Add-Blocker "$mismatch; update the pin, or pass -AllowGameMismatch to release for the installed build on purpose." }
}

if (-not $OutDir) { $OutDir = Join-Path $repo ('.local/release/' + $Tag + $(if ($WhatIf) { '-dry-run' } else { '' })) }
$OutDir = [IO.Path]::GetFullPath($OutDir)
if (Test-Path -LiteralPath $OutDir) { throw "OutDir already exists: $OutDir" }
$work = Join-Path ([IO.Path]::GetTempPath()) ('if-publish-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work, $OutDir | Out-Null
$src = Join-Path $work 'src'
$succeeded = $false
try {
    # ---- 3. Player build from a fresh tree of the commit, against the local install -------------------------------
    Invoke-IFNative 'git worktree add' { git -C $repo worktree add --detach --quiet $src $sourceCommit } | Out-Null
    $fresh = @(Invoke-IFNative 'git status (fresh tree)' { git -C $src status --porcelain --ignored --untracked-files=all })
    if ($fresh.Count -gt 0) { throw "The fresh worktree is not pristine: $($fresh -join '; ')" }
    if (-not $PackageTemplateDir) { $PackageTemplateDir = Join-Path $src 'packaging/player' }
    $build = Join-Path $work 'build'
    $pluginDll = Invoke-IFPlayerReleaseBuild -RepositoryRoot $src -Game2Dir $installation.Game2Dir -SteamBuildId $steamBuildId -GameVersion $gameVersion -ModVersion $modVersion -OutputDir $build -DotNet $DotNet

    # ---- 4. Plugin metadata and the release-readiness guard -----------------------------------------------------
    $policyTool = Build-IFAssemblyPolicyTool $DotNet $src (Join-Path $work 'policy')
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
    $package = New-IFPlayerReleasePackage -RepositoryRoot $src -BuildDir $build -TemplateDir $PackageTemplateDir -StageDir (Join-Path $work 'package') -OutDir $OutDir `
        -ModVersion $modVersion -Tag $Tag -SourceCommit $sourceCommit -SteamBuildId $steamBuildId -GameVersion $gameVersion -Checks $checks `
        -SourceDateEpoch (Get-IFSourceDateEpoch $src $sourceCommit) -DryRun:$WhatIf

    # ---- 6. Player checks (the fresh tree's own tests) ----------------------------------------------------------
    & (Join-Path $src 'tests/scripts/Test-PlayerBuild.ps1') -DotNet $DotNet
    $packageTest = Join-Path $src 'tests/scripts/Test-PlayerPackage.ps1'
    & $packageTest -Package $package.Zip -DotNet $DotNet -Tool $policyTool
    $guard = if ($readiness.Count -gt 0) { 'BLOCKED' } else { 'passed' }
    $releaseFailure = $null
    try { & $packageTest -Package $package.Zip -Release -DotNet $DotNet -Tool $policyTool } catch { $releaseFailure = $_.Exception.Message }
    if (-not $WhatIf) {
        if ($releaseFailure) { throw $releaseFailure }
    } else {
        # The dry-run zip must be refused (build-info dryRun); besides that only the readiness guard may fail.
        if (-not $releaseFailure -or $releaseFailure -notmatch 'dry-run package') { throw 'The release check (-Release) accepted the dry-run zip; it must refuse a package whose build-info.json says dryRun.' }
        $lines = @($releaseFailure -split "`r?`n" | Where-Object { $_ -match '^\s+- ' })
        if (@($lines | Where-Object { $_ -notmatch 'dry-run package' -and $_ -notmatch 'not release-ready' }).Count -gt 0) { throw $releaseFailure }
        Write-Host 'Release check (-Release) refused the dry-run zip, as it must (build-info dryRun).'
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
    Write-Host "Source:    $sourceCommit (fresh worktree)"
    Write-Host "Readiness: $guard"
    if ($WhatIf) {
        Write-Host "What if: gh release create $Tag $($package.ZipName) $($package.ZipName).sha256 --draft --verify-tag (not run)."
        if ($blockers.Count -gt 0) {
            Write-Host "DRY RUN: a release of $Tag would be REFUSED now ($($blockers.Count) reason(s)):" -ForegroundColor Yellow
            foreach ($why in $blockers) { Write-Host "  - $why" -ForegroundColor Yellow }
        } else {
            Write-Host "DRY RUN: every check passed; a release of $Tag would create the draft above." -ForegroundColor Green
        }
        Write-Host 'This dry-run zip is marked dryRun and is for inspection only. Never upload it.'
    } else {
        & gh @ghArgs
        if ($LASTEXITCODE -ne 0) { throw 'gh release create failed.' }
        Write-Host "Draft release $Tag created with $($package.ZipName) and its checksum. Review it on GitHub and publish it by hand."
    }
    $succeeded = $true
} finally {
    if (-not $succeeded -and -not $WhatIf -and (Test-Path -LiteralPath $OutDir)) { Remove-Item -LiteralPath $OutDir -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $src) { Invoke-Quiet { git -C $repo worktree remove --force $src } | Out-Null }
    Invoke-Quiet { git -C $repo worktree prune } | Out-Null
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
}
