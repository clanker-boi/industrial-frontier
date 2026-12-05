# Hosted/static safety tests for the default-off ledger session component and its test-only
# driver. No game DLL, SE2 installation or external device needed. PowerShell 5.1 and 7 compatible.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
function ReadText([string]$path) { Get-Content -LiteralPath (Join-Path $repo $path) -Raw }
function AssertTrue([bool]$ok, [string]$why) { if (-not $ok) { throw $why } }
. (Join-Path $repo 'scripts/SE2.Common.ps1')
. (Join-Path $repo 'scripts/SE2.SaveGuard.ps1')
. (Join-Path $repo 'scripts/SE2.PreparedBuild.ps1')
. (Join-Path $repo 'scripts/SE2.LedgerSmoke.ps1')

foreach ($dir in @('src/IndustrialFrontier.SE2.Plugin', 'src/IndustrialFrontier.SE2.LedgerDriver', 'src/IndustrialFrontier.SE2.SaveProbe')) {
    $sources = @(Get-ChildItem -LiteralPath (Join-Path $repo $dir) -File -Recurse |
        Where-Object { ($_.Extension -eq '.cs' -or $_.Extension -eq '.csproj') -and $_.FullName -notmatch '[\\/](obj|bin)[\\/]' })
    AssertTrue ($sources.Count -ge 3) "Ledger sources missing in $dir."
    foreach ($source in $sources) {
        $text = Get-Content -LiteralPath $source.FullName -Raw
        AssertTrue ($text -notmatch 'HarmonyLib|Lib\.Harmony|0Harmony|MonoMod|PackageReference') "No patching library or package allowed: $($source.Name)"
    }
}
$normal = ReadText 'src/IndustrialFrontier.SE2.Plugin/IndustrialFrontier.SE2.Plugin.csproj'
$driverProject = ReadText 'src/IndustrialFrontier.SE2.LedgerDriver/IndustrialFrontier.SE2.LedgerDriver.csproj'
$metadata = ReadText 'src/IndustrialFrontier.SE2.Plugin/AssemblyMetadata.cs'
$component = ReadText 'src/IndustrialFrontier.SE2.Plugin/LedgerSessionComponent.cs'
$builder = ReadText 'src/IndustrialFrontier.SE2.Plugin/IndustrialFrontierLedgerObjectBuilder.cs'
$driver = ReadText 'src/IndustrialFrontier.SE2.LedgerDriver/LedgerDriverPlugin.cs'
$config = ReadText 'src/IndustrialFrontier.SE2.LedgerDriver/LedgerDriverConfig.cs'
$build = ReadText 'scripts/Build-SE2Ledger.ps1'
$productionBuild = ReadText 'scripts/Build-SE2.ps1'

$normalProject = [xml]$normal
$dependencyNodes = $normalProject.SelectNodes('//ProjectReference | //Reference | //Compile')
AssertTrue (@($dependencyNodes | Where-Object { $_.GetAttribute('Include') -match 'SessionMarker|LedgerDriver|Playtest' }).Count -eq 0) 'The production plugin must not reference probes or the test driver.'
$gameReference = $normalProject.SelectSingleNode('//Reference[@Include="@(GameAssembly)"]')
AssertTrue ($gameReference.HintPath -ceq '$(Game2Dir)/%(Identity).dll' -and $gameReference.Private -ceq 'false') 'Game references come only from Game2Dir and are never copied.'
$gameReferences = @($normalProject.SelectNodes('//GameAssembly') | ForEach-Object { $_.Include.Split(';') })
$fingerprintNames = Get-SE2AssemblyNames
foreach ($name in @('VRage.UI', 'VRage.UI.Shared', 'VRage.Input', 'Avalonia.Base', 'Avalonia.Controls')) {
    AssertTrue ($name -cin $gameReferences -and $name -cin $fingerprintNames) "Compile-only UI reference and fingerprint required: $name."
}
AssertTrue ($builder -match '(?m)^namespace IndustrialFrontier\.SE2\.Plugin;' -and
    $builder -match 'public sealed class IndustrialFrontierLedgerObjectBuilder : ISerializable' -and
    $normal -notmatch '<AssemblyName') 'The ledger object builder type and assembly names are frozen.'
AssertTrue ($component.Contains('if (sessionBuilder is null || !sessionBuilder.IsServer) return;') -and $component.Contains('if (!LedgerRuntime.ServerSessionConfiguring(sessionBuilder, out var reason)) return;')) 'Server only, and per-world opt-in (phase 4): configure declares only for an armed Enable or the Dev driver; a saved entry declares later.'
AssertTrue ($component -match '\[Init\]' -and $component -match '\[Serializer\]' -and $component -match 'OnSessionLoaded') 'Component needs native load, ready and save entry points.'
AssertTrue ($component -notmatch '\bInventoryComponent\b|\bPlayerCreditsData\b|\bTransferBy') 'No inventory or payment access in the ledger component.'
AssertTrue ($metadata -match '\[assembly: IndexMetadata\]' -and $metadata -match 'ModuleMetadataIndexers' -and
    $metadata -match 'ModuleCustomSerializers' -and $metadata -match 'ModuleCustomCloners' -and
    $metadata -match 'typeof\(IndexedComponentAttribute\)' -and $metadata -match 'typeof\(WithLifetimeAdapterAttribute\)' -and
    $metadata -match 'typeof\(HasSerializableMetadataAttribute\)' -and
    $metadata -match '\[assembly: Bundle\(' -and $metadata -match '"SpaceEngineers2"') 'Metadata index entries required.'
AssertTrue ($driver -match 'IF_R00_LEDGER_CONFIG' -and $driver -match 'if \(cfg is null\) return;') 'The driver needs explicit opt-in and does nothing on a guard mismatch.'
AssertTrue ($config -match 'disposable\.marker' -and $config -match 'se2-playtests' -and $config -match 'starts\.Length == 1' -and
    $config -match 'HasReparseAncestor\(appData\)' -and $config -match 'HasReparseAncestor\(reportFile\)') 'Private disposable run guards required.'
AssertTrue ($driverProject -match 'Include="\.\./IndustrialFrontier\.SE2\.Playtest/DisposableSave\.cs"' -and
    $driverProject -match 'Include="\.\./IndustrialFrontier\.SE2\.SessionMarker/SessionMarkerSaveTrigger\.cs"') 'The proven save entry and trigger are linked verbatim.'
AssertTrue ($build -match 'clean exact checkout' -and $build -match 'Get-SE2StagePath') 'Compile-only staging must require a clean source outside the game.'
AssertTrue ($build.Contains('(Get-SE2PreparedIdentity $currentBuild) -cne (Get-SE2PreparedIdentity $gameIdentity)')) 'Compare the stable game identity across compilation.'
AssertTrue ($build.Contains("`$names = @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll', 'IndustrialFrontier.SE2.LedgerDriver.dll', 'IndustrialFrontier.SE2.SaveProbe.dll')")) 'Exactly the four allowlisted DLLs may be staged.'
AssertTrue ($build.Contains("'src/IndustrialFrontier.SE2.SaveProbe'")) 'The save probe sources are scanned for patching libraries and packages too.'
# PlayerLateDeclare save probe: standalone (no project reference, so it loads beside the Player plugin), Dev only,
# guarded like the driver, and it saves only the run-own world it was launched on. It declares and registers nothing.
$saveProbeProject = ReadText 'src/IndustrialFrontier.SE2.SaveProbe/IndustrialFrontier.SE2.SaveProbe.csproj'
$saveProbeConfig = ReadText 'src/IndustrialFrontier.SE2.SaveProbe/SaveProbeConfig.cs'
$saveProbePlugin = ReadText 'src/IndustrialFrontier.SE2.SaveProbe/SaveProbePlugin.cs'
AssertTrue ($saveProbeProject -notmatch 'ProjectReference|PackageReference' -and $saveProbeProject.Contains("'`$(Configuration)' != 'Dev'") -and
    $saveProbeProject -match 'Include="\.\./IndustrialFrontier\.SE2\.Playtest/DisposableSave\.cs"' -and
    $saveProbeProject -match 'Include="\.\./IndustrialFrontier\.SE2\.SessionMarker/SessionMarkerSaveTrigger\.cs"') 'The save probe is standalone, Dev only, and links the proven save entry and trigger.'
AssertTrue (-not (Test-Path -LiteralPath (Join-Path $repo 'src/IndustrialFrontier.SE2.SaveProbe/AssemblyMetadata.cs')) -and
    $saveProbePlugin -notmatch 'WithComponent|\bSessionComponent\b|CustomSerializer|ISessionConfigurator|MetadataIndexer') 'The save probe must declare no component, indexer or serializer.'
AssertTrue ($saveProbePlugin -match 'IF_R00_SAVE_PROBE_CONFIG' -and $saveProbePlugin -match 'if \(cfg is null\) return;') 'The save probe needs explicit opt-in and does nothing on a guard mismatch.'
AssertTrue ($saveProbeConfig -match 'disposable\.marker' -and $saveProbeConfig -match 'se2-playtests' -and $saveProbeConfig -match 'starts\.Length == 1' -and
    $saveProbeConfig.Contains('starts[0] == "-start:" + own') -and -not $saveProbeConfig.Contains('"-startContent:EmptyWorld"') -and
    $saveProbeConfig -match 'HasReparseAncestor\(appData\)' -and $saveProbeConfig -match 'HasReparseAncestor\(reportFile\)') 'The save probe saves only the run-own loaded world, in place.'
AssertTrue ($productionBuild.Contains("`$files = @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll')")) 'Production staging must contain the plugin and Core only.'
AssertTrue ($build -match 'Unknown dependency') 'Any other built DLL must abort packaging.'
AssertTrue ($build -notmatch 'Start-Process|Process\]::Start|Test-SE2Lifecycle|Test-DeviceWindow') 'Build script must never launch game.'

# A matching build report and hash must never let engine DLLs through the retail loader.
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('if-ledger-stage-' + [Guid]::NewGuid().ToString('N'))
$deploy = Join-Path $fixture 'deploy'
$target = Join-Path $fixture 'target'
$manifestPath = Join-Path $fixture 'ledger-build-info.json'
try {
    New-Item -ItemType Directory -Path $deploy, $target | Out-Null
    $source = 'a' * 40
    $game = [ordered]@{ appId = '1133870'; steamBuildId = 'synthetic'; runtime = @{ tfm = 'net9.0' }
        assemblies = @(@{ file = 'VRage.UI.dll'; sha256 = 'B' * 64 }) }
    $manifest = [ordered]@{ schema = 1; kind = 'compile-only-ledger-plugin'; sourceRevision = $source; sourceDirty = $false
        noLaunch = $true; package = $null; game = $game; plugins = $script:SE2LedgerPlugins }
    foreach ($engineDll in @('Avalonia.Controls.dll', 'VRage.UI.dll', 'Game2.Client.dll')) {
        $manifest['files'] = @(foreach ($name in $script:SE2LedgerNames) {
            $actualName = if ($name -ceq 'IndustrialFrontier.Core.dll') { $engineDll } else { $name }
            $path = Join-Path $deploy $actualName
            'synthetic file' | Set-Content -LiteralPath $path
            @{ name = $actualName; sha256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
        })
        $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath
        $failure = try { Copy-SE2LedgerSmokeBuild $manifestPath $source (Get-SE2PreparedIdentity $game) $target | Out-Null }
            catch { $_.Exception.Message }
        AssertTrue ($failure -match 'ledger file allowlist' -and @(Get-ChildItem -LiteralPath $target).Count -eq 0) "The ledger loader must refuse and copy nothing for $engineDll."
        Remove-Item -LiteralPath (Join-Path $deploy $engineDll)
    }
    # An older pinned build (V2InV1's v1 build) has the three pre-SaveProbe DLLs: the v1 list stages it, the default list refuses it.
    Get-ChildItem -LiteralPath $deploy -File | Remove-Item
    $manifest['files'] = @(foreach ($name in $script:SE2LedgerNamesV1) {
        $path = Join-Path $deploy $name
        'synthetic file' | Set-Content -LiteralPath $path
        @{ name = $name; sha256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
    })
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath
    $failure = try { Copy-SE2LedgerSmokeBuild $manifestPath $source (Get-SE2PreparedIdentity $game) $target | Out-Null } catch { $_.Exception.Message }
    AssertTrue ($failure -match 'ledger file count' -and @(Get-ChildItem -LiteralPath $target).Count -eq 0) 'The default ledger list must refuse a three-DLL build.'
    $staged = @(Copy-SE2LedgerSmokeBuild $manifestPath $source (Get-SE2PreparedIdentity $game) $target -Names $script:SE2LedgerNamesV1)
    AssertTrue (($staged -join ';') -ceq ($script:SE2LedgerNamesV1 -join ';') -and @(Get-ChildItem -LiteralPath $target -File).Count -eq 3 -and
        -not (Test-Path -LiteralPath (Join-Path $target 'IndustrialFrontier.SE2.SaveProbe.dll'))) 'The v1 list must stage exactly the three pre-SaveProbe DLLs.'
    $failure = try { Copy-SE2LedgerSmokeBuild $manifestPath $source (Get-SE2PreparedIdentity $game) $target -Names @('IndustrialFrontier.Core.dll') | Out-Null } catch { $_.Exception.Message }
    AssertTrue ($failure -match 'ledger file list') 'Only the current or v1 ledger list is accepted.'
} finally {
    if (Test-Path -LiteralPath $fixture) {
        Get-ChildItem -LiteralPath $deploy, $target -File -ErrorAction SilentlyContinue | Remove-Item
        foreach ($path in @($manifestPath, $deploy, $target, $fixture)) {
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
        }
    }
}
Write-Host 'PASS: ledger plugin static safety checks.'
