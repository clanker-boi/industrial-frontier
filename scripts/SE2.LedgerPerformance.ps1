# Parse the same built-in EmptyWorld transition and successful first local save for both conditions.
function Get-SE2LedgerPerformanceNative {
    param([string[]]$GameLines)
    $loads = @($GameLines | Select-String -Pattern 'LOADING_TIME_FULL\|WorldTransitionToGame\|([\d.]+)\s*$')
    $content = @($GameLines | Where-Object { $_ -match 'Loading save \$Content:EmptyWorld - version:' })
    $bad = @($GameLines | Where-Object { $_ -match 'Loading of save .* ended with exception' })
    $start = @($GameLines | Select-String -Pattern '^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3}).*\[Saving\] Starting save\s*$')
    $finish = @($GameLines | Select-String -Pattern '^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3}).*\[Saving\] Finished save .+: Success\s*$')
    if ($start.Count -ne 1 -or $finish.Count -ne 1 -or $loads.Count -ne 1 -or $content.Count -ne 1 -or $bad.Count) { return $null }
    $culture = [Globalization.CultureInfo]::InvariantCulture
    $from = [datetime]::MinValue; $to = [datetime]::MinValue; $loadMs = [double]0
    $format = 'yyyy-MM-dd HH:mm:ss.fff'
    if (-not [datetime]::TryParseExact($start[0].Matches[0].Groups[1].Value, $format, $culture, 'None', [ref]$from) -or
        -not [datetime]::TryParseExact($finish[0].Matches[0].Groups[1].Value, $format, $culture, 'None', [ref]$to) -or
        -not [double]::TryParse($loads[0].Matches[0].Groups[1].Value, [Globalization.NumberStyles]::AllowDecimalPoint, $culture, [ref]$loadMs) -or
        $loadMs -le 0 -or $to -le $from) { return $null }
    return [pscustomobject]@{ transitionMs = $loadMs; initialLocalSaveMs = ($to - $from).TotalMilliseconds }
}

# Process metrics are an external apples-to-apples proxy, scoped to one owned engine PID.
function Get-SE2LedgerPerformanceProcess {
    param([object[]]$Samples, [DateTimeOffset]$From, [DateTimeOffset]$To)
    $within = @($Samples | Where-Object { [DateTimeOffset]$_.utc -ge $From -and [DateTimeOffset]$_.utc -le $To })
    if ($within.Count -lt 5) { return $null }
    $wall = ([DateTimeOffset]$within[-1].utc - [DateTimeOffset]$within[0].utc).TotalSeconds
    $cpu = $within[-1].cpuSeconds - $within[0].cpuSeconds
    if ($wall -le 0 -or $cpu -lt 0) { return $null }
    return [pscustomobject]@{ samples = $within.Count; seconds = $wall; cpuSeconds = $cpu
        singleCorePercent = 100.0 * $cpu / $wall
        peakWorkingSetMiB = ($within | ForEach-Object { $_.workingSetBytes } | Measure-Object -Maximum).Maximum / 1MB }
}

function Test-SE2LedgerPerformance {
    param([object[]]$Events, [string]$RunId, $Check, [switch]$Enabled)
    $failures = New-Object 'Collections.Generic.List[string]'
    foreach ($failure in @(Get-SE2LedgerLaunchFailures -Check $Check -Events $Events -RunId $RunId -NoPlugins:(-not $Enabled))) {
        $failures.Add($failure)
    }
    if ($null -eq $Check.performanceNative) { $failures.Add('missingComparableNativeTiming') }
    if ($Check.focusSamples -le 0 -or -not (Test-SE2False $Check.focusViolation)) { $failures.Add('performanceFocus') }
    $windows = @($Events | Where-Object { $_.phase -ceq 'perfWindow' })
    $process = [ordered]@{}
    if ($Enabled) {
        $loaded = @($Events | Where-Object { $_.phase -ceq 'pluginLoaded' })
        $done = @($Events | Where-Object { $_.phase -ceq 'perfDone' })
        $disposed = @($Events | Where-Object { $_.phase -ceq 'perfDisposed' })
        $init = @($Events | Where-Object { $_.phase -ceq 'ledgerInit' })
        $captures = @($Events | Where-Object { $_.phase -ceq 'captureCalled' -and $_.mode -ceq 'Uninitialized' -and $_.bytes -eq 0 })
        if ($loaded.Count -ne 1 -or -not (Test-SE2True $loaded[0].perf) -or $Check.addedPluginArguments -ne 1 -or
            $Check.pluginLoadedTags -lt 1 -or $init.Count -ne 1 -or $init[0].status -cne 'Missing' -or $captures.Count -lt 1) { $failures.Add('performanceFixture') }
        if ((@($windows | ForEach-Object { $_.window }) -join ',') -cne 'idle,open' -or $done.Count -ne 1 -or $disposed.Count -ne 1 -or
            -not (Test-SE2True $disposed[0].succeeded)) { $failures.Add('performanceWindows') }
        foreach ($window in $windows) {
            if ($null -ne $window.errorType -or $window.seconds -lt 10 -or $window.updateFrameDelta -lt 10 -or
                $window.mode -cne 'Active' -or $window.revision -ne 0 -or $window.panelOpen -ne ($window.window -ceq 'open')) { $failures.Add('performanceWindow-' + $window.window) }
            $process[$window.window] = Get-SE2LedgerPerformanceProcess -Samples $Check.performanceSamples -From $window.startUtc -To $window.endUtc
            if ($null -eq $process[$window.window]) { $failures.Add('performanceProcess-' + $window.window) }
        }
        foreach ($event in @($Events | Where-Object { $_.phase -ceq 'perfFailed' })) { $failures.Add("$($event.stage):$($event.errorType)") }
    } else {
        if ($Check.addedPluginArguments -ne 0 -or -not (Test-SE2True $Check.modAbsentSave)) { $failures.Add('performanceNoPlugins') }
        $off = @($Check.performanceSamples | Where-Object { $_.seconds -ge 3 -and $_.seconds -le 13 })
        if ($off.Count -ge 2) { $process['off'] = Get-SE2LedgerPerformanceProcess $off $off[0].utc $off[-1].utc }
        if (-not $process.Contains('off') -or $null -eq $process.off) { $failures.Add('performanceProcess-off') }
    }
    return [pscustomobject]@{ failures = @($failures); native = $Check.performanceNative; process = $process; windows = $windows }
}
