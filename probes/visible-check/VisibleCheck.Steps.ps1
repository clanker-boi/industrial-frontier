# Pure step engine for the visible check's step files (schema if-steps/1; probes/scenarios/steps/*.steps.json, described
# by probes/scenarios/steps/steps.schema.json). Invoke-VisibleCheck.ps1 -Action Hidden, Driven and R01 run a step file
# with these helpers: validation of the whole file before any launch, field-path resolution over the probe's published
# state (visible-state.json, if-visible-state/1), condition evaluation, the Hidden-mode plan and the pause decision.
# No game, window, file or process access, like VisibleCheck.Verdicts.ps1 (dot-source that first: named verdicts call its
# Test-VC*Verdict functions). tests/scripts/Test-ScenarioSteps.ps1 runs everything here on synthetic states.
# PowerShell 5.1 and 7 compatible, ASCII only.

$script:VCStepSchema = 'if-steps/1'
# The chords a step may send. Enter, Up and Down are combo-only: after a committing click the keyboard focus stays on
# that button, so a step's Enter would press it again (a second commit past the allowlist and the commit flag). Only
# Select-R01Combo sends them, while its popup reads open. Together the two lists are exactly the launcher's $KeyMap
# (Test-VisibleCheckPolicy keeps them equal).
$script:VCStepChords = @('Ctrl+Shift+I', 'Ctrl+A')
$script:VCComboOnlyChords = @('Enter', 'Up', 'Down')
$script:VCStepTabs = @('Ledger', 'Exchange', 'Diagnostics', 'Settings')
$script:VCStepCombos = @('IfPanelExchangeBindStation', 'IfPanelExchangeBindCandidate', 'IfPanelExchangeStation', 'IfPanelExchangeSide')
$script:VCStepRequestOps = @('teleport-quarry', 'teleport-foundry', 'haul', 'teleport', 'move-items', 'dump-port-facts',
    'panel-open', 'panel-tab', 'panel-set', 'panel-click', 'panel-double-click')
# The order-form controls the panel-* requests may name (the Dev driver refuses anything else; hidden Snapshot run only).
$script:VCStepPanelTargets = @{
    'panel-tab' = @('Exchange')
    'panel-set' = @('IfPanelExchangeStation', 'IfPanelExchangeSide', 'IfPanelExchangeQuantity')
    'panel-click' = @('IfPanelExchangeMax', 'IfPanelExchangeQty1', 'IfPanelExchangeQty10', 'IfPanelExchangeQty100',
        'IfPanelExchangeQty1000', 'IfPanelExchangeConfirm')
    'panel-double-click' = @('IfPanelExchangeConfirm')
}
# Request ops that change the world: each commits once its request file is out (Send-R01Request), so a pause after it
# resumes by waiting on lastRequestSeq and never sends it again. Decided here, never by the step file.
$script:VCStepCommittingRequestOps = @('teleport-quarry', 'teleport-foundry', 'haul', 'teleport', 'move-items', 'panel-click', 'panel-double-click')
$script:VCStepEntityPattern = '^IF-(VR|SC)-[A-Za-z0-9_-]{1,64}$'
$script:VCStepIdPattern = '^[a-z0-9][a-z0-9-]{0,47}$'
$script:VCStepNamePattern = '^[A-Za-z][A-Za-z0-9_-]{0,47}$'
$script:VCStepVarPattern = '^\$([A-Za-z_][A-Za-z0-9_]*)$'
$script:VCStepMaxSteps = 64
$script:VCStepDefaultTolerance = 0.001

# Actions that send keyboard or mouse input: a step with any of them is skipped in Hidden mode.
$script:VCStepInputActions = @('chord', 'click', 'tab', 'select', 'quantity', 'digits', 'wheel', 'bind', 'trade')
$script:VCStepActionFields = @{
    load = @('seconds'); chord = @('keys'); click = @('control', 'commit'); tab = @('header', 'until')
    select = @('control', 'item', 'index', 'nearest'); quantity = @('units'); digits = @('text'); wheel = @('notches', 'move')
    request = @('op', 'units', 'target', 'from', 'to'); wait = @('seconds', 'until', 'check', 'label'); snapshot = @('as')
    bind = @('station', 'prefix', 'both'); trade = @('station', 'prefix', 'side', 'units'); group = @('actions')
}
$script:VCStepCommonActionFields = @('type', 'unless', 'required', 'failDetail')
$script:VCStepStepFields = @('id', 'title', 'action', 'actions', 'pass', 'timeoutSeconds', 'when', 'skipIf', 'snapshotAs', 'stopOnFail', 'stopUnless')
$script:VCStepTopFields = @('schema', 'name', 'description', 'vars', 'steps')
$script:VCStepOps = @('eq', 'ne', 'gt', 'ge', 'lt', 'le', 'in', 'range', 'delta', 'exists', 'absent')
$script:VCStepDeltaCmps = @('eq', 'ge', 'le', 'gt', 'lt')
$script:VCStepComparisonFields = @('path', 'op', 'value', 'tolerance', 'cmp', 'from', 'what')
# A click on one of these commits (Resume-R01Commit kinds): the step file must say which kind, so a pause after the button
# went down waits on the result and never clicks again. Confirm is clicked only by the trade action (its receipt commit
# needs the state right before Confirm).
$script:VCStepCommitKinds = @{ IfPanelExchangeTrading = @('trading'); IfPanelAllowUntested = @('untested'); IfPanelExchangeApplyBind = @('setup', 'bind') }
$script:VCStepMacroOnlyClicks = @('IfPanelExchangeConfirm')
# Named verdicts (VisibleCheck.Verdicts.ps1): their arguments; '?' marks an optional one.
$script:VCStepVerdicts = @{
    Usable = @(); Load = @(); Panel = @('open'); Trading = @('expected'); SetUp = @(); Bind = @('station'); BothBound = @()
    Trade = @('station', 'side', 'units', '?from'); Haul = @('units', '?from'); NearPort = @('station'); BidDropped = @('station', '?from')
    BidRecovery = @('station', 'from'); Wheel = @('direction', 'from'); Clickable = @('control')
}

# ---- small helpers ----
function Test-VCStepObject($Value) { ($Value -is [System.Collections.IDictionary]) -or ($Value -is [System.Management.Automation.PSCustomObject]) }

function Get-VCStepMemberNames($Object) {
    if ($Object -is [System.Collections.IDictionary]) { return @($Object.Keys | ForEach-Object { [string]$_ }) }
    if ($Object -is [System.Management.Automation.PSCustomObject]) { return @($Object.PSObject.Properties | ForEach-Object { $_.Name }) }
    return @()
}

function Test-VCStepHas($Object, [string]$Name) { (Test-VCStepObject $Object) -and ((Get-VCStepMemberNames $Object) -ccontains $Name) }

# The raw member value, wrapped so an array survives the pipeline: (Get-VCStepRaw $o 'x').Value.
function Get-VCStepRaw($Object, [string]$Name) {
    $v = $null
    if ($Object -is [System.Collections.IDictionary]) { if ($Object.Contains($Name)) { $v = $Object[$Name] } }
    elseif ($Object -is [System.Management.Automation.PSCustomObject]) { $p = $Object.PSObject.Properties[$Name]; if ($null -ne $p) { $v = $p.Value } }
    return [pscustomobject]@{ Value = $v }
}
function Get-VCStepField($Object, [string]$Name) { (Get-VCStepRaw $Object $Name).Value }
# A member that must be a list: its items (an absent member is an empty list).
function Get-VCStepList($Object, [string]$Name) {
    $v = (Get-VCStepRaw $Object $Name).Value
    if ($null -eq $v) { return @() }
    return @($v)
}

function Test-VCStepNumber($Value) {
    if ($null -eq $Value -or $Value -is [bool]) { return $false }
    $code = [int][Type]::GetTypeCode($Value.GetType())
    return $code -ge 5 -and $code -le 15
}
function Test-VCStepInteger($Value) { (Test-VCStepNumber $Value) -and [Math]::Floor([double]$Value) -eq [double]$Value }

function Format-VCStepValue($Value) {
    if ($null -eq $Value) { return 'null' }
    if ($Value -is [bool]) { if ($Value) { return 'true' } else { return 'false' } }
    if ($Value -is [System.Collections.IList]) { return '[' + ((@($Value) | ForEach-Object { Format-VCStepValue $_ }) -join ', ') + ']' }
    if (Test-VCStepNumber $Value) { return [Convert]::ToString($Value, [Globalization.CultureInfo]::InvariantCulture) }
    return [string]$Value
}

function New-VCStepOk($Value) { [pscustomobject]@{ Ok = $true; Value = $Value; Why = '' } }
function New-VCStepBad([string]$Why) { [pscustomobject]@{ Ok = $false; Value = $null; Why = $Why } }

# ---- field paths ----
# Dotted names ([A-Za-z0-9_-], so debug names such as IF-VR-QP need no quoting), [n] indexes (negative from the end),
# ['any name'] quoted members, and [key=value] / [key='value'] selectors that pick the first array item whose key equals
# the value (as text; booleans as true/false). Examples: server.stations[id=foundry].bid, server.entities.IF-VR-QP.ore,
# server.entities['IF-VR-QP'].fromCharacterMeters, server.receipts[-1].side, ui.controls[name=IfPanelAllowUntested].checked.
$script:VCStepPathPattern = '^[A-Za-z0-9_-]+(\.[A-Za-z0-9_-]+|\[-?[0-9]+\]|\[''[^'']+''\]|\[[A-Za-z0-9_]+=(''[^'']*''|[A-Za-z0-9_.-]+)\])*$'
$script:VCStepTokenPattern = '^(?<first>[A-Za-z0-9_-]+)|\.(?<m>[A-Za-z0-9_-]+)|\[(?<i>-?[0-9]+)\]|\[''(?<q>[^'']+)''\]|\[(?<k>[A-Za-z0-9_]+)=(?:''(?<sv>[^'']*)''|(?<bv>[A-Za-z0-9_.-]+))\]'

function ConvertFrom-VCFieldPath([string]$Path) {
    if ([string]::IsNullOrEmpty($Path) -or $Path -cnotmatch $script:VCStepPathPattern) { return [pscustomobject]@{ Ok = $false; Why = "bad path syntax '$Path'"; Tokens = @() } }
    $tokens = New-Object System.Collections.ArrayList
    foreach ($m in [regex]::Matches($Path, $script:VCStepTokenPattern)) {
        if ($m.Groups['first'].Success) { $null = $tokens.Add([pscustomobject]@{ Kind = 'member'; Name = $m.Groups['first'].Value }) }
        elseif ($m.Groups['m'].Success) { $null = $tokens.Add([pscustomobject]@{ Kind = 'member'; Name = $m.Groups['m'].Value }) }
        elseif ($m.Groups['i'].Success) { $null = $tokens.Add([pscustomobject]@{ Kind = 'index'; Index = [int]$m.Groups['i'].Value }) }
        elseif ($m.Groups['q'].Success) { $null = $tokens.Add([pscustomobject]@{ Kind = 'member'; Name = $m.Groups['q'].Value }) }
        else {
            $value = if ($m.Groups['sv'].Success) { $m.Groups['sv'].Value } else { $m.Groups['bv'].Value }
            $null = $tokens.Add([pscustomobject]@{ Kind = 'select'; Key = $m.Groups['k'].Value; Value = $value })
        }
    }
    return [pscustomobject]@{ Ok = $true; Why = ''; Tokens = $tokens.ToArray() }
}

function Test-VCFieldPath([string]$Path) { (ConvertFrom-VCFieldPath $Path).Ok }

# Found = the whole path exists (a member that is present with a null value counts as found); Value its value.
function Resolve-VCFieldPath($State, [string]$Path) {
    $parsed = ConvertFrom-VCFieldPath $Path
    $missing = [pscustomobject]@{ Found = $false; Value = $null; Why = '' }
    if (-not $parsed.Ok) { $missing.Why = $parsed.Why; return $missing }
    $cur = $State
    foreach ($t in $parsed.Tokens) {
        if ($null -eq $cur) { $missing.Why = 'null before the end of ' + $Path; return $missing }
        if ($t.Kind -ceq 'member') {
            if (-not (Test-VCStepHas $cur $t.Name)) { $missing.Why = 'no member ' + $t.Name; return $missing }
            if ($cur -is [System.Collections.IDictionary]) { $cur = $cur[$t.Name] } else { $cur = $cur.PSObject.Properties[$t.Name].Value }
        } elseif ($t.Kind -ceq 'index') {
            if ($cur -isnot [System.Collections.IList]) { $missing.Why = 'not a list at [' + $t.Index + ']'; return $missing }
            $i = $t.Index
            if ($i -lt 0) { $i += $cur.Count }
            if ($i -lt 0 -or $i -ge $cur.Count) { $missing.Why = 'index ' + $t.Index + ' outside the list'; return $missing }
            $cur = $cur[$i]
        } else {
            if ($cur -isnot [System.Collections.IList]) { $missing.Why = 'not a list at [' + $t.Key + '=' + $t.Value + ']'; return $missing }
            $hit = $null; $any = $false
            foreach ($item in $cur) {
                if (-not (Test-VCStepHas $item $t.Key)) { continue }
                if ((Format-VCStepValue (Get-VCStepField $item $t.Key)) -ceq $t.Value) { $hit = $item; $any = $true; break }
            }
            if (-not $any) { $missing.Why = 'no item with ' + $t.Key + '=' + $t.Value; return $missing }
            $cur = $hit
        }
    }
    return [pscustomobject]@{ Found = $true; Value = $cur; Why = '' }
}

# ---- values: literals, $vars and references ----
# A reference names a state and a path: 'before:<path>' (the state taken right before this step's actions), 'now:<path>'
# (the state being judged) or 'snap:<name>:<path>' (a named snapshot: snapshot action, snapshotAs, or afterSell, which a
# Sell trade records).
function ConvertFrom-VCStepRef([string]$Ref) {
    if ($Ref -cmatch '^(before|now):(.+)$') { $source = $Matches[1]; $snap = ''; $path = $Matches[2] }
    elseif ($Ref -cmatch '^snap:([A-Za-z][A-Za-z0-9_-]{0,47}):(.+)$') { $source = 'snap'; $snap = $Matches[1]; $path = $Matches[2] }
    else { return [pscustomobject]@{ Ok = $false; Why = "bad reference '$Ref' (before:<path>, now:<path> or snap:<name>:<path>)"; Source = ''; Snap = ''; Path = '' } }
    if (-not (Test-VCFieldPath $path)) { return [pscustomobject]@{ Ok = $false; Why = "bad path syntax in reference '$Ref'"; Source = $source; Snap = $snap; Path = $path } }
    return [pscustomobject]@{ Ok = $true; Why = ''; Source = $source; Snap = $snap; Path = $path }
}

# 'before', 'now' or 'snap:<name>' -> the state (Ok false when it does not exist).
function Get-VCStepSource([string]$From, $Context) {
    if ($From -ceq 'before') {
        if ($null -eq $Context['Before']) { return New-VCStepBad 'no before state' }
        return New-VCStepOk $Context['Before']
    }
    if ($From -ceq 'now') { return New-VCStepOk $Context['State'] }
    if ($From -cmatch '^snap:([A-Za-z][A-Za-z0-9_-]{0,47})$') {
        $snaps = $Context['Snaps']
        if ($null -eq $snaps -or -not $snaps.ContainsKey($Matches[1]) -or $null -eq $snaps[$Matches[1]]) { return New-VCStepBad ('snapshot ' + $Matches[1] + ' missing') }
        return New-VCStepOk $snaps[$Matches[1]]
    }
    return New-VCStepBad "bad state name '$From'"
}

function Resolve-VCStepRef([string]$Ref, $Context) {
    $p = ConvertFrom-VCStepRef $Ref
    if (-not $p.Ok) { return New-VCStepBad $p.Why }
    $from = if ($p.Source -ceq 'snap') { 'snap:' + $p.Snap } else { $p.Source }
    $src = Get-VCStepSource $from $Context
    if (-not $src.Ok) { return $src }
    $r = Resolve-VCFieldPath $src.Value $p.Path
    if (-not $r.Found) { return New-VCStepBad ($Ref + ' not found') }
    return New-VCStepOk $r.Value
}

function Get-VCStepVar([string]$Name, $Context) {
    $vars = $Context['Vars']
    if ($null -eq $vars -or -not $vars.ContainsKey($Name)) { return New-VCStepBad ('unknown variable $' + $Name) }
    return New-VCStepOk $vars[$Name]
}

# A literal, '$name' (a var), an object { ref | var, scale, offset, neg } (number: times scale, plus offset, then negated),
# or a list of those.
function Resolve-VCStepValue($Value, $Context) {
    if ($Value -is [string]) {
        if ($Value -match $script:VCStepVarPattern) { return Get-VCStepVar $Matches[1] $Context }
        return New-VCStepOk $Value
    }
    if (Test-VCStepObject $Value) {
        if (Test-VCStepHas $Value 'ref') { $r = Resolve-VCStepRef ([string](Get-VCStepField $Value 'ref')) $Context }
        elseif (Test-VCStepHas $Value 'var') { $r = Get-VCStepVar ([string](Get-VCStepField $Value 'var')) $Context }
        else { return New-VCStepBad 'an object value needs ref or var' }
        if (-not $r.Ok) { return $r }
        $v = $r.Value
        if ((Test-VCStepHas $Value 'scale') -or (Test-VCStepHas $Value 'offset') -or (Test-VCStepHas $Value 'neg')) {
            if (-not (Test-VCStepNumber $v)) { return New-VCStepBad ('not a number: ' + (Format-VCStepValue $v)) }
            $d = [double]$v
            if (Test-VCStepHas $Value 'scale') { $d = $d * [double](Get-VCStepField $Value 'scale') }
            if (Test-VCStepHas $Value 'offset') { $d = $d + [double](Get-VCStepField $Value 'offset') }
            if ((Get-VCStepField $Value 'neg') -eq $true) { $d = -$d }
            $v = $d
        }
        return New-VCStepOk $v
    }
    if ($Value -is [System.Collections.IList]) {
        $out = @()
        foreach ($e in $Value) {
            $r = Resolve-VCStepValue $e $Context
            if (-not $r.Ok) { return $r }
            $out += , $r.Value
        }
        return New-VCStepOk $out
    }
    return New-VCStepOk $Value
}

function Test-VCStepEqual($A, $B, [double]$Tolerance) {
    if ($null -eq $A -or $null -eq $B) { return ($null -eq $A -and $null -eq $B) }
    if ((Test-VCStepNumber $A) -and (Test-VCStepNumber $B)) { return [Math]::Abs([double]$A - [double]$B) -le $Tolerance }
    if ($A -is [bool] -or $B -is [bool]) { return ($A -is [bool] -and $B -is [bool] -and $A -eq $B) }
    if ($A -is [string] -and $B -is [string]) { return $A -ceq $B }
    return $false
}

function Test-VCStepOrder([string]$Op, $A, $B, [double]$Tolerance) {
    if (-not (Test-VCStepNumber $A) -or -not (Test-VCStepNumber $B)) { return $false }
    $a = [double]$A; $b = [double]$B
    switch ($Op) {
        'eq' { return [Math]::Abs($a - $b) -le $Tolerance }
        'gt' { return $a -gt $b }
        'ge' { return $a -ge $b }
        'lt' { return $a -lt $b }
        'le' { return $a -le $b }
    }
    return $false
}

# ---- conditions ----
# One comparison: { path, op, value, tolerance?, cmp?, from?, what? } judged on $Context.State.
function Test-VCStepComparison($Cond, $Context) {
    $path = [string](Get-VCStepField $Cond 'path')
    $op = [string](Get-VCStepField $Cond 'op')
    $label = if (Test-VCStepHas $Cond 'what') { [string](Get-VCStepField $Cond 'what') } else { $path }
    $tol = if (Test-VCStepHas $Cond 'tolerance') { [double](Get-VCStepField $Cond 'tolerance') } else { $script:VCStepDefaultTolerance }
    $r = Resolve-VCFieldPath $Context['State'] $path
    $actual = $r.Value
    if ($op -ceq 'exists') {
        $want = if (Test-VCStepHas $Cond 'value') { (Get-VCStepField $Cond 'value') -eq $true } else { $true }
        $has = $r.Found -and $null -ne $actual
        return New-VCVerdict ($has -eq $want) ('{0} exists {1} (actual {2})' -f $label, (Format-VCStepValue $want), $(if ($has) { 'present' } else { 'absent' }))
    }
    if ($op -ceq 'absent') {
        return New-VCVerdict (-not $r.Found) ('{0} absent (actual {1})' -f $label, $(if ($r.Found) { 'present' } else { 'absent' }))
    }
    # Only exists and absent judge presence. Every other operator needs the path to be there: ne 5, eq null and in [null]
    # must not pass on a path that is missing (a probe that never published the field).
    if (-not $r.Found) { return New-VCVerdict $false ('{0} {1}: the path is absent' -f $label, $op) }
    $rv = Resolve-VCStepValue (Get-VCStepField $Cond 'value') $Context
    if (-not $rv.Ok) { return New-VCVerdict $false ('{0}: {1}' -f $label, $rv.Why) }
    $want = $rv.Value
    $pass = $false
    switch ($op) {
        'eq' { $pass = Test-VCStepEqual $actual $want $tol }
        'ne' { $pass = -not (Test-VCStepEqual $actual $want $tol) }
        { $_ -cin 'gt', 'ge', 'lt', 'le' } { $pass = Test-VCStepOrder $op $actual $want $tol }
        'in' { foreach ($w in @($want)) { if (Test-VCStepEqual $actual $w $tol) { $pass = $true; break } } }
        'range' {
            $bounds = @($want)
            $pass = $bounds.Count -eq 2 -and (Test-VCStepOrder 'ge' $actual $bounds[0] $tol) -and (Test-VCStepOrder 'le' $actual $bounds[1] $tol)
        }
        'delta' {
            $from = if (Test-VCStepHas $Cond 'from') { [string](Get-VCStepField $Cond 'from') } else { 'before' }
            $cmp = if (Test-VCStepHas $Cond 'cmp') { [string](Get-VCStepField $Cond 'cmp') } else { 'eq' }
            $src = Get-VCStepSource $from $Context
            if (-not $src.Ok) { return New-VCVerdict $false ('{0}: {1}' -f $label, $src.Why) }
            $base = Resolve-VCFieldPath $src.Value $path
            if (-not $base.Found -or -not (Test-VCStepNumber $base.Value) -or -not (Test-VCStepNumber $actual)) {
                return New-VCVerdict $false ('{0} {1} -> {2}: not numbers' -f $label, (Format-VCStepValue $base.Value), (Format-VCStepValue $actual))
            }
            $d = [double]$actual - [double]$base.Value
            $pass = Test-VCStepOrder $cmp $d $want $tol
            return New-VCVerdict $pass ('{0} {1} -> {2} (delta {3}, want {4} {5})' -f $label, (Format-VCStepValue $base.Value), (Format-VCStepValue $actual),
                (Format-VCStepValue $d), $cmp, (Format-VCStepValue $want))
        }
        default { return New-VCVerdict $false ("unknown operator '$op'") }
    }
    return New-VCVerdict $pass ('{0} {1} {2} (actual {3})' -f $label, $op, (Format-VCStepValue $want), $(if ($r.Found) { Format-VCStepValue $actual } else { 'absent' }))
}

function Get-VCStepArg($Cond, [string]$Name, $Context) {
    $r = Resolve-VCStepValue (Get-VCStepField $Cond $Name) $Context
    if (-not $r.Ok) { throw ('VC-STEP: ' + $Name + ': ' + $r.Why) }
    $r.Value
}

function Get-VCStepFromState($Cond, $Context) {
    $from = if (Test-VCStepHas $Cond 'from') { [string](Get-VCStepField $Cond 'from') } else { 'before' }
    $src = Get-VCStepSource $from $Context
    if (-not $src.Ok) { throw ('VC-STEP: ' + $src.Why) }
    $src.Value
}

# A named verdict from VisibleCheck.Verdicts.ps1: { verdict: Name, ...arguments }.
function Invoke-VCStepVerdict($Cond, $Context) {
    $name = [string](Get-VCStepField $Cond 'verdict')
    $state = $Context['State']
    switch ($name) {
        'Usable' { return New-VCVerdict (Test-VCStateUsable $state) ('state usable ' + (Format-VCStepValue (Test-VCStateUsable $state))) }
        'Load' { return Test-VCLoadVerdict $state }
        'Panel' { return Test-VCPanelVerdict $state ((Get-VCStepArg $Cond 'open' $Context) -eq $true) }
        'Trading' {
            $settings = $Context['SettingsTrading']
            if ($settings -is [scriptblock]) { $settings = & $settings }
            return Test-VCTradingVerdict $state ((Get-VCStepArg $Cond 'expected' $Context) -eq $true) $settings
        }
        'SetUp' { return Test-VCSetUpVerdict $state }
        'Bind' { return Test-VCBindVerdict $state ([string](Get-VCStepArg $Cond 'station' $Context)) }
        'BothBound' { return Test-VCBothBoundVerdict $state }
        'Trade' {
            return Test-VCTradeVerdict (Get-VCStepFromState $Cond $Context) $state ([string](Get-VCStepArg $Cond 'station' $Context)) ([string](Get-VCStepArg $Cond 'side' $Context)) ([long](Get-VCStepArg $Cond 'units' $Context))
        }
        'Haul' { return Test-VCHaulVerdict (Get-VCStepFromState $Cond $Context) $state ([long](Get-VCStepArg $Cond 'units' $Context)) ([long]$Context['Vars']['requestSeq']) }
        'NearPort' { return Test-VCNearPortVerdict $state ([string](Get-VCStepArg $Cond 'station' $Context)) ([long]$Context['Vars']['requestSeq']) }
        'BidDropped' { return Test-VCBidDroppedVerdict (Get-VCStepFromState $Cond $Context) $state ([string](Get-VCStepArg $Cond 'station' $Context)) }
        'BidRecovery' { return Test-VCBidRecoveryVerdict (Get-VCStepFromState $Cond $Context) $state ([string](Get-VCStepArg $Cond 'station' $Context)) }
        'Wheel' { return Test-VCWheelVerdict (Get-VCStepFromState $Cond $Context) $state ([int](Get-VCStepArg $Cond 'direction' $Context)) }
        'Clickable' {
            $control = [string](Get-VCStepArg $Cond 'control' $Context)
            $ok = Test-VCClickable (Get-VCControl $state $control)
            return New-VCVerdict $ok ('{0} clickable {1}' -f $control, (Format-VCStepValue $ok))
        }
    }
    return New-VCVerdict $false ("unknown verdict '$name'")
}

# All conditions must hold. Each is a comparison ({ path, op, ... }), a named verdict ({ verdict, ... }) or { ranStep: id }
# (that step ran in this run). Context: State, Before, Snaps (name -> state), Vars (name -> value, plus requestSeq), Ran
# (step id -> true) and SettingsTrading (a value or a script block that reads it).
function Test-VCConditions($Conditions, $Context) {
    if ($null -eq $Conditions) { return New-VCVerdict $true 'no conditions' }
    $list = @($Conditions)
    if ($list.Count -eq 0) { return New-VCVerdict $true 'no conditions' }
    $pass = $true; $details = @()
    foreach ($c in $list) {
        try {
            if (Test-VCStepHas $c 'verdict') { $v = Invoke-VCStepVerdict $c $Context }
            elseif (Test-VCStepHas $c 'ranStep') {
                $id = [string](Get-VCStepField $c 'ranStep')
                $ran = $Context['Ran']
                $did = $null -ne $ran -and $ran.ContainsKey($id) -and $ran[$id] -eq $true
                $v = New-VCVerdict $did ('step {0} ran {1}' -f $id, (Format-VCStepValue $did))
            }
            elseif (Test-VCStepHas $c 'path') { $v = Test-VCStepComparison $c $Context }
            else { $v = New-VCVerdict $false 'unknown condition' }
        } catch {
            $m = $_.Exception.Message
            if ($m.StartsWith('VC-STEP: ')) { $m = $m.Substring(9) }
            $v = New-VCVerdict $false ('condition error: ' + $m)
        }
        if (-not $v.Pass) { $pass = $false }
        $details += [string]$v.Detail
    }
    return New-VCVerdict $pass ($details -join '; ')
}

# True when judging the conditions needs a state (anything but ranStep).
function Test-VCConditionsNeedState($Conditions) {
    if ($null -eq $Conditions) { return $false }
    foreach ($c in @($Conditions)) { if (-not (Test-VCStepHas $c 'ranStep')) { return $true } }
    return $false
}

# ---- step structure ----
function Get-VCStepActions($Step) {
    if (Test-VCStepHas $Step 'actions') { return @(Get-VCStepList $Step 'actions') }
    if (Test-VCStepHas $Step 'action') { return @(Get-VCStepField $Step 'action') }
    return @()
}

# Every action of a step, groups flattened.
function Get-VCStepAllActions($Step) {
    $out = @()
    $queue = New-Object System.Collections.Queue
    foreach ($a in @(Get-VCStepActions $Step)) { $queue.Enqueue($a) }
    while ($queue.Count) {
        $a = $queue.Dequeue()
        $out += , $a
        if ([string](Get-VCStepField $a 'type') -ceq 'group') { foreach ($c in @(Get-VCStepList $a 'actions')) { $queue.Enqueue($c) } }
    }
    return $out
}

function Test-VCStepNeedsInput($Step) {
    foreach ($a in @(Get-VCStepAllActions $Step)) { if ($script:VCStepInputActions -ccontains [string](Get-VCStepField $a 'type')) { return $true } }
    return $false
}

# Problems a step file has in this mode only. panel-* requests work the panel without input, which only the Hidden
# (Snapshot) run accepts: in a Driven run every trade is a real click.
function Get-VCStepModeProblems($Doc, [ValidateSet('Driven', 'Hidden')][string]$Mode) {
    if ($Mode -ceq 'Hidden') { return @() }
    foreach ($s in @(Get-VCStepList $Doc 'steps')) {
        foreach ($a in @(Get-VCStepAllActions $s)) {
            $op = [string](Get-VCStepField $a 'op')
            if ([string](Get-VCStepField $a 'type') -ceq 'request' -and $op -clike 'panel-*') {
                "step $(Get-VCStepField $s 'id'): request $op runs only in the Hidden run"
            }
        }
    }
}

# Which steps run in this mode: Hidden skips every step with an input action. Driven runs them all (when/skipIf are
# judged at run time).
function Get-VCStepPlan($Doc, [ValidateSet('Driven', 'Hidden')][string]$Mode) {
    $refused = @(Get-VCStepModeProblems $Doc $Mode)
    if ($refused.Count) { throw ($refused -join '; ') }
    $plan = @()
    foreach ($s in @(Get-VCStepList $Doc 'steps')) {
        $skip = $null
        if ($Mode -ceq 'Hidden' -and (Test-VCStepNeedsInput $s)) { $skip = 'input action in Hidden mode' }
        $plan += , [pscustomobject]@{ Id = [string](Get-VCStepField $s 'id'); Step = $s; Run = ($null -eq $skip); Skip = $skip }
    }
    return $plan
}

# How many steps of a Hidden run were really judged: planned to run, ran (their when / skipIf did not skip them) and carry
# pass conditions. $Ran is the run's step id -> true table. A Hidden run with none judged proves nothing and fails.
function Get-VCStepJudgedCount($Plan, $Ran) {
    $n = 0
    foreach ($e in @($Plan)) {
        if (-not $e.Run -or -not $Ran.ContainsKey($e.Id)) { continue }
        $pass = (Get-VCStepRaw $e.Step 'pass').Value
        if ($null -ne $pass -and @($pass).Count -gt 0) { $n++ }
    }
    return $n
}

# The steps that always count (no when/skipIf); a run reports them plus any conditional step that ran, plus game-exit.
function Get-VCStepCountedIds($Doc) {
    @(@(Get-VCStepList $Doc 'steps') | Where-Object { -not (Test-VCStepHas $_ 'when') -and -not (Test-VCStepHas $_ 'skipIf') } |
        ForEach-Object { [string](Get-VCStepField $_ 'id') })
}

# True when the step's conditions read the state taken right before its actions (before: refs, delta, or a named verdict
# that compares with before).
function Test-VCStepUsesBefore($Step) {
    $stack = New-Object System.Collections.Stack
    $stack.Push($Step)
    while ($stack.Count) {
        $node = $stack.Pop()
        if ($node -is [System.Collections.IList] -and $node -isnot [string]) { foreach ($e in $node) { $stack.Push($e) }; continue }
        if (-not (Test-VCStepObject $node)) { continue }
        $ref = Get-VCStepField $node 'ref'
        if ($ref -is [string] -and $ref.StartsWith('before:')) { return $true }
        if ((Get-VCStepField $node 'from') -is [string] -and [string](Get-VCStepField $node 'from') -ceq 'before') { return $true }
        if ([string](Get-VCStepField $node 'op') -ceq 'delta' -and -not (Test-VCStepHas $node 'from')) { return $true }
        if ([string](Get-VCStepField $node 'verdict') -cin 'Trade', 'Haul', 'BidDropped' -and -not (Test-VCStepHas $node 'from')) { return $true }
        foreach ($n in @(Get-VCStepMemberNames $node)) { $v = Get-VCStepField $node $n; if ($null -ne $v -and $v -isnot [string]) { $stack.Push($v) } }
    }
    return $false
}

# The pass wait: a number of seconds, or { from: <ref>, scale, add, min, max } computed from a state (a missing snapshot
# gives 0: judge at once; a missing or non-numeric field counts as 0 before scale, add and the clamp).
function Get-VCStepTimeout($Step, $Context) {
    $t = Get-VCStepField $Step 'timeoutSeconds'
    if ($null -eq $t) { return 0 }
    if (Test-VCStepNumber $t) { return [int]$t }
    $p = ConvertFrom-VCStepRef ([string](Get-VCStepField $t 'from'))
    if (-not $p.Ok) { return 0 }
    $from = if ($p.Source -ceq 'snap') { 'snap:' + $p.Snap } else { $p.Source }
    $src = Get-VCStepSource $from $Context
    if (-not $src.Ok) { return 0 }
    $r = Resolve-VCFieldPath $src.Value $p.Path
    $v = if ($r.Found -and (Test-VCStepNumber $r.Value)) { [double]$r.Value } else { 0.0 }
    if (Test-VCStepHas $t 'scale') { $v = $v * [double](Get-VCStepField $t 'scale') }
    if (Test-VCStepHas $t 'add') { $v = $v + [double](Get-VCStepField $t 'add') }
    if (Test-VCStepHas $t 'min') { $v = [Math]::Max([double](Get-VCStepField $t 'min'), $v) }
    if (Test-VCStepHas $t 'max') { $v = [Math]::Min([double](Get-VCStepField $t 'max'), $v) }
    return [int]$v
}

# A click's commit descriptor -> the Resume-R01Commit record (Kind, and Expected, Station, Both when given).
function ConvertTo-VCCommit($Commit) {
    if ($null -eq $Commit) { return $null }
    $h = @{ Kind = [string](Get-VCStepField $Commit 'kind') }
    if (Test-VCStepHas $Commit 'expected') { $h.Expected = [bool](Get-VCStepField $Commit 'expected') }
    if (Test-VCStepHas $Commit 'station') { $h.Station = [string](Get-VCStepField $Commit 'station') }
    if (Test-VCStepHas $Commit 'both') { $h.Both = [bool](Get-VCStepField $Commit 'both') }
    return $h
}

# After a pause inside a step: 'resume' when a committing click had gone down (wait on its result, never click again),
# 'redo' when nothing committed yet and redos are left, else 'fail' (paused too often).
function Get-VCPauseOutcome($Commit, [int]$Redo = 0, [int]$MaxRedo = 3) {
    if ($null -ne $Commit) { return 'resume' }
    if ($Redo -lt $MaxRedo) { return 'redo' }
    return 'fail'
}

# '$name' in a title -> the var's value.
function Expand-VCStepText([string]$Text, [hashtable]$Vars) {
    if ($null -eq $Vars) { return $Text }
    [regex]::Replace($Text, '\$([A-Za-z_][A-Za-z0-9_]*)', { param($m) if ($Vars.ContainsKey($m.Groups[1].Value)) { Format-VCStepValue $Vars[$m.Groups[1].Value] } else { $m.Value } })
}

function New-VCStepVars($Doc) {
    $vars = @{}
    $v = Get-VCStepField $Doc 'vars'
    foreach ($n in @(Get-VCStepMemberNames $v)) { $vars[$n] = Get-VCStepField $v $n }
    $vars['requestSeq'] = [long]0
    return $vars
}

# Hidden mode without -StepFile: load, a usable state with a character, then close.
function New-VCLoadOnlySteps {
    ('{"schema":"if-steps/1","name":"load-only","description":"Hidden mode without -StepFile: the world loads and the probe publishes a usable state.",' +
        '"steps":[{"id":"load","title":"the world loads: a usable visible state with a character","actions":[{"type":"load"}],' +
        '"pass":[{"verdict":"Usable"},{"path":"server.characterFound","op":"eq","value":true}],"stopOnFail":true}]}') | ConvertFrom-Json
}

# ---- validation (the whole file, before any launch) ----
function Test-VCStepVarText($Value, $Known) {
    if ($Value -is [string] -and $Value -match $script:VCStepVarPattern) { return $Known.Vars -ccontains $Matches[1] }
    return $true
}

function Test-VCStepFromText([string]$From, $Known) {
    if ($From -ceq 'before') { return $true }
    if ($From -cmatch '^snap:([A-Za-z][A-Za-z0-9_-]{0,47})$') { return $Known.Snaps -ccontains $Matches[1] }
    return $false
}

function Test-VCStepValueSpec($Value, [string]$Where, $Problems, $Known) {
    if ($Value -is [string]) {
        if ($Value -match $script:VCStepVarPattern -and $Known.Vars -cnotcontains $Matches[1]) { $Problems.Add("${Where}: unknown variable $Value") }
        return
    }
    if ($Value -is [System.Collections.IList]) { foreach ($e in $Value) { Test-VCStepValueSpec $e $Where $Problems $Known }; return }
    if (-not (Test-VCStepObject $Value)) { return }
    foreach ($n in @(Get-VCStepMemberNames $Value)) { if ($n -cnotin 'ref', 'var', 'scale', 'offset', 'neg') { $Problems.Add("${Where}: unknown value field '$n'") } }
    $hasRef = Test-VCStepHas $Value 'ref'; $hasVar = Test-VCStepHas $Value 'var'
    if ($hasRef -eq $hasVar) { $Problems.Add("${Where}: a value object needs exactly one of ref and var"); return }
    if ($hasRef) {
        $p = ConvertFrom-VCStepRef ([string](Get-VCStepField $Value 'ref'))
        if (-not $p.Ok) { $Problems.Add("${Where}: " + $p.Why) }
        elseif ($p.Source -ceq 'snap' -and $Known.Snaps -cnotcontains $p.Snap) { $Problems.Add("${Where}: snapshot '$($p.Snap)' is never taken") }
    } elseif ($Known.Vars -cnotcontains [string](Get-VCStepField $Value 'var')) { $Problems.Add("${Where}: unknown variable '$(Get-VCStepField $Value 'var')'") }
    foreach ($n in 'scale', 'offset') { if ((Test-VCStepHas $Value $n) -and -not (Test-VCStepNumber (Get-VCStepField $Value $n))) { $Problems.Add("${Where}: $n must be a number") } }
    if ((Test-VCStepHas $Value 'neg') -and (Get-VCStepField $Value 'neg') -isnot [bool]) { $Problems.Add("${Where}: neg must be true or false") }
}

function Test-VCStepConditionSpec($Raw, [string]$Where, $Problems, $Known) {
    if ($Raw -isnot [System.Collections.IList]) { $Problems.Add("${Where}: must be a list of conditions"); return }
    # An empty list would count as a pass without judging anything.
    if (@($Raw).Count -eq 0) { $Problems.Add("${Where}: $(($Where -split '\.')[-1]) is an empty list"); return }
    $i = 0
    foreach ($c in $Raw) {
        $w = "$Where[$i]"; $i++
        if (-not (Test-VCStepObject $c)) { $Problems.Add("${w}: a condition is an object"); continue }
        $names = @(Get-VCStepMemberNames $c)
        if ($names -ccontains 'verdict') {
            $name = [string](Get-VCStepField $c 'verdict')
            if (-not $script:VCStepVerdicts.ContainsKey($name)) { $Problems.Add("${w}: unknown verdict '$name'"); continue }
            $spec = @($script:VCStepVerdicts[$name])
            $allowed = @('verdict') + @($spec | ForEach-Object { $_.TrimStart('?') })
            foreach ($n in $names) { if ($allowed -cnotcontains $n) { $Problems.Add("${w}: verdict $name has no argument '$n'") } }
            foreach ($a in $spec) { if (-not $a.StartsWith('?') -and $names -cnotcontains $a) { $Problems.Add("${w}: verdict $name needs '$a'") } }
            foreach ($n in $names) {
                if ($n -ceq 'verdict') { continue }
                $v = Get-VCStepField $c $n
                if ($n -ceq 'from') { if (-not (Test-VCStepFromText ([string]$v) $Known)) { $Problems.Add("${w}: from must be before or snap:<a snapshot this file takes>, not '$v'") } }
                elseif ($n -ceq 'station') { if ($v -cnotin $script:VCQuarry, $script:VCFoundry -and -not ($v -is [string] -and $v -match $script:VCStepVarPattern)) { $Problems.Add("${w}: unknown station '$v'") } }
                else { Test-VCStepValueSpec $v "$w.$n" $Problems $Known }
            }
        } elseif ($names -ccontains 'ranStep') {
            if ($names.Count -ne 1) { $Problems.Add("${w}: ranStep stands alone") }
            if ($Known.Ids -cnotcontains [string](Get-VCStepField $c 'ranStep')) { $Problems.Add("${w}: no step '$(Get-VCStepField $c 'ranStep')'") }
        } elseif ($names -ccontains 'path') {
            foreach ($n in $names) { if ($script:VCStepComparisonFields -cnotcontains $n) { $Problems.Add("${w}: unknown comparison field '$n'") } }
            if (-not (Test-VCFieldPath ([string](Get-VCStepField $c 'path')))) { $Problems.Add("${w}: bad path syntax '$(Get-VCStepField $c 'path')'") }
            $op = [string](Get-VCStepField $c 'op')
            if ($script:VCStepOps -cnotcontains $op) { $Problems.Add("${w}: unknown operator '$op'"); continue }
            $value = (Get-VCStepRaw $c 'value').Value
            if ($op -ceq 'absent') { if (Test-VCStepHas $c 'value') { $Problems.Add("${w}: absent takes no value") } }
            elseif ($op -ceq 'exists') { if ((Test-VCStepHas $c 'value') -and $value -isnot [bool]) { $Problems.Add("${w}: exists takes true or false") } }
            elseif (-not (Test-VCStepHas $c 'value')) { $Problems.Add("${w}: $op needs a value") }
            else {
                Test-VCStepValueSpec $value "$w.value" $Problems $Known
                if ($op -ceq 'in' -and $value -isnot [System.Collections.IList]) { $Problems.Add("${w}: in takes a list") }
                if ($op -ceq 'range' -and ($value -isnot [System.Collections.IList] -or @($value).Count -ne 2)) { $Problems.Add("${w}: range takes [min, max]") }
            }
            if ((Test-VCStepHas $c 'cmp') -and ($op -cne 'delta' -or $script:VCStepDeltaCmps -cnotcontains [string](Get-VCStepField $c 'cmp'))) { $Problems.Add("${w}: cmp is eq, ge, le, gt or lt, and only with delta") }
            if ((Test-VCStepHas $c 'from') -and ($op -cne 'delta' -or -not (Test-VCStepFromText ([string](Get-VCStepField $c 'from')) $Known))) { $Problems.Add("${w}: from is before or snap:<name>, and only with delta") }
            if ((Test-VCStepHas $c 'tolerance') -and -not (Test-VCStepNumber (Get-VCStepField $c 'tolerance'))) { $Problems.Add("${w}: tolerance must be a number") }
        } else { $Problems.Add("${w}: a condition has path, verdict or ranStep") }
    }
}

function Test-VCStepNumberField($Action, [string]$Name, [string]$Where, $Problems, $Known, [double]$Min, [double]$Max, [switch]$Integer, [switch]$AllowVar) {
    $v = Get-VCStepField $Action $Name
    if ($AllowVar -and $v -is [string] -and $v -match $script:VCStepVarPattern) {
        if ($Known.Vars -cnotcontains $Matches[1]) { $Problems.Add("${Where}: unknown variable $v") }
        return
    }
    if (-not (Test-VCStepNumber $v) -or ($Integer -and -not (Test-VCStepInteger $v)) -or [double]$v -lt $Min -or [double]$v -gt $Max) {
        $Problems.Add(("{0}: {1} must be a{2} number from {3} to {4}" -f $Where, $Name, $(if ($Integer) { 'n integer' } else { '' }), $Min, $Max))
    }
}

function Test-VCStepEntityField($Action, [string]$Name, [string]$Where, $Problems, $Known) {
    $v = Get-VCStepField $Action $Name
    if ($v -is [string] -and $v -match $script:VCStepVarPattern) { if ($Known.Vars -cnotcontains $Matches[1]) { $Problems.Add("${Where}: unknown variable $v") }; return }
    if ($v -isnot [string] -or $v -cnotmatch $script:VCStepEntityPattern) { $Problems.Add("${Where}: $Name must be an IF-VR-* or IF-SC-* debug name, not '$v'") }
}

function Test-VCStepAction($Action, [string]$Where, $Problems, $Known, [int]$Depth) {
    if (-not (Test-VCStepObject $Action)) { $Problems.Add("${Where}: an action is an object"); return }
    $type = [string](Get-VCStepField $Action 'type')
    if (-not $script:VCStepActionFields.ContainsKey($type)) { $Problems.Add("${Where}: unknown action '$type'"); return }
    $allowed = $script:VCStepCommonActionFields + $script:VCStepActionFields[$type]
    foreach ($n in @(Get-VCStepMemberNames $Action)) { if ($allowed -cnotcontains $n) { $Problems.Add("${Where}: action $type has no field '$n'") } }
    $has = { param($n) Test-VCStepHas $Action $n }
    if ((& $has 'required') -and (Get-VCStepField $Action 'required') -isnot [bool]) { $Problems.Add("${Where}: required must be true or false") }
    if ((& $has 'failDetail') -and (Get-VCStepField $Action 'failDetail') -isnot [string]) { $Problems.Add("${Where}: failDetail must be text") }
    if (& $has 'unless') { Test-VCStepConditionSpec (Get-VCStepRaw $Action 'unless').Value "$Where.unless" $Problems $Known }
    switch ($type) {
        'load' { if (& $has 'seconds') { Test-VCStepNumberField $Action 'seconds' $Where $Problems $Known 30 900 -Integer } }
        'chord' {
            $keys = (Get-VCStepRaw $Action 'keys').Value
            $chord = if ($keys -is [System.Collections.IList]) { (@($keys) | ForEach-Object { [string]$_ }) -join '+' } else { '' }
            if ($script:VCComboOnlyChords -ccontains $chord) { $Problems.Add("${Where}: $chord is sent only inside an open combo (use select), never as a step chord") }
            elseif ($script:VCStepChords -cnotcontains $chord) { $Problems.Add("${Where}: keys must be one of the chords $($script:VCStepChords -join ', ') (as a list), not '$chord'") }
        }
        'click' {
            $control = [string](Get-VCStepField $Action 'control')
            if (-not (Test-VCClickName $control)) { $Problems.Add("${Where}: '$control' is not an allowlisted control"); break }
            if ($script:VCStepMacroOnlyClicks -ccontains $control) { $Problems.Add("${Where}: $control is clicked only by the trade action"); break }
            $commit = Get-VCStepField $Action 'commit'
            if ($script:VCStepCommitKinds.ContainsKey($control)) {
                if ($null -eq $commit) { $Problems.Add("${Where}: a click on $control commits: it needs commit { kind: $($script:VCStepCommitKinds[$control] -join ' | ') }"); break }
                if (-not (Test-VCStepObject $commit)) { $Problems.Add("${Where}: commit is an object"); break }
                foreach ($n in @(Get-VCStepMemberNames $commit)) { if ($n -cnotin 'kind', 'expected', 'station', 'both') { $Problems.Add("${Where}: commit has no field '$n'") } }
                $kind = [string](Get-VCStepField $commit 'kind')
                if (@($script:VCStepCommitKinds[$control]) -cnotcontains $kind) { $Problems.Add("${Where}: a click on $control commits as $($script:VCStepCommitKinds[$control] -join ' or '), not '$kind'") }
                if ($kind -cin 'trading', 'untested' -and (Get-VCStepField $commit 'expected') -isnot [bool]) { $Problems.Add("${Where}: commit $kind needs expected true or false") }
                if ($kind -ceq 'bind' -and [string](Get-VCStepField $commit 'station') -cnotin $script:VCQuarry, $script:VCFoundry) { $Problems.Add("${Where}: commit bind needs station quarry or foundry") }
                if ($kind -cne 'bind' -and ((Test-VCStepHas $commit 'station') -or (Test-VCStepHas $commit 'both'))) { $Problems.Add("${Where}: station and both belong to a bind commit") }
                if ($kind -cnotin 'trading', 'untested' -and (Test-VCStepHas $commit 'expected')) { $Problems.Add("${Where}: expected belongs to a trading or untested commit") }
            } elseif ($null -ne $commit) { $Problems.Add("${Where}: a click on $control does not commit; drop commit") }
        }
        'tab' {
            $headers = (Get-VCStepRaw $Action 'header').Value
            $list = @($headers)
            if ($null -eq $headers -or $list.Count -eq 0) { $Problems.Add("${Where}: tab needs a header") }
            foreach ($h in $list) { if ($script:VCStepTabs -cnotcontains [string]$h) { $Problems.Add("${Where}: unknown tab '$h'") } }
            if (& $has 'until') { Test-VCStepConditionSpec (Get-VCStepRaw $Action 'until').Value "$Where.until" $Problems $Known }
        }
        'select' {
            $control = [string](Get-VCStepField $Action 'control')
            if (-not (Test-VCClickName $control) -or $script:VCStepCombos -cnotcontains $control) { $Problems.Add("${Where}: '$control' is not an allowlisted list") }
            $ways = @('item', 'index', 'nearest' | Where-Object { & $has $_ })
            if ($ways.Count -ne 1) { $Problems.Add("${Where}: select takes exactly one of item, index and nearest"); break }
            if ($ways[0] -ceq 'item' -and [string]::IsNullOrEmpty([string](Get-VCStepField $Action 'item'))) { $Problems.Add("${Where}: item is a text prefix") }
            if ($ways[0] -ceq 'index') { Test-VCStepNumberField $Action 'index' $Where $Problems $Known 0 99 -Integer }
            if ($ways[0] -ceq 'nearest' -and [string](Get-VCStepField $Action 'nearest') -cnotin $script:VCQuarry, $script:VCFoundry) { $Problems.Add("${Where}: nearest takes a station (quarry or foundry)") }
        }
        'quantity' { Test-VCStepNumberField $Action 'units' $Where $Problems $Known 1 999999 -Integer -AllowVar }
        'digits' {
            $text = Get-VCStepField $Action 'text'
            if (-not ($text -is [string] -and ($text -cmatch '^[0-9]{1,6}$' -or ($text -match $script:VCStepVarPattern -and $Known.Vars -ccontains $Matches[1])))) { $Problems.Add("${Where}: text must be 1-6 digits or a known variable") }
        }
        'wheel' {
            Test-VCStepNumberField $Action 'notches' $Where $Problems $Known -20 20 -Integer
            if ([int](Get-VCStepField $Action 'notches') -eq 0) { $Problems.Add("${Where}: notches must not be 0") }
            if ((& $has 'move') -and (Get-VCStepField $Action 'move') -isnot [bool]) { $Problems.Add("${Where}: move must be true or false") }
        }
        'request' {
            $op = [string](Get-VCStepField $Action 'op')
            if ($script:VCStepRequestOps -cnotcontains $op) { $Problems.Add("${Where}: unknown request op '$op'"); break }
            $need = switch ($op) { 'haul' { @('units') } 'teleport' { @('target') } 'move-items' { @('from', 'to', 'units') }
                { $_ -cin 'panel-tab', 'panel-click', 'panel-double-click' } { @('target') } 'panel-set' { @('target', 'to') } default { @() } }
            foreach ($n in 'units', 'target', 'from', 'to') {
                if ($need -ccontains $n -and -not (& $has $n)) { $Problems.Add("${Where}: request $op needs $n") }
                if ($need -cnotcontains $n -and (& $has $n)) { $Problems.Add("${Where}: request $op takes no $n") }
            }
            if ($need -ccontains 'units' -and (& $has 'units')) { Test-VCStepNumberField $Action 'units' $Where $Problems $Known 0 100000 -Integer -AllowVar }
            if ($script:VCStepPanelTargets.ContainsKey($op)) {
                if ((& $has 'target') -and $script:VCStepPanelTargets[$op] -cnotcontains [string](Get-VCStepField $Action 'target')) { $Problems.Add("${Where}: request $op cannot name '$(Get-VCStepField $Action 'target')'") }
                if ($need -ccontains 'to' -and (& $has 'to') -and (Get-VCStepField $Action 'to') -isnot [string]) { $Problems.Add("${Where}: request $op needs text in to") }
                break
            }
            foreach ($n in 'target', 'from', 'to') { if ($need -ccontains $n -and (& $has $n)) { Test-VCStepEntityField $Action $n $Where $Problems $Known } }
        }
        'wait' {
            Test-VCStepNumberField $Action 'seconds' $Where $Problems $Known 0.1 900
            if (& $has 'until') { Test-VCStepConditionSpec (Get-VCStepRaw $Action 'until').Value "$Where.until" $Problems $Known }
            if ((& $has 'check') -and ((Get-VCStepField $Action 'check') -isnot [bool] -or -not (& $has 'until'))) { $Problems.Add("${Where}: check (true or false) needs until") }
            if ((& $has 'label') -and (Get-VCStepField $Action 'label') -isnot [string]) { $Problems.Add("${Where}: label must be text") }
        }
        'snapshot' { if ([string](Get-VCStepField $Action 'as') -cnotmatch $script:VCStepNamePattern) { $Problems.Add("${Where}: snapshot needs as (a name)") } }
        'bind' {
            if ([string](Get-VCStepField $Action 'station') -cnotin $script:VCQuarry, $script:VCFoundry) { $Problems.Add("${Where}: bind station is quarry or foundry") }
            if ([string]::IsNullOrEmpty([string](Get-VCStepField $Action 'prefix'))) { $Problems.Add("${Where}: bind needs prefix (the station list item)") }
            if ((& $has 'both') -and (Get-VCStepField $Action 'both') -isnot [bool]) { $Problems.Add("${Where}: both must be true or false") }
        }
        'trade' {
            if ([string](Get-VCStepField $Action 'station') -cnotin $script:VCQuarry, $script:VCFoundry) { $Problems.Add("${Where}: trade station is quarry or foundry") }
            if ([string]::IsNullOrEmpty([string](Get-VCStepField $Action 'prefix'))) { $Problems.Add("${Where}: trade needs prefix (the station list item)") }
            if ([string](Get-VCStepField $Action 'side') -cnotin 'Buy', 'Sell') { $Problems.Add("${Where}: trade side is Buy or Sell") }
            Test-VCStepNumberField $Action 'units' $Where $Problems $Known 1 999999 -Integer -AllowVar
        }
        'group' {
            if ($Depth -ge 3) { $Problems.Add("${Where}: groups nest at most 3 deep"); break }
            $children = (Get-VCStepRaw $Action 'actions').Value
            if ($children -isnot [System.Collections.IList] -or @($children).Count -eq 0) { $Problems.Add("${Where}: group needs actions (a list)"); break }
            $i = 0
            foreach ($c in $children) { Test-VCStepAction $c "$Where.actions[$i]" $Problems $Known ($Depth + 1); $i++ }
        }
    }
}

# Every problem with a step file (empty when it is valid): unknown fields, actions, operators, verdicts or request ops, a
# click outside the allowlist, a committing click without its commit kind, bad path or reference syntax, unknown vars,
# snapshots or steps, and the load rule (the first action of the first step is load, and load appears nowhere else).
function Test-VCStepFile($Doc) {
    $p = New-Object System.Collections.Generic.List[string]
    if (-not (Test-VCStepObject $Doc)) { $p.Add('the step file is not a JSON object'); return @($p) }
    foreach ($n in @(Get-VCStepMemberNames $Doc)) { if ($script:VCStepTopFields -cnotcontains $n) { $p.Add("unknown top-level field '$n'") } }
    if ([string](Get-VCStepField $Doc 'schema') -cne $script:VCStepSchema) { $p.Add("schema must be $($script:VCStepSchema)") }
    if ([string]::IsNullOrEmpty([string](Get-VCStepField $Doc 'name'))) { $p.Add('name missing') }
    if ((Test-VCStepHas $Doc 'description') -and (Get-VCStepField $Doc 'description') -isnot [string]) { $p.Add('description must be text') }
    $known = [pscustomobject]@{ Vars = @('requestSeq'); Snaps = @(); Ids = @() }
    if (Test-VCStepHas $Doc 'vars') {
        $vars = Get-VCStepField $Doc 'vars'
        if (-not (Test-VCStepObject $vars)) { $p.Add('vars must be an object') }
        foreach ($n in @(Get-VCStepMemberNames $vars)) {
            $v = Get-VCStepField $vars $n
            if ($n -cnotmatch '^[A-Za-z_][A-Za-z0-9_]*$' -or $n -ceq 'requestSeq') { $p.Add("bad or reserved variable name '$n'") }
            elseif (-not ((Test-VCStepNumber $v) -or $v -is [string] -or $v -is [bool])) { $p.Add("variable $n must be a number, text or true/false") }
            else { $known.Vars += $n }
        }
    }
    $stepsRaw = (Get-VCStepRaw $Doc 'steps').Value
    if ($stepsRaw -isnot [System.Collections.IList] -or @($stepsRaw).Count -eq 0) { $p.Add('steps must be a non-empty list'); return @($p) }
    $steps = @($stepsRaw)
    if ($steps.Count -gt $script:VCStepMaxSteps) { $p.Add("at most $($script:VCStepMaxSteps) steps") }
    # First pass: step ids and snapshot names, so references can point anywhere in the file.
    foreach ($s in $steps) {
        if (-not (Test-VCStepObject $s)) { continue }
        $known.Ids += [string](Get-VCStepField $s 'id')
        if (Test-VCStepHas $s 'snapshotAs') { $known.Snaps += [string](Get-VCStepField $s 'snapshotAs') }
        foreach ($a in @(Get-VCStepAllActions $s)) {
            if (-not (Test-VCStepObject $a)) { continue }
            $t = [string](Get-VCStepField $a 'type')
            if ($t -ceq 'snapshot') { $known.Snaps += [string](Get-VCStepField $a 'as') }
            if ($t -ceq 'trade' -and [string](Get-VCStepField $a 'side') -ceq 'Sell') { $known.Snaps += 'afterSell' }
        }
    }
    $seen = @{}; $loads = 0; $index = 0
    foreach ($s in $steps) {
        $w = "steps[$index]"
        if (-not (Test-VCStepObject $s)) { $p.Add("${w}: a step is an object"); $index++; continue }
        $id = [string](Get-VCStepField $s 'id')
        if ($id -cnotmatch $script:VCStepIdPattern) { $p.Add("${w}: id must match $($script:VCStepIdPattern)") }
        elseif ($seen.ContainsKey($id)) { $p.Add("${w}: duplicate id '$id'") }
        else { $seen[$id] = $true; $w = "step $id" }
        foreach ($n in @(Get-VCStepMemberNames $s)) { if ($script:VCStepStepFields -cnotcontains $n) { $p.Add("${w}: unknown step field '$n'") } }
        if ([string]::IsNullOrEmpty([string](Get-VCStepField $s 'title'))) { $p.Add("${w}: title missing") }
        $hasOne = Test-VCStepHas $s 'action'; $hasMany = Test-VCStepHas $s 'actions'
        if ($hasOne -eq $hasMany) { $p.Add("${w}: exactly one of action and actions") }
        elseif ($hasMany) {
            $list = (Get-VCStepRaw $s 'actions').Value
            # An empty list is a judge-only step (it waits on its pass conditions); the first step still starts with load.
            if ($list -isnot [System.Collections.IList]) { $p.Add("${w}: actions must be a list") }
        }
        $actions = @(Get-VCStepActions $s)
        $ai = 0
        foreach ($a in $actions) {
            Test-VCStepAction $a "$w.actions[$ai]" $p $known 0
            if ([string](Get-VCStepField $a 'type') -ceq 'load' -and -not ($index -eq 0 -and $ai -eq 0)) { $p.Add("${w}: load is only the first action of the first step") }
            $ai++
        }
        foreach ($a in @(Get-VCStepAllActions $s)) { if ((Test-VCStepObject $a) -and [string](Get-VCStepField $a 'type') -ceq 'load') { $loads++ } }
        if ($index -eq 0 -and ($actions.Count -eq 0 -or [string](Get-VCStepField $actions[0] 'type') -cne 'load')) { $p.Add("${w}: the first step's first action must be load") }
        foreach ($n in 'pass', 'when', 'skipIf', 'stopUnless') { if (Test-VCStepHas $s $n) { Test-VCStepConditionSpec (Get-VCStepRaw $s $n).Value "$w.$n" $p $known } }
        if (Test-VCStepHas $s 'timeoutSeconds') {
            $t = Get-VCStepField $s 'timeoutSeconds'
            if (Test-VCStepNumber $t) { if ([double]$t -lt 0 -or [double]$t -gt 900) { $p.Add("${w}: timeoutSeconds from 0 to 900") } }
            elseif (Test-VCStepObject $t) {
                foreach ($n in @(Get-VCStepMemberNames $t)) { if ($n -cnotin 'from', 'scale', 'add', 'min', 'max') { $p.Add("${w}: timeoutSeconds has no field '$n'") } }
                $r = ConvertFrom-VCStepRef ([string](Get-VCStepField $t 'from'))
                if (-not $r.Ok) { $p.Add("${w}: timeoutSeconds.from: " + $r.Why) }
                elseif ($r.Source -ceq 'snap' -and $known.Snaps -cnotcontains $r.Snap) { $p.Add("${w}: timeoutSeconds.from: snapshot '$($r.Snap)' is never taken") }
                foreach ($n in 'scale', 'add', 'min', 'max') { if ((Test-VCStepHas $t $n) -and -not (Test-VCStepNumber (Get-VCStepField $t $n))) { $p.Add("${w}: timeoutSeconds.$n must be a number") } }
                if (-not (Test-VCStepHas $t 'max') -or [double](Get-VCStepField $t 'max') -gt 900) { $p.Add("${w}: a computed timeoutSeconds needs max (at most 900)") }
            } else { $p.Add("${w}: timeoutSeconds is a number or { from, scale, add, min, max }") }
        }
        if ((Test-VCStepHas $s 'snapshotAs') -and [string](Get-VCStepField $s 'snapshotAs') -cnotmatch $script:VCStepNamePattern) { $p.Add("${w}: snapshotAs must be a name") }
        if ((Test-VCStepHas $s 'stopOnFail') -and (Get-VCStepField $s 'stopOnFail') -isnot [bool]) { $p.Add("${w}: stopOnFail must be true or false") }
        $index++
    }
    if ($loads -gt 1) { $p.Add('load appears more than once') }
    return @($p)
}
