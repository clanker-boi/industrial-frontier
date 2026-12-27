# One-off launch-flag probe runner (docs/integration/LAUNCH-FLAGS-PROBE.md). Retail, Windows, test-only.
# A minimal copy of probes/harmony/Run-HarmonyProbe.ps1 (PR #66) with the same safety properties:
#  - refuses to start while ANY SpaceEngineers2 process is running;
#  - -hiddenWindow, -allowMultiple, -forceDisableCrashReporting, private -appData and working directory
#    inside -OutDir, the shipped EmptyWorld content (no save is loaded or written to the owner's profile);
#  - ordinary exit: WM_CLOSE to the owned engine window; on timeout only owned PIDs are stopped;
#  - aborts (stops owned PIDs) if an owned process ever shows a visible top-level window;
#  - records the newest write time in the owner's real %APPDATA%\SpaceEngineers2 before and after.
# Extra flags are allowlisted: -enableFrameHistory and -captureSpikes[:args]. -localDedicatedServer/-Client
# are refused: the local dedicated server binds 0.0.0.0:27015, logs on to Steam and advertises itself
# (see the findings doc), which is network beyond localhost.
# -PluginDir (optional) holds FrameHistoryProbe.dll; the runner then drives it with request files:
#   -RuntimeEnable  -> enable.request shortly after the world loads (SetFrameHistoryEnabled(true));
#   dump.request at load + DumpAfterSeconds (DumpFrameHistoryAnim into <appData>/Temp/FrameHistory).
param(
    [Parameter(Mandatory)][string]$Game2Dir,
    [Parameter(Mandatory)][string]$OutDir,
    [string[]]$Flags = @(),
    [string]$PluginDir,
    [switch]$RuntimeEnable,
    [ValidateRange(3, 300)][int]$DumpAfterSeconds = 20,
    [ValidateRange(5, 300)][int]$LingerSeconds = 30,
    [ValidateRange(60, 900)][int]$TimeoutSeconds = 300,
    # Needs the owner's permission: hidden launches while the PC is locked. It has not been shown that the game
    # renders, or leaves the focus alone, on a locked PC. It relaxes only the lock-screen check; every other gate rule applies.
    [switch]$AllowLockedSession
)
$ErrorActionPreference = 'Stop'
foreach ($f in $Flags) {
    if ($f -like '-localDedicated*') { throw "Refused: $f needs network beyond localhost (see LAUNCH-FLAGS-PROBE.md)." }
    if ($f -cnotmatch '^-(enableFrameHistory|captureSpikes(:[a-z0-9.,]+)?)$') { throw "Flag not allowlisted: $f" }
}
if (Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue) { throw 'Not launching: a SpaceEngineers2 process is already running.' }
$exe = Join-Path $Game2Dir 'SpaceEngineers2.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw 'SpaceEngineers2.exe not found in Game2Dir.' }
$ownerData = Join-Path $env:APPDATA 'SpaceEngineers2'
function Get-NewestWrite([string]$p) {
    if (-not (Test-Path -LiteralPath $p)) { return $null }
    $n = Get-ChildItem -LiteralPath $p -Recurse -File -Force -ErrorAction SilentlyContinue | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    if ($n) { $n.LastWriteTimeUtc.ToString('o') } else { $null }
}
$ownerBefore = Get-NewestWrite $ownerData
$runId = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
$root = Join-Path ([IO.Path]::GetFullPath($OutDir)) $runId
$appData = Join-Path $root 'appdata'; $probeLogs = Join-Path $root 'probe-logs'; $deploy = Join-Path $root 'deploy'
New-Item -ItemType Directory -Path $appData, $probeLogs -Force | Out-Null
'1133870' | Set-Content -LiteralPath (Join-Path $root 'steam_appid.txt') -Encoding ascii
$arguments = @('-allowMultiple', '-hiddenWindow', '-nosplash', '-windowed', '-forceDisableCrashReporting',
    '-startContent:EmptyWorld', ('-appData:' + $appData)) + $Flags
if ($PluginDir) {
    New-Item -ItemType Directory -Path $deploy -Force | Out-Null
    Copy-Item -Path (Join-Path $PluginDir 'FrameHistoryProbe.dll') -Destination $deploy
    $arguments += ('-plugins:' + (Join-Path $deploy 'FrameHistoryProbe.dll'))
}
if (@($arguments | Where-Object { $_.Contains('"') }).Count) { throw 'Unexpected quote in launch arguments.' }

if (-not ('IFFlagProbeWindows' -as [type])) {
    Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class IFFlagProbeWindows {
    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int m);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int m);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    private static List<IntPtr> Of(HashSet<int> pids, bool visibleOnly, bool gameOnly) {
        var t = new List<IntPtr>();
        EnumWindows((h, _) => { uint pid; GetWindowThreadProcessId(h, out pid); if (!pids.Contains((int)pid)) return true;
            if (visibleOnly && !IsWindowVisible(h)) return true;
            if (gameOnly) { var c = new StringBuilder(256); GetClassName(h, c, 256); var x = new StringBuilder(256); GetWindowText(h, x, 256);
                if (!(c.ToString().StartsWith("WindowsForms10.Window", StringComparison.Ordinal) &&
                      x.ToString().IndexOf("Space Engineers", StringComparison.OrdinalIgnoreCase) >= 0)) return true; }
            t.Add(h); return true; }, IntPtr.Zero);
        return t;
    }
    public static string[] Visible(HashSet<int> pids) {
        var r = new List<string>();
        foreach (var h in Of(pids, true, false)) { var c = new StringBuilder(256); GetClassName(h, c, 256); var x = new StringBuilder(256); GetWindowText(h, x, 256); r.Add(c + " | " + x); }
        return r.ToArray();
    }
    public static int CloseGameWindows(int processId) {
        var t = Of(new HashSet<int> { processId }, false, true);
        foreach (var h in t) PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero);
        return t.Count;
    }
}
'@
}
$start = [Diagnostics.ProcessStartInfo]::new($exe)
$start.WorkingDirectory = $root; $start.UseShellExecute = $false; $start.CreateNoWindow = $true
$start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
$start.Arguments = ($arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
foreach ($n in @('DOTNET_ROOT', 'DOTNET_ROOT(x86)', 'DOTNET_ROOT_X64', 'DOTNET_ROOT_X86')) { if ($start.EnvironmentVariables.ContainsKey($n)) { $start.EnvironmentVariables.Remove($n) } }
if ($PluginDir) { $start.EnvironmentVariables['IF_FPROBE_LOG_DIR'] = $probeLogs }
$logs = Join-Path $appData 'Temp/Logs'
$fhDir = Join-Path $appData 'Temp/FrameHistory'
. (Join-Path $PSScriptRoot '../../scripts/SE2.HiddenLaunchGate.ps1')
. (Join-Path $PSScriptRoot '../../scripts/SE2.FocusMonitor.ps1')
. (Join-Path $PSScriptRoot '../../scripts/SE2.StopSweep.ps1')
# Read-only gate and focus monitor, as in Test-SE2Lifecycle.ps1: no foreground guard and no lock here.
Initialize-SE2FocusMonitor
$launchGate = Assert-SE2HiddenLaunchAllowed -AllowLockedSession:$AllowLockedSession
$focusMonitor = Start-SE2FocusMonitor
$focusRaw = $null; $focusHit = $false; $gateStop = $null; $sweep = $null
try { $process = [Diagnostics.Process]::Start($start) } catch { $focusMonitor.Stop(); throw }
$focusMonitor.AddOwned($process.Id)
$owned = [Collections.Generic.HashSet[int]]::new(); $null = $owned.Add($process.Id)
$foreign = [Collections.Generic.HashSet[int]]::new(); $reporters = [Collections.Generic.HashSet[int]]::new()
$visible = [Collections.Generic.List[string]]::new()
$deadline = [DateTimeOffset]::UtcNow.AddSeconds($TimeoutSeconds); $lastSeen = [DateTimeOffset]::UtcNow; $t0 = [DateTimeOffset]::UtcNow
$loadedAt = $null; $closeAt = $null; $enginePid = $null; $timedOut = $false; $finished = $false; $aborted = $false
$stopped = 0; $closed = 0; $enableAt = $null; $dumpAt = $null; $gifSeenAt = $null
try {
    do {
        $now = [DateTimeOffset]::UtcNow
        $all = @(Get-CimInstance Win32_Process -Filter "Name = 'SpaceEngineers2.exe'")
        $running = @($all | Where-Object { $_.CommandLine -and $_.CommandLine.IndexOf($root, [StringComparison]::OrdinalIgnoreCase) -ge 0 -and
            ($owned.Contains([int]$_.ProcessId) -or $owned.Contains([int]$_.ParentProcessId)) })
        foreach ($c in $running) { $null = $owned.Add([int]$c.ProcessId); $focusMonitor.AddOwned([int]$c.ProcessId) }
        if ($focusMonitor.AnyForeground([int[]]@($owned))) { $focusHit = $true; break }
        # Until the world has loaded, stop if the start became unsafe or the PC is in use again.
        if ($null -eq $loadedAt) { $gateStop = Get-SE2HiddenLaunchStop $launchGate; if ($gateStop) { break } }
        foreach ($o in $all) {
            $id = [int]$o.ProcessId; if ($owned.Contains($id)) { continue }
            if ($owned.Contains([int]$o.ParentProcessId) -and $o.CommandLine -and $o.CommandLine.Contains('-forceEnableCrashReporting')) {
                if ($reporters.Add($id)) { Stop-Process -Id $id -ErrorAction SilentlyContinue; $stopped++ }; continue }
            $null = $foreign.Add($id)
        }
        $vis = @([IFFlagProbeWindows]::Visible($owned))
        if ($vis.Count) { foreach ($v in $vis) { $visible.Add(('{0:N1}s {1}' -f ($now - $t0).TotalSeconds, $v)) }; $aborted = $true; break }
        if ($running.Count) { $lastSeen = $now }
        if ($running.Count -and $null -eq $loadedAt) {
            foreach ($c in $running) {
                $l = @(Get-ChildItem -LiteralPath $logs -Filter ('SpaceEngineers2*_' + $c.ProcessId + '.log') -File -ErrorAction SilentlyContinue)
                if ($l.Count -eq 1 -and (Select-String -LiteralPath $l[0].FullName -SimpleMatch -Quiet 'LOADING_TIME_FULL|WorldTransitionToGame')) {
                    $loadedAt = $now; $enginePid = [int]$c.ProcessId; break }
            }
        } elseif ($running.Count -and $null -eq $closeAt) {
            $inWorld = ($now - $loadedAt).TotalSeconds
            if ($PluginDir -and $RuntimeEnable -and $null -eq $enableAt -and $inWorld -ge 2) {
                New-Item -ItemType File -Path (Join-Path $probeLogs 'enable.request') -Force | Out-Null; $enableAt = $inWorld }
            if ($PluginDir -and $null -eq $dumpAt -and $inWorld -ge $DumpAfterSeconds) {
                New-Item -ItemType File -Path (Join-Path $probeLogs 'dump.request') -Force | Out-Null; $dumpAt = $inWorld }
            if ($null -ne $dumpAt -and $null -eq $gifSeenAt -and @(Get-ChildItem -LiteralPath $fhDir -Filter *.gif -File -ErrorAction SilentlyContinue | Where-Object Length -gt 0).Count) {
                $gifSeenAt = $inWorld }
            $dumpSettled = (-not $PluginDir) -or ($null -ne $gifSeenAt -and $inWorld -ge $gifSeenAt + 3) -or ($null -ne $dumpAt -and $inWorld -ge $dumpAt + 20)
            if ($inWorld -ge $LingerSeconds -and $dumpSettled) {
                $closed = [IFFlagProbeWindows]::CloseGameWindows($enginePid); if ($closed) { $closeAt = $now } }
        }
        if (-not $running.Count -and $process.HasExited -and ($now - $lastSeen).TotalSeconds -ge 10) { $finished = $true; break }
        if ($now -ge $deadline) { $timedOut = $true; break }
        Start-Sleep -Milliseconds 500
    } while ($true)
} finally {
    try { if (-not $finished) {
        $rem = @(Get-CimInstance Win32_Process -Filter "Name = 'SpaceEngineers2.exe'" | Where-Object {
            $owned.Contains([int]$_.ProcessId) -and $_.CommandLine -and $_.CommandLine.IndexOf($root, [StringComparison]::OrdinalIgnoreCase) -ge 0 })
        foreach ($c in $rem) { Stop-Process -Id $c.ProcessId -ErrorAction SilentlyContinue; $stopped++ }
        foreach ($c in $rem) { try { $null = (Get-Process -Id $c.ProcessId -ErrorAction Stop).WaitForExit(15000) } catch { } }
        # The stop may have landed while the launcher was starting the engine: look again for a process of this run.
        $sweep = Stop-SE2LateProcesses -Launcher $process -AppData $appData
        foreach ($late in $sweep.foundPids) { if ($owned.Add($late)) { $stopped++ } }
    } } finally { $focusRaw = Stop-SE2FocusMonitor $focusMonitor }
}
$focus = Get-SE2FocusSummary -Events $focusRaw.events -SampleCount $focusRaw.sampleCount -OwnedPids @($owned) `
    -IntervalMs $focusRaw.intervalMs -LiveOwnedSamples $focusRaw.liveOwnedSamples -EventsTruncated:$focusRaw.eventsTruncated
$focusViolation = Get-SE2FocusViolationMessage $focus
$exitCode = $(if ($process.HasExited) { $process.ExitCode } else { $null })
$allLogs = @(Get-ChildItem -LiteralPath $appData -Recurse -Filter *.log -File -ErrorAction SilentlyContinue)
$interesting = @(foreach ($l in $allLogs) { Select-String -LiteralPath $l.FullName -Pattern '\[FrameHistory\]|\[SpikeCapture\]|Optick|enableFrameHistory|captureSpikes' |
    ForEach-Object { ($l.Name -replace '_\d+\.log$', '') + ': ' + ($_.Line -replace '^.*?->\s+', '').Trim() } })
function Read-Gif([IO.FileInfo]$f) {
    $b = [IO.File]::ReadAllBytes($f.FullName)
    $ok = $b.Length -gt 10 -and [Text.Encoding]::ASCII.GetString($b, 0, 6) -match '^GIF8[79]a$'
    $frames = 0; for ($i = 0; $i -lt $b.Length - 3; $i++) { if ($b[$i] -eq 0x21 -and $b[$i + 1] -eq 0xF9 -and $b[$i + 2] -eq 0x04) { $frames++ } }
    [ordered]@{ name = $f.Name; bytes = $f.Length; gif = $ok; width = $(if ($ok) { [BitConverter]::ToUInt16($b, 6) }); height = $(if ($ok) { [BitConverter]::ToUInt16($b, 8) }); graphicControlBlocks = $frames;
        insideAppData = $f.FullName.StartsWith($appData, [StringComparison]::OrdinalIgnoreCase) }
}
$tempDir = Join-Path $appData 'Temp'
$artifacts = @(Get-ChildItem -LiteralPath $tempDir -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.DirectoryName -notlike (Join-Path $tempDir 'Logs*') } |
    ForEach-Object { if ($_.Extension -eq '.gif') { Read-Gif $_ } else { [ordered]@{ name = $_.FullName.Substring($tempDir.Length + 1); bytes = $_.Length } } })
$probe = @(Get-ChildItem -LiteralPath $probeLogs -Filter 'fprobe-*.log' -File -ErrorAction SilentlyContinue | ForEach-Object { Get-Content -LiteralPath $_.FullName } | ForEach-Object { $_ -replace '^\S+ ', '' -replace [regex]::Escape($root), '<run>' })
$gameLog = $(if ($enginePid) { @($allLogs | Where-Object { $_.Name -like ('*_' + $enginePid + '.log') -and $_.DirectoryName -eq (Get-Item $logs).FullName }) } else { @() })
$lines = $(if ($gameLog.Count -ge 1) { @(Get-Content -LiteralPath $gameLog[0].FullName) } else { @() })
$ownerAfter = Get-NewestWrite $ownerData
$summary = [ordered]@{
    runId = $runId; flags = $Flags; plugin = [bool]$PluginDir; runtimeEnable = [bool]$RuntimeEnable
    timedOut = $timedOut; finished = $finished; abortedOnVisibleWindow = $aborted; visibleWindows = @($visible); exitCode = $exitCode
    enginePid = $enginePid; worldLoaded = ($null -ne $loadedAt); closeWindowCount = $closed
    enableRequestAtSec = $enableAt; dumpRequestAtSec = $dumpAt; gifSeenAtSec = $gifSeenAt
    ownedProcesses = $owned.Count; stoppedProcesses = $stopped; crashReporters = $reporters.Count; foreignProcesses = $foreign.Count
    cleanEngineShutdown = (@($lines | Where-Object { $_.Contains('[VRAGE_CORE]: Disposing logs and creating termination log.') }).Count -eq 1)
    logFiles = @($allLogs | ForEach-Object { $_.FullName.Substring($appData.Length + 1) -replace '_\d+\.log$', '_<pid>.log' } | Sort-Object -Unique)
    flagLogLines = @($interesting | Select-Object -First 40); tempArtifacts = $artifacts; probeLog = $probe
    ownerDataNewestWriteBefore = $ownerBefore; ownerDataNewestWriteAfter = $ownerAfter; ownerDataUntouched = ($ownerBefore -eq $ownerAfter)
    se2ProcessesLeft = @(Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue).Count
}
$summary['focus'] = $focus; $summary['focusDetail'] = Get-SE2FocusDetail $focusRaw; $summary['cleanupVerified'] = $(if ($sweep) { $sweep.verified } else { $null }); $summary['launchGate'] = Get-SE2LaunchGateRecord $launchGate $gateStop
$summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $root 'probe-summary.json') -Encoding utf8
$summary | ConvertTo-Json -Depth 6
$cleanupFailure = Get-SE2CleanupFailure $sweep
if ($cleanupFailure) { Write-Host $cleanupFailure -ForegroundColor Red }
if ($focusViolation) { throw $focusViolation }
if ($focusHit) { throw 'The focus monitor saw the game in the foreground; this launch FAILS.' }
if ($cleanupFailure) { throw $cleanupFailure }
if ($gateStop) { throw ('HIDDEN LAUNCH STOPPED: ' + $gateStop + '. The game was stopped; this is NOT a pass.') }
