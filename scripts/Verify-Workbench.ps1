#requires -Version 7.0
<#
Exercise a published workbench without checking out or compiling source.
Uses private temporary files only; never touches SE2 or a player save.
#>
param(
    [string]$ArtifactDir = $PSScriptRoot,
    [string]$DotNet = 'dotnet',
    [string]$ExpectedCommit,
    [ValidateRange(1, 300)][int]$TimeoutSeconds = 30
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}
$artifact = (Resolve-Path -LiteralPath $ArtifactDir).Path
foreach ($name in @('IndustrialFrontier.Workbench.dll', 'IndustrialFrontier.Core.dll',
        'IndustrialFrontier.Workbench.deps.json', 'IndustrialFrontier.Workbench.runtimeconfig.json')) {
    Assert-True (Test-Path -LiteralPath (Join-Path $artifact $name) -PathType Leaf) "Incomplete package: $name"
}
if ($ExpectedCommit) {
    $info = Get-Content -LiteralPath (Join-Path $artifact 'build-info.json') -Raw | ConvertFrom-Json
    Assert-True ($info.schemaVersion -eq 1 -and $info.kind -ceq 'headless-workbench') 'Unexpected package metadata.'
    Assert-True ($info.sourceCommit -ceq $ExpectedCommit) 'Artifact revision does not match the tested workflow revision.'
}
$dll = Join-Path $artifact 'IndustrialFrontier.Workbench.dll'
# Get-Command can return several Application matches on Linux; choose PATH priority.
$dotnetCommand = Get-Command $DotNet -CommandType Application -ErrorAction Stop | Select-Object -First 1
$dotnetPath = $dotnetCommand.Source
$temp = Join-Path ([IO.Path]::GetTempPath()) ('Industrial Frontier verification ' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp | Out-Null

function Invoke-Workbench {
    param([string[]]$Commands = @(), [switch]$Demo)
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $dotnetPath
    $start.WorkingDirectory = $temp
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.ArgumentList.Add($dll)
    if ($Demo) { $start.ArgumentList.Add('--demo') }
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $start
    try {
        $null = $process.Start()
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        foreach ($command in $Commands) { $process.StandardInput.WriteLine($command) }
        $process.StandardInput.Close()
        if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
            $process.Kill($true)
            $process.WaitForExit()
            throw "Workbench exceeded its $TimeoutSeconds second timeout."
        }
        $output = $stdout.GetAwaiter().GetResult()
        $errors = $stderr.GetAwaiter().GetResult()
        Assert-True ($process.ExitCode -eq 0) "Workbench exit $($process.ExitCode).`n$output`n$errors"
        Assert-True ([string]::IsNullOrWhiteSpace($errors)) "Unexpected standard error: $errors"
        return $output
    } finally { $process.Dispose() }
}

function Read-State([string]$Name) {
    $envelope = Get-Content -LiteralPath (Join-Path $temp $Name) -Raw | ConvertFrom-Json
    Assert-True ($envelope.Version -eq 1) "Unexpected save schema in $Name."
    return $envelope.State
}

function Assert-State {
    param($State, [long]$Tick, [long]$Cargo, [decimal]$Credits,
        [long]$Stock, [decimal]$Budget, [int]$ReceiptCount)
    Assert-True ($State.Tick -eq $Tick) 'Unexpected simulation tick.'
    Assert-True ($State.PlayerCargo -eq $Cargo) 'Unexpected player cargo.'
    # Credits are whole cents. ConvertFrom-Json can yield doubles, and pwsh 7.7 casts them to decimal exactly
    # (9899.9 -> 9899.8999...), so compare money at cents.
    Assert-True ([decimal]::Round([decimal]$State.PlayerCredits, 2) -eq [decimal]::Round($Credits, 2)) 'Unexpected player credits.'
    Assert-True ($State.StationStock -eq $Stock) 'Unexpected station stock.'
    Assert-True ([decimal]::Round([decimal]$State.StationCredits, 2) -eq [decimal]::Round($Budget, 2)) 'Unexpected station budget.'
    Assert-True ($State.ConsumptionPerTick -eq 5) 'Consumption rate changed unexpectedly.'
    Assert-True (@($State.Receipts).Count -eq $ReceiptCount) 'Unexpected receipt count.'
}

try {
    $demo = Invoke-Workbench -Demo
    Assert-True ($demo.Contains('Tick 10 | Cargo 90 | Player 100.00 CR')) 'Demo did not reach its expected final state.'
    Write-Host 'PASS: published demo, including duplicate-sale replay.'

    $null = Invoke-Workbench -Commands @('sell 10', 'advance 10', 'save round trip.json', 'quit')
    $sold = Read-State 'round trip.json'
    Assert-State $sold 10 90 100 60 9900 1
    Assert-True ($sold.Receipts[0].Units -eq 10 -and $sold.Receipts[0].UnitPrice -eq 10) 'Incorrect sale receipt.'
    $null = Invoke-Workbench -Commands @('load round trip.json', 'save reloaded.json', 'quit')
    $reloaded = Read-State 'reloaded.json'
    Assert-True (($sold | ConvertTo-Json -Depth 8 -Compress) -ceq ($reloaded | ConvertTo-Json -Depth 8 -Compress)) 'Disk reload changed state or receipt history.'
    Write-Host 'PASS: physical disk save/reload across processes; paths with spaces.'

    $invalid = Invoke-Workbench -Commands @('sell 0', 'sell -1', 'sell 101', 'sell potato', 'advance -1',
        'advance 9223372036854775808', 'save rejected.json', 'quit')
    Assert-State (Read-State 'rejected.json') 0 100 0 100 10000 0
    Assert-True ($invalid.Contains('Insufficient cargo.') -and $invalid.Contains('Unknown command or invalid arguments.')) 'Invalid requests lacked expected feedback.'
    Write-Host 'PASS: invalid quantities, insufficient cargo and malformed commands preserve state.'

    $budget = [ordered]@{ Version = 1; State = [ordered]@{
        Tick = 0; PlayerCargo = 100; PlayerCredits = 0; StationStock = 100;
        StationCredits = 99.99d; ConsumptionPerTick = 5; Receipts = @()
    } }
    $budget | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $temp 'budget.json') -Encoding utf8
    $limited = Invoke-Workbench -Commands @('load budget.json', 'sell 10', 'save unpaid.json',
        'sell 9', 'save paid.json', 'quit')
    Assert-State (Read-State 'unpaid.json') 0 100 0 100 99.99 0
    Assert-State (Read-State 'paid.json') 0 91 90 109 9.99 1
    Assert-True ($limited.Contains('Station has insufficient credits.')) 'Unfunded sale lacked feedback.'
    Write-Host 'PASS: finite station budget; rejected sale is atomic; affordable follow-up succeeds.'

    '{not json' | Set-Content -LiteralPath (Join-Path $temp 'broken.json') -Encoding utf8
    $budget.Version = 999
    $budget | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $temp 'future.json') -Encoding utf8
    $budget.Version = 1
    $budget.State.PlayerCargo = -1
    $budget | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $temp 'invalid.json') -Encoding utf8
    # Both are syntactically valid but used to silently fill absent fields with zero.
    '{"Version":1,"State":{"Receipts":[]}}' | Set-Content -LiteralPath (Join-Path $temp 'partial.json') -Encoding utf8
    '{"Version":1,"State":{"Tick":0,"PlayerCargo":100,"StationStock":100,"StationCredits":10000,"ConsumptionPerTick":5,"Receipts":[]}}' |
        Set-Content -LiteralPath (Join-Path $temp 'missing-credits.json') -Encoding utf8
    $failures = Invoke-Workbench -Commands @('sell 10', 'load broken.json', 'load future.json',
        'load invalid.json', 'load missing.json', 'load partial.json', 'load missing-credits.json', 'save after failures.json', 'quit')
    Assert-State (Read-State 'after failures.json') 0 90 100 110 9900 1
    Assert-True ($failures.Contains('Unsupported save schema.') -and $failures.Contains('Invalid exchange state.')) 'Invalid saves lacked expected feedback.'
    Write-Host 'PASS: malformed, partial, future-schema, invalid and missing saves preserve the current session.'

    $null = Invoke-Workbench -Commands @('advance 9223372036854775807', 'advance 1', 'save overflow.json', 'quit')
    Assert-State (Read-State 'overflow.json') ([long]::MaxValue) 100 0 0 10000 0
    Write-Host 'PASS: tick overflow cannot partially mutate state.'

    $eof = Invoke-Workbench -Commands @('status')
    Assert-True ($eof.Contains('Cargo 100')) 'EOF session did not report its fixture.'
    Write-Host 'PASS: redirected end-of-input exits cleanly without quit.'
    Write-Host 'PASS: downloaded headless workbench verified. This does not validate an SE2 plugin.'
} finally {
    Remove-Item -LiteralPath $temp -Recurse -Force
}
