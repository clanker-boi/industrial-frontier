# One-off Harmony load probe runner (docs/integration/HARMONY-PROBE.md). Retail, Windows, test-only.
# A minimal copy of Test-SE2Lifecycle.ps1 -Mode PluginOnly with the same safety properties:
#  - refuses to start while ANY SpaceEngineers2 process is running (no -AllowExistingInstances);
#  - hidden window, private -appData and working directory inside -OutDir, -forceDisableCrashReporting,
#    the shipped EmptyWorld content (no save is loaded or written to the owner's profile);
#  - ordinary exit: WM_CLOSE to the owned engine window after the world loads;
#  - crash-report senders restarted by an owned process are stopped; on timeout only owned PIDs are stopped.
# -BuildDir holds HarmonyProbe.dll and 0Harmony.dll (dotnet build ... -o <BuildDir>); every *.dll is
# deployed side by side, as Keen's run-game.ps1 does.
param(
    [Parameter(Mandatory)][string]$Game2Dir,
    [Parameter(Mandatory)][string]$BuildDir,
    [Parameter(Mandatory)][string]$OutDir,
    [switch]$Eager,
    [ValidateRange(60, 600)][int]$TimeoutSeconds = 240,
    [ValidateRange(5, 120)][int]$LingerSeconds = 20,
    # Needs the owner's permission: hidden launches while the PC is locked. It has not been shown that the game
    # renders, or leaves the focus alone, on a locked PC. It relaxes only the lock-screen check; every other gate rule applies.
    [switch]$AllowLockedSession
)
$ErrorActionPreference = 'Stop'
if (Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue) { throw 'Not launching: a SpaceEngineers2 process is already running.' }
$exe = Join-Path $Game2Dir 'SpaceEngineers2.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw 'SpaceEngineers2.exe not found in Game2Dir.' }
$runId = [Guid]::NewGuid().ToString('N')
$root = Join-Path ([IO.Path]::GetFullPath($OutDir)) $runId
$deploy = Join-Path $root 'deploy'; $appData = Join-Path $root 'appdata'; $probeLogs = Join-Path $root 'probe-logs'
New-Item -ItemType Directory -Path $deploy, $appData, $probeLogs -Force | Out-Null
Copy-Item -Path (Join-Path $BuildDir '*.dll') -Destination $deploy
'1133870' | Set-Content -LiteralPath (Join-Path $root 'steam_appid.txt') -Encoding ascii
$plugin = Join-Path $deploy 'HarmonyProbe.dll'
$arguments = @('-allowMultiple', '-hiddenWindow', '-nosplash', '-windowed', '-forceDisableCrashReporting',
    '-startContent:EmptyWorld', ('-appData:' + $appData), ('-plugins:' + $plugin))
if (@($arguments | Where-Object { $_.Contains('"') }).Count) { throw 'Unexpected quote in launch arguments.' }

if (-not ('IFProbeWindowClose' -as [type])) {
    Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class IFProbeWindowClose {
    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int m);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int m);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    public static int CloseGameWindows(int processId) {
        var t = new List<IntPtr>();
        EnumWindows((h, _) => { uint pid; GetWindowThreadProcessId(h, out pid); if (pid != (uint)processId) return true;
            var c = new StringBuilder(256); GetClassName(h, c, 256); var x = new StringBuilder(256); GetWindowText(h, x, 256);
            if (c.ToString().StartsWith("WindowsForms10.Window", StringComparison.Ordinal) &&
                x.ToString().IndexOf("Space Engineers", StringComparison.OrdinalIgnoreCase) >= 0) t.Add(h);
            return true; }, IntPtr.Zero);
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
$start.EnvironmentVariables['IF_HPROBE_LOG_DIR'] = $probeLogs
$start.EnvironmentVariables['IF_HPROBE_EAGER'] = $(if ($Eager) { '1' } else { '0' })
$logs = Join-Path $appData 'Temp/Logs'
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
$deadline = [DateTimeOffset]::UtcNow.AddSeconds($TimeoutSeconds); $lastSeen = [DateTimeOffset]::UtcNow
$loadedAt = $null; $closeAt = $null; $enginePid = $null; $timedOut = $false; $finished = $false; $stopped = 0; $closed = 0
try {
    do {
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
        if ($running.Count) { $lastSeen = [DateTimeOffset]::UtcNow }
        if ($running.Count -and $null -eq $loadedAt) {
            foreach ($c in $running) {
                $l = @(Get-ChildItem -LiteralPath $logs -Filter ('SpaceEngineers2_*_' + $c.ProcessId + '.log') -File -ErrorAction SilentlyContinue)
                if ($l.Count -eq 1 -and (Select-String -LiteralPath $l[0].FullName -SimpleMatch -Quiet 'LOADING_TIME_FULL|WorldTransitionToGame')) {
                    $loadedAt = [DateTimeOffset]::UtcNow; $enginePid = [int]$c.ProcessId; break }
            }
        } elseif ($running.Count -and $null -eq $closeAt -and ([DateTimeOffset]::UtcNow - $loadedAt).TotalSeconds -ge $LingerSeconds) {
            $closed = [IFProbeWindowClose]::CloseGameWindows($enginePid); if ($closed) { $closeAt = [DateTimeOffset]::UtcNow }
        }
        if (-not $running.Count -and $process.HasExited -and ([DateTimeOffset]::UtcNow - $lastSeen).TotalSeconds -ge 10) { $finished = $true; break }
        if ([DateTimeOffset]::UtcNow -ge $deadline) { $timedOut = $true; break }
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
$gameLog = $(if ($enginePid) { @(Get-ChildItem -LiteralPath $logs -Filter ('SpaceEngineers2_*_' + $enginePid + '.log') -File) } else { @() })
$lines = $(if ($gameLog.Count -eq 1) { @(Get-Content -LiteralPath $gameLog[0].FullName) } else { @() })
$probeLog = $(if ($enginePid) { Join-Path $probeLogs ('hprobe-' + $enginePid + '.log') } else { $null })
$probe = $(if ($probeLog -and (Test-Path -LiteralPath $probeLog)) { @(Get-Content -LiteralPath $probeLog) } else { @() })
function Count([string]$t) { @($lines | Where-Object { $_.Contains($t) }).Count }
$warnings = @($lines | Where-Object { $_ -match ' - [^>]*->  (Warning|Error): ' } | ForEach-Object { ($_ -replace '^.*->  ', '') })
$summary = [ordered]@{
    runId = $runId; eager = [bool]$Eager; harmonyFile = (Get-Item (Join-Path $deploy '0Harmony.dll')).VersionInfo.FileVersion
    timedOut = $timedOut; finished = $finished; exitCode = $exitCode; enginePid = $enginePid; worldLoaded = ($null -ne $loadedAt)
    closeWindowCount = $closed; ownedProcesses = $owned.Count; stoppedProcesses = $stopped; crashReporters = $reporters.Count; foreignProcesses = $foreign.Count
    cleanEngineShutdown = ((Count '[VRAGE_CORE]: Disposing logs and creating termination log.') -eq 1)
    moduleScanListsHarmony = ((@($lines | Where-Object { $_.Contains('Loaded modules: [') -and $_.Contains('0Harmony.dll') }).Count) -gt 0)
    blacklistWarning = ((Count 'Blacklisted module detected: 0Harmony.dll') -gt 0)
    restartToReport = ((Count 'Restarting To Report') -gt 0)
    warningsOrErrors = $warnings.Count; firstWarnings = @($warnings | Select-Object -First 5)
    probeHarmonyLoaded = @($probe | Where-Object { $_ -match 'Harmony loaded: |0Harmony assembly loaded: ' } | ForEach-Object { $_ -replace '^\S+ ', '' })
    probePatched = (@($probe | Where-Object { $_.Contains('patched Scene.Tick') }).Count -gt 0)
    probePostfixFired = (@($probe | Where-Object { $_.Contains('postfix fired') }).Count -gt 0)
    probeUnpatched = @($probe | Where-Object { $_.Contains('unpatched;') } | ForEach-Object { $_ -replace '^\S+ ', '' })
    probeLog = @($probe | ForEach-Object { $_ -replace '^\S+ ', '' })
}
$summary['focus'] = $focus; $summary['focusDetail'] = Get-SE2FocusDetail $focusRaw; $summary['cleanupVerified'] = $(if ($sweep) { $sweep.verified } else { $null }); $summary['launchGate'] = Get-SE2LaunchGateRecord $launchGate $gateStop
$summary | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $root 'probe-summary.json') -Encoding utf8
$summary | ConvertTo-Json -Depth 5
$cleanupFailure = Get-SE2CleanupFailure $sweep
if ($cleanupFailure) { Write-Host $cleanupFailure -ForegroundColor Red }
if ($focusViolation) { throw $focusViolation }
if ($focusHit) { throw 'The focus monitor saw the game in the foreground; this launch FAILS.' }
if ($cleanupFailure) { throw $cleanupFailure }
if ($gateStop) { throw ('HIDDEN LAUNCH STOPPED: ' + $gateStop + '. The game was stopped; this is NOT a pass.') }
