# Opt-in frame-history GIF evidence for Test-SE2Lifecycle.ps1 -Mode Ledger -FrameHistoryGif (and the PanelVisual case).
# The guarded ledger driver turns on the renderer's own frame-history ring at world load and dumps it with
# RenderSystem.DumpFrameHistoryAnim into the run's own -appData (Temp/FrameHistory/if-<pid>-<name>.gif). The ring holds
# downsampled frames of the game's render target only: never the desktop. The engine logs each finished file in the
# owned process's Render12 log. Everything here is pure file work on the isolated run folder and synthetic-testable
# (tests/scripts/Test-LedgerPanelPolicy.ps1). Requires SE2.SaveGuard.ps1. PowerShell 5.1 and 7 compatible.

$script:SE2FrameHistorySignal = 'frame-history-end.request'
$script:SE2FrameHistoryWrote = '\[FrameHistory\] Wrote (\d+)-frame GIF \((\d+)x(\d+)\) to (.+\.gif)\s*$'

# The [FrameHistory] lines of the owned engine process's Render12 log (SpaceEngineers2_<stamp>_<pid>_Render12.log).
function Get-SE2FrameHistoryLogLines {
    param([string]$LogsDir, [int]$ProcessId)
    if (-not $LogsDir -or -not (Test-Path -LiteralPath $LogsDir -PathType Container)) { return @() }
    $logs = @(Get-ChildItem -LiteralPath $LogsDir -Filter ('SpaceEngineers2_*_' + $ProcessId + '_Render12.log') -File -ErrorAction SilentlyContinue)
    $lines = New-Object 'Collections.Generic.List[string]'
    foreach ($log in $logs) {
        $stream = [IO.FileStream]::new($log.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]'ReadWrite, Delete')
        try {
            $reader = [IO.StreamReader]::new($stream)
            while ($null -ne ($line = $reader.ReadLine())) {
                if ($line.Contains('[FrameHistory]') -or $line.Contains('DumpFrameHistoryAnim ignored')) { $lines.Add($line) }
            }
        } finally { $stream.Dispose() }
    }
    return @($lines)
}

# The engine's verdict on one dump: written (the Wrote line names the file), noFrames or ignored (a refusal logged), or
# pending. Refusals count only past the numbers seen when the dump was requested (Get-SE2FrameHistoryRefusals). The
# end-of-case wait in Invoke-SE2OwnedLaunch closes the game on anything but pending, or after its timeout.
function Get-SE2FrameHistoryRefusals {
    param([string[]]$Lines)
    return [pscustomobject]@{ noFrames = @(@($Lines) | Where-Object { $_.Contains('[FrameHistory] No frames captured yet') }).Count
        ignored = @(@($Lines) | Where-Object { $_.Contains('DumpFrameHistoryAnim ignored') }).Count }
}

function Get-SE2FrameHistoryFileState {
    param([string[]]$Lines, [string]$FileName, $Before)
    foreach ($line in @($Lines)) {
        if ($line -match $script:SE2FrameHistoryWrote -and [IO.Path]::GetFileName($Matches[4].Trim()) -ceq $FileName) { return 'written' }
    }
    $now = Get-SE2FrameHistoryRefusals -Lines $Lines
    $noFramesBefore = $(if ($Before) { [int]$Before.noFrames } else { 0 })
    $ignoredBefore = $(if ($Before) { [int]$Before.ignored } else { 0 })
    if ($now.noFrames -gt $noFramesBefore) { return 'noFrames' }
    if ($now.ignored -gt $ignoredBefore) { return 'ignored' }
    return 'pending'
}

# After one owned launch: every GIF the driver requested (gifRequested), matched with the engine's Wrote line, copied out
# of the run's appdata into the local evidence folder (git-ignored artifacts/, never committed) and hashed. Any Wrote line
# for a path outside this run's appdata is reported (outsideAppData) and is a constraint violation.
function Get-SE2FrameHistoryEvidence {
    param([string]$AppData, [int]$ProcessId, [object[]]$Events, [string]$Destination)
    $appRoot = [IO.Path]::GetFullPath($AppData).TrimEnd('\', '/')
    $folder = Join-Path $appRoot 'Temp/FrameHistory'
    $lines = @(Get-SE2FrameHistoryLogLines -LogsDir (Join-Path $appRoot 'Temp/Logs') -ProcessId $ProcessId)
    $wrote = @{}
    $outside = New-Object 'Collections.Generic.List[string]'
    foreach ($line in $lines) {
        if ($line -notmatch $script:SE2FrameHistoryWrote) { continue }
        $path = [IO.Path]::GetFullPath($Matches[4].Trim())
        if (-not $path.StartsWith($appRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            $outside.Add([IO.Path]::GetFileName($path))
            continue
        }
        $wrote[[IO.Path]::GetFileName($path)] = [ordered]@{ frames = [int]$Matches[1]; width = [int]$Matches[2]; height = [int]$Matches[3] }
    }
    $requested = @(@($Events) | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'gifRequested' })
    $gifs = New-Object 'Collections.Generic.List[object]'
    foreach ($event in $requested) {
        $name = [string](Get-SE2EventValue $event 'name')
        $file = 'if-' + $ProcessId + '-' + $name + '.gif'
        $entry = [ordered]@{ name = $name; file = $file; written = $false; frames = $null; width = $null; height = $null
            bytes = $null; sha256 = $null; evidence = $null }
        if ($name -cmatch '^[a-z0-9-]{1,40}$' -and [string](Get-SE2EventValue $event 'file') -ceq ('Temp/FrameHistory/' + $file) -and
            $wrote.ContainsKey($file)) {
            $source = Join-Path $folder $file
            Assert-SE2NoReparseAncestor $source
            if (Test-Path -LiteralPath $source -PathType Leaf) {
                $entry.written = $true
                $entry.frames = $wrote[$file].frames
                $entry.width = $wrote[$file].width
                $entry.height = $wrote[$file].height
                if ($Destination) {
                    $target = Join-Path $Destination ($name + '.gif')
                    Assert-SE2NoReparseAncestor $target
                    Assert-SE2SaveCondition (-not (Test-Path -LiteralPath $target)) 'frame-history evidence exists'
                    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
                    Copy-Item -LiteralPath $source -Destination $target -ErrorAction Stop
                    $entry.evidence = $target
                    $hashed = $target
                } else { $hashed = $source }
                $entry.bytes = (Get-Item -LiteralPath $hashed).Length
                $entry.sha256 = (Get-FileHash -LiteralPath $hashed -Algorithm SHA256).Hash
            }
        }
        $gifs.Add($entry)
    }
    $all = [object[]]$gifs.ToArray()
    $enabled = (@(@($Events) | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'frameHistoryEnabled' }).Count -eq 1)
    $writtenCount = @($all | Where-Object { $_.written }).Count
    $noFramesLines = @($lines | Where-Object { $_.Contains('[FrameHistory] No frames captured yet') }).Count
    $ignoredLines = @($lines | Where-Object { $_.Contains('DumpFrameHistoryAnim ignored') }).Count
    $errors = @(@($Events) | Where-Object { [string](Get-SE2EventValue $_ 'phase') -ceq 'frameHistoryError' } |
        ForEach-Object { [string](Get-SE2EventValue $_ 'errorType') })
    return [ordered]@{ enabled = $enabled; requested = $requested.Count; written = $writtenCount; gifs = $all
        noFramesLines = $noFramesLines; ignoredLines = $ignoredLines; outsideAppData = [string[]]$outside.ToArray(); errors = $errors }
}

# PanelVisual verdict. passed means the evidence is complete: the panel opened, every tab was selected through its
# automation peer, Diagnostics received the wheel events, each point has its layout, a non-black still and a written GIF,
# the panel closed and the end-of-case GIF was written. What the evidence SHOWS (trimmed or shrunk button text, a button
# outside the scroll viewport, a tab that did not scroll) is returned as findings for the owner, not as a harness failure.
function Test-SE2LedgerVisual {
    param([object[]]$Events, [string]$RunId, $Check)
    $failures = New-Object 'Collections.Generic.List[string]'
    foreach ($reason in @(Get-SE2LedgerLaunchFailures -Check $Check -Events $Events -RunId $RunId)) { $failures.Add($reason) }
    function Select-SE2VisualPhase([string]$Phase) { @(@($Events) | Where-Object { $_.phase -ceq $Phase }) }
    $points = @('ledger', 'exchange', 'diagnostics', 'diagnostics-scrolled', 'settings')
    $plugins = @(Select-SE2VisualPhase 'pluginLoaded')
    $init = @(Select-SE2VisualPhase 'ledgerInit')
    foreach ($failed in @(Select-SE2VisualPhase 'visualFailed')) { $failures.Add("$(Get-SE2EventValue $failed 'stage'):$($failed.errorType)") }
    if ($plugins.Count -ne 1 -or -not (Test-SE2True $plugins[0].ledgerEnabled) -or $plugins[0].ui -cne 'Visual' -or
        -not (Test-SE2True $plugins[0].frameHistory) -or $init.Count -ne 1 -or $init[0].status -cne 'Missing') { $failures.Add('visualFixture') }
    if (@(Select-SE2VisualPhase 'frameHistoryEnabled').Count -ne 1 -or @(Select-SE2VisualPhase 'frameHistoryError').Count) { $failures.Add('frameHistory') }
    $toggle = @(Select-SE2VisualPhase 'visualPanelToggle')
    $states = @(Select-SE2VisualPhase 'visualPanelState')
    if ($toggle.Count -ne 1 -or -not (Test-SE2True $toggle[0].accepted) -or $states.Count -ne 2 -or $states[0].state -cne 'Open' -or
        $states[1].state -cne 'Closed' -or -not (Test-SE2True $states[1].disposed)) { $failures.Add('visualPanelStates') }
    $tabs = @(Select-SE2VisualPhase 'visualTab')
    $scrolls = @(Select-SE2VisualPhase 'visualScroll')
    if ((@($tabs | ForEach-Object { $_.point }) -join ',') -cne 'ledger,exchange,diagnostics,settings' -or @($tabs | Where-Object {
        $null -ne $_.errorType -or (Get-SE2EventValue $_ 'route') -cne 'automationPeer' -or (Get-SE2EventValue $_ 'selectedAfter') -cne (Get-SE2EventValue $_ 'tab') }).Count) { $failures.Add('visualTabs') }
    if ($scrolls.Count -ne 1 -or $null -ne $scrolls[0].errorType -or (Get-SE2EventValue $scrolls[0] 'route') -cne 'pointerWheelEvent' -or
        (Get-SE2EventValue $scrolls[0] 'tab') -cne 'Diagnostics' -or @(Get-SE2EventValue $scrolls[0] 'offsets').Count -ne 4) { $failures.Add('visualScroll') }
    $layouts = @(Select-SE2VisualPhase 'visualPoint')
    $frames = @(Select-SE2VisualPhase 'visualFrame')
    $gifs = @(Select-SE2VisualPhase 'visualGif')
    if ((@($layouts | ForEach-Object { $_.point }) -join ',') -cne ($points -join ',') -or @($layouts | Where-Object {
        $null -ne $_.errorType -or (Get-SE2EventValue $_ 'openTab') -cne (Get-SE2EventValue $_ 'expectedTab') -or @(Get-SE2EventValue $_ 'buttons').Count -eq 0 }).Count) { $failures.Add('visualLayouts') }
    if ((@($frames | ForEach-Object { $_.point }) -join ',') -cne ($points -join ',') -or @($frames | Where-Object {
        $null -ne $_.errorType -or $_.width -ne 1280 -or $_.height -ne 720 -or -not ($_.maxLuma -gt 1) }).Count) { $failures.Add('visualFrames') }
    if ((@($gifs | ForEach-Object { $_.point }) -join ',') -cne ($points -join ',') -or @($gifs | Where-Object {
        $null -ne $_.errorType -or $_.state -cne 'Written' }).Count) { $failures.Add('visualGifs') }
    $done = @(Select-SE2VisualPhase 'visualDone')
    $disposed = @(Select-SE2VisualPhase 'visualDisposed')
    if ($done.Count -ne 1 -or $disposed.Count -ne 1 -or -not (Test-SE2True (Get-SE2EventValue $disposed[0] 'finished')) -or
        (Get-SE2EventValue $done[0] 'mode') -cne 'Uninitialized' -or (Get-SE2EventValue $done[0] 'revision') -ne -1) { $failures.Add('visualLifecycle') }
    # Read-only: no ledger command, UI press or save in this launch.
    if (@(Select-SE2VisualPhase 'uiInvoke').Count -or @(Select-SE2VisualPhase 'commandApplied').Count -or @(Select-SE2VisualPhase 'commandRefused').Count -or
        @(Select-SE2VisualPhase 'saveRequested').Count) { $failures.Add('visualNotReadOnly') }
    $evidence = $Check.frameHistory
    $expectedGifs = @($points) + @('end')
    $evidenceNames = @($(if ($evidence) { @($evidence.gifs) | Where-Object { $_.written } | ForEach-Object { $_.name } }))
    if ($null -eq $evidence -or ($evidenceNames -join ',') -cne ($expectedGifs -join ',') -or @($evidence.outsideAppData).Count -or
        @(@($evidence.gifs) | Where-Object { -not ($_.frames -gt 0) -or -not ($_.bytes -gt 0) }).Count) { $failures.Add('visualGifEvidence') }
    $order = @(@($Events) | Where-Object { $_.phase -cin 'frameHistoryEnabled', 'visualPanelToggle', 'visualPanelState', 'visualTab',
        'visualScroll', 'visualPoint', 'visualFrame', 'visualGif', 'visualClose', 'visualDone', 'visualDisposed' } | ForEach-Object { $_.phase }) -join ','
    $point = 'visualPoint,visualFrame,visualGif'
    $expectedOrder = (@('frameHistoryEnabled', 'visualPanelToggle', 'visualPanelState', "visualTab,$point", "visualTab,$point", "visualTab,$point",
        "visualScroll,$point", "visualTab,$point", 'visualClose', 'visualPanelState', 'visualDone', 'visualDisposed') -join ',')
    if ($order -cne $expectedOrder) { $failures.Add('visualOrder') }
    return [pscustomobject]@{ status = $(if ($failures.Count) { 'failed' } else { 'passed' }); failures = @($failures)
        findings = @(Get-SE2LedgerVisualFindings -Layouts $layouts -Scroll $(if ($scrolls.Count) { $scrolls[0] } else { $null }))
        points = @($layouts | ForEach-Object { [ordered]@{ point = $_.point; openTab = (Get-SE2EventValue $_ 'openTab'); scroll = (Get-SE2EventValue $_ 'scroll')
            buttons = (Get-SE2EventValue $_ 'buttons'); exchange = (Get-SE2EventValue $_ 'exchange') } })
        scroll = $(if ($scrolls.Count) { [ordered]@{ offsets = (Get-SE2EventValue $scrolls[0] 'offsets'); handled = (Get-SE2EventValue $scrolls[0] 'handled')
            moved = (Get-SE2EventValue $scrolls[0] 'moved'); extentHeight = (Get-SE2EventValue $scrolls[0] 'extentHeight')
            viewportHeight = (Get-SE2EventValue $scrolls[0] 'viewportHeight') } } else { $null })
        focusOwnedSamples = $Check.focusOwnedSamples; focusSamples = $Check.focusSamples }
}

# What the owner would otherwise check by eye: text trimmed, overflowing its box, outside its button or shrunk by the
# theme; a button outside the visible part of its tab; and whether the wheel moved a Diagnostics tab that can scroll.
function Get-SE2LedgerVisualFindings {
    param([object[]]$Layouts, $Scroll)
    $findings = New-Object 'Collections.Generic.List[string]'
    $seen = @{}
    foreach ($layout in @($Layouts)) {
        foreach ($button in @(Get-SE2EventValue $layout 'buttons')) {
            $name = [string](Get-SE2EventValue $button 'name')
            $label = [string](Get-SE2EventValue $button 'label')
            $scale = Get-SE2EventValue $button 'scale'
            $inside = Get-SE2EventValue $button 'insideOwner'
            $visible = Get-SE2EventValue $button 'inViewport'
            foreach ($issue in @(
                @{ on = (Test-SE2True (Get-SE2EventValue $button 'trimmed')); text = 'text trimmed with an ellipsis' },
                @{ on = (Test-SE2True (Get-SE2EventValue $button 'overflow')); text = 'text wider or taller than its box' },
                @{ on = ($null -ne $inside -and -not (Test-SE2True $inside)); text = 'text box extends past the button' },
                @{ on = ($null -ne $scale -and [double]$scale -lt 0.99); text = ('text shrunk to scale ' + $scale) },
                @{ on = ($null -ne $visible -and -not (Test-SE2True $visible)); text = 'button outside the visible part of the tab' })) {
                if (-not $issue.on) { continue }
                $key = $name + '|' + $issue.text
                if ($seen.ContainsKey($key)) { continue }
                $seen[$key] = $true
                $findings.Add(('{0} "{1}" ({2}): {3}' -f $name, $label, [string](Get-SE2EventValue $layout 'point'), $issue.text))
            }
        }
        $note = Get-SE2EventValue $layout 'note'
        if ($null -ne $note -and -not $seen.ContainsKey('|note')) {
            $watermark = Get-SE2EventValue $note 'watermarkFontSize'
            $body = Get-SE2EventValue $note 'bodyFontSize'
            if ($null -ne $watermark -and $null -ne $body -and [Math]::Abs([double]$watermark - [double]$body) -gt 0.05) {
                $seen['|note'] = $true
                $findings.Add(('bug-report note ({0}): watermark font size {1} differs from the body text''s {2}' -f
                    [string](Get-SE2EventValue $layout 'point'), $watermark, $body))
            }
        }
    }
    if ($null -ne $Scroll) {
        $offsets = @(Get-SE2EventValue $Scroll 'offsets')
        $extent = [double](Get-SE2EventValue $Scroll 'extentHeight')
        $viewport = [double](Get-SE2EventValue $Scroll 'viewportHeight')
        $scrollable = $extent -gt ($viewport + 0.5)
        if ($scrollable -and -not (Test-SE2True (Get-SE2EventValue $Scroll 'moved'))) { $findings.Add('Diagnostics can scroll but the wheel did not move it') }
        elseif (-not $scrollable) { $findings.Add('Diagnostics fits its viewport: nothing to scroll') }
        elseif ($offsets.Count) { $findings.Add(('Diagnostics scrolled by wheel: offset {0} -> {1} of {2}' -f $offsets[0], $offsets[-1],
            [Math]::Round($extent - $viewport, 1))) }
    }
    return @($findings)
}
