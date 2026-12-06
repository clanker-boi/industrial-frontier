# Same command locally and on hosted Windows/Linux. Requires the .NET 10 SDK.
param([switch]$Publish, [string]$DotNet = 'dotnet')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'Workbench.Package.ps1')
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
    # Offline game-compatibility checker, against synthetic assemblies only (docs/integration/GAME-COMPAT.md).
    Invoke-DotNet -Arguments @('test', 'tests/IndustrialFrontier.CompatCheck.Tests', '-c', 'Release', '--no-build', '--no-restore',
        '--logger', 'trx;LogFileName=compat-check.trx', '--results-directory', 'TestResults')
    foreach ($mode in @('--demo','--frontier-demo','--claims-demo','--exchange-demo')) {
        Invoke-DotNet -Arguments @('run', '--project', 'src/IndustrialFrontier.Workbench', '-c', 'Release', '--no-build', '--no-restore', '--', $mode)
    }
    if ($Publish) {
        $raw = Join-Path $repo ('artifacts/workbench-raw-' + [Guid]::NewGuid().ToString('N'))
        Assert-WorkbenchPhysicalPath $raw
        try {
            Invoke-DotNet -Arguments @('publish', 'src/IndustrialFrontier.Workbench', '-c', 'Release', '--no-restore', '-o', $raw)
            Export-WorkbenchPackage -PublishDir $raw -OutputDir (Join-Path $repo 'artifacts/workbench') -RepositoryRoot $repo
            foreach ($mode in @('--demo','--frontier-demo','--claims-demo','--exchange-demo')) {
                Invoke-DotNet -Arguments @('artifacts/workbench/IndustrialFrontier.Workbench.dll', $mode)
            }
        } finally {
            if (Test-Path -LiteralPath $raw) { Remove-Item -LiteralPath $raw -Recurse -Force }
        }
    }
} finally { Pop-Location }
