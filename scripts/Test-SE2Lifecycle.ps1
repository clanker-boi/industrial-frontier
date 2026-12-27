# Optional retail-only fixture. Own hidden process, fresh data, no external UI automation, no desktop
# capture; a read-only focus monitor fails any launch whose game window reaches the foreground, and a
# foreground guard (SE2.ForegroundGuard.ps1) makes that rarer and gives the foreground straight back.
# Save flows are test-only. LoadSave requires accepted, unchanged evidence and file hashes.
param(
    [string]$Game2Dir = $env:SE2_GAME2_DIR,
    [string]$SteamDir,
    [string]$DotNet = 'dotnet',
    [ValidateRange(30, 600)][int]$TimeoutSeconds = 180,
    [ValidateSet('Cycle', 'Plain', 'PluginOnly', 'SessionMarker', 'Ledger')][string]$Mode = 'Cycle',
    [ValidateSet('Menu', 'Unload')][string]$Transition = 'Menu',
    [ValidateSet('EmptyWorld', 'SurvivalNOFTUE', 'ClassicSurvival')][string]$Content = 'EmptyWorld',
    [ValidatePattern('^[A-Za-z0-9_,@#/\[\]-]{0,200}$')][string]$StorageBlock = '',
    [switch]$RequireStorage,
    [ValidateSet('Reload', 'Save', 'LoadSave')][string]$Flow = 'Reload',
    [ValidatePattern('^([0-9a-f]{32})?$')][string]$SaveFrom = '',
    [ValidatePattern('^([0-9a-f]{32})?$')][string]$PreparedBuild = '',
    [string]$MarkerBuildInfo,
    [ValidatePattern('^[0-9a-f]{40}$')][string]$MarkerSource,
    # -Mode Ledger only. Transfer reuses Roundtrip's final save. DebugPanel checks default-off,
    # and -LedgerDebug adds the opt-in exercise in a separate game process.
    # UiProbe drives the Debug Menu. LedgerPanel exercises the mod screen and checks default-off.
    # Mutation and PhysicalRoundtrip (DEV-002, ADR-008) mutate the fixture crate of a fresh disposable
    # EmptyWorld; they are never in the default set. PhysicalRoundtrip reuses Mutation's final save.
    # Untouched, NeverInitialized, Withheld and LateDeclare are the R00.5 phase 3 opt-in spike
    # (docs/integration/OPTIN-SPIKE-RESULT.md); never in the default set.
    # PlayerFresh and EnableFlow are R00.5 phase 4 (per-world opt-in); never in the default set. PlayerFresh loads
    # the PLAYER plugin (-PlayerBuildDir: a Build-SE2.ps1 stage of this clean revision) instead of the Dev pair.
    # PlayerLateDeclare (v0.1.0 release check) seeds ledger saves with the Dev pair (Active, and a FutureVersion plant),
    # then loads each with the PLAYER plugin alone, saves it with the Player plugin plus the standalone save probe,
    # reloads it with the Player plugin alone, and verifies the payload bytes with the Dev pair. Needs -PlayerBuildDir.
    # PanelVisual opens the mod panel, visits each tab and wheel-scrolls Diagnostics, with a frame-history GIF, a still and
    # the layout at each point; read-only, never in the default set, and it needs -FrameHistoryGif.
    # PanelInput checks the open panel turns the HUD toolbar input context off (it takes the mouse wheel) and back on
    # when it closes, and that the hotkey's toggle path closes it; read-only, never in the default set.
    # EconomyTick (R01 N2a) plants a ledger with an Exchange in a fresh disposable EmptyWorld, samples the PRODUCT economy
    # tick against FrameTime, saves, reloads that save and samples again (scripts/SE2.EconomyTick.ps1 judges it). It issues
    # no ledger command and touches no inventory; never in the default set.
    # W1b (R01 W1b follow-up window, docs/integration/R01-SPIKES.md) re-checks S1-S3 and records the key stability, stack
    # limit, isolation, single-writer, presence and test-placement facts in a fresh disposable SurvivalNOFTUE world, then
    # reloads its save and loads a copy; writes only in that fresh world, never in the default set.
    # W2 (R01 W2 integration window, docs/releases/R01.md "W2 must verify") turns IFExchangeTrading on in the run's own
    # settings.json, drives the product Exchange (set up, bind, buy, sell, retry, trade-time refusals, survey cost, presence)
    # in a fresh disposable SurvivalNOFTUE world, saves, then reloads that save and trades inside and after the settle window
    # (never saving it); never in the default set.
    # W3 (R01 W3 acceptance window) runs the W3 probe launches (survey, perf, kill, reload) and the never-enabled and
    # v2-load checks with IFExchangeTrading on; V2Load uses the -ImportLedger* arguments and is not-run without them.
    # W4 (R01 W4 two-station loop, docs/releases/R01-WRAPUP.md item A1) runs the W4 survey (two host-bound ports 2.3 km apart
    # in a fresh disposable SurvivalNOFTUE world, buy, Dev haul stand-in, sell, refusals, full receipt ring; saved) and then
    # a COPY of that save under a new run name (never saved), with IFExchangeTrading on; never in the default set.
    # PlayerExchange (v0.2.0 release check) seeds a W2 survey save with the Dev pair (Exchange set up, port bound, trades
    # done), then loads copies with the PLAYER plugin alone: once with IFExchangeTrading on (the retail reader must read
    # the bound port) and once with it off (no port read at all). Never saves a Player launch. Needs -PlayerBuildDir.
    # VisibleSeed (R01 visible real-input check, probes/visible-check/README.md) builds that check's seed with the Dev pair: a
    # fresh SurvivalNOFTUE world with an Active ledger from the real fixture market and no Exchange, W4's two empty ports 2.3 km
    # apart, the character beside the quarry port; saved and copied to saves/visible-seed. Hidden like every case here; never
    # in the default set. The visible run itself is probes/visible-check/Invoke-VisibleCheck.ps1 -Action R01, not a case here.
    # FlightSeed (R01-WRAPUP B1, probes/visible-check/OWNER-PLAYTEST.md) is the VisibleSeed plus one small player-owned ship
    # parked about 40 m from the quarry port (cargo container and connector on one conveyor network, cockpit, batteries,
    # gyroscope, thrusters on all six axes, cargo empty, connector unconnected) and a lone-connector dock pad beside each
    # port; copied to saves/flight-seed. Hidden, never in the default set; the owner flies it by hand
    # (Invoke-VisibleCheck.ps1 -Action OwnerPlay, which launches the released Player package and sends no input).
    # Scenario (probes/scenarios/README.md) builds -ScenarioFile into a save in a fresh disposable world with the Dev pair
    # (Scenario spike), loads a COPY of that save (ScenarioCheck spike, never saved), runs the generic gates over what the
    # check read, copies the seed to saves/<scenario>-seed and writes <name>-scenario-report.json beside it. Hidden, never in the
    # default set. A new test is a scenario file (plus, for the visible driver, a step file), not new driver code.
    [ValidateSet('Roundtrip', 'Transfer', 'FutureVersion', 'Oversize', 'ModAbsent', 'UninstalledLoad', 'Rollback', 'DebugPanel', 'UiProbe', 'LedgerPanel', 'Performance', 'Mutation', 'PhysicalRoundtrip', 'Untouched', 'NeverInitialized', 'Withheld', 'LateDeclare', 'PlayerFresh', 'EnableFlow', 'V1Load', 'CompatPause', 'V2InV1', 'PlayerLateDeclare', 'PanelVisual', 'PanelInput', 'Spikes', 'AnchoredPort', 'EconomyTick', 'W1b', 'W2', 'W3', 'W4', 'PlayerExchange', 'VisibleSeed', 'FlightSeed', 'Scenario', 'SpawnedPort')][string[]]$LedgerCase = @('Roundtrip', 'Transfer', 'FutureVersion', 'Oversize', 'ModAbsent', 'UninstalledLoad'),
    [switch]$LedgerDebug,
    # The Scenario case's scenario file (probes/scenarios/*.json, schema if-scenario/1).
    [string]$ScenarioFile,
    [string]$PlayerBuildDir,
    # R00.5 phase 6 V1Load/V2InV1: import a ledger save written by another build; V2InV1 also loads the older (v1) build named here.
    [string]$ImportLedgerSave, [string]$ImportLedgerSha, [long]$ImportLedgerRevision = -1, [string]$ImportLedgerWorldId,
    [string]$OldLedgerBuildInfo, [string]$OldLedgerSource,
    # -Mode Ledger only, off by default: every driver launch records the renderer's own frame history (game frames only,
    # never the desktop) from world load and dumps it as GIFs inside the run's -appData; the runner waits for each GIF,
    # copies it to <case run>/evidence/frame-history/<launch>/ (git-ignored) and records it. See SE2.FrameHistory.ps1.
    [switch]$FrameHistoryGif,
    [switch]$Run,
    [switch]$AllowExistingInstances
)
. (Join-Path $PSScriptRoot 'SE2.Common.ps1')
. (Join-Path $PSScriptRoot 'SE2.PlaytestPolicy.ps1')
. (Join-Path $PSScriptRoot 'SE2.SaveGuard.ps1')
. (Join-Path $PSScriptRoot 'SE2.PreparedBuild.ps1')
. (Join-Path $PSScriptRoot 'SE2.LedgerSmoke.ps1')
. (Join-Path $PSScriptRoot 'SE2.LedgerFixture.ps1')
. (Join-Path $PSScriptRoot 'SE2.LedgerPerformance.ps1')
. (Join-Path $PSScriptRoot 'SE2.FocusMonitor.ps1')
. (Join-Path $PSScriptRoot 'SE2.ForegroundGuard.ps1')
. (Join-Path $PSScriptRoot 'SE2.FrameHistory.ps1')
. (Join-Path $PSScriptRoot 'SE2.EconomyTick.ps1')
. (Join-Path $PSScriptRoot 'SE2.Scenario.ps1')
$repo = Split-Path $PSScriptRoot -Parent
if ($env:OS -ne 'Windows_NT') { throw 'The retail lifecycle fixture requires Windows.' }
$installation = Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir
if ($Flow -ne 'Reload' -and $Mode -ne 'Cycle') { throw 'Save flows need the Cycle driver.' }
if ($Mode -eq 'Ledger' -and ($LedgerCase -contains 'PlayerFresh' -or $LedgerCase -contains 'PlayerLateDeclare' -or $LedgerCase -contains 'PlayerExchange')) {
    # -PlayerBuildDir is a Build-SE2.ps1 -StageDir: build-info.json at its root, the plugin pair under deploy\.
    $playerDeployDir = if ($PlayerBuildDir) { Join-Path $PlayerBuildDir 'deploy' } else { $null }
    if (-not $PlayerBuildDir -or -not (Test-Path -LiteralPath (Join-Path $playerDeployDir 'IndustrialFrontier.SE2.Plugin.dll') -PathType Leaf) -or
        -not (Test-Path -LiteralPath (Join-Path $playerDeployDir 'IndustrialFrontier.Core.dll') -PathType Leaf)) {
        throw 'The PlayerFresh, PlayerLateDeclare and PlayerExchange cases need -PlayerBuildDir: a Build-SE2.ps1 stage with deploy\IndustrialFrontier.SE2.Plugin.dll and IndustrialFrontier.Core.dll.'
    }
    $playerInfo = Join-Path $PlayerBuildDir 'build-info.json'
    if (-not (Test-Path -LiteralPath $playerInfo -PathType Leaf)) { throw 'The Player build has no build-info.json.' }
    $playerManifest = Get-Content -LiteralPath $playerInfo -Raw | ConvertFrom-Json
    if ($playerManifest.configuration -cne 'Player') { throw 'The PlayerFresh, PlayerLateDeclare and PlayerExchange cases need a Player configuration build.' }
    if ($playerManifest.sourceDirty -ne $false -or $playerManifest.sourceRevision -cne (& git -C (Split-Path $PSScriptRoot -Parent) rev-parse HEAD)) {
        throw 'The Player build must come from this clean revision.'
    }
} elseif ($PlayerBuildDir) { throw '-PlayerBuildDir is only for the PlayerFresh, PlayerLateDeclare and PlayerExchange ledger cases.' }
if (($ImportLedgerSave -or $ImportLedgerSha -or $ImportLedgerWorldId -or $ImportLedgerRevision -ne -1) -and
    ($Mode -ne 'Ledger' -or -not ($LedgerCase -contains 'V1Load' -or $LedgerCase -contains 'V2InV1' -or $LedgerCase -contains 'W3'))) {
    throw '-ImportLedger* arguments are only for the V1Load, V2InV1 and W3 ledger cases.'
}
if (($OldLedgerBuildInfo -or $OldLedgerSource) -and ($Mode -ne 'Ledger' -or $LedgerCase -notcontains 'V2InV1')) {
    throw '-OldLedgerBuildInfo and -OldLedgerSource are only for the V2InV1 ledger case.'
}
if ($FrameHistoryGif -and $Mode -ne 'Ledger') { throw '-FrameHistoryGif requires -Mode Ledger.' }
if ($FrameHistoryGif -and $LedgerCase -contains 'Performance') { throw '-FrameHistoryGif would skew the Performance case; run it without GIFs.' }
if ($Mode -eq 'Ledger' -and $LedgerCase -contains 'PanelVisual' -and -not $FrameHistoryGif) { throw 'The PanelVisual case records GIFs: add -FrameHistoryGif.' }
# The Scenario case compiles its file before anything launches: a refused scenario never starts a game.
$scenario = $null
if ($Mode -eq 'Ledger' -and $LedgerCase -contains 'Scenario') {
    if (-not $ScenarioFile) { throw 'The Scenario case needs -ScenarioFile: a probes/scenarios/*.json scenario file.' }
    $ScenarioFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ScenarioFile)
    $scenario = Read-SE2Scenario $ScenarioFile
} elseif ($ScenarioFile) { throw '-ScenarioFile is only for the Scenario ledger case.' }
if ($LedgerDebug -and ($Mode -ne 'Ledger' -or $LedgerCase -notcontains 'DebugPanel')) {
    throw '-LedgerDebug requires -Mode Ledger and the DebugPanel case.'
}
# Ledger (EDGE-013) reuses the SessionMarker isolation rules: pinned manifest, EmptyWorld, exclusive.
$markerMode = $Mode -eq 'SessionMarker' -or $Mode -eq 'Ledger'
if ($markerMode) {
    if (-not $MarkerBuildInfo -or -not $MarkerSource -or $Content -ne 'EmptyWorld' -or
        $AllowExistingInstances -or $PreparedBuild -or $StorageBlock -or $RequireStorage) {
        throw 'Marker smoke requires a pinned marker manifest, EmptyWorld and exclusive process isolation.'
    }
} elseif ($MarkerBuildInfo -or $MarkerSource) {
    throw 'Marker build arguments require -Mode SessionMarker or Ledger.'
}
if ($Flow -eq 'Save' -and -not $RequireStorage) { throw 'The save flow requires -RequireStorage.' }
if (($Flow -eq 'LoadSave') -ne [bool]$SaveFrom) { throw '-SaveFrom is required by, and only valid with, -Flow LoadSave.' }
$sourceRevision = (& git -C $repo rev-parse HEAD)
if ($LASTEXITCODE -ne 0) { throw 'Cannot identify the source revision.' }
$sourceDirty = [bool]@(& git -C $repo status --porcelain)
if ($LASTEXITCODE -ne 0) { throw 'Cannot identify the checkout state.' }
if ($Flow -ne 'Reload' -and ($sourceDirty -or $AllowExistingInstances)) {
    throw 'Save fixtures require a clean checkout and exclusive process isolation.'
}
if ($PreparedBuild -and $sourceDirty) { throw 'Prepared builds require a clean checkout.' }
if ($markerMode -and $sourceDirty) { throw 'Marker smoke requires a clean launcher checkout.' }
$saveName = $null
$baseline = $null
$acceptedSource = $null
if ($Flow -eq 'LoadSave') {
    $sourceRoot = Join-Path $repo ('artifacts/se2-playtests/' + $SaveFrom)
    $currentBuild = Get-SE2BuildInfo -Installation $installation
    $acceptedSource = Read-SE2AcceptedSave -RunRoot $sourceRoot -RunId $SaveFrom -ExpectedRevision $sourceRevision -CurrentBuild $currentBuild
    $saveName = $acceptedSource.SaveName
    $baseline = $acceptedSource.Baseline
    $StorageBlock = $baseline.key
    $RequireStorage = [switch]$true
}
$runId = [Guid]::NewGuid().ToString('N')
if ($Flow -eq 'Save') { $saveName = 'IF-R00-' + $runId }
$root = Get-SE2StagePath -StageDir (Join-Path $repo ('artifacts/se2-playtests/' + $runId)) -GameRoot $installation.GameRoot
$protected = @(Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
$build = Join-Path $root 'build'
$deploy = Join-Path $root 'deploy'
$appData = Join-Path $root 'appdata'
$pluginLogs = Join-Path $root 'plugin-logs'
# R00.5 phase 4: the plugin writes the rotated session log session-<UTC yyyyMMdd-HHmmss>-<pid>.log (IF_R00_LOG_DIR
# moves only the logs folder in Dev). Builds before phase 4 wrote lifecycle-<pid>.log; that name is the fallback.
function Get-SE2PluginSessionLog([string]$Folder, [int]$ProcessId) {
    $session = @(Get-ChildItem -LiteralPath $Folder -Filter ('session-*-' + $ProcessId + '.log') -File -ErrorAction SilentlyContinue |
        Sort-Object Name)
    if ($session.Count -gt 0) { return $session[-1].FullName }
    return (Join-Path $Folder ('lifecycle-' + $ProcessId + '.log'))
}
New-Item -ItemType Directory -Path $root, $deploy, $appData, $pluginLogs -Force | Out-Null
$runId | Set-Content -LiteralPath (Join-Path $root 'disposable.marker') -Encoding ascii
# Never write this in the game installation.
'1133870' | Set-Content -LiteralPath (Join-Path $root 'steam_appid.txt') -Encoding ascii
$config = Join-Path $root 'control.json'
$resultPath = Join-Path $root 'driver-result.json'
$driverTimeoutSeconds = [Math]::Max(20, $TimeoutSeconds - 30)
[ordered]@{ runId = $runId; appDataPath = $appData; resultPath = $resultPath; timeoutSeconds = $driverTimeoutSeconds
    transition = $Transition.ToLowerInvariant(); content = $Content; storageBlock = $StorageBlock
    requireStorage = [bool]$RequireStorage; flow = $Flow.Substring(0, 1).ToLowerInvariant() + $Flow.Substring(1)
    saveName = $saveName; baseline = $baseline } |
    ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $config -Encoding utf8
if ($acceptedSource) {
    $saveGames = Join-Path $appData 'AppData/SaveGames'
    Copy-SE2AcceptedSave -Source $acceptedSource -Destination (Join-Path $saveGames $saveName)
}
$project = Join-Path $repo 'src/IndustrialFrontier.SE2.Playtest/IndustrialFrontier.SE2.Playtest.csproj'
$names = @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll', 'IndustrialFrontier.SE2.Playtest.dll')
$compileIdentity = Get-SE2PreparedIdentity (Get-SE2BuildInfo -Installation $installation)
if ($Mode -eq 'SessionMarker') {
    # Run A (this probe) saves EmptyWorld as IF-R00-<runId>; run B reloads it in the same appData.
    . (Join-Path $PSScriptRoot 'SE2.MarkerSmoke.ps1')
    $names = @(Copy-SE2SessionMarkerSmokeBuild -ManifestPath $MarkerBuildInfo -ExpectedSource $MarkerSource -GameIdentity $compileIdentity -Destination $deploy)
    $saveName = 'IF-R00-' + $runId
    $sessionFixture = [Guid]::NewGuid()
    $sessionNonce = [Guid]::NewGuid()
    $markerConfig = Join-Path $root 'marker-probe.json'
    New-SE2SessionMarkerProbe -RunId $runId -FixtureId $sessionFixture -Nonce $sessionNonce -SaveName $saveName |
        ConvertTo-Json | Set-Content -LiteralPath $markerConfig -Encoding ascii
} elseif ($Mode -eq 'Ledger') {
    # -MarkerBuildInfo/-MarkerSource pin the Build-SE2Ledger.ps1 manifest (4 allowlisted DLLs).
    . (Join-Path $PSScriptRoot 'SE2.MarkerSmoke.ps1')
    $names = @(Copy-SE2LedgerSmokeBuild -ManifestPath $MarkerBuildInfo -ExpectedSource $MarkerSource -GameIdentity $compileIdentity -Destination $deploy)
} elseif ($PreparedBuild) {
    $prepared = Read-SE2PreparedBuild -RepositoryRoot $repo -RunId $PreparedBuild -ExpectedRevision $sourceRevision -CurrentBuild (Get-SE2BuildInfo -Installation $installation)
    Copy-SE2PreparedBuild -Source $prepared -Destination $deploy
} else {
    Push-Location $repo
    try {
        # The playtest plugin is test-only: Dev configuration (R00.5 build split), with the plugin's Dev seams.
        & $DotNet build $project -c Dev "-p:Game2Dir=$($installation.Game2Dir)" -o $build --no-incremental
        if ($LASTEXITCODE -ne 0) { throw 'Retail playtest driver compilation failed.' }
    } finally { Pop-Location }
    foreach ($name in $names) { Copy-Item -LiteralPath (Join-Path $build $name) -Destination $deploy }
}
$buildInfo = Get-SE2BuildInfo -Installation $installation
if ((Get-SE2PreparedIdentity $buildInfo) -cne $compileIdentity -or
    ($PreparedBuild -and (Get-SE2PreparedIdentity $buildInfo) -cne $prepared.Identity)) {
    throw 'Game references changed during preparation; no fixture will launch.'
}
$buildInfo['retailCompile'] = 'passed'
$buildInfo['preparedBuildRun'] = $PreparedBuild
$buildInfo['testKind'] = 'isolated-content-world-' + $Mode.ToLowerInvariant()
$buildInfo['content'] = $Content
$buildInfo['flow'] = $Flow
if ($SaveFrom) { $buildInfo['saveFrom'] = $SaveFrom }
$buildInfo['transition'] = $(if ($Mode -eq 'Cycle') { $Transition.ToLowerInvariant() } else { 'window-close' })
$buildInfo['sourceRevision'] = (& git -C $repo rev-parse HEAD)
$buildInfo['sourceDirty'] = [bool]@(& git -C $repo status --porcelain)
if ($markerMode) { $buildInfo['markerSourceRevision'] = $MarkerSource }
if ($Mode -eq 'SessionMarker') { $buildInfo['saveName'] = $saveName }
if (($Flow -ne 'Reload' -or $PreparedBuild -or $markerMode) -and ($buildInfo.sourceRevision -cne $sourceRevision -or $buildInfo.sourceDirty)) {
    throw 'Source changed during preparation; no save fixture will launch.'
}
$buildInfo['files'] = @($names | ForEach-Object {
    [ordered]@{ name = $_; sha256 = (Get-FileHash -LiteralPath (Join-Path $deploy $_) -Algorithm SHA256).Hash }
})
$buildInfo | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $root 'build-info.json') -Encoding utf8
Write-Host "Prepared isolated playtest: $root"
if (-not $Run) { return }
$preexisting = @(Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue)
if ($preexisting.Count -and -not $AllowExistingInstances) {
    throw "Not launching: $($preexisting.Count) SpaceEngineers2 process(es) not started by this fixture are running."
}
$protected = @($protected + @($preexisting | Select-Object -ExpandProperty Id) | Select-Object -Unique)
$plugin = Join-Path $deploy 'IndustrialFrontier.SE2.Plugin.dll'
$driver = Join-Path $deploy 'IndustrialFrontier.SE2.Playtest.dll'
# Disable diagnostic report relaunches that otherwise discard isolation arguments.
$startArgument = $(if ($Flow -eq 'LoadSave') { '-start:' + $saveName } else { '-startContent:' + $Content })
$arguments = @('-allowMultiple', '-hiddenWindow', '-nosplash', '-windowed', '-forceDisableCrashReporting',
    $startArgument, ('-appData:' + $appData))
switch ($Mode) {
    'Cycle' { $arguments += @('-automated', ('-plugins:' + $plugin + ';' + $driver)) }
    'PluginOnly' { $arguments += ('-plugins:' + $plugin) }
    'SessionMarker' { $arguments += ('-plugins:' + (Join-Path $deploy 'IndustrialFrontier.SE2.SessionMarker.dll')) }
    # Production plugin first, then the test-only driver (the manifest's pinned load order).
    'Ledger' { $arguments += ('-plugins:' + (Join-Path $deploy 'IndustrialFrontier.SE2.Plugin.dll') + ';' + (Join-Path $deploy 'IndustrialFrontier.SE2.LedgerDriver.dll')) }
}
if (@($arguments | Where-Object { $_.Contains('"') }).Count) { throw 'Unexpected quote in launch arguments.' }
# WM_CLOSE is sent only to an owned process's game window, never by process name.
if (-not ('IFWindowClose' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class IFWindowClose
{
    private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr w, IntPtr l);
    public static int CloseGameWindows(int processId)
    {
        var targets = new List<IntPtr>();
        EnumWindows((hWnd, _) =>
        {
            uint pid;
            GetWindowThreadProcessId(hWnd, out pid);
            if (pid != (uint)processId) return true;
            var cls = new StringBuilder(256); GetClassName(hWnd, cls, cls.Capacity);
            var title = new StringBuilder(256); GetWindowText(hWnd, title, title.Capacity);
            if (cls.ToString().StartsWith("WindowsForms10.Window", StringComparison.Ordinal) &&
                title.ToString().IndexOf("Space Engineers", StringComparison.OrdinalIgnoreCase) >= 0)
                targets.Add(hWnd);
            return true;
        }, IntPtr.Zero);
        foreach (var hWnd in targets) PostMessage(hWnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
        return targets.Count;
    }
}
'@
}
$isolatedLogs = Join-Path $appData 'Temp/Logs'
$closeObservationName = $(if ($Mode -eq 'Ledger') { 'ledger-observations.jsonl' } else { 'marker-observations.jsonl' })
# Window close waits, when asked, for a named private observation (SessionMarker run A: its one
# disposable save finished or failed), or for an engine-log line (EDGE-015's plugin-free load waits
# for the engine's own autosave); a hard cap still closes cleanly so evidence is kept.
function Test-SE2CloseReady([string]$Pattern, [DateTimeOffset]$LoadedAt, [int]$CapSeconds = 100, [string]$EngineLogPattern = '', [string]$EngineLog = '') {
    if (-not $Pattern -and -not $EngineLogPattern) { return $true }
    if (([DateTimeOffset]::UtcNow - $LoadedAt).TotalSeconds -ge $CapSeconds) { return $true }
    if ($Pattern) {
        $observed = Join-Path $root $closeObservationName
        if ((Test-Path -LiteralPath $observed -PathType Leaf) -and [bool](Select-String -LiteralPath $observed -Pattern $Pattern -Quiet)) { return $true }
    }
    if ($EngineLogPattern -and $EngineLog) { return [bool](Select-String -LiteralPath $EngineLog -Pattern $EngineLogPattern -Quiet) }
    return $false
}
# One owned, isolated launch: start, track owned/foreign/report processes, window-close-only
# shutdown for non-Cycle modes, then the crash-report, Steam-relaunch and engine-log checks.
# -Observe (EDGE-015 only) records instead of throwing for a timeout, the crash/diagnostic report
# path or a world that never loads; a Steam relaunch or foreign process still aborts. With
# -NoLoadCloseSeconds it window-closes owned processes that never reach the world (menu/prompt).
function Invoke-SE2OwnedLaunch {
    param([string[]]$LaunchArguments, [string]$MarkerConfigPath, [string]$ControllerResultName = 'controller-result.json',
        [string]$CloseAfterObservation, [string]$LedgerConfigPath, [switch]$Observe, [string]$CloseAfterEngineLog = '',
        [ValidateRange(10, 560)][int]$CloseCapSeconds = 100, [ValidateRange(0, 600)][int]$LaunchTimeoutSeconds = 0,
        [ValidateRange(0, 600)][int]$NoLoadCloseSeconds = 0, [switch]$EnableLedgerDebug, [switch]$EnableLedgerPanel,
        [switch]$MeasurePerformance, [string]$KillAfterObservation, [ValidateRange(10, 300)][int]$MinWorldSeconds = 10,
        [string]$SaveProbeConfigPath, [switch]$FrameHistoryEnd)
    # -FrameHistoryEnd (Ledger -FrameHistoryGif only): when the launch is ready to close, ask the driver for the
    # end-of-case GIF first and close once the engine logged it written or refused, or after $frameHistoryEndSeconds.
    if ($FrameHistoryEnd -and ($Mode -ne 'Ledger' -or -not $LedgerConfigPath)) { throw '-FrameHistoryEnd needs a Ledger driver launch.' }
    # -KillAfterObservation (ADR-008 interruption only): once the world loaded and the pattern appears in
    # this launch's observations, the owned processes are force-stopped instead of window-closed.
    if ($KillAfterObservation -and ($Mode -ne 'Ledger' -or $CloseAfterObservation -or $Observe -or $MeasurePerformance)) {
        throw '-KillAfterObservation is a Ledger-only interruption and excludes window close.'
    }
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = Join-Path $installation.Game2Dir 'SpaceEngineers2.exe'
    $start.WorkingDirectory = $root
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $start.Arguments = ($LaunchArguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    foreach ($name in @('DOTNET_ROOT', 'DOTNET_ROOT(x86)', 'DOTNET_ROOT_X64', 'DOTNET_ROOT_X86')) {
        if ($start.EnvironmentVariables.ContainsKey($name)) { $start.EnvironmentVariables.Remove($name) }
    }
    # Ledger loads the production plugin, whose lifecycle log must stay in the private run folder.
    $environmentMode = if ($Mode -eq 'Ledger') { 'PluginOnly' } elseif ($markerMode) { 'Plain' } else { $Mode }
    Set-SE2PlaytestEnvironment -StartInfo $start -Mode $environmentMode -ConfigPath $config -PluginLogDirectory $pluginLogs -StorageBlock $StorageBlock
    if ($MarkerConfigPath) { $start.EnvironmentVariables['IF_R00_MARKER_CONFIG'] = $MarkerConfigPath }
    if ($LedgerConfigPath) { $start.EnvironmentVariables['IF_R00_LEDGER_CONFIG'] = $LedgerConfigPath }
    # PlayerLateDeclare only: the standalone save probe beside the Player plugin (never with the ledger driver).
    if ($SaveProbeConfigPath) {
        if ($LedgerConfigPath -or $Mode -ne 'Ledger') { throw 'The save probe runs only in a Ledger launch without the ledger driver.' }
        $start.EnvironmentVariables['IF_R00_SAVE_PROBE_CONFIG'] = $SaveProbeConfigPath
    }
    Set-SE2LedgerDebugEnvironment -StartInfo $start -Enabled:$EnableLedgerDebug
    Set-SE2LedgerPanelEnvironment -StartInfo $start -Enabled:$EnableLedgerPanel
    # EDGE-017: read-only foreground sampling for the whole owned launch (see SE2.FocusMonitor.ps1).
    $focusMonitor = Start-SE2FocusMonitor
    $focus = $null
    $focusDetail = $null
    $focusHit = $false
    $foregroundGuard = $null
    $foregroundLock = $null
    $foregroundRecord = $null
    $started = [DateTimeOffset]::UtcNow
    try {
        if ($Mode -eq 'Ledger' -and @(Get-Process SpaceEngineers2* -ErrorAction SilentlyContinue).Count) {
            throw 'A foreign SpaceEngineers2 process is running. Ledger launch cancelled.'
        }
        # The game must not take the foreground: lock it, keep retrying, give it back (see SE2.ForegroundGuard.ps1).
        $foregroundGuard = Start-SE2ForegroundGuard -Exclude @($protected)
        $foregroundLock = Lock-SE2Foreground $foregroundGuard
        $process = [Diagnostics.Process]::Start($start)
    } catch { $null = Stop-SE2ForegroundGuard $foregroundGuard $foregroundLock; $focusMonitor.Stop(); throw }
    $owned = [Collections.Generic.HashSet[int]]::new()
    $null = $owned.Add($process.Id)
    $focusMonitor.AddOwned($process.Id)
    if ($foregroundGuard) { $foregroundGuard.AddOwned($process.Id) }
    $foreign = [Collections.Generic.HashSet[int]]::new()
    $reporters = [Collections.Generic.HashSet[int]]::new()
    $reporterImages = [Collections.Generic.HashSet[string]]::new()
    $deadline = $started.AddSeconds($(if ($LaunchTimeoutSeconds -gt 0) { $LaunchTimeoutSeconds } else { $TimeoutSeconds }))
    $driverResult = $null
    $timedOut = $false
    $loopFinished = $false
    $stoppedCount = 0
    $exitCode = $null
    $lastOwnedSeen = $started
    $worldLoadedAt = $null
    $closeRequestedAt = $null
    $closedWindowCount = 0
    $loadedEnginePid = $null
    $loadedEngineLog = ''
    $noLoadClosedAt = $null
    $perfClock = $null
    $perfSamples = [Collections.Generic.List[object]]::new()
    $forcedStopAt = $null
    $frameHistoryEndSeconds = 20
    $gifEndAt = $null
    $gifEndBefore = $null
    $gifEndState = $null
    try {
        try { $process.PriorityClass = [Diagnostics.ProcessPriorityClass]::BelowNormal } catch { }
        do {
            $all = @(Get-CimInstance Win32_Process -Filter "Name = 'SpaceEngineers2.exe'")
            $running = @($all | Where-Object {
                $_.CommandLine -and $_.CommandLine.IndexOf($root, [StringComparison]::OrdinalIgnoreCase) -ge 0 -and
                ($owned.Contains([int]$_.ProcessId) -or $owned.Contains([int]$_.ParentProcessId))
            })
            foreach ($child in $running) {
                $null = $owned.Add([int]$child.ProcessId)
                $focusMonitor.AddOwned([int]$child.ProcessId)
                if ($foregroundGuard) { $foregroundGuard.AddOwned([int]$child.ProcessId) }
            }
            if ($focusMonitor.AnyForeground([int[]]@($owned)) -or ($foregroundGuard -and $foregroundGuard.OwnedDetections -gt 0)) { $focusHit = $true }
            if ($focusHit) { break }
            foreach ($other in $all) {
                $otherId = [int]$other.ProcessId
                if ($owned.Contains($otherId) -or ($protected -contains $otherId)) { continue }
                if ($owned.Contains([int]$other.ParentProcessId) -and $other.CommandLine -and
                    $other.CommandLine.Contains('-forceEnableCrashReporting')) {
                    if ($reporters.Add($otherId)) {
                        $null = $reporterImages.Add([string]$other.Name)
                        Stop-Process -Id $otherId -ErrorAction SilentlyContinue
                        $stoppedCount++
                    }
                    continue
                }
                $null = $foreign.Add($otherId)
            }
            if ($running.Count -gt 0) { $lastOwnedSeen = [DateTimeOffset]::UtcNow }
            if ($MeasurePerformance -and $loadedEngineLog -and @($running | Where-Object ProcessId -EQ $loadedEnginePid).Count) {
                if ($null -eq $perfClock -and (Select-String -LiteralPath $loadedEngineLog -Pattern '\[Saving\] Finished save .+: Success\s*$' -Quiet)) {
                    $perfClock = [Diagnostics.Stopwatch]::StartNew()
                    if ($LedgerConfigPath) {
                        $signal = Join-Path $root 'ledger-perf-start.marker'
                        Assert-SE2NoReparseAncestor $signal
                        Assert-SE2SaveCondition (-not (Test-Path -LiteralPath $signal)) 'stale ledger performance signal'
                        [IO.File]::WriteAllText($signal, $runId)
                    }
                }
                if ($null -ne $perfClock) {
                    $ownedEngine = Get-Process -Id $loadedEnginePid -ErrorAction SilentlyContinue
                    if ($ownedEngine) {
                        try { $perfSamples.Add([ordered]@{ utc = [DateTimeOffset]::UtcNow.ToString('O'); seconds = $perfClock.Elapsed.TotalSeconds
                            cpuSeconds = $ownedEngine.TotalProcessorTime.TotalSeconds; workingSetBytes = $ownedEngine.WorkingSet64 }) }
                        finally { $ownedEngine.Dispose() }
                    }
                }
            }
            if (Test-Path -LiteralPath $resultPath -PathType Leaf) {
                try { $driverResult = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json } catch { }
            }
            if ($Mode -ne 'Cycle' -and $running.Count -gt 0) {
                if ($null -eq $worldLoadedAt) {
                    foreach ($candidate in $running) {
                        $candidateId = [int]$candidate.ProcessId
                        $mainLog = @(Get-ChildItem -LiteralPath $isolatedLogs -Filter ('SpaceEngineers2_*_' + $candidateId + '.log') -File -ErrorAction SilentlyContinue)
                        if ($mainLog.Count -eq 1 -and (Select-String -LiteralPath $mainLog[0].FullName -SimpleMatch -Quiet 'LOADING_TIME_FULL|WorldTransitionToGame')) {
                            $worldLoadedAt = [DateTimeOffset]::UtcNow
                            $loadedEnginePid = $candidateId
                            $loadedEngineLog = $mainLog[0].FullName
                            break
                        }
                    }
                    if ($Observe -and $NoLoadCloseSeconds -gt 0 -and $null -eq $worldLoadedAt -and $null -eq $noLoadClosedAt -and
                        ([DateTimeOffset]::UtcNow - $started).TotalSeconds -ge $NoLoadCloseSeconds) {
                        $noLoadCount = 0
                        foreach ($candidate in $running) { $noLoadCount += [IFWindowClose]::CloseGameWindows([int]$candidate.ProcessId) }
                        if ($noLoadCount -gt 0) { $noLoadClosedAt = [DateTimeOffset]::UtcNow; $closedWindowCount += $noLoadCount }
                    }
                } elseif ($KillAfterObservation) {
                    if ($null -eq $forcedStopAt) {
                        $observedKill = Join-Path $root $closeObservationName
                        $killNow = ((Test-Path -LiteralPath $observedKill -PathType Leaf) -and
                            [bool](Select-String -LiteralPath $observedKill -Pattern $KillAfterObservation -Quiet))
                        if ($killNow) {
                            $forcedStopAt = [DateTimeOffset]::UtcNow
                            foreach ($victim in $running) {
                                if ($protected -contains [int]$victim.ProcessId) { continue }
                                Stop-Process -Id $victim.ProcessId -Force -ErrorAction SilentlyContinue
                                $stoppedCount++
                            }
                        } elseif (([DateTimeOffset]::UtcNow - $worldLoadedAt).TotalSeconds -ge $CloseCapSeconds) {
                            # The script never finished: close normally, and the launch gate then fails it.
                            $closedWindowCount = [IFWindowClose]::CloseGameWindows($loadedEnginePid)
                            if ($closedWindowCount -gt 0) { $forcedStopAt = [DateTimeOffset]::MinValue }
                        }
                    }
                } elseif ($null -eq $closeRequestedAt -and ([DateTimeOffset]::UtcNow - $worldLoadedAt).TotalSeconds -ge $MinWorldSeconds -and
                    (-not $MeasurePerformance -or ($null -ne $perfClock -and ($LedgerConfigPath -or $perfClock.Elapsed.TotalSeconds -ge 16))) -and
                    ($null -ne $gifEndAt -or (Test-SE2CloseReady $CloseAfterObservation $worldLoadedAt $CloseCapSeconds $CloseAfterEngineLog $loadedEngineLog))) {
                    $closeNow = $true
                    if ($FrameHistoryEnd) {
                        $endLines = @(Get-SE2FrameHistoryLogLines -LogsDir $isolatedLogs -ProcessId $loadedEnginePid)
                        if ($null -eq $gifEndAt) {
                            # The driver dumps "end" once it sees this run's id in the signal file beside its observations.
                            $gifEndBefore = Get-SE2FrameHistoryRefusals -Lines $endLines
                            $gifSignal = Join-Path $root $script:SE2FrameHistorySignal
                            Assert-SE2NoReparseAncestor $gifSignal
                            Assert-SE2SaveCondition (-not (Test-Path -LiteralPath $gifSignal)) 'stale frame-history signal'
                            [IO.File]::WriteAllText($gifSignal, $runId)
                            $gifEndAt = [DateTimeOffset]::UtcNow
                            $closeNow = $false
                        } else {
                            $gifEndState = Get-SE2FrameHistoryFileState -Lines $endLines -FileName ('if-' + $loadedEnginePid + '-end.gif') -Before $gifEndBefore
                            if ($gifEndState -ceq 'pending') {
                                if (([DateTimeOffset]::UtcNow - $gifEndAt).TotalSeconds -lt $frameHistoryEndSeconds) { $closeNow = $false }
                                else { $gifEndState = 'timeout' }
                            }
                        }
                    }
                    if ($closeNow) {
                        $closedWindowCount = [IFWindowClose]::CloseGameWindows($loadedEnginePid)
                        if ($closedWindowCount -gt 0) { $closeRequestedAt = [DateTimeOffset]::UtcNow }
                    }
                }
            }
            if ($running.Count -eq 0 -and $process.HasExited -and
                ([DateTimeOffset]::UtcNow - $lastOwnedSeen).TotalSeconds -ge 10) { $loopFinished = $true; break }
            if ([DateTimeOffset]::UtcNow -ge $deadline) { $timedOut = $true; break }
            # The guard wakes this loop on its first owned detection: fail the launch and stop the game at once.
            if ($foregroundGuard) {
                if ($foregroundGuard.WaitDetection(500)) { $focusHit = $true; break }
            } else { Start-Sleep -Milliseconds 500 }
        } while ($true)
    } finally {
        try {
            if (-not $loopFinished) {
                $remaining = @(Get-CimInstance Win32_Process -Filter "Name = 'SpaceEngineers2.exe'" | Where-Object {
                    $owned.Contains([int]$_.ProcessId) -and $_.CommandLine -and
                    $_.CommandLine.IndexOf($root, [StringComparison]::OrdinalIgnoreCase) -ge 0 -and
                    -not ($protected -contains [int]$_.ProcessId)
                })
                foreach ($child in $remaining) {
                    Stop-Process -Id $child.ProcessId -ErrorAction SilentlyContinue
                    $stoppedCount++
                }
                foreach ($child in $remaining) {
                    try { $null = (Get-Process -Id $child.ProcessId -ErrorAction Stop).WaitForExit(15000) } catch { }
                }
            }
            if ($process.HasExited) { $exitCode = $process.ExitCode }
        } finally {
            # Both threads stop on every path, after the owned processes were stopped.
            $foregroundRecord = Stop-SE2ForegroundGuard $foregroundGuard $foregroundLock
            $focusRaw = Stop-SE2FocusMonitor $focusMonitor
        }
        $focus = Get-SE2FocusSummary -Events $focusRaw.events -SampleCount $focusRaw.sampleCount -OwnedPids @($owned) `
            -IntervalMs $focusRaw.intervalMs -LiveOwnedSamples $focusRaw.liveOwnedSamples `
            -GuardOwnedDetections $foregroundRecord['foregroundGuardOwnedDetections'] -EventsTruncated:$focusRaw.eventsTruncated
        $focusDetail = Get-SE2FocusDetail $focusRaw
        $controllerResult = [ordered]@{ runId = $runId; mode = $Mode; timedOut = $timedOut; finished = $loopFinished; exitCode = $exitCode
            processId = $process.Id; loadedEnginePid = $loadedEnginePid; worldLoadObserved = ($null -ne $worldLoadedAt); closeWindowCount = $closedWindowCount
            noLoadClose = ($null -ne $noLoadClosedAt)
            forcedStop = ($null -ne $forcedStopAt -and $forcedStopAt -ne [DateTimeOffset]::MinValue)
            closeAfterLoadSeconds = $(if ($closeRequestedAt -and $worldLoadedAt) { [Math]::Round(($closeRequestedAt - $worldLoadedAt).TotalSeconds, 1) } else { $null })
            ownedProcessCount = $owned.Count; stoppedProcessCount = $stoppedCount
            foreignProcessCount = $foreign.Count; crashReporterCount = $reporters.Count
            crashReporterImages = @($reporterImages); protectedProcessCount = $protected.Count
            frameHistoryEnd = $gifEndState
            frameHistoryEndSeconds = $(if ($gifEndAt -and $closeRequestedAt) { [Math]::Round(($closeRequestedAt - $gifEndAt).TotalSeconds, 1) } else { $null }) }
        foreach ($key in @($focus.Keys)) { $controllerResult[$key] = $focus[$key] }
        foreach ($key in @($focusDetail.Keys)) { $controllerResult[$key] = $focusDetail[$key] }
        foreach ($key in @($foregroundRecord.Keys)) { $controllerResult[$key] = $foregroundRecord[$key] }
        if ($MeasurePerformance) { $controllerResult['performanceSamples'] = @($perfSamples.ToArray()) }
        $controllerResult | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $root $ControllerResultName) -Encoding utf8
    }
    $focusViolation = Get-SE2FocusViolationMessage $focus
    if ($focusViolation) {
        Write-Host $focusViolation -ForegroundColor Red
        if (-not $Observe) { throw $focusViolation }
    }
    if ($timedOut -and -not $Observe) { throw 'Owned test process timed out and was stopped. This is NOT a clean-shutdown pass.' }
    $reportRestartLogged = @(Get-ChildItem -LiteralPath $isolatedLogs -Filter 'SpaceEngineers2_*.log' -File -ErrorAction SilentlyContinue |
        Select-String -SimpleMatch 'Restarting To Report' -List).Count
    if (($reportRestartLogged -or $reporters.Count) -and -not $Observe) {
        throw ("Owned process exited through the crash/diagnostic report path (logged: $reportRestartLogged, " +
            "report sender PIDs stopped: " + (@($reporters) -join ', ') + ' image: ' + (@($reporterImages) -join ', ') +
            '). This is NOT a pass; inspect the first logged warning in the isolated engine log.')
    }
    $relaunchLogged = @(Get-ChildItem -LiteralPath $isolatedLogs -Filter 'SpaceEngineers2_*.log' -File -ErrorAction SilentlyContinue |
        Select-String -SimpleMatch 'Game not started through steam. Closing it and asking steam to start it.' -List).Count
    if ($relaunchLogged -or $foreign.Count) {
        throw ("Steam relaunch suspected (logged: $relaunchLogged, new unowned SpaceEngineers2 PIDs: " +
            (@($foreign) -join ', ') + '). Plugin/isolation arguments were dropped. Those processes were NOT stopped; this is NOT a pass.')
    }
    $enginePid = $loadedEnginePid
    if ($Observe -and $null -eq $enginePid) {
        # The world never loaded: keep this launch's own main engine log (owned PID, never Render).
        $ownedLogs = @(Get-ChildItem -LiteralPath $isolatedLogs -Filter 'SpaceEngineers2_*.log' -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -match '^SpaceEngineers2_[0-9_]+_(\d+)\.log$' -and $owned.Contains([int]$Matches[1]) } | Sort-Object LastWriteTimeUtc)
        if ($ownedLogs.Count) { $null = $ownedLogs[-1].Name -match '_(\d+)\.log$'; $enginePid = [int]$Matches[1] }
    }
    # The engine logs LOADING_TIME_FULL|WorldTransitionToGame even when the save fails to load, so
    # an observed launch also looks for the load-failure line (EDGE-015 first run).
    $loadFailed = $Observe -and [bool]$loadedEngineLog -and
        [bool](Select-String -LiteralPath $loadedEngineLog -Pattern 'Loading of save .* ended with exception' -Quiet)
    $observed = @{ TimedOut = $timedOut; WorldLoadObserved = ($null -ne $worldLoadedAt -and -not $loadFailed); LoadFailed = $loadFailed
        ReportRestartLogged = $reportRestartLogged
        CrashReporterCount = $reporters.Count; NoLoadClose = ($null -ne $noLoadClosedAt)
        CloseAfterLoadSeconds = $(if ($closeRequestedAt -and $worldLoadedAt) { [Math]::Round(($closeRequestedAt - $worldLoadedAt).TotalSeconds, 1) } else { $null }) }
    if ($Observe -and $null -eq $enginePid) {
        return [pscustomobject](@{ Process = $process; ExitCode = $exitCode; Owned = $owned; StoppedCount = $stoppedCount
            Focus = $focus; ClosedWindowCount = $closedWindowCount; DriverResult = $null; EnginePid = $null; GameLog = @(); GameLines = @() } + $observed)
    }
    if ($Mode -ne 'Cycle' -and $null -eq $enginePid) { throw 'No owned engine log reached world load.' }
    if ($Mode -eq 'Cycle') {
        if ($null -eq $driverResult) { throw 'Owned process exited without a driver result; inspect its isolated logs.' }
        $enginePid = [int]$driverResult.processId
    }
    if (-not $owned.Contains($enginePid) -or $protected -contains $enginePid) { throw 'Engine PID is not an owned test process.' }
    $gameLog = @(Get-ChildItem -LiteralPath $isolatedLogs -Filter ('SpaceEngineers2_*_' + $enginePid + '.log') -File)
    if ($gameLog.Count -ne 1) { throw 'One matching isolated engine log is required.' }
    return [pscustomobject](@{ Process = $process; ExitCode = $exitCode; Owned = $owned; StoppedCount = $stoppedCount
        Focus = $focus; ClosedWindowCount = $closedWindowCount; DriverResult = $driverResult; EnginePid = $enginePid
        ForcedStop = ($null -ne $forcedStopAt -and $forcedStopAt -ne [DateTimeOffset]::MinValue)
        FrameHistoryEnd = $gifEndState
        PerformanceSamples = @($perfSamples.ToArray())
        GameLog = $gameLog; GameLines = @(Get-Content -LiteralPath $gameLog[0].FullName) } + $observed)
}
if ($Mode -eq 'SessionMarker') {
    # Run A saves EmptyWorld as IF-R00-<runId> through the probe's linked EDGE-003 save entry;
    # run B starts that save in the SAME private appData with A's FixtureId. B runs only if A passed.
    $observations = Join-Path $root 'marker-observations.jsonl'
    $sessionSummary = [ordered]@{ mode = $Mode; status = 'failed'; failure = $null; runId = $runId; saveName = $saveName
        markerSourceRevision = $MarkerSource; fixtureId = $sessionFixture.ToString('N'); save = $null; load = $null }
    function Read-SE2SessionMarkerLaunch($Launch, [string]$Suffix) {
        # The probe always writes the same names; keep each launch's files apart.
        $kept = Join-Path $root ('marker-observations-' + $Suffix + '.jsonl')
        Assert-SE2NoReparseAncestor $observations
        Assert-SE2NoReparseAncestor $kept
        if (Test-Path -LiteralPath $observations -PathType Leaf) { Move-Item -LiteralPath $observations -Destination $kept }
        Move-Item -LiteralPath $markerConfig -Destination (Join-Path $root ('marker-probe-' + $Suffix + '.json'))
        $events = @(Get-Content -LiteralPath $kept -ErrorAction SilentlyContinue | ForEach-Object { ConvertFrom-Json -InputObject $_ })
        $lines = @($Launch.GameLines)
        $check = [ordered]@{ enginePid = $Launch.EnginePid; exitCode = $Launch.ExitCode
            cleanEngineShutdown = (@($lines | Where-Object { $_.Contains('[VRAGE_CORE]: Disposing logs and creating termination log.') }).Count -eq 1)
            loggedWarningsOrErrors = @($lines | Where-Object { $_ -match ' - [^>]*->  (Warning|Error): ' }).Count
            pluginLoadedTags = @($lines | Where-Object { $_.Contains('[Process Tag Added] : PluginLoaded') }).Count
            worldLoads = @($lines | Where-Object { $_.Contains('LOADING_TIME_FULL|WorldTransitionToGame') }).Count
            closeWindowCount = $Launch.ClosedWindowCount; stoppedProcessCount = $Launch.StoppedCount
            protectedProcessCount = $protected.Count; phases = @($events | ForEach-Object { Get-SE2EventValue $_ 'phase' }) }
        return @{ Events = $events; Check = $check }
    }
    try {
        $saveLaunch = Invoke-SE2OwnedLaunch -LaunchArguments $arguments -MarkerConfigPath $markerConfig `
            -ControllerResultName 'controller-result-save.json' -CloseAfterObservation '"phase":"save(Completed|Failed)"'
        $saveRead = Read-SE2SessionMarkerLaunch $saveLaunch 'save'
        $saveRead.Check['saveContainerOnDisk'] = Test-Path -LiteralPath (Join-Path $appData ('AppData/SaveGames/' + $saveName)) -PathType Container
        $saveRead.Check['saveFinishedLogLines'] = @($saveLaunch.GameLines | Where-Object { $_.Contains('[Saving] Finished save ' + $saveName + ': Success') }).Count
        $saveResult = Test-SE2SessionMarkerSaveRun -Events $saveRead.Events -RunId $runId -FixtureId $sessionFixture.ToString('N') `
            -Nonce $sessionNonce.ToString('N') -Check $saveRead.Check
        $saveRead.Check['written'] = $saveResult.written
        $saveRead.Check['serializerCalls'] = $saveResult.serializerCalls
        $saveRead.Check['failures'] = $saveResult.failures
        $sessionSummary.save = $saveRead.Check
        if (-not $saveResult.ok) {
            throw ('SessionMarker run A (save) acceptance failed: ' + ($saveResult.failures -join ', ') + '. Run B was NOT launched.')
        }
        if (@(Get-Process SpaceEngineers2* -ErrorAction SilentlyContinue).Count) {
            throw 'Not launching run B: a SpaceEngineers2 process is still running after run A.'
        }
        New-SE2SessionMarkerProbe -RunId $runId -FixtureId $sessionFixture -Nonce ([Guid]::NewGuid()) |
            ConvertTo-Json | Set-Content -LiteralPath $markerConfig -Encoding ascii
        $loadArguments = @($arguments | ForEach-Object { if ($_ -ceq ('-startContent:' + $Content)) { '-start:' + $saveName } else { $_ } })
        $loadLaunch = Invoke-SE2OwnedLaunch -LaunchArguments $loadArguments -MarkerConfigPath $markerConfig `
            -ControllerResultName 'controller-result-load.json'
        $loadRead = Read-SE2SessionMarkerLaunch $loadLaunch 'load'
        $loadResult = Test-SE2SessionMarkerLoadRun -Events $loadRead.Events -RunId $runId -Written $saveResult.written -Check $loadRead.Check
        $loadRead.Check['failures'] = $loadResult.failures
        $sessionSummary.load = $loadRead.Check
        if (-not $loadResult.ok) { throw ('SessionMarker run B (load) acceptance failed: ' + ($loadResult.failures -join ', ') + '.') }
        $sessionSummary.status = 'passed'
    } catch {
        $sessionSummary.failure = $_.Exception.Message
        throw
    } finally {
        $sessionSummary | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $root 'session-marker-smoke-summary.json') -Encoding utf8
    }
    Write-Host "SessionMarker smoke passed: $saveName written by PID $($saveLaunch.EnginePid) and restored (nonce, seq, fixture) by PID $($loadLaunch.EnginePid); both exited cleanly."
    return
}
if ($Mode -eq 'Ledger') {
    # EDGE-013. Every launch is one Invoke-SE2OwnedLaunch of an owned, hidden, isolated process.
    # Each case gets its own run folder (artifacts/se2-playtests/<guid>) because the driver binds
    # the save name to IF-R00-<runId> and allows no suffix; saves are copied aside between cycles.
    # A launcher/isolation exception aborts the whole suite; an acceptance failure fails only its
    # case (and Transfer, which needs Roundtrip's save).
    $suiteRunId = $runId
    $suiteRoot = $root
    $pluginArgument = '-plugins:' + (Join-Path $deploy 'IndustrialFrontier.SE2.Plugin.dll') + ';' + (Join-Path $deploy 'IndustrialFrontier.SE2.LedgerDriver.dll')
    $ledgerSummary = [ordered]@{ mode = $Mode; status = 'failed'; failure = $null; suiteRunId = $suiteRunId
        markerSourceRevision = $MarkerSource; files = $buildInfo.files; cases = [ordered]@{} }
    function Enter-SE2LedgerRun([string]$Id, [switch]$Reenter) {
        # Re-point the shared launch at this case's private run folder. -Reenter (case f's in-place
        # original reload) accepts only a folder this suite created: its disposable marker names $Id.
        if ($Reenter) {
            $caseRoot = [IO.Path]::GetFullPath((Join-Path $repo ('artifacts/se2-playtests/' + $Id))).TrimEnd('\', '/')
            Assert-SE2NoReparseAncestor $caseRoot
            $marker = Join-Path $caseRoot 'disposable.marker'
            Assert-SE2SaveCondition ((Test-Path -LiteralPath $marker -PathType Leaf) -and
                (Get-Content -LiteralPath $marker -Raw).Trim() -ceq $Id) 'ledger run re-entry'
        } else {
            $caseRoot = Get-SE2StagePath -StageDir (Join-Path $repo ('artifacts/se2-playtests/' + $Id)) -GameRoot $installation.GameRoot
        }
        foreach ($dir in @($caseRoot, (Join-Path $caseRoot 'appdata'), (Join-Path $caseRoot 'plugin-logs'))) {
            Assert-SE2NoReparseAncestor $dir
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
        }
        if (-not (Test-Path -LiteralPath (Join-Path $caseRoot 'disposable.marker'))) {
            $Id | Set-Content -LiteralPath (Join-Path $caseRoot 'disposable.marker') -Encoding ascii
            '1133870' | Set-Content -LiteralPath (Join-Path $caseRoot 'steam_appid.txt') -Encoding ascii
        }
        $script:runId = $Id
        $script:root = $caseRoot
        $script:appData = Join-Path $caseRoot 'appdata'
        $script:pluginLogs = Join-Path $caseRoot 'plugin-logs'
        $script:isolatedLogs = Join-Path $script:appData 'Temp/Logs'
        $script:resultPath = Join-Path $caseRoot 'driver-result.json'
        $script:config = Join-Path $caseRoot 'control.json'
    }
    function Get-SE2LedgerSaveDir([string]$Name) { Join-Path $appData ('AppData/SaveGames/' + $Name) }
    # One owned launch. $Probe $null means no plugins at all (the mod-absent save). $Options is
    # splatted into Invoke-SE2OwnedLaunch (EDGE-015's observe-only uninstalled load).
    function Invoke-SE2LedgerLaunch([string]$Label, $Probe, [string]$Start, [string]$CloseAfter, [hashtable]$Options = @{}) {
        if (@(Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue).Count) {
            throw "Not launching ledger launch ${Label}: a SpaceEngineers2 process not started by this launch is running."
        }
        $probePath = Join-Path $root 'ledger-probe.json'
        $observed = Join-Path $root 'ledger-observations.jsonl'
        $saveProbePath = Join-Path $root 'save-probe.json'
        $gifSignalPath = Join-Path $root $script:SE2FrameHistorySignal
        Assert-SE2NoReparseAncestor $probePath
        Assert-SE2NoReparseAncestor $observed
        Assert-SE2NoReparseAncestor $saveProbePath
        Assert-SE2NoReparseAncestor $gifSignalPath
        Assert-SE2SaveCondition (-not (Test-Path -LiteralPath $observed) -and -not (Test-Path -LiteralPath $probePath) -and
            -not (Test-Path -LiteralPath $saveProbePath) -and -not (Test-Path -LiteralPath $gifSignalPath)) 'stale ledger launch files'
        $launchArguments = @('-allowMultiple', '-hiddenWindow', '-nosplash', '-windowed', '-forceDisableCrashReporting', $Start, ('-appData:' + $appData))
        $saveProbeName = $null
        if ($Options.ContainsKey('Plugins')) {
            # PlayerFresh / PlayerLateDeclare: the Player plugin (plus, to save, the standalone save probe), with no
            # driver and no driver probe file.
            Assert-SE2SaveCondition (-not $Probe) 'a plugin override has no driver probe'
            $launchArguments += $Options.Plugins
            $Options = $Options.Clone()
            $Options.Remove('Plugins')
            if ($Options.ContainsKey('SaveProbe')) {
                # The probe saves exactly this run's own loaded save, in place (SaveProbeConfig guards the same).
                $saveProbeName = [string]$Options.SaveProbe
                $Options.Remove('SaveProbe')
                Assert-SE2SaveCondition ($saveProbeName -ceq ('IF-R00-' + $runId) -and $Start -ceq ('-start:' + $saveProbeName) -and
                    $launchArguments[-1].Contains('IndustrialFrontier.SE2.SaveProbe.dll')) 'save probe launch'
                [ordered]@{ RunId = [Guid]::ParseExact($runId, 'N').ToString('D'); SaveName = $saveProbeName } |
                    ConvertTo-Json | Set-Content -LiteralPath $saveProbePath -Encoding ascii
                $Options['SaveProbeConfigPath'] = $saveProbePath
            }
        }
        Assert-SE2SaveCondition (-not $Options.ContainsKey('SaveProbe')) 'the save probe needs the Player plugin override'
        if ($Probe) {
            $launchArguments += $pluginArgument
            if ($FrameHistoryGif) {
                # Opt-in: the driver records from world load; the launch asks for the end-of-case GIF before it closes.
                $Probe['FrameHistory'] = $true
                $Options = $Options.Clone()
                if (-not $Options.ContainsKey('KillAfterObservation')) { $Options['FrameHistoryEnd'] = $true }
            }
            $Probe | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $probePath -Encoding ascii
        }
        if (@($launchArguments | Where-Object { $_.Contains('"') }).Count) { throw 'Unexpected quote in launch arguments.' }
        $launch = Invoke-SE2OwnedLaunch -LaunchArguments $launchArguments -LedgerConfigPath $(if ($Probe) { $probePath } else { '' }) `
            -ControllerResultName ('controller-result-' + $Label + '.json') -CloseAfterObservation $CloseAfter @Options
        $kept = Join-Path $root ('ledger-observations-' + $Label + '.jsonl')
        if (Test-Path -LiteralPath $observed -PathType Leaf) { Move-Item -LiteralPath $observed -Destination $kept }
        if ($Probe) { Move-Item -LiteralPath $probePath -Destination (Join-Path $root ('ledger-probe-' + $Label + '.json')) }
        if ($saveProbeName) { Move-Item -LiteralPath $saveProbePath -Destination (Join-Path $root ('save-probe-' + $Label + '.json')) }
        if (Test-Path -LiteralPath $gifSignalPath) { Move-Item -LiteralPath $gifSignalPath -Destination (Join-Path $root ('frame-history-end-' + $Label + '.request')) }
        $events = @(Get-Content -LiteralPath $kept -ErrorAction SilentlyContinue | ForEach-Object { ConvertFrom-Json -InputObject $_ })
        $lines = @($launch.GameLines)
        $check = [ordered]@{ label = $Label; runId = $runId; enginePid = $launch.EnginePid; exitCode = $launch.ExitCode
            cleanEngineShutdown = (@($lines | Where-Object { $_.Contains('[VRAGE_CORE]: Disposing logs and creating termination log.') }).Count -eq 1)
            loggedWarningsOrErrors = @($lines | Where-Object { $_ -match ' - [^>]*->  (Warning|Error): ' }).Count
            pluginLoadedTags = @($lines | Where-Object { $_.Contains('[Process Tag Added] : PluginLoaded') }).Count
            worldLoads = @($lines | Where-Object { $_.Contains('LOADING_TIME_FULL|WorldTransitionToGame') }).Count
            closeWindowCount = $launch.ClosedWindowCount; stoppedProcessCount = $launch.StoppedCount; forcedStop = [bool]$launch.ForcedStop
            protectedProcessCount = $protected.Count; phases = @($events | ForEach-Object { Get-SE2EventValue $_ 'phase' }) }
        # The counted lines themselves: a case that does not gate on them still records what the engine said.
        $check['loggedWarningLines'] = @(Get-SE2LedgerWarningLines -Lines $lines)
        if ($launch.Focus) { foreach ($key in @($launch.Focus.Keys)) { $check[$key] = $launch.Focus[$key] } }
        if ($Probe -and $Probe.Contains('FrameHistory') -and $null -ne $launch.EnginePid) {
            # GIFs exist only inside this run's appdata until copied to its git-ignored evidence folder here.
            $gifEvidence = Get-SE2FrameHistoryEvidence -AppData $appData -ProcessId $launch.EnginePid -Events $events `
                -Destination (Join-Path $root ('evidence/frame-history/' + $Label))
            $gifEvidence['endState'] = $launch.FrameHistoryEnd
            $check['frameHistory'] = $gifEvidence
            foreach ($gif in @($gifEvidence.gifs | Where-Object { $_.evidence })) { $script:frameHistoryPaths += $gif.evidence }
            if (@($gifEvidence.outsideAppData).Count) { throw "Launch ${Label}: a frame-history GIF was written outside the run's own appdata." }
        }
        if ($Options.ContainsKey('MeasurePerformance')) {
            $check['performanceNative'] = Get-SE2LedgerPerformanceNative -GameLines $lines
            $check['performanceSamples'] = @($launch.PerformanceSamples)
            $check['addedPluginArguments'] = @($launchArguments | Where-Object { $_ -clike '-plugins:*' }).Count
        }
        if ($Probe -and $Probe.Contains('Ui')) {
            # The probe's in-process frames and tree dumps, by path relative to this run's appdata.
            $check['uiFiles'] = @(Get-SE2LedgerUiFiles -AppData $appData -ModPanel:($Probe.Ui -cin 'Panel', 'PanelAbsent') -Visual:($Probe.Ui -ceq 'Visual'))
        }
        if ($Probe -and $Probe.Contains('Panel')) {
            $pluginLog = Get-SE2PluginSessionLog $pluginLogs $launch.EnginePid
            $check['panelRegistrationLogs'] = @(Get-Content -LiteralPath $pluginLog -ErrorAction SilentlyContinue |
                Where-Object { $_.EndsWith('Ledger debug menu registered for the local host.') }).Count
        }
        if ($Probe -and $Probe.Contains('SaveName')) {
            $check['saveContainerOnDisk'] = Test-Path -LiteralPath (Get-SE2LedgerSaveDir $Probe.SaveName) -PathType Container
            $check['saveFinishedLogLines'] = @($lines | Where-Object { $_.Contains('[Saving] Finished save ' + $Probe.SaveName + ': Success') }).Count
            if ($Probe.Contains('Ui') -and $Probe.Ui -ceq 'Panel') {
                $check['panelSaveMeta'] = Get-SE2LedgerPanelSaveEvidence -SaveDir (Get-SE2LedgerSaveDir $Probe.SaveName)
            }
        }
        if ($saveProbeName) {
            $check['saveContainerOnDisk'] = Test-Path -LiteralPath (Get-SE2LedgerSaveDir $saveProbeName) -PathType Container
            $check['saveFinishedLogLines'] = @($lines | Where-Object { $_.Contains('[Saving] Finished save ' + $saveProbeName + ': Success') }).Count
        }
        if ($Options.ContainsKey('Observe')) {
            # Record what the engine did; nothing here decides acceptance (Get-SE2UninstalledLoadVerdict does).
            foreach ($key in @('TimedOut', 'WorldLoadObserved', 'LoadFailed', 'ReportRestartLogged', 'CrashReporterCount', 'NoLoadClose', 'CloseAfterLoadSeconds')) {
                $check[$key.Substring(0, 1).ToLowerInvariant() + $key.Substring(1)] = $launch.$key
            }
            $check['observedLines'] = Get-SE2UninstalledLogDigest -Lines $lines
        }
        return @{ Events = $events; Check = $check }
    }
    function Invoke-SE2LedgerStep([string]$Label, $Probe, [string]$Start, [hashtable]$Expect, [switch]$Kill, [hashtable]$FixtureExpect) {
        $close = $(if ($Probe.Contains('SaveName')) { '"phase":"save(Completed|Failed)"' }
            elseif ($Probe.Contains('Fixture')) { '"phase":"(fixtureDone|fixtureFailed|ledgerFailed)"' }
            else { '"phase":"(ledgerReady|ledgerFailed)"' })
        if ($Kill) {
            Assert-SE2SaveCondition ($Probe.Contains('Fixture') -and -not $Probe.Contains('SaveName')) 'forced stop needs an unsaved fixture launch'
            $read = Invoke-SE2LedgerLaunch $Label $Probe $Start '' @{ KillAfterObservation = '"phase":"(fixtureDone|fixtureFailed|ledgerFailed)"' }
        } else {
            # SurvivalNOFTUE keeps materializing procedural sectors for a while after load; a window close in
            # that window can hit the vanilla EntitySector assertion on exit (crash path, exit -1). Fixture
            # launches therefore stay in the world for 60 s before the normal close.
            $read = Invoke-SE2LedgerLaunch $Label $Probe $Start $close $(if ($Probe.Contains('Fixture')) { @{ MinWorldSeconds = 60 } } else { @{} })
        }
        $result = Test-SE2LedgerLaunch -Events $read.Events -RunId $runId -Check $read.Check -Expect $Expect
        $read.Check['facts'] = $result.facts
        $read.Check['failures'] = $result.failures
        if ($FixtureExpect) {
            # ADR-008 exact reconciliation of the physical fixture script in the same launch.
            $fixture = Test-SE2FixtureLaunch -Events $read.Events -Expect $FixtureExpect
            $read.Check['fixture'] = $fixture.facts
            $read.Check['failures'] = @($result.failures) + @($fixture.failures | ForEach-Object { 'fixture:' + $_ })
            $result = [pscustomobject]@{ ok = ($result.ok -and $fixture.ok); failures = $read.Check['failures']; facts = $result.facts }
        }
        if ($Probe.Contains('SaveName') -and $read.Check.saveContainerOnDisk) {
            # Snapshot the save aside: the next cycle saves under the same (suffix-free) name.
            $read.Check['saveCopy'] = Copy-SE2LedgerSave -Source (Get-SE2LedgerSaveDir $Probe.SaveName) -Destination (Join-Path $root ('saves/' + $Label))
        }
        return [pscustomobject]@{ ok = $result.ok; check = $read.Check; facts = $result.facts }
    }
    function Invoke-SE2LedgerCase([string]$Name, [scriptblock]$Body) {
        $case = [ordered]@{ status = 'failed'; runId = $null; failure = $null; launches = @() }
        $ledgerSummary.cases[$Name] = $case
        & $Body $case
        # Every launch's engine warning count is in the case output, also where the case does not gate on it (Spikes,
        # AnchoredPort, W1b, W2, W3 record it; the lines are in each launch's loggedWarningLines).
        $case['engineWarnings'] = @(Get-SE2CaseEngineWarnings -Launches $case.launches)
        # A body may settle its own status (not-run, blocked); otherwise no failure means passed.
        if (-not $case.failure -and $case.status -eq 'failed') { $case.status = 'passed' }
        Write-Host "Ledger case ${Name}: $($case.status)$(if ($case.failure) { ' - ' + $case.failure })"
        if (@($case.engineWarnings).Count) { Write-Host ("Ledger case ${Name}: engine warnings or errors logged - " + (@($case.engineWarnings) -join ', ')) }
    }
    $frameHistoryPaths = @()
    $final = $null
    $mutationFinal = $null
    $fixtureOps = $null
    try {
        if ($LedgerCase -contains 'Roundtrip') {
            Invoke-SE2LedgerCase 'Roundtrip' {
                param($case)
                # (a) Initialize + Fill near the size the driver allows, save, then 3 load/advance/save cycles.
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $save = 'IF-R00-' + $runId
                $previous = $null
                for ($cycle = 1; $cycle -le 4; $cycle++) {
                    if ($cycle -eq 1) {
                        $probe = New-SE2LedgerProbe -RunId $runId -Steps 128 -Fill -Initialize -SaveName $save
                        $expect = @{ Status = 'Missing'; Mode = 'Uninitialized'; Initialize = $true; Steps = 128; Save = $true; Message = 'saved without the mod' }
                        $start = '-startContent:EmptyWorld'
                    } else {
                        $probe = New-SE2LedgerProbe -RunId $runId -Steps 16 -SaveName $save
                        $expect = @{ Status = 'Valid'; Mode = 'Active'; Steps = 16; Save = $true; LoadedSha = $previous.savedSha
                            LoadedRevision = $previous.savedRevision; WorldId = $previous.worldId }
                        $start = '-start:' + $save
                    }
                    $step = Invoke-SE2LedgerStep ('cycle' + $cycle) $probe $start $expect
                    $case.launches += $step.check
                    if (-not $step.ok) { $case.failure = "cycle $cycle acceptance: " + ($step.check.failures -join ', '); return }
                    $previous = $step.facts
                }
                $script:final = [ordered]@{ sha = $previous.savedSha; bytes = $previous.savedBytes; revision = $previous.savedRevision
                    worldId = $previous.worldId; save = (Join-Path $root 'saves/cycle4') }
            }
        }
        if ($LedgerCase -contains 'Transfer') {
            Invoke-SE2LedgerCase 'Transfer' {
                param($case)
                # (b) The final Roundtrip save, renamed into a fresh run folder, loaded by process B.
                if (-not $final) { $case.status = 'not-run'; $case.failure = 'Roundtrip did not pass in this invocation.'; return }
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $save = 'IF-R00-' + $runId
                $case['copy'] = Copy-SE2LedgerSave -Source $final.save -Destination (Get-SE2LedgerSaveDir $save)
                $step = Invoke-SE2LedgerStep 'transfer' (New-SE2LedgerProbe -RunId $runId) ('-start:' + $save) @{ Status = 'Valid'
                    Mode = 'Active'; Steps = 0; Save = $false; LoadedSha = $final.sha; LoadedRevision = $final.revision; WorldId = $final.worldId }
                $case.launches += $step.check
                if (-not $step.ok) { $case.failure = 'transfer acceptance: ' + ($step.check.failures -join ', ') }
            }
        }
        if ($LedgerCase -contains 'Mutation') {
            Invoke-SE2LedgerCase 'Mutation' {
                param($case)
                # DEV-002 (ADR-008): default-off, then exact physical mutation of the fresh fixture crate, then reload.
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $save = 'IF-R00-' + $runId
                $script:fixtureOps = [ordered]@{ A = [Guid]::NewGuid(); W = [Guid]::NewGuid(); D = [Guid]::NewGuid() }
                $opA = New-SE2FixtureOperation -OperationId $fixtureOps.A -Direction Deposit -Units 5 -ExpectedBefore 1
                $opW = New-SE2FixtureOperation -OperationId $fixtureOps.W -Direction Withdraw -Units 2 -ExpectedBefore 6
                $fresh = @{ Units = 1; Revision = 0; Credits = [decimal]1000; Receipts = 0 }
                $initExpect = @{ Status = 'Missing'; Mode = 'Uninitialized'; Initialize = $true; Steps = 0; Message = 'saved without the mod' }

                $off = Invoke-SE2LedgerStep 'writes-off' (New-SE2LedgerProbe -RunId $runId -Initialize -Fixture (New-SE2FixtureScript -Operations @($opA))) `
                    '-startContent:SurvivalNOFTUE' ($initExpect + @{ Save = $false }) -FixtureExpect @{ Grant = $false; Before = $fresh
                        Ops = @(@{ Phase = 'fixtureRefused'; Error = 'FixtureWritesDisabled'; Refusal = $null }) }
                $case.launches += $off.check
                if (-not $off.ok) { $case.failure = 'writes-off: ' + ($off.check.failures -join ', '); return }

                $ops = @($opA, $opA,
                    (New-SE2FixtureOperation -OperationId $fixtureOps.A -Direction Deposit -Units 4 -ExpectedBefore 1),
                    (New-SE2FixtureOperation -OperationId ([Guid]::NewGuid()) -Direction Withdraw -Units 1 -ExpectedBefore 1),
                    (New-SE2FixtureOperation -OperationId ([Guid]::NewGuid()) -Direction Withdraw -Units 1 -ExpectedBefore 6 -StaleRevision),
                    (New-SE2FixtureOperation -OperationId ([Guid]::NewGuid()) -Direction Withdraw -Units 7 -ExpectedBefore 6),
                    (New-SE2FixtureOperation -OperationId ([Guid]::NewGuid()) -Direction Deposit -Units 6 -ExpectedBefore 6),
                    $opW)
                $mutate = Invoke-SE2LedgerStep 'mutate' (New-SE2LedgerProbe -RunId $runId -Initialize -SaveName $save `
                        -Fixture (New-SE2FixtureScript -Operations $ops -AllowWrites)) '-startContent:SurvivalNOFTUE' ($initExpect + @{ Save = $true; ExtraRevisions = 2 }) `
                    -FixtureExpect @{ Grant = $true; Before = $fresh; Ops = @(
                        @{ Phase = 'fixtureApplied'; Error = $null; Refusal = $null },
                        @{ Phase = 'fixtureReplayed'; Error = $null; Refusal = $null },
                        @{ Phase = 'fixtureRefused'; Error = 'OperationConflict'; Refusal = $null },
                        @{ Phase = 'fixtureRefused'; Error = 'FixtureRejected'; Refusal = 'StaleInventory' },
                        @{ Phase = 'fixtureRefused'; Error = 'StaleRevision'; Refusal = $null },
                        @{ Phase = 'fixtureRefused'; Error = 'FixtureRejected'; Refusal = 'InsufficientUnits' },
                        @{ Phase = 'fixtureRefused'; Error = 'FixtureRejected'; Refusal = 'InsufficientCapacity' },
                        @{ Phase = 'fixtureApplied'; Error = $null; Refusal = $null }) }
                $case.launches += $mutate.check
                if (-not $mutate.ok) { $case.failure = 'mutate: ' + ($mutate.check.failures -join ', '); return }

                $reload = Invoke-SE2LedgerStep 'verify-reload' (New-SE2LedgerProbe -RunId $runId -Fixture (New-SE2FixtureScript -Operations @($opA, $opW) -AllowWrites)) `
                    ('-start:' + $save) @{ Status = 'Valid'; Mode = 'Active'; Steps = 0; Save = $false; LoadedSha = $mutate.facts.savedSha
                        LoadedRevision = 2; WorldId = $mutate.facts.worldId } `
                    -FixtureExpect @{ Grant = $true; Before = @{ Units = 4; Revision = 2; Credits = [decimal]962.50; Receipts = 2 }
                        Ops = @(@{ Phase = 'fixtureReplayed'; Error = $null; Refusal = $null }, @{ Phase = 'fixtureReplayed'; Error = $null; Refusal = $null }) }
                $case.launches += $reload.check
                if (-not $reload.ok) { $case.failure = 'verify-reload: ' + ($reload.check.failures -join ', '); return }
                $script:mutationFinal = [ordered]@{ sha = $mutate.facts.savedSha; revision = $mutate.facts.savedRevision
                    worldId = $mutate.facts.worldId; save = (Join-Path $root 'saves/mutate') }
            }
        }
        if ($LedgerCase -contains 'PhysicalRoundtrip') {
            Invoke-SE2LedgerCase 'PhysicalRoundtrip' {
                param($case)
                # DEV-002 round-trip: Mutation's save in a fresh run folder; a forced stop after an applied but
                # unsaved operation, recovery by idempotent replay, save, and a final reload.
                if (-not $mutationFinal) { $case.status = 'not-run'; $case.failure = 'Mutation did not pass in this invocation.'; return }
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $save = 'IF-R00-' + $runId
                $case['copy'] = @(Copy-SE2LedgerSave -Source $mutationFinal.save -Destination (Get-SE2LedgerSaveDir $save))
                $opA = New-SE2FixtureOperation -OperationId $fixtureOps.A -Direction Deposit -Units 5 -ExpectedBefore 1
                $opW = New-SE2FixtureOperation -OperationId $fixtureOps.W -Direction Withdraw -Units 2 -ExpectedBefore 6
                $opD = New-SE2FixtureOperation -OperationId $fixtureOps.D -Direction Deposit -Units 3 -ExpectedBefore 4
                $replay = @{ Phase = 'fixtureReplayed'; Error = $null; Refusal = $null }
                $applied = @{ Phase = 'fixtureApplied'; Error = $null; Refusal = $null }
                $saved = @{ Units = 4; Revision = 2; Credits = [decimal]962.50; Receipts = 2 }
                $loadSaved = @{ Status = 'Valid'; Mode = 'Active'; Steps = 0; LoadedSha = $mutationFinal.sha; LoadedRevision = 2; WorldId = $mutationFinal.worldId }

                $kill = Invoke-SE2LedgerStep 'interrupt' (New-SE2LedgerProbe -RunId $runId -Fixture (New-SE2FixtureScript -Operations @($opW, $opD) -AllowWrites)) `
                    ('-start:' + $save) ($loadSaved + @{ Save = $false; ForcedStop = $true }) -Kill `
                    -FixtureExpect @{ Grant = $true; Before = $saved; Ops = @($replay, $applied) }
                $case.launches += $kill.check
                if (-not $kill.ok) { $case.failure = 'interrupt: ' + ($kill.check.failures -join ', '); return }
                $afterKill = Compare-SE2LedgerSaveManifest -Before $case.copy -After @(Get-SE2LedgerSaveManifest -SaveDir (Get-SE2LedgerSaveDir $save))
                $case['saveAfterInterrupt'] = $afterKill
                if ($afterKill.changed.Count -or $afterKill.added.Count -or $afterKill.removed.Count) {
                    $case.failure = 'The forced stop changed the disposable save directory.'; return
                }

                $recover = Invoke-SE2LedgerStep 'recover' (New-SE2LedgerProbe -RunId $runId -SaveName $save `
                        -Fixture (New-SE2FixtureScript -Operations @($opD, $opD) -AllowWrites)) ('-start:' + $save) `
                    ($loadSaved + @{ Save = $true; ExtraRevisions = 1 }) -FixtureExpect @{ Grant = $true; Before = $saved; Ops = @($applied, $replay) }
                $case.launches += $recover.check
                if (-not $recover.ok) { $case.failure = 'recover: ' + ($recover.check.failures -join ', '); return }

                $verify = Invoke-SE2LedgerStep 'verify' (New-SE2LedgerProbe -RunId $runId -Fixture (New-SE2FixtureScript -Operations @($opD, $opA, $opW) -AllowWrites)) `
                    ('-start:' + $save) @{ Status = 'Valid'; Mode = 'Active'; Steps = 0; Save = $false; LoadedSha = $recover.facts.savedSha
                        LoadedRevision = 3; WorldId = $mutationFinal.worldId } `
                    -FixtureExpect @{ Grant = $true; Before = @{ Units = 7; Revision = 3; Credits = [decimal]925.00; Receipts = 3 }; Ops = @($replay, $replay, $replay) }
                $case.launches += $verify.check
                if (-not $verify.ok) { $case.failure = 'verify: ' + ($verify.check.failures -join ', ') }
            }
        }
        if ($LedgerCase -contains 'Spikes') {
            Invoke-SE2LedgerCase 'Spikes' {
                param($case)
                # R01 W1 spike window (docs/integration/R01-SPIKES.md): survey a fresh SurvivalNOFTUE world (writes only
                # there), reload its save, then load a copy of it in a new run folder. This case records facts; the spike
                # verdicts are read from the observation files. A launch counts when it closed cleanly and the probe
                # reported spikeDone; engine warnings are recorded, not fatal, because spawning a grid may log some.
                function Invoke-SE2SpikeLaunch([string]$Label, $Probe, [string]$Start, [string]$Close, [int]$Cap) {
                    $read = Invoke-SE2LedgerLaunch $Label $Probe $Start $Close @{ MinWorldSeconds = 60; CloseCapSeconds = $Cap; LaunchTimeoutSeconds = $Cap + 200 }
                    $gate = @(Get-SE2LedgerLaunchFailures -Check $read.Check -Events $read.Events -RunId $runId | Where-Object { $_ -cne 'loggedWarningsOrErrors' })
                    $phases = @($read.Events | ForEach-Object { [string](Get-SE2EventValue $_ 'phase') })
                    if ($phases -cnotcontains 'spikeDone') { $gate += 'noSpikeDone' }
                    if ($Probe.Contains('SaveName') -and -not $read.Check.saveContainerOnDisk) { $gate += 'noSave' }
                    $read.Check['failures'] = @($gate)
                    $read.Check['spikePhases'] = @($phases | Where-Object { $_ -clike 'spike*' })
                    # A guarded step error is a spike finding, not a launch failure: recorded here, judged in R01-SPIKES.md.
                    $read.Check['spikeStepErrors'] = @($phases | Where-Object { $_ -ceq 'spikeStepError' }).Count
                    $case.launches += $read.Check
                    # Callers wrap the call in @(): an empty or one-item result unrolls (StrictMode has no .Count on $null).
                    return @($gate)
                }
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $save = 'IF-R00-' + $runId
                $survey = @(Invoke-SE2SpikeLaunch 'survey' (New-SE2LedgerProbe -RunId $runId -SaveName $save -Spike Survey) `
                    '-startContent:SurvivalNOFTUE' '"phase":"(save(Completed|Failed)|spikeFailed|ledgerFailed)"' 300)
                if ($survey.Count) { $case.failure = 'survey: ' + ($survey -join ', '); return }
                $case['saveCopy'] = Copy-SE2LedgerSave -Source (Get-SE2LedgerSaveDir $save) -Destination (Join-Path $root 'saves/survey')
                $surveyRoot = $root
                $reload = @(Invoke-SE2SpikeLaunch 'reload' (New-SE2LedgerProbe -RunId $runId -Spike Verify) ('-start:' + $save) `
                    '"phase":"(spikeDone|spikeFailed|ledgerFailed)"' 240)
                if ($reload.Count) { $case.failure = 'reload: ' + ($reload -join ', '); return }
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['copyRunId'] = $runId
                $copied = 'IF-R00-' + $runId
                $case['copy'] = @(Copy-SE2LedgerSave -Source (Join-Path $surveyRoot 'saves/survey') -Destination (Get-SE2LedgerSaveDir $copied))
                $copy = @(Invoke-SE2SpikeLaunch 'copy' (New-SE2LedgerProbe -RunId $runId -Spike Verify) ('-start:' + $copied) `
                    '"phase":"(spikeDone|spikeFailed|ledgerFailed)"' 240)
                if ($copy.Count) { $case.failure = 'copy: ' + ($copy -join ', ') }
            }
        }
        if ($LedgerCase -contains 'AnchoredPort') {
            Invoke-SE2LedgerCase 'AnchoredPort' {
                param($case)
                # R01 S8 follow-up (docs/integration/R01-SPIKES.md): spawn one-block static ports INTO the terrain beside the
                # character (plus one floating control) in a fresh SurvivalNOFTUE world, save, reload, and load a copy in a new
                # run folder. Facts only; which ports stay static is read from the observation files. Same launch gate as Spikes.
                function Invoke-SE2AnchorLaunch([string]$Label, $Probe, [string]$Start, [string]$Close, [int]$Cap) {
                    $read = Invoke-SE2LedgerLaunch $Label $Probe $Start $Close @{ MinWorldSeconds = 60; CloseCapSeconds = $Cap; LaunchTimeoutSeconds = $Cap + 200 }
                    $gate = @(Get-SE2LedgerLaunchFailures -Check $read.Check -Events $read.Events -RunId $runId | Where-Object { $_ -cne 'loggedWarningsOrErrors' })
                    $phases = @($read.Events | ForEach-Object { [string](Get-SE2EventValue $_ 'phase') })
                    if ($phases -cnotcontains 'spikeDone') { $gate += 'noSpikeDone' }
                    if ($Probe.Contains('SaveName') -and -not $read.Check.saveContainerOnDisk) { $gate += 'noSave' }
                    # Timing check: the sample window must cover the engine's one-shot anchor test (worst case plus a
                    # margin, computed by the probe). A short window is a failed launch, not a verdict.
                    $doneEvent = @($read.Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'spikeDone' } | Select-Object -Last 1)
                    $covers = if ($doneEvent.Count) { Get-SE2EventValue $doneEvent[0] 'coversAnchorTest' } else { $null }
                    if ($doneEvent.Count -and $covers -ne $true) { $gate += 'anchorWindowShort' }
                    $read.Check['anchorWindowSeconds'] = if ($doneEvent.Count) { Get-SE2EventValue $doneEvent[0] 'anchorWindowSeconds' } else { $null }
                    $read.Check['failures'] = @($gate)
                    $read.Check['spikePhases'] = @($phases | Where-Object { $_ -clike 'spike*' })
                    $read.Check['spikeStepErrors'] = @($phases | Where-Object { $_ -ceq 'spikeStepError' }).Count
                    $case.launches += $read.Check
                    # Callers wrap the call in @(): an empty or one-item result unrolls (StrictMode has no .Count on $null).
                    return @($gate)
                }
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $save = 'IF-R00-' + $runId
                $survey = @(Invoke-SE2AnchorLaunch 'survey' (New-SE2LedgerProbe -RunId $runId -SaveName $save -Spike AnchorSurvey) `
                    '-startContent:SurvivalNOFTUE' '"phase":"(save(Completed|Failed)|spikeFailed|ledgerFailed)"' 300)
                if ($survey.Count) { $case.failure = 'survey: ' + ($survey -join ', '); return }
                $case['saveCopy'] = Copy-SE2LedgerSave -Source (Get-SE2LedgerSaveDir $save) -Destination (Join-Path $root 'saves/survey')
                $surveyRoot = $root
                $reload = @(Invoke-SE2AnchorLaunch 'reload' (New-SE2LedgerProbe -RunId $runId -Spike AnchorVerify) ('-start:' + $save) `
                    '"phase":"(spikeDone|spikeFailed|ledgerFailed)"' 240)
                if ($reload.Count) { $case.failure = 'reload: ' + ($reload -join ', '); return }
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['copyRunId'] = $runId
                $copied = 'IF-R00-' + $runId
                $case['copy'] = @(Copy-SE2LedgerSave -Source (Join-Path $surveyRoot 'saves/survey') -Destination (Get-SE2LedgerSaveDir $copied))
                $copy = @(Invoke-SE2AnchorLaunch 'copy' (New-SE2LedgerProbe -RunId $runId -Spike AnchorVerify) ('-start:' + $copied) `
                    '"phase":"(spikeDone|spikeFailed|ledgerFailed)"' 240)
                if ($copy.Count) { $case.failure = 'copy: ' + ($copy -join ', ') }
            }
        }
        if ($LedgerCase -contains 'SpawnedPort') {
            Invoke-SE2LedgerCase 'SpawnedPort' {
                param($case)
                # R02 spawned-port spike (docs/integration/R02-SPAWNED-PORT-SPIKE.md), opt-in only: place one-crate static grids on
                # the terrain of a fresh SurvivalNOFTUE world, treat them as a player might, save; reload; load a copy; then load
                # a copy with NO plugins (the mod removed). Facts only: the verdicts are read from the observation files.
                function Invoke-SE2SpawnLaunch([string]$Label, $Probe, [string]$Start, [string]$Close, [int]$Cap) {
                    $read = Invoke-SE2LedgerLaunch $Label $Probe $Start $Close @{ MinWorldSeconds = 60; CloseCapSeconds = $Cap; LaunchTimeoutSeconds = $Cap + 200 }
                    $gate = @(Get-SE2LedgerLaunchFailures -Check $read.Check -Events $read.Events -RunId $runId | Where-Object { $_ -cne 'loggedWarningsOrErrors' })
                    $spikeDone = @($read.Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'spikeDone' } | Select-Object -Last 1)
                    if (-not $spikeDone.Count) { $gate += 'noSpikeDone' }
                    elseif ((Get-SE2EventValue $spikeDone[0] 'coversAnchorTest') -ne $true) { $gate += 'spawnWindowShort' }
                    if ($Probe.Contains('SaveName') -and -not $read.Check.saveContainerOnDisk) { $gate += 'noSave' }
                    $read.Check['failures'] = @($gate)
                    $read.Check['spikeStepErrors'] = @($read.Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'spikeStepError' }).Count
                    $samples = @($read.Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'spawnSample' } | Select-Object -Last 1)
                    $read.Check['lastSample'] = if ($samples.Count) { Get-SE2EventValue $samples[0] 'crates' } else { $null }
                    $case.launches += $read.Check
                    return @($gate)
                }
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $save = 'IF-R00-' + $runId
                $survey = @(Invoke-SE2SpawnLaunch 'survey' (New-SE2LedgerProbe -RunId $runId -SaveName $save -Spike SpawnSurvey) `
                    '-startContent:SurvivalNOFTUE' '"phase":"(save(Completed|Failed)|spikeFailed|ledgerFailed)"' 420)
                if ($survey.Count) { $case.failure = 'survey: ' + ($survey -join ', '); return }
                $case['saveCopy'] = Copy-SE2LedgerSave -Source (Get-SE2LedgerSaveDir $save) -Destination (Join-Path $root 'saves/survey')
                $seedCopy = Join-Path $root 'saves/survey'
                $reload = @(Invoke-SE2SpawnLaunch 'reload' (New-SE2LedgerProbe -RunId $runId -Spike SpawnVerify) ('-start:' + $save) `
                    '"phase":"(spikeDone|spikeFailed|ledgerFailed)"' 240)
                if ($reload.Count) { $case.failure = 'reload: ' + ($reload -join ', '); return }
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['copyRunId'] = $runId
                $copied = 'IF-R00-' + $runId
                $null = Copy-SE2LedgerSave -Source $seedCopy -Destination (Get-SE2LedgerSaveDir $copied)
                $copy = @(Invoke-SE2SpawnLaunch 'copy' (New-SE2LedgerProbe -RunId $runId -Spike SpawnVerify) ('-start:' + $copied) `
                    '"phase":"(spikeDone|spikeFailed|ledgerFailed)"' 240)
                if ($copy.Count) { $case.failure = 'copy: ' + ($copy -join ', '); return }
                # The mod removed: observed only (EDGE-015 predicts a refusal that leaves the save unchanged), as in UninstalledLoad.
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['uninstalledRunId'] = $runId
                $removed = 'IF-R00-' + $runId
                $before = Copy-SE2LedgerSave -Source $seedCopy -Destination (Get-SE2LedgerSaveDir $removed)
                $plain = Invoke-SE2LedgerLaunch 'uninstalled' $null ('-start:' + $removed) '' @{ Observe = $true
                    CloseAfterEngineLog = '\[Saving\] Finished (autosave|save) .*: Success|Loading of save .* ended with exception'; CloseCapSeconds = 420
                    LaunchTimeoutSeconds = 560; NoLoadCloseSeconds = 150 }
                $result = Select-SE2UninstalledResultSave -SaveGames (Join-Path $appData 'AppData/SaveGames') -LoadedName $removed -Before $before
                $case['uninstalledSave'] = [ordered]@{ kind = $result.kind; loadedPresent = $result.loadedPresent; loadedDiff = $result.loadedDiff }
                $case.launches += $plain.Check
            }
        }
        if ($LedgerCase -contains 'W1b') {
            Invoke-SE2LedgerCase 'W1b' {
                param($case)
                # R01 W1b follow-up window (docs/integration/R01-SPIKES.md "W1b plan"): re-check S1-S3, then key stability
                # (K), stack limits (L), isolation facts (I), single writer (S), presence (P) and test placement (T) in a fresh
                # SurvivalNOFTUE world (writes only there), reload its save, then load a copy in a new run folder. Facts only:
                # a launch fails only when the probe did not finish (no spikeDone, no w1bSummary, no survey save, or a split
                # watch shorter than the split grid's anchor test); each case's verdict (answered or inconclusive) and the
                # cross-launch key comparison are recorded for R01-SPIKES.md.
                function Invoke-SE2W1bLaunch([string]$Label, $Probe, [string]$Start, [string]$Close, [int]$Cap) {
                    $read = Invoke-SE2LedgerLaunch $Label $Probe $Start $Close @{ MinWorldSeconds = 60; CloseCapSeconds = $Cap; LaunchTimeoutSeconds = $Cap + 200 }
                    $gate = @(Get-SE2LedgerLaunchFailures -Check $read.Check -Events $read.Events -RunId $runId | Where-Object { $_ -cne 'loggedWarningsOrErrors' })
                    $phases = @($read.Events | ForEach-Object { [string](Get-SE2EventValue $_ 'phase') })
                    if ($phases -cnotcontains 'spikeDone') { $gate += 'noSpikeDone' }
                    if ($Probe.Contains('SaveName') -and -not $read.Check.saveContainerOnDisk) { $gate += 'noSave' }
                    $summary = @($read.Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'w1bSummary' } | Select-Object -Last 1)
                    if (-not $summary.Count) { $gate += 'noW1bSummary' }
                    # The survey must watch the split grid past the engine's one-shot anchor test (computed by the probe).
                    $doneEvent = @($read.Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'spikeDone' } | Select-Object -Last 1)
                    if ($doneEvent.Count -and (Get-SE2EventValue $doneEvent[0] 'coversSplitWatch') -ne $true) { $gate += 'w1bSplitWatchShort' }
                    $read.Check['failures'] = @($gate)
                    $read.Check['spikePhases'] = @($phases | Where-Object { $_ -clike 'spike*' })
                    $read.Check['spikeStepErrors'] = @($phases | Where-Object { $_ -ceq 'spikeStepError' }).Count
                    $verdicts = [ordered]@{}
                    if ($summary.Count) {
                        foreach ($property in $summary[0].PSObject.Properties) {
                            if ($property.Name -cnotin 'phase', 'errorType', 'runId', 'utc') { $verdicts[$property.Name] = $property.Value }
                        }
                    }
                    $read.Check['w1b'] = $verdicts
                    $case.launches += $read.Check
                    # Callers wrap the call in @(): an empty or one-item result unrolls (StrictMode has no .Count on $null).
                    return @($gate)
                }
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $save = 'IF-R00-' + $runId
                $survey = @(Invoke-SE2W1bLaunch 'survey' (New-SE2LedgerProbe -RunId $runId -SaveName $save -Spike W1bSurvey) `
                    '-startContent:SurvivalNOFTUE' '"phase":"(save(Completed|Failed)|spikeFailed|ledgerFailed)"' 360)
                if ($survey.Count) { $case.failure = 'survey: ' + ($survey -join ', '); return }
                $case['saveCopy'] = Copy-SE2LedgerSave -Source (Get-SE2LedgerSaveDir $save) -Destination (Join-Path $root 'saves/survey')
                $surveyRoot = $root
                $reload = @(Invoke-SE2W1bLaunch 'reload' (New-SE2LedgerProbe -RunId $runId -Spike W1bVerify) ('-start:' + $save) `
                    '"phase":"(spikeDone|spikeFailed|ledgerFailed)"' 240)
                if ($reload.Count) { $case.failure = 'reload: ' + ($reload -join ', '); return }
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['copyRunId'] = $runId
                $copied = 'IF-R00-' + $runId
                $case['copy'] = @(Copy-SE2LedgerSave -Source (Join-Path $surveyRoot 'saves/survey') -Destination (Get-SE2LedgerSaveDir $copied))
                $copy = @(Invoke-SE2W1bLaunch 'copy' (New-SE2LedgerProbe -RunId $runId -Spike W1bVerify) ('-start:' + $copied) `
                    '"phase":"(spikeDone|spikeFailed|ledgerFailed)"' 240)
                if ($copy.Count) { $case.failure = 'copy: ' + ($copy -join ', '); return }
                # W1b-K across save, reload and copy: the survey's final key must be the key the saved port has after loading.
                # A missing key is reported separately (keyFinalMissing) from a changed key (sameAfter* false).
                $case['w1bKeyAcrossSave'] = Get-SE2W1bKeyAcrossSave -Survey $case.launches[0].w1b -Reload $case.launches[1].w1b -Copy $case.launches[2].w1b
                $case['w1bInconclusive'] = @(foreach ($launch in $case.launches) {
                        # String verdicts only: a [bool] true on the left would coerce 'inconclusive' to true and match.
                        foreach ($entry in $launch.w1b.GetEnumerator()) { if ($entry.Value -is [string] -and $entry.Value -ceq 'inconclusive') { $launch.label + ':' + $entry.Key } }
                    })
            }
        }
        if ($LedgerCase -contains 'W2') {
            Invoke-SE2LedgerCase 'W2' {
                param($case)
                # R01 W2 integration window: the hidden Dev build drives the product ExchangeHost over the retail provider. The
                # run's own settings.json turns IFExchangeTrading on (the opt-in the host checks); nothing else is set. Survey:
                # a fresh SurvivalNOFTUE world (the probe's spawns, ore seeds and teleports happen only there), saved under this
                # run's IF-R00 name. Verify: that save, trading through the host only, never saved. A launch fails when the
                # probe did not finish (no spikeDone, no w2Summary, or no survey save), when a key outcome is missing or
                # wrong, or when a fixture lookup was truncated (Get-SE2W2OutcomeFailures); a truncated large-base search
                # is recorded as inconclusive. Each item's verdict is recorded from the w2Summary for R01-SPIKES.md.
                function Set-SE2W2Settings {
                    $dir = Join-Path $appData 'IndustrialFrontier'
                    New-Item -ItemType Directory -Path $dir -Force | Out-Null
                    '{"IFExchangeTrading":true}' | Set-Content -LiteralPath (Join-Path $dir 'settings.json') -Encoding ascii
                }
                # Cap + 200 must stay within the launch timeout limit (600 s).
                function Invoke-SE2W2Launch([string]$Label, $Probe, [string]$Start, [string]$Close, [int]$Cap) {
                    Set-SE2W2Settings
                    $read = Invoke-SE2LedgerLaunch $Label $Probe $Start $Close @{ MinWorldSeconds = 60; CloseCapSeconds = $Cap; LaunchTimeoutSeconds = $Cap + 200 }
                    $gate = @(Get-SE2LedgerLaunchFailures -Check $read.Check -Events $read.Events -RunId $runId | Where-Object { $_ -cne 'loggedWarningsOrErrors' })
                    $phases = @($read.Events | ForEach-Object { [string](Get-SE2EventValue $_ 'phase') })
                    if ($phases -cnotcontains 'spikeDone') { $gate += 'noSpikeDone' }
                    if ($Probe.Contains('SaveName') -and -not $read.Check.saveContainerOnDisk) { $gate += 'noSave' }
                    $summary = @($read.Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'w2Summary' } | Select-Object -Last 1)
                    if (-not $summary.Count) { $gate += 'noW2Summary' }
                    $read.Check['failures'] = @($gate)
                    $read.Check['spikePhases'] = @($phases | Where-Object { $_ -clike 'spike*' })
                    $read.Check['spikeStepErrors'] = @($phases | Where-Object { $_ -ceq 'spikeStepError' }).Count
                    $verdicts = [ordered]@{}
                    if ($summary.Count) {
                        foreach ($property in $summary[0].PSObject.Properties) {
                            # The short verdict fields only; the detail stays in the run's ledger-observations.jsonl.
                            if ($null -eq $property.Value -or $property.Value -is [string] -or $property.Value -is [ValueType]) {
                                if ($property.Name -cnotin 'phase', 'runId', 'utc') { $verdicts[$property.Name] = $property.Value }
                            }
                        }
                    }
                    $read.Check['w2'] = $verdicts
                    # The key outcomes, not just a finished probe: a prerequisite or noConfirmation run fails here.
                    if ($summary.Count) { $gate += @(Get-SE2W2OutcomeFailures -Label $Label -Verdicts $verdicts -Phases $phases) }
                    $read.Check['failures'] = @($gate)
                    $read.Check['w2Inconclusive'] = @(Get-SE2W2Inconclusive -Label $Label -Verdicts $verdicts)
                    $case.launches += $read.Check
                    return @($gate)
                }
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $save = 'IF-R00-' + $runId
                $survey = @(Invoke-SE2W2Launch 'survey' (New-SE2LedgerProbe -RunId $runId -Initialize -SaveName $save -Spike W2Survey) `
                    '-startContent:SurvivalNOFTUE' '"phase":"(save(Completed|Failed)|spikeFailed|ledgerFailed)"' 400)
                if ($survey.Count) { $case.failure = 'survey: ' + ($survey -join ', '); return }
                $verify = @(Invoke-SE2W2Launch 'verify' (New-SE2LedgerProbe -RunId $runId -Spike W2Verify) ('-start:' + $save) `
                    '"phase":"(spikeDone|spikeFailed|ledgerFailed)"' 300)
                if ($verify.Count) { $case.failure = 'verify: ' + ($verify -join ', '); return }
            }
        }
        if ($LedgerCase -contains 'W3') {
            Invoke-SE2LedgerCase 'W3' {
                param($case)
                # R01 W3 acceptance window (docs/integration/R01-SPIKES.md "W3 results"). Every launch has IFExchangeTrading on in
                # the run's own settings.json. Survey: a fresh SurvivalNOFTUE world, the W3 fixtures (switched-off conveyor,
                # docked ships, load lattice and large base), death and respawn, saved under this run's name. Perf, Kill and
                # Reload load that save in place and never save; Kill is force-stopped after its applied trade, and the save
                # manifest must not change. Then NeverEnabled (the Untouched flow) and V2Load (the V1Load first step, with
                # -ImportLedger*) run with trading on. Each W3 case's verdict comes from Get-SE2W3CaseResults; a failed launch
                # gate fails the case but later launches still run where they can.
                function Set-SE2W3Settings {
                    $dir = Join-Path $appData 'IndustrialFrontier'
                    New-Item -ItemType Directory -Path $dir -Force | Out-Null
                    '{"IFExchangeTrading":true}' | Set-Content -LiteralPath (Join-Path $dir 'settings.json') -Encoding ascii
                }
                function Get-SE2W3Verdicts([object[]]$Events) {
                    $summary = @($Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'w3Summary' } | Select-Object -Last 1)
                    if (-not $summary.Count) { return $null }
                    $verdicts = [ordered]@{}
                    foreach ($property in $summary[0].PSObject.Properties) {
                        # The short verdict fields only; the detail stays in the run's ledger-observations-<label>.jsonl.
                        if ($null -eq $property.Value -or $property.Value -is [string] -or $property.Value -is [ValueType]) {
                            if ($property.Name -cnotin 'phase', 'runId', 'utc') { $verdicts[$property.Name] = $property.Value }
                        }
                    }
                    return $verdicts
                }
                function Invoke-SE2W3Launch([string]$Label, $Probe, [string]$Start, [hashtable]$Options, [switch]$Kill) {
                    Set-SE2W3Settings
                    # The survey saves after spikeDone: it closes on the save's outcome, the others on spikeDone.
                    $close = $(if ($Kill) { '' } elseif ($Probe.Contains('SaveName')) { '"phase":"(save(Completed|Failed)|spikeFailed|ledgerFailed)"' }
                        else { '"phase":"(spikeDone|spikeFailed|ledgerFailed)"' })
                    $read = Invoke-SE2LedgerLaunch $Label $Probe $Start $close $Options
                    $phases = @($read.Events | ForEach-Object { [string](Get-SE2EventValue $_ 'phase') })
                    if ($Kill) {
                        $gate = @(Get-SE2W3KillFailures -Check $read.Check -Events $read.Events -RunId $runId)
                    } else {
                        $gate = @(Get-SE2LedgerLaunchFailures -Check $read.Check -Events $read.Events -RunId $runId | Where-Object { $_ -cne 'loggedWarningsOrErrors' })
                        if ($phases -cnotcontains 'spikeDone') { $gate += 'noSpikeDone' }
                        if ($Probe.Contains('SaveName') -and -not $read.Check.saveContainerOnDisk) { $gate += 'noSave' }
                        if (-not $Probe.Contains('SaveName') -and @($phases | Where-Object { $_ -cin 'saveRequested', 'saveCompleted' }).Count) { $gate += 'savedWithoutSaveName' }
                    }
                    $verdicts = Get-SE2W3Verdicts $read.Events
                    if (-not $Kill -and $null -eq $verdicts) { $gate += 'noW3Summary' }
                    $read.Check['failures'] = @($gate)
                    $read.Check['spikePhases'] = @($phases | Where-Object { $_ -clike 'spike*' -or $_ -clike 'w3Timeline' })
                    $read.Check['spikeStepErrors'] = @($phases | Where-Object { $_ -ceq 'spikeStepError' }).Count
                    $read.Check['w3Timeline'] = @($read.Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'w3Timeline' } |
                        ForEach-Object { [string](Get-SE2EventValue $_ 'error') })
                    $read.Check['w3'] = $verdicts
                    $pluginLog = Get-SE2PluginSessionLog $pluginLogs $read.Check.enginePid
                    $read.Check['portReadLogLines'] = @(Get-Content -LiteralPath $pluginLog -ErrorAction SilentlyContinue | Where-Object { $_.Contains('Exchange ports read: ') }).Count
                    $case.launches += $read.Check
                    return [pscustomobject]@{ gate = @($gate); verdicts = $verdicts; events = $read.Events; check = $read.Check }
                }
                $facts = [ordered]@{ killGate = @('not run'); kill = $null; killSaveRewritten = $null; perfWindows = @() }
                $launchFailures = [System.Collections.Generic.List[string]]::new()
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $save = 'IF-R00-' + $runId
                $survey = Invoke-SE2W3Launch 'survey' (New-SE2LedgerProbe -RunId $runId -Initialize -SaveName $save -Spike W3Survey) '-startContent:SurvivalNOFTUE' `
                    @{ MinWorldSeconds = 60; CloseCapSeconds = 400; LaunchTimeoutSeconds = 600 }
                if ($survey.gate.Count) { $launchFailures.Add('survey: ' + ($survey.gate -join ', ')) }
                $perf = $null; $reload = $null
                if ($survey.check.saveContainerOnDisk) {
                    $saveDir = Get-SE2LedgerSaveDir $save
                    $case['surveySave'] = Copy-SE2LedgerSave -Source $saveDir -Destination (Join-Path $root 'saves/survey')
                    $manifest = @(Get-SE2LedgerSaveManifest -SaveDir $saveDir)
                    $perf = Invoke-SE2W3Launch 'perf' (New-SE2LedgerProbe -RunId $runId -Spike W3Perf) ('-start:' + $save) `
                        @{ MinWorldSeconds = 60; CloseCapSeconds = 330; LaunchTimeoutSeconds = 530 }
                    if ($perf.gate.Count) { $launchFailures.Add('perf: ' + ($perf.gate -join ', ')) }
                    $facts.perfWindows = @($perf.events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'w3PerfWindow' })
                    $case['perfSaveChange'] = Compare-SE2LedgerSaveManifest -Before $manifest -After @(Get-SE2LedgerSaveManifest -SaveDir $saveDir)
                    if ($case.perfSaveChange.rewritten) { $launchFailures.Add('perf: saveRewritten') }
                    $manifest = @(Get-SE2LedgerSaveManifest -SaveDir $saveDir)
                    $kill = Invoke-SE2W3Launch 'kill' (New-SE2LedgerProbe -RunId $runId -Spike W3Kill) ('-start:' + $save) `
                        @{ KillAfterObservation = '"phase":"(w3KillReady|spikeDone|spikeFailed|ledgerFailed)"'; LaunchTimeoutSeconds = 400 } -Kill
                    $facts.killGate = @($kill.gate)
                    # No w3KillReady (the kill gate already fails then) leaves $facts.kill null, never an index error.
                    $facts.kill = $kill.events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'w3KillReady' } | Select-Object -First 1
                    $case['killSaveChange'] = Compare-SE2LedgerSaveManifest -Before $manifest -After @(Get-SE2LedgerSaveManifest -SaveDir $saveDir)
                    $facts.killSaveRewritten = [bool]$case.killSaveChange.rewritten
                    $reload = Invoke-SE2W3Launch 'reload' (New-SE2LedgerProbe -RunId $runId -Spike W3Reload) ('-start:' + $save) `
                        @{ MinWorldSeconds = 60; CloseCapSeconds = 300; LaunchTimeoutSeconds = 500 }
                    if ($reload.gate.Count) { $launchFailures.Add('reload: ' + ($reload.gate -join ', ')) }
                }
                $w3 = Get-SE2W3CaseResults -Survey $survey.verdicts -Perf $(if ($perf) { $perf.verdicts }) -Reload $(if ($reload) { $reload.verdicts }) -Facts $facts

                # NeverEnabled: the Untouched flow (fresh EmptyWorld, ledger disabled, late declaration armed, start autosave
                # loaded with NO plugins), with trading on. Trading on must not enable, declare, read or write anything.
                $neverFailures = [System.Collections.Generic.List[string]]::new()
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['neverEnabledRunId'] = $runId
                Set-SE2W3Settings
                $read = Invoke-SE2LedgerLaunch 'never-enabled' (New-SE2LedgerProbe -RunId $runId -Declare OnSavedEntry) '-startContent:EmptyWorld' '' @{
                    CloseAfterEngineLog = '\[Saving\] Finished (autosave|save) .*: Success'; CloseCapSeconds = 120 }
                $fresh = Test-SE2WithheldLaunch -Events $read.Events -RunId $runId -Check $read.Check -Declare OnSavedEntry
                $read.Check['failures'] = $fresh.failures
                $neverLog = Get-SE2PluginSessionLog $pluginLogs $read.Check.enginePid
                # The plugin-load host notice names the reader and the setting and touches no world; it must say trading on
                # (the opt-in really was set). Any other Exchange line, another host notice included, is world activity.
                $neverExchange = Get-SE2NeverEnabledExchangeLines -Lines @(Get-Content -LiteralPath $neverLog -ErrorAction SilentlyContinue)
                $read.Check['exchangeHostNotice'] = $neverExchange.exchangeHostNotice
                $read.Check['exchangeLogLines'] = $neverExchange.exchangeLogLines
                $case.launches += $read.Check
                if ($read.Check.exchangeLogLines -ne 0) { $neverFailures.Add('exchangeActivityLogged') }
                if ($read.Check.exchangeHostNotice -ne 1) { $neverFailures.Add('tradingOnNotConfirmed') }
                $saves = @(Get-ChildItem -LiteralPath (Join-Path $appData 'AppData/SaveGames') -Directory -Force -ErrorAction SilentlyContinue)
                $saveInfo = $null; $plain = $null
                if ($saves.Count -eq 1) {
                    $saveInfo = Get-SE2LedgerSaveInfo $saves[0].FullName
                    $snapshot = Join-Path $root 'saves/fresh'
                    $null = Copy-SE2LedgerSave -Source $saves[0].FullName -Destination $snapshot
                    Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                    $case['neverEnabledPlainRunId'] = $runId
                    $plainSave = 'IF-R00-' + $runId
                    $null = Copy-SE2LedgerSave -Source $snapshot -Destination (Get-SE2LedgerSaveDir $plainSave)
                    $plainRead = Invoke-SE2LedgerLaunch 'no-plugins' $null ('-start:' + $plainSave) '' @{ Observe = $true
                        CloseAfterEngineLog = 'Loading of save .* ended with exception'; CloseCapSeconds = 30; NoLoadCloseSeconds = 150 }
                    $plainRead.Check['gateFailures'] = @(Get-SE2LedgerLaunchFailures -Check $plainRead.Check -Events $plainRead.Events -RunId $runId -NoPlugins)
                    $case.launches += $plainRead.Check
                    $plain = $plainRead.Check
                } else { $neverFailures.Add('saveCount:' + $saves.Count) }
                $verdict = Get-SE2UntouchedVerdict -Fresh $fresh -SaveInfo $saveInfo -Plain $plain
                foreach ($failure in @($verdict.failures)) { $neverFailures.Add($failure) }
                foreach ($failure in @($fresh.failures)) { $neverFailures.Add('fresh:' + $failure) }
                $w3['NeverEnabled'] = [ordered]@{ status = $(if ($neverFailures.Count) { 'failed' } else { 'passed' }); failures = @($neverFailures | Select-Object -Unique)
                    numbers = [ordered]@{ exchangeLogLines = $read.Check.exchangeLogLines; exchangeHostNotice = $read.Check.exchangeHostNotice; pluginFreeLoad = $(if ($plain) { $plain.worldLoadObserved }) } }

                # V2Load: a v2 ledger save written by an older build (-ImportLedger*), loaded and saved with trading on and no
                # command: Valid/Active, the saved bytes equal the loaded bytes.
                if ($ImportLedgerSave) {
                    if ($ImportLedgerSha -cnotmatch '^[0-9A-F]{64}$' -or $ImportLedgerRevision -lt 0 -or $ImportLedgerWorldId -cnotmatch '^[0-9a-f]{32}$') {
                        throw 'W3 V2Load needs -ImportLedgerSave, -ImportLedgerSha, -ImportLedgerRevision and -ImportLedgerWorldId.'
                    }
                    Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                    $case['v2LoadRunId'] = $runId
                    $v2Save = 'IF-R00-' + $runId
                    $null = Copy-SE2LedgerSave -Source $ImportLedgerSave -Destination (Get-SE2LedgerSaveDir $v2Save)
                    Set-SE2W3Settings
                    $v2 = Invoke-SE2LedgerStep 'v2-load' (New-SE2LedgerProbe -RunId $runId -SaveName $v2Save) ('-start:' + $v2Save) @{
                        Status = 'Valid'; Mode = 'Active'; Steps = 0; Save = $true; LoadedSha = $ImportLedgerSha
                        LoadedRevision = $ImportLedgerRevision; WorldId = $ImportLedgerWorldId }
                    $v2Failures = @($v2.check.failures)
                    if ($v2.ok -and $v2.facts.savedSha -cne $v2.facts.loadedSha) { $v2Failures += 'v2BytesChangedWithoutCommand' }
                    $case.launches += $v2.check
                    $w3['V2Load'] = [ordered]@{ status = $(if ($v2Failures.Count) { 'failed' } else { 'passed' }); failures = @($v2Failures)
                        numbers = [ordered]@{ loadedSha = $v2.facts.loadedSha; savedSha = $v2.facts.savedSha; revision = $v2.facts.savedRevision } }
                } else {
                    $w3['V2Load'] = [ordered]@{ status = 'not-run'; failures = @('no -ImportLedgerSave'); numbers = [ordered]@{} }
                }
                $case['w3Cases'] = $w3
                $case['launchFailures'] = @($launchFailures)
                foreach ($name in @($w3.Keys)) { Write-Host ("W3 {0}: {1}{2}" -f $name, $w3[$name].status, $(if (@($w3[$name].failures).Count) { ' - ' + (@($w3[$name].failures) -join ', ') })) }
                $failed = @($w3.Keys | Where-Object { $w3[$_].status -ne 'passed' })
                if ($launchFailures.Count -or $failed.Count) {
                    $case.failure = (@($launchFailures) + @($failed | ForEach-Object { $_ + ':' + $w3[$_].status })) -join '; '
                }
            }
        }
        if ($LedgerCase -contains 'W4') {
            Invoke-SE2LedgerCase 'W4' {
                param($case)
                # R01 W4 two-station loop (docs/releases/R01-WRAPUP.md item A1; docs/integration/R01-SPIKES.md "W4 results").
                # Both launches have IFExchangeTrading on in the run's own settings.json. Survey: a fresh SurvivalNOFTUE world,
                # the quarry port on the ground and the foundry port 2.3 km away beside a static pad, both bound by the real
                # host bind, buy at the quarry, the Dev haul stand-in, sell at the foundry, the refusals, the round trip, the
                # full receipt ring, saved under this run's name. Copy: a COPY of that save under a new run name, loaded,
                # read and traded once, never saved. Each W4 case's verdict comes from Get-SE2W4CaseResults.
                function Set-SE2W4Settings {
                    $dir = Join-Path $appData 'IndustrialFrontier'
                    New-Item -ItemType Directory -Path $dir -Force | Out-Null
                    '{"IFExchangeTrading":true}' | Set-Content -LiteralPath (Join-Path $dir 'settings.json') -Encoding ascii
                }
                function Invoke-SE2W4Launch([string]$Label, $Probe, [string]$Start, [hashtable]$Options) {
                    Set-SE2W4Settings
                    # The survey saves after spikeDone: it closes on the save's outcome, the copy on spikeDone.
                    $close = $(if ($Probe.Contains('SaveName')) { '"phase":"(save(Completed|Failed)|spikeFailed|ledgerFailed)"' }
                        else { '"phase":"(spikeDone|spikeFailed|ledgerFailed)"' })
                    $read = Invoke-SE2LedgerLaunch $Label $Probe $Start $close $Options
                    $phases = @($read.Events | ForEach-Object { [string](Get-SE2EventValue $_ 'phase') })
                    $gate = @(Get-SE2LedgerLaunchFailures -Check $read.Check -Events $read.Events -RunId $runId | Where-Object { $_ -cne 'loggedWarningsOrErrors' })
                    if ($phases -cnotcontains 'spikeDone') { $gate += 'noSpikeDone' }
                    if ($Probe.Contains('SaveName') -and -not $read.Check.saveContainerOnDisk) { $gate += 'noSave' }
                    if (-not $Probe.Contains('SaveName') -and @($phases | Where-Object { $_ -cin 'saveRequested', 'saveCompleted' }).Count) { $gate += 'savedWithoutSaveName' }
                    $summary = @($read.Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'w4Summary' } | Select-Object -Last 1)
                    $verdicts = $null
                    if ($summary.Count) {
                        $verdicts = [ordered]@{}
                        foreach ($property in $summary[0].PSObject.Properties) {
                            # The short verdict fields only; the detail stays in the run's ledger-observations-<label>.jsonl.
                            if ($null -eq $property.Value -or $property.Value -is [string] -or $property.Value -is [ValueType]) {
                                if ($property.Name -cnotin 'phase', 'runId', 'utc') { $verdicts[$property.Name] = $property.Value }
                            }
                        }
                    } else { $gate += 'noW4Summary' }
                    $read.Check['failures'] = @($gate)
                    $read.Check['spikePhases'] = @($phases | Where-Object { $_ -clike 'spike*' -or $_ -clike 'w4Timeline' })
                    $read.Check['spikeStepErrors'] = @($phases | Where-Object { $_ -ceq 'spikeStepError' }).Count
                    $read.Check['w4Timeline'] = @($read.Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'w4Timeline' } |
                        ForEach-Object { [string](Get-SE2EventValue $_ 'error') })
                    $read.Check['w4'] = $verdicts
                    $case.launches += $read.Check
                    return [pscustomobject]@{ gate = @($gate); verdicts = $verdicts; check = $read.Check }
                }
                $launchFailures = [System.Collections.Generic.List[string]]::new()
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $save = 'IF-R00-' + $runId
                $survey = Invoke-SE2W4Launch 'survey' (New-SE2LedgerProbe -RunId $runId -Initialize -SaveName $save -Spike W4Survey) '-startContent:SurvivalNOFTUE' `
                    @{ MinWorldSeconds = 60; CloseCapSeconds = 540; LaunchTimeoutSeconds = 600 }
                if ($survey.gate.Count) { $launchFailures.Add('survey: ' + ($survey.gate -join ', ')) }
                $copy = $null
                if ($survey.check.saveContainerOnDisk) {
                    $case['surveySave'] = Copy-SE2LedgerSave -Source (Get-SE2LedgerSaveDir $save) -Destination (Join-Path $root 'saves/survey')
                    $surveyRoot = $root
                    Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                    $case['copyRunId'] = $runId
                    $copied = 'IF-R00-' + $runId
                    $case['copy'] = @(Copy-SE2LedgerSave -Source (Join-Path $surveyRoot 'saves/survey') -Destination (Get-SE2LedgerSaveDir $copied))
                    $copy = Invoke-SE2W4Launch 'copy' (New-SE2LedgerProbe -RunId $runId -Spike W4Copy) ('-start:' + $copied) `
                        @{ MinWorldSeconds = 60; CloseCapSeconds = 300; LaunchTimeoutSeconds = 500 }
                    if ($copy.gate.Count) { $launchFailures.Add('copy: ' + ($copy.gate -join ', ')) }
                }
                $w4 = Get-SE2W4CaseResults -Survey $survey.verdicts -Copy $(if ($copy) { $copy.verdicts })
                $case['w4Cases'] = $w4
                $case['launchFailures'] = @($launchFailures)
                foreach ($name in @($w4.Keys)) { Write-Host ("W4 {0}: {1}{2}" -f $name, $w4[$name].status, $(if (@($w4[$name].failures).Count) { ' - ' + (@($w4[$name].failures) -join ', ') })) }
                $failed = @($w4.Keys | Where-Object { $w4[$_].status -ne 'passed' })
                if ($launchFailures.Count -or $failed.Count) {
                    $case.failure = (@($launchFailures) + @($failed | ForEach-Object { $_ + ':' + $w4[$_].status })) -join '; '
                }
            }
        }
        if ($LedgerCase -contains 'PlayerExchange') {
            Invoke-SE2LedgerCase 'PlayerExchange' {
                param($case)
                # v0.2.0 release check: the PLAYER build's retail Exchange reader behind its gates.
                #   1 seed   Dev pair, W2Survey in a fresh disposable SurvivalNOFTUE world (IFExchangeTrading on in the run's
                #            own settings.json): set up, bind, buy and sell through the product host, saved as IF-R00-<run>
                #   2 on     the Player plugin ALONE on a copy, IFExchangeTrading on: "Ledger loaded: Active (Valid)", the
                #            host built over the retail reader with trading on, every bound port read and Isolated after
                #            the settle window, no failure line, save untouched
                #   3 off    the Player plugin ALONE on another copy, settings absent (default off): trading off, no port read
                # Each launch has its own run folder; the Player launches never save.
                function Set-SE2PlayerExchangeSettings([bool]$On) {
                    $dir = Join-Path $appData 'IndustrialFrontier'
                    New-Item -ItemType Directory -Path $dir -Force | Out-Null
                    if ($On) { '{"IFExchangeTrading":true}' | Set-Content -LiteralPath (Join-Path $dir 'settings.json') -Encoding ascii }
                }
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $case['runIds'] = [ordered]@{ seed = $runId }
                $playerDeploy = Join-Path $root 'player-deploy'
                New-Item -ItemType Directory -Path $playerDeploy -Force | Out-Null
                $case['playerFiles'] = @(foreach ($name in @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll')) {
                    Copy-Item -LiteralPath (Join-Path $playerDeployDir $name) -Destination $playerDeploy
                    [ordered]@{ name = $name; sha256 = (Get-FileHash -LiteralPath (Join-Path $playerDeploy $name) -Algorithm SHA256).Hash }
                })
                $case['playerSourceRevision'] = $playerManifest.sourceRevision
                $playerOnly = '-plugins:' + (Join-Path $playerDeploy 'IndustrialFrontier.SE2.Plugin.dll')

                # 1. Seed (the W2 survey launch and its gate).
                $seedSave = 'IF-R00-' + $runId
                Set-SE2PlayerExchangeSettings $true
                $seed = Invoke-SE2LedgerLaunch 'seed' (New-SE2LedgerProbe -RunId $runId -Initialize -SaveName $seedSave -Spike W2Survey) `
                    '-startContent:SurvivalNOFTUE' '"phase":"(save(Completed|Failed)|spikeFailed|ledgerFailed)"' @{ MinWorldSeconds = 60; CloseCapSeconds = 400; LaunchTimeoutSeconds = 600 }
                $gate = @(Get-SE2LedgerLaunchFailures -Check $seed.Check -Events $seed.Events -RunId $runId | Where-Object { $_ -cne 'loggedWarningsOrErrors' })
                $phases = @($seed.Events | ForEach-Object { [string](Get-SE2EventValue $_ 'phase') })
                if ($phases -cnotcontains 'spikeDone') { $gate += 'noSpikeDone' }
                if (-not $seed.Check.saveContainerOnDisk) { $gate += 'noSave' }
                $summary = @($seed.Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'w2Summary' } | Select-Object -Last 1)
                if (-not $summary.Count) { $gate += 'noW2Summary' }
                else {
                    $verdicts = [ordered]@{}
                    foreach ($property in $summary[0].PSObject.Properties) {
                        if ($null -eq $property.Value -or $property.Value -is [string] -or $property.Value -is [ValueType]) {
                            if ($property.Name -cnotin 'phase', 'runId', 'utc') { $verdicts[$property.Name] = $property.Value }
                        }
                    }
                    $seed.Check['w2'] = $verdicts
                    $gate += @(Get-SE2W2OutcomeFailures -Label 'survey' -Verdicts $verdicts -Phases $phases)
                }
                $seed.Check['failures'] = @($gate)
                $case.launches += $seed.Check
                if ($gate.Count) { $case.failure = 'seed: ' + ($gate -join ', '); return }
                $snapshot = Join-Path $root 'saves/player-exchange-seed'
                $null = Copy-SE2LedgerSave -Source (Get-SE2LedgerSaveDir $seedSave) -Destination $snapshot

                # 2 and 3. The Player plugin alone, trading on, then off.
                foreach ($step in @('on', 'off')) {
                    Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                    $case.runIds[$step] = $runId
                    $save = 'IF-R00-' + $runId
                    $before = Copy-SE2LedgerSave -Source $snapshot -Destination (Get-SE2LedgerSaveDir $save)
                    Set-SE2PlayerExchangeSettings ($step -eq 'on')
                    # 90 s in the world: past the reader's 60 s settle window, so a bound port can read Isolated.
                    $read = Invoke-SE2LedgerLaunch ('player-exchange-' + $step) $null ('-start:' + $save) '' @{ Plugins = $playerOnly; MinWorldSeconds = 90 }
                    $read.Check['player'] = Get-SE2PlayerLogFacts (Join-Path $appData 'IndustrialFrontier/logs')
                    $read.Check['saveDiff'] = Compare-SE2LedgerSaveManifest -Before $before -After (Get-SE2LedgerSaveManifest (Get-SE2LedgerSaveDir $save))
                    $verdict = Test-SE2PlayerLateDeclareLaunch -Check $read.Check -Player $read.Check.player -Events $read.Events -RunId $runId -ExpectLoaded 'Active (Valid)'
                    $failures = @($verdict.failures) + @(Get-SE2PlayerExchangeFailures -Player $read.Check.player -TradingOn:($step -eq 'on'))
                    $read.Check['failures'] = $failures
                    $case.launches += $read.Check
                    if ($failures.Count) { $case.failure = "player-exchange-${step}: " + ($failures -join ', '); return }
                }
            }
        }
        foreach ($seedCase in @('VisibleSeed', 'FlightSeed')) {
            if ($LedgerCase -notcontains $seedCase) { continue }
            Invoke-SE2LedgerCase $seedCase {
                param($case)
                # R01 visible real-input check seed (probes/visible-check/README.md). Dev pair, VisibleSeed spike in a fresh
                # disposable SurvivalNOFTUE world: the driver initializes the ledger from the real fixture market (Active, no
                # Exchange), the visible probe places W4's two ports (static Cargo150s 2.3 km apart, both empty) and moves the
                # character beside the quarry port, then the driver saves this run's own save. No settings file (trading off).
                # The launch fails on the usual gate, a missing spikeDone or save, or a visibleSeed record that is not clean:
                # both ports keyed, 2 km or more apart, the character within 10 m of the quarry port, Active, no Exchange.
                # FlightSeed (B1 owner playtest) is the same launch with the FlightSeed spike: it also needs a clean
                # flightSeed record (the ship with every planned block, thrust on six axes, cockpit, battery and gyroscope;
                # its cargo empty and on one conveyor network with its unconnected connector; owned by the local identity,
                # 30-60 m from the quarry port and settled; both dock pads; no scan truncation).
                $flight = $seedCase -ceq 'FlightSeed'
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $save = 'IF-R00-' + $runId
                $read = Invoke-SE2LedgerLaunch 'seed' (New-SE2LedgerProbe -RunId $runId -Initialize -SaveName $save -Spike $seedCase) `
                    '-startContent:SurvivalNOFTUE' '"phase":"(save(Completed|Failed)|spikeFailed|ledgerFailed)"' @{ MinWorldSeconds = 30; CloseCapSeconds = 300; LaunchTimeoutSeconds = 500 }
                $gate = @(Get-SE2LedgerLaunchFailures -Check $read.Check -Events $read.Events -RunId $runId | Where-Object { $_ -cne 'loggedWarningsOrErrors' })
                $phases = @($read.Events | ForEach-Object { [string](Get-SE2EventValue $_ 'phase') })
                if ($phases -cnotcontains 'spikeDone') { $gate += 'noSpikeDone' }
                if (-not $read.Check.saveContainerOnDisk) { $gate += 'noSave' }
                $record = @($read.Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'visibleSeed' } | Select-Object -Last 1)
                if (-not $record.Count) { $gate += 'noVisibleSeedRecord' }
                else {
                    $r = $record[0]
                    $read.Check['visibleSeed'] = [ordered]@{ quarryKey = $r.quarryKey; foundryKey = $r.foundryKey; separationMeters = $r.separationMeters
                        characterToQuarryMeters = $r.characterToQuarryMeters; ledgerMode = $r.ledgerMode; exchange = $r.exchange
                        scanTruncated = $r.scanTruncated; errorType = $r.errorType }
                    if (-not $r.quarryKey -or -not $r.foundryKey) { $gate += 'portMissing' }
                    if ($null -eq $r.separationMeters -or [double]$r.separationMeters -lt 2000) { $gate += 'portsTooClose' }
                    if ($null -eq $r.characterToQuarryMeters -or [double]$r.characterToQuarryMeters -gt 10) { $gate += 'characterNotAtQuarry' }
                    if ([string]$r.ledgerMode -cne 'Active') { $gate += 'ledgerNotActive' }
                    if ($r.exchange -ne $false) { $gate += 'exchangeAlreadySetUp' }
                    if ($r.scanTruncated -ne $false) { $gate += 'fixtureScanTruncated' }
                    if ($r.errorType) { $gate += 'seed' + $r.errorType }
                }
                if ($flight) {
                    $ship = @($read.Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'flightSeed' } | Select-Object -Last 1)
                    if (-not $ship.Count) { $gate += 'noFlightSeedRecord' }
                    else {
                        $f = $ship[0]
                        $read.Check['flightSeed'] = [ordered]@{ shipFound = $f.shipFound; shipBlocks = $f.shipBlocks; shipBlocksPlanned = $f.shipBlocksPlanned
                            shipCounts = $f.shipCounts; thrustDirections = $f.thrustDirections; powerable = $f.powerable; powerSupplied = $f.powerSupplied
                            cargoFound = $f.cargoFound; cargoStacks = $f.cargoStacks; connectorFound = $f.connectorFound; connectorConnected = $f.connectorConnected
                            cargoReachesConnector = $f.cargoReachesConnector; shipOwnedByLocal = $f.shipOwnedByLocal; shipToQuarryMeters = $f.shipToQuarryMeters
                            shipDriftMeters = $f.shipDriftMeters; quarryPadFound = $f.quarryPadFound; quarryPadConnected = $f.quarryPadConnected
                            foundryPadFound = $f.foundryPadFound; foundryPadConnected = $f.foundryPadConnected; scanTruncated = $f.scanTruncated; errorType = $f.errorType }
                        if ($f.shipFound -ne $true) { $gate += 'shipMissing' }
                        if ($null -eq $f.shipBlocks -or [int]$f.shipBlocks -lt 1 -or [int]$f.shipBlocks -ne [int]$f.shipBlocksPlanned) { $gate += 'shipBlocksMissing' }
                        if (@($f.thrustDirections).Count -ne 6) { $gate += 'shipThrustAxesMissing' }
                        if ($f.cargoFound -ne $true -or $f.connectorFound -ne $true) { $gate += 'shipCargoOrConnectorMissing' }
                        if ($null -eq $f.cargoStacks -or [int]$f.cargoStacks -ne 0) { $gate += 'shipCargoNotEmpty' }
                        if ($f.cargoReachesConnector -ne $true) { $gate += 'shipCargoNotOnConnectorNetwork' }
                        if ($f.connectorConnected -ne $false) { $gate += 'shipConnectorConnected' }
                        if ($f.shipOwnedByLocal -ne $true) { $gate += 'shipNotPlayerOwned' }
                        if ($null -eq $f.shipToQuarryMeters -or [double]$f.shipToQuarryMeters -lt 30 -or [double]$f.shipToQuarryMeters -gt 60) { $gate += 'shipDistance' }
                        if ($f.quarryPadFound -ne $true -or $f.foundryPadFound -ne $true -or $f.quarryPadConnected -ne $false -or $f.foundryPadConnected -ne $false) { $gate += 'dockPads' }
                        if ($f.scanTruncated -ne $false) { $gate += 'flightScanTruncated' }
                        if ($f.errorType) { $gate += 'flight' + $f.errorType }
                    }
                }
                $read.Check['failures'] = @($gate)
                $case.launches += $read.Check
                if ($gate.Count) { $case.failure = 'seed: ' + ($gate -join ', '); return }
                $seedDir = [IO.Path]::GetFullPath((Join-Path $root $(if ($flight) { 'saves/flight-seed' } else { 'saves/visible-seed' })))
                $case['seedSave'] = Copy-SE2LedgerSave -Source (Get-SE2LedgerSaveDir $save) -Destination $seedDir
                $case['seedSaveName'] = $save
                # The exact folder the visible check or the owner playtest loads (their -SeedSave).
                $case['seedSaveDir'] = $seedDir
                Write-Host "Ledger case ${seedCase}: seed save $seedDir"
            }
        }
        if ($LedgerCase -contains 'Scenario') {
            Invoke-SE2LedgerCase 'Scenario' {
                param($case)
                # The generic scenario case (probes/scenarios/README.md). 1. Build: the Dev pair with the Scenario spike in a fresh
                # disposable world (-startContent:<world>), the ledger initialized from the real fixture market when the scenario
                # declares it Active, the run's own settings.json with IFExchangeTrading on when it declares trading; the probe
                # builds scenario-plan.json, records it and the driver saves this run's own save. 2. Check: a COPY of that save
                # under a new run name, loaded with the ScenarioCheck spike (same plan, same settings), recorded, never saved.
                # The verdict is Get-SE2ScenarioGates over the check's scenarioVerify record plus the build's phase facts.
                $case['scenario'] = $scenario.name
                $case['scenarioFile'] = [IO.Path]::GetFileName($ScenarioFile)
                $case['runIds'] = [ordered]@{}
                $gateLaunch = {
                    param($read, [bool]$saves)
                    $gate = @(Get-SE2LedgerLaunchFailures -Check $read.Check -Events $read.Events -RunId $runId | Where-Object { $_ -cne 'loggedWarningsOrErrors' })
                    $phases = @($read.Events | ForEach-Object { [string](Get-SE2EventValue $_ 'phase') })
                    if ($phases -cnotcontains 'spikeDone') { $gate += 'noSpikeDone' }
                    if ($saves -and -not $read.Check.saveContainerOnDisk) { $gate += 'noSave' }
                    if (-not $saves -and @($phases | Where-Object { $_ -cin 'saveRequested', 'saveCompleted' }).Count) { $gate += 'savedWithoutSaveName' }
                    $start = @($read.Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'scenarioStart' } | Select-Object -Last 1)
                    if ($start.Count -and $start[0].errorType) { $gate += ('plan' + $start[0].errorType + ':' + $start[0].planProblem) }
                    return @($gate)
                }
                # 1. Build.
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $case.runIds['build'] = $runId
                $save = 'IF-R00-' + $runId
                $null = Write-SE2ScenarioPlan $scenario $root
                $null = Write-SE2ScenarioSettings $scenario $appData
                $probe = $(if ($scenario.ledger.active) { New-SE2LedgerProbe -RunId $runId -Initialize -SaveName $save -Spike 'Scenario' }
                    else { New-SE2LedgerProbe -RunId $runId -SaveName $save -Spike 'Scenario' })
                $read = Invoke-SE2LedgerLaunch 'scenario-build' $probe ('-startContent:' + $scenario.world) '"phase":"(save(Completed|Failed)|spikeFailed|ledgerFailed)"' `
                    @{ MinWorldSeconds = 30; CloseCapSeconds = 540; LaunchTimeoutSeconds = 500 }
                $gate = @(& $gateLaunch $read $true)
                $buildFacts = Get-SE2ScenarioBuildFacts $scenario $read.Events
                $read.Check['scenarioBuild'] = $buildFacts
                $read.Check['failures'] = $gate
                $case.launches += $read.Check
                if ($gate.Count) { $case.failure = 'build: ' + ($gate -join ', '); return }
                $buildSave = Get-SE2LedgerSaveDir $save
                # 2. Check, on a copy.
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runIds['check'] = $runId
                $checkSave = 'IF-R00-' + $runId
                $null = Copy-SE2LedgerSave -Source $buildSave -Destination (Get-SE2LedgerSaveDir $checkSave)
                $null = Write-SE2ScenarioPlan $scenario $root
                $null = Write-SE2ScenarioSettings $scenario $appData
                $read = Invoke-SE2LedgerLaunch 'scenario-check' (New-SE2LedgerProbe -RunId $runId -Spike 'ScenarioCheck') ('-start:' + $checkSave) `
                    '"phase":"(spikeDone|spikeFailed|ledgerFailed)"' @{ MinWorldSeconds = 30; CloseCapSeconds = 540; LaunchTimeoutSeconds = 500 }
                $gate = @(& $gateLaunch $read $false)
                $verify = @($read.Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'scenarioVerify' } | Select-Object -Last 1)
                $gates = @(Get-SE2ScenarioGates $scenario $(if ($verify.Count) { $verify[0] } else { $null }) $buildFacts)
                $failedGates = @($gates | Where-Object { -not $_.pass } | ForEach-Object { $_.id })
                $read.Check['failures'] = @($gate) + $failedGates
                $case.launches += $read.Check
                # The seed and its report are kept even when a gate fails, so the failure can be read; the case still fails.
                $seedDir = [IO.Path]::GetFullPath((Join-Path $root ('saves/' + $scenario.name + '-seed')))
                $case['seedSave'] = Copy-SE2LedgerSave -Source $buildSave -Destination $seedDir
                $case['seedSaveName'] = $save
                $case['seedSaveDir'] = $seedDir
                $report = New-SE2ScenarioReport $scenario $ScenarioFile $gates $(if ($verify.Count) { $verify[0] } else { $null }) $case.runIds $seedDir
                $case['scenarioReport'] = Write-SE2ScenarioReport $report (Join-Path (Split-Path -Parent $seedDir) (Get-SE2ScenarioReportName $scenario.name))
                $case['gates'] = $gates
                Write-Host "Ledger case Scenario ($($scenario.name)): seed save $seedDir"
                Write-Host "Ledger case Scenario ($($scenario.name)): report $($case.scenarioReport)"
                if ($gate.Count -or $failedGates.Count) { $case.failure = 'check: ' + (@($gate) + $failedGates -join ', ') }
            }
        }
        if ($LedgerCase -contains 'EconomyTick') {
            Invoke-SE2LedgerCase 'EconomyTick' {
                param($case)
                # R01 N2a: the product economy tick in game. Fresh: a disposable EmptyWorld whose Missing payload is replaced
                # by the Exchange plant (Tick 0, default 60 s clock); the Dev probe samples FrameTime, Tick and revision every
                # 2 s for 200 s of FrameTime, then saves this run's own save. Reload: that save, sampled for 140 s, unsaved.
                # Read-only probe: no ledger command, no inventory. Both launches must pass the full launch gate.
                function Invoke-SE2EconomyLaunch([string]$Label, $Probe, [string]$Start, [string]$Close, [int]$Cap) {
                    $read = Invoke-SE2LedgerLaunch $Label $Probe $Start $Close @{ CloseCapSeconds = $Cap; LaunchTimeoutSeconds = [Math]::Min(600, $Cap + 200) }
                    $gate = @(Get-SE2LedgerLaunchFailures -Check $read.Check -Events $read.Events -RunId $runId)
                    $phases = @($read.Events | ForEach-Object { [string](Get-SE2EventValue $_ 'phase') })
                    if ($phases -cnotcontains 'economyDone') { $gate += 'noEconomyDone' }
                    if ($Probe.Contains('SaveName') -and -not $read.Check.saveContainerOnDisk) { $gate += 'noSave' }
                    $read.Check['failures'] = @($gate)
                    $read.Check['economySamples'] = @($phases | Where-Object { $_ -ceq 'economySample' }).Count
                    $case.launches += $read.Check
                    return @{ Gate = @($gate); Events = @($read.Events) }
                }
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $save = 'IF-R00-' + $runId
                $fresh = Invoke-SE2EconomyLaunch 'fresh' (New-SE2LedgerProbe -RunId $runId -SaveName $save -Plant 'Exchange' -Economy Fresh) `
                    '-startContent:EmptyWorld' '"phase":"(save(Completed|Failed)|economyFailed|ledgerFailed)"' 420
                if (@($fresh.Gate).Count) { $case.failure = 'fresh: ' + (@($fresh.Gate) -join ', '); return }
                $case['saveCopy'] = Copy-SE2LedgerSave -Source (Get-SE2LedgerSaveDir $save) -Destination (Join-Path $root 'saves/fresh')
                $reload = Invoke-SE2EconomyLaunch 'reload' (New-SE2LedgerProbe -RunId $runId -Economy Reload) ('-start:' + $save) `
                    '"phase":"(economyDone|economyFailed|ledgerFailed)"' 360
                if (@($reload.Gate).Count) { $case.failure = 'reload: ' + (@($reload.Gate) -join ', '); return }
                $verdict = Get-SE2EconomyTickVerdict -Fresh $fresh.Events -Reload $reload.Events
                $case['economy'] = $verdict.facts
                $case['economyFailures'] = @($verdict.failures)
                if (-not $verdict.ok) { $case.failure = 'economy: ' + (@($verdict.failures) -join ', ') }
            }
        }
        if ($LedgerCase -contains 'Rollback') {
            Invoke-SE2LedgerCase 'Rollback' {
                param($case)
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['runIds'] = [ordered]@{ original = $runId; restored = $null }
                $save = 'IF-R00-' + $runId
                $r1 = Invoke-SE2LedgerStep 'r1' (New-SE2LedgerProbe -RunId $runId -Steps 8 -Initialize -SaveName $save) '-startContent:EmptyWorld' @{
                    Status = 'Missing'; Mode = 'Uninitialized'; Initialize = $true; Steps = 8; Save = $true; Message = 'saved without the mod' }
                $case.launches += $r1.check
                if (-not $r1.ok) { $case.failure = 'R1: ' + ($r1.check.failures -join ', '); return }
                $r1Copy = Join-Path $root 'saves/r1'
                $r2 = Invoke-SE2LedgerStep 'r2' (New-SE2LedgerProbe -RunId $runId -Steps 8 -SaveName $save) ('-start:' + $save) @{
                    Status = 'Valid'; Mode = 'Active'; Steps = 8; Save = $true; LoadedSha = $r1.facts.savedSha
                    LoadedRevision = $r1.facts.savedRevision; WorldId = $r1.facts.worldId }
                $case.launches += $r2.check
                if (-not $r2.ok) { $case.failure = 'R2: ' + ($r2.check.failures -join ', '); return }

                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runIds.restored = $runId
                $save = 'IF-R00-' + $runId
                $case['restoredCopy'] = @(Copy-SE2LedgerSave -Source $r1Copy -Destination (Get-SE2LedgerSaveDir $save))
                $copyDiff = Compare-SE2LedgerSaveManifest -Before $r1.check.saveCopy -After $case.restoredCopy
                if ($copyDiff.changed.Count -or $copyDiff.added.Count -or $copyDiff.removed.Count) {
                    $case.failure = 'The restored directory differs from the preserved R1 snapshot.'; return
                }
                $fork = Invoke-SE2LedgerStep 'rollback-save' (New-SE2LedgerProbe -RunId $runId -Steps 3 -SaveName $save) ('-start:' + $save) @{
                    Status = 'Valid'; Mode = 'Active'; Steps = 3; Save = $true; LoadedSha = $r1.facts.savedSha
                    LoadedRevision = $r1.facts.savedRevision; WorldId = $r1.facts.worldId }
                $case.launches += $fork.check
                if (-not $fork.ok) { $case.failure = 'Rollback: ' + ($fork.check.failures -join ', '); return }
                $reload = Invoke-SE2LedgerStep 'rollback-reload' (New-SE2LedgerProbe -RunId $runId) ('-start:' + $save) @{
                    Status = 'Valid'; Mode = 'Active'; Steps = 0; Save = $false; LoadedSha = $fork.facts.savedSha
                    LoadedRevision = $fork.facts.savedRevision; WorldId = $r1.facts.worldId }
                $case.launches += $reload.check
                if (-not $reload.ok) { $case.failure = 'Rollback reload: ' + ($reload.check.failures -join ', '); return }
                $failures = @(Get-SE2LedgerRollbackFailures -R1 $r1.facts -R2 $r2.facts -Fork $fork.facts -Reload $reload.facts)
                if ($failures.Count) { $case.failure = 'Rollback evidence: ' + ($failures -join ', ') }
            }
        }
        if ($LedgerCase -contains 'DebugPanel') {
            Invoke-SE2LedgerCase 'DebugPanel' {
                param($case)
                $case['exerciseRequested'] = [bool]$LedgerDebug
                $panels = @('Absent')
                if ($LedgerDebug) { $panels += 'Exercise' }
                foreach ($panel in $panels) {
                    Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                    $probe = New-SE2LedgerProbe -RunId $runId -Panel $panel
                    $read = Invoke-SE2LedgerLaunch ('panel-' + $panel.ToLowerInvariant()) $probe '-startContent:EmptyWorld' '"phase":"panel(Done|Failed)"' @{
                        EnableLedgerDebug = ($panel -ceq 'Exercise') }
                    $verdict = Test-SE2LedgerPanel -Events $read.Events -RunId $runId -Check $read.Check -Panel $panel
                    $read.Check['panel'] = $verdict
                    $case.launches += $read.Check
                    if ($verdict.status -ne 'passed') {
                        $case.status = $verdict.status
                        $case.failure = "$panel probe: " + ($verdict.failures -join ', ')
                        return
                    }
                }
            }
        }
        if ($LedgerCase -contains 'UiProbe') {
            # EDGE-017 (i): the real Debug Menu UI, driven in-process through public engine/Avalonia API.
            # Always opt-in (IF_R00_LEDGER_DEBUG=1); BLOCKED when the retail developer-mode gate keeps
            # the menu closed. Frames are the game's own render output, never a desktop capture.
            Invoke-SE2LedgerCase 'UiProbe' {
                param($case)
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $probe = New-SE2LedgerProbe -RunId $runId -Ui Probe
                $read = Invoke-SE2LedgerLaunch 'ui-probe' $probe '-startContent:EmptyWorld' '"phase":"ui(Done|Failed)"' @{
                    EnableLedgerDebug = $true; CloseCapSeconds = 180 }
                $verdict = Test-SE2LedgerUiProbe -Events $read.Events -RunId $runId -Check $read.Check
                $read.Check['ui'] = $verdict
                $case.launches += $read.Check
                $case['frames'] = $verdict.frames
                if ($verdict.status -ne 'passed') {
                    $case.status = $verdict.status
                    $case.failure = 'UI probe: ' + ($verdict.failures -join ', ')
                }
            }
        }
        if ($LedgerCase -contains 'LedgerPanel') {
            Invoke-SE2LedgerCase 'LedgerPanel' {
                param($case)
                # R00.5 phase 4: the panel is always registered in a loaded world (no IF_R00_LEDGER_PANEL), so the
                # R00 PanelAbsent negative launch no longer describes the product; only the positive probe runs.
                foreach ($uiProbe in @('Panel')) {
                    Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                    $enabled = $uiProbe -ceq 'Panel'
                    $probeArgs = @{ RunId = $runId; Ui = $uiProbe }
                    if ($enabled) { $probeArgs['SaveName'] = 'IF-R00-' + $runId }
                    $probe = New-SE2LedgerProbe @probeArgs
                    $read = Invoke-SE2LedgerLaunch ($uiProbe.ToLowerInvariant()) $probe '-startContent:EmptyWorld' '"phase":"ui(Done|Failed)"' @{
                        EnableLedgerDebug = $true; EnableLedgerPanel = $enabled; CloseCapSeconds = 245; LaunchTimeoutSeconds = 270 }
                    $verdict = Test-SE2LedgerModPanel -Events $read.Events -RunId $runId -Check $read.Check -Enabled:$enabled
                    $read.Check['ui'] = $verdict
                    $case.launches += $read.Check
                    if ($verdict.status -ne 'passed') {
                        $case.failure = "$uiProbe probe: " + ($verdict.failures -join ', ')
                        return
                    }
                }
            }
        }
        if ($LedgerCase -contains 'PanelVisual') {
            # Visual evidence for the owner's panel checks (button text, tab scrolling): read-only, no command, no save.
            Invoke-SE2LedgerCase 'PanelVisual' {
                param($case)
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $probe = New-SE2LedgerProbe -RunId $runId -Ui Visual -FrameHistory
                $read = Invoke-SE2LedgerLaunch 'panel-visual' $probe '-startContent:EmptyWorld' '"phase":"visual(Done|Failed)"' @{
                    EnableLedgerDebug = $true; EnableLedgerPanel = $true; CloseCapSeconds = 245; LaunchTimeoutSeconds = 300 }
                $verdict = Test-SE2LedgerVisual -Events $read.Events -RunId $runId -Check $read.Check
                $read.Check['visual'] = $verdict
                $case.launches += $read.Check
                $stills = Join-Path $root 'evidence/stills/panel-visual'
                foreach ($still in @($read.Check.uiFiles)) {
                    $source = Join-Path $appData $still.path
                    Assert-SE2NoReparseAncestor $source
                    New-Item -ItemType Directory -Path $stills -Force | Out-Null
                    Copy-Item -LiteralPath $source -Destination (Join-Path $stills ([IO.Path]::GetFileName($source))) -ErrorAction Stop
                }
                $case['evidence'] = [ordered]@{ gifs = @($read.Check.frameHistory.gifs | ForEach-Object { $_.evidence }); stills = $stills }
                $case['findings'] = $verdict.findings
                foreach ($finding in @($verdict.findings)) { Write-Host "PanelVisual finding: $finding" }
                if ($verdict.status -ne 'passed') { $case.failure = 'visual probe: ' + ($verdict.failures -join ', ') }
            }
        }
        if ($LedgerCase -contains 'PanelInput') {
            # Input routing of the open panel (owner check: the wheel changed the toolbar): read-only, no command, no save.
            Invoke-SE2LedgerCase 'PanelInput' {
                param($case)
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $probe = New-SE2LedgerProbe -RunId $runId -Ui Input
                $read = Invoke-SE2LedgerLaunch 'panel-input' $probe '-startContent:EmptyWorld' '"phase":"input(Done|Failed)"' @{
                    EnableLedgerDebug = $true; EnableLedgerPanel = $true; CloseCapSeconds = 180; LaunchTimeoutSeconds = 300 }
                $verdict = Test-SE2LedgerPanelInput -Events $read.Events -RunId $runId -Check $read.Check
                $read.Check['input'] = $verdict
                $case.launches += $read.Check
                $case['toolbar'] = $verdict.toolbar
                if ($verdict.status -ne 'passed') { $case.failure = 'input probe: ' + ($verdict.failures -join ', ') }
            }
        }
        if ($LedgerCase -contains 'Performance') {
            Invoke-SE2LedgerCase 'Performance' {
                param($case)
                for ($pass = 1; $pass -le 3; $pass++) {
                    $conditions = if ($pass % 2 -eq 1) { @('off', 'enabled') } else { @('enabled', 'off') }
                    foreach ($condition in $conditions) {
                        Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                        $enabled = $condition -ceq 'enabled'
                        $probe = if ($enabled) { New-SE2LedgerProbe -RunId $runId -Perf } else { $null }
                        $close = if ($enabled) { '"phase":"perf(Done|Failed)"' } else { '' }
                        $read = Invoke-SE2LedgerLaunch ('perf-{0}-{1}' -f $pass, $condition) $probe '-startContent:EmptyWorld' $close @{
                            MeasurePerformance = $true; EnableLedgerPanel = $enabled; CloseCapSeconds = 110; LaunchTimeoutSeconds = 160 }
                        $read.Check['performancePass'] = $pass
                        $read.Check['performanceCondition'] = $condition
                        if (-not $enabled) {
                            $read.Check['modAbsentSave'] = (Get-SE2ModAbsentSave -SaveGames (Join-Path $appData 'AppData/SaveGames')).ok
                        }
                        $result = Test-SE2LedgerPerformance -Events $read.Events -RunId $runId -Check $read.Check -Enabled:$enabled
                        $read.Check['performance'] = $result
                        $case.launches += $read.Check
                        if ($result.failures.Count) {
                            $case.failure = "Performance run $pass $condition failed: " + ($result.failures -join ', ')
                            return
                        }
                    }
                }
            }
        }
        foreach ($plant in @('FutureVersion', 'Oversize')) {
            if ($LedgerCase -notcontains $plant) { continue }
            Invoke-SE2LedgerCase $plant {
                param($case)
                # (c)/(d) Plant through the driver (no binary edit), save, reload+save, reload: always these bytes.
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $save = 'IF-R00-' + $runId
                $mode = $(if ($plant -eq 'Oversize') { 'Quarantined' } else { 'Rejected' })
                # R00.5 phase 6 (finding 7): a FutureVersion ledger now carries the "update the mod" message.
                $message = $(if ($plant -eq 'Oversize') { 'quarantine' } else { 'Please update the mod' })
                $first = Invoke-SE2LedgerStep 'plant' (New-SE2LedgerProbe -RunId $runId -SaveName $save -Plant $plant) '-startContent:EmptyWorld' @{
                    Status = $plant; Mode = $mode; Steps = 0; Save = $true; Planted = $true; Message = $message }
                $case.launches += $first.check
                if (-not $first.ok) { $case.failure = 'plant acceptance: ' + ($first.check.failures -join ', '); return }
                $second = Invoke-SE2LedgerStep 'reload-save' (New-SE2LedgerProbe -RunId $runId -Steps 2 -SaveName $save) ('-start:' + $save) @{
                    Status = $plant; Mode = $mode; Steps = 2; Save = $true; LoadedSha = $first.facts.plantedSha; Message = $message }
                $case.launches += $second.check
                if (-not $second.ok) { $case.failure = 'reload-save acceptance: ' + ($second.check.failures -join ', '); return }
                $third = Invoke-SE2LedgerStep 'reload' (New-SE2LedgerProbe -RunId $runId) ('-start:' + $save) @{
                    Status = $plant; Mode = $mode; Steps = 0; Save = $false; LoadedSha = $first.facts.plantedSha; Message = $message }
                $case.launches += $third.check
                if (-not $third.ok) { $case.failure = 'reload acceptance: ' + ($third.check.failures -join ', ') }
            }
        }
        if ($LedgerCase -contains 'ModAbsent') {
            Invoke-SE2LedgerCase 'ModAbsent' {
                param($case)
                # (e) No plugins at all: the engine's EmptyWorld start autosave is the mod-absent save.
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $save = 'IF-R00-' + $runId
                $plain = Invoke-SE2LedgerLaunch 'no-plugins' $null '-startContent:EmptyWorld' ''
                $plainFailures = @(Get-SE2LedgerLaunchFailures -Check $plain.Check -Events $plain.Events -RunId $runId -NoPlugins)
                $absent = Get-SE2ModAbsentSave -SaveGames (Join-Path $appData 'AppData/SaveGames')
                $plain.Check['failures'] = $plainFailures
                $plain.Check['modAbsentSave'] = [ordered]@{ ok = $absent.ok; reason = $absent.reason; bundles = $absent.bundles; saveKind = $absent.saveKind }
                $case.launches += $plain.Check
                if ($plainFailures.Count -or -not $absent.ok) {
                    $case.failure = 'no-plugin save: ' + (@($plainFailures) + @($absent.reason) -join ', ')
                    return
                }
                $case['copy'] = Copy-SE2LedgerSave -Source $absent.path -Destination (Get-SE2LedgerSaveDir $save)
                $step = Invoke-SE2LedgerStep 'load-with-plugin' (New-SE2LedgerProbe -RunId $runId -Steps 1) ('-start:' + $save) @{
                    Status = 'Missing'; Mode = 'Uninitialized'; Steps = 1; Save = $false; Message = 'saved without the mod' }
                $case.launches += $step.check
                if (-not $step.ok) { $case.failure = 'load-with-plugin acceptance: ' + ($step.check.failures -join ', ') }
            }
        }
        if ($LedgerCase -contains 'UninstalledLoad') {
            Invoke-SE2LedgerCase 'UninstalledLoad' {
                param($case)
                # (f) EDGE-015: a save the mod HAS touched (metadata lists the project bundle, session components
                # hold the ledger) loaded with the mod UNINSTALLED. 1: seed it with the plugins. 2: load a copy in
                # a fresh run folder with NO plugins and only observe - load, refusal, prompt, crash, warnings and
                # the exit path. Nothing can request a save without the plugin, so wait for the engine's own
                # periodic autosave (SaveSessionComponentDefinition AutosaveTime, 5 min). 3: reload whatever that
                # left with the plugins, then reload the untouched original in place.
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $seedRun = $runId
                $case.runId = $seedRun
                $case['runIds'] = [ordered]@{ seed = $seedRun; uninstalled = $null; reload = $null }
                $seedSave = 'IF-R00-' + $seedRun
                $seed = Invoke-SE2LedgerStep 'seed' (New-SE2LedgerProbe -RunId $seedRun -Steps 8 -Initialize -SaveName $seedSave) '-startContent:EmptyWorld' @{
                    Status = 'Missing'; Mode = 'Uninitialized'; Initialize = $true; Steps = 8; Save = $true; Message = 'saved without the mod' }
                $case.launches += $seed.check
                if (-not $seed.ok) { $case.failure = 'seed acceptance: ' + ($seed.check.failures -join ', '); return }
                $seedCopy = Join-Path $root 'saves/seed'
                $seedInfo = Get-SE2LedgerSaveInfo $seedCopy
                $case['seed'] = [ordered]@{ sha = $seed.facts.savedSha; bytes = $seed.facts.savedBytes; revision = $seed.facts.savedRevision
                    worldId = $seed.facts.worldId; save = $seedInfo }
                if (-not $seedInfo.projectBundle) { $case.failure = 'the seed save metadata does not list the project bundle'; return }

                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runIds.uninstalled = $runId
                $save = 'IF-R00-' + $runId
                $before = Copy-SE2LedgerSave -Source $seedCopy -Destination (Get-SE2LedgerSaveDir $save)
                $plain = Invoke-SE2LedgerLaunch 'uninstalled' $null ('-start:' + $save) '' @{ Observe = $true
                    CloseAfterEngineLog = '\[Saving\] Finished (autosave|save) .*: Success|Loading of save .* ended with exception'; CloseCapSeconds = 420
                    LaunchTimeoutSeconds = 560; NoLoadCloseSeconds = 150 }
                $result = Select-SE2UninstalledResultSave -SaveGames (Join-Path $appData 'AppData/SaveGames') -LoadedName $save -Before $before
                $case['resultSave'] = [ordered]@{ kind = $result.kind; name = $(if ($result.path) { Split-Path -Leaf $result.path }); save = $null
                    loadedPresent = $result.loadedPresent; loadedDiff = $result.loadedDiff; otherSaves = $result.otherSaves }
                $case.launches += $plain.Check
                $reload = $null
                if ($result.path) {
                    $snapshot = Join-Path $root 'saves/uninstalled'
                    $null = Copy-SE2LedgerSave -Source $result.path -Destination $snapshot
                    $case.resultSave.save = Get-SE2LedgerSaveInfo $snapshot
                    Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                    $case.runIds.reload = $runId
                    $reloadSave = 'IF-R00-' + $runId
                    $null = Copy-SE2LedgerSave -Source $snapshot -Destination (Get-SE2LedgerSaveDir $reloadSave)
                    $reload = Invoke-SE2LedgerStep 'reload-with-plugin' (New-SE2LedgerProbe -RunId $runId -Steps 1) ('-start:' + $reloadSave) @{
                        Status = 'Missing'; Mode = 'Uninitialized'; Steps = 1; Save = $false; Message = 'saved without the mod' }
                    $case.launches += $reload.check
                }

                # The original seed save, never exposed to the plugin-free load, reloaded in place.
                Enter-SE2LedgerRun $seedRun -Reenter
                $original = Invoke-SE2LedgerStep 'original-reload' (New-SE2LedgerProbe -RunId $seedRun) ('-start:' + $seedSave) @{
                    Status = 'Valid'; Mode = 'Active'; Steps = 0; Save = $false; LoadedSha = $seed.facts.savedSha
                    LoadedRevision = $seed.facts.savedRevision; WorldId = $seed.facts.worldId }
                $case.launches += $original.check
                $verdict = Get-SE2UninstalledLoadVerdict -Uninstalled $plain.Check -ResultSave $result -Reload $reload -Original $original
                $case['outcome'] = $verdict.outcome
                if ($verdict.status -ne 'passed') {
                    $case.status = $verdict.status
                    $case.failure = $verdict.outcome + ': ' + ($verdict.failures -join ', ')
                }
            }
        }
        # ---- R00.5 phase 3 opt-in spike (docs/integration/OPTIN-SPIKE-RESULT.md). Never in the default set. ----
        $observeOptions = @{ Observe = $true
            CloseAfterEngineLog = '\[Saving\] Finished (autosave|save) .*: Success|Loading of save .* ended with exception'; CloseCapSeconds = 420
            LaunchTimeoutSeconds = 560; NoLoadCloseSeconds = 150 }
        # A seed save that holds an initialized ledger (Initialize + 8 steps, saved as revision 8), as in case (f).
        function New-SE2SpikeSeed($case, [switch]$NoInitialize) {
            Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
            $seedRun = $runId
            $seedSave = 'IF-R00-' + $seedRun
            if ($NoInitialize) {
                $probe = New-SE2LedgerProbe -RunId $seedRun -SaveName $seedSave
                $expect = @{ Status = 'Missing'; Mode = 'Uninitialized'; Steps = 0; Save = $true; Message = 'saved without the mod' }
            } else {
                $probe = New-SE2LedgerProbe -RunId $seedRun -Steps 8 -Initialize -SaveName $seedSave
                $expect = @{ Status = 'Missing'; Mode = 'Uninitialized'; Initialize = $true; Steps = 8; Save = $true; Message = 'saved without the mod' }
            }
            $seed = Invoke-SE2LedgerStep 'seed' $probe '-startContent:EmptyWorld' $expect
            $case.launches += $seed.check
            if (-not $seed.ok) { $case.failure = 'seed acceptance: ' + ($seed.check.failures -join ', '); return $null }
            $copy = Join-Path $root 'saves/seed'
            $info = Get-SE2LedgerSaveInfo $copy
            $case['seed'] = [ordered]@{ runId = $seedRun; sha = $seed.facts.savedSha; bytes = $seed.facts.savedBytes
                revision = $seed.facts.savedRevision; worldId = $seed.facts.worldId; save = $info }
            if (-not $info.projectBundle) { $case.failure = 'the seed save metadata does not list the project bundle'; return $null }
            return [pscustomobject]@{ run = $seedRun; save = $seedSave; copy = $copy; facts = $seed.facts }
        }
        if ($LedgerCase -contains 'Untouched') {
            Invoke-SE2LedgerCase 'Untouched' {
                param($case)
                # A fresh EmptyWorld with the plugins loaded, the ledger disabled and the late declaration armed (no
                # saved entry exists, so nothing may declare). Its start autosave is then loaded with NO plugins.
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $read = Invoke-SE2LedgerLaunch 'fresh-withheld' (New-SE2LedgerProbe -RunId $runId -Declare OnSavedEntry) '-startContent:EmptyWorld' '' @{
                    CloseAfterEngineLog = '\[Saving\] Finished (autosave|save) .*: Success'; CloseCapSeconds = 120 }
                $fresh = Test-SE2WithheldLaunch -Events $read.Events -RunId $runId -Check $read.Check -Declare OnSavedEntry
                $read.Check['failures'] = $fresh.failures
                $case.launches += $read.Check
                $saves = @(Get-ChildItem -LiteralPath (Join-Path $appData 'AppData/SaveGames') -Directory -Force -ErrorAction SilentlyContinue)
                $saveInfo = $null
                $plain = $null
                if ($saves.Count -eq 1) {
                    $saveInfo = Get-SE2LedgerSaveInfo $saves[0].FullName
                    $case['freshSave'] = $saveInfo
                    $snapshot = Join-Path $root 'saves/fresh'
                    $null = Copy-SE2LedgerSave -Source $saves[0].FullName -Destination $snapshot
                    Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                    $case['plainRunId'] = $runId
                    $plainSave = 'IF-R00-' + $runId
                    $null = Copy-SE2LedgerSave -Source $snapshot -Destination (Get-SE2LedgerSaveDir $plainSave)
                    $plainRead = Invoke-SE2LedgerLaunch 'no-plugins' $null ('-start:' + $plainSave) '' @{ Observe = $true
                        CloseAfterEngineLog = 'Loading of save .* ended with exception'; CloseCapSeconds = 30; NoLoadCloseSeconds = 150 }
                    $plainRead.Check['gateFailures'] = @(Get-SE2LedgerLaunchFailures -Check $plainRead.Check -Events $plainRead.Events -RunId $runId -NoPlugins)
                    $case.launches += $plainRead.Check
                    $plain = $plainRead.Check
                } else { $case['saveCount'] = $saves.Count }
                $verdict = Get-SE2UntouchedVerdict -Fresh $fresh -SaveInfo $saveInfo -Plain $plain
                if ($verdict.status -ne 'passed') { $case.status = $verdict.status; $case.failure = $verdict.failures -join ', ' }
            }
        }
        if ($LedgerCase -contains 'NeverInitialized') {
            Invoke-SE2LedgerCase 'NeverInitialized' {
                param($case)
                # (c) A save written with the ledger enabled but never initialized (empty payload), loaded with NO plugins.
                $seed = New-SE2SpikeSeed $case -NoInitialize
                if (-not $seed) { return }
                $case.runId = $seed.run
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['uninstalledRunId'] = $runId
                $save = 'IF-R00-' + $runId
                $before = Copy-SE2LedgerSave -Source $seed.copy -Destination (Get-SE2LedgerSaveDir $save)
                $plain = Invoke-SE2LedgerLaunch 'uninstalled' $null ('-start:' + $save) '' $observeOptions
                $result = Select-SE2UninstalledResultSave -SaveGames (Join-Path $appData 'AppData/SaveGames') -LoadedName $save -Before $before
                $case['resultSave'] = [ordered]@{ kind = $result.kind; loadedPresent = $result.loadedPresent; loadedDiff = $result.loadedDiff; otherSaves = $result.otherSaves }
                $case.launches += $plain.Check
                $reload = $null
                if ($result.path) {
                    $snapshot = Join-Path $root 'saves/uninstalled'
                    $null = Copy-SE2LedgerSave -Source $result.path -Destination $snapshot
                    Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                    $reloadSave = 'IF-R00-' + $runId
                    $null = Copy-SE2LedgerSave -Source $snapshot -Destination (Get-SE2LedgerSaveDir $reloadSave)
                    $reload = Invoke-SE2LedgerStep 'reload-with-plugin' (New-SE2LedgerProbe -RunId $runId) ('-start:' + $reloadSave) @{
                        Status = 'Missing'; Mode = 'Uninitialized'; Steps = 0; Save = $false; Message = 'saved without the mod' }
                    $case.launches += $reload.check
                }
                Enter-SE2LedgerRun $seed.run -Reenter
                $original = Invoke-SE2LedgerStep 'original-reload' (New-SE2LedgerProbe -RunId $seed.run) ('-start:' + $seed.save) @{
                    Status = 'Missing'; Mode = 'Uninitialized'; Steps = 0; Save = $false; LoadedSha = $seed.facts.savedSha; Message = 'saved without the mod' }
                $case.launches += $original.check
                $verdict = Get-SE2UninstalledLoadVerdict -Uninstalled $plain.Check -ResultSave $result -Reload $reload -Original $original
                $case['outcome'] = $verdict.outcome
                if ($verdict.status -ne 'passed') { $case.status = $verdict.status; $case.failure = $verdict.outcome + ': ' + ($verdict.failures -join ', ') }
            }
        }
        if ($LedgerCase -contains 'Withheld') {
            Invoke-SE2LedgerCase 'Withheld' {
                param($case)
                # (b) A ledger-bearing save loaded WITH the plugins but the component withheld; the driver saves the
                # loaded world in place once (the engine's autosave did not fire within 420 s of a loaded save), then
                # that save is reloaded with the ledger enabled.
                $seed = New-SE2SpikeSeed $case
                if (-not $seed) { return }
                $case.runId = $seed.run
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['withheldRunId'] = $runId
                $save = 'IF-R00-' + $runId
                $before = Copy-SE2LedgerSave -Source $seed.copy -Destination (Get-SE2LedgerSaveDir $save)
                $read = Invoke-SE2LedgerLaunch 'withheld' (New-SE2LedgerProbe -RunId $runId -SaveName $save -Declare Withhold) ('-start:' + $save) `
                    '"phase":"save(Completed|Failed)"' $observeOptions
                $events = Test-SE2WithheldLaunch -Events $read.Events -RunId $runId -Check $read.Check -Declare Withhold -Observe -Saved
                $read.Check['failures'] = $events.failures
                $read.Check['gateFailures'] = @(Get-SE2LedgerLaunchFailures -Check $read.Check -Events $read.Events -RunId $runId)
                $read.Check['eventsOk'] = $events.ok
                $case.launches += $read.Check
                $result = Select-SE2UninstalledResultSave -SaveGames (Join-Path $appData 'AppData/SaveGames') -LoadedName $save -Before $before
                $case['resultSave'] = [ordered]@{ kind = $result.kind; save = $null; loadedPresent = $result.loadedPresent
                    loadedDiff = $result.loadedDiff; otherSaves = $result.otherSaves }
                $reloadFacts = $null
                if ($result.path) {
                    $snapshot = Join-Path $root 'saves/withheld'
                    $null = Copy-SE2LedgerSave -Source $result.path -Destination $snapshot
                    $case.resultSave.save = Get-SE2LedgerSaveInfo $snapshot
                    Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                    $reloadSave = 'IF-R00-' + $runId
                    $null = Copy-SE2LedgerSave -Source $snapshot -Destination (Get-SE2LedgerSaveDir $reloadSave)
                    # Expect the predicted loss; the verdict reads the recorded facts either way.
                    $reload = Invoke-SE2LedgerStep 'reload-with-plugin' (New-SE2LedgerProbe -RunId $runId) ('-start:' + $reloadSave) @{
                        Status = 'Missing'; Mode = 'Uninitialized'; Steps = 0; Save = $false; Message = 'saved without the mod' }
                    $case.launches += $reload.check
                    $reloadFacts = $reload.facts
                }
                Enter-SE2LedgerRun $seed.run -Reenter
                $original = Invoke-SE2LedgerStep 'original-reload' (New-SE2LedgerProbe -RunId $seed.run) ('-start:' + $seed.save) @{
                    Status = 'Valid'; Mode = 'Active'; Steps = 0; Save = $false; LoadedSha = $seed.facts.savedSha
                    LoadedRevision = $seed.facts.savedRevision; WorldId = $seed.facts.worldId }
                $case.launches += $original.check
                $verdict = Get-SE2WithheldVerdict -Withheld $read.Check -ResultSave $result -Reload $reloadFacts `
                    -Seed ([pscustomobject]@{ sha = $seed.facts.savedSha; revision = $seed.facts.savedRevision }) -Original $original
                $case['outcome'] = $verdict.outcome
                if ($verdict.status -ne 'passed') { $case.status = $verdict.status; $case.failure = $verdict.outcome + ': ' + ($verdict.failures -join ', ') }
            }
        }
        if ($LedgerCase -contains 'LateDeclare') {
            Invoke-SE2LedgerCase 'LateDeclare' {
                param($case)
                # (d) Feasibility of "declare only when the save holds an entry": the ledger stays disabled, the indexer
                # only remembers the server builder, and the serializer's read of the saved entry declares the component.
                $seed = New-SE2SpikeSeed $case
                if (-not $seed) { return }
                $case.runId = $seed.run
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['lateRunId'] = $runId
                $save = 'IF-R00-' + $runId
                $null = Copy-SE2LedgerSave -Source $seed.copy -Destination (Get-SE2LedgerSaveDir $save)
                $late = Invoke-SE2LedgerStep 'late-declare' (New-SE2LedgerProbe -RunId $runId -Steps 2 -SaveName $save -Declare OnSavedEntry) ('-start:' + $save) @{
                    Declare = 'OnSavedEntry'; Status = 'Valid'; Mode = 'Active'; Steps = 2; Save = $true; LoadedSha = $seed.facts.savedSha
                    LoadedRevision = $seed.facts.savedRevision; WorldId = $seed.facts.worldId }
                $case.launches += $late.check
                if (-not $late.ok) { $case.failure = 'late-declare acceptance: ' + ($late.check.failures -join ', '); return }
                $again = Invoke-SE2LedgerStep 'late-reload' (New-SE2LedgerProbe -RunId $runId -Declare OnSavedEntry) ('-start:' + $save) @{
                    Declare = 'OnSavedEntry'; Status = 'Valid'; Mode = 'Active'; Steps = 0; Save = $false; LoadedSha = $late.facts.savedSha
                    LoadedRevision = $late.facts.savedRevision; WorldId = $seed.facts.worldId }
                $case.launches += $again.check
                if (-not $again.ok) { $case.failure = 'late-reload acceptance: ' + ($again.check.failures -join ', ') }
            }
        }
        if ($LedgerCase -contains 'PlayerFresh') {
            Invoke-SE2LedgerCase 'PlayerFresh' {
                param($case)
                # R00.5 phase 4 (a): the PLAYER build alone on a fresh EmptyWorld. Nothing is declared, the start
                # autosave is vanilla: it loads with NO plugins, and again with the Player plugin without declaring.
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $playerDeploy = Join-Path $root 'player-deploy'
                New-Item -ItemType Directory -Path $playerDeploy -Force | Out-Null
                $case['playerFiles'] = @(foreach ($name in @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll')) {
                    Copy-Item -LiteralPath (Join-Path $playerDeployDir $name) -Destination $playerDeploy
                    [ordered]@{ name = $name; sha256 = (Get-FileHash -LiteralPath (Join-Path $playerDeploy $name) -Algorithm SHA256).Hash }
                })
                $case['playerSourceRevision'] = $playerManifest.sourceRevision
                $plugins = '-plugins:' + (Join-Path $playerDeploy 'IndustrialFrontier.SE2.Plugin.dll')
                function Test-PlayerGate($check, [int]$Loads = 1) {
                    $gate = @(Get-SE2LedgerLaunchFailures -Check $check -Events @() -RunId $runId -NoPlugins | Where-Object { $_ -cne 'pluginLoadedTags' })
                    if ($check.pluginLoadedTags -lt 1) { $gate += 'playerPluginNotLoaded' }
                    return @($gate)
                }
                $fresh = Invoke-SE2LedgerLaunch 'player-fresh' $null '-startContent:EmptyWorld' '' @{ Plugins = $plugins
                    CloseAfterEngineLog = '\[Saving\] Finished (autosave|save) .*: Success'; CloseCapSeconds = 120 }
                $fresh.Check['player'] = Get-SE2PlayerLogFacts (Join-Path $appData 'IndustrialFrontier/logs')
                $fresh.Check['failures'] = @(Test-PlayerGate $fresh.Check)
                $p = $fresh.Check.player
                if ($p.declared -ne 0 -or $p.savedEntryReads -ne 0) { $fresh.Check['failures'] += 'declaredOnFreshWorld' }
                if ($p.constructed -ne 1 -or $p.settings -lt 1 -or $p.hotkey -lt 1 -or $p.routeBound -lt 1 -or $p.disposed -ne 1) { $fresh.Check['failures'] += 'playerLog' }
                $case.launches += $fresh.Check
                if (@($fresh.Check.failures).Count) { $case.failure = 'player-fresh: ' + ($fresh.Check.failures -join ', '); return }
                $saves = @(Get-ChildItem -LiteralPath (Join-Path $appData 'AppData/SaveGames') -Directory -Force -ErrorAction SilentlyContinue)
                if ($saves.Count -ne 1) { $case.failure = "fresh save count $($saves.Count)"; return }
                $case['freshSave'] = Get-SE2LedgerSaveInfo $saves[0].FullName
                $snapshot = Join-Path $root 'saves/player-fresh'
                $null = Copy-SE2LedgerSave -Source $saves[0].FullName -Destination $snapshot

                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['plainRunId'] = $runId
                $plainSave = 'IF-R00-' + $runId
                $null = Copy-SE2LedgerSave -Source $snapshot -Destination (Get-SE2LedgerSaveDir $plainSave)
                $plain = Invoke-SE2LedgerLaunch 'no-plugins' $null ('-start:' + $plainSave) '' @{ Observe = $true
                    CloseAfterEngineLog = 'Loading of save .* ended with exception'; CloseCapSeconds = 30; NoLoadCloseSeconds = 150 }
                $plain.Check['gateFailures'] = @(Get-SE2LedgerLaunchFailures -Check $plain.Check -Events $plain.Events -RunId $runId -NoPlugins)
                $case.launches += $plain.Check
                if ($plain.Check.timedOut -or -not $plain.Check.worldLoadObserved -or $plain.Check.loadFailed -or @($plain.Check.gateFailures).Count) {
                    $case.failure = 'the fresh Player save did not load cleanly without plugins'; return
                }

                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['reloadRunId'] = $runId
                $reloadSave = 'IF-R00-' + $runId
                $null = Copy-SE2LedgerSave -Source $snapshot -Destination (Get-SE2LedgerSaveDir $reloadSave)
                $again = Invoke-SE2LedgerLaunch 'player-reload' $null ('-start:' + $reloadSave) '' @{ Plugins = $plugins }
                $again.Check['player'] = Get-SE2PlayerLogFacts (Join-Path $appData 'IndustrialFrontier/logs')
                $again.Check['failures'] = @(Test-PlayerGate $again.Check)
                if ($again.Check.player.declared -ne 0 -or $again.Check.player.savedEntryReads -ne 0) { $again.Check['failures'] += 'declaredOnVanillaSave' }
                $case.launches += $again.Check
                if (@($again.Check.failures).Count) { $case.failure = 'player-reload: ' + ($again.Check.failures -join ', ') }
            }
        }
        if ($LedgerCase -contains 'PlayerLateDeclare') {
            Invoke-SE2LedgerCase 'PlayerLateDeclare' {
                param($case)
                # v0.1.0 release check: the PLAYER build's declare-on-saved-entry (IF.PlayerLedgerDeclare=on-saved-entry)
                # on worlds that already hold a ledger entry. Per seed (Active, and a FutureVersion plant -> Rejected):
                #   1 seed      Dev pair, saved
                #   2 load      the Player plugin ALONE: one "Saved ledger entry read: Declared." and "Ledger loaded: ..."
                #   3 save      the Player plugin + the standalone save probe: same lines, and one in-place save
                #   4 reload    the Player plugin ALONE on that save: same lines again
                #   5 verify    Dev pair (OnSavedEntry) on the Player-written save: payload SHA, revision, world id unchanged
                # Every launch has its own run folder, so each Player session log belongs to that launch only.
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $playerDeploy = Join-Path $root 'player-deploy'
                New-Item -ItemType Directory -Path $playerDeploy -Force | Out-Null
                $case['playerFiles'] = @(foreach ($name in @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll')) {
                    Copy-Item -LiteralPath (Join-Path $playerDeployDir $name) -Destination $playerDeploy
                    [ordered]@{ name = $name; sha256 = (Get-FileHash -LiteralPath (Join-Path $playerDeploy $name) -Algorithm SHA256).Hash }
                })
                Copy-Item -LiteralPath (Join-Path $deploy 'IndustrialFrontier.SE2.SaveProbe.dll') -Destination $playerDeploy
                $case['saveProbeSha256'] = (Get-FileHash -LiteralPath (Join-Path $playerDeploy 'IndustrialFrontier.SE2.SaveProbe.dll') -Algorithm SHA256).Hash
                $case['playerSourceRevision'] = $playerManifest.sourceRevision
                $playerOnly = '-plugins:' + (Join-Path $playerDeploy 'IndustrialFrontier.SE2.Plugin.dll')
                $playerSave = $playerOnly + ';' + (Join-Path $playerDeploy 'IndustrialFrontier.SE2.SaveProbe.dll')
                $case['variants'] = [ordered]@{}
                $failed = @()
                foreach ($variant in @('Active', 'FutureVersion')) {
                    $sub = [ordered]@{ status = 'failed'; failure = $null; launches = @(); runIds = [ordered]@{} }
                    $case.variants[$variant] = $sub
                    # 1. Seed with the Dev pair.
                    if ($variant -eq 'Active') {
                        $seed = New-SE2SpikeSeed $sub
                        if (-not $seed) { $failed += $variant; continue }
                        $expect = @{ Loaded = 'Active (Valid)'; Status = 'Valid'; Mode = 'Active'; Sha = $seed.facts.savedSha
                            Revision = $seed.facts.savedRevision; WorldId = $seed.facts.worldId; Message = $null }
                        $seedCopy = $seed.copy
                        $sub.runIds['seed'] = $seed.run
                    } else {
                        Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                        $sub.runIds['seed'] = $runId
                        $plant = Invoke-SE2LedgerStep 'plant' (New-SE2LedgerProbe -RunId $runId -SaveName ('IF-R00-' + $runId) -Plant FutureVersion) '-startContent:EmptyWorld' @{
                            Status = 'FutureVersion'; Mode = 'Rejected'; Steps = 0; Save = $true; Planted = $true; Message = 'Please update the mod' }
                        $sub.launches += $plant.check
                        if (-not $plant.ok) { $sub.failure = 'plant acceptance: ' + ($plant.check.failures -join ', '); $failed += $variant; continue }
                        $sub['seed'] = [ordered]@{ plantedSha = $plant.facts.plantedSha; save = Get-SE2LedgerSaveInfo (Join-Path $root 'saves/plant') }
                        $expect = @{ Loaded = 'Rejected (FutureVersion)'; Status = 'FutureVersion'; Mode = 'Rejected'; Sha = $plant.facts.plantedSha
                            Revision = $null; WorldId = $null; Message = 'Please update the mod' }
                        $seedCopy = Join-Path $root 'saves/plant'
                    }
                    # 2-4. Player launches, each in a fresh run folder on a copy of the save under test.
                    $source = $seedCopy
                    foreach ($step in @('load', 'save', 'reload')) {
                        Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                        $sub.runIds[$step] = $runId
                        $save = 'IF-R00-' + $runId
                        $before = Copy-SE2LedgerSave -Source $source -Destination (Get-SE2LedgerSaveDir $save)
                        $options = @{ Plugins = $(if ($step -eq 'save') { $playerSave } else { $playerOnly }) }
                        $close = ''
                        if ($step -eq 'save') { $options['SaveProbe'] = $save; $close = '"phase":"save(Completed|Failed)"' }
                        $read = Invoke-SE2LedgerLaunch ('player-' + $step) $null ('-start:' + $save) $close $options
                        $read.Check['player'] = Get-SE2PlayerLogFacts (Join-Path $appData 'IndustrialFrontier/logs')
                        $read.Check['saveDiff'] = Compare-SE2LedgerSaveManifest -Before $before -After (Get-SE2LedgerSaveManifest (Get-SE2LedgerSaveDir $save))
                        $verdict = Test-SE2PlayerLateDeclareLaunch -Check $read.Check -Player $read.Check.player -Events $read.Events -RunId $runId `
                            -ExpectLoaded $expect.Loaded -Saved:($step -eq 'save')
                        $read.Check['failures'] = $verdict.failures
                        $sub.launches += $read.Check
                        if (-not $verdict.ok) { $sub.failure = "player-${step}: " + ($verdict.failures -join ', '); break }
                        if ($step -eq 'save') {
                            $source = Join-Path $root 'saves/player-saved'
                            $null = Copy-SE2LedgerSave -Source (Get-SE2LedgerSaveDir $save) -Destination $source
                            $sub['playerSave'] = Get-SE2LedgerSaveInfo $source
                        }
                    }
                    if ($sub.failure) { $failed += $variant; continue }
                    # 5. Dev pair on a copy of the Player-written save: the payload bytes must be the seed's.
                    Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                    $sub.runIds['verify'] = $runId
                    $verifySave = 'IF-R00-' + $runId
                    $null = Copy-SE2LedgerSave -Source $source -Destination (Get-SE2LedgerSaveDir $verifySave)
                    $verify = Invoke-SE2LedgerStep 'dev-verify' (New-SE2LedgerProbe -RunId $runId -Declare OnSavedEntry) ('-start:' + $verifySave) @{
                        Declare = 'OnSavedEntry'; Status = $expect.Status; Mode = $expect.Mode; Steps = 0; Save = $false; LoadedSha = $expect.Sha
                        LoadedRevision = $expect.Revision; WorldId = $expect.WorldId; Message = $expect.Message }
                    $sub.launches += $verify.check
                    $sub['payload'] = [ordered]@{ expectedSha = $expect.Sha; loadedSha = $verify.facts.loadedSha; loadedBytes = $verify.facts.loadedBytes }
                    if (-not $verify.ok) { $sub.failure = 'dev-verify: ' + ($verify.check.failures -join ', '); $failed += $variant; continue }
                    $sub.status = 'passed'
                }
                if ($failed.Count) {
                    $case.failure = (@($failed | ForEach-Object { $_ + ': ' + $case.variants[$_].failure }) -join '; ')
                }
            }
        }
        if ($LedgerCase -contains 'EnableFlow') {
            Invoke-SE2LedgerCase 'EnableFlow' {
                param($case)
                # R00.5 phase 4 (c): a vanilla save of a fresh world (nothing declared), then the product Enable
                # flow on it (save in place, arm, reload, initialize, save), then a reload of the result that must
                # declare from the saved entry and load the same Active ledger.
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['freshRunId'] = $runId
                $read = Invoke-SE2LedgerLaunch 'fresh' (New-SE2LedgerProbe -RunId $runId -Declare OnSavedEntry) '-startContent:EmptyWorld' '' @{
                    CloseAfterEngineLog = '\[Saving\] Finished (autosave|save) .*: Success'; CloseCapSeconds = 120 }
                $fresh = Test-SE2WithheldLaunch -Events $read.Events -RunId $runId -Check $read.Check -Declare OnSavedEntry
                $read.Check['failures'] = $fresh.failures
                $case.launches += $read.Check
                if (-not $fresh.ok) { $case.failure = 'fresh: ' + ($fresh.failures -join ', '); return }
                $saves = @(Get-ChildItem -LiteralPath (Join-Path $appData 'AppData/SaveGames') -Directory -Force -ErrorAction SilentlyContinue)
                if ($saves.Count -ne 1) { $case.failure = "fresh save count $($saves.Count)"; return }
                $snapshot = Join-Path $root 'saves/fresh'
                $null = Copy-SE2LedgerSave -Source $saves[0].FullName -Destination $snapshot

                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $save = 'IF-R00-' + $runId
                $before = Copy-SE2LedgerSave -Source $snapshot -Destination (Get-SE2LedgerSaveDir $save)
                $enable = Invoke-SE2LedgerLaunch 'enable' (New-SE2LedgerProbe -RunId $runId -SaveName $save -Declare EnableFlow) ('-start:' + $save) `
                    '"phase":"enableFinished"' @{ CloseCapSeconds = 300; LaunchTimeoutSeconds = 560 }
                $verdict = Test-SE2EnableFlowLaunch -Events $enable.Events -RunId $runId -Check $enable.Check
                $enable.Check['failures'] = $verdict.failures
                $enable.Check['facts'] = $verdict.facts
                $case.launches += $enable.Check
                if (-not $verdict.ok) { $case.failure = 'enable: ' + ($verdict.failures -join ', '); return }
                $result = Select-SE2UninstalledResultSave -SaveGames (Join-Path $appData 'AppData/SaveGames') -LoadedName $save -Before $before
                $resultPath = $(if ($result.loadedPresent -and $result.loadedDiff -and $result.loadedDiff.rewritten) { Get-SE2LedgerSaveDir $save } else { $result.path })
                $case['resultSave'] = [ordered]@{ kind = $result.kind; loadedPresent = $result.loadedPresent; loadedDiff = $result.loadedDiff
                    otherSaves = $result.otherSaves; used = $(if ($resultPath) { Split-Path $resultPath -Leaf } else { $null }) }
                if (-not $resultPath) { $case.failure = 'the Enable flow left no changed save'; return }
                $enabledCopy = Join-Path $root 'saves/enabled'
                $null = Copy-SE2LedgerSave -Source $resultPath -Destination $enabledCopy
                $case.resultSave['save'] = Get-SE2LedgerSaveInfo $enabledCopy

                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['reloadRunId'] = $runId
                $reloadSave = 'IF-R00-' + $runId
                $null = Copy-SE2LedgerSave -Source $enabledCopy -Destination (Get-SE2LedgerSaveDir $reloadSave)
                $reload = Invoke-SE2LedgerStep 'reload' (New-SE2LedgerProbe -RunId $runId -Declare OnSavedEntry) ('-start:' + $reloadSave) @{
                    Declare = 'OnSavedEntry'; Status = 'Valid'; Mode = 'Active'; Steps = 0; Save = $false
                    LoadedSha = $verdict.facts.savedSha; LoadedRevision = $verdict.facts.savedRevision; WorldId = $verdict.facts.worldId }
                $case.launches += $reload.check
                if (-not $reload.ok) { $case.failure = 'reload: ' + ($reload.check.failures -join ', ') }
            }
        }
        # ---- R00.5 phase 6 retail cases (V1Load, V2InV1, CompatPause); never in the default set ----
        function Get-P6PluginLines {
            $folders = @($pluginLogs, (Join-Path $appData 'IndustrialFrontier/logs'))
            return @($folders | Where-Object { Test-Path -LiteralPath $_ -PathType Container } | ForEach-Object {
                Get-ChildItem -LiteralPath $_ -Filter '*.log' -File -ErrorAction SilentlyContinue } | Sort-Object Name |
                ForEach-Object { Get-Content -LiteralPath $_.FullName } | ForEach-Object { ($_ -replace '^.*?(Compatibility:|Settings:)', '$1') } |
                Where-Object { $_ -match '^(Compatibility:|Settings:)' })
        }
        function Set-P6Settings([object]$Allow) {
            $dir = Join-Path $appData 'IndustrialFrontier'
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
            $path = Join-Path $dir 'settings.json'
            if ($null -eq $Allow) { Remove-Item -LiteralPath $path -ErrorAction SilentlyContinue; return }
            ('{"compatibility":{"allowUntestedBuild":' + $(if ($Allow) { 'true' } else { 'false' }) + '}}') |
                Set-Content -LiteralPath $path -Encoding ascii
        }
        function Get-P6Events($Events, [string]$Phase) { @(@($Events) | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq $Phase }) }
        if ($LedgerCase -contains 'V1Load') {
            Invoke-SE2LedgerCase 'V1Load' {
                param($case)
                # R00.5 phase 6 step 3 / review follow-up 8: a v1 ledger save written by an older build, loaded by this v2 build.
                if (-not $ImportLedgerSave -or $ImportLedgerSha -cnotmatch '^[0-9A-F]{64}$' -or $ImportLedgerRevision -lt 0 -or
                    $ImportLedgerWorldId -cnotmatch '^[0-9a-f]{32}$') { throw 'V1Load needs -ImportLedgerSave, -ImportLedgerSha, -ImportLedgerRevision and -ImportLedgerWorldId.' }
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $save = 'IF-R00-' + $runId
                $null = Copy-SE2LedgerSave -Source $ImportLedgerSave -Destination (Get-SE2LedgerSaveDir $save)
                $first = Invoke-SE2LedgerStep 'v1-save' (New-SE2LedgerProbe -RunId $runId -SaveName $save) ('-start:' + $save) @{
                    Status = 'Valid'; Mode = 'Active'; Steps = 0; Save = $true; LoadedSha = $ImportLedgerSha
                    LoadedRevision = $ImportLedgerRevision; WorldId = $ImportLedgerWorldId }
                $first.check['compatLines'] = @(Get-P6PluginLines)
                if ($first.ok -and $first.facts.savedSha -cne $first.facts.loadedSha) { $first.check.failures += 'v1BytesChangedWithoutCommand'; $first = [pscustomobject]@{ ok = $false; check = $first.check; facts = $first.facts } }
                $case.launches += $first.check
                if (-not $first.ok) { $case.failure = 'v1-save: ' + ($first.check.failures -join ', '); return }
                $v1Copy = Join-Path $root 'saves/v1-save'

                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['commandRunId'] = $runId
                $save = 'IF-R00-' + $runId
                $null = Copy-SE2LedgerSave -Source $v1Copy -Destination (Get-SE2LedgerSaveDir $save)
                $second = Invoke-SE2LedgerStep 'v2-command' (New-SE2LedgerProbe -RunId $runId -Steps 1 -SaveName $save) ('-start:' + $save) @{
                    Status = 'Valid'; Mode = 'Active'; Steps = 1; Save = $true; LoadedSha = $first.facts.savedSha
                    LoadedRevision = $first.facts.savedRevision; WorldId = $ImportLedgerWorldId }
                $case.launches += $second.check
                if (-not $second.ok) { $case.failure = 'v2-command: ' + ($second.check.failures -join ', '); return }
                $v2Copy = Join-Path $root 'saves/v2-command'

                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['reloadRunId'] = $runId
                $save = 'IF-R00-' + $runId
                $null = Copy-SE2LedgerSave -Source $v2Copy -Destination (Get-SE2LedgerSaveDir $save)
                $third = Invoke-SE2LedgerStep 'v2-reload' (New-SE2LedgerProbe -RunId $runId) ('-start:' + $save) @{
                    Status = 'Valid'; Mode = 'Active'; Steps = 0; Save = $false; LoadedSha = $second.facts.savedSha
                    LoadedRevision = $second.facts.savedRevision; WorldId = $ImportLedgerWorldId }
                $case.launches += $third.check
                if (-not $third.ok) { $case.failure = 'v2-reload: ' + ($third.check.failures -join ', ') }
            }
        }
        if ($LedgerCase -contains 'V2InV1') {
            Invoke-SE2LedgerCase 'V2InV1' {
                param($case)
                # A v1 reader classifies any payload with Version > 1 as FutureVersion: load the v2 save in an older (v1) build.
                if (-not $ImportLedgerSave -or $ImportLedgerSha -cnotmatch '^[0-9A-F]{64}$' -or -not $OldLedgerBuildInfo -or $OldLedgerSource -cnotmatch '^[0-9a-f]{40}$') {
                    throw 'V2InV1 needs -ImportLedgerSave, -ImportLedgerSha, -OldLedgerBuildInfo and -OldLedgerSource.'
                }
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case.runId = $runId
                $oldDeploy = Join-Path $root 'old-deploy'
                New-Item -ItemType Directory -Path $oldDeploy -Force | Out-Null
                $null = Copy-SE2LedgerSmokeBuild -ManifestPath $OldLedgerBuildInfo -ExpectedSource $OldLedgerSource -GameIdentity $compileIdentity -Destination $oldDeploy -Names $script:SE2LedgerNamesV1
                $case['oldFiles'] = @(Get-ChildItem -LiteralPath $oldDeploy -File | ForEach-Object { [ordered]@{ name = $_.Name; sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash } })
                $pluginArgument = '-plugins:' + (Join-Path $oldDeploy 'IndustrialFrontier.SE2.Plugin.dll') + ';' + (Join-Path $oldDeploy 'IndustrialFrontier.SE2.LedgerDriver.dll')
                $save = 'IF-R00-' + $runId
                $null = Copy-SE2LedgerSave -Source $ImportLedgerSave -Destination (Get-SE2LedgerSaveDir $save)
                $step = Invoke-SE2LedgerStep 'old-build' (New-SE2LedgerProbe -RunId $runId) ('-start:' + $save) @{
                    Status = 'FutureVersion'; Mode = 'Rejected'; Steps = 0; Save = $false; LoadedSha = $ImportLedgerSha; Message = 'update the mod' }
                $case.launches += $step.check
                if (-not $step.ok) { $case.failure = 'old-build: ' + ($step.check.failures -join ', ') }
            }
        }
        if ($LedgerCase -contains 'CompatPause') {
            Invoke-SE2LedgerCase 'CompatPause' {
                param($case)
                # R00.5 phase 6 steps 1-2 with a -BuiltAgainstGameOverride build (the running game is then NewerUntested).
                $pausedLine = '^Compatibility: NewerUntested; game [0-9.]+; built against [0-9.]+; .* ledger commands paused\.$'
                $allowedLine = '^Compatibility: NewerUntested; .* ledger commands allowed \(allow on untested build is on\)\.$'
                # (a) Fresh world, default settings: Initialize and scripted commands are refused UntestedGameBuild; the save passes through.
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['pausedFreshRunId'] = $runId
                $save = 'IF-R00-' + $runId
                $read = Invoke-SE2LedgerLaunch 'paused-fresh' (New-SE2LedgerProbe -RunId $runId -Steps 2 -Initialize -SaveName $save) '-startContent:EmptyWorld' '"phase":"save(Completed|Failed)"'
                $result = Test-SE2LedgerLaunch -Events $read.Events -RunId $runId -Check $read.Check -Expect @{
                    Status = 'Missing'; Mode = 'Uninitialized'; Steps = 2; Save = $true; Message = 'saved without the mod' }
                $failures = @($result.failures | Where-Object { $_ -cne 'unexpectedInitialize' })
                $inits = @(Get-P6Events $read.Events 'initialized')
                if ($inits.Count -ne 1 -or (Get-SE2EventValue $inits[0] 'accepted') -ne $false -or (Get-SE2EventValue $inits[0] 'errorType') -cne 'UntestedGameBuild') { $failures += 'initializeNotPaused' }
                $refused = @(Get-P6Events $read.Events 'commandRefused')
                if ($refused.Count -ne 2 -or @($refused | Where-Object { (Get-SE2EventValue $_ 'errorType') -cne 'UntestedGameBuild' }).Count) { $failures += 'commandsNotPaused' }
                $lines = @(Get-P6PluginLines)
                if (@($lines | Where-Object { $_ -match $pausedLine }).Count -ne 1) { $failures += 'compatibilityLine' }
                if (@($lines | Where-Object { $_ -match 'allow on untested build False' }).Count -lt 1) { $failures += 'settingsLine' }
                $read.Check['compatLines'] = $lines
                $read.Check['facts'] = $result.facts
                $read.Check['initialized'] = @($inits | ForEach-Object { [ordered]@{ accepted = Get-SE2EventValue $_ 'accepted'; errorType = Get-SE2EventValue $_ 'errorType' } })
                $read.Check['refusals'] = @($refused | ForEach-Object { Get-SE2EventValue $_ 'errorType' })
                $read.Check['failures'] = $failures
                $case.launches += $read.Check
                if ($failures.Count) { $case.failure = 'paused-fresh: ' + ($failures -join ', '); return }

                # (b) The mod panel on a fresh world: record the banner and the disabled command buttons from the probe's tree dump.
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['panelRunId'] = $runId
                $probe = New-SE2LedgerProbe -RunId $runId -Ui Panel -SaveName ('IF-R00-' + $runId)
                $read = Invoke-SE2LedgerLaunch 'panel' $probe '-startContent:EmptyWorld' '"phase":"ui(Done|Failed)"' @{
                    EnableLedgerDebug = $true; EnableLedgerPanel = $true; CloseCapSeconds = 245; LaunchTimeoutSeconds = 270 }
                $failures = @(Get-SE2LedgerLaunchFailures -Check $read.Check -Events $read.Events -RunId $runId | Where-Object { $_ -cne 'failedPhase' })
                $tree = @(Get-ChildItem -LiteralPath $appData -Recurse -File -Filter 'tree1.json' -ErrorAction SilentlyContinue | Where-Object { $_.Directory.Name -ceq 'ui' })
                $bannerNodes = @(); $buttons = @()
                if ($tree.Count -eq 1) {
                    $json = Get-Content -LiteralPath $tree[0].FullName -Raw | ConvertFrom-Json
                    $nodes = @(Get-SE2EventValue $json 'nodes')
                    $bannerNodes = @($nodes | Where-Object { [string](Get-SE2EventValue $_ 'text') -match '^Space Engineers 2 was updated \([0-9.]+\)\. Industrial Frontier [0-9.]+ was tested on [0-9.]+\. Ledger commands are paused until a compatible version is install' } |
                        ForEach-Object { [ordered]@{ name = Get-SE2EventValue $_ 'name'; visible = Get-SE2EventValue $_ 'visible'; text = Get-SE2EventValue $_ 'text' } })
                    $buttons = @($nodes | Where-Object { [string](Get-SE2EventValue $_ 'name') -cin 'IfLedgerInitialize', 'IfLedgerAdvance' } |
                        ForEach-Object { [ordered]@{ name = Get-SE2EventValue $_ 'name'; enabled = Get-SE2EventValue $_ 'enabled' } })
                } else { $failures += 'tree1' }
                if (@($bannerNodes | Where-Object { $_.visible -eq $true }).Count -lt 1) { $failures += 'banner' }
                if ($buttons.Count -lt 2 -or @($buttons | Where-Object { $_.enabled -ne $false }).Count) { $failures += 'commandButtonsEnabled' }
                $read.Check['bannerNodes'] = $bannerNodes
                $read.Check['commandButtons'] = $buttons
                $read.Check['uiPhases'] = @($read.Events | ForEach-Object { '{0}{1}' -f (Get-SE2EventValue $_ 'phase'), $(if (Get-SE2EventValue $_ 'errorType') { ':' + (Get-SE2EventValue $_ 'errorType') }) })
                $read.Check['failures'] = $failures
                $case.launches += $read.Check
                if ($failures.Count) { $case.failure = 'panel: ' + ($failures -join ', '); return }

                # (c) "Allow on untested build" on in this run's settings.json: Initialize and one physical Deposit apply.
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['allowedRunId'] = $runId
                Set-P6Settings $true
                $save = 'IF-R00-' + $runId
                $deposit = New-SE2FixtureOperation -OperationId ([Guid]::NewGuid()) -Direction Deposit -Units 5 -ExpectedBefore 1
                $allowed = Invoke-SE2LedgerStep 'allowed' (New-SE2LedgerProbe -RunId $runId -Initialize -SaveName $save `
                        -Fixture (New-SE2FixtureScript -Operations @($deposit) -AllowWrites)) '-startContent:SurvivalNOFTUE' @{
                        Status = 'Missing'; Mode = 'Uninitialized'; Initialize = $true; Steps = 0; Message = 'saved without the mod'; Save = $true; ExtraRevisions = 1 } `
                    -FixtureExpect @{ Grant = $true; Before = @{ Units = 1; Revision = 0; Credits = [decimal]1000; Receipts = 0 }
                        Ops = @(@{ Phase = 'fixtureApplied'; Error = $null; Refusal = $null }) }
                $lines = @(Get-P6PluginLines)
                $allowed.check['compatLines'] = $lines
                if (@($lines | Where-Object { $_ -match $allowedLine }).Count -ne 1 -or @($lines | Where-Object { $_ -match 'allow on untested build True' }).Count -lt 1) {
                    $allowed.check.failures += 'allowedCompatibilityLine'; $allowed = [pscustomobject]@{ ok = $false; check = $allowed.check; facts = $allowed.facts }
                }
                $case.launches += $allowed.check
                if (-not $allowed.ok) { $case.failure = 'allowed: ' + ($allowed.check.failures -join ', '); return }
                $allowedCopy = Join-Path $root 'saves/allowed'

                # (d) Setting off again: the Active ledger loads, a Deposit is refused UntestedGameBuild, and the save keeps its bytes.
                Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))
                $case['pausedLoadedRunId'] = $runId
                Set-P6Settings $false
                $save = 'IF-R00-' + $runId
                $null = Copy-SE2LedgerSave -Source $allowedCopy -Destination (Get-SE2LedgerSaveDir $save)
                $second = New-SE2FixtureOperation -OperationId ([Guid]::NewGuid()) -Direction Deposit -Units 1 -ExpectedBefore 6
                $paused = Invoke-SE2LedgerStep 'paused-loaded' (New-SE2LedgerProbe -RunId $runId -SaveName $save `
                        -Fixture (New-SE2FixtureScript -Operations @($second) -AllowWrites)) ('-start:' + $save) @{
                        Status = 'Valid'; Mode = 'Active'; Steps = 0; Save = $true; LoadedSha = $allowed.facts.savedSha
                        LoadedRevision = $allowed.facts.savedRevision; WorldId = $allowed.facts.worldId } `
                    -FixtureExpect @{ Grant = $true; Before = @{ Units = 6; Revision = 1; Credits = [decimal]937.50; Receipts = 1 }
                        Ops = @(@{ Phase = 'fixtureRefused'; Error = 'UntestedGameBuild'; Refusal = $null }) }
                $lines = @(Get-P6PluginLines)
                $paused.check['compatLines'] = $lines
                $extra = @()
                if (@($lines | Where-Object { $_ -match $pausedLine }).Count -ne 1) { $extra += 'compatibilityLine' }
                if ($paused.facts.savedSha -cne $paused.facts.loadedSha) { $extra += 'savedBytesChanged' }
                if ($extra.Count) { $paused.check.failures += $extra; $paused = [pscustomobject]@{ ok = $false; check = $paused.check; facts = $paused.facts } }
                $case.launches += $paused.check
                if (-not $paused.ok) { $case.failure = 'paused-loaded: ' + ($paused.check.failures -join ', ') }
            }
        }
        $failed = @($ledgerSummary.cases.Keys | Where-Object { $ledgerSummary.cases[$_].status -ne 'passed' })
        if ($failed.Count) { throw ('Ledger smoke case(s) not passed: ' + ($failed -join ', ') + '.') }
        $ledgerSummary.status = 'passed'
    } catch {
        $ledgerSummary.failure = $_.Exception.Message
        throw
    } finally {
        $ledgerSummary | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $suiteRoot 'ledger-smoke-summary.json') -Encoding utf8
    }
    Write-Host "Ledger smoke passed: $(@($ledgerSummary.cases.Keys) -join ', '); summary $(Join-Path $suiteRoot 'ledger-smoke-summary.json')."
    foreach ($path in @($frameHistoryPaths)) { Write-Host "Frame-history GIF: $path" }
    return
}
$launch = Invoke-SE2OwnedLaunch -LaunchArguments $arguments -MarkerConfigPath ''
$process = $launch.Process
$exitCode = $launch.ExitCode
$owned = $launch.Owned
$stoppedCount = $launch.StoppedCount
$closedWindowCount = $launch.ClosedWindowCount
$driverResult = $launch.DriverResult
$enginePid = $launch.EnginePid
$gameLog = $launch.GameLog
$gameLines = $launch.GameLines
function Get-LineCount([string]$Text) { @($gameLines | Where-Object { $_.Contains($Text) }).Count }
$cleanEngineShutdown = (Get-LineCount '[VRAGE_CORE]: Disposing logs and creating termination log.') -eq 1
$warnings = @($gameLines | Where-Object { $_ -match ' - [^>]*->  (Warning|Error): ' }).Count
$pluginTags = Get-LineCount '[Process Tag Added] : PluginLoaded'
$worldLoads = Get-LineCount 'LOADING_TIME_FULL|WorldTransitionToGame'
$check = [ordered]@{ mode = $Mode; exitCode = $exitCode; cleanEngineShutdown = $cleanEngineShutdown
    loggedWarningsOrErrors = $warnings; pluginLoadedTags = $pluginTags; worldLoads = $worldLoads }
if ($Mode -eq 'Plain') {
    $projectLogs = @(Get-ChildItem -LiteralPath $pluginLogs -File -ErrorAction SilentlyContinue).Count
    $check['projectLogFiles'] = $projectLogs
    $check['closeWindowCount'] = $closedWindowCount
    $check | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'plain-summary.json') -Encoding utf8
    if ($exitCode -ne 0 -or -not $cleanEngineShutdown -or $warnings -ne 0 -or $pluginTags -ne 0 -or
        $worldLoads -lt 1 -or $projectLogs -ne 0 -or $closedWindowCount -lt 1) {
        throw 'Plain (no plugin) launch acceptance failed; inspect only this test directory.'
    }
    Write-Host "Plain launch without plugins passed for owned PID $enginePid (loaded $Content, window close, exit 0)."
    return
}
$log = Get-SE2PluginSessionLog $pluginLogs $enginePid
$summaryJson = & (Join-Path $PSScriptRoot 'Collect-SE2Diagnostics.ps1') -PluginLog $log -GameLog $gameLog[0].FullName
$summaryJson | Set-Content -LiteralPath (Join-Path $root 'lifecycle-summary.json') -Encoding utf8
$summary = $summaryJson | ConvertFrom-Json
$counts = $summary.counts
$loaderOk = $summary.gameLoader.steamRelaunches -eq 0 -and $summary.gameLoader.steamInitializationFailures -eq 0 -and
    $summary.gameLoader.projectPluginArgument -and
    @($summary.gameLoader.exitCodes | Where-Object { $_ -ne 0 }).Count -eq 0
$pluginLines = @(Get-Content -LiteralPath $log -ErrorAction SilentlyContinue)
$inspectionsScheduled = @($pluginLines | Where-Object { $_.Contains('Storage inspection scheduled on the server scene.') }).Count
$inspectionsDone = @($pluginLines | Where-Object { $_.Contains('Storage inspection on server scene thread:') }).Count
$inspectionsSkipped = @($pluginLines | Where-Object { $_.Contains('Storage inspection skipped: session unloading.') }).Count
$inspectionsFailed = @($pluginLines | Where-Object { $_.Contains('Storage inspection failed:') }).Count
$inspectionsSelected = @($pluginLines | Where-Object { $_.Contains('Storage inspection on server scene thread:') -and $_.Contains('; selected ') }).Count
$check['content'] = $Content
$check['pluginInspectionsScheduled'] = $inspectionsScheduled
$check['pluginInspectionsCompleted'] = $inspectionsDone
$check['pluginInspectionsWithSelection'] = $inspectionsSelected
$check['pluginInspectionsFailed'] = $inspectionsFailed
$check['pluginInspectionsSkipped'] = $inspectionsSkipped
$inspectionCountsOk = Test-SE2PluginInspectionCounts -Mode $Mode -StorageBlock $StorageBlock -Scheduled $inspectionsScheduled -Completed $inspectionsDone -Skipped $inspectionsSkipped -Failed $inspectionsFailed -Selected $inspectionsSelected
$baseOk = $inspectionCountsOk -and
    $exitCode -eq 0 -and $cleanEngineShutdown -and $warnings -eq 0 -and $loaderOk -and
    $counts.disposed -eq 1 -and $counts.engineCallback -eq 1 -and $counts.simulation -eq 1 -and
    $counts.dispatchFailure -eq 0 -and $counts.probeFailure -eq 0
if ($Mode -eq 'PluginOnly') {
    $check['closeWindowCount'] = $closedWindowCount
    $check | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'plugin-only-summary.json') -Encoding utf8
    if (-not $baseOk -or $closedWindowCount -lt 1 -or $worldLoads -lt 1 -or
        $counts.clientAttached -ne 1 -or $counts.serverAttached -ne 1 -or
        $counts.clientDetached -gt 1 -or $counts.serverDetached -gt 1) {
        throw 'Plugin-only launch acceptance failed; inspect only this test directory.'
    }
    Write-Host "Plugin-only launch passed for owned PID $enginePid (attached once, window close, plugin disposed, exit 0)."
    return
}
$menuBegins = Get-LineCount 'GameAppComponent.Disconnect() - BEGIN'
$menuEnds = Get-LineCount 'GameAppComponent.Disconnect() - END'
$menuAborts = Get-LineCount 'Already in transition'
$check['menuTransitionsBegun'] = $menuBegins
$check['menuTransitionsEnded'] = $menuEnds
$check['menuTransitionAborts'] = $menuAborts
$driverInspections = @($driverResult.inspections | Where-Object { $null -ne $_ })
$expectedInspections = @{ Reload = 2; Save = 3; LoadSave = 1 }[$Flow]
$expectedLoads = $(if ($Flow -eq 'LoadSave') { 1 } else { 2 })
$driverInspectionsOk = $driverInspections.Count -eq $expectedInspections -and
    @($driverInspections | Where-Object { $_.failure -or -not $_.onServerSceneThread }).Count -eq 0
$check['driverInspections'] = $driverInspections.Count
$check['driverInspectionsOnServerSceneThread'] = @($driverInspections | Where-Object { $_.onServerSceneThread }).Count
$check['driverInspectionThreadNames'] = @($driverInspections | ForEach-Object { $_.threadName } | Select-Object -Unique)
$check['driverCandidateCounts'] = @($driverInspections | ForEach-Object { $_.candidateCount })
$check['driverIdentityMatch'] = $driverResult.identityMatch
$check['driverContentsMatch'] = $driverResult.inspectionsMatch
$selectedLoot = @($driverInspections | Where-Object { $_.selected -and $_.selected.lootGenerated }).Count
$check['driverSelectedLootGenerated'] = $selectedLoot
$check['flow'] = $Flow
$check['driverPersisted'] = $driverResult.persisted
$check['driverComparisons'] = $driverResult.comparisons
$saveOk = $true
if ($Flow -eq 'Save') {
    $save = $driverResult.save
    $saveOnDisk = Test-Path -LiteralPath (Join-Path $appData ('AppData/SaveGames/' + $saveName)) -PathType Container
    $saveLogged = Get-LineCount ('[Saving] Finished save ' + $saveName + ': Success')
    $saveOk = $null -ne $save -and -not $save.failure -and $save.result -eq 'Success' -and $save.exists -eq $true -and
        $save.onServerSceneThread -and $saveOnDisk -and $saveLogged -eq 1 -and
        $driverResult.comparisons.firstLoadVsAfterSave.persisted -eq $true
    $check['saveResult'] = $save.result
    $check['saveSeconds'] = $save.seconds
    $check['saveThreadName'] = $save.threadName
    $check['saveAttempts'] = $driverResult.saveAttempts
    $check['saveContainerOnDisk'] = $saveOnDisk
    $check['saveFinishedLogLines'] = $saveLogged
}
$check | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $root 'cycle-summary.json') -Encoding utf8
$expectedMenus = $(if ($Transition -eq 'Menu') { $expectedLoads } else { 0 })
if (-not $baseOk -or -not $driverResult.completed -or -not $driverResult.disposed -or $driverResult.failureType -or
    -not $driverInspectionsOk -or
    ($RequireStorage -and @($driverInspections | Where-Object { $_.selected }).Count -ne $expectedInspections) -or
    ($Flow -ne 'Reload' -and $driverResult.persisted -ne $true) -or -not $saveOk -or
    ($RequireStorage -and $StorageBlock.Contains('/') -and ($driverResult.identityMatch -ne $true -or
        ($selectedLoot -eq 0 -and $driverResult.inspectionsMatch -ne $true))) -or
    $counts.clientAttached -ne $expectedLoads -or $counts.clientDetached -ne $expectedLoads -or
    $counts.serverAttached -ne $expectedLoads -or $counts.serverDetached -ne $expectedLoads -or
    $menuBegins -ne $expectedMenus -or $menuEnds -ne $expectedMenus -or $menuAborts -ne 0) {
    throw 'Unattended lifecycle acceptance failed; inspect only this test directory.'
}
if ($Flow -eq 'Save') {
    Write-SE2SaveAcceptance -RunRoot $root -RunId $runId -ExpectedRevision $sourceRevision
}
Write-Host "Unattended $($Transition.ToLowerInvariant()) lifecycle cycle ($Flow) passed for owned PID $enginePid. Authority remains a separate check."
