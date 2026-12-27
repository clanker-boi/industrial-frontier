# Tests for the meeting hold (scripts/prelaunch-hold) with a fake claude: no calendar, no network, no game. Also runs the
# driver's own Invoke-PrelaunchHold and poll on it. PowerShell 5.1 and 7 compatible.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$hook = Join-Path $repo 'scripts/prelaunch-hold/Test-MeetingHold.ps1'
$driverPath = Join-Path $repo 'probes/visible-check/Invoke-VisibleCheck.ps1'
$shell = (Get-Process -Id $PID).Path
function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }

$temp = Join-Path ([IO.Path]::GetTempPath()) ('if-hold-test-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $temp
$saved = @($env:IF_MEETING_HOLD_CLAUDE, $env:IF_VC_ACTION, $env:IF_FAKE_CASE, $env:IF_FAKE_SEEN)
try {
    $env:IF_VC_ACTION = $null
    $fake = Join-Path $temp 'fake-claude.ps1'
    Set-Content -LiteralPath $fake -Encoding ascii -Value @'
$prompt = [Console]::In.ReadToEnd()
if ($env:IF_FAKE_SEEN) { Set-Content -LiteralPath $env:IF_FAKE_SEEN -Value (($args -join ' ') + "`n" + $prompt) }
$case = $env:IF_FAKE_CASE
if ($case -eq 'timeout') { Start-Sleep -Seconds 60 }
if ($case -eq 'exit') { [Console]::Error.WriteLine('SECRET-TITLE'); exit 1 }
if ($case -eq 'garbage') { 'SECRET-TITLE is not JSON'; exit 0 }
$g = 'mcp__claude_ai_Google_Calendar__list_events'; $n = 'mcp__claude_ai_Notion__notion-calendar-list-events'
$tools = if ($case -eq 'notools') { @('Other') } else { @($g, $n) }
$answer = switch ($case) {
    'busy' { '{"busy":true,"until":"2030-01-02T14:30:00+00:00","reason":"SECRET-TITLE"}' }
    'fenced' { "``````json`n{`"busy`":false,`"until`":null}`n``````" }
    'prose' { 'You are free. {"busy":false,"until":null}' }
    'stringbool' { '{"busy":"false","until":null}' }
    'extra' { '{"busy":false,"until":null,"title":"SECRET-TITLE"}' }
    default { '{"busy":false,"until":null}' }
}
$events = [Collections.Generic.List[object]]::new()
$events.Add(@{ type = 'system'; subtype = 'init'; tools = $tools })
$id = 0
foreach ($t in @($g, $n)) {
    if ($case -eq 'notools' -or ($case -eq 'onecalendar' -and $t -eq $n)) { continue }
    $id++
    $events.Add(@{ type = 'assistant'; message = @{ content = @(@{ type = 'tool_use'; id = "u$id"; name = $t; input = @{} }) } })
    $events.Add(@{ type = 'user'; message = @{ content = @(@{ type = 'tool_result'; tool_use_id = "u$id"; is_error = ($case -eq 'toolerror' -and $t -eq $n); content = 'SECRET-TITLE' }) } })
}
$events.Add(@{ type = 'result'; subtype = 'success'; is_error = $false; result = $answer })
ConvertTo-Json -InputObject $events.ToArray() -Depth 8 -Compress
'@

    function Invoke-Hold([string]$Case, [string[]]$More = @()) {
        $env:IF_FAKE_CASE = $Case
        $lines = @(& $shell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $hook -ClaudePath $fake @More)
        $code = $LASTEXITCODE
        Assert-True ($lines.Count -eq 1) "$Case`: one verdict line, got $($lines.Count): $($lines -join ' | ')"
        Assert-True (-not $lines[0].Contains('SECRET')) "$Case`: claude output leaked into the verdict"
        [pscustomobject]@{ Code = $code; Line = $lines[0]; Verdict = ($lines[0] | ConvertFrom-Json) }
    }

    $env:IF_FAKE_SEEN = Join-Path $temp 'seen.txt'
    $r = Invoke-Hold 'clear'
    Assert-True ($r.Code -eq 0 -and $r.Verdict.busy -eq $false -and $r.Verdict.reason -ceq 'clear') "clear: $($r.Line)"
    $seen = [IO.File]::ReadAllText($env:IF_FAKE_SEEN)
    foreach ($needle in '-p --output-format json', '--no-session-persistence', '--max-turns 5', '--permission-mode dontAsk', 'mcp__claude_ai_Google_Calendar__list_events') {
        Assert-True ($seen.Contains($needle)) "claude is called without: $needle"
    }
    $env:IF_FAKE_SEEN = $null
    $r = Invoke-Hold 'fenced'
    Assert-True ($r.Code -eq 0) "a fenced answer: $($r.Line)"
    $r = Invoke-Hold 'busy'
    $expected = 'meeting until ' + [DateTimeOffset]::Parse('2030-01-02T14:30:00+00:00').ToLocalTime().ToString('HH:mm', [Globalization.CultureInfo]::InvariantCulture)
    Assert-True ($r.Code -eq 3 -and $r.Verdict.busy -eq $true -and $r.Verdict.reason -ceq $expected) "busy: $($r.Line)"
    foreach ($case in 'garbage', 'prose', 'stringbool', 'extra', 'exit', 'notools', 'onecalendar', 'toolerror') {
        $r = Invoke-Hold $case
        Assert-True ($r.Code -eq 4 -and $null -eq $r.Verdict.busy -and $r.Verdict.reason.StartsWith('calendar check failed, launch refused: ')) "$case must fail closed: $($r.Code) $($r.Line)"
    }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $r = Invoke-Hold 'timeout' @('-TimeoutSeconds', '4')
    Assert-True ($r.Code -eq 4 -and $r.Line.Contains('no answer within 4 s') -and $clock.Elapsed.TotalSeconds -lt 30) "timeout: $($r.Line) after $($clock.Elapsed.TotalSeconds) s"
    $lines = @(& $shell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $hook -ClaudePath (Join-Path $temp 'missing-claude'))
    Assert-True ($LASTEXITCODE -eq 4 -and $lines[0].Contains('claude could not be started')) "missing claude: $($lines -join ' | ')"
    $env:IF_VC_ACTION = 'Hidden'
    $r = Invoke-Hold 'busy'
    Assert-True ($r.Code -eq 0) "a Hidden run is not held: $($r.Line)"
    $env:IF_VC_ACTION = $null
    Write-Host 'PASS: meeting hold verdicts (clear 0, busy 3; malformed, timeout, failures 4) print nothing from the calendar.'

    # ---- -Install ----
    $installed = Join-Path $temp 'installed-hold.ps1'
    $null = & $shell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $hook -Install -InstallPath $installed
    Assert-True ($LASTEXITCODE -eq 0 -and (Get-FileHash $installed).Hash -eq (Get-FileHash $hook).Hash) '-Install copies the script'
    Set-Content -LiteralPath $installed -Value 'exit 0'
    $null = & $shell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $hook -Install -InstallPath $installed
    Assert-True ($LASTEXITCODE -eq 1 -and ([IO.File]::ReadAllText($installed)).Trim() -ceq 'exit 0') '-Install keeps a different hook'
    $null = & $shell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $hook -Install -InstallPath $installed -Force
    Assert-True ($LASTEXITCODE -eq 0 -and (Get-FileHash $installed).Hash -eq (Get-FileHash $hook).Hash) '-Force replaces it'

    # ---- the driver refuses the launch on 3 and 4, and its poll only warns (hidden windows: Windows only) ----
    if ($env:OS -ne 'Windows_NT') { Write-Host 'SKIP: the driver hook starts a hidden window (Windows only).'; return }
    $tokens = $null; $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($driverPath, [ref]$tokens, [ref]$errors)
    foreach ($name in 'Start-HoldProcess', 'Start-HoldPoll', 'Write-HoldWarning', 'Update-HoldPoll', 'Stop-HoldProcess', 'Stop-HoldPoll', 'Invoke-PrelaunchHold') {
        $found = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -ceq $name }, $true))
        Assert-True ($found.Count -eq 1) "driver function missing: $name"
        . ([scriptblock]::Create($found[0].Extent.Text))
    }
    $script:notes = [Collections.Generic.List[string]]::new()
    function Write-Step([string]$Text) { }
    function Fail([string]$Text) { throw $Text }
    function Invoke-Notify([string]$Event, [string]$Message) { $script:notes.Add("$Event`: $Message") }
    function Stop-ProcessTree([int]$ProcessId) { $null = & "$env:SystemRoot\System32\taskkill.exe" /T /F /PID $ProcessId 2>&1 }
    $script:PrelaunchHoldSeconds = 60
    $PrelaunchHold = $installed
    $env:IF_MEETING_HOLD_CLAUDE = $fake
    function Get-Refusal([string]$Case) {
        $env:IF_FAKE_CASE = $Case
        try { Invoke-PrelaunchHold; '' } catch { $_.Exception.Message }
    }
    foreach ($Action in 'Driven', 'OwnerPlay') {
        Assert-True ((Get-Refusal 'clear') -ceq '') "$Action`: clear launches"
        Assert-True ((Get-Refusal 'busy').Contains('refused the launch (exit code 3)')) "$Action`: busy refuses"
        Assert-True ((Get-Refusal 'garbage').Contains('refused the launch (exit code 4)')) "$Action`: unreadable refuses"
    }
    $Action = 'Hidden'
    Assert-True ((Get-Refusal 'busy') -ceq '') 'the driver tells the hook about a Hidden run'
    Assert-True ($null -eq $env:IF_VC_ACTION) 'IF_VC_ACTION is removed again'

    $Action = 'OwnerPlay'
    $script:HoldPoll = $null
    $HoldPollMinutes = 0
    Start-HoldPoll; Update-HoldPoll
    Assert-True ($null -eq $script:HoldPoll) 'the poll is off by default'
    $HoldPollMinutes = 10
    foreach ($case in @(@('busy', 'meeting now or soon'), @('garbage', 'exit code 4'), @('clear', ''))) {
        $env:IF_FAKE_CASE = $case[0]
        $script:notes.Clear()
        Start-HoldPoll; Update-HoldPoll
        Assert-True ($null -eq $script:HoldPoll.process) 'nothing runs before the first interval'
        $script:HoldPoll.due = [DateTime]::UtcNow
        Update-HoldPoll
        Assert-True ($null -ne $script:HoldPoll.process) 'the due poll starts the hook'
        Assert-True ($script:HoldPoll.process.WaitForExit(30000)) 'the polled hook ends'
        Update-HoldPoll
        if ($case[1]) { Assert-True ($script:notes.Count -eq 1 -and $script:notes[0].StartsWith('warning: ') -and $script:notes[0].Contains($case[1])) "poll warns on $($case[0]): $($script:notes -join ' | ')" }
        else { Assert-True ($script:notes.Count -eq 0) 'a clear poll is silent' }
        Stop-HoldPoll
    }
    $driver = [IO.File]::ReadAllText($driverPath)
    Assert-True ($driver.Contains('[ValidateRange(0, 240)][int]$HoldPollMinutes = 0')) '-HoldPollMinutes defaults to off'
    foreach ($name in 'Update-HoldPoll', 'Write-HoldWarning') {
        $text = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -ceq $name }, $true))[0].Extent.Text
        Assert-True ($text -notmatch 'Stop-Owned|Stop-R01|Fail |throw ') "$name never stops the run or the game"
    }
    Write-Host 'PASS: the driver refuses on 3 and 4, and the poll only warns.'
}
finally {
    $env:IF_MEETING_HOLD_CLAUDE, $env:IF_VC_ACTION, $env:IF_FAKE_CASE, $env:IF_FAKE_SEEN = $saved
    Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
}
