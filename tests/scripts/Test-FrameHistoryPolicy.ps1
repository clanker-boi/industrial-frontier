# Synthetic policy tests for the opt-in frame-history GIFs (Test-SE2Lifecycle.ps1 -FrameHistoryGif) and the PanelVisual
# case. No game: synthetic driver events, a fake Render12 log and fake GIF bytes in a temp appdata.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.Common.ps1')
. (Join-Path $repo 'scripts/SE2.SaveGuard.ps1')
. (Join-Path $repo 'scripts/SE2.MarkerSmoke.ps1')
. (Join-Path $repo 'scripts/SE2.LedgerSmoke.ps1')
. (Join-Path $repo 'scripts/SE2.FrameHistory.ps1')

function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Assert-Throws([scriptblock]$Body, [string]$Message) {
    $threw = $false
    try { & $Body | Out-Null } catch { $threw = $true }
    Assert-True $threw $Message
}
$run = [guid]::NewGuid().ToString('N')
$enginePid = 4242
$points = @('ledger', 'exchange', 'diagnostics', 'diagnostics-scrolled', 'settings')

# --- Probe rules -------------------------------------------------------------------------------------------------
$probe = New-SE2LedgerProbe -RunId $run -Ui Visual -FrameHistory
Assert-True ($probe.Ui -ceq 'Visual' -and $probe.FrameHistory -eq $true -and -not $probe.Contains('SaveName')) 'Visual probe shape.'
Assert-Throws { New-SE2LedgerProbe -RunId $run -Ui Visual } 'Visual probe without FrameHistory was accepted.'
Assert-Throws { New-SE2LedgerProbe -RunId $run -Ui Visual -FrameHistory -SaveName ('IF-R00-' + $run) } 'Visual probe with a save was accepted.'
Assert-Throws { New-SE2LedgerProbe -RunId $run -Ui Visual -FrameHistory -Steps 1 } 'Visual probe with steps was accepted.'
$plain = New-SE2LedgerProbe -RunId $run
Assert-True (-not $plain.Contains('FrameHistory')) 'FrameHistory must be off unless asked for.'
Write-Host 'PASS: the Visual probe needs FrameHistory, no save and no steps; FrameHistory defaults off.'

# --- Launcher wiring (source checks: the launch itself needs the game) ----------------------------------------------
$runner = Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw
Assert-True ($runner -cmatch '\[switch\]\$FrameHistoryGif,') '-FrameHistoryGif must be an opt-in switch.'
$default = [regex]::Match($runner, "\[string\[\]\]\`$LedgerCase = @\(([^)]*)\)")
Assert-True ($default.Success -and $default.Groups[1].Value -cnotmatch 'PanelVisual') 'PanelVisual must never be in the default case set.'
Assert-True ($runner.Contains("if (`$FrameHistoryGif -and `$Mode -ne 'Ledger') { throw") -and
    $runner.Contains("if (`$FrameHistoryGif -and `$LedgerCase -contains 'Performance') { throw") -and
    $runner.Contains("`$LedgerCase -contains 'PanelVisual' -and -not `$FrameHistoryGif) { throw")) 'The -FrameHistoryGif guards are missing.'
Assert-True ($runner.Contains("`$launchArguments = @('-allowMultiple', '-hiddenWindow',") -and
    $runner.Contains("('-appData:' + `$appData)")) 'Ledger launches must stay hidden with an isolated -appData.'
Assert-True ($runner -cnotmatch 'CopyFromScreen|PrintWindow|BitBlt|Graphics\.FromHwnd') 'The runner must never capture the desktop.'
$gifScript = Get-Content -LiteralPath (Join-Path $repo 'scripts/SE2.FrameHistory.ps1') -Raw
Assert-True ($gifScript -cnotmatch 'CopyFromScreen|PrintWindow|BitBlt|Graphics\.FromHwnd') 'SE2.FrameHistory.ps1 must never capture the desktop.'
$driverDir = Join-Path $repo 'src/IndustrialFrontier.SE2.LedgerDriver'
foreach ($name in @('LedgerFrameHistory.cs', 'LedgerVisualProbe.cs')) {
    $source = Get-Content -LiteralPath (Join-Path $driverDir $name) -Raw
    Assert-True ($source -cnotmatch 'Harmony|CopyFromScreen|PrintWindow|BitBlt|GetDesktopWindow|System\.Drawing') "$name must use the game's own render target only."
}
$recorder = Get-Content -LiteralPath (Join-Path $driverDir 'LedgerFrameHistory.cs') -Raw
Assert-True ($recorder.Contains('TempStorageManager.Instance.GetFileHandleWritable(FolderName + "/" + file)') -and
    $recorder.Contains('SetFrameHistoryEnabled(true)')) 'The recorder must write through the run''s TempStorageManager only.'
foreach ($project in @(Get-ChildItem -LiteralPath (Join-Path $repo 'src') -Recurse -Filter '*.csproj' | Where-Object { $_.Name -cnotmatch 'LedgerDriver' })) {
    $text = Get-Content -LiteralPath $project.FullName -Raw
    Assert-True ($text -cnotmatch 'LedgerFrameHistory|LedgerVisualProbe') "$($project.Name) must not compile the Dev-only recorder."
}
$visualProbe = Get-Content -LiteralPath (Join-Path $driverDir 'LedgerVisualProbe.cs') -Raw
Assert-True ($visualProbe.Contains('.Distinct()') -and $visualProbe.Contains('if (inScrollArea && b.TranslatePoint(default, scroller!)')) 'The probe must list each button once and check only buttons inside the tab''s scroll area.'
$panelScreen = Get-Content -LiteralPath (Join-Path $repo 'src/IndustrialFrontier.SE2.Plugin/LedgerPanelScreen.cs') -Raw
Assert-True ($panelScreen.Contains('note.Bind(TemplatedControl.FontSizeProperty, reportStatus.GetObservable(TextBlock.FontSizeProperty));')) 'The bug-report note must take the body text''s font size.'
Write-Host 'PASS: -FrameHistoryGif is opt-in and Ledger-only, PanelVisual is never default, and nothing captures the desktop.'

# --- Render12 log parsing and evidence copy ----------------------------------------------------------------------
$root = Join-Path ([IO.Path]::GetTempPath()) ('if-gif-policy-' + [guid]::NewGuid().ToString('N'))
try {
    $appData = Join-Path $root 'appdata'
    $logs = Join-Path $appData 'Temp/Logs'
    $folder = Join-Path $appData 'Temp/FrameHistory'
    New-Item -ItemType Directory -Path $logs, $folder -Force | Out-Null
    $log = Join-Path $logs ('SpaceEngineers2_20261205_120000_' + $enginePid + '_Render12.log')
    $other = Join-Path $logs 'SpaceEngineers2_20261205_120000_999_Render12.log'
    function Line([string]$Text) { '2026-12-05 12:00:00.000 - Thread:   7 ->  ' + $Text }
    $fullFolder = [IO.Path]::GetFullPath($folder)
    $lines = @(
        (Line 'Render init'),
        (Line '[FrameHistory] No frames captured yet'),
        (Line ('[FrameHistory] Wrote 150-frame GIF (512x288) to ' + (Join-Path $fullFolder ('if-' + $enginePid + '-ledger.gif')))),
        (Line ('[FrameHistory] Wrote 151-frame GIF (512x288) to ' + (Join-Path $fullFolder ('if-' + $enginePid + '-end.gif')))))
    Set-Content -LiteralPath $log -Value $lines -Encoding ascii
    Set-Content -LiteralPath $other -Value (Line ('[FrameHistory] Wrote 9-frame GIF (512x288) to ' + (Join-Path $fullFolder 'if-999-ledger.gif'))) -Encoding ascii
    $read = @(Get-SE2FrameHistoryLogLines -LogsDir $logs -ProcessId $enginePid)
    Assert-True ($read.Count -eq 3) "Only this pid's [FrameHistory] lines count (got $($read.Count))."
    $before = Get-SE2FrameHistoryRefusals -Lines $read
    Assert-True ($before.noFrames -eq 1 -and $before.ignored -eq 0) 'Refusal counts.'
    Assert-True ((Get-SE2FrameHistoryFileState -Lines $read -FileName ('if-' + $enginePid + '-end.gif') -Before $before) -ceq 'written') 'Written state.'
    Assert-True ((Get-SE2FrameHistoryFileState -Lines $read -FileName ('if-' + $enginePid + '-settings.gif') -Before $before) -ceq 'pending') 'An old refusal must not settle a new dump.'
    Assert-True ((Get-SE2FrameHistoryFileState -Lines $read -FileName ('if-' + $enginePid + '-settings.gif') -Before $null) -ceq 'noFrames') 'A refusal after the request settles it.'
    $more = @($read) + @((Line 'DumpFrameHistoryAnim ignored: a dump is already in progress'))
    Assert-True ((Get-SE2FrameHistoryFileState -Lines $more -FileName 'if-1-x.gif' -Before $before) -ceq 'ignored') 'Ignored state.'

    [IO.File]::WriteAllBytes((Join-Path $folder ('if-' + $enginePid + '-ledger.gif')), [byte[]](71, 73, 70, 56, 57, 97, 1, 2, 3))
    [IO.File]::WriteAllBytes((Join-Path $folder ('if-' + $enginePid + '-end.gif')), [byte[]](71, 73, 70, 56, 57, 97, 4))
    $events = @(
        [pscustomobject]@{ phase = 'frameHistoryEnabled'; runId = $run; errorType = $null },
        [pscustomobject]@{ phase = 'gifRequested'; runId = $run; errorType = $null; name = 'ledger'; file = ('Temp/FrameHistory/if-' + $enginePid + '-ledger.gif') },
        [pscustomobject]@{ phase = 'gifRequested'; runId = $run; errorType = $null; name = 'settings'; file = ('Temp/FrameHistory/if-' + $enginePid + '-settings.gif') },
        [pscustomobject]@{ phase = 'gifRequested'; runId = $run; errorType = $null; name = 'end'; file = ('Temp/FrameHistory/if-' + $enginePid + '-end.gif') })
    $destination = Join-Path $root 'evidence/frame-history/case'
    $evidence = Get-SE2FrameHistoryEvidence -AppData $appData -ProcessId $enginePid -Events $events -Destination $destination
    Assert-True ($evidence.enabled -and $evidence.requested -eq 3 -and $evidence.written -eq 2 -and @($evidence.outsideAppData).Count -eq 0) 'Evidence counts.'
    $ledgerGif = @($evidence.gifs | Where-Object { $_.name -ceq 'ledger' })[0]
    Assert-True ($ledgerGif.frames -eq 150 -and $ledgerGif.width -eq 512 -and $ledgerGif.bytes -eq 9 -and
        $ledgerGif.evidence -ceq (Join-Path $destination 'ledger.gif') -and (Test-Path -LiteralPath $ledgerGif.evidence)) 'GIF copied to the evidence folder.'
    Assert-True (-not @($evidence.gifs | Where-Object { $_.name -ceq 'settings' })[0].written) 'An unwritten dump must not count.'
    Assert-Throws { Get-SE2FrameHistoryEvidence -AppData $appData -ProcessId $enginePid -Events $events -Destination $destination } 'Evidence must never overwrite an earlier copy.'
    $evil = @($events) + @([pscustomobject]@{ phase = 'gifRequested'; runId = $run; errorType = $null; name = '..\x'; file = 'Temp/FrameHistory/if-4242-..\x.gif' })
    $checked = Get-SE2FrameHistoryEvidence -AppData $appData -ProcessId $enginePid -Events $evil -Destination ''
    Assert-True (-not @($checked.gifs | Where-Object { $_.name -ceq '..\x' })[0].written) 'A GIF name outside [a-z0-9-] was accepted.'
    Add-Content -LiteralPath $log -Value (Line ('[FrameHistory] Wrote 3-frame GIF (512x288) to ' + (Join-Path ([IO.Path]::GetTempPath()) 'elsewhere.gif'))) -Encoding ascii
    $outside = Get-SE2FrameHistoryEvidence -AppData $appData -ProcessId $enginePid -Events $events -Destination ''
    Assert-True (@($outside.outsideAppData).Count -eq 1) 'A GIF written outside the run''s appdata must be reported.'
} finally {
    $resolved = [IO.Path]::GetFullPath($root)
    if ((Split-Path -Parent $resolved).TrimEnd('\', '/') -ceq ([IO.Path]::GetTempPath()).TrimEnd('\', '/') -and
        (Split-Path -Leaf $resolved) -cmatch '^if-gif-policy-[a-f0-9]{32}$' -and (Test-Path -LiteralPath $resolved)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
Write-Host 'PASS: GIFs are matched to this pid''s Render12 lines, copied once to evidence, and never accepted from outside appdata.'

# --- PanelVisual verdict -----------------------------------------------------------------------------------------
function Ev([string]$Phase, [hashtable]$Data = @{}) {
    $event = @{ phase = $Phase; errorType = $null; runId = $run }
    foreach ($key in $Data.Keys) { $event[$key] = $Data[$key] }
    return [pscustomobject]$event
}
function Button([string]$Name, [string]$Label, [hashtable]$Over = @{}) {
    $b = @{ name = $Name; label = $Label; lines = 1; trimmed = $false; overflow = $false; scale = 1.0; insideOwner = $true
        inViewport = $true; enabled = $true; textWidth = 80; boxWidth = 90; boxHeight = 24; buttonWidth = 110; buttonHeight = 36 }
    foreach ($key in $Over.Keys) { $b[$key] = $Over[$key] }
    return [pscustomobject]$b
}
function PointEvents([string]$Point, [string]$Tab, [object[]]$Buttons) {
    Ev 'visualPoint' @{ point = $Point; openTab = $Tab; expectedTab = $Tab; tabs = @(); buttons = $Buttons
        scroll = [pscustomobject]@{ offsetY = 0; extentHeight = 900; viewportHeight = 500; scrollable = $true } }
    Ev 'visualFrame' @{ point = $Point; file = "ui/visual-$Point.png"; bytes = 5000; width = 1280; height = 720; maxLuma = 240; variance = 30 }
    Ev 'visualGif' @{ point = $Point; file = "Temp/FrameHistory/if-$enginePid-$Point.gif"; state = 'Written'; logLine = 'x'; waitedTicks = 4 }
}
function VisualEvents([hashtable]$Over = @{}) {
    $buttons = @((Button 'IfLedgerInitialize' 'Initialize'), (Button 'IfLedgerClose' 'Close'))
    if ($Over.ContainsKey('Buttons')) { $buttons = $Over.Buttons }
    $offsets = @(0, 40, 80, 120)
    if ($Over.ContainsKey('Offsets')) { $offsets = $Over.Offsets }
    Ev 'pluginLoaded' @{ ledgerEnabled = $true; ui = 'Visual'; frameHistory = $true }
    Ev 'ledgerInit' @{ mode = 'Uninitialized'; status = 'Missing' }
    Ev 'ledgerReady' @{ mode = 'Uninitialized' }
    Ev 'visualObserve' @{ ui = 'Visual' }
    Ev 'frameHistoryEnabled' @{ folder = 'Temp/FrameHistory' }
    Ev 'visualPanelToggle' @{ accepted = $true }
    Ev 'visualPanelState' @{ state = 'Open'; disposed = $false; panelCreations = 1 }
    Ev 'visualTab' @{ point = 'ledger'; tab = 'Ledger'; route = 'automationPeer'; selectedBefore = 'Ledger'; selectedAfter = 'Ledger' }
    Ev 'gifRequested' @{ name = 'ledger' }
    PointEvents 'ledger' 'Ledger' $buttons
    Ev 'visualTab' @{ point = 'exchange'; tab = 'Exchange'; route = 'automationPeer'; selectedBefore = 'Ledger'; selectedAfter = 'Exchange' }
    PointEvents 'exchange' 'Exchange' $buttons
    Ev 'visualTab' @{ point = 'diagnostics'; tab = 'Diagnostics'; route = 'automationPeer'; selectedBefore = 'Exchange'; selectedAfter = 'Diagnostics' }
    PointEvents 'diagnostics' 'Diagnostics' $buttons
    Ev 'visualScroll' @{ point = 'diagnostics-scrolled'; tab = 'Diagnostics'; route = 'pointerWheelEvent'; offsets = $offsets; handled = $true
        extentHeight = 900; viewportHeight = 500; moved = ($offsets[-1] -gt $offsets[0]); target = 'TextBlock' }
    PointEvents 'diagnostics-scrolled' 'Diagnostics' $buttons
    Ev 'visualTab' @{ point = 'settings'; tab = 'Settings'; route = 'automationPeer'; selectedBefore = 'Diagnostics'; selectedAfter = 'Settings' }
    PointEvents 'settings' 'Settings' $buttons
    Ev 'visualClose' @{ button = 'IfLedgerClose'; route = 'automationPeer' }
    Ev 'visualPanelState' @{ state = 'Closed'; disposed = $true; panelCreations = 1 }
    Ev 'visualDone' @{ mode = 'Uninitialized'; revision = -1 }
    Ev 'visualDisposed' @{ finished = $true }
}
function VisualCheck([string[]]$Written = (@($points) + @('end'))) {
    return [ordered]@{ exitCode = 0; cleanEngineShutdown = $true; loggedWarningsOrErrors = 0; worldLoads = 1; closeWindowCount = 1
        stoppedProcessCount = 0; protectedProcessCount = 0; focusSamples = 50; focusOwnedSamples = 0
        frameHistory = [ordered]@{ enabled = $true; outsideAppData = @()
            gifs = @($Written | ForEach-Object { [ordered]@{ name = $_; written = $true; frames = 120; bytes = 4096 } }) } }
}
$good = Test-SE2LedgerVisual -Events @(VisualEvents) -RunId $run -Check (VisualCheck)
Assert-True ($good.status -ceq 'passed') ('Complete visual evidence failed: ' + ($good.failures -join ', '))
Assert-True (@($good.findings).Count -eq 1 -and $good.findings[0] -clike 'Diagnostics scrolled by wheel: offset 0 -> 120 of 400') ('Findings: ' + ($good.findings -join ' | '))

function Assert-VisualFails([object[]]$Events, $Check, [string]$Reason) {
    $verdict = Test-SE2LedgerVisual -Events $Events -RunId $run -Check $Check
    Assert-True ($verdict.status -ceq 'failed' -and @($verdict.failures) -ccontains $Reason) ("Expected ${Reason}: " + ($verdict.failures -join ', '))
}
Assert-VisualFails @(VisualEvents | Where-Object { $_.phase -cne 'frameHistoryEnabled' }) (VisualCheck) 'frameHistory'
Assert-VisualFails @(VisualEvents | Where-Object { -not ($_.phase -ceq 'visualGif' -and $_.point -ceq 'settings') }) (VisualCheck) 'visualGifs'
Assert-VisualFails @(VisualEvents) (VisualCheck -Written $points) 'visualGifEvidence'
Assert-VisualFails (@(VisualEvents) + @(Ev 'commandApplied' @{})) (VisualCheck) 'visualNotReadOnly'
Assert-VisualFails (@(VisualEvents) + @(Ev 'visualFailed' @{ stage = 'Act' })) (VisualCheck) 'Act:'
$reordered = @(VisualEvents)
$reordered = @($reordered | Where-Object { $_.phase -cne 'visualClose' }) + @($reordered | Where-Object { $_.phase -ceq 'visualClose' })
Assert-VisualFails $reordered (VisualCheck) 'visualOrder'
$focus = VisualCheck
$focus.focusOwnedSamples = 1
Assert-VisualFails @(VisualEvents) $focus 'focusOwnedSamples'
Write-Host 'PASS: PanelVisual passes only with every point''s layout, still and GIF, the end GIF, read-only, in order.'

# Findings are what the evidence shows, never a harness failure.
$bad = @((Button 'IfLedgerInitialize' 'Initialize ledger' @{ trimmed = $true; scale = 0.8 }), (Button 'IfLedgerClose' 'Close' @{ inViewport = $false }))
$badEvents = @(VisualEvents @{ Buttons = $bad; Offsets = @(0, 0, 0, 0) })
foreach ($e in $badEvents) { if ($e.phase -ceq 'visualPoint') { $e | Add-Member -NotePropertyName note -NotePropertyValue ([pscustomobject]@{ fontSize = 16; watermarkFontSize = 16; bodyFontSize = 13 }) } }
$shown = Test-SE2LedgerVisual -Events $badEvents -RunId $run -Check (VisualCheck)
Assert-True ($shown.status -ceq 'passed') 'Findings must not fail the harness.'
$text = $shown.findings -join ' | '
Assert-True ($text.Contains('IfLedgerInitialize "Initialize ledger" (ledger): text trimmed with an ellipsis') -and
    $text.Contains('text shrunk to scale 0.8') -and $text.Contains('IfLedgerClose "Close" (ledger): button outside the visible part of the tab') -and
    $text.Contains('Diagnostics can scroll but the wheel did not move it') -and $text.Contains('watermark font size 16 differs from the body text''s 13')) "Findings: $text"
Assert-True (@($shown.findings | Where-Object { $_.Contains('trimmed') }).Count -eq 1) 'A finding repeats once per button, not per point.'
Write-Host 'PASS: trimmed or shrunk text, hidden buttons and a wheel that did not scroll are reported as findings.'
