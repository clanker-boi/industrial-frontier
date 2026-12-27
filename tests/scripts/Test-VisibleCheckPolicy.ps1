# Policy tests for the visible real-input check (probes/visible-check). No game, no window, no input: source checks of the
# driver's safety rules and the pure verdicts (VisibleCheck.Verdicts.ps1) on synthetic visible-state objects.
# PowerShell 5.1 and 7 compatible.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$folder = Join-Path $repo 'probes/visible-check'
$driverPath = Join-Path $folder 'Invoke-VisibleCheck.ps1'
$verdictsPath = Join-Path $folder 'VisibleCheck.Verdicts.ps1'
$stepsPath = Join-Path $folder 'VisibleCheck.Steps.ps1'
$r01StepsPath = Join-Path $repo 'probes/scenarios/steps/r01.steps.json'
. $verdictsPath
. $stepsPath

function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }

# ---- the three scripts parse in this PowerShell ----
foreach ($path in @($driverPath, $verdictsPath, $stepsPath)) {
    $tokens = $null; $errors = $null
    $null = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors)
    Assert-True (@($errors).Count -eq 0) ("parse errors in {0}: {1}" -f (Split-Path $path -Leaf), (@($errors) -join '; '))
}

# ---- no personal or machine paths, no capture APIs, anywhere in the folder's own text files ----
$texts = @(Get-ChildItem -LiteralPath $folder -Recurse -File | Where-Object { $_.Extension -in '.ps1', '.md', '.cs', '.csproj', '.json' -and
        $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })
Assert-True ($texts.Count -ge 3) 'visible-check files not found'
foreach ($file in $texts) {
    $text = [IO.File]::ReadAllText($file.FullName)
    Assert-True ($text -notmatch '(?i)[a-z]:\\users\\[a-z0-9._-]+') ("personal path in " + $file.Name)
    Assert-True ($text -notmatch '(?i)SteamLibrary|Program Files') ("machine path in " + $file.Name)
    Assert-True ($text -notmatch '(?i)[a-z]:/users/|/home/[a-z0-9._-]+/') ("personal path in " + $file.Name)
}
$driver = [IO.File]::ReadAllText($driverPath)
$verdictsText = [IO.File]::ReadAllText($verdictsPath)
foreach ($api in @('CopyFromScreen', 'BitBlt', 'PrintWindow', 'GetDC', 'GetWindowDC', 'Graphics.FromHwnd', 'Screen.PrimaryScreen', 'Bitmap')) {
    Assert-True (-not $driver.Contains($api)) "the driver must not capture the screen ($api)"
    Assert-True (-not $verdictsText.Contains($api)) "the verdicts must not capture the screen ($api)"
}

# ---- every path is a parameter with a neutral default ----
foreach ($pattern in @(
        '\[string\]\$WorkDir = \(Join-Path \(\[Environment\]::GetFolderPath\(''LocalApplicationData''\)\)',
        '\[string\]\$PauseFile = \(Join-Path \$HOME ''IF-PAUSE''\)',
        '\[string\]\$Game2Dir = \$env:SE2_GAME2_DIR',
        '\[ValidateRange\(1, 64\)\]\[double\]\$MinFreeRamGB = 6',
        '\[string\]\$LedgerBuildManifest', '\[string\]\$SeedSave', '\[string\]\$RunDir')) {
    Assert-True ($driver -match $pattern) "driver parameter missing: $pattern"
}
Assert-True ($driver.Contains("if (`$WorkDir.StartsWith(`$RepoRoot, [StringComparison]::OrdinalIgnoreCase))")) 'the work folder must be refused inside the repo'
Assert-True ($driver.Contains("`$WorkDir -match '[\s"";&|<>%^!]'")) 'the work folder must be refused with spaces, quotes or shell metacharacters'

# ---- safety: refuse, stop, pause ----
foreach ($needle in @(
        'Get-ForeignSE2', "Get-Process -Name 'cod'", 'FreePhysicalMemory', "Join-Path `$WorkDir 'STOP'",
        "Stop-R01 'STOP file'", "Stop-R01 ('pause file '", "Stop-R01 'a cod process started'", "Stop-R01 'deadline passed'",
        "Suspend-R01 ('human keyboard or mouse input (", "Suspend-R01 'the game window lost the foreground'", "Suspend-R01 'the game window is minimized'",
        "Suspend-R01 ('another window is under the click point", '[VcNative]::RootAt($c.X, $c.Y)', 'GetAncestor(WindowFromPoint(p), 2)',
        "Join-Path `$RunDir 'PAUSED'", '-Action Watchdog -RunDir', '-DriverPid {4} -DriverTicks {5}', "'the driver exited'",
        'Test-CodRunning', '(Test-Path -LiteralPath $PauseFile)', "Stop-R01 'no engine window after 300 s'")) {
    Assert-True ($driver.Contains($needle)) "driver safety check missing: $needle"
}

# ---- structure: parse the driver once for the checks below ----
$tokens = $null; $errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($driverPath, [ref]$tokens, [ref]$errors)
function Get-DriverFunction([string]$Name) {
    $f = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -ceq $Name }, $true))
    Assert-True ($f.Count -eq 1) "driver function $Name not found exactly once"
    $f[0]
}
function Get-EnclosingFunctionName($Node) {
    $p = $Node.Parent
    while ($p) { if ($p -is [System.Management.Automation.Language.FunctionDefinitionAst]) { return $p.Name }; $p = $p.Parent }
    $null
}

# Only R01Preflight, the Dev runs (Hidden, Driven, R01), the B1 OwnerPlay and the read/close helpers remain: none of the
# v0.2.0 coordinate, key, text, still or GIF actions.
$actionParam = @($ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -ceq 'Action' })[0]
$set = @($actionParam.Attributes | Where-Object { $_.TypeName.Name -ceq 'ValidateSet' })[0]
$actions = @($set.PositionalArguments | ForEach-Object { $_.Value })
Assert-True ((@($actions | Sort-Object) -join ',') -ceq 'Close,Driven,Hidden,Kill,OwnerPlay,R01,R01Preflight,State,Watchdog') ('driver actions: ' + ($actions -join ','))
Assert-True (-not (Test-Path -LiteralPath (Join-Path $folder 'VisibleCheckProbe'))) 'the v0.2.0 capture probe must be gone'
foreach ($gone in @('IF_VCHECK_DIR = ', 'fh-enable.request', 'still-', 'gif-','FrameHistory', '.png', '.gif', 'vcheckDir', 'Request-Probe')) {
    Assert-True (-not $driver.Contains($gone)) "the driver must not keep v0.2.0 capture plumbing ($gone)"
}

# Every SendInput call and cursor move sits inside the one guarded wrapper; nothing else reaches SendInput.
$raw = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.InvokeMemberExpressionAst] -and
            $n.Static -and $n.Expression -is [System.Management.Automation.Language.TypeExpressionAst] -and $n.Expression.TypeName.Name -ceq 'VcNative' -and $n.Member.Value -cin 'Send', 'SendInput', 'SetCursorPos' }, $true))
Assert-True ($raw.Count -ge 3) "raw input calls not found ($($raw.Count))"
foreach ($call in $raw) {
    $owner = Get-EnclosingFunctionName $call
    Assert-True ($owner -ceq 'Send-GuardedInput') ("raw [VcNative]::{0} outside Send-GuardedInput (in {1}, line {2})" -f $call.Member.Value, $owner, $call.Extent.StartLineNumber)
}
# In the native type, SendInput is declared once and called only by Send.
$native = [regex]::Match($driver, "(?s)public static class VcNative \{.*?\n\}").Value
Assert-True ([regex]::Matches($native, '\bSendInput\(').Count -eq 2) 'SendInput must be declared once and called only by VcNative.Send'
Assert-True ($native -match 'public static uint Send\(INPUT\[\] inputs\) \{ return SendInput\(') 'VcNative.Send wraps SendInput'
# The wrapper runs the guard before anything is sent, and on a failed guard only releases held input, then rethrows.
$wrapper = (Get-DriverFunction 'Send-GuardedInput').Extent.Text
$guardAt = $wrapper.IndexOf('& $script:InputGuard $Inputs $CursorTo')
$sendAt = $wrapper.IndexOf('$n = [VcNative]::Send($Inputs)')
$cursorAt = $wrapper.IndexOf('[VcNative]::SetCursorPos(')
Assert-True ($guardAt -gt 0 -and $sendAt -gt $guardAt -and $cursorAt -gt $guardAt) 'the guard must run before SendInput and SetCursorPos'
Assert-True ($wrapper.Contains("if (-not `$script:InputGuard) { throw 'no input guard armed' }")) 'no input without an armed guard'
Assert-True ($wrapper.Contains('catch { Send-GuardedInput -ReleaseHeld; throw }')) 'a failed guard releases held input and stops'
Assert-True ($wrapper.Contains('if (Test-OwnedForeground) { $null = [VcNative]::Send($ups)')) 'held input is released only while the game is the foreground'
# The input helpers send one event per guarded call (each key, each button edge, each wheel notch, each cursor move).
foreach ($helper in @('Send-MoveTo', 'Send-LeftClick', 'Send-WheelNotches', 'Send-Chord', 'Send-Digits')) {
    $body = (Get-DriverFunction $helper).Extent.Text
    Assert-True ($body.Contains('Send-GuardedInput')) "$helper must use Send-GuardedInput"
    foreach ($m in [regex]::Matches($body, 'Send-GuardedInput -Inputs @\(([^\n]*)')) {
        Assert-True ([regex]::Matches($m.Groups[1].Value, '\[VcNative\]::(Mouse|Key|Uni)\(').Count -eq 1) "$helper must send one event per guarded call: $($m.Value)"
    }
}
# The R01 guard: stop conditions, foreground window AND process, minimized, input since the driver's own, root window at a click.
$guard = (Get-DriverFunction 'Assert-R01InputGuard').Extent.Text
foreach ($needle in @('Assert-R01Running', 'GetForegroundWindow()', 'GetWindowThreadProcessId($fg', '[int]$fgPid -ne [int]$script:R.run.pid', 'IsIconic($h)',
        'Assert-R01NoHumanInput', 'IsClickOrWheel', 'Test-VCOwnedRoot')) {
    Assert-True ($guard.Contains($needle)) "the per-input guard misses $needle"
}
Assert-True ($driver.Contains('if ($driven) { $script:InputGuard = { param($i, $c) Assert-R01InputGuard $i $c } }')) 'Driven (and R01) arm the per-input guard'
# Hidden never arms it: the one assignment of a guard sits under if ($driven); every other assignment clears it.
$guardSets = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Left.Extent.Text -ceq '$script:InputGuard' }, $true))
$armed = @($guardSets | Where-Object { $_.Right.Extent.Text -cne '$null' })
Assert-True ($armed.Count -eq 1) "the input guard is armed in exactly one place ($($armed.Count))"
$armedIf = $armed[0].Parent
while ($armedIf -and $armedIf -isnot [System.Management.Automation.Language.IfStatementAst]) { $armedIf = $armedIf.Parent }
Assert-True ($armedIf -and $armedIf.Clauses[0].Item1.Extent.Text -ceq '$driven' -and $null -eq $armedIf.ElseClause) 'the input guard is armed only under if ($driven) (never in Hidden)'
Assert-True ((Get-EnclosingFunctionName $armed[0]) -ceq 'Invoke-DevRun') 'the input guard is armed only by the Dev run'
Assert-True ((Get-DriverFunction 'Invoke-DevRun').Extent.Text.Contains('$driven = $Mode -ceq ''Driven''')) 'driven means Mode Driven'
Assert-True ((Get-DriverFunction 'Invoke-DevRun').Extent.Text.Contains('noInput = -not $driven')) 'a Hidden run is marked input-free'
# No unconditional re-arm: the input baseline moves only when the window appears (Connect-Game) and in Wait-R01Ready (the
# start and every owner resume), after the game is in front and input has been quiet.
$resets = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -ceq 'Reset-InputBaseline' }, $true))
Assert-True ((@($resets | ForEach-Object { Get-EnclosingFunctionName $_ } | Sort-Object) -join ',') -ceq 'Connect-Game,Wait-R01Ready') 'the input baseline may move only at start and on an owner resume'
$waitReady = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -ceq 'Wait-R01Ready' }, $true))
Assert-True ((@($waitReady | ForEach-Object { Get-EnclosingFunctionName $_ } | Sort-Object) -join ',') -ceq 'Enter-R01Pause,Invoke-StepLoad') 'Wait-R01Ready runs at the start and on every resume, nowhere else'
# A Hidden engine is connected without a move and without an input baseline.
$connectText = (Get-DriverFunction 'Connect-Game').Extent.Text
$hiddenReturn = $connectText.IndexOf("if (`$Hidden) { Write-Step 'hidden window: not moved, no input baseline (this run sends no input)'; return }")
Assert-True ($hiddenReturn -gt 0 -and $hiddenReturn -lt $connectText.IndexOf('SetWindowPos(') -and $hiddenReturn -lt $connectText.IndexOf('Reset-InputBaseline')) 'Connect-Game -Hidden returns before any move or input baseline'

# Fix 2: the driver never takes the foreground. No focus API anywhere in it (OwnerPlay included); a window move never activates.
foreach ($focus in @('SetForegroundWindow', 'LockSetForegroundWindow', 'AllowSetForegroundWindow', 'AttachThreadInput', 'keybd_event', 'BringWindowToTop',
        'SetActiveWindow', 'SetFocus', 'SwitchToThisWindow', 'ShowWindow', 'ForegroundLockTimeout')) {
    Assert-True (-not $driver.Contains($focus)) "the visible driver must not use $focus"
}
# No foreground guard, no lock: Hidden only detects, with the read-only monitor, started in the Hidden branch before the launch.
foreach ($gone in @('Start-SE2ForegroundGuard', 'Lock-SE2Foreground', 'Stop-SE2ForegroundGuard', 'SE2.ForegroundGuard.ps1', 'SetForegroundWindow', 'LockSetForegroundWindow', 'AttachThreadInput')) {
    Assert-True (-not $driver.Contains($gone)) "Invoke-VisibleCheck must not contain $gone"
}
$devRun = (Get-DriverFunction 'Invoke-DevRun').Extent.Text
$hiddenBlockAt = $devRun.IndexOf('if (-not $driven) {')
$processStartAt = $devRun.IndexOf('[Diagnostics.Process]::Start($start)')
Assert-True ([regex]::Matches($driver, [regex]::Escape('Start-SE2FocusMonitor')).Count -eq 1) 'Start-SE2FocusMonitor appears exactly once in the driver'
$monitorAt = $devRun.IndexOf('Start-SE2FocusMonitor')
Assert-True ($hiddenBlockAt -gt 0 -and $monitorAt -gt $hiddenBlockAt -and $monitorAt -lt $processStartAt) 'the focus monitor starts only in the if (-not $driven) block, before the process starts'
$gateAt = $devRun.IndexOf('$script:HiddenGate = Assert-SE2HiddenLaunchAllowed')
Assert-True ($gateAt -gt $hiddenBlockAt -and $gateAt -lt $monitorAt) 'Hidden asks the read-only launch gate, without a lock, before the process starts'
Assert-True ($devRun.Contains('Stop-SE2FocusMonitor') -and $devRun.IndexOf('Stop-SE2FocusMonitor') -gt $devRun.IndexOf('Stop-OwnedOnExit')) 'the monitor stops after the owned processes, in the finally'
Assert-True ($devRun.Contains('Get-SE2FocusViolationMessage') -and $devRun.Contains('$outcome = 1') -and $devRun.Contains("`$summary['focus']") -and -not $devRun.Contains('foregroundGuard')) 'an owned foreground sample fails the run and the result records focus, with no foregroundGuard'
# The monitor is also read during the run: the game taking the foreground stops the run with outcome 1.
$running = (Get-DriverFunction 'Assert-R01Running').Extent.Text
Assert-True ($running.Contains('$script:FocusWatch.LiveOwnedSamples -gt 0') -and $running.Contains("VC-FOCUS: ")) 'the running check reads the focus monitor and stops on an owned foreground sample'
# Until the world has loaded Hidden asks the gate again, after the focus monitor; the engine is watched as soon as it is known.
Assert-True ($running.IndexOf('Assert-HiddenStart') -gt $running.IndexOf('VC-FOCUS: ')) 'the running check asks the gate after the focus monitor'
$hiddenStart = (Get-DriverFunction 'Assert-HiddenStart').Extent.Text
Assert-True ($hiddenStart.Contains('Get-SE2HiddenLaunchStop $script:HiddenGate') -and $hiddenStart.Contains('Stop-R01')) 'an unsafe Hidden start aborts the run'
Assert-True ($connectText.Contains('Assert-HiddenStart') -and $connectText.Contains('$script:FocusWatch.AddOwned($p.Id)') -and
    $connectText.IndexOf('AddOwned($p.Id)') -lt $hiddenReturn) 'waiting for the engine asks the gate, and the engine joins the focus monitor at once'
$loadText = (Get-DriverFunction 'Invoke-StepLoad').Extent.Text
Assert-True ($loadText.IndexOf('$script:HiddenGate = $null') -gt $loadText.IndexOf('did not load')) 'the gate ends only once the world has loaded'
Assert-True ($driver.Contains('public static uint Now() { return GetTickCount(); }')) 'the driver reads the clock of GetLastInputInfo'
Assert-True ($devRun.Contains('$script:FocusWatch = $focusMonitor') -and $devRun.Contains("StartsWith('VC-FOCUS: ')") -and $devRun.Contains('$outcome = 1')) 'a live focus violation ends the run with outcome 1'
# Hidden needs one judged step that was not skipped.
Assert-True ($devRun.Contains('Get-VCStepJudgedCount (Get-VCStepPlan $steps $Mode) $script:R.ran') -and $devRun.Contains('Hidden judged no step')) 'Hidden fails when no step was judged'
$hiddenArgs = [regex]::Match($devRun, "@\('-allowMultiple', '-hiddenWindow'[^\r\n]*\)").Value
Assert-True ($hiddenArgs.Contains("'-hiddenWindow', '-nosplash', '-windowed'")) 'the Hidden launch has -hiddenWindow and -windowed, in the lifecycle order'
Assert-True ($devRun -match '(?s)if \(\$driven\) \{\s*\$arguments = @\(''-allowMultiple'', ''-nosplash'', ''-windowed'', ''-forceDisableCrashReporting''') 'the Driven launch is unchanged'
Assert-True ((Get-DriverFunction 'Connect-Game').Extent.Text.Contains('0x0001 -bor 0x0004 -bor 0x0010')) 'the window move passes SWP_NOACTIVATE'
$ready = (Get-DriverFunction 'Wait-R01Ready').Extent.Text
foreach ($needle in @('Test-R01InFront', '[VcNative]::InputAgeMs() -ge $script:VCReadyQuietMs', 'Click the SE2 title bar once', 'click the SE2 title bar once',
        'Set-Content -LiteralPath $paused', 'Write-R01 "PAUSED ($When): click the SE2 title bar once', 'do not delete it', "Invoke-Notify 'pause'",
        'if ($asked) { Remove-Item -LiteralPath $paused')) {
    Assert-True ($ready.Contains($needle)) "Wait-R01Ready misses: $needle"
}
Assert-True ($ready.IndexOf('if ($front -and [VcNative]::InputAgeMs() -ge $script:VCReadyQuietMs) { break }') -lt $ready.IndexOf('Reset-InputBaseline')) 'the baseline comes only after the game is in front and input was quiet'
$inFront = (Get-DriverFunction 'Test-R01InFront').Extent.Text
Assert-True ($inFront.Contains('[int]$fgPid -eq [int]$script:R.run.pid') -and $inFront.Contains('-not [VcNative]::IsIconic($h)')) 'in front means the owned process window, not minimized'
# One delete resumes: after the owner deletes PAUSED, the pause never writes it again (Wait-R01Ready's own PAUSED removes itself).
$pause = (Get-DriverFunction 'Enter-R01Pause').Extent.Text
$loopAt = $pause.IndexOf('while (Test-Path -LiteralPath $paused)')
Assert-True ($loopAt -gt 0 -and $pause.IndexOf('Set-Content', $loopAt) -lt 0 -and $pause.IndexOf("Wait-R01Ready 'resume'") -gt $loopAt) 'a resume needs exactly one delete of PAUSED'
Assert-True ((Get-DriverFunction 'Assert-R01Guard').Extent.Text -notmatch 'refocus|SetFore') 'a lost foreground pauses; the driver never takes it back'
$check = (Get-DriverFunction 'Invoke-StepLoad').Extent.Text
Assert-True ($check -match "(?s)\`$LoadSeconds 'world loaded' -Loading\s+if \(-not \`$s\) \{ Stop-R01 [^\n]*\}\s+\`$script:HiddenGate = \`$null\s+if \(\`$script:R\.noInput\) \{ return \}\s+Wait-R01Ready 'start'") 'the load waits without input guards, then (Driven) Wait-R01Ready before any input'
Assert-True ((Get-DriverFunction 'Wait-R01State').Extent.Text.Contains('if ($Loading -or $script:R.noInput) { Assert-R01Running } else { $null = Assert-R01Guard }')) 'only the load and an input-free (Hidden) run skip the input guards'

# Fix 1: the preflight refuses while input keeps arriving and names known tools by process name.
$pre = (Get-DriverFunction 'Test-R01Preflight').Extent.Text
Assert-True ($pre -match "if \(\`$Mode -ceq 'Driven'\) \{\s+\`$tools = @\(Get-InputToolsRunning\)\s+\`$busy = Get-VCInputBusyProblem -AgesMs \(Measure-InputAges\) -Tools \`$tools\s+if \(\`$busy\) \{ \`$problems\.Add\(\`$busy\) \}") 'the Driven preflight checks for input that keeps arriving'
Assert-True ($pre.Contains('foreach ($sp in @(Test-VCStepFile $steps))')) 'the preflight checks the whole step file before any launch'
Assert-True ($driver.Contains("`$pf = Test-R01Preflight -Mode Driven") -and $driver.Contains("'R01' { Invoke-DevRun 'Driven' }") -and $driver.Contains("'Driven' { Invoke-DevRun 'Driven' }") -and
    $driver.Contains("'Hidden' { Invoke-DevRun 'Hidden' }")) 'R01Preflight is the Driven preflight; R01 is a Driven run'
Assert-True ((Get-DriverFunction 'Get-RunStepFile').Extent.Text.Contains("if (`$Action -cin 'R01', 'R01Preflight') { return (Join-Path `$StepsDir 'r01.steps.json') }")) 'R01 runs r01.steps.json'
Assert-True ((Get-DriverFunction 'Measure-InputAges').Extent.Text -notmatch 'Send|SetCursor') 'the input sample only reads'
Assert-True ((Get-DriverFunction 'Get-InputToolsRunning').Extent.Text.Contains('ForEach-Object ProcessName')) 'tools are matched by process name only'

# Fix 3: every human-input pause logs its diagnostics.
$human = (Get-DriverFunction 'Assert-R01NoHumanInput').Extent.Text
Assert-True ($human.IndexOf('Write-R01InputDiagnostics') -gt 0 -and $human.IndexOf('Write-R01InputDiagnostics') -lt $human.IndexOf('Suspend-R01')) 'diagnostics are written before the pause'
$diag = (Get-DriverFunction 'Write-R01InputDiagnostics').Extent.Text
foreach ($needle in @('lastInputTick = $LastInput', 'driverLastSendTick = [long]$script:Sent.tick', 'driverLastSent = $script:Sent.what', 'msSinceDriverSent',
        'cursor = @($Cursor.X, $Cursor.Y)', 'driverCursor', 'foregroundIsGame', "'pauses.jsonl'", "Write-R01 ('input diagnostics: '")) {
    Assert-True ($diag.Contains($needle)) "pause diagnostics miss: $needle"
}
Assert-True ((Get-DriverFunction 'Send-GuardedInput').Extent.Text.Contains('$script:Sent.what = if ($Inputs.Count) { [VcNative]::Describe($Inputs[-1]) }')) 'the driver records what it sent last'

# Fix 4: -NotifyCommand, default none, on every pause and at the end; a command line runs hidden and is waited on 30 s at most.
Assert-True ($driver.Contains('[object]$NotifyCommand = $null')) 'NotifyCommand defaults to none'
$notifyCalls = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -ceq 'Invoke-Notify' }, $true))
Assert-True ((@($notifyCalls | ForEach-Object { Get-EnclosingFunctionName $_ } | Sort-Object -Unique) -join ',') -ceq 'Enter-R01Pause,Fail,Invoke-DevRun,Invoke-OwnerPlay,Wait-R01Ready') 'notify on every pause and at every end'
Assert-True ((Get-DriverFunction 'Fail').Extent.Text.Contains("if (`$Action -cin 'R01', 'Driven', 'Hidden', 'OwnerPlay') { Invoke-Notify 'end'")) 'every launching mode notifies a refusal'
Assert-True ((Get-DriverFunction 'Invoke-DevRun').Extent.Text.Contains("Invoke-Notify 'end' ('{0} {1}: {2}/{3} steps passed in {4} min{5}{6}' -f `$label")) 'the end notify keeps the R01 text (R01 PASS: 15/15 steps passed ...)'
$notify = (Get-DriverFunction 'Invoke-Notify').Extent.Text
Assert-True ($notify.Contains('-WindowStyle Hidden -PassThru') -and $notify.Contains('$p.WaitForExit(30000)') -and $notify.Contains('Write-Step "notify command failed')) 'the notify command is hidden, bounded and never fatal'
# The script-block form has the same 30 s bound: its own runspace, abandoned on timeout.
Assert-True ($notify.Contains('$ps = [powershell]::Create()') -and $notify.Contains('$handle.AsyncWaitHandle.WaitOne(30000)') -and $notify.Contains('$null = $ps.BeginStop($null, $null)')) 'a script block is bounded to 30 s and abandoned'
Assert-True ($notify -notmatch '& \$block') 'a script block never runs inline in the driver'
# The event and message are sanitized before they reach the environment or the command.
$sanitizeAt = $notify.IndexOf('$Message = ConvertTo-NotifyText $Message')
Assert-True ($sanitizeAt -gt 0 -and $notify.IndexOf('$Event = ConvertTo-NotifyText $Event') -gt 0 -and $sanitizeAt -lt $notify.IndexOf('$env:IF_VC_MESSAGE = $Message')) 'the message is sanitized before IF_VC_MESSAGE'
$sanitize = (Get-DriverFunction 'ConvertTo-NotifyText').Extent.Text
. ([scriptblock]::Create($sanitize))
$dirty = 'driver error: x & del y | z > "f" %PATH% ^ <a> !b! ' + ('q' * 300)
$clean = ConvertTo-NotifyText $dirty
Assert-True ($clean -notmatch '[^A-Za-z0-9 .,:()_-]' -and $clean.Length -le 200 -and $clean.StartsWith('driver error: x del y z f PATH a b')) "notify text is sanitized and capped ($clean)"
Assert-True ((ConvertTo-NotifyText 'R01 PASS: 15/15 steps (31.4 min)') -ceq 'R01 PASS: 15 15 steps (31.4 min)') 'plain text survives'
Assert-True ($driver.Contains("`$WorkDir -match '[\s"";&|<>%^!]'")) 'the work folder refuses shell metacharacters (the run folder reaches IF_VC_RUNDIR)'
# OwnerPlay: a warning 5 minutes before the cap, in actions.log and to the notify command.
$ownerPlay = (Get-DriverFunction 'Invoke-OwnerPlay').Extent.Text
Assert-True ($ownerPlay.Contains('$warnAt = [long]$run.deadlineTicks - [TimeSpan]::FromMinutes(5).Ticks') -and $ownerPlay.Contains('Write-Step "closing in 5 min') -and
    $ownerPlay.Contains("Invoke-Notify 'warning' 'OwnerPlay closing in 5 min")) 'OwnerPlay warns 5 minutes before the cap'
# The human-pause PAUSED text says a second PAUSED may follow and must not be deleted.
Assert-True ((Get-DriverFunction 'Enter-R01Pause').Extent.Text -match '(?s)a second PAUSED.*click the SE2 title bar once.*do NOT delete that second file') 'the pause text warns about the second PAUSED'
# Run the real function (lifted from the driver) on stubs: a script block, braced text, none, and a failing block. The
# block runs in its own runspace, so it reports back through a process environment variable.
$script:NotifyLog = [Collections.Generic.List[string]]::new()
function Write-Step([string]$Text) { $script:NotifyLog.Add($Text) }
. ([scriptblock]::Create($notify))
$RunDir = 'run-folder'
$env:VC_NOTIFY_TEST_GOT = $null
$NotifyCommand = { param($e, $m, $r) $env:VC_NOTIFY_TEST_GOT = "$e|$m|$r|$env:IF_VC_EVENT|$env:IF_VC_MESSAGE" }
Invoke-Notify 'pause' 'why & <x>'
Assert-True ($env:VC_NOTIFY_TEST_GOT -ceq 'pause|why x|run-folder|pause|why x') "a script block gets the sanitized event, message and run folder ($env:VC_NOTIFY_TEST_GOT)"
Assert-True ($null -eq $env:IF_VC_EVENT) 'the notify environment is cleared afterwards'
$NotifyCommand = '{ param($e, $m) $env:VC_NOTIFY_TEST_GOT = "text-$e-$m" }'
Invoke-Notify 'end' 'done'
Assert-True ($env:VC_NOTIFY_TEST_GOT -ceq 'text-end-done') "braced text runs as a script block ($env:VC_NOTIFY_TEST_GOT)"
$NotifyCommand = $null; $script:NotifyLog.Clear()
Invoke-Notify 'end' 'x'
Assert-True ($script:NotifyLog.Count -eq 0) 'no notify command, nothing runs'
$NotifyCommand = { throw 'boom' }
Invoke-Notify 'end' 'x'
Assert-True (@($script:NotifyLog | Where-Object { $_ -like 'notify command failed (end): boom' }).Count -eq 1) ('a failing notify is logged, not thrown: ' + ($script:NotifyLog -join ' / '))
Remove-Item env:VC_NOTIFY_TEST_GOT -ErrorAction SilentlyContinue
Remove-Item function:Write-Step, function:Invoke-Notify, function:ConvertTo-NotifyText
Write-Host 'PASS: no focus calls, ready waits, one-delete resume, input preflight, pause diagnostics and notify are in place.'
Assert-True (-not $driver.Contains('Set-Armed') -and -not $driver.Contains('Set-R01Armed')) 'no unconditional re-arm after actions'
Assert-True ((Get-DriverFunction 'Confirm-R01Armed').Extent.Text.Contains('Assert-R01NoHumanInput')) 'after an action the driver checks for human input'
Assert-True ((Get-DriverFunction 'Send-GuardedInput').Extent.Text.Contains('$script:Sent.tick = [long][VcNative]::LastInput()')) 'the tick is recorded right after the driver''s own input'

# Ownership: launcher pid and start time saved at launch, the watchdog started then, every exit stops the owned tree.
$r01 = (Get-DriverFunction 'Invoke-DevRun').Extent.Text
$launchAt = $r01.IndexOf('$launcher = [Diagnostics.Process]::Start($start)')
foreach ($needle in @('$script:OwnsGame = $true', '$run.launcherTicks = $launcher.StartTime.ToUniversalTime().Ticks', 'Save-Run $run', 'Start-Watchdog $run', 'Connect-Game $run')) {
    $at = $r01.IndexOf($needle, [Math]::Max(0, $launchAt))
    Assert-True ($launchAt -gt 0 -and $at -gt $launchAt) "after the launch, Invoke-DevRun must reach: $needle"
    $launchAt = $at
}
Assert-True ($r01 -match '(?s)\$launcher = \[Diagnostics\.Process\]::Start.*\} finally \{\s+Stop-OwnedOnExit') 'Invoke-DevRun must stop the owned tree in a finally (Ctrl+C, throw, exit)'
Assert-True ((Get-DriverFunction 'Fail').Extent.Text.Contains('Stop-OwnedOnExit')) 'a refusal after the launch stops the owned tree'
# The exit path stops from the in-memory record (run.json may be stale), and kills the launcher by handle as a last resort.
$onExit = (Get-DriverFunction 'Stop-OwnedOnExit').Extent.Text
Assert-True ($onExit.Contains('$run = if ($script:OwnedRun) { $script:OwnedRun } else { Read-RunOrNull }')) 'stop from the in-memory run record first'
Assert-True ($onExit.Contains('Stop-ProcessTree $script:Launcher.Id')) 'the launcher handle is the last resort'
Assert-True ($driver -notmatch '\.Kill\(\$true\)') 'no Process.Kill($true): it does not exist in Windows PowerShell 5.1'
Assert-True ((Get-DriverFunction 'Stop-ProcessTree').Extent.Text.Contains('taskkill.exe') -and $driver.Contains('/T /F /PID')) 'a process tree is killed with taskkill /T /F /PID'
Assert-True ($r01.IndexOf('$script:OwnedRun = $run') -ge 0 -and $r01.IndexOf('$script:OwnedRun = $run') -lt $r01.IndexOf('$launcher = [Diagnostics.Process]::Start($start)')) 'the in-memory record is armed before the launch'
Assert-True ($r01.Contains('$script:Launcher = $launcher')) 'the launcher handle is kept'
# run.json: replaced with retries; read with full sharing.
$save = (Get-DriverFunction 'Save-Run').Extent.Text
Assert-True ($save.Contains('Move-Item -LiteralPath $tmp -Destination (Get-RunFile) -Force; return') -and $save.Contains('if ($try -ge 8) { throw }') -and $save.Contains('Start-Sleep -Milliseconds (50 * $try)')) 'Save-Run retries the replace with a backoff'
Assert-True ((Get-DriverFunction 'Read-RunOrNull').Extent.Text.Contains('[IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete')) 'run.json is read with full sharing'
Assert-True ((Get-DriverFunction 'Get-OwnedTree').Extent.Text.Contains('Get-ProcessIfSame ([int]$run.launcherPid) ([long]$run.launcherTicks)')) 'the launcher is matched by pid and start time'
Assert-True ((Get-DriverFunction 'Stop-OwnedTree').Extent.Text.Contains('Stop-Process -Id $p.Id -Force')) 'the owned tree is killed when WM_CLOSE is not enough'
Assert-True ($driver -match '(?s)''Watchdog'' \{.*Get-ProcessIfSame \$DriverPid \$DriverTicks.*Stop-OwnedTree \$run 60') 'the watchdog closes the owned tree when the driver dies'

# A pause after a committing click never redoes the step.
$step = (Get-DriverFunction 'Invoke-R01Step').Extent.Text
Assert-True ($step -match "(?s)\`$commit = \`$script:R\.commit\s+Enter-R01Pause \`$why\s+\`$next = Get-VCPauseOutcome \`$commit \`$redo 3\s+if \(\`$next -ceq 'resume'\) \{.*Resume-R01Commit \`$commit.*return") 'a pause after a commit resumes instead of redoing'
Assert-True ((Get-VCPauseOutcome @{ Kind = 'trading' } 0 3) -ceq 'resume' -and (Get-VCPauseOutcome @{ Kind = 'receipt' } 3 3) -ceq 'resume') 'a commit always resumes, never redoes'
Assert-True ((Get-VCPauseOutcome $null 0 3) -ceq 'redo' -and (Get-VCPauseOutcome $null 3 3) -ceq 'fail') 'no commit: redo, at most 3 times'
# Every step of a step file runs inside Invoke-R01Step.
Assert-True ((Get-DriverFunction 'Invoke-StepRun').Extent.Text.Contains('$passed = Invoke-R01Step $id $title { Invoke-StepBody $stepDef }')) 'every step file step runs in Invoke-R01Step'
Assert-True ((Get-DriverFunction 'Invoke-R01Click').Extent.Text.Contains('Send-LeftClick { if ($Commit) { $Commit.What = $ControlName; $script:R.commit = $Commit } }')) 'the commit is recorded when the button goes down'
foreach ($needle in @("Invoke-R01Click 'IfPanelExchangeConfirm' `$commit", "Invoke-R01Click 'IfPanelExchangeApplyBind' @{ Kind = 'bind'")) {
    Assert-True ($driver.Contains($needle)) "committing click not marked: $needle"
}
# The step file's committing clicks (set-up Apply, trading on and off, allow-untested on and off) carry the same kinds, and
# the click action hands them to Invoke-R01Click.
Assert-True ((Get-DriverFunction 'Invoke-StepAction').Extent.Text.Contains("`$done = Invoke-R01Click ([string](Get-VCStepField `$StepAction 'control')) (ConvertTo-VCCommit (Get-VCStepField `$StepAction 'commit'))")) 'the click action passes its commit to Invoke-R01Click'
$r01Steps = [IO.File]::ReadAllText($r01StepsPath) | ConvertFrom-Json
$commitClicks = @(foreach ($st in @($r01Steps.steps)) { foreach ($a in @(Get-VCStepAllActions $st)) {
    if ([string](Get-VCStepField $a 'type') -ceq 'click' -and $null -ne (Get-VCStepField $a 'commit')) {
        $cm = ConvertTo-VCCommit (Get-VCStepField $a 'commit')
        '{0}={1}{2}' -f (Get-VCStepField $a 'control'), $cm.Kind, $(if ($cm.ContainsKey('Expected')) { ':' + $cm.Expected } else { '' }) } } })
Assert-True (($commitClicks -join ',') -ceq 'IfPanelAllowUntested=untested:True,IfPanelExchangeTrading=trading:True,IfPanelExchangeApplyBind=setup,IfPanelExchangeTrading=trading:False,IfPanelAllowUntested=untested:False') ('r01.steps.json committing clicks: ' + ($commitClicks -join ','))
Assert-True (@(Test-VCStepFile $r01Steps).Count -eq 0) 'r01.steps.json is a valid step file'
Assert-True ((Get-DriverFunction 'Resume-R01Commit').Extent.Text.Contains('if ($count -gt [int]$Commit.Count) {')) 'a receipt that landed during the pause fails the trade step'
Assert-True (-not ((Get-DriverFunction 'Resume-R01Commit').Extent.Text -match 'Invoke-R01Click|Send-')) 'resuming never clicks or types'
# R01 starts only after its preflight (which includes the safety problems) passed.
Assert-True ($driver -match "(?s)function Invoke-DevRun\(\[ValidateSet\('Driven', 'Hidden'\)\]\[string\]\`$Mode\) \{\s+\`$driven = \`$Mode -ceq 'Driven'\s+\`$label = [^\n]+\s+\`$pf = Test-R01Preflight -Mode \`$Mode\s+if \(\`$pf\.Problems\.Count\) \{ Fail") 'every Dev run (Hidden, Driven, R01) runs its preflight first'
Assert-True ($driver -match '(?s)function Test-R01Preflight\([^\n]*\) \{.*?Get-SafetyProblems') 'the preflight must include the safety checks'
# Driven launch: -windowed and the visible flag; Hidden: -hiddenWindow and -windowed (as Test-SE2Lifecycle), no visible flag. Never the Debug Menu or
# panel-probe flags.
Assert-True ($driver.Contains("if (`$driven) { `$start.EnvironmentVariables['IF_R00_LEDGER_VISIBLE'] = '1' }")) 'the visible flag is set for Driven only'
Assert-True ([regex]::Matches($driver, "IF_R00_LEDGER_VISIBLE'\] = ").Count -eq 1) 'the visible flag is set in one place'
Assert-True (-not ($driver -match "EnvironmentVariables\['IF_R00_LEDGER_(DEBUG|PANEL)")) 'the visible run must not set the debug or panel flags'
$launchArrays = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Left.Extent.Text -ceq '$arguments' }, $true))
$hiddenArrays = @($launchArrays | Where-Object { $_.Right.Extent.Text.Contains("'-hiddenWindow'") })
Assert-True ([regex]::Matches($driver, "'-hiddenWindow'").Count -eq 1 -and $hiddenArrays.Count -eq 1) '-hiddenWindow appears in exactly one launch'
Assert-True ($hiddenArrays[0].Right.Extent.Text.Contains("'-windowed'")) 'the Hidden launch has -windowed (as Test-SE2Lifecycle)'
$hiddenIf = $hiddenArrays[0].Parent
while ($hiddenIf -and $hiddenIf -isnot [System.Management.Automation.Language.IfStatementAst]) { $hiddenIf = $hiddenIf.Parent }
Assert-True ($hiddenIf -and $hiddenIf.Clauses[0].Item1.Extent.Text -ceq '$driven' -and $hiddenIf.ElseClause.Extent.Text.Contains("'-hiddenWindow'") -and
    -not $hiddenIf.Clauses[0].Item2.Extent.Text.Contains("'-hiddenWindow'") -and $hiddenIf.Clauses[0].Item2.Extent.Text.Contains("'-windowed'")) '-hiddenWindow only in the Hidden branch; Driven keeps -windowed'
Assert-True ((Get-EnclosingFunctionName $hiddenArrays[0]) -ceq 'Invoke-DevRun') '-hiddenWindow only in the Dev run'
Assert-True ($driver.Contains("`$probe = if (`$driven) { New-SE2LedgerProbe -RunId `$runId -Spike Visible } else { New-SE2LedgerProbe -RunId `$runId -Spike Snapshot }")) 'Driven uses the Visible spike, Hidden the Snapshot spike'
# Hidden runs only the steps without input; the action layer refuses input in an input-free run anyway.
Assert-True ((Get-DriverFunction 'Invoke-StepRun').Extent.Text.Contains('foreach ($entry in @(Get-VCStepPlan $Doc $Mode))')) 'the run follows the mode plan (Hidden skips input steps)'
Assert-True ((Get-DriverFunction 'Invoke-StepAction').Extent.Text.Contains("if (`$script:R.noInput -and `$script:VCStepInputActions -ccontains `$type) { Stop-R01")) 'an input action never runs in Hidden'
# The pre-launch hold hook runs right before every launch: before each Process.Start, in every launching function.
$starts = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.InvokeMemberExpressionAst] -and $n.Static -and $n.Member.Value -ceq 'Start' -and
            $n.Expression.Extent.Text -ceq '[Diagnostics.Process]' }, $true))
Assert-True ((@($starts | ForEach-Object { Get-EnclosingFunctionName $_ } | Sort-Object) -join ',') -ceq 'Invoke-DevRun,Invoke-OwnerPlay') 'the game is launched only by the Dev run and OwnerPlay'
foreach ($launching in 'Invoke-DevRun', 'Invoke-OwnerPlay') {
    $text = (Get-DriverFunction $launching).Extent.Text
    $holdAt = $text.IndexOf('Invoke-PrelaunchHold')
    Assert-True ($holdAt -gt 0 -and $holdAt -lt $text.IndexOf('[Diagnostics.Process]::Start($start)')) "$launching runs the pre-launch hold hook before the launch"
}
Assert-True ($driver.Contains("[string]`$PrelaunchHold = (Join-Path `$HOME '.if-prelaunch-hold.ps1')") -and $driver.Contains('$script:PrelaunchHoldSeconds = 60')) 'the hold hook defaults to ~\.if-prelaunch-hold.ps1, 60 s'
$hold = (Get-DriverFunction 'Invoke-PrelaunchHold').Extent.Text
foreach ($needle in @('-WindowStyle Hidden -PassThru', 'if (-not $hold.WaitForExit($script:PrelaunchHoldSeconds * 1000)) {', 'Stop-ProcessTree $hold.Id', 'Fail (''the pre-launch hold hook did not finish', 'Fail (''the pre-launch hold hook could not be started',
        'if ($hold.ExitCode -ne 0) { Fail (', "Write-Step 'no pre-launch hold hook' ; return")) {
    Assert-True ($hold.Contains($needle)) "the hold hook misses: $needle"
}
# The step file's chords are exactly the keys the driver can send.
$keyMapAst = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Left.Extent.Text -ceq '$KeyMap' }, $true))[0]
$keyNames = @($keyMapAst.Right.Expression.KeyValuePairs | ForEach-Object { $_.Item1.Value })
Assert-True ((@($keyNames | Sort-Object) -join ',') -ceq (@(@($script:VCStepChords) + @($script:VCComboOnlyChords) | Sort-Object) -join ',')) ('step and combo-only chords together match the driver key map: ' + ($keyNames -join ','))
Assert-True (@($script:VCStepChords | Where-Object { $_ -cin 'Enter', 'Up', 'Down' }).Count -eq 0) 'a step file may never send Enter, Up or Down'
Assert-True ($driver.Contains('if ($script:VCComboOnlyChords -ccontains $Chord -and -not $ComboOpen) { throw')) 'Send-R01Chord refuses combo-only keys without -ComboOpen'
$comboOpenUses = @([regex]::Matches($driver, 'Send-R01Chord [^\r\n]*-ComboOpen')).Count
$selectBody = [regex]::Match($driver, '(?s)function Select-R01Combo.*?\r?\n}\r?\n').Value
Assert-True ($comboOpenUses -eq 2 -and @([regex]::Matches($selectBody, '-ComboOpen')).Count -eq 2 -and $selectBody.Contains("Wait-R01State { param(`$x) (Get-VCProp (Get-VCControl `$x `$ControlName) 'open') -eq `$true }")) 'only Select-R01Combo sends combo-only keys, after its popup reads open'
# A world-changing request is a commit: Send-R01Request marks it before the request file goes out, and the resume waits
# on lastRequestSeq without ever calling Send-R01Request again (items are never moved twice).
$sendBody = [regex]::Match($driver, '(?s)function Send-R01Request.*?\r?\n}\r?\n').Value
$markAt = $sendBody.IndexOf('if ($script:VCStepCommittingRequestOps -ccontains $Op) {')
Assert-True ($markAt -ge 0 -and $markAt -lt $sendBody.IndexOf('Move-Item -LiteralPath $tmp') -and $sendBody.Contains("Kind = 'request'")) 'Send-R01Request marks a world-changing request as a commit before the file goes out'
$resumeBody = [regex]::Match($driver, '(?s)function Resume-R01Commit.*?\r?\n}\r?\n').Value
$requestCase = [regex]::Match($resumeBody, "(?s)'request' \{.*?\r?\n        \}\r?\n").Value
Assert-True ($requestCase.Contains("'lastRequestSeq') -ge `$seq") -and -not $requestCase.Contains('Send-R01Request') -and -not $resumeBody.Contains('Send-R01Request')) 'the resume of a request waits on lastRequestSeq and never resends'
Assert-True ($driver.Contains("Copy-SE2LedgerSmokeBuild -ManifestPath `$LedgerBuildManifest")) 'the R01 run uses the hash-pinned Dev build'
# Clicks go only through the allowlist; no driver code clicks a named control any other way.
Assert-True ($driver.Contains('if (-not (Test-VCClickName $ControlName)) { throw')) 'clicks must check the allowlist'
foreach ($m in [regex]::Matches($driver, "Invoke-R01Click '([A-Za-z]+)'")) {
    Assert-True (Test-VCClickName $m.Groups[1].Value) ("driver clicks a control outside the allowlist: " + $m.Groups[1].Value)
}
foreach ($denied in @('IfLedgerAdvance', 'IfLedgerInitialize', 'IfPanelEnable', 'IfPanelEnableConfirm', 'IfPanelExchangeAcknowledge',
        'IfPanelExchangeConfirmAcknowledgement', 'IfPanelSaveReport', 'IfPanelHotkey', '', 'IfPanelExchangeCancelBind')) {
    Assert-True (-not (Test-VCClickName $denied)) "allowlist must refuse '$denied'"
}
Assert-True (-not $driver.Contains('IfLedgerAdvance') -and -not $driver.Contains('IfLedgerInitialize')) 'the driver must never name Advance or Initialize'
Write-Host 'PASS: visible check paths are parameters, no capture, refuse/stop/pause checks and the click allowlist are in place.'

# ---- verdicts on synthetic states ----
function ConvertTo-State([hashtable]$Value) { $Value | ConvertTo-Json -Depth 10 | ConvertFrom-Json }
function New-Port([string]$Key, $Ore, $Meters, [string]$Bound = $null) {
    @{ found = $true; key = $Key; ore = $Ore; resolved = $true; writers = 'Isolated'; failure = $null; observedUnits = $Ore; boundKey = $Bound
        boundHere = ($null -ne $Bound -and $Bound -eq $Key); fromCharacterMeters = $Meters; presenceMeters = $null }
}
function New-State([hashtable]$Server = @{}, [hashtable]$Ui = @{}, [long]$Seq = 1) {
    $s = @{ sessionMode = 'Active'; revision = 1; tradingOptIn = $false; commandsPaused = $false; ledgerMode = 'Active'; tick = 0; credits = 1000
        stations = @(@{ id = 'quarry'; name = 'Quarry Exchange'; stock = 300; capacity = 1000; bid = 9.5; ask = 10.5 },
            @{ id = 'foundry'; name = 'Foundry Exchange'; stock = 40; capacity = 1000; bid = 21.95; ask = 24.1 })
        exchange = $false; characterFound = $true; quarryPort = (New-Port 'q-key' 0 4.2); foundryPort = (New-Port 'f-key' 0 2300.4)
        portSeparationMeters = 2300.1; scanTruncated = $false; lastRequestSeq = 0; lastRequest = $null; receiptCount = 0; receipts = @() }
    foreach ($k in $Server.Keys) { $s[$k] = $Server[$k] }
    $u = @{ observing = $true; creations = 1; panel = 'Open'; topLevel = $true; client = @(1280, 720); controls = @() }
    foreach ($k in $Ui.Keys) { $u[$k] = $Ui[$k] }
    ConvertTo-State @{ schema = 'if-visible-state/1'; seq = $Seq; server = $s; ui = $u }
}

# Preflight problems.
Assert-True (@(Get-VCPreflightProblems -FreeRamGB 12).Count -eq 0) 'clean preflight'
$p = @(Get-VCPreflightProblems -ForeignSE2 @(42) -PauseFileExists $true -PauseFile 'x' -CodRunning $true -FreeRamGB 5.9 -StopExists $true -StopFile 's')
Assert-True ($p.Count -eq 5) "every preflight problem reported ($($p.Count))"
Assert-True (@(Get-VCPreflightProblems -FreeRamGB 6).Count -eq 0) 'exactly 6 GB is enough'

# Human input.
Assert-True (-not (Test-VCHumanInput -ArmedLastInput 5 -LastInput 5 -ArmedCursor @(10, 10) -Cursor @(13, 12))) 'small jitter is not human input'
Assert-True (Test-VCHumanInput -ArmedLastInput 5 -LastInput 6 -ArmedCursor @(10, 10) -Cursor @(10, 10)) 'a new input tick is human input'
Assert-True (Test-VCHumanInput -ArmedLastInput 5 -LastInput 5 -ArmedCursor @(10, 10) -Cursor @(20, 10)) 'cursor movement is human input'
$tol = $script:VCDriverInputToleranceMs
Assert-True ($tol -gt 0 -and $tol -le 20) "the driver-input tolerance is a few ms ($tol)"
Assert-True (-not (Test-VCHumanInput -ArmedLastInput 1000 -LastInput (1000 + $tol) -ArmedCursor @(10, 10) -Cursor @(10, 10) -ToleranceMs $tol)) 'the driver''s own stamp within the tolerance'
Assert-True (Test-VCHumanInput -ArmedLastInput 1000 -LastInput (1001 + $tol) -ArmedCursor @(10, 10) -Cursor @(10, 10) -ToleranceMs $tol) 'input after the tolerance is human'
Assert-True (Test-VCHumanInput -ArmedLastInput 4294967290 -LastInput 40 -ArmedCursor @(10, 10) -Cursor $null -ToleranceMs $tol) 'the 32-bit tick wraps'
Assert-True (-not (Test-VCHumanInput -ArmedLastInput 4294967290 -LastInput 4 -ArmedCursor @(10, 10) -Cursor $null -ToleranceMs $tol)) 'within the tolerance across the wrap'
Assert-True (-not (Test-VCHumanInput -ArmedLastInput 7 -LastInput 7 -ArmedCursor @(10, 10) -Cursor $null)) 'no cursor test while the game holds the cursor'
Assert-True (Test-VCOwnedRoot 0x1234 0x1234) 'the owned window under the click point'
Assert-True (-not (Test-VCOwnedRoot 0x9999 0x1234)) 'another window on top refuses the click'
Assert-True (-not (Test-VCOwnedRoot 0 0)) 'no owned window refuses the click'
# Which test fired (pause diagnostics).
$cause = Get-VCHumanInputCause -ArmedLastInput 1000 -LastInput 1250 -ArmedCursor @(10, 10) -Cursor @(10, 10) -ToleranceMs $tol
Assert-True ($cause.Cause -ceq 'tick' -and $cause.TickDeltaMs -eq 250) 'a new tick is reported with its delta'
$cause = Get-VCHumanInputCause -ArmedLastInput 1000 -LastInput 1000 -ArmedCursor @(10, 10) -Cursor @(30, 10) -ToleranceMs $tol
Assert-True ($cause.Cause -ceq 'cursor' -and $cause.CursorMoved -eq 20) 'a moved cursor is reported with its distance'
Assert-True ($null -eq (Get-VCHumanInputCause -ArmedLastInput 1000 -LastInput 1000 -ArmedCursor @(10, 10) -Cursor @(11, 11) -ToleranceMs $tol)) 'no cause when quiet'

# Preflight: input that keeps arriving, and the known tools by process name.
Assert-True ($script:VCBusyInputMs -eq 3000 -and $script:VCBusyInputWindowMs -eq 5000 -and $script:VCReadyQuietMs -eq 5000) 'busy 3 s over 5 s; ready after 5 s quiet'
$busy = Get-VCInputBusyProblem -AgesMs @(120, 900, 40, 2600, 300) -Tools @('deskflow')
Assert-True ($busy -and $busy.Contains('keeps arriving') -and $busy.Contains('running: deskflow')) "constant input refuses and names the tool ($busy)"
Assert-True ($null -eq (Get-VCInputBusyProblem -AgesMs @(120, 900, 3100, 300) -Tools @('deskflow'))) 'one quiet gap of 3 s passes (a tool alone is not refused)'
Assert-True ($null -eq (Get-VCInputBusyProblem -AgesMs @(60000, 60250))) 'an idle desk passes'
Assert-True ($null -eq (Get-VCInputBusyProblem -AgesMs @(10))) 'too few samples never refuse'
$tools = @(Get-VCInputTools @('explorer', 'Deskflow-Core', 'deskflow-core', 'barrierc', 'Input-Leap', 'MyMouseJiggler', 'synergy', 'code', 'jigsaw'))
Assert-True (($tools -join ',') -ceq 'barrierc,deskflow-core,input-leap,mymousejiggler,synergy') ('known tools by process name: ' + ($tools -join ','))
Assert-True (@(Get-VCInputTools @('explorer', 'pwsh')).Count -eq 0) 'no tools, no names'
foreach ($name in $script:VCInputToolNames) { Assert-True ($name -notmatch '[\\/:]') "tool names are process names, not paths: $name" }

# Pixel mapping.
$pt = Get-VCClientPoint -Box @(100, 50, 40, 20) -ClientDip @(1280, 720) -ClientPxW 1920 -ClientPxH 1080
Assert-True ($pt.Ok -and $pt.X -eq 180 -and $pt.Y -eq 90) "box centre scaled 1.5x ($($pt.X),$($pt.Y))"
Assert-True (-not (Get-VCClientPoint -Box @(100, 50, 40, 20) -ClientDip @(1280, 720) -ClientPxW 1920 -ClientPxH 900).Ok) 'axis scale mismatch refused'
Assert-True (-not (Get-VCClientPoint -Box @(1270, 50, 40, 20) -ClientDip @(1280, 720) -ClientPxW 1280 -ClientPxH 720).Ok) 'point outside the client refused'
Assert-True (-not (Get-VCClientPoint -Box $null -ClientDip @(1280, 720) -ClientPxW 1280 -ClientPxH 720).Ok) 'no box refused'

# Items and candidates.
# The panel's separator is U+00B7; built from its code point so this file stays ASCII for PowerShell 5.1.
$d = [string][char]0x00B7
Assert-True ((Find-VCItemIndex @("Quarry Exchange $d no port", "Foundry Exchange $d no port") 'Foundry') -eq 1) 'station item'
Assert-True ((Find-VCItemIndex @('Buy', 'Sell') 'Sell') -eq 1) 'side item'
Assert-True ((Find-VCItemIndex @('Buy', 'Sell') 'Hold') -eq -1) 'missing item'
$rows = @("Cargo Container $d 4 m $d empty $d eligible", "Cargo Container $d 31 m $d 12 Iron Ore $d not eligible")
Assert-True ((Find-VCCandidateIndex $rows 4.2) -eq 0) 'candidate by measured distance'
Assert-True ((Find-VCCandidateIndex $rows 30.5) -eq -3) 'a matching row that is not eligible'
Assert-True ((Find-VCCandidateIndex $rows 15) -eq -1) 'no row at that distance'
Assert-True ((Find-VCCandidateIndex @("A $d 4 m $d empty $d eligible", "B $d 5 m $d empty $d eligible") 4.5) -eq -2) 'ambiguous rows refused'
Assert-True ((Find-VCCandidateIndex @("A $d 1,204 m $d empty $d eligible") 1203) -eq 0) 'thousands separator parsed'
Assert-True ((Find-VCCandidateIndex @("Cargo Container $d 4 m $d empty $d checking conveyors") 4) -eq -3) 'settling row waits'
Assert-True ((Find-VCCandidateIndex @('Cargo Container - 4 m - empty - eligible') 4) -eq -1) 'only the panel separator counts'

# Load.
Assert-True (Test-VCLoadVerdict (New-State)).Pass 'the seed loads'
Assert-True (-not (Test-VCLoadVerdict (New-State @{ exchange = $true })).Pass) 'an Exchange already set up is not the seed'
Assert-True (-not (Test-VCLoadVerdict (New-State @{ portSeparationMeters = 1999.9 })).Pass) 'ports too close'
Assert-True (-not (Test-VCLoadVerdict (New-State @{ quarryPort = (New-Port 'q-key' 0 11) })).Pass) 'character too far from the quarry port'
Assert-True (-not (Test-VCLoadVerdict (New-State @{ ledgerMode = 'Missing' })).Pass) 'ledger not Active'
Assert-True (-not (Test-VCLoadVerdict (ConvertTo-State @{ schema = 'if-visible-state/1'; seq = 3; error = 'X' })).Pass) 'an error state'

# Panel and trading.
Assert-True (Test-VCPanelVerdict (New-State) $true).Pass 'panel open'
Assert-True (Test-VCPanelVerdict (New-State @{} @{ panel = 'Closed'; disposed = $true }) $false).Pass 'panel closed'
Assert-True (-not (Test-VCPanelVerdict (New-State @{} @{ panel = 'None' }) $false).Pass) 'no panel screen is not an explicit close'
Assert-True (-not (Test-VCPanelVerdict (New-State @{} @{ panel = 'Closed'; disposed = $false }) $false).Pass) 'closed but not disposed'
Assert-True (-not (Test-VCPanelVerdict (New-State @{} @{ panel = 'Closing'; disposed = $true }) $false).Pass) 'closing is not closed'
Assert-True (-not (Test-VCPanelVerdict (New-State @{} @{ panel = 'InvalidOperationException' }) $false).Pass) 'an unreadable state is not closed'
$on = New-State @{ tradingOptIn = $true } @{ controls = @(@{ name = 'IfPanelExchangeTrading'; type = 'CheckBox'; visible = $true; enabled = $true; hitTest = $true; box = @(1, 2, 3, 4); checked = $true }) }
Assert-True (Test-VCTradingVerdict $on $true $true).Pass 'trading on'
Assert-True (-not (Test-VCTradingVerdict $on $true $false).Pass) 'settings.json must agree'
Assert-True (-not (Test-VCTradingVerdict $on $false $false).Pass) 'trading not off'

# Set-up and binds.
Assert-True (Test-VCSetUpVerdict (New-State @{ exchange = $true; paused = $false; bindings = @() })).Pass 'set up'
Assert-True (-not (Test-VCSetUpVerdict (New-State @{ exchange = $true; paused = $true; bindings = @() })).Pass) 'paused exchange'
$bound = New-State @{ exchange = $true; paused = $false; bindings = @(@{ station = 'quarry'; key = 'q-key'; revision = 3 }, @{ station = 'foundry'; key = 'f-key'; revision = 5 })
    quarryPort = (New-Port 'q-key' 0 2300 'q-key'); foundryPort = (New-Port 'f-key' 0 3 'f-key') }
Assert-True (Test-VCBindVerdict $bound 'quarry').Pass 'quarry bound'
Assert-True (Test-VCBothBoundVerdict $bound).Pass 'both bound'
$wrong = New-State @{ exchange = $true; bindings = @(@{ station = 'quarry'; key = 'other'; revision = 3 }); quarryPort = (New-Port 'q-key' 0 4 'other') }
Assert-True (-not (Test-VCBindVerdict $wrong 'quarry').Pass) 'bound to another container'

# Trades.
$receiptBuy = @{ orderId = 'a'; station = 'quarry'; side = 'Buy'; units = 30; outcome = 'Applied'; total = 315; before = 0; after = 30; tick = 0; revision = 4 }
$b = New-State @{ exchange = $true; receiptCount = 0 }
$a = New-State @{ exchange = $true; receiptCount = 1; receipts = @($receiptBuy); credits = 685; quarryPort = (New-Port 'q-key' 30 4.2)
    stations = @(@{ id = 'quarry'; name = 'Quarry Exchange'; stock = 270; capacity = 1000; bid = 9.9; ask = 11 }, @{ id = 'foundry'; name = 'Foundry Exchange'; stock = 40; capacity = 1000; bid = 21.95; ask = 24.1 }) }
Assert-True (Test-VCTradeVerdict $b $a 'quarry' 'Buy' 30).Pass ('buy verdict: ' + (Test-VCTradeVerdict $b $a 'quarry' 'Buy' 30).Detail)
Assert-True (-not (Test-VCTradeVerdict $b $a 'quarry' 'Buy' 31).Pass) 'units must match'
Assert-True (-not (Test-VCTradeVerdict $b $a 'foundry' 'Buy' 30).Pass) 'station must match'
$noOre = New-State @{ exchange = $true; receiptCount = 1; receipts = @($receiptBuy); credits = 685
    stations = @(@{ id = 'quarry'; name = 'Quarry Exchange'; stock = 270; capacity = 1000; bid = 9.9; ask = 11 }) }
Assert-True (-not (Test-VCTradeVerdict $b $noOre 'quarry' 'Buy' 30).Pass) 'the port must hold the bought ore'
$uncertain = $receiptBuy.Clone(); $uncertain.outcome = 'Uncertain'
Assert-True (-not (Test-VCTradeVerdict $b (New-State @{ receiptCount = 1; receipts = @($uncertain); credits = 685; quarryPort = (New-Port 'q-key' 30 4.2) }) 'quarry' 'Buy' 30).Pass) 'an Uncertain receipt fails'
# A tick between the snapshots: consumption lowers stock further, which still passes; stock above the expected value fails.
$ticked = New-State @{ exchange = $true; tick = 1; receiptCount = 1; receipts = @($receiptBuy); credits = 685; quarryPort = (New-Port 'q-key' 30 4.2)
    stations = @(@{ id = 'quarry'; name = 'Quarry Exchange'; stock = 269; capacity = 1000; bid = 9.9; ask = 11 }) }
Assert-True (Test-VCTradeVerdict $b $ticked 'quarry' 'Buy' 30).Pass 'a tick in between still passes'
$receiptSell = @{ orderId = 'b'; station = 'foundry'; side = 'Sell'; units = 30; outcome = 'Applied'; total = 450; before = 30; after = 0; tick = 2; revision = 9 }
$bs = New-State @{ exchange = $true; tick = 2; receiptCount = 1; receipts = @($receiptBuy); credits = 685; foundryPort = (New-Port 'f-key' 30 3) }
$as = New-State @{ exchange = $true; tick = 2; receiptCount = 2; receipts = @($receiptBuy, $receiptSell); credits = 1135; foundryPort = (New-Port 'f-key' 0 3)
    stations = @(@{ id = 'quarry'; name = 'Quarry Exchange'; stock = 270; capacity = 1000; bid = 9.9; ask = 11 }, @{ id = 'foundry'; name = 'Foundry Exchange'; stock = 70; capacity = 1000; bid = 12.7; ask = 14 }) }
Assert-True (Test-VCTradeVerdict $bs $as 'foundry' 'Sell' 30).Pass ('sell verdict: ' + (Test-VCTradeVerdict $bs $as 'foundry' 'Sell' 30).Detail)
Assert-True (Test-VCBidDroppedVerdict $bs $as 'foundry').Pass 'bid dropped'
$later = New-State @{ tick = 3; stations = @(@{ id = 'foundry'; name = 'Foundry Exchange'; stock = 65; capacity = 1000; bid = 13.4; ask = 14.8 }) }
Assert-True (Test-VCBidRecoveryVerdict $as $later 'foundry').Pass 'bid recovered after a tick'
$sameTick = New-State @{ tick = 2; stations = @(@{ id = 'foundry'; name = 'Foundry Exchange'; stock = 70; capacity = 1000; bid = 13.4; ask = 14.8 }) }
Assert-True (-not (Test-VCBidRecoveryVerdict $as $sameTick 'foundry').Pass) 'recovery needs a tick'

# Dev requests.
$hb = New-State @{ quarryPort = (New-Port 'q-key' 30 4); foundryPort = (New-Port 'f-key' 0 2300) }
$ha = New-State @{ quarryPort = (New-Port 'q-key' 0 4); foundryPort = (New-Port 'f-key' 30 2300); lastRequestSeq = 1; lastRequest = @{ seq = 1; op = 'haul'; units = 30 } }
Assert-True (Test-VCHaulVerdict $hb $ha 30 1).Pass 'haul moved the ore'
$he = New-State @{ quarryPort = (New-Port 'q-key' 30 4); lastRequestSeq = 1; lastRequest = @{ seq = 1; op = 'haul'; units = 30; error = 'Prerequisite' } }
Assert-True (-not (Test-VCHaulVerdict $hb $he 30 1).Pass) 'a haul error fails'
Assert-True (-not (Test-VCHaulVerdict $hb $ha 30 2).Pass) 'an unhandled request fails'
$near = New-State @{ foundryPort = (New-Port 'f-key' 30 3.1); lastRequestSeq = 2; lastRequest = @{ seq = 2; op = 'teleport-foundry' } }
Assert-True (Test-VCNearPortVerdict $near 'foundry' 2).Pass 'beside the foundry port'
$far = New-State @{ foundryPort = (New-Port 'f-key' 30 10.5); lastRequestSeq = 2; lastRequest = @{ seq = 2; op = 'teleport-foundry' } }
Assert-True (-not (Test-VCNearPortVerdict $far 'foundry' 2).Pass) 'too far from the foundry port'

# Wheel and scrolling.
$w0 = New-State @{} @{ scroll = @{ offsetY = 0; extentHeight = 1400; viewportHeight = 600; box = @(0, 100, 800, 600) } }
$w1 = New-State @{} @{ scroll = @{ offsetY = 150; extentHeight = 1400; viewportHeight = 600; box = @(0, 100, 800, 600) } }
Assert-True (Test-VCWheelVerdict $w0 $w1 -1).Pass 'wheel down raises the offset'
Assert-True (Test-VCWheelVerdict $w1 $w0 1).Pass 'wheel up lowers it'
Assert-True (-not (Test-VCWheelVerdict $w0 $w0 -1).Pass) 'no movement fails'
$below = ConvertTo-State @{ inViewport = $false; box = @(10, 800, 100, 30) }
$above = ConvertTo-State @{ inViewport = $false; box = @(10, 20, 100, 30) }
$scroll = ConvertTo-State @{ box = @(0, 100, 800, 600) }
Assert-True ((Get-VCScrollDirection $below $scroll) -eq -1) 'scroll down to a control below'
Assert-True ((Get-VCScrollDirection $above $scroll) -eq 1) 'scroll up to a control above'
Assert-True ((Get-VCScrollDirection (ConvertTo-State @{ inViewport = $true; box = @(1, 1, 1, 1) }) $scroll) -eq 0) 'in view'
Write-Host 'PASS: visible check verdicts judge only published game state.'

# ---- B1 OwnerPlay: the released pinned packages, no input, no focus, the same refusals and watchdog ----
# The allowlist: exactly v0.2.1, v0.2.2 and v0.2.3, each with its tag, zip name and published SHA-256; the default is v0.2.3.
Assert-True ((@($script:VCOwnerPlayReleases.Keys) -join ',') -ceq 'v0.2.1,v0.2.2,v0.2.3') 'OwnerPlay knows exactly the releases v0.2.1, v0.2.2 and v0.2.3'
Assert-True ($script:VCOwnerPlayDefaultRelease -ceq 'v0.2.3') 'OwnerPlay defaults to v0.2.3'
$pins = @{
    'v0.2.1' = @('IndustrialFrontier-0.2.1-se2-4.0.0.3169.zip', '213a99dd39c13b930b744728d68fbbeecaecebe5b4e19c2fa1e4ee214ec61b79')
    'v0.2.2' = @('IndustrialFrontier-0.2.2-se2-4.0.0.3169.zip', 'df60f8a179fbcc994160af40d88b71d1bd389473ff338e49934cc66d98a929d4')
    'v0.2.3' = @('IndustrialFrontier-0.2.3-se2-4.1.1.84.zip', '33f8dc59e1f7bcfb7b482c54da0047f53cd21cd99211f395e6bc263706cf618d') }
foreach ($tag in 'v0.2.1', 'v0.2.2', 'v0.2.3') {
    Set-VCOwnerPlayRelease $tag
    Assert-True ($script:VCOwnerPlayZipName -ceq $pins[$tag][0] -and $script:VCOwnerPlayVersion -ceq $tag.Substring(1)) "OwnerPlay $tag pins its zip name and version"
    Assert-True ($script:VCOwnerPlayZipSha256 -ceq $pins[$tag][1]) "OwnerPlay $tag pins the published zip SHA-256"
    Assert-True ($script:VCOwnerPlayZipUrl -ceq ('https://github.com/clanker-boi/industrial-frontier/releases/download/' + $tag + '/' + $pins[$tag][0])) "OwnerPlay $tag downloads only its release asset"
}
$refused = $false; try { Set-VCOwnerPlayRelease 'v9.9.9' } catch { $refused = $true }
Assert-True $refused 'an unknown release tag is refused'
$refused = $false; try { Set-VCOwnerPlayRelease ('df60f8a179fbcc994160af40d88b71d1bd389473ff338e49934cc66d98a929d4') } catch { $refused = $true }
Assert-True $refused 'a SHA-256 is not a release tag'
Assert-True ($driver.Contains("[ValidateSet('v0.2.1', 'v0.2.2', 'v0.2.3')][string]`$Release = 'v0.2.3'")) 'the driver accepts only -Release v0.2.1|v0.2.2|v0.2.3 and defaults to v0.2.3'
Assert-True ($driver -cnotmatch '\[string\]\$(Sha|Hash|ZipSha|PackageSha|ZipUrl|Url)') 'the driver takes no SHA-256 or URL from the command line'
Set-VCOwnerPlayRelease $script:VCOwnerPlayDefaultRelease
Assert-True ($driver.Contains("'OwnerPlay' { Invoke-OwnerPlay }")) 'OwnerPlay is wired'
$ownerFunctions = @('Invoke-OwnerPlay', 'Get-OwnerPlayZip', 'Get-OwnerPlayDecision')
$owner = ($ownerFunctions | ForEach-Object { (Get-DriverFunction $_).Extent.Text }) -join "`n"
foreach ($forbidden in @('Send-GuardedInput', 'Send-MoveTo', 'Send-LeftClick', 'Send-WheelNotches', 'Send-Chord', 'Send-Digits', 'Send-R01', 'Invoke-R01',
        'SetForegroundWindow', 'SetWindowPos', 'SetCursorPos', 'SendInput', '[VcNative]::Send', 'keybd_event', 'AttachThreadInput', 'InputGuard',
        'LedgerDriver', 'Copy-SE2LedgerSmokeBuild', 'IF_R00_LEDGER_CONFIG', '-allowMultiple', 'New-SE2LedgerProbe')) {
    Assert-True (-not $owner.Contains($forbidden)) "OwnerPlay must not use $forbidden"
}
foreach ($needle in @('Get-SafetyProblems', 'Start-Watchdog $run', 'Connect-Game $run -NoMove', 'Stop-OwnedOnExit', 'Get-NewestOwnerWrite',
        '$zipSha -cne $VCOwnerPlayZipSha256', 'Get-VCOwnerPackageProblems', 'Get-IFLaunchDecision', '$decision.CanLaunch', 'Get-VCOwnerPlayStop',
        "('-plugins:' + (Join-Path `$deploy 'IndustrialFrontier.SE2.Plugin.dll'))", "-like 'IF_R00_*'", "Join-Path `$WorkDir ('artifacts\owner-play\'",
        'Get-SE2PlayerLogFacts', 'ownerAppDataUntouched')) {
    Assert-True ($owner.Contains($needle)) "OwnerPlay is missing: $needle"
}
# -VerifyOnly: everything up to the launch (package and launch decision), then out; never the launch, the run state or the owner-play folder.
Assert-True ($driver.Contains('[switch]$VerifyOnly')) 'OwnerPlay has -VerifyOnly'
$verifyAt = $owner.IndexOf('VERIFY ONLY OK')
Assert-True ($verifyAt -gt $owner.IndexOf('$decision.CanLaunch') -and $verifyAt -gt $owner.IndexOf('Get-VCOwnerPackageProblems') -and $verifyAt -lt $owner.IndexOf('Copy-SE2LedgerSave') -and $verifyAt -lt $owner.IndexOf('[Diagnostics.Process]::Start($start)') -and $verifyAt -lt $owner.IndexOf('Save-Run $run')) '-VerifyOnly stops after the verification and before the save copy, the run state and the launch'
Assert-True ($owner.Contains('owner-play-verify') -and $owner.Contains('if ($VerifyOnly) { Join-Path')) '-VerifyOnly extracts outside the owner-play folder'

Assert-True ($owner.Substring($verifyAt, 300).Contains('return')) '-VerifyOnly returns'
# The SHA-256 check comes before anything is extracted from the zip, and the launch decision before the launch.
Assert-True ($owner.IndexOf('$zipSha -cne $VCOwnerPlayZipSha256') -lt $owner.IndexOf('Expand-Archive')) 'OwnerPlay verifies the zip before extracting it'
Assert-True ($owner.IndexOf('$decision.CanLaunch') -lt $owner.IndexOf('[Diagnostics.Process]::Start($start)')) 'OwnerPlay checks the launch decision before the launch'
Assert-True ($owner.IndexOf('Stop-OwnedOnExit') -gt $owner.IndexOf('} finally {')) 'OwnerPlay closes the game on every way out'
# Connect-Game moves the window only when not told otherwise; OwnerPlay never moves it.
$connect = (Get-DriverFunction 'Connect-Game').Extent.Text
Assert-True ($connect.Contains('if (-not $NoMove) { $null = [VcNative]::SetWindowPos(')) 'Connect-Game -NoMove leaves the window alone'
# The package check, on synthetic packages.
$sha = { param([string]$c) ([string]$c * 64).Substring(0, 64) }
$files = @{ 'IndustrialFrontier.Core.dll' = (& $sha 'a'); 'IndustrialFrontier.SE2.Plugin.dll' = (& $sha 'b'); 'README.txt' = (& $sha 'c'); 'build-info.json' = (& $sha 'd'); 'SHA256SUMS.txt' = (& $sha 'e') }
$sums = (@('IndustrialFrontier.Core.dll', 'IndustrialFrontier.SE2.Plugin.dll', 'README.txt', 'build-info.json') | ForEach-Object { $files[$_] + '  ' + $_ }) -join "`n"
$info = [pscustomobject]@{ flavor = 'player'; modVersion = $script:VCOwnerPlayVersion; files = @([pscustomobject]@{ name = 'IndustrialFrontier.Core.dll'; sha256 = (& $sha 'a') },
        [pscustomobject]@{ name = 'IndustrialFrontier.SE2.Plugin.dll'; sha256 = (& $sha 'b') }) }
$pin = $script:VCOwnerPlayZipSha256
Assert-True (@(Get-VCOwnerPackageProblems -ZipSha256 $pin -FileSha256 $files -Sums $sums -BuildInfo $info).Count -eq 0) 'a clean pinned-release package passes'
Assert-True (@(Get-VCOwnerPackageProblems -ZipSha256 (& $sha 'f') -FileSha256 $files -Sums $sums -BuildInfo $info).Count -eq 1) 'another zip is refused'
$tampered = $files.Clone(); $tampered['IndustrialFrontier.SE2.Plugin.dll'] = (& $sha '9')
Assert-True (@(Get-VCOwnerPackageProblems -ZipSha256 $pin -FileSha256 $tampered -Sums $sums -BuildInfo $info).Count -eq 2) 'a changed DLL is refused (SHA256SUMS and build-info)'
$extra = $files.Clone(); $extra['IndustrialFrontier.SE2.LedgerDriver.dll'] = (& $sha '8')
Assert-True (@(Get-VCOwnerPackageProblems -ZipSha256 $pin -FileSha256 $extra -Sums $sums -BuildInfo $info) -ccontains 'IndustrialFrontier.SE2.LedgerDriver.dll is not in SHA256SUMS.txt') 'an extra file is refused'
$dev = [pscustomobject]@{ flavor = 'dev'; modVersion = '0.2.0'; files = $info.files }
Assert-True (@(Get-VCOwnerPackageProblems -ZipSha256 $pin -FileSha256 $files -Sums $sums -BuildInfo $dev).Count -eq 2) 'a Dev or older build-info is refused'
Assert-True (@(Get-VCOwnerPackageProblems -ZipSha256 $pin -FileSha256 $files -Sums $sums -BuildInfo $null) -ccontains 'build-info.json unreadable') 'a missing build-info is refused'
# When the owner playtest ends.
$deadline = [DateTime]::UtcNow.AddMinutes(5).Ticks
$stop = { param([int]$e = 0, [bool]$s = $false, [bool]$p = $false, [bool]$c = $false, [long]$now = [DateTime]::UtcNow.Ticks)
    Get-VCOwnerPlayStop -EmptyLooks $e -StopExists $s -PauseExists $p -CodRunning $c -NowTicks $now -DeadlineTicks $deadline }
Assert-True ($null -eq (& $stop)) 'a running game with no signal keeps going'
Assert-True ($null -eq (& $stop 2)) 'two empty looks are not a quit yet'
Assert-True ((& $stop 3) -ceq 'owner quit') 'three empty looks: the owner quit'
Assert-True ((& $stop 0 $true) -ceq 'STOP file') 'STOP ends it'
Assert-True ((& $stop 0 $false $true) -ceq 'pause file') 'the pause file ends it'
Assert-True ((& $stop 0 $false $false $true) -ceq 'cod process') 'cod ends it'
Assert-True ((& $stop 0 $false $false $false ($deadline + 1)) -ceq 'deadline') 'the deadline ends it'
Assert-True ($script:VCOwnerPlayDefaultMinutes -eq 75 -and $driver.Contains('$minutes = if ($MaxMinutesGiven) { $MaxMinutes } else { $VCOwnerPlayDefaultMinutes }')) 'OwnerPlay caps the session at 75 minutes by default'
Write-Host 'PASS: OwnerPlay launches only a verified pinned package, sends no input and closes on every signal.'

# ---- the Player package policy refuses the visible check's types, flag, files and schema (negative case) ----
. (Join-Path $repo 'scripts/SE2.PlayerPackage.ps1')
function New-Dump([object[]]$Types = @(), [string[]]$Strings = @()) {
    [pscustomobject]@{ types = @($Types); userStrings = @($Strings); assemblyReferences = @(); assemblyAttributes = @() }
}
function New-DumpType([string]$Namespace, [string]$Name) {
    [pscustomobject]@{ name = $Name; fullName = ($Namespace + '.' + $Name); methods = @(); fields = @(); properties = @(); events = @() }
}
Assert-True (@(Get-IFDevContentViolations (New-Dump @(New-DumpType 'IndustrialFrontier.SE2.Plugin' 'LedgerPanelScreen') @('settings.json'))).Count -eq 0) 'a clean dump passes the package policy'
foreach ($type in @('LedgerVisibleProbe', 'LedgerVisibleProbes', 'LedgerVisibleUi')) {
    $found = @(Get-IFDevContentViolations (New-Dump @(New-DumpType 'IndustrialFrontier.SE2.LedgerDriver' $type)))
    Assert-True ($found -ccontains "type IndustrialFrontier.SE2.LedgerDriver.$type") "the package policy must refuse type $type"
}
foreach ($text in @('IF_R00_LEDGER_VISIBLE', 'visible-state.json', 'visible-request.json', 'if-visible-state/1', 'IF_VCHECK_DIR')) {
    $found = @(Get-IFDevContentViolations (New-Dump @() @($text)))
    Assert-True ($found -ccontains "string $text") "the package policy must refuse the string '$text'"
}
Write-Host 'PASS: the Player package policy refuses the visible check''s types, flag, files and schema.'
