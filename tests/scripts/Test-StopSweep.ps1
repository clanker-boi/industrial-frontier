# SE2.StopSweep.ps1: after a stop, a late engine of this run is found and stopped; no other game process is touched.
# Starts no game. The live part uses two short-lived cmd.exe processes.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.StopSweep.ps1')
function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }

$t = [DateTime]::new(2026, 1, 1, 12, 0, 0, [DateTimeKind]::Utc)
$data = 'C:\runs\my run\appdata'
function New-Row([int]$Id, [int]$Parent, $Created, $Line) { [pscustomobject]@{ ProcessId = $Id; ParentProcessId = $Parent; CreationDate = $Created; CommandLine = $Line } }
function Get-Ids($Rows) { (@($Rows | ForEach-Object { [int]$_.ProcessId } | Sort-Object) -join ',') }

# ---- which process belongs to this run ----
foreach ($case in @(
        @('child of the launcher', (New-Row 20 10 $t.AddSeconds(2) $null), $null, $true),
        @('child from before the launcher', (New-Row 20 10 $t.AddSeconds(-2) $null), $null, $false),
        @('child from before the launcher exit', (New-Row 20 10 $t.AddSeconds(2) $null), $t.AddSeconds(3), $true),
        @('child of a later process with the launcher PID', (New-Row 20 10 $t.AddSeconds(9) $null), $t.AddSeconds(3), $false),
        @('the launcher', (New-Row 10 1 $t $null), $null, $true),
        @('a reused launcher PID', (New-Row 10 1 $t.AddSeconds(9) $null), $t.AddSeconds(3), $false),
        @('own appData, quoted', (New-Row 20 7 $t.AddSeconds(2) ('x.exe "-appData:' + $data + '" "-b"')), $null, $true),
        @('own appData, at the end, other case', (New-Row 20 7 $t.AddSeconds(2) ('x.exe -APPDATA:' + $data)), $null, $true),
        @('appData with a longer name', (New-Row 20 7 $t.AddSeconds(2) ('x.exe "-appData:' + $data + '-2"')), $null, $false),
        @('appData below ours', (New-Row 20 7 $t.AddSeconds(2) ('x.exe "-appData:' + $data + '\x"')), $null, $false),
        @('our path in another argument', (New-Row 20 7 $t.AddSeconds(2) ('x.exe "-other:' + $data + '"')), $null, $false),
        @('no parent and no command line', (New-Row 20 7 $t.AddSeconds(2) $null), $null, $false),
        @('no creation time', (New-Row 20 10 $null $null), $null, $false))) {
    $split = Split-SE2RunProcesses @($case[1]) 10 $t $case[2] $data
    Assert-True ((@($split.tied).Count -eq 1) -eq $case[3] -and @($split.tied).Count + @($split.other).Count -eq 1) ('Wrong owner for: ' + $case[0])
}
$grandchild = Split-SE2RunProcesses @((New-Row 30 20 $t.AddSeconds(4) $null), (New-Row 20 10 $t.AddSeconds(2) $null), (New-Row 40 9 $t $null), (New-Row 50 9 $t $null)) 10 $t $null $data @(50)
Assert-True ((Get-Ids $grandchild.tied) -ceq '20,30' -and (Get-Ids $grandchild.other) -ceq '40') 'A child of a tied process is tied; a protected one is neither tied nor counted.'
Assert-True ((Get-Ids (Split-SE2RunProcesses @((New-Row 20 10 $t $null)) 10 $null $null $data).other) -ceq '20') 'Without a launcher start time a PID proves nothing.'

# ---- the bounded loop, with a fake process list ----
$launcher = [pscustomobject]@{ Id = 10; StartTime = $t; HasExited = $true; ExitTime = $t.AddSeconds(5) }
$world = @{ polls = 0; rows = @(); lateAt = 0; late = $null; killed = [Collections.Generic.List[int]]::new() }
$list = { $world.polls++; if ($world.late -and $world.polls -eq $world.lateAt) { $world.rows = @($world.rows) + $world.late }; $world.rows }
$stop = { param($Row) $world.killed.Add([int]$Row.ProcessId); $world.rows = @($world.rows | Where-Object ProcessId -NE $Row.ProcessId) }
function Invoke-Fake([object[]]$Rows, $Late = $null, [scriptblock]$UseStop = $stop, [scriptblock]$UseList = $list) {
    $world.polls = 0; $world.rows = $Rows; $world.late = $Late; $world.lateAt = 3; $world.killed.Clear()
    return Stop-SE2LateProcesses -Launcher $launcher -AppData $data -QuietSeconds 0.8 -MaxSeconds 2.5 -List $UseList -Stop $UseStop
}
$quiet = Invoke-Fake @()
Assert-True ($quiet.verified -and -not $quiet.foundPids.Count -and $null -eq (Get-SE2CleanupFailure $quiet)) 'Nothing left is a verified cleanup.'
$late = Invoke-Fake @() (New-Row 20 10 $t.AddSeconds(2) $null)
Assert-True ($late.verified -and ($world.killed -join ',') -ceq '20' -and ($late.foundPids -join ',') -ceq '20') 'A late engine must be found and stopped.'
$foreign = Invoke-Fake @((New-Row 40 9 $t $null)) (New-Row 20 10 $t.AddSeconds(2) $null)
Assert-True (-not $foreign.verified -and ($world.killed -join ',') -ceq '20' -and ($foreign.foreignLeft -join ',') -ceq '40') 'A foreign game must never be stopped.'
Assert-True ((Get-SE2CleanupFailure $foreign) -clike 'CLEANUP FAILED*PID 40*') 'A foreign game left running must be a clear failure.'
$stuck = Invoke-Fake @((New-Row 20 10 $t.AddSeconds(2) $null)) $null { param($Row) }
Assert-True (-not $stuck.verified -and ($stuck.ownedLeft -join ',') -ceq '20' -and [bool](Get-SE2CleanupFailure $stuck)) 'A survivor must end the bounded loop as a failure.'
$blind = Invoke-Fake @() $null $stop { throw 'no list' }
Assert-True (-not $blind.verified -and [bool](Get-SE2CleanupFailure $blind)) 'An unreadable process list is not a verified cleanup.'
Assert-True ($null -eq (Get-SE2CleanupFailure $null)) 'No sweep, no failure.'

# ---- wiring ----
foreach ($path in 'scripts/Test-SE2Lifecycle.ps1', 'probes/harmony/Run-HarmonyProbe.ps1', 'probes/launch-flags/Run-LaunchFlagProbe.ps1') {
    $text = Get-Content -LiteralPath (Join-Path $repo $path) -Raw
    $last = -1
    foreach ($needle in "SE2.StopSweep.ps1')", 'WaitForExit(15000)', '$sweep = Stop-SE2LateProcesses -Launcher $process -AppData $appData', 'Stop-SE2FocusMonitor $focusMonitor',
        '$cleanupFailure = Get-SE2CleanupFailure $sweep', 'if ($cleanupFailure) { throw $cleanupFailure }', "if (`$gateStop) { throw ('HIDDEN LAUNCH STOPPED: '") {
        $at = $text.IndexOf($needle, $last + 1)
        Assert-True ($at -gt $last) ($path + ' misses or misplaces: ' + $needle)
        $last = $at
    }
}
Assert-True ((Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw).Contains('-AppData $appData -Protected @($protected)')) 'Games that ran before the launch must stay protected.'
$visible = Get-Content -LiteralPath (Join-Path $repo 'probes/visible-check/Invoke-VisibleCheck.ps1') -Raw
$sweepAt = $visible.IndexOf('$sweep = Stop-SE2LateProcesses -Launcher $script:Launcher')
Assert-True ($sweepAt -gt $visible.IndexOf("Stop-OwnedOnExit 'the driver is exiting'") -and
    $visible.IndexOf('if ($cleanupFailure) { Write-R01 $cleanupFailure; $outcome = 1 }') -gt $sweepAt) 'The visible check sweeps after its stop and fails on a leftover.'

# ---- live: the listed process is stopped, one with another -appData is not ----
if ($env:OS -eq 'Windows_NT') {
    $mine = Join-Path ([IO.Path]::GetTempPath()) ('ifsweep-' + [Guid]::NewGuid().ToString('N'))
    function Start-Waiter([string]$AppData) {
        $info = [Diagnostics.ProcessStartInfo]::new((Join-Path $env:SystemRoot 'System32\cmd.exe'), ('/d /c "ping -n 25 127.0.0.1 >nul & rem -appData:' + $AppData + '"'))
        $info.UseShellExecute = $false; $info.CreateNoWindow = $true
        return [Diagnostics.Process]::Start($info)
    }
    $a = Start-Waiter $mine; $b = Start-Waiter ($mine + '-2')
    try {
        # Launcher: this test's own process, so the parent rule is checked on real times too (b is its child: use a dead PID instead).
        $none = [pscustomobject]@{ Id = 0; StartTime = $null; HasExited = $true; ExitTime = $null }
        $ids = "ProcessId=$($a.Id) OR ProcessId=$($b.Id)"
        $live = Stop-SE2LateProcesses -Launcher $none -AppData $mine -QuietSeconds 1 -MaxSeconds 15 -List { Get-CimInstance Win32_Process -Filter $ids -ErrorAction Stop }
        Assert-True ($a.WaitForExit(5000) -and ($live.foundPids -join ',') -ceq [string]$a.Id) 'The live process of this run was not stopped.'
        Assert-True (-not $b.HasExited -and -not $live.verified -and ($live.foreignLeft -join ',') -ceq [string]$b.Id) 'The other live process was touched or not reported.'
        # An exited Process object still gives the start and exit times the parent rule needs.
        $row = Get-CimInstance Win32_Process -Filter "ProcessId=$($b.Id)"
        $self = Split-SE2RunProcesses @($row) $b.Id $b.StartTime $null 'x'
        Assert-True (@($self.tied).Count -eq 1 -and $a.StartTime -le $a.ExitTime) 'Real process times do not match the rule.'
        Stop-SE2ListedProcess ([pscustomobject]@{ ProcessId = $b.Id; CreationDate = $row.CreationDate.AddSeconds(-5) })
        Assert-True (-not $b.WaitForExit(500)) 'A reused PID must not be stopped.'
    } finally { foreach ($p in $a, $b) { try { if (-not $p.HasExited) { $p.Kill() } } catch { } } }
}
Write-Host 'PASS: a late engine of this run is stopped after a stop; any other game process is left alone and fails the run.'
