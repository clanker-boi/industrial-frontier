# Select one actual engine PID log, not a bootstrapper or previous session.
# Exports fixed marker names and timestamps only; raw logs stay local.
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
foreach ($name in $markers.Keys) {
    $counts[$name] = @($lines | Where-Object { $_.Contains($markers[$name]) }).Count
}
foreach ($line in $lines) {
    foreach ($name in $markers.Keys) {
        if ($line.Contains($markers[$name])) {
            $timestamp = ($line -split '\s+', 2)[0]
            $parsed = [DateTimeOffset]::MinValue
            if ([DateTimeOffset]::TryParse($timestamp, [ref]$parsed)) {
                $events += [ordered]@{ utc = $parsed.ToUniversalTime().ToString('O'); event = $name }
            }
        }
    }
}
$report = [ordered]@{
    schemaVersion = 1
    capturedUtc = [DateTimeOffset]::UtcNow.ToString('O')
    counts = $counts
    events = $events
    acceptance = 'requires-manual-review'
}
if ($GameLog) {
    $gameLines = @(Get-Content -LiteralPath $GameLog)
    $report['gameLoader'] = [ordered]@{
        loadedTags = @($gameLines | Where-Object { $_ -match '\[Process Tag Added\].*PluginLoaded' }).Count
        notLoadedLines = @($gameLines | Where-Object { $_ -match 'Plugin NOT loaded' }).Count
    }
}
$json = $report | ConvertTo-Json -Depth 8
if ($OutputPath) {
    if (Test-Path -LiteralPath $OutputPath) { throw 'OutputPath already exists; choose a new report file.' }
    $json | Set-Content -LiteralPath $OutputPath -Encoding utf8
}
$json
