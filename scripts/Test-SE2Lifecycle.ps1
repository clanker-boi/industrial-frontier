# Optional retail-only fixture. Own hidden process, fresh data, no UI automation.
# Modes:
#   Cycle      project plugin + test driver: load -> menu (or unload) -> reload -> menu -> exit.
#   Plain      no -plugins at all: load EmptyWorld, then an ordinary window close; proves the game
#              runs and exits cleanly without this project.
#   PluginOnly project plugin without the driver: load, ordinary window close, plugin disposal.
# With a plugin loaded, each attached server session also gets one read-only storage inspection
# (DEV-002a) on its own scene thread. -Content picks the shipped content world. -StorageBlock
# selects by block definition name, an exact candidate key, or @loot (the first non-empty
# encounter-loot inventory, state a fresh content load re-rolls). -RequireStorage fails the run
# unless the driver selects a block in both loads. A name selector only records identity and
# contents across the reload (most content grids are re-placed and encounter loot re-rolled on
# every fresh load); an exact key must select the same block with the same saved contents.
# Cycle -Flow (DEV-002a persistence):
#   Reload     content -> menu -> the same content again (above).
#   Save       content -> inspect -> manual save to IF-R00-<runId> inside this run's private appData
#              -> inspect -> menu -> load that save -> inspect; the saved block must persist.
#   LoadSave   a new process and a new private appData: the save from -SaveFrom <runId> is copied
#              in and started with -start:<save>; the block must match the saving run's snapshot.
param(
    [string]$Game2Dir = $env:SE2_GAME2_DIR,
    [string]$SteamDir,
    [string]$DotNet = 'dotnet',
    [ValidateRange(30, 600)][int]$TimeoutSeconds = 180,
    [ValidateSet('Cycle', 'Plain', 'PluginOnly')][string]$Mode = 'Cycle',
    [ValidateSet('Menu', 'Unload')][string]$Transition = 'Menu',
    [ValidateSet('EmptyWorld', 'SurvivalNOFTUE', 'ClassicSurvival')][string]$Content = 'EmptyWorld',
    [ValidatePattern('^[A-Za-z0-9_,@#/\[\]-]{0,200}$')][string]$StorageBlock = '',
    [switch]$RequireStorage,
    [ValidateSet('Reload', 'Save', 'LoadSave')][string]$Flow = 'Reload',
    [ValidatePattern('^([0-9a-f]{32})?$')][string]$SaveFrom = '',
    [switch]$Run,
    [switch]$AllowExistingInstances
)
. (Join-Path $PSScriptRoot 'SE2.Common.ps1')
$repo = Split-Path $PSScriptRoot -Parent
if ($env:OS -ne 'Windows_NT') { throw 'The retail lifecycle fixture requires Windows.' }
$installation = Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir
if ($Flow -ne 'Reload' -and $Mode -ne 'Cycle') { throw 'Save flows need the Cycle driver.' }
if ($Flow -eq 'Save' -and -not $RequireStorage) { throw 'The save flow requires -RequireStorage.' }
if (($Flow -eq 'LoadSave') -ne [bool]$SaveFrom) { throw '-SaveFrom is required by, and only valid with, -Flow LoadSave.' }
$saveName = $null
$baseline = $null
$sourceSave = $null
if ($Flow -eq 'LoadSave') {
    # Only a save that a passing Save-flow run wrote into its own private appData.
    $sourceRoot = Join-Path $repo ('artifacts/se2-playtests/' + $SaveFrom)
    $sourceMarker = Join-Path $sourceRoot 'disposable.marker'
    if (-not (Test-Path -LiteralPath $sourceMarker -PathType Leaf) -or
        (Get-Content -LiteralPath $sourceMarker -Raw).Trim() -ne $SaveFrom) { throw 'Source run is not a disposable playtest.' }
    $source = Get-Content -LiteralPath (Join-Path $sourceRoot 'driver-result.json') -Raw | ConvertFrom-Json
    if ($source.flow -ne 'Save' -or -not $source.completed -or $source.failureType -or $source.persisted -ne $true -or
        $source.saveName -ne ('IF-R00-' + $SaveFrom) -or $null -eq $source.inspections[1].selected) {
        throw 'Source run is not a passing Save-flow run.'
    }
    $saveName = $source.saveName
    $sourceSave = Join-Path $sourceRoot ('appdata/AppData/SaveGames/' + $saveName)
    if (-not (Test-Path -LiteralPath $sourceSave -PathType Container)) { throw 'Source save container is missing.' }
    $baseline = $source.inspections[1].selected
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
New-Item -ItemType Directory -Path $root, $deploy, $appData, $pluginLogs -Force | Out-Null
$runId | Set-Content -LiteralPath (Join-Path $root 'disposable.marker') -Encoding ascii
# Valve documents lookup in the working directory. Never write this in the game.
'1133870' | Set-Content -LiteralPath (Join-Path $root 'steam_appid.txt') -Encoding ascii
$config = Join-Path $root 'control.json'
$resultPath = Join-Path $root 'driver-result.json'
# The in-process watchdog fires before the controller timeout so a stuck cycle can still exit.
$driverTimeoutSeconds = [Math]::Max(20, $TimeoutSeconds - 30)
[ordered]@{ runId = $runId; appDataPath = $appData; resultPath = $resultPath; timeoutSeconds = $driverTimeoutSeconds
    transition = $Transition.ToLowerInvariant(); content = $Content; storageBlock = $StorageBlock
    requireStorage = [bool]$RequireStorage; flow = $Flow.Substring(0, 1).ToLowerInvariant() + $Flow.Substring(1)
    saveName = $saveName; baseline = $baseline } |
    ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $config -Encoding utf8
if ($sourceSave) {
    $saveGames = Join-Path $appData 'AppData/SaveGames'
    New-Item -ItemType Directory -Path $saveGames -Force | Out-Null
    Copy-Item -LiteralPath $sourceSave -Destination $saveGames -Recurse
}
$project = Join-Path $repo 'src/IndustrialFrontier.SE2.Playtest/IndustrialFrontier.SE2.Playtest.csproj'
Push-Location $repo
try {
    & $DotNet build $project -c Release "-p:Game2Dir=$($installation.Game2Dir)" -o $build --no-incremental
    if ($LASTEXITCODE -ne 0) { throw 'Retail playtest driver compilation failed.' }
} finally { Pop-Location }
$names = @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll', 'IndustrialFrontier.SE2.Playtest.dll')
foreach ($name in $names) { Copy-Item -LiteralPath (Join-Path $build $name) -Destination $deploy }
$buildInfo = Get-SE2BuildInfo -Installation $installation
$buildInfo['retailCompile'] = 'passed'
$buildInfo['testKind'] = 'isolated-content-world-' + $Mode.ToLowerInvariant()
$buildInfo['content'] = $Content
$buildInfo['flow'] = $Flow
if ($SaveFrom) { $buildInfo['saveFrom'] = $SaveFrom }
$buildInfo['transition'] = $(if ($Mode -eq 'Cycle') { $Transition.ToLowerInvariant() } else { 'window-close' })
$buildInfo['sourceRevision'] = (& git -C $repo rev-parse HEAD)
$buildInfo['sourceDirty'] = [bool]@(& git -C $repo status --porcelain)
$buildInfo['files'] = @($names | ForEach-Object {
    [ordered]@{ name = $_; sha256 = (Get-FileHash -LiteralPath (Join-Path $deploy $_) -Algorithm SHA256).Hash }
})
$buildInfo | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $root 'build-info.json') -Encoding utf8
Write-Host "Prepared isolated playtest: $root"
if (-not $Run) { return }
# Refuse to share the machine with any instance this run did not start (e.g. the user's game).
$preexisting = @(Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue)
if ($preexisting.Count -and -not $AllowExistingInstances) {
    throw "Not launching: $($preexisting.Count) SpaceEngineers2 process(es) not started by this fixture are running."
}
$protected = @($protected + @($preexisting | Select-Object -ExpandProperty Id) | Select-Object -Unique)
$plugin = Join-Path $deploy 'IndustrialFrontier.SE2.Plugin.dll'
$driver = Join-Path $deploy 'IndustrialFrontier.SE2.Playtest.dll'
# -forceDisableCrashReporting: a non-fatal diagnostic report would otherwise restart the game as a
# report sender (-forceEnableCrashReporting) that drops -appData and runs in the user's profile.
$startArgument = $(if ($Flow -eq 'LoadSave') { '-start:' + $saveName } else { '-startContent:' + $Content })
$arguments = @('-allowMultiple', '-hiddenWindow', '-nosplash', '-windowed', '-forceDisableCrashReporting',
    $startArgument, ('-appData:' + $appData))
switch ($Mode) {
    # -automated (AutoTestConfiguration) only suppresses the main menu's network banner fetch and the
    # battery/hardware/render-preset dialogs. Leaving the menu cancels an unfinished banner download,
    # which logs vanilla warnings that the Release DiagnosticReporter turns into a failing exit.
    'Cycle' { $arguments += @('-automated', ('-plugins:' + $plugin + ';' + $driver)) }
    'PluginOnly' { $arguments += ('-plugins:' + $plugin) }
}
if (@($arguments | Where-Object { $_.Contains('"') }).Count) { throw 'Unexpected quote in launch arguments.' }

# Ordinary exit for driverless modes: WM_CLOSE to the owned process's own top-level game window,
# the same path as the window's close button. Only windows of an owned PID are ever addressed.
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

$start = [Diagnostics.ProcessStartInfo]::new()
$start.FileName = Join-Path $installation.Game2Dir 'SpaceEngineers2.exe'
$start.WorkingDirectory = $root
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
$start.Arguments = ($arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
# The retail apphost must find the installed runtime: a DOTNET_ROOT pointing at a private build SDK
# makes it fail with a hidden ".NET must be installed" dialog and never start the engine.
foreach ($name in @('DOTNET_ROOT', 'DOTNET_ROOT(x86)', 'DOTNET_ROOT_X64', 'DOTNET_ROOT_X86')) {
    if ($start.EnvironmentVariables.ContainsKey($name)) { $start.EnvironmentVariables.Remove($name) }
}
$start.EnvironmentVariables['SteamAppId'] = '1133870'
$start.EnvironmentVariables['SteamGameId'] = '1133870'
if ($Mode -eq 'Cycle') { $start.EnvironmentVariables['IF_R00_PLAYTEST_CONFIG'] = $config }
if ($Mode -ne 'Plain') { $start.EnvironmentVariables['IF_R00_LOG_DIR'] = $pluginLogs }
if ($Mode -ne 'Plain' -and $StorageBlock) { $start.EnvironmentVariables['IF_R00_STORAGE_BLOCK'] = $StorageBlock }
$isolatedLogs = Join-Path $appData 'Temp/Logs'
$started = [DateTimeOffset]::UtcNow
$process = [Diagnostics.Process]::Start($start)
$owned = [Collections.Generic.HashSet[int]]::new()
$null = $owned.Add($process.Id)
# SpaceEngineers2 processes that neither pre-existed nor belong to this run, e.g. a Steam relaunch
# (RestartAppIfNecessary) that drops every argument. Reported, never stopped.
$foreign = [Collections.Generic.HashSet[int]]::new()
# Crash-report senders restarted by an owned process. Stopped so they cannot upload.
$reporters = [Collections.Generic.HashSet[int]]::new()
$reporterImages = [Collections.Generic.HashSet[string]]::new()
$deadline = $started.AddSeconds($TimeoutSeconds)
$driverResult = $null
$timedOut = $false
$loopFinished = $false
$stoppedCount = 0
$exitCode = $null
$lastOwnedSeen = $started
$worldLoadedAt = $null
$closeRequestedAt = $null
$closedWindowCount = 0
# SpaceEngineers2.exe hands off to a child engine process; driverless modes locate it by its log.
$loadedEnginePid = $null
try {
    try { $process.PriorityClass = [Diagnostics.ProcessPriorityClass]::BelowNormal } catch { }
    do {
        $all = @(Get-CimInstance Win32_Process -Filter "Name = 'SpaceEngineers2.exe'")
        $running = @($all | Where-Object {
            $_.CommandLine -and $_.CommandLine.IndexOf($root, [StringComparison]::OrdinalIgnoreCase) -ge 0 -and
            ($owned.Contains([int]$_.ProcessId) -or $owned.Contains([int]$_.ParentProcessId))
        })
        foreach ($child in $running) { $null = $owned.Add([int]$child.ProcessId) }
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
                        break
                    }
                }
            } elseif ($null -eq $closeRequestedAt -and ([DateTimeOffset]::UtcNow - $worldLoadedAt).TotalSeconds -ge 10) {
                $closedWindowCount = [IFWindowClose]::CloseGameWindows($loadedEnginePid)
                if ($closedWindowCount -gt 0) { $closeRequestedAt = [DateTimeOffset]::UtcNow }
            }
        }
        # Linger after exit long enough to observe a Steam-started replacement process.
        if ($running.Count -eq 0 -and $process.HasExited -and
            ([DateTimeOffset]::UtcNow - $lastOwnedSeen).TotalSeconds -ge 10) { $loopFinished = $true; break }
        if ([DateTimeOffset]::UtcNow -ge $deadline) { $timedOut = $true; break }
        Start-Sleep -Milliseconds 500
    } while ($true)
} finally {
    if (-not $loopFinished) {
        # Timeout, Ctrl+C or controller error: stop only this run's verified processes; never by name.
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
    [ordered]@{ runId = $runId; mode = $Mode; timedOut = $timedOut; finished = $loopFinished; exitCode = $exitCode
        processId = $process.Id; loadedEnginePid = $loadedEnginePid; worldLoadObserved = ($null -ne $worldLoadedAt); closeWindowCount = $closedWindowCount
        ownedProcessCount = $owned.Count; stoppedProcessCount = $stoppedCount
        foreignProcessCount = $foreign.Count; crashReporterCount = $reporters.Count
        crashReporterImages = @($reporterImages); protectedProcessCount = $protected.Count } | ConvertTo-Json |
        Set-Content -LiteralPath (Join-Path $root 'controller-result.json') -Encoding utf8
}
if ($timedOut) { throw 'Owned test process timed out and was stopped. This is NOT a clean-shutdown pass.' }
$reportRestartLogged = @(Get-ChildItem -LiteralPath $isolatedLogs -Filter 'SpaceEngineers2_*.log' -File -ErrorAction SilentlyContinue |
    Select-String -SimpleMatch 'Restarting To Report' -List).Count
if ($reportRestartLogged -or $reporters.Count) {
    throw ("Owned process exited through the crash/diagnostic report path (logged: $reportRestartLogged, " +
        "report sender PIDs stopped: " + (@($reporters) -join ', ') + ' image: ' + (@($reporterImages) -join ', ') +
        '). This is NOT a pass; inspect the first logged warning in the isolated engine log.')
}
$relaunchLogged = @(Get-ChildItem -LiteralPath $isolatedLogs -Filter 'SpaceEngineers2_*.log' -File -ErrorAction SilentlyContinue |
    Select-String -SimpleMatch 'Game not started through steam. Closing it and asking steam to start it.' -List).Count
if ($relaunchLogged -or $foreign.Count) {
    throw ("Steam relaunch suspected (logged: $relaunchLogged, new unowned SpaceEngineers2 PIDs: " +
        (@($foreign) -join ', ') + '). Plugin/isolation arguments were dropped. Those processes were NOT stopped; ' +
        'this is NOT a pass.')
}
$enginePid = $loadedEnginePid
if ($Mode -ne 'Cycle' -and $null -eq $enginePid) { throw 'No owned engine log reached world load.' }
if ($Mode -eq 'Cycle') {
    if ($null -eq $driverResult) { throw 'Owned process exited without a driver result; inspect its isolated logs.' }
    $enginePid = [int]$driverResult.processId
}
if (-not $owned.Contains($enginePid) -or $protected -contains $enginePid) { throw 'Engine PID is not an owned test process.' }
$gameLog = @(Get-ChildItem -LiteralPath $isolatedLogs -Filter ('SpaceEngineers2_*_' + $enginePid + '.log') -File)
if ($gameLog.Count -ne 1) { throw 'One matching isolated engine log is required.' }
$gameLines = @(Get-Content -LiteralPath $gameLog[0].FullName)
function Get-LineCount([string]$Text) { @($gameLines | Where-Object { $_.Contains($Text) }).Count }
# A clean exit logs no "Terminating with exit code" line (that is the Terminate path); require the
# engine's final disposal line instead, together with the observed process exit code 0.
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

$log = Join-Path $pluginLogs ('lifecycle-' + $enginePid + '.log')
$summaryJson = & (Join-Path $PSScriptRoot 'Collect-SE2Diagnostics.ps1') -PluginLog $log -GameLog $gameLog[0].FullName
$summaryJson | Set-Content -LiteralPath (Join-Path $root 'lifecycle-summary.json') -Encoding utf8
$summary = $summaryJson | ConvertFrom-Json
$counts = $summary.counts
$loaderOk = $summary.gameLoader.steamRelaunches -eq 0 -and $summary.gameLoader.steamInitializationFailures -eq 0 -and
    $summary.gameLoader.projectPluginArgument -and
    @($summary.gameLoader.exitCodes | Where-Object { $_ -ne 0 }).Count -eq 0
# DEV-002a: the plugin's own read-only inspection, once per attached GameServer session.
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
# The plugin inspects once after five stable engine probes. Probes are slow while a large world
# streams in, so in a short cycle its inspection may be skipped by the driver's next transition
# (logged as skipped, never as a failure). PluginOnly requires one completed plugin inspection;
# the driver inspects every load itself and alone enforces -RequireStorage.
$baseOk = $inspectionsFailed -eq 0 -and ($inspectionsDone + $inspectionsSkipped) -eq $inspectionsScheduled -and
    $exitCode -eq 0 -and $cleanEngineShutdown -and $warnings -eq 0 -and $loaderOk -and
    $counts.disposed -eq 1 -and $counts.engineCallback -eq 1 -and $counts.simulation -eq 1 -and
    $counts.dispatchFailure -eq 0 -and $counts.probeFailure -eq 0

if ($Mode -eq 'PluginOnly') {
    $check['closeWindowCount'] = $closedWindowCount
    $check | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'plugin-only-summary.json') -Encoding utf8
    if (-not $baseOk -or $closedWindowCount -lt 1 -or $worldLoads -lt 1 -or
        $counts.clientAttached -ne 1 -or $counts.serverAttached -ne 1 -or $inspectionsDone -ne 1 -or
        $counts.clientDetached -gt 1 -or $counts.serverDetached -gt 1) {
        # Observed retail behavior: exiting directly from a world stops the update loop before the
        # sessions are destroyed, so the queue-polling plugin sees no detach; disposal is the signal.
        throw 'Plugin-only launch acceptance failed; inspect only this test directory.'
    }
    Write-Host "Plugin-only launch passed for owned PID $enginePid (attached once, window close, plugin disposed, exit 0)."
    return
}

# Cycle: the driver's menu signal is cross-checked against the game's own transition log lines.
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
    # Cross-check with the game's own save log line (written after the container commit).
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
    -not $driverInspectionsOk -or ($inspectionsDone + $inspectionsSkipped) -lt 1 -or
    ($RequireStorage -and @($driverInspections | Where-Object { $_.selected }).Count -ne $expectedInspections) -or
    # Save flows: the selected block must persist (identity, precise position, contents).
    ($Flow -ne 'Reload' -and $driverResult.persisted -ne $true) -or -not $saveOk -or
    # An exact key names one block: it must be found again after the reload, and its saved
    # (non-loot) contents must be identical.
    ($RequireStorage -and $StorageBlock.Contains('/') -and ($driverResult.identityMatch -ne $true -or
        ($selectedLoot -eq 0 -and $driverResult.inspectionsMatch -ne $true))) -or
    $counts.clientAttached -ne $expectedLoads -or $counts.clientDetached -ne $expectedLoads -or
    $counts.serverAttached -ne $expectedLoads -or $counts.serverDetached -ne $expectedLoads -or
    $menuBegins -ne $expectedMenus -or $menuEnds -ne $expectedMenus -or $menuAborts -ne 0) {
    throw 'Unattended lifecycle acceptance failed; inspect only this test directory.'
}
Write-Host "Unattended $($Transition.ToLowerInvariant()) lifecycle cycle ($Flow) passed for owned PID $enginePid. Authority remains a separate check."
