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
# R02 SpawnedPort: the same split. SpawnSurvey writes in a fresh fixture world and saves its own run; SpawnVerify never saves.
foreach ($bad in @({ New-SE2LedgerProbe -RunId $run -Spike SpawnSurvey }, { New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + $run) -Spike SpawnVerify },
        { New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + $run) -Spike SpawnSurvey -Initialize })) {
    $caught = $false
    try { $null = & $bad } catch { $caught = $true }
    Assert-True $caught ('Bad spawn probe accepted: ' + $bad)
}
Assert-True ((New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + $run) -Spike SpawnSurvey).Spike -ceq 'SpawnSurvey') 'Spawn survey probe shape.'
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
# R01 W3: only W3Survey initializes and saves; Perf, Kill and Reload read the survey's save and never save.
foreach ($bad in @({ New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + $run) -Spike W3Survey },
        { New-SE2LedgerProbe -RunId $run -Initialize -Spike W3Survey }, { New-SE2LedgerProbe -RunId $run -Initialize -Spike W3Kill },
        { New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + $run) -Spike W3Reload }, { New-SE2LedgerProbe -RunId $run -Spike W3Perf -Steps 1 },
        { New-SE2LedgerProbe -RunId $run -Initialize -SaveName ('IF-R00-' + $run) -Spike W3Perf })) {
    $caught = $false
    try { $null = & $bad } catch { $caught = $true }
    Assert-True $caught ('Bad W3 probe accepted: ' + $bad)
}
$w3Probe = New-SE2LedgerProbe -RunId $run -Initialize -SaveName ('IF-R00-' + $run) -Spike W3Survey
Assert-True ($w3Probe.Spike -ceq 'W3Survey' -and $w3Probe.Initialize -and $w3Probe.Steps -eq 0) 'W3 survey probe shape.'
foreach ($mode in @('W3Perf', 'W3Kill', 'W3Reload')) {
    $p = New-SE2LedgerProbe -RunId $run -Spike $mode
    Assert-True ($p.Spike -ceq $mode -and -not $p.Initialize -and -not $p.Contains('SaveName')) "W3 $mode probe shape."
}
# W3 case verdicts: concrete outcomes pass; a missing or wrong one fails its case and only its case.
$w3Survey = [ordered]@{ fixtureScanTruncated = $false; baseBlocks = 2048; forcedBindBase_outcome = 'accepted'
    offSorterEnabled = $false; offWriters = 'Shared'; offLinked = $true; bindOff_outcome = 'refused'; bindOff_bindRefusal = 'ConveyorConnected'
    dockBeforeWriters = 'Isolated'; forcedBindDock_outcome = 'accepted'; dockConnected = $true; dockKeyEqualsBound = $true; dockWriters = 'Shared'
    sellDock_outcome = 'refused'; sellDock_refusal = 'PortRejected'; sellDock_nativeInvoked = $false; sellDock_oreBefore = 10; sellDock_oreAfter = 10
    sellDock_shipOreBefore = 10; sellDock_shipOreAfter = 10; dock2Connected = $true; rebindDock2_outcome = 'refused'; rebindDock2_bindRefusal = 'ConveyorConnected'
    deadSamples = 2; deadPresenceReadings = 0; presenceNotLiveCharacter = 0; buyWhileDead_outcome = 'refused'; buyWhileDead_refusal = 'PresenceUnknown'; buyWhileDead_nativeInvoked = $false
    respawned = $true; afterRespawnPresence = 3.1; buyAfterRespawn_outcome = 'Applied'
    buy_outcome = 'Applied'; buy_oreDelta = 5; buyRetry_replayed = $true; buyRetry_nativeInvoked = $false; buyRetry_oreDelta = 0
    end_mode = 'Active'; end_revision = 9; end_bindings = 2; end_receipts = 2; end_credits = 100.5; end_isoOre = 6 }
foreach ($where in @('fixtures', 'largeWorld')) {
    $w3Survey[$where + '_perRefreshMs'] = 0.4; $w3Survey[$where + '_grids'] = 400
    foreach ($station in @('quarry', 'foundry')) { $w3Survey[$where + '_' + $station + '_resolved'] = $true; $w3Survey[$where + '_' + $station + '_refresh_count'] = 30 }
}
$w3Perf = [ordered]@{ fixtureScanTruncated = $false; perf_perRefreshMs = 0.5 }
$w3Reload = [ordered]@{ fixtureScanTruncated = $false; first_mode = 'Active'; first_revision = 9; first_bindings = 2; first_receipts = 2; first_credits = 100.5; first_isoOre = 6
    reloadBuy_outcome = 'Applied'; reloadBuy_orderId = 'ab'; reloadBuy_oreBefore = 6; reloadBuy_oreDelta = 5
    reloadBuyRetry_replayed = $true; reloadBuyRetry_nativeInvoked = $false; reloadBuyRetry_oreDelta = 0
    limitTrip_outcome = 'refused'; limitTrip_refusal = 'DomainRejected'; limitTrip_nativeInvoked = $false; limitTrip_oreDelta = 0; limitTrip_source = 'direct:limitBelowQuote'
    uncertainTrade_outcome = 'Uncertain'; uncertainTrade_nativeInvoked = $true; uncertainTrade_modeAfter = 'Quarantined'
    buyWhileQuarantined_outcome = 'refused'; buyWhileQuarantined_refusal = 'Quarantined'; buyWhileQuarantined_nativeInvoked = $false; buyWhileQuarantined_previewRefusal = 'The Exchange is quarantined. Save a bug report for review before resuming trades.'
    uncertainReplay_outcome = 'refused'; uncertainReplay_refusal = 'StationUncertain'; uncertainReplay_nativeInvoked = $false
    acknowledge_outcome = 'accepted'; buyAfterAcknowledge_outcome = 'Applied' }
function W3Window([int]$index, [bool]$trading, [int]$nonEmpty) {
    return ([ordered]@{ index = $index; trading = $trading; tradingSetting = $trading; nonEmptyCaptures = $nonEmpty
        updateMs = [ordered]@{ count = 600; p50 = 16.6; p95 = 18 }; presentMs = [ordered]@{ count = 600; p50 = 16.6; p95 = 18 } } | ConvertTo-Json -Compress | ConvertFrom-Json)
}
function W3Facts { return [ordered]@{ killGate = @(); killSaveRewritten = $false
    kill = (Ev 'w3KillReady' @{ outcome = 'Applied'; orderId = 'ab'; oreBefore = 6; oreAfter = 11 })
    perfWindows = @((W3Window 0 $true 10), (W3Window 1 $false 0), (W3Window 2 $true 10), (W3Window 3 $false 0), (W3Window 4 $true 10), (W3Window 5 $false 0)) } }
$w3Good = Get-SE2W3CaseResults -Survey $w3Survey -Perf $w3Perf -Reload $w3Reload -Facts (W3Facts)
$w3Names = 'PERF-002', 'OffConveyor', 'Docked', 'Presence', 'ForcedStop', 'OpReplay', 'LimitTrip', 'Uncertain'
Assert-True ((@($w3Good.Keys) -join ',') -ceq ($w3Names -join ',')) 'W3 case list.'
foreach ($name in $w3Names) { Assert-True ($w3Good[$name].status -ceq 'passed') ("Good W3 case rejected: $name " + (@($w3Good[$name].failures) -join ',')) }
$w3Bad = @(
    @('Survey', 'offWriters', 'Isolated', 'OffConveyor'), @('Survey', 'offSorterEnabled', $true, 'OffConveyor'), @('Survey', 'bindOff_bindRefusal', 'TooFar', 'OffConveyor'),
    @('Survey', 'dockWriters', 'Isolated', 'Docked'), @('Survey', 'sellDock_nativeInvoked', $true, 'Docked'), @('Survey', 'sellDock_oreAfter', 9, 'Docked'),
    @('Survey', 'sellDock_shipOreAfter', $null, 'Docked'), @('Survey', 'dockConnected', $false, 'Docked'), @('Survey', 'rebindDock2_bindRefusal', 'None', 'Docked'),
    @('Survey', 'deadPresenceReadings', 1, 'Presence'), @('Survey', 'presenceNotLiveCharacter', 1, 'Presence'), @('Reload', 'buyWhileQuarantined_previewRefusal', $null, 'Uncertain'), @('Reload', 'buyWhileQuarantined_nativeInvoked', $true, 'Uncertain'), @('Survey', 'deadSamples', 0, 'Presence'), @('Survey', 'buyWhileDead_outcome', 'Applied', 'Presence'),
    @('Survey', 'afterRespawnPresence', $null, 'Presence'), @('Survey', 'buyAfterRespawn_outcome', 'refused', 'Presence'),
    @('Survey', 'largeWorld_perRefreshMs', $null, 'PERF-002'), @('Survey', 'largeWorld_foundry_resolved', $false, 'PERF-002'), @('Perf', 'perf_perRefreshMs', $null, 'PERF-002'),
    @('Survey', 'buyRetry_replayed', $false, 'OpReplay'), @('Survey', 'buy_oreDelta', 10, 'OpReplay'),
    @('Reload', 'first_revision', 10, 'ForcedStop'), @('Reload', 'reloadBuy_orderId', 'cd', 'ForcedStop'), @('Reload', 'reloadBuy_oreDelta', 10, 'ForcedStop'),
    @('Reload', 'reloadBuyRetry_nativeInvoked', $true, 'ForcedStop'), @('Reload', 'limitTrip_nativeInvoked', $true, 'LimitTrip'), @('Reload', 'limitTrip_source', 'direct', 'LimitTrip'),
    @('Reload', 'uncertainTrade_modeAfter', 'Active', 'Uncertain'), @('Reload', 'uncertainReplay_refusal', 'None', 'Uncertain'), @('Reload', 'acknowledge_outcome', 'refused', 'Uncertain'),
    # #96: the refusals are pinned, the preview reason is Quarantined (not just any text), and the repeat needs an order id.
    @('Survey', 'buyWhileDead_refusal', 'PortRejected', 'Presence'), @('Survey', 'buyWhileDead_refusal', 'OutOfRange', 'Presence'), @('Survey', 'buyWhileDead_refusal', $null, 'Presence'),
    @('Reload', 'limitTrip_refusal', 'PortRejected', 'LimitTrip'), @('Reload', 'limitTrip_refusal', 'Quarantined', 'LimitTrip'), @('Reload', 'limitTrip_refusal', $null, 'LimitTrip'),
    @('Reload', 'buyWhileQuarantined_previewRefusal', 'Exchange prices may have changed. Review the new quote and confirm it again.', 'Uncertain'),
    @('Reload', 'buyWhileQuarantined_previewRefusal', 'The Exchange is quarantined.', 'Uncertain'), @('Reload', 'buyWhileQuarantined_previewRefusal', 3, 'Uncertain'),
    @('Reload', 'reloadBuy_orderId', $null, 'ForcedStop'), @('Reload', 'reloadBuy_orderId', '', 'ForcedStop'))
foreach ($bad in $w3Bad) {
    $s = [ordered]@{} + $w3Survey; $p = [ordered]@{} + $w3Perf; $r = [ordered]@{} + $w3Reload
    $target = @{ Survey = $s; Perf = $p; Reload = $r }[$bad[0]]
    $target[$bad[1]] = $bad[2]
    $result = Get-SE2W3CaseResults -Survey $s -Perf $p -Reload $r -Facts (W3Facts)
    Assert-True ($result[$bad[3]].status -ceq 'failed') ("W3 bad value passed: " + ($bad -join ' '))
    Assert-True (@($result.Keys | Where-Object { $result[$_].status -cne 'passed' }).Count -eq 1) ("W3 bad value failed another case: " + ($bad -join ' '))
}
$facts = W3Facts; $facts.killSaveRewritten = $true
Assert-True ((Get-SE2W3CaseResults -Survey $w3Survey -Perf $w3Perf -Reload $w3Reload -Facts $facts)['ForcedStop'].status -ceq 'failed') 'A save rewritten by the killed launch passed.'
$facts = W3Facts; $facts.killGate = @('savedBeforeStop')
Assert-True ((Get-SE2W3CaseResults -Survey $w3Survey -Perf $w3Perf -Reload $w3Reload -Facts $facts)['ForcedStop'].status -ceq 'failed') 'A failed kill gate passed.'
$facts = W3Facts; $facts.kill = $null
$noKill = (Get-SE2W3CaseResults -Survey $w3Survey -Perf $w3Perf -Reload $w3Reload -Facts $facts)['ForcedStop']
Assert-True ($noKill.status -ceq 'failed' -and @($noKill.failures) -ccontains 'killTradeNotApplied') 'A kill launch with no w3KillReady passed.'
$facts = W3Facts; $facts.perfWindows = @($facts.perfWindows | Select-Object -First 5)
Assert-True ((Get-SE2W3CaseResults -Survey $w3Survey -Perf $w3Perf -Reload $w3Reload -Facts $facts)['PERF-002'].status -ceq 'failed') 'Five perf windows passed.'
$facts = W3Facts; $facts.perfWindows = @((W3Window 0 $true 0)) + @($facts.perfWindows | Select-Object -Skip 1)
Assert-True ((Get-SE2W3CaseResults -Survey $w3Survey -Perf $w3Perf -Reload $w3Reload -Facts $facts)['PERF-002'].status -ceq 'failed') 'A trading-on window with no port read passed.'
$facts = W3Facts; $facts.perfWindows = @((W3Window 0 $true 10), (W3Window 1 $false 3)) + @($facts.perfWindows | Select-Object -Skip 2)
Assert-True ((Get-SE2W3CaseResults -Survey $w3Survey -Perf $w3Perf -Reload $w3Reload -Facts $facts)['PERF-002'].status -ceq 'failed') 'A trading-off window with port reads passed.'
# #96: six windows are not enough; they must be three trading-on and three trading-off windows.
foreach ($split in @(@($true, $true, $true, $true, $false, $false), @($true, $true, $true, $true, $true, $true), @($false, $false, $false, $false, $false, $false))) {
    $facts = W3Facts
    $facts.perfWindows = @(for ($i = 0; $i -lt 6; $i++) { W3Window $i $split[$i] $(if ($split[$i]) { 10 } else { 0 }) })
    $perf = (Get-SE2W3CaseResults -Survey $w3Survey -Perf $w3Perf -Reload $w3Reload -Facts $facts)['PERF-002']
    Assert-True ($perf.status -ceq 'failed' -and @($perf.failures | Where-Object { $_ -clike 'perfWindowsOnOff:*' }).Count -eq 1) ('Six perf windows that are not three on and three off passed: ' + ($split -join ','))
}
# #96: the frame budget. On - off at p95 within $script:SE2W3FrameBudgetMs passes; over it, or a window without p95, fails.
function W3BudgetWindows([string]$metric, $onP95) {
    return @(for ($i = 0; $i -lt 6; $i++) {
            $w = W3Window $i ($i % 2 -eq 0) $(if ($i % 2 -eq 0) { 10 } else { 0 })
            if ($i % 2 -eq 0) { $w.$metric.p95 = $onP95 }
            $w
        })
}
Assert-True ($script:SE2W3FrameBudgetMs -eq 1.0) 'The PERF-002 frame budget is 1 ms of p95 (on - off).'
foreach ($metric in @('updateMs', 'presentMs')) {
    $facts = W3Facts; $facts.perfWindows = W3BudgetWindows $metric 18.9
    $perf = (Get-SE2W3CaseResults -Survey $w3Survey -Perf $w3Perf -Reload $w3Reload -Facts $facts)['PERF-002']
    Assert-True ($perf.status -ceq 'passed' -and $perf.numbers[$metric + '_p95_onMinusOff'] -eq 0.9) "A $metric p95 difference within the frame budget failed: $(@($perf.failures) -join ',')"
    $facts = W3Facts; $facts.perfWindows = W3BudgetWindows $metric 19.5
    $perf = (Get-SE2W3CaseResults -Survey $w3Survey -Perf $w3Perf -Reload $w3Reload -Facts $facts)['PERF-002']
    Assert-True ($perf.status -ceq 'failed' -and @($perf.failures) -ccontains ('perfFrameBudget:' + $metric)) "A $metric p95 difference over the frame budget passed."
    $facts = W3Facts; $facts.perfWindows = W3BudgetWindows $metric $null
    $perf = (Get-SE2W3CaseResults -Survey $w3Survey -Perf $w3Perf -Reload $w3Reload -Facts $facts)['PERF-002']
    Assert-True ($perf.status -ceq 'failed' -and @($perf.failures) -ccontains ('perfFrameStatsMissing:' + $metric)) "Perf windows with no trading-on $metric p95 passed."
}
# A faster frame with trading on is no budget failure.
$facts = W3Facts; $facts.perfWindows = W3BudgetWindows 'updateMs' 12
Assert-True ((Get-SE2W3CaseResults -Survey $w3Survey -Perf $w3Perf -Reload $w3Reload -Facts $facts)['PERF-002'].status -ceq 'passed') 'A negative on - off difference failed the frame budget.'
# #96: ForcedStop needs both order ids. Two missing ids compare equal; that must not pass as the same order.
$facts = W3Facts; $facts.kill = Ev 'w3KillReady' @{ outcome = 'Applied'; oreBefore = 6; oreAfter = 11 }
$r = [ordered]@{} + $w3Reload; $r.Remove('reloadBuy_orderId')
$forced = (Get-SE2W3CaseResults -Survey $w3Survey -Perf $w3Perf -Reload $r -Facts $facts)['ForcedStop']
Assert-True ($forced.status -ceq 'failed' -and @($forced.failures) -ccontains 'killOrderIdMissing' -and @($forced.failures) -ccontains 'reloadOrderIdMissing') 'A forced stop with both order ids missing passed.'
$facts = W3Facts; $facts.kill = Ev 'w3KillReady' @{ outcome = 'Applied'; orderId = ''; oreBefore = 6; oreAfter = 11 }
$forced = (Get-SE2W3CaseResults -Survey $w3Survey -Perf $w3Perf -Reload $w3Reload -Facts $facts)['ForcedStop']
Assert-True ($forced.status -ceq 'failed' -and @($forced.failures) -ccontains 'killOrderIdMissing') 'A forced stop with an empty kill order id passed.'
$facts = W3Facts; $facts.kill = Ev 'w3KillReady' @{ outcome = 'Applied'; oreBefore = 6; oreAfter = 11 }
$forced = (Get-SE2W3CaseResults -Survey $w3Survey -Perf $w3Perf -Reload $w3Reload -Facts $facts)['ForcedStop']
Assert-True ($forced.status -ceq 'failed' -and @($forced.failures) -ccontains 'killOrderIdMissing') 'A forced stop with no kill order id passed.'
# The pinned values pass and name their failure when wrong.
$s = [ordered]@{} + $w3Survey; $s['buyWhileDead_refusal'] = 'OutOfRange'
Assert-True (@((Get-SE2W3CaseResults -Survey $s -Perf $w3Perf -Reload $w3Reload -Facts (W3Facts))['Presence'].failures) -ccontains 'buyWhileDeadNotPresenceUnknown') 'A dead buy refused for another reason passed.'
$r = [ordered]@{} + $w3Reload; $r['limitTrip_refusal'] = 'PortRejected'
Assert-True (@((Get-SE2W3CaseResults -Survey $w3Survey -Perf $w3Perf -Reload $r -Facts (W3Facts))['LimitTrip'].failures) -ccontains 'limitNotDomainRejected') 'A limit trip refused for another reason passed.'
$r = [ordered]@{} + $w3Reload; $r['buyWhileQuarantined_previewRefusal'] = 'Bind a port to this station before confirming an order.'
Assert-True (@((Get-SE2W3CaseResults -Survey $w3Survey -Perf $w3Perf -Reload $r -Facts (W3Facts))['Uncertain'].failures) -ccontains 'previewNotQuarantinedReason') 'A preview refused for another reason passed while quarantined.'
$truncated = [ordered]@{} + $w3Survey; $truncated['fixtureScanTruncated'] = $null
$result = Get-SE2W3CaseResults -Survey $truncated -Perf $w3Perf -Reload $w3Reload -Facts (W3Facts)
Assert-True (@($result.Keys | Where-Object { $result[$_].status -ceq 'passed' }).Count -eq 0) 'An unknown survey fixture scan left a W3 case passing.'
$result = Get-SE2W3CaseResults -Survey $null -Perf $null -Reload $null -Facts ([ordered]@{ killGate = @('not run'); kill = $null; killSaveRewritten = $null; perfWindows = @() })
Assert-True (@($result.Keys | Where-Object { $result[$_].status -ceq 'passed' }).Count -eq 0) 'A W3 run with no summaries passed a case.'
# R01 W4: only W4Survey initializes and saves; W4Copy reads a copy of the survey's save and never saves.
foreach ($bad in @({ New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + $run) -Spike W4Survey },
        { New-SE2LedgerProbe -RunId $run -Initialize -Spike W4Survey }, { New-SE2LedgerProbe -RunId $run -Initialize -Spike W4Copy },
        { New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + $run) -Spike W4Copy }, { New-SE2LedgerProbe -RunId $run -Spike W4Copy -Steps 1 })) {
    $caught = $false
    try { $null = & $bad } catch { $caught = $true }
    Assert-True $caught ('Bad W4 probe accepted: ' + $bad)
}
$w4Probe = New-SE2LedgerProbe -RunId $run -Initialize -SaveName ('IF-R00-' + $run) -Spike W4Survey
Assert-True ($w4Probe.Spike -ceq 'W4Survey' -and $w4Probe.Initialize -and $w4Probe.Steps -eq 0) 'W4 survey probe shape.'
$p = New-SE2LedgerProbe -RunId $run -Spike W4Copy
Assert-True ($p.Spike -ceq 'W4Copy' -and -not $p.Initialize -and -not $p.Contains('SaveName')) 'W4 copy probe shape.'
# The harness pins match the fixture market and the core's refusal texts (the contract tests pin the same values from code).
Assert-True ($script:SE2W4QuarryDefaultStock -eq 300 -and $script:SE2W4FoundryDefaultStock -eq 40 -and $script:SE2W4FoundryConsumption -eq 5 -and
    $script:SE2W4HaulUnits -eq 60 -and $script:SE2W4RingSize -eq 1024 -and $script:SE2W4MinSeparationMeters -eq 2000) 'W4 numeric pins.'
# W4 case verdicts: concrete outcomes pass; a missing or wrong one fails its case and only its case.
$w4Survey = [ordered]@{ fixtureScanTruncated = $false
    bindQuarry_outcome = 'accepted'; bindQuarry_candidateStatic = $true; bindFoundry_outcome = 'accepted'; bindFoundry_candidateStatic = $true
    bindFoundry_separationMeters = 2312.4; atFoundry_portSeparationMeters = 2312.6; bindFoundryFar_outcome = 'refused'; bindFoundryFar_bindRefusal = 'CandidateMissing'
    buyQuarry_outcome = 'Applied'; buyQuarry_nativeInvoked = $true; buyQuarry_replayed = $false; buyQuarry_oreDelta = 60
    buyQuarry_oreBefore = 0; buyQuarry_oreAfter = 60
    buyQuarry_receiptTotal = 245.28; buyQuarry_creditsBefore = 745.53; buyQuarry_creditsAfter = 500.25
    haulLabel = 'devHaulStandIn'; haulWithdrawn = 60; haulDeposited = 60; haulQuarryDelta = -60; haulFoundryDelta = 60
    sellFoundry_outcome = 'Applied'; sellFoundry_nativeInvoked = $true; sellFoundry_replayed = $false; sellFoundry_oreDelta = -60
    sellFoundry_oreBefore = 60; sellFoundry_oreAfter = 0
    sellFoundry_receiptTotal = 120.5; sellFoundry_creditsBefore = 500.25; sellFoundry_creditsAfter = 620.75
    sellFoundry_stationStockBefore = 30; sellFoundry_stationStockAfter = 90; sellFoundry_tickBefore = 5; sellFoundry_tickAfter = 5
    sellFoundry_bidBefore = 2.4; sellFoundry_bidAfter = 1.9; afterTicks_tick = 7; afterTicks_foundryStock = 80; afterTicks_foundryBid = 2.0
    setUp_outcome = 'accepted'; setUp_tick = 2; setUp_target = 2; setUp_quarryStock = 300; setUp_foundryStock = 40; setUp_consumed = 0; setUp_foundryConsumption = 5
    economySamples = 15; tickSteps = 4; tickMaxStep = 1; tickAheadSamples = 0; tickLagSamples = 0; tickBackwardsSamples = 0
    advancedSeen = 4; advancedNotSingle = 0; driverAdvanced = 3
    refuseCredits_quoteTotal = 900.5; refuseUnits_portRefusal = 'InsufficientUnits'; refusePortRoom_portRefusal = 'InsufficientMass'
    splitBuy1_outcome = 'Applied'; splitBuy1_nativeInvoked = $true; splitBuy1_replayed = $false; splitBuy1_oreDelta = 5
    splitBuy1_oreBefore = 0; splitBuy1_oreAfter = 5
    splitBuy1_receiptTotal = 15.25; splitBuy1_creditsBefore = 620.75; splitBuy1_creditsAfter = 605.5
    splitBuy2_outcome = 'Applied'; splitBuy2_nativeInvoked = $true; splitBuy2_replayed = $false; splitBuy2_oreDelta = 5
    splitBuy2_oreBefore = 5; splitBuy2_oreAfter = 10
    splitBuy2_receiptTotal = 15.25; splitBuy2_creditsBefore = 605.5; splitBuy2_creditsAfter = 590.25
    roundTripSell_outcome = 'Applied'; roundTripSell_nativeInvoked = $true; roundTripSell_replayed = $false; roundTripSell_oreDelta = -10
    roundTripSell_oreBefore = 10; roundTripSell_oreAfter = 0
    roundTripSell_receiptTotal = 29.0; roundTripSell_creditsBefore = 590.25; roundTripSell_creditsAfter = 619.25; quote10 = 30.25
    ringFillDone = $true; ringFillError = $null; ringFillFailures = 0; end_receipts = 1024; end_payloadBytes = 210000
    ringFillTrades = 1019; fillMs_count = 1019; fillMs_nearFullCount = 64
    fillMs_firstMedian = 40.0; fillMs_nearFullMedian = 45.0; fillMs_nearFullP95 = 50.0; fillMs_max = 60.0
    tickAdvancedFull_count = 1; tickAdvancedFull_medianMs = 0.3; tickNotDueFull_count = 4; tickNotDueFull_medianMs = 0.01
    captureFull_count = 10; captureFull_medianMs = 0.8
    buyFullRing_outcome = 'Applied'; buyFullRing_nativeInvoked = $true; buyFullRing_replayed = $false; buyFullRing_oreDelta = 1
    buyFullRing_oreBefore = 1; buyFullRing_oreAfter = 2
    buyFullRing_receiptTotal = 3.75; buyFullRing_creditsBefore = 641.0; buyFullRing_creditsAfter = 637.25
    buyFullRing_hostMs = 50.0; buyFullRing_receiptsBefore = 1024; buyFullRing_receiptsAfter = 1024
    sellFullRing_outcome = 'Applied'; sellFullRing_nativeInvoked = $true; sellFullRing_replayed = $false; sellFullRing_oreDelta = -1
    sellFullRing_oreBefore = 2; sellFullRing_oreAfter = 1
    sellFullRing_receiptTotal = 3.25; sellFullRing_creditsBefore = 637.25; sellFullRing_creditsAfter = 640.5
    sellFullRing_hostMs = 51.0; sellFullRing_receiptsBefore = 1024; sellFullRing_receiptsAfter = 1024
    end_quarryKey = 'qk'; end_foundryKey = 'fk'; end_lastReceiptOrderId = 'oid'; end_credits = 640.5 }
$w4Refusals = @(@('refuseCredits', 'DomainRejected', $script:SE2W4CreditsMessage), @('refuseUnits', 'PortRejected', 'InsufficientUnits'),
    @('refuseStock', 'DomainRejected', $script:SE2W4StockMessage), @('refuseStationRoom', 'DomainRejected', $script:SE2W4StationRoomMessage),
    @('refusePortRoom', 'PortRejected', 'InsufficientMass'))
foreach ($r in $w4Refusals) {
    $w4Survey[$r[0] + '_outcome'] = 'refused'; $w4Survey[$r[0] + '_refusal'] = $r[1]; $w4Survey[$r[0] + '_error'] = $r[2]; $w4Survey[$r[0] + '_nativeInvoked'] = $false
    $w4Survey[$r[0] + '_replayed'] = $false
    $w4Survey[$r[0] + '_oreDelta'] = 0; $w4Survey[$r[0] + '_creditsBefore'] = 600.5; $w4Survey[$r[0] + '_creditsAfter'] = 600.5
    $w4Survey[$r[0] + '_tickBefore'] = 3; $w4Survey[$r[0] + '_tickAfter'] = 3; $w4Survey[$r[0] + '_revisionBefore'] = 10; $w4Survey[$r[0] + '_revisionAfter'] = 10
}
$w4Copy = [ordered]@{ fixtureScanTruncated = $false; first_mode = 'Active'; first_tick = 8
    first_receipts = 1024; first_bindings = 2; first_credits = 640.5; first_payloadBytes = 210000
    first_quarryKey = 'qk'; first_foundryKey = 'fk'; first_lastReceiptOrderId = 'oid'; first_quarryKeyMatchesPort = $true; first_foundryKeyMatchesPort = $true
    copyPorts_quarryResolved = $true; copyPorts_foundryResolved = $true; copyPorts_quarryWriters = 'Isolated'; copyPorts_foundryWriters = 'Isolated'
    copySell_outcome = 'Applied'; copySell_nativeInvoked = $true; copySell_replayed = $false; copySell_oreDelta = -1
    copySell_oreBefore = 1.000001; copySell_oreAfter = 0.000001
    copySell_receiptTotal = 3.5; copySell_creditsBefore = 640.5; copySell_creditsAfter = 644.0
    copySell_hostMs = 12.5; copySell_receiptsBefore = 1024; copySell_receiptsAfter = 1024 }
$w4Good = Get-SE2W4CaseResults -Survey $w4Survey -Copy $w4Copy
$w4Names = 'Bind', 'TwoStationLoop', 'PriceResponse', 'Amendment7', 'Refusals', 'RoundTrip', 'PERF-002', 'CopiedSave'
Assert-True ((@($w4Good.Keys) -join ',') -ceq ($w4Names -join ',')) 'W4 case list.'
foreach ($name in $w4Names) { Assert-True ($w4Good[$name].status -ceq 'passed') ("Good W4 case rejected: $name " + (@($w4Good[$name].failures) -join ',')) }
Assert-True ($w4Good['RoundTrip'].numbers['loss'] -eq 1.5 -and $w4Good['PriceResponse'].numbers['ticksAfterDelivery'] -eq 2) 'W4 key numbers.'
$w4Bad = @(
    # Bind: the real host bind, static candidates, 2 km by both measures, the far port not a candidate from the quarry.
    @('Survey', 'bindQuarry_outcome', 'refused', 'Bind'), @('Survey', 'bindFoundry_outcome', $null, 'Bind'), @('Survey', 'bindFoundry_candidateStatic', $false, 'Bind'),
    @('Survey', 'bindQuarry_candidateStatic', $null, 'Bind'), @('Survey', 'bindFoundry_separationMeters', 1999.9, 'Bind'), @('Survey', 'atFoundry_portSeparationMeters', $null, 'Bind'),
    @('Survey', 'atFoundry_portSeparationMeters', '2312', 'Bind'), @('Survey', 'bindFoundryFar_outcome', 'accepted', 'Bind'), @('Survey', 'bindFoundryFar_bindRefusal', 'TooFar', 'Bind'),
    @('Survey', 'bindQuarry_candidateStatic', (,$true), 'Bind'), @('Survey', 'bindFoundry_separationMeters', (,2312.4), 'Bind'),
    @('Survey', 'bindFoundry_separationMeters', [double]::PositiveInfinity, 'Bind'), @('Survey', 'atFoundry_portSeparationMeters', [double]::NaN, 'Bind'),
    # Two-station loop: buy 60, the labelled haul moves 60, sell 60 for credits.
    @('Survey', 'buyQuarry_outcome', 'refused', 'TwoStationLoop'), @('Survey', 'buyQuarry_oreDelta', 59, 'TwoStationLoop'), @('Survey', 'buyQuarry_nativeInvoked', $false, 'TwoStationLoop'),
    @('Survey', 'buyQuarry_replayed', $true, 'TwoStationLoop'), @('Survey', 'buyQuarry_receiptTotal', 0, 'TwoStationLoop'),
    @('Survey', 'buyQuarry_oreAfter', 0, 'TwoStationLoop'), @('Survey', 'buyQuarry_oreBefore', $null, 'TwoStationLoop'),
    @('Survey', 'buyQuarry_creditsAfter', 1000, 'TwoStationLoop'), @('Survey', 'buyQuarry_creditsBefore', $null, 'TwoStationLoop'),
    @('Survey', 'haulLabel', $null, 'TwoStationLoop'), @('Survey', 'haulWithdrawn', 59, 'TwoStationLoop'), @('Survey', 'haulDeposited', $null, 'TwoStationLoop'),
    @('Survey', 'haulQuarryDelta', 0, 'TwoStationLoop'), @('Survey', 'haulFoundryDelta', $null, 'TwoStationLoop'),
    @('Survey', 'sellFoundry_oreDelta', -59, 'TwoStationLoop'), @('Survey', 'sellFoundry_outcome', 'Uncertain', 'TwoStationLoop'), @('Survey', 'sellFoundry_creditsAfter', 500.25, 'TwoStationLoop'),
    @('Survey', 'sellFoundry_receiptTotal', 0, 'TwoStationLoop'), @('Survey', 'sellFoundry_creditsAfter', 620.5, 'TwoStationLoop'),
    # Price response: the delivery adds 60 (less consumption), the bid falls, 2+ ticks of 5 consumption, the bid rises again.
    @('Survey', 'sellFoundry_stationStockAfter', 89, 'PriceResponse'), @('Survey', 'sellFoundry_bidAfter', 2.4, 'PriceResponse'), @('Survey', 'afterTicks_tick', 6, 'PriceResponse'),
    @('Survey', 'afterTicks_foundryStock', 90, 'PriceResponse'), @('Survey', 'afterTicks_foundryBid', 1.9, 'PriceResponse'), @('Survey', 'afterTicks_foundryBid', $null, 'PriceResponse'),
    @('Survey', 'sellFoundry_bidBefore', $null, 'PriceResponse'), @('Survey', 'sellFoundry_tickBefore', '5', 'PriceResponse'),
    @('Survey', 'afterTicks_tick', 7.5, 'PriceResponse'),
    # Amendment 7: defaults after set-up, anchored, one tick a period, no catch-up.
    @('Survey', 'setUp_outcome', 'refused', 'Amendment7'), @('Survey', 'setUp_tick', 0, 'Amendment7'), @('Survey', 'setUp_target', 3, 'Amendment7'),
    @('Survey', 'setUp_quarryStock', 299, 'Amendment7'), @('Survey', 'setUp_foundryStock', 35, 'Amendment7'), @('Survey', 'setUp_consumed', 5, 'Amendment7'),
    @('Survey', 'tickSteps', 1, 'Amendment7'), @('Survey', 'tickMaxStep', 2, 'Amendment7'), @('Survey', 'tickAheadSamples', 1, 'Amendment7'),
    @('Survey', 'tickMaxStep', 0, 'Amendment7'), @('Survey', 'economySamples', 0, 'Amendment7'), @('Survey', 'economySamples', 3, 'Amendment7'),
    @('Survey', 'tickBackwardsSamples', 1, 'Amendment7'), @('Survey', 'tickBackwardsSamples', $null, 'Amendment7'), @('Survey', 'tickSteps', 4.5, 'Amendment7'),
    @('Survey', 'tickLagSamples', 1, 'Amendment7'), @('Survey', 'advancedSeen', 0, 'Amendment7'), @('Survey', 'advancedNotSingle', 1, 'Amendment7'),
    @('Survey', 'advancedSeen', 6, 'Amendment7'), @('Survey', 'driverAdvanced', 5, 'Amendment7'),
    @('Survey', 'tickLagSamples', $null, 'Amendment7'), @('Survey', 'driverAdvanced', 0, 'Amendment7'), @('Survey', 'driverAdvanced', $null, 'Amendment7'),
    # Refusals: each named refusal and text, no native call, nothing moved, account and revision unchanged.
    @('Survey', 'refuseCredits_error', $script:SE2W4StockMessage, 'Refusals'), @('Survey', 'refuseCredits_refusal', 'PortRejected', 'Refusals'),
    @('Survey', 'refuseCredits_quoteTotal', 600.5, 'Refusals'), @('Survey', 'refuseUnits_portRefusal', 'InsufficientMass', 'Refusals'),
    @('Survey', 'refuseUnits_error', $null, 'Refusals'), @('Survey', 'refuseStock_error', $script:SE2W4StationRoomMessage, 'Refusals'),
    @('Survey', 'refuseStock_nativeInvoked', $true, 'Refusals'), @('Survey', 'refuseStationRoom_error', $script:SE2W4StockMessage, 'Refusals'),
    @('Survey', 'refuseStationRoom_outcome', 'Applied', 'Refusals'), @('Survey', 'refusePortRoom_portRefusal', 'InsufficientUnits', 'Refusals'),
    @('Survey', 'refusePortRoom_refusal', 'DomainRejected', 'Refusals'), @('Survey', 'refuseUnits_oreDelta', 1, 'Refusals'),
    @('Survey', 'refuseStock_creditsAfter', 590.5, 'Refusals'), @('Survey', 'refuseStationRoom_revisionAfter', 11, 'Refusals'),
    @('Survey', 'refusePortRoom_tickAfter', $null, 'Refusals'), @('Survey', 'refuseStock_tickAfter', 'bogus', 'Refusals'),
    @('Survey', 'refuseStock_revisionAfter', '10', 'Refusals'), @('Survey', 'refuseStock_revisionBefore', 10.5, 'Refusals'),
    # Round trip: both halves and the sell-back applied, the halves at least the whole quote, the spread lost.
    @('Survey', 'splitBuy1_outcome', 'refused', 'RoundTrip'), @('Survey', 'splitBuy2_oreDelta', 4, 'RoundTrip'), @('Survey', 'roundTripSell_oreDelta', -9, 'RoundTrip'),
    @('Survey', 'roundTripSell_receiptTotal', 30.5, 'RoundTrip'), @('Survey', 'roundTripSell_receiptTotal', $null, 'RoundTrip'), @('Survey', 'quote10', 31.0, 'RoundTrip'),
    @('Survey', 'roundTripSell_receiptTotal', -1, 'RoundTrip'), @('Survey', 'roundTripSell_replayed', $true, 'RoundTrip'),
    @('Survey', 'splitBuy2_creditsAfter', 605.5, 'RoundTrip'), @('Survey', 'quote10', $null, 'RoundTrip'),
    # PERF-002: the ring filled by real trades, the tick, trade and read timed with the ring full, the copy trading with it.
    @('Survey', 'ringFillDone', $false, 'PERF-002'), @('Survey', 'ringFillError', 'gaveUp', 'PERF-002'), @('Survey', 'ringFillFailures', 1, 'PERF-002'),
    @('Survey', 'ringFillTrades', 0, 'PERF-002'), @('Survey', 'fillMs_count', 0, 'PERF-002'), @('Survey', 'fillMs_nearFullCount', 0, 'PERF-002'),
    @('Survey', 'fillMs_nearFullMedian', $null, 'PERF-002'), @('Survey', 'fillMs_nearFullP95', $null, 'PERF-002'),
    @('Survey', 'fillMs_nearFullMedian', -1, 'PERF-002'), @('Survey', 'fillMs_firstMedian', [double]::PositiveInfinity, 'PERF-002'),
    @('Survey', 'fillMs_max', [double]::NaN, 'PERF-002'),
    @('Survey', 'tickAdvancedFull_count', 0, 'PERF-002'), @('Survey', 'tickNotDueFull_count', 0, 'PERF-002'), @('Survey', 'captureFull_count', 0, 'PERF-002'),
    @('Survey', 'tickAdvancedFull_medianMs', $null, 'PERF-002'), @('Survey', 'tickNotDueFull_medianMs', $null, 'PERF-002'),
    @('Survey', 'tickAdvancedFull_medianMs', -1, 'PERF-002'), @('Survey', 'captureFull_medianMs', -1, 'PERF-002'), @('Survey', 'captureFull_medianMs', $null, 'PERF-002'),
    @('Survey', 'end_payloadBytes', $null, 'PERF-002'), @('Survey', 'end_payloadBytes', 0, 'PERF-002'), @('Copy', 'first_payloadBytes', 0, 'PERF-002'),
    @('Survey', 'buyFullRing_receiptsBefore', 1023, 'PERF-002'), @('Survey', 'buyFullRing_receiptsAfter', 1023, 'PERF-002'),
    @('Survey', 'buyFullRing_nativeInvoked', $false, 'PERF-002'), @('Survey', 'sellFullRing_oreDelta', 0, 'PERF-002'),
    @('Survey', 'sellFullRing_oreBefore', -1, 'PERF-002'),
    @('Survey', 'sellFullRing_hostMs', $null, 'PERF-002'), @('Survey', 'sellFullRing_hostMs', -1, 'PERF-002'),
    @('Survey', 'sellFullRing_outcome', 'refused', 'PERF-002'), @('Copy', 'copySell_hostMs', $null, 'PERF-002'),
    @('Copy', 'copySell_receiptsBefore', 1023, 'PERF-002'), @('Copy', 'copySell_receiptsAfter', 1023, 'PERF-002'),
    # Copied save: same keys, last order and account, two bindings, both ports resolved and Isolated, the quarry still trades.
    @('Copy', 'first_quarryKey', 'other', 'CopiedSave'), @('Copy', 'first_foundryKey', $null, 'CopiedSave'), @('Copy', 'first_lastReceiptOrderId', 'other', 'CopiedSave'),
    @('Copy', 'first_mode', 'Quarantined', 'CopiedSave'), @('Copy', 'first_tick', -99, 'CopiedSave'),
    @('Survey', 'end_lastReceiptOrderId', '', 'CopiedSave'), @('Copy', 'first_credits', 640.25, 'CopiedSave'), @('Survey', 'end_credits', $null, 'CopiedSave'),
    @('Copy', 'first_bindings', 1, 'CopiedSave'), @('Copy', 'first_quarryKeyMatchesPort', $false, 'CopiedSave'), @('Copy', 'copyPorts_foundryResolved', $false, 'CopiedSave'),
    @('Copy', 'copyPorts_quarryWriters', 'Shared', 'CopiedSave'), @('Copy', 'copyPorts_foundryWriters', $null, 'CopiedSave'),
    @('Copy', 'copySell_outcome', 'refused', 'PERF-002,CopiedSave'), @('Copy', 'copySell_oreDelta', 0, 'PERF-002,CopiedSave'),
    @('Copy', 'copySell_receiptTotal', 0, 'PERF-002,CopiedSave'), @('Copy', 'copySell_creditsAfter', 640.5, 'PERF-002,CopiedSave'))
foreach ($bad in $w4Bad) {
    $s = [ordered]@{} + $w4Survey; $c = [ordered]@{} + $w4Copy
    $target = @{ Survey = $s; Copy = $c }[$bad[0]]
    $target[$bad[1]] = $bad[2]
    $result = Get-SE2W4CaseResults -Survey $s -Copy $c
    $failed = @($result.Keys | Where-Object { $result[$_].status -ceq 'failed' })
    Assert-True (($failed -join ',') -ceq $bad[3]) ("W4 bad value failed the wrong cases: " + ($bad -join ' ') + "; actual failures: " + ($failed -join ','))
}
# The ring size counts for both PERF-002 and the copy: a short ring fails both, and only those.
foreach ($where in @('Survey', 'Copy')) {
    $s = [ordered]@{} + $w4Survey; $c = [ordered]@{} + $w4Copy
    @{ Survey = $s; Copy = $c }[$where][$(if ($where -ceq 'Survey') { 'end_receipts' } else { 'first_receipts' })] = 1023
    $result = Get-SE2W4CaseResults -Survey $s -Copy $c
    Assert-True ((@($result.Keys | Where-Object { $result[$_].status -cne 'passed' }) -join ',') -ceq 'PERF-002,CopiedSave') "A short receipt ring in the $where summary passed."
}
# The world's consumption counts for the price response and amendment 7: zeroed (the scripted seed) fails both, and only those.
foreach ($value in @(0, $null)) {
    $s = [ordered]@{} + $w4Survey; $s['setUp_foundryConsumption'] = $value
    $result = Get-SE2W4CaseResults -Survey $s -Copy $w4Copy
    Assert-True ((@($result.Keys | Where-Object { $result[$_].status -cne 'passed' }) -join ',') -ceq 'PriceResponse,Amendment7') "A world with foundry consumption '$value' passed."
}
# A refusal may span economy ticks, but cannot publish its own revision or wind the clock backward.
$s = [ordered]@{} + $w4Survey; $s['refuseStock_tickAfter'] = 4; $s['refuseStock_revisionAfter'] = 11
Assert-True ((Get-SE2W4CaseResults -Survey $s -Copy $w4Copy)['Refusals'].status -ceq 'passed') 'A refusal across an economy tick failed.'
foreach ($value in @(@(4, 999), @(2, 9), @('bogus', 'bogus'))) {
    $s = [ordered]@{} + $w4Survey; $s['refuseStock_tickAfter'] = $value[0]; $s['refuseStock_revisionAfter'] = $value[1]
    Assert-True ((Get-SE2W4CaseResults -Survey $s -Copy $w4Copy)['Refusals'].status -ceq 'failed') ('A refusal with invalid tick and revision deltas passed: ' + ($value -join ','))
}
# Sale stock arithmetic can agree even with a backward or fractional delivery tick.
foreach ($value in @(@(6, 95, 85), @(4.8, 89, 79))) {
    $s = [ordered]@{} + $w4Survey; $s['sellFoundry_tickBefore'] = $value[0]
    $s['sellFoundry_stationStockAfter'] = $value[1]; $s['afterTicks_foundryStock'] = $value[2]
    Assert-True ((Get-SE2W4CaseResults -Survey $s -Copy $w4Copy)['PriceResponse'].status -ceq 'failed') 'Invalid delivery ticks passed despite matching stock arithmetic.'
}
# Set-up supplies the first baseline. The last advance can follow the last tick-step sample.
$s = [ordered]@{} + $w4Survey; $s['economySamples'] = $s['tickSteps']; $s['advancedSeen'] = $s['tickSteps'] + 1
Assert-True ((Get-SE2W4CaseResults -Survey $s -Copy $w4Copy)['Amendment7'].status -ceq 'passed') 'Valid economy sampling boundaries failed.'
# Both copies can agree on the wrong binding arrangement, so equality alone cannot pass.
$s = [ordered]@{} + $w4Survey; $c = [ordered]@{} + $w4Copy
$s['end_foundryKey'] = $s['end_quarryKey']; $c['first_foundryKey'] = $c['first_quarryKey']
Assert-True ((Get-SE2W4CaseResults -Survey $s -Copy $c)['CopiedSave'].status -ceq 'failed') 'Two stations with the same copied binding passed.'
# Zero-cost buys and a negative sale have matching credit deltas, but are still invalid receipts.
$s = [ordered]@{} + $w4Survey; $s['buyQuarry_receiptTotal'] = 0; $s['buyQuarry_creditsAfter'] = $s['buyQuarry_creditsBefore']
Assert-True ((Get-SE2W4CaseResults -Survey $s -Copy $w4Copy)['TwoStationLoop'].status -ceq 'failed') 'A zero-cost buy passed.'
$s = [ordered]@{} + $w4Survey; $s['roundTripSell_receiptTotal'] = -1; $s['roundTripSell_creditsAfter'] = $s['roundTripSell_creditsBefore'] - 1
Assert-True ((Get-SE2W4CaseResults -Survey $s -Copy $w4Copy)['RoundTrip'].status -ceq 'failed') 'A negative sale receipt passed.'
# Named failures.
$s = [ordered]@{} + $w4Survey; $s['tickMaxStep'] = 2
Assert-True (@((Get-SE2W4CaseResults -Survey $s -Copy $w4Copy)['Amendment7'].failures) -ccontains 'catchUpStep') 'A catch-up step was not named.'
$s = [ordered]@{} + $w4Survey; $s['afterTicks_foundryBid'] = 1.9
Assert-True (@((Get-SE2W4CaseResults -Survey $s -Copy $w4Copy)['PriceResponse'].failures) -ccontains 'bidDidNotRise') 'A bid that did not rise was not named.'
$s = [ordered]@{} + $w4Survey; $s['roundTripSell_receiptTotal'] = 30.5; $s['roundTripSell_creditsAfter'] = 620.75
Assert-True (@((Get-SE2W4CaseResults -Survey $s -Copy $w4Copy)['RoundTrip'].failures) -ccontains 'spreadNotLost') 'A round trip that gained was not named.'
# Truncated or unknown fixture scans void every case; missing launches leave no case passing.
foreach ($where in @('Survey', 'Copy')) {
    foreach ($value in @($true, $null)) {
        $s = [ordered]@{} + $w4Survey; $c = [ordered]@{} + $w4Copy
        @{ Survey = $s; Copy = $c }[$where]['fixtureScanTruncated'] = $value
        $result = Get-SE2W4CaseResults -Survey $s -Copy $c
        Assert-True (@($result.Keys | Where-Object { $result[$_].status -ceq 'passed' }).Count -eq 0) "A truncated or unknown $where fixture scan left a W4 case passing."
    }
}
$result = Get-SE2W4CaseResults -Survey $w4Survey -Copy $null
Assert-True ($result['CopiedSave'].status -ceq 'not-run' -and $result['PERF-002'].status -ceq 'failed') 'A W4 run with no copy summary passed the copy cases.'
$result = Get-SE2W4CaseResults -Survey $null -Copy $null
Assert-True (@($result.Keys | Where-Object { $result[$_].status -ceq 'passed' }).Count -eq 0) 'A W4 run with no summaries passed a case.'
# W3 kill gate: a force-stop after w3KillReady with no save or late capture passes; anything else fails.
$killCheck = [ordered]@{ forcedStop = $true; stoppedProcessCount = 1; closeWindowCount = 0; cleanEngineShutdown = $false; exitCode = -1; worldLoads = 1
    protectedProcessCount = 0; focusOwnedSamples = 0 }
$killEvents = @((Ev 'ledgerReady'), (Ev 'captureCalled'), (Ev 'w3Result' @{ label = 'killBuy' }), (Ev 'w3KillReady'))
Assert-True (@(Get-SE2W3KillFailures -Check $killCheck -Events $killEvents -RunId $run).Count -eq 0) 'Good W3 kill rejected.'
Assert-True (@(Get-SE2W3KillFailures -Check $killCheck -Events (@($killEvents) + @(Ev 'captureCalled')) -RunId $run) -ccontains 'savedBeforeStop') 'A capture after the killed trade passed.'
Assert-True (@(Get-SE2W3KillFailures -Check $killCheck -Events (@($killEvents) + @(Ev 'spikeDone')) -RunId $run) -ccontains 'probeFinishedBeforeKill') 'A kill after spikeDone passed.'
Assert-True (@(Get-SE2W3KillFailures -Check $killCheck -Events @($killEvents | Select-Object -First 3) -RunId $run) -ccontains 'killedBeforeKillReady') 'A kill before w3KillReady passed.'
$cleanCheck = [ordered]@{} + $killCheck; $cleanCheck['forcedStop'] = $false; $cleanCheck['cleanEngineShutdown'] = $true; $cleanCheck['exitCode'] = 0
Assert-True (@(Get-SE2W3KillFailures -Check $cleanCheck -Events $killEvents -RunId $run).Count -ge 3) 'A clean close passed as a W3 kill.'

# #96 NeverEnabled: only the exact trading-on host notice is not activity; any other Exchange line counts.
$prefix = '2026-12-03 13:00:00.000 [IF] '
$notice = $prefix + 'Exchange host: retail port reader; trading on in settings.'
$never = Get-SE2NeverEnabledExchangeLines -Lines @(($prefix + 'Plugin constructed; v0.2.1.'), $notice)
Assert-True ($never.exchangeHostNotice -eq 1 -and $never.exchangeLogLines -eq 0) 'The trading-on host notice alone must read as no Exchange activity.'
foreach ($bad in @(
        @(($prefix + 'Exchange host: retail port reader; trading off in settings.'), 0, 1),
        @(($prefix + 'Exchange host: unavailable (no port reader); the Exchange tab stays read-only.'), 0, 1),
        @(($prefix + 'Exchange host: retail port reader; trading on in settings. Port read follows.'), 0, 1),
        @(($prefix + 'Exchange host: retail port reader; trading on in settings.x'), 0, 1),
        @(($prefix + 'exchange host: retail port reader; trading on in settings.'), 0, 0),
        @(($prefix + 'Exchange ports read: 1 of 1 bound; writers Isolated.'), 0, 1))) {
    $result = Get-SE2NeverEnabledExchangeLines -Lines @($bad[0])
    Assert-True ($result.exchangeHostNotice -eq $bad[1] -and $result.exchangeLogLines -eq $bad[2]) ('NeverEnabled line miscounted: ' + $bad[0])
}
$twice = Get-SE2NeverEnabledExchangeLines -Lines @($notice, $notice, ($prefix + 'Exchange ports read: 0 of 1 bound.'))
Assert-True ($twice.exchangeHostNotice -eq 2 -and $twice.exchangeLogLines -eq 1) 'Two notices and one port read must count as two notices and one activity line.'
$none = Get-SE2NeverEnabledExchangeLines -Lines @()
Assert-True ($none.exchangeHostNotice -eq 0 -and $none.exchangeLogLines -eq 0) 'An empty or missing log has no notice (so tradingOnNotConfirmed fails).'
Assert-True ($script:SE2TradingOnHostNotice -ceq 'Exchange host: retail port reader; trading on in settings.') 'The trading-on notice text.'

# #96 W1b-K: a missing key is reported on its own; only two present keys are compared.
function W1bKeys($final, $reload, $copy) { Get-SE2W1bKeyAcrossSave -Survey ([ordered]@{ KkeyFinal = $final }) -Reload ([ordered]@{ KkeyNow = $reload }) -Copy ([ordered]@{ KkeyNow = $copy }) }
$k = W1bKeys 'k1' 'k1' 'k1'
Assert-True ($k.sameAfterReload -eq $true -and $k.sameAfterCopy -eq $true -and -not $k.keyFinalMissing -and -not $k.reloadKeyMissing -and -not $k.copyKeyMissing) 'Equal W1b keys must compare equal.'
$k = W1bKeys 'k1' 'k2' 'K1'
Assert-True ($k.sameAfterReload -eq $false -and $k.sameAfterCopy -eq $false -and -not $k.keyFinalMissing) 'A changed W1b key (case included) must compare false, and is not a missing key.'
foreach ($missing in @($null, '', 5)) {
    $k = W1bKeys $missing 'k1' 'k1'
    Assert-True ($k.keyFinalMissing -eq $true -and $null -eq $k.sameAfterReload -and $null -eq $k.sameAfterCopy -and $null -eq $k.surveyKeyFinal) "A missing survey key ($missing) must read keyFinalMissing, not a changed key."
}
$k = W1bKeys 'k1' $null 'k1'
Assert-True ($k.reloadKeyMissing -eq $true -and $null -eq $k.sameAfterReload -and $k.sameAfterCopy -eq $true -and -not $k.keyFinalMissing) 'A missing reload key must read reloadKeyMissing.'
$k = Get-SE2W1bKeyAcrossSave -Survey $null -Reload ([ordered]@{ KkeyNow = 'k1' }) -Copy $null
Assert-True ($k.keyFinalMissing -and $k.copyKeyMissing -and $null -eq $k.sameAfterReload -and $null -eq $k.sameAfterCopy) 'A launch with no w1bSummary must read as missing keys.'

# #96 engine warnings: every ledger launch keeps the counted lines, and every case lists the launches that logged any.
$engine = @('2026-12-03 13:00:01.000 - Main Thread ->  Info: World loaded',
    '2026-12-03 13:00:02.000 - Main Thread ->  Warning: Grid split produced an empty grid',
    '2026-12-03 13:00:03.000 - Worker 2 ->  Error: Physics body missing',
    'Warning: not an engine line')
$warned = @(Get-SE2LedgerWarningLines -Lines $engine)
Assert-True ($warned.Count -eq 2 -and $warned[0].EndsWith('empty grid') -and $warned[1].EndsWith('Physics body missing')) 'The engine warning and error lines (and only those) must be kept.'
Assert-True ($warned.Count -eq @($engine | Where-Object { $_ -match ' - [^>]*->  (Warning|Error): ' }).Count) 'The kept lines must be the lines loggedWarningsOrErrors counts.'
$long = '2026-12-03 13:00:02.000 - Main Thread ->  Warning: ' + ('x' * 1000)
$many = @(Get-SE2LedgerWarningLines -Lines @(1..30 | ForEach-Object { $long }))
Assert-True ($many.Count -eq 20 -and @($many | Where-Object { $_.Length -ne 300 }).Count -eq 0) 'Kept warning lines are clipped to 300 characters, at most 20.'
Assert-True (@(Get-SE2LedgerWarningLines -Lines @()).Count -eq 0) 'No lines, no warnings.'
$launches = @([ordered]@{ label = 'survey'; loggedWarningsOrErrors = 0 }, [ordered]@{ label = 'reload'; loggedWarningsOrErrors = 2 })
Assert-True ((@(Get-SE2CaseEngineWarnings -Launches $launches) -join '|') -ceq 'reload: 2') 'A launch that logged warnings must be listed with its count.'
Assert-True (@(Get-SE2CaseEngineWarnings -Launches @([ordered]@{ label = 'survey'; loggedWarningsOrErrors = 0 })).Count -eq 0) 'A launch without warnings is not listed.'
foreach ($badCount in @($null, '2', $true)) {
    $entry = [ordered]@{ label = 'copy' }
    if ($null -ne $badCount) { $entry['loggedWarningsOrErrors'] = $badCount }
    Assert-True ((@(Get-SE2CaseEngineWarnings -Launches @($entry)) -join '|') -ceq 'copy: unknown') "A missing or non-numeric warning count ($badCount) must read unknown, never none."
}
Assert-True ((@(Get-SE2CaseEngineWarnings -Launches @([pscustomobject]@{ label = 'kill'; loggedWarningsOrErrors = 1 })) -join '|') -ceq 'kill: 1') 'A JSON-read launch is listed too.'
Assert-True (@(Get-SE2CaseEngineWarnings -Launches @()).Count -eq 0) 'A case with no launches lists nothing.'
Write-Host 'PASS: spike probes run alone; only the survey saves its own run.'

# ---- Launcher wiring (source checks) ----
$launcher = Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw
$policy = Get-Content -LiteralPath (Join-Path $repo 'scripts/SE2.PlaytestPolicy.ps1') -Raw
Assert-True ($launcher.Contains("Get-SE2EventValue `$doneEvent[0] 'coversAnchorTest'") -and $launcher.Contains("`$gate += 'anchorWindowShort'")) 'AnchoredPort launches fail when the sample window misses the anchor test.'
Assert-True ($launcher.Contains("(Get-SE2EventValue `$spikeDone[0] 'coversAnchorTest') -ne `$true) { `$gate += 'spawnWindowShort' }")) 'SpawnedPort launches fail when the sample window misses the anchor test.'
# W1b: a launch fails only when the probe did not finish; verdicts and the cross-launch key comparison are recorded.
Assert-True ($launcher.Contains("(Get-SE2EventValue `$doneEvent[0] 'coversSplitWatch') -ne `$true) { `$gate += 'w1bSplitWatchShort' }") -and
    $launcher.Contains("if (-not `$summary.Count) { `$gate += 'noW1bSummary' }") -and $launcher.Contains("-Spike W1bSurvey) ``") -and
    $launcher.Contains("'-startContent:SurvivalNOFTUE' '`"phase`":`"(save(Completed|Failed)|spikeFailed|ledgerFailed)`"' 360") -and
    $launcher.Contains("`$case['w1bKeyAcrossSave'] = Get-SE2W1bKeyAcrossSave -Survey `$case.launches[0].w1b -Reload `$case.launches[1].w1b -Copy `$case.launches[2].w1b") -and
    -not $launcher.Contains('sameAfterReload = [bool]')) 'W1b launches gate on spikeDone, w1bSummary and the split watch, and compare the key across save, reload and copy.'
# #96: engine warnings are never dropped. Every ledger launch keeps the counted lines and every case lists its warned launches.
Assert-True ($launcher.Contains("`$check['loggedWarningLines'] = @(Get-SE2LedgerWarningLines -Lines `$lines)") -and
    $launcher.Contains("`$case['engineWarnings'] = @(Get-SE2CaseEngineWarnings -Launches `$case.launches)") -and
    ($launcher.IndexOf("`$case['engineWarnings'] =") -gt $launcher.IndexOf('& $Body $case')) -and
    ($launcher.IndexOf("`$case['engineWarnings'] =") -lt $launcher.IndexOf("Write-Host `"Ledger case `${Name}:"))) 'Ledger launches must record warning lines and cases their warned launches (after the body ran).'
# Every gate that drops loggedWarningsOrErrors sits in a case that runs through Invoke-SE2LedgerCase (so it is recorded).
$dropped = [regex]::Matches($launcher, 'Where-Object \{ \$_ -cne ''loggedWarningsOrErrors'' \}')
$caseStart = $launcher.IndexOf("if (`$Mode -eq 'Ledger') {")
Assert-True ($dropped.Count -ge 6 -and @($dropped | Where-Object { $_.Index -lt $caseStart }).Count -eq 0) 'Warnings are dropped only inside ledger cases, where they are recorded.'
# W2: the run's own settings.json opts in to trading; a launch fails only when the probe did not finish.
Assert-True ($launcher.Contains("'{`"IFExchangeTrading`":true}' | Set-Content -LiteralPath (Join-Path `$dir 'settings.json') -Encoding ascii") -and
    $launcher.Contains("`$dir = Join-Path `$appData 'IndustrialFrontier'") -and $launcher.Contains("if (-not `$summary.Count) { `$gate += 'noW2Summary' }") -and
    $launcher.Contains("-Initialize -SaveName `$save -Spike W2Survey) ``") -and
    $launcher.Contains("(New-SE2LedgerProbe -RunId `$runId -Spike W2Verify) ('-start:' + `$save)") -and
    $launcher.Contains("if (`$summary.Count) { `$gate += @(Get-SE2W2OutcomeFailures -Label `$Label -Verdicts `$verdicts -Phases `$phases) }") -and
    $launcher.Contains("`$read.Check['w2Inconclusive'] = @(Get-SE2W2Inconclusive -Label `$Label -Verdicts `$verdicts)")) 'W2 launches opt in through the run settings and gate on spikeDone, w2Summary and the survey save.'
# W3: trading on in every launch's own settings; Kill is force-stopped after w3KillReady and gated as a kill; the save
# manifest is compared around the killed launch; the verdicts come from Get-SE2W3CaseResults.
Assert-True ($launcher.Contains("-Initialize -SaveName `$save -Spike W3Survey) '-startContent:SurvivalNOFTUE'") -and
    $launcher.Contains("(New-SE2LedgerProbe -RunId `$runId -Spike W3Kill) ('-start:' + `$save)") -and
    $launcher.Contains("@{ KillAfterObservation = '`"phase`":`"(w3KillReady|spikeDone|spikeFailed|ledgerFailed)`"'; LaunchTimeoutSeconds = 400 } -Kill") -and
    $launcher.Contains("`$gate = @(Get-SE2W3KillFailures -Check `$read.Check -Events `$read.Events -RunId `$runId)") -and
    $launcher.Contains("`$case['killSaveChange'] = Compare-SE2LedgerSaveManifest -Before `$manifest -After @(Get-SE2LedgerSaveManifest -SaveDir `$saveDir)") -and
    $launcher.Contains("if (-not `$Kill -and `$null -eq `$verdicts) { `$gate += 'noW3Summary' }") -and
    $launcher.Contains("`$w3 = Get-SE2W3CaseResults -Survey `$survey.verdicts") -and
    @([regex]::Matches($launcher, 'Set-SE2W3Settings')).Count -ge 4) 'W3 launches opt in through the run settings, gate the kill and compare the save around it.'
Assert-True ($launcher.Contains("`$neverExchange = Get-SE2NeverEnabledExchangeLines -Lines @(Get-Content -LiteralPath `$neverLog -ErrorAction SilentlyContinue)") -and
    -not $launcher.Contains("Where-Object { -not `$_.Contains('Exchange host: ') }") -and
    $launcher.Contains("if (`$read.Check.exchangeLogLines -ne 0) { `$neverFailures.Add('exchangeActivityLogged') }") -and
    $launcher.Contains("if (`$read.Check.exchangeHostNotice -ne 1) { `$neverFailures.Add('tradingOnNotConfirmed') }")) 'NeverEnabled must count every Exchange line but the exact trading-on host notice, and require that notice once.'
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
# and eight to phase 6's V1Load (3), V2InV1 (1) and CompatPause (4), four to PlayerLateDeclare, one to PanelVisual, one to PanelInput, two to R01 W1's Spikes and two to S8's AnchoredPort and two to R01 W1b's W1b (survey run, copied-save run each) and one to R01 N2a's EconomyTick and one to R01 W2's W2, four to R01 W3's W3 (the survey run, never-enabled and its plugin-free copy, v2-load), two to R01 W4's W4 (the survey run, the copied-save run), and two to v0.2.0's PlayerExchange (the seed, and one per Player launch in its loop), and one to the visible check's VisibleSeed (FlightSeed shares its launch line), and two to the generic Scenario case (the build run, the copied-save check run), and three to R02's SpawnedPort (the survey run, the copied-save run, the plugin-free copy).
Assert-True (@($enters | Where-Object { $_ -ceq "([Guid]::NewGuid().ToString('N'))" }).Count -eq 65 -and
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
