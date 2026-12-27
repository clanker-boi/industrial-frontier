# After a launch was stopped: look again, for a short bounded time, for a game process of this same run and stop only that.
# A stop can land while the launcher is starting the engine, before the runner's loop has seen that child.
# A process belongs to this run when it is the launcher itself, a child the launcher started while it was alive, a child of
# such a process, or when this run's own -appData path is on its command line. Any other SpaceEngineers2 process is never
# touched. If one is left, or one of ours survives, the cleanup is not verified and the runner must fail.

# Pure. Processes: ProcessId, ParentProcessId, CreationDate, CommandLine. A missing launcher start time ties nothing by PID.
function Split-SE2RunProcesses {
    param([object[]]$Processes, [int]$LauncherPid, $LauncherStart, $LauncherExit, [string]$AppData, [int[]]$Protected = @())
    $rows = @($Processes | Where-Object { $_ -and $Protected -notcontains [int]$_.ProcessId })
    $tied = @{}
    $argument = '-appData:' + $AppData
    foreach ($row in $rows) {
        $line = [string]$row.CommandLine
        $at = $(if ($AppData) { $line.IndexOf($argument, [StringComparison]::OrdinalIgnoreCase) } else { -1 })
        # The whole path only: ...\appdata must not match ...\appdata-2 or ...\appdata\x.
        if ($at -ge 0 -and ($at + $argument.Length -eq $line.Length -or '" '.IndexOf($line[$at + $argument.Length]) -ge 0)) { $tied[[int]$row.ProcessId] = $row; continue }
        if ($null -eq $LauncherStart -or $null -eq $row.CreationDate) { continue }
        $born = ([DateTime]$row.CreationDate).ToUniversalTime()
        $from = ([DateTime]$LauncherStart).ToUniversalTime()
        # CIM times are cut to microseconds, so allow a millisecond.
        if ([int]$row.ProcessId -eq $LauncherPid) {
            if ([Math]::Abs(($born - $from).TotalMilliseconds) -le 1) { $tied[[int]$row.ProcessId] = $row }
        } elseif ([int]$row.ParentProcessId -eq $LauncherPid -and $born -ge $from.AddMilliseconds(-1) -and
            ($null -eq $LauncherExit -or $born -le ([DateTime]$LauncherExit).ToUniversalTime().AddMilliseconds(1))) { $tied[[int]$row.ProcessId] = $row }
    }
    do {
        $more = @($rows | Where-Object { -not $tied.ContainsKey([int]$_.ProcessId) -and $tied.ContainsKey([int]$_.ParentProcessId) -and
            $null -ne $_.CreationDate -and $null -ne $tied[[int]$_.ParentProcessId].CreationDate -and $_.CreationDate -ge $tied[[int]$_.ParentProcessId].CreationDate })
        foreach ($row in $more) { $tied[[int]$row.ProcessId] = $row }
    } while ($more.Count)
    return @{ tied = @($tied.Values); other = @($rows | Where-Object { -not $tied.ContainsKey([int]$_.ProcessId) }) }
}

# Stops one listed process, only while the PID still names the process that was listed (same start time).
function Stop-SE2ListedProcess {
    param($Row)
    try {
        $live = Get-Process -Id $Row.ProcessId -ErrorAction Stop
        if ([Math]::Abs(($live.StartTime.ToUniversalTime() - ([DateTime]$Row.CreationDate).ToUniversalTime()).TotalMilliseconds) -le 1) { $live.Kill() }
    } catch { }
}

# Looks until no process of this run was seen for QuietSeconds, at most MaxSeconds. Launcher: the started Process object.
# Protected: game processes that ran before the launch; they are neither touched nor counted.
function Stop-SE2LateProcesses {
    param($Launcher, [Parameter(Mandatory)][string]$AppData, [int[]]$Protected = @(), [double]$QuietSeconds = 3, [double]$MaxSeconds = 20,
        [scriptblock]$List = { Get-CimInstance Win32_Process -Filter "Name LIKE 'SpaceEngineers2%'" -ErrorAction Stop },
        [scriptblock]$Stop = { param($Row) Stop-SE2ListedProcess $Row })
    $stopped = [Collections.Generic.HashSet[int]]::new()
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $lastSeen = 0.0
    while ($true) {
        $failure = $null; $split = @{ tied = @(); other = @() }
        $began = $null; $ended = $null
        try { $began = $Launcher.StartTime } catch { }
        try { if ($Launcher.HasExited) { $ended = $Launcher.ExitTime } } catch { }
        try { $split = Split-SE2RunProcesses @(& $List) ([int]$Launcher.Id) $began $ended $AppData $Protected } catch { $failure = $_.Exception.GetType().Name }
        foreach ($row in $split.tied) { $null = $stopped.Add([int]$row.ProcessId); & $Stop $row }
        $now = $clock.Elapsed.TotalSeconds
        if ($split.tied.Count -or $failure) { $lastSeen = $now }
        if ($now - $lastSeen -ge $QuietSeconds -or $now -ge $MaxSeconds) { break }
        Start-Sleep -Milliseconds 200
    }
    return @{ verified = (-not $failure -and -not $split.tied.Count -and -not $split.other.Count); foundPids = @($stopped)
        ownedLeft = @($split.tied | ForEach-Object { [int]$_.ProcessId }); foreignLeft = @($split.other | ForEach-Object { [int]$_.ProcessId }); error = $failure }
}

# $null when the cleanup is verified, otherwise the failure the runner must end with.
function Get-SE2CleanupFailure {
    param($Sweep)
    if ($null -eq $Sweep -or $Sweep.verified) { return $null }
    $why = @()
    if ($Sweep.error) { $why += 'the process list could not be read (' + $Sweep.error + ')' }
    if (@($Sweep.ownedLeft).Count) { $why += 'a game process of this run is still running (PID ' + (@($Sweep.ownedLeft) -join ', ') + ')' }
    if (@($Sweep.foreignLeft).Count) { $why += 'a SpaceEngineers2 process that cannot be tied to this run is running and was NOT touched (PID ' + (@($Sweep.foreignLeft) -join ', ') + ')' }
    return ('CLEANUP FAILED after stopping the launch: ' + ($why -join '; ') + '. Check it by hand; this is NOT a clean stop.')
}
