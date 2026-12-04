# Synthetic acceptance evidence for the EDGE-016 rollback and Debug Menu runs.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.SaveGuard.ps1')
. (Join-Path $repo 'scripts/SE2.MarkerSmoke.ps1')
. (Join-Path $repo 'scripts/SE2.LedgerSmoke.ps1')
function Assert-True([bool]$condition, [string]$message) { if (-not $condition) { throw $message } }

$run = [guid]::NewGuid().ToString('N')
$world = [guid]::NewGuid().ToString('N')
$sha1 = 'A' * 64; $sha2 = 'B' * 64; $sha3 = 'C' * 64
$r1 = @{ savedSha = $sha1; savedRevision = 8; worldId = $world }
$r2 = @{ loadedSha = $sha1; loadedRevision = 8; savedSha = $sha2; savedRevision = 16; worldId = $world }
$fork = @{ loadedSha = $sha1; loadedRevision = 8; savedSha = $sha3; savedRevision = 11; worldId = $world }
$reload = @{ loadedSha = $sha3; loadedRevision = 11; worldId = $world }
Assert-True (@(Get-SE2LedgerRollbackFailures $r1 $r2 $fork $reload).Count -eq 0) 'Rejected the R1, R2, R1+3, reload sequence.'
foreach ($change in @(
    @{ target = $fork; key = 'loadedSha'; value = $sha2; failure = 'rollbackChain' },
    @{ target = $fork; key = 'loadedRevision'; value = 16; failure = 'rollbackRevision' },
    @{ target = $fork; key = 'savedRevision'; value = 19; failure = 'rollbackRevision' },
    @{ target = $fork; key = 'savedSha'; value = $sha2; failure = 'rollbackHashes' },
    @{ target = $reload; key = 'loadedSha'; value = $sha2; failure = 'rollbackChain' },
    @{ target = $reload; key = 'worldId'; value = $run; failure = 'rollbackWorldId' })) {
    $saved = $change.target[$change.key]
    $change.target[$change.key] = $change.value
    Assert-True ($change.failure -in @(Get-SE2LedgerRollbackFailures $r1 $r2 $fork $reload)) ('Accepted different ' + $change.key)
    $change.target[$change.key] = $saved
}
Write-Host 'PASS: rollback requires the R1 payload and a distinct revision 11 payload that survives reload.'

$start = [Diagnostics.ProcessStartInfo]::new()
$start.EnvironmentVariables['IF_R00_LEDGER_DEBUG'] = 'inherited'
Set-SE2LedgerDebugEnvironment -StartInfo $start
Assert-True (-not $start.EnvironmentVariables.ContainsKey('IF_R00_LEDGER_DEBUG')) 'Inherited flag leaked.'
Set-SE2LedgerDebugEnvironment -StartInfo $start -Enabled
Assert-True ($start.EnvironmentVariables['IF_R00_LEDGER_DEBUG'] -ceq '1') 'Opt-in flag missing.'
Set-SE2LedgerDebugEnvironment -StartInfo $start
Assert-True (-not $start.EnvironmentVariables.ContainsKey('IF_R00_LEDGER_DEBUG')) 'Opt-in flag leaked to the next launch.'
Assert-True ((New-SE2LedgerProbe -RunId $run -Panel Absent).Panel -ceq 'Absent') 'Probe config omitted Panel.'
$rejected = $false
try { $null = New-SE2LedgerProbe -RunId $run -Panel Exercise -Steps 1 } catch { $rejected = $true }
Assert-True $rejected 'Panel probe accepted additional script commands.'
Write-Host 'PASS: debug is explicit per process and panel fixtures cannot issue scripted ledger commands.'

function Ev([string]$Phase, [hashtable]$Detail = @{}) {
    $data = @{ phase = $Phase; runId = $run; errorType = $null }
    foreach ($key in $Detail.Keys) { $data[$key] = $Detail[$key] }
    return [pscustomobject]$data
}
function PanelEvents([string]$Panel, [switch]$Blocked) {
    $count = [int]($Panel -ceq 'Exercise' -and -not $Blocked)
    $summary = @{ panel = $Panel; count = $count; maxCount = $count; registrations = $count
        registeredBeforeObserve = 0; unregistrations = 0 }
    Ev 'pluginLoaded' @{ ledgerEnabled = $true; panel = $Panel }
    Ev 'ledgerInit' @{ status = 'Missing'; mode = 'Uninitialized' }
    Ev 'ledgerReady' @{ mode = 'Uninitialized' }
    Ev 'panelObserve' @{ panel = $Panel }
    Ev 'panelRegistry' @{ count = 0 }
    if ($count) {
        Ev 'panelRegistered'
        Ev 'panelRegistry' @{ count = 1 }
        $empty = [string][char]0x2014
        Ev 'panelValues' @{ stage = 'initial'; buttons = @('Advance one tick', 'Initialize world ledger')
            values = [pscustomobject]@{ Mode = 'Uninitialized'; Revision = $empty; 'World data' = 'Select Initialize' } }
        Ev 'panelInvoke' @{ stage = 'advanceBeforeInitialize'; button = 'Advance one tick' }
        Ev 'panelValues' @{ stage = 'advanceBeforeInitialize'
            values = [pscustomobject]@{ Mode = 'Uninitialized'; Revision = $empty; 'Last action' = 'Command refused. Uninitialized.' } }
        Ev 'panelInvoke' @{ stage = 'initialize'; button = 'Initialize world ledger' }
        Ev 'panelValues' @{ stage = 'initialize'
            values = [pscustomobject]@{ Mode = 'Active'; Revision = '0'; 'Last action' = 'World ledger initialized.' } }
        Ev 'panelInvoke' @{ stage = 'advance'; button = 'Advance one tick' }
        Ev 'panelValues' @{ stage = 'advance'
            values = [pscustomobject]@{ Mode = 'Active'; Revision = '1'; 'Last action' = 'Advanced one simulation tick.' } }
    }
    if ($Blocked) { Ev 'panelFailed' ($summary + @{ stage = 'awaitRegistration'; errorType = 'NotRegistered' }) }
    else { Ev 'panelDone' $summary }
    Ev 'panelDisposed' @{ finished = $true }
}
function Check([int]$count) {
    return @{ exitCode = 0; cleanEngineShutdown = $true; loggedWarningsOrErrors = 0; worldLoads = 1
        closeWindowCount = 1; stoppedProcessCount = 0; protectedProcessCount = 0; panelRegistrationLogs = $count }
}
Assert-True ((Test-SE2LedgerPanel (PanelEvents Absent) $run (Check 0) Absent).status -ceq 'passed') 'Rejected default-off evidence.'
$exercise = Test-SE2LedgerPanel (PanelEvents Exercise) $run (Check 1) Exercise
Assert-True ($exercise.status -ceq 'passed' -and $exercise.values.Count -eq 4) ('Rejected opt-in evidence: ' + ($exercise.failures -join ', '))
Assert-True ((Test-SE2LedgerPanel (PanelEvents Exercise -Blocked) $run (Check 0) Exercise).status -ceq 'blocked') 'Missing registration did not block.'
Assert-True ((Test-SE2LedgerPanel (PanelEvents Exercise -Blocked) $run (Check 1) Exercise).status -ceq 'failed') 'A logged registration masked a missing registry entry.'
$warning = Check 1; $warning.loggedWarningsOrErrors = 1
Assert-True ((Test-SE2LedgerPanel (PanelEvents Exercise) $run $warning Exercise).status -ceq 'failed') 'Engine Warning was accepted.'
Assert-True ((Test-SE2LedgerPanel (PanelEvents Exercise) $run (Check 2) Exercise).status -ceq 'failed') 'Duplicate registration was accepted.'
$polluted = @(PanelEvents Exercise); $polluted[-3].values.Revision = '2'
Assert-True ((Test-SE2LedgerPanel $polluted $run (Check 1) Exercise).status -ceq 'failed') 'Unexpected revision after Advance was accepted.'
$polluted = @(PanelEvents Exercise -Blocked); $polluted[-2].runId = $world
Assert-True ((Test-SE2LedgerPanel $polluted $run (Check 0) Exercise).status -ceq 'failed') 'A foreign event was accepted as a blocked case.'
$polluted = @(PanelEvents Exercise | Where-Object { $_.phase -cne 'panelDisposed' })
Assert-True ((Test-SE2LedgerPanel $polluted $run (Check 1) Exercise).status -ceq 'failed') 'A run missing probe disposal was accepted.'
Write-Host 'PASS: panel requires the real stage values, one opt-in registration, zero default registrations and a clean exit.'
