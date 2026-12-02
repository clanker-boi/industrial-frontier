# Original synthetic evidence fixtures. Never treat these as a retail-game result.
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$verifier = Join-Path $repo 'scripts/Test-SE2LifecycleReport.ps1'
$temp = Join-Path ([IO.Path]::GetTempPath()) ('IF lifecycle checks ' + [Guid]::NewGuid().ToString('N'))
$path = Join-Path $temp 'report.json'
$names = @('constructed', 'engineCallback', 'simulation', 'clientAttached', 'clientDetached',
    'serverAttached', 'serverDetached', 'disposed', 'dispatchFailure', 'probeFailure')
$sequence = @('constructed', 'engineCallback', 'simulation', 'clientAttached', 'serverAttached',
    'clientDetached', 'serverDetached', 'serverAttached', 'clientAttached', 'serverDetached', 'clientDetached', 'disposed')
function Set-Counts($Report) {
    foreach ($name in $names) { $Report.counts[$name] = @($Report.events | Where-Object { $_.event -ceq $name }).Count }
}
function New-Fixture {
    $counts = [ordered]@{}
    $start = [DateTimeOffset]::Parse('2026-12-02T00:00:00+00:00')
    $events = @(for ($i = 0; $i -lt $sequence.Count; $i++) { [ordered]@{ utc = $start.AddSeconds($i).ToString('O'); event = $sequence[$i] } })
    $fixture = [ordered]@{
        schemaVersion = 2; processId = 1234; runtime = '9.0.22'; events = $events; counts = $counts
        gameLoader = [ordered]@{ pairedProcess = $true; runtime = '9.0.22'; loadedTags = 1; projectPluginArgument = $true
            steamInitializationFailures = 0; steamRelaunches = 0; exitCodes = @(0) }
    }
    Set-Counts $fixture
    return $fixture
}
function Invoke-Fixture($Report) {
    $Report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $path -Encoding utf8
    return (& $verifier -ReportPath $path | ConvertFrom-Json)
}
function Assert-Incomplete($Report, [string]$Code) {
    $result = Invoke-Fixture $Report
    if ($result.verdict -ne 'incomplete-or-invalid' -or $Code -notin $result.failures -or $result.gameGateComplete) {
        throw "Evidence regression did not reject: $Code"
    }
}
try {
    New-Item -ItemType Directory -Path $temp | Out-Null
    $r = New-Fixture
    $result = Invoke-Fixture $r
    if ($result.verdict -ne 'log-sequence-complete' -or $result.completedSessionCycles -ne 2 -or $result.gameGateComplete -or $result.authorityVerified) {
        throw 'Valid synthetic sequence was rejected or falsely certified game authority.'
    }
    $null = & $verifier -ReportPath $path -RequireComplete
    Write-Host 'PASS: both client-first and server-first paired cycles; no false game certification.'

    $r = New-Fixture; $r.events = @($r.events[0..2]); Set-Counts $r; $r.Remove('gameLoader')
    Assert-Incomplete $r 'missing-load-unload-reload-cycle'
    $r = New-Fixture; $r.counts.clientAttached = 200
    Assert-Incomplete $r 'count-mismatch'
    $r = New-Fixture; $r.events[1].event = 'clientAttached'; Set-Counts $r
    Assert-Incomplete $r 'session-before-startup'
    $r = New-Fixture; $r.events[4].event = 'clientAttached'; Set-Counts $r
    Assert-Incomplete $r 'overlapping-session'
    $r = New-Fixture; $r.events = @($r.events[0..6]) + @($r.events[11]); Set-Counts $r
    Assert-Incomplete $r 'missing-load-unload-reload-cycle'
    $r = New-Fixture; $r.events[4].utc = '2025-01-01T00:00:00+00:00'
    Assert-Incomplete $r 'non-monotonic-events'
    $r = New-Fixture; $r.events[4].event = 'disposed'; Set-Counts $r
    Assert-Incomplete $r 'event-after-disposal'
    $r = New-Fixture; $r.gameLoader.runtime = '9.0.7'
    Assert-Incomplete $r 'runtime-mismatch'
    $r = New-Fixture; $r.gameLoader.steamRelaunches = 1
    Assert-Incomplete $r 'steam-initialization-or-relaunch'
    $r = New-Fixture; $r.gameLoader.pairedProcess = $false
    Assert-Incomplete $r 'missing-paired-game-log'
    $r = New-Fixture; $r.gameLoader.exitCodes = @(0, 0)
    Assert-Incomplete $r 'missing-or-ambiguous-normal-exit'
    $r = New-Fixture; $r.events[4].event = 'probeFailure'; Set-Counts $r
    Assert-Incomplete $r 'plugin-failure'
    Write-Host 'PASS: partial/reordered/duplicated logs, count mismatch, runtime mismatch, relaunch and ambiguous exit rejected.'

    $requiredFailed = $false
    try { $null = & $verifier -ReportPath $path -RequireComplete } catch { $requiredFailed = $_.Exception.Message -like 'Lifecycle evidence is incomplete:*' }
    if (-not $requiredFailed) { throw 'RequireComplete did not reject incomplete evidence.' }
    $r = New-Fixture; $r.schemaVersion = 999
    $schemaFailed = $false
    try { $null = Invoke-Fixture $r } catch { $schemaFailed = $_.Exception.Message -eq 'Unsupported lifecycle report schema.' }
    if (-not $schemaFailed) { throw 'Unknown diagnostic schema was accepted.' }
    Write-Host 'PASS: strict mode fails incomplete evidence; unknown schemas rejected.'

    # Round-trip the actual collector, not just manually constructed JSON.
    $messages = @('Plugin constructed; runtime 9.0.22; PID 1234.', 'Engine callback reached; game assembly 4.0.0.3169.',
        'Shared simulation loaded; reference quote 10 CR.', 'Client session attached.', 'Server candidate attached (authority not verified).',
        'Client session detached.', 'Server candidate detached.', 'Server candidate attached (authority not verified).',
        'Client session attached.', 'Server candidate detached.', 'Client session detached.', 'Plugin disposed.')
    $r = New-Fixture
    $plugin = Join-Path $temp 'lifecycle-1234.log'
    @(for ($i = 0; $i -lt $messages.Count; $i++) { $r.events[$i].utc + ' ' + $messages[$i] }) | Set-Content -LiteralPath $plugin -Encoding utf8
    $game = Join-Path $temp 'SpaceEngineers2_261202_000000_000_1234.log'
    @('2026-12-02 00:00:00.000 - Timezone (local - UTC): 0h',
        '2026-12-02 00:00:00.001 - Runtime Framework: .NET 9.0.22',
        '2026-12-02 00:00:00.002 - Running application with arguments: -plugins:IndustrialFrontier.SE2.Plugin.dll',
        '2026-12-02 00:00:00.003 - [Process Tag Added] PluginLoaded',
        '2026-12-02 00:00:12.000 - [VRageCore] Terminating with exit code 0') | Set-Content -LiteralPath $game -Encoding utf8
    & (Join-Path $repo 'scripts/Collect-SE2Diagnostics.ps1') -PluginLog $plugin -GameLog $game | Set-Content -LiteralPath $path -Encoding utf8
    $roundtrip = & $verifier -ReportPath $path -RequireComplete | ConvertFrom-Json
    if ($roundtrip.verdict -ne 'log-sequence-complete') { throw 'Collector/verifier round-trip failed.' }
    Write-Host 'PASS: actual schema-2 collector output interoperates with evidence verifier.'
} finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force } }
