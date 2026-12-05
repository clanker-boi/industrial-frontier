#requires -Version 7.0
# Published-byte station exchange checks (R01 E7). Fake port containers only; no checkout, SE2 or user save.
param([string]$ArtifactDir = $PSScriptRoot, [string]$DotNet = 'dotnet')
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$dll = Join-Path (Resolve-Path -LiteralPath $ArtifactDir).Path 'IndustrialFrontier.Workbench.dll'
$dotnetPath = (Get-Command $DotNet -CommandType Application | Select-Object -First 1).Source
$temp = Join-Path ([IO.Path]::GetTempPath()) ('Station exchange verification ' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp | Out-Null
function Assert-Exchange([bool]$Condition, [string]$Reason) { if (-not $Condition) { throw $Reason } }
function Invoke-Exchange([string[]]$Commands = @(), [switch]$Demo) {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $dotnetPath; $start.WorkingDirectory = $temp; $start.UseShellExecute = $false
    $start.RedirectStandardInput = $true; $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    $start.ArgumentList.Add($dll)
    $start.ArgumentList.Add($(if ($Demo) { '--exchange-demo' } else { '--exchange' }))
    $process = [Diagnostics.Process]::new(); $process.StartInfo = $start
    try {
        $null = $process.Start()
        $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
        foreach ($command in $Commands) { $process.StandardInput.WriteLine($command) }
        $process.StandardInput.Close()
        if (-not $process.WaitForExit(30000)) { $process.Kill($true); $process.WaitForExit(); throw 'Exchange CLI timed out.' }
        $output = $stdout.GetAwaiter().GetResult(); $errors = $stderr.GetAwaiter().GetResult()
        Assert-Exchange ($process.ExitCode -eq 0 -and [string]::IsNullOrWhiteSpace($errors)) "Exchange CLI failed: $output $errors"
        return $output
    } finally { $process.Dispose() }
}
function Read-Exchange([string]$Name) {
    $envelope = Get-Content -LiteralPath (Join-Path $temp $Name) -Raw | ConvertFrom-Json
    Assert-Exchange ($envelope.Kind -ceq 'industrial-frontier-station-exchange-preview' -and $envelope.Version -eq 1) 'Wrong exchange save format.'
    return $envelope.State
}
function Get-Money($State) {
    $money = [decimal]$State.Market.Credits
    foreach ($station in $State.Market.Stations) { $money += [decimal]$station.Credits }
    # ConvertFrom-Json may read amounts as doubles; credits are whole cents, so compare at cents.
    return [decimal]::Round($money, 2)
}
function Get-Goods($State) {
    $goods = [long]$State.Hold + [long]$State.Market.Consumed
    foreach ($port in $State.Ports) { $goods += [long]$port.Units }
    foreach ($station in $State.Market.Stations) { $goods += [long]$station.Stock }
    return $goods
}
function Get-Receipts($State) { if ($null -ne $State.Receipts) { $State.Receipts } }  # callers wrap in @()
function Same-Exchange($Left, $Right) { return (($Left | ConvertTo-Json -Depth 30 -Compress) -ceq ($Right | ConvertTo-Json -Depth 30 -Compress)) }
try {
    $demo = Invoke-Exchange -Demo
    Assert-Exchange ($demo.Contains('EXCHANGE DEMO PASS')) 'Published exchange demo failed.'
    Write-Host 'PASS: published exchange demo (buy, haul, clock, sell, reload, replay, limit guard).'

    $buy = '0c7e9f2a-6b1d-4e53-a8f4-2d9b7c31e605'
    $sell = '9b42d6e1-3f8a-4c07-b5e2-71a0c4d98f36'
    $out = Invoke-Exchange @('board', 'quote buy quarry 20', "buy quarry 20 id=$buy", 'withdraw quarry 20', 'haul quarry foundry 20',
        'wait 240', 'deposit foundry 20', 'quote sell foundry 20', "sell foundry 20 id=$sell", 'receipts', 'save route save.json', 'quit')
    Assert-Exchange ($out.Contains('Glut') -and $out.Contains('Shortage') -and $out.Contains('HAUL buy 20') -and
        $out.Contains('SOLD 20 to Foundry Exchange')) 'Board, haul estimate or receipt text missing.'
    $route = Read-Exchange 'route save.json'
    $receipts = @(Get-Receipts $route)
    Assert-Exchange ($receipts.Count -eq 2 -and $route.Revision -eq 3 -and $route.Market.Tick -eq 4 -and $route.ElapsedMilliseconds -eq 240000 -and
        $route.Hold -eq 0 -and $route.Market.Credits -gt 1000 -and -not $route.Quarantined) 'Route did not buy, haul and sell through the ports.'
    Assert-Exchange ($receipts[0].Order.Side -ceq 'Buy' -and $receipts[0].BeforeUnits -eq 0 -and $receipts[0].AfterUnits -eq 20 -and
        $receipts[1].Order.Side -ceq 'Sell' -and $receipts[1].BeforeUnits -eq 20 -and $receipts[1].AfterUnits -eq 0 -and
        $receipts[1].Tick -eq 4 -and $receipts[1].Outcome -ceq 'Applied') 'Receipts do not witness the exact port deltas.'
    Assert-Exchange ((Get-Money $route) -eq 21000 -and (Get-Goods $route) -eq 340) 'Route created or destroyed credits or goods.'
    $out = Invoke-Exchange @('load route save.json', "replay $sell", 'replay 9b42d6e1', "sell foundry 19 id=$sell", 'save replay.json', 'quit')
    Assert-Exchange (([regex]::Matches($out, 'REPLAY r3 ')).Count -eq 2) 'Replay by full ID or receipt prefix did not return the receipt.'
    Assert-Exchange (Same-Exchange $route (Read-Exchange 'replay.json')) 'Replay or conflicting reuse after process restart changed state.'
    $out = Invoke-Exchange @('buy quarry 1 id=aaaaaaaa-0000-4000-8000-000000000001', 'buy quarry 1 id=aaaaaaaa-0000-4000-8000-000000000002',
        'replay aaaaaaaa', 'replay aaaaaaaa-0000-4000-8000-000000000001', 'replay 0123', 'replay xyz', 'save prefix.json', 'quit')
    Assert-Exchange ($out.Contains('prefix is ambiguous') -and $out.Contains('REPLAY r1 ') -and $out.Contains('No station receipt') -and
        $out.Contains('at least 4 hex digits') -and (Read-Exchange 'prefix.json').Revision -eq 2) 'Ambiguous, unknown or malformed replay prefix was not refused.'
    Write-Host 'PASS: port buy -> haul -> port sell, exact deltas, conservation, disk/process replay and conflict refusal.'

    $null = Invoke-Exchange @('buy quarry 20', 'sell quarry 20', 'save round trip.json', 'quit')
    $roundTrip = Read-Exchange 'round trip.json'
    Assert-Exchange ($roundTrip.Market.Credits -lt 1000 -and $roundTrip.Market.Stations[0].Stock -eq 300 -and
        @(Get-Receipts $roundTrip).Count -eq 2) 'Same-station round trip did not lose the spread.'
    Write-Host 'PASS: an immediate round trip at one station loses the spread.'

    $out = Invoke-Exchange @('sell quarry 1', 'buy quarry 20 limit=0.01', 'sell foundry 5 limit=1.00 expect=3', 'buy quarry 10001',
        'buy nowhere 1', 'withdraw quarry 1', 'deposit foundry 1', 'wait -1', 'buy quarry 0', 'save rejected.json', 'quit')
    foreach ($reason in @('insufficient units', 'above your limit', 'changed since it was observed', 'Trade quantity must be',
            'Unknown station', 'Port holds fewer', 'Hold has fewer', 'Seconds must be', 'Units must be positive')) {
        Assert-Exchange ($out.Contains("REJECTED: ") -and $out.Contains($reason)) "Expected refusal missing: $reason"
    }
    $rejected = Read-Exchange 'rejected.json'
    Assert-Exchange ($rejected.Revision -eq 0 -and $rejected.Market.Credits -eq 1000 -and $rejected.Hold -eq 0 -and
        @(Get-Receipts $rejected).Count -eq 0 -and $null -eq $rejected.Receipts) 'A refused order or move changed state.'
    Write-Host 'PASS: insufficient port units, crossed limit, stale port quantity, bounds and unknown station refusals change nothing.'

    $out = Invoke-Exchange @('buy quarry 10', 'fault conveyor 1', 'sell quarry 10', 'buy quarry 1', 'wait 600', 'save uncertain.json', 'quit')
    Assert-Exchange ($out.Contains('UNCERTAIN') -and $out.Contains('Ledger quarantined')) 'Uncertain effect was not reported.'
    $uncertain = Read-Exchange 'uncertain.json'
    $last = @(Get-Receipts $uncertain)[-1]
    Assert-Exchange ($uncertain.Quarantined -and $last.Outcome -ceq 'Uncertain' -and $null -eq $last.AfterUnits -and
        $uncertain.Market.Stations[0].Stock -eq 290 -and $uncertain.Market.Tick -eq 0 -and @(Get-Receipts $uncertain).Count -eq 2) 'Unverified effect settled or ticks ran.'
    $null = Invoke-Exchange @('load uncertain.json', 'buy quarry 1', 'save still quarantined.json', 'quit')
    Assert-Exchange (Same-Exchange $uncertain (Read-Exchange 'still quarantined.json')) 'Quarantine did not survive reload.'
    $out = Invoke-Exchange @('buy quarry 10', 'fault conveyor 9223372036854775807', 'sell quarry 10', 'save extreme.json', 'quit')
    Assert-Exchange ($out.Contains('UNCERTAIN port read 1000000000000, expected 0')) 'Extreme conveyor displacement was not clamped.'
    Assert-Exchange ((Read-Exchange 'extreme.json').Ports[0].Units -eq 1000000000000) 'Clamped port quantity was not kept.'
    $out = Invoke-Exchange @('fault conveyor -9223372036854775808', 'buy quarry 10', 'quit')
    Assert-Exchange ($out.Contains('UNCERTAIN port read 0, expected 10')) 'Extreme negative displacement was not clamped.'
    Write-Host 'PASS: conveyor race -> Uncertain receipt, account untouched, quarantine survives a new process; extreme displacements clamp.'

    $out = Invoke-Exchange @('wait 30', 'wait 30', 'save one tick.json', 'wait 6000', 'wait 0', 'save clock.json', 'quit')
    Assert-Exchange ($out.Contains('CLOCK +6000s: 10 tick(s) applied, 90 more due') -and $out.Contains('CLOCK +0s: 10 tick(s) applied, 80 more due')) 'Backlog message did not show the uncapped remainder.'
    $fresh = Invoke-Exchange @('wait 6000', 'quit')
    Assert-Exchange ($fresh.Contains('CLOCK +6000s: 10 tick(s) applied, 90 more due')) 'Fresh large backlog message was wrong.'
    $oneTick = Read-Exchange 'one tick.json'
    $clock = Read-Exchange 'clock.json'
    Assert-Exchange ($oneTick.Market.Tick -eq 1 -and $oneTick.Revision -eq 1 -and $clock.Market.Tick -eq 21 -and
        $clock.ElapsedMilliseconds -eq 6060000 -and $clock.Revision -eq 3) 'Clock did not apply bounded catch-up.'
    $null = Invoke-Exchange @('load clock.json', 'wait 0', 'save reloaded.json', 'load one tick.json', 'wait 0', 'save rolled back.json', 'quit')
    Assert-Exchange ((Read-Exchange 'reloaded.json').Market.Tick -eq 31) 'Reload lost the remaining due ticks.'
    $rolledBack = Read-Exchange 'rolled back.json'
    Assert-Exchange ($rolledBack.Market.Tick -eq 1 -and $rolledBack.ElapsedMilliseconds -eq 60000) 'Rollback applied consumption twice or skipped it.'
    Write-Host 'PASS: 60 s ticks, bounded catch-up, reload and rollback keep tick and clock together.'

    $valid = Get-Content -LiteralPath (Join-Path $temp 'route save.json') -Raw
    '{bad json' | Set-Content -LiteralPath (Join-Path $temp 'broken.json')
    $valid.Replace('"Version": 1', '"Version": 999') | Set-Content -LiteralPath (Join-Path $temp 'future.json')
    $valid.Replace('"Hold": 0', '"Hold": 0, "Hold": 5') | Set-Content -LiteralPath (Join-Path $temp 'duplicate.json')
    $valid.Replace('"Quarantined": false', '"Quarantined": true') | Set-Content -LiteralPath (Join-Path $temp 'flag.json')
    $valid.Replace('"AfterUnits": 0', '"AfterUnits": 1') | Set-Content -LiteralPath (Join-Path $temp 'tampered.json')
    $valid.Replace('port:foundry-01', 'port:quarry-01') | Set-Content -LiteralPath (Join-Path $temp 'ports.json')
    '{"Kind":"industrial-frontier-station-exchange-preview","Version":1,"State":{"Hold":0}}' | Set-Content -LiteralPath (Join-Path $temp 'partial.json')
    $null = Invoke-Exchange @('load route save.json', 'load broken.json', 'load future.json', 'load duplicate.json', 'load flag.json',
        'load tampered.json', 'load ports.json', 'load partial.json', 'load missing.json', 'save after invalid loads.json', 'quit')
    Assert-Exchange (Same-Exchange $route (Read-Exchange 'after invalid loads.json')) 'Rejected load lost the current state.'
    Write-Host 'PASS: corrupt, future, duplicate-field, tampered-journal and bad-port saves preserve the live exchange.'
    Assert-Exchange ((Invoke-Exchange @('status')).Contains('EXCHANGE r0 t0')) 'EOF did not exit cleanly.'
} finally { Remove-Item -LiteralPath $temp -Recurse -Force }
