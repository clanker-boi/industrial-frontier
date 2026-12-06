# Original synthetic layouts only. Run after building the headless solution.
param([string]$FixtureAssembly)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.Common.ps1')
function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}
function Assert-Throws([scriptblock]$Action, [string]$Expected) {
    $failure = $null
    try { & $Action | Out-Null } catch { $failure = $_.Exception.Message }
    Assert-True ($null -ne $failure -and $failure.Contains($Expected)) "Expected failure containing: $Expected; got: $failure"
}
foreach ($script in Get-ChildItem -LiteralPath (Join-Path $repo 'scripts') -Filter '*.ps1') {
    $tokens = $null
    $parseErrors = $null
    [Management.Automation.Language.Parser]::ParseFile($script.FullName, [ref]$tokens, [ref]$parseErrors) | Out-Null
    Assert-True ($parseErrors.Count -eq 0) "PowerShell parser errors: $($script.Name)"
}
$fixture = Join-Path $repo ('artifacts/script-fixtures/' + [Guid]::NewGuid().ToString('N'))
$steam = Join-Path $fixture 'Steam'
$library = Join-Path $fixture 'Second library with spaces'
$game = Join-Path $library 'steamapps/common/SE2 fixture'
$game2 = Join-Path $game 'Game2'
New-Item -ItemType Directory -Path (Join-Path $steam 'steamapps'), $game2 -Force | Out-Null
'Synthetic Steam client placeholder' | Set-Content -LiteralPath (Join-Path $steam 'steam.exe')
Assert-True ((Get-SE2SteamExecutable -SteamDir $steam) -eq (Join-Path $steam 'steam.exe')) 'Steam client discovery failed.'
Assert-Throws { Get-SE2SteamExecutable -SteamDir $fixture } 'Steam client not found'
$libraryVdf = $library.Replace('\', '\\')
('"libraryfolders" { "0" { "path" "' + $libraryVdf + '" } }') |
    Set-Content -LiteralPath (Join-Path $steam 'steamapps/libraryfolders.vdf')
$manifest = Join-Path $library 'steamapps/appmanifest_1133870.acf'
'"AppState" { "appid" "1133870" "installdir" "SE2 fixture" "buildid" "123456" }' |
    Set-Content -LiteralPath $manifest
'This is a test placeholder, never an executable.' |
    Set-Content -LiteralPath (Join-Path $game2 'SpaceEngineers2.exe')
$assembly = if ($FixtureAssembly) { [IO.Path]::GetFullPath($FixtureAssembly) } else {
    Join-Path $repo 'src/IndustrialFrontier.Core/bin/Release/net9.0/IndustrialFrontier.Core.dll'
}
foreach ($name in Get-SE2AssemblyNames) {
    Copy-Item -LiteralPath $assembly -Destination (Join-Path $game2 ($name + '.dll'))
}
'Synthetic unmanaged DLL placeholder' | Set-Content -LiteralPath (Join-Path $game2 'VRage.Fixture.Native.dll')
Assert-True (@(Get-SE2ManagedAssemblies -Game2Dir $game2).Count -eq 12) 'API indexing must include managed game assemblies only.'
'{"runtimeOptions":{"tfm":"net9.0","framework":{"name":"Microsoft.NETCore.App","version":"9.0.0"}}}' |
    Set-Content -LiteralPath (Join-Path $game2 'SpaceEngineers2.runtimeconfig.json')

$found = Resolve-SE2Installation -Game2Dir '' -SteamDir $steam
Assert-True ($found.Game2Dir -eq $game2) 'Secondary Steam library was not discovered.'
Assert-True ($found.SteamBuildId -eq '123456') 'Steam build ID was not captured.'
Assert-True ((Resolve-SE2Installation -Game2Dir $game).Game2Dir -eq $game2) 'Root directory normalization failed.'
Assert-True ((Resolve-SE2Installation -Game2Dir ($game2 + [IO.Path]::DirectorySeparatorChar)).Game2Dir -eq $game2) 'Trailing separator failed.'
Assert-Throws { Resolve-SE2Installation -Game2Dir $fixture } 'steamapps/common'
$report = Get-SE2BuildInfo -Installation $found
Assert-True ($report.assemblies.Count -eq 14) 'Expected all game and UI assembly metadata records.'
Assert-True ($report.runtime.tfm -eq 'net9.0') 'Expected installed runtime TFM.'
$json = $report | ConvertTo-Json -Depth 12
Assert-True (-not $json.Contains($fixture) -and -not $json.Contains($fixture.Replace('\', '\\'))) 'Report leaked local paths.'
Assert-True ($report.inGameValidation -eq 'not-run') 'Metadata must not claim runtime validation.'
Assert-Throws { Get-SE2StagePath -StageDir (Join-Path $game 'plugin') -GameRoot $game } 'inside the game'
Assert-Throws { Get-SE2StagePath -StageDir $game -GameRoot $game } 'inside the game'
Assert-Throws { Get-SE2StagePath -StageDir $fixture -GameRoot $game } 'must be new'
$stage = Join-Path $fixture 'safe-stage'
Assert-True ((Get-SE2StagePath -StageDir $stage -GameRoot $game) -eq $stage) 'Safe stage rejected.'
$link = Join-Path $fixture 'redirect'
$linkType = if ($env:OS -eq 'Windows_NT') { 'Junction' } else { 'SymbolicLink' }
New-Item -ItemType $linkType -Path $link -Target $game | Out-Null
Assert-Throws { Get-SE2StagePath -StageDir (Join-Path $link 'plugin') -GameRoot $game } 'link or junction'
Assert-Throws { Get-SE2StagePath -StageDir (Join-Path $game 'plugin') -GameRoot $link } 'link or junction'
$savedProfile = $env:USERPROFILE
try {
    $env:USERPROFILE = $null
    Assert-Throws { & (Join-Path $repo 'scripts/Build-SE2.ps1') -Game2Dir $game2 -StageDir (Join-Path $game 'plugin') } 'inside the game'
} finally { $env:USERPROFILE = $savedProfile }
$log = Join-Path $fixture 'lifecycle-fixture.log'
@(
    '2026-12-01T12:00:00Z Plugin constructed; runtime 9.0.0; PID 123.'
    '2026-12-01T12:00:01Z Engine callback reached; game assembly 1.2.3.4.'
    '2026-12-01T12:00:02Z Client session attached.'
    '2026-12-01T12:00:03Z Server candidate attached (authority not verified).'
    '2026-12-01T12:00:04Z Client session detached.'
    '2026-12-01T12:00:05Z Server candidate detached.'
    '2026-12-01T12:00:06Z Session probe failed: ExampleException: PRIVATE-PATH-OR-CONTENT'
    '2026-12-01T12:00:07Z Plugin disposed.'
) | Set-Content -LiteralPath $log
$summaryJson = & (Join-Path $repo 'scripts/Collect-SE2Diagnostics.ps1') -PluginLog $log
$summary = $summaryJson | ConvertFrom-Json
Assert-True ($summary.counts.engineCallback -eq 1 -and $summary.counts.clientDetached -eq 1) 'Lifecycle counts failed.'
Assert-True ($summary.counts.probeFailure -eq 1) 'Error evidence was lost.'
Assert-True (-not $summaryJson.Contains('PRIVATE-PATH-OR-CONTENT')) 'Summary leaked exception content.'
Assert-True ($summary.acceptance -eq 'requires-manual-review') 'Summary must not certify runtime behavior.'
# This log fixture has eight events; the separate assembly fingerprint now has nine entries.
Assert-True ($summary.events.Count -eq 8) 'Expected ordered lifecycle events.'
Assert-True ($summary.events[0].event -eq 'constructed' -and $summary.events[7].event -eq 'disposed') 'Event chronology was lost.'
$gameLog = Join-Path $fixture 'SpaceEngineers2_261201_070000_000_123.log'
@(
    '2026-12-01 07:00:00.000 - main -> Timezone (local - UTC): -5h'
    '2026-12-01 07:00:00.001 - main -> Runtime Framework: .NET 9.0.22'
    '2026-12-01 07:00:00.002 - main -> Running application with arguments: -plugins:C:\PRIVATE\IndustrialFrontier.SE2.Plugin.dll'
    '2026-12-01 07:00:01.000 - main -> [Process Tag Added] : PluginLoaded'
    '2026-12-01 07:00:08.000 - main -> Game not started through steam. Closing it and asking steam to start it.'
    '2026-12-01 07:00:08.001 - main -> [VRageCore] Terminating with exit code 0'
) | Set-Content -LiteralPath $gameLog
$pairedJson = & (Join-Path $repo 'scripts/Collect-SE2Diagnostics.ps1') -PluginLog $log -GameLog $gameLog
$paired = $pairedJson | ConvertFrom-Json
Assert-True ($paired.gameLoader.pairedProcess -and $paired.gameLoader.projectPluginArgument) 'Matching process evidence not paired.'
Assert-True ($paired.gameLoader.steamRelaunches -eq 1) 'Steam relaunch must remain visible despite exit code 0.'
Assert-True (-not $pairedJson.Contains('PRIVATE')) 'Diagnostic pairing leaked a startup path.'
$wrongPid = Join-Path $fixture 'SpaceEngineers2_261201_070000_000_999.log'
Copy-Item -LiteralPath $gameLog -Destination $wrongPid
Assert-Throws { & (Join-Path $repo 'scripts/Collect-SE2Diagnostics.ps1') -PluginLog $log -GameLog $wrongPid } 'PID mismatch'
(Get-Content -LiteralPath $gameLog) -replace '2026-12-01 07:', '2026-12-01 08:' | Set-Content -LiteralPath $gameLog
Assert-Throws { & (Join-Path $repo 'scripts/Collect-SE2Diagnostics.ps1') -PluginLog $log -GameLog $gameLog } 'timestamp interval mismatch'
'"AppState" { "appid" "1133870" "installdir" "../outside" }' | Set-Content -LiteralPath $manifest
Assert-Throws { Resolve-SE2Installation -Game2Dir '' -SteamDir $steam } 'Invalid installdir'
Write-Host 'Development script checks passed (synthetic layout; no retail compatibility claim).'
