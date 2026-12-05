#requires -Version 7.0
# Published-byte campaign acceptance. No checkout, rebuild, SE2 or user save involved.
param([string]$ArtifactDir = $PSScriptRoot, [string]$DotNet = 'dotnet')
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$dll = Join-Path (Resolve-Path -LiteralPath $ArtifactDir).Path 'IndustrialFrontier.Workbench.dll'
$dotnetPath = (Get-Command $DotNet -CommandType Application | Select-Object -First 1).Source
$temp = Join-Path ([IO.Path]::GetTempPath()) ('First Claim package ' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp | Out-Null
function Assert-Claim([bool]$Condition, [string]$Reason) { if (-not $Condition) { throw $Reason } }
function Invoke-Claim([string[]]$Commands = @(), [switch]$Demo) {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $dotnetPath; $start.WorkingDirectory = $temp; $start.UseShellExecute = $false
    $start.RedirectStandardInput = $true; $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    $start.ArgumentList.Add($dll)
    $start.ArgumentList.Add($(if ($Demo) { '--claims-demo' } else { '--claims' }))
    $process = [Diagnostics.Process]::new(); $process.StartInfo = $start
    try {
        $null = $process.Start()
        $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
        foreach ($command in $Commands) { $process.StandardInput.WriteLine($command) }
        $process.StandardInput.Close()
        if (-not $process.WaitForExit(30000)) { $process.Kill($true); $process.WaitForExit(); throw 'Claim CLI timed out.' }
        $output = $stdout.GetAwaiter().GetResult(); $errors = $stderr.GetAwaiter().GetResult()
        Assert-Claim ($process.ExitCode -eq 0 -and [string]::IsNullOrWhiteSpace($errors)) "Claim CLI failed: $output $errors"
        return $output
    } finally { $process.Dispose() }
}
function Read-Claim([string]$Name) {
    $envelope = Get-Content -LiteralPath (Join-Path $temp $Name) -Raw | ConvertFrom-Json
    Assert-Claim ($envelope.Kind -ceq 'industrial-frontier-first-claim-preview' -and $envelope.Version -eq 1) 'Wrong campaign save format.'
    $state = $envelope.State
    $money = [decimal]$state.Market.Credits + [decimal]$state.RivalCredits + [decimal]$state.CharterCredits
    $materials = [decimal]$state.Market.Cargo + [decimal]$state.Market.Consumed + [decimal]$state.SafeRemaining +
        [decimal]$state.RidgeRemaining + [decimal]$state.RivalSupplies + [decimal]$state.ConstructionUnits
    foreach ($station in $state.Market.Stations) { $money += [decimal]$station.Credits; $materials += [decimal]$station.Stock }
    # Credits are whole cents. ConvertFrom-Json can yield doubles, and pwsh 7.7 casts them to decimal exactly
    # (9899.9 -> 9899.8999...), so compare money at cents.
    Assert-Claim ([decimal]::Round($money, 2) -eq 21320 -and $materials -eq 670) 'Campaign violated total credit/material conservation.'
    return $state
}
function Same-Claim($Left, $Right) { return (($Left | ConvertTo-Json -Depth 30 -Compress) -ceq ($Right | ConvertTo-Json -Depth 30 -Compress)) }
try {
    $demo = Invoke-Claim -Demo
    foreach ($route in @('secure','negotiate','safe')) { Assert-Claim ($demo.Contains("CLAIMS DEMO PASS: $route")) 'A campaign route demo failed.' }
    $claimId = 'c1566d70-ed10-4b92-bc11-9f85a6694b2f'; $sellId = 'cbe6c54b-a610-4cf4-a089-c0ef301268d4'
    $null = Invoke-Claim @('buy 10', 'travel ridge', 'survey', "claim $claimId", 'wait 5', 'mine 20',
        'travel foundry', "sell 20 $sellId", 'save player route.json', 'save player route.json', 'quit')
    $player = Read-Claim 'player route.json'
    Assert-Claim ($player.Contest.Owner -ceq 'Player' -and $player.Market.Tick -eq 15 -and $player.Market.Cargo -eq 0 -and
        $player.Market.Credits -gt 1000 -and $player.RidgeRemaining -eq 220 -and $player.ConstructionUnits -eq 20) 'Secure/mine/haul/sell route is incomplete.'
    $null = Invoke-Claim @('load player route.json', "replay $claimId", "replay $sellId", 'save replay route.json', 'quit')
    Assert-Claim (Same-Claim $player (Read-Claim 'replay route.json')) 'Cross-process replay charged or advanced time twice.'
    Write-Host 'PASS: published player-claim route, conservation, replacement save and cross-process claim/trade replay.'

    $null = Invoke-Claim @('wait 9', 'save race in progress.json', 'quit')
    $mid = Read-Claim 'race in progress.json'
    Assert-Claim ($mid.Contest.Owner -ceq 'None' -and $mid.Contest.RivalProgress -eq 2 -and $mid.RivalCredits -eq 120) 'Rival did not fund/progress independently.'
    $accessId = '1d9d5965-3fba-4314-91c9-8077073119c0'
    $report = Invoke-Claim @('load race in progress.json', 'wait 4', 'travel ridge', 'survey', 'mine 20',
        "access $accessId", 'mine 20', 'travel foundry', 'sell 20', 'save negotiated.json', 'quit')
    $negotiated = Read-Claim 'negotiated.json'
    Assert-Claim ($report.Contains('REJECTED: Ridge access denied') -and $negotiated.Contest.Owner -ceq 'Rival' -and
        $negotiated.Contest.AccessBought -eq $true -and $negotiated.RivalCredits -eq 270 -and $negotiated.RidgeRemaining -eq 220 -and
        $negotiated.Market.Credits -gt 1000 -and $negotiated.Market.Cargo -eq 0) 'Negotiation path did not retain rival ownership and finite access.'
    $null = Invoke-Claim @('load negotiated.json', "replay $accessId", 'save access replay.json', 'quit')
    Assert-Claim (Same-Claim $negotiated (Read-Claim 'access replay.json')) 'Access fee was charged twice.'
    Write-Host 'PASS: rival race survives a process restart; denied access, negotiation and access replay behave correctly.'

    $null = Invoke-Claim @('wait 13', 'travel safe', 'mine 20', 'travel foundry', 'sell 20', 'save safe route.json', 'quit')
    $safe = Read-Claim 'safe route.json'
    Assert-Claim ($safe.Contest.Owner -ceq 'Rival' -and $safe.RidgeSurveyed -eq $false -and $safe.SafeRemaining -eq 60 -and
        $safe.Market.Credits -gt 1000 -and $safe.Market.Cargo -eq 0) 'Safe fallback became unusable after rival victory.'
    $report = Invoke-Claim @('travel safe', 'mine 80', 'mine 1', 'save exhausted.json', 'quit')
    $exhausted = Read-Claim 'exhausted.json'
    Assert-Claim ($exhausted.SafeRemaining -eq 0 -and $exhausted.Market.Cargo -eq 80 -and
        $report.Contains('Deposit has insufficient')) 'Finite deposit replenished or over-extracted.'
    Write-Host 'PASS: safe fallback remains useful and finite deposits cannot be over-extracted.'

    $null = Invoke-Claim @('buy 101','sell 1','claim','access','survey','wait -1','mine 0','travel nowhere',
        'wait 999999999999999999999999', 'buy nope', 'travel', 'save denied.json', 'quit')
    $denied = Read-Claim 'denied.json'
    Assert-Claim ($denied.Market.Tick -eq 0 -and $denied.Market.Credits -eq 1000 -and $denied.Market.Cargo -eq 0 -and
        @($denied.Commands).Count -eq 0 -and $denied.RivalCredits -eq 320) 'Rejected inputs changed live campaign state.'

    $valid = Get-Content -LiteralPath (Join-Path $temp 'negotiated.json') -Raw
    '{broken' | Set-Content -LiteralPath (Join-Path $temp 'broken.json')
    $valid.Replace('"Version": 1', '"Version": 999') | Set-Content -LiteralPath (Join-Path $temp 'future.json')
    $valid.Replace('"Version": 1', '"Version": 1, "Version": 1') | Set-Content -LiteralPath (Join-Path $temp 'duplicate.json')
    $valid.Replace('23e4af5a-deb9-4280-b511-dc153b4942d9', '61ceaa83-b6ce-43d0-838b-c71142e22347') | Set-Content -LiteralPath (Join-Path $temp 'other world.json')
    '{"Kind":"industrial-frontier-first-claim-preview","Version":1,"State":{}}' | Set-Content -LiteralPath (Join-Path $temp 'partial.json')
    $null = Invoke-Claim @('load negotiated.json', 'load broken.json','load future.json','load duplicate.json','load other world.json',
        'load partial.json','load missing.json','save after failures.json','quit')
    Assert-Claim (Same-Claim $negotiated (Read-Claim 'after failures.json')) 'Rejected save load replaced live state.'
    Assert-Claim ((Invoke-Claim @('status')).Contains('CLAIMS ')) 'EOF did not exit cleanly.'
    Write-Host 'PASS: invalid commands and corrupt/incomplete/duplicate/future/cross-world loads preserve the campaign.'
} finally { Remove-Item -LiteralPath $temp -Recurse -Force }
