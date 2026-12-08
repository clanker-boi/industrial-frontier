#Requires -Version 7.2
<#
.SYNOPSIS
  Test-only driver for the VISIBLE hands-on checks (probes/visible-check/README.md): the R01 real-input check (-Action R01)
  and the earlier v0.2.0 check (one action per call).

.DESCRIPTION
  Only with the owner's explicit permission for a visible run. Launches the retail game VISIBLY in an isolated -appData
  under -WorkDir (never the owner's %APPDATA%\SpaceEngineers2), on a disposable copy of a seed save, and sends real
  keyboard and mouse input to that one window. Never reads the desktop or another window: every verdict comes from the
  game's own state (the visible probe's visible-state.json: ledger, receipts, port contents, panel control state).

  R01 actions:
    R01Preflight  Checks only (no launch): no SpaceEngineers2 process, no pause file, no cod process, free RAM, no STOP
                  file, the Dev build manifest (Build-SE2Ledger.ps1) against this game, and the seed save.
    R01           The whole R01 check in one call: fresh run folder, the Dev pair (Plugin + LedgerDriver, Visible spike)
                  launched visibly on a copy of the VisibleSeed save, then the steps below with real input and a verdict
                  each, then the game closed. Exit 0 all steps passed, 1 a step failed, 2 refused or aborted.

  v0.2.0 actions (unchanged flow, paths now under -WorkDir\v020 or the -PackageDir/-ProbeDll/-SeedDir parameters):
    Preflight, Launch, Relaunch, State, Focus, Resume, Click, Wheel, Keys, Text, Still, Gif, Evidence, Close, Kill, Adopt.
  Watchdog is internal (started hidden by Launch and R01).

  Safety, every action that launches or sends input:
    - refuses when a SpaceEngineers2 process this run did not start is running, the pause file (-PauseFile, default
      ~\IF-PAUSE) exists, a cod process is running, free RAM is under -MinFreeRamGB (6), or <WorkDir>\STOP exists;
    - stops cleanly (WM_CLOSE, then kill after 60 s) when STOP or the pause file appears, a cod process starts, the
      deadline passes or the game exits; a hidden watchdog does the same if this driver dies;
    - pauses on human keyboard or mouse input (GetLastInputInfo, cursor movement while the panel is open) or a lost
      foreground: writes <run>\PAUSED and waits; delete PAUSED to resume (the step is redone from fresh state);
    - clicks only allowlisted panel controls (VisibleCheck.Verdicts.ps1) at boxes the panel itself reports;
    - takes no screenshots.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('R01Preflight', 'R01', 'Preflight', 'Launch', 'Relaunch', 'State', 'Focus', 'Resume', 'Click',
        'Wheel', 'Keys', 'Text', 'Still', 'Gif', 'Evidence', 'Close', 'Kill', 'Watchdog', 'Adopt')][string]$Action,
    # Every run folder, the STOP file and the v0.2.0 inputs live here. Outside the repo; no spaces or quotes.
    [string]$WorkDir = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'IndustrialFrontier\visible-check'),
    [string]$Game2Dir = $env:SE2_GAME2_DIR,
    [string]$SteamDir,
    [string]$PauseFile = (Join-Path $HOME 'IF-PAUSE'),
    [ValidateRange(1, 64)][double]$MinFreeRamGB = 6,
    # R01: the Build-SE2Ledger.ps1 manifest (ledger-build-info.json) of a clean checkout, its 40-hex source revision and
    # the VisibleSeed save folder (Test-SE2Lifecycle.ps1 -LedgerCase VisibleSeed: <run>\saves\visible-seed).
    [string]$LedgerBuildManifest,
    [ValidatePattern('^([0-9a-f]{40})?$')][string]$LedgerSource = '',
    [string]$SeedSave,
    # v0.2.0 inputs (default under <WorkDir>\v020).
    [string]$PackageDir,
    [string]$ProbeDll,
    [string]$SeedDir,
    [string]$RunDir,
    [int]$X = -1,
    [int]$Y = -1,
    [ValidateRange(-10, 10)][int]$Notches = 0,
    [ValidateSet('Ctrl+Shift+I', 'Esc', 'Enter', 'Tab', 'Backspace', 'Delete', 'Ctrl+A')][string]$Combo,
    [ValidatePattern('^[0-9]{1,6}$')][string]$Value,
    [ValidatePattern('^[a-z0-9-]{1,40}$')][string]$Name,
    [ValidateRange(10, 90)][int]$MaxMinutes = 50,
    [ValidateRange(10, 300)][int]$TimeoutSeconds = 90
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$Scripts = Join-Path $RepoRoot 'scripts'
. (Join-Path $Scripts 'SE2.Common.ps1')
. (Join-Path $Scripts 'SE2.SaveGuard.ps1')
. (Join-Path $Scripts 'SE2.PreparedBuild.ps1')
. (Join-Path $Scripts 'SE2.LedgerSmoke.ps1')
. (Join-Path $PSScriptRoot 'VisibleCheck.Verdicts.ps1')

$WorkDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($WorkDir).TrimEnd('\', '/')
if ($WorkDir -match '[\s";]') { Write-Output "REFUSED: -WorkDir must not contain spaces, quotes or semicolons: $WorkDir"; exit 2 }
if ($WorkDir.StartsWith($RepoRoot, [StringComparison]::OrdinalIgnoreCase)) { Write-Output 'REFUSED: -WorkDir is inside the repo'; exit 2 }
foreach ($name in 'LedgerBuildManifest', 'SeedSave', 'PackageDir', 'ProbeDll', 'SeedDir', 'RunDir') {
    $v = Get-Variable -Name $name -ValueOnly
    if ($v) { Set-Variable -Name $name -Value $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($v) }
}
$StopFile = Join-Path $WorkDir 'STOP'
$V020 = Join-Path $WorkDir 'v020'
if (-not $PackageDir) { $PackageDir = Join-Path $V020 'package' }
if (-not $ProbeDll) { $ProbeDll = Join-Path $V020 'probe-build\VisibleCheckProbe.dll' }
if (-not $SeedDir) { $SeedDir = Join-Path $V020 'seed' }
$PlayerDll = Join-Path $PackageDir 'IndustrialFrontier.SE2.Plugin.dll'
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
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO i);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
    public static uint LastInput() { var i = new LASTINPUTINFO(); i.cbSize = 8; GetLastInputInfo(ref i); return i.dwTime; }
    public static uint Send(INPUT[] inputs) { return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT))); }
    public static INPUT Key(ushort scan, bool ext, bool up) {
        var i = new INPUT(); i.type = 1; i.u.ki.wScan = scan; i.u.ki.dwFlags = 8u | (ext ? 1u : 0u) | (up ? 2u : 0u); return i; }
    public static INPUT Uni(char c, bool up) {
        var i = new INPUT(); i.type = 1; i.u.ki.wScan = c; i.u.ki.dwFlags = 4u | (up ? 2u : 0u); return i; }
    public static INPUT Mouse(int dx, int dy, int data, uint flags) {
        var i = new INPUT(); i.type = 0; i.u.mi.dx = dx; i.u.mi.dy = dy; i.u.mi.mouseData = data; i.u.mi.dwFlags = flags; return i; }
}
'@
$null = [VcNative]::SetProcessDpiAwarenessContext([IntPtr]-4)   # per-monitor v2: rects and SendInput in physical pixels

# Scancodes (set 1) and the extended flag. Only these keys are ever sent.
$KeyMap = @{ 'Ctrl+Shift+I' = @(@(0x1D, $false), @(0x2A, $false), @(0x17, $false)); 'Esc' = @(, @(0x01, $false)); 'Enter' = @(, @(0x1C, $false))
    'Tab' = @(, @(0x0F, $false)); 'Backspace' = @(, @(0x0E, $false)); 'Delete' = @(, @(0x53, $true)); 'Ctrl+A' = @(@(0x1D, $false), @(0x1E, $false))
    'Up' = @(, @(0x48, $true)); 'Down' = @(, @(0x50, $true)) }

function Write-Step([string]$Text) {
    $line = '{0:yyyy-MM-dd HH:mm:ss} {1} {2}' -f (Get-Date), $Action, $Text
    if ($RunDir -and (Test-Path -LiteralPath $RunDir)) { Add-Content -LiteralPath (Join-Path $RunDir 'actions.log') -Value $line }
    Write-Host $line   # the host, never the pipeline: helper return values stay clean
}
function Fail([string]$Text) { Write-Step ('REFUSED: ' + $Text); exit 2 }

function Get-ForeignSE2 { @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like 'SpaceEngineers2*' }) }
function Test-CodRunning { [bool](Get-Process -Name 'cod' -ErrorAction SilentlyContinue) }
function Get-FreeRamGB { [double](Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1MB }
function Get-Sha([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }
function Get-NewestOwnerWrite {
    if (-not (Test-Path -LiteralPath $OwnerData)) { return 'absent' }
    $n = Get-ChildItem -LiteralPath $OwnerData -Recurse -Force -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    if ($n) { 'ticks ' + $n.LastWriteTimeUtc.Ticks + ' (' + $n.LastWriteTimeUtc.ToString('u') + ')' } else { 'empty' }
}
function Get-SafetyProblems {
    Get-VCPreflightProblems -ForeignSE2 @(Get-ForeignSE2 | ForEach-Object Id) -PauseFileExists (Test-Path -LiteralPath $PauseFile) -PauseFile $PauseFile `
        -CodRunning (Test-CodRunning) -FreeRamGB (Get-FreeRamGB) -MinFreeRamGB $MinFreeRamGB -StopExists (Test-Path -LiteralPath $StopFile) -StopFile $StopFile
}

# ---- session (shared by v0.2.0 and R01) ----
function Get-RunFile { Join-Path $RunDir 'run.json' }
function Read-Run {
    if (-not $RunDir -or -not (Test-Path -LiteralPath (Get-RunFile))) { Fail 'no run folder (-RunDir)' }
    Get-Content -LiteralPath (Get-RunFile) -Raw | ConvertFrom-Json -AsHashtable
}
function Save-Run($run) { $run | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Get-RunFile) -Encoding utf8 }
function Get-OwnedProcess($run) {
    if (-not $run.pid) { return $null }
    $p = Get-Process -Id $run.pid -ErrorAction SilentlyContinue
    if (-not $p -or $p.StartTime.ToUniversalTime().Ticks -ne [long]$run.startTicks) { return $null }
    $p
}
function Get-Client([IntPtr]$h) {
    $r = [VcNative+RECT]::new(); $null = [VcNative]::GetClientRect($h, [ref]$r)
    $o = [VcNative+POINT]::new(); $null = [VcNative]::ClientToScreen($h, [ref]$o)
    [pscustomobject]@{ X = $o.X; Y = $o.Y; W = $r.R - $r.L; H = $r.B - $r.T }
}
function Get-Cursor { $c = [VcNative+POINT]::new(); $null = [VcNative]::GetCursorPos([ref]$c); $c }
function Set-Armed($run) {
    $c = Get-Cursor
    $run.cursor = @($c.X, $c.Y); $run.lastInput = [VcNative]::LastInput()
    Save-Run $run
}
function Send-MoveTo($pt) {
    # SetCursorPos, then small relative moves so the game sees pointer movement over the target.
    $null = [VcNative]::SetCursorPos($pt.X - 3, $pt.Y - 3)
    Start-Sleep -Milliseconds 60
    for ($i = 0; $i -lt 3; $i++) { $null = [VcNative]::Send(@([VcNative]::Mouse(1, 1, 0, 0x0001))); Start-Sleep -Milliseconds 30 }
    $null = [VcNative]::SetCursorPos($pt.X, $pt.Y)
    Start-Sleep -Milliseconds 150
}
function Send-LeftClick {
    $null = [VcNative]::Send(@([VcNative]::Mouse(0, 0, 0, 0x0002))); Start-Sleep -Milliseconds 70
    $null = [VcNative]::Send(@([VcNative]::Mouse(0, 0, 0, 0x0004)))
}
function Send-WheelNotches([int]$Count) {
    $step = [Math]::Sign($Count) * 120
    for ($i = 0; $i -lt [Math]::Abs($Count); $i++) { $null = [VcNative]::Send(@([VcNative]::Mouse(0, 0, $step, 0x0800))); Start-Sleep -Milliseconds 90 }
}
function Send-Chord([string]$Chord) {
    $keys = $KeyMap[$Chord]
    foreach ($k in $keys) { $null = [VcNative]::Send(@([VcNative]::Key([uint16]$k[0], $k[1], $false))); Start-Sleep -Milliseconds 40 }
    Start-Sleep -Milliseconds 60
    for ($i = $keys.Count - 1; $i -ge 0; $i--) { $null = [VcNative]::Send(@([VcNative]::Key([uint16]$keys[$i][0], $keys[$i][1], $true))); Start-Sleep -Milliseconds 40 }
}
function Send-Digits([string]$Digits) {
    if ($Digits -notmatch '^[0-9]{1,6}$') { throw 'digits only' }
    foreach ($ch in $Digits.ToCharArray()) { $null = [VcNative]::Send(@([VcNative]::Uni($ch, $false), [VcNative]::Uni($ch, $true))); Start-Sleep -Milliseconds 60 }
}

# SpaceEngineers2.exe is a launcher: the engine (window, logs, plugins) is its child process. Owns that child.
function Connect-Game($run) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $engine = $null
    while ($sw.Elapsed.TotalSeconds -lt 300 -and -not $engine) {
        foreach ($k in @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$([int]$run.launcherPid)" | Where-Object Name -like 'SpaceEngineers2*')) {
            $e = Get-Process -Id $k.ProcessId -ErrorAction SilentlyContinue
            if ($e -and $e.MainWindowHandle -ne [IntPtr]::Zero -and [VcNative]::IsWindowVisible($e.MainWindowHandle)) { $engine = $e }
        }
        if (-not $engine) {
            if (Test-Path -LiteralPath $StopFile) { break }
            Start-Sleep -Milliseconds 500
        }
    }
    if (-not $engine) { Fail 'no engine window after 300 s (or STOP)' }
    $p = $engine
    $run.pid = $p.Id; $run.startTicks = $p.StartTime.ToUniversalTime().Ticks
    Save-Run $run
    Write-Step "engine pid $($p.Id)"
    $null = [VcNative]::SetWindowPos($p.MainWindowHandle, [IntPtr]::Zero, 0, 0, 0, 0, 0x0001 -bor 0x0004)   # NOSIZE | NOZORDER
    $cl = Get-Client $p.MainWindowHandle
    Write-Step ("window 0x{0:X} client {1}x{2} at ({3},{4})" -f $p.MainWindowHandle.ToInt64(), $cl.W, $cl.H, $cl.X, $cl.Y)
    if ($run.ContainsKey('vcheckDir') -and $run.vcheckDir) { Set-Content -LiteralPath (Join-Path $run.vcheckDir 'fh-enable.request') -Value '' -NoNewline }
    $wdArgs = ('-NoProfile -File "{0}" -Action Watchdog -RunDir "{1}" -WorkDir "{2}" -PauseFile "{3}"' -f $PSCommandPath, $RunDir, $WorkDir, $PauseFile)
    $wd = Start-Process -FilePath (Get-Process -Id $PID).Path -WindowStyle Hidden -PassThru -ArgumentList $wdArgs
    Write-Step "watchdog pid $($wd.Id); deadline $($run.deadlineUtc); STOP file $StopFile; pause file $PauseFile"
    Set-Armed $run
}

function Close-Owned($run, [int]$wait) {
    $p = Get-OwnedProcess $run
    if (-not $p) { Write-Step 'owned process not running'; return $true }
    $p.Refresh()
    if ($p.MainWindowHandle -ne [IntPtr]::Zero) { $null = [VcNative]::PostMessage($p.MainWindowHandle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) }
    Write-Step "WM_CLOSE sent to pid $($p.Id); waiting up to $wait s"
    if ($p.WaitForExit($wait * 1000)) { Write-Step "pid $($p.Id) exited (code $($p.ExitCode))"; return $true }
    $false
}

# =====================================================================================================================
# R01 real-input check
# =====================================================================================================================

function Test-R01Preflight {
    $problems = [Collections.Generic.List[string]]::new()
    foreach ($p in @(Get-SafetyProblems)) { $problems.Add($p) }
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
    if (-not $SeedSave -or -not (Test-Path -LiteralPath $SeedSave -PathType Container)) { $problems.Add('-SeedSave (the VisibleSeed saves\visible-seed folder) missing') }
    elseif (@(Get-ChildItem -LiteralPath $SeedSave -Recurse -Force -File).Count -eq 0) { $problems.Add('-SeedSave is empty') }
    [pscustomobject]@{ Problems = @($problems); Installation = $installation; Identity = $identity; FreeRamGB = [Math]::Round((Get-FreeRamGB), 1)
        OwnerNewestWrite = Get-NewestOwnerWrite }
}

$script:R = $null

function Write-R01([string]$Text) { Write-Step $Text }
function Stop-R01([string]$Why) { throw ('VC-ABORT: ' + $Why) }

# Stop conditions checked between every action and while waiting.
function Assert-R01Running {
    if (Test-Path -LiteralPath $StopFile) { Stop-R01 'STOP file' }
    if (Test-Path -LiteralPath $PauseFile) { Stop-R01 ('pause file ' + $PauseFile) }
    if (Test-CodRunning) { Stop-R01 'a cod process started' }
    if ([DateTime]::UtcNow.Ticks -gt [long]$script:R.run.deadlineTicks) { Stop-R01 'deadline passed' }
    if (-not (Get-OwnedProcess $script:R.run)) { Stop-R01 'the game exited' }
}

function Set-R01Armed { Set-Armed $script:R.run }

function Get-R01Window {
    $p = Get-OwnedProcess $script:R.run
    if (-not $p) { Stop-R01 'the game exited' }
    $p.Refresh()
    $p.MainWindowHandle
}

# Human input or lost foreground: write PAUSED, wait for the owner to delete it, then re-arm and redo the step.
function Enter-R01Pause([string]$Why) {
    $paused = Join-Path $RunDir 'PAUSED'
    Set-Content -LiteralPath $paused -Value ("{0:o} {1}. Delete this file to resume; create {2} to stop." -f [DateTime]::UtcNow, $Why, $StopFile)
    Write-R01 "PAUSED: $Why (delete $paused to resume)"
    while (Test-Path -LiteralPath $paused) { Assert-R01Running; Start-Sleep -Seconds 1 }
    $h = Get-R01Window
    $null = [VcNative]::SetForegroundWindow($h)
    Start-Sleep -Milliseconds 800
    Set-R01Armed
    Write-R01 'resumed; redoing the step from fresh state'
    throw 'VC-REDO'
}

function Assert-R01Guard {
    Assert-R01Running
    $run = $script:R.run
    $h = Get-R01Window
    $panelOpen = $script:R.panelOpen
    $c = Get-Cursor
    $cursor = if ($panelOpen) { @($c.X, $c.Y) } else { @($run.cursor[0], $run.cursor[1]) }   # the game recentres a captured cursor
    if (Test-VCHumanInput -ArmedLastInput ([long]$run.lastInput) -LastInput ([long][VcNative]::LastInput()) -ArmedCursor @($run.cursor) -Cursor $cursor) {
        Enter-R01Pause 'human keyboard or mouse input'
    }
    if ([VcNative]::GetForegroundWindow() -ne $h) {
        if ($script:R.refocused -lt 3) {
            $script:R.refocused++
            $null = [VcNative]::SetForegroundWindow($h); Start-Sleep -Milliseconds 500
            Set-R01Armed
            if ([VcNative]::GetForegroundWindow() -eq $h) { Write-R01 'foreground regained (no human input seen)'; return $h }
        }
        Enter-R01Pause 'the game window lost the foreground'
    }
    if ([VcNative]::IsIconic($h)) { Enter-R01Pause 'the game window is minimized' }
    $h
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

# Waits for a FRESH state (a newer seq) that satisfies $Until; $null on timeout. Guards run every poll.
function Wait-R01State([scriptblock]$Until, [int]$Seconds, [string]$What) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $last = $null
    while ($sw.Elapsed.TotalSeconds -lt $Seconds) {
        $null = Assert-R01Guard
        $s = Read-R01State
        if ($s -and (Test-VCStateUsable $s) -and [long]$s.seq -gt $script:R.seq) {
            $script:R.seq = [long]$s.seq
            $script:R.panelOpen = ([string](Get-VCProp $s.ui 'panel') -ceq 'Open')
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
        Set-R01Armed
    }
    Get-R01Fresh "$ControlName position"
}

function Invoke-R01Click([string]$ControlName) {
    if (-not (Test-VCClickName $ControlName)) { throw "not an allowlisted control: $ControlName" }
    $s = Show-R01Control $ControlName
    $c = Get-VCControl $s $ControlName
    if (-not (Test-VCClickable $c)) { return $false }
    $pt = Get-R01ClientPoint @(Get-VCProp $c 'box') $s
    if (-not $pt) { Write-R01 "no client point for $ControlName"; return $false }
    $null = Assert-R01Guard
    Send-MoveTo $pt; Send-LeftClick
    Start-Sleep -Milliseconds 200
    Set-R01Armed
    Write-R01 "click $ControlName at ($($pt.X),$($pt.Y))"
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
    Set-R01Armed
    Write-R01 "tab $Header"
    [bool](Wait-R01State { param($x) [string](Get-VCProp $x.ui 'openTab') -ceq $Header } 10 "tab $Header open")
}

function Send-R01Chord([string]$Chord) {
    $null = Assert-R01Guard
    Send-Chord $Chord
    Start-Sleep -Milliseconds 150
    Set-R01Armed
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
            Set-R01Armed
            Write-R01 "click $ControlName item $Index at ($($pt.X),$($pt.Y))"
        } else {
            $from = [int](Get-VCProp $oc 'selectedIndex')
            $presses = if ($from -lt 0) { $Index + 1 } else { $Index - $from }
            $key = if ($presses -ge 0) { 'Down' } else { 'Up' }
            for ($i = 0; $i -lt [Math]::Abs($presses); $i++) { Send-R01Chord $key }
            Send-R01Chord 'Enter'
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
        Set-R01Armed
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

function Send-R01Request([string]$Op, [long]$Units = 0) {
    $script:R.requestSeq++
    $body = [ordered]@{ Seq = $script:R.requestSeq; Op = $Op; Units = $Units } | ConvertTo-Json -Compress
    $tmp = Join-Path $RunDir 'visible-request.json.tmp'
    Set-Content -LiteralPath $tmp -Value $body -NoNewline -Encoding ascii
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

# One step: the body returns a verdict; a pause redoes it (at most 3 times) from fresh state.
function Invoke-R01Step([string]$Step, [string]$How, [scriptblock]$Body) {
    Write-R01 "---- $Step"
    for ($redo = 0; $redo -le 3; $redo++) {
        try {
            $v = & $Body
            Add-R01Verdict $Step $How $v
            return [bool]$v.Pass
        } catch {
            if ($_.Exception.Message -ceq 'VC-REDO') { continue }
            throw
        }
    }
    Add-R01Verdict $Step $How (New-VCVerdict $false 'paused too often')
    $false
}

function Invoke-R01Bind([string]$Station, [string]$StationPrefix) {
    if (-not (Invoke-R01Tab 'Exchange')) { return New-VCVerdict $false 'Exchange tab' }
    $s = Wait-R01State { param($x) Test-VCClickable (Get-VCControl $x 'IfPanelExchangeBindStation') } 20 'bind station list'
    if (-not $s) { return New-VCVerdict $false 'bind station list not shown' }
    $index = Find-VCItemIndex @(Get-VCProp (Get-VCControl $s 'IfPanelExchangeBindStation') 'items') $StationPrefix
    if ($index -lt 0) { return New-VCVerdict $false "no single bind station item '$StationPrefix'" }
    if (-not (Select-R01Combo 'IfPanelExchangeBindStation' $index)) { return New-VCVerdict $false 'could not select the bind station' }
    # The candidate row whose distance is the probe's measured character-to-port distance, once eligible (the host's
    # conveyor settle window can take a minute). Refresh list when the row is missing.
    $candidate = -1; $sw = [Diagnostics.Stopwatch]::StartNew(); $lastRefresh = 0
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
    if (-not (Invoke-R01Click 'IfPanelExchangeBind')) { return New-VCVerdict $false 'Bind port click' }
    if (-not (Wait-R01State { param($x) Test-VCClickable (Get-VCControl $x 'IfPanelExchangeApplyBind') } 10 'Apply shown')) { return New-VCVerdict $false 'Apply not shown' }
    if (-not (Invoke-R01Click 'IfPanelExchangeApplyBind')) { return New-VCVerdict $false 'Apply click' }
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
    if (-not (Invoke-R01Click 'IfPanelExchangeConfirm')) { return & $fail 'Confirm click' }
    $after = Wait-R01State { param($x) [int](Get-VCProp $x.server 'receiptCount') -gt $count } 45 'a new receipt'
    if (-not $after) { return [pscustomobject]@{ Before = $before; After = $null; Verdict = (New-VCVerdict $false 'no receipt within 45 s') } }
    # One more fresh state, so the port read after the trade has settled.
    $after = Get-R01Fresh 'after the receipt'
    [pscustomobject]@{ Before = $before; After = $after; Verdict = (Test-VCTradeVerdict $before $after $Station $Side $Units) }
}

function Invoke-R01Check {
    $units = [long]$script:VCTradeUnits
    $all = $true

    $loaded = Invoke-R01Step 'load' 'visible-state: Active ledger, no Exchange, trading off, both seeded ports keyed >= 2 km apart, character <= 10 m from the quarry port' {
        $s = Wait-R01State { param($x) (Get-VCProp $x.server 'characterFound') -eq $true -and $null -ne (Get-VCProp $x.server 'ledgerMode') } 420 'world loaded'
        if (-not $s) { Stop-R01 'the world did not load (no visible state with a character in 420 s)' }
        $null = [VcNative]::SetForegroundWindow((Get-R01Window)); Start-Sleep -Seconds 2; Set-R01Armed
        Test-VCLoadVerdict (Get-R01Fresh)
    }
    # Not the seed (wrong ports, Exchange already set up...): nothing below would mean anything.
    if (-not $loaded) { return $false }

    $all = (Invoke-R01Step 'open-panel' 'Ctrl+Shift+I; ui.panel = Open on the top level' {
        $s = Get-R01Fresh
        if ([string](Get-VCProp $s.ui 'panel') -cne 'Open') { Send-R01Chord 'Ctrl+Shift+I' }
        $o = Wait-R01State { param($x) (Test-VCPanelVerdict $x $true).Pass } 15 'panel open'
        Test-VCPanelVerdict $(if ($o) { $o } else { Get-R01Fresh }) $true
    }) -and $all
    if (-not $script:R.panelOpen) { return $false }

    $s = Get-R01Fresh
    if ((Get-VCProp $s.server 'commandsPaused') -eq $true) {
        $script:R.allowedUntested = $true
        $all = (Invoke-R01Step 'allow-untested' 'Settings > Allow on untested build; server commandsPaused = false' {
            if (-not (Invoke-R01Tab 'Settings')) { return New-VCVerdict $false 'Settings tab' }
            $c = Get-VCControl (Get-R01Fresh) 'IfPanelAllowUntested'
            if ((Get-VCProp $c 'checked') -ne $true) { $null = Invoke-R01Click 'IfPanelAllowUntested' }
            $o = Wait-R01State { param($x) (Get-VCProp $x.server 'commandsPaused') -eq $false } 15 'commands resumed'
            New-VCVerdict ([bool]$o) ('commandsPaused ' + (Get-VCProp $(if ($o) { $o } else { Get-R01Fresh }).server 'commandsPaused'))
        }) -and $all
    }

    $all = (Invoke-R01Step 'trading-on' 'Settings > Frontier Exchange trading checkbox; checkbox, session setting and settings.json all true' {
        if (-not (Invoke-R01Tab 'Settings')) { return New-VCVerdict $false 'Settings tab' }
        $c = Get-VCControl (Get-R01Fresh) 'IfPanelExchangeTrading'
        if ((Get-VCProp $c 'checked') -ne $true) { $null = Invoke-R01Click 'IfPanelExchangeTrading' }
        $o = Wait-R01State { param($x) (Test-VCTradingVerdict $x $true (Get-R01SettingsTrading)).Pass } 15 'trading on'
        Test-VCTradingVerdict $(if ($o) { $o } else { Get-R01Fresh }) $true (Get-R01SettingsTrading)
    }) -and $all

    $all = (Invoke-R01Step 'setup' 'Exchange > Set up Exchange > Apply; server exchange = true, no bindings, not paused' {
        if (-not (Invoke-R01Tab 'Exchange')) { return New-VCVerdict $false 'Exchange tab' }
        if ((Get-VCProp (Get-R01Fresh).server 'exchange') -ne $true) {
            if (-not (Wait-R01State { param($x) Test-VCClickable (Get-VCControl $x 'IfPanelExchangeSetUp') } 20 'Set up shown')) { return New-VCVerdict $false 'Set up Exchange not shown' }
            if (-not (Invoke-R01Click 'IfPanelExchangeSetUp')) { return New-VCVerdict $false 'Set up click' }
            if (-not (Wait-R01State { param($x) Test-VCClickable (Get-VCControl $x 'IfPanelExchangeApplyBind') } 10 'Apply shown')) { return New-VCVerdict $false 'Apply not shown' }
            if (-not (Invoke-R01Click 'IfPanelExchangeApplyBind')) { return New-VCVerdict $false 'Apply click' }
        }
        $o = Wait-R01State { param($x) (Test-VCSetUpVerdict $x).Pass } 30 'Exchange set up'
        Test-VCSetUpVerdict $(if ($o) { $o } else { Get-R01Fresh })
    }) -and $all

    $all = (Invoke-R01Step 'bind-quarry' 'Exchange > bind station Quarry, the candidate row at the probe-measured distance, Bind port > Apply; server binding = the seeded quarry port key' {
        if ((Test-VCBindVerdict (Get-R01Fresh) $script:VCQuarry).Pass) { return Test-VCBindVerdict (Get-R01Fresh) $script:VCQuarry }
        Invoke-R01Bind $script:VCQuarry 'Quarry'
    }) -and $all

    $all = (Invoke-R01Step 'buy-quarry' "Exchange order Quarry / Buy / $units, Preview, Confirm; new Applied Buy receipt, credits -total, quarry port ore +$units, quarry stock -$units" {
        (Invoke-R01Trade $script:VCQuarry 'Quarry' 'Buy' $units).Verdict
    }) -and $all

    $all = (Invoke-R01Step 'haul' "Dev haul stand-in request (the player would carry the ore): quarry port ore -$units, foundry port ore +$units" {
        $before = Get-R01Fresh
        $after = Send-R01Request 'haul' $units
        if (-not $after) { return New-VCVerdict $false 'haul request not handled' }
        Test-VCHaulVerdict $before (Get-R01Fresh) $units $script:R.requestSeq
    }) -and $all

    $all = (Invoke-R01Step 'teleport-foundry' "Dev teleport request (2.3 km); character <= $($script:VCNearPortMeters) m from the foundry port" {
        $after = Send-R01Request 'teleport-foundry'
        if (-not $after) { return New-VCVerdict $false 'teleport request not handled' }
        Test-VCNearPortVerdict (Get-R01Fresh) $script:VCFoundry $script:R.requestSeq
    }) -and $all

    $all = (Invoke-R01Step 'bind-foundry' 'Exchange > bind station Foundry (Refresh list), candidate at the probe-measured distance, Bind port > Apply; both bindings = the seeded keys, ports >= 2 km apart' {
        if (-not (Test-VCBindVerdict (Get-R01Fresh) $script:VCFoundry).Pass) {
            $null = Invoke-R01Tab 'Exchange'
            $null = Invoke-R01Click 'IfPanelExchangeRefreshBind'
            $v = Invoke-R01Bind $script:VCFoundry 'Foundry'
            if (-not $v.Pass) { return $v }
        }
        Test-VCBothBoundVerdict (Get-R01Fresh)
    }) -and $all

    $all =(Invoke-R01Step 'sell-foundry' "Exchange order Foundry / Sell / $units, Preview, Confirm; new Applied Sell receipt, credits +total, foundry port ore -$units, foundry stock +$units, foundry bid lower" {
        $t = Invoke-R01Trade $script:VCFoundry 'Foundry' 'Sell' $units
        if (-not $t.Verdict.Pass) { return $t.Verdict }
        $script:R.afterSell = $t.After
        $drop = Test-VCBidDroppedVerdict $t.Before $t.After $script:VCFoundry
        New-VCVerdict $drop.Pass ($t.Verdict.Detail + '; ' + $drop.Detail)
    }) -and $all

    $all = (Invoke-R01Step 'bid-recovers' 'wait for the next economy tick; tick advanced and the foundry bid rose above its post-sale value' {
        if (-not $script:R.afterSell) { return New-VCVerdict $false 'no sale to compare' }
        $period = [double](Get-VCProp $script:R.afterSell.server 'periodMs')
        $wait = [int][Math]::Min(400, [Math]::Max(60, 2 * $period / 1000 + 30))
        $o = Wait-R01State { param($x) (Test-VCBidRecoveryVerdict $script:R.afterSell $x $script:VCFoundry).Pass } $wait 'an economy tick'
        Test-VCBidRecoveryVerdict $script:R.afterSell $(if ($o) { $o } else { Get-R01Fresh }) $script:VCFoundry
    }) -and $all

    $all = (Invoke-R01Step 'wheel' 'mouse wheel over the open tab: 3 notches down raise the scroll offset, 3 up lower it' {
        $tab = $null
        foreach ($t in 'Exchange', 'Diagnostics', 'Ledger', 'Settings') {
            if (-not (Invoke-R01Tab $t)) { continue }
            $sc = Get-VCProp (Get-R01Fresh).ui 'scroll'
            if ($sc -and [double](Get-VCProp $sc 'extentHeight') -gt [double](Get-VCProp $sc 'viewportHeight') + 40) { $tab = $t; break }
        }
        if (-not $tab) { return New-VCVerdict $false 'no tab overflows its viewport at this window size' }
        $s = Get-R01Fresh
        $pt = Get-R01ClientPoint @(Get-VCProp (Get-VCProp $s.ui 'scroll') 'box') $s
        if (-not $pt) { return New-VCVerdict $false 'no scroll viewer point' }
        $null = Assert-R01Guard; Send-MoveTo $pt; Send-WheelNotches 10; Start-Sleep -Milliseconds 400; Set-R01Armed
        $top = Get-R01Fresh 'scrolled to top'
        $null = Assert-R01Guard; Send-WheelNotches -3; Start-Sleep -Milliseconds 400; Set-R01Armed
        $down = Wait-R01State { param($x) (Test-VCWheelVerdict $top $x -1).Pass } 6 'offset increased'
        $vd = Test-VCWheelVerdict $top $(if ($down) { $down } else { Get-R01Fresh }) -1
        $mid = Get-R01Fresh
        $null = Assert-R01Guard; Send-WheelNotches 3; Start-Sleep -Milliseconds 400; Set-R01Armed
        $up = Wait-R01State { param($x) (Test-VCWheelVerdict $mid $x 1).Pass } 6 'offset decreased'
        $vu = Test-VCWheelVerdict $mid $(if ($up) { $up } else { Get-R01Fresh }) 1
        New-VCVerdict ($vd.Pass -and $vu.Pass) ("$tab tab: down " + $vd.Detail + '; up ' + $vu.Detail)
    }) -and $all

    $all = (Invoke-R01Step 'trading-off' 'Settings > Frontier Exchange trading checkbox off; checkbox, session setting and settings.json all false' {
        if (-not (Invoke-R01Tab 'Settings')) { return New-VCVerdict $false 'Settings tab' }
        $c = Get-VCControl (Get-R01Fresh) 'IfPanelExchangeTrading'
        if ((Get-VCProp $c 'checked') -ne $false) { $null = Invoke-R01Click 'IfPanelExchangeTrading' }
        $o = Wait-R01State { param($x) (Test-VCTradingVerdict $x $false (Get-R01SettingsTrading)).Pass } 15 'trading off'
        Test-VCTradingVerdict $(if ($o) { $o } else { Get-R01Fresh }) $false (Get-R01SettingsTrading)
    }) -and $all
    if ($script:R.allowedUntested) {
        $c = Get-VCControl (Get-R01Fresh) 'IfPanelAllowUntested'
        if ((Get-VCProp $c 'checked') -eq $true) { $null = Invoke-R01Click 'IfPanelAllowUntested' }
    }

    $all = (Invoke-R01Step 'close-panel' 'the panel Close button; ui.panel no longer Open' {
        if ($script:R.panelOpen) { $null = Invoke-R01Click 'IfLedgerClose' }
        $o = Wait-R01State { param($x) (Test-VCPanelVerdict $x $false).Pass } 10 'panel closed'
        Test-VCPanelVerdict $(if ($o) { $o } else { Get-R01Fresh }) $false
    }) -and $all
    $all
}

function Invoke-R01 {
    $pf = Test-R01Preflight
    if ($pf.Problems.Count) { Fail ($pf.Problems -join '; ') }
    $installation = $pf.Installation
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
    $probePath = Join-Path $RunDir 'ledger-probe.json'
    New-SE2LedgerProbe -RunId $runId -Spike Visible | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $probePath -Encoding ascii
    $deadline = [DateTime]::UtcNow.AddMinutes($MaxMinutes)
    $run = @{ mode = 'R01'; runId = $runId; appData = $appData; save = $save; deadlineTicks = $deadline.Ticks; deadlineUtc = $deadline.ToString('u')
        ownerNewestBefore = $pf.OwnerNewestWrite; ledgerSource = $LedgerSource; game = $pf.Identity; launches = @(); pid = 0; startTicks = 0
        cursor = @(0, 0); lastInput = 0 }
    Save-Run $run
    Write-Step "run folder $RunDir (deadline $($run.deadlineUtc))"

    $arguments = @('-allowMultiple', '-nosplash', '-windowed', '-forceDisableCrashReporting', ('-start:' + $save), ('-appData:' + $appData),
        ('-plugins:' + (Join-Path $deploy 'IndustrialFrontier.SE2.Plugin.dll') + ';' + (Join-Path $deploy 'IndustrialFrontier.SE2.LedgerDriver.dll')))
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
    $start.EnvironmentVariables['IF_R00_LEDGER_VISIBLE'] = '1'
    $launcher = [Diagnostics.Process]::Start($start)
    $run.launcherPid = $launcher.Id
    $run.launches += , @{ launcherPid = $launcher.Id; args = $arguments }
    Save-Run $run
    Write-Step ("started launcher pid {0}: {1}" -f $launcher.Id, ($arguments -join ' '))
    Connect-Game $run
    $run = Read-Run

    $script:R = @{ run = $run; seq = 0; panelOpen = $false; refocused = 0; requestSeq = 0; evidenceIndex = 0; lastText = $null; lastTimeout = $null
        verdicts = [Collections.Generic.List[object]]::new(); afterSell = $null; allowedUntested = $false }
    $outcome = 1; $aborted = $null
    $clock = [Diagnostics.Stopwatch]::StartNew()
    try {
        $ok = Invoke-R01Check
        $outcome = if ($ok) { 0 } else { 1 }
    } catch {
        $msg = $_.Exception.Message
        $aborted = if ($msg.StartsWith('VC-ABORT: ')) { $msg.Substring(10) } else { 'driver error: ' + $msg + ' @ ' + $_.InvocationInfo.PositionMessage }
        Write-R01 "ABORTED: $aborted"
        $outcome = 2
    }
    # Close the game (also after an abort), then the last verdict.
    $closed = Close-Owned (Read-Run) 120
    if (-not $closed) {
        $p = Get-OwnedProcess (Read-Run)
        if ($p) { Stop-Process -Id $p.Id -Force; Write-R01 "killed owned pid $($p.Id) after 120 s" }
    }
    if (-not $aborted) {
        Add-R01Verdict 'game-exit' 'WM_CLOSE to the owned window; the engine exits within 120 s' (New-VCVerdict $closed $(if ($closed) { 'exited' } else { 'killed after 120 s' }))
        if (-not $closed) { $outcome = 1 }
    }
    $obs = Join-Path $RunDir 'ledger-observations.jsonl'
    $now = Get-NewestOwnerWrite
    $summary = [ordered]@{ runId = $runId; outcome = @('pass', 'fail', 'aborted')[$outcome]; aborted = $aborted; minutes = [Math]::Round($clock.Elapsed.TotalMinutes, 1)
        steps = @($script:R.verdicts); ownerAppDataUntouched = ($now -eq $run.ownerNewestBefore)
        probeErrors = @(Get-Content -LiteralPath $obs -ErrorAction SilentlyContinue | Where-Object { $_ -match '"errorType":"[^"]' } | Select-Object -Last 20) }
    $summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $RunDir 'r01-result.json') -Encoding utf8
    Write-Output ''
    foreach ($v in $script:R.verdicts) { Write-Output ('{0,-5} {1,-18} {2}' -f $(if ($v.pass) { 'PASS' } else { 'FAIL' }), $v.step, $v.detail) }
    Write-Output ('R01 {0} in {1} min; owner %APPDATA%\SpaceEngineers2 {2}; result {3}' -f $summary.outcome.ToUpperInvariant(), $summary.minutes,
        $(if ($summary.ownerAppDataUntouched) { 'untouched' } else { 'CHANGED' }), (Join-Path $RunDir 'r01-result.json'))
    exit $outcome
}

# =====================================================================================================================
# v0.2.0 check (one action per call)
# =====================================================================================================================

function Get-SeedSave {
    $dirs = @(Get-ChildItem -LiteralPath $SeedDir -Directory -ErrorAction SilentlyContinue | Where-Object Name -like 'IF-R00-*')
    if ($dirs.Count -ne 1) { return $null }
    $dirs[0]
}

function Test-Preflight {
    $problems = [System.Collections.Generic.List[string]]::new()
    foreach ($p in @(Get-SafetyProblems)) { $problems.Add($p) }
    $build = ''
    try { $build = [string](Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir).SteamBuildId } catch { $problems.Add('game: ' + $_.Exception.Message) }
    $infoPath = Join-Path $PackageDir 'build-info.json'
    $infoText = if (Test-Path -LiteralPath $infoPath) { Get-Content -LiteralPath $infoPath -Raw } else { '' }
    if (-not $infoText) { $problems.Add("package build-info.json missing in $PackageDir") }
    elseif ($build -and $infoText -notmatch ('\b' + [regex]::Escape($build) + '\b')) { $problems.Add("retail build '$build' is not the build in the package's build-info.json (Keen update?)") }
    $sums = @{}
    foreach ($l in @(Get-Content -LiteralPath (Join-Path $PackageDir 'SHA256SUMS.txt') -ErrorAction SilentlyContinue)) {
        if ($l -match '^([0-9a-fA-F]{64})\s+\*?(.+)$') { $sums[$Matches[2].Trim()] = $Matches[1].ToUpperInvariant() }
    }
    if ($sums.Count -eq 0) { $problems.Add('package SHA256SUMS.txt missing or empty') }
    foreach ($f in $sums.Keys) {
        $p = Join-Path $PackageDir $f
        if (-not (Test-Path -LiteralPath $p)) { $problems.Add("package file missing: $f"); continue }
        if ((Get-Sha $p) -ne $sums[$f]) { $problems.Add("package hash mismatch: $f") }
    }
    $playerHash = if (Test-Path -LiteralPath $PlayerDll) { Get-Sha $PlayerDll } else { '' }
    if (-not $playerHash -or $infoText.IndexOf($playerHash, [StringComparison]::OrdinalIgnoreCase) -lt 0) { $problems.Add('Player DLL hash does not match build-info.json') }
    if (-not (Test-Path -LiteralPath $ProbeDll)) { $problems.Add('VisibleCheckProbe.dll not built') }
    $seed = Get-SeedSave
    if (-not $seed) { $problems.Add("seed save missing: exactly one IF-R00-* folder expected in $SeedDir") }
    [pscustomobject]@{
        Problems = @($problems); Build = $build; PlayerSha256 = $playerHash; ProbeSha256 = $(if (Test-Path $ProbeDll) { Get-Sha $ProbeDll })
        Seed = $(if ($seed) { $seed.FullName }); SteamRunning = [bool](Get-Process -Name steam -ErrorAction SilentlyContinue); OwnerNewestWrite = Get-NewestOwnerWrite
    }
}

function Assert-InputAllowed($run) {
    if (Test-Path -LiteralPath $StopFile) { Fail 'STOP file present' }
    if (Test-Path -LiteralPath $PauseFile) { Fail "pause file present: $PauseFile" }
    if (Test-CodRunning) { Fail 'a cod process is running' }
    if (Test-Path -LiteralPath (Join-Path $RunDir 'PAUSED')) { Fail 'PAUSED (human input seen); -Action Resume once the owner is clear' }
    if ([DateTime]::UtcNow.Ticks -gt [long]$run.deadlineTicks) { Fail 'run deadline passed' }
    $p = Get-OwnedProcess $run
    if (-not $p) { Fail 'owned game process is not running' }
    $p.Refresh(); $h = $p.MainWindowHandle
    if ($h -eq [IntPtr]::Zero -or -not [VcNative]::IsWindowVisible($h) -or [VcNative]::IsIconic($h)) { Fail 'owned window not visible' }
    if ([VcNative]::GetForegroundWindow() -ne $h) { Fail 'owned window is not the foreground window; -Action Focus first (or the owner is using another app)' }
    $c = Get-Cursor
    $last = [VcNative]::LastInput()
    if (Test-VCHumanInput -ArmedLastInput ([long]$run.lastInput) -LastInput ([long]$last) -ArmedCursor @($run.cursor) -Cursor @($c.X, $c.Y)) {
        Set-Content -LiteralPath (Join-Path $RunDir 'PAUSED') -Value ("human input at {0:o}: cursor ({1},{2}), input tick {3} vs {4}" -f [DateTime]::UtcNow, $c.X, $c.Y, $last, $run.lastInput)
        Fail 'human keyboard or mouse input since the last action; wrote PAUSED'
    }
    $h
}
function Get-ScreenPoint([IntPtr]$h) {
    $cl = Get-Client $h
    if ($X -lt 0 -or $Y -lt 0 -or $X -ge $cl.W -or $Y -ge $cl.H) { Fail "point ($X,$Y) is outside the client area $($cl.W)x$($cl.H)" }
    [pscustomobject]@{ X = $cl.X + $X; Y = $cl.Y + $Y }
}
function Complete-Input($run) { Start-Sleep -Milliseconds 150; Set-Armed $run }
function Request-Probe($run, [string]$file, [string]$body) { Set-Content -LiteralPath (Join-Path $run.vcheckDir $file) -Value $body -NoNewline }
function Get-ProbeLog($run) {
    $log = Join-Path $run.vcheckDir ('vcheck-' + $run.pid + '.log')
    if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log } else { @() }
}
function Start-Game($run) {
    $game2 = (Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir).Game2Dir
    $env:IF_VCHECK_DIR = $run.vcheckDir
    $arguments = @('-allowMultiple', '-nosplash', '-windowed', '-forceDisableCrashReporting', ('-start:' + $run.save),
        ('-appData:' + $run.appData), ('-plugins:' + $PlayerDll + ';' + $ProbeDll))
    $p = Start-Process -FilePath (Join-Path $game2 'SpaceEngineers2.exe') -WorkingDirectory $RunDir -ArgumentList $arguments -PassThru
    Remove-Item Env:IF_VCHECK_DIR
    $run.launcherPid = $p.Id; $run.launcherTicks = $p.StartTime.ToUniversalTime().Ticks
    $run.launches += , @{ launcherPid = $p.Id; args = $arguments }
    Save-Run $run
    Write-Step ("started launcher pid {0}: {1}" -f $p.Id, ($arguments -join ' '))
    Connect-Game $run
}

switch ($Action) {
    'R01Preflight' {
        $pf = Test-R01Preflight
        $pf | Select-Object Problems, @{ n = 'Game2Dir'; e = { if ($_.Installation) { $_.Installation.Game2Dir } } },
            @{ n = 'SteamBuildId'; e = { if ($_.Installation) { $_.Installation.SteamBuildId } } }, FreeRamGB, OwnerNewestWrite |
            Format-List | Out-String -Width 400 | Write-Output
        if ($pf.Problems.Count) { exit 2 }
        Write-Output 'R01 PREFLIGHT OK'
    }
    'R01' { Invoke-R01 }
    'Preflight' {
        $pf = Test-Preflight
        $pf | Format-List | Out-String | Write-Output
        if ($pf.Problems.Count) { exit 2 }
        Write-Output 'PREFLIGHT OK'
    }
    'Launch' {
        $pf = Test-Preflight
        if ($pf.Problems.Count) { Fail ($pf.Problems -join '; ') }
        $RunDir = Join-Path $V020 ('run-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
        $null = New-Item -ItemType Directory -Path $RunDir, (Join-Path $RunDir 'appdata'), (Join-Path $RunDir 'vcheck'), (Join-Path $RunDir 'evidence\frames')
        $seed = Get-SeedSave
        # As the harness: start in the run folder with its own steam_appid.txt (never written in the game install).
        '1133870' | Set-Content -LiteralPath (Join-Path $RunDir 'steam_appid.txt') -Encoding ascii
        $saves = Join-Path $RunDir 'appdata\AppData\SaveGames'
        $null = New-Item -ItemType Directory -Force -Path $saves
        Copy-Item -LiteralPath $seed.FullName -Destination $saves -Recurse
        if (-not (Test-Path -Path (Join-Path $saves ($seed.Name + '\*')))) { Fail 'seed copy failed' }
        $run = @{ appData = (Join-Path $RunDir 'appdata'); vcheckDir = (Join-Path $RunDir 'vcheck'); save = $seed.Name
            deadlineTicks = [DateTime]::UtcNow.AddMinutes($MaxMinutes).Ticks; deadlineUtc = [DateTime]::UtcNow.AddMinutes($MaxMinutes).ToString('u'); ownerNewestBefore = $pf.OwnerNewestWrite
            playerSha256 = $pf.PlayerSha256; probeSha256 = $pf.ProbeSha256; build = $pf.Build; launches = @(); pid = 0; startTicks = 0 }
        Save-Run $run
        Write-Step "run folder $RunDir"
        Start-Game $run
    }
    'Relaunch' {
        $run = Read-Run
        if (Get-OwnedProcess $run) { Fail 'the owned game is still running; Close first' }
        $problems = @(Get-SafetyProblems)
        if ($problems.Count) { Fail ($problems -join '; ') }
        if ([DateTime]::UtcNow.Ticks -gt [long]$run.deadlineTicks) { Fail 'run deadline passed' }
        Start-Game $run
    }
    'Adopt' {
        $run = Read-Run
        if (-not $run.launcherPid) { Fail 'no launcher pid' }
        Connect-Game $run
    }
    'State' {
        $run = Read-Run
        $p = Get-OwnedProcess $run
        $fg = [VcNative]::GetForegroundWindow(); $fgPid = 0u; $null = [VcNative]::GetWindowThreadProcessId($fg, [ref]$fgPid)
        $c = Get-Cursor
        $o = [ordered]@{ pid = $run.pid; alive = [bool]$p; foregroundPid = $fgPid; cursor = "$($c.X),$($c.Y)"; armedCursor = ($run.cursor -join ',')
            inputSinceArm = ([long][VcNative]::LastInput() -ne [long]$run.lastInput); paused = (Test-Path (Join-Path $RunDir 'PAUSED'))
            stop = (Test-Path $StopFile); pauseFile = (Test-Path $PauseFile); deadlineUtc = $run.deadlineUtc }
        if ($p) { $p.Refresh(); $cl = Get-Client $p.MainWindowHandle; $o.client = "$($cl.W)x$($cl.H) at ($($cl.X),$($cl.Y))"; $o.foreground = ($fg -eq $p.MainWindowHandle) }
        [pscustomobject]$o | Format-List | Out-String | Write-Output
    }
    'Focus' {
        $run = Read-Run
        if (Test-Path -LiteralPath $StopFile) { Fail 'STOP file present' }
        $p = Get-OwnedProcess $run
        if (-not $p) { Fail 'owned game process is not running' }
        $p.Refresh()
        $ok = [VcNative]::SetForegroundWindow($p.MainWindowHandle)
        Start-Sleep -Milliseconds 300
        Write-Step ("SetForegroundWindow={0}; foreground now ours={1}" -f $ok, ([VcNative]::GetForegroundWindow() -eq $p.MainWindowHandle))
        Set-Armed $run
    }
    'Resume' {
        $run = Read-Run
        Remove-Item -LiteralPath (Join-Path $RunDir 'PAUSED') -ErrorAction SilentlyContinue
        Set-Armed $run
        Write-Step 'guard re-armed'
    }
    'Click' {
        $run = Read-Run; $h = Assert-InputAllowed $run; $pt = Get-ScreenPoint $h
        Send-MoveTo $pt; Send-LeftClick
        Complete-Input $run; Write-Step "click client ($X,$Y)"
    }
    'Wheel' {
        $run = Read-Run; $h = Assert-InputAllowed $run; $pt = Get-ScreenPoint $h
        if ($Notches -eq 0) { Fail '-Notches required' }
        Send-MoveTo $pt; Send-WheelNotches $Notches
        Complete-Input $run; Write-Step "wheel $Notches at client ($X,$Y)"
    }
    'Keys' {
        $run = Read-Run; $null = Assert-InputAllowed $run
        Send-Chord $Combo
        Complete-Input $run; Write-Step "keys $Combo"
    }
    'Text' {
        $run = Read-Run; $null = Assert-InputAllowed $run
        if (-not $Value) { Fail '-Value required' }
        Send-Digits $Value
        Complete-Input $run; Write-Step "text '$Value'"
    }
    'Still' {
        # The game's own render target (VisibleCheckProbe), never the desktop.
        $run = Read-Run; if (-not $Name) { Fail '-Name required' }
        $p = Get-OwnedProcess $run; if (-not $p) { Fail 'owned game process is not running' }
        $p.Refresh(); $cl = Get-Client $p.MainWindowHandle
        Request-Probe $run ("still-$Name.request") ("{0}x{1}" -f $cl.W, $cl.H)
        $sw = [Diagnostics.Stopwatch]::StartNew()
        while ($sw.Elapsed.TotalSeconds -lt 20 -and -not ((Get-ProbeLog $run) -match "still $Name (done|failed)")) { Start-Sleep -Milliseconds 300 }
        $line = @((Get-ProbeLog $run) -match "still $Name ") | Select-Object -Last 1
        $png = Get-ChildItem -LiteralPath $run.appData -Recurse -Filter "$Name.png" -ErrorAction SilentlyContinue | Where-Object { $_.Directory.Name -eq 'vcheck' } | Select-Object -First 1
        if (-not $png) { Fail "no frame ($line)" }
        $dest = Join-Path $RunDir "evidence\frames\$Name.png"
        Copy-Item -LiteralPath $png.FullName -Destination $dest -Force
        Write-Step "frame $dest ($($png.Length) bytes; $line)"
    }
    'Gif' {
        $run = Read-Run; if (-not $Name) { Fail '-Name required' }
        if (-not (Get-OwnedProcess $run)) { Fail 'owned game process is not running' }
        Request-Probe $run ("gif-$Name.request") ''
        $logs = Join-Path $run.appData 'Temp\Logs'
        $file = "vcheck-$Name.gif"; $wrote = $null
        $sw = [Diagnostics.Stopwatch]::StartNew()
        while ($sw.Elapsed.TotalSeconds -lt 40 -and -not $wrote) {
            Start-Sleep -Milliseconds 500
            foreach ($log in Get-ChildItem -LiteralPath $logs -Filter "*_$($run.pid)_Render12.log" -ErrorAction SilentlyContinue) {
                $hit = @(Select-String -LiteralPath $log.FullName -SimpleMatch -Pattern '[FrameHistory]' | Where-Object { $_.Line -like "*Wrote*$file" -or $_.Line -like '*No frames*' -or $_.Line -like '*ignored*' } | Select-Object -Last 1)
                if ($hit.Count -and $sw.Elapsed.TotalSeconds -gt 1) { $wrote = $hit[0].Line }
            }
        }
        $gif = Get-ChildItem -LiteralPath (Join-Path $run.appData 'Temp\FrameHistory') -Filter $file -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $gif) { Fail "no GIF ($wrote)" }
        $dest = Join-Path $RunDir "evidence\frames\$file"
        Copy-Item -LiteralPath $gif.FullName -Destination $dest -Force
        Write-Step "gif $dest ($($gif.Length) bytes; $wrote)"
    }
    'Evidence' {
        $run = Read-Run
        $ev = Join-Path $RunDir 'evidence'
        $if = Join-Path $run.appData 'IndustrialFrontier'
        $settings = Join-Path $if 'settings.json'
        Write-Output ('settings.json: ' + $(if (Test-Path $settings) { Get-Content -LiteralPath $settings -Raw } else { '(none)' }))
        $lines = foreach ($log in Get-ChildItem -LiteralPath (Join-Path $if 'logs') -Filter 'session-*.log' -ErrorAction SilentlyContinue | Sort-Object LastWriteTimeUtc) {
            Get-Content -LiteralPath $log.FullName | Where-Object { $_ -match 'Ledger loaded|Enable|Exchange|trading|port|bind|Bind|order|Order|receipt|refus|Refus|error|Error|exception|Exception|Untested|Hotkey|Panel' } |
                ForEach-Object { $log.Name + ': ' + $_ }
        }
        $lines | Set-Content -LiteralPath (Join-Path $ev 'player-log-lines.txt') -Encoding utf8
        Write-Output "player log lines: $(@($lines).Count) (evidence\player-log-lines.txt); last 25:"
        @($lines) | Select-Object -Last 25 | Write-Output
        $zip = Get-ChildItem -LiteralPath (Join-Path $if 'bug-reports') -Filter '*.zip' -ErrorAction SilentlyContinue | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
        if ($zip) {
            $out = Join-Path $ev ('bugreport-' + $zip.BaseName)
            if (-not (Test-Path $out)) { Expand-Archive -LiteralPath $zip.FullName -DestinationPath $out }
            $ledger = Get-ChildItem -LiteralPath $out -Recurse -Filter 'ledger.json' | Select-Object -First 1
            Write-Output "bug report $($zip.Name) -> $out"
            if ($ledger) { Write-Output ('ledger.json: ' + (Get-Content -LiteralPath $ledger.FullName -Raw)) } else { Write-Output 'no ledger.json in the report' }
        } else { Write-Output 'no bug report yet' }
        Get-ChildItem -LiteralPath (Join-Path $run.appData 'AppData\SaveGames') -Directory -ErrorAction SilentlyContinue |
            ForEach-Object { Write-Output ("save {0} last write {1:o}" -f $_.Name, $_.LastWriteTimeUtc) }
        $now = Get-NewestOwnerWrite
        Write-Output ("owner %APPDATA%\SpaceEngineers2 newest write: before {0}, now {1} ({2})" -f $run.ownerNewestBefore, $now, $(if ($now -eq $run.ownerNewestBefore) { 'untouched' } else { 'CHANGED' }))
        if ($run.ContainsKey('vcheckDir') -and $run.vcheckDir) { Write-Output ("probe log: " + ((Get-ProbeLog $run) -join ' | ')) }
    }
    'Close' {
        $run = Read-Run
        if (-not (Close-Owned $run $TimeoutSeconds)) { Write-Step 'still running after WM_CLOSE; use -Action Kill'; exit 3 }
    }
    'Kill' {
        $run = Read-Run
        $p = Get-OwnedProcess $run
        if (-not $p) { Write-Step 'owned process not running' } else { Stop-Process -Id $p.Id -Force; Write-Step "killed owned pid $($p.Id)" }
    }
    'Watchdog' {
        $run = Read-Run
        $log = Join-Path $RunDir 'watchdog.log'
        Add-Content -LiteralPath $log -Value ("{0:o} watching pid {1}; STOP {2}; pause file {3}" -f [DateTime]::UtcNow, $run.pid, $StopFile, $PauseFile)
        $deadline = [long]$run.deadlineTicks
        while ($true) {
            Start-Sleep -Seconds 1
            $p = Get-OwnedProcess $run
            if (-not $p) { Add-Content -LiteralPath $log -Value ("{0:o} pid gone; exit" -f [DateTime]::UtcNow); break }
            $why = if (Test-Path -LiteralPath $StopFile) { 'STOP file' } elseif (Test-Path -LiteralPath $PauseFile) { 'pause file' } elseif (Test-CodRunning) { 'cod process' }
                elseif ([DateTime]::UtcNow.Ticks -gt $deadline + [TimeSpan]::FromMinutes(3).Ticks) { 'deadline' } else { $null }
            if ($why) {
                # The driver closes first on the same signals; the watchdog acts if it has not within a few seconds.
                Start-Sleep -Seconds 5
                if (-not (Get-OwnedProcess $run)) { break }
                Add-Content -LiteralPath $log -Value ("{0:o} {1}: WM_CLOSE" -f [DateTime]::UtcNow, $why)
                $p.Refresh()
                if ($p.MainWindowHandle -ne [IntPtr]::Zero) { $null = [VcNative]::PostMessage($p.MainWindowHandle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) }
                if (-not $p.WaitForExit(60000)) { Stop-Process -Id $p.Id -Force; Add-Content -LiteralPath $log -Value ("{0:o} killed" -f [DateTime]::UtcNow) }
                break
            }
        }
    }
}
