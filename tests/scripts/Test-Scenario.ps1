# Tests for the generic scenario tooling (probes/scenarios, scripts/SE2.Scenario.ps1): every checked-in scenario compiles,
# the compiled plans keep the VisibleSeed and FlightSeed names and build order, bad scenarios are refused, and the generic
# gates pass a clean synthetic verify record and fail each broken one. No game. PowerShell 5.1 and 7 compatible.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.Scenario.ps1')
$dir = Join-Path $repo 'probes/scenarios'

function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw "FAIL: $Message" } }
function Assert-Refused([string]$Json, [string]$Reason, $Library) {
    $refused = $null
    try { $null = ConvertTo-SE2Scenario ($Json | ConvertFrom-Json) $Library } catch { $refused = $_.Exception.Message }
    Assert-True ($null -ne $refused) "the scenario must be refused ($Reason)"
    Assert-True ($refused -like "Scenario refused:*$Reason*") "refused for the wrong reason: '$refused' (wanted '$Reason')"
}

# ---- the library and every checked-in scenario compile ----
$library = Get-SE2ScenarioLibrary $dir
Assert-True (@($library.templates.Keys) -contains 'atmo-hauler' -and @($library.templates.Keys) -contains 'ion-hauler') 'both ship templates load'
Assert-True ($library.blocks['Cargo150'] -ceq 'a17bf3a3-8ffc-4543-925e-3c59ffb18c1b') 'the block library maps names to prefab ids'
$files = @(Get-ChildItem -LiteralPath $dir -Filter '*.json' -File | Where-Object { $_.Name -notin @('blocks.json', 'scenario.schema.json') })
Assert-True ($files.Count -ge 3) 'at least the visible-seed, flight-seed and example scenarios'
$compiled = @{}
foreach ($file in $files) {
    $scenario = Read-SE2Scenario $file.FullName $library
    Assert-True ($scenario.name -ceq $file.BaseName) "$($file.Name): the scenario name is its file name"
    $json = ConvertTo-SE2ScenarioPlanJson $scenario
    $plan = $json | ConvertFrom-Json
    Assert-True ($plan.schema -ceq 'if-scenario-plan/1') "$($file.Name): plan schema"
    foreach ($entity in @($plan.entities)) {
        foreach ($member in @('name', 'kind', 'anchor', 'right', 'up', 'forward', 'surface', 'lift', 'level', 'facing', 'motion', 'dampeners', 'dropMargin', 'owned', 'isolated', 'dock', 'blocks')) {
            Assert-True ($null -ne $entity.PSObject.Properties[$member]) "$($file.Name): entity $($entity.name) carries $member"
        }
    }
    $compiled[$scenario.name] = $scenario
}
Write-Host "PASS: the block library, both templates and $($files.Count) scenario files compile."

# ---- the VisibleSeed and FlightSeed ports keep the spikes' names, geometry and build order ----
$visible = $compiled['visible-seed']
Assert-True ($visible.prefix -ceq 'IF-VR-' -and $visible.world -ceq 'SurvivalNOFTUE') 'visible-seed: the visible check''s prefix and the planet'
Assert-True ((@($visible.entities | ForEach-Object { $_.name + '/' + $_.blocks[0].name }) -join ',') -ceq 'Q/QP,F/FP') 'visible-seed: the two ports'
Assert-True ($visible.entities[0].right -eq -8 -and $visible.entities[0].surface -and $null -eq $visible.entities[0].anchor) 'visible-seed: the quarry 8 m to the character''s left, on the surface'
Assert-True ($visible.entities[1].anchor -ceq 'Q' -and $visible.entities[1].forward -eq 2300 -and $visible.entities[1].lift -eq -0.15) 'visible-seed: the foundry 2.3 km ahead, 0.15 m down'
Assert-True ($visible.character.anchor -ceq 'Q' -and $visible.character.right -eq -3 -and $visible.character.up -eq 1.5) 'visible-seed: the character beside the quarry'
Assert-True ($visible.ledger.active -and -not $visible.ledger.exchange -and -not $visible.ledger.trading) 'visible-seed: Active, no Exchange, trading off'
$flight = $compiled['flight-seed']
Assert-True ((@($flight.entities | ForEach-Object { $_.name }) -join ',') -ceq 'Q,F,S,QD,FD') 'flight-seed: the ship before the pads that level with it'
$ship = $flight.entities[2]
Assert-True ((@($ship.blocks | ForEach-Object { $_.name }) -join ',') -ceq 'SC,SK,SP,SB1,SB2,SG,STU,STD,STF,STB,STL,STR') 'flight-seed: the B1 ship''s block names and order'
Assert-True ($ship.motion -ceq 'dynamic' -and $ship.dampeners -eq $false -and $ship.owned -and $ship.dropMargin -eq 0.5 -and $ship.right -eq 40) 'flight-seed: dynamic, dampeners off, owned, 40 m from the quarry'
Assert-True ((@($ship.blocks | Where-Object { $_.role -ceq 'thruster' } | ForEach-Object { $_.thrust }) -join ',') -ceq 'Up,Down,Forward,Backward,Left,Right') 'flight-seed: thrust on all six axes'
Assert-True ((@($ship.blocks[1].cell) -join ',') -ceq '0,0,-5') 'flight-seed: the connector at W3''s cell'
Assert-True ($flight.entities[3].level -ceq 'S' -and $flight.entities[3].facing -ceq 'right' -and $flight.entities[3].blocks[0].name -ceq 'QDK') 'flight-seed: the quarry pad level with the ship'
$depot = $compiled['space-depot']
Assert-True ($depot.world -ceq 'EmptyWorld' -and -not $depot.entities[0].surface) 'space-depot: empty space, no surface placement'
Assert-True ($depot.ledger.exchange -and $depot.ledger.trading -and @($depot.ledger.bindings).Count -eq 0 -and -not @($depot.entities | Where-Object { $_.isolated }).Count) 'space-depot: Exchange and trading, no binding and no isolated station (nothing anchors a station in empty space)'
Assert-True ($depot.character.seat -ceq 'HP' -and @($depot.inventory).Count -eq 1 -and $depot.inventory[0].units -eq 60) 'space-depot: seated, one inventory seed'
Assert-True ((@($depot.entities | Where-Object { $_.kind -ceq 'ship' } | ForEach-Object { $_.template }) -join ',') -ceq 'ion-hauler,ion-hauler') 'space-depot: two ion haulers'
$bound = $compiled['bound-depot']
Assert-True ($bound.world -ceq 'SurvivalNOFTUE' -and $bound.entities[0].surface -and $bound.entities[0].isolated) 'bound-depot: on the planet, the quarry station isolated'
Assert-True ($bound.ledger.exchange -and $bound.ledger.trading -and @($bound.ledger.bindings).Count -eq 1 -and $bound.ledger.bindings[0]['block'] -ceq 'AP' -and $bound.settleSeconds -ge 65) 'bound-depot: Exchange, trading, the quarry port bound after the settle window'
Assert-True ($bound.character.seat -ceq 'SP' -and @($bound.inventory).Count -eq 1) 'bound-depot: seated, one inventory seed'
$linkedBind = $compiled['crate-linked-tube-bind']
$linkedStation = @($linkedBind.entities | Where-Object { $_.name -ceq 'B' })[0]
Assert-True ($linkedBind.ledger.bindings[0]['block'] -ceq 'BP' -and @($linkedStation.blocks | ForEach-Object { $_.name }) -ccontains 'BS' -and -not $linkedStation.isolated) 'crate-linked-tube-bind: the quarry is bound to the linked crate'
$rebind = $compiled['rebind-paused-port']
Assert-True ((@($rebind.ledger.bindings | ForEach-Object { $_['station'] + '=' + $_['block'] }) -join ',') -ceq 'quarry=BP,quarry=AP') 'rebind-paused-port: the linked crate first, then the unlinked one'
Assert-True (-not @($rebind.inventory | Where-Object { $_.block -ceq 'BP' }).Count) 'rebind-paused-port: the port it leaves is empty'
$docked = $compiled['crate-docked-ship-bind']
$dockA = $docked.entities[0]; $dockS = $docked.entities[1]
Assert-True ($docked.ledger.bindings[0]['block'] -ceq 'AP' -and $dockA.blocks[1].name -ceq 'AK' -and $dockA.blocks[1].role -ceq 'connector' -and (@($dockA.blocks[1].cell) -join ',') -ceq '0,0,-5') 'crate-docked-ship-bind: the quarry on the crate, a connector at W3''s linked cell'
Assert-True ($dockS.dock -ceq 'AK' -and $dockS.motion -ceq 'dynamic' -and -not $dockS.surface -and (@($dockS.blocks | ForEach-Object { $_.name }) -join ',') -ceq 'SC,SK') 'crate-docked-ship-bind: a barge docked there, placed by the dock and not by the ground'
Assert-True (($docked.plan.entities[1].dock) -ceq 'AK' -and $null -eq $docked.plan.entities[0].dock) 'the plan carries the dock'
$undock = $compiled['undock-then-trade']
Assert-True ((@($undock.entities[0].blocks[1].cell) -join ',') -ceq '0,6,-1' -and $undock.entities[1].blocks[1].name -ceq 'BS' -and $undock.entities[2].dock -ceq 'AK') 'undock-then-trade: a connector on top of the crate, a sorter on the other one'
Write-Host 'PASS: the VisibleSeed and FlightSeed scenario ports keep the spikes'' names, geometry and order.'

# ---- refusals ----
$base = '{"schema":"if-scenario/1","name":"t","world":"EmptyWorld","stations":[{"name":"A"},{"name":"B","anchor":"A","offset":{"forward":100}}]%EXTRA%}'
function New-Case([string]$Extra) { $base.Replace('%EXTRA%', $Extra) }
$null = ConvertTo-SE2Scenario ((New-Case '') | ConvertFrom-Json) $library
Assert-Refused ($base.Replace('if-scenario/1', 'if-scenario/2').Replace('%EXTRA%', '')) 'schema' $library
Assert-Refused (New-Case ',"colour":"red"') "unknown member 'colour'" $library
Assert-Refused ($base.Replace('"EmptyWorld"', '"Mars"').Replace('%EXTRA%', '')) 'world' $library
Assert-Refused ($base.Replace('"anchor":"A"', '"anchor":"Z"').Replace('%EXTRA%', '')) 'anchor' $library
Assert-Refused ($base.Replace('{"name":"B"', '{"name":"A"').Replace('%EXTRA%', '')) 'used twice' $library
Assert-Refused ($base.Replace('"forward":100', '"forward":20000').Replace('%EXTRA%', '')) 'offset.forward' $library
Assert-Refused (New-Case ',"ships":[{"name":"S","template":"rocket"}]') "unknown template 'rocket'" $library
Assert-Refused (New-Case ',"ledger":{"exchange":true,"active":false}') 'Active ledger' $library
Assert-Refused (New-Case ',"ledger":{"bindings":[{"station":"quarry","port":"AP"}]}') 'need the Exchange' $library
Assert-Refused (New-Case ',"settleSeconds":20,"ledger":{"exchange":true,"bindings":[{"station":"quarry","port":"AP"}]}') 'settleSeconds 65' $library
Assert-Refused (New-Case ',"settleSeconds":65,"ledger":{"exchange":true,"bindings":[{"station":"quarry","port":"A"}]}') "binding port 'A'" $library
Assert-Refused (New-Case ',"character":{"seat":"AP"}') 'cockpit' $library
Assert-Refused (New-Case ',"inventory":[{"block":"AP","item":"Gold","units":5}]') "inventory item 'Gold'" $library
Assert-Refused (New-Case ',"inventory":[{"block":"AP","item":"IronOre","units":0}]') 'above 0' $library
Assert-Refused (New-Case ',"inventory":[{"block":"AP","item":"IronIngot","units":5}]') 'only IronOre is gated' $library
Assert-Refused (New-Case ',"inventory":[{"item":"IronOre","units":5}]') 'needs a block' $library
Assert-Refused (New-Case ',"ledger":{"exchange":true,"bindings":[{"station":"quarry"}]}') 'needs a port' $library
Assert-Refused ($base.Replace('{"name":"B"', '{"name":"B","anchor":null').Replace('"anchor":"A",', '').Replace('%EXTRA%', '')) 'anchor is null' $library
Assert-Refused (New-Case ',"character":{"seat":null}') 'character.seat is null' $library
Assert-Refused (New-Case ',"settleSeconds":null') 'settleSeconds is null' $library
Assert-Refused (New-Case ',"gates":{"distances":[{"to":"AP","max":5}]}') "distance gate from ''" $library
Assert-Refused (New-Case ',"gates":{"distances":[{"from":"","to":"AP","max":5}]}') "distance gate from ''" $library
Assert-True ((Get-SE2ScenarioReportName 'flight-seed') -ceq 'flight-seed-scenario-report.json') 'the report file is <name>-scenario-report.json'
Assert-Refused (New-Case ',"pads":[{"name":"D","levelWith":"A"}]') 'levelWith must name a ship' $library
Assert-Refused (New-Case ',"gates":{"distances":[{"from":"AP","to":"Nowhere","max":5}]}') "'Nowhere'" $library
Assert-Refused (New-Case ',"gates":{"distances":[{"from":"AP","to":"BP"}]}') 'min or max' $library
Assert-Refused (New-Case ',"settleSeconds":65,"ledger":{"exchange":true,"bindings":[{"station":"quarry","port":"AP"}]}') 'EmptyWorld has no voxels' $library
Assert-Refused ($base.Replace('{"name":"A"}', '{"name":"A","isolated":true}').Replace('%EXTRA%', '')) 'EmptyWorld has no voxels' $library
$dockBase = '{"schema":"if-scenario/1","name":"t","world":"EmptyWorld","stations":[{"name":"A","parts":[{"name":"AK","block":"Connector150","cell":[0,0,-5]},{"name":"AS","block":"Sorter150","cell":[0,0,6]}]}],"ships":[%SHIPS%]}'
$null = ConvertTo-SE2Scenario ($dockBase.Replace('%SHIPS%', '{"name":"S","template":"cargo-barge","dockTo":"AK"}') | ConvertFrom-Json) $library
Assert-Refused ($dockBase.Replace('%SHIPS%', '{"name":"S","template":"cargo-barge","dockTo":"AS"}')) 'dockTo must name a station''s connector part' $library
Assert-Refused ($dockBase.Replace('%SHIPS%', '{"name":"S","template":"cargo-barge","dockTo":"AK"},{"name":"T","template":"cargo-barge","dockTo":"AK"}')) 'dockTo must name a station''s connector part' $library
Assert-Refused ($dockBase.Replace('%SHIPS%', '{"name":"S","template":"cargo-barge","dockTo":"AK","anchor":"A"}')) 'takes no anchor' $library
Assert-Refused ($dockBase.Replace('%SHIPS%', '{"name":"S","template":"cargo-barge","dockTo":"AK","dropMargin":0}')) 'takes no dropMargin' $library
Assert-Refused ($dockBase.Replace('%SHIPS%', '{"name":"S","template":"cargo-barge"}')) 'has no thrusters, so it needs dockTo' $library
$ok = ConvertTo-SE2Scenario ((New-Case ',"settleSeconds":65,"ledger":{"exchange":true,"trading":true,"bindings":[{"station":"quarry","port":"AP"}]},"ships":[{"name":"S","template":"ion-hauler","anchor":"A"}],"character":{"seat":"SP"}').Replace('"EmptyWorld"', '"SurvivalNOFTUE"') | ConvertFrom-Json) $library
Assert-True (@($ok.plan.bindings).Count -eq 1 -and $ok.plan.bindings[0].block -ceq 'AP' -and $ok.plan.character.seat -ceq 'SP') 'a bound, seated scenario compiles'
Write-Host 'PASS: bad scenarios are refused before anything launches, each for its own reason.'

# ---- the generic gates on synthetic verify records ----
function New-Block([string]$Name, [string]$Role, [double[]]$At, [hashtable]$Extra = @{}) {
    $b = [ordered]@{ name = $Name; role = $Role; found = $true; position = $At; inventory = $true; stacks = 0; ore = 0; key = $null }
    foreach ($k in $Extra.Keys) { $b[$k] = $Extra[$k] }
    [pscustomobject]$b
}
function New-Verify($Scenario) {
    $entities = @(foreach ($e in $Scenario.entities) {
        $x = 0.0
        if ($e.name -ceq 'F') { $x = 2300.0 } elseif ($e.name -ceq 'S') { $x = 40.0 } elseif ($e.name -ceq 'QD') { $x = 20.0 } elseif ($e.name -ceq 'FD') { $x = 2320.0 }
        $blocks = @(foreach ($b in $e.blocks) {
            $extra = @{}
            if ($b.role -ceq 'port') { $extra['key'] = 'k-' + $b.name; $extra['writers'] = 'Isolated' }
            if ($b.role -ceq 'connector') { $extra['connected'] = $false }
            New-Block ($Scenario.prefix + $b.name) $b.role @($x, 0.0, 0.0) $extra
        })
        $isShip = $e.kind -ceq 'ship'
        [pscustomobject][ordered]@{ name = $Scenario.prefix + $e.name; entity = $e.name; kind = $e.kind; found = $true; position = @($x, 0.0, 0.0)
            blocks = @($e.blocks).Count; planned = @($e.blocks).Count; ownedByLocal = $isShip; driftMeters = $(if ($isShip) { 0.01 } else { $null })
            thrustDirections = $(if ($isShip) { @('Backward', 'Down', 'Forward', 'Left', 'Right', 'Up') } else { @() })
            powerable = $(if ($isShip) { 9 } else { 0 }); supplied = $(if ($isShip) { 9 } else { 0 })
            cargoReachesConnector = $(if ($isShip) { $true } else { $null }); reachError = $null; blockFacts = $blocks }
    })
    [pscustomobject][ordered]@{ phase = 'scenarioVerify'; errorType = $null; mode = 'ScenarioCheck'; scenario = $Scenario.name
        character = [pscustomobject]@{ found = $true; position = @(-3.0, 0.5, 0.0); seatedIn = $null }
        entities = $entities
        ledger = [pscustomobject]@{ sessionMode = 'Active'; mode = 'Active'; exchange = $false; tradingOptIn = $false; bindings = @() }
        scanTruncated = $false }
}
$verify = New-Verify $flight
$gates = @(Get-SE2ScenarioGates $flight $verify ([ordered]@{ spawn = $null; layout = $null; deposits = $null }))
$failed = @($gates | Where-Object { -not $_.pass } | ForEach-Object { $_.id + '=' + ($_.detail | ConvertTo-Json -Compress -Depth 5) })
Assert-True ($failed.Count -eq 0) ('a clean flight-seed record passes every gate; failed: ' + ($failed -join '; '))
foreach ($id in @('ship:S:roles', 'ship:S:powered', 'ship:S:cargoReachesConnector', 'ship:S:owned', 'ship:S:settled', 'connector:SK:unconnected',
        'connector:QDK:unconnected', 'port:QP:keyed', 'distance:QP-FP', 'distance:S-QP', 'character:atSpot', 'ledger:active', 'ledger:bindings', 'scanNotTruncated', 'cargo:SC:empty')) {
    Assert-True (@($gates | Where-Object { $_.id -ceq $id }).Count -eq 1) "the flight-seed gates include $id"
}
function Get-Failed($Scenario, $Record, $Build = $null) { @(Get-SE2ScenarioGates $Scenario $Record $Build | Where-Object { -not $_.pass } | ForEach-Object { $_.id }) }
function Copy-Verify($Record) { $Record | ConvertTo-Json -Depth 12 | ConvertFrom-Json }
$broken = Copy-Verify $verify; $broken.entities[2].thrustDirections = @('Up', 'Down', 'Left', 'Right', 'Forward')
Assert-True ((Get-Failed $flight $broken) -ccontains 'ship:S:roles') 'five thrust axes fail the roles gate'
$broken = Copy-Verify $verify; $broken.entities[2].supplied = 8
Assert-True ((Get-Failed $flight $broken) -ccontains 'ship:S:powered') 'an unpowered block fails the powered gate'
$broken = Copy-Verify $verify; $broken.entities[2].blocks = 11
Assert-True ((Get-Failed $flight $broken) -ccontains 'ship:S:blocks') 'a block split off the grid fails the blocks gate'
$broken = Copy-Verify $verify; $broken.entities[2].blockFacts[1].found = $false
Assert-True ((Get-Failed $flight $broken) -ccontains 'ship:S:blocks') 'a missing block fails the blocks gate'
$broken = Copy-Verify $verify; $broken.entities[2].blockFacts[1].connected = $true
Assert-True ((Get-Failed $flight $broken) -ccontains 'connector:SK:unconnected') 'a connected connector fails'
$broken = Copy-Verify $verify; $broken.entities[2].cargoReachesConnector = $false
Assert-True ((Get-Failed $flight $broken) -ccontains 'ship:S:cargoReachesConnector') 'cargo off the connector''s network fails'
$broken = Copy-Verify $verify; $broken.entities[2].driftMeters = 1.5
Assert-True ((Get-Failed $flight $broken) -ccontains 'ship:S:settled') 'a drifting ship fails'
$broken = Copy-Verify $verify; $broken.entities[2].ownedByLocal = $false
Assert-True ((Get-Failed $flight $broken) -ccontains 'ship:S:owned') 'an unowned ship fails'
$broken = Copy-Verify $verify; $broken.entities[1].position = @(1500.0, 0.0, 0.0); $broken.entities[1].blockFacts[0].position = @(1500.0, 0.0, 0.0)
Assert-True ((Get-Failed $flight $broken) -ccontains 'distance:QP-FP') 'ports too close fail the distance gate'
$broken = Copy-Verify $verify; $broken.scanTruncated = $true
Assert-True ((Get-Failed $flight $broken) -ccontains 'scanNotTruncated') 'a truncated scan fails'
$broken = Copy-Verify $verify; $broken.ledger.sessionMode = 'Uninitialized'
Assert-True ((Get-Failed $flight $broken) -ccontains 'ledger:active') 'an uninitialized ledger fails an Active scenario'
$broken = Copy-Verify $verify; $broken.ledger.exchange = $true
Assert-True ((Get-Failed $flight $broken) -ccontains 'ledger:exchange') 'an Exchange the scenario did not declare fails'
$broken = Copy-Verify $verify; $broken.entities[2].blockFacts[0].stacks = 1
Assert-True ((Get-Failed $flight $broken) -ccontains 'cargo:SC:empty') 'cargo that is not empty fails'
$broken = Copy-Verify $verify; $broken.character.position = @(-30.0, 0.0, 0.0)
Assert-True ((Get-Failed $flight $broken) -ccontains 'character:atSpot') 'the character away from its spot fails'
$broken = Copy-Verify $verify; $broken.entities = @($broken.entities[0], $broken.entities[1], $broken.entities[3], $broken.entities[4])
Assert-True ((Get-Failed $flight $broken) -ccontains 'ship:S:found') 'a missing ship fails'
Assert-True ((Get-Failed $flight $null) -ccontains 'verifyRecord') 'no verify record fails'
Assert-True ((Get-Failed $flight $verify ([ordered]@{ spawn = 'Prerequisite' })) -ccontains 'build:spawn') 'a failed build phase fails'
# The bound, seated, seeded example: bindings must match the ports' keys exactly; the seed must be there; the seat must hold.
$dv = New-Verify $bound
$dv.ledger.exchange = $true; $dv.ledger.tradingOptIn = $true
$dv.ledger.bindings = @([pscustomobject]@{ station = 'quarry'; key = 'k-AP' })
$dv.character.seatedIn = 'IF-SC-SP'
$dv.entities[0].blockFacts[0].ore = 60
$dfail = @(Get-Failed $bound $dv | Where-Object { $_ -notlike 'distance:*' })
Assert-True ($dfail.Count -eq 0) ('a clean bound-depot record passes (distances aside); failed: ' + ($dfail -join ', '))
$broken = Copy-Verify $dv; $broken.ledger.bindings = @()
Assert-True ((Get-Failed $bound $broken) -ccontains 'ledger:bindings') 'a missing binding fails'
$broken = Copy-Verify $dv; $broken.ledger.bindings = @([pscustomobject]@{ station = 'quarry'; key = 'k-BP' })
Assert-True ((Get-Failed $bound $broken) -ccontains 'ledger:bindings') 'a binding to the wrong port fails'
# A rebound station must end on its last port, and every declared bind must have been accepted.
Assert-True ((Get-Failed $rebind $dv) -cnotcontains 'ledger:bindings') 'the last binding of a rebound station is the expected one'
$broken = Copy-Verify $dv; $broken.ledger.bindings = @([pscustomobject]@{ station = 'quarry'; key = 'k-BP' })
Assert-True ((Get-Failed $rebind $broken) -ccontains 'ledger:bindings') 'a station still on its first port fails'
function New-Bind($ErrorType) { [pscustomobject]@{ phase = 'scenarioBind'; station = 'quarry'; errorType = $ErrorType } }
Assert-True ($null -eq (Get-SE2ScenarioBuildFacts $rebind @((New-Bind $null), (New-Bind $null)))['bind:quarry']) 'two accepted binds are clean'
Assert-True ((Get-SE2ScenarioBuildFacts $rebind @((New-Bind $null)))['bind:quarry'] -ceq 'binds 1 of 2') 'a missing rebind is a failure'
Assert-True ((Get-SE2ScenarioBuildFacts $rebind @((New-Bind 'PortIneligible'), (New-Bind $null)))['bind:quarry'] -ceq 'PortIneligible') 'a refused first bind is a failure'
$broken = Copy-Verify $dv; $broken.entities[0].blockFacts[0].ore = 0
Assert-True ((Get-Failed $bound $broken) -ccontains 'inventory:AP') 'a missing inventory seed fails'
$broken = Copy-Verify $dv; $broken.character.seatedIn = $null
Assert-True ((Get-Failed $bound $broken) -ccontains 'character:seated:SP') 'an unseated character fails'
$broken = Copy-Verify $dv; $broken.entities[0].blockFacts[0].writers = 'Shared'
Assert-True ((Get-Failed $bound $broken) -ccontains 'port:AP:isolated') 'a shared port fails an isolated station'
$broken = Copy-Verify $dv; $broken.ledger.tradingOptIn = $false
Assert-True ((Get-Failed $bound $broken) -ccontains 'ledger:trading') 'trading off fails a trading scenario'
# A docked ship: both connectors must read connected, and a barge needs neither thrust nor power.
$kv = New-Verify $docked
$kv.ledger.exchange = $true; $kv.ledger.tradingOptIn = $true
$kv.ledger.bindings = @([pscustomobject]@{ station = 'quarry'; key = 'k-AP' })
$kv.entities[0].blockFacts[0].ore = 60
$kv.entities[0].blockFacts[1].connected = $true; $kv.entities[1].blockFacts[1].connected = $true
$kv.entities[1].thrustDirections = @(); $kv.entities[1].supplied = 0; $kv.entities[1].ownedByLocal = $false
$kfail = @(Get-Failed $docked $kv | Where-Object { $_ -notlike 'distance:*' })
Assert-True ($kfail.Count -eq 0) ('a clean docked record passes (distances aside); failed: ' + ($kfail -join ', '))
$broken = Copy-Verify $kv; $broken.entities[0].blockFacts[1].connected = $false
Assert-True ((Get-Failed $docked $broken) -ccontains 'connector:AK:connected') 'a station connector that let go fails'
$broken = Copy-Verify $kv; $broken.entities[1].blockFacts[1].connected = $false
Assert-True ((Get-Failed $docked $broken) -ccontains 'connector:SK:connected') 'a ship connector that let go fails'
Assert-True ((Get-SE2ScenarioBuildFacts $docked @())['dock:S'] -ceq 'noDockRecord') 'a dock that was never recorded is a failure'
Assert-True ((Get-SE2ScenarioBuildFacts $docked @([pscustomobject]@{ phase = 'scenarioDock'; ship = 'S'; errorType = 'DockTimeout' }))['dock:S'] -ceq 'DockTimeout') 'a dock that timed out is a failure'
Assert-True ($null -eq (Get-SE2ScenarioBuildFacts $docked @([pscustomobject]@{ phase = 'scenarioDock'; ship = 'S'; errorType = $null }))['dock:S']) 'a confirmed dock is clean'
Write-Host 'PASS: the generic gates pass clean records and fail each broken fact.'

# ---- build facts and the report ----
$events = @(
    [pscustomobject]@{ phase = 'scenarioSpawn'; errorType = $null; 'S:layoutFailures' = @('STU:mount'); 'S:inScene' = $true },
    [pscustomobject]@{ phase = 'scenarioDeposit'; errorType = $null; block = 'AP'; deposited = 60 },
    [pscustomobject]@{ phase = 'scenarioSetUp'; errorType = $null },
    [pscustomobject]@{ phase = 'scenarioBind'; errorType = 'Refused'; station = 'quarry' },
    [pscustomobject]@{ phase = 'scenarioSeat'; errorType = $null })
$facts = Get-SE2ScenarioBuildFacts $bound $events
Assert-True ($null -eq $facts['spawn'] -and $facts['layout'] -like '*S:layoutFailures=STU:mount*' -and $null -eq $facts['deposits'] -and $null -eq $facts['setUp']) 'build facts read spawn, layout, deposits and set-up'
Assert-True ($facts['bind:quarry'] -ceq 'Refused' -and $null -eq $facts['seat']) 'build facts read each bind and the seat'
$report = New-SE2ScenarioReport $flight (Join-Path ([IO.Path]::GetTempPath()) 'flight-seed.json') $gates $verify @{ build = 'a'; check = 'b' } (Join-Path ([IO.Path]::GetTempPath()) 'seed')
Assert-True ($report.passed -and $report.schema -ceq 'if-scenario-report/1' -and $report.scenarioFile -ceq 'flight-seed.json') 'the report carries the verdict and the file name only'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('if-scenario-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    $planPath = Write-SE2ScenarioPlan $flight $tmp
    Assert-True ((Split-Path $planPath -Leaf) -ceq 'scenario-plan.json' -and (Get-Content -LiteralPath $planPath -Raw).StartsWith('{"schema":"if-scenario-plan/1"')) 'the plan file is written into the run folder'
    Assert-True ($null -eq (Write-SE2ScenarioSettings $flight $tmp)) 'no settings file when trading is off'
    $settings = Write-SE2ScenarioSettings $depot $tmp
    Assert-True ((Get-Content -LiteralPath $settings -Raw).Trim() -ceq '{"IFExchangeTrading":true}') 'trading on writes the run''s own settings.json'
    $null = Write-SE2ScenarioReport $report (Join-Path $tmp (Get-SE2ScenarioReportName 'flight-seed'))
    Assert-True (((Get-Content -LiteralPath (Join-Path $tmp (Get-SE2ScenarioReportName 'flight-seed')) -Raw) | ConvertFrom-Json).passed -eq $true) 'the report round-trips'
} finally { Remove-Item -LiteralPath $tmp -Recurse -Force }
Write-Host 'PASS: build facts, the plan file, the settings file and scenario-report.json.'

# ---- the lifecycle runner wires the case and keeps it hidden ----
$lifecycle = Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw
Assert-True ($lifecycle.Contains('''FlightSeed'', ''Scenario'')][string[]]$LedgerCase')) 'Scenario is a ledger case'
Assert-True ($lifecycle -notmatch 'LedgerCase = @\([^)]*''Scenario''') 'Scenario is never in the default set'
Assert-True ($lifecycle.Contains('New-SE2LedgerProbe -RunId $runId -Spike ''ScenarioCheck''') -and $lifecycle.Contains('(''-start:'' + $checkSave)')) 'the check loads the copy with the ScenarioCheck spike'
Assert-True ($lifecycle.Contains('$scenario = Read-SE2Scenario $ScenarioFile') -and
    $lifecycle.IndexOf('$scenario = Read-SE2Scenario $ScenarioFile') -lt $lifecycle.IndexOf('function Invoke-SE2LedgerLaunch')) 'the scenario is compiled before any launch'
Write-Host 'PASS: the Scenario ledger case is wired, hidden and opt-in.'
