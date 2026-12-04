$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.SaveGuard.ps1')
. (Join-Path $repo 'scripts/SE2.MarkerSmoke.ps1')
. (Join-Path $repo 'scripts/SE2.LedgerSmoke.ps1')
. (Join-Path $repo 'scripts/SE2.LedgerPerformance.ps1')
function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
$lines = @(
    '2026-12-04 12:00:00.000 - Main Thread ->  Loading save $Content:EmptyWorld - version: 4.0.0.2300 ',
    '2026-12-04 12:00:01.000 - Main Thread ->  LOADING_TIME_FULL|WorldTransitionToGame|1420.55',
    '2026-12-04 12:00:01.817 - In-Process Server Thread ->  [Saving] Finished autosave $Content:EmptyWorld: FailureNoLocalSave',
    '2026-12-04 12:00:01.817 - In-Process Server Thread ->  [Saving] Starting save ',
    '2026-12-04 12:00:02.125 - Main Thread ->  [Saving] Finished save Empty World: Success')
$stats = Get-SE2LedgerPerformanceNative $lines
Assert-True ($stats.transitionMs -eq 1420.55 -and $stats.initialLocalSaveMs -eq 308) 'Did not isolate the native local save from the failed autosave.'
Assert-True ($null -eq (Get-SE2LedgerPerformanceNative ($lines + @($lines[-1])))) 'Accepted ambiguous saves.'
Assert-True ($null -eq (Get-SE2LedgerPerformanceNative ($lines + @('Loading of save Empty World ended with exception')))) 'Accepted a failed load.'
Assert-True ($null -eq (Get-SE2LedgerPerformanceNative ($lines | Where-Object { $_ -notlike '*Starting save*' }))) 'Accepted missing save start.'
$start = [DateTimeOffset]::Parse('2026-12-04T12:00:00Z')
$samples = @(0..16 | ForEach-Object { [ordered]@{ utc = $start.AddSeconds($_).ToString('O'); seconds = $_; cpuSeconds = 3 * $_; workingSetBytes = 2MB } })
$check = [ordered]@{ performanceNative = $stats; performanceSamples = $samples; pluginLoadedTags = 0; addedPluginArguments = 0
    modAbsentSave = $true; exitCode = 0; cleanEngineShutdown = $true; loggedWarningsOrErrors = 0; worldLoads = 1; closeWindowCount = 1
    stoppedProcessCount = 0; protectedProcessCount = 0; focusSamples = 21; focusOwnedSamples = 0; focusViolation = $false }
$run = [guid]::NewGuid().ToString('N')
$baseline = Test-SE2LedgerPerformance @() $run $check
Assert-True ($baseline.failures.Count -eq 0 -and $baseline.process.off.singleCorePercent -eq 300 -and
    $baseline.process.off.peakWorkingSetMiB -eq 2 -and $baseline.process.off.samples -eq 11) 'Plugin-free process metrics mismatch.'
$check.addedPluginArguments = 1
Assert-True ('performanceNoPlugins' -in (Test-SE2LedgerPerformance @() $run $check).failures) 'Accepted a baseline plugin argument.'
Assert-True ((New-SE2LedgerProbe -RunId $run -Perf).Perf) 'Missing PERF config.'
$blocked = $false
try { $null = New-SE2LedgerProbe -RunId $run -Perf -Initialize } catch { $blocked = $true }
Assert-True $blocked 'Perf accepted scripted initialization before the matched native save.'
Write-Host 'PASS: matched native timing, plugin-free baseline, process sampling and perf guard.'
