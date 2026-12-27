# Synthetic policy tests for the R01 N2a EconomyTick lifecycle case (Test-SE2Lifecycle.ps1 -Mode Ledger -LedgerCase
# EconomyTick). No game: synthetic driver events judged by scripts/SE2.EconomyTick.ps1, plus source checks of the wiring.
# PowerShell 5.1 and 7 compatible.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.Common.ps1')
. (Join-Path $repo 'scripts/SE2.SaveGuard.ps1')
. (Join-Path $repo 'scripts/SE2.MarkerSmoke.ps1')
. (Join-Path $repo 'scripts/SE2.LedgerSmoke.ps1')
. (Join-Path $repo 'scripts/SE2.EconomyTick.ps1')

function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Assert-Throws([scriptblock]$Body, [string]$Message) {
    $threw = $false
    try { & $Body | Out-Null } catch { $threw = $true }
    Assert-True $threw $Message
}
$period = 60000

function New-Event([string]$Phase, [hashtable]$Detail = @{}) {
    $e = [ordered]@{ phase = $Phase; runId = 'run' }
    foreach ($key in $Detail.Keys) { $e[$key] = $Detail[$key] }
    return [pscustomobject]$e
}

# Simulates the product driver: it publishes a due tick 1 s after it fell due (its own 2 s timer), capped at 10 consumed
# per publish with the excess skipped in the same revision. The probe samples every 2 s; the first sample comes before
# the driver's first attempt.
function New-Samples([long]$FrameStart, [int]$Count, [long]$Tick, [long]$Revision, [hashtable]$Override = @{}) {
    $out = @()
    for ($i = 0; $i -lt $Count; $i++) {
        $ft = $FrameStart + 2000 * $i
        $outcome = ''; $applied = $null; $skipped = $null
        if ($i -gt 0) {
            $due = [long][Math]::Floor(($ft - 1000) / $period)
            if ($due -gt $Tick) {
                $applied = [Math]::Min($due - $Tick, 10); $skipped = $due - $Tick - $applied
                $Tick = $due; $Revision++; $outcome = 'Advanced'
            } else { $outcome = 'NotDue' }
        }
        $detail = @{ sample = $i + 1; frameTimeMs = $ft; mode = 'Active'; revision = $Revision; tick = $Tick; exchange = $true
            exchangePaused = $false; periodMs = $period; maxCatchUpTicks = 10; commandsPaused = $false; driverRunning = $true
            lastOutcome = $(if ($outcome) { $outcome } else { $null }); lastRefusal = $(if ($outcome) { 'None' } else { $null })
            lastLedgerRefusal = $(if ($outcome) { 'None' } else { $null }); lastTicksApplied = $applied; lastTicksSkipped = $skipped }
        if ($Override.ContainsKey($i)) { foreach ($key in $Override[$i].Keys) { $detail[$key] = $Override[$i][$key] } }
        $out += New-Event 'economySample' $detail
    }
    return $out
}

function New-Fresh([long]$FrameStart = 688814000, [int]$Count = 101, [hashtable]$Override = @{}, [switch]$NoSave) {
    $samples = @(New-Samples $FrameStart $Count 0 0 $Override)
    $last = $samples[-1]
    $events = @((New-Event 'planted' @{ plant = 'Exchange' }), (New-Event 'ledgerInit' @{ revision = 0; tick = 0 })) + $samples +
        @(New-Event 'economyDone' @{ samples = $Count })
    if (-not $NoSave) {
        $events += @((New-Event 'saveRequested'), (New-Event 'captureCalled' @{ revision = $last.revision; tick = $last.tick }), (New-Event 'saveCompleted'))
    }
    return $events
}

function New-Reload($Fresh, [long]$FrameStart = -1, [int]$Count = 71, [hashtable]$Override = @{}, [long]$InitTick = -1) {
    $saved = Get-SE2EconomySaved $Fresh
    $lastFt = @(Select-SE2EconomyPhase $Fresh 'economySample')[-1].frameTimeMs
    if ($FrameStart -lt 0) { $FrameStart = $lastFt + 3000 }
    $init = $(if ($InitTick -ge 0) { $InitTick } else { $saved.tick })
    return @(New-Event 'ledgerInit' @{ revision = $saved.revision; tick = $init }) +
        @(New-Samples $FrameStart $Count $saved.tick $saved.revision $Override) + @(New-Event 'economyDone' @{ samples = $Count })
}

function Assert-Verdict($Verdict, [string]$Expected, [string]$Message) {
    Assert-True (-not $Verdict.ok -and @($Verdict.failures | Where-Object { $_ -like $Expected }).Count -ge 1) "$Message (got: $(@($Verdict.failures) -join ', '))"
}

# --- Passing runs -------------------------------------------------------------------------------------------------
# An old world (S3: a fresh SurvivalNOFTUE world starts near 688,814 s): one capped catch-up, then one tick per 60 s.
$fresh = New-Fresh
$ok = Get-SE2EconomyTickVerdict -Fresh $fresh -Reload (New-Reload $fresh)
Assert-True $ok.ok ('A correct run failed: ' + (@($ok.failures) -join ', '))
Assert-True ($ok.facts.fresh.firstPublish.applied -eq 10 -and $ok.facts.fresh.firstPublish.skipped -gt 0) 'The first publish must be the capped catch-up.'
Assert-True ($ok.facts.fresh.steadyTicks -ge 3 -and $ok.facts.reload.publishes -ge 2) 'Steady ticks were not counted.'
# A world whose FrameTime starts near zero: no catch-up at all.
$young = New-Fresh -FrameStart 4000
$okYoung = Get-SE2EconomyTickVerdict -Fresh $young -Reload (New-Reload $young)
Assert-True $okYoung.ok ('A young world failed: ' + (@($okYoung.failures) -join ', '))
Write-Host 'PASS: a capped catch-up then about one tick per 60 s of FrameTime, and a reload that continues from the saved Tick.'

# --- Failing runs -------------------------------------------------------------------------------------------------
# Applied twice: after the reload the ledger is a tick ahead of max(saved Tick, clock).
$bad = New-Reload $fresh -Override @{ 1 = @{ tick = (Get-SE2EconomySaved $fresh).tick + 1; revision = (Get-SE2EconomySaved $fresh).revision + 1; lastOutcome = 'Advanced'; lastTicksApplied = 1; lastTicksSkipped = 0 } }
Assert-Verdict (Get-SE2EconomyTickVerdict -Fresh $fresh -Reload $bad) 'reload:tickAheadOfClock@*' 'A double apply after reload was accepted.'
# The reload did not load the saved ledger.
Assert-Verdict (Get-SE2EconomyTickVerdict -Fresh $fresh -Reload (New-Reload $fresh -InitTick 0)) 'reload:loadedLedgerDiffers' 'A different loaded Tick was accepted.'
# A clock that restarted at zero: the Tick holds (no tick, nothing applied twice) but the restart is reported.
$restart = Get-SE2EconomyTickVerdict -Fresh $fresh -Reload (New-Reload $fresh -FrameStart 1000)
Assert-Verdict $restart 'reload:frameTimeRestarted' 'A restarted FrameTime was accepted.'
Assert-True (@($restart.failures | Where-Object { $_ -like '*tickAheadOfClock*' -or $_ -like '*tickBelowLoaded*' }).Count -eq 0) 'A clock behind the ledger must expect the loaded Tick.'
# A revision that moved without a tick (some other write), and a publish that consumed more than the cap.
Assert-Verdict (Get-SE2EconomyTickVerdict -Fresh (New-Fresh -Override @{ 50 = @{ revision = 99 } }) -Reload (New-Reload $fresh)) 'fresh:*' 'A stray revision was accepted.'
Assert-Verdict (Get-SE2EconomyTickVerdict -Fresh (New-Fresh -Override @{ 1 = @{ lastTicksApplied = 20; lastTicksSkipped = 0 } }) -Reload (New-Reload $fresh)) 'fresh:catchUpOverCap@*' 'A catch-up over the cap was accepted.'
# A driver that stopped ticking: behind the clock, and the rate check fails.
$stalled = @{}
for ($i = 40; $i -lt 101; $i++) { $stalled[$i] = @{ tick = 11480; revision = 2 } }
Assert-Verdict (Get-SE2EconomyTickVerdict -Fresh (New-Fresh -Override $stalled) -Reload (New-Reload $fresh)) 'fresh:tickBehindClock@*' 'A stalled tick was accepted.'
# Paused commands, a refused or failed attempt, no driver, and no save.
Assert-Verdict (Get-SE2EconomyTickVerdict -Fresh (New-Fresh -Override @{ 30 = @{ commandsPaused = $true } }) -Reload (New-Reload $fresh)) 'fresh:commandsPaused@*' 'A paused session was accepted.'
Assert-Verdict (Get-SE2EconomyTickVerdict -Fresh (New-Fresh -Override @{ 30 = @{ lastOutcome = 'Refused'; lastRefusal = 'ClockImplausible' } }) -Reload (New-Reload $fresh)) 'fresh:tickRefused:ClockImplausible*' 'A refused tick was accepted.'
Assert-Verdict (Get-SE2EconomyTickVerdict -Fresh (New-Fresh -Override @{ 30 = @{ lastOutcome = 'Failed' } }) -Reload (New-Reload $fresh)) 'fresh:tickFailed@*' 'A failed tick was accepted.'
Assert-Verdict (Get-SE2EconomyTickVerdict -Fresh (New-Fresh -Override @{ 30 = @{ driverRunning = $false } }) -Reload (New-Reload $fresh)) 'fresh:noDriver@*' 'A missing driver was accepted.'
Assert-Verdict (Get-SE2EconomyTickVerdict -Fresh (New-Fresh -NoSave) -Reload (New-Reload $fresh)) 'fresh:noSave' 'A run without a save was accepted.'
Assert-Verdict (Get-SE2EconomyTickVerdict -Fresh (New-Fresh -Count 20) -Reload (New-Reload $fresh)) 'fresh:tooFewTicks' 'A window without steady ticks was accepted.'
# A reload that saved, or ticked by more than one period at once.
Assert-Verdict (Get-SE2EconomyTickVerdict -Fresh $fresh -Reload (@(New-Reload $fresh) + @(New-Event 'saveRequested'))) 'reload:saved' 'A saving reload was accepted.'
Write-Host 'PASS: double applies, a changed loaded ledger, stray revisions, over-cap catch-ups, stalls, pauses, refusals and missing saves fail.'

# --- Probe rules --------------------------------------------------------------------------------------------------
$run = [guid]::NewGuid().ToString('N')
$freshProbe = New-SE2LedgerProbe -RunId $run -SaveName ('IF-R00-' + $run) -Plant 'Exchange' -Economy Fresh
$reloadProbe = New-SE2LedgerProbe -RunId $run -Economy Reload
Assert-True ($freshProbe.Economy -ceq 'Fresh' -and $freshProbe.Plant -ceq 'Exchange' -and $freshProbe.Steps -eq 0 -and
    $reloadProbe.Economy -ceq 'Reload' -and -not $reloadProbe.Contains('SaveName') -and -not $reloadProbe.Contains('Plant')) 'Economy probe shape.'
foreach ($badProbe in @({ New-SE2LedgerProbe -RunId $run -Plant 'Exchange' -SaveName ('IF-R00-' + $run) },
        { New-SE2LedgerProbe -RunId $run -Economy Fresh -SaveName ('IF-R00-' + $run) },
        { New-SE2LedgerProbe -RunId $run -Economy Fresh -Plant 'Exchange' },
        { New-SE2LedgerProbe -RunId $run -Economy Reload -SaveName ('IF-R00-' + $run) },
        { New-SE2LedgerProbe -RunId $run -Economy Reload -Plant 'Exchange' },
        { New-SE2LedgerProbe -RunId $run -Economy Reload -Plant 'Oversize' },
        { New-SE2LedgerProbe -RunId $run -Economy Reload -Steps 1 },
        { New-SE2LedgerProbe -RunId $run -Economy Reload -Initialize },
        { New-SE2LedgerProbe -RunId $run -Economy Reload -Spike Verify },
        { New-SE2LedgerProbe -RunId $run -Economy Tick })) {
    Assert-Throws $badProbe ('Bad economy probe accepted: ' + $badProbe)
}
Write-Host 'PASS: the economy probe runs alone; only Fresh plants the Exchange ledger and saves its own run.'

# --- Launcher wiring (source checks: the launch itself needs the game) ----------------------------------------------
$runner = Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw
$default = [regex]::Match($runner, "\[string\[\]\]\`$LedgerCase = @\(([^)]*)\)")
Assert-True ($runner.Contains("'AnchoredPort', 'EconomyTick', 'W1b', 'W2', 'W3', 'W4', 'PlayerExchange', 'VisibleSeed', 'FlightSeed', 'Scenario', 'SpawnedPort')][string[]]`$LedgerCase") -and $default.Success -and $default.Groups[1].Value -cnotmatch 'EconomyTick|Scenario|SpawnedPort') 'EconomyTick must exist and never be in the default set.'
Assert-True ($runner.Contains(". (Join-Path `$PSScriptRoot 'SE2.EconomyTick.ps1')")) 'The verdict helpers are not loaded.'
$body = [regex]::Match($runner, "(?s)Invoke-SE2LedgerCase 'EconomyTick' \{(.*?)\n        \}\r?\n        if \(\`$LedgerCase -contains 'Rollback'\)")
Assert-True $body.Success 'The EconomyTick case body was not found.'
$case = $body.Groups[1].Value
Assert-True ($case.Contains("New-SE2LedgerProbe -RunId `$runId -SaveName `$save -Plant 'Exchange' -Economy Fresh") -and
    $case.Contains("'-startContent:EmptyWorld'") -and $case.Contains("New-SE2LedgerProbe -RunId `$runId -Economy Reload) ('-start:' + `$save)")) 'The case must plant a fresh EmptyWorld and reload its own save.'
Assert-True ($case.Contains('Get-SE2LedgerLaunchFailures -Check $read.Check -Events $read.Events -RunId $runId)') -and
    -not $case.Contains('loggedWarningsOrErrors')) 'Both launches must pass the full launch gate (including focus and logged warnings).'
Assert-True ($case.Contains('Get-SE2EconomyTickVerdict -Fresh $fresh.Events -Reload $reload.Events')) 'The case must be judged by the verdict.'
Assert-True (@([regex]::Matches($case, 'Enter-SE2LedgerRun')).Count -eq 1 -and $case.Contains("Enter-SE2LedgerRun ([Guid]::NewGuid().ToString('N'))")) 'One fresh run folder per case.'
Assert-True (@([regex]::Matches($case, 'Invoke-SE2LedgerLaunch')).Count -eq 1 -and -not $case.Contains('KillAfterObservation') -and
    -not $case.Contains('-Fixture') -and -not $case.Contains('AllowWrites')) 'Two plain owned launches: no kill, no fixture writes.'
# The probe is read-only: no ledger command and no native mutation.
$probeSource = Get-Content -LiteralPath (Join-Path $repo 'src/IndustrialFrontier.SE2.LedgerDriver/LedgerEconomyProbe.Dev.cs') -Raw
Assert-True ($probeSource -notmatch '\.(InitializeForWorld|Advance|AdvanceEconomy|Trade|Travel|ApplyFixture|TradeAtStation|Wake)\(|AddItem|RemoveItem|ModifyCredits|SaveGame|HarmonyLib|System\.Reflection') 'The economy probe must stay read-only.'
Assert-True ($probeSource.Contains('server.Scene.MoveToDCS().OnCompleted(') -and $probeSource.Contains('if (!server.Scene.IsCurrentThreadDCS())')) 'The probe samples on the server scene only.'
Write-Host 'PASS: EconomyTick is an opt-in, two-launch hidden case with one fresh run folder, the full gate and a read-only probe.'
