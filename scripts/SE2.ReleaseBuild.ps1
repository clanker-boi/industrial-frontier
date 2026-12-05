# R00.5 player release build and packaging, shared by the two release routes so they produce the same zip:
#   - scripts/Build-IFRelease.ps1   (hosted, .github/workflows/release.yml, against the private reference stubs);
#   - scripts/Publish-IFRelease.ps1 (owner-run local fallback, against the real local install, phase 7).
# Dot-source it. PowerShell 5.1 and 7. Writes only our own files; never copies, lists or prints a game folder.
# See docs/releases/R00.5-INSTALLABLE.md ("Package", "Release flow", "build-info.json").
. (Join-Path $PSScriptRoot 'SE2.PlayerPackage.ps1')

function Invoke-IFNative([string]$What, [scriptblock]$Command) {
    $output = @(& $Command | ForEach-Object { "$_" })
    if ($LASTEXITCODE -ne 0) { throw "$What failed (exit $LASTEXITCODE): $($output -join [Environment]::NewLine)" }
    return $output
}

# The commit a remote tag points to, from `git ls-remote <remote> refs/tags/<tag> refs/tags/<tag>^{}` output lines.
# An annotated tag lists its peeled commit as "<tag>^{}", which wins; a lightweight tag lists the commit directly.
# Returns $null when the remote has no such tag. Matches the exact ref names only (v1.0.0 is not v1.0.0-rc).
function Resolve-IFRemoteTagCommit([string[]]$Lines, [string]$Tag) {
    $direct = $null; $peeled = $null
    foreach ($line in @($Lines)) {
        if ($line -cnotmatch '^(?<sha>[0-9a-f]{40})\t(?<ref>\S+)\z') { continue }
        if ($Matches['ref'] -ceq "refs/tags/$Tag^{}") { $peeled = $Matches['sha'] }
        elseif ($Matches['ref'] -ceq "refs/tags/$Tag") { $direct = $Matches['sha'] }
    }
    if ($peeled) { return $peeled }
    return $direct
}

# WorldLedgerCodec.Version from the source tree: the ledger schema the build and build-info.json record.
function Get-IFLedgerSchemaVersion([string]$RepositoryRoot) {
    $codec = Join-Path $RepositoryRoot 'src/IndustrialFrontier.Core/WorldLedgerCodec.cs'
    if ((Get-Content -LiteralPath $codec -Raw) -match 'public\s+const\s+int\s+Version\s*=\s*(\d+)') { return [int]$Matches[1] }
    throw 'Cannot read WorldLedgerCodec.Version from the source tree.'
}

# Builds the Player plugin, deterministic, into $OutputDir. -ReferenceStubs builds against metadata-only stubs
# (IFReferenceStubs=true); otherwise $Game2Dir is the real local Game2 folder. Every IF* property that reaches the
# plugin's metadata is passed on the command line (global properties beat environment variables and project
# defaults), so the release metadata comes from the caller, never from the environment.
function Invoke-IFPlayerReleaseBuild {
    param(
        [Parameter(Mandatory = $true)][string]$RepositoryRoot,
        [Parameter(Mandatory = $true)][string]$Game2Dir,
        [Parameter(Mandatory = $true)][string]$SteamBuildId,
        [Parameter(Mandatory = $true)][string]$GameVersion,
        [Parameter(Mandatory = $true)][string]$ModVersion,
        [Parameter(Mandatory = $true)][string]$OutputDir,
        [string]$DotNet = 'dotnet',
        [switch]$ReferenceStubs
    )
    $project = Join-Path $RepositoryRoot 'src/IndustrialFrontier.SE2.Plugin/IndustrialFrontier.SE2.Plugin.csproj'
    # The tag names the version; the source must already say the same (the global property must not rename a build).
    $versionProps = Get-Content -LiteralPath (Join-Path $RepositoryRoot 'src/IndustrialFrontier.SE2.Plugin/PluginVersion.props') -Raw
    if ($versionProps -notmatch '<IFModVersion>([^<]*)</IFModVersion>' -or $Matches[1] -cne $ModVersion) { throw "PluginVersion.props IFModVersion is not $ModVersion; bump it in the source before tagging." }
    $arguments = @('build', $project, '-c', 'Player')
    if ($ReferenceStubs) { $arguments += '-p:IFReferenceStubs=true' } else { $arguments += '-p:IFReferenceStubs=false' }
    $arguments += @("-p:Game2Dir=$Game2Dir", "-p:IFSteamBuild=$SteamBuildId", "-p:IFBuiltAgainstGame=$GameVersion", "-p:IFTestedOnGame=$GameVersion",
        "-p:IFModVersion=$ModVersion", "-p:IFLedgerSchema=$(Get-IFLedgerSchemaVersion $RepositoryRoot)",
        '-p:ContinuousIntegrationBuild=true', '-noAutoResponse', '-o', $OutputDir, '--no-incremental', '-nologo', '-v', 'q')
    $what = if ($ReferenceStubs) { 'Player build against the reference stubs' } else { 'Player build against the local install' }
    Push-Location $RepositoryRoot
    try { Invoke-IFNative $what { & $DotNet @arguments } | Out-Null } finally { Pop-Location }
    return (Join-Path $OutputDir 'IndustrialFrontier.SE2.Plugin.dll')
}

# Release metadata of a built plugin (a tests/IndustrialFrontier.AssemblyPolicy dump): IF.Flavor=player,
# configuration Player, no InternalsVisibleTo, and the phase 6 game identity equal to the build's game. The
# phase 4 release-readiness marker is separate: Get-IFReleaseReadinessViolations in SE2.PlayerPackage.ps1.
function Get-IFPluginReleaseMetadataProblems($Dump, [string]$GameVersion, [string]$SteamBuildId, [string]$GameLabel = 'the pin') {
    $problems = @()
    $flavor = @(Get-IFAssemblyMetadataValues $Dump 'IF.Flavor')
    if (($flavor -join ',') -cne 'player') { $problems += "IF.Flavor is '$($flavor -join ',')', not 'player'." }
    $configuration = @($Dump.assemblyAttributes | Where-Object { $_.type -ceq 'System.Reflection.AssemblyConfigurationAttribute' } | ForEach-Object { [string]$_.arguments[0] })
    if (($configuration -join ',') -cne 'Player') { $problems += "Configuration is '$($configuration -join ',')', not Player." }
    if (@($Dump.assemblyAttributes | Where-Object { $_.type -ceq 'System.Runtime.CompilerServices.InternalsVisibleToAttribute' }).Count -gt 0) { $problems += 'The plugin carries InternalsVisibleTo.' }
    $builtAgainst = @(Get-IFAssemblyMetadataValues $Dump 'IF.BuiltAgainstGame')
    if (($builtAgainst -join ',') -cne $GameVersion) { $problems += "IF.BuiltAgainstGame is '$($builtAgainst -join ',')', $GameLabel is '$GameVersion'." }
    $steamMeta = @(Get-IFAssemblyMetadataValues $Dump 'IF.SteamBuild')
    if (($steamMeta -join ',') -cne $SteamBuildId) { $problems += "IF.SteamBuild is '$($steamMeta -join ',')', $GameLabel is '$SteamBuildId'." }
    return @($problems)
}

# The files of the player package that come from the source tree (packaging/player), in package order.
$script:IFPlayerTemplateRequired = @('launch.cmd', 'README.txt')
$script:IFPlayerTemplateOptional = @('Launch-IndustrialFrontier.ps1', 'NOTICE.txt')

# Stages, zips and checksums the player package. $Checks is the build-info "checks" object (ordered). Returns the
# zip path, its .sha256 path and the zip name. $OutDir must exist; the zip is IndustrialFrontier-<mod>-se2-<game>.zip.
function New-IFPlayerReleasePackage {
    param(
        [Parameter(Mandatory = $true)][string]$RepositoryRoot,
        [Parameter(Mandatory = $true)][string]$BuildDir,
        [Parameter(Mandatory = $true)][string]$TemplateDir,
        [Parameter(Mandatory = $true)][string]$StageDir,
        [Parameter(Mandatory = $true)][string]$OutDir,
        [Parameter(Mandatory = $true)][string]$ModVersion,
        [Parameter(Mandatory = $true)][string]$Tag,
        [Parameter(Mandatory = $true)][string]$SourceCommit,
        [Parameter(Mandatory = $true)][string]$SteamBuildId,
        [Parameter(Mandatory = $true)][string]$GameVersion,
        [Parameter(Mandatory = $true)]$Checks,
        # Publish-IFRelease.ps1 -WhatIf: records "dryRun": true, which Test-PlayerPackage.ps1 -Release refuses.
        [switch]$DryRun
    )
    foreach ($required in $script:IFPlayerTemplateRequired) {
        if (-not (Test-Path -LiteralPath (Join-Path $TemplateDir $required) -PathType Leaf)) {
            throw "The player package needs $required from $TemplateDir (R00.5 phase 7, release tooling). It is not in this source tree yet."
        }
    }
    if (Test-Path -LiteralPath $StageDir) { throw "Stage folder already exists: $StageDir" }
    New-Item -ItemType Directory -Path $StageDir | Out-Null
    foreach ($dll in @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll')) { Copy-Item -LiteralPath (Join-Path $BuildDir $dll) -Destination $StageDir }
    foreach ($name in @($script:IFPlayerTemplateRequired + $script:IFPlayerTemplateOptional)) {
        $path = Join-Path $TemplateDir $name
        if (Test-Path -LiteralPath $path -PathType Leaf) { Copy-Item -LiteralPath $path -Destination $StageDir }
    }
    Copy-Item -LiteralPath (Join-Path $RepositoryRoot 'LICENSE') -Destination (Join-Path $StageDir 'LICENSE.txt')
    $schema = Get-IFLedgerSchemaVersion $RepositoryRoot
    $packageFiles = @(Get-ChildItem -LiteralPath $StageDir -File | Sort-Object Name)
    $info = [ordered]@{
        schemaVersion = 2
        kind = 'se2-plugin'
        flavor = 'player'
        modVersion = $ModVersion
        sourceCommit = $SourceCommit
        sourceTag = $Tag
        game = [ordered]@{ appId = 1133870; steamBuildId = $SteamBuildId; builtAgainst = $GameVersion; minimum = $GameVersion; testedOn = @($GameVersion) }
        runtime = [ordered]@{ tfm = 'net9.0' }
        ledgerSchema = $schema
        files = @($packageFiles | ForEach-Object { [ordered]@{ name = $_.Name; sha256 = (Get-IFSha256 $_.FullName) } })
        checks = $Checks
    }
    if ($DryRun) { $info['dryRun'] = $true }
    $utf8 = New-Object Text.UTF8Encoding($false)
    [IO.File]::WriteAllText((Join-Path $StageDir 'build-info.json'), ($info | ConvertTo-Json -Depth 6), $utf8)
    $sums = @(Get-ChildItem -LiteralPath $StageDir -File | Sort-Object Name | ForEach-Object { "$(Get-IFSha256 $_.FullName)  $($_.Name)" })
    [IO.File]::WriteAllText((Join-Path $StageDir 'SHA256SUMS.txt'), (($sums -join "`n") + "`n"), $utf8)
    $zipName = "IndustrialFrontier-$ModVersion-se2-$GameVersion.zip"
    $zip = Join-Path $OutDir $zipName
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($StageDir, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
    $checksum = "$zip.sha256"
    [IO.File]::WriteAllText($checksum, "$(Get-IFSha256 $zip)  $zipName`n", $utf8)
    return [pscustomobject]@{ Zip = $zip; Checksum = $checksum; ZipName = $zipName }
}
