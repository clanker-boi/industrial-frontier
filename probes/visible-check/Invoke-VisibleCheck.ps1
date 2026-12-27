#Requires -Version 7.2
<#
.SYNOPSIS
  Test-only driver for the visible check (probes/visible-check/README.md): Hidden and Driven step-file runs, R01, OwnerPlay.

.DESCRIPTION
  Driven and R01 only with the owner's explicit permission for a visible run. Launches the retail game in an isolated
  -appData under -WorkDir (never the owner's %APPDATA%\SpaceEngineers2), on a disposable copy of a seed save. Driven sends
  real keyboard and mouse input to that one window; Hidden and OwnerPlay send none. Reads no pixels at all: no
  screenshots, no frame or GIF capture, no desktop reads. Every verdict comes from the game's own state (the probe's
  visible-state.json: ledger, receipts, port contents, entities, panel control state).

  A test is a seed save plus, optionally, a step file (schema if-steps/1, probes/scenarios/steps/*.steps.json, checked
  whole by VisibleCheck.Steps.ps1 before any launch): no new driver or probe code.

  Actions:
    R01Preflight  Checks only (no launch) for Driven and R01: no SpaceEngineers2 process, no pause file, no cod process,
                  free RAM, no STOP file, no input that keeps arriving (5 s sample; known relay and jiggler tools named by
                  process name), the Dev build manifest (Build-SE2Ledger.ps1) against this game, the seed save, the step
                  file (-StepFile, default r01.steps.json) and -ScenarioReport when given.
    Hidden        The Dev pair (Snapshot spike) launched with -hiddenWindow on a copy of -SeedSave. NO input at all (no
                  input guard, no busy-input preflight): it runs only the step file's load, request, wait and snapshot
                  actions with their pass conditions; a step with an input action is reported SKIP. Without -StepFile it
                  only checks that the world loads (a usable state with a character). Then the game is closed.
    Driven        The Dev pair (Visible spike) launched visibly (-windowed) on a copy of -SeedSave, then the -StepFile's
                  steps with real input (the per-input guard, pause and resume below) and a verdict each, then the game
                  closed.
    R01           Driven with probes/scenarios/steps/r01.steps.json on the VisibleSeed save: the R01 real-input check.
                  Hidden, Driven and R01 exit 0 when every step passed, 1 when a step failed, 2 refused or aborted.
    OwnerPlay     B1 owner playtest (OWNER-PLAYTEST.md): the RELEASED player package (-Release, default v0.2.3; -PlayerPackage, or downloaded
                  from the GitHub release; refused unless its SHA-256 is the published one) launched visibly on a copy of
                  the FlightSeed save (-SeedSave) in an isolated -appData. Sends NO input and never moves or focuses the
                  window: the owner plays by hand and quits normally. Closes the game on STOP, the pause file, cod or the
                  deadline (-MaxMinutes, default 75). Then a read-only summary from the player plugin's own log.
    State        Read-only (-RunDir): the run's owned processes, the foreground window, PAUSED, STOP, the pause file.
    Close         (-RunDir) WM_CLOSE to the run's owned processes, then kill them after -TimeoutSeconds.
    Kill          (-RunDir) kill the run's owned processes now.
  Watchdog is internal: Hidden, Driven, R01 and OwnerPlay start it hidden right after the launch.
  The earlier v0.2.0 one-action-per-call tooling (coordinate clicks, keys, text, render-target stills and GIFs) is gone.

  Safety:
    - refuses when a SpaceEngineers2 process this run did not start is running, the pause file (-PauseFile, default
      ~\IF-PAUSE) exists, a cod process is running, free RAM is under -MinFreeRamGB (6), or <WorkDir>\STOP exists;
      Driven and R01 also while input keeps arriving (the only modes that send input);
    - the pre-launch hold hook: when -PrelaunchHold (default ~\.if-prelaunch-hold.ps1) exists, every launching mode runs
      it right before the launch in a hidden child PowerShell, for at most 60 s, and refuses the launch on a non-zero exit
      code or a timeout. It sees IF_VC_ACTION (Hidden, Driven, R01 or OwnerPlay). No hook is installed by default; the
      repo's is scripts/prelaunch-hold/Test-MeetingHold.ps1;
    - -HoldPollMinutes (default 0, off): Driven, R01 and OwnerPlay re-run that hook every N minutes in the background while
      the game is up, and only WARN (actions.log, -NotifyCommand) on a non-zero exit or a timeout; the game is left alone;
    - -ScenarioReport <scenario-report.json>: when its ledger.trading is true, Hidden and Driven write
      {"IFExchangeTrading":true} to <run>\appdata\IndustrialFrontier\settings.json before the launch;
    - owns only what it started: the launcher (pid and start time, written to run.json right at launch) and the
      launcher's SpaceEngineers2 children (the engine, matched by pid and start time once its window appears). Every
      exit after the launch (a failed step, an abort, a refusal, Ctrl+C) closes them (WM_CLOSE, then kill);
    - a hidden watchdog, started right at launch, closes them too when STOP or the pause file appears, a cod process
      starts, the deadline passes, or this driver dies;
    - every SendInput call and cursor move goes through one guard (Send-GuardedInput): STOP, pause file, cod,
      deadline, the owned window (and its process) in the foreground and not minimized, no input since the driver's own
      last one (GetLastInputInfo tick, and the cursor while the panel is open), and for a click or wheel the root
      window under the cursor is the owned window. A failed guard sends nothing more (held keys or buttons get their up
      event only while the game is still the foreground), then the run pauses: <run>\PAUSED, delete it to resume (once);
    - never takes the foreground (no focus call, foreground lock, thread-input attach or synthetic Alt; Driven, R01 and OwnerPlay
      only. Hidden takes no guard and no lock either: it only detects, with the read-only SE2.FocusMonitor.ps1, and
      stops the run (outcome 1) as soon as the game takes the foreground, and again at the end): at the start and after a
      resume, when the game is not in front it writes "click the SE2 title bar once" into PAUSED and actions.log, waits
      for the game in front plus 5 s without input, removes that PAUSED itself, and only then takes its input baseline;
    - every pause logs its diagnostics (which test fired, the GetLastInputInfo tick, the driver's last-send tick and
      what it sent, the cursor) to actions.log and <run>\pauses.jsonl;
    - -NotifyCommand (default none) runs on every pause and at the end;
    - Hidden never arms the input guard: Send-GuardedInput refuses every event without it, and the step plan skips every
      step with an input action before the run. Hidden also needs at least one judged step that was not skipped (it ran
      and has pass conditions), or the run fails: nothing was proven;
    - after a committing click (Confirm, Apply, the trading and untested checkboxes) a pause never redoes the step: it
      waits on the result instead (a receipt that landed during the pause fails the trade step);
    - clicks only allowlisted panel controls (VisibleCheck.Verdicts.ps1), the four tab headers and items of allowlisted
      lists, at boxes the panel itself reports.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('R01Preflight', 'R01', 'Driven', 'Hidden', 'OwnerPlay', 'State', 'Close', 'Kill', 'Watchdog')][string]$Action,
    # Every run folder and the STOP file live here. Outside the repo; no spaces, quotes or shell metacharacters.
    [string]$WorkDir = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'IndustrialFrontier\visible-check'),
    [string]$Game2Dir = $env:SE2_GAME2_DIR,
    [string]$SteamDir,
    [string]$PauseFile = (Join-Path $HOME 'IF-PAUSE'),
    [ValidateRange(1, 64)][double]$MinFreeRamGB = 6,
    # The Build-SE2Ledger.ps1 manifest (ledger-build-info.json) of a clean checkout, its 40-hex source revision and the
    # seed save folder: R01 the VisibleSeed (Test-SE2Lifecycle.ps1 -LedgerCase VisibleSeed: <case run>\saves\visible-seed),
    # OwnerPlay the FlightSeed (-LedgerCase FlightSeed: <case run>\saves\flight-seed). Each case prints its exact folder.
    [string]$LedgerBuildManifest,
    [ValidatePattern('^([0-9a-f]{40})?$')][string]$LedgerSource = '',
    [string]$SeedSave,
    # Hidden and Driven: the step file (if-steps/1). Driven needs one; R01 uses probes/scenarios/steps/r01.steps.json;
    # Hidden without one only checks that the world loads.
    [string]$StepFile,
    # Hidden and Driven: the scenario case's scenario-report.json; ledger.trading true turns trading on in the run's settings.
    [string]$ScenarioReport,
    # Every launching mode: run right before the launch when it exists (hidden, 60 s at most); non-zero exit refuses.
    [string]$PrelaunchHold = (Join-Path $HOME '.if-prelaunch-hold.ps1'),
    # Driven, R01 and OwnerPlay: re-run the hold hook every N minutes while the game is up; warns only. 0 is off.
    [ValidateRange(0, 240)][int]$HoldPollMinutes = 0,
    [string]$RunDir,
    [ValidateRange(10, 90)][int]$MaxMinutes = 50,
    # OwnerPlay only: the released player zip of -Release; downloaded from the GitHub release into <WorkDir>\packages when
    # omitted. Either way its SHA-256 must equal the published one ($VCOwnerPlayZipSha256).
    [string]$PlayerPackage,
    # OwnerPlay only: which pinned release to play. Only the tags in the allowlist ($VCOwnerPlayReleases, with the zip name
    # and SHA-256 of each) are accepted; there is no way to give a hash or a URL.
    [ValidateSet('v0.2.1', 'v0.2.2', 'v0.2.3')][string]$Release = 'v0.2.3',
    # OwnerPlay only: do everything up to the launch (checks, download, SHA-256 and package verification, launch decision),
    # then exit without starting the game. Extracts into artifacts\owner-play-verify and removes it again.
    [switch]$VerifyOnly,
    [ValidateRange(10, 300)][int]$TimeoutSeconds = 90,
    # Hidden, Driven, R01 and OwnerPlay: run on every pause and at the end; default none. A script block (or text in braces, '{ ... }')
    # runs in this process with the arguments event, message and run folder; any other text is a command line for
    # cmd.exe, started hidden so it never takes the foreground. Both see IF_VC_EVENT (pause, warning or end), IF_VC_MESSAGE and
    # IF_VC_RUNDIR. Treat them as untrusted text: the event and message are reduced to [A-Za-z0-9 .,:()_-] and 200
    # characters, but quote them anyway. Waited on for at most 30 s (a script block runs in its own runspace and is
    # abandoned on timeout); a failure is logged and never stops the run.
    [object]$NotifyCommand = $null,
    # Watchdog only: the driver process it watches (pid and start time).
    [int]$DriverPid = 0,
    [long]$DriverTicks = 0
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3
$MaxMinutesGiven = $PSBoundParameters.ContainsKey('MaxMinutes')

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$Scripts = Join-Path $RepoRoot 'scripts'
. (Join-Path $Scripts 'SE2.Common.ps1')
. (Join-Path $Scripts 'SE2.SaveGuard.ps1')
. (Join-Path $Scripts 'SE2.PreparedBuild.ps1')
. (Join-Path $Scripts 'SE2.LedgerSmoke.ps1')
. (Join-Path $Scripts 'SE2.FocusMonitor.ps1')
. (Join-Path $PSScriptRoot 'VisibleCheck.Verdicts.ps1')
. (Join-Path $PSScriptRoot 'VisibleCheck.Steps.ps1')
$StepsDir = Join-Path $RepoRoot 'probes/scenarios/steps'

$WorkDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($WorkDir).TrimEnd('\', '/')
if ($WorkDir -match '[\s";&|<>%^!]') { Write-Output "REFUSED: -WorkDir must not contain spaces, quotes, semicolons or shell metacharacters (& | < > % ^ !): $WorkDir"; exit 2 }
if ($WorkDir.StartsWith($RepoRoot, [StringComparison]::OrdinalIgnoreCase)) { Write-Output 'REFUSED: -WorkDir is inside the repo'; exit 2 }
foreach ($name in 'LedgerBuildManifest', 'SeedSave', 'RunDir', 'StepFile', 'ScenarioReport', 'PrelaunchHold') {
    $v = Get-Variable -Name $name -ValueOnly
    if ($v) { Set-Variable -Name $name -Value $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($v) }
}
$StopFile = Join-Path $WorkDir 'STOP'
$OwnerData = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'SpaceEngineers2'

Add-Type -Language CSharp -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class VcNative {
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] public struct LASTINPUTINFO { public uint cbSize, dwTime; }
    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public int mouseData; public uint dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit)] public struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public INPUTUNION u; }
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO i);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
    public static uint LastInput() { var i = new LASTINPUTINFO(); i.cbSize = 8; GetLastInputInfo(ref i); return i.dwTime; }
    // Both are the same 32-bit millisecond clock (GetTickCount); the age wraps with it.
    public static uint Now() { return unchecked((uint)Environment.TickCount); }
    public static uint InputAgeMs() { return unchecked(Now() - LastInput()); }
    public static string Describe(INPUT i) {
        if (i.type == 1) return "key scan 0x" + i.u.ki.wScan.ToString("X2") + ((i.u.ki.dwFlags & 2u) != 0 ? " up" : " down");
        return "mouse flags 0x" + i.u.mi.dwFlags.ToString("X4") + " dx " + i.u.mi.dx + " dy " + i.u.mi.dy + " data " + i.u.mi.mouseData; }
    public static uint Send(INPUT[] inputs) { return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT))); }
    public static IntPtr RootAt(int x, int y) { var p = new POINT(); p.X = x; p.Y = y; return GetAncestor(WindowFromPoint(p), 2); }   // GA_ROOT
    public static INPUT Key(ushort scan, bool ext, bool up) {
        var i = new INPUT(); i.type = 1; i.u.ki.wScan = scan; i.u.ki.dwFlags = 8u | (ext ? 1u : 0u) | (up ? 2u : 0u); return i; }
    public static INPUT Uni(char c, bool up) {
        var i = new INPUT(); i.type = 1; i.u.ki.wScan = c; i.u.ki.dwFlags = 4u | (up ? 2u : 0u); return i; }
    public static INPUT Mouse(int dx, int dy, int data, uint flags) {
        var i = new INPUT(); i.type = 0; i.u.mi.dx = dx; i.u.mi.dy = dy; i.u.mi.mouseData = data; i.u.mi.dwFlags = flags; return i; }
    // Held-input bookkeeping: a key or the left button that went down and has not come up yet.
    public static string HoldId(INPUT i) {
        if (i.type == 1) return "key " + i.u.ki.wScan + "/" + (i.u.ki.dwFlags & 5u);
        return (i.u.mi.dwFlags & 6u) != 0 ? "left button" : null; }
    public static bool IsRelease(INPUT i) { return i.type == 1 ? (i.u.ki.dwFlags & 2u) != 0 : (i.u.mi.dwFlags & 4u) != 0; }
    public static bool IsClickOrWheel(INPUT i) { return i.type == 0 && (i.u.mi.dwFlags & 0x0802u) != 0; }
    public static INPUT Release(INPUT i) {
        if (i.type == 1) { i.u.ki.dwFlags |= 2u; return i; }
        return Mouse(0, 0, 0, 4u); }
    // Hidden runs only: the -hiddenWindow game window has no MainWindowHandle, so WM_CLOSE goes to the owned process's
    // top-level WinForms windows, found by process id and class name (no title, no pixels).
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder name, int max);
    public static int CloseFormsWindows(int pid) {
        var targets = new System.Collections.Generic.List<IntPtr>();
        EnumWindows((h, l) => {
            uint owner; GetWindowThreadProcessId(h, out owner);
            if (owner == (uint)pid) {
                var name = new System.Text.StringBuilder(256); GetClassName(h, name, name.Capacity);
                if (name.ToString().StartsWith("WindowsForms10.Window", StringComparison.Ordinal)) targets.Add(h);
            }
            return true; }, IntPtr.Zero);
        foreach (var w in targets) PostMessage(w, 0x0010, IntPtr.Zero, IntPtr.Zero);
        return targets.Count; }
}
'@
$null = [VcNative]::SetProcessDpiAwarenessContext([IntPtr]-4)   # per-monitor v2: rects and SendInput in physical pixels

# Scancodes (set 1) and the extended flag. Only these keys are ever sent.
$KeyMap = @{ 'Ctrl+Shift+I' = @(@(0x1D, $false), @(0x2A, $false), @(0x17, $false)); 'Enter' = @(, @(0x1C, $false))
    'Ctrl+A' = @(@(0x1D, $false), @(0x1E, $false)); 'Up' = @(, @(0x48, $true)); 'Down' = @(, @(0x50, $true)) }

function Write-Step([string]$Text) {
    $line = '{0:yyyy-MM-dd HH:mm:ss} {1} {2}' -f (Get-Date), $Action, $Text
    if ($RunDir -and (Test-Path -LiteralPath $RunDir)) { Add-Content -LiteralPath (Join-Path $RunDir 'actions.log') -Value $line }
    Write-Host $line   # the host, never the pipeline: helper return values stay clean
}

function Get-ForeignSE2 { @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like 'SpaceEngineers2*' }) }
function Test-CodRunning { [bool](Get-Process -Name 'cod' -ErrorAction SilentlyContinue) }
function Get-FreeRamGB { [double](Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1MB }
function Get-NewestOwnerWrite {
    if (-not (Test-Path -LiteralPath $OwnerData)) { return 'absent' }
    $n = Get-ChildItem -LiteralPath $OwnerData -Recurse -Force -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    if ($n) { 'ticks ' + $n.LastWriteTimeUtc.Ticks + ' (' + $n.LastWriteTimeUtc.ToString('u') + ')' } else { 'empty' }
}
function Get-SafetyProblems {
    Get-VCPreflightProblems -ForeignSE2 @(Get-ForeignSE2 | ForEach-Object Id) -PauseFileExists (Test-Path -LiteralPath $PauseFile) -PauseFile $PauseFile `
        -CodRunning (Test-CodRunning) -FreeRamGB (Get-FreeRamGB) -MinFreeRamGB $MinFreeRamGB -StopExists (Test-Path -LiteralPath $StopFile) -StopFile $StopFile
}

# ---- the run folder and the processes it owns ----
function Get-RunFile { Join-Path $RunDir 'run.json' }
function Read-RunOrNull {
    if (-not $RunDir -or -not (Test-Path -LiteralPath (Get-RunFile))) { return $null }
    try {
        # Share read, write and delete, so the driver's replace of run.json never fails on this reader.
        $fs = [IO.File]::Open((Get-RunFile), [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
        try { $text = ([IO.StreamReader]::new($fs)).ReadToEnd() } finally { $fs.Dispose() }
        $text | ConvertFrom-Json -AsHashtable
    } catch { $null }
}
function Read-Run {
    $run = Read-RunOrNull
    if (-not $run) { Fail 'no readable run.json (-RunDir)' }
    $run
}
function Save-Run($run) {
    # Atomic: the watchdog reads run.json while the driver writes it.
    $tmp = (Get-RunFile) + '.tmp'
    $run | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $tmp -Encoding utf8
    # A reader (the watchdog, an antivirus scan) can hold run.json for a moment: retry the replace with a short backoff.
    for ($try = 1; ; $try++) {
        try { Move-Item -LiteralPath $tmp -Destination (Get-RunFile) -Force; return }
        catch {
            # Sharing violations surface as IOException or UnauthorizedAccessException, possibly wrapped by the cmdlet.
            if ($try -ge 8) { throw }
            Start-Sleep -Milliseconds (50 * $try)
        }
    }
}
function Get-ProcessIfSame([int]$Id, [long]$Ticks) {
    if ($Id -le 0 -or $Ticks -le 0) { return $null }
    $p = Get-Process -Id $Id -ErrorAction SilentlyContinue
    if (-not $p) { return $null }
    try { if ($p.StartTime.ToUniversalTime().Ticks -ne $Ticks) { return $null } } catch { return $null }
    $p
}
# The engine (the launcher's child that owns the game window), by pid and start time.
function Get-OwnedProcess($run) { Get-ProcessIfSame ([int]$run.pid) ([long]$run.startTicks) }
# Everything this run started: the launcher and the engine by pid and start time, plus the launcher's SpaceEngineers2
# children started within 5 minutes of it (before the engine is known; never once the launcher pid could be reused).
function Get-OwnedTree($run) {
    $tree = [Collections.Generic.List[object]]::new()
    $seen = @{}
    $launcher = Get-ProcessIfSame ([int]$run.launcherPid) ([long]$run.launcherTicks)
    foreach ($p in @($launcher, (Get-OwnedProcess $run))) {
        if ($p -and -not $seen.ContainsKey($p.Id)) { $seen[$p.Id] = $true; $tree.Add($p) }
    }
    if ([long]$run.launcherTicks -gt 0 -and ($launcher -or -not [int]$run.pid)) {
        $until = [long]$run.launcherTicks + [TimeSpan]::FromMinutes(5).Ticks
        foreach ($k in @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$([int]$run.launcherPid)" -ErrorAction SilentlyContinue)) {
            if ($k.Name -notlike 'SpaceEngineers2*' -or $seen.ContainsKey([int]$k.ProcessId) -or -not $k.CreationDate) { continue }
            $born = $k.CreationDate.ToUniversalTime().Ticks
            if ($born -lt [long]$run.launcherTicks -or $born -gt $until) { continue }
            $p = Get-Process -Id $k.ProcessId -ErrorAction SilentlyContinue
            if ($p) { $seen[$p.Id] = $true; $tree.Add($p) }
        }
    }
    $tree.ToArray()
}
# WM_CLOSE to every owned window, wait, then kill whatever of the tree is left. True when it exited without a kill.
function Stop-OwnedTree($run, [int]$WaitSeconds, [string]$Why) {
    $tree = @(Get-OwnedTree $run)
    if (-not $tree.Count) { Write-Step "no owned process running ($Why)"; return $true }
    foreach ($p in $tree) {
        try {
            $p.Refresh()
            if ($p.MainWindowHandle -ne [IntPtr]::Zero) { $null = [VcNative]::PostMessage($p.MainWindowHandle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) }
            elseif ([string]$run.mode -ceq 'Hidden') { $null = [VcNative]::CloseFormsWindows($p.Id) }
        } catch { }
    }
    Write-Step ('{0}: WM_CLOSE to owned pid {1}; waiting up to {2} s' -f $Why, (@($tree | ForEach-Object Id) -join ','), $WaitSeconds)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $WaitSeconds) {
        if (-not @(Get-OwnedTree $run).Count) { Write-Step 'owned processes exited'; return $true }
        Start-Sleep -Milliseconds 500
    }
    foreach ($p in @(Get-OwnedTree $run)) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue; Write-Step "killed owned pid $($p.Id)" }
    $false
}

# taskkill /T /F on one pid: that process and its children only (the .NET tree-kill overload is missing in Windows PowerShell 5.1).
function Stop-ProcessTree([int]$ProcessId) {
    Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\taskkill.exe') -ArgumentList ('/T /F /PID {0}' -f $ProcessId) -WindowStyle Hidden -Wait
}

# Set once the launcher has started: from then on every exit path stops the owned tree.
$script:OwnsGame = $false
function Stop-OwnedOnExit([string]$Why) {
    if (-not $script:OwnsGame) { return }
    $script:OwnsGame = $false
    $script:InputGuard = $null
    try { Send-GuardedInput -ReleaseHeld } catch { }
    # The in-memory run record first (run.json may be stale if a save failed); the file only when there is none.
    $run = if ($script:OwnedRun) { $script:OwnedRun } else { Read-RunOrNull }
    if ($run) { try { $null = Stop-OwnedTree $run 30 $Why } catch { Write-Step "stopping the owned tree failed: $($_.Exception.Message)" } }
    else { Write-Step "no run record to stop the owned processes from ($Why)" }
    # Last resort: the launcher's own handle, when its start time never reached the record (the tree goes with it).
    if ($script:Launcher) {
        try { if (-not $script:Launcher.HasExited) { Stop-ProcessTree $script:Launcher.Id; Write-Step "killed the launcher tree by handle (pid $($script:Launcher.Id))" } }
        catch { Write-Step "could not kill the launcher by handle: $($_.Exception.Message)" }
    }
}
$script:OwnedRun = $null
$script:Launcher = $null
function Fail([string]$Text) {
    Write-Step ('REFUSED: ' + $Text)
    Stop-OwnedOnExit 'refused after the launch'
    if ($Action -cin 'R01', 'Driven', 'Hidden', 'OwnerPlay') { Invoke-Notify 'end' ("$Action refused: " + $Text) }
    exit 2
}

function Get-Client([IntPtr]$h) {
    $r = [VcNative+RECT]::new(); $null = [VcNative]::GetClientRect($h, [ref]$r)
    $o = [VcNative+POINT]::new(); $null = [VcNative]::ClientToScreen($h, [ref]$o)
    [pscustomobject]@{ X = $o.X; Y = $o.Y; W = $r.R - $r.L; H = $r.B - $r.T }
}
function Get-Cursor { $c = [VcNative+POINT]::new(); $null = [VcNative]::GetCursorPos([ref]$c); $c }

# ---- input: the ONLY place that calls SendInput or moves the cursor ----
$script:InputGuard = $null                                  # runs before every input; throws to refuse it
$script:Held = [Collections.Specialized.OrderedDictionary]::new()   # hold id -> its up event
# GetLastInputInfo tick and cursor right after the driver's own last input, what that input was and when (tick clock).
$script:Sent = @{ tick = [long]0; cursor = $null; what = 'baseline'; sentAtTick = [long]0 }

function Test-OwnedForeground {
    if (-not $script:R) { return $false }
    $p = Get-OwnedProcess $script:R.run
    if (-not $p) { return $false }
    $p.Refresh()
    $p.MainWindowHandle -ne [IntPtr]::Zero -and [VcNative]::GetForegroundWindow() -eq $p.MainWindowHandle
}

function Send-GuardedInput {
    param([VcNative+INPUT[]]$Inputs = @(), [object]$CursorTo = $null, [switch]$ReleaseHeld)
    if ($ReleaseHeld) {
        # Up events for anything still held, only while the game is the foreground; otherwise the input is dropped.
        if ($script:Held.Count) {
            $names = @($script:Held.Keys) -join ', '
            $ups = [VcNative+INPUT[]]@(@($script:Held.Values)[($script:Held.Count - 1)..0])
            $script:Held.Clear()
            if (Test-OwnedForeground) { $null = [VcNative]::Send($ups); Write-Step "released held input: $names" }
            else { Write-Step "dropped the release of held input ($names): the game is not the foreground" }
        }
        return
    }
    if (-not $script:InputGuard) { throw 'no input guard armed' }
    try { & $script:InputGuard $Inputs $CursorTo }
    catch { Send-GuardedInput -ReleaseHeld; throw }
    $before = [VcNative]::LastInput()
    if ($null -ne $CursorTo) { $null = [VcNative]::SetCursorPos([int]$CursorTo.X, [int]$CursorTo.Y) }
    if ($Inputs.Count) {
        $n = [VcNative]::Send($Inputs)
        foreach ($i in $Inputs) {
            $id = [VcNative]::HoldId($i)
            if ($id) { if ([VcNative]::IsRelease($i)) { $script:Held.Remove($id) } else { $script:Held[$id] = [VcNative]::Release($i) } }
        }
        if ($n -ne $Inputs.Count) { Send-GuardedInput -ReleaseHeld; throw ("SendInput sent {0} of {1} events" -f $n, $Inputs.Count) }
    }
    # The input thread stamps injected input a moment after SendInput returns: let the stamp settle, then record it.
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $limit = if ($Inputs.Count) { 100 } else { 30 }
    while ([VcNative]::LastInput() -eq $before -and $sw.ElapsedMilliseconds -lt $limit) { Start-Sleep -Milliseconds 2 }
    Start-Sleep -Milliseconds 5
    $script:Sent.tick = [long][VcNative]::LastInput()
    $c = Get-Cursor
    $script:Sent.cursor = @($c.X, $c.Y)
    $script:Sent.what = if ($Inputs.Count) { [VcNative]::Describe($Inputs[-1]) } else { 'cursor move' }
    $script:Sent.sentAtTick = [long][VcNative]::Now()
}

function Send-MoveTo($pt) {
    # SetCursorPos, then small relative moves so the game sees pointer movement over the target.
    Send-GuardedInput -CursorTo ([pscustomobject]@{ X = $pt.X - 3; Y = $pt.Y - 3 })
    Start-Sleep -Milliseconds 60
    for ($i = 0; $i -lt 3; $i++) { Send-GuardedInput -Inputs @([VcNative]::Mouse(1, 1, 0, 0x0001)); Start-Sleep -Milliseconds 30 }
    Send-GuardedInput -CursorTo $pt
    Start-Sleep -Milliseconds 150
}
# $OnDown runs right after the button went down (the click may now land: the up event follows, or is released on a pause).
function Send-LeftClick([scriptblock]$OnDown = $null) {
    Send-GuardedInput -Inputs @([VcNative]::Mouse(0, 0, 0, 0x0002))
    if ($OnDown) { & $OnDown }
    Start-Sleep -Milliseconds 70
    Send-GuardedInput -Inputs @([VcNative]::Mouse(0, 0, 0, 0x0004))
}
function Send-WheelNotches([int]$Count) {
    $step = [Math]::Sign($Count) * 120
    for ($i = 0; $i -lt [Math]::Abs($Count); $i++) { Send-GuardedInput -Inputs @([VcNative]::Mouse(0, 0, $step, 0x0800)); Start-Sleep -Milliseconds 90 }
}
function Send-Chord([string]$Chord) {
    $keys = $KeyMap[$Chord]
    if (-not $keys) { throw "key not in the map: $Chord" }
    foreach ($k in $keys) { Send-GuardedInput -Inputs @([VcNative]::Key([uint16]$k[0], $k[1], $false)); Start-Sleep -Milliseconds 40 }
    Start-Sleep -Milliseconds 60
    for ($i = $keys.Count - 1; $i -ge 0; $i--) { Send-GuardedInput -Inputs @([VcNative]::Key([uint16]$keys[$i][0], $keys[$i][1], $true)); Start-Sleep -Milliseconds 40 }
}
function Send-Digits([string]$Digits) {
    if ($Digits -notmatch '^[0-9]{1,6}$') { throw 'digits only' }
    foreach ($ch in $Digits.ToCharArray()) {
        Send-GuardedInput -Inputs @([VcNative]::Uni($ch, $false))
        Send-GuardedInput -Inputs @([VcNative]::Uni($ch, $true))
        Start-Sleep -Milliseconds 60
    }
}

# Before any input: the input baseline is the moment the engine window appeared (and, later, each owner resume).
function Reset-InputBaseline {
    $script:Sent.tick = [long][VcNative]::LastInput()
    $c = Get-Cursor
    $script:Sent.cursor = @($c.X, $c.Y)
    $script:Sent.what = 'baseline'
    $script:Sent.sentAtTick = [long][VcNative]::Now()
}

# Text handed to the notify command: only [A-Za-z0-9 .,:()_-] survive (no & | > < " % ^ for a cmd.exe echo), at most 200
# characters. An abort message can carry a script position, so it is never passed through raw.
function ConvertTo-NotifyText([string]$Text) {
    $safe = (([string]$Text) -replace '[^A-Za-z0-9 .,:()_-]', ' ' -replace '\s+', ' ').Trim()
    if ($safe.Length -gt 200) { $safe = $safe.Substring(0, 200) }
    $safe
}

# -NotifyCommand on a pause or at the end. Never fatal, never focuses anything (a command line runs in a hidden window),
# never waits more than 30 s: a script block runs in its own runspace and is abandoned on timeout. The event and message
# are sanitized (ConvertTo-NotifyText); the run folder is under -WorkDir, which refuses spaces and shell metacharacters.
function Invoke-Notify([string]$Event, [string]$Message) {
    if ($null -eq $NotifyCommand -or ($NotifyCommand -is [string] -and -not $NotifyCommand.Trim())) { return }
    $Event = ConvertTo-NotifyText $Event
    $Message = ConvertTo-NotifyText $Message
    $env:IF_VC_EVENT = $Event; $env:IF_VC_MESSAGE = $Message; $env:IF_VC_RUNDIR = [string]$RunDir
    try {
        $blockText = if ($NotifyCommand -is [scriptblock]) { $NotifyCommand.ToString() }
            elseif (([string]$NotifyCommand).Trim() -match '^\{(?s)(.*)\}$') { $Matches[1] } else { $null }
        if ($null -ne $blockText) {
            $ps = [powershell]::Create()
            $null = $ps.AddScript($blockText).AddArgument($Event).AddArgument($Message).AddArgument([string]$RunDir)
            $handle = $ps.BeginInvoke()
            if (-not $handle.AsyncWaitHandle.WaitOne(30000)) {
                $null = $ps.BeginStop($null, $null)   # abandoned: never waited on again
                Write-Step "notify script block still running after 30 s ($Event); abandoned"
                return
            }
            try {
                $null = $ps.EndInvoke($handle)
                if ($ps.Streams.Error.Count) { throw $ps.Streams.Error[0].Exception }
            } finally { $ps.Dispose() }
        } else {
            $p = Start-Process -FilePath $env:ComSpec -ArgumentList ('/d /c ' + ([string]$NotifyCommand).Trim()) -WindowStyle Hidden -PassThru
            if (-not $p.WaitForExit(30000)) { Write-Step "notify command still running after 30 s ($Event); not waiting for it"; return }
        }
        Write-Step "notified ($Event)"
    } catch {
        $e = $_.Exception; while ($e.InnerException) { $e = $e.InnerException }
        Write-Step "notify command failed ($Event): $($e.Message)"
    }
    finally { foreach ($n in 'IF_VC_EVENT', 'IF_VC_MESSAGE', 'IF_VC_RUNDIR') { Remove-Item -LiteralPath "env:$n" -ErrorAction SilentlyContinue } }
}

# SpaceEngineers2.exe is a launcher: the engine (window, logs, plugins) is its child process. Owns that child.
# -Hidden (the -hiddenWindow launch): the engine is the launcher's SpaceEngineers2 child, with or without a visible window;
# the window is never moved and no input baseline is taken (a Hidden run sends no input).
function Connect-Game($run, [switch]$NoMove, [switch]$Hidden) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $engine = $null
    while ($sw.Elapsed.TotalSeconds -lt 300 -and -not $engine) {
        foreach ($k in @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$([int]$run.launcherPid)" | Where-Object Name -like 'SpaceEngineers2*')) {
            $e = Get-Process -Id $k.ProcessId -ErrorAction SilentlyContinue
            if ($e -and $e.StartTime.ToUniversalTime().Ticks -ge [long]$run.launcherTicks -and
                ($Hidden -or ($e.MainWindowHandle -ne [IntPtr]::Zero -and [VcNative]::IsWindowVisible($e.MainWindowHandle)))) { $engine = $e }
        }
        if (-not $engine) {
            if (Test-Path -LiteralPath $StopFile) { Stop-R01 'STOP file while the game was loading' }
            if (Test-Path -LiteralPath $PauseFile) { Stop-R01 'pause file while the game was loading' }
            if (Test-CodRunning) { Stop-R01 'a cod process started while the game was loading' }
            Start-Sleep -Milliseconds 500
        }
    }
    if (-not $engine) { Stop-R01 'no engine window after 300 s' }
    $p = $engine
    $run.pid = $p.Id; $run.startTicks = $p.StartTime.ToUniversalTime().Ticks
    Save-Run $run
    Write-Step "engine pid $($p.Id)"
    if ($Hidden) { Write-Step 'hidden window: not moved, no input baseline (this run sends no input)'; return }
    # OwnerPlay leaves the owner's window where the game put it.
    if (-not $NoMove) { $null = [VcNative]::SetWindowPos($p.MainWindowHandle, [IntPtr]::Zero, 0, 0, 0, 0, 0x0001 -bor 0x0004 -bor 0x0010) }   # NOSIZE | NOZORDER | NOACTIVATE
    $cl = Get-Client $p.MainWindowHandle
    Write-Step ("window 0x{0:X} client {1}x{2} at ({3},{4})" -f $p.MainWindowHandle.ToInt64(), $cl.W, $cl.H, $cl.X, $cl.Y)
    Reset-InputBaseline
}

# The hidden watchdog, started right after the launch: it closes the owned tree on STOP, the pause file, cod, the
# deadline (plus 3 minutes) or when this driver dies.
function Start-Watchdog($run) {
    $me = Get-Process -Id $PID
    $wdArgs = ('-NoProfile -File "{0}" -Action Watchdog -RunDir "{1}" -WorkDir "{2}" -PauseFile "{3}" -DriverPid {4} -DriverTicks {5}' -f
        $PSCommandPath, $RunDir, $WorkDir, $PauseFile, $PID, $me.StartTime.ToUniversalTime().Ticks)
    $wd = Start-Process -FilePath $me.Path -WindowStyle Hidden -PassThru -ArgumentList $wdArgs
    $run.watchdogPid = $wd.Id
    Save-Run $run
    Write-Step "watchdog pid $($wd.Id); deadline $($run.deadlineUtc); STOP file $StopFile; pause file $PauseFile"
}

# =====================================================================================================================
# R01 real-input check
# =====================================================================================================================

# The age of the newest input (any source), sampled every 250 ms for $VCBusyInputWindowMs. Reads only; sends nothing.
function Measure-InputAges {
    $ages = [Collections.Generic.List[long]]::new()
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $VCBusyInputWindowMs) { $ages.Add([long][VcNative]::InputAgeMs()); Start-Sleep -Milliseconds 250 }
    $ages.Add([long][VcNative]::InputAgeMs())
    , $ages.ToArray()
}
# Running input relay or jiggler tools, by process name only.
function Get-InputToolsRunning { Get-VCInputTools @(Get-Process -ErrorAction SilentlyContinue | ForEach-Object ProcessName) }

# The step file a Hidden, Driven or R01 run uses: -StepFile, else r01.steps.json for R01 and R01Preflight; $null for Hidden
# without one (the built-in load check) and for Driven without one (refused).
function Get-RunStepFile {
    if ($StepFile) { return $StepFile }
    if ($Action -cin 'R01', 'R01Preflight') { return (Join-Path $StepsDir 'r01.steps.json') }
    $null
}

# The preflight of every Dev run (Hidden, Driven, R01). Driven also refuses while input keeps arriving: it is the only
# mode that sends input. The step file is checked whole (VisibleCheck.Steps.ps1) before anything launches.
function Test-R01Preflight([ValidateSet('Driven', 'Hidden')][string]$Mode = 'Driven') {
    $problems = [Collections.Generic.List[string]]::new()
    foreach ($p in @(Get-SafetyProblems)) { $problems.Add($p) }
    $tools = @()
    if ($Mode -ceq 'Driven') {
        $tools = @(Get-InputToolsRunning)
        $busy = Get-VCInputBusyProblem -AgesMs (Measure-InputAges) -Tools $tools
        if ($busy) { $problems.Add($busy) }
    }
    $steps = $null
    $stepPath = Get-RunStepFile
    if ($Action -ceq 'R01' -and $StepFile) { $problems.Add('-Action R01 runs r01.steps.json; use -Action Driven -StepFile <file> for another step file') }
    elseif ($stepPath) {
        try { $steps = [IO.File]::ReadAllText($stepPath) | ConvertFrom-Json } catch { $problems.Add("step file ${stepPath}: not readable JSON ($($_.Exception.Message))") }
        if ($null -ne $steps) { foreach ($sp in @(Test-VCStepFile $steps)) { $problems.Add('step file: ' + $sp) } }
    } elseif ($Mode -ceq 'Hidden') { $steps = New-VCLoadOnlySteps; $stepPath = '(built-in load check)' }
    else { $problems.Add('-StepFile (the step file to drive) missing') }
    $trading = $false
    if ($ScenarioReport) {
        try { $trading = (Get-VCProp (Get-VCProp ([IO.File]::ReadAllText($ScenarioReport) | ConvertFrom-Json) 'ledger') 'trading') -eq $true }
        catch { $problems.Add("-ScenarioReport ${ScenarioReport}: not readable JSON ($($_.Exception.Message))") }
    }
    $installation = $null; $identity = $null
    try {
        $installation = Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir
        $identity = Get-SE2PreparedIdentity (Get-SE2BuildInfo -Installation $installation)
    } catch { $problems.Add('game: ' + $_.Exception.Message) }
    if (-not $LedgerBuildManifest -or -not (Test-Path -LiteralPath $LedgerBuildManifest -PathType Leaf)) { $problems.Add('-LedgerBuildManifest (ledger-build-info.json) missing') }
    if (-not $LedgerSource) { $problems.Add('-LedgerSource (the 40-hex revision the manifest was built from) missing') }
    if ($identity -and $LedgerBuildManifest -and $LedgerSource -and (Test-Path -LiteralPath $LedgerBuildManifest -PathType Leaf)) {
        $probeDir = Join-Path $WorkDir ('preflight-' + [Guid]::NewGuid().ToString('N'))
        try {
            $null = New-Item -ItemType Directory -Path $probeDir -Force
            $null = Copy-SE2LedgerSmokeBuild -ManifestPath $LedgerBuildManifest -ExpectedSource $LedgerSource -GameIdentity $identity -Destination $probeDir
        } catch { $problems.Add('Dev build: ' + $_.Exception.Message) }
        finally { Remove-Item -LiteralPath $probeDir -Recurse -Force -ErrorAction SilentlyContinue }
    }
    if (-not $SeedSave -or -not (Test-Path -LiteralPath $SeedSave -PathType Container)) { $problems.Add('-SeedSave (the seed save folder, for R01 the VisibleSeed saves\visible-seed) missing') }
    elseif (@(Get-ChildItem -LiteralPath $SeedSave -Recurse -Force -File).Count -eq 0) { $problems.Add('-SeedSave is empty') }
    [pscustomobject]@{ Problems = @($problems); Installation = $installation; Identity = $identity; FreeRamGB = [Math]::Round((Get-FreeRamGB), 1)
        OwnerNewestWrite = Get-NewestOwnerWrite; InputTools = ($tools -join ', '); Steps = $steps; StepFile = $stepPath; ScenarioTrading = $trading }
}

# The generic pre-launch hold hook, right before every launch (Hidden, Driven, R01, OwnerPlay): when -PrelaunchHold exists
# it runs in a hidden child PowerShell (this one's executable) for at most $PrelaunchHoldSeconds; a non-zero exit code or
# a timeout refuses the launch like any preflight problem. Absent: the launch goes on. None is installed by default.
$script:PrelaunchHoldSeconds = 60
function Start-HoldProcess {
    $env:IF_VC_ACTION = $Action
    try {
        Start-Process -FilePath (Get-Process -Id $PID).Path -WindowStyle Hidden -PassThru `
            -ArgumentList ('-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}"' -f $PrelaunchHold)
    } finally { Remove-Item -LiteralPath env:IF_VC_ACTION -ErrorAction SilentlyContinue }
}

# -HoldPollMinutes: the same hook again while the game is up. Never blocks the run, never fatal, never touches the game:
# it only warns. Update-HoldPoll is called from the run's wait loops and does nothing until Start-HoldPoll.
$script:HoldPoll = $null
function Start-HoldPoll {
    if ($HoldPollMinutes -le 0) { return }
    if (-not $PrelaunchHold -or -not (Test-Path -LiteralPath $PrelaunchHold -PathType Leaf)) { Write-Step 'no pre-launch hold hook: -HoldPollMinutes does nothing'; return }
    $script:HoldPoll = @{ due = [DateTime]::UtcNow.AddMinutes($HoldPollMinutes); process = $null; started = $null }
}
function Write-HoldWarning([string]$Text) {
    Write-Step "WARNING: $Text; the game is left running"
    Invoke-Notify 'warning' $Text
}
function Update-HoldPoll {
    $poll = $script:HoldPoll
    if (-not $poll) { return }
    try {
        $now = [DateTime]::UtcNow
        if (-not $poll.process) {
            if ($now -lt $poll.due) { return }
            $poll.due = $now.AddMinutes($HoldPollMinutes)
            $poll.process = Start-HoldProcess
            $null = $poll.process.Handle
            $poll.started = $now
        } elseif ($poll.process.HasExited) {
            $code = $poll.process.ExitCode
            $poll.process = $null
            if ($code -eq 3) { Write-HoldWarning 'hold check: meeting now or soon (exit code 3)' }
            elseif ($code -ne 0) { Write-HoldWarning "hold check failed (exit code $code)" }
        } elseif (($now - $poll.started).TotalSeconds -ge $script:PrelaunchHoldSeconds) {
            Stop-HoldProcess
            Write-HoldWarning "hold check did not finish within $($script:PrelaunchHoldSeconds) s"
        }
    } catch {
        $poll.process = $null
        Write-Step "hold check could not run: $($_.Exception.Message)"
    }
}
function Stop-HoldProcess {
    if (-not $script:HoldPoll -or -not $script:HoldPoll.process) { return }
    try { if (-not $script:HoldPoll.process.HasExited) { Stop-ProcessTree $script:HoldPoll.process.Id } } catch { }
    $script:HoldPoll.process = $null
}
function Stop-HoldPoll { Stop-HoldProcess; $script:HoldPoll = $null }

function Invoke-PrelaunchHold {
    if (-not $PrelaunchHold -or -not (Test-Path -LiteralPath $PrelaunchHold -PathType Leaf)) { Write-Step 'no pre-launch hold hook' ; return }
    if ($PrelaunchHold.Contains('"')) { Fail "the pre-launch hold hook path has a quote: $PrelaunchHold" }
    try { $hold = Start-HoldProcess }
    catch { Fail ('the pre-launch hold hook could not be started ({0}): {1}' -f $_.Exception.Message, $PrelaunchHold) }
    if (-not $hold) { Fail ('the pre-launch hold hook could not be started: ' + $PrelaunchHold) }
    $null = $hold.Handle   # keeps the exit code readable once it has exited
    if (-not $hold.WaitForExit($script:PrelaunchHoldSeconds * 1000)) {
        try { Stop-ProcessTree $hold.Id } catch { }
        Fail ('the pre-launch hold hook did not finish within {0} s: {1}' -f $script:PrelaunchHoldSeconds, $PrelaunchHold)
    }
    $hold.WaitForExit()
    if ($hold.ExitCode -ne 0) { Fail ('the pre-launch hold hook refused the launch (exit code {0}): {1}' -f $hold.ExitCode, $PrelaunchHold) }
    Write-Step "pre-launch hold hook passed: $PrelaunchHold"
}

$script:R = $null

function Write-R01([string]$Text) { Write-Step $Text }
function Stop-R01([string]$Why) { throw ('VC-ABORT: ' + $Why) }
# Human input, a lost foreground or another window on top: stop sending and pause (the step runner writes PAUSED).
function Suspend-R01([string]$Why) { throw ('VC-PAUSE: ' + $Why) }

# Stop conditions checked before every input and while waiting.
function Assert-R01Running {
    if (Test-Path -LiteralPath $StopFile) { Stop-R01 'STOP file' }
    if (Test-Path -LiteralPath $PauseFile) { Stop-R01 ('pause file ' + $PauseFile) }
    if (Test-CodRunning) { Stop-R01 'a cod process started' }
    if ([DateTime]::UtcNow.Ticks -gt [long]$script:R.run.deadlineTicks) { Stop-R01 'deadline passed' }
    if (-not (Get-OwnedProcess $script:R.run)) { Stop-R01 'the game exited' }
    # Hidden only: the read-only focus monitor saw the game in the foreground. Fails the run (outcome 1), no focus tricks.
    if ($script:FocusWatch -and $script:FocusWatch.LiveOwnedSamples -gt 0) { throw 'VC-FOCUS: the game took the foreground (focus monitor)' }
    Update-HoldPoll
}
$script:FocusWatch = $null

function Get-R01Window {
    $p = Get-OwnedProcess $script:R.run
    if (-not $p) { Stop-R01 'the game exited' }
    $p.Refresh()
    $p.MainWindowHandle
}

# Any input since the driver's own last one is someone else's. The cursor counts only while the panel is open (the game
# recentres a captured cursor otherwise); the tick counts always.
function Assert-R01NoHumanInput {
    $c = Get-Cursor
    $last = [long][VcNative]::LastInput()
    $cursor = if ($script:R.panelOpen) { [int[]]@($c.X, $c.Y) } else { $null }
    $cause = Get-VCHumanInputCause -ArmedLastInput ([long]$script:Sent.tick) -LastInput $last -ArmedCursor $script:Sent.cursor `
        -Cursor $cursor -ToleranceMs $script:VCDriverInputToleranceMs
    if ($cause) {
        $null = Write-R01InputDiagnostics $cause $last $c
        Suspend-R01 ('human keyboard or mouse input ({0}: last input tick {1} is {2} ms after the driver''s last-send tick {3} ({4}); cursor ({5},{6}), driver left it at ({7}))' -f
            $cause.Cause, $last, $cause.TickDeltaMs, $script:Sent.tick, $script:Sent.what, $c.X, $c.Y, (@($script:Sent.cursor) -join ','))
    }
}

# Pause diagnostics, to tell the game or the driver from a person or a relay tool: the input tick against the driver's own
# last stamp, what the driver sent last and how long ago, the cursor against where the driver left it, the foreground.
function Write-R01InputDiagnostics($Cause, [long]$LastInput, $Cursor) {
    $fg = [VcNative]::GetForegroundWindow(); $fgPid = 0u; $null = [VcNative]::GetWindowThreadProcessId($fg, [ref]$fgPid)
    $now = [long][VcNative]::Now()
    $since = $now - [long]$script:Sent.sentAtTick; if ($since -lt 0) { $since += 4294967296 }
    $d = [ordered]@{ utc = [DateTime]::UtcNow.ToString('o'); cause = $Cause.Cause; lastInputTick = $LastInput; driverLastSendTick = [long]$script:Sent.tick
        tickDeltaMs = $Cause.TickDeltaMs; driverLastSent = $script:Sent.what; msSinceDriverSent = $since; nowTick = $now; inputAgeMs = [long][VcNative]::InputAgeMs()
        cursor = @($Cursor.X, $Cursor.Y); driverCursor = @($script:Sent.cursor); cursorMoved = $Cause.CursorMoved; panelOpen = [bool]$script:R.panelOpen
        foregroundIsGame = ([int]$fgPid -eq [int]$script:R.run.pid); inputTools = (@(Get-InputToolsRunning) -join ', ') }
    try { Add-Content -LiteralPath (Join-Path $RunDir 'pauses.jsonl') -Value ($d | ConvertTo-Json -Compress) } catch { }
    Write-R01 ('input diagnostics: ' + ($d | ConvertTo-Json -Compress))
    $d
}

# The per-input guard (Send-GuardedInput runs it right before every SendInput and cursor move).
function Assert-R01InputGuard($Inputs, $CursorTo) {
    Assert-R01Running
    $h = Get-R01Window
    $fg = [VcNative]::GetForegroundWindow()
    $fgPid = 0u; $null = [VcNative]::GetWindowThreadProcessId($fg, [ref]$fgPid)
    if ($h -eq [IntPtr]::Zero -or $fg -ne $h -or [int]$fgPid -ne [int]$script:R.run.pid) { Suspend-R01 'the game window lost the foreground' }
    if ([VcNative]::IsIconic($h)) { Suspend-R01 'the game window is minimized' }
    Assert-R01NoHumanInput
    if (@($Inputs | Where-Object { [VcNative]::IsClickOrWheel($_) }).Count) {
        $c = Get-Cursor
        $root = [VcNative]::RootAt($c.X, $c.Y)
        if (-not (Test-VCOwnedRoot $root.ToInt64() $h.ToInt64())) { Suspend-R01 ('another window is under the click point ({0},{1})' -f $c.X, $c.Y) }
    }
}

# Between actions and while waiting: the stop conditions, no human input, the game in the foreground. The driver never
# takes the foreground back itself: a lost foreground pauses, and the resume asks the owner to click the title bar.
function Assert-R01Guard {
    Assert-R01Running
    $h = Get-R01Window
    Assert-R01NoHumanInput
    if ([VcNative]::GetForegroundWindow() -ne $h) { Suspend-R01 'the game window lost the foreground' }
    if ([VcNative]::IsIconic($h)) { Suspend-R01 'the game window is minimized' }
    $h
}

# The game window is in front, not minimized, and its process is the owned engine.
function Test-R01InFront {
    $h = Get-R01Window
    $fg = [VcNative]::GetForegroundWindow()
    $fgPid = 0u; $null = [VcNative]::GetWindowThreadProcessId($fg, [ref]$fgPid)
    $h -ne [IntPtr]::Zero -and $fg -eq $h -and [int]$fgPid -eq [int]$script:R.run.pid -and -not [VcNative]::IsIconic($h)
}

# At the start and after every resume: never takes the foreground. When the game is not in front it writes "click the SE2
# title bar once" into PAUSED and actions.log, then waits for the game in front plus $VCReadyQuietMs without any input,
# removes that PAUSED itself (the owner never deletes it) and only then takes the input baseline.
function Wait-R01Ready([string]$When) {
    $paused = Join-Path $RunDir 'PAUSED'
    $asked = $false; $toldQuiet = $false
    while ($true) {
        Assert-R01Running
        $front = Test-R01InFront
        if ($front -and [VcNative]::InputAgeMs() -ge $script:VCReadyQuietMs) { break }
        if (-not $front -and -not $asked) {
            $asked = $true
            $text = ('{0:o} {1}: the game is not in front. Click the SE2 title bar once, then keep hands off the keyboard and mouse for {2} s. ' +
                'This file goes away by itself: do not delete it. Create {3} to stop.') -f [DateTime]::UtcNow, $When, ($script:VCReadyQuietMs / 1000), $StopFile
            Set-Content -LiteralPath $paused -Value $text
            Write-R01 "PAUSED ($When): click the SE2 title bar once; the run goes on by itself once the game is in front and input has been quiet for $($script:VCReadyQuietMs / 1000) s"
            Invoke-Notify 'pause' "$When`: click the SE2 title bar once"
        }
        if ($front -and -not $toldQuiet) { $toldQuiet = $true; Write-R01 "$When`: the game is in front; waiting for $($script:VCReadyQuietMs / 1000) s without input" }
        Start-Sleep -Milliseconds 250
    }
    if ($asked) { Remove-Item -LiteralPath $paused -Force -ErrorAction SilentlyContinue }
    Reset-InputBaseline
    Write-R01 "ready ($When): the game is in front, no input for $($script:VCReadyQuietMs / 1000) s; input baseline taken"
}

# After an action: confirm the only input since was the driver's own (else pause). Never re-arms on its own.
function Confirm-R01Armed { Assert-R01NoHumanInput }

# Writes PAUSED and waits for the owner to delete it, once. Then Wait-R01Ready (never a focus call): if the game is not in
# front it asks for one title-bar click in a PAUSED it removes itself, and takes the new input baseline after 5 s quiet.
function Enter-R01Pause([string]$Why) {
    $paused = Join-Path $RunDir 'PAUSED'
    Set-Content -LiteralPath $paused -Value (('{0:o} {1}. Delete this file to resume. If the game is not in front after that, a second PAUSED ' +
        'appears asking you to click the SE2 title bar once: click it, and do NOT delete that second file (it goes away by itself after 5 s ' +
        'without input). Create {2} to stop.') -f [DateTime]::UtcNow, $Why, $StopFile)
    Write-R01 "PAUSED: $Why (delete $paused to resume)"
    Invoke-Notify 'pause' $Why
    while (Test-Path -LiteralPath $paused) { Assert-R01Running; Start-Sleep -Seconds 1 }
    Write-R01 'PAUSED deleted by the owner'
    Wait-R01Ready 'resume'
    Write-R01 'resumed by the owner'
}
function Get-R01PauseReason($ErrorRecord) {
    $m = $ErrorRecord.Exception.Message
    if ($m.StartsWith('VC-PAUSE: ')) { return $m.Substring(10) }
    $null
}

# Runs a body that only reads or waits; a pause simply runs it again.
function Invoke-R01Paused([scriptblock]$Body) {
    for ($i = 0; $i -le 3; $i++) {
        try { return (& $Body) }
        catch {
            $why = Get-R01PauseReason $_
            if ($null -eq $why) { throw }
            Enter-R01Pause $why
        }
    }
    Stop-R01 'paused too often'
}

function Read-R01State {
    $path = Join-Path $RunDir 'visible-state.json'
    try {
        if (-not (Test-Path -LiteralPath $path)) { return $null }
        $text = [IO.File]::ReadAllText($path)
        $s = $text | ConvertFrom-Json
        $script:R.lastText = $text
        return $s
    } catch { return $null }
}

# Waits for a FRESH state (a newer seq) that satisfies $Until; $null on timeout. Guards run every poll. -Loading (the world
# load, before any input and before the input baseline): only the stop conditions, so the owner may use the PC meanwhile.
function Wait-R01State([scriptblock]$Until, [int]$Seconds, [string]$What, [switch]$Loading) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $last = $null
    while ($sw.Elapsed.TotalSeconds -lt $Seconds) {
        if ($Loading -or $script:R.noInput) { Assert-R01Running } else { $null = Assert-R01Guard }
        $s = Read-R01State
        if ($s -and (Test-VCStateUsable $s) -and [long]$s.seq -gt $script:R.seq) {
            $script:R.seq = [long]$s.seq
            $script:R.last = $s
            $open = ([string](Get-VCProp $s.ui 'panel') -ceq 'Open')
            if ($open -ne $script:R.panelOpen) {
                # The game captures or releases the cursor with the panel: the cursor baseline follows (the tick does not).
                $c = Get-Cursor
                $script:Sent.cursor = @($c.X, $c.Y)
                $script:R.panelOpen = $open
            }
            $last = $s
            if (& $Until $s) { return $s }
        }
        Start-Sleep -Milliseconds 400
    }
    Write-R01 "timed out after $Seconds s waiting for: $What"
    $script:R.lastTimeout = $last
    return $null
}

function Get-R01Fresh([string]$What = 'a fresh state') {
    $s = Wait-R01State { param($x) $true } 20 $What
    if (-not $s) { Stop-R01 'the probe stopped publishing visible-state.json' }
    $s
}

function Save-R01Evidence([string]$Label) {
    if ($script:R.lastText) {
        $script:R.evidenceIndex++
        Set-Content -LiteralPath (Join-Path $RunDir ('evidence\{0:D2}-{1}.json' -f $script:R.evidenceIndex, $Label)) -Value $script:R.lastText -Encoding utf8
    }
}

function Get-R01ClientPoint($Box, $State) {
    $h = Get-R01Window
    $cl = Get-Client $h
    $client = @(Get-VCProp $State.ui 'client')
    $pt = Get-VCClientPoint -Box @($Box | ForEach-Object { [double]$_ }) -ClientDip @($client | ForEach-Object { [double]$_ }) -ClientPxW $cl.W -ClientPxH $cl.H
    if (-not $pt.Ok) { return $null }
    [pscustomobject]@{ X = $cl.X + $pt.X; Y = $cl.Y + $pt.Y }
}

# Wheel over the tab's scroll viewer until the control is inside its viewport.
function Show-R01Control([string]$ControlName) {
    for ($i = 0; $i -lt 14; $i++) {
        $s = Get-R01Fresh "$ControlName position"
        $c = Get-VCControl $s $ControlName
        $scroll = Get-VCProp $s.ui 'scroll'
        $dir = Get-VCScrollDirection $c $scroll
        if ($dir -eq 0) { return $s }
        $pt = Get-R01ClientPoint @(Get-VCProp $scroll 'box') $s
        if (-not $pt) { return $s }
        $null = Assert-R01Guard
        Send-MoveTo $pt
        Send-WheelNotches ($dir * 2)
        Start-Sleep -Milliseconds 250
        Confirm-R01Armed
    }
    Get-R01Fresh "$ControlName position"
}

# Clicks an allowlisted control at the box the panel reports. $Commit (a committing click: Confirm, Apply, a checkbox)
# is recorded the moment the button goes down, so a later pause waits on its result instead of clicking again.
function Invoke-R01Click([string]$ControlName, [hashtable]$Commit = $null) {
    if (-not (Test-VCClickName $ControlName)) { throw "not an allowlisted control: $ControlName" }
    $s = Show-R01Control $ControlName
    $c = Get-VCControl $s $ControlName
    if (-not (Test-VCClickable $c)) { return $false }
    $pt = Get-R01ClientPoint @(Get-VCProp $c 'box') $s
    if (-not $pt) { Write-R01 "no client point for $ControlName"; return $false }
    $null = Assert-R01Guard
    Send-MoveTo $pt
    Send-LeftClick { if ($Commit) { $Commit.What = $ControlName; $script:R.commit = $Commit } }
    Start-Sleep -Milliseconds 200
    if ($ControlName -ceq 'IfLedgerClose') { $script:R.panelOpen = $false }   # the game takes the cursor back
    Confirm-R01Armed
    Write-R01 "click $ControlName at ($($pt.X),$($pt.Y))$(if ($Commit) { ' (commits)' })"
    $true
}

function Invoke-R01Tab([string]$Header) {
    if ($Header -cnotin 'Ledger', 'Exchange', 'Diagnostics', 'Settings') { throw "unknown tab $Header" }
    $s = Get-R01Fresh 'tabs'
    if ([string](Get-VCProp $s.ui 'openTab') -ceq $Header) { return $true }
    $t = Get-VCTab $s $Header
    if (-not $t -or (Get-VCProp $t 'enabled') -ne $true) { Write-R01 "tab $Header not available"; return $false }
    $pt = Get-R01ClientPoint @(Get-VCProp $t 'box') $s
    if (-not $pt) { return $false }
    $null = Assert-R01Guard
    Send-MoveTo $pt; Send-LeftClick
    Start-Sleep -Milliseconds 200
    Confirm-R01Armed
    Write-R01 "tab $Header"
    [bool](Wait-R01State { param($x) [string](Get-VCProp $x.ui 'openTab') -ceq $Header } 10 "tab $Header open")
}

# Enter, Up and Down move or press whatever has the keyboard focus, and after a committing click that is the button
# itself: they are sent only by Select-R01Combo while its popup reads open (-ComboOpen), never by a step file.
function Send-R01Chord([string]$Chord, [switch]$ComboOpen) {
    if ($script:VCComboOnlyChords -ccontains $Chord -and -not $ComboOpen) { throw "refused: $Chord is sent only inside an open combo" }
    $null = Assert-R01Guard
    Send-Chord $Chord
    Start-Sleep -Milliseconds 150
    Confirm-R01Armed
    Write-R01 "keys $Chord"
}

# Picks a combo item with real input: open it with a click, then click the item when the popup reports its box, else
# move the keyboard focus with Down/Up and press Enter. The panel's own SelectedIndex is the verdict.
function Select-R01Combo([string]$ControlName, [int]$Index) {
    for ($attempt = 0; $attempt -lt 3; $attempt++) {
        $s = Show-R01Control $ControlName
        $c = Get-VCControl $s $ControlName
        if ($null -eq $c) { return $false }
        if ([int](Get-VCProp $c 'selectedIndex') -eq $Index) { return $true }
        if (-not (Invoke-R01Click $ControlName)) { return $false }
        $open = Wait-R01State { param($x) (Get-VCProp (Get-VCControl $x $ControlName) 'open') -eq $true } 8 "$ControlName open"
        if (-not $open) { continue }
        $oc = Get-VCControl $open $ControlName
        $boxes = @(Get-VCProp $oc 'itemBoxes')
        $itemBox = if ($Index -lt $boxes.Count) { $boxes[$Index] } else { $null }
        $pt = if ($null -ne $itemBox) { Get-R01ClientPoint @($itemBox) $open } else { $null }
        if ($pt) {
            $null = Assert-R01Guard
            Send-MoveTo $pt; Send-LeftClick
            Start-Sleep -Milliseconds 200
            Confirm-R01Armed
            Write-R01 "click $ControlName item $Index at ($($pt.X),$($pt.Y))"
        } else {
            $from = [int](Get-VCProp $oc 'selectedIndex')
            $presses = if ($from -lt 0) { $Index + 1 } else { $Index - $from }
            $key = if ($presses -ge 0) { 'Down' } else { 'Up' }
            for ($i = 0; $i -lt [Math]::Abs($presses); $i++) { Send-R01Chord $key -ComboOpen }
            Send-R01Chord 'Enter' -ComboOpen
        }
        if (Wait-R01State { param($x) [int](Get-VCProp (Get-VCControl $x $ControlName) 'selectedIndex') -eq $Index -and
                (Get-VCProp (Get-VCControl $x $ControlName) 'open') -ne $true } 8 "$ControlName item $Index") { return $true }
    }
    $false
}

function Set-R01Quantity([long]$Units) {
    $digits = [string]$Units
    for ($attempt = 0; $attempt -lt 3; $attempt++) {
        if (-not (Invoke-R01Click 'IfPanelExchangeQuantity')) { return $false }
        Send-R01Chord 'Ctrl+A'
        $null = Assert-R01Guard
        Send-Digits $digits
        Start-Sleep -Milliseconds 150
        Confirm-R01Armed
        Write-R01 "typed $digits"
        if (Wait-R01State { param($x) [string](Get-VCProp (Get-VCControl $x 'IfPanelExchangeQuantity') 'text') -ceq $digits } 6 'quantity text') { return $true }
    }
    $false
}

function Get-R01SettingsTrading {
    $path = Join-Path $RunDir 'appdata\IndustrialFrontier\settings.json'
    if (-not (Test-Path -LiteralPath $path)) { return $false }
    try { $j = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json } catch { return $null }
    $v = Get-VCProp $j 'IFExchangeTrading'
    if ($null -eq $v) { return $false }
    [bool]$v
}

# A Dev request (visible-request.json, strict JSON): Seq, Op, Units, plus Target (teleport) or From and To (move-items)
# only when given, so the R01 requests stay byte for byte as before. The probe answers in server.lastRequestSeq.
function Send-R01Request([string]$Op, [long]$Units = 0, [string]$Target = '', [string]$From = '', [string]$To = '') {
    $script:R.requestSeq++
    $script:R.vars['requestSeq'] = [long]$script:R.requestSeq
    $request = [ordered]@{ Seq = $script:R.requestSeq; Op = $Op; Units = $Units }
    if ($Target) { $request.Target = $Target }
    if ($From) { $request.From = $From }
    if ($To) { $request.To = $To }
    $body = $request | ConvertTo-Json -Compress
    $tmp = Join-Path $RunDir 'visible-request.json.tmp'
    Set-Content -LiteralPath $tmp -Value $body -NoNewline -Encoding ascii
    # A world-changing request commits once its file is out (the engine decides which ops do, never the step file): a
    # pause after this waits on lastRequestSeq and never sends it again, so items are never moved twice.
    if ($script:VCStepCommittingRequestOps -ccontains $Op) {
        $script:R.commit = @{ Kind = 'request'; What = "request $($script:R.requestSeq) ($Op)"; Seq = [long]$script:R.requestSeq; Op = $Op
            Left = [int]$script:R.actionsLeft; StepDef = $script:R.stepDef }
    }
    Move-Item -LiteralPath $tmp -Destination (Join-Path $RunDir 'visible-request.json') -Force
    Write-R01 "request $body"
    $seq = $script:R.requestSeq
    Wait-R01State { param($x) [long](Get-VCProp $x.server 'lastRequestSeq') -eq $seq } 20 "request $seq handled"
}

function Add-R01Verdict([string]$Step, [string]$How, $Verdict) {
    $row = [ordered]@{ step = $Step; pass = [bool]$Verdict.Pass; detail = $Verdict.Detail; verifiedBy = $How; utc = [DateTime]::UtcNow.ToString('o') }
    $script:R.verdicts.Add([pscustomobject]$row)
    Save-R01Evidence $Step
    Write-R01 ('{0} {1}: {2}' -f $(if ($Verdict.Pass) { 'PASS' } else { 'FAIL' }), $Step, $Verdict.Detail)
    $script:R.verdicts | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $RunDir 'verdicts.json') -Encoding utf8
}

# The sell step's verdict: the trade plus the bid drop; remembers the post-sale state for bid-recovers.
function Get-R01SellVerdict($Before, $After, $TradeVerdict) {
    if (-not $TradeVerdict.Pass) { return $TradeVerdict }
    $script:R.afterSell = $After
    $script:R.snaps['afterSell'] = $After   # step files compare with it as snap:afterSell
    $drop = Test-VCBidDroppedVerdict $Before $After $script:VCFoundry
    New-VCVerdict $drop.Pass ($TradeVerdict.Detail + '; ' + $drop.Detail)
}

# After a pause that came once a committing click had gone down: wait on that click's result, never click again.
function Resume-R01Commit($Commit) {
    $note = " (resumed after a pause; $($Commit.What) not clicked again)"
    switch ($Commit.Kind) {
        'request' {
            $note = " (resumed after a pause; $($Commit.What) not sent again)"
            $seq = [long]$Commit.Seq
            $handled = Wait-R01State { param($x) [long](Get-VCProp $x.server 'lastRequestSeq') -ge $seq } 30 "request $seq handled (resumed)"
            if (-not $handled) { return New-VCVerdict $false ("$($Commit.What) went out before the pause and was not handled within 30 s of resuming" + $note) }
            if ([int]$Commit.Left -gt 0) { return New-VCVerdict $false ("$($Commit.What) was handled, but the step's $($Commit.Left) later action(s) were not run after the pause" + $note) }
            $stepDef = $Commit.StepDef
            if ($null -eq $stepDef -or -not (Test-VCStepHas $stepDef 'pass')) { return New-VCVerdict $true ("$($Commit.What) handled" + $note) }
            $stepPass = (Get-VCStepRaw $stepDef 'pass').Value
            $waitFor = Get-VCStepTimeout $stepDef (New-StepContext $handled)
            $judgedOn = if ($waitFor -gt 0) { Wait-R01State { param($x) (Test-VCConditions $stepPass (New-StepContext $x)).Pass } $waitFor 'the step pass conditions (resumed)' } else { $null }
            if (-not $judgedOn) { $judgedOn = Get-R01Fresh 'the state to judge the resumed step on' }
            $v = Test-VCConditions $stepPass (New-StepContext $judgedOn)
            return New-VCVerdict $v.Pass ([string]$v.Detail + $note)
        }
        'receipt' {
            $now = Get-R01Fresh 'receipts after the pause'
            $count = [int](Get-VCProp $now.server 'receiptCount')
            if ($count -gt [int]$Commit.Count) {
                return New-VCVerdict $false ("Confirm went down before the pause and a receipt landed during it (receipts {0} -> {1}); not repeated and not judged as a clean real-input trade" -f $Commit.Count, $count)
            }
            $after = Wait-R01State { param($x) [int](Get-VCProp $x.server 'receiptCount') -gt [int]$Commit.Count } 45 'a new receipt (resumed)'
            if (-not $after) { return New-VCVerdict $false ('Confirm went down before the pause; no receipt within 45 s of resuming' + $note) }
            $after = Get-R01Fresh 'after the receipt'
            $v = Test-VCTradeVerdict $Commit.Before $after $Commit.Station $Commit.Side $Commit.Units
            if ($Commit.Side -ceq 'Sell') { $v = Get-R01SellVerdict $Commit.Before $after $v }
            return New-VCVerdict $v.Pass ($v.Detail + $note)
        }
        'setup' {
            $o = Wait-R01State { param($x) (Test-VCSetUpVerdict $x).Pass } 30 'Exchange set up (resumed)'
            $v = Test-VCSetUpVerdict $(if ($o) { $o } else { Get-R01Fresh })
            return New-VCVerdict $v.Pass ($v.Detail + $note)
        }
        'bind' {
            $o = Wait-R01State { param($x) (Test-VCBindVerdict $x $Commit.Station).Pass } 30 "$($Commit.Station) bound (resumed)"
            $s = if ($o) { $o } else { Get-R01Fresh }
            $v = if ($Commit.Both) { Test-VCBothBoundVerdict $s } else { Test-VCBindVerdict $s $Commit.Station }
            return New-VCVerdict $v.Pass ($v.Detail + $note)
        }
        'trading' {
            $o = Wait-R01State { param($x) (Test-VCTradingVerdict $x $Commit.Expected (Get-R01SettingsTrading)).Pass } 15 'trading setting (resumed)'
            $v = Test-VCTradingVerdict $(if ($o) { $o } else { Get-R01Fresh }) $Commit.Expected (Get-R01SettingsTrading)
            return New-VCVerdict $v.Pass ($v.Detail + $note)
        }
        'untested' {
            $o = Wait-R01State { param($x) (Get-VCProp (Get-VCControl $x 'IfPanelAllowUntested') 'checked') -eq $Commit.Expected -and
                (-not $Commit.Expected -or (Get-VCProp $x.server 'commandsPaused') -eq $false) } 15 'untested setting (resumed)'
            return New-VCVerdict ([bool]$o) ('allow-untested checkbox ' + $(if ($o) { 'as expected' } else { 'not as expected' }) + $note)
        }
    }
    New-VCVerdict $false ("unknown commit kind '$($Commit.Kind)'" + $note)
}

# One step: the body returns a verdict. A pause before any committing click redoes it (at most 3 times) from fresh
# state; a pause after one never redoes it: the step resumes by waiting on that click's result.
function Invoke-R01Step([string]$Step, [string]$How, [scriptblock]$Body) {
    Write-R01 "---- $Step"
    for ($redo = 0; $redo -le 3; $redo++) {
        $script:R.commit = $null
        try {
            $v = & $Body
            Add-R01Verdict $Step $How $v
            return [bool]$v.Pass
        } catch {
            $why = Get-R01PauseReason $_
            if ($null -eq $why) { throw }
            $commit = $script:R.commit
            Enter-R01Pause $why
            $next = Get-VCPauseOutcome $commit $redo 3
            if ($next -ceq 'resume') {
                Write-R01 "'$($commit.What)' had gone down before the pause: waiting on its result, never clicking it again"
                $v = Invoke-R01Paused { Resume-R01Commit $commit }
                Add-R01Verdict $Step $How $v
                return [bool]$v.Pass
            }
            if ($next -ceq 'fail') { break }
            Write-R01 'nothing committed yet: redoing the step from fresh state'
        }
    }
    Add-R01Verdict $Step $How (New-VCVerdict $false 'paused too often')
    $false
}

function Invoke-R01Bind([string]$Station, [string]$StationPrefix, [bool]$Both) {
    if (-not (Invoke-R01Tab 'Exchange')) { return New-VCVerdict $false 'Exchange tab' }
    $s = Wait-R01State { param($x) Test-VCClickable (Get-VCControl $x 'IfPanelExchangeBindStation') } 20 'bind station list'
    if (-not $s) { return New-VCVerdict $false 'bind station list not shown' }
    $index = Find-VCItemIndex @(Get-VCProp (Get-VCControl $s 'IfPanelExchangeBindStation') 'items') $StationPrefix
    if ($index -lt 0) { return New-VCVerdict $false "no single bind station item '$StationPrefix'" }
    if (-not (Select-R01Combo 'IfPanelExchangeBindStation' $index)) { return New-VCVerdict $false 'could not select the bind station' }
    # The candidate row whose distance is the probe's measured character-to-port distance, once eligible (the host's
    # conveyor settle window can take a minute). Refresh list when the row is missing.
    $candidate = -1; $sw = [Diagnostics.Stopwatch]::StartNew(); $lastRefresh = 0; $items = @()
    while ($sw.Elapsed.TotalSeconds -lt 150) {
        $s = Get-R01Fresh 'bind candidates'
        $meters = Get-VCProp (Get-VCPort $s $Station) 'fromCharacterMeters'
        $items = @(Get-VCProp (Get-VCControl $s 'IfPanelExchangeBindCandidate') 'items')
        $candidate = if ($null -ne $meters) { Find-VCCandidateIndex $items ([double]$meters) } else { -1 }
        if ($candidate -ge 0 -or $candidate -eq -2) { break }
        if ($candidate -eq -1 -and $sw.Elapsed.TotalSeconds - $lastRefresh -gt 20) {
            $lastRefresh = $sw.Elapsed.TotalSeconds
            $null = Invoke-R01Click 'IfPanelExchangeRefreshBind'
        }
        Start-Sleep -Seconds 2
    }
    if ($candidate -lt 0) { return New-VCVerdict $false ("no eligible candidate row for the {0} port (code {1}; rows: {2})" -f $Station, $candidate, ($items -join ' | ')) }
    if (-not (Select-R01Combo 'IfPanelExchangeBindCandidate' $candidate)) { return New-VCVerdict $false 'could not select the candidate' }
    if (-not (Wait-R01State { param($x) Test-VCClickable (Get-VCControl $x 'IfPanelExchangeBind') } 10 'Bind port enabled')) { return New-VCVerdict $false 'Bind port not enabled' }
    # Bind port only offers the binding (OfferBind); Apply commits it (ApplyBind).
    if (-not (Invoke-R01Click 'IfPanelExchangeBind')) { return New-VCVerdict $false 'Bind port click' }
    if (-not (Wait-R01State { param($x) Test-VCClickable (Get-VCControl $x 'IfPanelExchangeApplyBind') } 10 'Apply shown')) { return New-VCVerdict $false 'Apply not shown' }
    if (-not (Invoke-R01Click 'IfPanelExchangeApplyBind' @{ Kind = 'bind'; Station = $Station; Both = $Both })) { return New-VCVerdict $false 'Apply click' }
    $after = Wait-R01State { param($x) (Test-VCBindVerdict $x $Station).Pass } 30 "$Station bound"
    if (-not $after) { return Test-VCBindVerdict (Get-R01Fresh) $Station }
    Test-VCBindVerdict $after $Station
}

# One panel order: station, side, quantity, Preview, Confirm. Returns @{ Before; After; Verdict }.
function Invoke-R01Trade([string]$Station, [string]$StationPrefix, [string]$Side, [long]$Units) {
    $fail = { param($why) [pscustomobject]@{ Before = $null; After = $null; Verdict = (New-VCVerdict $false $why) } }
    if (-not (Invoke-R01Tab 'Exchange')) { return & $fail 'Exchange tab' }
    # The port must read Isolated before a trade (the host refuses a shared port).
    $null = Wait-R01State { param($x) [string](Get-VCProp (Get-VCPort $x $Station) 'writers') -ceq 'Isolated' } 90 "$Station port Isolated"
    $s = Wait-R01State { param($x) Test-VCClickable (Get-VCControl $x 'IfPanelExchangeStation') } 15 'order station list'
    if (-not $s) { return & $fail 'order station list not shown' }
    $index = Find-VCItemIndex @(Get-VCProp (Get-VCControl $s 'IfPanelExchangeStation') 'items') $StationPrefix
    if ($index -lt 0) { return & $fail "no single order station '$StationPrefix'" }
    if (-not (Select-R01Combo 'IfPanelExchangeStation' $index)) { return & $fail 'could not select the order station' }
    $sideIndex = Find-VCItemIndex @(Get-VCProp (Get-VCControl (Get-R01Fresh) 'IfPanelExchangeSide') 'items') $Side
    if ($sideIndex -lt 0 -or -not (Select-R01Combo 'IfPanelExchangeSide' $sideIndex)) { return & $fail "could not select $Side" }
    if (-not (Set-R01Quantity $Units)) { return & $fail 'could not type the quantity' }
    if (-not (Invoke-R01Click 'IfPanelExchangePreview')) { return & $fail 'Preview click' }
    if (-not (Wait-R01State { param($x) Test-VCClickable (Get-VCControl $x 'IfPanelExchangeConfirm') } 15 'Confirm enabled')) { return & $fail 'Confirm not enabled after Preview' }
    $before = Get-R01Fresh 'before Confirm'
    Save-R01Evidence ("before-$Side-$Station".ToLowerInvariant())
    $count = [int](Get-VCProp $before.server 'receiptCount')
    $commit = @{ Kind = 'receipt'; Count = $count; Before = $before; Station = $Station; Side = $Side; Units = $Units }
    if (-not (Invoke-R01Click 'IfPanelExchangeConfirm' $commit)) { return & $fail 'Confirm click' }
    $after = Wait-R01State { param($x) [int](Get-VCProp $x.server 'receiptCount') -gt $count } 45 'a new receipt'
    if (-not $after) { return [pscustomobject]@{ Before = $before; After = $null; Verdict = (New-VCVerdict $false 'no receipt within 45 s') } }
    # One more fresh state, so the port read after the trade has settled.
    $after = Get-R01Fresh 'after the receipt'
    [pscustomobject]@{ Before = $before; After = $after; Verdict = (Test-VCTradeVerdict $before $after $Station $Side $Units) }
}

# =====================================================================================================================
# The step engine (if-steps/1, VisibleCheck.Steps.ps1, README "Step files"): a data-driven loop over the primitives above,
# not a second input layer. Every step runs inside Invoke-R01Step (a pause before a committing click redoes it from fresh
# state; a pause after one waits on that click's result and never clicks again), and every input goes through the same
# guarded primitives (Invoke-R01Click, Invoke-R01Tab, Send-R01Chord, Select-R01Combo, Set-R01Quantity, Invoke-R01Bind,
# Invoke-R01Trade), so the per-input guard, the pauses and the PAUSED files are those of every Driven run.
# =====================================================================================================================

# The load: the world loaded (a usable state with a character), before any input and before the input baseline; a Driven
# run then waits for the game in front and quiet input (Wait-R01Ready). A Hidden run sends no input: no baseline.
function Invoke-StepLoad([int]$LoadSeconds = 420) {
    $s = Wait-R01State { param($x) (Get-VCProp $x.server 'characterFound') -eq $true -and $null -ne (Get-VCProp $x.server 'ledgerMode') } $LoadSeconds 'world loaded' -Loading
    if (-not $s) { Stop-R01 "the world did not load (no visible state with a character in $LoadSeconds s)" }
    if ($script:R.noInput) { return }
    Wait-R01Ready 'start'
    $null = Assert-R01Guard
}

# The condition context (VisibleCheck.Steps.ps1 Test-VCConditions) for a state.
function New-StepContext($State) {
    @{ State = $State; Before = $script:R.before; Snaps = $script:R.snaps; Vars = $script:R.vars; Ran = $script:R.ran
        SettingsTrading = { Get-R01SettingsTrading } }
}

function Get-StepValue($Value) {
    $r = Resolve-VCStepValue $Value (New-StepContext $script:R.last)
    if (-not $r.Ok) { Stop-R01 ('step file value: ' + $r.Why) }
    $r.Value
}

# Conditions judged on a fresh state (unless, a tab's until).
function Test-StepConditions($Conditions) {
    $fresh = Get-R01Fresh 'a fresh state for a step condition'
    [bool](Test-VCConditions $Conditions (New-StepContext $fresh)).Pass
}

# A sleep that keeps the guards running (Driven) or the stop conditions (Hidden).
function Invoke-StepSleep([double]$SleepSeconds) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt $SleepSeconds) {
        if ($script:R.noInput) { Assert-R01Running } else { $null = Assert-R01Guard }
        Start-Sleep -Milliseconds 250
    }
}

function Add-StepRecord($Verdict) { $script:R.stepRecords.Add($Verdict) }

function Get-StepFailVerdict($StepAction, [string]$Default) {
    $fd = Get-VCStepField $StepAction 'failDetail'
    New-VCVerdict $false $(if ($fd) { [string]$fd } else { $Default })
}

# One action. Returns $null to go on, or a failing verdict that ends the step (a required action that failed, a failed
# bind or trade). required (default true) false: a failure is ignored. unless: skipped when its conditions hold.
function Invoke-StepAction($StepAction) {
    $type = [string](Get-VCStepField $StepAction 'type')
    $mustPass = (Get-VCStepField $StepAction 'required') -ne $false
    # The plan already skips every input step in Hidden; this is the last stop before any input primitive.
    if ($script:R.noInput -and $script:VCStepInputActions -ccontains $type) { Stop-R01 "input action '$type' in a run that sends no input" }
    if ((Test-VCStepHas $StepAction 'unless') -and (Test-StepConditions (Get-VCStepRaw $StepAction 'unless').Value)) {
        Write-R01 "$type not needed (its unless conditions hold)"
        return $null
    }
    $done = $true
    switch ($type) {
        'load' { Invoke-StepLoad $(if (Test-VCStepHas $StepAction 'seconds') { [int](Get-VCStepField $StepAction 'seconds') } else { 420 }) }
        'chord' { Send-R01Chord ((@(Get-VCStepList $StepAction 'keys') | ForEach-Object { [string]$_ }) -join '+') }
        'click' { $done = Invoke-R01Click ([string](Get-VCStepField $StepAction 'control')) (ConvertTo-VCCommit (Get-VCStepField $StepAction 'commit')) }
        'tab' {
            $headers = @(Get-VCStepList $StepAction 'header')
            $tabUntil = (Get-VCStepRaw $StepAction 'until').Value
            $done = $false
            foreach ($header in $headers) {
                if (-not (Invoke-R01Tab ([string]$header))) { continue }
                if ($null -eq $tabUntil -or (Test-StepConditions $tabUntil)) {
                    $done = $true
                    if ($headers.Count -gt 1) { Add-StepRecord (New-VCVerdict $true "$header tab") }
                    break
                }
            }
        }
        'select' {
            $control = [string](Get-VCStepField $StepAction 'control')
            $index = -1
            if (Test-VCStepHas $StepAction 'index') { $index = [int](Get-VCStepField $StepAction 'index') }
            else {
                $fresh = Get-R01Fresh "$control items"
                $items = @(Get-VCProp (Get-VCControl $fresh $control) 'items')
                if (Test-VCStepHas $StepAction 'item') { $index = Find-VCItemIndex $items ([string](Get-VCStepField $StepAction 'item')) }
                else {
                    $meters = Get-VCProp (Get-VCPort $fresh ([string](Get-VCStepField $StepAction 'nearest'))) 'fromCharacterMeters'
                    $index = if ($null -ne $meters) { Find-VCCandidateIndex $items ([double]$meters) } else { -1 }
                }
            }
            $done = $index -ge 0 -and (Select-R01Combo $control $index)
        }
        'quantity' { $done = Set-R01Quantity ([long](Get-StepValue (Get-VCStepField $StepAction 'units'))) }
        'digits' {
            $digits = [string](Get-StepValue (Get-VCStepField $StepAction 'text'))
            $null = Assert-R01Guard
            Send-Digits $digits
            Start-Sleep -Milliseconds 150
            Confirm-R01Armed
            Write-R01 "typed $digits"
        }
        'wheel' {
            $notches = [int](Get-VCStepField $StepAction 'notches')
            $pt = $null
            if ((Get-VCStepField $StepAction 'move') -ne $false) {
                $fresh = Get-R01Fresh
                $pt = Get-R01ClientPoint @(Get-VCProp (Get-VCProp $fresh.ui 'scroll') 'box') $fresh
                if (-not $pt) { $done = $false; break }
            }
            $null = Assert-R01Guard
            if ($pt) { Send-MoveTo $pt }
            Send-WheelNotches $notches
            Start-Sleep -Milliseconds 400
            Confirm-R01Armed
            Write-R01 "wheel $notches"
        }
        'request' {
            $units = if (Test-VCStepHas $StepAction 'units') { [long](Get-StepValue (Get-VCStepField $StepAction 'units')) } else { [long]0 }
            $answer = Send-R01Request ([string](Get-VCStepField $StepAction 'op')) $units ([string](Get-StepValue (Get-VCStepField $StepAction 'target'))) `
                ([string](Get-StepValue (Get-VCStepField $StepAction 'from'))) ([string](Get-StepValue (Get-VCStepField $StepAction 'to')))
            $done = $null -ne $answer
        }
        'wait' {
            $waitSeconds = [double](Get-VCStepField $StepAction 'seconds')
            $waitUntil = (Get-VCStepRaw $StepAction 'until').Value
            if ($null -eq $waitUntil) { Invoke-StepSleep $waitSeconds; break }
            $label = [string](Get-VCStepField $StepAction 'label')
            $hit = Wait-R01State { param($x) (Test-VCConditions $waitUntil (New-StepContext $x)).Pass } ([int][Math]::Ceiling($waitSeconds)) $(if ($label) { $label } else { 'a wait condition' })
            $judged = Test-VCConditions $waitUntil (New-StepContext $(if ($hit) { $hit } else { Get-R01Fresh }))
            if ((Get-VCStepField $StepAction 'check') -eq $true) {
                # A checked wait is one part of the step's verdict; the step goes on either way.
                Add-StepRecord (New-VCVerdict $judged.Pass ($(if ($label) { $label + ' ' } else { '' }) + $judged.Detail))
                break
            }
            $done = [bool]$judged.Pass
        }
        'snapshot' {
            $name = [string](Get-VCStepField $StepAction 'as')
            $script:R.snaps[$name] = Get-R01Fresh "snapshot $name"
            Write-R01 "snapshot $name (seq $($script:R.snaps[$name].seq))"
        }
        'bind' {
            $v = Invoke-R01Bind ([string](Get-VCStepField $StepAction 'station')) ([string](Get-VCStepField $StepAction 'prefix')) ((Get-VCStepField $StepAction 'both') -eq $true)
            if (-not $v.Pass) { return $v }
            Add-StepRecord $v
        }
        'trade' {
            $side = [string](Get-VCStepField $StepAction 'side')
            $t = Invoke-R01Trade ([string](Get-VCStepField $StepAction 'station')) ([string](Get-VCStepField $StepAction 'prefix')) $side ([long](Get-StepValue (Get-VCStepField $StepAction 'units')))
            $v = if ($side -ceq 'Sell') { Get-R01SellVerdict $t.Before $t.After $t.Verdict } else { $t.Verdict }
            if (-not $v.Pass) { return $v }
            Add-StepRecord $v
        }
        'group' {
            foreach ($child in @(Get-VCStepList $StepAction 'actions')) {
                $childFail = Invoke-StepAction $child
                if ($null -ne $childFail) { return $childFail }
            }
        }
        default { Stop-R01 "unknown action '$type'" }
    }
    if ($done -or -not $mustPass) { return $null }
    Get-StepFailVerdict $StepAction "$type failed"
}

# One step's body (inside Invoke-R01Step, so it may run again after a pause before any commit): the before state when the
# step compares with it, the actions, then the pass conditions (waited on for timeoutSeconds, else judged on a fresh state).
function Invoke-StepBody($StepDef) {
    $script:R.stepRecords = [Collections.Generic.List[object]]::new()
    $script:R.before = $null
    $script:R.stepDef = $StepDef
    if (Test-VCStepUsesBefore $StepDef) { $script:R.before = Get-R01Fresh 'the state before the step' }
    $stepActions = @(Get-VCStepActions $StepDef)
    for ($a = 0; $a -lt $stepActions.Count; $a++) {
        $script:R.actionsLeft = $stepActions.Count - $a - 1
        $failed = Invoke-StepAction $stepActions[$a]
        if ($null -ne $failed) { return $failed }
    }
    $records = @($script:R.stepRecords)
    $recordsPass = @($records | Where-Object { -not $_.Pass }).Count -eq 0
    if (-not (Test-VCStepHas $StepDef 'pass')) {
        if ($records.Count -eq 0) { return New-VCVerdict $true 'actions done' }
        return New-VCVerdict $recordsPass (($records | ForEach-Object { [string]$_.Detail }) -join '; ')
    }
    $stepPass = (Get-VCStepRaw $StepDef 'pass').Value
    $waitFor = Get-VCStepTimeout $StepDef (New-StepContext $script:R.last)
    $judgedOn = $null
    if ($waitFor -gt 0) { $judgedOn = Wait-R01State { param($x) (Test-VCConditions $stepPass (New-StepContext $x)).Pass } $waitFor 'the step pass conditions' }
    if (-not $judgedOn) { $judgedOn = Get-R01Fresh 'the state to judge the step on' }
    $v = Test-VCConditions $stepPass (New-StepContext $judgedOn)
    $detail = [string]$v.Detail
    foreach ($r in @($records | Where-Object { -not $_.Pass })) { $detail += '; ' + [string]$r.Detail }
    New-VCVerdict ($v.Pass -and $recordsPass) $detail
}

# Every step of the plan in order. Hidden: a step with an input action is reported SKIP and not run. when / skipIf are
# judged on a fresh state (only when they read one); stopOnFail ends the run on a failed step; stopUnless ends it when its
# conditions do not hold on the last state read. Returns $true when every step that ran passed.
function Invoke-StepRun($Doc, [string]$Mode) {
    $all = $true
    foreach ($entry in @(Get-VCStepPlan $Doc $Mode)) {
        $stepDef = $entry.Step
        $id = $entry.Id
        if (-not $entry.Run) {
            Write-R01 "SKIP $id ($($entry.Skip))"
            $script:R.skipped.Add([pscustomobject][ordered]@{ step = $id; skipped = $entry.Skip })
            continue
        }
        $stepWhen = (Get-VCStepRaw $stepDef 'when').Value
        $stepSkipIf = (Get-VCStepRaw $stepDef 'skipIf').Value
        if ($null -ne $stepWhen -or $null -ne $stepSkipIf) {
            $gate = Invoke-R01Paused {
                $gateState = if ((Test-VCConditionsNeedState $stepWhen) -or (Test-VCConditionsNeedState $stepSkipIf)) { Get-R01Fresh 'a fresh state for when / skipIf' } else { $script:R.last }
                $gateContext = New-StepContext $gateState
                ($null -eq $stepWhen -or (Test-VCConditions $stepWhen $gateContext).Pass) -and ($null -eq $stepSkipIf -or -not (Test-VCConditions $stepSkipIf $gateContext).Pass)
            }
            if (-not $gate) { Write-R01 "---- $id not needed (when / skipIf)"; continue }
        }
        $script:R.ran[$id] = $true
        $title = Expand-VCStepText ([string](Get-VCStepField $stepDef 'title')) $script:R.vars
        $passed = Invoke-R01Step $id $title { Invoke-StepBody $stepDef }
        $all = $passed -and $all
        if (Test-VCStepHas $stepDef 'snapshotAs') {
            $snapName = [string](Get-VCStepField $stepDef 'snapshotAs')
            $script:R.snaps[$snapName] = Invoke-R01Paused { Get-R01Fresh "snapshot $snapName" }
        }
        if (-not $passed -and (Get-VCStepField $stepDef 'stopOnFail') -eq $true) { Write-R01 "$id failed: stopOnFail ends the run"; return $false }
        $stepStop = (Get-VCStepRaw $stepDef 'stopUnless').Value
        if ($null -ne $stepStop -and -not (Test-VCConditions $stepStop (New-StepContext $script:R.last)).Pass) {
            Write-R01 "$id`: stopUnless does not hold, nothing below would mean anything"
            return $false
        }
    }
    $all
}

# Hidden, Driven and R01: one Dev run. Driven (and R01, Driven with r01.steps.json) launches visibly with the Visible spike
# and sends real input under the per-input guard; Hidden launches with -hiddenWindow and the Snapshot spike, never arms the
# input guard and runs only the steps without input.
function Invoke-DevRun([ValidateSet('Driven', 'Hidden')][string]$Mode) {
    $driven = $Mode -ceq 'Driven'
    $label = if ($Action -ceq 'R01') { 'R01' } else { $Mode }
    $pf = Test-R01Preflight -Mode $Mode
    if ($pf.Problems.Count) { Fail ($pf.Problems -join '; ') }
    $installation = $pf.Installation
    $steps = $pf.Steps
    $runId = [Guid]::NewGuid().ToString('N')
    $script:RunDir = Join-Path $WorkDir ('artifacts\se2-playtests\' + $runId)
    $appData = Join-Path $RunDir 'appdata'
    $deploy = Join-Path $RunDir 'deploy'
    foreach ($d in @($RunDir, $appData, $deploy, (Join-Path $RunDir 'evidence'), (Join-Path $RunDir 'plugin-logs'))) {
        Assert-SE2NoReparseAncestor $d
        $null = New-Item -ItemType Directory -Path $d -Force
    }
    $runId | Set-Content -LiteralPath (Join-Path $RunDir 'disposable.marker') -Encoding ascii
    '1133870' | Set-Content -LiteralPath (Join-Path $RunDir 'steam_appid.txt') -Encoding ascii
    $null = Copy-SE2LedgerSmokeBuild -ManifestPath $LedgerBuildManifest -ExpectedSource $LedgerSource -GameIdentity $pf.Identity -Destination $deploy
    $save = 'IF-R00-' + $runId
    $null = Copy-SE2LedgerSave -Source $SeedSave -Destination (Join-Path $appData ('AppData\SaveGames\' + $save))
    if ($pf.ScenarioTrading) {
        # The scenario case was generated with trading on: the run's own (isolated) settings say so before the launch.
        $settingsDir = Join-Path $appData 'IndustrialFrontier'
        $null = New-Item -ItemType Directory -Path $settingsDir -Force
        Set-Content -LiteralPath (Join-Path $settingsDir 'settings.json') -Value '{"IFExchangeTrading":true}' -Encoding ascii -NoNewline
        Write-Step 'scenario report: ledger.trading true, IFExchangeTrading true in the run settings'
    }
    $probePath = Join-Path $RunDir 'ledger-probe.json'
    $probe = if ($driven) { New-SE2LedgerProbe -RunId $runId -Spike Visible } else { New-SE2LedgerProbe -RunId $runId -Spike Snapshot }
    $probe | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $probePath -Encoding ascii
    if (Test-Path -LiteralPath $pf.StepFile -PathType Leaf) { Copy-Item -LiteralPath $pf.StepFile -Destination (Join-Path $RunDir 'steps.json') }
    $deadline = [DateTime]::UtcNow.AddMinutes($MaxMinutes)
    $run = @{ mode = $label; runId = $runId; appData = $appData; save = $save; deadlineTicks = $deadline.Ticks; deadlineUtc = $deadline.ToString('u')
        ownerNewestBefore = $pf.OwnerNewestWrite; ledgerSource = $LedgerSource; game = $pf.Identity; launches = @(); stepFile = $pf.StepFile
        launcherPid = 0; launcherTicks = 0; pid = 0; startTicks = 0; watchdogPid = 0 }
    Save-Run $run
    Write-Step "run folder $RunDir (deadline $($run.deadlineUtc)); steps $($pf.StepFile)"

    $plugins = '-plugins:' + (Join-Path $deploy 'IndustrialFrontier.SE2.Plugin.dll') + ';' + (Join-Path $deploy 'IndustrialFrontier.SE2.LedgerDriver.dll')
    if ($driven) {
        $arguments = @('-allowMultiple', '-nosplash', '-windowed', '-forceDisableCrashReporting', ('-start:' + $save), ('-appData:' + $appData), $plugins)
    } else {
        $arguments = @('-allowMultiple', '-hiddenWindow', '-nosplash', '-windowed', '-forceDisableCrashReporting', ('-start:' + $save), ('-appData:' + $appData), $plugins)
    }
    if (@($arguments | Where-Object { $_.Contains('"') }).Count) { Fail 'quote in launch arguments' }
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = Join-Path $installation.Game2Dir 'SpaceEngineers2.exe'
    $start.WorkingDirectory = $RunDir
    $start.UseShellExecute = $false
    $start.Arguments = ($arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    foreach ($n in @('DOTNET_ROOT', 'DOTNET_ROOT(x86)', 'DOTNET_ROOT_X64', 'DOTNET_ROOT_X86', 'IF_R00_PLAYTEST_CONFIG', 'IF_R00_LOG_DIR', 'IF_R00_STORAGE_BLOCK',
            'IF_R00_MARKER_CONFIG', 'IF_R00_LEDGER_CONFIG', 'IF_R00_LEDGER_DEBUG', 'IF_R00_LEDGER_PANEL', 'IF_R00_LEDGER_PANEL_F3', 'IF_R00_SAVE_PROBE_CONFIG',
            'IF_R00_LEDGER_VISIBLE', 'IF_VCHECK_DIR')) {
        if ($start.EnvironmentVariables.ContainsKey($n)) { $start.EnvironmentVariables.Remove($n) }
    }
    $start.EnvironmentVariables['SteamAppId'] = '1133870'
    $start.EnvironmentVariables['SteamGameId'] = '1133870'
    $start.EnvironmentVariables['IF_R00_LOG_DIR'] = Join-Path $RunDir 'plugin-logs'
    $start.EnvironmentVariables['IF_R00_LEDGER_CONFIG'] = $probePath
    if ($driven) { $start.EnvironmentVariables['IF_R00_LEDGER_VISIBLE'] = '1' }

    $script:R = @{ run = $run; seq = 0; panelOpen = $false; requestSeq = 0; evidenceIndex = 0; lastText = $null; lastTimeout = $null
        verdicts = [Collections.Generic.List[object]]::new(); afterSell = $null; allowedUntested = $false; commit = $null
        noInput = -not $driven; vars = (New-VCStepVars $steps); snaps = @{}; ran = @{}; before = $null; last = $null
        stepRecords = [Collections.Generic.List[object]]::new(); skipped = [Collections.Generic.List[object]]::new() }
    $outcome = 2; $aborted = $null
    $clock = [Diagnostics.Stopwatch]::StartNew()
    Invoke-PrelaunchHold
    # Hidden only: read-only foreground sampling, detection only (see SE2.FocusMonitor.ps1). No guard, no lock.
    $focusMonitor = $null; $focusRaw = $null; $focusStop = $null
    $ownedFocusPids = [Collections.Generic.HashSet[int]]::new()
    try {
        # From the launch on, every way out (return, throw, exit, Ctrl+C) passes the finally below.
        $script:OwnedRun = $run          # the in-memory record is what every exit path stops (run.json is a copy)
        if (-not $driven) {
            $focusMonitor = Start-SE2FocusMonitor
            $script:FocusWatch = $focusMonitor
        }
        $launcher = [Diagnostics.Process]::Start($start)
        $script:Launcher = $launcher     # a handle to this very process: usable even before its start time is known
        $script:OwnsGame = $true
        $run.launcherPid = $launcher.Id
        if ($focusMonitor) { $null = $ownedFocusPids.Add($launcher.Id); $focusMonitor.AddOwned($launcher.Id) }
        $run.launcherTicks = $launcher.StartTime.ToUniversalTime().Ticks
        $run.launches += , @{ launcherPid = $launcher.Id; launcherTicks = $run.launcherTicks; args = $arguments }
        Save-Run $run
        Write-Step ("started launcher pid {0}: {1}" -f $launcher.Id, ($arguments -join ' '))
        try {
            Start-Watchdog $run
            if ($driven) { Connect-Game $run } else { Connect-Game $run -Hidden }
            $script:R.run = $run
            if ($driven) { $script:InputGuard = { param($i, $c) Assert-R01InputGuard $i $c } }
            if ($driven) { Start-HoldPoll }
            $ok = Invoke-StepRun $steps $Mode
            if ($ok -and -not $driven) {
                $judged = Get-VCStepJudgedCount (Get-VCStepPlan $steps $Mode) $script:R.ran
                if ($judged -eq 0) {
                    Write-R01 'FAIL: Hidden judged no step: every step was skipped or none has pass conditions, so nothing was proven'
                    $ok = $false
                }
            }
            $outcome = if ($ok) { 0 } else { 1 }
        } catch {
            $msg = $_.Exception.Message
            if ($msg.StartsWith('VC-FOCUS: ')) { $focusStop = $msg.Substring(10); Write-R01 ('FAIL: ' + $focusStop); $outcome = 1 }
            else { $aborted = if ($msg.StartsWith('VC-ABORT: ')) { $msg.Substring(10) }
                elseif ($msg.StartsWith('VC-PAUSE: ')) { 'paused outside a step: ' + $msg.Substring(10) }
                else { 'driver error: ' + $msg + ' @ ' + $_.InvocationInfo.PositionMessage } }
            if ($aborted) { Write-R01 "ABORTED: $aborted"; $outcome = 2 }
        }
        Stop-HoldPoll
        # Hidden: the engine (and any other owned child) joins the owned set before the close, for the guard and the summary.
        if ($focusMonitor) {
            foreach ($o in @(Get-OwnedTree $run)) {
                if ($ownedFocusPids.Add([int]$o.Id)) { $focusMonitor.AddOwned([int]$o.Id) }
            }
        }
        # Close the game (also after an abort), then the last verdict.
        $script:InputGuard = $null
        Send-GuardedInput -ReleaseHeld
        $closed = Stop-OwnedTree $run 120 'end of the check'
        $script:OwnsGame = $false
        if (-not $aborted) {
            Add-R01Verdict 'game-exit' 'WM_CLOSE to the owned window; the launcher and engine exit within 120 s' (New-VCVerdict $closed $(if ($closed) { 'exited' } else { 'killed after 120 s' }))
            if (-not $closed) { $outcome = 1 }
        }
    } finally {
        Stop-OwnedOnExit 'the driver is exiting'
        Stop-HoldPoll
        # Both threads stop on every path, after the owned processes were stopped.
        $script:FocusWatch = $null
        if ($focusMonitor) { $focusRaw = Stop-SE2FocusMonitor $focusMonitor }
    }
    $focus = $null; $focusViolation = $null
    if ($focusRaw) {
        $focus = Get-SE2FocusSummary -Events $focusRaw.events -SampleCount $focusRaw.sampleCount -OwnedPids @($ownedFocusPids) `
            -IntervalMs $focusRaw.intervalMs -LiveOwnedSamples $focusRaw.liveOwnedSamples `
            -EventsTruncated:$focusRaw.eventsTruncated
        $focusViolation = Get-SE2FocusViolationMessage $focus
        if ($focusViolation) { Write-R01 $focusViolation; $outcome = 1 }
    }
    $obs = Join-Path $RunDir 'ledger-observations.jsonl'
    $now = Get-NewestOwnerWrite
    $resultFile = Join-Path $RunDir ($label.ToLowerInvariant() + '-result.json')
    $summary = [ordered]@{ runId = $runId; mode = $label; stepFile = $pf.StepFile; outcome = @('pass', 'fail', 'aborted')[$outcome]; aborted = $aborted
        minutes = [Math]::Round($clock.Elapsed.TotalMinutes, 1); steps = @($script:R.verdicts); skipped = @($script:R.skipped)
        ownerAppDataUntouched = ($now -eq $run.ownerNewestBefore)
        probeErrors = @(Get-Content -LiteralPath $obs -ErrorAction SilentlyContinue | Where-Object { $_ -match '"errorType":"[^"]' } | Select-Object -Last 20) }
    if ($focusRaw) {
        $summary['focus'] = $focus; $summary['focusDetail'] = Get-SE2FocusDetail $focusRaw;
        $summary['focusViolation'] = $focusViolation; $summary['focusStop'] = $focusStop
    }
    $summary | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $resultFile -Encoding utf8
    Write-Output ''
    foreach ($v in $script:R.verdicts) { Write-Output ('{0,-5} {1,-18} {2}' -f $(if ($v.pass) { 'PASS' } else { 'FAIL' }), $v.step, $v.detail) }
    foreach ($k in $script:R.skipped) { Write-Output ('{0,-5} {1,-18} {2}' -f 'SKIP', $k.step, $k.skipped) }
    Write-Output ('{0} {1} in {2} min; owner %APPDATA%\SpaceEngineers2 {3}; result {4}' -f $label, $summary.outcome.ToUpperInvariant(), $summary.minutes,
        $(if ($summary.ownerAppDataUntouched) { 'untouched' } else { 'CHANGED' }), $resultFile)
    $passed = @($script:R.verdicts | Where-Object { $_.pass }).Count
    $skippedNote = if (@($script:R.skipped).Count) { '; {0} skipped' -f @($script:R.skipped).Count } else { '' }
    Invoke-Notify 'end' ('{0} {1}: {2}/{3} steps passed in {4} min{5}{6}' -f $label, $summary.outcome.ToUpperInvariant(), $passed, @($script:R.verdicts).Count, $summary.minutes,
        $skippedNote, $(if ($aborted) { '; aborted: ' + $aborted } else { '' }))
    exit $outcome
}

# =====================================================================================================================
# B1 owner playtest (OWNER-PLAYTEST.md): the released player package (-Release) on a copy of the FlightSeed save, visible in a
# normal window. The owner plays by hand. This action sends NO input and never moves, raises or focuses the window: it
# launches, watches and closes, and it reads only the player plugin's own log afterwards.
# =====================================================================================================================

# The released zip: -PlayerPackage, or downloaded once from the GitHub release into <WorkDir>\packages. The caller checks
# its SHA-256 against the published one before anything is extracted from it.
function Get-OwnerPlayZip {
    if ($PlayerPackage) {
        $zip = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PlayerPackage)
        if (-not (Test-Path -LiteralPath $zip -PathType Leaf)) { Fail "-PlayerPackage not found: $zip" }
        return $zip
    }
    $dir = Join-Path $WorkDir 'packages'
    $null = New-Item -ItemType Directory -Path $dir -Force
    $zip = Join-Path $dir $VCOwnerPlayZipName
    if (-not (Test-Path -LiteralPath $zip -PathType Leaf)) {
        Write-Step "downloading the released package: $VCOwnerPlayZipUrl"
        $part = $zip + '.part'
        try { Invoke-WebRequest -Uri $VCOwnerPlayZipUrl -OutFile $part -UseBasicParsing }
        catch { Remove-Item -LiteralPath $part -Force -ErrorAction SilentlyContinue; Fail ('download failed: ' + $_.Exception.Message) }
        Move-Item -LiteralPath $part -Destination $zip -Force
    }
    $zip
}

# Get-IFLaunchDecision (the package launcher's own game-version gate), dot-sourced in this function's scope only: it sets
# StrictMode Latest.
function Get-OwnerPlayDecision([string]$BuildInfo, [string]$Game2) {
    . (Join-Path $Scripts 'SE2.LauncherVersion.ps1')
    Get-IFLaunchDecision -BuildInfoPath $BuildInfo -Game2Dir $Game2
}

function Invoke-OwnerPlay {
    Set-VCOwnerPlayRelease $Release
    $problems = [Collections.Generic.List[string]]::new()
    foreach ($p in @(Get-SafetyProblems)) { $problems.Add($p) }
    $installation = $null
    try { $installation = Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir } catch { $problems.Add('game: ' + $_.Exception.Message) }
    if (-not $SeedSave -or -not (Test-Path -LiteralPath $SeedSave -PathType Container)) { $problems.Add('-SeedSave (the FlightSeed saves\flight-seed folder) missing') }
    elseif (@(Get-ChildItem -LiteralPath $SeedSave -Recurse -Force -File).Count -eq 0) { $problems.Add('-SeedSave is empty') }
    if ($problems.Count) { Fail ($problems -join '; ') }

    $zip = Get-OwnerPlayZip
    $zipSha = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($zipSha -cne $VCOwnerPlayZipSha256) { Fail "the package $zip has SHA-256 $zipSha, not the published v$VCOwnerPlayVersion $VCOwnerPlayZipSha256 (delete it to download again)" }

    $runId = [Guid]::NewGuid().ToString('N')
    $script:RunDir = if ($VerifyOnly) { Join-Path $WorkDir ('artifacts\owner-play-verify\' + $runId) } else { Join-Path $WorkDir ('artifacts\owner-play\' + $runId) }
    $appData = Join-Path $RunDir 'appdata'
    $deploy = Join-Path $RunDir 'deploy'
    foreach ($d in @($RunDir, $appData, $deploy)) {
        Assert-SE2NoReparseAncestor $d
        $null = New-Item -ItemType Directory -Path $d -Force
    }
    $runId | Set-Content -LiteralPath (Join-Path $RunDir 'disposable.marker') -Encoding ascii
    '1133870' | Set-Content -LiteralPath (Join-Path $RunDir 'steam_appid.txt') -Encoding ascii
    Expand-Archive -LiteralPath $zip -DestinationPath $deploy
    if (@(Get-ChildItem -LiteralPath $deploy -Directory -Force).Count) { Fail 'the package has subfolders; not the released player zip' }
    $files = @{}
    foreach ($f in @(Get-ChildItem -LiteralPath $deploy -File -Force)) { $files[$f.Name] = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
    $info = try { Get-Content -LiteralPath (Join-Path $deploy 'build-info.json') -Raw | ConvertFrom-Json } catch { $null }
    $sums = Get-Content -LiteralPath (Join-Path $deploy 'SHA256SUMS.txt') -Raw -ErrorAction SilentlyContinue
    $packageProblems = @(Get-VCOwnerPackageProblems -ZipSha256 $zipSha -FileSha256 $files -Sums $sums -BuildInfo $info)
    if ($packageProblems.Count) { Fail ('package: ' + ($packageProblems -join '; ')) }
    $decision = Get-OwnerPlayDecision (Join-Path $deploy 'build-info.json') $installation.Game2Dir
    if (-not $decision.CanLaunch) { Fail ("the package's launch decision is $($decision.Status): $($decision.Message)") }
    Write-Step "released package v$VCOwnerPlayVersion verified (zip $zipSha, SHA256SUMS and build-info match); game build: $($decision.Status)"
    if ($decision.Status -cne 'Tested') { Write-Step "NOTE: $($decision.Message)" }
    if ($VerifyOnly) {
        Remove-Item -LiteralPath $RunDir -Recurse -Force -ErrorAction SilentlyContinue
        Write-Output "VERIFY ONLY OK: $Release package $VCOwnerPlayZipName (SHA-256 $zipSha) verified; game build $($decision.Status); nothing launched"
        Invoke-Notify 'end' "OwnerPlay verify-only OK ($Release)"
        return
    }

    $save = 'IF-B1-' + $runId
    $null = Copy-SE2LedgerSave -Source $SeedSave -Destination (Join-Path $appData ('AppData\SaveGames\' + $save))
    $minutes = if ($MaxMinutesGiven) { $MaxMinutes } else { $VCOwnerPlayDefaultMinutes }
    $deadline = [DateTime]::UtcNow.AddMinutes($minutes)
    $run = @{ mode = 'OwnerPlay'; runId = $runId; appData = $appData; save = $save; deadlineTicks = $deadline.Ticks; deadlineUtc = $deadline.ToString('u')
        ownerNewestBefore = Get-NewestOwnerWrite; package = $VCOwnerPlayZipName; packageSha256 = $zipSha; gameDecision = $decision.Status; launches = @()
        launcherPid = 0; launcherTicks = 0; pid = 0; startTicks = 0; watchdogPid = 0 }
    Save-Run $run
    Write-Step "run folder $RunDir (closes at $($run.deadlineUtc), $minutes min)"

    # The player plugin alone (it loads Core from its own folder); a single instance, as a player launches it.
    $arguments = @('-nosplash', '-windowed', '-forceDisableCrashReporting', ('-start:' + $save), ('-appData:' + $appData),
        ('-plugins:' + (Join-Path $deploy 'IndustrialFrontier.SE2.Plugin.dll')))
    if (@($arguments | Where-Object { $_.Contains('"') }).Count) { Fail 'quote in launch arguments' }
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = Join-Path $installation.Game2Dir 'SpaceEngineers2.exe'
    $start.WorkingDirectory = $RunDir
    $start.UseShellExecute = $false
    $start.Arguments = ($arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    # No test hook reaches the player build: every IF_R00_* and IF_VCHECK_* variable and the private .NET root are removed.
    foreach ($n in @($start.EnvironmentVariables.Keys)) {
        if ($n -like 'IF_R00_*' -or $n -like 'IF_VCHECK*' -or $n -like 'DOTNET_ROOT*') { $start.EnvironmentVariables.Remove($n) }
    }
    $start.EnvironmentVariables['SteamAppId'] = '1133870'
    $start.EnvironmentVariables['SteamGameId'] = '1133870'

    $why = $null
    $clock = [Diagnostics.Stopwatch]::StartNew()
    Invoke-PrelaunchHold
    try {
        $script:OwnedRun = $run
        $launcher = [Diagnostics.Process]::Start($start)
        $script:Launcher = $launcher
        $script:OwnsGame = $true
        $run.launcherPid = $launcher.Id
        $run.launcherTicks = $launcher.StartTime.ToUniversalTime().Ticks
        $run.launches += , @{ launcherPid = $launcher.Id; launcherTicks = $run.launcherTicks; args = $arguments }
        Save-Run $run
        Write-Step ("started launcher pid {0}: {1}" -f $launcher.Id, ($arguments -join ' '))
        try {
            Start-Watchdog $run
            Connect-Game $run -NoMove
            Write-Step "the game is yours: play by hand (this driver sends no input). Quit the game normally to end, or create $StopFile"
            $empty = 0
            $warnAt = [long]$run.deadlineTicks - [TimeSpan]::FromMinutes(5).Ticks
            $warned = $false
            Start-HoldPoll
            while (-not $why) {
                Start-Sleep -Seconds 2
                Update-HoldPoll
                if (-not $warned -and [DateTime]::UtcNow.Ticks -ge $warnAt) {
                    $warned = $true
                    Write-Step "closing in 5 min: the cap ($($run.deadlineUtc)) closes the game; only play progress in this disposable copy is lost"
                    Invoke-Notify 'warning' 'OwnerPlay closing in 5 min (cap reached)'
                }
                $empty = if (@(Get-OwnedTree $run).Count) { 0 } else { $empty + 1 }
                $why = Get-VCOwnerPlayStop -EmptyLooks $empty -StopExists (Test-Path -LiteralPath $StopFile) -PauseExists (Test-Path -LiteralPath $PauseFile) `
                    -CodRunning (Test-CodRunning) -NowTicks ([DateTime]::UtcNow.Ticks) -DeadlineTicks ([long]$run.deadlineTicks)
            }
        } catch {
            $msg = $_.Exception.Message
            $why = if ($msg.StartsWith('VC-ABORT: ')) { $msg.Substring(10) } else { 'driver error: ' + $msg }
        }
        Write-Step "ending: $why"
        if ($why -cne 'owner quit') { $null = Stop-OwnedTree $run 60 $why }
        $script:OwnsGame = $false
    } finally {
        Stop-OwnedOnExit 'the driver is exiting'
        Stop-HoldPoll
    }
    $now = Get-NewestOwnerWrite
    $player = Get-SE2PlayerLogFacts (Join-Path $appData 'IndustrialFrontier\logs')
    $last = { param($list) if (@($list).Count) { @($list)[-1] } else { $null } }
    $summary = [ordered]@{ runId = $runId; ended = $why; minutes = [Math]::Round($clock.Elapsed.TotalMinutes, 1); package = $VCOwnerPlayZipName
        packageSha256 = $zipSha; gameDecision = $decision.Status; ownerAppDataUntouched = ($now -eq $run.ownerNewestBefore)
        pluginConstructed = $player.constructed; ledgerLoaded = (& $last $player.ledgerLoaded); exchangeHost = (& $last $player.exchangeHost)
        lastPortRead = (& $last $player.exchangePortReads); portReadChanges = @($player.exchangePortReads).Count; failureLines = $player.failures }
    $summary | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $RunDir 'owner-play-result.json') -Encoding utf8
    Write-Output ''
    foreach ($k in $summary.Keys) { Write-Output ('{0,-22} {1}' -f $k, $summary[$k]) }
    Write-Output ('OwnerPlay ended ({0}) after {1} min; owner %APPDATA%\SpaceEngineers2 {2}; result {3}' -f $why, $summary.minutes,
        $(if ($summary.ownerAppDataUntouched) { 'untouched' } else { 'CHANGED' }), (Join-Path $RunDir 'owner-play-result.json'))
    Invoke-Notify 'end' ('OwnerPlay ended ({0}) after {1} min' -f $why, $summary.minutes)
    exit $(if ($summary.ownerAppDataUntouched -and $why -cnotlike 'driver error*') { 0 } else { 1 })
}

switch ($Action) {
    'R01Preflight' {
        $pf = Test-R01Preflight -Mode Driven
        $pf | Select-Object Problems, @{ n = 'Game2Dir'; e = { if ($_.Installation) { $_.Installation.Game2Dir } } },
            @{ n = 'SteamBuildId'; e = { if ($_.Installation) { $_.Installation.SteamBuildId } } }, FreeRamGB, OwnerNewestWrite, InputTools, StepFile |
            Format-List | Out-String -Width 400 | Write-Output
        if ($pf.Problems.Count) { exit 2 }
        Write-Output 'R01 PREFLIGHT OK'
    }
    'R01' { Invoke-DevRun 'Driven' }
    'Driven' { Invoke-DevRun 'Driven' }
    'Hidden' { Invoke-DevRun 'Hidden' }
    'OwnerPlay' { Invoke-OwnerPlay }
    'State' {
        $run = Read-Run
        $tree = @(Get-OwnedTree $run)
        $fg = [VcNative]::GetForegroundWindow(); $fgPid = 0u; $null = [VcNative]::GetWindowThreadProcessId($fg, [ref]$fgPid)
        $o = [ordered]@{ launcherPid = $run.launcherPid; enginePid = $run.pid; watchdogPid = $run.watchdogPid; ownedRunning = (@($tree | ForEach-Object Id) -join ',')
            foregroundPid = $fgPid; foregroundIsEngine = ([int]$fgPid -eq [int]$run.pid -and [int]$run.pid -gt 0)
            paused = (Test-Path (Join-Path $RunDir 'PAUSED')); stop = (Test-Path $StopFile); pauseFile = (Test-Path $PauseFile); deadlineUtc = $run.deadlineUtc }
        $p = Get-OwnedProcess $run
        if ($p) { $p.Refresh(); $cl = Get-Client $p.MainWindowHandle; $o.client = "$($cl.W)x$($cl.H) at ($($cl.X),$($cl.Y))" }
        [pscustomobject]$o | Format-List | Out-String | Write-Output
    }
    'Close' {
        $run = Read-Run
        if (-not (Stop-OwnedTree $run $TimeoutSeconds 'Close')) { exit 3 }
    }
    'Kill' {
        $run = Read-Run
        $null = Stop-OwnedTree $run 0 'Kill'
    }
    'Watchdog' {
        if ($DriverPid -le 0 -or $DriverTicks -le 0) { Fail '-DriverPid and -DriverTicks required' }
        $log = Join-Path $RunDir 'watchdog.log'
        function Write-Watch([string]$Text) { Add-Content -LiteralPath $log -Value ('{0:o} {1}' -f [DateTime]::UtcNow, $Text) }
        Write-Watch "watching driver pid $DriverPid and the run's owned processes; STOP $StopFile; pause file $PauseFile"
        $empty = 0
        while ($true) {
            Start-Sleep -Seconds 1
            $run = Read-RunOrNull
            if (-not $run) { continue }
            if (-not @(Get-OwnedTree $run).Count) {
                # Three empty looks in a row: the launcher may hand over to the engine between two looks.
                if (++$empty -ge 3) { Write-Watch 'no owned process left; exit'; break }
                continue
            }
            $empty = 0
            $driverAlive = [bool](Get-ProcessIfSame $DriverPid $DriverTicks)
            $why = if (-not $driverAlive) { 'the driver exited' } elseif (Test-Path -LiteralPath $StopFile) { 'STOP file' } elseif (Test-Path -LiteralPath $PauseFile) { 'pause file' }
                elseif (Test-CodRunning) { 'cod process' } elseif ([DateTime]::UtcNow.Ticks -gt [long]$run.deadlineTicks + [TimeSpan]::FromMinutes(3).Ticks) { 'deadline' } else { $null }
            if (-not $why) { continue }
            if ($driverAlive) {
                # The driver closes first on the same signals; the watchdog acts if it has not within a few seconds.
                Start-Sleep -Seconds 5
                $run = Read-RunOrNull
                if (-not $run -or -not @(Get-OwnedTree $run).Count) { break }
            }
            Write-Watch "${why}: closing the owned processes"
            $closed = Stop-OwnedTree $run 60 ('watchdog: ' + $why)
            Write-Watch $(if ($closed) { 'owned processes exited' } else { 'owned processes killed after 60 s' })
            break
        }
    }
}
