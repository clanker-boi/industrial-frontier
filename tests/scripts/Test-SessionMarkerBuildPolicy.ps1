# Hosted/static safety tests for the opt-in SessionMarker probe. No game DLL, SE2
# installation or external device needed. PowerShell 5.1 and 7 compatible.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
function ReadText([string]$path) { Get-Content -LiteralPath (Join-Path $repo $path) -Raw }
function AssertTrue([bool]$ok, [string]$why) { if (-not $ok) { throw $why } }

$projectDir = Join-Path $repo 'src/IndustrialFrontier.SE2.SessionMarker'
$sources = @(Get-ChildItem -LiteralPath $projectDir -File -Recurse |
    Where-Object { ($_.Extension -eq '.cs' -or $_.Extension -eq '.csproj') -and $_.FullName -notmatch '[\\/](obj|bin)[\\/]' })
AssertTrue ($sources.Count -ge 6) 'SessionMarker sources missing.'
foreach ($source in $sources) {
    $text = Get-Content -LiteralPath $source.FullName -Raw
    AssertTrue ($text -notmatch 'HarmonyLib|Lib\.Harmony|0Harmony|MonoMod|PackageReference|ProjectReference') "No patching library, package or project dependency allowed: $($source.Name)"
}
$csproj = ReadText 'src/IndustrialFrontier.SE2.SessionMarker/IndustrialFrontier.SE2.SessionMarker.csproj'
$plugin = ReadText 'src/IndustrialFrontier.SE2.SessionMarker/SessionMarkerPlugin.cs'
$config = ReadText 'src/IndustrialFrontier.SE2.SessionMarker/SessionMarkerConfig.cs'
$indexer = ReadText 'src/IndustrialFrontier.SE2.SessionMarker/SessionMarkerIndexer.cs'
$component = ReadText 'src/IndustrialFrontier.SE2.SessionMarker/SessionMarkerComponent.cs'
$metadata = ReadText 'src/IndustrialFrontier.SE2.SessionMarker/AssemblyMetadata.cs'
$build = ReadText 'scripts/Build-SE2SessionMarker.ps1'
$normal = ReadText 'src/IndustrialFrontier.SE2.Plugin/IndustrialFrontier.SE2.Plugin.csproj'

AssertTrue ($normal -notmatch 'SessionMarker') 'The normal plugin must not reference the session marker.'
AssertTrue ($csproj -match 'Game2Dir' -and $csproj -match '<Private>false</Private>') 'Game references come only from the uncommitted Game2Dir property and are never copied.'
AssertTrue ($plugin -match 'IF_R00_MARKER_CONFIG') 'Probe needs explicit opt-in.'
AssertTrue ($plugin -match 'if \(cfg is null\) return;') 'A guard mismatch must do nothing at all.'
AssertTrue ($config -match 'disposable\.marker' -and $config -match 'se2-playtests' -and $config -match 'starts\.Length == 1') 'Private disposable run guards required.'
AssertTrue ($config -match 'HasReparseAncestor\(appData\)' -and $config -match 'HasReparseAncestor\(reportFile\)' -and $config -match 'HasReparseAncestor\(disposableMarker\)') 'Linked private paths must be rejected.'
AssertTrue ($indexer -match 'ISessionConfigurator' -and $indexer -match 'if \(!isServer\) return;') 'Only the server session is configured.'
AssertTrue ($indexer -match 'if \(cfg is null \|\| sessionBuilder is null\) return;') 'Without opt-in ConfigureSession adds nothing.'
AssertTrue ($component -match '\[Init\]' -and $component -match '\[Serializer\]') 'Component needs native load/save entry points.'
AssertTrue ($component -notmatch '\bInventoryComponent\b|\bPlayerCreditsData\b|\bTransferBy') 'No inventory or payment access in marker.'
AssertTrue ($metadata -match '\[assembly: IndexMetadata\]' -and $metadata -match 'ModuleMetadataIndexers' -and
    $metadata -match 'ModuleCustomSerializers' -and $metadata -match 'typeof\(IndexedComponentAttribute\)' -and
    $metadata -match '\[assembly: Bundle\(' -and $metadata -match '"SpaceEngineers2"') 'Metadata index entries required.'
AssertTrue ($build -match 'clean exact checkout' -and $build -match 'Get-SE2StagePath') 'Compile-only staging must require a clean source outside the game.'
AssertTrue ($build.Contains('(Get-SE2PreparedIdentity $currentBuild) -cne (Get-SE2PreparedIdentity $gameIdentity)')) 'Compare the stable game identity across compilation.'
AssertTrue ($build -match "\`$names = @\('IndustrialFrontier\.SE2\.SessionMarker\.dll'\)") 'Exactly one project DLL may be staged.'
$trigger = ReadText 'src/IndustrialFrontier.SE2.SessionMarker/SessionMarkerSaveTrigger.cs'
AssertTrue ($csproj -match 'Include="\.\./IndustrialFrontier\.SE2\.Playtest/DisposableSave\.cs"' -and
    $build.Contains("'src/IndustrialFrontier.SE2.Playtest/DisposableSave.cs'")) 'The shared EDGE-003 save entry must be linked verbatim and scanned by the build guard.'
AssertTrue ($trigger -match 'DisposableSave\.Schedule' -and $trigger -match 'FailureSaveInProgress' -and $trigger -match 'done\.Exists == true') 'Run A save reuses the disposable-save acceptance rule.'
AssertTrue ($config -match 'IsRunBoundStart' -and $config -match '"IF-R00-" \+ runId\.ToString\("N"\)') 'The save name and reload start must be bound to the run directory.'
AssertTrue ($build -notmatch 'Start-Process|Process\]::Start|Test-SE2Lifecycle|Test-DeviceWindow') 'Build script must never launch game.'
Write-Host 'PASS: isolated session marker static safety checks.'
