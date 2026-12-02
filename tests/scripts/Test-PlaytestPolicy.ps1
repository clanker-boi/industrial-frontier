# Synthetic only: no game lookup, native process, environment mutation or local installation.
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.PlaytestPolicy.ps1')
function Assert-True([bool]$condition, [string]$message) { if (-not $condition) { throw $message } }

$before = [Environment]::GetEnvironmentVariable('IF_R00_STORAGE_BLOCK')
foreach ($mode in @('Plain', 'PluginOnly', 'Cycle')) {
    $start = [Diagnostics.ProcessStartInfo]::new()
    foreach ($name in @('IF_R00_PLAYTEST_CONFIG', 'IF_R00_LOG_DIR', 'IF_R00_STORAGE_BLOCK')) {
        $start.EnvironmentVariables[$name] = 'ambient-untrusted-old-run'
    }
    Set-SE2PlaytestEnvironment -StartInfo $start -Mode $mode -ConfigPath 'private-config' -PluginLogDirectory 'private-logs' -StorageBlock ''
    Assert-True (-not $start.EnvironmentVariables.ContainsKey('IF_R00_STORAGE_BLOCK')) 'Blank selector inherited ambient inspection.'
    Assert-True ($start.EnvironmentVariables.ContainsKey('IF_R00_PLAYTEST_CONFIG') -eq ($mode -eq 'Cycle')) 'Wrong driver configuration mode.'
    Assert-True ($start.EnvironmentVariables.ContainsKey('IF_R00_LOG_DIR') -eq ($mode -ne 'Plain')) 'Wrong private logging mode.'
    Assert-True ($start.EnvironmentVariables['SteamAppId'] -eq '1133870') 'Wrong child app ID.'
    if ($mode -eq 'Cycle') { Assert-True ($start.EnvironmentVariables['IF_R00_PLAYTEST_CONFIG'] -eq 'private-config') 'Stale configuration survived.' }
    Set-SE2PlaytestEnvironment -StartInfo $start -Mode $mode -ConfigPath 'private-config' -PluginLogDirectory 'private-logs' -StorageBlock ' Crate100 '
    if ($mode -eq 'Plain') {
        Assert-True (-not $start.EnvironmentVariables.ContainsKey('IF_R00_STORAGE_BLOCK')) 'Plain mode gained a plugin setting.'
    } else {
        Assert-True ($start.EnvironmentVariables['IF_R00_STORAGE_BLOCK'] -eq 'Crate100') 'Explicit selector not retained.'
    }
}
Assert-True ([Environment]::GetEnvironmentVariable('IF_R00_STORAGE_BLOCK') -ceq $before) 'Parent environment changed.'
Write-Host 'PASS: child settings cannot inherit a stale inspection, driver configuration or log path.'

foreach ($mode in @('Cycle', 'PluginOnly', 'Plain')) {
    Assert-True (Test-SE2PluginInspectionCounts -Mode $mode) 'No inspection should be required when disabled.'
    Assert-True (-not (Test-SE2PluginInspectionCounts -Mode $mode -Scheduled 1 -Completed 1)) 'Disabled probe accepted a read.'
    Assert-True (-not (Test-SE2PluginInspectionCounts -Mode $mode -Failed 1)) 'Disabled probe accepted failure activity.'
}
Assert-True (Test-SE2PluginInspectionCounts -Mode PluginOnly -StorageBlock 'Crate' -Scheduled 1 -Completed 1) 'Explicit plugin-only inspection rejected.'
Assert-True (-not (Test-SE2PluginInspectionCounts -Mode PluginOnly -StorageBlock 'Crate')) 'Enabled plugin-only inspection accepted no read.'
Assert-True (-not (Test-SE2PluginInspectionCounts -Mode PluginOnly -StorageBlock 'Crate' -Scheduled 1 -Skipped 1)) 'Plugin-only skipped read accepted.'
Assert-True (Test-SE2PluginInspectionCounts -Mode Cycle -StorageBlock 'Crate' -Scheduled 2 -Completed 1 -Skipped 1) 'Expected cycle unload race rejected.'
Assert-True (-not (Test-SE2PluginInspectionCounts -Mode Cycle -StorageBlock 'Crate' -Scheduled 3 -Completed 3)) 'Extra cycle reads accepted.'
Assert-True (-not (Test-SE2PluginInspectionCounts -Mode Cycle -StorageBlock 'Crate' -Scheduled 1 -Completed 1 -Selected 2)) 'Impossible selections accepted.'
Assert-True (-not (Test-SE2PluginInspectionCounts -Mode Cycle -StorageBlock 'Crate' -Scheduled 2 -Completed 1)) 'Incomplete accounting accepted.'
Assert-True (-not (Test-SE2PluginInspectionCounts -Mode Cycle -StorageBlock 'Crate' -Scheduled 1 -Completed 1 -Failed 1)) 'Failed inspection accepted.'
Assert-True (-not (Test-SE2PluginInspectionCounts -Mode Cycle -Scheduled -1)) 'Negative counter accepted.'
Write-Host 'PASS: default-off and explicit-mode count policies reject unexpected or incomplete reads.'

# Wiring guard: these helpers must actually be used by the launcher, not just tested in isolation.
$launcher = Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw
Assert-True ($launcher.Contains('SE2.PlaytestPolicy.ps1') -and $launcher.Contains('Set-SE2PlaytestEnvironment -StartInfo $start')) 'Child policy is not wired into the launcher.'
Assert-True ($launcher.Contains('Test-SE2PluginInspectionCounts -Mode $Mode')) 'Inspection policy is not wired into acceptance.'
Write-Host 'PASS: policy helper is wired into the retail launcher source.'
