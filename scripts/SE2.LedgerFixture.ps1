# DEV-002 / ADR-008 physical fixture helpers for Test-SE2Lifecycle.ps1 -Mode Ledger (cases Mutation and
# PhysicalRoundtrip). Pure and synthetic-testable (tests/scripts/Test-LedgerFixturePolicy.ps1): no game
# lookup, DLL load or native process. Requires SE2.SaveGuard.ps1 and SE2.MarkerSmoke.ps1
# (Get-SE2EventValue). PowerShell 5.1 and 7 compatible.

# The EDGE-003 fixture: Crate100 of a fresh SurvivalNOFTUE world (EmptyWorld has no grids), holding one stack of RocketLauncherAmmo
# (stackable, indivisible, 88 mass per unit; the crate's 1050 capacity takes 10 more units, not 11).
$script:SE2FixtureKey = 'grid[1052@8309,-10000,-276972]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0'
$script:SE2FixtureItem = '248b2687-a9c6-4806-8c55-d0fe4ba65784'
$script:SE2FixturePrice = [decimal]12.50

# One scripted operation for ledger-probe.json. Explicit 'D' strings keep PS5.1 and PS7 JSON identical.
function New-SE2FixtureOperation {
    param([Guid]$OperationId, [ValidateSet('Deposit', 'Withdraw')][string]$Direction, [long]$Units, [long]$ExpectedBefore,
        [decimal]$UnitPrice = $script:SE2FixturePrice, [switch]$StaleRevision)
    Assert-SE2SaveCondition ($OperationId -ne [Guid]::Empty -and $Units -ge 1 -and $Units -le 10000 -and $ExpectedBefore -ge 0 -and
        $UnitPrice -gt 0 -and [decimal]::Round($UnitPrice, 2) -eq $UnitPrice) 'fixture operation'
    $op = [ordered]@{ OperationId = $OperationId.ToString('D'); Direction = $Direction; Units = $Units; UnitPrice = $UnitPrice
        ExpectedBefore = $ExpectedBefore }
    if ($StaleRevision) { $op['StaleRevision'] = $true }
    return $op
}

# The Fixture member of ledger-probe.json: the one exact key, the item, the explicit write opt-in, 1..16 operations.
function New-SE2FixtureScript {
    param([object[]]$Operations, [switch]$AllowWrites, [string]$Key = $script:SE2FixtureKey, [string]$Item = $script:SE2FixtureItem)
    Assert-SE2SaveCondition (@($Operations).Count -ge 1 -and @($Operations).Count -le 16) 'fixture operation count'
    Assert-SE2SaveCondition ($Key -cmatch '^grid\[[1-9][0-9]*@-?[0-9]+,-?[0-9]+,-?[0-9]+\]/-?[0-9]+,-?[0-9]+,-?[0-9]+/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/[0-9]$') 'fixture key'
    Assert-SE2SaveCondition ($Item -cmatch '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$') 'fixture item'
    return [ordered]@{ Key = $Key; ItemDefinitionId = $Item; AllowWrites = [bool]$AllowWrites; Operations = @($Operations) }
}

# ADR-008 capture-thread gate: every ledger capture of a fixture launch must report that it ran on the
# server scene thread (the engine's Scene.IsCurrentThreadDCS(), recorded inside Serialize). Anything else,
# including a missing answer, fails the launch. Facts keep each capture's managed thread for the record.
function Get-SE2FixtureCaptureThreads {
    param([object[]]$Events)
    $failures = New-Object 'Collections.Generic.List[string]'
    $fixtureIds = @(@($Events) | Where-Object { [string](Get-SE2EventValue $_ 'phase') -cin 'fixtureObserved', 'fixtureApplied', 'fixtureReplayed', 'fixtureRefused', 'fixtureUncertain' } |
        ForEach-Object { Get-SE2EventValue $_ 'managedThreadId' } | Where-Object { $null -ne $_ } | Select-Object -Unique)
    $captures = @(@($Events) | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'captureCalled' } | ForEach-Object {
        $id = Get-SE2EventValue $_ 'managedThreadId'
        [ordered]@{ revision = Get-SE2EventValue $_ 'revision'; managedThreadId = $id; threadName = Get-SE2EventValue $_ 'threadName'
            onServerSceneThread = Get-SE2EventValue $_ 'onServerSceneThread'
            sameThreadAsFixture = $(if ($null -eq $id -or $fixtureIds.Count -eq 0) { $null } else { @($fixtureIds) -contains $id }) }
    })
    if (@($captures | Where-Object { $_.onServerSceneThread -ne $true }).Count) { $failures.Add('captureNotOnServerSceneThread') }
    if (@($captures | Where-Object { $null -eq $_.managedThreadId }).Count) { $failures.Add('captureThreadUnrecorded') }
    return [pscustomobject]@{ failures = @($failures); captures = @($captures); fixtureThreadIds = @($fixtureIds) }
}

# Per-launch gate for the deliberate interruption: the launcher killed the owned process after the
# script finished (no window close, no clean engine shutdown), and nothing else went wrong.
function Get-SE2FixtureForcedStopFailures {
    param($Check, [object[]]$Events, [string]$RunId)
    $failures = New-Object 'Collections.Generic.List[string]'
    if (-not $Check.forcedStop) { $failures.Add('forcedStop') }
    if ($Check.stoppedProcessCount -lt 1) { $failures.Add('stoppedProcessCount') }
    if ($Check.closeWindowCount -ne 0) { $failures.Add('closeWindowCount') }
    if ($Check.cleanEngineShutdown) { $failures.Add('notInterrupted') }
    if ($Check.exitCode -eq 0) { $failures.Add('exitCode') }
    if ($Check.loggedWarningsOrErrors -ne 0) { $failures.Add('loggedWarningsOrErrors') }
    if ($Check.worldLoads -lt 1) { $failures.Add('worldLoads') }
    if ($Check.protectedProcessCount -ne 0) { $failures.Add('protectedProcessCount') }
    $focusOwned = $(if ($Check -is [Collections.IDictionary]) { $Check['focusOwnedSamples'] } else { Get-SE2EventValue $Check 'focusOwnedSamples' })
    if ($null -eq $focusOwned -or $focusOwned -ne 0) { $failures.Add('focusOwnedSamples') }
    if (@($Events).Count -eq 0) { $failures.Add('noEvents') }
    if (@($Events | Where-Object { (Get-SE2EventValue $_ 'runId') -cne $RunId }).Count) { $failures.Add('foreignRunEvent') }
    if (@($Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -match 'Failed$' }).Count) { $failures.Add('failedPhase') }
    $phases = @($Events | ForEach-Object { [string](Get-SE2EventValue $_ 'phase') })
    if ($phases -notcontains 'fixtureDone') { $failures.Add('killedBeforeFixtureDone') }
    # No save at all, and no ledger capture once an operation applied: the world-load capture (before the
    # first applied operation) holds only the loaded state, while a later capture could reach a save.
    $firstApplied = [Array]::IndexOf([string[]]$phases, 'fixtureApplied')
    $lateCapture = $firstApplied -ge 0 -and @($phases[$firstApplied..($phases.Count - 1)] | Where-Object { $_ -ceq 'captureCalled' }).Count
    if (@($phases | Where-Object { $_ -cin 'saveRequested', 'saveCompleted' }).Count -or $lateCapture) { $failures.Add('savedBeforeStop') }
    foreach ($f in (Get-SE2FixtureCaptureThreads -Events $Events).failures) { $failures.Add($f) }
    return @($failures)
}

# Exact reconciliation of one fixture launch. $Expect:
#   Before   @{ Units; Revision; Credits; Receipts }  the observed state before the first operation
#   Ops      one @{ Phase; Error; Refusal } per operation, in order (Error/Refusal $null when not refused)
#   Grant    whether the write grant must have been issued
# Checks every Applied operation: engine-reported units moved, target before/after = expected/before +/- units,
# mass delta = units * unit mass, revision + 1, credits moved by exactly units * price the right way, a
# receipt naming the same numbers. Replays and refusals leave units, revision, credits and receipts as
# they were and never reach the native effect. The final observation equals the initial one plus the
# applied deltas, every other stack is unchanged, and every observation ran on one server-scene thread.
function Test-SE2FixtureLaunch {
    param([object[]]$Events, [hashtable]$Expect)
    $failures = New-Object 'Collections.Generic.List[string]'
    $Events = @($Events)
    function Phase($e) { [string](Get-SE2EventValue $e 'phase') }
    $observed = @($Events | Where-Object { (Phase $_) -ceq 'fixtureObserved' })
    $ops = @($Events | Where-Object { (Phase $_) -cin 'fixtureApplied', 'fixtureReplayed', 'fixtureRefused', 'fixtureUncertain' })
    $done = @($Events | Where-Object { (Phase $_) -ceq 'fixtureDone' })
    $grants = @($Events | Where-Object { (Phase $_) -ceq 'fixtureGrant' })
    $facts = [ordered]@{ beforeUnits = $null; afterUnits = $null; beforeRevision = $null; afterRevision = $null
        beforeCredits = $null; afterCredits = $null; beforeReceipts = $null; afterReceipts = $null; unitMass = $null
        massBefore = $null; massAfter = $null; otherStacks = $null; threads = @(); operations = @(); captureThreads = @() }
    $captureGate = Get-SE2FixtureCaptureThreads -Events $Events
    $facts.captureThreads = $captureGate.captures
    foreach ($f in $captureGate.failures) { $failures.Add($f) }
    if ($observed.Count -ne 2 -or $done.Count -ne 1) {
        $failures.Add('fixtureEvents')
        return [pscustomobject]@{ ok = $false; failures = @($failures); facts = $facts }
    }
    $before = $observed[0]; $after = $observed[1]
    if ((Get-SE2EventValue $before 'stage') -cne 'before' -or (Get-SE2EventValue $after 'stage') -cne 'after') { $failures.Add('observationOrder') }
    foreach ($o in $observed) {
        if ($null -ne (Get-SE2EventValue $o 'errorType')) { $failures.Add('observationFailed') }
        if ((Get-SE2EventValue $o 'onServerSceneThread') -ne $true) { $failures.Add('notOnServerSceneThread') }
        if ((Get-SE2EventValue $o 'fixtureKey') -cne $script:SE2FixtureKey) { $failures.Add('fixtureKey') }
    }
    if ($Expect.ContainsKey('Grant')) {
        if ($Expect.Grant -and ($grants.Count -ne 1 -or (Get-SE2EventValue $grants[0] 'granted') -ne $true)) { $failures.Add('grant') }
        if (-not $Expect.Grant -and $grants.Count) { $failures.Add('unexpectedGrant') }
        if ((Get-SE2EventValue $done[0] 'grant') -ne [bool]$Expect.Grant) { $failures.Add('grantState') }
    }
    $facts.beforeUnits = [decimal](Get-SE2EventValue $before 'targetUnits')
    $facts.afterUnits = [decimal](Get-SE2EventValue $after 'targetUnits')
    $facts.beforeRevision = [long](Get-SE2EventValue $before 'revision')
    $facts.afterRevision = [long](Get-SE2EventValue $after 'revision')
    $facts.beforeCredits = [decimal](Get-SE2EventValue $before 'credits')
    $facts.afterCredits = [decimal](Get-SE2EventValue $after 'credits')
    $facts.beforeReceipts = @(Get-SE2EventValue $before 'receipts').Count
    $facts.afterReceipts = @(Get-SE2EventValue $after 'receipts').Count
    $facts.unitMass = [decimal](Get-SE2EventValue $before 'unitMass')
    $facts.massBefore = [decimal](Get-SE2EventValue $before 'massCurrent')
    $facts.massAfter = [decimal](Get-SE2EventValue $after 'massCurrent')
    if ($null -eq (Get-SE2EventValue $before 'receipts')) { $facts.beforeReceipts = 0 }
    if ($null -eq (Get-SE2EventValue $after 'receipts')) { $facts.afterReceipts = 0 }
    if ((Get-SE2EventValue $before 'stackable') -ne $true -or (Get-SE2EventValue $before 'divisible') -ne $false -or
        (Get-SE2EventValue $before 'fitsFilter') -ne $true -or $facts.unitMass -le 0) { $failures.Add('targetTraits') }
    if ((Get-SE2EventValue $before 'massMax') -ne (Get-SE2EventValue $after 'massMax')) { $failures.Add('massMax') }
    if ($Expect.Before) {
        if ($facts.beforeUnits -ne $Expect.Before.Units) { $failures.Add('beforeUnits') }
        if ($facts.beforeRevision -ne $Expect.Before.Revision) { $failures.Add('beforeRevision') }
        if ($facts.beforeCredits -ne $Expect.Before.Credits) { $failures.Add('beforeCredits') }
        if ($facts.beforeReceipts -ne $Expect.Before.Receipts) { $failures.Add('beforeReceipts') }
    }
    function Others($o) {
        @(@(Get-SE2EventValue $o 'stacks') | Where-Object { $_ -and (Get-SE2EventValue $_ 'definitionId') -cne $script:SE2FixtureItem } |
            ForEach-Object { '{0}={1}:{2}' -f (Get-SE2EventValue $_ 'definitionId'), ([decimal](Get-SE2EventValue $_ 'amount')), (Get-SE2EventValue $_ 'metadata') } |
            Sort-Object) -join ';'
    }
    $facts.otherStacks = Others $before
    if ((Others $after) -cne $facts.otherStacks) { $failures.Add('otherStacks') }
    $targetStacks = @(@(Get-SE2EventValue $after 'stacks') | Where-Object { $_ -and (Get-SE2EventValue $_ 'definitionId') -ceq $script:SE2FixtureItem })
    if ($targetStacks.Count -ne $(if ($facts.afterUnits -eq 0) { 0 } else { 1 }) -or
        @($targetStacks | Where-Object { (Get-SE2EventValue $_ 'metadata') -ne $false }).Count) { $failures.Add('targetStacks') }

    $expectedOps = @($Expect.Ops)
    if ($ops.Count -ne $expectedOps.Count -or (Get-SE2EventValue $done[0] 'operations') -ne $expectedOps.Count) { $failures.Add('operationCount') }
    $units = $facts.beforeUnits; $revision = $facts.beforeRevision; $credits = $facts.beforeCredits; $receipts = $facts.beforeReceipts
    $mass = $facts.massBefore
    $counts = @{ fixtureApplied = 0; fixtureReplayed = 0; fixtureRefused = 0; fixtureUncertain = 0 }
    for ($i = 0; $i -lt [Math]::Min($ops.Count, $expectedOps.Count); $i++) {
        $op = $ops[$i]; $want = $expectedOps[$i]; $phase = Phase $op
        $counts[$phase]++
        $tag = "op$i"
        if ((Get-SE2EventValue $op 'index') -ne $i) { $failures.Add("${tag}:index") }
        if ($phase -cne $want.Phase) { $failures.Add("${tag}:phase") }
        if ([string](Get-SE2EventValue $op 'errorType') -cne [string]$want.Error) { $failures.Add("${tag}:error") }
        if ([string](Get-SE2EventValue $op 'fixtureRefusal') -cne [string]$want.Refusal) { $failures.Add("${tag}:refusal") }
        if ((Get-SE2EventValue $op 'revisionBefore') -ne $revision) { $failures.Add("${tag}:revisionBefore") }
        $signed = [long](Get-SE2EventValue $op 'units')
        if ((Get-SE2EventValue $op 'direction') -ceq 'Withdraw') { $signed = -$signed }
        $total = [decimal](Get-SE2EventValue $op 'units') * [decimal](Get-SE2EventValue $op 'unitPrice')
        if ($phase -ceq 'fixtureApplied') {
            $b = [decimal](Get-SE2EventValue $op 'beforeUnits'); $a = [decimal](Get-SE2EventValue $op 'afterUnits')
            if ((Get-SE2EventValue $op 'nativeInvoked') -ne $true) { $failures.Add("${tag}:nativeInvoked") }
            if (@(Get-SE2EventValue $op 'verificationFailures').Count -ne 0) { $failures.Add("${tag}:verification") }
            if ($b -ne $units -or $b -ne [decimal](Get-SE2EventValue $op 'expectedBefore')) { $failures.Add("${tag}:beforeUnits") }
            if ($a -ne $b + $signed) { $failures.Add("${tag}:afterUnits") }
            if ([decimal](Get-SE2EventValue $op 'massBefore') -ne $mass -or
                [decimal](Get-SE2EventValue $op 'massAfter') -ne $mass + $signed * $facts.unitMass) { $failures.Add("${tag}:mass") }
            if ((Get-SE2EventValue $op 'revision') -ne $revision + 1 -or (Get-SE2EventValue $op 'receiptRevision') -ne $revision + 1) { $failures.Add("${tag}:revision") }
            $payment = $(if ($signed -gt 0) { -$total } else { $total })
            if ([decimal](Get-SE2EventValue $op 'credits') -ne $credits + $payment) { $failures.Add("${tag}:credits") }
            if ((Get-SE2EventValue $op 'receiptOutcome') -cne 'Applied' -or [decimal](Get-SE2EventValue $op 'receiptBefore') -ne $b -or
                [decimal](Get-SE2EventValue $op 'receiptAfter') -ne $a -or [decimal](Get-SE2EventValue $op 'receiptTotal') -ne $total) { $failures.Add("${tag}:receipt") }
            if ((Get-SE2EventValue $op 'receipts') -ne $receipts + 1) { $failures.Add("${tag}:receipts") }
            if ((Get-SE2EventValue $op 'mode') -cne 'Active') { $failures.Add("${tag}:mode") }
            $units = $a; $revision++; $credits += $payment; $receipts++; $mass += $signed * $facts.unitMass
        } else {
            if ((Get-SE2EventValue $op 'nativeInvoked') -ne $false) { $failures.Add("${tag}:nativeInvoked") }
            if ((Get-SE2EventValue $op 'revision') -ne $revision -or [decimal](Get-SE2EventValue $op 'credits') -ne $credits -or
                (Get-SE2EventValue $op 'receipts') -ne $receipts) { $failures.Add("${tag}:unchanged") }
            if ($phase -ceq 'fixtureReplayed' -and ((Get-SE2EventValue $op 'replayed') -ne $true -or $null -eq (Get-SE2EventValue $op 'receiptRevision'))) {
                $failures.Add("${tag}:replay")
            }
        }
        $facts.operations += [ordered]@{ index = $i; phase = $phase; error = Get-SE2EventValue $op 'errorType'
            refusal = Get-SE2EventValue $op 'fixtureRefusal'; direction = Get-SE2EventValue $op 'direction'; units = Get-SE2EventValue $op 'units'
            beforeUnits = Get-SE2EventValue $op 'beforeUnits'; afterUnits = Get-SE2EventValue $op 'afterUnits'
            massBefore = Get-SE2EventValue $op 'massBefore'; massAfter = Get-SE2EventValue $op 'massAfter'
            revision = Get-SE2EventValue $op 'revision'; credits = Get-SE2EventValue $op 'credits'; receipts = Get-SE2EventValue $op 'receipts' }
    }
    if ($facts.afterUnits -ne $units) { $failures.Add('afterUnits') }
    if ($facts.afterRevision -ne $revision) { $failures.Add('afterRevision') }
    if ($facts.afterCredits -ne $credits) { $failures.Add('afterCredits') }
    if ($facts.afterReceipts -ne $receipts) { $failures.Add('afterReceipts') }
    if ($facts.massAfter -ne $mass) { $failures.Add('afterMass') }
    foreach ($k in @('applied', 'replayed', 'refused', 'uncertain')) {
        if ((Get-SE2EventValue $done[0] $k) -ne $counts['fixture' + $k.Substring(0, 1).ToUpperInvariant() + $k.Substring(1)]) { $failures.Add("done:$k") }
    }
    $threads = @(@($observed) + @($ops) | ForEach-Object { [string](Get-SE2EventValue $_ 'threadName') } | Select-Object -Unique)
    $facts.threads = $threads
    if ($threads.Count -ne 1) { $failures.Add('threads') }
    return [pscustomobject]@{ ok = ($failures.Count -eq 0); failures = @($failures); facts = $facts }
}
