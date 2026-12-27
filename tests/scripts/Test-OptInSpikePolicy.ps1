# Synthetic only: the R00.5 phase 3 opt-in spike helpers (docs/integration/OPTIN-SPIKE-RESULT.md). The Declare
# probe shapes, the withheld-launch event check and the Untouched and Withheld verdicts. No game lookup, no DLL
# load, no native process. PowerShell 5.1 and 7 compatible.
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.Common.ps1')
. (Join-Path $repo 'scripts/SE2.SaveGuard.ps1')
. (Join-Path $repo 'scripts/SE2.PreparedBuild.ps1')
. (Join-Path $repo 'scripts/SE2.MarkerSmoke.ps1')
. (Join-Path $repo 'scripts/SE2.LedgerSmoke.ps1')
function Assert-True([bool]$condition, [string]$message) { if (-not $condition) { throw $message } }
function Assert-Throws([scriptblock]$block, [string]$message) {
    $threw = $false
    try { & $block | Out-Null } catch { $threw = $true }
    if (-not $threw) { throw $message }
}
$run = [Guid]::NewGuid().ToString('N')
$save = 'IF-R00-' + $run

# ---- Declare probe shapes ----
$p = New-SE2LedgerProbe -RunId $run -Declare Withhold
Assert-True ($p.Declare -ceq 'Withhold' -and $p.Steps -eq 0 -and -not $p.Contains('SaveName')) 'Withhold probe.'
$p = New-SE2LedgerProbe -RunId $run -Steps 2 -SaveName $save -Declare OnSavedEntry
Assert-True ($p.Declare -ceq 'OnSavedEntry' -and $p.Steps -eq 2 -and $p.SaveName -ceq $save) 'OnSavedEntry probe.'
Assert-True (-not (New-SE2LedgerProbe -RunId $run).Contains('Declare')) 'Default probe must not declare.'
Assert-Throws { New-SE2LedgerProbe -RunId $run -Steps 1 -Declare Withhold } 'Withhold with steps accepted.'
$p = New-SE2LedgerProbe -RunId $run -SaveName $save -Declare Withhold
Assert-True ($p.SaveName -ceq $save -and $p.Steps -eq 0) 'Withhold with its own run save rejected.'
Assert-Throws { New-SE2LedgerProbe -RunId $run -Initialize -Declare OnSavedEntry } 'Declare with Initialize accepted.'
Assert-Throws { New-SE2LedgerProbe -RunId $run -Fill -Declare OnSavedEntry } 'Declare with Fill accepted.'
Assert-Throws { New-SE2LedgerProbe -RunId $run -Plant Oversize -Declare OnSavedEntry } 'Declare with a plant accepted.'
Assert-Throws { New-SE2LedgerProbe -RunId $run -Declare Always } 'Unknown declare mode accepted.'
$json = New-SE2LedgerProbe -RunId $run -Declare Withhold | ConvertTo-Json -Compress
Assert-True ($json.Contains('"Declare":"Withhold"')) 'Declare serialized.'

# ---- withheld launch events ----
function Ev([string]$Phase, [hashtable]$Extra = @{}) {
    $o = [ordered]@{ phase = $Phase; errorType = $null; runId = $run }
    foreach ($k in $Extra.Keys) { $o[$k] = $Extra[$k] }
    return [pscustomobject]$o
}
$clean = [ordered]@{ exitCode = 0; cleanEngineShutdown = $true; loggedWarningsOrErrors = 0; worldLoads = 1; closeWindowCount = 1
    stoppedProcessCount = 0; protectedProcessCount = 0; focusOwnedSamples = 0 }
$withhold = Ev 'pluginLoaded' @{ ledgerEnabled = $false; declare = 'Withhold'; armed = $false }
$armed = Ev 'pluginLoaded' @{ ledgerEnabled = $false; declare = 'OnSavedEntry'; armed = $true }
Assert-True (Test-SE2WithheldLaunch -Events @($withhold) -RunId $run -Check $clean -Declare Withhold).ok 'Clean withheld launch rejected.'
Assert-True (Test-SE2WithheldLaunch -Events @($armed) -RunId $run -Check $clean -Declare OnSavedEntry).ok 'Clean armed launch rejected.'
$r = Test-SE2WithheldLaunch -Events @($armed, (Ev 'savedEntryRead' @{ outcome = 'Declared' }), (Ev 'ledgerInit')) -RunId $run -Check $clean -Declare OnSavedEntry
Assert-True (-not $r.ok -and ($r.failures -join ';').Contains('ledgerActivity:savedEntryRead+ledgerInit')) 'Ledger activity on an untouched world accepted.'
$r = Test-SE2WithheldLaunch -Events @((Ev 'pluginLoaded' @{ ledgerEnabled = $true; declare = 'Withhold'; armed = $false })) -RunId $run -Check $clean -Declare Withhold
Assert-True (-not $r.ok -and $r.failures -contains 'pluginLoaded') 'An enabled ledger passed as withheld.'
$r = Test-SE2WithheldLaunch -Events @($withhold) -RunId $run -Check $clean -Declare OnSavedEntry
Assert-True (-not $r.ok -and $r.failures -contains 'pluginLoaded') 'Wrong declare mode accepted.'
$dirty = [ordered]@{} + $clean; $dirty.loggedWarningsOrErrors = 2
Assert-True (-not (Test-SE2WithheldLaunch -Events @($withhold) -RunId $run -Check $dirty -Declare Withhold).ok) 'Logged warnings accepted without -Observe.'
Assert-True (Test-SE2WithheldLaunch -Events @($withhold) -RunId $run -Check $dirty -Declare Withhold -Observe).ok 'Observe must leave the exit gate to the caller.'
$saveEvs = @((Ev 'saveRequested'), (Ev 'saveCompleted'))
Assert-True (Test-SE2WithheldLaunch -Events (@($withhold) + $saveEvs) -RunId $run -Check $clean -Declare Withhold -Saved).ok 'Withheld launch with its save rejected.'
$r = Test-SE2WithheldLaunch -Events (@($withhold) + $saveEvs) -RunId $run -Check $clean -Declare Withhold
Assert-True (-not $r.ok -and ($r.failures -join ';').Contains('ledgerActivity:saveRequested+saveCompleted')) 'A save accepted without -Saved.'
$r = Test-SE2WithheldLaunch -Events @($withhold, (Ev 'saveRequested'), (Ev 'saveFailed')) -RunId $run -Check $clean -Declare Withhold -Saved
Assert-True (-not $r.ok -and $r.failures -contains 'save:saveRequested+saveFailed') 'A failed save accepted.'
Assert-True (-not (Test-SE2WithheldLaunch -Events @($withhold) -RunId $run -Check $clean -Declare Withhold -Saved).ok) 'A missing save accepted.'
$r = Test-SE2WithheldLaunch -Events (@($withhold) + $saveEvs + @(Ev 'ledgerInit')) -RunId $run -Check $clean -Declare Withhold -Saved
Assert-True (-not $r.ok -and ($r.failures -join ';').Contains('ledgerActivity:ledgerInit')) 'Ledger activity beside the save accepted.'
$foreign = Ev 'pluginLoaded' @{ ledgerEnabled = $false; declare = 'Withhold'; armed = $false }; $foreign.runId = 'other'
Assert-True (-not (Test-SE2WithheldLaunch -Events @($foreign) -RunId $run -Check $dirty -Declare Withhold -Observe).ok) 'Foreign run event accepted.'

# ---- Test-SE2LedgerLaunch with a late declaration ----
$sha = 'A' * 64
$lateEvents = @($armed, (Ev 'savedEntryRead' @{ outcome = 'Declared' }),
    (Ev 'ledgerInit' @{ status = 'Valid'; mode = 'Active'; sha256 = $sha; bytes = 10; revision = 8; worldId = ('b' * 32) }),
    (Ev 'ledgerReady' @{ mode = 'Active'; revision = 8 }))
$expect = @{ Declare = 'OnSavedEntry'; Status = 'Valid'; Mode = 'Active'; Steps = 0; Save = $false; LoadedSha = $sha; LoadedRevision = 8 }
Assert-True (Test-SE2LedgerLaunch -Events $lateEvents -RunId $run -Check $clean -Expect $expect).ok 'Late declaration rejected.'
$noDeclare = @($lateEvents[0]) + @($lateEvents | Select-Object -Skip 2)
Assert-True ((Test-SE2LedgerLaunch -Events $noDeclare -RunId $run -Check $clean -Expect $expect).failures -contains 'lateDeclare') 'Missing late declaration accepted.'
$enabledLoad = @((Ev 'pluginLoaded' @{ ledgerEnabled = $true })) + @($lateEvents | Select-Object -Skip 1)
$plainExpect = $expect.Clone(); $plainExpect.Remove('Declare')
Assert-True ((Test-SE2LedgerLaunch -Events $enabledLoad -RunId $run -Check $clean -Expect $plainExpect).failures -contains 'unexpectedSavedEntryRead') 'A saved-entry read without the spike mode accepted.'

# ---- verdicts ----
$okFresh = [pscustomobject]@{ ok = $true; failures = @() }
$vanillaSave = [pscustomobject]@{ projectBundle = $false }
$loaded = [ordered]@{ timedOut = $false; worldLoadObserved = $true; loadFailed = $false }
Assert-True ((Get-SE2UntouchedVerdict -Fresh $okFresh -SaveInfo $vanillaSave -Plain $loaded).status -ceq 'passed') 'Untouched pass rejected.'
$v = Get-SE2UntouchedVerdict -Fresh $okFresh -SaveInfo ([pscustomobject]@{ projectBundle = $true }) -Plain $loaded
Assert-True ($v.status -ceq 'passed') 'A bundle-listing save with a clean plugin-free load must pass (bundle is recorded, not gated).'
$v = Get-SE2UntouchedVerdict -Fresh $okFresh -SaveInfo $vanillaSave -Plain ([ordered]@{ timedOut = $false; worldLoadObserved = $false; loadFailed = $true })
Assert-True ($v.status -ceq 'failed' -and $v.failures -contains 'pluginFreeLoadRefused' -and $v.failures -contains 'pluginFreeLoadFailed') 'A refused plugin-free load passed.'
Assert-True ((Get-SE2UntouchedVerdict -Fresh $okFresh -SaveInfo $null -Plain $null).failures -contains 'noSave') 'No save passed.'

$seed = [pscustomobject]@{ sha = $sha; revision = 8 }
$intact = [pscustomobject]@{ ok = $true }
$withheld = [ordered]@{ timedOut = $false; worldLoadObserved = $true; eventsOk = $true }
$withSave = [pscustomobject]@{ path = 'x' }
$noSave = [pscustomobject]@{ path = $null }
$v = Get-SE2WithheldVerdict -Withheld $withheld -ResultSave $withSave -Reload ([ordered]@{ status = 'Missing'; mode = 'Uninitialized' }) -Seed $seed -Original $intact
Assert-True ($v.status -ceq 'passed' -and $v.outcome -ceq 'Dropped') 'Dropped not recognized.'
$v = Get-SE2WithheldVerdict -Withheld $withheld -ResultSave $withSave -Reload ([ordered]@{ status = 'Valid'; mode = 'Active'; loadedSha = $sha; loadedRevision = 8 }) -Seed $seed -Original $intact
Assert-True ($v.status -ceq 'passed' -and $v.outcome -ceq 'Kept') 'Kept not recognized.'
$v = Get-SE2WithheldVerdict -Withheld $withheld -ResultSave $withSave -Reload ([ordered]@{ status = 'Valid'; mode = 'Active'; loadedSha = ('C' * 64); loadedRevision = 8 }) -Seed $seed -Original $intact
Assert-True ($v.status -ceq 'failed' -and $v.outcome -ceq 'Unexpected') 'A changed ledger passed as kept.'
$v = Get-SE2WithheldVerdict -Withheld ([ordered]@{ timedOut = $false; worldLoadObserved = $false; eventsOk = $true }) -ResultSave $noSave -Reload $null -Seed $seed -Original $intact
Assert-True ($v.status -ceq 'passed' -and $v.outcome -ceq 'Refused') 'Refused not recognized.'
$v = Get-SE2WithheldVerdict -Withheld $withheld -ResultSave $noSave -Reload $null -Seed $seed -Original $intact
Assert-True ($v.status -ceq 'blocked' -and $v.outcome -ceq 'LoadedNoSave') 'A load without a save must be blocked.'
$v = Get-SE2WithheldVerdict -Withheld $withheld -ResultSave $withSave -Reload ([ordered]@{ status = 'Missing'; mode = 'Uninitialized' }) -Seed $seed -Original ([pscustomobject]@{ ok = $false })
Assert-True ($v.status -ceq 'failed' -and $v.failures -contains 'originalNotIntact') 'Damaged original accepted.'
$v = Get-SE2WithheldVerdict -Withheld ([ordered]@{ timedOut = $false; worldLoadObserved = $true; eventsOk = $false }) -ResultSave $withSave -Reload ([ordered]@{ status = 'Missing'; mode = 'Uninitialized' }) -Seed $seed -Original $intact
Assert-True ($v.status -ceq 'failed' -and $v.failures -contains 'withheldEvents') 'Ledger activity in the withheld load accepted.'

# ---- launcher wiring ----
$launcher = Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw
foreach ($case in @('Untouched', 'NeverInitialized', 'Withheld', 'LateDeclare')) {
    Assert-True ($launcher.Contains("Invoke-SE2LedgerCase '$case'")) "Launcher case $case missing."
}
Assert-True ($launcher -match "\`$LedgerCase = @\('Roundtrip', 'Transfer', 'FutureVersion', 'Oversize', 'ModAbsent', 'UninstalledLoad'\)") 'The spike cases must stay out of the default set.'
Assert-True ($launcher.Contains('New-SE2LedgerProbe -RunId $runId -SaveName $save -Declare Withhold') -and
    $launcher.Contains('-Declare Withhold -Observe -Saved')) 'The withheld launch must save its own run save and require it.'

# ---- R00.5 phase 4: EnableFlow probe, launch verdict and the PlayerFresh / EnableFlow launcher cases ----
$p = New-SE2LedgerProbe -RunId $run -SaveName $save -Declare EnableFlow
Assert-True ($p.Declare -ceq 'EnableFlow' -and $p.Steps -eq 0 -and $p.SaveName -ceq $save) 'EnableFlow probe.'
Assert-Throws { New-SE2LedgerProbe -RunId $run -Declare EnableFlow } 'EnableFlow without its run save accepted.'
Assert-Throws { New-SE2LedgerProbe -RunId $run -Steps 1 -SaveName $save -Declare EnableFlow } 'EnableFlow with steps accepted.'
$sha = 'B' * 64
$wid = 'c' * 32
function EnableEvents([string]$Stage = 'Completed', [string]$InitStatus = 'Missing', [switch]$NoCapture, [switch]$EntryRead, [switch]$NoPanel, [switch]$TradingOff, [int]$Bindings = 0) {
    Ev 'pluginLoaded' @{ ledgerEnabled = $false; declare = 'EnableFlow'; armed = $false; withheld = $false; observing = $true }
    Ev 'enableStarted' @{ accepted = $true }
    Ev 'enableStage' @{ stage = 'Saving' }
    Ev 'enableLog' @{ message = 'Enable: armed the one-shot declare; reloading the saved world.' }
    Ev 'enableStage' @{ stage = 'Reloading' }
    Ev 'ledgerInit' @{ status = $InitStatus; mode = 'Uninitialized'; revision = -1; sha256 = $null; worldId = $null }
    if ($EntryRead) { Ev 'savedEntryRead' @{ outcome = 'Declared' } }
    Ev 'ledgerReady' @{ mode = 'Uninitialized'; revision = -1 }
    if (-not $NoCapture) { Ev 'captureCalled' @{ mode = 'Active'; revision = 0; sha256 = $sha; bytes = 900; worldId = $wid; onServerSceneThread = $true } }
    Ev 'enableStage' @{ stage = $Stage }
    Ev 'enableFinished' @{ stage = $Stage; mode = 'Active'; revision = 0; worldId = $wid; saveId = 'x'; message = 'done'
        panelOpen = (-not $NoPanel); panelExchangeTab = (-not $NoPanel); exchangeTrading = (-not $TradingOff); portBindings = $Bindings }
}
$enableCheck = [ordered]@{ exitCode = 0; cleanEngineShutdown = $true; loggedWarningsOrErrors = 0; worldLoads = 2; closeWindowCount = 1
    stoppedProcessCount = 0; protectedProcessCount = 0; saveFinishedLogLines = 2 }
$v = Test-SE2EnableFlowLaunch -Events @(EnableEvents) -RunId $run -Check $enableCheck
Assert-True ($v.ok -and $v.facts.savedSha -ceq $sha -and $v.facts.worldId -ceq $wid -and $v.facts.savedRevision -eq 0) ('Enable launch rejected: ' + ($v.failures -join ', '))
$v = Test-SE2EnableFlowLaunch -Events @(EnableEvents -Stage Failed) -RunId $run -Check $enableCheck
Assert-True (-not $v.ok -and $v.failures -contains 'enableFinished') 'A failed Enable accepted.'
$v = Test-SE2EnableFlowLaunch -Events @(EnableEvents -InitStatus Valid) -RunId $run -Check $enableCheck
Assert-True (-not $v.ok -and $v.failures -contains 'ledgerInit') 'An Enable on a world that already had a ledger accepted.'
$v = Test-SE2EnableFlowLaunch -Events @(EnableEvents -NoCapture) -RunId $run -Check $enableCheck
Assert-True (-not $v.ok -and $v.failures -contains 'noActiveCapture') 'An Enable without the final Active save accepted.'
$v = Test-SE2EnableFlowLaunch -Events @(EnableEvents -EntryRead) -RunId $run -Check $enableCheck
Assert-True (-not $v.ok -and $v.failures -contains 'unexpectedSavedEntryRead') 'A saved-entry read in the Enable launch accepted.'
$oneLoad = [ordered]@{} + $enableCheck
$oneLoad.worldLoads = 1
$v = Test-SE2EnableFlowLaunch -Events @(EnableEvents) -RunId $run -Check $oneLoad
Assert-True (-not $v.ok -and $v.failures -contains 'worldLoads:1') 'An Enable without the reload accepted.'
$v = Test-SE2EnableFlowLaunch -Events @(EnableEvents -NoPanel) -RunId $run -Check $enableCheck
Assert-True (-not $v.ok -and $v.failures -contains 'panelOnExchange') 'An Enable without the panel on the Exchange tab accepted.'
$v = Test-SE2EnableFlowLaunch -Events @(EnableEvents -TradingOff) -RunId $run -Check $enableCheck
Assert-True (-not $v.ok -and $v.failures -contains 'freshTradingOff') 'A newly enabled world with trading off accepted.'
$v = Test-SE2EnableFlowLaunch -Events @(EnableEvents -Bindings 1) -RunId $run -Check $enableCheck
Assert-True (-not $v.ok -and $v.failures -contains 'freshBindings') 'A newly enabled world with a bound port accepted.'
foreach ($case in @('PlayerFresh', 'EnableFlow')) {
    Assert-True ($launcher.Contains("Invoke-SE2LedgerCase '$case'")) "Launcher case $case missing."
}
Assert-True ($launcher.Contains("'declaredOnFreshWorld'") -and $launcher.Contains("'declaredOnVanillaSave'")) 'PlayerFresh must gate on nothing declared.'

# ---- v0.1.0 release check: PlayerLateDeclare (the PLAYER plugin on saves that already hold a ledger entry) ----
$logs = Join-Path ([IO.Path]::GetTempPath()) ('if-player-late-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $logs | Out-Null
try {
    @('2026-12-05 10:00:00.000 [Info] Plugin constructed; Player build.',
        '2026-12-05 10:00:05.000 [Info] Saved ledger entry read: Declared.',
        '2026-12-05 10:00:05.100 [Info] Ledger loaded: Rejected (FutureVersion).',
        '2026-12-05 10:01:00.000 [Info] Plugin disposed.') | Set-Content -LiteralPath (Join-Path $logs 'session-20261205-100000-42.log')
    $facts = Get-SE2PlayerLogFacts $logs
    Assert-True ((@($facts.savedEntryOutcomes) -join ',') -ceq 'Declared' -and (@($facts.ledgerLoaded) -join ',') -ceq 'Rejected (FutureVersion)' -and
        $facts.configureDeclared -eq 0 -and $facts.ledgerFailures -eq 0) 'Player log facts not parsed.'
} finally { Remove-Item -LiteralPath $logs -Recurse -Force }
function PlayerFacts([string[]]$Outcomes = @('Declared'), [string[]]$Loaded = @('Active (Valid)'), [int]$Configure = 0, [int]$Failures = 0) {
    [ordered]@{ constructed = 1; disposed = 1; savedEntryOutcomes = $Outcomes; ledgerLoaded = $Loaded; configureDeclared = $Configure; ledgerFailures = $Failures }
}
$playerCheck = [ordered]@{ exitCode = 0; cleanEngineShutdown = $true; loggedWarningsOrErrors = 0; worldLoads = 1; closeWindowCount = 1
    stoppedProcessCount = 0; protectedProcessCount = 0; pluginLoadedTags = 1
    saveDiff = [pscustomobject]@{ changed = @(); added = @(); removed = @(); rewritten = $false } }
$v = Test-SE2PlayerLateDeclareLaunch -Check $playerCheck -Player (PlayerFacts) -Events @() -RunId $run -ExpectLoaded 'Active (Valid)'
Assert-True $v.ok ('Player late-declare load rejected: ' + ($v.failures -join ', '))
$changedSave = [ordered]@{} + $playerCheck
$changedSave.saveDiff = [pscustomobject]@{ changed = @('sessioncomponents.vrb'); added = @(); removed = @(); rewritten = $true }
$v = Test-SE2PlayerLateDeclareLaunch -Check $changedSave -Player (PlayerFacts) -Events @() -RunId $run -ExpectLoaded 'Active (Valid)'
Assert-True (-not $v.ok -and $v.failures -contains 'playerOnlySaveChanged') 'A Player-alone load or reload that changed the save accepted.'
$noDiff = [ordered]@{} + $playerCheck
$noDiff.Remove('saveDiff')
$v = Test-SE2PlayerLateDeclareLaunch -Check $noDiff -Player (PlayerFacts) -Events @() -RunId $run -ExpectLoaded 'Active (Valid)'
Assert-True (-not $v.ok -and $v.failures -contains 'noSaveDiff') 'A Player-alone launch without a save diff accepted.'
$v = Test-SE2PlayerLateDeclareLaunch -Check $playerCheck -Player (PlayerFacts -Outcomes @()) -Events @() -RunId $run -ExpectLoaded 'Active (Valid)'
Assert-True (-not $v.ok -and $v.failures -contains 'savedEntryRead:') 'A Player load without a declare-on-read accepted.'
$v = Test-SE2PlayerLateDeclareLaunch -Check $playerCheck -Player (PlayerFacts -Outcomes @('Declared', 'AlreadyDeclared')) -Events @() -RunId $run -ExpectLoaded 'Active (Valid)'
Assert-True (-not $v.ok) 'A second saved-entry read accepted.'
$v = Test-SE2PlayerLateDeclareLaunch -Check $playerCheck -Player (PlayerFacts -Loaded @()) -Events @() -RunId $run -ExpectLoaded 'Active (Valid)'
Assert-True (-not $v.ok -and $v.failures -contains 'ledgerLoaded:') 'A Player load without "Ledger loaded" accepted (the entry would be dropped).'
$v = Test-SE2PlayerLateDeclareLaunch -Check $playerCheck -Player (PlayerFacts -Loaded @('Missing (Uninitialized)')) -Events @() -RunId $run -ExpectLoaded 'Rejected (FutureVersion)'
Assert-True (-not $v.ok) 'A wrong loaded state accepted.'
$v = Test-SE2PlayerLateDeclareLaunch -Check $playerCheck -Player (PlayerFacts -Configure 1) -Events @() -RunId $run -ExpectLoaded 'Active (Valid)'
Assert-True (-not $v.ok -and $v.failures -contains 'configureDeclared') 'A configure-time declare accepted.'
$v = Test-SE2PlayerLateDeclareLaunch -Check $playerCheck -Player (PlayerFacts -Failures 1) -Events @() -RunId $run -ExpectLoaded 'Active (Valid)'
Assert-True (-not $v.ok -and $v.failures -contains 'ledgerFailureLogged') 'A logged ledger failure accepted.'
$noPlugin = [ordered]@{} + $playerCheck
$noPlugin.pluginLoadedTags = 0
$v = Test-SE2PlayerLateDeclareLaunch -Check $noPlugin -Player (PlayerFacts) -Events @() -RunId $run -ExpectLoaded 'Active (Valid)'
Assert-True (-not $v.ok -and $v.failures -contains 'playerPluginNotLoaded') 'A launch without the Player plugin accepted.'
$v = Test-SE2PlayerLateDeclareLaunch -Check $playerCheck -Player (PlayerFacts) -Events @(Ev 'pluginLoaded' @{}) -RunId $run -ExpectLoaded 'Active (Valid)'
Assert-True (-not $v.ok -and $v.failures -contains 'unexpectedEvents') 'Observations in a Player-alone launch accepted.'
$savedCheck = [ordered]@{} + $playerCheck
$savedCheck['saveFinishedLogLines'] = 1
$savedCheck['saveContainerOnDisk'] = $true
$savedCheck.saveDiff = [pscustomobject]@{ changed = @('savegame.vrb'); added = @(); removed = @(); rewritten = $true }
$saveEvents = @((Ev 'pluginLoaded' @{ saveName = $save }), (Ev 'saveRequested' @{ saveName = $save }), (Ev 'saveCompleted' @{ saveName = $save; result = 'Success' }))
$v = Test-SE2PlayerLateDeclareLaunch -Check $savedCheck -Player (PlayerFacts) -Events $saveEvents -RunId $run -ExpectLoaded 'Active (Valid)' -Saved
Assert-True $v.ok ('Player save launch rejected: ' + ($v.failures -join ', '))
$v = Test-SE2PlayerLateDeclareLaunch -Check $savedCheck -Player (PlayerFacts) -Events @($saveEvents[0], $saveEvents[1], (Ev 'saveFailed' @{})) -RunId $run -ExpectLoaded 'Active (Valid)' -Saved
Assert-True (-not $v.ok) 'A failed Player save accepted.'
$noSaveLine = [ordered]@{} + $savedCheck
$noSaveLine.saveFinishedLogLines = 0
$v = Test-SE2PlayerLateDeclareLaunch -Check $noSaveLine -Player (PlayerFacts) -Events $saveEvents -RunId $run -ExpectLoaded 'Active (Valid)' -Saved
Assert-True (-not $v.ok -and $v.failures -contains 'saveFinishedLogLines') 'A save without the engine log line accepted.'
Assert-True ($launcher.Contains("Invoke-SE2LedgerCase 'PlayerLateDeclare'") -and $launcher.Contains("foreach (`$variant in @('Active', 'FutureVersion'))") -and
    $launcher.Contains("Invoke-SE2LedgerStep 'dev-verify'") -and $launcher.Contains("`$options['SaveProbe'] = `$save")) 'PlayerLateDeclare wiring (seeds, Player save, Dev byte check) missing.'
Assert-True ($launcher.Contains("'IF_R00_SAVE_PROBE_CONFIG'") -and $launcher.Contains('The save probe runs only in a Ledger launch without the ledger driver.')) 'The save probe must never run with the ledger driver.'

# ---- v0.2.0 release check: PlayerExchange (the PLAYER plugin's retail Exchange reader behind its gates) ----
$logs = Join-Path ([IO.Path]::GetTempPath()) ('if-player-exchange-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $logs | Out-Null
try {
    @('2026-12-06 10:00:00.000 [Info] Plugin constructed; Player build.',
        '2026-12-06 10:00:04.000 [Info] Exchange host: retail port reader; trading on in settings.',
        '2026-12-06 10:00:05.000 [Info] Saved ledger entry read: Declared.',
        '2026-12-06 10:00:05.100 [Info] Ledger loaded: Active (Valid).',
        '2026-12-06 10:00:07.000 [Info] Exchange ports read: 1 of 1 bound; writers Unknown.',
        '2026-12-06 10:01:07.000 [Info] Exchange ports read: 1 of 1 bound; writers Isolated.',
        '2026-12-06 10:01:40.000 [Info] Plugin disposed.') | Set-Content -LiteralPath (Join-Path $logs 'session-20261206-100000-42.log')
    $facts = Get-SE2PlayerLogFacts $logs
    Assert-True ((@($facts.exchangeHost) -join '|') -ceq 'retail port reader; trading on in settings' -and @($facts.exchangePortReads).Count -eq 2 -and
        $facts.exchangeUnavailable -eq 0 -and $facts.failures -eq 0) 'Player Exchange log facts not parsed.'
    Assert-True (@(Get-SE2PlayerExchangeFailures -Player $facts -TradingOn).Count -eq 0) 'A Player launch that read its bound port as Isolated rejected.'
    Assert-True (@(Get-SE2PlayerExchangeFailures -Player $facts) -contains 'exchangeHost:retail port reader; trading on in settings') 'Trading on accepted as the off launch.'
} finally { Remove-Item -LiteralPath $logs -Recurse -Force }
function ExchangeFacts([string[]]$Host_ = @('retail port reader; trading on in settings'), [string[]]$Reads = @('1 of 1 bound; writers Isolated'), [int]$Errors = 0) {
    [ordered]@{ exchangeHost = $Host_; exchangePortReads = $Reads; exchangeUnavailable = $Errors }
}
Assert-True (@(Get-SE2PlayerExchangeFailures -Player (ExchangeFacts -Reads @('1 of 1 bound; writers Unknown')) -TradingOn) -contains 'noIsolatedPortRead:1 of 1 bound; writers Unknown') 'A port that never read Isolated accepted.'
Assert-True (@(Get-SE2PlayerExchangeFailures -Player (ExchangeFacts -Reads @('0 of 1 bound; writers none')) -TradingOn).Count -eq 1) 'An unread bound port accepted.'
# The W2 seed binds a second (Shared-refusal) port whose container is gone by the end; it is bound but not read.
Assert-True (@(Get-SE2PlayerExchangeFailures -Player (ExchangeFacts -Reads @('1 of 2 bound; writers Unknown', '1 of 2 bound; writers Isolated')) -TradingOn).Count -eq 0) 'The W2 seed (one read port of two bound, Isolated after the settle) rejected.'
Assert-True (@(Get-SE2PlayerExchangeFailures -Player (ExchangeFacts -Reads @('1 of 1 bound; writers Isolated', '1 of 1 bound; writers Unknown')) -TradingOn).Count -eq 1) 'A port that fell back from Isolated accepted (the last read decides).'
Assert-True (@(Get-SE2PlayerExchangeFailures -Player (ExchangeFacts -Reads @('3 of 2 bound; writers Isolated,Isolated,Isolated')) -TradingOn).Count -eq 1) 'More read ports than bound accepted.'
Assert-True (@(Get-SE2PlayerExchangeFailures -Player (ExchangeFacts -Reads @('2 of 2 bound; writers Isolated,Shared')) -TradingOn).Count -eq 1) 'A shared port accepted as isolated.'
Assert-True (@(Get-SE2PlayerExchangeFailures -Player (ExchangeFacts -Errors 1) -TradingOn) -contains 'exchangeReadErrors') 'A reader exception accepted.'
Assert-True (@(Get-SE2PlayerExchangeFailures -Player (ExchangeFacts -Host_ @('unavailable (no port reader); the Exchange tab stays read-only')) -TradingOn).Count -ge 1) 'A Player build without the reader accepted.'
$off = ExchangeFacts -Host_ @('retail port reader; trading off in settings') -Reads @()
Assert-True (@(Get-SE2PlayerExchangeFailures -Player $off).Count -eq 0) 'The trading-off launch rejected.'
$offRead = ExchangeFacts -Host_ @('retail port reader; trading off in settings')
Assert-True (@(Get-SE2PlayerExchangeFailures -Player $offRead) -contains 'portReadWhileOff:1 of 1 bound; writers Isolated') 'A port read with trading off accepted.'
Assert-True (@(Get-SE2PlayerExchangeFailures -Player $null) -contains 'noPlayerLog') 'A missing Player log accepted.'
Assert-True ($launcher.Contains("Invoke-SE2LedgerCase 'PlayerExchange'") -and $launcher.Contains("foreach (`$step in @('on', 'off'))") -and
    $launcher.Contains("-Spike W2Survey) ``") -and $launcher.Contains("@{ Plugins = `$playerOnly; MinWorldSeconds = 90 }") -and
    $launcher.Contains("Get-SE2PlayerExchangeFailures -Player `$read.Check.player -TradingOn:(`$step -eq 'on')") -and
    $launcher.Contains("-ExpectLoaded 'Active (Valid)'")) 'PlayerExchange wiring (W2 seed, Player on and off, verdicts) missing.'
Write-Host 'Opt-in spike policy checks passed.'
