<#
.SYNOPSIS
Run on the owner's PC: by the owner, or by an agent with the owner's go-ahead for each game update, as the clanker-boi
account. Generates metadata-only reference stubs of the game assemblies the plugin compiles against, proves they
build the same Player plugin as the real install, and pushes them to the PRIVATE stub repo for the release workflow.

.DESCRIPTION
Agents may run this script (including the push) with the owner's go-ahead for each game update, as clanker-boi. The
script keeps these protections live: the stub repo must be PRIVATE (checked), stubs are metadata-only (checked), and
stub tags are immutable. Raw game DLLs never leave this PC: only stubs (public API metadata, no IL method bodies, no
resources, no field data) are pushed.
See docs/integration/HOSTED-CI.md and docs/releases/OWNER-SETUP-RELEASE-CI.md.

  1. Refuses while Space Engineers 2 is running.
  2. Reads the GameAssembly list from the plugin project (scripts/SE2.RefStubs.ps1, Get-IFGameReferenceList).
  3. Generates one stub per listed assembly with the pinned tool in .config/dotnet-tools.json (JetBrains Refasmer,
     "-r -p": reference assembly, public types only) into the git-ignored .local/ref-stubs/<steam build>/ folder.
  4. Checks every stub: no method bodies, no resources, no field data, public types only, [ReferenceAssembly], and the
     same name, version and public key token (strong-name identity) as the game's assembly.
  5. Builds the Player plugin twice, deterministically: against the real install, and against only the stubs. The
     two IndustrialFrontier DLLs must be byte-identical. Any difference is reported as a metadata diff and stops.
  6. Writes ref-stubs.json (names, versions, tokens, SHA-256 of each stub and of its source DLL, Steam build id,
     game version, generator, verification result; no local paths).
  6b. Runs the offline compatibility check (scripts/Test-GameCompat.ps1, docs/integration/GAME-COMPAT.md) against the
     new stubs: the Player plugin built in step 5 must pass. With -CompatPlugin, the DLLs you pass (typically the
     ones built for the PREVIOUS game build, e.g. the last release) are checked too. Their breaks are reported, not
     fatal: that is the update-day list of what to fix before rebuilding.
  7. Without -WhatIf/-Verify: copies the stubs and manifest into builds/<steam build>/ of a local clone of the
     private repo, re-checks that folder, commits, tags it and pushes with YOUR git credentials.

Stub tags are immutable: a tag that already exists in the stub repo is never moved or force-pushed, so every earlier
release stays reproducible from its own tag. The tag is release/se2-reference.json "refStubTag" when that file pins
this Steam build, else steam-<steam build>. A new Steam build gets steam-<steam build> and a new builds/ folder. When
the plugin's game references change for an ALREADY published Steam build (e.g. VRage.Physics in v0.2.0), raise
"refStubTag" to the next revision, steam-<steam build>-r<N> (N >= 2), in a reviewed PR first. This script then
replaces builds/<steam build> in a new commit and adds the new tag; the old tag still names the old stubs. A rerun
after a failed tag push finds the stubs already committed and only adds the missing tag.

.PARAMETER CompatPlugin
Plugin DLLs built for an earlier game build, to check against the new stubs before anything is pushed.

.PARAMETER WhatIf
Does steps 1-6 and lists exactly what would be pushed. Pushes nothing.

.PARAMETER Verify
Does steps 1-6 and stops. Use it after a game update or a change to the plugin's game references.

.EXAMPLE
pwsh ./scripts/Publish-RefStubs.ps1 -WhatIf
pwsh ./scripts/Publish-RefStubs.ps1
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$Game2Dir = $env:SE2_GAME2_DIR,
    [string]$SteamDir,
    [string]$DotNet = 'dotnet',
    # Local clone of the private stub repo. Cloned from RepoUrl on first use.
    [string]$RepoDir = $(if ($env:LOCALAPPDATA) { Join-Path $env:LOCALAPPDATA 'IndustrialFrontier\se2-ref-stubs' } else { $null }),
    [string]$RepoUrl = 'https://github.com/clanker-boi/se2-ref-stubs.git',
    [string]$Branch = 'main',
    [string[]]$CompatPlugin,
    [switch]$Verify
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'SE2.Common.ps1')
. (Join-Path $PSScriptRoot 'SE2.RefStubs.ps1')

function Invoke-Native([string]$What, [scriptblock]$Command) {
    $output = @(& $Command | ForEach-Object { "$_" })
    if ($LASTEXITCODE -ne 0) { throw "$What failed (exit $LASTEXITCODE): $($output -join [Environment]::NewLine)" }
    return $output
}

# ---- 1. Preconditions ----------------------------------------------------------------------------------------
if ($env:OS -ne 'Windows_NT') { throw 'Publish-RefStubs.ps1 runs on the owner''s Windows PC with the game installed.' }
if (@(Get-Process -Name 'SpaceEngineers2*' -ErrorAction SilentlyContinue).Count -gt 0) {
    throw 'Space Engineers 2 is running. Close it normally, then run this script again.'
}
$installation = Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir
$gameDir = $installation.Game2Dir
$steamBuildId = [string]$installation.SteamBuildId
if ($steamBuildId -notmatch '^\d{1,12}$') { throw 'Cannot read the Steam build id from the app manifest.' }
$gameVersion = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $gameDir 'VRage.Core.dll')).Version.ToString()
$names = @(Get-IFGameReferenceList $repo)
$sourceCommit = (Invoke-Native 'git rev-parse' { git -C $repo rev-parse HEAD }) | Select-Object -First 1
$toolManifest = Get-Content -LiteralPath (Join-Path $repo '.config/dotnet-tools.json') -Raw | ConvertFrom-Json
$toolVersion = [string]$toolManifest.tools.'jetbrains.refasmer.clitool'.version
if ($toolVersion -notmatch '^\d+\.\d+\.\d+$') { throw '.config/dotnet-tools.json must pin jetbrains.refasmer.clitool to an exact version.' }

Write-Host "Steam build $steamBuildId, game version $gameVersion, $($names.Count) referenced assemblies."

# ---- 2. Generate stubs into the git-ignored staging folder -----------------------------------------------------
$stage = Join-Path $repo ".local/ref-stubs/$steamBuildId"
$work = Join-Path $repo ".local/ref-stubs/work-$([Guid]::NewGuid().ToString('N'))"
# Staging is local and git-ignored, so it also runs under -WhatIf.
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force -WhatIf:$false }
New-Item -ItemType Directory -Path $stage, $work -WhatIf:$false | Out-Null
try {
    Push-Location $repo
    try {
        Invoke-Native 'dotnet tool restore' { & $DotNet tool restore } | Out-Null
        foreach ($name in $names) {
            $source = Join-Path $gameDir "$name.dll"
            if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "The game has no $name.dll; the plugin references it." }
            Invoke-Native "Refasmer on $name.dll" { & $DotNet tool run refasmer @script:IFRefStubArguments -o (Join-Path $stage "$name.dll") $source } | Out-Null
        }
    } finally { Pop-Location }

    # ---- 3. Check every stub -----------------------------------------------------------------------------------
    $tool = Build-IFRefStubTool $DotNet $repo (Join-Path $work 'tool')
    $files = @()
    $problems = @()
    foreach ($name in $names) {
        $stub = Join-Path $stage "$name.dll"
        $source = Join-Path $gameDir "$name.dll"
        $stubDump = Get-IFRefStubDump $DotNet $tool $stub
        $sourceDump = Get-IFRefStubDump $DotNet $tool $source
        $problems += @(Get-IFRefStubViolations "$name.dll" $stubDump)
        foreach ($field in @('name', 'version', 'culture', 'publicKeyToken')) {
            if ([string]$stubDump.identity.$field -cne [string]$sourceDump.identity.$field) {
                $problems += "$name.dll stub identity '$field' is '$($stubDump.identity.$field)', the game's is '$($sourceDump.identity.$field)'."
            }
        }
        if (@($sourceDump.internalsVisibleTo | Where-Object { $_ -like 'IndustrialFrontier*' }).Count -gt 0) {
            $problems += "$name.dll grants InternalsVisibleTo to an IndustrialFrontier assembly; public-only stubs cannot provide internals."
        }
        $files += [ordered]@{
            name = "$name.dll"; assemblyName = [string]$stubDump.identity.name; version = [string]$stubDump.identity.version
            publicKeyToken = [string]$stubDump.identity.publicKeyToken; sha256 = (Get-IFSha256Lower $stub); sourceSha256 = (Get-IFSha256Lower $source)
        }
    }
    if ($problems.Count -gt 0) { throw ("Stub check failed:" + [Environment]::NewLine + (($problems | ForEach-Object { "  - $_" }) -join [Environment]::NewLine)) }

    # ---- 4. Build Player against the real install and against the stubs; compare -------------------------------
    $project = Join-Path $repo 'src/IndustrialFrontier.SE2.Plugin/IndustrialFrontier.SE2.Plugin.csproj'
    # The stub build needs the manifest file to exist (CheckRetailGame); the final manifest is written below.
    [IO.File]::WriteAllText((Join-Path $stage $script:IFRefStubManifestName), '{}')
    $common = @('-c', 'Player', "-p:IFSteamBuild=$steamBuildId", '-p:ContinuousIntegrationBuild=true', '--no-incremental', '-nologo', '-v', 'q')
    $realOut = Join-Path $work 'real'
    $stubOut = Join-Path $work 'stubs'
    Push-Location $repo
    try {
        Invoke-Native 'Player build against the real install' { & $DotNet build $project @common "-p:Game2Dir=$gameDir" -o $realOut } | Out-Null
        Invoke-Native 'Player build against the stubs' { & $DotNet build $project @common '-p:IFReferenceStubs=true' "-p:Game2Dir=$stage" -o $stubOut } | Out-Null
    } finally { Pop-Location }
    $comparison = [ordered]@{}
    foreach ($dll in @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll')) {
        $a = Get-IFSha256Lower (Join-Path $realOut $dll)
        $b = Get-IFSha256Lower (Join-Path $stubOut $dll)
        $comparison[$dll] = @($a, $b)
    }
    $identical = @($comparison.Values | Where-Object { $_[0] -cne $_[1] }).Count -eq 0
    if (-not $identical) {
        $policy = Join-Path $work 'policy'
        Invoke-Native 'Building the metadata reader' { & $DotNet build (Join-Path $repo 'tests/IndustrialFrontier.AssemblyPolicy/IndustrialFrontier.AssemblyPolicy.csproj') -c Release -nologo -v q -o $policy } | Out-Null
        $reader = Join-Path $policy 'IndustrialFrontier.AssemblyPolicy.dll'
        $left = @((& $DotNet $reader (Join-Path $realOut 'IndustrialFrontier.SE2.Plugin.dll')) -join '' | ConvertFrom-Json | ConvertTo-Json -Depth 8 -Compress) -split '(?<=[\],}]),'
        $right = @((& $DotNet $reader (Join-Path $stubOut 'IndustrialFrontier.SE2.Plugin.dll')) -join '' | ConvertFrom-Json | ConvertTo-Json -Depth 8 -Compress) -split '(?<=[\],}]),'
        $diff = @(Compare-Object $left $right | Select-Object -First 40 | ForEach-Object { "  $($_.SideIndicator) $($_.InputObject)" })
        throw ("The Player plugin built against the stubs differs from the build against the real install. Do not push." +
            [Environment]::NewLine + (($comparison.GetEnumerator() | ForEach-Object { "  $($_.Key): real $($_.Value[0]) stubs $($_.Value[1])" }) -join [Environment]::NewLine) +
            [Environment]::NewLine + 'Metadata diff (real <=, stubs =>), first 40 lines:' + [Environment]::NewLine + ($diff -join [Environment]::NewLine))
    }

    # ---- 5. Manifest -------------------------------------------------------------------------------------------
    $manifest = [ordered]@{
        schemaVersion = 1
        kind = $script:IFRefStubKind
        appId = 1133870
        steamBuildId = $steamBuildId
        gameVersion = $gameVersion
        generator = [ordered]@{ tool = $script:IFRefStubGenerator; version = $toolVersion; arguments = ($script:IFRefStubArguments -join ' ') }
        sourceCommit = $sourceCommit
        verification = [ordered]@{
            identical = $true
            playerSha256 = $comparison['IndustrialFrontier.SE2.Plugin.dll'][0]
            coreSha256 = $comparison['IndustrialFrontier.Core.dll'][0]
        }
        files = $files
    }
    $utf8 = New-Object Text.UTF8Encoding($false)
    [IO.File]::WriteAllText((Join-Path $stage $script:IFRefStubManifestName), ($manifest | ConvertTo-Json -Depth 6), $utf8)
    $violations = @(Get-IFRefStubFolderViolations -Directory $stage -ExpectedNames $names -SteamBuildId $steamBuildId -GameVersion $gameVersion -DotNet $DotNet -Tool $tool)
    if ($violations.Count -gt 0) { throw ("Stub folder check failed:" + [Environment]::NewLine + (($violations | ForEach-Object { "  - $_" }) -join [Environment]::NewLine)) }

    # ---- 5b. Offline compatibility check against the new stubs --------------------------------------------------
    $compatScript = Join-Path $PSScriptRoot 'Test-GameCompat.ps1'
    & $compatScript -GameDir $stage -Plugin (Join-Path $stubOut 'IndustrialFrontier.SE2.Plugin.dll') -DotNet $DotNet
    if ($LASTEXITCODE -ne 0) { throw 'The Player plugin built against the new stubs fails the offline compatibility check against them. Do not push.' }
    $compatPrevious = $null
    if (@($CompatPlugin | Where-Object { $_ }).Count -gt 0) {
        & $compatScript -GameDir $stage -Plugin $CompatPlugin -DotNet $DotNet
        $compatPrevious = ($LASTEXITCODE -eq 0)
    }

    Write-Host "PASS: $($names.Count) stubs are metadata only, keep the game's identities, and build a byte-identical Player plugin."
    if ($null -ne $compatPrevious) {
        if ($compatPrevious) { Write-Host 'The -CompatPlugin DLLs (built for the earlier game build) still match the new build.' }
        else { Write-Warning 'The -CompatPlugin DLLs (built for the earlier game build) have breaks against the new build (listed above). Fix them before releasing for this build.' }
    }
    Write-Host "Player plugin SHA-256 (real install = stubs): $($comparison['IndustrialFrontier.SE2.Plugin.dll'][0])"
    $pin = Get-IFReleaseGamePin $repo
    $tag = Get-IFRefStubTag $pin $steamBuildId
    Write-Host "Would push to $RepoUrl, folder builds/$steamBuildId, tag ${tag}:"
    foreach ($f in $files) { Write-Host ("  {0,-26} {1,-12} token '{2}'  stub sha256 {3}" -f $f.name, $f.version, $f.publicKeyToken, $f.sha256) }
    Write-Host "  $($script:IFRefStubManifestName)"
    if ([string]$pin.steamBuildId -cne $steamBuildId -or [string]$pin.gameVersion -cne $gameVersion) {
        Write-Warning "release/se2-reference.json pins Steam build $($pin.steamBuildId) ($($pin.gameVersion)). Update it to $steamBuildId ($gameVersion) in a PR before tagging a release for this build."
    }

    # ---- 6. Push (owner only) ----------------------------------------------------------------------------------
    if ($Verify) { Write-Host 'Verify only: nothing pushed.'; return }
    if (-not $PSCmdlet.ShouldProcess("$RepoUrl builds/$steamBuildId (tag $tag)", 'Push reference stubs')) { return }
    if (-not $RepoDir) { throw 'Pass -RepoDir for the local clone of the private stub repo.' }
    if (-not (Test-Path -LiteralPath (Join-Path $RepoDir '.git'))) {
        Invoke-Native 'git clone' { git clone $RepoUrl $RepoDir } | Out-Null
    }
    if (@(Invoke-Native 'git status' { git -C $RepoDir status --porcelain }).Count -gt 0) { throw "The stub repo clone at $RepoDir has local changes. Resolve them first." }
    $hasCommits = $true
    & git -C $RepoDir rev-parse --verify -q HEAD *> $null
    if ($LASTEXITCODE -ne 0) { $hasCommits = $false }
    if ($hasCommits) { Invoke-Native 'git pull' { git -C $RepoDir pull --ff-only origin $Branch } | Out-Null }
    $revision = $tag -cne "steam-$steamBuildId"
    if (@(Invoke-Native 'git ls-remote' { git -C $RepoDir ls-remote --tags origin "refs/tags/$tag" }).Count -gt 0) {
        throw "Tag $tag already exists in the stub repo. Stub tags are never moved; to publish changed stubs for Steam build $steamBuildId, set refStubTag in release/se2-reference.json to the next steam-$steamBuildId-r<N> in a PR."
    }
    $dest = Join-Path $RepoDir "builds/$steamBuildId"
    $replacing = $false
    if (Test-Path -LiteralPath $dest) {
        if (-not $revision) { throw "builds/$steamBuildId already exists in the stub repo clone. To publish changed stubs for this Steam build, set refStubTag in release/se2-reference.json to steam-$steamBuildId-r<N> (N >= 2) in a PR." }
        # A stub revision: the old folder leaves in the same commit the new stubs arrive in; the old tag keeps naming it.
        Invoke-Native 'git rm' { git -C $RepoDir rm -r -q -- "builds/$steamBuildId" } | Out-Null
        if (Test-Path -LiteralPath $dest) { Remove-Item -LiteralPath $dest -Recurse -Force }
        $replacing = $true
    }
    try {
        New-Item -ItemType Directory -Path $dest | Out-Null
        # Only checked stubs and the manifest, from the staging folder. Never from the game folder.
        foreach ($name in @($names | ForEach-Object { "$_.dll" }) + $script:IFRefStubManifestName) {
            Copy-Item -LiteralPath (Join-Path $stage $name) -Destination (Join-Path $dest $name)
        }
        $violations = @(Get-IFRefStubFolderViolations -Directory $dest -ExpectedNames $names -SteamBuildId $steamBuildId -GameVersion $gameVersion -DotNet $DotNet -Tool $tool)
        if ($violations.Count -gt 0) {
            throw ("The stub repo folder failed its check; nothing committed:" + [Environment]::NewLine + ($violations -join [Environment]::NewLine))
        }
    } catch {
        # Any failure before the commit puts the clone back as it was (the old folder, for a revision), so a rerun starts clean.
        if (Test-Path -LiteralPath $dest) { Remove-Item -LiteralPath $dest -Recurse -Force }
        if ($replacing) { & git -C $RepoDir restore --staged --worktree -- "builds/$steamBuildId" *> $null }
        throw
    }
    Invoke-Native 'git add' { git -C $RepoDir add -- "builds/$steamBuildId" } | Out-Null
    $verb = $(if ($replacing) { "Reference stubs revision $tag" } else { 'Reference stubs' })
    & git -C $RepoDir diff --cached --quiet -- "builds/$steamBuildId"
    $staged = ($LASTEXITCODE -ne 0)
    # A revision rerun after a failed tag push finds the same stubs already committed: it only adds the missing tag.
    if ($staged -or -not $replacing) {
        Invoke-Native 'git commit' { git -C $RepoDir commit -m "$verb for SE2 Steam build $steamBuildId ($gameVersion)" } | Out-Null
    }
    # The tag is new on the remote (checked above). A local leftover of it from a failed push is dropped locally only.
    # Nothing is ever forced: no tag -f, no +refspec, no --force.
    & git -C $RepoDir rev-parse -q --verify "refs/tags/$tag" *> $null
    if ($LASTEXITCODE -eq 0) { Invoke-Native 'git tag -d' { git -C $RepoDir tag -d $tag } | Out-Null }
    Invoke-Native 'git tag' { git -C $RepoDir tag -a $tag -m "SE2 Steam build $steamBuildId ($gameVersion) reference stubs ($tag)" } | Out-Null
    Invoke-Native 'git push' { git -C $RepoDir push origin "HEAD:refs/heads/$Branch" } | Out-Null
    Invoke-Native 'git push tag' { git -C $RepoDir push origin "refs/tags/${tag}:refs/tags/$tag" } | Out-Null
    Write-Host "Pushed builds/$steamBuildId and tag $tag to $RepoUrl$(if ($replacing) { ' (stub revision; earlier tags unchanged)' })."
} finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue -WhatIf:$false }
}
