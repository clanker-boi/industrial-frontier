#requires -Version 7.0
# Published-byte station exchange checks (R01 E7, with ADR-010's revision-bound order IDs and receipt ring).
# Fake port containers only; no checkout, SE2 or user save.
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
    Assert-Exchange ($envelope.Kind -ceq 'industrial-frontier-station-exchange-preview' -and $envelope.Version -eq 2) 'Wrong exchange save format.'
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
    Write-Host 'PASS: published exchange demo (buy, haul, clock, sell, reload, replay, limit guard, stale revision).'

    # Order IDs are bound to the revision the order is made against: 16 hex digits of it, then the nonce.
    # The buy is made at r0 and the sell at r2 (the 240 s wait publishes r2), so their IDs are fixed by the nonces.
    $buy = '00000000-0000-0000-0c7e-9f2a6b1d4e53'
    $sell = '00000000-0000-0002-9b42-d6e13f8a4c07'
    $out = Invoke-Exchange @('board', 'quote buy quarry 20', 'buy quarry 20 nonce=0c7e9f2a6b1d4e53', 'withdraw quarry 20', 'haul quarry foundry 20',
        'wait 240', 'deposit foundry 20', 'quote sell foundry 20', 'sell foundry 20 nonce=9b42d6e13f8a4c07', 'receipts', 'save route save.json', 'quit')
    Assert-Exchange ($out.Contains('Glut') -and $out.Contains('Shortage') -and $out.Contains('HAUL buy 20') -and
        $out.Contains('SOLD 20 to Foundry Exchange')) 'Board, haul estimate or receipt text missing.'
    $route = Read-Exchange 'route save.json'
    $receipts = @(Get-Receipts $route)
    Assert-Exchange ($receipts.Count -eq 2 -and $route.Revision -eq 3 -and $route.Market.Tick -eq 4 -and $route.ElapsedMilliseconds -eq 240000 -and
        $route.Hold -eq 0 -and $route.Market.Credits -gt 1000 -and -not $route.Quarantined) 'Route did not buy, haul and sell through the ports.'
    Assert-Exchange ($receipts[0].Order.Side -ceq 'Buy' -and $receipts[0].BeforeUnits -eq 0 -and $receipts[0].AfterUnits -eq 20 -and
        $receipts[1].Order.Side -ceq 'Sell' -and $receipts[1].BeforeUnits -eq 20 -and $receipts[1].AfterUnits -eq 0 -and
        $receipts[1].Tick -eq 4 -and $receipts[1].Outcome -ceq 'Applied') 'Receipts do not witness the exact port deltas.'
    Assert-Exchange ($receipts[0].Order.OrderId -ceq $buy -and $receipts[0].Order.ExpectedRevision -eq 0 -and $receipts[0].Revision -eq 1 -and
        $receipts[1].Order.OrderId -ceq $sell -and $receipts[1].Order.ExpectedRevision -eq 2 -and $receipts[1].Revision -eq 3 -and
        $receipts[0].AccountId -ceq 'host' -and $receipts[1].AccountId -ceq 'host') 'Order IDs are not bound to the revision they were made against.'
    Assert-Exchange ((Get-Money $route) -eq 21000 -and (Get-Goods $route) -eq 340) 'Route created or destroyed credits or goods.'
    # An identical resend at a later revision is a replay; the same ID with a different order is a conflict; the ID
    # sent against another revision is not bound to it; a new order made against an old revision is stale.
    $out = Invoke-Exchange @('load route save.json', "replay $sell", 'replay 9b42d6e1', "sell foundry 19 rev=2 id=$sell",
        "sell foundry 20 id=$sell", 'sell foundry 1 rev=2 nonce=5e1f00000000c0de', 'save replay.json', 'quit')
    Assert-Exchange (([regex]::Matches($out, 'REPLAY r3 t4 SOLD 20 to Foundry Exchange .*\[9b42d6e1\]')).Count -eq 2) 'Replay by full ID or receipt short ID did not return the receipt.'
    Assert-Exchange ($out.Contains('REJECTED: Conflict: Order ID already names a different order.') -and
        $out.Contains('REJECTED: Invalid: The order ID is not bound to its revision.') -and
        $out.Contains('REJECTED: Stale: The ledger changed since this order was made.')) 'Conflict, unbound ID or stale revision was not refused.'
    Assert-Exchange (Same-Exchange $route (Read-Exchange 'replay.json')) 'Replay or conflicting reuse after process restart changed state.'
    $out = Invoke-Exchange @('buy quarry 1 nonce=aaaaaaaa00000001', 'buy quarry 1 nonce=aaaaaaaa00000002',
        'replay aaaaaaaa', 'replay 00000000-0000-0000-aaaa-aaaa00000001', 'replay 0123', 'replay xyz', 'save prefix.json', 'quit')
    Assert-Exchange ($out.Contains('prefix is ambiguous') -and $out.Contains('REPLAY r1 ') -and $out.Contains('No station receipt') -and
        $out.Contains('4 to 16 hex digits') -and (Read-Exchange 'prefix.json').Revision -eq 2) 'Ambiguous, unknown or malformed replay prefix was not refused.'
    Write-Host 'PASS: port buy -> haul -> port sell, revision-bound IDs, exact deltas, conservation, disk/process replay, conflict, unbound and stale refusals.'

    # Receipt ring (ADR-010 decision 8): 1,025 real one-unit trades at r0..r1024 push the r0 order out of the ring.
    $ring = [Collections.Generic.List[string]]::new()
    for ($i = 1; $i -le 1025; $i++) { $ring.Add($(if ($i % 2) { 'buy' } else { 'sell' }) + (' quarry 1 nonce={0:x16}' -f $i)) }
    $evicted = '00000000-0000-0000-0000-000000000001'
    $oldest = '00000000-0000-0001-0000-000000000002'
    $ring.AddRange([string[]]@('save ring full.json', "replay $evicted", "replay $oldest", "buy quarry 1 rev=0 expect=0 id=$evicted",
        "buy quarry 1 expect=0 id=$evicted", 'buy quarry 1 rev=1024 nonce=ffff00000000ffff', 'save ring after.json', 'quit'))
    $out = Invoke-Exchange $ring.ToArray()
    $full = Read-Exchange 'ring full.json'
    $kept = @(Get-Receipts $full)
    Assert-Exchange ($kept.Count -eq 1024 -and $full.Revision -eq 1025 -and $kept[0].Revision -eq 2 -and $kept[0].Order.OrderId -ceq $oldest -and
        $kept[-1].Revision -eq 1025 -and -not $full.Quarantined -and (Get-Money $full) -eq 21000 -and (Get-Goods $full) -eq 340) 'Receipt ring did not keep the newest 1,024.'
    Assert-Exchange ($out.Contains('No station receipt with that order ID') -and $out.Contains('REPLAY r2 ') -and
        $out.Contains('REJECTED: BeyondJournal: This order is older than the receipt history') -and
        $out.Contains('REJECTED: Invalid: The order ID is not bound to its revision.') -and
        $out.Contains('REJECTED: Stale: The ledger changed since this order was made.')) 'Evicted or retained order IDs were not handled by the ring rule.'
    Assert-Exchange (Same-Exchange $full (Read-Exchange 'ring after.json')) 'An evicted, replayed or stale order changed state.'
    Write-Host 'PASS: 1,024-receipt ring drops the oldest; retained replay, evicted ID (BeyondJournal, not rebindable) and stale order change nothing.'

    $null = Invoke-Exchange @('buy quarry 20', 'sell quarry 20', 'save round trip.json', 'quit')
    $roundTrip = Read-Exchange 'round trip.json'
    Assert-Exchange ($roundTrip.Market.Credits -lt 1000 -and $roundTrip.Market.Stations[0].Stock -eq 300 -and
        @(Get-Receipts $roundTrip).Count -eq 2) 'Same-station round trip did not lose the spread.'
    Write-Host 'PASS: an immediate round trip at one station loses the spread.'

    $out = Invoke-Exchange @('sell quarry 1', 'buy quarry 20 limit=0.01', 'sell foundry 5 limit=1.00 expect=3', 'buy quarry 10001',
        'buy nowhere 1', 'withdraw quarry 1', 'deposit foundry 1', 'wait -1', 'buy quarry 0', 'buy quarry 1 nonce=0000000000000000',
        'buy quarry 1 nonce=0000000000000001 id=00000000-0000-0000-0000-000000000001', 'buy quarry 1 nonce=abcd', 'buy quarry 1 rev=5',
        'buy quarry 1 color=red', 'save rejected.json', 'quit')
    foreach ($reason in @('insufficient units', 'above your limit', 'changed since it was observed', 'Trade quantity must be',
            'Unknown station', 'Port holds fewer', 'Hold has fewer', 'Seconds must be', 'Units must be positive', 'nonce must be non-zero',
            'nonce= or id=, not both', 'exactly 16 hex digits', 'Stale: ', 'Options are limit=')) {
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
    # ADR-010 decision 7: at most 10 ticks consumed after any gap; the excess is skipped in the same revision.
    Assert-Exchange ($out.Contains('CLOCK +6000s: 10 tick(s) applied, 90 skipped (catch-up cap 10)') -and $out.Contains('CLOCK +0s: 0 tick(s) applied.')) 'Catch-up message did not show the capped ticks and the skipped excess.'
    $fresh = Invoke-Exchange @('wait 6000', 'quit')
    Assert-Exchange ($fresh.Contains('CLOCK +6000s: 10 tick(s) applied, 90 skipped (catch-up cap 10)')) 'Fresh large gap message was wrong.'
    $oneTick = Read-Exchange 'one tick.json'
    $clock = Read-Exchange 'clock.json'
    Assert-Exchange ($oneTick.Market.Tick -eq 1 -and $oneTick.Revision -eq 1 -and $clock.Market.Tick -eq 101 -and
        $clock.ElapsedMilliseconds -eq 6060000 -and $clock.Revision -eq 2 -and
        $clock.Market.Consumed -eq ($oneTick.Market.Consumed + 45)) 'Clock did not cap catch-up at 10 ticks and skip the excess.'
    $null = Invoke-Exchange @('load clock.json', 'wait 0', 'save reloaded.json', 'load one tick.json', 'wait 0', 'save rolled back.json', 'quit')
    $reloaded = Read-Exchange 'reloaded.json'
    Assert-Exchange ($reloaded.Market.Tick -eq 101 -and $reloaded.Revision -eq 2) 'Reload drained skipped ticks or applied consumption twice.'
    $rolledBack = Read-Exchange 'rolled back.json'
    Assert-Exchange ($rolledBack.Market.Tick -eq 1 -and $rolledBack.ElapsedMilliseconds -eq 60000) 'Rollback applied consumption twice or skipped it.'
    Write-Host 'PASS: 60 s ticks, catch-up capped at 10 with the excess skipped, reload and rollback keep tick and clock together.'

    $valid = Get-Content -LiteralPath (Join-Path $temp 'route save.json') -Raw
    '{bad json' | Set-Content -LiteralPath (Join-Path $temp 'broken.json')
    $valid.Replace('"Version": 2', '"Version": 999') | Set-Content -LiteralPath (Join-Path $temp 'future.json')
    $valid.Replace('"Version": 2', '"Version": 1') | Set-Content -LiteralPath (Join-Path $temp 'version one.json')
    $valid.Replace('"ExpectedRevision": 2', '"ExpectedRevision": 1') | Set-Content -LiteralPath (Join-Path $temp 'rebound.json')
    $valid.Replace('"AccountId": "host"', '"AccountId": ""') | Set-Content -LiteralPath (Join-Path $temp 'account.json')
    $valid.Replace('"Hold": 0', '"Hold": 0, "Hold": 5') | Set-Content -LiteralPath (Join-Path $temp 'duplicate.json')
    $valid.Replace('"Quarantined": false', '"Quarantined": true') | Set-Content -LiteralPath (Join-Path $temp 'flag.json')
    $valid.Replace('"AfterUnits": 0', '"AfterUnits": 1') | Set-Content -LiteralPath (Join-Path $temp 'tampered.json')
    $valid.Replace('port:foundry-01', 'port:quarry-01') | Set-Content -LiteralPath (Join-Path $temp 'ports.json')
    '{"Kind":"industrial-frontier-station-exchange-preview","Version":2,"State":{"Hold":0}}' | Set-Content -LiteralPath (Join-Path $temp 'partial.json')
    $out = Invoke-Exchange @('load route save.json', 'load broken.json', 'load future.json', 'load version one.json', 'load duplicate.json',
        'load flag.json', 'load tampered.json', 'load rebound.json', 'load account.json', 'load ports.json', 'load partial.json',
        'load missing.json', 'save after invalid loads.json', 'quit')
    Assert-Exchange (([regex]::Matches($out, 'REJECTED: ')).Count -eq 11) 'An invalid save was not refused.'
    Assert-Exchange (Same-Exchange $route (Read-Exchange 'after invalid loads.json')) 'Rejected load lost the current state.'
    Write-Host 'PASS: corrupt, future, version 1, duplicate-field, tampered-journal, rebound-revision, bad-account and bad-port saves preserve the live exchange.'
    Assert-Exchange ((Invoke-Exchange @('status')).Contains('EXCHANGE r0 t0')) 'EOF did not exit cleanly.'
} finally { Remove-Item -LiteralPath $temp -Recurse -Force }
