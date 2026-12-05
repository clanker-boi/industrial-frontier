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
     SHA256SUMS.txt), zips it as IndustrialFrontier-<mod>-se2-<game>.zip and writes <zip>.sha256.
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
. (Join-Path $PSScriptRoot 'SE2.PlayerPackage.ps1')
if (-not $PackageTemplateDir) { $PackageTemplateDir = Join-Path $repo 'packaging/player' }
function Invoke-Native([string]$What, [scriptblock]$Command) {
    $output = @(& $Command | ForEach-Object { "$_" })
    if ($LASTEXITCODE -ne 0) { throw "$What failed (exit $LASTEXITCODE): $($output -join [Environment]::NewLine)" }
    return $output
}

if ($Tag -cnotmatch '^v(?<mod>\d+\.\d+\.\d+)$') { throw "Release tag '$Tag' is not vMAJOR.MINOR.PATCH." }
$modVersion = $Matches['mod']
$pin = Get-IFReleaseGamePin $repo
$steamBuildId = [string]$pin.steamBuildId
$gameVersion = [string]$pin.gameVersion
$names = @(Get-IFGameReferenceList $repo)
$sourceCommit = (Invoke-Native 'git rev-parse' { git -C $repo rev-parse HEAD }) | Select-Object -First 1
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
    $project = Join-Path $repo 'src/IndustrialFrontier.SE2.Plugin/IndustrialFrontier.SE2.Plugin.csproj'
    Push-Location $repo
    try {
        Invoke-Native 'Player build against the reference stubs' {
            & $DotNet build $project -c Player '-p:IFReferenceStubs=true' "-p:Game2Dir=$RefStubDir" "-p:IFSteamBuild=$steamBuildId" '-p:ContinuousIntegrationBuild=true' -o $build --no-incremental -nologo -v q
        } | Out-Null
    } finally { Pop-Location }

    # ---- 3. Plugin metadata ----------------------------------------------------------------------------------------
    $policy = Join-Path $work 'policy'
    Invoke-Native 'Building the metadata reader' { & $DotNet build (Join-Path $repo 'tests/IndustrialFrontier.AssemblyPolicy/IndustrialFrontier.AssemblyPolicy.csproj') -c Release -nologo -v q -o $policy } | Out-Null
    $dump = ((Invoke-Native 'Reading plugin metadata' { & $DotNet (Join-Path $policy 'IndustrialFrontier.AssemblyPolicy.dll') (Join-Path $build 'IndustrialFrontier.SE2.Plugin.dll') }) -join '') | ConvertFrom-Json
    function Metadata([string]$key) { @($dump.assemblyAttributes | Where-Object { $_.type -ceq 'System.Reflection.AssemblyMetadataAttribute' -and $_.arguments[0] -ceq $key } | ForEach-Object { [string]$_.arguments[1] }) }
    $problems = @()
    if ((@(Metadata 'IF.Flavor') -join ',') -cne 'player') { $problems += "IF.Flavor is '$(@(Metadata 'IF.Flavor') -join ',')', not 'player'." }
    $configuration = @($dump.assemblyAttributes | Where-Object { $_.type -ceq 'System.Reflection.AssemblyConfigurationAttribute' } | ForEach-Object { [string]$_.arguments[0] })
    if (($configuration -join ',') -cne 'Player') { $problems += "Configuration is '$($configuration -join ',')', not Player." }
    if (@($dump.assemblyAttributes | Where-Object { $_.type -ceq 'System.Runtime.CompilerServices.InternalsVisibleToAttribute' }).Count -gt 0) { $problems += 'The plugin carries InternalsVisibleTo.' }
    # R00.5 phase 6 embeds these from VRage.Core in Game2Dir (the stubs) and IFSteamBuild; both must equal the pin.
    $builtAgainst = @(Metadata 'IF.BuiltAgainstGame')
    if (($builtAgainst -join ',') -cne $gameVersion) { $problems += "IF.BuiltAgainstGame is '$($builtAgainst -join ',')', the pin is '$gameVersion'." }
    $steamMeta = @(Metadata 'IF.SteamBuild')
    if (($steamMeta -join ',') -cne $steamBuildId) { $problems += "IF.SteamBuild is '$($steamMeta -join ',')', the pin is '$steamBuildId'." }
    # Release guard (R00.5 phase 4, fail closed): see Get-IFReleaseReadinessViolations in SE2.PlayerPackage.ps1.
    $problems += @(Get-IFReleaseReadinessViolations $dump)
    if ($problems.Count -gt 0) { throw ("The Player plugin failed its metadata check:" + [Environment]::NewLine + (($problems | ForEach-Object { "  - $_" }) -join [Environment]::NewLine)) }

    # ---- 4. Package ------------------------------------------------------------------------------------------------
    foreach ($required in @('launch.cmd', 'README.txt')) {
        if (-not (Test-Path -LiteralPath (Join-Path $PackageTemplateDir $required) -PathType Leaf)) {
            throw "The player package needs $required from $PackageTemplateDir (R00.5 phase 7, release tooling). It is not in this source tree yet."
        }
    }
    $stage = Join-Path $work 'package'
    New-Item -ItemType Directory -Path $stage | Out-Null
    foreach ($dll in @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll')) { Copy-Item -LiteralPath (Join-Path $build $dll) -Destination $stage }
    foreach ($name in @('launch.cmd', 'README.txt', 'Launch-IndustrialFrontier.ps1', 'NOTICE.txt')) {
        $path = Join-Path $PackageTemplateDir $name
        if (Test-Path -LiteralPath $path -PathType Leaf) { Copy-Item -LiteralPath $path -Destination $stage }
    }
    Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination (Join-Path $stage 'LICENSE.txt')
    $schema = 1
    $codec = Join-Path $repo 'src/IndustrialFrontier.Core/WorldLedgerCodec.cs'
    if ((Get-Content -LiteralPath $codec -Raw) -match 'public\s+const\s+int\s+Version\s*=\s*(\d+)') { $schema = [int]$Matches[1] }
    $packageFiles = @(Get-ChildItem -LiteralPath $stage -File | Sort-Object Name)
    $info = [ordered]@{
        schemaVersion = 2
        kind = 'se2-plugin'
        flavor = 'player'
        modVersion = $modVersion
        sourceCommit = $sourceCommit
        sourceTag = $Tag
        game = [ordered]@{ appId = 1133870; steamBuildId = $steamBuildId; builtAgainst = $gameVersion; minimum = $gameVersion; testedOn = @($gameVersion) }
        runtime = [ordered]@{ tfm = 'net9.0' }
        ledgerSchema = $schema
        files = @($packageFiles | ForEach-Object { [ordered]@{ name = $_.Name; sha256 = (Get-IFSha256Lower $_.FullName) } })
        # Built against the reference stubs, not a retail install: stubCompile passed, retailCompile not run.
        # playerSmoke stays not-run: a hosted runner cannot start the game.
        checks = [ordered]@{ packagePolicy = 'passed'; retailCompile = 'not-run'; stubCompile = 'passed'; playerSmoke = 'not-run' }
    }
    $utf8 = New-Object Text.UTF8Encoding($false)
    [IO.File]::WriteAllText((Join-Path $stage 'build-info.json'), ($info | ConvertTo-Json -Depth 6), $utf8)
    $sums = @(Get-ChildItem -LiteralPath $stage -File | Sort-Object Name | ForEach-Object { "$(Get-IFSha256Lower $_.FullName)  $($_.Name)" })
    [IO.File]::WriteAllText((Join-Path $stage 'SHA256SUMS.txt'), (($sums -join "`n") + "`n"), $utf8)
    $zipName = "IndustrialFrontier-$modVersion-se2-$gameVersion.zip"
    $zip = Join-Path $OutDir $zipName
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
    $checksum = "$zip.sha256"
    [IO.File]::WriteAllText($checksum, "$(Get-IFSha256Lower $zip)  $zipName`n", $utf8)

    # ---- 5. Existing player checks ---------------------------------------------------------------------------------
    & (Join-Path $repo 'tests/scripts/Test-PlayerBuild.ps1') -DotNet $DotNet
    $packageTest = Join-Path $repo 'tests/scripts/Test-PlayerPackage.ps1'
    if (-not (Test-Path -LiteralPath $packageTest -PathType Leaf)) { throw 'tests/scripts/Test-PlayerPackage.ps1 (R00.5 phase 2) is required before a release can be built.' }
    & $packageTest -Package $zip -Release -DotNet $DotNet

    Write-Host "Release package: $zipName"
    Write-Host "SHA-256: $(Get-IFSha256Lower $zip)"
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
