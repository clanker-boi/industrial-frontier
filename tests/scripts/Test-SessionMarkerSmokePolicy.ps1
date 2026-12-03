# Synthetic only: SessionMarker save/reload smoke acceptance and launcher wiring. No game
# lookup, no DLL load, no native process. PowerShell 5.1 and 7 compatible.
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.Common.ps1')
. (Join-Path $repo 'scripts/SE2.SaveGuard.ps1')
. (Join-Path $repo 'scripts/SE2.MarkerSmoke.ps1')
function Assert-True([bool]$condition, [string]$message) { if (-not $condition) { throw $message } }

$run = [Guid]::NewGuid().ToString('N')
$fixture = [Guid]::NewGuid().ToString('N')
$nonceA = [Guid]::NewGuid().ToString('N')
function Ev([string]$phase, [hashtable]$detail = @{}) {
    $data = [ordered]@{ phase = $phase; errorType = $null; runId = $run; fixtureId = $fixture; saveSequence = 1 }
    foreach ($key in $detail.Keys) { $data[$key] = $detail[$key] }
    # Round-trip through JSON exactly like the jsonl reader in the launcher.
    return ($data | ConvertTo-Json -Compress | ConvertFrom-Json)
}
function CleanCheck { [ordered]@{ exitCode = 0; cleanEngineShutdown = $true; loggedWarningsOrErrors = 0; worldLoads = 1
    closeWindowCount = 1; stoppedProcessCount = 0; protectedProcessCount = 0; saveContainerOnDisk = $true; saveFinishedLogLines = 1 } }
function SaveEvents {
    @((Ev 'pluginLoaded' @{ indexerConstructed = $true }),
        (Ev 'indexerActive' @{ isServer = $false }),
        (Ev 'indexerActive' @{ isServer = $true }),
        (Ev 'sessionConfigured'),
        (Ev 'componentInit' @{ loadedFromSave = $false; nextSeq = 1 }),
        (Ev 'saveRequested' @{ saveName = 'IF-R00-' + $run }),
        (Ev 'serializerCalled' @{ seq = 1; nonce = $nonceA; writtenFixtureId = $fixture; serializerCalls = 1 }),
        (Ev 'saveCompleted' @{ saveName = 'IF-R00-' + $run; attempts = 1 }))
}
function SaveRun($events, $check) {
    Test-SE2SessionMarkerSaveRun -Events $events -RunId $run -FixtureId $fixture -Nonce $nonceA -Check $check
}

# ---- Run A ----
$good = SaveRun (SaveEvents) (CleanCheck)
Assert-True $good.ok ('Good save run rejected: ' + ($good.failures -join ', '))
Assert-True ($good.written.nonce -ceq $nonceA -and $good.written.seq -eq 1 -and $good.written.fixtureId -ceq $fixture) 'Written record not captured.'
$events = SaveEvents
Assert-True (-not (SaveRun @($events | Where-Object { $_.phase -ne 'saveCompleted' }) (CleanCheck)).ok) 'Save run without saveCompleted accepted.'
Assert-True (-not (SaveRun @($events | Where-Object { -not ($_.phase -eq 'indexerActive' -and $_.isServer) }) (CleanCheck)).ok) 'Client-only indexer activity accepted.'
$reordered = @($events[0], $events[1], $events[2], $events[3], $events[6], $events[4], $events[5], $events[7])
Assert-True (-not (SaveRun $reordered (CleanCheck)).ok) 'Serializer before componentInit accepted.'
$loaded = SaveEvents; $loaded[4] = Ev 'componentInit' @{ loadedFromSave = $true }
Assert-True (-not (SaveRun $loaded (CleanCheck)).ok) 'Save run that loaded a record accepted.'
$wrongNonce = SaveEvents; $wrongNonce[6] = Ev 'serializerCalled' @{ seq = 1; nonce = [Guid]::NewGuid().ToString('N'); writtenFixtureId = $fixture }
Assert-True (-not (SaveRun $wrongNonce (CleanCheck)).ok) 'Foreign nonce accepted.'
$wrongSeq = SaveEvents; $wrongSeq[6] = Ev 'serializerCalled' @{ seq = 2; nonce = $nonceA; writtenFixtureId = $fixture }
Assert-True (-not (SaveRun $wrongSeq (CleanCheck)).ok) 'Sequence other than 1 accepted.'
$extraWrite = @(SaveEvents) + @(Ev 'serializerCalled' @{ seq = 1; nonce = [Guid]::NewGuid().ToString('N'); writtenFixtureId = $fixture })
Assert-True (-not (SaveRun $extraWrite (CleanCheck)).ok) 'Inconsistent later write accepted.'
$sameWrite = @(SaveEvents) + @(Ev 'serializerCalled' @{ seq = 1; nonce = $nonceA; writtenFixtureId = $fixture; serializerCalls = 2 })
Assert-True (SaveRun $sameWrite (CleanCheck)).ok 'A repeated identical write (exit save) was rejected.'
foreach ($bad in @('componentInitRejected', 'serializerFailed', 'saveFailed', 'sessionConfigureFailed')) {
    Assert-True (-not (SaveRun (@(SaveEvents) + @(Ev $bad)) (CleanCheck)).ok) "$bad accepted."
}
$foreignRun = @(SaveEvents); $foreignRun[0] = ($foreignRun[0] | ConvertTo-Json | ConvertFrom-Json); $foreignRun[0].runId = [Guid]::NewGuid().ToString('N')
Assert-True (-not (SaveRun $foreignRun (CleanCheck)).ok) 'Event from another run accepted.'
foreach ($field in @('exitCode', 'cleanEngineShutdown', 'loggedWarningsOrErrors', 'worldLoads', 'closeWindowCount',
        'stoppedProcessCount', 'protectedProcessCount', 'saveContainerOnDisk', 'saveFinishedLogLines')) {
    $check = CleanCheck
    $check[$field] = $(switch ($field) {
        'exitCode' { -1 } 'cleanEngineShutdown' { $false } 'loggedWarningsOrErrors' { 1 } 'worldLoads' { 0 }
        'closeWindowCount' { 0 } 'stoppedProcessCount' { 1 } 'protectedProcessCount' { 1 }
        'saveContainerOnDisk' { $false } 'saveFinishedLogLines' { 0 } })
    $result = SaveRun (SaveEvents) $check
    Assert-True (-not $result.ok -and ($result.failures -contains $field)) "Save run accepted bad $field."
}
Assert-True (-not (SaveRun @() (CleanCheck)).ok) 'Empty observations accepted.'
Write-Host 'PASS: run A requires the ordered fresh-init, server-only, seq-1 nonce write and an accepted disposable save.'

# ---- Run B ----
$written = $good.written
function LoadEvents([hashtable]$init) {
    $detail = @{ loadedFromSave = $true; restoredFixtureId = $fixture; restoredNonce = $nonceA; restoredSeq = 1
        restoredMatchesConfigFixture = $true; nextSeq = 2 }
    foreach ($key in $init.Keys) { $detail[$key] = $init[$key] }
    @((Ev 'pluginLoaded'), (Ev 'indexerActive' @{ isServer = $false }), (Ev 'indexerActive' @{ isServer = $true }),
        (Ev 'sessionConfigured'), (Ev 'componentInit' $detail))
}
function LoadRun($events, $check = (CleanCheck)) { Test-SE2SessionMarkerLoadRun -Events $events -RunId $run -Written $written -Check $check }
$loadOk = LoadRun (LoadEvents @{})
Assert-True $loadOk.ok ('Good load run rejected: ' + ($loadOk.failures -join ', '))
Assert-True (LoadRun (@(LoadEvents @{}) + @(Ev 'serializerCalled' @{ seq = 2; nonce = $nonceA; writtenFixtureId = $fixture }))).ok 'Exit-time serializer in B rejected.'
foreach ($case in @(@{ loadedFromSave = $false }, @{ restoredNonce = [Guid]::NewGuid().ToString('N') }, @{ restoredSeq = 2 },
        @{ restoredFixtureId = [Guid]::NewGuid().ToString('N') }, @{ restoredMatchesConfigFixture = $false })) {
    Assert-True (-not (LoadRun (LoadEvents $case)).ok) ('Load run accepted mismatch: ' + (@($case.Keys) -join ','))
}
Assert-True (-not (LoadRun (@(LoadEvents @{}) + @(Ev 'saveRequested'))).ok) 'Load run that saved accepted.'
Assert-True (-not (LoadRun (@(LoadEvents @{}) + @(Ev 'componentInitFailed'))).ok) 'Failed phase in B accepted.'
Assert-True (-not (Test-SE2SessionMarkerLoadRun -Events (LoadEvents @{}) -RunId $run -Written $null -Check (CleanCheck)).ok) 'Load run without A record accepted.'
$warned = CleanCheck; $warned.loggedWarningsOrErrors = 2
Assert-True (-not (LoadRun (LoadEvents @{}) $warned).ok) 'Load run with warnings accepted.'
Write-Host 'PASS: run B requires a restored record equal to what run A wrote, with no save of its own.'

# ---- Probe configuration ----
$probe = New-SE2SessionMarkerProbe -RunId $run -FixtureId ([Guid]::ParseExact($fixture, 'N')) -Nonce ([Guid]::ParseExact($nonceA, 'N')) -SaveName ('IF-R00-' + $run)
$json = $probe | ConvertTo-Json | ConvertFrom-Json
Assert-True ($json.RunId -ceq [Guid]::ParseExact($run, 'N').ToString('D') -and $json.SaveName -ceq ('IF-R00-' + $run) -and $json.SaveSequence -eq 1) 'Save probe shape.'
$loadProbe = New-SE2SessionMarkerProbe -RunId $run -FixtureId ([Guid]::ParseExact($fixture, 'N')) -Nonce ([Guid]::NewGuid())
Assert-True (-not $loadProbe.Contains('SaveName') -and $loadProbe.FixtureId -ceq [Guid]::ParseExact($fixture, 'N').ToString('D')) 'Load probe must reuse the fixture and never name a save.'
$caught = $false
try { $null = New-SE2SessionMarkerProbe -RunId $run -FixtureId ([Guid]::NewGuid()) -Nonce ([Guid]::NewGuid()) -SaveName ('IF-R00-' + ([Guid]::NewGuid().ToString('N'))) } catch { $caught = $true }
Assert-True $caught 'A save name for another run was accepted.'
Write-Host 'PASS: probes bind the save name to this run and B reuses only the fixture.'

# ---- Launcher wiring (source checks) ----
$launcher = Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw
Assert-True ($launcher.Contains("'SessionMarker'") -and $launcher.Contains('Copy-SE2SessionMarkerSmokeBuild -ManifestPath $MarkerBuildInfo -ExpectedSource $MarkerSource')) 'SessionMarker manifest validation not wired.'
Assert-True ($launcher.Contains("'-plugins:' + (Join-Path `$deploy 'IndustrialFrontier.SE2.SessionMarker.dll')")) 'SessionMarker must be passed alone with -plugins:.'
Assert-True ($launcher.Contains('Test-SE2SessionMarkerSaveRun') -and $launcher.Contains('Test-SE2SessionMarkerLoadRun')) 'Acceptance helpers not wired.'
Assert-True ($launcher.Contains("'-start:' + `$saveName") -and $launcher.Contains("-CloseAfterObservation '`"phase`":`"save(Completed|Failed)`"'")) 'Run B start or run A close gate not wired.'
Assert-True ($launcher.Contains('session-marker-smoke-summary.json') -and $launcher.Contains("status = 'failed'") -and $launcher.Contains("status = 'passed'")) 'Summary status not written.'
Assert-True ($launcher.Contains('Run B was NOT launched.')) 'Run B must depend on run A acceptance.'
$definition = $launcher.IndexOf('function Invoke-SE2OwnedLaunch')
Assert-True ($definition -ge 0 -and $definition -lt $launcher.IndexOf('Invoke-SE2OwnedLaunch -LaunchArguments')) 'Shared launch must be defined before use.'
$launchCalls = ([regex]::Matches($launcher, 'Invoke-SE2OwnedLaunch -LaunchArguments')).Count
Assert-True ($launchCalls -eq 4) 'Expected one shared launch call for existing modes, two for SessionMarker and one for Ledger.'
Assert-True ($launcher -match "Set-SE2PlaytestEnvironment -StartInfo \`$start" -and $launcher.Contains("if (`$markerMode) { 'Plain' }")) 'Marker modes must use the plain child environment.'
Write-Host 'PASS: SessionMarker smoke is wired through the shared owned-process launch.'
