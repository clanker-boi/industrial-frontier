# Synthetic policy tests for the isolated mod-owned panel fixture.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.Common.ps1')
. (Join-Path $repo 'scripts/SE2.SaveGuard.ps1')
. (Join-Path $repo 'scripts/SE2.MarkerSmoke.ps1')
. (Join-Path $repo 'scripts/SE2.LedgerSmoke.ps1')

function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
$run = [guid]::NewGuid().ToString('N')
$screen = 'IndustrialFrontierLedgerPanel'
$sha = 'A' * 64
$controls = @('IfLedgerMode', 'IfLedgerRevision', 'IfLedgerStation', 'IfLedgerBalances', 'IfLedgerWarning', 'IfLedgerStatus',
    'IfLedgerInitialize', 'IfLedgerAdvance', 'IfLedgerClose')

function Check([switch]$Enabled) {
    $files = @('frame0.png')
    if ($Enabled) { $files += @('frame1.png', 'frame2.png', 'frame3.png', 'tree1.json', 'tree2.json', 'tree3.json') }
    return [ordered]@{ exitCode = 0; cleanEngineShutdown = $true; loggedWarningsOrErrors = 0; worldLoads = 1
        closeWindowCount = 1; stoppedProcessCount = 0; protectedProcessCount = 0; focusSamples = 50
        focusOwnedSamples = 0; focusViolation = $false; saveContainerOnDisk = [bool]$Enabled; saveFinishedLogLines = [int][bool]$Enabled
        uiFiles = @($files | ForEach-Object { @{ path = 'AppData/ui/' + $_; bytes = 120; sha256 = $sha } })
        panelSaveMeta = [pscustomobject]@{ detected = $true; usedDebugMenu = $false; kind = 'Manual' } }
}
function Ev([string]$Phase, [hashtable]$Data = @{}) {
    $event = @{ phase = $Phase; errorType = $null; runId = $run }
    foreach ($key in $Data.Keys) { $event[$key] = $Data[$key] }
    return [pscustomobject]$event
}
function Frame([int]$Id, [switch]$Open) {
    Ev 'uiFrame' @{ frame = 'frame' + $Id; bytes = 120; width = 1280; height = 720; maxLuma = 250; variance = 8
        menuOpen = $false; panelOpen = [bool]$Open; panelCreations = [int]($Id -gt 0) }
}
function Tree([int]$Id, [string]$Mode, [string]$Revision, [string]$Warning) {
    Ev 'uiTree' @{ tree = 'tree' + $Id; screenName = $screen; screenState = 'Open'; nodes = 12; writeError = $null
        attachedToTopLevel = $true; isVisible = $true; truncated = $false; namedControls = $controls.Clone()
        buttons = @('Advance', 'Initialize', 'Close'); mode = $Mode; revision = $Revision; warning = $Warning }
}
function InvokeFixture([string]$Button, [int]$Revision) {
    Ev 'uiInvoke' @{ button = 'IfLedger' + $Button; revisionBefore = $Revision; route = 'automationPeer' }
}
function PanelFixture([switch]$Enabled) {
    $ui = if ($Enabled) { 'Panel' } else { 'PanelAbsent' }
    Ev 'pluginLoaded' @{ ledgerEnabled = $true; ui = $ui; panel = $null }
    Ev 'ledgerInit' @{ mode = 'Uninitialized'; status = 'Missing' }
    Ev 'ledgerReady' @{ mode = 'Uninitialized' }
    Ev 'uiObserve' @{ ui = $ui }
    Frame 0
    Ev 'uiPanelToggle' @{ screenName = $screen; accepted = [bool]$Enabled; menuOpen = $false }
    if ($Enabled) {
        Ev 'uiScreen' @{ name = $screen }
        Ev 'uiPanelState' @{ screenName = $screen; state = 'Open'; disposed = $false; menuOpen = $false; panelCreations = 1 }
        Frame 1 -Open
        Tree 1 'Uninitialized' '' 'Initialize required'
        InvokeFixture 'Advance' -1
        Ev 'uiLedger' @{ step = 'advanceBeforeInitialize'; mode = 'Uninitialized'; revision = -1; feedback = 'Command refused. Uninitialized.' }
        InvokeFixture 'Initialize' -1
        Ev 'uiLedger' @{ step = 'initialize'; mode = 'Active'; revision = 0; feedback = 'World ledger initialized.' }
        Frame 2 -Open
        Tree 2 'Active' '0' ''
        InvokeFixture 'Advance' 0
        Ev 'uiLedger' @{ step = 'advance'; mode = 'Active'; revision = 1; feedback = 'Advanced one simulation tick.' }
        Tree 3 'Active' '1' ''
        InvokeFixture 'Close' 1
        Ev 'uiPanelState' @{ screenName = $screen; state = 'Closed'; disposed = $true; menuOpen = $false; panelCreations = 1 }
        Frame 3
        Ev 'saveRequested'
        Ev 'captureCalled' @{ mode = 'Active'; revision = 1; sha256 = $sha }
        Ev 'saveCompleted' @{ result = 'Success'; exists = $true; onServerSceneThread = $true }
    }
    Ev 'uiDone' @{ ui = $ui; panelCreations = [int][bool]$Enabled; panelOpen = $false; menuOpen = $false
        mode = $(if ($Enabled) { 'Active' } else { 'Uninitialized' }); revision = $(if ($Enabled) { 1 } else { -1 }) }
    Ev 'uiDisposed' @{ finished = $true; panelCreations = [int][bool]$Enabled; menuOpen = $false }
}

$positive = Test-SE2LedgerModPanel (PanelFixture -Enabled) $run (Check -Enabled) -Enabled
Assert-True ($positive.status -ceq 'passed') ('Rejected enabled panel: ' + ($positive.failures -join ', '))
$negative = Test-SE2LedgerModPanel (PanelFixture) $run (Check)
Assert-True ($negative.status -ceq 'passed') ('Rejected disabled panel: ' + ($negative.failures -join ', '))

foreach ($change in @(
    @{ phase = 'uiFrame'; key = 'maxLuma'; value = 0; failure = 'panelFrame-frame0' },
    @{ phase = 'uiFrame'; key = 'menuOpen'; value = $true; failure = 'panelFrame-frame0' },
    @{ phase = 'uiFrame'; key = 'panelCreations'; value = 1; failure = 'panelFrame-frame0' },
    @{ phase = 'uiTree'; key = 'namedControls'; value = @('IfLedgerAdvance'); failure = 'panelTrees' },
    @{ phase = 'uiTree'; key = 'warning'; value = 'empty save'; failure = 'panelTreeValues' },
    @{ phase = 'uiInvoke'; key = 'route'; value = 'synthetic'; failure = 'panelInvoke' },
    @{ phase = 'uiLedger'; key = 'feedback'; value = ''; failure = 'panelFeedback' },
    @{ phase = 'uiPanelState'; key = 'state'; value = 'Closing'; failure = 'panelScreenStates' },
    @{ phase = 'uiDisposed'; key = 'finished'; value = $false; failure = 'panelLifecycle' })) {
    $events = @(PanelFixture -Enabled)
    $target = $events | Where-Object { $_.phase -ceq $change.phase } | Select-Object -First 1
    $target.PSObject.Properties[$change.key].Value = $change.value
    $result = Test-SE2LedgerModPanel $events $run (Check -Enabled) -Enabled
    Assert-True ($result.status -ceq 'failed' -and $change.failure -in $result.failures) ('Accepted bad ' + $change.key)
}
foreach ($change in @(
    @{ key = 'focusSamples'; value = 0; failure = 'focus' },
    @{ key = 'focusOwnedSamples'; value = 1; failure = 'focus' },
    @{ key = 'focusViolation'; value = $true; failure = 'focus' },
    @{ key = 'loggedWarningsOrErrors'; value = 1; failure = 'loggedWarningsOrErrors' },
    @{ key = 'panelSaveMeta'; value = [pscustomobject]@{ detected = $true; usedDebugMenu = $true; kind = 'Manual' }; failure = 'panelSave' },
    @{ key = 'panelSaveMeta'; value = [pscustomobject]@{ detected = $false; usedDebugMenu = $null; kind = 'Manual' }; failure = 'panelSave' },
    @{ key = 'uiFiles'; value = @(); failure = 'panelUiFiles' })) {
    $check = Check -Enabled
    $check[$change.key] = $change.value
    $result = Test-SE2LedgerModPanel (PanelFixture -Enabled) $run $check -Enabled
    Assert-True ($result.status -ceq 'failed' -and $change.failure -in $result.failures) ('Accepted bad ' + $change.key)
}
$events = @(PanelFixture) + @(Ev 'uiScreen' @{ name = $screen })
Assert-True ('panelAbsent' -in (Test-SE2LedgerModPanel $events $run (Check)).failures) 'A disabled panel was created.'
Write-Host 'PASS: the panel requires four non-black frames, all nine controls, real presses, expected ledger states, disposal, and an untainted save.'

$start = [Diagnostics.ProcessStartInfo]::new()
$start.EnvironmentVariables['IF_R00_LEDGER_PANEL'] = 'inherited'
$start.EnvironmentVariables['IF_R00_LEDGER_PANEL_F3'] = '1'
Set-SE2LedgerPanelEnvironment -StartInfo $start
Assert-True (-not $start.EnvironmentVariables.ContainsKey('IF_R00_LEDGER_PANEL')) 'Inherited panel flag leaked.'
Assert-True (-not $start.EnvironmentVariables.ContainsKey('IF_R00_LEDGER_PANEL_F3')) 'Inherited F3 mapping flag leaked.'
Set-SE2LedgerPanelEnvironment -StartInfo $start -Enabled
Assert-True ($start.EnvironmentVariables['IF_R00_LEDGER_PANEL'] -ceq '1') 'Panel opt-in missing.'
Assert-True (-not $start.EnvironmentVariables.ContainsKey('IF_R00_LEDGER_PANEL_F3')) 'Panel fixture enabled F3 mapping.'
Assert-True ((New-SE2LedgerProbe -RunId $run -Ui Panel -SaveName ('IF-R00-' + $run)).Ui -ceq 'Panel') 'Positive fixture config rejected.'
Assert-True ((New-SE2LedgerProbe -RunId $run -Ui PanelAbsent).Ui -ceq 'PanelAbsent') 'Negative fixture config rejected.'
$blocked = $false
try { $null = New-SE2LedgerProbe -RunId $run -Ui PanelAbsent -SaveName ('IF-R00-' + $run) } catch { $blocked = $true }
Assert-True $blocked 'Negative fixture accepted a save target.'
$launcher = Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw
Assert-True ($launcher -cmatch '\[ValidateSet\([^\r\n)]*''LedgerPanel''[^\r\n)]*\)\]\[string\[\]\]\$LedgerCase' -and
    $launcher -cnotmatch '\$LedgerCase = @\([^\r\n)]*''LedgerPanel''') 'The mod panel fixture must be opt-in by case name.'
Assert-True ($launcher.Contains('Set-SE2LedgerPanelEnvironment -StartInfo $start -Enabled:$EnableLedgerPanel') -and
    $launcher.Contains('if ($focusHit) { break }')) 'Every owned launch must clear F3 and abort if it gets focus.'

$root = Join-Path ([IO.Path]::GetTempPath()) ('if-panel-policy-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
try {
    $meta = Join-Path $root '.container-info'
    Assert-True ($null -eq (Get-SE2LedgerPanelSaveEvidence $root)) 'Missing metadata yielded evidence.'
    '{"$Value":{"Meta":{"UsedDebugMenu":false,"SaveKind":"Manual"}}}' | Set-Content -LiteralPath $meta -Encoding ascii
    $read = Get-SE2LedgerPanelSaveEvidence $root
    Assert-True ($read.detected -and $read.usedDebugMenu -eq $false -and $read.kind -ceq 'Manual') 'Native container shape rejected.'
    '{"$Value":{"Meta":{"UsedDebugMenu":"false","SaveKind":"Manual"}}}' | Set-Content -LiteralPath $meta -Encoding ascii
    Assert-True (-not (Get-SE2LedgerPanelSaveEvidence $root).detected) 'String was accepted for native UsedDebugMenu bool.'
} finally {
    $resolved = [IO.Path]::GetFullPath($root)
    if ((Split-Path -Parent $resolved).TrimEnd('\', '/') -ceq ([IO.Path]::GetTempPath()).TrimEnd('\', '/') -and
        (Split-Path -Leaf $resolved) -cmatch '^if-panel-policy-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
Write-Host 'PASS: the positive probe saves to its guarded name; the negative probe and F3 mapping remain off.'

# Panel layout (owner in-game check, December 5: the wheel did not scroll, button text was too large). Details and
# the size arithmetic are in tests/IndustrialFrontier.SE2.ContractTests/LedgerPanelLayoutTests.cs.
$screenSource = Get-Content -LiteralPath (Join-Path $repo 'src/IndustrialFrontier.SE2.Plugin/LedgerPanelScreen.cs') -Raw
Assert-True ($screenSource.Contains('Content = new ScrollViewer') -and
    ([regex]::Matches($screenSource, '\bTab\("\w+"')).Count -eq 3 -and $screenSource -cnotmatch '\bnew\s+TabItem\b') 'Every panel tab must be a ScrollViewer made by Tab().'
Assert-True ($screenSource.Contains('AddHandler(PointerWheelChangedEvent, OnWheelTunnel, RoutingStrategies.Tunnel, handledEventsToo: true);') -and
    $screenSource.Contains('AddHandler(PointerWheelChangedEvent, OnWheelBubble, RoutingStrategies.Bubble, handledEventsToo: true);')) 'The panel must scroll the open tab on unconsumed wheel events.'
Assert-True ($screenSource -cnotmatch '\bnew\s+Button\b|\bButton\s+\w+\s*=\s*new\b' -and $screenSource -cnotmatch '\bContent\s*=\s*"') 'Panel buttons must come from ActionButton with a label constant.'
$fixedSizes = @([regex]::Matches($screenSource, '(?<![\w.])(Width|Height)\s*=\s*[^,\r\n}]+') | ForEach-Object { $_.Value.Trim() })
Assert-True ($fixedSizes.Count -eq 1 -and $fixedSizes[0] -ceq 'Width = LedgerPanelLayout.PanelWidth') ('Fixed control sizes: ' + ($fixedSizes -join '; '))
Write-Host 'PASS: every panel tab scrolls (wheel included), and buttons size to their labels without fixed widths.'

# PanelInput (owner visible check of 8c099bf: the wheel over the panel changed the toolbar). The probe shape and verdict.
$inputProbe = New-SE2LedgerProbe -RunId $run -Ui Input
Assert-True ($inputProbe.Ui -ceq 'Input' -and -not $inputProbe.Contains('SaveName') -and -not $inputProbe.Contains('FrameHistory')) 'Input probe shape.'
try { New-SE2LedgerProbe -RunId $run -Ui Input -SaveName ('IF-R00-' + $run) | Out-Null; throw 'accepted' } catch { Assert-True ($_.Exception.Message -cne 'accepted') 'Input probe with a save was accepted.' }
function InputFixture {
    Ev 'pluginLoaded' @{ ledgerEnabled = $true; ui = 'Input'; panel = $null }
    Ev 'ledgerInit' @{ mode = 'Uninitialized'; status = 'Missing' }
    Ev 'inputObserve' @{ ui = 'Input' }
    Ev 'inputToolbar' @{ when = 'before'; toolbarActive = $true; toolbarScreens = 1; toolbarLayer = 'Toolbar'; waitedTicks = 0 }
    Ev 'inputPanelToggle' @{ accepted = $true }
    Ev 'inputPanelState' @{ state = 'Open'; disposed = $false; panelCreations = 1 }
    Ev 'inputToolbar' @{ when = 'open'; toolbarActive = $false; toolbarScreens = 1; toolbarLayer = 'Toolbar'; waitedTicks = 1; matchedReads = 2 }
    Ev 'inputHotkeyClose' @{ route = 'hotkeyToggle'; accepted = $true; panelContextActive = $true; probeInputHooked = $true; inputCallbacksWhileOpen = 120 }
    Ev 'inputPanelState' @{ state = 'Closed'; disposed = $true; panelCreations = 1 }
    Ev 'inputToolbar' @{ when = 'closed'; toolbarActive = $true; toolbarScreens = 1; toolbarLayer = 'Toolbar'; waitedTicks = 1 }
    Ev 'inputDone' @{ mode = 'Uninitialized'; revision = -1 }
    Ev 'inputDisposed' @{ finished = $true; mode = 'Uninitialized'; revision = -1 }
}
$inputCheck = Check
$inputResult = Test-SE2LedgerPanelInput (InputFixture) $run $inputCheck
Assert-True ($inputResult.status -ceq 'passed') ('Rejected a good input run: ' + ($inputResult.failures -join ', '))
foreach ($change in @(
    @{ index = 0; key = 'toolbarActive'; value = $false; failure = 'inputToolbar' },
    @{ index = 1; key = 'toolbarActive'; value = $true; failure = 'inputToolbar' },
    @{ index = 2; key = 'toolbarActive'; value = $false; failure = 'inputToolbar' },
    @{ index = 1; key = 'toolbarScreens'; value = 0; failure = 'inputToolbar' },
    @{ index = 1; key = 'matchedReads'; value = 1; failure = 'inputToolbar' })) {
    $events = @(InputFixture)
    $target = @($events | Where-Object { $_.phase -ceq 'inputToolbar' })[$change.index]
    $target.PSObject.Properties[$change.key].Value = $change.value
    $result = Test-SE2LedgerPanelInput $events $run $inputCheck
    Assert-True ($result.status -ceq 'failed' -and $change.failure -in $result.failures) ('Accepted bad toolbar ' + $change.key + ' at ' + $change.index)
}
foreach ($change in @(
    @{ key = 'accepted'; value = $false }, @{ key = 'panelContextActive'; value = $false },
    @{ key = 'probeInputHooked'; value = $false }, @{ key = 'inputCallbacksWhileOpen'; value = 0 }, @{ key = 'route'; value = 'closeButton' })) {
    $events = @(InputFixture)
    $target = $events | Where-Object { $_.phase -ceq 'inputHotkeyClose' } | Select-Object -First 1
    $target.PSObject.Properties[$change.key].Value = $change.value
    $result = Test-SE2LedgerPanelInput $events $run $inputCheck
    Assert-True ($result.status -ceq 'failed' -and 'inputHotkeyClose' -in $result.failures) ('Accepted bad hotkey ' + $change.key)
}
$events = @(InputFixture) + @(Ev 'saveRequested')
Assert-True ('inputNotReadOnly' -in (Test-SE2LedgerPanelInput $events $run $inputCheck).failures) 'Accepted a save in the input run.'
$events = @(InputFixture | Where-Object { -not ($_.phase -ceq 'inputToolbar' -and $_.when -ceq 'closed') })
Assert-True ('inputToolbar' -in (Test-SE2LedgerPanelInput $events $run $inputCheck).failures) 'Accepted a run without the after-close toolbar check.'
$check = Check
$check['focusOwnedSamples'] = 1
Assert-True ('focusOwnedSamples' -in (Test-SE2LedgerPanelInput (InputFixture) $run $check).failures) 'Accepted a focus violation.'
$runner = Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw
$default = [regex]::Match($runner, '\[string\[\]\]\$LedgerCase = @\(([^)]*)\)')
Assert-True ($default.Success -and $default.Groups[1].Value -cnotmatch 'PanelInput') 'PanelInput must never be in the default case set.'
$panelModel = $screenSource.Substring($screenSource.IndexOf('internal LedgerPanelViewModel(', [StringComparison]::Ordinal))
Assert-True ($panelModel -cmatch '(?m)^\s*AllowsInputFromLowerScreens\s*=\s*false\s*;') 'The panel must block lower screens'' input (the toolbar takes the wheel otherwise).'
Write-Host 'PASS: PanelInput needs the toolbar context on, off while the panel is open, on again, a hotkey-path close, and no save.'
