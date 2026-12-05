# Synthetic packaging regressions; no game or .NET SDK needed. PowerShell 5.1/7.
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/Workbench.Package.ps1')
$temp = Join-Path ([IO.Path]::GetTempPath()) ('IF package checks ' + [Guid]::NewGuid().ToString('N'))
$raw = Join-Path $temp 'raw'
$out = Join-Path $temp 'output'
$privateRoot = Join-Path $temp 'private checkout'
$required = @('IndustrialFrontier.Core.dll', 'IndustrialFrontier.Workbench.dll',
    'IndustrialFrontier.Workbench.deps.json', 'IndustrialFrontier.Workbench.runtimeconfig.json')
function Assert-Check([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Expect-Rejection([scriptblock]$Action, [string]$Message) {
    $rejected = $false
    try { & $Action } catch { $rejected = $true }
    Assert-Check $rejected $Message
}
function Export-Fixture { Export-WorkbenchPackage -PublishDir $raw -OutputDir $out -RepositoryRoot $privateRoot }
try {
    New-Item -ItemType Directory -Path $raw -Force | Out-Null
    foreach ($name in $required) { [IO.File]::WriteAllText((Join-Path $raw $name), 'safe runtime fixture') }
    # Regression for the hosted Linux failure: private paths in symbols stay local.
    [IO.File]::WriteAllText((Join-Path $raw 'IndustrialFrontier.Core.pdb'), $privateRoot)
    [IO.File]::WriteAllText((Join-Path $raw 'IndustrialFrontier.Workbench.pdb'), $privateRoot)
    Export-Fixture
    Assert-Check (@(Get-ChildItem -LiteralPath $out).Count -eq 4) 'Symbols or unexpected files entered runtime package.'
    Write-Host 'PASS: runtime allowlist excludes project symbols containing private paths.'

    # A repeat publish removes all five verifier scripts and stale package metadata.
    foreach ($name in @('README.md','Verify-Workbench.ps1','Verify-FrontierWorkbench.ps1','Verify-RecoveryWorkbench.ps1','Verify-ClaimWorkbench.ps1','Verify-ExchangeWorkbench.ps1','build-info.json')) {
        [IO.File]::WriteAllText((Join-Path $out $name), 'old metadata')
    }
    [IO.File]::WriteAllText((Join-Path $out 'IndustrialFrontier.Workbench.exe'), 'old platform launcher')
    Export-Fixture
    Assert-Check (@(Get-ChildItem -LiteralPath $out).Count -eq 4) 'Stale package content survived replacement.'
    Write-Host 'PASS: repeat packaging cannot retain stale platform files or metadata.'

    $core = Join-Path $raw 'IndustrialFrontier.Core.dll'
    $before = [IO.File]::ReadAllText((Join-Path $out 'IndustrialFrontier.Core.dll'))
    foreach ($encoding in @([Text.Encoding]::UTF8, [Text.Encoding]::Unicode, [Text.Encoding]::BigEndianUnicode)) {
        [IO.File]::WriteAllBytes($core, $encoding.GetBytes('before ' + $privateRoot + ' after'))
        Expect-Rejection { Export-Fixture } 'Checkout-path leak in runtime was accepted.'
        Assert-Check ([IO.File]::ReadAllText((Join-Path $out 'IndustrialFrontier.Core.dll')) -eq $before) 'Rejected publish changed prior package.'
    }
    [IO.File]::WriteAllText($core, $before)
    Write-Host 'PASS: UTF-8/UTF-16 runtime path leaks rejected; existing package preserved.'

    foreach ($badName in @('Game2.Simulation.dll', 'IndustrialFrontier.SE2.ContractTests.dll', 'unexpected.txt')) {
        $bad = Join-Path $raw $badName
        [IO.File]::WriteAllText($bad, 'not allowed')
        Expect-Rejection { Export-Fixture } 'Unexpected publish file was accepted.'
        Remove-Item -LiteralPath $bad
    }
    $nested = Join-Path $raw 'nested'
    New-Item -ItemType Directory -Path $nested | Out-Null
    Expect-Rejection { Export-Fixture } 'Unexpected publish directory was accepted.'
    Remove-Item -LiteralPath $nested
    Write-Host 'PASS: game DLLs, test doubles, unknown files and directories rejected.'

    Remove-Item -LiteralPath $core
    Expect-Rejection { Export-Fixture } 'Missing required runtime file was accepted.'
    [IO.File]::WriteAllText($core, $before)
    Expect-Rejection { Export-WorkbenchPackage -PublishDir $raw -OutputDir $raw -RepositoryRoot $privateRoot } 'Source/destination overlap accepted.'
    Expect-Rejection { Export-WorkbenchPackage -PublishDir $raw -OutputDir (Join-Path $raw 'nested') -RepositoryRoot $privateRoot } 'Nested output accepted.'
    [IO.File]::WriteAllText((Join-Path $out 'keep-my-file.txt'), 'user data')
    Expect-Rejection { Export-Fixture } 'Unknown existing content was deleted.'
    Assert-Check (Test-Path -LiteralPath (Join-Path $out 'keep-my-file.txt')) 'User file was lost.'
    Write-Host 'PASS: missing inputs, overlapping paths and unknown destination content fail safely.'
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
}
