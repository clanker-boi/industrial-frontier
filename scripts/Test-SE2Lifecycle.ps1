# Optional retail-only fixture. Own hidden process, fresh data, no UI automation.
# Save flows are test-only. LoadSave requires accepted, unchanged evidence and file hashes.
param(
    [string]$Game2Dir = $env:SE2_GAME2_DIR,
    [string]$SteamDir,
    [string]$DotNet = 'dotnet',
    [ValidateRange(30, 600)][int]$TimeoutSeconds = 180,
    [ValidateSet('Cycle', 'Plain', 'PluginOnly', 'Marker', 'SessionMarker')][string]$Mode = 'Cycle',
    [ValidateSet('Menu', 'Unload')][string]$Transition = 'Menu',
    [ValidateSet('EmptyWorld', 'SurvivalNOFTUE', 'ClassicSurvival')][string]$Content = 'EmptyWorld',
    [ValidatePattern('^[A-Za-z0-9_,@#/\[\]-]{0,200}$')][string]$StorageBlock = '',
    [switch]$RequireStorage,
    [ValidateSet('Reload', 'Save', 'LoadSave')][string]$Flow = 'Reload',
    [ValidatePattern('^([0-9a-f]{32})?$')][string]$SaveFrom = '',
    [ValidatePattern('^([0-9a-f]{32})?$')][string]$PreparedBuild = '',
    [string]$MarkerBuildInfo,
    [ValidatePattern('^[0-9a-f]{40}$')][string]$MarkerSource,
    [switch]$Run,
    [switch]$AllowExistingInstances
)
. (Join-Path $PSScriptRoot 'SE2.Common.ps1')
. (Join-Path $PSScriptRoot 'SE2.PlaytestPolicy.ps1')
. (Join-Path $PSScriptRoot 'SE2.SaveGuard.ps1')
. (Join-Path $PSScriptRoot 'SE2.PreparedBuild.ps1')
$repo = Split-Path $PSScriptRoot -Parent
if ($env:OS -ne 'Windows_NT') { throw 'The retail lifecycle fixture requires Windows.' }
$installation = Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir
if ($Flow -ne 'Reload' -and $Mode -ne 'Cycle') { throw 'Save flows need the Cycle driver.' }
$markerMode = $Mode -eq 'Marker' -or $Mode -eq 'SessionMarker'
if ($markerMode) {
    if (-not $MarkerBuildInfo -or -not $MarkerSource -or $Content -ne 'EmptyWorld' -or
        $AllowExistingInstances -or $PreparedBuild -or $StorageBlock -or $RequireStorage) {
        throw 'Marker smoke requires a pinned marker manifest, EmptyWorld and exclusive process isolation.'
    }
} elseif ($MarkerBuildInfo -or $MarkerSource) {
    throw 'Marker build arguments require -Mode Marker or -Mode SessionMarker.'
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
if ($Mode -eq 'Marker') {
    . (Join-Path $PSScriptRoot 'SE2.MarkerSmoke.ps1')
    $names = @(Copy-SE2MarkerSmokeBuild -ManifestPath $MarkerBuildInfo -ExpectedSource $MarkerSource -GameIdentity $compileIdentity -Destination $deploy)
    $markerConfig = Join-Path $root 'marker-probe.json'
    [ordered]@{ RunId = [Guid]::ParseExact($runId, 'N'); FixtureId = [Guid]::NewGuid()
        Nonce = [Guid]::NewGuid(); SaveSequence = 1 } |
        ConvertTo-Json | Set-Content -LiteralPath $markerConfig -Encoding ascii
} elseif ($Mode -eq 'SessionMarker') {
    # Run A (this probe) saves EmptyWorld as IF-R00-<runId>; run B reloads it in the same appData.
    . (Join-Path $PSScriptRoot 'SE2.MarkerSmoke.ps1')
    $names = @(Copy-SE2SessionMarkerSmokeBuild -ManifestPath $MarkerBuildInfo -ExpectedSource $MarkerSource -GameIdentity $compileIdentity -Destination $deploy)
    $saveName = 'IF-R00-' + $runId
    $sessionFixture = [Guid]::NewGuid()
    $sessionNonce = [Guid]::NewGuid()
    $markerConfig = Join-Path $root 'marker-probe.json'
    New-SE2SessionMarkerProbe -RunId $runId -FixtureId $sessionFixture -Nonce $sessionNonce -SaveName $saveName |
        ConvertTo-Json | Set-Content -LiteralPath $markerConfig -Encoding ascii
} elseif ($PreparedBuild) {
    $prepared = Read-SE2PreparedBuild -RepositoryRoot $repo -RunId $PreparedBuild -ExpectedRevision $sourceRevision -CurrentBuild (Get-SE2BuildInfo -Installation $installation)
    Copy-SE2PreparedBuild -Source $prepared -Destination $deploy
} else {
    Push-Location $repo
    try {
        & $DotNet build $project -c Release "-p:Game2Dir=$($installation.Game2Dir)" -o $build --no-incremental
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
    'Marker' { $arguments += ('-plugins:' + (Join-Path $deploy 'IndustrialFrontier.SE2.MarkerPlaytest.dll')) }
    'SessionMarker' { $arguments += ('-plugins:' + (Join-Path $deploy 'IndustrialFrontier.SE2.SessionMarker.dll')) }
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
# Window close waits, when asked, for a named private observation (SessionMarker run A: its one
# disposable save finished or failed); a hard cap still closes cleanly so evidence is kept.
function Test-SE2CloseReady([string]$Pattern, [DateTimeOffset]$LoadedAt) {
    if (-not $Pattern) { return $true }
    if (([DateTimeOffset]::UtcNow - $LoadedAt).TotalSeconds -ge 100) { return $true }
    $observed = Join-Path $root 'marker-observations.jsonl'
    return (Test-Path -LiteralPath $observed -PathType Leaf) -and
        [bool](Select-String -LiteralPath $observed -Pattern $Pattern -Quiet)
}
# One owned, isolated launch: start, track owned/foreign/report processes, window-close-only
# shutdown for non-Cycle modes, then the crash-report, Steam-relaunch and engine-log checks.
function Invoke-SE2OwnedLaunch {
    param([string[]]$LaunchArguments, [string]$MarkerConfigPath, [string]$ControllerResultName = 'controller-result.json',
        [string]$CloseAfterObservation)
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
    $environmentMode = if ($markerMode) { 'Plain' } else { $Mode }
    Set-SE2PlaytestEnvironment -StartInfo $start -Mode $environmentMode -ConfigPath $config -PluginLogDirectory $pluginLogs -StorageBlock $StorageBlock
    if ($MarkerConfigPath) { $start.EnvironmentVariables['IF_R00_MARKER_CONFIG'] = $MarkerConfigPath }
    $started = [DateTimeOffset]::UtcNow
    $process = [Diagnostics.Process]::Start($start)
    $owned = [Collections.Generic.HashSet[int]]::new()
    $null = $owned.Add($process.Id)
    $foreign = [Collections.Generic.HashSet[int]]::new()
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
                } elseif ($null -eq $closeRequestedAt -and ([DateTimeOffset]::UtcNow - $worldLoadedAt).TotalSeconds -ge 10 -and
                    (Test-SE2CloseReady $CloseAfterObservation $worldLoadedAt)) {
                    $closedWindowCount = [IFWindowClose]::CloseGameWindows($loadedEnginePid)
                    if ($closedWindowCount -gt 0) { $closeRequestedAt = [DateTimeOffset]::UtcNow }
                }
            }
            if ($running.Count -eq 0 -and $process.HasExited -and
                ([DateTimeOffset]::UtcNow - $lastOwnedSeen).TotalSeconds -ge 10) { $loopFinished = $true; break }
            if ([DateTimeOffset]::UtcNow -ge $deadline) { $timedOut = $true; break }
            Start-Sleep -Milliseconds 500
        } while ($true)
    } finally {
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
        [ordered]@{ runId = $runId; mode = $Mode; timedOut = $timedOut; finished = $loopFinished; exitCode = $exitCode
            processId = $process.Id; loadedEnginePid = $loadedEnginePid; worldLoadObserved = ($null -ne $worldLoadedAt); closeWindowCount = $closedWindowCount
            ownedProcessCount = $owned.Count; stoppedProcessCount = $stoppedCount
            foreignProcessCount = $foreign.Count; crashReporterCount = $reporters.Count
            crashReporterImages = @($reporterImages); protectedProcessCount = $protected.Count } | ConvertTo-Json |
            Set-Content -LiteralPath (Join-Path $root $ControllerResultName) -Encoding utf8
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
            (@($foreign) -join ', ') + '). Plugin/isolation arguments were dropped. Those processes were NOT stopped; this is NOT a pass.')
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
    return [pscustomobject]@{ Process = $process; ExitCode = $exitCode; Owned = $owned; StoppedCount = $stoppedCount
        ClosedWindowCount = $closedWindowCount; DriverResult = $driverResult; EnginePid = $enginePid
        GameLog = $gameLog; GameLines = @(Get-Content -LiteralPath $gameLog[0].FullName) }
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
        if (@(Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue).Count) {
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
$launch = Invoke-SE2OwnedLaunch -LaunchArguments $arguments -MarkerConfigPath $(if ($Mode -eq 'Marker') { $markerConfig } else { '' })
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
if ($Mode -eq 'Marker') {
    $observations = Join-Path $root 'marker-observations.jsonl'
    Assert-SE2NoReparseAncestor $observations
    $events = @(Get-Content -LiteralPath $observations -ErrorAction SilentlyContinue | ForEach-Object { ConvertFrom-Json -InputObject $_ })
    $phases = @($events | ForEach-Object { $_.phase })
    $check['markerSourceRevision'] = $MarkerSource
    $check['phases'] = $phases
    $check['closeWindowCount'] = $closedWindowCount
    $check | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'marker-smoke-summary.json') -Encoding utf8
    $firstAttachment = [Array]::IndexOf($phases, 'attachedToServerBuilder')
    if ($exitCode -ne 0 -or -not $cleanEngineShutdown -or $warnings -ne 0 -or $worldLoads -lt 1 -or
        $closedWindowCount -lt 1 -or $stoppedCount -ne 0 -or $protected.Count -ne 0 -or
        $phases.Count -lt 2 -or $phases[0] -cne 'hookInstalled' -or $firstAttachment -lt 1 -or
        @($events | Where-Object { $_.runId -cne $runId -or $_.phase -match 'Failed|Rejected' }).Count) {
        throw 'Marker smoke acceptance failed; inspect the isolated controller, engine log and marker event report.'
    }
    Write-Host "Marker smoke passed: server-builder attachment, world load and clean owned exit for PID $enginePid."
    return
}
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
