# R01 N2a: the verdict of the hidden EconomyTick lifecycle case (Test-SE2Lifecycle.ps1 -Mode Ledger -LedgerCase EconomyTick).
# Pure: it judges the Dev driver's economySample / captureCalled / ledgerInit events of the fresh launch and the reload
# launch, and touches no game, file or process. PowerShell 5.1 and 7 compatible. Needs Get-SE2EventValue
# (SE2.MarkerSmoke.ps1).
#
# The product tick runs on its own 2 s timer, the probe samples on another, so a sample may come up to one timer period
# (plus the queue latency) after a tick fell due and before the driver published it. $script:SE2EconomyLagMs is that
# allowance; nothing else is tolerated.
$script:SE2EconomyLagMs = 5000

function Get-SE2EconomyNumber($Event, [string]$Name) {
    $value = Get-SE2EventValue $Event $Name
    if ($null -eq $value) { return $null }
    return [long]$value
}

function Select-SE2EconomyPhase([object[]]$Events, [string]$Phase) {
    @(@($Events) | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq $Phase })
}

# The ledger the launch saved: the last capture after its saveRequested, if the save completed.
function Get-SE2EconomySaved([object[]]$Events) {
    $events = @($Events)
    $phases = @($events | ForEach-Object { [string](Get-SE2EventValue $_ 'phase') })
    $requested = [Array]::IndexOf($phases, 'saveRequested')
    if ($requested -lt 0 -or $phases -cnotcontains 'saveCompleted') { return $null }
    $captures = @(for ($i = $requested + 1; $i -lt $events.Count; $i++) { if ($phases[$i] -ceq 'captureCalled') { $events[$i] } })
    if ($captures.Count -eq 0) { return $null }
    $last = $captures[-1]
    return [pscustomobject]@{ revision = (Get-SE2EconomyNumber $last 'revision'); tick = (Get-SE2EconomyNumber $last 'tick') }
}

# Judges one launch's samples. $Floor is the lowest Tick the ledger may hold (the loaded Tick), so a clock that is behind
# the ledger expects that Tick, never less. Returns failures (strings) and facts.
function Test-SE2EconomySamples([object[]]$Samples, [string]$Label, [long]$Floor, [switch]$Reload) {
    $failures = New-Object 'Collections.Generic.List[string]'
    $samples = @($Samples)
    $facts = [ordered]@{ samples = $samples.Count; publishes = 0; ticksAdvanced = 0; firstTick = $null; lastTick = $null
        firstFrameTimeMs = $null; lastFrameTimeMs = $null; periodMs = $null; firstPublish = $null }
    if ($samples.Count -lt 3) { $failures.Add("${Label}:tooFewSamples"); return @{ failures = @($failures); facts = $facts } }
    $previous = $null
    $steadyFrom = $null
    foreach ($sample in $samples) {
        $index = Get-SE2EventValue $sample 'sample'
        $ft = Get-SE2EconomyNumber $sample 'frameTimeMs'
        $tick = Get-SE2EconomyNumber $sample 'tick'
        $revision = Get-SE2EconomyNumber $sample 'revision'
        $period = Get-SE2EconomyNumber $sample 'periodMs'
        if ((Get-SE2EventValue $sample 'mode') -cne 'Active' -or (Get-SE2EventValue $sample 'exchange') -ne $true) { $failures.Add("${Label}:notActiveExchange@$index"); continue }
        if ((Get-SE2EventValue $sample 'exchangePaused') -eq $true) { $failures.Add("${Label}:exchangePaused@$index") }
        if ((Get-SE2EventValue $sample 'commandsPaused') -eq $true) { $failures.Add("${Label}:commandsPaused@$index") }
        if ((Get-SE2EventValue $sample 'driverRunning') -ne $true) { $failures.Add("${Label}:noDriver@$index") }
        $outcome = [string](Get-SE2EventValue $sample 'lastOutcome')
        $refusal = [string](Get-SE2EventValue $sample 'lastRefusal')
        if ($outcome -ceq 'Failed') { $failures.Add("${Label}:tickFailed@$index") }
        if ($outcome -ceq 'Refused') { $failures.Add("${Label}:tickRefused:${refusal}:$(Get-SE2EventValue $sample 'lastLedgerRefusal')@$index") }
        if ($null -eq $ft -or $null -eq $tick -or $null -eq $revision -or $null -eq $period -or $period -le 0) {
            $failures.Add("${Label}:unreadableSample@$index"); continue
        }
        $facts.periodMs = $period
        if ($null -eq $facts.firstTick) { $facts.firstTick = $tick; $facts.firstFrameTimeMs = $ft }
        $facts.lastTick = $tick
        $facts.lastFrameTimeMs = $ft
        $target = [Math]::Floor($ft / $period)
        $expected = [Math]::Max([double]$Floor, $target)
        # Nothing is ever applied beyond the clock (or, with the clock behind, beyond the loaded Tick): no double apply.
        if ($tick -gt $expected) { $failures.Add("${Label}:tickAheadOfClock@$index") }
        if ($tick -lt $Floor) { $failures.Add("${Label}:tickBelowLoaded@$index") }
        # Behind the clock only within the lag after a tick fell due, or before the driver's first callback.
        $sinceDue = $ft - $target * $period
        # Before the driver's first attempt (no result yet: its timer and the probe's start together) nothing is due yet.
        $warmup = $outcome -ceq ''
        if ($tick -lt $expected -and -not $warmup -and -not ($tick -eq $expected - 1 -and $sinceDue -lt $script:SE2EconomyLagMs)) {
            $failures.Add("${Label}:tickBehindClock@$index")
        }
        if ($null -eq $steadyFrom -and $tick -eq $expected) { $steadyFrom = $sample }
        if ($null -ne $previous) {
            $dTick = $tick - (Get-SE2EconomyNumber $previous 'tick')
            $dRevision = $revision - (Get-SE2EconomyNumber $previous 'revision')
            if ($ft -lt (Get-SE2EconomyNumber $previous 'frameTimeMs')) { $failures.Add("${Label}:frameTimeWentBack@$index") }
            if ($dTick -lt 0 -or $dRevision -lt 0) { $failures.Add("${Label}:wentBack@$index") }
            if ($dRevision -gt 0 -and $dTick -le 0) { $failures.Add("${Label}:revisionWithoutTick@$index") }
            if ($dTick -gt 0 -and $dRevision -le 0) { $failures.Add("${Label}:tickWithoutRevision@$index") }
            # One publish per due period: two samples 2 s apart never straddle two publishes.
            if ($dRevision -gt 1) { $failures.Add("${Label}:severalPublishesBetweenSamples@$index") }
            if ($dRevision -gt 0) {
                $facts.publishes += $dRevision
                $facts.ticksAdvanced += $dTick
                $applied = Get-SE2EconomyNumber $sample 'lastTicksApplied'
                $skipped = Get-SE2EconomyNumber $sample 'lastTicksSkipped'
                $cap = Get-SE2EconomyNumber $sample 'maxCatchUpTicks'
                if ($null -eq $facts.firstPublish) {
                    $facts.firstPublish = [ordered]@{ sample = $index; applied = $applied; skipped = $skipped; tickBefore = (Get-SE2EconomyNumber $previous 'tick'); tickAfter = $tick }
                }
                # ADR-010 section 7: at most MaxCatchUpTicks consumed per publish; the rest skipped in the same revision.
                if ($outcome -ceq 'Advanced' -and $null -ne $applied -and $null -ne $cap -and $applied -gt $cap) { $failures.Add("${Label}:catchUpOverCap@$index") }
                if ($outcome -ceq 'Advanced' -and $null -ne $applied -and $null -ne $skipped -and $applied + $skipped -ne $dTick) { $failures.Add("${Label}:publishMismatch@$index") }
                # A reload continues from the saved time: every publish is exactly one period.
                if ($Reload -and $dTick -ne 1) { $failures.Add("${Label}:reloadJump@$index") }
            }
        }
        $previous = $sample
    }
    # About one tick per period of FrameTime, measured from the first sample that had caught up to the clock.
    if ($null -eq $steadyFrom) { $failures.Add("${Label}:neverCaughtUp") }
    elseif ($null -ne $facts.periodMs) {
        $fromFt = Get-SE2EconomyNumber $steadyFrom 'frameTimeMs'
        $fromTick = Get-SE2EconomyNumber $steadyFrom 'tick'
        $elapsedPeriods = [Math]::Floor($facts.lastFrameTimeMs / $facts.periodMs) - [Math]::Floor($fromFt / $facts.periodMs)
        $counted = $facts.lastTick - $fromTick
        $facts['steadyPeriods'] = $elapsedPeriods
        $facts['steadyTicks'] = $counted
        if ([Math]::Abs($counted - $elapsedPeriods) -gt 1) { $failures.Add("${Label}:rate") }
    }
    return @{ failures = @($failures); facts = $facts }
}

# The whole case: the fresh launch (planted Tick 0, Exchange, then saved) and the reload of that save.
#   - Fresh: ticks follow FrameTime at about one per period after one capped catch-up, one revision per publish, and
#     at least two steady ticks in the window; the save completed.
#   - Reload: the loaded ledger is exactly the saved one (same revision and Tick), FrameTime resumes at or above the last
#     fresh sample, the first sample holds max(saved Tick, floor(FrameTime / period)), and nothing is applied twice.
function Get-SE2EconomyTickVerdict {
    param([object[]]$Fresh, [object[]]$Reload)
    $failures = New-Object 'Collections.Generic.List[string]'
    $facts = [ordered]@{}
    $freshSamples = Select-SE2EconomyPhase $Fresh 'economySample'
    if (@(Select-SE2EconomyPhase $Fresh 'planted' | Where-Object { (Get-SE2EventValue $_ 'plant') -ceq 'Exchange' }).Count -ne 1) { $failures.Add('fresh:noExchangePlant') }
    if (@(Select-SE2EconomyPhase $Fresh 'economyDone').Count -ne 1) { $failures.Add('fresh:noEconomyDone') }
    $freshResult = Test-SE2EconomySamples $freshSamples 'fresh' 0
    foreach ($f in $freshResult.failures) { $failures.Add($f) }
    $facts['fresh'] = $freshResult.facts
    if ($freshResult.facts.publishes -lt 3) { $failures.Add('fresh:tooFewTicks') }
    $saved = Get-SE2EconomySaved $Fresh
    $facts['saved'] = $saved
    if ($null -eq $saved -or $null -eq $saved.tick) {
        $failures.Add('fresh:noSave')
        return [pscustomobject]@{ ok = $false; failures = @($failures); facts = $facts }
    }
    if ($null -ne $freshResult.facts.lastTick -and $saved.tick -lt $freshResult.facts.lastTick) { $failures.Add('fresh:savedTickBehindSamples') }

    $init = @(Select-SE2EconomyPhase $Reload 'ledgerInit')
    if ($init.Count -ne 1) { $failures.Add('reload:ledgerInit') }
    elseif ((Get-SE2EconomyNumber $init[0] 'revision') -ne $saved.revision -or (Get-SE2EconomyNumber $init[0] 'tick') -ne $saved.tick) {
        $failures.Add('reload:loadedLedgerDiffers')
    }
    if (@(Select-SE2EconomyPhase $Reload 'economyDone').Count -ne 1) { $failures.Add('reload:noEconomyDone') }
    if (@(Select-SE2EconomyPhase $Reload 'saveRequested').Count -ne 0) { $failures.Add('reload:saved') }
    $reloadSamples = Select-SE2EconomyPhase $Reload 'economySample'
    $reloadResult = Test-SE2EconomySamples $reloadSamples 'reload' $saved.tick -Reload
    foreach ($f in $reloadResult.failures) { $failures.Add($f) }
    $facts['reload'] = $reloadResult.facts
    if ($null -ne $reloadResult.facts.firstFrameTimeMs -and $null -ne $freshResult.facts.lastFrameTimeMs -and
        $reloadResult.facts.firstFrameTimeMs -lt $freshResult.facts.lastFrameTimeMs) { $failures.Add('reload:frameTimeRestarted') }
    if ($reloadResult.facts.publishes -lt 1) { $failures.Add('reload:noTick') }
    return [pscustomobject]@{ ok = ($failures.Count -eq 0); failures = @($failures); facts = $facts }
}
