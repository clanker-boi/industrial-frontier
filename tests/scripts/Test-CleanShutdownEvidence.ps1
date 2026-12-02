# Regression for the observed normal-disposal path: no Terminate/exit-code log line.
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$collector = Join-Path $repo 'scripts/Collect-SE2Diagnostics.ps1'
$checker = Join-Path $repo 'scripts/Test-SE2LifecycleReport.ps1'
$temp = Join-Path ([IO.Path]::GetTempPath()) ('IF normal shutdown ' + [Guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Path $temp | Out-Null
    $plugin = Join-Path $temp 'lifecycle-1234.log'
    $game = Join-Path $temp 'SpaceEngineers2_261202_000000_000_1234.log'
    $summaryPath = Join-Path $temp 'summary.json'
    $messages = @('Plugin constructed; runtime 9.0.22; PID 1234.', 'Engine callback reached; game assembly 4.0.0.3169.',
        'Shared simulation loaded; reference quote 10 CR.', 'Client session attached.', 'Server candidate attached (authority not verified).',
        'Client session detached.', 'Server candidate detached.', 'Client session attached.',
        'Server candidate attached (authority not verified).', 'Client session detached.', 'Server candidate detached.', 'Plugin disposed.')
    $start = [DateTimeOffset]::Parse('2026-12-02T00:00:00+00:00')
    @(for ($i = 0; $i -lt $messages.Count; $i++) { $start.AddSeconds($i).ToString('O') + ' ' + $messages[$i] }) |
        Set-Content -LiteralPath $plugin -Encoding utf8
    $prefix = @('2026-12-02 00:00:00.000 - Timezone (local - UTC): 0h',
        '2026-12-02 00:00:00.001 - Runtime Framework: .NET 9.0.22',
        '2026-12-02 00:00:00.002 - Running application with arguments: -plugins:IndustrialFrontier.SE2.Plugin.dll',
        '2026-12-02 00:00:00.003 - [Process Tag Added] PluginLoaded')
    $clean = '2026-12-02 00:00:12.000 - [VRAGE_CORE]: Disposing logs and creating termination log.'
    @($prefix + @($clean)) | Set-Content -LiteralPath $game -Encoding utf8
    & $collector -PluginLog $plugin -GameLog $game | Set-Content -LiteralPath $summaryPath -Encoding utf8
    $summary = Get-Content -LiteralPath $summaryPath -Raw | ConvertFrom-Json
    if ($summary.gameLoader.cleanShutdownMarkers -ne 1 -or @($summary.gameLoader.exitCodes).Count -ne 0) {
        throw 'Collector lost the observed clean-disposal marker or fabricated an exit code.'
    }
    $result = & $checker -ReportPath $summaryPath -RequireComplete | ConvertFrom-Json
    if ($result.verdict -ne 'log-sequence-complete' -or $result.gameGateComplete -or $result.authorityVerified) {
        throw 'Normal disposal was rejected or falsely certified the full game gate.'
    }
    Write-Host 'PASS: normal disposal without Terminate marker is accepted as log evidence only.'

    # Neither clean-looking disposal nor exit 0 may mask a crash-report restart.
    @($prefix + @($clean, '2026-12-02 00:00:13.000 - Restarting To Report')) |
        Set-Content -LiteralPath $game -Encoding utf8
    & $collector -PluginLog $plugin -GameLog $game | Set-Content -LiteralPath $summaryPath -Encoding utf8
    $result = & $checker -ReportPath $summaryPath | ConvertFrom-Json
    if ($result.verdict -ne 'incomplete-or-invalid' -or 'diagnostic-restart' -notin $result.failures) {
        throw 'Diagnostic-report restart was accepted.'
    }
    Write-Host 'PASS: report restart cannot masquerade as clean lifecycle evidence.'

    foreach ($ending in @('none', 'duplicate', 'nonzero')) {
        $tail = switch ($ending) {
            'none' { @('2026-12-02 00:00:12.000 - Unrelated final message') }
            'duplicate' { @($clean, $clean) }
            'nonzero' { @($clean, '2026-12-02 00:00:13.000 - [VRageCore] Terminating with exit code -1') }
        }
        @($prefix + $tail) | Set-Content -LiteralPath $game -Encoding utf8
        & $collector -PluginLog $plugin -GameLog $game | Set-Content -LiteralPath $summaryPath -Encoding utf8
        $result = & $checker -ReportPath $summaryPath | ConvertFrom-Json
        if ($result.verdict -ne 'incomplete-or-invalid') { throw "Invalid shutdown evidence accepted: $ending" }
        $rejected = $false
        try { $null = & $checker -ReportPath $summaryPath -RequireComplete } catch { $rejected = $true }
        if (-not $rejected) { throw 'Strict shutdown checking did not fail.' }
    }
    Write-Host 'PASS: absent/duplicate shutdown evidence and nonzero termination still fail closed.'
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
}
