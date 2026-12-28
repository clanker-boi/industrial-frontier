# Generic test scenarios (probes/scenarios/README.md): read and validate a scenario file (schema if-scenario/1), compile it
# with the block library and ship templates into the driver's scenario plan (if-scenario-plan/1, scenario-plan.json in the
# run folder), and turn the driver's scenarioVerify facts into generic gates and scenario-report.json. Pure: no game, no
# launch, no file outside the paths it is given. PS5.1 and PS7.

$script:SE2ScenarioSchema = 'if-scenario/1'
$script:SE2ScenarioPlanSchema = 'if-scenario-plan/1'
$script:SE2ScenarioReportSchema = 'if-scenario-report/1'
$script:SE2ScenarioPlanName = 'scenario-plan.json'
$script:SE2ScenarioReportSuffix = '-scenario-report.json'
$script:SE2ScenarioNamePattern = '^[A-Za-z0-9]{1,24}$'
$script:SE2ScenarioStationPattern = '^[a-z][a-z0-9-]{0,31}$'
$script:SE2ScenarioFilePattern = '^[a-z][a-z0-9-]{0,47}$'
$script:SE2ScenarioRoles = @('cargo', 'connector', 'cockpit', 'battery', 'gyroscope', 'thruster', 'block')
$script:SE2ScenarioSides = @('Forward', 'Backward', 'Left', 'Right', 'Up', 'Down')
$script:SE2ScenarioFacings = @('forward', 'right', 'back', 'left')
$script:SE2ScenarioShipRoles = @('cockpit', 'battery', 'gyroscope', 'connector', 'cargo')
# A ship with no thruster (cargo-barge) cannot fly: it is only ever built docked, and needs no more than these.
$script:SE2ScenarioBargeRoles = @('connector', 'cargo')

function Get-SE2ScenarioDir { [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../probes/scenarios')) }

function Assert-SE2Scenario([bool]$Condition, [string]$Message) { if (-not $Condition) { throw "Scenario refused: $Message" } }

function Get-SE2ScenarioMember($Object, [string]$Name, $Default = $null) {
    if ($null -eq $Object) { return $Default }
    $property = $Object.PSObject.Properties[$Name]
    if ($null -eq $property -or $null -eq $property.Value) { return $Default }
    return $property.Value
}

# The report's file name: one per scenario, so two scenarios' reports never overwrite each other in saves/.
function Get-SE2ScenarioReportName([string]$ScenarioName) { $ScenarioName + $script:SE2ScenarioReportSuffix }

# An explicit JSON null for a present member is a mistake, not the default: refuse it, naming the member.
function Assert-SE2ScenarioNoNulls($Value, [string]$Where) {
    if ($Value -is [Management.Automation.PSCustomObject]) {
        foreach ($property in $Value.PSObject.Properties) {
            Assert-SE2Scenario ($null -ne $property.Value) "$Where.$($property.Name) is null"
            Assert-SE2ScenarioNoNulls $property.Value "$Where.$($property.Name)"
        }
    } elseif ($Value -is [Array]) {
        for ($i = 0; $i -lt $Value.Count; $i++) {
            Assert-SE2Scenario ($null -ne $Value[$i]) "$Where[$i] is null"
            Assert-SE2ScenarioNoNulls $Value[$i] "$Where[$i]"
        }
    }
}

function Assert-SE2ScenarioKeys($Object, [string[]]$Allowed, [string]$Where) {
    Assert-SE2Scenario ($Object -is [Management.Automation.PSCustomObject]) "$Where must be an object"
    foreach ($property in $Object.PSObject.Properties) {
        Assert-SE2Scenario ($Allowed -ccontains $property.Name) "$Where has an unknown member '$($property.Name)'"
    }
}

function Get-SE2ScenarioNumber($Object, [string]$Name, [double]$Default, [double]$Min, [double]$Max, [string]$Where) {
    $value = Get-SE2ScenarioMember $Object $Name $null
    if ($null -eq $value) { return $Default }
    Assert-SE2Scenario ($value -is [int] -or $value -is [long] -or $value -is [double] -or $value -is [decimal]) "$Where.$Name must be a number"
    $number = [double]$value
    Assert-SE2Scenario ($number -ge $Min -and $number -le $Max) "$Where.$Name must be within $Min..$Max"
    return $number
}

function Get-SE2ScenarioBool($Object, [string]$Name, [bool]$Default, [string]$Where) {
    $value = Get-SE2ScenarioMember $Object $Name $null
    if ($null -eq $value) { return $Default }
    Assert-SE2Scenario ($value -is [bool]) "$Where.$Name must be true or false"
    return [bool]$value
}

function Get-SE2ScenarioName($Object, [string]$Name, $Default, [string]$Where) {
    $value = Get-SE2ScenarioMember $Object $Name $null
    if ($null -eq $value) { $value = $Default }
    if ($null -eq $value) { return $null }
    Assert-SE2Scenario ($value -is [string] -and $value -cmatch $script:SE2ScenarioNamePattern) "$Where.$Name must match $($script:SE2ScenarioNamePattern)"
    return [string]$value
}

function Get-SE2ScenarioOffset($Object, [string]$Where) {
    $offset = Get-SE2ScenarioMember $Object 'offset' $null
    if ($null -eq $offset) { return @{ right = 0.0; up = 0.0; forward = 0.0 } }
    Assert-SE2ScenarioKeys $offset @('right', 'up', 'forward') "$Where.offset"
    return @{
        right = (Get-SE2ScenarioNumber $offset 'right' 0 -10000 10000 "$Where.offset")
        up = (Get-SE2ScenarioNumber $offset 'up' 0 -10000 10000 "$Where.offset")
        forward = (Get-SE2ScenarioNumber $offset 'forward' 0 -10000 10000 "$Where.offset")
    }
}

function Get-SE2ScenarioFacing($Object, [string]$Default, [string]$Where) {
    $value = Get-SE2ScenarioMember $Object 'facing' $Default
    Assert-SE2Scenario ($script:SE2ScenarioFacings -ccontains $value) "$Where.facing must be one of $($script:SE2ScenarioFacings -join ', ')"
    return [string]$value
}

# The block library (blocks.json) and the ship templates (templates/*.json) beside the scenario files.
function Get-SE2ScenarioLibrary([string]$Dir = (Get-SE2ScenarioDir)) {
    $blocksFile = Get-Content -LiteralPath (Join-Path $Dir 'blocks.json') -Raw | ConvertFrom-Json
    Assert-SE2Scenario ([string]$blocksFile.schema -ceq 'if-scenario-blocks/1') 'blocks.json schema'
    $blocks = @{}
    foreach ($p in $blocksFile.blocks.PSObject.Properties) { $blocks[$p.Name] = [Guid]::Parse([string]$p.Value).ToString('D') }
    $items = @{}
    foreach ($p in $blocksFile.items.PSObject.Properties) { $items[$p.Name] = [Guid]::Parse([string]$p.Value).ToString('D') }
    $templates = @{}
    foreach ($file in @(Get-ChildItem -LiteralPath (Join-Path $Dir 'templates') -Filter '*.json' -File | Sort-Object Name)) {
        $template = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
        $where = "template $($file.Name)"
        Assert-SE2ScenarioKeys $template @('schema', 'name', 'description', 'parts') $where
        Assert-SE2Scenario ([string]$template.schema -ceq 'if-scenario-template/1') "$where schema"
        Assert-SE2Scenario ([string]$template.name -ceq $file.BaseName) "$where name must be its file name"
        $suffixes = @()
        foreach ($part in @($template.parts)) {
            Assert-SE2ScenarioKeys $part @('suffix', 'block', 'role', 'anchor', 'side', 'thrust', 'cell') "$where part"
            Assert-SE2Scenario ([string]$part.suffix -cmatch '^[A-Za-z0-9]{1,8}$' -and $suffixes -cnotcontains [string]$part.suffix) "$where part suffix '$($part.suffix)'"
            Assert-SE2Scenario ($blocks.ContainsKey([string]$part.block)) "$where part $($part.suffix): unknown block '$($part.block)'"
            Assert-SE2Scenario ($script:SE2ScenarioRoles -ccontains [string]$part.role) "$where part $($part.suffix): role"
            $anchor = Get-SE2ScenarioMember $part 'anchor' $null
            Assert-SE2Scenario ($null -eq $anchor -or $suffixes -ccontains [string]$anchor) "$where part $($part.suffix): anchor must be an earlier part"
            $side = Get-SE2ScenarioMember $part 'side' 'Forward'
            Assert-SE2Scenario ($script:SE2ScenarioSides -ccontains $side) "$where part $($part.suffix): side"
            $thrust = Get-SE2ScenarioMember $part 'thrust' $null
            Assert-SE2Scenario (($null -eq $thrust) -eq ([string]$part.role -cne 'thruster')) "$where part $($part.suffix): a thruster (only) has a thrust direction"
            Assert-SE2Scenario ($null -eq $thrust -or $script:SE2ScenarioSides -ccontains $thrust) "$where part $($part.suffix): thrust"
            $cell = Get-SE2ScenarioMember $part 'cell' $null
            Assert-SE2Scenario ($null -eq $cell -or (@($cell).Count -eq 3 -and @($cell | Where-Object { $_ -isnot [int] -and $_ -isnot [long] -or [int]$_ -lt -64 -or [int]$_ -gt 64 }).Count -eq 0)) "$where part $($part.suffix): cell"
            $suffixes += [string]$part.suffix
        }
        Assert-SE2Scenario ($suffixes.Count -ge 1 -and $suffixes.Count -le 64) "$where parts"
        $templates[$file.BaseName] = $template
    }
    return @{ dir = $Dir; blocks = $blocks; items = $items; templates = $templates }
}

# Reads and validates a scenario file; returns a normalized scenario (defaults applied) and its compiled plan.
function Read-SE2Scenario([string]$Path, $Library = $null) {
    Assert-SE2Scenario (Test-Path -LiteralPath $Path -PathType Leaf) "no file at the given path"
    Assert-SE2Scenario ((Get-Item -LiteralPath $Path).Length -le 262144) 'the file is over 256 KiB'
    if ($null -eq $Library) { $Library = Get-SE2ScenarioLibrary }
    $raw = Get-Content -LiteralPath $Path -Raw
    try { $file = $raw | ConvertFrom-Json } catch { throw "Scenario refused: not JSON ($($_.Exception.Message))" }
    return (ConvertTo-SE2Scenario $file $Library)
}

function ConvertTo-SE2Scenario($File, $Library) {
    Assert-SE2ScenarioKeys $File @('$schema', 'schema', 'name', 'description', 'world', 'prefix', 'settleSeconds', 'ledger', 'stations', 'ships', 'pads', 'character', 'inventory', 'gates') 'the scenario'
    Assert-SE2ScenarioNoNulls $File 'the scenario'
    Assert-SE2Scenario ([string](Get-SE2ScenarioMember $File 'schema' '') -ceq $script:SE2ScenarioSchema) "schema must be $($script:SE2ScenarioSchema)"
    $name = [string](Get-SE2ScenarioMember $File 'name' '')
    Assert-SE2Scenario ($name -cmatch $script:SE2ScenarioFilePattern) "name must match $($script:SE2ScenarioFilePattern)"
    $world = [string](Get-SE2ScenarioMember $File 'world' '')
    Assert-SE2Scenario ($world -cin @('SurvivalNOFTUE', 'EmptyWorld')) 'world must be SurvivalNOFTUE or EmptyWorld'
    $planet = $world -ceq 'SurvivalNOFTUE'
    $prefix = [string](Get-SE2ScenarioMember $File 'prefix' 'IF-SC-')
    Assert-SE2Scenario ($prefix -cin @('IF-SC-', 'IF-VR-')) 'prefix must be IF-SC- or IF-VR-'
    $settleValue = Get-SE2ScenarioMember $File 'settleSeconds' 20
    Assert-SE2Scenario (($settleValue -is [int] -or $settleValue -is [long]) -and [int]$settleValue -ge 0 -and [int]$settleValue -le 300) 'settleSeconds must be a whole number within 0..300'
    $settle = [int]$settleValue

    $ledgerIn = Get-SE2ScenarioMember $File 'ledger' ([pscustomobject]@{})
    Assert-SE2ScenarioKeys $ledgerIn @('active', 'exchange', 'trading', 'bindings') 'ledger'
    $active = Get-SE2ScenarioBool $ledgerIn 'active' $true 'ledger'
    $exchange = Get-SE2ScenarioBool $ledgerIn 'exchange' $false 'ledger'
    $trading = Get-SE2ScenarioBool $ledgerIn 'trading' $false 'ledger'
    Assert-SE2Scenario (-not $exchange -or $active) 'the Exchange needs an Active ledger'

    $entities = New-Object System.Collections.ArrayList
    $names = @{}          # every grid and block name -> 'grid' | role
    $gridOf = @{}         # block name -> entity name
    $kindOf = @{}         # entity name -> kind
    $freeDocks = @{}      # station connector part name -> prefab, until a ship docks there
    function Add-SE2ScenarioName([string]$N, [string]$What) {
        Assert-SE2Scenario (-not $names.ContainsKey($N)) "the name '$N' is used twice (grid and block names are one namespace)"
        $names[$N] = $What
    }
    function Assert-SE2ScenarioAnchor($Anchor, [string]$Where) {
        Assert-SE2Scenario ($null -eq $Anchor -or ($kindOf.ContainsKey($Anchor))) "$Where.anchor must name an earlier station, ship or pad"
    }

    $stations = @(Get-SE2ScenarioMember $File 'stations' @())
    Assert-SE2Scenario ($stations.Count -ge 1 -and $stations.Count -le 8) 'stations: 1 to 8'
    foreach ($s in $stations) {
        Assert-SE2ScenarioKeys $s @('name', 'port', 'block', 'anchor', 'offset', 'surface', 'lift', 'facing', 'isolated', 'parts') 'a station'
        $n = Get-SE2ScenarioName $s 'name' $null 'station'
        Assert-SE2Scenario ($null -ne $n) 'a station needs a name'
        $where = "station $n"
        $port = Get-SE2ScenarioName $s 'port' ($n + 'P') $where
        $blockName = [string](Get-SE2ScenarioMember $s 'block' 'Cargo150')
        Assert-SE2Scenario ($Library.blocks.ContainsKey($blockName)) "${where}: unknown block '$blockName'"
        $anchor = Get-SE2ScenarioName $s 'anchor' $null $where
        Assert-SE2ScenarioAnchor $anchor $where
        $offset = Get-SE2ScenarioOffset $s $where
        Add-SE2ScenarioName $n 'grid'
        Add-SE2ScenarioName $port 'port'
        $gridOf[$port] = $n
        $kindOf[$n] = 'port'
        # Extra blocks built with the port, each at an explicit cell (for example a conveyor part linked to the crate).
        $parts = @(foreach ($part in @(Get-SE2ScenarioMember $s 'parts' @())) {
            Assert-SE2ScenarioKeys $part @('name', 'block', 'cell') "$where part"
            $partName = Get-SE2ScenarioName $part 'name' $null "$where part"
            Assert-SE2Scenario ($null -ne $partName) "${where}: a part needs a name"
            $partBlock = [string](Get-SE2ScenarioMember $part 'block' '')
            Assert-SE2Scenario ($Library.blocks.ContainsKey($partBlock)) "${where} part ${partName}: unknown block '$partBlock'"
            $cell = @(Get-SE2ScenarioMember $part 'cell' @())
            Assert-SE2Scenario ($cell.Count -eq 3 -and @($cell | Where-Object { $_ -isnot [int] -and $_ -isnot [long] -or [int]$_ -lt -64 -or [int]$_ -gt 64 }).Count -eq 0) "${where} part ${partName}: cell"
            $partRole = $(if ($partBlock -clike 'Connector*') { 'connector' } else { 'block' })
            Add-SE2ScenarioName $partName $partRole
            $gridOf[$partName] = $n
            if ($partRole -ceq 'connector') { $freeDocks[$partName] = $Library.blocks[$partBlock] }
            [ordered]@{ name = $partName; prefab = $Library.blocks[$partBlock]; role = $partRole; anchor = $null; side = 'Forward'; thrust = $null
                cell = @($cell | ForEach-Object { [int]$_ }) }
        })
        Assert-SE2Scenario ($parts.Count -le 8) "${where}: at most 8 parts"
        Assert-SE2Scenario ($parts.Count -eq 0 -or -not (Get-SE2ScenarioBool $s 'isolated' $false $where)) "${where}: a station with parts is not isolated"
        $null = $entities.Add([ordered]@{
            name = $n; kind = 'port'; anchor = $anchor; right = $offset.right; up = $offset.up; forward = $offset.forward
            surface = ($planet -and (Get-SE2ScenarioBool $s 'surface' $true $where)); lift = (Get-SE2ScenarioNumber $s 'lift' 0 -10 100 $where)
            level = $null; facing = (Get-SE2ScenarioFacing $s 'forward' $where); motion = 'static'; dampeners = $null; dropMargin = 0.0
            owned = $false; isolated = (Get-SE2ScenarioBool $s 'isolated' $false $where)
            blocks = @(@([ordered]@{ name = $port; prefab = $Library.blocks[$blockName]; role = 'port'; anchor = $null; side = 'Forward'; thrust = $null; cell = $null }) + $parts)
        })
    }

    $ships = @(Get-SE2ScenarioMember $File 'ships' @())
    Assert-SE2Scenario ($ships.Count -le 4) 'ships: at most 4'
    $shipParts = @{}
    foreach ($s in $ships) {
        Assert-SE2ScenarioKeys $s @('name', 'template', 'anchor', 'offset', 'surface', 'lift', 'facing', 'dampeners', 'owned', 'dropMargin', 'dockTo') 'a ship'
        $n = Get-SE2ScenarioName $s 'name' $null 'ship'
        Assert-SE2Scenario ($null -ne $n) 'a ship needs a name'
        $where = "ship $n"
        $templateName = [string](Get-SE2ScenarioMember $s 'template' '')
        Assert-SE2Scenario ($Library.templates.ContainsKey($templateName)) "${where}: unknown template '$templateName' (templates/: $(@($Library.templates.Keys | Sort-Object) -join ', '))"
        $anchor = Get-SE2ScenarioName $s 'anchor' $null $where
        Assert-SE2ScenarioAnchor $anchor $where
        $offset = Get-SE2ScenarioOffset $s $where
        # dockTo: the ship is built locked to a station's connector part, so that connector alone says where it is.
        $dock = Get-SE2ScenarioName $s 'dockTo' $null $where
        if ($null -ne $dock) {
            foreach ($m in 'anchor', 'offset', 'surface', 'lift', 'facing', 'dropMargin') { Assert-SE2Scenario ($null -eq (Get-SE2ScenarioMember $s $m $null)) "${where}: dockTo places the ship, so it takes no $m" }
            Assert-SE2Scenario ($freeDocks.ContainsKey($dock)) "${where}.dockTo must name a station's connector part that no other ship uses"
            $own = @($Library.templates[$templateName].parts | Where-Object { [string]$_.role -ceq 'connector' })
            Assert-SE2Scenario ($own.Count -eq 1 -and $Library.blocks[[string]$own[0].block] -ceq $freeDocks[$dock]) "${where}: a docked ship has exactly one connector, of the dock's type"
            $freeDocks.Remove($dock)
            $anchor = $gridOf[$dock]
        }
        $flies = @($Library.templates[$templateName].parts | Where-Object { [string]$_.role -ceq 'thruster' }).Count -gt 0
        Assert-SE2Scenario ($flies -or $null -ne $dock) "${where}: template '$templateName' has no thrusters, so it needs dockTo"
        Add-SE2ScenarioName $n 'grid'
        $kindOf[$n] = 'ship'
        $blocks = @(foreach ($part in @($Library.templates[$templateName].parts)) {
            $blockName = $n + [string]$part.suffix
            Assert-SE2Scenario ($blockName -cmatch $script:SE2ScenarioNamePattern) "${where}: part name $blockName"
            Add-SE2ScenarioName $blockName ([string]$part.role)
            $gridOf[$blockName] = $n
            $anchorPart = Get-SE2ScenarioMember $part 'anchor' $null
            $cell = Get-SE2ScenarioMember $part 'cell' $null
            [ordered]@{ name = $blockName; prefab = $Library.blocks[[string]$part.block]; role = [string]$part.role
                anchor = $(if ($null -ne $anchorPart) { $n + [string]$anchorPart } else { $null })
                side = [string](Get-SE2ScenarioMember $part 'side' 'Forward'); thrust = (Get-SE2ScenarioMember $part 'thrust' $null)
                cell = $(if ($null -ne $cell) { @($cell | ForEach-Object { [int]$_ }) } else { $null }) }
        })
        $shipParts[$n] = $blocks
        $null = $entities.Add([ordered]@{
            name = $n; kind = 'ship'; anchor = $anchor; right = $offset.right; up = $offset.up; forward = $offset.forward
            surface = ($planet -and $null -eq $dock -and (Get-SE2ScenarioBool $s 'surface' $true $where)); lift = (Get-SE2ScenarioNumber $s 'lift' 0 -10 100 $where)
            level = $null; facing = (Get-SE2ScenarioFacing $s 'forward' $where); motion = 'dynamic'
            dampeners = (Get-SE2ScenarioBool $s 'dampeners' $true $where); dropMargin = (Get-SE2ScenarioNumber $s 'dropMargin' 0.5 0 5 $where)
            owned = (Get-SE2ScenarioBool $s 'owned' $true $where); isolated = $false; blocks = $blocks; template = $templateName; dock = $dock; flies = $flies
        })
    }

    $pads = @(Get-SE2ScenarioMember $File 'pads' @())
    Assert-SE2Scenario ($pads.Count -le 8) 'pads: at most 8'
    foreach ($s in $pads) {
        Assert-SE2ScenarioKeys $s @('name', 'connector', 'block', 'anchor', 'offset', 'surface', 'lift', 'levelWith', 'facing') 'a pad'
        $n = Get-SE2ScenarioName $s 'name' $null 'pad'
        Assert-SE2Scenario ($null -ne $n) 'a pad needs a name'
        $where = "pad $n"
        $connector = Get-SE2ScenarioName $s 'connector' ($n + 'K') $where
        $blockName = [string](Get-SE2ScenarioMember $s 'block' 'Connector150')
        Assert-SE2Scenario ($Library.blocks.ContainsKey($blockName)) "${where}: unknown block '$blockName'"
        $anchor = Get-SE2ScenarioName $s 'anchor' $null $where
        Assert-SE2ScenarioAnchor $anchor $where
        $level = Get-SE2ScenarioName $s 'levelWith' $null $where
        Assert-SE2Scenario ($null -eq $level -or $kindOf[$level] -ceq 'ship') "${where}.levelWith must name a ship"
        $offset = Get-SE2ScenarioOffset $s $where
        Add-SE2ScenarioName $n 'grid'
        Add-SE2ScenarioName $connector 'connector'
        $gridOf[$connector] = $n
        $kindOf[$n] = 'pad'
        $null = $entities.Add([ordered]@{
            name = $n; kind = 'pad'; anchor = $anchor; right = $offset.right; up = $offset.up; forward = $offset.forward
            surface = ($planet -and (Get-SE2ScenarioBool $s 'surface' $true $where)); lift = (Get-SE2ScenarioNumber $s 'lift' 0 -10 100 $where)
            level = $level; facing = (Get-SE2ScenarioFacing $s 'forward' $where); motion = 'static'; dampeners = $null; dropMargin = 0.0
            owned = $false; isolated = $false
            blocks = @([ordered]@{ name = $connector; prefab = $Library.blocks[$blockName]; role = 'connector'; anchor = $null; side = 'Forward'; thrust = $null; cell = $null })
        })
    }
    Assert-SE2Scenario ($entities.Count -le 16) 'at most 16 stations, ships and pads in all'

    $character = $null
    $characterIn = Get-SE2ScenarioMember $File 'character' $null
    if ($null -ne $characterIn) {
        Assert-SE2ScenarioKeys $characterIn @('anchor', 'offset', 'seat') 'character'
        $anchor = Get-SE2ScenarioName $characterIn 'anchor' $null 'character'
        Assert-SE2ScenarioAnchor $anchor 'character'
        $seat = Get-SE2ScenarioName $characterIn 'seat' $null 'character'
        Assert-SE2Scenario ($null -eq $seat -or $names[$seat] -ceq 'cockpit') 'character.seat must name a ship''s cockpit block'
        $offset = Get-SE2ScenarioOffset $characterIn 'character'
        $character = [ordered]@{ anchor = $anchor; right = $offset.right; up = $offset.up; forward = $offset.forward; seat = $seat }
    }

    $bindings = @(foreach ($b in @(Get-SE2ScenarioMember $ledgerIn 'bindings' @())) {
        Assert-SE2ScenarioKeys $b @('station', 'port') 'a binding'
        $station = [string](Get-SE2ScenarioMember $b 'station' '')
        Assert-SE2Scenario ($station -cmatch $script:SE2ScenarioStationPattern) "binding station '$station'"
        $port = Get-SE2ScenarioName $b 'port' $null 'binding'
        Assert-SE2Scenario ($null -ne $port) 'a binding needs a port'
        Assert-SE2Scenario ($names[$port] -ceq 'port') "binding port '$port' must name a station's port"
        [ordered]@{ station = $station; block = $port }
    })
    Assert-SE2Scenario ($bindings.Count -le 8) 'bindings: at most 8'
    Assert-SE2Scenario ($bindings.Count -eq 0 -or $exchange) 'bindings need the Exchange (ledger.exchange true)'
    Assert-SE2Scenario (@($bindings | ForEach-Object { $_.block } | Sort-Object -Unique).Count -eq $bindings.Count) 'a port is bound once'
    Assert-SE2Scenario ($bindings.Count -eq 0 -or $settle -ge 65) 'a bind needs settleSeconds 65 or more (the host''s 60 s settle window)'
    # The game turns a static grid that finds no voxel to anchor to into a dynamic one (GridsNeedSupport, on by default),
    # and the Exchange binds and reads only ports on static grids. EmptyWorld has no voxels, so its stations end dynamic.
    $isolatedStations = @($entities | Where-Object { $_.isolated })
    Assert-SE2Scenario ($world -cne 'EmptyWorld' -or ($bindings.Count -eq 0 -and $isolatedStations.Count -eq 0)) 'EmptyWorld has no voxels to anchor a station, so the game makes its grids dynamic and the Exchange cannot bind or read their ports: use SurvivalNOFTUE for bindings and isolated stations'

    $inventory = @(foreach ($d in @(Get-SE2ScenarioMember $File 'inventory' @())) {
        Assert-SE2ScenarioKeys $d @('block', 'item', 'units') 'an inventory seed'
        $block = Get-SE2ScenarioName $d 'block' $null 'inventory'
        Assert-SE2Scenario ($null -ne $block) 'an inventory seed needs a block'
        Assert-SE2Scenario ($names.ContainsKey($block) -and $names[$block] -cne 'grid') "inventory block '$block' must name a block"
        $item = [string](Get-SE2ScenarioMember $d 'item' '')
        Assert-SE2Scenario ($item -ceq 'IronOre') "inventory item '$item': only IronOre is gated for now"
        Assert-SE2Scenario ($Library.items.ContainsKey($item)) "inventory item '$item' (blocks.json items: $(@($Library.items.Keys | Sort-Object) -join ', '))"
        $units = Get-SE2ScenarioNumber $d 'units' 0 0 100000 'inventory'
        Assert-SE2Scenario ($units -gt 0) 'inventory units must be above 0'
        [ordered]@{ block = $block; item = $Library.items[$item]; units = [decimal]$units; itemName = $item }
    })
    Assert-SE2Scenario ($inventory.Count -le 16) 'inventory: at most 16 seeds'

    $gatesIn = Get-SE2ScenarioMember $File 'gates' ([pscustomobject]@{})
    Assert-SE2ScenarioKeys $gatesIn @('distances', 'characterMaxMeters', 'maxDriftMeters') 'gates'
    $distances = @(foreach ($g in @(Get-SE2ScenarioMember $gatesIn 'distances' @())) {
        Assert-SE2ScenarioKeys $g @('from', 'to', 'min', 'max') 'a distance gate'
        foreach ($end in @('from', 'to')) {
            $v = [string](Get-SE2ScenarioMember $g $end '')
            Assert-SE2Scenario ($v -ceq 'character' -or $names.ContainsKey($v)) "distance gate $end '$v' must name an entity, a block or character"
        }
        $min = Get-SE2ScenarioMember $g 'min' $null
        $max = Get-SE2ScenarioMember $g 'max' $null
        Assert-SE2Scenario ($null -ne $min -or $null -ne $max) 'a distance gate needs min or max'
        [ordered]@{ from = [string]$g.from; to = [string]$g.to
            min = $(if ($null -ne $min) { Get-SE2ScenarioNumber $g 'min' 0 0 100000 'distance gate' } else { $null })
            max = $(if ($null -ne $max) { Get-SE2ScenarioNumber $g 'max' 0 0 100000 'distance gate' } else { $null }) }
    })

    $scenario = [ordered]@{
        name = $name; world = $world; prefix = $prefix; settleSeconds = $settle
        ledger = [ordered]@{ active = $active; exchange = $exchange; trading = $trading; bindings = $bindings }
        entities = @($entities); character = $character; inventory = $inventory
        gates = [ordered]@{ distances = $distances
            characterMaxMeters = (Get-SE2ScenarioNumber $gatesIn 'characterMaxMeters' 3 0 100000 'gates')
            maxDriftMeters = (Get-SE2ScenarioNumber $gatesIn 'maxDriftMeters' 0.25 0 100000 'gates') }
        names = $names; gridOf = $gridOf
    }
    $scenario['plan'] = New-SE2ScenarioPlan $scenario
    return $scenario
}

# The driver's plan (LedgerScenarioPlan.cs): every member present, camelCase, entities in build order.
function New-SE2ScenarioPlan($Scenario) {
    $entities = @(foreach ($e in $Scenario.entities) {
        [ordered]@{ name = $e.name; kind = $e.kind; anchor = $e.anchor; right = $e.right; up = $e.up; forward = $e.forward; surface = $e.surface
            lift = $e.lift; level = $e.level; facing = $e.facing; motion = $e.motion; dampeners = $e.dampeners; dropMargin = $e.dropMargin
            owned = $e.owned; isolated = $e.isolated; dock = $e['dock']
            blocks = @(foreach ($b in $e.blocks) { [ordered]@{ name = $b.name; prefab = $b.prefab; role = $b.role; anchor = $b.anchor; side = $b.side; thrust = $b.thrust; cell = $b.cell } }) }
    })
    return [ordered]@{
        schema = $script:SE2ScenarioPlanSchema; name = $Scenario.name; world = $Scenario.world; prefix = $Scenario.prefix
        entities = $entities; character = $Scenario.character; exchange = $Scenario.ledger.exchange
        bindings = @($Scenario.ledger.bindings | ForEach-Object { [ordered]@{ station = $_.station; block = $_.block } })
        inventory = @($Scenario.inventory | ForEach-Object { [ordered]@{ block = $_.block; item = $_.item; units = $_.units } })
        settleSeconds = $Scenario.settleSeconds
    }
}

function ConvertTo-SE2ScenarioPlanJson($Scenario) { $Scenario.plan | ConvertTo-Json -Depth 16 -Compress }

# Writes scenario-plan.json into a run folder (ASCII; the plan carries only ASCII names and numbers).
function Write-SE2ScenarioPlan($Scenario, [string]$RunDir) {
    $path = Join-Path $RunDir $script:SE2ScenarioPlanName
    $json = ConvertTo-SE2ScenarioPlanJson $Scenario
    Assert-SE2Scenario ($json.Length -le 262144) 'the compiled plan is over 256 KiB'
    [IO.File]::WriteAllText($path, $json, (New-Object Text.ASCIIEncoding))
    return $path
}

# The run's own settings.json, written only when the scenario turns trading on (absent means off).
function Write-SE2ScenarioSettings($Scenario, [string]$AppData) {
    if (-not $Scenario.ledger.trading) { return $null }
    $dir = Join-Path $AppData 'IndustrialFrontier'
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $path = Join-Path $dir 'settings.json'
    '{"IFExchangeTrading":true}' | Set-Content -LiteralPath $path -Encoding ascii
    return $path
}

# ---- gates -------------------------------------------------------------------------------------------------------
function New-SE2ScenarioGate([string]$Id, [bool]$Pass, $Detail = $null) { [ordered]@{ id = $Id; pass = $Pass; detail = $Detail } }

function Get-SE2ScenarioDistance($A, $B) {
    if ($null -eq $A -or $null -eq $B -or @($A).Count -ne 3 -or @($B).Count -ne 3) { return $null }
    $dx = [double]$A[0] - [double]$B[0]; $dy = [double]$A[1] - [double]$B[1]; $dz = [double]$A[2] - [double]$B[2]
    return [Math]::Round([Math]::Sqrt($dx * $dx + $dy * $dy + $dz * $dz), 2)
}

function Get-SE2ScenarioPosition($Scenario, $Verify, [string]$Name) {
    if ($Name -ceq 'character') { return (Get-SE2ScenarioMember (Get-SE2ScenarioMember $Verify 'character' $null) 'position' $null) }
    $full = $Scenario.prefix + $Name
    foreach ($entity in @(Get-SE2ScenarioMember $Verify 'entities' @())) {
        if ([string](Get-SE2ScenarioMember $entity 'name' $null) -ceq $full) { return (Get-SE2ScenarioMember $entity 'position' $null) }
        foreach ($block in @(Get-SE2ScenarioMember $entity 'blockFacts' @())) {
            if ([string](Get-SE2ScenarioMember $block 'name' $null) -ceq $full) { return (Get-SE2ScenarioMember $block 'position' $null) }
        }
    }
    return $null
}

# The generic gates over one scenarioVerify record (the check launch's, from the loaded save). $Build carries the build
# launch's phase facts (scenarioSpawn, scenarioDeposit, scenarioSetUp, scenarioBind, scenarioSeat errors), or $null.
function Get-SE2ScenarioGates($Scenario, $Verify, $Build = $null) {
    $gates = New-Object System.Collections.ArrayList
    $add = { param($id, $pass, $detail) $null = $gates.Add((New-SE2ScenarioGate $id ([bool]$pass) $detail)) }
    if ($null -eq $Verify) { & $add 'verifyRecord' $false 'no scenarioVerify record'; return @($gates) }
    & $add 'verifyRecord' (-not (Get-SE2ScenarioMember $Verify 'errorType' $null)) (Get-SE2ScenarioMember $Verify 'errorType' $null)
    & $add 'scanNotTruncated' ((Get-SE2ScenarioMember $Verify 'scanTruncated' $null) -eq $false) (Get-SE2ScenarioMember $Verify 'scanTruncated' $null)
    if ($null -ne $Build) {
        foreach ($phase in @($Build.Keys)) { & $add ('build:' + $phase) (-not $Build[$phase]) $Build[$phase] }
    }
    $records = @{}
    foreach ($entity in @(Get-SE2ScenarioMember $Verify 'entities' @())) { $records[[string](Get-SE2ScenarioMember $entity 'entity' $null)] = $entity }
    $seeded = @{}
    foreach ($seed in $Scenario.inventory) { $seeded[$seed.block] = $seed }
    # Both ends of every declared dock: these connectors must read connected, every other one unconnected.
    $docked = @(foreach ($e in $Scenario.entities) { if ($e['dock']) { $e['dock']; @($e.blocks | Where-Object { $_.role -ceq 'connector' })[0].name } })
    foreach ($e in $Scenario.entities) {
        $r = $records[$e.name]
        $id = $e.kind + ':' + $e.name
        if ($null -eq $r -or (Get-SE2ScenarioMember $r 'found' $null) -ne $true) { & $add ($id + ':found') $false 'grid not found'; continue }
        & $add ($id + ':found') $true (Get-SE2ScenarioMember $r 'position' $null)
        $facts = @{}
        foreach ($b in @(Get-SE2ScenarioMember $r 'blockFacts' @())) { $facts[[string](Get-SE2ScenarioMember $b 'name' '')] = $b }
        $missing = @($e.blocks | Where-Object { $null -eq $facts[$Scenario.prefix + $_.name] -or $facts[$Scenario.prefix + $_.name].found -ne $true } | ForEach-Object { $_.name })
        $planned = Get-SE2ScenarioMember $r 'planned' $null
        & $add ($id + ':blocks') ($missing.Count -eq 0 -and $null -ne $planned -and [int](Get-SE2ScenarioMember $r 'blocks' $null) -eq [int]$planned -and [int]$planned -eq @($e.blocks).Count) `
            ([ordered]@{ blocks = (Get-SE2ScenarioMember $r 'blocks' $null); planned = $planned; declared = @($e.blocks).Count; missing = $missing })
        foreach ($b in $e.blocks) {
            $f = $facts[$Scenario.prefix + $b.name]
            if ($null -eq $f -or (Get-SE2ScenarioMember $f 'found' $null) -ne $true) { continue }
            if ($b.role -ceq 'connector' -and $docked -ccontains $b.name) { & $add ('connector:' + $b.name + ':connected') ((Get-SE2ScenarioMember $f 'connected' $null) -eq $true) (Get-SE2ScenarioMember $f 'connected' $null) }
            elseif ($b.role -ceq 'connector') { & $add ('connector:' + $b.name + ':unconnected') ((Get-SE2ScenarioMember $f 'connected' $null) -eq $false) (Get-SE2ScenarioMember $f 'connected' $null) }
            if ($b.role -ceq 'port') {
                & $add ('port:' + $b.name + ':keyed') ([bool](Get-SE2ScenarioMember $f 'key' $null)) (Get-SE2ScenarioMember $f 'key' $null)
                if ($e.isolated) { & $add ('port:' + $b.name + ':isolated') ([string](Get-SE2ScenarioMember $f 'writers' '') -ceq 'Isolated') ([ordered]@{ writers = (Get-SE2ScenarioMember $f 'writers' $null); failure = (Get-SE2ScenarioMember $f 'failure' $null) }) }
            }
            if ($seeded.ContainsKey($b.name)) {
                $seed = $seeded[$b.name]
                $ore = Get-SE2ScenarioMember $f 'ore' $null
                $pass = ($null -ne $ore -and [decimal]$ore -eq [decimal]$seed.units)
                & $add ('inventory:' + $b.name) $pass ([ordered]@{ item = $seed.itemName; units = $seed.units; ironOre = $ore })
            } elseif ($b.role -ceq 'cargo') {
                & $add ('cargo:' + $b.name + ':empty') ((Get-SE2ScenarioMember $f 'stacks' $null) -eq 0) (Get-SE2ScenarioMember $f 'stacks' $null)
            }
        }
        if ($e.kind -ceq 'ship') {
            $roles = @($e.blocks | ForEach-Object { $_.role } | Sort-Object -Unique)
            $absent = @($(if ($e.flies) { $script:SE2ScenarioShipRoles } else { $script:SE2ScenarioBargeRoles }) | Where-Object { $roles -cnotcontains $_ })
            $thrust = @(Get-SE2ScenarioMember $r 'thrustDirections' @())
            & $add ($id + ':roles') ($absent.Count -eq 0 -and ($thrust.Count -eq 6 -or -not $e.flies)) ([ordered]@{ missingRoles = $absent; thrustDirections = $thrust })
            & $add ($id + ':cargoReachesConnector') ((Get-SE2ScenarioMember $r 'cargoReachesConnector' $null) -eq $true) ([ordered]@{ reaches = (Get-SE2ScenarioMember $r 'cargoReachesConnector' $null); error = (Get-SE2ScenarioMember $r 'reachError' $null) })
            $powerable = [int](Get-SE2ScenarioMember $r 'powerable' 0)
            $supplied = [int](Get-SE2ScenarioMember $r 'supplied' 0)
            if ($e.flies) { & $add ($id + ':powered') ($powerable -gt 0 -and $supplied -eq $powerable) ([ordered]@{ powerable = $powerable; supplied = $supplied }) }
            if ($e.owned) { & $add ($id + ':owned') ((Get-SE2ScenarioMember $r 'ownedByLocal' $null) -eq $true) (Get-SE2ScenarioMember $r 'ownedByLocal' $null) }
            $drift = Get-SE2ScenarioMember $r 'driftMeters' $null
            & $add ($id + ':settled') ($null -ne $drift -and [double]$drift -le [double]$Scenario.gates.maxDriftMeters) $drift
        }
    }
    foreach ($g in $Scenario.gates.distances) {
        $d = Get-SE2ScenarioDistance (Get-SE2ScenarioPosition $Scenario $Verify $g.from) (Get-SE2ScenarioPosition $Scenario $Verify $g.to)
        $pass = $null -ne $d -and ($null -eq $g.min -or $d -ge [double]$g.min) -and ($null -eq $g.max -or $d -le [double]$g.max)
        & $add ('distance:' + $g.from + '-' + $g.to) $pass ([ordered]@{ meters = $d; min = $g.min; max = $g.max })
    }
    $characterFacts = Get-SE2ScenarioMember $Verify 'character' $null
    & $add 'character:found' ((Get-SE2ScenarioMember $characterFacts 'found' $null) -eq $true) $null
    if ($null -ne $Scenario.character) {
        $c = $Scenario.character
        if ($c.seat) {
            $seatedIn = Get-SE2ScenarioMember $characterFacts 'seatedIn' $null
            & $add ('character:seated:' + $c.seat) ([string]$seatedIn -ceq ($Scenario.prefix + $c.seat)) $seatedIn
        } elseif ($c.anchor) {
            # The declared spot is the anchor's site plus the offset; the anchor's grid origin sits within a metre or so of its
            # site, so the character's distance from that origin must match the offset's length within characterMaxMeters.
            $expected = [Math]::Sqrt($c.right * $c.right + $c.up * $c.up + $c.forward * $c.forward)
            $d = Get-SE2ScenarioDistance (Get-SE2ScenarioPosition $Scenario $Verify 'character') (Get-SE2ScenarioPosition $Scenario $Verify $c.anchor)
            & $add 'character:atSpot' ($null -ne $d -and [Math]::Abs($d - $expected) -le [double]$Scenario.gates.characterMaxMeters) ([ordered]@{ fromAnchorMeters = $d; expected = [Math]::Round($expected, 2) })
        }
    }
    $ledger = Get-SE2ScenarioMember $Verify 'ledger' $null
    $mode = [string](Get-SE2ScenarioMember $ledger 'sessionMode' '')
    & $add 'ledger:active' (($mode -ceq 'Active') -eq [bool]$Scenario.ledger.active) $mode
    & $add 'ledger:exchange' ((Get-SE2ScenarioMember $ledger 'exchange' $null) -eq [bool]$Scenario.ledger.exchange) (Get-SE2ScenarioMember $ledger 'exchange' $null)
    & $add 'ledger:trading' ((Get-SE2ScenarioMember $ledger 'tradingOptIn' $null) -eq [bool]$Scenario.ledger.trading) (Get-SE2ScenarioMember $ledger 'tradingOptIn' $null)
    $bound = @(Get-SE2ScenarioMember $ledger 'bindings' @())
    $keys = @{}
    foreach ($entity in @(Get-SE2ScenarioMember $Verify 'entities' @())) {
        foreach ($b in @(Get-SE2ScenarioMember $entity 'blockFacts' @())) { $k = Get-SE2ScenarioMember $b 'key' $null; if ($k) { $keys[[string](Get-SE2ScenarioMember $b 'name' '')] = [string]$k } }
    }
    # A station listed again was rebound: its last entry is the port it must have.
    $last = @{}
    foreach ($b in @($Scenario.ledger.bindings)) { $last[[string]$b['station']] = [string]$keys[$Scenario.prefix + $b['block']] }
    $expectedBindings = @($last.Keys | ForEach-Object { $_ + '=' + $last[$_] } | Sort-Object)
    $actualBindings = @($bound | ForEach-Object { [string](Get-SE2ScenarioMember $_ 'station' $null) + '=' + [string](Get-SE2ScenarioMember $_ 'key' $null) } | Sort-Object)
    & $add 'ledger:bindings' (($expectedBindings -join '|') -ceq ($actualBindings -join '|')) ([ordered]@{ expected = $expectedBindings; actual = $actualBindings })
    return @($gates)
}

# The build launch's phase facts for the gates: each phase name -> its errorType (null when clean).
function Get-SE2ScenarioBuildFacts($Scenario, [object[]]$Events) {
    $facts = [ordered]@{}
    $byPhase = { param($phase) @($Events | Where-Object { [string](Get-SE2ScenarioMember $_ 'phase' '') -ceq $phase }) }
    $spawn = @(& $byPhase 'scenarioSpawn')
    $facts['spawn'] = $(if ($spawn.Count -eq 0) { 'noSpawnRecord' } else { Get-SE2ScenarioMember $spawn[-1] 'errorType' $null })
    if ($spawn.Count) {
        $failures = @()
        foreach ($p in $spawn[-1].PSObject.Properties) {
            if ($p.Name -like '*:layoutFailures' -and @($p.Value).Count) { $failures += ($p.Name + '=' + (@($p.Value) -join ',')) }
            if ($p.Name -like '*:inScene' -and $p.Value -ne $true) { $failures += $p.Name }
            if ($p.Name -like '*:surface' -and $p.Value -eq $false) { $failures += $p.Name }
            if ($p.Name -like '*:prefabMissing') { $failures += ($p.Name + '=' + $p.Value) }
        }
        if ($failures.Count) { $facts['layout'] = ($failures -join '; ') } else { $facts['layout'] = $null }
    }
    foreach ($ship in @($Scenario.entities | Where-Object { $_['dock'] })) {
        $dock = @(& $byPhase 'scenarioDock' | Where-Object { [string](Get-SE2ScenarioMember $_ 'ship' $null) -ceq $ship.name })
        $facts['dock:' + $ship.name] = $(if ($dock.Count -eq 0) { 'noDockRecord' } else { Get-SE2ScenarioMember $dock[-1] 'errorType' $null })
    }
    $deposits = @(& $byPhase 'scenarioDeposit')
    $facts['deposits'] = $(if ($deposits.Count -ne @($Scenario.inventory).Count) { "deposits $($deposits.Count) of $(@($Scenario.inventory).Count)" }
        else { $bad = @($deposits | Where-Object { (Get-SE2ScenarioMember $_ 'errorType' $null) } | ForEach-Object { [string](Get-SE2ScenarioMember $_ 'block' $null) + ':' + (Get-SE2ScenarioMember $_ 'errorType' $null) }); if ($bad.Count) { $bad -join ',' } else { $null } })
    if ($Scenario.ledger.exchange) {
        $setUp = @(& $byPhase 'scenarioSetUp')
        $facts['setUp'] = $(if ($setUp.Count -eq 0) { 'noSetUp' } else { Get-SE2ScenarioMember $setUp[-1] 'errorType' $null })
    }
    foreach ($station in @($Scenario.ledger.bindings | ForEach-Object { [string]$_['station'] } | Select-Object -Unique)) {
        # One event per declared bind (a rebind is a second one); the first error is the fact.
        $want = @($Scenario.ledger.bindings | Where-Object { [string]$_['station'] -ceq $station }).Count
        $bind = @(& $byPhase 'scenarioBind' | Where-Object { [string](Get-SE2ScenarioMember $_ 'station' $null) -ceq $station })
        $errors = @($bind | ForEach-Object { Get-SE2ScenarioMember $_ 'errorType' $null } | Where-Object { $_ })
        $facts['bind:' + $station] = $(if ($bind.Count -eq 0) { 'noBind' } elseif ($errors.Count) { $errors[0] } elseif ($bind.Count -ne $want) { "binds $($bind.Count) of $want" } else { $null })
    }
    if ($null -ne $Scenario.character) {
        $moves = @(& $byPhase 'scenarioTeleport' | Where-Object { (Get-SE2ScenarioMember $_ 'errorType' $null) })
        $facts['teleport'] = $(if ($moves.Count) { @($moves | ForEach-Object { [string](Get-SE2ScenarioMember $_ 'to' $null) + ':' + (Get-SE2ScenarioMember $_ 'errorType' $null) }) -join ',' } else { $null })
        if ($Scenario.character.seat) {
            $seat = @(& $byPhase 'scenarioSeat')
            $facts['seat'] = $(if ($seat.Count -eq 0) { 'noSeatRecord' } else { Get-SE2ScenarioMember $seat[-1] 'errorType' $null })
        }
    }
    return $facts
}

# scenario-report.json: the scenario, where its seed is, every gate, and the verify facts the gates read.
function New-SE2ScenarioReport($Scenario, [string]$ScenarioFile, $Gates, $Verify, [hashtable]$RunIds, [string]$SeedSaveDir) {
    $failed = @($Gates | Where-Object { -not $_.pass } | ForEach-Object { $_.id })
    return [ordered]@{
        schema = $script:SE2ScenarioReportSchema
        scenario = $Scenario.name
        scenarioFile = [IO.Path]::GetFileName($ScenarioFile)
        world = $Scenario.world
        passed = ($failed.Count -eq 0)
        failed = $failed
        runIds = $RunIds
        seedSaveDir = $SeedSaveDir
        gates = @($Gates)
        verify = $Verify
    }
}

function Write-SE2ScenarioReport($Report, [string]$Path) {
    [IO.File]::WriteAllText($Path, ($Report | ConvertTo-Json -Depth 24), (New-Object Text.UTF8Encoding $false))
    return $Path
}
