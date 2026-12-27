# Tests for the step files of the visible check (if-steps/1): VisibleCheck.Steps.ps1 (validation, field paths, operators,
# references, the commit and pause helpers, the Hidden plan) and the shipped probes/scenarios/steps/*.steps.json. Pure: no
# game, no window, no input. PowerShell 5.1 and 7 compatible.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$folder = Join-Path $repo 'probes/visible-check'
$stepsDir = Join-Path $repo 'probes/scenarios/steps'
. (Join-Path $folder 'VisibleCheck.Verdicts.ps1')
. (Join-Path $folder 'VisibleCheck.Steps.ps1')

function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Read-Doc([string]$Name) { [IO.File]::ReadAllText((Join-Path $stepsDir $Name)) | ConvertFrom-Json }
function ConvertTo-Obj([string]$Json) { $Json | ConvertFrom-Json }
function Get-Problems($Doc) { @(Test-VCStepFile $Doc) }

# ---- the folder: ASCII only, no personal or machine paths, every step file valid ----
$files = @(Get-ChildItem -LiteralPath $stepsDir -File)
Assert-True ($files.Count -ge 3) 'step files not found'
foreach ($file in $files) {
    $bytes = [IO.File]::ReadAllBytes($file.FullName)
    Assert-True (@($bytes | Where-Object { $_ -gt 127 }).Count -eq 0) ('non-ASCII byte in ' + $file.Name)
    $text = [IO.File]::ReadAllText($file.FullName)
    Assert-True ($text -notmatch '(?i)[a-z]:\\users\\|[a-z]:/users/|/home/[a-z0-9._-]+/') ('personal path in ' + $file.Name)
    Assert-True ($text -notmatch '(?i)SteamLibrary|Program Files') ('machine path in ' + $file.Name)
    $null = $text | ConvertFrom-Json
}
foreach ($file in @($files | Where-Object { $_.Name -like '*.steps.json' })) {
    $p = @(Get-Problems (Read-Doc $file.Name))
    Assert-True ($p.Count -eq 0) ("{0} is not a valid step file: {1}" -f $file.Name, ($p -join '; '))
}
Assert-True (@(Get-Problems (New-VCLoadOnlySteps)).Count -eq 0) 'the built-in Hidden load check is a valid step file'
Write-Host 'PASS: the shipped step files are ASCII, path-free and valid.'

# ---- r01.steps.json is the R01 check: 15 counted steps in R01 order, the committing clicks, 30 units ----
$r01 = Read-Doc 'r01.steps.json'
$counted = @(Get-VCStepCountedIds $r01) + @('game-exit')
Assert-True (($counted -join ',') -ceq 'load,open-panel,trading-on,setup,bind-quarry,buy-quarry,haul,teleport-foundry,bind-foundry,sell-foundry,bid-recovers,wheel,trading-off,close-panel,game-exit') ('R01 counted steps: ' + ($counted -join ','))
Assert-True ($counted.Count -eq 15) "R01 counts 15 steps ($($counted.Count))"
$allIds = @($r01.steps | ForEach-Object { $_.id })
Assert-True (($allIds -join ',') -ceq 'load,open-panel,allow-untested,trading-on,setup,bind-quarry,buy-quarry,haul,teleport-foundry,bind-foundry,sell-foundry,bid-recovers,wheel,trading-off,untested-off,close-panel') ('R01 step order: ' + ($allIds -join ','))
Assert-True ([long]$r01.vars.units -eq [long]$script:VCTradeUnits) 'r01 trades the pinned VCTradeUnits'
$allowStep = @($r01.steps | Where-Object { $_.id -ceq 'allow-untested' })[0]
Assert-True ([string]$allowStep.when[0].path -ceq 'server.commandsPaused') 'allow-untested runs only when commands are paused'
Assert-True ([string](@($r01.steps | Where-Object { $_.id -ceq 'untested-off' })[0].when[0].ranStep) -ceq 'allow-untested') 'untested-off runs only after allow-untested ran'
$commits = @(foreach ($st in @($r01.steps)) { foreach ($a in @(Get-VCStepAllActions $st)) {
    if ([string](Get-VCStepField $a 'type') -ceq 'click' -and $null -ne (Get-VCStepField $a 'commit')) { [string]$st.id + ':' + (Get-VCStepField $a 'control') + '=' + (ConvertTo-VCCommit (Get-VCStepField $a 'commit')).Kind } } })
Assert-True (($commits -join ',') -ceq 'allow-untested:IfPanelAllowUntested=untested,trading-on:IfPanelExchangeTrading=trading,setup:IfPanelExchangeApplyBind=setup,trading-off:IfPanelExchangeTrading=trading,untested-off:IfPanelAllowUntested=untested') ('R01 committing clicks: ' + ($commits -join ','))
$trades = @(foreach ($st in @($r01.steps)) { foreach ($a in @(Get-VCStepAllActions $st)) { if ([string](Get-VCStepField $a 'type') -ceq 'trade') { "$($a.station)/$($a.side)/$($a.units)" } } })
Assert-True (($trades -join ',') -ceq 'quarry/Buy/$units,foundry/Sell/$units') ('R01 trades: ' + ($trades -join ','))
foreach ($st in @($r01.steps)) { foreach ($a in @(Get-VCStepAllActions $st)) {
    if ([string](Get-VCStepField $a 'type') -ceq 'click') { Assert-True (Test-VCClickName ([string]$a.control)) ('r01 clicks outside the allowlist: ' + $a.control) }
} }
Assert-True ((Expand-VCStepText 'Order / Buy / $units, $missing' (New-VCStepVars $r01)) -ceq 'Order / Buy / 30, $missing') 'titles expand known vars only'
Write-Host 'PASS: r01.steps.json is the 15-step R01 check with the same committing clicks.'

# ---- the Hidden plan: steps with input are skipped, the rest run ----
$plan = @(Get-VCStepPlan $r01 'Hidden')
Assert-True ((@($plan | Where-Object { $_.Run } | ForEach-Object { $_.Id }) -join ',') -ceq 'load,haul,teleport-foundry,bid-recovers') 'r01 in Hidden runs only the steps without input'
Assert-True (@($plan | Where-Object { -not $_.Run -and $_.Skip -cne 'input action in Hidden mode' }).Count -eq 0) 'a skipped step says why'
Assert-True (@(Get-VCStepPlan $r01 'Driven' | Where-Object { -not $_.Run }).Count -eq 0) 'Driven runs every step'
$smoke = Read-Doc 'haul-smoke.steps.json'
Assert-True (@(Get-VCStepPlan $smoke 'Hidden' | Where-Object { -not $_.Run }).Count -eq 0) 'haul-smoke needs no input'
foreach ($name in 'bound-depot-buy', 'bound-depot-overfill') {
    $panel = Read-Doc "$name.steps.json"
    Assert-True (@(Get-VCStepModeProblems $panel 'Hidden').Count -eq 0 -and @(Get-VCStepPlan $panel 'Hidden' | Where-Object { -not $_.Run }).Count -eq 0) "$name runs whole in Hidden mode"
    Assert-True (@(Get-VCStepModeProblems $panel 'Driven').Count -gt 0) "$name names panel requests a Driven run refuses"
    $planned = $false
    try { $null = Get-VCStepPlan $panel 'Driven'; $planned = $true } catch { Assert-True ($_.Exception.Message -clike '*only in the Hidden run*') "the Driven plan of $name says why" }
    Assert-True (-not $planned) "a Driven plan of $name is refused"
}
$doubles = @(Get-VCStepList (Read-Doc 'bound-depot-buy.steps.json') 'steps' | ForEach-Object { Get-VCStepAllActions $_ } |
    Where-Object { [string](Get-VCStepField $_ 'op') -ceq 'panel-double-click' })
Assert-True ($doubles.Count -eq 2) 'bound-depot-buy double-clicks Buy in one request'
$retry = @(Get-VCStepList (Read-Doc 'bound-depot-buy.steps.json') 'steps' | Where-Object { [string](Get-VCStepField $_ 'id') -ceq 'buy-new-price' })
Assert-True ($retry.Count -eq 1 -and ((Get-VCStepRaw $retry[0] 'when').Value | ConvertTo-Json -Compress) -clike '*IfPanelExchangePriceWarning*.visible*') 'Buy is pressed again only when the form shows the price warning'
Assert-True ((@($smoke.steps | ForEach-Object { $_.id }) -join ',') -ceq 'load,teleport-quarry-port,move-from-empty-port,teleport-foundry-port') 'haul-smoke steps'
$req = @(foreach ($st in @($smoke.steps)) { foreach ($a in @(Get-VCStepAllActions $st)) { if ($a.type -ceq 'request') { '{0}:{1}{2}{3}' -f $a.op, (Get-VCStepField $a 'target'), (Get-VCStepField $a 'from'), (Get-VCStepField $a 'to') } } })
Assert-True (($req -join ',') -ceq 'teleport:IF-VR-QP,move-items:IF-VR-QPIF-VR-FP,teleport:IF-VR-FP') ('haul-smoke requests: ' + ($req -join ','))
foreach ($t in 'chord', 'click', 'tab', 'select', 'quantity', 'digits', 'wheel', 'bind', 'trade') {
    $doc = ConvertTo-Obj ('{"schema":"if-steps/1","name":"x","steps":[{"id":"load","title":"t","actions":[{"type":"load"}]},{"id":"s","title":"t","actions":[{"type":"group","actions":[{"type":"' + $t + '"}]}]}]}')
    Assert-True (-not (@(Get-VCStepPlan $doc 'Hidden'))[1].Run) "Hidden skips a step with a nested $t action"
}
Assert-True ((Test-VCStepNeedsInput (ConvertTo-Obj '{"actions":[{"type":"request","op":"haul","units":1},{"type":"wait","seconds":1},{"type":"snapshot","as":"a"}]}')) -eq $false) 'request, wait and snapshot need no input'
Write-Host 'PASS: Hidden runs only load, request, wait and snapshot steps.'

# ---- Hidden judges at least one step ----
$jdoc = ConvertTo-Obj '{"schema":"if-steps/1","name":"j","steps":[{"id":"load","title":"t","actions":[{"type":"load"}],"pass":[{"verdict":"Usable"}]},{"id":"nopass","title":"t","actions":[{"type":"wait","seconds":1}]},{"id":"gated","title":"t","actions":[],"when":[{"ranStep":"load"}],"pass":[{"verdict":"Usable"}]}]}'
$jplan = @(Get-VCStepPlan $jdoc 'Hidden')
Assert-True ((Get-VCStepJudgedCount $jplan @{ load = $true }) -eq 1 -and (Get-VCStepJudgedCount $jplan @{ load = $true; gated = $true }) -eq 2) 'a step that ran with pass conditions is judged'
Assert-True ((Get-VCStepJudgedCount $jplan @{ nopass = $true }) -eq 0) 'a step without pass conditions judges nothing'
Assert-True ((Get-VCStepJudgedCount $jplan @{}) -eq 0) 'steps skipped by when / skipIf (never ran) judge nothing'
Assert-True ((Get-VCStepJudgedCount @(Get-VCStepPlan $r01 'Hidden') @{}) -eq 0) 'nothing ran: nothing judged'
Assert-True ((Get-VCStepJudgedCount @(Get-VCStepPlan $r01 'Hidden') @{ load = $true; 'open-panel' = $true }) -eq 1) 'an input step skipped in Hidden is never judged (open-panel), load is'
Write-Host 'PASS: the Hidden judged-step count.'

# ---- validation: the bad cases ----
function New-Doc([string]$StepsJson, [string]$Vars = '{}') {
    ConvertTo-Obj ('{"schema":"if-steps/1","name":"bad","vars":' + $Vars + ',"steps":[{"id":"load","title":"load","actions":[{"type":"load"}]},' + $StepsJson + ']}')
}
function Assert-Refused([string]$StepsJson, [string]$Expect, [string]$Vars = '{}') {
    $p = @(Get-Problems (New-Doc $StepsJson $Vars))
    Assert-True (@($p | Where-Object { ([string]$_).Contains($Expect) }).Count -ge 1) ("expected a problem like '$Expect' for $StepsJson, got: " + ($p -join ' | '))
}
Assert-True (@(Get-Problems (New-Doc '{"id":"ok","title":"t","actions":[{"type":"wait","seconds":1}]}')).Count -eq 0) 'a minimal file is valid'
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"press"}]}' "unknown action 'press'"
# Enter, Up and Down would press or move whatever holds the focus (after a committing click: that button): combo-only.
foreach ($k in @('["Enter"]', '["Up"]', '["Down"]')) {
    Assert-Refused ('{"id":"a","title":"t","actions":[{"type":"chord","keys":' + $k + '}]}') 'is sent only inside an open combo'
}
Assert-True (@(Get-Problems (New-Doc '{"id":"ok","title":"t","actions":[{"type":"chord","keys":["Ctrl","Shift","I"]}]}')).Count -eq 0) 'the panel chord stays allowed'
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"click","control":"IfLedgerAdvance"}]}' "'IfLedgerAdvance' is not an allowlisted control"
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"click","control":"IfLedgerInitialize"}]}' 'not an allowlisted control'
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"request","op":"explode"}]}' "unknown request op 'explode'"
Assert-Refused '{"id":"a","title":"t","actions":[],"pass":[{"path":"server.tick","op":"approx","value":1}]}' "unknown operator 'approx'"
# An empty condition list would pass without judging anything.
foreach ($n in @('pass', 'when', 'skipIf', 'stopUnless')) {
    Assert-Refused ('{"id":"a","title":"t","actions":[{"type":"wait","seconds":1}],"' + $n + '":[]}') ("a.${n}: $n is an empty list")
}
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"wait","seconds":1,"until":[]}]}' 'until is an empty list'
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"wait","seconds":1,"unless":[]}]}' 'unless is an empty list'
Assert-Refused '{"id":"a","title":"t","actions":[],"pass":[{"path":"server.x","op":"absent","value":true}]}' 'absent takes no value'
Assert-True (@(Get-Problems (New-Doc '{"id":"ok","title":"t","actions":[],"pass":[{"path":"server.x","op":"absent"}]}')).Count -eq 0) 'absent is a valid operator'
Assert-Refused '{"id":"a","title":"t","actions":[],"pass":[{"verdict":"Magic"}]}' "unknown verdict 'Magic'"
Assert-Refused '{"id":"a","title":"t","actions":[],"pass":[{"verdict":"Bind"}]}' "verdict Bind needs 'station'"
Assert-Refused '{"id":"a","title":"t","actions":[],"pass":[{"verdict":"Bind","station":"moon"}]}' "unknown station 'moon'"
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"wait","seconds":1,"bogus":1}]}' "action wait has no field 'bogus'"
Assert-Refused '{"id":"a","title":"t","bogus":1,"actions":[]}' "unknown step field 'bogus'"
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"click","control":"IfPanelExchangeTrading"}]}' 'commits: it needs commit'
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"click","control":"IfPanelExchangeTrading","commit":{"kind":"setup"}}]}' "not 'setup'"
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"click","control":"IfPanelExchangeTrading","commit":{"kind":"trading"}}]}' 'needs expected true or false'
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"click","control":"IfPanelExchangeBind","commit":{"kind":"trading","expected":true}}]}' 'does not commit'
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"click","control":"IfPanelExchangeConfirm"}]}' 'clicked only by the trade action'
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"chord","keys":["Alt","F4"]}]}' 'keys must be one of the chords'
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"tab","header":"Secrets"}]}' "unknown tab 'Secrets'"
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"select","control":"IfPanelExchangeSide","item":"Buy","index":1}]}' 'exactly one of item, index and nearest'
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"wheel","notches":0}]}' 'notches must not be 0'
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"request","op":"teleport"}]}' 'request teleport needs target'
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"request","op":"teleport","target":"C:Windows"}]}' 'debug name'
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"request","op":"haul","units":1,"target":"IF-VR-QP"}]}' 'request haul takes no target'
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"request","op":"move-items","from":"IF-VR-QP","to":"IF-VR-FP"}]}' 'request move-items needs units'
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"load"}]}' 'load is only the first action of the first step'
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"trade","station":"quarry","prefix":"Q","side":"Buy","units":"$nope"}]}' 'unknown variable $nope'
Assert-Refused '{"id":"a","title":"t","actions":[],"pass":[{"verdict":"Wheel","direction":1,"from":"snap:never"}]}' 'from must be before or snap'
Assert-Refused '{"id":"a","title":"t","actions":[],"pass":[{"path":"server.x","op":"gt","value":{"ref":"snap:never:server.x"}}]}' "snapshot 'never' is never taken"
Assert-Refused '{"id":"a","title":"t","actions":[],"when":[{"ranStep":"ghost"}]}' "no step 'ghost'"
Assert-Refused '{"id":"a","title":"t","actions":[],"pass":[{"path":"server..x","op":"eq","value":1}]}' 'bad path syntax'
Assert-Refused '{"id":"a","title":"t","actions":[],"pass":[{"path":"server.x","op":"range","value":[1]}]}' 'range takes [min, max]'
Assert-Refused '{"id":"a","title":"t","actions":[],"pass":[{"path":"server.x","op":"eq","value":1,"cmp":"ge"}]}' 'only with delta'
Assert-Refused '{"id":"a","title":"t","actions":[],"timeoutSeconds":{"from":"snap:never:server.periodMs","max":10}}' "snapshot 'never' is never taken"
Assert-Refused '{"id":"a","title":"t","actions":[],"timeoutSeconds":{"from":"now:server.periodMs"}}' 'needs max'
Assert-Refused '{"id":"a","title":"t","actions":[]},{"id":"a","title":"t","actions":[]}' "duplicate id 'a'"
Assert-Refused '{"id":"A b","title":"t","actions":[]}' 'id must match'
Assert-Refused '{"id":"a","title":"t","action":{"type":"wait","seconds":1},"actions":[]}' 'exactly one of action and actions'
Assert-Refused '{"id":"a","title":"t","actions":[]}' "bad or reserved variable name 'requestSeq'" '{"requestSeq":1}'
Assert-True (@(Get-Problems (ConvertTo-Obj '{"schema":"if-steps/2","name":"x","steps":[{"id":"a","title":"t","actions":[{"type":"load"}]}]}')) -ccontains 'schema must be if-steps/1') 'the schema name is checked'
Assert-True (@(Get-Problems (ConvertTo-Obj '{"schema":"if-steps/1","name":"x","steps":[{"id":"a","title":"t","actions":[{"type":"wait","seconds":1}]}]}')) -like '*first action must be load*').Count -eq 1 'the first step starts with load'
Assert-True (@(Get-Problems (ConvertTo-Obj '{"schema":"if-steps/1","name":"x","extra":1,"steps":[{"id":"a","title":"t","actions":[{"type":"load"}]}]}')) -ccontains "unknown top-level field 'extra'") 'unknown top-level fields are refused'
Write-Host 'PASS: validation refuses unknown actions, controls, ops, operators, fields, refs and bad commits.'

# ---- field paths ----
$st = ConvertTo-Obj '{"server":{"tick":3,"none":null,"list":[10,20,30],"stations":[{"id":"quarry","bid":9.5},{"id":"foundry","bid":21.9}],"entities":{"IF-VR-QP":{"ore":0,"box":[1,2,3,4]}},"flags":[{"on":true,"n":"a"},{"on":false,"n":"b"}]},"ui":{"controls":[{"name":"IfPanelAllowUntested","checked":false}]}}'
function Get-PathValue([string]$Path) { $r = Resolve-VCFieldPath $st $Path; if (-not $r.Found) { return '<missing>' }; return $r.Value }
Assert-True ((Get-PathValue 'server.tick') -eq 3) 'a dotted path'
Assert-True ((Get-PathValue 'server.list[1]') -eq 20 -and (Get-PathValue 'server.list[-1]') -eq 30) 'indexes, negative from the end'
Assert-True ((Get-PathValue 'server.stations[id=foundry].bid') -eq 21.9) 'a [key=value] selector'
Assert-True ((Get-PathValue "server.stations[id='quarry'].bid") -eq 9.5) "a [key='value'] selector"
Assert-True ((Get-PathValue 'server.entities.IF-VR-QP.ore') -eq 0 -and (Get-PathValue "server.entities['IF-VR-QP'].ore") -eq 0) 'debug names, dotted or quoted'
Assert-True ((Get-PathValue 'server.flags[on=false].n') -ceq 'b') 'a boolean selector'
Assert-True ((Get-PathValue 'ui.controls[name=IfPanelAllowUntested].checked') -eq $false) 'a control by name'
$r = Resolve-VCFieldPath $st 'server.none'
Assert-True ($r.Found -and $null -eq $r.Value) 'a present null member is found'
foreach ($missing in 'server.nope', 'server.list[3]', 'server.list[-4]', 'server.stations[id=moon].bid', 'server.tick.deeper', 'server.none.x', 'server.tick[0]') {
    Assert-True (-not (Resolve-VCFieldPath $st $missing).Found) "missing: $missing"
}
$arr = (Resolve-VCFieldPath $st 'server.entities.IF-VR-QP.box').Value
Assert-True ($arr -is [System.Collections.IList] -and @($arr).Count -eq 4) 'a list value stays a list'
foreach ($bad in 'server..x', '.server', 'server[x]', 'server x', '', "server['']") { Assert-True (-not (Test-VCFieldPath $bad)) "bad path refused: '$bad'" }
Write-Host 'PASS: field paths resolve members, indexes, selectors and debug names.'

# ---- every operator, values, references ----
$before = ConvertTo-Obj '{"server":{"ore":10,"bid":20.0,"tick":4,"name":"Q","on":true,"period":60000}}'
$now = ConvertTo-Obj '{"server":{"ore":40,"bid":19.0,"tick":5,"name":"Q","on":true,"period":60000,"none":null}}'
$snapTop = ConvertTo-Obj '{"server":{"ore":25}}'
$ctx = @{ State = $now; Before = $before; Snaps = @{ top = $snapTop }; Vars = @{ units = 30; name = 'Q'; requestSeq = [long]2 }; Ran = @{ load = $true } }
function Test-One([string]$CondJson) { (Test-VCConditions @(ConvertTo-Obj $CondJson) $ctx).Pass }
$cases = @(
    @('{"path":"server.ore","op":"eq","value":40}', $true), @('{"path":"server.ore","op":"eq","value":41}', $false),
    @('{"path":"server.bid","op":"eq","value":19.0005}', $true), @('{"path":"server.bid","op":"eq","value":19.1,"tolerance":0.2}', $true),
    @('{"path":"server.name","op":"eq","value":"Q"}', $true), @('{"path":"server.name","op":"eq","value":"q"}', $false),
    @('{"path":"server.on","op":"eq","value":true}', $true), @('{"path":"server.on","op":"eq","value":1}', $false),
    @('{"path":"server.none","op":"eq","value":null}', $true), @('{"path":"server.ore","op":"eq","value":null}', $false),
    @('{"path":"server.ore","op":"ne","value":41}', $true), @('{"path":"server.none","op":"ne","value":null}', $false),
    @('{"path":"server.ore","op":"gt","value":39}', $true), @('{"path":"server.ore","op":"gt","value":40}', $false),
    @('{"path":"server.ore","op":"ge","value":40}', $true), @('{"path":"server.ore","op":"ge","value":41}', $false),
    @('{"path":"server.ore","op":"lt","value":41}', $true), @('{"path":"server.ore","op":"lt","value":40}', $false),
    @('{"path":"server.ore","op":"le","value":40}', $true), @('{"path":"server.ore","op":"le","value":39}', $false),
    @('{"path":"server.name","op":"gt","value":1}', $false), @('{"path":"server.nope","op":"lt","value":1}', $false),
    @('{"path":"server.name","op":"in","value":["P","Q"]}', $true), @('{"path":"server.name","op":"in","value":["P","R"]}', $false),
    @('{"path":"server.ore","op":"range","value":[40,50]}', $true), @('{"path":"server.ore","op":"range","value":[41,50]}', $false),
    @('{"path":"server.ore","op":"delta","value":30}', $true), @('{"path":"server.ore","op":"delta","value":29}', $false),
    @('{"path":"server.ore","op":"delta","value":15,"from":"snap:top"}', $true), @('{"path":"server.bid","op":"delta","value":0,"cmp":"lt"}', $true),
    @('{"path":"server.tick","op":"delta","value":1,"cmp":"ge"}', $true), @('{"path":"server.name","op":"delta","value":0}', $false),
    @('{"path":"server.ore","op":"delta","value":0,"from":"snap:absent"}', $false),
    @('{"path":"server.ore","op":"exists"}', $true), @('{"path":"server.nope","op":"exists"}', $false),
    @('{"path":"server.none","op":"exists"}', $false), @('{"path":"server.nope","op":"exists","value":false}', $true),
    @('{"path":"server.nope","op":"ne","value":5}', $false), @('{"path":"server.nope","op":"eq","value":null}', $false),
    @('{"path":"server.nope","op":"in","value":[null]}', $false), @('{"path":"server.nope","op":"range","value":[0,9]}', $false),
    @('{"path":"server.nope","op":"absent"}', $true), @('{"path":"server.ore","op":"absent"}', $false),
    @('{"path":"server.none","op":"absent"}', $false), @('{"path":"server.none","op":"in","value":[null]}', $true),
    @('{"path":"server.ore","op":"eq","value":{"var":"units","offset":10}}', $true), @('{"path":"server.ore","op":"delta","value":"$units"}', $true),
    @('{"path":"server.name","op":"eq","value":"$name"}', $true), @('{"path":"server.ore","op":"eq","value":"$ghost"}', $false),
    @('{"path":"server.ore","op":"eq","value":{"ref":"before:server.ore","scale":4}}', $true),
    @('{"path":"server.ore","op":"gt","value":{"ref":"now:server.bid","offset":20}}', $true),
    @('{"path":"server.ore","op":"eq","value":{"ref":"snap:top:server.ore","offset":15}}', $true),
    @('{"path":"server.ore","op":"eq","value":{"ref":"before:server.ore","scale":-4,"neg":true}}', $true),
    @('{"path":"server.ore","op":"eq","value":{"ref":"before:server.nope"}}', $false),
    @('{"path":"server.ore","op":"in","value":[{"var":"units"},{"ref":"before:server.ore","scale":4}]}', $true),
    @('{"ranStep":"load"}', $true), @('{"ranStep":"other"}', $false)
)
foreach ($c in $cases) { Assert-True ((Test-One $c[0]) -eq $c[1]) ("operator case {0} should be {1}" -f $c[0], $c[1]) }
$noBefore = $ctx.Clone(); $noBefore.Before = $null
Assert-True (-not (Test-VCConditions @(ConvertTo-Obj '{"path":"server.ore","op":"delta","value":30}') $noBefore).Pass) 'delta without a before state fails'
Assert-True ((Test-VCConditions $null $ctx).Pass -and (Test-VCConditions @() $ctx).Pass) 'no conditions pass'
$two = Test-VCConditions @((ConvertTo-Obj '{"path":"server.ore","op":"eq","value":40}'), (ConvertTo-Obj '{"path":"server.tick","op":"eq","value":9,"what":"the tick"}')) $ctx
Assert-True (-not $two.Pass -and $two.Detail.Contains('server.ore eq 40 (actual 40)') -and $two.Detail.Contains('the tick eq 9 (actual 5)')) ('all conditions must hold, each detailed: ' + $two.Detail)
Assert-True ((Resolve-VCStepValue '$units' $ctx).Value -eq 30 -and (Resolve-VCStepValue 'plain' $ctx).Value -ceq 'plain') 'vars and literals'
Assert-True (-not (Resolve-VCStepValue (ConvertTo-Obj '{"ref":"before:server.name","scale":2}') $ctx).Ok) 'scale needs a number'
Assert-True (-not (ConvertFrom-VCStepRef 'later:server.x').Ok -and -not (ConvertFrom-VCStepRef 'snap::server.x').Ok -and (ConvertFrom-VCStepRef 'snap:a-b:server.x').Ok) 'reference syntax'
Write-Host 'PASS: every operator, var, before/now/snap reference, scale, offset and neg.'

# ---- named verdicts through conditions ----
$vs = ConvertTo-Obj ('{"schema":"if-visible-state/1","seq":3,"server":{"lastRequestSeq":2,"lastRequest":{"seq":2,"op":"teleport-foundry"},"tradingOptIn":true,"foundryPort":{"fromCharacterMeters":3.0}},' +
    '"ui":{"panel":"Open","topLevel":true,"controls":[{"name":"IfPanelExchangeTrading","checked":true},{"name":"IfPanelExchangeSetUp","visible":true,"enabled":true,"box":[1,2,3,4]}]}}')
$vctx = @{ State = $vs; Before = $null; Snaps = @{}; Vars = @{ requestSeq = [long]2 }; Ran = @{}; SettingsTrading = { $true } }
Assert-True (Test-VCConditions @(ConvertTo-Obj '{"verdict":"Usable"}') $vctx).Pass 'Usable'
Assert-True (Test-VCConditions @(ConvertTo-Obj '{"verdict":"Panel","open":true}') $vctx).Pass 'Panel'
Assert-True (Test-VCConditions @(ConvertTo-Obj '{"verdict":"Trading","expected":true}') $vctx).Pass 'Trading reads settings.json through the script block'
Assert-True (-not (Test-VCConditions @(ConvertTo-Obj '{"verdict":"Trading","expected":false}') $vctx).Pass) 'Trading off fails here'
Assert-True (Test-VCConditions @(ConvertTo-Obj '{"verdict":"NearPort","station":"foundry"}') $vctx).Pass 'NearPort uses the last request seq'
Assert-True (Test-VCConditions @(ConvertTo-Obj '{"verdict":"Clickable","control":"IfPanelExchangeSetUp"}') $vctx).Pass 'Clickable'
Assert-True (-not (Test-VCConditions @(ConvertTo-Obj '{"verdict":"Clickable","control":"IfPanelExchangeConfirm"}') $vctx).Pass) 'a missing control is not clickable'
$miss = Test-VCConditions @(ConvertTo-Obj '{"verdict":"BidRecovery","station":"foundry","from":"snap:afterSell"}') $vctx
Assert-True (-not $miss.Pass -and $miss.Detail.Contains('snapshot afterSell missing')) ('a verdict without its snapshot fails cleanly: ' + $miss.Detail)
Write-Host 'PASS: named verdicts run through the step conditions.'

# ---- step helpers: before, timeouts, commits, pauses ----
$byId = @{}; foreach ($s in @($r01.steps)) { $byId[[string]$s.id] = $s }
Assert-True (Test-VCStepUsesBefore $byId['haul']) 'haul compares with the state before it'
Assert-True (-not (Test-VCStepUsesBefore $byId['load']) -and -not (Test-VCStepUsesBefore $byId['bid-recovers'])) 'load and bid-recovers need no before state'
Assert-True (Test-VCStepUsesBefore @($smoke.steps)[2]) 'a delta needs the before state'
$tctx = @{ State = $null; Before = $null; Snaps = @{ afterSell = (ConvertTo-Obj '{"server":{"periodMs":60000}}') }; Vars = @{}; Ran = @{} }
Assert-True ((Get-VCStepTimeout $byId['bid-recovers'] $tctx) -eq 150) 'bid-recovers waits 2 periods + 30 s'
$tctx.Snaps.afterSell = ConvertTo-Obj '{"server":{"periodMs":600000}}'
Assert-True ((Get-VCStepTimeout $byId['bid-recovers'] $tctx) -eq 400) 'at most 400 s'
$tctx.Snaps.afterSell = ConvertTo-Obj '{"server":{"periodMs":1000}}'
Assert-True ((Get-VCStepTimeout $byId['bid-recovers'] $tctx) -eq 60) 'at least 60 s'
$tctx.Snaps = @{}
Assert-True ((Get-VCStepTimeout $byId['bid-recovers'] $tctx) -eq 0) 'no snapshot: judge at once'
Assert-True ((Get-VCStepTimeout $byId['open-panel'] $tctx) -eq 15 -and (Get-VCStepTimeout $byId['haul'] $tctx) -eq 0) 'fixed timeouts'
$cm = ConvertTo-VCCommit (ConvertTo-Obj '{"kind":"trading","expected":false}')
Assert-True ($cm.Kind -ceq 'trading' -and $cm.Expected -eq $false -and -not $cm.ContainsKey('Station')) 'a trading commit'
$cm = ConvertTo-VCCommit (ConvertTo-Obj '{"kind":"bind","station":"foundry","both":true}')
Assert-True ($cm.Kind -ceq 'bind' -and $cm.Station -ceq 'foundry' -and $cm.Both -eq $true) 'a bind commit'
Assert-True ($null -eq (ConvertTo-VCCommit $null)) 'no commit'
# The redo/resume rule (Invoke-R01Step): a commit always resumes; without one a step is redone at most 3 times.
Assert-True ((Get-VCPauseOutcome @{ Kind = 'setup' } 0) -ceq 'resume') 'a pause after a commit resumes'
Assert-True ((Get-VCPauseOutcome @{ Kind = 'receipt' } 3 3) -ceq 'resume') 'even after redos, a commit resumes and never redoes'
Assert-True ((Get-VCPauseOutcome @{ Kind = 'request'; Seq = 4; Op = 'move-items' } 0) -ceq 'resume') 'a pause after a world-changing request resumes and never resends it'
Assert-True ((@($script:VCStepCommittingRequestOps | Sort-Object) -join ',') -ceq (@($script:VCStepRequestOps | Where-Object { $_ -cnotin 'dump-port-facts', 'panel-open', 'panel-tab', 'panel-set' } | Sort-Object) -join ',')) 'every request op that can change the world commits (panel-click may trade; the read-only dump and the form-only panel ops do not)'
Assert-True ($script:VCStepRequestOps -ccontains 'dump-port-facts' -and $script:VCStepCommittingRequestOps -cnotcontains 'dump-port-facts') 'dump-port-facts is a read-only request: allowed, never a commit'
Assert-True (@($script:VCStepActionFields['request']) -cnotcontains 'commit') 'a step file cannot say whether a request commits'
Assert-Refused '{"id":"a","title":"t","actions":[{"type":"request","op":"haul","units":1,"commit":{"kind":"bind"}}]}' "action request has no field 'commit'"
Assert-True ((Get-VCPauseOutcome $null 0) -ceq 'redo' -and (Get-VCPauseOutcome $null 2 3) -ceq 'redo') 'a pause before any commit redoes'
Assert-True ((Get-VCPauseOutcome $null 3 3) -ceq 'fail') 'paused too often fails'
Write-Host 'PASS: before states, computed timeouts, commits and the redo/resume rule.'

# ---- the schema matches the engine ----
$schema = [IO.File]::ReadAllText((Join-Path $stepsDir 'steps.schema.json')) | ConvertFrom-Json
Assert-True ($schema.'$schema' -ceq 'https://json-schema.org/draft/2020-12/schema') 'the schema is draft 2020-12'
Assert-True ($schema.properties.schema.const -ceq $script:VCStepSchema) 'the schema names if-steps/1'
$schemaActions = @($schema.'$defs'.action.oneOf | ForEach-Object { $_.properties.type.const })
Assert-True ((@($schemaActions | Sort-Object) -join ',') -ceq (@($script:VCStepActionFields.Keys | Sort-Object) -join ',')) ('schema actions match the engine: ' + ($schemaActions -join ','))
foreach ($branch in @($schema.'$defs'.action.oneOf)) {
    $t = $branch.properties.type.const
    $fields = @($branch.properties.PSObject.Properties.Name | Where-Object { $_ -cne 'type' })
    Assert-True ((@($fields | Sort-Object) -join ',') -ceq (@($script:VCStepActionFields[$t] | Sort-Object) -join ',')) "schema fields of $t match the engine"
}
$reqBranch = @($schema.'$defs'.action.oneOf | Where-Object { $_.properties.type.const -ceq 'request' })[0]
Assert-True ((@($reqBranch.properties.op.enum | Sort-Object) -join ',') -ceq (@($script:VCStepRequestOps | Sort-Object) -join ',')) 'schema request ops match the engine'
Assert-True ((@($schema.'$defs'.comparison.properties.op.enum | Sort-Object) -join ',') -ceq (@($script:VCStepOps | Sort-Object) -join ',')) 'schema operators match the engine'
Assert-True ((@($schema.'$defs'.verdict.properties.verdict.enum | Sort-Object) -join ',') -ceq (@($script:VCStepVerdicts.Keys | Sort-Object) -join ',')) 'schema verdicts match the engine'
Assert-True ((@($schema.'$defs'.step.properties.PSObject.Properties.Name | Sort-Object) -join ',') -ceq (@($script:VCStepStepFields | Sort-Object) -join ',')) 'schema step fields match the engine'
Assert-True ($schema.'$defs'.path.pattern -ceq $script:VCStepPathPattern) 'schema path pattern matches the engine'
Write-Host 'PASS: steps.schema.json matches the engine.'
