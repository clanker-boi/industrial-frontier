# Hosted/static safety tests for the default-off ledger session component and its test-only
# driver. No game DLL, SE2 installation or external device needed. PowerShell 5.1 and 7 compatible.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
function ReadText([string]$path) { Get-Content -LiteralPath (Join-Path $repo $path) -Raw }
function AssertTrue([bool]$ok, [string]$why) { if (-not $ok) { throw $why } }

foreach ($dir in @('src/IndustrialFrontier.SE2.Plugin', 'src/IndustrialFrontier.SE2.LedgerDriver')) {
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

AssertTrue ($normal -notmatch 'SessionMarker|LedgerDriver|Playtest') 'The production plugin must not reference probes or the test driver.'
AssertTrue ($normal -match 'Game2Dir' -and $normal -match '<Private>false</Private>') 'Game references come only from Game2Dir and are never copied.'
AssertTrue ($builder -match '(?m)^namespace IndustrialFrontier\.SE2\.Plugin;' -and
    $builder -match 'public sealed class IndustrialFrontierLedgerObjectBuilder : ISerializable' -and
    $normal -notmatch '<AssemblyName') 'The ledger object builder type and assembly names are frozen.'
AssertTrue ($component -match 'if \(!LedgerRuntime\.Enabled \|\| sessionBuilder is null \|\| !sessionBuilder\.IsServer\) return;') 'Default off and server only: the indexer adds nothing without opt-in.'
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
AssertTrue ($build.Contains("`$names = @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll', 'IndustrialFrontier.SE2.LedgerDriver.dll')")) 'Exactly the three allowlisted DLLs may be staged.'
AssertTrue ($build -match 'Unknown dependency') 'Any other built DLL must abort packaging.'
AssertTrue ($build -notmatch 'Start-Process|Process\]::Start|Test-SE2Lifecycle|Test-DeviceWindow') 'Build script must never launch game.'
Write-Host 'PASS: ledger plugin static safety checks.'
