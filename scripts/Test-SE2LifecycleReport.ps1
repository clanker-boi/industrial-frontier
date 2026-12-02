# Checks sanitized schema-2 diagnostics only. Does not launch SE2 or certify DEV-001.
param([Parameter(Mandatory)][string]$ReportPath, [switch]$RequireComplete)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
function Assert-Fields($Value, [string[]]$Names) {
    if ($null -eq $Value -or $Value -is [Array]) { throw 'Invalid lifecycle report structure.' }
    foreach ($name in $Names) {
        if ($null -eq $Value.PSObject.Properties[$name]) { throw 'Lifecycle report is missing required fields.' }
    }
}
function Test-Count($Value) { return (($Value -is [int] -or $Value -is [long]) -and $Value -ge 0 -and $Value -le [int]::MaxValue) }
try {
    $file = Get-Item -LiteralPath $ReportPath
    if ($file.PSIsContainer -or $file.Length -gt 2MB) { throw 'Report too large.' }
    $report = Get-Content -LiteralPath $ReportPath -Raw | ConvertFrom-Json
} catch { throw 'Cannot read lifecycle report as bounded JSON; keep raw diagnostics local.' }
Assert-Fields $report @('schemaVersion', 'counts', 'events')
if ($report.schemaVersion -ne 2 -or -not (Test-Count $report.schemaVersion)) { throw 'Unsupported lifecycle report schema.' }
if ($report.events -isnot [Array]) { throw 'Lifecycle report events must be an array.' }
$names = @('constructed', 'engineCallback', 'simulation', 'clientAttached', 'clientDetached',
    'serverAttached', 'serverDetached', 'disposed', 'dispatchFailure', 'probeFailure')
Assert-Fields $report.counts $names
$actual = @{}
foreach ($name in $names) {
    if (-not (Test-Count $report.counts.$name)) { throw 'Invalid lifecycle event count.' }
    $actual[$name] = 0
}
$failures = [Collections.Generic.List[string]]::new()
$startup = @('constructed', 'engineCallback', 'simulation')
$step = 0
$client = $false
$server = $false
$paired = $false
$disposed = $false
$cycles = 0
$previous = [DateTimeOffset]::MinValue
foreach ($entry in $report.events) {
    Assert-Fields $entry @('utc', 'event')
    $name = $entry.event
    if ($name -isnot [string] -or $name -cnotin $names) { throw 'Unknown lifecycle event.' }
    $actual[$name]++
    $stamp = [DateTimeOffset]::MinValue
    # PS 5.1 keeps JSON timestamps as strings; newer PS may deserialize DateTime.
    if ($entry.utc -is [DateTime]) { $stamp = [DateTimeOffset]::new($entry.utc).ToUniversalTime() }
    elseif ($entry.utc -isnot [string] -or -not [DateTimeOffset]::TryParse($entry.utc,
        [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref]$stamp)) {
        $failures.Add('invalid-event-time')
    }
    if ($stamp -lt $previous) { $failures.Add('non-monotonic-events') }
    $previous = $stamp
    if ($disposed) { $failures.Add('event-after-disposal'); continue }
    if ($name -cin $startup) {
        if ($step -ge 3 -or $name -cne $startup[$step]) { $failures.Add('startup-order') }
        else { $step++ }
        continue
    }
    if ($name -cin @('dispatchFailure', 'probeFailure')) { $failures.Add('plugin-failure'); continue }
    if ($step -ne 3) { $failures.Add('session-before-startup') }
    switch -CaseSensitive ($name) {
        'clientAttached' {
            if ($client -or $paired) { $failures.Add('overlapping-session') }
            $client = $true
            if ($server) { $paired = $true }
        }
        'serverAttached' {
            if ($server -or $paired) { $failures.Add('overlapping-session') }
            $server = $true
            if ($client) { $paired = $true }
        }
        'clientDetached' {
            if (-not $client -or -not $paired) { $failures.Add('unpaired-detach') }
            $client = $false
        }
        'serverDetached' {
            if (-not $server -or -not $paired) { $failures.Add('unpaired-detach') }
            $server = $false
        }
        'disposed' {
            $disposed = $true
            if ($client -or $server) { $failures.Add('disposed-with-active-session') }
        }
    }
    if ($paired -and -not $client -and -not $server) { $cycles++; $paired = $false }
}
foreach ($name in $names) {
    if ($report.counts.$name -ne $actual[$name]) { $failures.Add('count-mismatch') }
}
foreach ($name in @('constructed', 'engineCallback', 'simulation', 'disposed')) {
    if ($actual[$name] -ne 1) { $failures.Add('missing-or-duplicate-lifecycle-marker') }
}
if ($cycles -lt 2) { $failures.Add('missing-load-unload-reload-cycle') }
if ($client -or $server) { $failures.Add('session-still-attached') }
$processId = $null
if ($null -eq $report.PSObject.Properties['processId'] -or -not (Test-Count $report.processId) -or $report.processId -eq 0) {
    $failures.Add('missing-process-identity')
} else { $processId = $report.processId }
$runtimeValid = $null -ne $report.PSObject.Properties['runtime'] -and $report.runtime -is [string] -and $report.runtime -match '^\d+\.\d+\.\d+(\.\d+)?$'
if (-not $runtimeValid) { $failures.Add('missing-runtime-identity') }
if ($null -eq $report.PSObject.Properties['gameLoader']) { $failures.Add('missing-paired-game-log') }
else {
    $loader = $report.gameLoader
    Assert-Fields $loader @('pairedProcess', 'runtime', 'loadedTags', 'projectPluginArgument',
        'steamInitializationFailures', 'steamRelaunches', 'exitCodes')
    if ($loader.pairedProcess -isnot [bool] -or -not $loader.pairedProcess) { $failures.Add('missing-paired-game-log') }
    if ($loader.projectPluginArgument -isnot [bool] -or -not $loader.projectPluginArgument -or
        -not (Test-Count $loader.loadedTags) -or $loader.loadedTags -lt 1) { $failures.Add('missing-loader-evidence') }
    if (-not $runtimeValid -or $loader.runtime -cne $report.runtime) { $failures.Add('runtime-mismatch') }
    if (-not (Test-Count $loader.steamInitializationFailures) -or $loader.steamInitializationFailures -ne 0 -or
        -not (Test-Count $loader.steamRelaunches) -or $loader.steamRelaunches -ne 0) { $failures.Add('steam-initialization-or-relaunch') }
    if ($null -ne $loader.PSObject.Properties['diagnosticRestarts'] -and
        (-not (Test-Count $loader.diagnosticRestarts) -or $loader.diagnosticRestarts -ne 0)) {
        $failures.Add('diagnostic-restart')
    }
    $cleanMarker = $false
    if ($null -ne $loader.PSObject.Properties['cleanShutdownMarkers']) {
        if (-not (Test-Count $loader.cleanShutdownMarkers) -or $loader.cleanShutdownMarkers -gt 1) {
            $failures.Add('ambiguous-shutdown-markers')
        } else { $cleanMarker = $loader.cleanShutdownMarkers -eq 1 }
    }
    $validExitMarkers = $loader.exitCodes -is [Array] -and $loader.exitCodes.Count -le 1
    $zeroExitMarker = $false
    if ($validExitMarkers -and $loader.exitCodes.Count -eq 1) {
        $zeroExitMarker = (Test-Count $loader.exitCodes[0]) -and $loader.exitCodes[0] -eq 0
        $validExitMarkers = $zeroExitMarker
    }
    # Normal engine disposal omits the Terminate/exit-code log entry. Accept its
    # final disposal marker, but still require external observation of exit.
    if (-not $validExitMarkers -or (-not $zeroExitMarker -and -not $cleanMarker)) {
        $failures.Add('missing-or-ambiguous-normal-exit')
    }
}
$unique = @($failures | Sort-Object -Unique)
[ordered]@{
    schemaVersion = 1
    diagnosticSchema = 2
    verdict = $(if ($unique.Count -eq 0) { 'log-sequence-complete' } else { 'incomplete-or-invalid' })
    processId = $processId
    completedSessionCycles = $cycles
    failures = $unique
    gameGateComplete = $false
    authorityVerified = $false
    acceptance = 'requires-runtime-observation'
    remaining = @('Confirm actual process exit and no new runtime errors.',
        'Confirm same disposable world was reloaded and isolation held.',
        'Confirm ordinary Steam launch without this plugin still works.')
} | ConvertTo-Json -Depth 5
if ($RequireComplete -and $unique.Count -ne 0) { throw ('Lifecycle evidence is incomplete: ' + ($unique -join ', ')) }
