# Optional retail-only fixture. Own hidden process, fresh data, no UI automation.
param(
    [string]$Game2Dir = $env:SE2_GAME2_DIR,
    [string]$SteamDir,
    [string]$DotNet = 'dotnet',
    [ValidateRange(30, 600)][int]$TimeoutSeconds = 180,
    [switch]$Run,
    [switch]$AllowExistingInstances
)
. (Join-Path $PSScriptRoot 'SE2.Common.ps1')
$repo = Split-Path $PSScriptRoot -Parent
if ($env:OS -ne 'Windows_NT') { throw 'The retail lifecycle fixture requires Windows.' }
$installation = Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir
$runId = [Guid]::NewGuid().ToString('N')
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
[ordered]@{ runId = $runId; appDataPath = $appData; resultPath = $resultPath; timeoutSeconds = $driverTimeoutSeconds } |
    ConvertTo-Json | Set-Content -LiteralPath $config -Encoding utf8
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
$buildInfo['testKind'] = 'isolated-empty-world-lifecycle'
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
$arguments = @('-allowMultiple', '-hiddenWindow', '-nosplash', '-windowed', '-forceDisableCrashReporting', '-startContent:EmptyWorld',
    ('-appData:' + $appData), ('-plugins:' + $plugin + ';' + $driver))
if (@($arguments | Where-Object { $_.Contains('"') }).Count) { throw 'Unexpected quote in launch arguments.' }
$start = [Diagnostics.ProcessStartInfo]::new()
$start.FileName = Join-Path $installation.Game2Dir 'SpaceEngineers2.exe'
$start.WorkingDirectory = $root
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
$start.Arguments = ($arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
$start.EnvironmentVariables['SteamAppId'] = '1133870'
$start.EnvironmentVariables['SteamGameId'] = '1133870'
$start.EnvironmentVariables['IF_R00_PLAYTEST_CONFIG'] = $config
$start.EnvironmentVariables['IF_R00_LOG_DIR'] = $pluginLogs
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
        if ($remaining.Count) { $null = $process.WaitForExit(15000) }
    }
    if ($process.HasExited) { $exitCode = $process.ExitCode }
    [ordered]@{ runId = $runId; timedOut = $timedOut; finished = $loopFinished; exitCode = $exitCode;
        ownedProcessCount = $owned.Count; stoppedProcessCount = $stoppedCount;
        foreignProcessCount = $foreign.Count; crashReporterCount = $reporters.Count;
        crashReporterImages = @($reporterImages); protectedProcessCount = $protected.Count } | ConvertTo-Json |
        Set-Content -LiteralPath (Join-Path $root 'controller-result.json') -Encoding utf8
}
if ($timedOut) { throw 'Owned test process timed out and was stopped. This is NOT a clean-shutdown pass.' }
$isolatedLogs = Join-Path $appData 'Temp/Logs'
$reportRestartLogged = @(Get-ChildItem -LiteralPath $isolatedLogs -Filter 'SpaceEngineers2_*.log' -File -ErrorAction SilentlyContinue |
    Select-String -SimpleMatch 'Restarting To Report' -List).Count
if ($reportRestartLogged -or $reporters.Count) {
    throw ("Owned process exited through the crash/diagnostic report path (logged: $reportRestartLogged, " +
        "report sender PIDs stopped: " + (@($reporters) -join ', ') + ' image: ' + (@($reporterImages) -join ', ') +
        '). This is NOT a pass; inspect the first logged warning in the isolated engine log.')
}
$relaunchLogged = @(Get-ChildItem -LiteralPath (Join-Path $appData 'Temp/Logs') -Filter 'SpaceEngineers2_*.log' -File -ErrorAction SilentlyContinue |
    Select-String -SimpleMatch 'Game not started through steam. Closing it and asking steam to start it.' -List).Count
if ($relaunchLogged -or $foreign.Count) {
    throw ("Steam relaunch suspected (logged: $relaunchLogged, new unowned SpaceEngineers2 PIDs: " +
        (@($foreign) -join ', ') + '). Plugin/isolation arguments were dropped. Those processes were NOT stopped; ' +
        'this is NOT a pass.')
}
if ($null -eq $driverResult) { throw 'Owned process exited without a driver result; inspect its isolated logs.' }
$enginePid = [int]$driverResult.processId
if (-not $owned.Contains($enginePid) -or $protected -contains $enginePid) { throw 'Driver PID is not an owned test process.' }
$log = Join-Path $pluginLogs ('lifecycle-' + $enginePid + '.log')
$gameLog = @(Get-ChildItem -LiteralPath (Join-Path $appData 'Temp/Logs') -Filter ('SpaceEngineers2_*_' + $enginePid + '.log') -File)
if ($gameLog.Count -ne 1) { throw 'One matching isolated engine log is required.' }
$summaryJson = & (Join-Path $PSScriptRoot 'Collect-SE2Diagnostics.ps1') -PluginLog $log -GameLog $gameLog[0].FullName
$summaryJson | Set-Content -LiteralPath (Join-Path $root 'lifecycle-summary.json') -Encoding utf8
$summary = $summaryJson | ConvertFrom-Json
$counts = $summary.counts
# A clean exit logs no "Terminating with exit code" line (that is the Terminate path); require the
# engine's final disposal line instead, together with the observed process exit code 0.
$cleanEngineShutdown = [bool](Select-String -LiteralPath $gameLog[0].FullName -SimpleMatch -Quiet `
    '[VRAGE_CORE]: Disposing logs and creating termination log.')
if ($exitCode -ne 0 -or -not $driverResult.completed -or -not $driverResult.disposed -or $driverResult.failureType -or
    $counts.clientAttached -ne 2 -or $counts.clientDetached -ne 2 -or
    $counts.serverAttached -ne 2 -or $counts.serverDetached -ne 2 -or $counts.disposed -ne 1 -or
    $counts.engineCallback -ne 1 -or $counts.simulation -ne 1 -or
    $counts.dispatchFailure -ne 0 -or $counts.probeFailure -ne 0 -or
    $summary.gameLoader.steamRelaunches -ne 0 -or $summary.gameLoader.steamInitializationFailures -ne 0 -or
    -not $summary.gameLoader.projectPluginArgument -or -not $cleanEngineShutdown -or
    @($summary.gameLoader.exitCodes | Where-Object { $_ -ne 0 }).Count -ne 0) {
    throw 'Unattended lifecycle acceptance failed; inspect only this test directory.'
}
Write-Host "Unattended lifecycle checks passed for owned PID $enginePid. Menu/UI and authority remain separate checks."
