# Synthetic only: EDGE-013 ledger save/reload acceptance, save copies and launcher wiring. No game
# lookup, no DLL load, no native process. PowerShell 5.1 and 7 compatible.
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.Common.ps1')
. (Join-Path $repo 'scripts/SE2.SaveGuard.ps1')
. (Join-Path $repo 'scripts/SE2.PreparedBuild.ps1')
. (Join-Path $repo 'scripts/SE2.MarkerSmoke.ps1')
. (Join-Path $repo 'scripts/SE2.LedgerSmoke.ps1')
function Assert-True([bool]$condition, [string]$message) { if (-not $condition) { throw $message } }

$run = [Guid]::NewGuid().ToString('N')
$world = [Guid]::NewGuid().ToString('N')
$empty = 'E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855'
$shaA = ('A' * 64); $shaB = ('B' * 64); $shaP = ('C' * 64)
function Ev([string]$phase, [hashtable]$detail = @{}) {
    $data = [ordered]@{ phase = $phase; errorType = $null; runId = $run }
    foreach ($key in $detail.Keys) { $data[$key] = $detail[$key] }
    return ($data | ConvertTo-Json -Compress | ConvertFrom-Json)
}
function CleanCheck([switch]$Save) {
    $c = [ordered]@{ exitCode = 0; cleanEngineShutdown = $true; loggedWarningsOrErrors = 0; worldLoads = 1
        closeWindowCount = 1; stoppedProcessCount = 0; protectedProcessCount = 0; pluginLoadedTags = 2 }
    if ($Save) { $c['saveContainerOnDisk'] = $true; $c['saveFinishedLogLines'] = 1 }
    return $c
}
function Applied([int]$n, [long]$from) { @(0..($n - 1) | ForEach-Object { Ev 'commandApplied' @{ step = $_; revision = $from + $_ + 1 } }) }
function Cap([string]$sha, [long]$rev, [string]$mode = 'Active') { Ev 'captureCalled' @{ sha256 = $sha; revision = $rev; mode = $mode; bytes = 10; worldId = $world } }

# ---- (a) first cycle: Missing -> explicit Initialize + Fill -> steps -> save ----
function FirstCycle {
    @((Ev 'pluginLoaded' @{ ledgerEnabled = $true }),
        (Ev 'ledgerInit' @{ status = 'Missing'; mode = 'Uninitialized'; revision = -1; sha256 = $empty; bytes = 0 }),
        (Ev 'userMessage' @{ mode = 'Uninitialized'; message = 'If this world used Industrial Frontier before, its data was lost when it was saved without the mod; load a save made with it.' }),
        (Cap $empty -1 'Uninitialized'),
        (Ev 'ledgerReady' @{ mode = 'Uninitialized'; revision = -1 }),
        (Ev 'initialized' @{ accepted = $true; worldId = $world; revision = 0 })) + @(Applied 4 0) +
        @((Ev 'saveRequested'), (Cap $shaA 4), (Ev 'saveCompleted'), (Cap $shaA 4))
}
$firstExpect = @{ Status = 'Missing'; Mode = 'Uninitialized'; Initialize = $true; Steps = 4; Save = $true; Message = 'saved without the mod' }
$first = Test-SE2LedgerLaunch -Events (FirstCycle) -RunId $run -Check (CleanCheck -Save) -Expect $firstExpect
Assert-True $first.ok ('Good first cycle rejected: ' + ($first.failures -join ', '))
Assert-True ($first.facts.savedSha -ceq $shaA -and $first.facts.savedRevision -eq 4 -and $first.facts.worldId -ceq $world) 'First cycle facts.'
$noInit = @(FirstCycle | Where-Object { $_.phase -ne 'initialized' })
Assert-True (-not (Test-SE2LedgerLaunch -Events $noInit -RunId $run -Check (CleanCheck -Save) -Expect $firstExpect).ok) 'Missing explicit initialize accepted.'
$noMessage = @(FirstCycle | Where-Object { $_.phase -ne 'userMessage' })
Assert-True (-not (Test-SE2LedgerLaunch -Events $noMessage -RunId $run -Check (CleanCheck -Save) -Expect $firstExpect).ok) 'Missing warning accepted.'
$staleSave = FirstCycle; $staleSave[-3] = Cap $shaB 3
Assert-True (-not (Test-SE2LedgerLaunch -Events $staleSave -RunId $run -Check (CleanCheck -Save) -Expect $firstExpect).ok) 'Save of a stale revision accepted.'
$exitDiffers = FirstCycle; $exitDiffers[-1] = Cap $shaB 4
Assert-True (-not (Test-SE2LedgerLaunch -Events $exitDiffers -RunId $run -Check (CleanCheck -Save) -Expect $firstExpect).ok) 'Later capture with different bytes accepted.'
$refused = @(FirstCycle); $refused[7] = Ev 'commandRefused' @{ step = 1 }
Assert-True (-not (Test-SE2LedgerLaunch -Events $refused -RunId $run -Check (CleanCheck -Save) -Expect $firstExpect).ok) 'Refused command on an Active ledger accepted.'
$noWindow = @(FirstCycle | Select-Object -First 11) + @((Ev 'saveCompleted'))
Assert-True (-not (Test-SE2LedgerLaunch -Events $noWindow -RunId $run -Check (CleanCheck -Save) -Expect $firstExpect).ok) 'Save without a capture in its window accepted.'
foreach ($bad in @('saveFailed', 'ledgerFailed')) {
    Assert-True (-not (Test-SE2LedgerLaunch -Events (@(FirstCycle) + @(Ev $bad)) -RunId $run -Check (CleanCheck -Save) -Expect $firstExpect).ok) "$bad accepted."
}
foreach ($field in @('exitCode', 'cleanEngineShutdown', 'loggedWarningsOrErrors', 'worldLoads', 'closeWindowCount',
        'stoppedProcessCount', 'protectedProcessCount', 'saveContainerOnDisk', 'saveFinishedLogLines')) {
    $check = CleanCheck -Save
    $check[$field] = $(switch ($field) {
        'exitCode' { 1 } 'cleanEngineShutdown' { $false } 'loggedWarningsOrErrors' { 1 } 'worldLoads' { 0 }
        'closeWindowCount' { 0 } 'stoppedProcessCount' { 1 } 'protectedProcessCount' { 1 }
        'saveContainerOnDisk' { $false } 'saveFinishedLogLines' { 0 } })
    $result = Test-SE2LedgerLaunch -Events (FirstCycle) -RunId $run -Check $check -Expect $firstExpect
    Assert-True (-not $result.ok -and ($result.failures -contains $field)) "First cycle accepted bad $field."
}
$foreign = @(FirstCycle); $foreign[1] = ($foreign[1] | ConvertTo-Json | ConvertFrom-Json); $foreign[1].runId = [Guid]::NewGuid().ToString('N')
Assert-True (-not (Test-SE2LedgerLaunch -Events $foreign -RunId $run -Check (CleanCheck -Save) -Expect $firstExpect).ok) 'Foreign-run event accepted.'
Write-Host 'PASS: the first cycle needs Missing, the warning, an explicit Initialize, every step applied and the saved revision.'

# ---- (a) later cycles and (b) transfer: loaded bytes equal the previous save ----
function Reload([string]$loaded, [long]$rev, [int]$steps, [switch]$Save) {
    $e = @((Ev 'pluginLoaded' @{ ledgerEnabled = $true }),
        (Ev 'ledgerInit' @{ status = 'Valid'; mode = 'Active'; revision = $rev; sha256 = $loaded; worldId = $world }),
        (Cap $loaded $rev), (Ev 'ledgerReady' @{ mode = 'Active'; revision = $rev }))
    if ($steps) { $e += @(Applied $steps $rev) }
    if ($Save) { $e += @((Ev 'saveRequested'), (Cap $shaB ($rev + $steps)), (Ev 'saveCompleted')) }
    return $e
}
$reloadExpect = @{ Status = 'Valid'; Mode = 'Active'; Steps = 2; Save = $true; LoadedSha = $shaA; LoadedRevision = 4; WorldId = $world }
$cycle = Test-SE2LedgerLaunch -Events (Reload $shaA 4 2 -Save) -RunId $run -Check (CleanCheck -Save) -Expect $reloadExpect
Assert-True ($cycle.ok -and $cycle.facts.savedRevision -eq 6 -and $cycle.facts.savedSha -ceq $shaB) ('Good reload cycle rejected: ' + ($cycle.failures -join ', '))
Assert-True (-not (Test-SE2LedgerLaunch -Events (Reload $shaB 4 2 -Save) -RunId $run -Check (CleanCheck -Save) -Expect $reloadExpect).ok) 'Reload of different bytes accepted.'
Assert-True (-not (Test-SE2LedgerLaunch -Events (Reload $shaA 3 2 -Save) -RunId $run -Check (CleanCheck -Save) -Expect $reloadExpect).ok) 'Reload of a different revision accepted.'
$otherWorld = @(Reload $shaA 4 2 -Save); $otherWorld[1] = Ev 'ledgerInit' @{ status = 'Valid'; mode = 'Active'; revision = 4; sha256 = $shaA; worldId = [Guid]::NewGuid().ToString('N') }
Assert-True (-not (Test-SE2LedgerLaunch -Events $otherWorld -RunId $run -Check (CleanCheck -Save) -Expect $reloadExpect).ok) 'Reload of another world accepted.'
$transferExpect = @{ Status = 'Valid'; Mode = 'Active'; Steps = 0; Save = $false; LoadedSha = $shaA; LoadedRevision = 4; WorldId = $world }
Assert-True (Test-SE2LedgerLaunch -Events (Reload $shaA 4 0) -RunId $run -Check (CleanCheck) -Expect $transferExpect).ok 'Good transfer load rejected.'
Assert-True (-not (Test-SE2LedgerLaunch -Events (@(Reload $shaA 4 0) + @((Ev 'saveRequested'), (Ev 'saveCompleted'))) -RunId $run -Check (CleanCheck) -Expect $transferExpect).ok) 'Transfer load that saved accepted.'
$rejectedLoad = @(Reload $shaA 4 0); $rejectedLoad[1] = Ev 'ledgerInit' @{ status = 'WorldMismatch'; mode = 'Rejected'; revision = -1; sha256 = $shaA }
Assert-True (-not (Test-SE2LedgerLaunch -Events $rejectedLoad -RunId $run -Check (CleanCheck) -Expect $transferExpect).ok) 'Transfer that loaded Rejected accepted.'
Write-Host 'PASS: every reload must load exactly the previous saved bytes, revision and world, and advance by its steps.'

# ---- (c)/(d) planted payloads: loaded and saved back byte-identical ----
function Planted([string]$status, [string]$mode, [string]$message, [int]$refusals, [switch]$Save, [switch]$Plant) {
    $e = @((Ev 'pluginLoaded' @{ ledgerEnabled = $true }))
    if ($Plant) { $e += Ev 'planted' @{ plant = $status; sha256 = $shaP; bytes = 4259840 } }
    $e += @((Ev 'ledgerInit' @{ status = $status; mode = $mode; revision = -1; sha256 = $shaP; bytes = 4259840 }),
        (Ev 'userMessage' @{ mode = $mode; message = $message }), (Cap $shaP -1 $mode), (Ev 'ledgerReady' @{ mode = $mode }))
    if ($refusals) { $e += @(1..$refusals | ForEach-Object { Ev 'commandRefused' @{ step = $_ } }) }
    if ($Save) { $e += @((Ev 'saveRequested'), (Cap $shaP -1 $mode), (Ev 'saveCompleted')) }
    return $e
}
$quarantine = 'Industrial Frontier is holding this world''s data in quarantine for review'
$plantExpect = @{ Status = 'Oversize'; Mode = 'Quarantined'; Steps = 0; Save = $true; Planted = $true; Message = 'quarantine' }
$plant = Test-SE2LedgerLaunch -Events (Planted 'Oversize' 'Quarantined' $quarantine 0 -Save -Plant) -RunId $run -Check (CleanCheck -Save) -Expect $plantExpect
Assert-True ($plant.ok -and $plant.facts.plantedSha -ceq $shaP -and $plant.facts.savedSha -ceq $shaP) ('Good plant launch rejected: ' + ($plant.failures -join ', '))
Assert-True (-not (Test-SE2LedgerLaunch -Events (Planted 'Oversize' 'Quarantined' $quarantine 0 -Save) -RunId $run -Check (CleanCheck -Save) -Expect $plantExpect).ok) 'Plant launch without a planted event accepted.'
Assert-True (-not (Test-SE2LedgerLaunch -Events (Planted 'Oversize' 'Rejected' $quarantine 0 -Save -Plant) -RunId $run -Check (CleanCheck -Save) -Expect $plantExpect).ok) 'Oversize as Rejected accepted.'
$changed = @(Planted 'Oversize' 'Quarantined' $quarantine 0 -Save -Plant); $changed[-2] = Cap $shaB -1 'Quarantined'
Assert-True (-not (Test-SE2LedgerLaunch -Events $changed -RunId $run -Check (CleanCheck -Save) -Expect $plantExpect).ok) 'Changed bytes on a quarantined save accepted.'
$reExpect = @{ Status = 'FutureVersion'; Mode = 'Rejected'; Steps = 2; Save = $true; LoadedSha = $shaP; Message = 'Please update the mod' }
$rejectedText = 'This world was saved by a newer version of Industrial Frontier, so it is read-only here. Please update the mod.'
Assert-True (Test-SE2LedgerLaunch -Events (Planted 'FutureVersion' 'Rejected' $rejectedText 2 -Save) -RunId $run -Check (CleanCheck -Save) -Expect $reExpect).ok 'Good rejected reload-save rejected.'
Assert-True (-not (Test-SE2LedgerLaunch -Events (Planted 'FutureVersion' 'Rejected' $rejectedText 2 -Save -Plant) -RunId $run -Check (CleanCheck -Save) -Expect $reExpect).ok) 'Re-plant on reload accepted.'
Assert-True (-not (Test-SE2LedgerLaunch -Events (Planted 'FutureVersion' 'Rejected' $rejectedText 1 -Save) -RunId $run -Check (CleanCheck -Save) -Expect $reExpect).ok) 'Missing command refusal accepted.'
Assert-True (-not (Test-SE2LedgerLaunch -Events (Planted 'FutureVersion' 'Rejected' 'other text' 2 -Save) -RunId $run -Check (CleanCheck -Save) -Expect $reExpect).ok) 'Wrong user message accepted.'
Write-Host 'PASS: planted FutureVersion/Oversize payloads must load in their mode and every capture must be the planted bytes.'

# ---- (e) mod-absent: no plugin events, then Missing -> Uninitialized with the warning ----
Assert-True (@(Get-SE2LedgerLaunchFailures -Check ([ordered]@{ exitCode = 0; cleanEngineShutdown = $true; loggedWarningsOrErrors = 0; worldLoads = 1
    closeWindowCount = 1; stoppedProcessCount = 0; protectedProcessCount = 0; pluginLoadedTags = 0 }) -Events @() -RunId $run -NoPlugins).Count -eq 0) 'Clean no-plugin launch rejected.'
Assert-True (@(Get-SE2LedgerLaunchFailures -Check (CleanCheck) -Events @() -RunId $run -NoPlugins) -contains 'pluginLoadedTags') 'No-plugin launch that loaded plugins accepted.'
$missingExpect = @{ Status = 'Missing'; Mode = 'Uninitialized'; Steps = 1; Save = $false; Message = 'saved without the mod' }
$missing = @((Ev 'pluginLoaded' @{ ledgerEnabled = $true }), (Ev 'ledgerInit' @{ status = 'Missing'; mode = 'Uninitialized'; revision = -1; sha256 = $empty }),
    (Ev 'userMessage' @{ message = 'its data was lost when it was saved without the mod' }), (Ev 'ledgerReady'), (Ev 'commandRefused' @{ errorType = 'Uninitialized' }), (Cap $empty -1 'Uninitialized'))
Assert-True (Test-SE2LedgerLaunch -Events $missing -RunId $run -Check (CleanCheck) -Expect $missingExpect).ok 'Good mod-absent load rejected.'
Assert-True (-not (Test-SE2LedgerLaunch -Events @($missing | Where-Object { $_.phase -ne 'userMessage' }) -RunId $run -Check (CleanCheck) -Expect $missingExpect).ok) 'Mod-absent load without the warning accepted.'
Assert-True (-not (Test-SE2LedgerLaunch -Events (@($missing) + @(Ev 'initialized' @{ accepted = $true })) -RunId $run -Check (CleanCheck) -Expect $missingExpect).ok) 'Silent initialize accepted.'

$scratch = Join-Path ([IO.Path]::GetTempPath()) ('if-ledger-policy-' + [Guid]::NewGuid().ToString('N'))
try {
    $games = Join-Path $scratch 'SaveGames'
    $autosave = Join-Path $games 'Empty World 1 1'
    New-Item -ItemType Directory -Path $autosave -Force | Out-Null
    '{"$Bundles":{"Game2":"4.0.0.3169","VRage":"4.0.0.3169"},"$Value":{"Meta":{"SaveKind":"Autosave"}}}' | Set-Content -LiteralPath (Join-Path $autosave '.container-info') -Encoding ascii
    'binary' | Set-Content -LiteralPath (Join-Path $autosave 'sessioncomponents.vrb') -Encoding ascii
    $absent = Get-SE2ModAbsentSave -SaveGames $games
    Assert-True ($absent.ok -and $absent.saveKind -ceq 'Autosave') 'Mod-absent autosave not recognized.'
    '{"$Bundles":{"Game2":"4.0.0.3169","IndustrialFrontier":"1.0.0.0"}}' | Set-Content -LiteralPath (Join-Path $autosave '.container-info') -Encoding ascii
    Assert-True (-not (Get-SE2ModAbsentSave -SaveGames $games).ok) 'Save listing the project bundle accepted as mod-absent.'
    New-Item -ItemType Directory -Path (Join-Path $games 'Other') -Force | Out-Null
    Assert-True (-not (Get-SE2ModAbsentSave -SaveGames $games).ok) 'Ambiguous save folder accepted.'

    $copy = Copy-SE2LedgerSave -Source $autosave -Destination (Join-Path $scratch 'copy/IF-R00-x')
    Assert-True (@($copy).Count -eq 2 -and @($copy | Where-Object { $_.path -ceq 'sessioncomponents.vrb' }).Count -eq 1) 'Save copy manifest.'
    $caught = $false
    try { $null = Copy-SE2LedgerSave -Source $autosave -Destination (Join-Path $scratch 'copy/IF-R00-x') } catch { $caught = $true }
    Assert-True $caught 'A save copy overwrote an existing destination.'
} finally { Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host 'PASS: the mod-absent save lists no project bundle, loads Missing -> Uninitialized with the warning and is never initialized silently.'

# ---- Probe configuration ----
$probe = New-SE2LedgerProbe -RunId $run -Steps 3 -Fill -Initialize -SaveName ('IF-R00-' + $run)
$json = $probe | ConvertTo-Json | ConvertFrom-Json
Assert-True ($json.RunId -ceq [Guid]::ParseExact($run, 'N').ToString('D') -and $json.Steps -eq 3 -and $json.Fill -eq $true -and
    $json.Initialize -eq $true -and $json.SaveName -ceq ('IF-R00-' + $run) -and -not $json.PSObject.Properties['Plant']) 'Probe shape.'
$plantProbe = New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + $run) -Plant 'Oversize'
Assert-True ($plantProbe.Plant -ceq 'Oversize' -and $plantProbe.Initialize -eq $false -and $plantProbe.Fill -eq $false) 'Plant probe shape.'
foreach ($bad in @({ New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + [Guid]::NewGuid().ToString('N')) },
        { New-SE2LedgerProbe -RunId $run -Steps 257 }, { New-SE2LedgerProbe -RunId $run -Plant 'Corrupt' },
        { New-SE2LedgerProbe -RunId $run -Plant 'Oversize' -Initialize }, { New-SE2LedgerProbe -RunId $run -Plant 'FutureVersion' -Fill })) {
    $caught = $false
    try { $null = & $bad } catch { $caught = $true }
    Assert-True $caught ('Bad probe accepted: ' + $bad)
}
Write-Host 'PASS: probes bind the save name to the run and plant only known fixtures without Fill/Initialize.'

# R01 W1 spikes: Survey saves its own run, Verify never saves, and nothing else runs beside either.
$survey = New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + $run) -Spike Survey
$verify = New-SE2LedgerProbe -RunId $run -Spike Verify
Assert-True ($survey.Spike -ceq 'Survey' -and $survey.Steps -eq 0 -and $verify.Spike -ceq 'Verify' -and -not $verify.Contains('SaveName')) 'Spike probe shape.'
foreach ($bad in @({ New-SE2LedgerProbe -RunId $run -Spike Survey }, { New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + $run) -Spike Verify },
        { New-SE2LedgerProbe -RunId $run -Spike Verify -Steps 1 }, { New-SE2LedgerProbe -RunId $run -Spike Verify -Initialize },
        { New-SE2LedgerProbe -RunId $run -Spike Verify -Perf }, { New-SE2LedgerProbe -RunId $run -Spike Exercise })) {
    $caught = $false
    try { $null = & $bad } catch { $caught = $true }
    Assert-True $caught ('Bad spike probe accepted: ' + $bad)
}
foreach ($bad in @({ New-SE2LedgerProbe -RunId $run -Spike AnchorSurvey }, { New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + $run) -Spike AnchorVerify })) {
    $caught = $false
    try { $null = & $bad } catch { $caught = $true }
    Assert-True $caught ('Bad anchor probe accepted: ' + $bad)
}
Assert-True ((New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + $run) -Spike AnchorSurvey).Spike -ceq 'AnchorSurvey') 'Anchor survey probe shape.'
# R01 W1b: the same split. W1bSurvey writes in a fresh fixture world and saves its own run; W1bVerify never saves.
foreach ($bad in @({ New-SE2LedgerProbe -RunId $run -Spike W1bSurvey }, { New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + $run) -Spike W1bVerify },
        { New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + $run) -Spike W1bSurvey -Steps 1 }, { New-SE2LedgerProbe -RunId $run -Spike W1b })) {
    $caught = $false
    try { $null = & $bad } catch { $caught = $true }
    Assert-True $caught ('Bad W1b probe accepted: ' + $bad)
}
$w1bSurvey = New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + $run) -Spike W1bSurvey
$w1bVerify = New-SE2LedgerProbe -RunId $run -Spike W1bVerify
Assert-True ($w1bSurvey.Spike -ceq 'W1bSurvey' -and $w1bSurvey.Steps -eq 0 -and $w1bVerify.Spike -ceq 'W1bVerify' -and -not $w1bVerify.Contains('SaveName')) 'W1b probe shape.'
# R01 W2: the same split, and only W2Survey initializes (always).
foreach ($bad in @({ New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + $run) -Spike W2Survey },
        { New-SE2LedgerProbe -RunId $run -Initialize -Spike W2Survey }, { New-SE2LedgerProbe -RunId $run -Initialize -Spike W2Verify },
        { New-SE2LedgerProbe -RunId $run -Initialize -SaveName ('IF-R00-' + $run) -Spike W2Verify },
        { New-SE2LedgerProbe -RunId $run -Initialize -SaveName ('IF-R00-' + $run) -Spike W2Survey -Steps 1 },
        { New-SE2LedgerProbe -RunId $run -Initialize -SaveName ('IF-R00-' + $run) -Spike W1bSurvey })) {
    $caught = $false
    try { $null = & $bad } catch { $caught = $true }
    Assert-True $caught ('Bad W2 probe accepted: ' + $bad)
}
$w2Survey = New-SE2LedgerProbe -RunId $run -Initialize -SaveName ('IF-R00-' + $run) -Spike W2Survey
$w2Verify = New-SE2LedgerProbe -RunId $run -Spike W2Verify
Assert-True ($w2Survey.Spike -ceq 'W2Survey' -and $w2Survey.Initialize -and $w2Survey.Steps -eq 0 -and $w2Verify.Spike -ceq 'W2Verify' -and
    -not $w2Verify.Initialize -and -not $w2Verify.Contains('SaveName')) 'W2 probe shape.'
# W2 outcomes: a launch passes only when the key outcomes are there; a run missing any of them fails.
$w2SurveyGood = [ordered]@{ setUp = 'accepted'; bind = 'accepted'; buy = 'Applied'; sell = 'Applied'; buyRetryReplayed = $true
    sellLinkedNativeInvoked = $false; sellDynamicRefusal = 'PresenceUnknown'; fixtureScanTruncated = $false; largeBaseScanTruncated = $false }
$w2VerifyGood = [ordered]@{ verifySettleNativeInvoked = $false; verifyReplayed = $true; fixtureScanTruncated = $false }
Assert-True (@(Get-SE2W2OutcomeFailures -Label survey -Verdicts $w2SurveyGood -Phases @('spikeDone', 'saveRequested')).Count -eq 0) 'Good W2 survey rejected.'
Assert-True (@(Get-SE2W2OutcomeFailures -Label verify -Verdicts $w2VerifyGood -Phases @('spikeDone')).Count -eq 0) 'Good W2 verify rejected.'
Assert-True (@(Get-SE2W2Inconclusive -Label survey -Verdicts $w2SurveyGood).Count -eq 0) 'Good W2 survey marked inconclusive.'
$w2SurveyBad = @(@{ setUp = $null }, @{ setUp = 'refused' }, @{ bind = 'prerequisite' }, @{ buy = 'noConfirmation' }, @{ buy = $null },
    @{ sell = 'refused' }, @{ buyRetryReplayed = $false }, @{ buyRetryReplayed = $null }, @{ sellLinkedNativeInvoked = $true },
    @{ sellLinkedNativeInvoked = $null }, @{ sellDynamicRefusal = $null }, @{ sellDynamicRefusal = 'None' }, @{ sellDynamicRefusal = '' },
    @{ fixtureScanTruncated = $true }, @{ fixtureScanTruncated = $null }, @{ setUp = 'Accepted' })
foreach ($change in $w2SurveyBad) {
    $verdicts = [ordered]@{} + $w2SurveyGood
    foreach ($key in $change.Keys) { $verdicts[$key] = $change[$key] }
    Assert-True (@(Get-SE2W2OutcomeFailures -Label survey -Verdicts $verdicts -Phases @('spikeDone')).Count -gt 0) ('W2 survey missing an outcome passed: ' + ($change | ConvertTo-Json -Compress))
}
foreach ($change in @(@{ verifySettleNativeInvoked = $true }, @{ verifySettleNativeInvoked = $null }, @{ verifyReplayed = $false },
        @{ verifyReplayed = $null }, @{ fixtureScanTruncated = $true })) {
    $verdicts = [ordered]@{} + $w2VerifyGood
    foreach ($key in $change.Keys) { $verdicts[$key] = $change[$key] }
    Assert-True (@(Get-SE2W2OutcomeFailures -Label verify -Verdicts $verdicts -Phases @('spikeDone')).Count -gt 0) ('W2 verify missing an outcome passed: ' + ($change | ConvertTo-Json -Compress))
}
Assert-True (@(Get-SE2W2OutcomeFailures -Label verify -Verdicts $w2VerifyGood -Phases @('spikeDone', 'saveRequested')) -ccontains 'w2VerifySaved') 'A saving W2 verify passed.'
Assert-True (@(Get-SE2W2OutcomeFailures -Label survey -Verdicts ([ordered]@{}) -Phases @('spikeDone')).Count -ge 7) 'An empty W2 survey summary passed.'
$w2Truncated = [ordered]@{} + $w2SurveyGood; $w2Truncated['largeBaseScanTruncated'] = $true
Assert-True (@(Get-SE2W2Inconclusive -Label survey -Verdicts $w2Truncated) -ccontains 'largeBaseScanTruncated') 'A truncated large-base search must be inconclusive.'
$w2Truncated['largeBaseScanTruncated'] = $null
Assert-True (@(Get-SE2W2Inconclusive -Label survey -Verdicts $w2Truncated) -ccontains 'largeBaseScanUnknown') 'An unknown large-base search must be inconclusive.'
Write-Host 'PASS: spike probes run alone; only the survey saves its own run.'

# ---- Launcher wiring (source checks) ----
$launcher = Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw
$policy = Get-Content -LiteralPath (Join-Path $repo 'scripts/SE2.PlaytestPolicy.ps1') -Raw
Assert-True ($launcher.Contains("Get-SE2EventValue `$doneEvent[0] 'coversAnchorTest'") -and $launcher.Contains("`$gate += 'anchorWindowShort'")) 'AnchoredPort launches fail when the sample window misses the anchor test.'
# W1b: a launch fails only when the probe did not finish; verdicts and the cross-launch key comparison are recorded.
Assert-True ($launcher.Contains("(Get-SE2EventValue `$doneEvent[0] 'coversSplitWatch') -ne `$true) { `$gate += 'w1bSplitWatchShort' }") -and
    $launcher.Contains("if (-not `$summary.Count) { `$gate += 'noW1bSummary' }") -and $launcher.Contains("-Spike W1bSurvey) ``") -and
    $launcher.Contains("'-startContent:SurvivalNOFTUE' '`"phase`":`"(save(Completed|Failed)|spikeFailed|ledgerFailed)`"' 360") -and
    $launcher.Contains("sameAfterReload = [bool]`$keyFinal -and") -and $launcher.Contains("sameAfterCopy = [bool]`$keyFinal -and")) 'W1b launches gate on spikeDone, w1bSummary and the split watch, and compare the key across save, reload and copy.'
# W2: the run's own settings.json opts in to trading; a launch fails only when the probe did not finish.
Assert-True ($launcher.Contains("'{`"IFExchangeTrading`":true}' | Set-Content -LiteralPath (Join-Path `$dir 'settings.json') -Encoding ascii") -and
    $launcher.Contains("`$dir = Join-Path `$appData 'IndustrialFrontier'") -and $launcher.Contains("if (-not `$summary.Count) { `$gate += 'noW2Summary' }") -and
    $launcher.Contains("-Initialize -SaveName `$save -Spike W2Survey) ``") -and
    $launcher.Contains("(New-SE2LedgerProbe -RunId `$runId -Spike W2Verify) ('-start:' + `$save)") -and
    $launcher.Contains("if (`$summary.Count) { `$gate += @(Get-SE2W2OutcomeFailures -Label `$Label -Verdicts `$verdicts -Phases `$phases) }") -and
    $launcher.Contains("`$read.Check['w2Inconclusive'] = @(Get-SE2W2Inconclusive -Label `$Label -Verdicts `$verdicts)")) 'W2 launches opt in through the run settings and gate on spikeDone, w2Summary and the survey save.'
Assert-True ($launcher.Contains("'Ledger')][string]`$Mode") -and $launcher.Contains("`$Mode -eq 'SessionMarker' -or `$Mode -eq 'Ledger'")) 'Ledger must share the marker isolation rules.'
Assert-True ($launcher.Contains('Copy-SE2LedgerSmokeBuild -ManifestPath $MarkerBuildInfo -ExpectedSource $MarkerSource')) 'Ledger manifest validation not wired.'
Assert-True ($launcher.Contains("(Join-Path `$deploy 'IndustrialFrontier.SE2.Plugin.dll') + ';' + (Join-Path `$deploy 'IndustrialFrontier.SE2.LedgerDriver.dll')")) 'Plugin must load before the driver.'
Assert-True ($launcher.Contains("`$start.EnvironmentVariables['IF_R00_LEDGER_CONFIG'] = `$LedgerConfigPath") -and $policy.Contains("'IF_R00_LEDGER_CONFIG'")) 'Ledger config must be set per launch and cleared otherwise.'
Assert-True ($launcher.Contains("if (`$Mode -eq 'Ledger') { 'PluginOnly' }")) 'The production plugin must log into the private run folder.'
Assert-True ($launcher.Contains("`$closeObservationName = `$(if (`$Mode -eq 'Ledger') { 'ledger-observations.jsonl' }")) 'Close gate must read the ledger observations.'
Assert-True ($launcher.Contains('Not launching ledger launch') -and $launcher.Contains('Get-Process SpaceEngineers2')) 'Each ledger launch must refuse to start beside another SE2 process.'
Assert-True ($launcher.Contains('Invoke-SE2OwnedLaunch -LaunchArguments $launchArguments -LedgerConfigPath')) 'Ledger launches must use the shared owned launch.'
Assert-True ($launcher.Contains('Copy-SE2LedgerSave -Source (Get-SE2LedgerSaveDir $Probe.SaveName)')) 'Saves must be copied aside between cycles.'
Assert-True ($launcher.Contains("Invoke-SE2LedgerLaunch 'no-plugins' `$null '-startContent:EmptyWorld'")) 'The mod-absent save must come from a launch with no plugins.'
Assert-True ($launcher.Contains('ledger-smoke-summary.json') -and $launcher.Contains("Roundtrip did not pass in this invocation.")) 'Summary or Transfer dependency missing.'
$enters = @([regex]::Matches($launcher, 'Enter-SE2LedgerRun (\S.*)') | ForEach-Object { $_.Groups[1].Value.Trim() })
# Both mod panel probe variants use a fresh folder, as do the existing launcher sites.
# The only re-entries are (f) and the opt-in spike's NeverInitialized and Withheld cases reloading their own
# seed save in place. Eight of the fresh folders belong to the opt-in spike cases, six to phase 4's PlayerFresh and EnableFlow,
# and eight to phase 6's V1Load (3), V2InV1 (1) and CompatPause (4), four to PlayerLateDeclare, one to PanelVisual, one to PanelInput, two to R01 W1's Spikes and two to S8's AnchoredPort and two to R01 W1b's W1b (survey run, copied-save run each) and one to R01 N2a's EconomyTick and one to R01 W2's W2, and two to v0.2.0's PlayerExchange (the seed, and one per Player launch in its loop).
Assert-True (@($enters | Where-Object { $_ -ceq "([Guid]::NewGuid().ToString('N'))" }).Count -eq 53 -and
    (@($enters | Where-Object { $_ -cne "([Guid]::NewGuid().ToString('N'))" }) -join ';') -ceq '$seedRun -Reenter;$seed.run -Reenter;$seed.run -Reenter') 'Every ledger case must use a fresh run folder (the suite folder already exists).'
# R00.5 phase 6 retail cases: the pause must be proven by UntestedGameBuild refusals and unchanged bytes, the opt-in only
# through the run's own isolated settings.json, and a v2 save must read as FutureVersion in the older (v1) build.
Assert-True ($launcher.Contains("Join-Path `$appData 'IndustrialFrontier'") -and $launcher.Contains("'{`"compatibility`":{`"allowUntestedBuild`":'")) 'CompatPause must write settings.json only inside the run appdata.'
Assert-True ($launcher.Contains("Error = 'UntestedGameBuild'") -and $launcher.Contains("'initializeNotPaused'") -and $launcher.Contains("'commandsNotPaused'") -and
    $launcher.Contains("'savedBytesChanged'")) 'CompatPause must gate on UntestedGameBuild refusals and unchanged saved bytes.'
Assert-True ($launcher.Contains("'v1BytesChangedWithoutCommand'") -and $launcher.Contains("Status = 'FutureVersion'; Mode = 'Rejected'; Steps = 0; Save = `$false; LoadedSha = `$ImportLedgerSha")) 'V1Load / V2InV1 gates missing.'
Assert-True ($launcher.Contains('Copy-SE2LedgerSmokeBuild -ManifestPath $OldLedgerBuildInfo -ExpectedSource $OldLedgerSource')) 'V2InV1 must stage the older build from its pinned manifest.'
Assert-True ($launcher.Contains('-Destination $oldDeploy -Names $script:SE2LedgerNamesV1')) 'V2InV1 must stage the older build with the three-DLL v1 allowlist (no SaveProbe).'
Assert-True ((($script:SE2LedgerNamesV1) -join ';') -ceq 'IndustrialFrontier.SE2.Plugin.dll;IndustrialFrontier.Core.dll;IndustrialFrontier.SE2.LedgerDriver.dll' -and
    $script:SE2LedgerNamesV1 -notcontains 'IndustrialFrontier.SE2.SaveProbe.dll' -and $script:SE2LedgerNames -contains 'IndustrialFrontier.SE2.SaveProbe.dll') 'The v1 allowlist is the three pre-SaveProbe DLLs.'
foreach ($forbidden in @('-startLast', 'AllowExistingInstances = $true', 'Stop-Process -Name')) {
    Assert-True (-not $launcher.Contains($forbidden)) "Forbidden launcher construct: $forbidden"
}
Write-Host 'PASS: Ledger smoke is wired through the shared owned-process launch with per-case private run folders.'
