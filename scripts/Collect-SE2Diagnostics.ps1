# Sanitized evidence for one process. A game log must match PID and time interval.
param([Parameter(Mandatory)][string]$PluginLog, [string]$GameLog, [string]$OutputPath)
$ErrorActionPreference = 'Stop'
$lines = @(Get-Content -LiteralPath $PluginLog)
$markers = [ordered]@{
    constructed = 'Plugin constructed;'
    engineCallback = 'Engine callback reached;'
    simulation = 'Shared simulation loaded;'
    clientAttached = 'Client session attached.'
    clientDetached = 'Client session detached.'
    serverAttached = 'Server candidate attached (authority not verified).'
    serverDetached = 'Server candidate detached.'
    disposed = 'Plugin disposed.'
    dispatchFailure = 'Dispatch failed:'
    probeFailure = 'Session probe failed:'
}
$events = @()
$counts = [ordered]@{}
foreach ($name in $markers.Keys) { $counts[$name] = 0 }
$constructors = @()
foreach ($line in $lines) {
    $parts = $line -split '\s+', 2
    $parsed = [DateTimeOffset]::MinValue
    if ($parts.Count -ne 2 -or -not [DateTimeOffset]::TryParse($parts[0], [ref]$parsed)) { continue }
    foreach ($name in $markers.Keys) {
        if ($parts[1].StartsWith($markers[$name], [StringComparison]::Ordinal)) {
            $counts[$name]++
            $events += [ordered]@{ utc = $parsed.ToUniversalTime().ToString('O'); event = $name }
        }
    }
    if ($parts[1] -match '^Plugin constructed; runtime ([0-9.]+); PID ([0-9]+)\.$') {
        $constructors += [pscustomobject]@{ utc = $parsed; runtime = $Matches[1]; processId = [int]$Matches[2] }
    }
}
$report = [ordered]@{
    schemaVersion = 2
    capturedUtc = [DateTimeOffset]::UtcNow.ToString('O')
    counts = $counts
    events = $events
    acceptance = 'requires-manual-review'
}
if ($constructors.Count -eq 1) {
    $report['processId'] = $constructors[0].processId
    $report['runtime'] = $constructors[0].runtime
}
if ($GameLog) {
    if ($constructors.Count -ne 1) { throw 'Pairing needs exactly one plugin construction event; PID reuse or malformed log is ambiguous.' }
    $gameName = Split-Path $GameLog -Leaf
    if ($gameName -notmatch '^SpaceEngineers2_\d{6}_\d{6}_\d{3}_(\d+)\.log$') {
        throw 'Expected the main PID-specific game log, not a render/stats log.'
    }
    if ([int]$Matches[1] -ne $constructors[0].processId) { throw 'Plugin/game log PID mismatch.' }
    $gameLines = @(Get-Content -LiteralPath $GameLog)
    $culture = [Globalization.CultureInfo]::InvariantCulture
    $offsetLines = @($gameLines | Where-Object { $_ -match 'Timezone \(local - UTC\): ([+-]?\d+(?:\.\d+)?)h' })
    if ($offsetLines.Count -eq 0) { throw 'Game timezone header missing; cannot establish timestamp pairing.' }
    $null = $offsetLines[0] -match 'Timezone \(local - UTC\): ([+-]?\d+(?:\.\d+)?)h'
    $offset = [TimeSpan]::FromHours([double]::Parse($Matches[1], $culture))
    $firstTime = $null
    $lastTime = $null
    foreach ($line in $gameLines) {
        if ($line -match '^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}) - ') {
            $local = [DateTime]::MinValue
            if ([DateTime]::TryParseExact($Matches[1], 'yyyy-MM-dd HH:mm:ss.fff', $culture,
                    [Globalization.DateTimeStyles]::None, [ref]$local)) {
                $time = [DateTimeOffset]::new($local, $offset).ToUniversalTime()
                if ($null -eq $firstTime -or $time -lt $firstTime) { $firstTime = $time }
                if ($null -eq $lastTime -or $time -gt $lastTime) { $lastTime = $time }
            }
        }
    }
    if ($null -eq $firstTime) { throw 'Game timestamp interval missing.' }
    $constructed = $constructors[0].utc.ToUniversalTime()
    if ($constructed -lt $firstTime.AddSeconds(-2) -or $constructed -gt $lastTime.AddSeconds(2)) {
        throw 'Plugin/game log timestamp interval mismatch; possible PID reuse.'
    }
    $runtimeLine = @($gameLines | Where-Object { $_ -match 'Runtime Framework: \.NET ([0-9.]+)' } | Select-Object -First 1)
    $runtime = $null
    if ($runtimeLine.Count) { $null = $runtimeLine[0] -match 'Runtime Framework: \.NET ([0-9.]+)'; $runtime = $Matches[1] }
    $exitCodes = @($gameLines | ForEach-Object {
        if ($_ -match '\[VRageCore\] Terminating with exit code (-?\d+)') { [int]$Matches[1] }
    })
    $report['gameLoader'] = [ordered]@{
        pairedProcess = $true
        runtime = $runtime
        loadedTags = @($gameLines | Where-Object { $_ -match '\[Process Tag Added\].*PluginLoaded' }).Count
        projectPluginArgument = [bool]@($gameLines | Where-Object {
            $_ -match 'Running application with arguments:.*IndustrialFrontier\.SE2\.Plugin\.dll'
        })
        steamInitializationFailures = @($gameLines | Where-Object { $_ -match 'SteamAPI\.InitEx failed with result' }).Count
        steamRelaunches = @($gameLines | Where-Object { $_ -match 'Game not started through steam\. Closing it and asking steam to start it\.' }).Count
        # Normal shutdown observed by the local agent omits the Terminate marker.
        # These remain log observations, not proof of the actual process exit.
        cleanShutdownMarkers = @($gameLines | Where-Object {
            $_.Contains('[VRAGE_CORE]: Disposing logs and creating termination log.')
        }).Count
        diagnosticRestarts = @($gameLines | Where-Object { $_.Contains('Restarting To Report') }).Count
        exitCodes = $exitCodes
    }
}
$json = $report | ConvertTo-Json -Depth 8
if ($OutputPath) {
    if (Test-Path -LiteralPath $OutputPath) { throw 'OutputPath already exists; choose a new report file.' }
    $json | Set-Content -LiteralPath $OutputPath -Encoding utf8
}
$json
