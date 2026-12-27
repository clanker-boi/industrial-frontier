# Synthetic only: EDGE-015 ledger case (f) UninstalledLoad - a save the mod touched, loaded with no
# plugins. Save metadata/manifest helpers, result-save selection, the verdict and launcher wiring.
# No game lookup, no DLL load, no native process. PowerShell 5.1 and 7 compatible.
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.Common.ps1')
. (Join-Path $repo 'scripts/SE2.SaveGuard.ps1')
. (Join-Path $repo 'scripts/SE2.PreparedBuild.ps1')
. (Join-Path $repo 'scripts/SE2.MarkerSmoke.ps1')
. (Join-Path $repo 'scripts/SE2.LedgerSmoke.ps1')
function Assert-True([bool]$condition, [string]$message) { if (-not $condition) { throw $message } }
function New-Save([string]$Dir, [string]$Bundles, [string]$Kind, [string]$Components) {
    New-Item -ItemType Directory -Path $Dir -Force | Out-Null
    ('{"$Bundles":{' + $Bundles + '},"$Value":{"Meta":{"SaveKind":"' + $Kind + '"}}}') | Set-Content -LiteralPath (Join-Path $Dir '.container-info') -Encoding ascii
    $Components | Set-Content -LiteralPath (Join-Path $Dir 'sessioncomponents.vrb') -Encoding ascii
    'world' | Set-Content -LiteralPath (Join-Path $Dir 'savegame.vrb') -Encoding ascii
}
$modded = '"Game2":"4.0.0.3169","IndustrialFrontier":"1.0.0.0","VRage":"4.0.0.3169"'
$vanilla = '"Game2":"4.0.0.3169","VRage":"4.0.0.3169"'

$scratch = Join-Path ([IO.Path]::GetTempPath()) ('if-uninstalled-policy-' + [Guid]::NewGuid().ToString('N'))
try {
    # ---- save metadata and the session-components size ----
    $seed = Join-Path $scratch 'seed'
    New-Save $seed $modded 'Manual' 'xx IndustrialFrontier:LedgerObjectBuilder yy IndustrialFrontier zz'
    $info = Get-SE2LedgerSaveInfo $seed
    Assert-True ($info.projectBundle -and $info.saveKind -ceq 'Manual' -and $info.sessionComponentsBytes -gt 0) 'Modded save facts.'
    $plain = Join-Path $scratch 'plain'
    New-Save $plain $vanilla 'Autosave' 'no project here'
    $info = Get-SE2LedgerSaveInfo $plain
    Assert-True (-not $info.projectBundle -and $info.saveKind -ceq 'Autosave' -and $info.sessionComponentsBytes -gt 0) 'Vanilla save facts.'
    Write-Host 'PASS: save facts report the project bundle, the save kind and the session-components size.'

    # ---- manifests: an in-place rewrite is visible, .backups alone is not a rewrite ----
    $before = Get-SE2LedgerSaveManifest $seed
    Assert-True (@($before).Count -eq 3 -and @($before | Where-Object { $_.path -ceq 'sessioncomponents.vrb' }).Count -eq 1) 'Manifest shape.'
    $same = Compare-SE2LedgerSaveManifest -Before $before -After (Get-SE2LedgerSaveManifest $seed)
    Assert-True (-not $same.rewritten -and @($same.changed).Count -eq 0) 'Unchanged save reported as rewritten.'
    New-Item -ItemType Directory -Path (Join-Path $seed '.backups/1') -Force | Out-Null
    'old' | Set-Content -LiteralPath (Join-Path $seed '.backups/1/savegame.vrb') -Encoding ascii
    $backupOnly = Compare-SE2LedgerSaveManifest -Before $before -After (Get-SE2LedgerSaveManifest $seed)
    Assert-True (-not $backupOnly.rewritten -and @($backupOnly.added) -contains '.backups/1/savegame.vrb') 'Backups alone counted as a rewrite.'
    'rewritten' | Set-Content -LiteralPath (Join-Path $seed 'sessioncomponents.vrb') -Encoding ascii
    $inPlace = Compare-SE2LedgerSaveManifest -Before $before -After (Get-SE2LedgerSaveManifest $seed)
    Assert-True ($inPlace.rewritten -and (@($inPlace.changed) -join ';') -ceq 'sessioncomponents.vrb') 'In-place rewrite missed.'
    Write-Host 'PASS: manifests detect an in-place rewrite and ignore the engine backup copies.'

    # ---- which save the plugin-free load left behind ----
    $games = Join-Path $scratch 'SaveGames'
    $loaded = Join-Path $games 'IF-R00-x'
    New-Save $loaded $modded 'Manual' 'IndustrialFrontier'
    $loadedBefore = Get-SE2LedgerSaveManifest $loaded
    $none = Select-SE2UninstalledResultSave -SaveGames $games -LoadedName 'IF-R00-x' -Before $loadedBefore
    Assert-True ($none.kind -ceq 'none' -and $null -eq $none.path -and $none.loadedPresent) 'Untouched load reported a result save.'
    New-Save (Join-Path $games 'IF-R00-x (autosave)') $vanilla 'Autosave' 'none'
    $separate = Select-SE2UninstalledResultSave -SaveGames $games -LoadedName 'IF-R00-x' -Before $loadedBefore
    Assert-True ($separate.kind -ceq 'separate' -and (Split-Path -Leaf $separate.path) -ceq 'IF-R00-x (autosave)') 'Separate autosave not selected.'
    New-Save (Join-Path $games 'Other') $vanilla 'Autosave' 'none'
    Assert-True ((Select-SE2UninstalledResultSave -SaveGames $games -LoadedName 'IF-R00-x' -Before $loadedBefore).kind -ceq 'ambiguous') 'Two candidate saves not ambiguous.'
    Remove-Item -LiteralPath (Join-Path $games 'Other'), (Join-Path $games 'IF-R00-x (autosave)') -Recurse -Force
    'vanilla now' | Set-Content -LiteralPath (Join-Path $loaded 'sessioncomponents.vrb') -Encoding ascii
    $rewrite = Select-SE2UninstalledResultSave -SaveGames $games -LoadedName 'IF-R00-x' -Before $loadedBefore
    Assert-True ($rewrite.kind -ceq 'inPlace' -and $rewrite.path -ceq $loaded -and $rewrite.loadedDiff.rewritten) 'In-place autosave not selected.'
    Write-Host 'PASS: the result save is a single new save folder, else the loaded folder only if it was rewritten.'
} finally { Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction SilentlyContinue }

# ---- log digest keeps warnings, saves and project lines, never config JSON or command lines ----
$lines = @(
    '{"$Bundles": {"Game2": "4.0.0.3169","IndustrialFrontier": "1.0.0.0"},"$Type": "x"}',
    '2026-12-03 13:00:00.000 - Main Thread ->  Running application with arguments: -plugins:IndustrialFrontier.SE2.Plugin.dll',
    '2026-12-03 13:00:01.000 - Main Thread ->  Loading save IF-R00-x - version: 4.0.0.3169 ',
    '2026-12-03 13:00:02.000 - Main Thread ->  Warning: Unknown bundle IndustrialFrontier',
    '2026-12-03 13:00:03.000 - In-Process Server Thread ->  [Saving] Starting autosave IF-R00-x',
    '2026-12-03 13:00:04.000 - Main Thread ->  [Saving] Finished autosave IF-R00-x: Success',
    '2026-12-03 13:00:05.000 - Main Thread ->  Error: Loading of save ''IF-R00-x'' ended with exception.',
    '2026-12-03 13:00:05.100 - Main Thread ->  Info: [UI] Showing Popup Dialog: Loading Failed (x.def)',
    '2026-12-03 13:00:09.000 - Main Thread ->  Exception occurred: Keen.VRage.Core.Platform.CrashReporting.FirstLogMessageException: Error: line 4',
    '2026-12-03 13:00:09.100 - Main Thread ->  [Crash Handler]: Restarting To Report')
$digest = Get-SE2UninstalledLogDigest -Lines $lines
Assert-True (@($digest.warnings).Count -eq 2 -and @($digest.saves).Count -eq 2 -and @($digest.loads).Count -eq 2) 'Digest buckets.'
Assert-True (@($digest.ui).Count -eq 1 -and @($digest.exit).Count -eq 2 -and @($digest.exceptions).Count -eq 2) 'Digest must keep the popup and the report exit path.'
Assert-True (@($digest.project).Count -eq 1 -and $digest.project[0].Contains('Unknown bundle')) 'Digest must keep project lines but drop config JSON and command lines.'
Write-Host 'PASS: the uninstalled-load digest keeps warnings, save/load/failure lines, popups, the exit path and project lines only.'

# ---- verdict ----
$loadedSaved = [ordered]@{ timedOut = $false; worldLoadObserved = $true }
$okOriginal = [pscustomobject]@{ ok = $true; facts = @{ status = 'Valid' } }
$badOriginal = [pscustomobject]@{ ok = $false; facts = @{ status = 'Missing' } }
$missingReload = [pscustomobject]@{ ok = $true; facts = @{ status = 'Missing'; mode = 'Uninitialized' } }
$validReload = [pscustomobject]@{ ok = $false; facts = @{ status = 'Valid'; mode = 'Active' } }
$wrongReload = [pscustomobject]@{ ok = $false; facts = @{ status = 'Corrupt'; mode = 'Rejected' } }
$saved = [pscustomobject]@{ path = 'X:\SaveGames\IF-R00-x' }
$noSave = [pscustomobject]@{ path = $null }
$v = Get-SE2UninstalledLoadVerdict -Uninstalled $loadedSaved -ResultSave $saved -Reload $missingReload -Original $okOriginal
Assert-True ($v.status -ceq 'passed' -and $v.outcome -ceq 'LoadedAndSaved') 'Predicted data loss with an intact original not passed.'
$v = Get-SE2UninstalledLoadVerdict -Uninstalled $loadedSaved -ResultSave $saved -Reload $validReload -Original $okOriginal
Assert-True ($v.status -ceq 'failed' -and $v.outcome -ceq 'LoadedAndSavedLedgerSurvived') 'A surviving ledger must contradict ADR-007 loudly.'
$v = Get-SE2UninstalledLoadVerdict -Uninstalled $loadedSaved -ResultSave $saved -Reload $wrongReload -Original $okOriginal
Assert-True ($v.status -ceq 'failed' -and $v.failures -contains 'reloadNotMissingUninitialized') 'Wrong reload status accepted.'
$v = Get-SE2UninstalledLoadVerdict -Uninstalled $loadedSaved -ResultSave $saved -Reload $null -Original $okOriginal
Assert-True ($v.status -ceq 'failed' -and $v.failures -contains 'noReload') 'Missing reload accepted.'
$v = Get-SE2UninstalledLoadVerdict -Uninstalled $loadedSaved -ResultSave $saved -Reload $missingReload -Original $badOriginal
Assert-True ($v.status -ceq 'failed' -and $v.failures -contains 'originalNotIntact') 'Damaged original accepted.'
$v = Get-SE2UninstalledLoadVerdict -Uninstalled $loadedSaved -ResultSave $noSave -Reload $null -Original $okOriginal
Assert-True ($v.status -ceq 'blocked' -and $v.outcome -ceq 'LoadedNoSave') 'A load with no save must be blocked, not passed.'
$v = Get-SE2UninstalledLoadVerdict -Uninstalled ([ordered]@{ timedOut = $true; worldLoadObserved = $false }) -ResultSave $noSave -Reload $null -Original $okOriginal
Assert-True ($v.status -ceq 'blocked' -and $v.outcome -ceq 'Blocked') 'A timed-out (prompted) launch must be blocked.'
$v = Get-SE2UninstalledLoadVerdict -Uninstalled ([ordered]@{ timedOut = $false; worldLoadObserved = $false }) -ResultSave $noSave -Reload $null -Original $okOriginal
Assert-True ($v.status -ceq 'passed' -and $v.outcome -ceq 'Refused') 'A clean refusal is a recorded finding.'
$v = Get-SE2UninstalledLoadVerdict -Uninstalled ([ordered]@{ timedOut = $true; worldLoadObserved = $false }) -ResultSave $noSave -Reload $null -Original $badOriginal
Assert-True ($v.status -ceq 'failed') 'A damaged original must fail even when blocked.'
Write-Host 'PASS: the verdict passes only predicted loss or a clean refusal with an intact original; prompts/no-save are blocked.'

# ---- launcher wiring (source checks) ----
$launcher = Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw
Assert-True ($launcher -cmatch '\$LedgerCase\s*=\s*@\([^\r\n)]*''UninstalledLoad''') 'UninstalledLoad must be a default ledger case.'
Assert-True ($launcher.Contains("Invoke-SE2LedgerLaunch 'uninstalled' `$null ('-start:' + `$save) '' @{ Observe = `$true")) 'The uninstalled load must start the copied save with no plugins.'
Assert-True ($launcher.Contains("CloseAfterEngineLog = '\[Saving\] Finished (autosave|save) .*: Success|Loading of save .* ended with exception'") -and $launcher.Contains('NoLoadCloseSeconds = 150')) 'The uninstalled load must wait for the engine autosave and close a world that never loads.'
Assert-True ($launcher.Contains("Invoke-SE2LedgerStep 'reload-with-plugin' (New-SE2LedgerProbe -RunId `$runId -Steps 1) ('-start:' + `$reloadSave)")) 'The result save must be reloaded with the plugins.'
Assert-True ($launcher.Contains("Invoke-SE2LedgerStep 'original-reload' (New-SE2LedgerProbe -RunId `$seedRun) ('-start:' + `$seedSave)")) 'The original seed save must be reloaded in place.'
Assert-True ($launcher.Contains('LoadedSha = $seed.facts.savedSha') -and $launcher.Contains('Get-SE2UninstalledLoadVerdict -Uninstalled $plain.Check')) 'Original hash check or verdict not wired.'
Assert-True ($launcher.Contains('if (-not $seedInfo.projectBundle)')) 'The seed save must list the project bundle.'
# Observe never relaxes isolation: a Steam relaunch or foreign process still throws.
Assert-True ($launcher.Contains('if ($timedOut -and -not $Observe)') -and $launcher.Contains('if (($reportRestartLogged -or $reporters.Count) -and -not $Observe)')) 'Observe must only relax timeout and report-path throws.'
Assert-True ($launcher -match "if \(\`$relaunchLogged -or \`$foreign\.Count\) \{\r?\n\s+throw") 'Steam relaunch/foreign process must still abort under Observe.'
# A failed load still logs LOADING_TIME_FULL|WorldTransitionToGame (EDGE-015 first run): observe must check the failure line.
Assert-True ($launcher.Contains('WorldLoadObserved = ($null -ne $worldLoadedAt -and -not $loadFailed)') -and $launcher.Contains("-Pattern 'Loading of save .* ended with exception' -Quiet")) 'A failed load must not count as a loaded world.'
Assert-True ($launcher.Contains('Enter-SE2LedgerRun $seedRun -Reenter') -and $launcher.Contains("'ledger run re-entry'")) 'Re-entry must be explicit and accept only this suite''s marked folder.'
$observeUses = ([regex]::Matches($launcher, 'Observe = \$true')).Count
# (f), plus the opt-in spike's shared plugin-free/withheld load options, its Untouched plugin-free load and
# phase 4's PlayerFresh plugin-free load of the Player build's vanilla save, and W3's NeverEnabled plugin-free load, and R02's SpawnedPort plugin-free copy.
Assert-True ($observeUses -eq 6) 'Only the uninstalled and opt-in spike loads may observe instead of asserting.'
Write-Host 'PASS: UninstalledLoad is wired: seed with plugins, plugin-free observe load, plugin reload and in-place original reload.'
