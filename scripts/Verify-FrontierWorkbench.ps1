#requires -Version 7.0
# Black-box tests against published bytes. No SE2 or source checkout required.
param([string]$ArtifactDir = $PSScriptRoot, [string]$DotNet = 'dotnet')
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$dll = Join-Path (Resolve-Path -LiteralPath $ArtifactDir).Path 'IndustrialFrontier.Workbench.dll'
$dotnetPath = (Get-Command $DotNet -CommandType Application | Select-Object -First 1).Source
$temp = Join-Path ([IO.Path]::GetTempPath()) ('Frontier market verification ' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp | Out-Null
function Assert-Frontier([bool]$Condition, [string]$Reason) { if (-not $Condition) { throw $Reason } }
function Invoke-Frontier([string[]]$Commands = @(), [switch]$Demo) {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $dotnetPath
    $start.WorkingDirectory = $temp
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.ArgumentList.Add($dll)
    $start.ArgumentList.Add($(if ($Demo) { '--frontier-demo' } else { '--frontier' }))
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $start
    try {
        $null = $process.Start()
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        foreach ($command in $Commands) { $process.StandardInput.WriteLine($command) }
        $process.StandardInput.Close()
        if (-not $process.WaitForExit(30000)) {
            $process.Kill($true); $process.WaitForExit(); throw 'Frontier CLI timed out.'
        }
        $output = $stdout.GetAwaiter().GetResult()
        $errors = $stderr.GetAwaiter().GetResult()
        Assert-Frontier ($process.ExitCode -eq 0 -and [string]::IsNullOrWhiteSpace($errors)) "Frontier CLI failed: $output $errors"
        return $output
    } finally { $process.Dispose() }
}
function Read-Frontier([string]$Name) {
    $envelope = Get-Content -LiteralPath (Join-Path $temp $Name) -Raw | ConvertFrom-Json
    Assert-Frontier ($envelope.Kind -ceq 'industrial-frontier-market-preview' -and $envelope.Version -eq 1) 'Wrong preview format.'
    return $envelope.State
}
try {
    Assert-Frontier ((Invoke-Frontier -Demo).Contains('FRONTIER DEMO PASS')) 'Published route demo failed.'
    $buy = '64b6ce2b-ff4a-4dc8-b0d8-74482131d507'
    $sell = '5cf24dd2-28a1-48cb-a62a-7e6bde75cd2d'
    $null = Invoke-Frontier @('markets', 'quote buy 20', "buy 20 $buy", 'travel foundry', "sell 20 $sell", 'save route save.json', 'quit')
    $route = Read-Frontier 'route save.json'
    Assert-Frontier ($route.Location -ceq 'foundry' -and $route.Tick -eq 4 -and $route.Cargo -eq 0 -and
        $route.Consumed -eq 24 -and $route.Credits -gt 1000 -and @($route.Receipts).Count -eq 2) 'Route did not earn money through finite demand.'
    $totalMoney = [decimal]$route.Credits
    foreach ($station in $route.Stations) { $totalMoney += [decimal]$station.Credits }
    # Credits are whole cents. ConvertFrom-Json can yield doubles, and pwsh 7.7 casts them to decimal exactly
    # (9899.9 -> 9899.8999...), so compare money at cents.
    Assert-Frontier ([decimal]::Round($totalMoney, 2) -eq 21000) 'Route created or destroyed credits.'
    $null = Invoke-Frontier @('load route save.json', "sell 20 $sell", 'save replay.json', 'quit')
    $replayed = Read-Frontier 'replay.json'
    Assert-Frontier (($route | ConvertTo-Json -Depth 20 -Compress) -ceq ($replayed | ConvertTo-Json -Depth 20 -Compress)) 'Replay after process restart changed state.'
    Write-Host 'PASS: published two-market route, finite-money conservation and disk/process replay.'

    $null = Invoke-Frontier @('buy 20', 'sell 20', 'save round trip.json', 'quit')
    $roundTrip = Read-Frontier 'round trip.json'
    Assert-Frontier ($roundTrip.Cargo -eq 0 -and $roundTrip.Credits -lt 1000 -and $roundTrip.Stations[0].Stock -eq 300) 'Same-market round trip created profit.'
    Write-Host 'PASS: marginal bid/ask pricing prevents immediate same-market arbitrage.'

    $null = Invoke-Frontier @('buy 101', 'sell 1', 'buy 0', 'advance -1', 'travel nowhere', 'save rejected.json', 'quit')
    $rejected = Read-Frontier 'rejected.json'
    Assert-Frontier ($rejected.Credits -eq 1000 -and $rejected.Cargo -eq 0 -and $rejected.Tick -eq 0 -and @($rejected.Receipts).Count -eq 0) 'Rejected command changed state.'
    Write-Host 'PASS: capacity, stock, invalid quantity and location failures preserve state.'

    $valid = Get-Content -LiteralPath (Join-Path $temp 'route save.json') -Raw
    '{bad json' | Set-Content -LiteralPath (Join-Path $temp 'broken.json')
    $valid.Replace('"Version": 1', '"Version": "1"') | Set-Content -LiteralPath (Join-Path $temp 'bad version.json')
    $valid.Replace('"Version": 1', '"Version": 999') | Set-Content -LiteralPath (Join-Path $temp 'future.json')
    $valid.Replace('eb9e495e-e96d-419f-a39f-eaf20350d62d', '61ceaa83-b6ce-43d0-838b-c71142e22347') | Set-Content -LiteralPath (Join-Path $temp 'other world.json')
    '{"Kind":"industrial-frontier-market-preview","Version":1,"State":{"Receipts":[]}}' | Set-Content -LiteralPath (Join-Path $temp 'partial.json')
    $null = Invoke-Frontier @('load route save.json', 'load broken.json', 'load partial.json', 'load future.json', 'load bad version.json',
        'load other world.json', 'load missing.json', 'save after invalid loads.json', 'quit')
    $afterFailures = Read-Frontier 'after invalid loads.json'
    Assert-Frontier (($route | ConvertTo-Json -Depth 20 -Compress) -ceq ($afterFailures | ConvertTo-Json -Depth 20 -Compress)) 'Rejected load lost the current state.'
    Write-Host 'PASS: corrupt, incomplete, unsupported and cross-world saves preserve the live route.'
    Assert-Frontier ((Invoke-Frontier @('status')).Contains('FRONTIER Tick 0')) 'EOF did not exit cleanly.'
} finally { Remove-Item -LiteralPath $temp -Recurse -Force }
