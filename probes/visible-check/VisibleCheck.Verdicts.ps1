# Pure helpers for the R01 visible real-input check (Invoke-VisibleCheck.ps1 -Action R01). No game, window, file or
# process access: every function takes the probe's published state (visible-state.json, schema if-visible-state/1, as
# ConvertFrom-Json objects) or plain values, so tests/scripts/Test-VisibleCheckPolicy.ps1 runs them on synthetic input.
# Every step verdict comes from in-game state (ledger, receipts, port contents, the panel's own control state), never from
# a picture. PowerShell 5.1 and 7 compatible.

# Pins shared with the visible probe (LedgerVisibleGuardTests.TheDriverPinsMatchTheProbe keeps them equal).
$script:VCMinSeparationMeters = 2000
$script:VCTradeUnits = 30
$script:VCNearPortMeters = 10

$script:VCStateSchema = 'if-visible-state/1'
$script:VCQuarry = 'quarry'
$script:VCFoundry = 'foundry'
$script:VCCandidateToleranceMeters = 3
$script:VCScaleTolerance = 0.02
$script:VCHumanCursorPixels = 6
$script:VCDot = [string][char]0x00B7   # the panel's list separator

# The only panel controls the driver may click or type into. Never Advance, Initialize, Enable*, Acknowledge*, the
# bug-report button or the hotkey box: the check uses the shipped product flows only.
$script:VCClickAllowlist = @(
    'IfPanelExchangeTrading', 'IfPanelAllowUntested',
    'IfPanelExchangeBind', 'IfPanelExchangeRebind', 'IfPanelExchangeChooseAnother', 'IfPanelExchangeRefreshBind',
    'IfPanelExchangeBindStation', 'IfPanelExchangeBindCandidate',
    'IfPanelExchangeStation', 'IfPanelExchangeSide', 'IfPanelExchangeQuantity',
    'IfPanelExchangePreview', 'IfPanelExchangeConfirm',
    'IfLedgerClose')

function Test-VCClickName([string]$Name) {
    if ([string]::IsNullOrEmpty($Name)) { return $false }
    if ($Name -match 'Advance|Initialize|Enable|Acknowledge|SaveReport|Hotkey') { return $false }
    return $script:VCClickAllowlist -ccontains $Name
}

function Get-VCPreflightProblems {
    param([int[]]$ForeignSE2 = @(), [bool]$PauseFileExists, [string]$PauseFile, [bool]$CodRunning, [double]$FreeRamGB,
        [double]$MinFreeRamGB = 6, [bool]$StopExists, [string]$StopFile)
    $problems = @()
    if (@($ForeignSE2).Count -gt 0) { $problems += ('SpaceEngineers2 is already running (pid ' + (@($ForeignSE2) -join ',') + '); never drive a game this run did not start') }
    if ($PauseFileExists) { $problems += ('pause file present: ' + $PauseFile) }
    if ($CodRunning) { $problems += 'a cod process is running' }
    if ($FreeRamGB -lt $MinFreeRamGB) { $problems += ('free RAM {0:N1} GB is under {1} GB' -f $FreeRamGB, $MinFreeRamGB) }
    if ($StopExists) { $problems += ('STOP file present: ' + $StopFile) }
    return $problems   # callers wrap in @()
}

# True when input arrived that the driver did not send. $ArmedLastInput is the GetLastInputInfo tick recorded right
# after the driver's own last input (or at start and at an owner resume); any later tick beyond $ToleranceMs is someone
# else's. $ArmedCursor is where the driver last put the cursor; $Cursor $null skips the cursor test (the game recentres a
# captured cursor while the panel is closed). The tick is a 32-bit millisecond counter that wraps.
$script:VCDriverInputToleranceMs = 16
function Test-VCHumanInput {
    param([long]$ArmedLastInput, [long]$LastInput, [int[]]$ArmedCursor, [int[]]$Cursor, [int]$ToleranceMs = 0)
    $null -ne (Get-VCHumanInputCause -ArmedLastInput $ArmedLastInput -LastInput $LastInput -ArmedCursor $ArmedCursor -Cursor $Cursor -ToleranceMs $ToleranceMs)
}

# Which test saw the foreign input, for the pause diagnostics: Cause 'tick' (a newer GetLastInputInfo stamp; TickDeltaMs is
# how long after the driver's own last stamp) or 'cursor' (CursorMoved pixels, Manhattan); $null when there is none.
function Get-VCHumanInputCause {
    param([long]$ArmedLastInput, [long]$LastInput, [int[]]$ArmedCursor, [int[]]$Cursor, [int]$ToleranceMs = 0)
    $delta = $LastInput - $ArmedLastInput
    if ($delta -lt 0) { $delta += 4294967296 }
    if ($delta -gt $ToleranceMs) { return [pscustomobject]@{ Cause = 'tick'; TickDeltaMs = $delta; CursorMoved = $null } }
    if ($null -eq $Cursor -or @($Cursor).Count -lt 2 -or $null -eq $ArmedCursor -or @($ArmedCursor).Count -lt 2) { return $null }
    $moved = [Math]::Abs($Cursor[0] - $ArmedCursor[0]) + [Math]::Abs($Cursor[1] - $ArmedCursor[1])
    if ($moved -gt $script:VCHumanCursorPixels) { return [pscustomobject]@{ Cause = 'cursor'; TickDeltaMs = $delta; CursorMoved = $moved } }
    $null
}

# Preflight: input that keeps arriving with nobody at the keys (an input relay or a jiggler) would pause every step. The
# driver samples the age of the newest input (now minus the GetLastInputInfo tick) for $VCBusyInputWindowMs; when it never
# reached $VCBusyInputMs the run is refused. Known relay and jiggler tools are named by process name only (no paths).
$script:VCBusyInputMs = 3000
$script:VCBusyInputWindowMs = 5000
$script:VCInputToolNames = @('deskflow', 'deskflow-core', 'deskflow-server', 'deskflow-client', 'synergy', 'synergy-core', 'synergys', 'synergyc',
    'barrier', 'barriers', 'barrierc', 'input-leap', 'input-leaps', 'input-leapc', 'MouseJiggler', 'mousejiggle', 'MoveMouse', 'caffeine')
function Get-VCInputTools([string[]]$ProcessNames) {
    $known = @($script:VCInputToolNames | ForEach-Object { $_.ToLowerInvariant() })
    @(@($ProcessNames) | Where-Object { $_ -and ($known -contains $_.ToLowerInvariant() -or $_ -match '(?i)jiggl') } |
        ForEach-Object { $_.ToLowerInvariant() } | Sort-Object -Unique)
}
function Get-VCInputBusyProblem([long[]]$AgesMs, [string[]]$Tools = @()) {
    $ages = @($AgesMs)
    if ($ages.Count -lt 2) { return $null }
    if (@($ages | Where-Object { $_ -ge $script:VCBusyInputMs }).Count) { return $null }
    $max = ($ages | Measure-Object -Maximum).Maximum
    $text = ('keyboard or mouse input keeps arriving (the newest input stayed under {0} s old for {1} s, at most {2} ms): keep hands off ' +
        'the keyboard and mouse and stop any input relay or jiggler, then retry') -f ($script:VCBusyInputMs / 1000), ($script:VCBusyInputWindowMs / 1000), $max
    if (@($Tools).Count) { $text += '; running: ' + (@($Tools) -join ', ') }
    $text
}

# The driver never takes the foreground: at the start and after every resume it waits for the game in front and this
# long without any input before it takes its input baseline.
$script:VCReadyQuietMs = 5000

# The root window under the click point must be the owned game window (nothing on top of it).
function Test-VCOwnedRoot([long]$RootAtPoint, [long]$Owned) { $Owned -ne 0 -and $RootAtPoint -eq $Owned }

function Get-VCProp($Object, [string]$Name) {
    if ($null -eq $Object) { return $null }
    $p = $Object.PSObject.Properties[$Name]
    if ($null -eq $p) { return $null }
    return $p.Value
}

function Test-VCStateUsable($State) {
    return $null -ne $State -and (Get-VCProp $State 'schema') -ceq $script:VCStateSchema -and $null -eq (Get-VCProp $State 'error') -and
        $null -ne (Get-VCProp $State 'server')
}

function Get-VCControl($State, [string]$Name) {
    $ui = Get-VCProp $State 'ui'
    foreach ($c in @(Get-VCProp $ui 'controls')) { if ($null -ne $c -and (Get-VCProp $c 'name') -ceq $Name) { return $c } }
    return $null
}

function Get-VCStation($State, [string]$Id) {
    foreach ($s in @(Get-VCProp (Get-VCProp $State 'server') 'stations')) { if ($null -ne $s -and (Get-VCProp $s 'id') -ceq $Id) { return $s } }
    return $null
}

function Get-VCBindingKey($State, [string]$Station) {
    foreach ($b in @(Get-VCProp (Get-VCProp $State 'server') 'bindings')) { if ($null -ne $b -and (Get-VCProp $b 'station') -ceq $Station) { return [string](Get-VCProp $b 'key') } }
    return $null
}

function Get-VCPort($State, [string]$Station) { Get-VCProp (Get-VCProp $State 'server') ($Station + 'Port') }

function Get-VCLastReceipt($State) {
    $receipts = @(Get-VCProp (Get-VCProp $State 'server') 'receipts')
    if ($receipts.Count -eq 0 -or $null -eq $receipts[-1]) { return $null }
    return $receipts[-1]
}

function Get-VCTab($State, [string]$Header) {
    foreach ($t in @(Get-VCProp (Get-VCProp $State 'ui') 'tabs')) { if ($null -ne $t -and (Get-VCProp $t 'header') -ceq $Header) { return $t } }
    return $null
}

# Client DIP box [x, y, w, h] -> client pixel centre. The UI reports DIPs of its top level (the game window's client
# area); the window reports pixels. Refuses when the two axes disagree (the top level is not the client area).
function Get-VCClientPoint {
    param([double[]]$Box, [double[]]$ClientDip, [int]$ClientPxW, [int]$ClientPxH)
    if ($null -eq $Box -or $Box.Count -ne 4 -or $null -eq $ClientDip -or $ClientDip.Count -ne 2 -or $ClientDip[0] -le 0 -or $ClientDip[1] -le 0) {
        return [pscustomobject]@{ Ok = $false; Why = 'no box'; X = -1; Y = -1 }
    }
    $sx = $ClientPxW / $ClientDip[0]; $sy = $ClientPxH / $ClientDip[1]
    if ([Math]::Abs($sx - $sy) / [Math]::Max($sx, $sy) -gt $script:VCScaleTolerance) {
        return [pscustomobject]@{ Ok = $false; Why = ('scale mismatch {0:N3} x {1:N3}' -f $sx, $sy); X = -1; Y = -1 }
    }
    $x = [int][Math]::Round(($Box[0] + $Box[2] / 2) * $sx); $y = [int][Math]::Round(($Box[1] + $Box[3] / 2) * $sy)
    if ($Box[2] -le 0 -or $Box[3] -le 0 -or $x -lt 0 -or $y -lt 0 -or $x -ge $ClientPxW -or $y -ge $ClientPxH) {
        return [pscustomobject]@{ Ok = $false; Why = 'outside the client area'; X = $x; Y = $y }
    }
    return [pscustomobject]@{ Ok = $true; Why = ''; X = $x; Y = $y }
}

# Wheel direction to bring a control into the tab's viewport: -1 (scroll down, wheel towards the user), +1 (up), 0 (in view).
function Get-VCScrollDirection($Control, $Scroll) {
    if ($null -eq $Control -or (Get-VCProp $Control 'inViewport') -eq $true) { return 0 }
    $box = @(Get-VCProp $Control 'box'); $view = @(Get-VCProp $Scroll 'box')
    if ($box.Count -ne 4 -or $view.Count -ne 4) { return -1 }
    if ($box[1] + $box[3] -gt $view[1] + $view[3]) { return -1 }
    if ($box[1] -lt $view[1]) { return 1 }
    return 0
}

function Test-VCClickable($Control) {
    return $null -ne $Control -and (Get-VCProp $Control 'visible') -eq $true -and (Get-VCProp $Control 'enabled') -eq $true -and
        (Get-VCProp $Control 'hitTest') -ne $false -and @(Get-VCProp $Control 'box').Count -eq 4
}

function Find-VCItemIndex([object[]]$Items, [string]$Prefix) {
    $hits = @()
    for ($i = 0; $i -lt @($Items).Count; $i++) { if ([string]$Items[$i] -clike ($Prefix + '*')) { $hits += $i } }
    if ($hits.Count -eq 1) { return $hits[0] }
    if ($hits.Count -gt 1) { return -2 }
    return -1
}

# The bind candidate row for a port (also the first line of the bind card): "<name> <dot> <N> m <dot> <contents> <dot>
# <status>", <status> being eligible, checking connections or trading paused and <dot> U+00B7 (built from its code point so the file
# stays ASCII for PowerShell 5.1). Matched by its distance (the probe's measured character-to-port distance), so another
# container nearby is never bound by mistake. -1 none, -2 ambiguous, -3 the matching row has no status (not bindable).
function Find-VCCandidateIndex([object[]]$Items, [double]$TargetMeters) {
    $hits = @()
    for ($i = 0; $i -lt @($Items).Count; $i++) {
        $m = [regex]::Match([string]$Items[$i], (' {0} ([0-9,]+) m {0} ' -f $script:VCDot))
        if (-not $m.Success) { continue }
        $meters = [double]::Parse($m.Groups[1].Value.Replace(',', ''), [Globalization.CultureInfo]::InvariantCulture)
        if ([Math]::Abs($meters - $TargetMeters) -le $script:VCCandidateToleranceMeters) { $hits += $i }
    }
    if ($hits.Count -gt 1) { return -2 }
    if ($hits.Count -eq 0) { return -1 }
    if ([string]$Items[$hits[0]] -cnotmatch (" {0} (eligible|checking connections|trading paused)$" -f $script:VCDot)) { return -3 }
    return $hits[0]
}

function New-VCVerdict([bool]$Pass, [string]$Detail) { [pscustomobject]@{ Pass = $Pass; Detail = $Detail } }

function Test-VCLoadVerdict($State) {
    $s = Get-VCProp $State 'server'
    $why = @()
    if (-not (Test-VCStateUsable $State)) { return New-VCVerdict $false 'no usable visible state' }
    if ((Get-VCProp $s 'characterFound') -ne $true) { $why += 'no character' }
    if ([string](Get-VCProp $s 'ledgerMode') -cne 'Active') { $why += ('ledger ' + (Get-VCProp $s 'ledgerMode')) }
    if ((Get-VCProp $s 'exchange') -ne $false) { $why += 'Exchange already set up (not the seed)' }
    if ((Get-VCProp $s 'tradingOptIn') -ne $false) { $why += 'trading already on' }
    foreach ($station in $script:VCQuarry, $script:VCFoundry) {
        $port = Get-VCPort $State $station
        if ((Get-VCProp $port 'found') -ne $true -or -not (Get-VCProp $port 'key')) { $why += ($station + ' port missing') }
    }
    $sep = Get-VCProp $s 'portSeparationMeters'
    if ($null -eq $sep -or [double]$sep -lt $script:VCMinSeparationMeters) { $why += ('ports {0} m apart' -f $sep) }
    $near = Get-VCProp (Get-VCPort $State $script:VCQuarry) 'fromCharacterMeters'
    if ($null -eq $near -or [double]$near -gt $script:VCNearPortMeters) { $why += ('character {0} m from the quarry port' -f $near) }
    if ((Get-VCProp $s 'scanTruncated') -ne $false) { $why += 'port scan truncated' }
    if ($why.Count) { return New-VCVerdict $false ($why -join '; ') }
    return New-VCVerdict $true ('Active, ports {0} m apart, character {1} m from the quarry port' -f $sep, $near)
}

function Test-VCPanelVerdict($State, [bool]$Open) {
    $panel = [string](Get-VCProp (Get-VCProp $State 'ui') 'panel')
    if ($Open) { return New-VCVerdict ($panel -ceq 'Open' -and (Get-VCProp (Get-VCProp $State 'ui') 'topLevel') -eq $true) ('panel ' + $panel) }
    # Closed means the screen says so: state Closed and disposed (what the UI probe accepts), not merely "not Open".
    $disposed = Get-VCProp (Get-VCProp $State 'ui') 'disposed'
    return New-VCVerdict ($panel -ceq 'Closed' -and $disposed -eq $true) ('panel ' + $panel + ', disposed ' + $disposed)
}

function Test-VCTradingVerdict($State, [bool]$Expected, $SettingsTrading) {
    $box = Get-VCControl $State 'IfPanelExchangeTrading'
    $checked = Get-VCProp $box 'checked'
    $optIn = Get-VCProp (Get-VCProp $State 'server') 'tradingOptIn'
    $pass = $checked -eq $Expected -and $optIn -eq $Expected -and $SettingsTrading -eq $Expected
    return New-VCVerdict $pass ('checkbox {0}, session setting {1}, settings.json {2}' -f $checked, $optIn, $SettingsTrading)
}

function Test-VCSetUpVerdict($State) {
    $s = Get-VCProp $State 'server'
    $pass = (Get-VCProp $s 'exchange') -eq $true -and @(Get-VCProp $s 'bindings' | Where-Object { $null -ne $_ }).Count -eq 0 -and (Get-VCProp $s 'paused') -eq $false
    return New-VCVerdict $pass ('exchange {0}, bindings {1}, paused {2}' -f (Get-VCProp $s 'exchange'), @(Get-VCProp $s 'bindings' | Where-Object { $null -ne $_ }).Count, (Get-VCProp $s 'paused'))
}

function Test-VCBindVerdict($State, [string]$Station) {
    $port = Get-VCPort $State $Station
    $key = [string](Get-VCProp $port 'key')
    $bound = Get-VCBindingKey $State $Station
    $pass = $key -and $bound -ceq $key -and (Get-VCProp $port 'boundHere') -eq $true
    return New-VCVerdict $pass ('{0} binding {1}, port key {2}' -f $Station, $bound, $key)
}

function Test-VCBothBoundVerdict($State) {
    $q = Test-VCBindVerdict $State $script:VCQuarry; $f = Test-VCBindVerdict $State $script:VCFoundry
    $sep = Get-VCProp (Get-VCProp $State 'server') 'portSeparationMeters'
    $pass = $q.Pass -and $f.Pass -and $null -ne $sep -and [double]$sep -ge $script:VCMinSeparationMeters -and
        (Get-VCBindingKey $State $script:VCQuarry) -cne (Get-VCBindingKey $State $script:VCFoundry)
    return New-VCVerdict $pass ('{0}; {1}; bound ports {2} m apart' -f $q.Detail, $f.Detail, $sep)
}

function Test-VCSame([object]$A, [double]$B) { $null -ne $A -and [Math]::Abs([double]$A - $B) -lt 0.005 }

# One panel trade: a new Applied receipt for exactly this station, side and units; credits moved by its total; the port
# holds exactly the units more (Buy) or fewer (Sell); the station's stock moved the other way (exactly when no economy
# tick ran in between, else at most to the expected value: consumption only lowers stock).
function Test-VCTradeVerdict($Before, $After, [string]$Station, [string]$Side, [long]$Units) {
    $sb = Get-VCProp $Before 'server'; $sa = Get-VCProp $After 'server'
    $why = @()
    $countBefore = [int](Get-VCProp $sb 'receiptCount'); $countAfter = [int](Get-VCProp $sa 'receiptCount')
    $r = Get-VCLastReceipt $After
    if ($countAfter -ne $countBefore + 1 -or $null -eq $r) { return New-VCVerdict $false ('receipts {0} -> {1}' -f $countBefore, $countAfter) }
    if ((Get-VCProp $r 'station') -cne $Station -or (Get-VCProp $r 'side') -cne $Side -or [long](Get-VCProp $r 'units') -ne $Units) {
        $why += ('receipt {0} {1} {2}' -f (Get-VCProp $r 'station'), (Get-VCProp $r 'side'), (Get-VCProp $r 'units'))
    }
    if ((Get-VCProp $r 'outcome') -cne 'Applied') { $why += ('outcome ' + (Get-VCProp $r 'outcome')) }
    $total = [double](Get-VCProp $r 'total')
    if ($total -le 0) { $why += 'total not positive' }
    $sign = if ($Side -ceq 'Buy') { -1 } else { 1 }
    $creditsBefore = [double](Get-VCProp $sb 'credits')
    if (-not (Test-VCSame (Get-VCProp $sa 'credits') ($creditsBefore + $sign * $total))) {
        $why += ('credits {0} -> {1}, total {2}' -f $creditsBefore, (Get-VCProp $sa 'credits'), $total)
    }
    $oreBefore = Get-VCProp (Get-VCPort $Before $Station) 'ore'; $oreAfter = Get-VCProp (Get-VCPort $After $Station) 'ore'
    if ($null -eq $oreBefore -or $null -eq $oreAfter -or -not (Test-VCSame $oreAfter ([double]$oreBefore - $sign * $Units))) {
        $why += ('port ore {0} -> {1}' -f $oreBefore, $oreAfter)
    }
    $stockBefore = Get-VCProp (Get-VCStation $Before $Station) 'stock'; $stockAfter = Get-VCProp (Get-VCStation $After $Station) 'stock'
    $expected = [double]$stockBefore + $sign * $Units
    $sameTick = [long](Get-VCProp $sb 'tick') -eq [long](Get-VCProp $sa 'tick')
    $stockOk = $null -ne $stockAfter -and $(if ($sameTick) { Test-VCSame $stockAfter $expected } else { [double]$stockAfter -le $expected })
    if (-not $stockOk) { $why += ('station stock {0} -> {1} (tick {2} -> {3})' -f $stockBefore, $stockAfter, (Get-VCProp $sb 'tick'), (Get-VCProp $sa 'tick')) }
    if ($why.Count) { return New-VCVerdict $false ($why -join '; ') }
    return New-VCVerdict $true ('{0} {1} {2}: total {3}, credits {4} -> {5}, port ore {6} -> {7}, stock {8} -> {9}' -f $Side, $Units, $Station, $total,
        $creditsBefore, (Get-VCProp $sa 'credits'), $oreBefore, $oreAfter, $stockBefore, $stockAfter)
}

function Test-VCHaulVerdict($Before, $After, [long]$Units, [long]$Seq) {
    $req = Get-VCProp (Get-VCProp $After 'server') 'lastRequest'
    if ([long](Get-VCProp (Get-VCProp $After 'server') 'lastRequestSeq') -ne $Seq -or $null -eq $req) { return New-VCVerdict $false 'request not handled' }
    if ($null -ne (Get-VCProp $req 'error')) { return New-VCVerdict $false ('haul error ' + (Get-VCProp $req 'error')) }
    $qb = Get-VCProp (Get-VCPort $Before $script:VCQuarry) 'ore'; $qa = Get-VCProp (Get-VCPort $After $script:VCQuarry) 'ore'
    $fb = Get-VCProp (Get-VCPort $Before $script:VCFoundry) 'ore'; $fa = Get-VCProp (Get-VCPort $After $script:VCFoundry) 'ore'
    $pass = $null -ne $qb -and $null -ne $fb -and (Test-VCSame $qa ([double]$qb - $Units)) -and (Test-VCSame $fa ([double]$fb + $Units))
    return New-VCVerdict $pass ('quarry port ore {0} -> {1}, foundry port ore {2} -> {3}' -f $qb, $qa, $fb, $fa)
}

function Test-VCNearPortVerdict($State, [string]$Station, [long]$Seq) {
    $req = Get-VCProp (Get-VCProp $State 'server') 'lastRequest'
    $meters = Get-VCProp (Get-VCPort $State $Station) 'fromCharacterMeters'
    $pass = [long](Get-VCProp (Get-VCProp $State 'server') 'lastRequestSeq') -eq $Seq -and $null -ne $req -and $null -eq (Get-VCProp $req 'error') -and
        $null -ne $meters -and [double]$meters -le $script:VCNearPortMeters
    return New-VCVerdict $pass ('character {0} m from the {1} port' -f $meters, $Station)
}

function Test-VCBidDroppedVerdict($Before, $After, [string]$Station) {
    $b = Get-VCProp (Get-VCStation $Before $Station) 'bid'; $a = Get-VCProp (Get-VCStation $After $Station) 'bid'
    return New-VCVerdict ($null -ne $a -and $null -ne $b -and [double]$a -lt [double]$b) ('{0} bid {1} -> {2}' -f $Station, $b, $a)
}

# After the sale's delivery, an economy tick (consumption) raises the foundry's bid again.
function Test-VCBidRecoveryVerdict($AfterSell, $Now, [string]$Station) {
    $tickSell = [long](Get-VCProp (Get-VCProp $AfterSell 'server') 'tick'); $tickNow = [long](Get-VCProp (Get-VCProp $Now 'server') 'tick')
    $b = Get-VCProp (Get-VCStation $AfterSell $Station) 'bid'; $a = Get-VCProp (Get-VCStation $Now $Station) 'bid'
    $pass = $tickNow -gt $tickSell -and $null -ne $a -and $null -ne $b -and [double]$a -gt [double]$b
    return New-VCVerdict $pass ('tick {0} -> {1}, {2} bid {3} -> {4}' -f $tickSell, $tickNow, $Station, $b, $a)
}

function Test-VCWheelVerdict($Before, $After, [int]$Direction) {
    $b = Get-VCProp (Get-VCProp (Get-VCProp $Before 'ui') 'scroll') 'offsetY'; $a = Get-VCProp (Get-VCProp (Get-VCProp $After 'ui') 'scroll') 'offsetY'
    if ($null -eq $a -or $null -eq $b) { return New-VCVerdict $false 'no scroll viewer' }
    $pass = if ($Direction -lt 0) { [double]$a -gt [double]$b } else { [double]$a -lt [double]$b }
    return New-VCVerdict $pass ('offset {0} -> {1}' -f $b, $a)
}

# ---- B1 owner playtest (Invoke-VisibleCheck.ps1 -Action OwnerPlay, OWNER-PLAYTEST.md) ----
# The released player packages OwnerPlay may launch: an exact allowlist, each pinned to the SHA-256 published with its
# GitHub release. Nothing but a tag from this table is accepted (never a hash or URL from the command line). OwnerPlay
# launches only the chosen package's two DLLs, never a Dev build, and sends no input at all.
$script:VCOwnerPlayReleases = [ordered]@{
    'v0.2.1' = @{ Version = '0.2.1'; ZipName = 'IndustrialFrontier-0.2.1-se2-4.0.0.3169.zip'; Sha256 = '213a99dd39c13b930b744728d68fbbeecaecebe5b4e19c2fa1e4ee214ec61b79' }
    'v0.2.2' = @{ Version = '0.2.2'; ZipName = 'IndustrialFrontier-0.2.2-se2-4.0.0.3169.zip'; Sha256 = 'df60f8a179fbcc994160af40d88b71d1bd389473ff338e49934cc66d98a929d4' }
    'v0.2.3' = @{ Version = '0.2.3'; ZipName = 'IndustrialFrontier-0.2.3-se2-4.1.1.84.zip'; Sha256 = '33f8dc59e1f7bcfb7b482c54da0047f53cd21cd99211f395e6bc263706cf618d' }
}
$script:VCOwnerPlayDefaultRelease = 'v0.2.3'

# Select the pinned release by tag: sets the four VCOwnerPlay* pins below. Throws for any tag not in the allowlist.
function Set-VCOwnerPlayRelease {
    param([Parameter(Mandatory)][string]$Tag)
    if (-not $script:VCOwnerPlayReleases.Contains($Tag)) { throw ('release ' + $Tag + ' is not a known pinned release (' + (@($script:VCOwnerPlayReleases.Keys) -join ', ') + ')') }
    $r = $script:VCOwnerPlayReleases[$Tag]
    $script:VCOwnerPlayVersion = $r.Version
    $script:VCOwnerPlayZipName = $r.ZipName
    $script:VCOwnerPlayZipUrl = 'https://github.com/clanker-boi/industrial-frontier/releases/download/' + $Tag + '/' + $r.ZipName
    $script:VCOwnerPlayZipSha256 = $r.Sha256
}
Set-VCOwnerPlayRelease $script:VCOwnerPlayDefaultRelease
$script:VCOwnerPlayFiles = @('IndustrialFrontier.Core.dll', 'IndustrialFrontier.SE2.Plugin.dll')
$script:VCOwnerPlayDefaultMinutes = 75

# Problems with an extracted package: the zip's SHA-256 is not the pinned one, a file disagrees with SHA256SUMS.txt (or
# is missing from it), or build-info.json is not the pinned release's player build with the two DLLs' hashes. Empty when clean.
function Get-VCOwnerPackageProblems {
    param([string]$ZipSha256, [hashtable]$FileSha256, [string]$Sums, $BuildInfo)
    $problems = @()
    if ($ZipSha256 -cne $script:VCOwnerPlayZipSha256) { $problems += ('package SHA-256 ' + $ZipSha256 + ' is not the published v' + $script:VCOwnerPlayVersion + ' ' + $script:VCOwnerPlayZipSha256) }
    $listed = @{}
    foreach ($line in @(([string]$Sums -split "`r?`n") | Where-Object { $_.Trim() })) {
        if ($line -cnotmatch '^([0-9a-f]{64})  (\S+)$') { $problems += ('SHA256SUMS.txt line unreadable: ' + $line); continue }
        $name = $Matches[2]; $hash = $Matches[1]
        $listed[$name] = $hash
        if (-not $FileSha256.ContainsKey($name)) { $problems += ($name + ' is listed in SHA256SUMS.txt but not in the package') }
        elseif ([string]$FileSha256[$name] -cne $hash) { $problems += ($name + ' does not match SHA256SUMS.txt') }
    }
    foreach ($name in @($FileSha256.Keys)) {
        if ($name -cne 'SHA256SUMS.txt' -and -not $listed.ContainsKey($name)) { $problems += ($name + ' is not in SHA256SUMS.txt') }
    }
    if ($null -eq $BuildInfo) { return @($problems + 'build-info.json unreadable') }
    if ([string](Get-VCProp $BuildInfo 'flavor') -cne 'player') { $problems += 'build-info.json is not a player build' }
    if ([string](Get-VCProp $BuildInfo 'modVersion') -cne $script:VCOwnerPlayVersion) { $problems += ('build-info.json is not v' + $script:VCOwnerPlayVersion) }
    foreach ($name in $script:VCOwnerPlayFiles) {
        $entry = @(@(Get-VCProp $BuildInfo 'files') | Where-Object { [string](Get-VCProp $_ 'name') -ceq $name }) | Select-Object -First 1
        if ($null -eq $entry) { $problems += ($name + ' is not in build-info.json') }
        elseif (-not $FileSha256.ContainsKey($name) -or [string](Get-VCProp $entry 'sha256') -cne [string]$FileSha256[$name]) { $problems += ($name + ' does not match build-info.json') }
    }
    return @($problems)
}

# Why the owner playtest ends now, or $null to keep watching: the owner quit (no owned process for three looks in a row:
# the launcher hands over to the engine between looks), STOP, the pause file, a cod process, or the deadline.
function Get-VCOwnerPlayStop {
    param([int]$EmptyLooks, [bool]$StopExists, [bool]$PauseExists, [bool]$CodRunning, [long]$NowTicks, [long]$DeadlineTicks)
    if ($EmptyLooks -ge 3) { return 'owner quit' }
    if ($StopExists) { return 'STOP file' }
    if ($PauseExists) { return 'pause file' }
    if ($CodRunning) { return 'cod process' }
    if ($NowTicks -gt $DeadlineTicks) { return 'deadline' }
    return $null
}
