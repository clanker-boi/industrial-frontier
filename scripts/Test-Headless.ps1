# Same command locally and on hosted Windows/Linux. Requires the .NET 10 SDK.
param([switch]$Publish, [string]$DotNet = 'dotnet')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
function Invoke-DotNet {
    param([string[]]$Arguments)
    & $DotNet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) failed (exit $LASTEXITCODE)." }
}
Push-Location $repo
try {
    Invoke-DotNet -Arguments @('restore', 'IndustrialFrontier.slnx')
    Invoke-DotNet -Arguments @('build', 'IndustrialFrontier.slnx', '-c', 'Release', '--no-restore')
    Invoke-DotNet -Arguments @('test', 'tests/IndustrialFrontier.Core.Tests', '-c', 'Release', '--no-build', '--no-restore',
        '--logger', 'trx;LogFileName=core.trx', '--results-directory', 'TestResults')
    Invoke-DotNet -Arguments @('test', 'tests/IndustrialFrontier.SE2.ContractTests', '-c', 'Release', '--no-build', '--no-restore',
        '--logger', 'trx;LogFileName=se2-contract.trx', '--results-directory', 'TestResults')
    Invoke-DotNet -Arguments @('run', '--project', 'src/IndustrialFrontier.Workbench', '-c', 'Release', '--no-build', '--no-restore', '--', '--demo')
    if ($Publish) {
        # A repeated publish must not retain symbols from an older Release policy.
        if (Test-Path -LiteralPath 'artifacts/workbench') {
            Get-ChildItem -LiteralPath 'artifacts/workbench' -File -Filter 'IndustrialFrontier.*.pdb' |
                ForEach-Object { Remove-Item -LiteralPath $_.FullName }
        }
        Invoke-DotNet -Arguments @('publish', 'src/IndustrialFrontier.Workbench', '-c', 'Release', '--no-restore', '-o', 'artifacts/workbench')
        Invoke-DotNet -Arguments @('artifacts/workbench/IndustrialFrontier.Workbench.dll', '--demo')
        foreach ($file in Get-ChildItem -LiteralPath 'artifacts/workbench' -File) {
            if ($file.Name -notlike 'IndustrialFrontier.*' -or $file.Extension -notin @('.dll', '.pdb')) { continue }
            $bytes = [IO.File]::ReadAllBytes($file.FullName)
            foreach ($encoding in @([Text.Encoding]::UTF8, [Text.Encoding]::Unicode)) {
                $content = $encoding.GetString($bytes)
                if ($content.Contains($repo) -or $content.Contains($repo.Replace('\', '/'))) {
                    throw "Published artifact embeds the checkout path: $($file.Name)"
                }
            }
        }
    }
} finally { Pop-Location }
