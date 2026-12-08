# Policy tests for the visible real-input check (probes/visible-check). No game, no window, no input: source checks of the
# driver's safety rules and the pure verdicts (VisibleCheck.Verdicts.ps1) on synthetic visible-state objects.
# PowerShell 5.1 and 7 compatible.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$folder = Join-Path $repo 'probes/visible-check'
$driverPath = Join-Path $folder 'Invoke-VisibleCheck.ps1'
$verdictsPath = Join-Path $folder 'VisibleCheck.Verdicts.ps1'
. $verdictsPath

function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }

# ---- both scripts parse in this PowerShell ----
foreach ($path in @($driverPath, $verdictsPath)) {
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
        '\[string\]\$LedgerBuildManifest', '\[string\]\$SeedSave', '\[string\]\$PackageDir', '\[string\]\$ProbeDll', '\[string\]\$SeedDir')) {
    Assert-True ($driver -match $pattern) "driver parameter missing: $pattern"
}
Assert-True ($driver.Contains("if (`$WorkDir.StartsWith(`$RepoRoot, [StringComparison]::OrdinalIgnoreCase))")) 'the work folder must be refused inside the repo'
Assert-True ($driver.Contains("`$WorkDir -match '[\s"";]'")) 'the work folder must be refused with spaces or quotes'

# ---- safety: refuse, stop, pause ----
foreach ($needle in @(
        'Get-ForeignSE2', "Get-Process -Name 'cod'", 'FreePhysicalMemory', "Join-Path `$WorkDir 'STOP'",
        "Stop-R01 'STOP file'", "Stop-R01 ('pause file '", "Stop-R01 'a cod process started'", "Stop-R01 'deadline passed'",
        "Enter-R01Pause 'human keyboard or mouse input'", "Enter-R01Pause 'the game window lost the foreground'",
        "Join-Path `$RunDir 'PAUSED'", '-Action Watchdog -RunDir','Test-CodRunning', '(Test-Path -LiteralPath $PauseFile)')) {
    Assert-True ($driver.Contains($needle)) "driver safety check missing: $needle"
}
# R01 starts only after its preflight (which includes the safety problems) passed.
Assert-True ($driver -match '(?s)function Invoke-R01 \{\s+\$pf = Test-R01Preflight\s+if \(\$pf\.Problems\.Count\) \{ Fail') 'R01 must run its preflight first'
Assert-True ($driver -match '(?s)function Test-R01Preflight \{.*?Get-SafetyProblems') 'the R01 preflight must include the safety checks'
# Visible launch: -windowed, never -hiddenWindow, the visible flag only, never the Debug Menu or panel-probe flags.
Assert-True ($driver.Contains("`$start.EnvironmentVariables['IF_R00_LEDGER_VISIBLE'] = '1'")) 'the visible flag must be set'
Assert-True (-not ($driver -match "EnvironmentVariables\['IF_R00_LEDGER_(DEBUG|PANEL)")) 'the visible run must not set the debug or panel flags'
Assert-True (-not $driver.Contains("'-hiddenWindow'")) 'the visible check never launches hidden'
Assert-True ($driver.Contains("New-SE2LedgerProbe -RunId `$runId -Spike Visible")) 'the R01 run uses the Visible spike'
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
Assert-True (Test-VCPanelVerdict (New-State @{} @{ panel = 'None' }) $false).Pass 'panel closed'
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
