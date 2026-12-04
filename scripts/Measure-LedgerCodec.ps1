<#
Measures the engine-free world ledger codec and the adapter's oversize quarantine path.
#>
param(
    [string]$DotNet = 'dotnet',
    [ValidateRange(21, 401)][int]$Samples = 41,
    [ValidateRange(5, 100)][int]$Warmup = 12
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    & $DotNet run --project 'benchmarks/IndustrialFrontier.LedgerBenchmarks' --configuration Release -- $Samples $Warmup
    if ($LASTEXITCODE -ne 0) { throw "Ledger benchmark failed (exit $LASTEXITCODE)." }
} finally { Pop-Location }
