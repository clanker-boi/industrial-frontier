# Synthetic only: DEV-002 / ADR-008 physical fixture acceptance (exact reconciliation, forced-stop gate,
# probe shape) and launcher wiring. No game lookup, no DLL load, no native process. PowerShell 5.1 and 7.
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.Common.ps1')
. (Join-Path $repo 'scripts/SE2.SaveGuard.ps1')
. (Join-Path $repo 'scripts/SE2.PreparedBuild.ps1')
. (Join-Path $repo 'scripts/SE2.MarkerSmoke.ps1')
. (Join-Path $repo 'scripts/SE2.LedgerSmoke.ps1')
. (Join-Path $repo 'scripts/SE2.LedgerFixture.ps1')
function Assert-True([bool]$condition, [string]$message) { if (-not $condition) { throw $message } }

$run = [Guid]::NewGuid().ToString('N')
$key = 'grid[1052@8309,-10000,-276972]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0'
$item = '248b2687-a9c6-4806-8c55-d0fe4ba65784'
$other = '11111111-2222-4333-8444-555555555555'
function Ev([string]$phase, [hashtable]$detail = @{}, $errorType = $null) {
    $data = [ordered]@{ phase = $phase; errorType = $errorType; runId = $run }
    foreach ($k in $detail.Keys) { $data[$k] = $detail[$k] }
    return ($data | ConvertTo-Json -Compress -Depth 6 | ConvertFrom-Json)
}
function Observed([string]$stage, [decimal]$units, [long]$revision, [decimal]$credits, [int]$receipts, [string]$thread = 'Scene DCS') {
    $stacks = @([ordered]@{ definitionId = $other; amount = 3; metadata = $false })
    if ($units -gt 0) { $stacks += [ordered]@{ definitionId = $item; amount = $units; metadata = $false } }
    Ev 'fixtureObserved' @{ stage = $stage; fixtureKey = $key; targetUnits = $units; stacks = $stacks; massCurrent = 30 + 88 * $units
        massMax = 1050; stackable = $true; divisible = $false; unitMass = 88; fitsFilter = $true; revision = $revision; mode = 'Active'
        credits = $credits; receipts = $(if ($receipts -gt 0) { @(1..$receipts | ForEach-Object { @{ revision = $_ } }) } else { $null })
        threadName = $thread; onServerSceneThread = $true }
}
function Op([int]$i, [string]$phase, [string]$direction, [long]$units, [long]$expected, [long]$revBefore, [decimal]$credits, [int]$receipts,
    $before = $null, $after = $null, $errorType = $null, $refusal = $null, [long]$revision = -1, [string]$thread = 'Scene DCS') {
    $applied = $phase -ceq 'fixtureApplied'
    if ($revision -lt 0) { $revision = $(if ($applied) { $revBefore + 1 } else { $revBefore }) }
    $d = @{ index = $i; operationId = ([Guid]::NewGuid().ToString('N')); direction = $direction; units = $units; unitPrice = 12.5
        expectedBefore = $expected; staleRevision = $false; fixtureRefusal = $refusal; error = $errorType; replayed = ($phase -ceq 'fixtureReplayed')
        nativeInvoked = $applied; beforeUnits = $before; afterUnits = $after
        massBefore = $(if ($applied) { 30 + 88 * $before } else { $null }); massAfter = $(if ($applied) { 30 + 88 * $after } else { $null })
        receiptRevision = $(if ($applied) { $revBefore + 1 } elseif ($phase -ceq 'fixtureReplayed') { 1 } else { $null })
        receiptOutcome = $(if ($applied -or $phase -ceq 'fixtureReplayed') { 'Applied' } else { $null })
        receiptBefore = $before; receiptAfter = $after; receiptTotal = $(if ($applied) { $units * 12.5 } else { $null })
        verificationFailures = @(); revisionBefore = $revBefore; revision = $revision; mode = 'Active'; credits = $credits
        receipts = $receipts; threadName = $thread }
    Ev $phase $d $errorType
}
function Done([int]$ops, [int]$applied, [int]$replayed, [int]$refused, [long]$revision, [bool]$grant = $true) {
    Ev 'fixtureDone' @{ operations = $ops; applied = $applied; replayed = $replayed; refused = $refused; uncertain = 0; revision = $revision; grant = $grant }
}
$A = @{ Phase = 'fixtureApplied'; Error = $null; Refusal = $null }
$R = @{ Phase = 'fixtureReplayed'; Error = $null; Refusal = $null }

# ---- Mutation launch: deposit 5, replay, conflict, stale inventory, withdraw 2 ----
function Mutate {
    @((Ev 'fixtureGrant' @{ granted = $true }),
        (Observed 'before' 1 0 1000 0),
        (Op 0 'fixtureApplied' 'Deposit' 5 1 0 937.5 1 1 6),
        (Op 1 'fixtureReplayed' 'Deposit' 5 1 1 937.5 1),
        (Op 2 'fixtureRefused' 'Deposit' 4 1 1 937.5 1 -errorType 'OperationConflict'),
        (Op 3 'fixtureRefused' 'Withdraw' 1 1 1 937.5 1 -errorType 'FixtureRejected' -refusal 'StaleInventory'),
        (Op 4 'fixtureApplied' 'Withdraw' 2 6 1 962.5 2 6 4),
        (Observed 'after' 4 2 962.5 2),
        (Done 5 2 1 2 2))
}
$mutateExpect = @{ Grant = $true; Before = @{ Units = 1; Revision = 0; Credits = [decimal]1000; Receipts = 0 }; Ops = @($A, $R,
    @{ Phase = 'fixtureRefused'; Error = 'OperationConflict'; Refusal = $null },
    @{ Phase = 'fixtureRefused'; Error = 'FixtureRejected'; Refusal = 'StaleInventory' }, $A) }
$good = Test-SE2FixtureLaunch -Events (Mutate) -Expect $mutateExpect
Assert-True $good.ok ('Exact fixture reconciliation rejected: ' + ($good.failures -join ', '))
Assert-True ($good.facts.beforeUnits -eq 1 -and $good.facts.afterUnits -eq 4 -and $good.facts.afterCredits -eq 962.5 -and
    $good.facts.afterRevision -eq 2 -and $good.facts.massAfter - $good.facts.massBefore -eq 264) 'Fixture facts wrong.'
Write-Host 'PASS: an exact deposit/withdraw sequence with replay and refusals reconciles goods, mass, credits, revision and receipts.'

function Replace([object[]]$events, [int]$at, $with) { $copy = @($events); $copy[$at] = $with; return $copy }
$bad = [ordered]@{
    duplicateGoods = Replace (Mutate) 2 (Op 0 'fixtureApplied' 'Deposit' 5 1 0 937.5 1 1 11)
    lostGoods = Replace (Mutate) 7 (Observed 'after' 3 2 962.5 2)
    doubleCharge = Replace (Mutate) 2 (Op 0 'fixtureApplied' 'Deposit' 5 1 0 875 1 1 6)
    replayMoved = Replace (Mutate) 3 (Op 1 'fixtureReplayed' 'Deposit' 5 1 1 937.5 1 -revision 2)
    refusalMoved = Replace (Mutate) 4 (Op 2 'fixtureRefused' 'Deposit' 4 1 1 900 1 -errorType 'OperationConflict')
    wrongRefusal = Replace (Mutate) 5 (Op 3 'fixtureRefused' 'Withdraw' 1 1 1 937.5 1 -errorType 'FixtureRejected' -refusal 'InsufficientUnits')
    otherStackChanged = Replace (Mutate) 7 ((Observed 'after' 4 2 962.5 2) | ForEach-Object { $_.stacks[0].amount = 2; $_ })
    otherThread = Replace (Mutate) 6 (Op 4 'fixtureApplied' 'Withdraw' 2 6 1 962.5 2 6 4 -thread 'Worker')
    noDone = @(Mutate)[0..7]
    staleBefore = Replace (Mutate) 1 (Observed 'before' 2 0 1000 0)
}
foreach ($name in $bad.Keys) {
    Assert-True (-not (Test-SE2FixtureLaunch -Events $bad[$name] -Expect $mutateExpect).ok) "Fixture case $name accepted."
}
# ADR-008 capture-thread gate: every capture of a fixture launch must be on the server scene thread.
function Capture([bool]$onScene = $true, $id = 7) { Ev 'captureCalled' @{ revision = 2; managedThreadId = $id; threadName = 'Scene DCS'; onServerSceneThread = $onScene } }
$withCapture = @(Mutate) + @(Capture)
$captured = Test-SE2FixtureLaunch -Events $withCapture -Expect $mutateExpect
Assert-True $captured.ok ('A scene-thread capture rejected: ' + ($captured.failures -join ', '))
Assert-True (@($captured.facts.captureThreads).Count -eq 1 -and $captured.facts.captureThreads[0].onServerSceneThread -eq $true -and
    $captured.facts.captureThreads[0].managedThreadId -eq 7) 'Capture thread facts not recorded.'
Assert-True ('captureNotOnServerSceneThread' -in (Test-SE2FixtureLaunch -Events (@(Mutate) + @(Capture $false)) -Expect $mutateExpect).failures) 'An off-scene capture accepted.'
$unknown = Ev 'captureCalled' @{ revision = 2; threadName = 'Scene DCS' }
$unknownResult = Test-SE2FixtureLaunch -Events (@(Mutate) + @($unknown)) -Expect $mutateExpect
Assert-True ('captureNotOnServerSceneThread' -in $unknownResult.failures -and 'captureThreadUnrecorded' -in $unknownResult.failures) 'A capture without thread facts accepted.'
Write-Host 'PASS: a fixture launch fails unless every ledger capture ran on the server scene thread.'

$offExpect = $mutateExpect.Clone(); $offExpect.Grant = $false
Assert-True (-not (Test-SE2FixtureLaunch -Events (Mutate) -Expect $offExpect).ok) 'A grant accepted where writes must be off.'
$off = @((Observed 'before' 1 0 1000 0), (Op 0 'fixtureRefused' 'Deposit' 5 1 0 1000 0 -errorType 'FixtureWritesDisabled'),
    (Observed 'after' 1 0 1000 0), (Done 1 0 0 1 0 $false))
$offResult = Test-SE2FixtureLaunch -Events $off -Expect @{ Grant = $false; Before = @{ Units = 1; Revision = 0; Credits = [decimal]1000; Receipts = 0 }
    Ops = @(@{ Phase = 'fixtureRefused'; Error = 'FixtureWritesDisabled'; Refusal = $null }) }
Assert-True $offResult.ok ('Default-off launch rejected: ' + ($offResult.failures -join ', '))
Write-Host 'PASS: duplicated or lost goods, double charges, moving replays/refusals, foreign stacks and other threads all fail.'

# ---- Forced-stop gate and the ledger launch wiring ----
function KillCheck { [ordered]@{ exitCode = -1; cleanEngineShutdown = $false; loggedWarningsOrErrors = 0; worldLoads = 1; closeWindowCount = 0
    stoppedProcessCount = 1; protectedProcessCount = 0; forcedStop = $true; focusOwnedSamples = 0 } }
$killEvents = @((Ev 'pluginLoaded' @{ ledgerEnabled = $true }), (Ev 'fixtureDone' @{ operations = 1 }))
Assert-True (@(Get-SE2FixtureForcedStopFailures -Check (KillCheck) -Events $killEvents -RunId $run).Count -eq 0) 'Deliberate forced stop rejected.'
foreach ($mutation in @(
        @{ forcedStop = $false }, @{ stoppedProcessCount = 0 }, @{ closeWindowCount = 1 }, @{ cleanEngineShutdown = $true },
        @{ exitCode = 0 }, @{ focusOwnedSamples = 1 }, @{ focusOwnedSamples = $null }, @{ loggedWarningsOrErrors = 1 })) {
    $c = KillCheck
    foreach ($k in $mutation.Keys) { $c[$k] = $mutation[$k] }
    Assert-True (@(Get-SE2FixtureForcedStopFailures -Check $c -Events $killEvents -RunId $run).Count -gt 0) ('Forced stop accepted with ' + ($mutation.Keys -join ','))
}
Assert-True ('killedBeforeFixtureDone' -in @(Get-SE2FixtureForcedStopFailures -Check (KillCheck) -Events @($killEvents[0]) -RunId $run)) 'Kill before the script finished accepted.'
$applied = Ev 'fixtureApplied' @{ index = 0 }
$loadCapture = @($killEvents[0], (Capture), $applied, $killEvents[1])
Assert-True (@(Get-SE2FixtureForcedStopFailures -Check (KillCheck) -Events $loadCapture -RunId $run).Count -eq 0) 'The world-load capture before any applied operation rejected.'
Assert-True ('savedBeforeStop' -in @(Get-SE2FixtureForcedStopFailures -Check (KillCheck) -Events @($killEvents[0], $applied, (Capture), $killEvents[1]) -RunId $run)) 'A capture after an applied operation accepted.'
Assert-True ('captureNotOnServerSceneThread' -in @(Get-SE2FixtureForcedStopFailures -Check (KillCheck) -Events @($killEvents[0], (Capture $false), $applied, $killEvents[1]) -RunId $run)) 'An off-scene world-load capture accepted in the forced-stop gate.'
Assert-True ('savedBeforeStop' -in @(Get-SE2FixtureForcedStopFailures -Check (KillCheck) -Events (@($killEvents) + @(Ev 'saveRequested')) -RunId $run)) 'A save before the kill accepted.'
Assert-True ('savedBeforeStop' -in @(Get-SE2FixtureForcedStopFailures -Check (KillCheck) -Events (@((Ev 'saveCompleted')) + @($killEvents)) -RunId $run)) 'A completed save accepted.'
Assert-True ('failedPhase' -in @(Get-SE2FixtureForcedStopFailures -Check (KillCheck) -Events (@($killEvents) + @(Ev 'fixtureFailed')) -RunId $run)) 'A failed phase accepted.'
# A forced stop never satisfies the normal window-close gate.
Assert-True ('closeWindowCount' -in @(Get-SE2LedgerLaunchFailures -Check (KillCheck) -Events $killEvents -RunId $run)) 'Normal gate accepted a kill.'
Write-Host 'PASS: the interruption gate admits only a deliberate post-script kill with no save, focus or warning.'

# ---- Probe shape ----
$opA = New-SE2FixtureOperation -OperationId ([Guid]::NewGuid()) -Direction Deposit -Units 5 -ExpectedBefore 1
$probe = New-SE2LedgerProbe -RunId $run -Initialize -Fixture (New-SE2FixtureScript -Operations @($opA) -AllowWrites)
$json = $probe | ConvertTo-Json -Depth 8 | ConvertFrom-Json
Assert-True ($json.Fixture.Key -ceq $key -and $json.Fixture.ItemDefinitionId -ceq $item -and $json.Fixture.AllowWrites -eq $true -and
    @($json.Fixture.Operations).Count -eq 1 -and $json.Fixture.Operations[0].Direction -ceq 'Deposit' -and
    [decimal]$json.Fixture.Operations[0].UnitPrice -eq 12.5 -and $null -eq $json.Fixture.Operations[0].PSObject.Properties['StaleRevision']) 'Fixture probe shape.'
Assert-True ((New-SE2FixtureScript -Operations @($opA)).AllowWrites -eq $false) 'Writes must be off unless requested.'
foreach ($badProbe in @(
        { New-SE2LedgerProbe -RunId $run -Steps 1 -Fixture (New-SE2FixtureScript -Operations @($opA)) },
        { New-SE2LedgerProbe -RunId $run -Fill -Fixture (New-SE2FixtureScript -Operations @($opA)) },
        { New-SE2LedgerProbe -RunId $run -Perf -Fixture (New-SE2FixtureScript -Operations @($opA)) },
        { New-SE2FixtureScript -Operations @() },
        { New-SE2FixtureScript -Operations @(1..17 | ForEach-Object { $opA }) },
        { New-SE2FixtureScript -Operations @($opA) -Key 'Crate100' },
        { New-SE2FixtureOperation -OperationId ([Guid]::Empty) -Direction Deposit -Units 1 -ExpectedBefore 1 },
        { New-SE2FixtureOperation -OperationId ([Guid]::NewGuid()) -Direction Deposit -Units 0 -ExpectedBefore 1 },
        { New-SE2FixtureOperation -OperationId ([Guid]::NewGuid()) -Direction Deposit -Units 1 -ExpectedBefore 1 -UnitPrice 0.001 })) {
    $caught = $false
    try { $null = & $badProbe } catch { $caught = $true }
    Assert-True $caught ('Bad fixture probe accepted: ' + $badProbe)
}
Write-Host 'PASS: fixture probes are explicit, bounded and default-off.'

# ---- Launcher wiring (source checks) ----
$launcher = Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw
Assert-True ($launcher.Contains(". (Join-Path `$PSScriptRoot 'SE2.LedgerFixture.ps1')")) 'Fixture helpers not loaded.'
Assert-True ($launcher -match "'Performance', 'Mutation', 'PhysicalRoundtrip', 'Untouched', 'NeverInitialized', 'Withheld', 'LateDeclare', 'PlayerFresh', 'EnableFlow', 'V1Load', 'CompatPause', 'V2InV1', 'PlayerLateDeclare', 'PanelVisual', 'PanelInput', 'Spikes', 'AnchoredPort', 'EconomyTick', 'W1b', 'W2', 'W3', 'W4', 'PlayerExchange', 'VisibleSeed', 'FlightSeed', 'Scenario', 'SpawnedPort'\)\]\[string\[\]\]\`$LedgerCase = @\('Roundtrip', 'Transfer', 'FutureVersion', 'Oversize', 'ModAbsent', 'UninstalledLoad'\)") 'Fixture cases must exist and stay out of the default set.'
Assert-True ($launcher.Contains("Mutation did not pass in this invocation.")) 'PhysicalRoundtrip must depend on Mutation.'
Assert-True ($launcher.Contains("@{ KillAfterObservation = '`"phase`":`"(fixtureDone|fixtureFailed|ledgerFailed)`"' }")) 'Interruption must follow the finished script.'
Assert-True ($launcher.Contains("throw '-KillAfterObservation is a Ledger-only interruption and excludes window close.'")) 'Kill option must be Ledger-only.'
Assert-True ($launcher.Contains("'forced stop needs an unsaved fixture launch'")) 'A killed launch must never be a saving launch.'
Assert-True ($launcher.Contains('The forced stop changed the disposable save directory.')) 'The interrupted save directory must be compared.'
Assert-True ($launcher.Contains('$Probe | ConvertTo-Json -Depth 8')) 'Nested fixture probe would be truncated.'
# Mutation's two fresh launches plus phase 6 CompatPause's allowed Deposit launch and R01 W1's Spikes, S8's AnchoredPort,
# W1b's, W2's, W3's and W4's surveys, the PlayerExchange case's W2 seed, and the visible check's VisibleSeed (FlightSeed shares its launch line),
# and the R02 SpawnedPort survey.
Assert-True (([regex]::Matches($launcher, "'-startContent:SurvivalNOFTUE'")).Count -eq 12) 'Every fresh fixture launch must use SurvivalNOFTUE, the only content with the EDGE-003 crate.'
Assert-True ($launcher.Contains("@{ MinWorldSeconds = 60 }") -and $launcher.Contains('TotalSeconds -ge $MinWorldSeconds -and')) 'Fixture launches must outlast SurvivalNOFTUE sector streaming before the window close.'
Assert-True ($launcher.Contains("if (`$protected -contains [int]`$victim.ProcessId) { continue }")) 'The kill must skip protected processes.'
Assert-True (-not $launcher.Contains('Stop-Process -Name')) 'Kill must target owned PIDs only.'
Write-Host 'PASS: Mutation and PhysicalRoundtrip are opt-in cases wired through the owned, hidden launch.'
