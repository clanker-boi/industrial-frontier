# EDGE-013 ledger save/reload helpers for Test-SE2Lifecycle.ps1 -Mode Ledger. Everything below the
# package check is pure and synthetic-testable (tests/scripts/Test-LedgerSmokePolicy.ps1); no game
# lookup, DLL load or native process. Requires SE2.Common.ps1, SE2.SaveGuard.ps1 and
# SE2.MarkerSmoke.ps1 (Get-SE2EventValue, Test-SE2EventSequence). PowerShell 5.1 and 7 compatible.

$script:SE2LedgerNames = @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll', 'IndustrialFrontier.SE2.LedgerDriver.dll', 'IndustrialFrontier.SE2.SaveProbe.dll')
# A pre-SaveProbe ledger build (the R00 v1 build that V2InV1 loads) ships only these three DLLs.
$script:SE2LedgerNamesV1 = @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll', 'IndustrialFrontier.SE2.LedgerDriver.dll')
$script:SE2LedgerPlugins = @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.SE2.LedgerDriver.dll')

# The compile-only ledger package (Build-SE2Ledger.ps1): exactly the four allowlisted DLLs, no
# package, full-hash pinned, production plugin loaded before the test driver. The standalone save probe is
# staged but is not in the pinned load order: only the PlayerLateDeclare case loads it, beside the Player plugin.
# -Names picks the exact allowlist: the current four, or SE2LedgerNamesV1 for an older pinned build.
function Copy-SE2LedgerSmokeBuild {
    param([string]$ManifestPath, [string]$ExpectedSource, [string]$GameIdentity, [string]$Destination, [string[]]$Names = $script:SE2LedgerNames)
    Assert-SE2SaveCondition (($Names -join ';') -ceq ($script:SE2LedgerNames -join ';') -or ($Names -join ';') -ceq ($script:SE2LedgerNamesV1 -join ';')) 'ledger file list'
    Assert-SE2NoReparseAncestor $ManifestPath
    $manifest = Read-SE2GuardJson $ManifestPath
    Assert-SE2SaveCondition ($manifest.schema -eq 1 -and $manifest.kind -ceq 'compile-only-ledger-plugin' -and
        $manifest.sourceRevision -ceq $ExpectedSource -and (Test-SE2False $manifest.sourceDirty) -and
        (Test-SE2True $manifest.noLaunch) -and $null -eq $manifest.package -and
        (Get-SE2PreparedIdentity $manifest.game) -ceq $GameIdentity) 'ledger build provenance'
    Assert-SE2SaveCondition ((@($manifest.plugins) -join ';') -ceq ($script:SE2LedgerPlugins -join ';')) 'ledger plugin load order'
    $directory = Join-Path (Split-Path -Parent (Resolve-Path -LiteralPath $ManifestPath).Path) 'deploy'
    Assert-SE2NoReparseAncestor $directory
    Assert-SE2NoReparseAncestor $Destination
    $entries = @(Get-ChildItem -LiteralPath $directory -Force)
    Assert-SE2SaveCondition ($entries.Count -eq $Names.Count -and @($manifest.files).Count -eq $Names.Count) 'ledger file count'
    foreach ($name in $Names) {
        $entry = @($entries | Where-Object { $_.Name -ceq $name })
        $record = @($manifest.files | Where-Object { $_.name -ceq $name })
        Assert-SE2SaveCondition ($entry.Count -eq 1 -and -not $entry[0].PSIsContainer -and $record.Count -eq 1 -and
            [string]$record[0].sha256 -cmatch '^[0-9A-F]{64}$') 'ledger file allowlist'
        Assert-SE2NoReparseAncestor $entry[0].FullName
        Assert-SE2SaveCondition ((Get-FileHash -LiteralPath $entry[0].FullName -Algorithm SHA256).Hash -ceq $record[0].sha256) 'ledger source bytes changed'
    }
    foreach ($name in $Names) {
        $target = Join-Path $Destination $name
        Copy-Item -LiteralPath (Join-Path $directory $name) -Destination $target -ErrorAction Stop
        $record = @($manifest.files | Where-Object { $_.name -ceq $name })
        Assert-SE2SaveCondition ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ceq $record[0].sha256) 'ledger staged bytes changed'
    }
    return $Names
}

# ledger-probe.json for LedgerDriverConfig. Explicit 'D' strings keep PS5.1 and PS7 JSON identical.
function New-SE2LedgerProbe {
    param([string]$RunId, [int]$Steps = 0, [switch]$Fill, [switch]$Initialize, [string]$SaveName, [string]$Plant,
        [ValidateSet('Absent', 'Exercise')][string]$Panel, [ValidateSet('Probe', 'Panel', 'PanelAbsent', 'Visual', 'Input')][string]$Ui, [switch]$Perf,
        [Collections.IDictionary]$Fixture, [ValidateSet('Withhold', 'OnSavedEntry', 'EnableFlow')][string]$Declare, [switch]$FrameHistory,
        [ValidateSet('Survey', 'Verify', 'AnchorSurvey', 'AnchorVerify', 'W1bSurvey', 'W1bVerify', 'W2Survey', 'W2Verify', 'W3Survey', 'W3Perf', 'W3Kill', 'W3Reload', 'W4Survey', 'W4Copy', 'VisibleSeed', 'FlightSeed', 'Visible', 'Scenario', 'ScenarioCheck', 'Snapshot')][string]$Spike, [ValidateSet('Fresh', 'Reload')][string]$Economy)
    Assert-SE2SaveCondition ($Steps -ge 0 -and $Steps -le 256) 'ledger steps'
    $probe = [ordered]@{ RunId = [Guid]::ParseExact($RunId, 'N').ToString('D'); Steps = $Steps
        Fill = [bool]$Fill; Initialize = [bool]$Initialize }
    if ($SaveName) {
        Assert-SE2SaveCondition ($SaveName -ceq ('IF-R00-' + $RunId)) 'ledger save name'
        $probe['SaveName'] = $SaveName
    }
    if ($Plant) {
        # The Exchange plant exists only for the R01 N2a EconomyTick case's fresh launch.
        Assert-SE2SaveCondition (($Plant -ceq 'FutureVersion' -or $Plant -ceq 'Oversize' -or ($Plant -ceq 'Exchange' -and $Economy -ceq 'Fresh')) -and
            -not $Fill -and -not $Initialize) 'ledger plant'
        $probe['Plant'] = $Plant
    }
    if ($Panel) {
        Assert-SE2SaveCondition ($Steps -eq 0 -and -not $Fill -and -not $Initialize -and -not $SaveName -and -not $Plant) 'ledger panel'
        $probe['Panel'] = $Panel
    }
    if ($Ui) {
        # Only the mod panel exercise saves, after the UI has closed. Visual (PanelVisual) only records frame-history GIFs.
        Assert-SE2SaveCondition (($Ui -cin 'Probe', 'Panel', 'PanelAbsent', 'Visual', 'Input') -and $Steps -eq 0 -and -not $Fill -and -not $Initialize -and
            ([bool]$SaveName -eq ($Ui -ceq 'Panel')) -and -not $Plant -and -not $Panel -and ($Ui -cne 'Visual' -or $FrameHistory)) 'ledger ui probe'
        $probe['Ui'] = $Ui
    }
    if ($Perf) {
        Assert-SE2SaveCondition ($Steps -eq 0 -and -not ($Fill -or $Initialize -or $SaveName -or $Plant -or $Panel -or $Ui)) 'ledger performance probe'
        $probe['Perf'] = $true
    }
    if ($Fixture) {
        # ADR-008: the physical fixture script runs alone; any save follows it (SE2.LedgerFixture.ps1 builds it).
        Assert-SE2SaveCondition ($Steps -eq 0 -and -not ($Fill -or $Plant -or $Panel -or $Ui -or $Perf) -and
            @($Fixture.Operations).Count -ge 1 -and @($Fixture.Operations).Count -le 16) 'ledger fixture script'
        $probe['Fixture'] = $Fixture
    }
    if ($Declare) {
        # R00.5 phase 3 opt-in spike: the ledger stays disabled. Withhold runs no steps; either mode may save its run.
        # R00.5 phase 4 EnableFlow: no steps, and this run's own save (the flow saves it in place and reloads it).
        Assert-SE2SaveCondition (-not ($Fill -or $Initialize -or $Plant -or $Panel -or $Ui -or $Perf -or $Fixture) -and
            ($Declare -ceq 'OnSavedEntry' -or $Steps -eq 0) -and ($Declare -cne 'EnableFlow' -or $SaveName)) 'ledger declare mode'
        $probe['Declare'] = $Declare
    }
    if ($Spike) {
        # R01 W1 spike window (docs/integration/R01-SPIKES.md): runs alone. Survey writes in a fresh fixture world and
        # saves its own run; Verify only reads that save and never saves.
        Assert-SE2SaveCondition ($Steps -eq 0 -and -not ($Fill -or $Plant -or $Panel -or $Ui -or $Perf -or $Fixture -or $Declare) -and
            ($Spike -ceq 'Scenario' -or [bool]$Initialize -eq ($Spike -cin 'W2Survey', 'W3Survey', 'W4Survey', 'VisibleSeed', 'FlightSeed')) -and
            ([bool]$SaveName -eq ($Spike -cin 'Survey', 'AnchorSurvey', 'W1bSurvey', 'W2Survey', 'W3Survey', 'W4Survey', 'VisibleSeed', 'FlightSeed', 'Scenario'))) 'ledger spike'
        $probe['Spike'] = $Spike
    }
    if ($Economy) {
        # R01 N2a EconomyTick: read-only sampling of the product tick, alone. Fresh plants the Exchange ledger and saves its
        # own run; Reload loads that save with no plant and never saves.
        Assert-SE2SaveCondition ($Steps -eq 0 -and -not ($Fill -or $Initialize -or $Panel -or $Ui -or $Perf -or $Fixture -or $Declare -or $Spike) -and
            ([bool]$SaveName -eq ($Economy -ceq 'Fresh')) -and (($Plant -ceq 'Exchange') -eq ($Economy -ceq 'Fresh')) -and
            ($Economy -ceq 'Fresh' -or -not $Plant)) 'ledger economy probe'
        $probe['Economy'] = $Economy
    }
    # Opt-in (-FrameHistoryGif): the driver records the renderer's frame history from world load and dumps GIFs on request.
    if ($FrameHistory) { $probe['FrameHistory'] = $true }
    return $probe
}

function Set-SE2LedgerDebugEnvironment {
    param([Diagnostics.ProcessStartInfo]$StartInfo, [switch]$Enabled)
    $StartInfo.EnvironmentVariables.Remove('IF_R00_LEDGER_DEBUG')
    if ($Enabled) { $StartInfo.EnvironmentVariables['IF_R00_LEDGER_DEBUG'] = '1' }
}

function Set-SE2LedgerPanelEnvironment {
    param([Diagnostics.ProcessStartInfo]$StartInfo, [switch]$Enabled)
    $StartInfo.EnvironmentVariables.Remove('IF_R00_LEDGER_PANEL')
    $StartInfo.EnvironmentVariables.Remove('IF_R00_LEDGER_PANEL_F3')
    if ($Enabled) { $StartInfo.EnvironmentVariables['IF_R00_LEDGER_PANEL'] = '1' }
}

# Per-launch gate shared by every ledger launch: exit 0, the engine-disposal line, zero logged
# warnings (the FirstLogMessageException trap), a window-close-only shutdown, no forced stop, no
# pre-existing process, and no failed phase or foreign-run event.
function Get-SE2LedgerLaunchFailures {
    param($Check, [object[]]$Events, [string]$RunId, [switch]$NoPlugins)
    $failures = New-Object 'Collections.Generic.List[string]'
    if ($Check.exitCode -ne 0) { $failures.Add('exitCode') }
    if (-not $Check.cleanEngineShutdown) { $failures.Add('cleanEngineShutdown') }
    if ($Check.loggedWarningsOrErrors -ne 0) { $failures.Add('loggedWarningsOrErrors') }
    if ($Check.worldLoads -lt 1) { $failures.Add('worldLoads') }
    if ($Check.closeWindowCount -lt 1) { $failures.Add('closeWindowCount') }
    if ($Check.stoppedProcessCount -ne 0) { $failures.Add('stoppedProcessCount') }
    if ($Check.protectedProcessCount -ne 0) { $failures.Add('protectedProcessCount') }
    # EDGE-017: any foreground sample on an owned PID is a constraint violation (popped up / took focus).
    $focusOwned = $(if ($Check -is [Collections.IDictionary]) { $Check['focusOwnedSamples'] } else { Get-SE2EventValue $Check 'focusOwnedSamples' })
    if ($null -ne $focusOwned -and $focusOwned -ne 0) { $failures.Add('focusOwnedSamples') }
    if ($NoPlugins) {
        if ($Check.pluginLoadedTags -ne 0) { $failures.Add('pluginLoadedTags') }
        if (@($Events).Count -ne 0) { $failures.Add('unexpectedEvents') }
        return @($failures)
    }
    if (@($Events).Count -eq 0) { $failures.Add('noEvents') }
    if (@($Events | Where-Object { (Get-SE2EventValue $_ 'runId') -cne $RunId }).Count) { $failures.Add('foreignRunEvent') }
    if (@($Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -match 'Failed$' }).Count) { $failures.Add('failedPhase') }
    return @($failures)
}

# Engine log lines the launch gate counts as loggedWarningsOrErrors. The spike-style cases (Spikes, AnchoredPort, W1b,
# W2, W3) do risky writes (a grid spawn, a RemoveBlock that splits a grid) and drop that one gate item, so an engine
# warning or error that does not crash the game would otherwise leave no trace: every ledger launch keeps the lines
# themselves (clipped, at most $Max), and every case lists its launches that logged any (Get-SE2CaseEngineWarnings).
$script:SE2EngineWarningPattern = ' - [^>]*->  (Warning|Error): '
function Get-SE2LedgerWarningLines {
    param([string[]]$Lines, [int]$Max = 20, [int]$Clip = 300)
    return @(@($Lines | Where-Object { $_ -match $script:SE2EngineWarningPattern }) | Select-Object -First $Max |
        ForEach-Object { if ($_.Length -gt $Clip) { $_.Substring(0, $Clip) } else { $_ } })
}

# One entry per launch that logged engine warnings or errors ('<label>: <count>'), or whose count is missing or not a
# number ('<label>: unknown'), so a missing count is never read as none.
function Get-SE2CaseEngineWarnings {
    param([object[]]$Launches)
    return @(foreach ($launch in @($Launches)) {
            if ($null -eq $launch) { continue }
            $label = [string]$(if ($launch -is [Collections.IDictionary]) { $launch['label'] } else { Get-SE2EventValue $launch 'label' })
            $count = $(if ($launch -is [Collections.IDictionary]) { $launch['loggedWarningsOrErrors'] } else { Get-SE2EventValue $launch 'loggedWarningsOrErrors' })
            if ($null -eq $count -or $count -is [string] -or $count -is [bool] -or $count -isnot [ValueType]) { "${label}: unknown" }
            elseif ($count -ne 0) { "${label}: $count" }
        })
}

# One ledger launch against explicit expectations. Expect keys:
#   Status, Mode            ledgerInit decode status and session mode
#   Initialize              an accepted explicit InitializeForWorld is required (else none at all)
#   Steps                   scripted commands: all applied when Active, all refused otherwise
#   Save                    exactly one saveRequested -> saveCompleted, on disk and in the engine log
#   LoadedSha, LoadedRevision, WorldId   optional: must equal the previous launch's saved values
#   Planted                 a 'planted' event is required and the loaded payload must equal it
#   Message                 required userMessage substring, or $null for no userMessage
# Capture rules: every capture before ledgerReady equals the loaded payload; every capture after
# saveRequested equals the saved payload; a non-Active session only ever captures the loaded bytes.
function Test-SE2LedgerLaunch {
    param([object[]]$Events, [string]$RunId, $Check, [hashtable]$Expect)
    # Strict mode: give every optional key an explicit default so property reads never throw.
    $Expect = $Expect.Clone()
    foreach ($key in @('Status', 'Mode', 'Initialize', 'Steps', 'Save', 'LoadedSha', 'LoadedRevision', 'WorldId', 'Planted', 'Message', 'ExtraRevisions', 'ForcedStop', 'Declare')) {
        if (-not $Expect.ContainsKey($key)) { $Expect[$key] = $null }
    }
    $failures = New-Object 'Collections.Generic.List[string]'
    # ForcedStop (ADR-008 interruption): the launcher's deliberate kill replaces the window-close gate.
    $gate = $(if ($Expect.ForcedStop) { @(Get-SE2FixtureForcedStopFailures -Check $Check -Events $Events -RunId $RunId) }
        else { @(Get-SE2LedgerLaunchFailures -Check $Check -Events $Events -RunId $RunId) })
    foreach ($f in $gate) { $failures.Add($f) }
    $Events = @($Events)
    function Phase($e) { [string](Get-SE2EventValue $e 'phase') }
    $index = @{}
    for ($i = 0; $i -lt $Events.Count; $i++) {
        $p = Phase $Events[$i]
        if (-not $index.ContainsKey($p)) { $index[$p] = New-Object 'Collections.Generic.List[int]' }
        $index[$p].Add($i)
    }
    function At([string]$p) { if ($index.ContainsKey($p)) { return @($index[$p]) } return @() }
    $facts = [ordered]@{ status = $null; mode = $null; loadedSha = $null; loadedBytes = $null; loadedRevision = $null
        worldId = $null; plantedSha = $null; plantedBytes = $null; initialized = $false; applied = 0; refused = 0
        captures = 0; savedSha = $null; savedBytes = $null; savedRevision = $null; savedMode = $null; messages = @() }

    $loaded = @(At 'pluginLoaded')
    $inits = @(At 'ledgerInit')
    $entryReads = @(At 'savedEntryRead')
    if ($Expect.Declare -ceq 'OnSavedEntry') {
        # Opt-in spike: the ledger stays disabled; exactly one saved-entry read declares the component before [Init].
        if ($loaded.Count -ne 1 -or $loaded[0] -ne 0 -or (Get-SE2EventValue $Events[0] 'ledgerEnabled') -ne $false -or
            (Get-SE2EventValue $Events[0] 'declare') -cne 'OnSavedEntry' -or (Get-SE2EventValue $Events[0] 'armed') -ne $true) { $failures.Add('pluginLoaded') }
        $declared = @($entryReads | Where-Object { (Get-SE2EventValue $Events[$_] 'outcome') -ceq 'Declared' })
        if ($entryReads.Count -ne 1 -or $declared.Count -ne 1 -or ($inits.Count -ge 1 -and $declared[0] -gt $inits[0])) { $failures.Add('lateDeclare') }
    } else {
        if ($loaded.Count -ne 1 -or $loaded[0] -ne 0 -or (Get-SE2EventValue $Events[0] 'ledgerEnabled') -ne $true) { $failures.Add('pluginLoaded') }
        if ($entryReads.Count) { $failures.Add('unexpectedSavedEntryRead') }
    }
    $readies = @(At 'ledgerReady')
    if ($inits.Count -ne 1) { $failures.Add('ledgerInitCount') }
    if ($readies.Count -ne 1) { $failures.Add('ledgerReadyCount') }
    if ($inits.Count -ne 1 -or $readies.Count -ne 1) {
        return [pscustomobject]@{ ok = $false; failures = @($failures); facts = $facts }
    }
    $init = $Events[$inits[0]]
    $readyAt = $readies[0]
    if ($readyAt -lt $inits[0]) { $failures.Add('readyBeforeInit') }
    $facts.status = Get-SE2EventValue $init 'status'
    $facts.mode = Get-SE2EventValue $init 'mode'
    $facts.loadedSha = Get-SE2EventValue $init 'sha256'
    $facts.loadedBytes = Get-SE2EventValue $init 'bytes'
    $facts.loadedRevision = Get-SE2EventValue $init 'revision'
    $facts.worldId = Get-SE2EventValue $init 'worldId'
    if ($facts.status -cne $Expect.Status) { $failures.Add('status') }
    if ($facts.mode -cne $Expect.Mode) { $failures.Add('mode') }
    if ([string]$facts.loadedSha -cnotmatch '^[0-9A-F]{64}$') { $failures.Add('loadedSha') }
    if ($Expect.ContainsKey('LoadedSha') -and $null -ne $Expect.LoadedSha -and $facts.loadedSha -cne $Expect.LoadedSha) { $failures.Add('loadedShaMismatch') }
    if ($Expect.ContainsKey('LoadedRevision') -and $null -ne $Expect.LoadedRevision -and $facts.loadedRevision -ne $Expect.LoadedRevision) { $failures.Add('loadedRevisionMismatch') }
    if ($Expect.ContainsKey('WorldId') -and $null -ne $Expect.WorldId -and $facts.worldId -cne $Expect.WorldId) { $failures.Add('worldIdMismatch') }

    $plants = @(At 'planted')
    if ($Expect.Planted) {
        if ($plants.Count -ne 1 -or $plants[0] -gt $inits[0]) { $failures.Add('planted') }
        else {
            $facts.plantedSha = Get-SE2EventValue $Events[$plants[0]] 'sha256'
            $facts.plantedBytes = Get-SE2EventValue $Events[$plants[0]] 'bytes'
            if ($facts.plantedSha -cne $facts.loadedSha) { $failures.Add('plantedNotLoaded') }
        }
    } elseif ($plants.Count) { $failures.Add('unexpectedPlant') }

    $messages = @(At 'userMessage' | ForEach-Object { [string](Get-SE2EventValue $Events[$_] 'message') })
    $facts.messages = $messages
    if ($Expect.Message) {
        if ($messages.Count -ne 1 -or -not $messages[0].Contains($Expect.Message)) { $failures.Add('userMessage') }
    } elseif ($messages.Count) { $failures.Add('unexpectedUserMessage') }

    $initialized = @(At 'initialized')
    if ($Expect.Initialize) {
        if ($initialized.Count -ne 1 -or (Get-SE2EventValue $Events[$initialized[0]] 'accepted') -ne $true -or $initialized[0] -lt $readyAt) {
            $failures.Add('initialized')
        } else {
            $facts.initialized = $true
            $facts.worldId = Get-SE2EventValue $Events[$initialized[0]] 'worldId'
        }
    } elseif ($initialized.Count) { $failures.Add('unexpectedInitialize') }
    $active = $facts.mode -ceq 'Active' -or $facts.initialized
    $facts.applied = @(At 'commandApplied').Count
    $facts.refused = @(At 'commandRefused').Count
    $steps = [int]$Expect.Steps
    if ($active -and ($facts.applied -ne $steps -or $facts.refused -ne 0)) { $failures.Add('commandsApplied') }
    if (-not $active -and ($facts.refused -ne $steps -or $facts.applied -ne 0)) { $failures.Add('commandsRefused') }

    $captures = @(At 'captureCalled')
    $facts.captures = $captures.Count
    $requested = @(At 'saveRequested')
    $completed = @(At 'saveCompleted')
    foreach ($c in $captures) {
        if ($c -lt $readyAt -and (Get-SE2EventValue $Events[$c] 'sha256') -cne $facts.loadedSha) { $failures.Add('preReadyCaptureChanged'); break }
    }
    if (-not $active) {
        if (@($captures | Where-Object { (Get-SE2EventValue $Events[$_] 'sha256') -cne $facts.loadedSha }).Count) { $failures.Add('passthroughChanged') }
    }
    if ($Expect.Save) {
        if ($requested.Count -ne 1 -or $completed.Count -ne 1 -or $completed[0] -lt $requested[0] -or $requested[0] -lt $readyAt) { $failures.Add('saveSequence') }
        if (-not $Check.saveContainerOnDisk) { $failures.Add('saveContainerOnDisk') }
        if ($Check.saveFinishedLogLines -lt 1) { $failures.Add('saveFinishedLogLines') }
        if ($requested.Count -eq 1 -and $completed.Count -eq 1) {
            $window = @($captures | Where-Object { $_ -gt $requested[0] -and $_ -lt $completed[0] })
            $after = @($captures | Where-Object { $_ -gt $requested[0] })
            if ($window.Count -lt 1) { $failures.Add('noCaptureInSaveWindow') }
            else {
                $saved = $Events[$window[-1]]
                $facts.savedSha = Get-SE2EventValue $saved 'sha256'
                $facts.savedBytes = Get-SE2EventValue $saved 'bytes'
                $facts.savedRevision = Get-SE2EventValue $saved 'revision'
                $facts.savedMode = Get-SE2EventValue $saved 'mode'
                if (@($after | Where-Object { (Get-SE2EventValue $Events[$_] 'sha256') -cne $facts.savedSha }).Count) { $failures.Add('savedCapturesDiffer') }
                if ($active) {
                    $base = $(if ($facts.initialized) { 0 } else { [long]$facts.loadedRevision })
                    # ExtraRevisions: verified physical fixture operations (ADR-008), each one revision.
                    if ($facts.savedRevision -ne ($base + $facts.applied + [long]$Expect.ExtraRevisions)) { $failures.Add('savedRevision') }
                    if ($facts.savedMode -cne 'Active') { $failures.Add('savedMode') }
                    if ($null -ne $facts.worldId -and (Get-SE2EventValue $saved 'worldId') -cne $facts.worldId) { $failures.Add('savedWorldId') }
                } elseif ($facts.savedSha -cne $facts.loadedSha -or $facts.savedMode -cne $facts.mode) { $failures.Add('savedNotPassthrough') }
            }
        }
    } elseif ($requested.Count -or $completed.Count) { $failures.Add('unexpectedSave') }
    return [pscustomobject]@{ ok = ($failures.Count -eq 0); failures = @($failures); facts = $facts }
}

# Compare the exact ledger payload identities across the two branches and the final reload.
function Get-SE2LedgerRollbackFailures {
    param($R1, $R2, $Fork, $Reload)
    if ($R1.savedRevision -ne 8 -or $R2.loadedRevision -ne 8 -or $R2.savedRevision -ne 16 -or
        $Fork.loadedRevision -ne 8 -or $Fork.savedRevision -ne 11 -or $Reload.loadedRevision -ne 11) { 'rollbackRevision' }
    if ($R1.savedSha -cne $R2.loadedSha -or $R1.savedSha -cne $Fork.loadedSha -or $Fork.savedSha -cne $Reload.loadedSha) { 'rollbackChain' }
    $hashes = @($R1.savedSha, $R2.savedSha, $Fork.savedSha)
    if (@($hashes | Where-Object { $_ -cnotmatch '^[0-9A-F]{64}$' }).Count -or @($hashes | Select-Object -Unique).Count -ne 3) { 'rollbackHashes' }
    if ([string]$R1.worldId -cnotmatch '^[0-9a-f]{32}$' -or $R1.worldId -cne $R2.worldId -or
        $R1.worldId -cne $Fork.worldId -or $R1.worldId -cne $Reload.worldId) { 'rollbackWorldId' }
}

function Test-SE2LedgerPanel {
    param([object[]]$Events, [string]$RunId, $Check, [ValidateSet('Absent', 'Exercise')][string]$Panel)
    $failed = @($Events | Where-Object { $_.phase -ceq 'panelFailed' })
    $done = @($Events | Where-Object { $_.phase -ceq 'panelDone' })
    $observations = @($Events | Where-Object { $_.phase -ceq 'panelObserve' })
    $registry = @($Events | Where-Object { $_.phase -ceq 'panelRegistry' })
    $added = @($Events | Where-Object { $_.phase -ceq 'panelRegistered' })
    $values = @($Events | Where-Object { $_.phase -ceq 'panelValues' })
    $invoked = @($Events | Where-Object { $_.phase -ceq 'panelInvoke' })
    $disposed = @($Events | Where-Object { $_.phase -ceq 'panelDisposed' })
    $init = @($Events | Where-Object { $_.phase -ceq 'ledgerInit' })
    $ready = @($Events | Where-Object { $_.phase -ceq 'ledgerReady' })
    $plugins = @($Events | Where-Object { $_.phase -ceq 'pluginLoaded' })
    # An explicit timeout waiting for registration is the only blocked verdict. Other driver
    # failures and all shutdown/engine errors still fail the case.
    $waiting = $Panel -ceq 'Exercise' -and $failed.Count -eq 1 -and $failed[0].errorType -ceq 'NotRegistered' -and
        $failed[0].stage -ceq 'awaitRegistration' -and $done.Count -eq 0
    $validEvents = @($Events | Where-Object { -not ($waiting -and $_.phase -ceq 'panelFailed') })
    $failures = New-Object 'Collections.Generic.List[string]'
    foreach ($f in @(Get-SE2LedgerLaunchFailures -Check $Check -Events $validEvents -RunId $RunId)) { $failures.Add($f) }
    if (@($Events | Where-Object { $_.runId -cne $RunId }).Count) {
        if (-not $failures.Contains('foreignRunEvent')) { $failures.Add('foreignRunEvent') }
    }
    if ($plugins.Count -ne 1 -or $plugins[0].ledgerEnabled -ne $true -or $plugins[0].panel -cne $Panel -or
        $init.Count -ne 1 -or $init[0].status -cne 'Missing' -or $init[0].mode -cne 'Uninitialized' -or
        $ready.Count -ne 1 -or $ready[0].mode -cne 'Uninitialized') { $failures.Add('panelFixture') }
    if ($observations.Count -ne 1 -or $observations[0].panel -cne $Panel -or $registry.Count -lt 1 -or
        $disposed.Count -ne 1 -or $disposed[0].finished -ne $true -or
        (-not $waiting -and $done.Count -ne 1)) { $failures.Add('panelLifecycle') }
    $terminal = $(if ($waiting) { $failed[0] } elseif ($done.Count -eq 1) { $done[0] })
    if ($terminal -and $disposed.Count -eq 1 -and [array]::IndexOf($Events, $terminal) -ge [array]::IndexOf($Events, $disposed[0])) {
        $failures.Add('panelDisposedBeforeCompletion')
    }
    $expectedCount = $(if ($Panel -ceq 'Exercise' -and -not $waiting) { 1 } else { 0 })
    if ($null -eq $terminal -or $terminal.panel -cne $Panel -or $terminal.count -ne $expectedCount -or
        $terminal.maxCount -ne $expectedCount -or $terminal.unregistrations -ne 0 -or
        ($terminal.registeredBeforeObserve + $terminal.registrations) -ne $expectedCount -or
        $added.Count -ne $terminal.registrations -or $Check.panelRegistrationLogs -ne $expectedCount -or
        @($registry | Where-Object { $_.count -gt $expectedCount }).Count) { $failures.Add('panelRegistration') }
    if ($expectedCount -eq 0) {
        if ($values.Count -or $invoked.Count) { $failures.Add('unexpectedPanelActions') }
    } else {
        $stages = @('initial', 'advanceBeforeInitialize', 'initialize', 'advance')
        $modes = @('Uninitialized', 'Uninitialized', 'Active', 'Active')
        $revisions = @([string][char]0x2014, [string][char]0x2014, '0', '1')
        $actions = @('Command refused. Uninitialized.', 'World ledger initialized.', 'Advanced one simulation tick.')
        $buttons = @('Advance one tick', 'Initialize world ledger', 'Advance one tick')
        $sequence = @($Events | Where-Object { $_.phase -cin 'panelValues', 'panelInvoke' })
        if ($values.Count -ne 4 -or $invoked.Count -ne 3 -or ($sequence.phase -join ',') -cne
            'panelValues,panelInvoke,panelValues,panelInvoke,panelValues,panelInvoke,panelValues') { $failures.Add('panelActions') }
        elseif ((@($values[0].buttons) -join '|') -cne 'Advance one tick|Initialize world ledger' -or
            $values[0].values.'World data' -cnotmatch 'Select Initialize') { $failures.Add('panelInstruction') }
        else {
            for ($i = 0; $i -lt $stages.Count; $i++) {
                if ($values[$i].stage -cne $stages[$i] -or $values[$i].values.Mode -cne $modes[$i] -or
                    $values[$i].values.Revision -cne $revisions[$i] -or
                    ($i -gt 0 -and ($values[$i].values.'Last action' -cne $actions[$i - 1] -or
                        $invoked[$i - 1].stage -cne $stages[$i] -or $invoked[$i - 1].button -cne $buttons[$i - 1]))) {
                    $failures.Add('panelValues-' + $stages[$i])
                }
            }
        }
    }
    $status = $(if ($failures.Count) { 'failed' } elseif ($waiting) { 'blocked' } else { 'passed' })
    if ($status -eq 'blocked') { $failures.Add('Debug Menu entry did not register in the hidden-window run') }
    return [pscustomobject]@{ status = $status; failures = @($failures); registrations = $Check.panelRegistrationLogs
        values = @($values | ForEach-Object { [ordered]@{ stage = $_.stage; displayed = $_.values } }) }
}

# EDGE-017 (i): the UI probe's own files under one run's appdata (frames and tree dumps only), by
# relative path, size and SHA-256. They stay in the ignored run folder and are never committed.
function Get-SE2LedgerUiFiles {
    param([string]$AppData, [switch]$ModPanel, [switch]$Visual)
    if (-not $AppData -or -not (Test-Path -LiteralPath $AppData -PathType Container)) { return @() }
    $base = [IO.Path]::GetFullPath($AppData).TrimEnd('\', '/')
    $pattern = if ($Visual) { '^visual-[a-z-]+\.png$' } elseif ($ModPanel) { '^(frame[0-3]\.png|tree[1-3]\.json)$' } else { '^(frame[0-2]\.png|tree[12]\.json)$' }
    return @(Get-ChildItem -LiteralPath $AppData -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Directory.Name -ceq 'ui' -and $_.Name -cmatch $pattern } |
        Sort-Object FullName | ForEach-Object {
            [ordered]@{ path = $_.FullName.Substring($base.Length + 1).Replace('\', '/'); bytes = $_.Length
                sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
        })
}

function Get-SE2LedgerPanelSaveEvidence {
    param([string]$SaveDir)
    $path = Join-Path $SaveDir '.container-info'
    Assert-SE2NoReparseAncestor $path
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $null }
    try {
        $json = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -ErrorAction Stop
        $meta = Get-SE2EventValue (Get-SE2EventValue $json '$Value') 'Meta'
        $used = Get-SE2EventValue $meta 'UsedDebugMenu'
        $kind = Get-SE2EventValue $meta 'SaveKind'
        return [pscustomobject]@{ detected = ($used -is [bool]); usedDebugMenu = $used; kind = $kind }
    } catch { return $null }
}

# EDGE-017 (i) verdict. passed: the menu opened, both buttons were pressed through their automation
# peers and the ledger went Active at revision 0 and then to revision 1, with frames 0-2 and both
# trees. blocked: ONLY the retail developer-mode gate keeping the menu closed (uiFailed
# DeveloperModeGate at openMenu, openAfterToggle false), with frames 0-1, tree 1 and no press at
# all. Everything else, including any focus sample on an owned PID, fails.
function Test-SE2LedgerUiProbe {
    param([object[]]$Events, [string]$RunId, $Check)
    $failed = @($Events | Where-Object { $_.phase -ceq 'uiFailed' })
    $done = @($Events | Where-Object { $_.phase -ceq 'uiDone' })
    $menu = @($Events | Where-Object { $_.phase -ceq 'uiMenu' })
    $frames = @($Events | Where-Object { $_.phase -ceq 'uiFrame' })
    $trees = @($Events | Where-Object { $_.phase -ceq 'uiTree' })
    $invokes = @($Events | Where-Object { $_.phase -ceq 'uiInvoke' })
    $ledger = @($Events | Where-Object { $_.phase -ceq 'uiLedger' })
    $observe = @($Events | Where-Object { $_.phase -ceq 'uiObserve' })
    $disposed = @($Events | Where-Object { $_.phase -ceq 'uiDisposed' })
    $init = @($Events | Where-Object { $_.phase -ceq 'ledgerInit' })
    $ready = @($Events | Where-Object { $_.phase -ceq 'ledgerReady' })
    $plugins = @($Events | Where-Object { $_.phase -ceq 'pluginLoaded' })
    $gate = $failed.Count -eq 1 -and $failed[0].errorType -ceq 'DeveloperModeGate' -and $failed[0].stage -ceq 'openMenu' -and
        $done.Count -eq 0 -and $menu.Count -eq 1 -and $menu[0].openAfterToggle -eq $false
    $validEvents = @($Events | Where-Object { -not ($gate -and $_.phase -ceq 'uiFailed') })
    $failures = New-Object 'Collections.Generic.List[string]'
    foreach ($f in @(Get-SE2LedgerLaunchFailures -Check $Check -Events $validEvents -RunId $RunId)) { $failures.Add($f) }
    if ($plugins.Count -ne 1 -or $plugins[0].ledgerEnabled -ne $true -or $plugins[0].ui -cne 'Probe' -or $null -ne $plugins[0].panel -or
        $init.Count -ne 1 -or $init[0].status -cne 'Missing' -or $init[0].mode -cne 'Uninitialized' -or
        $ready.Count -ne 1 -or $ready[0].mode -cne 'Uninitialized') { $failures.Add('uiFixture') }
    $terminal = $(if ($gate) { $failed[0] } elseif ($done.Count -eq 1 -and $failed.Count -eq 0) { $done[0] })
    if ($observe.Count -ne 1 -or $disposed.Count -ne 1 -or $disposed[0].finished -ne $true -or $null -eq $terminal -or
        [array]::IndexOf($Events, $terminal) -ge [array]::IndexOf($Events, $disposed[0])) { $failures.Add('uiLifecycle') }
    if ($menu.Count -ne 1 -or -not $menu[0].componentTag -or $null -ne $menu[0].selectTabError -or $null -ne $menu[0].toggleError -or
        $menu[0].openBefore -ne $false -or $menu[0].screenCaptured -ne $true) { $failures.Add('uiMenu') }
    $expectedFrames = $(if ($gate) { 'frame0,frame1' } else { 'frame0,frame1,frame2' })
    $badFrames = @($frames | Where-Object { $null -ne $_.errorType -or -not ($_.width -gt 0) -or -not ($_.height -gt 0) -or
        $_.width -gt 1280 -or $_.height -gt 720 })
    if ((@($frames | ForEach-Object { $_.frame }) -join ',') -cne $expectedFrames -or $badFrames.Count) { $failures.Add('uiFrames') }
    $files = @($Check.uiFiles | ForEach-Object { [string]$_.path })
    $pngs = @($files | Where-Object { $_ -cmatch '(^|/)ui/frame[0-2]\.png$' })
    $missingFiles = 0
    foreach ($frame in $frames) {
        $pattern = '(^|/)ui/' + [regex]::Escape([string]$frame.frame) + '\.png$'
        if (@($pngs | Where-Object { $_ -cmatch $pattern }).Count -ne 1) { $missingFiles++ }
    }
    if ($pngs.Count -gt 3 -or $missingFiles) { $failures.Add('uiFrameFiles') }
    $expectedTrees = $(if ($gate) { 'tree1' } else { 'tree1,tree2' })
    if ((@($trees | ForEach-Object { $_.tree }) -join ',') -cne $expectedTrees -or
        @($trees | Where-Object { $_.screenCaptured -ne $true -or $null -ne $_.writeError -or -not ($_.nodes -gt 0) }).Count) { $failures.Add('uiTrees') }
    if ($gate) {
        if ($invokes.Count -or $ledger.Count -or $failed[0].mode -cne 'Uninitialized') { $failures.Add('unexpectedUiActions') }
    } else {
        if ($trees.Count -lt 1 -or $trees[0].initializeButton -ne $true) { $failures.Add('uiInitializeButton') }
        if ($invokes.Count -ne 2 -or $invokes[0].button -cne 'Initialize world ledger' -or $invokes[1].button -cne 'Advance one tick' -or
            @($invokes | Where-Object { $_.route -cne 'automationPeer' -or $null -ne $_.errorType }).Count) { $failures.Add('uiInvoke') }
        if ($ledger.Count -ne 2 -or $ledger[0].step -cne 'initialize' -or $ledger[0].mode -cne 'Active' -or $ledger[0].revision -ne 0 -or
            $ledger[1].step -cne 'advance' -or $ledger[1].mode -cne 'Active' -or $ledger[1].revision -ne 1 -or
            @($ledger | Where-Object { $null -ne $_.errorType }).Count) { $failures.Add('uiLedger') }
    }
    $status = $(if ($failures.Count) { 'failed' } elseif ($gate) { 'blocked' } else { 'passed' })
    if ($status -eq 'blocked') {
        $failures.Add('retail developer-mode gate kept the Debug Menu closed (dev key chord + confirmation dialog); not bypassed')
    }
    $frameStats = @($frames | ForEach-Object { [ordered]@{ frame = $_.frame; width = $_.width; height = $_.height
        mean = $_.mean; variance = $_.variance; minLuma = $_.minLuma; maxLuma = $_.maxLuma; menuOpen = $_.menuOpen } })
    return [pscustomobject]@{ status = $status; failures = @($failures); frames = $frameStats
        allFramesBlack = ($frames.Count -gt 0 -and @($frames | Where-Object { -not ($_.maxLuma -lt 1) }).Count -eq 0)
        trees = @($trees | ForEach-Object { [ordered]@{ tree = $_.tree; nodes = $_.nodes; attachedToTopLevel = $_.attachedToTopLevel
            isVisible = $_.isVisible; buttons = $_.buttons; ledgerTabText = $_.ledgerTabText; initializeButton = $_.initializeButton } })
        revisions = @($ledger | ForEach-Object { [ordered]@{ step = $_.step; mode = $_.mode; revision = $_.revision } })
        focusOwnedSamples = $Check.focusOwnedSamples; focusSamples = $Check.focusSamples }
}

# EDGE-018 (j): the mod screen is independent of the Debug Menu. Only the positive probe has
# commands or a save. Both probes require complete focus evidence and a clean shutdown.
function Test-SE2LedgerModPanel {
    param([object[]]$Events, [string]$RunId, $Check, [switch]$Enabled)
    $failures = New-Object 'Collections.Generic.List[string]'
    foreach ($reason in @(Get-SE2LedgerLaunchFailures -Check $Check -Events $Events -RunId $RunId)) { $failures.Add($reason) }
    function PanelEvents([string]$Phase) { $Events | Where-Object { $_.phase -ceq $Phase } }
    $probe = if ($Enabled) { 'Panel' } else { 'PanelAbsent' }
    $screenName = 'IndustrialFrontierLedgerPanel'
    $initial = @(PanelEvents 'ledgerInit')
    $plugins = @(PanelEvents 'pluginLoaded')
    $ready = @(PanelEvents 'ledgerReady')
    $obs = @(PanelEvents 'uiObserve')
    $toggle = @(PanelEvents 'uiPanelToggle')
    $states = @(PanelEvents 'uiPanelState')
    $screens = @(PanelEvents 'uiScreen' | Where-Object { $_.name -ceq $screenName })
    $frames = @(PanelEvents 'uiFrame')
    $trees = @(PanelEvents 'uiTree')
    $invokes = @(PanelEvents 'uiInvoke')
    $steps = @(PanelEvents 'uiLedger')
    $done = @(PanelEvents 'uiDone')
    $disposed = @(PanelEvents 'uiDisposed')
    $saved = @(PanelEvents 'saveCompleted')
    foreach ($failed in @(PanelEvents 'uiFailed')) { $failures.Add("$($failed.stage):$($failed.errorType)") }
    if ($Check.focusSamples -le 0 -or $Check.focusOwnedSamples -ne 0 -or -not (Test-SE2False $Check.focusViolation)) { $failures.Add('focus') }
    if ($plugins.Count -ne 1 -or -not (Test-SE2True $plugins[0].ledgerEnabled) -or $plugins[0].ui -cne $probe -or
        $null -ne $plugins[0].panel -or $initial.Count -ne 1 -or $initial[0].status -cne 'Missing' -or
        $initial[0].mode -cne 'Uninitialized' -or $ready.Count -ne 1 -or $ready[0].mode -cne 'Uninitialized' -or
        $obs.Count -ne 1 -or $obs[0].ui -cne $probe) { $failures.Add('panelFixture') }
    if ($toggle.Count -ne 1 -or $toggle[0].screenName -cne $screenName -or -not (Test-SE2False $toggle[0].menuOpen) -or
        ($Enabled -and -not (Test-SE2True $toggle[0].accepted)) -or
        (-not $Enabled -and -not (Test-SE2False $toggle[0].accepted))) { $failures.Add('panelToggle') }
    if ($done.Count -ne 1 -or $disposed.Count -ne 1 -or $done[0].ui -cne $probe -or
        -not (Test-SE2True $disposed[0].finished) -or -not (Test-SE2False $done[0].menuOpen) -or
        -not (Test-SE2False $disposed[0].menuOpen) -or -not (Test-SE2False $done[0].panelOpen) -or
        $done[0].panelCreations -ne [int][bool]$Enabled -or $disposed[0].panelCreations -ne [int][bool]$Enabled) { $failures.Add('panelLifecycle') }

    $frameNames = if ($Enabled) { 'frame0,frame1,frame2,frame3' } else { 'frame0' }
    if ((@($frames | ForEach-Object { $_.frame }) -join ',') -cne $frameNames) { $failures.Add('panelFrames') }
    foreach ($frame in $frames) {
        $open = $frame.frame -cin 'frame1', 'frame2'
        $created = [int]($frame.frame -cne 'frame0')
        if ($null -ne $frame.errorType -or $frame.width -ne 1280 -or $frame.height -ne 720 -or $frame.bytes -le 0 -or
            $frame.maxLuma -le 1 -or $frame.variance -le 0 -or -not (Test-SE2False $frame.menuOpen) -or
            $frame.panelOpen -isnot [bool] -or $frame.panelOpen -ne $open -or $frame.panelCreations -ne $created) {
            $failures.Add('panelFrame-' + $frame.frame)
        }
    }
    $files = @($Check.uiFiles | ForEach-Object { ([string]$_.path).Split('/')[-1] } | Sort-Object)
    $expectedFiles = if ($Enabled) { 'frame0.png,frame1.png,frame2.png,frame3.png,tree1.json,tree2.json,tree3.json' } else { 'frame0.png' }
    if (($files -join ',') -cne $expectedFiles -or @($Check.uiFiles | Where-Object {
        $_.bytes -le 0 -or [string]$_.sha256 -cnotmatch '^[0-9A-F]{64}$' }).Count) { $failures.Add('panelUiFiles') }

    if ($Enabled) {
        if ($screens.Count -ne 1 -or $states.Count -ne 2 -or $states[0].state -cne 'Open' -or $states[1].state -cne 'Closed' -or
            -not (Test-SE2False $states[0].disposed) -or -not (Test-SE2True $states[1].disposed) -or
            @($states | Where-Object { $_.screenName -cne $screenName -or $_.panelCreations -ne 1 -or -not (Test-SE2False $_.menuOpen) }).Count) { $failures.Add('panelScreenStates') }
        $expectedControls = @('IfLedgerMode', 'IfLedgerRevision', 'IfLedgerStation', 'IfLedgerBalances', 'IfLedgerWarning', 'IfLedgerStatus',
            'IfLedgerInitialize', 'IfLedgerAdvance', 'IfLedgerClose') | Sort-Object
        if ((@($trees | ForEach-Object { $_.tree }) -join ',') -cne 'tree1,tree2,tree3' -or @($trees | Where-Object {
            $_.screenName -cne $screenName -or $_.screenState -cne 'Open' -or $_.nodes -le 0 -or $null -ne $_.writeError -or
            -not (Test-SE2True $_.attachedToTopLevel) -or -not (Test-SE2True $_.isVisible) -or -not (Test-SE2False $_.truncated) -or
            (($_.namedControls | Sort-Object) -join ',') -cne ($expectedControls -join ',')
        }).Count) { $failures.Add('panelTrees') }
        elseif ($trees[0].mode -cne 'Uninitialized' -or $trees[0].warning -notlike '*Initialize required*' -or
            @($trees[0].buttons | Where-Object { $_ -like '*Initialize*' }).Count -ne 1 -or $trees[1].mode -cne 'Active' -or
            $trees[1].revision -cne '0' -or $trees[2].mode -cne 'Active' -or $trees[2].revision -cne '1') { $failures.Add('panelTreeValues') }
        if ((@($invokes | ForEach-Object { $_.button }) -join ',') -cne 'IfLedgerAdvance,IfLedgerInitialize,IfLedgerAdvance,IfLedgerClose' -or
            (@($invokes | ForEach-Object { $_.revisionBefore }) -join ',') -cne '-1,-1,0,1' -or
            @($invokes | Where-Object { $_.route -cne 'automationPeer' -or $null -ne $_.errorType }).Count) { $failures.Add('panelInvoke') }
        if ((@($steps | ForEach-Object { $_.step }) -join ',') -cne 'advanceBeforeInitialize,initialize,advance' -or
            (@($steps | ForEach-Object { $_.revision }) -join ',') -cne '-1,0,1' -or
            (@($steps | ForEach-Object { $_.mode }) -join ',') -cne 'Uninitialized,Active,Active' -or
            @($steps | Where-Object { $null -ne $_.errorType }).Count) { $failures.Add('panelSteps') }
        elseif ($steps[0].feedback -notlike '*refused*Uninitialized*' -or $steps[1].feedback -notlike '*initialized*' -or
            $steps[2].feedback -notlike '*advanced*') { $failures.Add('panelFeedback') }

        $meta = $Check.panelSaveMeta
        $capture = @(PanelEvents 'captureCalled' | Where-Object { $_.mode -ceq 'Active' -and $_.revision -eq 1 -and $_.sha256 -cmatch '^[0-9A-F]{64}$' })
        if ($null -eq $meta -or -not (Test-SE2True $meta.detected) -or -not (Test-SE2False $meta.usedDebugMenu) -or $meta.kind -cne 'Manual' -or
            -not (Test-SE2True $Check.saveContainerOnDisk) -or $Check.saveFinishedLogLines -ne 1 -or $saved.Count -ne 1 -or
            $saved[0].result -cne 'Success' -or -not (Test-SE2True $saved[0].exists) -or -not (Test-SE2True $saved[0].onServerSceneThread) -or
            $capture.Count -eq 0) { $failures.Add('panelSave') }
        if ($done.Count -eq 1 -and ($done[0].mode -cne 'Active' -or $done[0].revision -ne 1)) { $failures.Add('panelFinalRevision') }
    } elseif ($screens.Count -or $states.Count -or $trees.Count -or $invokes.Count -or $steps.Count -or $saved.Count -or
        ($done.Count -eq 1 -and ($done[0].mode -cne 'Uninitialized' -or $done[0].revision -ne -1))) { $failures.Add('panelAbsent') }

    $observedOrder = @($Events | Where-Object { $_.phase -cin 'uiFrame', 'uiPanelToggle', 'uiPanelState', 'uiTree', 'uiInvoke',
        'uiLedger', 'saveRequested', 'saveCompleted', 'uiDone', 'uiDisposed' } | ForEach-Object { $_.phase }) -join ','
    $expectedOrder = if ($Enabled) {
        'uiFrame,uiPanelToggle,uiPanelState,uiFrame,uiTree,uiInvoke,uiLedger,uiInvoke,uiLedger,uiFrame,uiTree,uiInvoke,uiLedger,uiTree,uiInvoke,uiPanelState,uiFrame,saveRequested,saveCompleted,uiDone,uiDisposed'
    } else { 'uiFrame,uiPanelToggle,uiDone,uiDisposed' }
    if ($observedOrder -cne $expectedOrder) { $failures.Add('panelOrder') }
    return [pscustomobject]@{ status = $(if ($failures.Count) { 'failed' } else { 'passed' }); failures = @($failures)
        ui = $probe; frames = $frames; trees = $trees; steps = $steps; screenStates = $states
        focusOwnedSamples = $Check.focusOwnedSamples; focusSamples = $Check.focusSamples }
}

# A copy of one disposable save directory: physical paths only, destination must not exist, and
# every file's SHA-256 must match after the copy. Returns the sorted file manifest.
function Copy-SE2LedgerSave {
    param([string]$Source, [string]$Destination)
    Assert-SE2NoReparseAncestor $Source
    Assert-SE2NoReparseAncestor $Destination
    Assert-SE2SaveCondition (Test-Path -LiteralPath $Source -PathType Container) 'ledger save source'
    Assert-SE2SaveCondition (-not (Test-Path -LiteralPath $Destination)) 'ledger save destination exists'
    $files = @(Get-ChildItem -LiteralPath $Source -Recurse -Force | Where-Object { -not $_.PSIsContainer })
    Assert-SE2SaveCondition ($files.Count -ge 1 -and @(Get-ChildItem -LiteralPath $Source -Recurse -Force |
        Where-Object { ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 }).Count -eq 0) 'ledger save content'
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    $manifest = @()
    $sourceRoot = (Resolve-Path -LiteralPath $Source).Path.TrimEnd('\', '/')
    foreach ($file in ($files | Sort-Object FullName)) {
        $relative = $file.FullName.Substring($sourceRoot.Length + 1)
        $target = Join-Path $Destination $relative
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $target -ErrorAction Stop
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        Assert-SE2SaveCondition ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ceq $hash) 'ledger save copy changed'
        $manifest += [ordered]@{ path = $relative.Replace('\', '/'); length = $file.Length; sha256 = $hash }
    }
    return $manifest
}

# The single save a no-plugin EmptyWorld launch leaves behind (the engine's start autosave) and the
# proof it is mod-absent: its .container-info lists no IndustrialFrontier bundle.
function Get-SE2ModAbsentSave {
    param([string]$SaveGames)
    Assert-SE2NoReparseAncestor $SaveGames
    $dirs = @(Get-ChildItem -LiteralPath $SaveGames -Directory -Force -ErrorAction SilentlyContinue)
    if ($dirs.Count -ne 1) { return [pscustomobject]@{ ok = $false; reason = 'saveCount=' + $dirs.Count; path = $null; bundles = @(); saveKind = $null } }
    $info = Join-Path $dirs[0].FullName '.container-info'
    if (-not (Test-Path -LiteralPath $info -PathType Leaf)) { return [pscustomobject]@{ ok = $false; reason = 'noContainerInfo'; path = $dirs[0].FullName; bundles = @(); saveKind = $null } }
    $json = Get-Content -LiteralPath $info -Raw | ConvertFrom-Json
    $bundles = @()
    if ($json.PSObject.Properties['$Bundles']) { $bundles = @($json.'$Bundles'.PSObject.Properties | ForEach-Object { $_.Name }) }
    $kind = $null
    try { $kind = [string]$json.'$Value'.Meta.SaveKind } catch { }
    $ours = @($bundles | Where-Object { $_ -like 'IndustrialFrontier*' })
    return [pscustomobject]@{ ok = ($bundles.Count -gt 0 -and $ours.Count -eq 0); reason = $(if ($ours.Count) { 'projectBundle' } elseif (-not $bundles.Count) { 'noBundles' } else { $null })
        path = $dirs[0].FullName; bundles = $bundles; saveKind = $kind }
}

# ---- EDGE-015 (f) UninstalledLoad: a project-touched save loaded with no plugins ----

# Save metadata facts: bundles, SaveKind, whether the project bundle is listed, and the size of
# sessioncomponents.vrb. That file is not plain text (EDGE-015 found no readable type names), so the
# length is the only plugin-free hint of the ledger entry.
function Get-SE2LedgerSaveInfo {
    param([string]$SaveDir)
    Assert-SE2NoReparseAncestor $SaveDir
    $bundles = @()
    $kind = $null
    $info = Join-Path $SaveDir '.container-info'
    if (Test-Path -LiteralPath $info -PathType Leaf) {
        $json = Get-Content -LiteralPath $info -Raw | ConvertFrom-Json
        if ($json.PSObject.Properties['$Bundles']) { $bundles = @($json.'$Bundles'.PSObject.Properties | ForEach-Object { $_.Name }) }
        try { $kind = [string]$json.'$Value'.Meta.SaveKind } catch { }
    }
    $length = $null
    $components = Join-Path $SaveDir 'sessioncomponents.vrb'
    if (Test-Path -LiteralPath $components -PathType Leaf) { $length = (Get-Item -LiteralPath $components -Force).Length }
    return [pscustomobject][ordered]@{ bundles = $bundles; saveKind = $kind
        projectBundle = (@($bundles | Where-Object { $_ -like 'IndustrialFrontier*' }).Count -gt 0)
        sessionComponentsBytes = $length }
}

# Sorted relative-path/length/SHA-256 list of every file in one save directory (no copy).
function Get-SE2LedgerSaveManifest {
    param([string]$SaveDir)
    Assert-SE2NoReparseAncestor $SaveDir
    $sourceRoot = (Resolve-Path -LiteralPath $SaveDir).Path.TrimEnd('\', '/')
    return @(Get-ChildItem -LiteralPath $SaveDir -Recurse -Force | Where-Object { -not $_.PSIsContainer } | Sort-Object FullName | ForEach-Object {
        [ordered]@{ path = $_.FullName.Substring($sourceRoot.Length + 1).Replace('\', '/'); length = $_.Length
            sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash } })
}

# Which files changed, appeared or vanished. 'rewritten' ignores the engine's own .backups copies.
function Compare-SE2LedgerSaveManifest {
    param([object[]]$Before, [object[]]$After)
    $b = @{}; foreach ($e in @($Before)) { $b[[string]$e.path] = [string]$e.sha256 }
    $a = @{}; foreach ($e in @($After)) { $a[[string]$e.path] = [string]$e.sha256 }
    $changed = @($a.Keys | Where-Object { $b.ContainsKey($_) -and $b[$_] -cne $a[$_] } | Sort-Object)
    $added = @($a.Keys | Where-Object { -not $b.ContainsKey($_) } | Sort-Object)
    $removed = @($b.Keys | Where-Object { -not $a.ContainsKey($_) } | Sort-Object)
    $rewritten = @(@($changed) + @($added) + @($removed) | Where-Object { $_ -and $_ -notlike '.backups/*' }).Count -gt 0
    return [pscustomobject][ordered]@{ changed = $changed; added = $added; removed = $removed; rewritten = $rewritten }
}

# The save a plugin-free load left behind: exactly one other save folder (an autosave written
# beside the loaded one), else the loaded folder itself if the engine rewrote it in place.
function Select-SE2UninstalledResultSave {
    param([string]$SaveGames, [string]$LoadedName, [object[]]$Before)
    Assert-SE2NoReparseAncestor $SaveGames
    $dirs = @(Get-ChildItem -LiteralPath $SaveGames -Directory -Force -ErrorAction SilentlyContinue)
    $loaded = @($dirs | Where-Object { $_.Name -ceq $LoadedName })
    $others = @($dirs | Where-Object { $_.Name -cne $LoadedName } | ForEach-Object { $_.Name } | Sort-Object)
    $diff = $null
    if ($loaded.Count -eq 1) { $diff = Compare-SE2LedgerSaveManifest -Before $Before -After (Get-SE2LedgerSaveManifest $loaded[0].FullName) }
    $rewritten = $null -ne $diff -and $diff.rewritten
    $kind = 'none'
    $path = $null
    if ($others.Count -gt 1) { $kind = 'ambiguous' }
    elseif ($others.Count -eq 1) { $kind = $(if ($rewritten) { 'both' } else { 'separate' }); $path = Join-Path $SaveGames $others[0] }
    elseif ($rewritten) { $kind = 'inPlace'; $path = $loaded[0].FullName }
    return [pscustomobject][ordered]@{ kind = $kind; path = $path; loadedPresent = ($loaded.Count -eq 1); loadedDiff = $diff; otherSaves = $others }
}

# The engine-log lines worth keeping from the plugin-free load (local evidence only): warnings and
# errors, exceptions, save/load lines, and any non-JSON line naming a bundle or the project.
function Get-SE2UninstalledLogDigest {
    param([string[]]$Lines)
    function Clip([string]$s) { if ($s.Length -gt 600) { return $s.Substring(0, 600) } return $s }
    $plain = @($Lines | Where-Object { $_ -and $_ -notmatch '^\s*\{' })
    return [ordered]@{
        warnings = @($plain | Where-Object { $_ -match ' - [^>]*->  (Warning|Error): ' } | Select-Object -First 10 | ForEach-Object { Clip $_ })
        exceptions = @($plain | Where-Object { $_ -match 'Exception' } | Select-Object -First 10 | ForEach-Object { Clip $_ })
        saves = @($plain | Where-Object { $_ -match '\[Saving\] (Starting|Finished)|requesting startup autosave' } | Select-Object -First 20 | ForEach-Object { Clip $_ })
        loads = @($plain | Where-Object { $_.Contains('Loading save ') -or $_.Contains('LOADING_TIME_FULL|WorldTransitionToGame') -or $_ -match 'Loading of save .* ended with' } | Select-Object -First 5 | ForEach-Object { Clip $_ })
        ui = @($plain | Where-Object { $_.Contains('Showing Popup Dialog') } | Select-Object -First 5 | ForEach-Object { Clip $_ })
        exit = @($plain | Where-Object { $_ -match 'Game Form Closing|First message:|FirstLogMessageException|Restarting To Report|Disposing logs and creating termination log' } | Select-Object -First 8 | ForEach-Object { Clip $_ })
        project = @($plain | Where-Object { $_ -match '(?i)bundle|IndustrialFrontier' -and $_ -notmatch 'Running application with arguments|Environment\.CommandLine|Loaded modules' } |
            Select-Object -First 20 | ForEach-Object { Clip $_ })
    }
}

# Case (f) verdict from what happened. Outcomes:
#   Blocked         the plugin-free launch timed out (a prompt or hang the hidden launch cannot pass)
#   Refused         it never reached the world and closed on window close (a valid finding)
#   LoadedNoSave    it loaded but left no save, so the data-loss reload cannot run (blocked)
#   LoadedAndSaved  it loaded and saved; the plugin reload must be Missing -> Uninitialized with the
#                   warning (ADR-007's predicted loss). Valid there means the ledger survived (failed).
# In every outcome the original seed save must still reload Valid/Active with its saved SHA-256.
function Get-SE2UninstalledLoadVerdict {
    param($Uninstalled, $ResultSave, $Reload, $Original)
    $failures = New-Object 'Collections.Generic.List[string]'
    if ($null -eq $Original -or -not $Original.ok) { $failures.Add('originalNotIntact') }
    $blocked = $false
    if ($Uninstalled.timedOut) { $outcome = 'Blocked'; $blocked = $true }
    elseif (-not $Uninstalled.worldLoadObserved) { $outcome = 'Refused' }
    elseif (-not $ResultSave.path) { $outcome = 'LoadedNoSave'; $blocked = $true }
    else {
        $outcome = 'LoadedAndSaved'
        if ($null -eq $Reload) { $failures.Add('noReload') }
        elseif ($Reload.facts.status -ceq 'Valid') { $outcome = 'LoadedAndSavedLedgerSurvived'; $failures.Add('ledgerSurvivedPluginFreeSave') }
        elseif (-not $Reload.ok) { $failures.Add('reloadNotMissingUninitialized') }
    }
    $status = $(if ($failures.Count) { 'failed' } elseif ($blocked) { 'blocked' } else { 'passed' })
    return [pscustomobject]@{ status = $status; outcome = $outcome; failures = @($failures) }
}

# ---- R00.5 phase 3 opt-in spike (docs/integration/OPTIN-SPIKE-RESULT.md) ----

# A launch with the plugins loaded but the ledger never enabled (Declare Withhold or OnSavedEntry): exactly one
# pluginLoaded event with ledgerEnabled false and the expected mode, then nothing at all from the ledger: no
# component, no [Init], no capture and no saved-entry read. -Saved (Withhold with a SaveName) requires exactly the
# driver's own saveRequested then saveCompleted after it. -Observe skips the clean-exit gate (the caller records it).
function Test-SE2WithheldLaunch {
    param([object[]]$Events, [string]$RunId, $Check, [ValidateSet('Withhold', 'OnSavedEntry')][string]$Declare, [switch]$Observe,
        [switch]$Saved)
    $failures = New-Object 'Collections.Generic.List[string]'
    if (-not $Observe) { foreach ($f in @(Get-SE2LedgerLaunchFailures -Check $Check -Events $Events -RunId $RunId)) { $failures.Add($f) } }
    elseif (@($Events | Where-Object { (Get-SE2EventValue $_ 'runId') -cne $RunId }).Count) { $failures.Add('foreignRunEvent') }
    $Events = @($Events)
    if ($Events.Count -lt 1 -or [string](Get-SE2EventValue $Events[0] 'phase') -cne 'pluginLoaded' -or
        (Get-SE2EventValue $Events[0] 'ledgerEnabled') -ne $false -or (Get-SE2EventValue $Events[0] 'declare') -cne $Declare -or
        (Get-SE2EventValue $Events[0] 'armed') -ne ($Declare -ceq 'OnSavedEntry')) { $failures.Add('pluginLoaded') }
    $others = @($Events | Select-Object -Skip 1 | ForEach-Object { [string](Get-SE2EventValue $_ 'phase') })
    if ($Saved) {
        $saves = @($others | Where-Object { $_ -like 'save*' })
        $others = @($others | Where-Object { $_ -notlike 'save*' })
        if (($saves -join ',') -cne 'saveRequested,saveCompleted') { $failures.Add('save:' + ($saves -join '+')) }
    }
    if ($others.Count) { $failures.Add('ledgerActivity:' + (($others | Select-Object -Unique) -join '+')) }
    return [pscustomobject]@{ ok = ($failures.Count -eq 0); failures = @($failures) }
}

# R00.5 phase 4 case EnableFlow, the Enable launch: the plugins load with the ledger never enabled (the driver only
# observes), the product flow is started once on this run's own vanilla save, the game reloads it (two world loads),
# the reloaded world gets the component with no entry (ledgerInit Missing / Uninitialized), and the flow finishes
# Completed with the ledger Active. facts.savedSha is the last Active capture before enableFinished (the final save).
function Test-SE2EnableFlowLaunch {
    param([object[]]$Events, [string]$RunId, $Check)
    $failures = New-Object 'Collections.Generic.List[string]'
    foreach ($f in @(Get-SE2LedgerLaunchFailures -Check $Check -Events $Events -RunId $RunId)) { $failures.Add($f) }
    $Events = @($Events)
    $phases = @($Events | ForEach-Object { [string](Get-SE2EventValue $_ 'phase') })
    if ($Events.Count -lt 1 -or $phases[0] -cne 'pluginLoaded' -or (Get-SE2EventValue $Events[0] 'ledgerEnabled') -ne $false -or
        (Get-SE2EventValue $Events[0] 'declare') -cne 'EnableFlow' -or (Get-SE2EventValue $Events[0] 'observing') -ne $true) { $failures.Add('pluginLoaded') }
    if ($Check.worldLoads -ne 2) { $failures.Add('worldLoads:' + $Check.worldLoads) }
    $started = @(0..($Events.Count - 1) | Where-Object { $phases[$_] -ceq 'enableStarted' })
    if ($started.Count -ne 1 -or (Get-SE2EventValue $Events[$started[0]] 'accepted') -ne $true) { $failures.Add('enableStarted') }
    $inits = @(0..($Events.Count - 1) | Where-Object { $phases[$_] -ceq 'ledgerInit' })
    if ($inits.Count -ne 1 -or (Get-SE2EventValue $Events[$inits[0]] 'status') -cne 'Missing' -or
        (Get-SE2EventValue $Events[$inits[0]] 'mode') -cne 'Uninitialized' -or ($started.Count -eq 1 -and $inits[0] -lt $started[0])) { $failures.Add('ledgerInit') }
    $finished = @(0..($Events.Count - 1) | Where-Object { $phases[$_] -ceq 'enableFinished' })
    $done = $(if ($finished.Count -eq 1) { $Events[$finished[0]] } else { $null })
    if ($null -eq $done -or (Get-SE2EventValue $done 'stage') -cne 'Completed' -or (Get-SE2EventValue $done 'mode') -cne 'Active') { $failures.Add('enableFinished') }
    # R02 fresh-enable: the panel opened by itself on the Exchange tab, trading is on and nothing is bound.
    if ($null -ne $done -and ((Get-SE2EventValue $done 'panelOpen') -ne $true -or (Get-SE2EventValue $done 'panelExchangeTab') -ne $true)) { $failures.Add('panelOnExchange') }
    if ($null -ne $done -and (Get-SE2EventValue $done 'exchangeTrading') -ne $true) { $failures.Add('freshTradingOff') }
    if ($null -ne $done -and (Get-SE2EventValue $done 'portBindings') -ne 0) { $failures.Add('freshBindings') }
    $captures = @(0..($Events.Count - 1) | Where-Object { $phases[$_] -ceq 'captureCalled' -and ($finished.Count -ne 1 -or $_ -lt $finished[0]) })
    $active = @($captures | Where-Object { (Get-SE2EventValue $Events[$_] 'mode') -ceq 'Active' })
    if ($active.Count -lt 1) { $failures.Add('noActiveCapture') }
    if (@($phases | Where-Object { $_ -ceq 'savedEntryRead' }).Count) { $failures.Add('unexpectedSavedEntryRead') }
    $last = $(if ($active.Count) { $Events[$active[-1]] } else { $null })
    $facts = [ordered]@{
        stages = @($Events | Where-Object { (Get-SE2EventValue $_ 'phase') -ceq 'enableStage' } | ForEach-Object { Get-SE2EventValue $_ 'stage' })
        enableLog = @($Events | Where-Object { (Get-SE2EventValue $_ 'phase') -ceq 'enableLog' } | ForEach-Object { Get-SE2EventValue $_ 'message' })
        message = Get-SE2EventValue $done 'message'; mode = Get-SE2EventValue $done 'mode'; revision = Get-SE2EventValue $done 'revision'
        panelOpen = Get-SE2EventValue $done 'panelOpen'; panelExchangeTab = Get-SE2EventValue $done 'panelExchangeTab'
        exchangeTrading = Get-SE2EventValue $done 'exchangeTrading'; portBindings = Get-SE2EventValue $done 'portBindings'
        worldId = Get-SE2EventValue $done 'worldId'; saveIdPresent = -not [string]::IsNullOrEmpty([string](Get-SE2EventValue $done 'saveId'))
        captures = $captures.Count; savedSha = Get-SE2EventValue $last 'sha256'; savedRevision = Get-SE2EventValue $last 'revision'
        savedBytes = Get-SE2EventValue $last 'bytes'; captureOnServerSceneThread = Get-SE2EventValue $last 'onServerSceneThread'
        worldLoads = $Check.worldLoads; saveFinishedLogLines = $Check.saveFinishedLogLines }
    if ($last -and (Get-SE2EventValue $last 'worldId') -cne $facts.worldId) { $failures.Add('captureWorldId') }
    return [pscustomobject]@{ ok = ($failures.Count -eq 0); failures = @($failures); facts = $facts }
}

# R00.5 phase 4 case PlayerFresh: the PLAYER plugin's own session log for one launch. Nothing may be declared on a
# world without a saved entry; the panel route, hotkey and settings lines show the product started.
function Get-SE2PlayerLogFacts {
    param([string]$LogsFolder)
    $logs = @(Get-ChildItem -LiteralPath $LogsFolder -Filter 'session-*.log' -File -ErrorAction SilentlyContinue | Sort-Object Name)
    $lines = @($logs | ForEach-Object { Get-Content -LiteralPath $_.FullName })
    $count = { param($pattern) @($lines | Where-Object { $_ -match $pattern }).Count }
    return [ordered]@{ sessionLogs = $logs.Count; lines = $lines.Count
        constructed = (& $count 'Plugin constructed;'); disposed = (& $count 'Plugin disposed\.')
        settings = (& $count ' Settings: '); hotkey = (& $count 'Ledger panel hotkey: Ctrl\+Shift\+(I|Home) ')
        routeBound = (& $count 'Ledger panel screen route bound')
        declared = (& $count 'Ledger component declared|Saved ledger entry read: Declared|Ledger loaded:')
        savedEntryReads = (& $count 'Saved ledger entry read:'); failures = (& $count 'failed|Failed')
        # PlayerLateDeclare: each declare-on-read outcome, each "Ledger loaded: <Mode> (<Status>)", configure-time
        # declarations (an Enable arm; never expected here) and the Player's own ledger failure lines.
        savedEntryOutcomes = @($lines | ForEach-Object { if ($_ -match 'Saved ledger entry read: (\S+?)\.\s*$') { $Matches[1] } })
        ledgerLoaded = @($lines | ForEach-Object { if ($_ -match 'Ledger loaded: (.+?)\.\s*$') { $Matches[1] } })
        configureDeclared = (& $count 'Ledger component declared at configure')
        ledgerFailures = (& $count 'Ledger ledgerInit failed|Ledger component declare failed|Saved ledger entry read: Failed')
        # PlayerExchange (v0.2.0): the Exchange host line at panel creation and each bound-port read summary (one per change).
        exchangeHost = @($lines | ForEach-Object { if ($_ -match 'Exchange host: (.+?)\.\s*$') { $Matches[1] } })
        exchangePortReads = @($lines | ForEach-Object { if ($_ -match 'Exchange ports read: (.+?)\.\s*$') { $Matches[1] } })
        exchangeUnavailable = (& $count 'Exchange (port read|presence|bind survey) unavailable|Exchange port refresh') }
}

# PlayerExchange: the PLAYER plugin's Exchange host on a W2-seeded save. Trading on: the host was built over the retail
# reader with trading on, and the LAST summary read at least one bound port, every one it read Isolated (after the
# settle window; a bound port whose container is gone, like the W2 seed's Shared-refusal port, is not read). Trading off:
# the host says off and no port was ever read. Either way no reader exception or refresh failure was logged.
function Get-SE2PlayerExchangeFailures {
    param($Player, [switch]$TradingOn)
    $failures = New-Object 'Collections.Generic.List[string]'
    if ($null -eq $Player) { $failures.Add('noPlayerLog'); return @($failures) }
    $expected = 'retail port reader; trading ' + $(if ($TradingOn) { 'on' } else { 'off' }) + ' in settings'
    if ((@($Player.exchangeHost) -join '|') -cne $expected) { $failures.Add('exchangeHost:' + (@($Player.exchangeHost) -join '+')) }
    $reads = @($Player.exchangePortReads)
    if ($TradingOn) {
        $last = if ($reads.Count) { [string]$reads[-1] } else { '' }
        if (-not ($last -match '^(\d+) of (\d+) bound; writers Isolated(,Isolated)*$' -and [int]$Matches[1] -ge 1 -and [int]$Matches[1] -le [int]$Matches[2])) {
            $failures.Add('noIsolatedPortRead:' + ($reads -join '+'))
        }
    } elseif ($reads.Count) { $failures.Add('portReadWhileOff:' + ($reads -join '+')) }
    if ($Player.exchangeUnavailable -ne 0) { $failures.Add('exchangeReadErrors') }
    return @($failures)
}

# PlayerLateDeclare: one launch of the PLAYER plugin on a save that already holds a ledger entry (seeded by the Dev
# pair). The session log must show exactly one declare-on-read with outcome Declared, exactly one "Ledger loaded:"
# line with -ExpectLoaded (e.g. 'Active (Valid)' or 'Rejected (FutureVersion)'), no configure-time declare and no
# ledger failure line. -Events: the save probe's observations when it was loaded beside the Player plugin (it must
# have saved this run's world exactly once); otherwise the launch must have no observations at all, and its
# Check.saveDiff (Compare-SE2LedgerSaveManifest of the save before and after) must show the save untouched.
function Test-SE2PlayerLateDeclareLaunch {
    param($Check, $Player, [object[]]$Events, [string]$RunId, [string]$ExpectLoaded, [switch]$Saved)
    $failures = New-Object 'Collections.Generic.List[string]'
    $gateEvents = @($Events)
    if ($Saved) { $gateEvents = @() }
    foreach ($f in @(Get-SE2LedgerLaunchFailures -Check $Check -Events $gateEvents -RunId $RunId -NoPlugins)) {
        if ($f -cne 'pluginLoadedTags') { $failures.Add($f) }
    }
    if ($Check.pluginLoadedTags -lt 1) { $failures.Add('playerPluginNotLoaded') }
    if ($null -eq $Player) { $failures.Add('noPlayerLog') }
    else {
        if ($Player.constructed -ne 1 -or $Player.disposed -ne 1) { $failures.Add('playerLifecycle') }
        if ((@($Player.savedEntryOutcomes) -join ',') -cne 'Declared') { $failures.Add('savedEntryRead:' + (@($Player.savedEntryOutcomes) -join '+')) }
        if ((@($Player.ledgerLoaded) -join ',') -cne $ExpectLoaded) { $failures.Add('ledgerLoaded:' + (@($Player.ledgerLoaded) -join '+')) }
        if ($Player.configureDeclared -ne 0) { $failures.Add('configureDeclared') }
        if ($Player.ledgerFailures -ne 0) { $failures.Add('ledgerFailureLogged') }
    }
    if ($Saved) {
        $Events = @($Events)
        if (@($Events | Where-Object { (Get-SE2EventValue $_ 'runId') -cne $RunId }).Count) { $failures.Add('foreignRunEvent') }
        $phases = @($Events | ForEach-Object { [string](Get-SE2EventValue $_ 'phase') })
        if (($phases -join ',') -cne 'pluginLoaded,saveRequested,saveCompleted') { $failures.Add('saveProbe:' + ($phases -join '+')) }
        if ($Check.saveFinishedLogLines -ne 1) { $failures.Add('saveFinishedLogLines') }
        if (-not $Check.saveContainerOnDisk) { $failures.Add('saveContainerOnDisk') }
    } else {
        if ($null -eq $Check['saveDiff']) { $failures.Add('noSaveDiff') }
        elseif ($Check['saveDiff'].rewritten) { $failures.Add('playerOnlySaveChanged') }
    }
    return [pscustomobject]@{ ok = ($failures.Count -eq 0); failures = @($failures) }
}

# Case Untouched: a fresh world with the plugins loaded and the ledger off, then its save loaded with NO plugins.
# Passed when the plugin-free load reached the world without a load error. Whether the save metadata names the
# project bundle is recorded, not gated: retail lists it once the plugin is loaded, ledger or not, and the
# plugin-free load still succeeds (docs/integration/OPTIN-SPIKE-RESULT.md).
function Get-SE2UntouchedVerdict {
    param($Fresh, $SaveInfo, $Plain)
    $failures = New-Object 'Collections.Generic.List[string]'
    if ($null -eq $Fresh -or -not $Fresh.ok) { $failures.Add('freshLaunch') }
    if ($null -eq $SaveInfo) { $failures.Add('noSave') }
    if ($null -eq $Plain) { $failures.Add('noPluginFreeLoad') }
    else {
        if ($Plain.timedOut) { $failures.Add('pluginFreeTimedOut') }
        if (-not $Plain.worldLoadObserved) { $failures.Add('pluginFreeLoadRefused') }
        if ($Plain.loadFailed) { $failures.Add('pluginFreeLoadFailed') }
    }
    return [pscustomobject]@{ status = $(if ($failures.Count) { 'failed' } else { 'passed' }); failures = @($failures) }
}

# Case Withheld (question b): a ledger-bearing save loaded with the plugins present but the component NOT declared.
#   Refused       the load failed (an undeclared saved entry is a load error)
#   LoadedNoSave  it loaded but no save resulted, so kept-or-dropped cannot be decided (blocked)
#   Dropped       it loaded and saved, and the plugin reload found no ledger (Missing): the entry was discarded
#   Kept          the plugin reload found the seed ledger unchanged (same SHA-256 and revision)
#   Unexpected    anything else on reload (failed)
# The untouched original must still reload Valid/Active with its saved SHA-256 in every outcome.
function Get-SE2WithheldVerdict {
    param($Withheld, $ResultSave, $Reload, $Seed, $Original)
    $failures = New-Object 'Collections.Generic.List[string]'
    if ($null -eq $Original -or -not $Original.ok) { $failures.Add('originalNotIntact') }
    if (-not $Withheld.eventsOk) { $failures.Add('withheldEvents') }
    $blocked = $false
    if ($Withheld.timedOut) { $outcome = 'Blocked'; $blocked = $true }
    elseif (-not $Withheld.worldLoadObserved) { $outcome = 'Refused' }
    elseif (-not $ResultSave.path) { $outcome = 'LoadedNoSave'; $blocked = $true }
    elseif ($null -eq $Reload) { $outcome = 'NoReload'; $failures.Add('noReload') }
    elseif ($Reload.status -ceq 'Missing' -and $Reload.mode -ceq 'Uninitialized') { $outcome = 'Dropped' }
    elseif ($Reload.status -ceq 'Valid' -and $Reload.loadedSha -ceq $Seed.sha -and $Reload.loadedRevision -eq $Seed.revision) { $outcome = 'Kept' }
    else { $outcome = 'Unexpected'; $failures.Add('unexpectedReload') }
    $status = $(if ($failures.Count) { 'failed' } elseif ($blocked) { 'blocked' } else { 'passed' })
    return [pscustomobject]@{ status = $status; outcome = $outcome; failures = @($failures) }
}

# PanelInput verdict. passed means: the HUD toolbar input context (it takes the mouse wheel) was active before the panel
# opened, inactive while it was open and active again after it closed; while open the panel's own input context was
# active and the hotkey's input-thread callback kept running; the hotkey's toggle path closed and disposed the panel;
# and the launch was read-only. It does not prove what a physical wheel or key press does in a visible window.
function Test-SE2LedgerPanelInput {
    param([object[]]$Events, [string]$RunId, $Check)
    $failures = New-Object 'Collections.Generic.List[string]'
    foreach ($reason in @(Get-SE2LedgerLaunchFailures -Check $Check -Events $Events -RunId $RunId)) { $failures.Add($reason) }
    function Select-SE2InputPhase([string]$Phase) { @(@($Events) | Where-Object { $_.phase -ceq $Phase }) }
    $plugins = @(Select-SE2InputPhase 'pluginLoaded')
    $init = @(Select-SE2InputPhase 'ledgerInit')
    foreach ($failed in @(Select-SE2InputPhase 'inputFailed')) { $failures.Add("$(Get-SE2EventValue $failed 'stage'):$($failed.errorType)") }
    if ($plugins.Count -ne 1 -or -not (Test-SE2True $plugins[0].ledgerEnabled) -or $plugins[0].ui -cne 'Input' -or
        $init.Count -ne 1 -or $init[0].status -cne 'Missing') { $failures.Add('inputFixture') }
    $toolbar = @(Select-SE2InputPhase 'inputToolbar')
    $expected = @(@('before', $true), @('open', $false), @('closed', $true))
    $toolbarOk = $toolbar.Count -eq 3
    for ($i = 0; $toolbarOk -and $i -lt 3; $i++) {
        $item = $toolbar[$i]
        $active = Get-SE2EventValue $item 'toolbarActive'
        $toolbarOk = $null -eq $item.errorType -and (Get-SE2EventValue $item 'when') -ceq $expected[$i][0] -and
            $active -is [bool] -and $active -eq $expected[$i][1] -and (Get-SE2EventValue $item 'toolbarScreens') -eq 1 -and
            (Get-SE2EventValue $item 'toolbarLayer') -ceq 'Toolbar' -and ($expected[$i][1] -or (Get-SE2EventValue $item 'matchedReads') -ge 2)
    }
    if (-not $toolbarOk) { $failures.Add('inputToolbar') }
    $toggle = @(Select-SE2InputPhase 'inputPanelToggle')
    $states = @(Select-SE2InputPhase 'inputPanelState')
    if ($toggle.Count -ne 1 -or -not (Test-SE2True $toggle[0].accepted) -or $states.Count -ne 2 -or $states[0].state -cne 'Open' -or
        $states[1].state -cne 'Closed' -or -not (Test-SE2True $states[1].disposed) -or $states[1].panelCreations -ne 1) { $failures.Add('inputPanelStates') }
    $hotkey = @(Select-SE2InputPhase 'inputHotkeyClose')
    if ($hotkey.Count -ne 1 -or $null -ne $hotkey[0].errorType -or (Get-SE2EventValue $hotkey[0] 'route') -cne 'hotkeyToggle' -or
        -not (Test-SE2True (Get-SE2EventValue $hotkey[0] 'accepted')) -or -not (Test-SE2True (Get-SE2EventValue $hotkey[0] 'panelContextActive')) -or
        -not (Test-SE2True (Get-SE2EventValue $hotkey[0] 'probeInputHooked')) -or -not ((Get-SE2EventValue $hotkey[0] 'inputCallbacksWhileOpen') -gt 0)) { $failures.Add('inputHotkeyClose') }
    $done = @(Select-SE2InputPhase 'inputDone')
    $disposed = @(Select-SE2InputPhase 'inputDisposed')
    if ($done.Count -ne 1 -or $disposed.Count -ne 1 -or -not (Test-SE2True (Get-SE2EventValue $disposed[0] 'finished')) -or
        (Get-SE2EventValue $done[0] 'mode') -cne 'Uninitialized' -or (Get-SE2EventValue $done[0] 'revision') -ne -1) { $failures.Add('inputLifecycle') }
    # Read-only: no ledger command, UI press or save in this launch.
    if (@(Select-SE2InputPhase 'uiInvoke').Count -or @(Select-SE2InputPhase 'commandApplied').Count -or @(Select-SE2InputPhase 'commandRefused').Count -or
        @(Select-SE2InputPhase 'saveRequested').Count) { $failures.Add('inputNotReadOnly') }
    $order = @(@($Events) | Where-Object { $_.phase -cin 'inputToolbar', 'inputPanelToggle', 'inputPanelState', 'inputHotkeyClose', 'inputDone', 'inputDisposed' } |
        ForEach-Object { $_.phase }) -join ','
    $expectedOrder = 'inputToolbar,inputPanelToggle,inputPanelState,inputToolbar,inputHotkeyClose,inputPanelState,inputToolbar,inputDone,inputDisposed'
    if ($order -cne $expectedOrder) { $failures.Add('inputOrder') }
    return [pscustomobject]@{ status = $(if ($failures.Count) { 'failed' } else { 'passed' }); failures = @($failures)
        toolbar = @($toolbar | ForEach-Object { [ordered]@{ when = (Get-SE2EventValue $_ 'when'); active = (Get-SE2EventValue $_ 'toolbarActive')
            layer = (Get-SE2EventValue $_ 'toolbarLayer'); waitedTicks = (Get-SE2EventValue $_ 'waitedTicks'); errorType = $_.errorType } })
        hotkey = $(if ($hotkey.Count) { [ordered]@{ accepted = (Get-SE2EventValue $hotkey[0] 'accepted'); panelContextActive = (Get-SE2EventValue $hotkey[0] 'panelContextActive')
            inputCallbacksWhileOpen = (Get-SE2EventValue $hotkey[0] 'inputCallbacksWhileOpen') } } else { $null })
        focusOwnedSamples = $Check.focusOwnedSamples; focusSamples = $Check.focusSamples }
}

# R01 W2: the key outcomes a W2 launch must show, from its w2Summary verdicts and its event phases. Empty means the
# launch tested what it claims; each entry names a missing or wrong outcome. A run that hit a prerequisite or built no
# confirmation leaves these null, so it fails here instead of passing on spikeDone alone.
function Get-SE2W2OutcomeFailures {
    param([Parameter(Mandatory)][ValidateSet('survey', 'verify')][string]$Label,
        [Parameter(Mandatory)][AllowEmptyCollection()][System.Collections.IDictionary]$Verdicts,
        [AllowEmptyCollection()][string[]]$Phases = @())
    $failures = [System.Collections.Generic.List[string]]::new()
    function Test-W2Text([string]$Name, [string]$Expected) { $v = $Verdicts[$Name]; return $v -is [string] -and $v -ceq $Expected }
    function Test-W2Bool([string]$Name, [bool]$Expected) { $v = $Verdicts[$Name]; return $v -is [bool] -and $v -eq $Expected }
    if ($Label -ceq 'survey') {
        if (-not (Test-W2Text 'setUp' 'accepted')) { $failures.Add('w2SetUpNotAccepted') }
        if (-not (Test-W2Text 'bind' 'accepted')) { $failures.Add('w2BindNotAccepted') }
        if (-not (Test-W2Text 'buy' 'Applied')) { $failures.Add('w2BuyNotApplied') }
        if (-not (Test-W2Text 'sell' 'Applied')) { $failures.Add('w2SellNotApplied') }
        if (-not (Test-W2Bool 'buyRetryReplayed' $true)) { $failures.Add('w2BuyRetryNotReplayed') }
        if (-not (Test-W2Bool 'sellLinkedNativeInvoked' $false)) { $failures.Add('w2SellLinkedNativeNotProvenSkipped') }
        $dynamic = $Verdicts['sellDynamicRefusal']
        if (-not ($dynamic -is [string] -and $dynamic.Length -gt 0 -and $dynamic -cne 'None')) { $failures.Add('w2SellDynamicNotRefused') }
    } else {
        if (-not (Test-W2Bool 'verifySettleNativeInvoked' $false)) { $failures.Add('w2VerifySettleNativeNotProvenSkipped') }
        if (-not (Test-W2Bool 'verifyReplayed' $true)) { $failures.Add('w2VerifyNotReplayed') }
        if ($Phases -ccontains 'saveRequested') { $failures.Add('w2VerifySaved') }
    }
    # Fixture lookups stop at 512 grids: a truncated lookup may miss a fixture, so the launch proves nothing.
    if (Test-W2Bool 'fixtureScanTruncated' $true) { $failures.Add('w2FixtureScanTruncated') }
    elseif (-not (Test-W2Bool 'fixtureScanTruncated' $false)) { $failures.Add('w2FixtureScanUnknown') }
    # Callers wrap the call in @(): an empty result unrolls to nothing.
    return $failures.ToArray()
}

# R01 W2: facts that do not fail a launch but make one claim inconclusive. The large-base cost is "the largest grid"
# only when its search saw every grid.
function Get-SE2W2Inconclusive {
    param([Parameter(Mandatory)][ValidateSet('survey', 'verify')][string]$Label,
        [Parameter(Mandatory)][AllowEmptyCollection()][System.Collections.IDictionary]$Verdicts)
    if ($Label -cne 'survey') { return @() }
    $truncated = $Verdicts['largeBaseScanTruncated']
    if ($truncated -is [bool] -and -not $truncated) { return @() }
    return @($(if ($truncated -is [bool]) { 'largeBaseScanTruncated' } else { 'largeBaseScanUnknown' }))
}

# R01 W1b-K across save, reload and copy: the survey's final key (KkeyFinal) must be the key the saved port has after
# loading (each Verify's KkeyNow). A missing key is reported on its own (keyFinalMissing, reloadKeyMissing,
# copyKeyMissing) and leaves the comparison it belongs to $null, never false: false means the key changed.
function Get-SE2W1bKeyAcrossSave {
    param([System.Collections.IDictionary]$Survey, [System.Collections.IDictionary]$Reload, [System.Collections.IDictionary]$Copy)
    function Get-Key([System.Collections.IDictionary]$From, [string]$Name) {
        if ($null -eq $From) { return $null }
        $v = $From[$Name]
        if ($v -is [string] -and $v.Length) { return $v }
        return $null
    }
    # Not $reload / $copy: PowerShell names are case-insensitive, and those are the typed parameters.
    $final = Get-Key $Survey 'KkeyFinal'; $afterReload = Get-Key $Reload 'KkeyNow'; $afterCopy = Get-Key $Copy 'KkeyNow'
    return [ordered]@{
        surveyKeyFinal = $final; reloadKeyNow = $afterReload; copyKeyNow = $afterCopy
        keyFinalMissing = ($null -eq $final); reloadKeyMissing = ($null -eq $afterReload); copyKeyMissing = ($null -eq $afterCopy)
        sameAfterReload = $(if ($null -eq $final -or $null -eq $afterReload) { $null } else { $afterReload -ceq $final })
        sameAfterCopy = $(if ($null -eq $final -or $null -eq $afterCopy) { $null } else { $afterCopy -ceq $final })
    }
}

# R01 W3 NeverEnabled: Exchange lines in the never-enabled launch's plugin session log. Only the exact plugin-load host
# notice saying trading on is not world activity (it names the reader and the setting and touches no world); every
# other line naming the Exchange counts, including any other "Exchange host: " notice (trading off, no reader).
$script:SE2TradingOnHostNotice = 'Exchange host: retail port reader; trading on in settings.'
function Get-SE2NeverEnabledExchangeLines {
    param([string[]]$Lines)
    $exchange = @($Lines | Where-Object { $null -ne $_ -and $_.Contains('Exchange') })
    # The notice is the whole message: it ends the line (the log prefix comes before it).
    $pattern = '(^|\s)' + [regex]::Escape($script:SE2TradingOnHostNotice) + '\s*$'
    $notice = @($exchange | Where-Object { $_ -cmatch $pattern })
    return [ordered]@{ exchangeHostNotice = $notice.Count; exchangeLogLines = $exchange.Count - $notice.Count }
}

# R01 W3 Kill launch gate (Get-SE2FixtureForcedStopFailures' rules, for the W3Kill probe): the launcher force-stopped
# the owned process after w3KillReady (no window close, no clean shutdown), nothing failed, nothing saved, and no ledger
# capture happened once the killed trade had a result (a capture is what a save writes).
function Get-SE2W3KillFailures {
    param($Check, [object[]]$Events, [string]$RunId)
    $failures = New-Object 'Collections.Generic.List[string]'
    if (-not $Check.forcedStop) { $failures.Add('forcedStop') }
    if ($Check.stoppedProcessCount -lt 1) { $failures.Add('stoppedProcessCount') }
    if ($Check.closeWindowCount -ne 0) { $failures.Add('closeWindowCount') }
    if ($Check.cleanEngineShutdown) { $failures.Add('notInterrupted') }
    if ($Check.exitCode -eq 0) { $failures.Add('exitCode') }
    if ($Check.worldLoads -lt 1) { $failures.Add('worldLoads') }
    if ($Check.protectedProcessCount -ne 0) { $failures.Add('protectedProcessCount') }
    $focusOwned = $(if ($Check -is [Collections.IDictionary]) { $Check['focusOwnedSamples'] } else { Get-SE2EventValue $Check 'focusOwnedSamples' })
    if ($null -ne $focusOwned -and $focusOwned -ne 0) { $failures.Add('focusOwnedSamples') }
    if (@($Events).Count -eq 0) { $failures.Add('noEvents') }
    if (@($Events | Where-Object { (Get-SE2EventValue $_ 'runId') -cne $RunId }).Count) { $failures.Add('foreignRunEvent') }
    if (@($Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -match 'Failed$' }).Count) { $failures.Add('failedPhase') }
    $phases = @($Events | ForEach-Object { [string](Get-SE2EventValue $_ 'phase') })
    if ($phases -cnotcontains 'w3KillReady') { $failures.Add('killedBeforeKillReady') }
    if ($phases -ccontains 'spikeDone') { $failures.Add('probeFinishedBeforeKill') }
    $traded = -1
    for ($i = 0; $i -lt @($Events).Count; $i++) {
        if ([string](Get-SE2EventValue $Events[$i] 'phase') -ceq 'w3Result' -and [string](Get-SE2EventValue $Events[$i] 'label') -ceq 'killBuy') { $traded = $i; break }
    }
    if ($traded -lt 0) { $failures.Add('noKillTradeResult') }
    $lateCapture = $traded -ge 0 -and @($phases[$traded..($phases.Count - 1)] | Where-Object { $_ -ceq 'captureCalled' }).Count
    if (@($phases | Where-Object { $_ -cin 'saveRequested', 'saveCompleted' }).Count -or $lateCapture) { $failures.Add('savedBeforeStop') }
    return @($failures)
}

# The panel's Preview reason while the ledger is quarantined: ExchangeRefusalMessages.ForLedger(Quarantined), the player
# text (the probe records the text, not the code). LedgerW3GuardTests pins this copy to the product constant.
$script:SE2ExchangeQuarantinedMessage = 'The Exchange is quarantined. Save a bug report for review before resuming trades.'
# PERF-002 frame budget, in ms of p95 frame time, trading on minus trading off. Recorded in Runs 2 to 4: every on - off
# difference within 0.03 ms (Run 4 within 0.01 ms) at 60 FPS (16.67 ms frames, update p95 about 17.1 ms). 1 ms is about
# 30 times the largest recorded difference and 6% of a frame, so noise does not trip it and a real per-frame cost does.
$script:SE2W3FrameBudgetMs = 1.0

# R01 W3 acceptance window: one verdict per W3 case from the short w3Summary fields of each launch (survey, perf, reload;
# $null when that launch did not run or gave no summary) and the runner's own facts (Facts: the kill gate, the save
# manifest after the kill, the kill's w3KillReady fields, the perf windows). A case passes only on concrete outcomes:
# a missing field fails it, never passes it. Returns an ordered map: case -> @{ status; failures; numbers }.
function Get-SE2W3CaseResults {
    param([System.Collections.IDictionary]$Survey, [System.Collections.IDictionary]$Perf, [System.Collections.IDictionary]$Reload,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Facts)
    $results = [ordered]@{}
    function Get-W3([System.Collections.IDictionary]$From, [string]$Name) { if ($null -eq $From) { return $null } return $From[$Name] }
    function Test-W3Text([System.Collections.IDictionary]$From, [string]$Name, [string[]]$Expected) {
        $v = Get-W3 $From $Name; return $v -is [string] -and $Expected -ccontains $v }
    function Test-W3Bool([System.Collections.IDictionary]$From, [string]$Name, [bool]$Expected) {
        $v = Get-W3 $From $Name; return $v -is [bool] -and $v -eq $Expected }
    function Test-W3Number([System.Collections.IDictionary]$From, [string]$Name) {
        $v = Get-W3 $From $Name; return $null -ne $v -and $v -isnot [string] -and $v -isnot [bool] -and $v -is [ValueType] }
    function Test-W3Refused([System.Collections.IDictionary]$From, [string]$Label) {
        # Not applied, a named refusal, and the native effect proven skipped.
        $refusal = Get-W3 $From ($Label + '_refusal')
        return (Test-W3Text $From ($Label + '_outcome') @('refused')) -and $refusal -is [string] -and $refusal -cne 'None' -and
            (Test-W3Bool $From ($Label + '_nativeInvoked') $false)
    }
    function Add-W3Case([string]$Name, [System.Collections.Generic.List[string]]$Failures, [System.Collections.IDictionary]$Numbers, [string]$NotRun) {
        $status = $(if ($NotRun) { 'not-run' } elseif ($Failures.Count) { 'failed' } else { 'passed' })
        $results[$Name] = [ordered]@{ status = $status; failures = @($(if ($NotRun) { $NotRun } else { $Failures.ToArray() })); numbers = $Numbers }
    }

    # PERF-002: bound-port read cost at the fixtures and in the large world, and the frame windows (trading on vs off).
    $f = [System.Collections.Generic.List[string]]::new()
    $n = [ordered]@{}
    foreach ($where in @('fixtures', 'largeWorld')) {
        foreach ($k in @('_grids', '_blocks', '_perRefreshMs', '_quarry_portFor_median', '_quarry_observe_median', '_quarry_presence_median',
                '_quarry_refresh_p95', '_foundry_refresh_median', '_foundry_refresh_p95')) { $n[$where + $k] = Get-W3 $Survey ($where + $k) }
        if (-not (Test-W3Number $Survey ($where + '_perRefreshMs'))) { $f.Add($where + 'ReadCostMissing') }
        foreach ($station in @('quarry', 'foundry')) {
            if (-not (Test-W3Bool $Survey ($where + '_' + $station + '_resolved') $true)) { $f.Add($where + ':' + $station + 'NotResolved') }
            if (-not (Test-W3Number $Survey ($where + '_' + $station + '_refresh_count'))) { $f.Add($where + ':' + $station + 'NotTimed') }
        }
    }
    $n['baseBlocks'] = Get-W3 $Survey 'baseBlocks'
    if (-not ((Get-W3 $Survey 'baseBlocks') -ge 2048)) { $f.Add('largeBaseNotBuilt') }
    if (-not (Test-W3Text $Survey 'forcedBindBase_outcome' @('accepted'))) { $f.Add('largeBasePortNotBound') }
    if (-not ((Get-W3 $Survey 'largeWorld_grids') -ge 300)) { $f.Add('largeWorldUnder300Grids') }
    $n['perf_perRefreshMs'] = Get-W3 $Perf 'perf_perRefreshMs'
    $n['perf_grids'] = Get-W3 $Perf 'perf_grids'
    $n['perf_blocks'] = Get-W3 $Perf 'perf_blocks'
    if (-not (Test-W3Number $Perf 'perf_perRefreshMs')) { $f.Add('perfReadCostMissing') }
    $windows = @($Facts['perfWindows'])
    if ($windows.Count -ne 6) { $f.Add('perfWindows:' + $windows.Count) }
    # Three ABA pairs: exactly three trading-on and three trading-off windows (counted below).
    $on = @(); $off = @()
    foreach ($w in $windows) {
        $index = Get-SE2EventValue $w 'index'
        if ([int](Get-SE2EventValue (Get-SE2EventValue $w 'updateMs') 'count') -lt 10) { $f.Add('perfWindow' + $index + 'FewFrames') }
        $trading = [bool](Get-SE2EventValue $w 'trading')
        if ((Get-SE2EventValue $w 'tradingSetting') -ne $trading) { $f.Add('perfWindow' + $index + 'SettingMismatch') }
        $nonEmpty = [int](Get-SE2EventValue $w 'nonEmptyCaptures')
        if ($trading -and $nonEmpty -lt 1) { $f.Add('perfWindow' + $index + 'NoReadsWhileOn') }
        if (-not $trading -and $nonEmpty -ne 0) { $f.Add('perfWindow' + $index + 'ReadsWhileOff') }
        if ($trading) { $on += $w } else { $off += $w }
    }
    if ($on.Count -ne 3 -or $off.Count -ne 3) { $f.Add('perfWindowsOnOff:' + $on.Count + '/' + $off.Count) }
    foreach ($metric in @('updateMs', 'presentMs')) {
        foreach ($stat in @('p50', 'p95')) {
            $onValues = @($on | ForEach-Object { Get-SE2EventValue (Get-SE2EventValue $_ $metric) $stat } | Where-Object { $null -ne $_ })
            $offValues = @($off | ForEach-Object { Get-SE2EventValue (Get-SE2EventValue $_ $metric) $stat } | Where-Object { $null -ne $_ })
            if ($onValues.Count -and $offValues.Count) {
                $onMean = ($onValues | Measure-Object -Average).Average; $offMean = ($offValues | Measure-Object -Average).Average
                $n[$metric + '_' + $stat + '_on'] = [Math]::Round($onMean, 3)
                $n[$metric + '_' + $stat + '_off'] = [Math]::Round($offMean, 3)
                $n[$metric + '_' + $stat + '_onMinusOff'] = [Math]::Round($onMean - $offMean, 3)
            }
        }
        # Frame budget: trading on may not cost more than $script:SE2W3FrameBudgetMs at p95 over trading off. The ABA
        # windows run in one launch on one machine, so the difference, not the absolute p95 (vsync-bound, machine-bound),
        # is what the budget can judge. A missing p95 fails: the budget is never passed by default.
        $delta = $n[$metric + '_p95_onMinusOff']
        if ($null -eq $delta) { $f.Add('perfFrameStatsMissing:' + $metric) }
        elseif ($delta -gt $script:SE2W3FrameBudgetMs) { $f.Add('perfFrameBudget:' + $metric) }
    }
    $n['frameBudgetMs'] = $script:SE2W3FrameBudgetMs
    Add-W3Case 'PERF-002' $f $n $(if ($null -eq $Survey) { 'survey gave no summary' } else { $null })

    # Switched-off conveyor: the port reads Shared (never Isolated), and a first bind refuses on the conveyor.
    $f = [System.Collections.Generic.List[string]]::new()
    $n = [ordered]@{ sorterEnabled = (Get-W3 $Survey 'offSorterEnabled'); writers = (Get-W3 $Survey 'offWriters'); reach = (Get-W3 $Survey 'offReach')
        linked = (Get-W3 $Survey 'offLinked'); surveyConveyor = (Get-W3 $Survey 'offSurveyConveyor'); bindRefusal = (Get-W3 $Survey 'bindOff_bindRefusal') }
    if (-not (Test-W3Bool $Survey 'offSorterEnabled' $false)) { $f.Add('sorterNotSwitchedOff') }
    if (-not (Test-W3Text $Survey 'offWriters' @('Shared'))) { $f.Add('offPortNotShared') }
    if (-not (Test-W3Bool $Survey 'offLinked' $true)) { $f.Add('offPortNotLinked') }
    if (-not (Test-W3Text $Survey 'bindOff_outcome' @('refused')) -or -not (Test-W3Text $Survey 'bindOff_bindRefusal' @('ConveyorConnected'))) { $f.Add('offBindNotRefusedOnConveyor') }
    Add-W3Case 'OffConveyor' $f $n $(if ($null -eq $Survey) { 'survey gave no summary' } else { $null })

    # Docked ship: binding a docked port refuses; a bound port that gets docked reads Shared or Unknown and moves nothing.
    $f = [System.Collections.Generic.List[string]]::new()
    $n = [ordered]@{ beforeWriters = (Get-W3 $Survey 'dockBeforeWriters'); connected = (Get-W3 $Survey 'dockConnected'); writers = (Get-W3 $Survey 'dockWriters')
        reach = (Get-W3 $Survey 'dockReach'); sellRefusal = (Get-W3 $Survey 'sellDock_refusal'); sellPortRefusal = (Get-W3 $Survey 'sellDock_portRefusal')
        portOre = ('' + (Get-W3 $Survey 'sellDock_oreBefore') + '->' + (Get-W3 $Survey 'sellDock_oreAfter'))
        shipOre = ('' + (Get-W3 $Survey 'sellDock_shipOreBefore') + '->' + (Get-W3 $Survey 'sellDock_shipOreAfter'))
        dock2Connected = (Get-W3 $Survey 'dock2Connected'); dock2Writers = (Get-W3 $Survey 'dock2Writers'); dock2Reach = (Get-W3 $Survey 'dock2Reach')
        rebindRefusal = (Get-W3 $Survey 'rebindDock2_bindRefusal') }
    if (-not (Test-W3Text $Survey 'dockBeforeWriters' @('Isolated'))) { $f.Add('dockPortNotIsolatedBeforeDocking') }
    if (-not (Test-W3Text $Survey 'forcedBindDock_outcome' @('accepted'))) { $f.Add('dockPortNotBound') }
    if (-not (Test-W3Bool $Survey 'dockConnected' $true)) { $f.Add('shipNotDocked') }
    if (-not (Test-W3Bool $Survey 'dockKeyEqualsBound' $true)) { $f.Add('dockKeyChanged') }
    if (-not (Test-W3Text $Survey 'dockWriters' @('Shared', 'Unknown'))) { $f.Add('dockedPortNotSharedOrUnknown') }
    if (-not (Test-W3Refused $Survey 'sellDock')) { $f.Add('dockedSellNotRefused') }
    foreach ($pair in @(@('sellDock_oreBefore', 'sellDock_oreAfter'), @('sellDock_shipOreBefore', 'sellDock_shipOreAfter'))) {
        $before = Get-W3 $Survey $pair[0]; $after = Get-W3 $Survey $pair[1]
        if ($null -eq $before -or $null -eq $after -or $before -ne $after -or $before -ne 10) { $f.Add('dockedItemsMoved:' + $pair[0]) }
    }
    if (-not (Test-W3Bool $Survey 'dock2Connected' $true)) { $f.Add('ship2NotDocked') }
    if (-not (Test-W3Text $Survey 'rebindDock2_outcome' @('refused')) -or
        -not (Test-W3Text $Survey 'rebindDock2_bindRefusal' @('ConveyorConnected', 'ConveyorUnknown'))) { $f.Add('dockedBindNotRefused') }
    Add-W3Case 'Docked' $f $n $(if ($null -eq $Survey) { 'survey gave no summary' } else { $null })

    # Presence after death and respawn: never a reading while no live character exists (deadSamples: alive 0); every
    # reading is the live character's own distance, never the corpse's; re-measured after the respawn.
    $f = [System.Collections.Generic.List[string]]::new()
    $n = [ordered]@{ deadWindowSamples = (Get-W3 $Survey 'deadWindowSamples'); deadSamples = (Get-W3 $Survey 'deadSamples')
        presenceNotLiveCharacter = (Get-W3 $Survey 'presenceNotLiveCharacter')
        deadPresenceReadings = (Get-W3 $Survey 'deadPresenceReadings'); deadWindowPresenceReadings = (Get-W3 $Survey 'deadWindowPresenceReadings')
        buyWhileDead = ('' + (Get-W3 $Survey 'buyWhileDead_outcome') + '/' + (Get-W3 $Survey 'buyWhileDead_refusal'))
        respawnReport = (Get-W3 $Survey 'respawnReport'); afterRespawnOwned = (Get-W3 $Survey 'afterRespawnOwned'); afterRespawnAlive = (Get-W3 $Survey 'afterRespawnAlive')
        afterRespawnDead = (Get-W3 $Survey 'afterRespawnDead'); afterRespawnPresence = (Get-W3 $Survey 'afterRespawnPresence')
        afterRespawnAliveToBlock = (Get-W3 $Survey 'afterRespawnAliveToBlock')
        buyAfterRespawn = ('' + (Get-W3 $Survey 'buyAfterRespawn_outcome') + '/' + (Get-W3 $Survey 'buyAfterRespawn_refusal')) }
    if (-not ((Get-W3 $Survey 'deadSamples') -ge 1)) { $f.Add('deathNotObserved') }
    if ((Get-W3 $Survey 'deadPresenceReadings') -ne 0) { $f.Add('presenceReadWhileDead') }
    if ((Get-W3 $Survey 'presenceNotLiveCharacter') -ne 0) { $f.Add('presenceNotLiveCharacter') }
    if (-not (Test-W3Refused $Survey 'buyWhileDead')) { $f.Add('buyWhileDeadNotRefused') }
    elseif (-not (Test-W3Text $Survey 'buyWhileDead_refusal' @('PresenceUnknown'))) { $f.Add('buyWhileDeadNotPresenceUnknown') }
    if (-not (Test-W3Bool $Survey 'respawned' $true)) { $f.Add('notRespawned') }
    if (-not (Test-W3Number $Survey 'afterRespawnPresence')) { $f.Add('presenceNotRemeasuredAfterRespawn') }
    if (-not (Test-W3Text $Survey 'buyAfterRespawn_outcome' @('Applied'))) { $f.Add('buyAfterRespawnNotApplied') }
    Add-W3Case 'Presence' $f $n $(if ($null -eq $Survey) { 'survey gave no summary' } else { $null })

    # Forced stop after an applied, unsaved trade: the save is unchanged, the reload holds the survey state, and the same
    # order (same id) applies exactly once, since the world lost its effect with the ledger, and then replays.
    $f = [System.Collections.Generic.List[string]]::new()
    $kill = $Facts['kill']
    $n = [ordered]@{ killGate = (@($Facts['killGate']) -join ','); killOrderId = (Get-SE2EventValue $kill 'orderId')
        killOre = ('' + (Get-SE2EventValue $kill 'oreBefore') + '->' + (Get-SE2EventValue $kill 'oreAfter'))
        saveRewritten = $Facts['killSaveRewritten']; reloadFirstRevision = (Get-W3 $Reload 'first_revision'); surveyEndRevision = (Get-W3 $Survey 'end_revision')
        reloadOrderId = (Get-W3 $Reload 'reloadBuy_orderId'); reloadOre = ('' + (Get-W3 $Reload 'reloadBuy_oreBefore') + '->' + (Get-W3 $Reload 'reloadBuy_oreAfter')) }
    if (@($Facts['killGate']).Count) { $f.Add('killGate:' + (@($Facts['killGate']) -join '+')) }
    if ($null -eq $kill -or (Get-SE2EventValue $kill 'outcome') -cne 'Applied') { $f.Add('killTradeNotApplied') }
    if ($Facts['killSaveRewritten'] -isnot [bool] -or $Facts['killSaveRewritten']) { $f.Add('saveChangedByKilledLaunch') }
    foreach ($k in @('mode', 'revision', 'bindings', 'receipts', 'credits', 'isoOre')) {
        $a = Get-W3 $Reload ('first_' + $k); $b = Get-W3 $Survey ('end_' + $k)
        if ($null -eq $a -or $null -eq $b -or "$a" -cne "$b") { $f.Add('reloadNotSurveyState:' + $k) }
    }
    if (-not (Test-W3Text $Reload 'reloadBuy_outcome' @('Applied'))) { $f.Add('repeatedOrderNotApplied') }
    # Both order ids must be present: two missing ids are equal, and that is not the same order.
    $killOrderId = Get-SE2EventValue $kill 'orderId'; $reloadOrderId = Get-W3 $Reload 'reloadBuy_orderId'
    if ($null -ne $kill -and -not ($killOrderId -is [string] -and $killOrderId.Length)) { $f.Add('killOrderIdMissing') }
    if (-not ($reloadOrderId -is [string] -and $reloadOrderId.Length)) { $f.Add('reloadOrderIdMissing') }
    if ($null -eq $kill -or $reloadOrderId -cne $killOrderId) { $f.Add('repeatedOrderIdDiffers') }
    if ($null -eq $kill -or "$(Get-W3 $Reload 'reloadBuy_oreBefore')" -cne "$(Get-SE2EventValue $kill 'oreBefore')" -or
        (Get-W3 $Reload 'reloadBuy_oreDelta') -ne 5) { $f.Add('duplicatedOrLostItems') }
    if (-not (Test-W3Bool $Reload 'reloadBuyRetry_replayed' $true) -or -not (Test-W3Bool $Reload 'reloadBuyRetry_nativeInvoked' $false)) { $f.Add('repeatNotReplayed') }
    Add-W3Case 'ForcedStop' $f $n $(if ($null -eq $Survey) { 'survey gave no summary' } elseif ($null -eq $Reload -and $null -eq $kill) { 'kill and reload did not run' } else { $null })

    # Op id replay: a resubmitted applied order replays (no native effect), in the survey and after the reload.
    $f = [System.Collections.Generic.List[string]]::new()
    $n = [ordered]@{ surveyBuy = (Get-W3 $Survey 'buy_outcome'); surveyBuyDelta = (Get-W3 $Survey 'buy_oreDelta'); surveyRetryReplayed = (Get-W3 $Survey 'buyRetry_replayed')
        surveyRetryNative = (Get-W3 $Survey 'buyRetry_nativeInvoked'); surveyRetryDelta = (Get-W3 $Survey 'buyRetry_oreDelta')
        reloadRetryReplayed = (Get-W3 $Reload 'reloadBuyRetry_replayed'); reloadRetryDelta = (Get-W3 $Reload 'reloadBuyRetry_oreDelta') }
    if (-not (Test-W3Text $Survey 'buy_outcome' @('Applied')) -or (Get-W3 $Survey 'buy_oreDelta') -ne 5) { $f.Add('surveyBuyNotApplied') }
    if (-not (Test-W3Bool $Survey 'buyRetry_replayed' $true) -or -not (Test-W3Bool $Survey 'buyRetry_nativeInvoked' $false) -or
        (Get-W3 $Survey 'buyRetry_oreDelta') -ne 0) { $f.Add('surveyRetryNotReplayed') }
    if (-not (Test-W3Bool $Reload 'reloadBuyRetry_replayed' $true) -or (Get-W3 $Reload 'reloadBuyRetry_oreDelta') -ne 0) { $f.Add('reloadRetryNotReplayed') }
    Add-W3Case 'OpReplay' $f $n $(if ($null -eq $Survey) { 'survey gave no summary' } else { $null })

    # Limit trip: a buy limit 0.01 below the panel's quote refuses before any native effect.
    $f = [System.Collections.Generic.List[string]]::new()
    $n = [ordered]@{ outcome = (Get-W3 $Reload 'limitTrip_outcome'); refusal = (Get-W3 $Reload 'limitTrip_refusal'); nativeInvoked = (Get-W3 $Reload 'limitTrip_nativeInvoked')
        oreDelta = (Get-W3 $Reload 'limitTrip_oreDelta'); source = (Get-W3 $Reload 'limitTrip_source') }
    if (-not (Test-W3Refused $Reload 'limitTrip') -or (Get-W3 $Reload 'limitTrip_oreDelta') -ne 0) { $f.Add('limitNotTripped') }
    elseif (-not (Test-W3Text $Reload 'limitTrip_refusal' @('DomainRejected'))) { $f.Add('limitNotDomainRejected') }
    if (-not (Test-W3Text $Reload 'limitTrip_source' @('direct:limitBelowQuote'))) { $f.Add('limitOrderNotFromPanelQuote') }
    Add-W3Case 'LimitTrip' $f $n $(if ($null -eq $Reload) { 'reload gave no summary' } else { $null })

    # Uncertain quarantine: a failed verification records Uncertain and quarantines; trades refuse; the Uncertain order
    # replays as Uncertain; acknowledge resumes; the next trade applies.
    $f = [System.Collections.Generic.List[string]]::new()
    $n = [ordered]@{ uncertain = ('' + (Get-W3 $Reload 'uncertainTrade_outcome') + '/' + (Get-W3 $Reload 'uncertainTrade_refusal'))
        uncertainMode = (Get-W3 $Reload 'uncertainTrade_modeAfter'); uncertainNative = (Get-W3 $Reload 'uncertainTrade_nativeInvoked')
        whileQuarantined = ('' + (Get-W3 $Reload 'buyWhileQuarantined_outcome') + '/' + (Get-W3 $Reload 'buyWhileQuarantined_refusal'))
        whileQuarantinedSource = (Get-W3 $Reload 'buyWhileQuarantined_source'); whileQuarantinedPreview = (Get-W3 $Reload 'buyWhileQuarantined_previewRefusal')
        uncertainReplay = ('' + (Get-W3 $Reload 'uncertainReplay_outcome') + '/' + (Get-W3 $Reload 'uncertainReplay_refusal'))
        acknowledge = ('' + (Get-W3 $Reload 'acknowledge_outcome') + '/resumed=' + (Get-W3 $Reload 'acknowledge_resumed'))
        afterAcknowledge = (Get-W3 $Reload 'buyAfterAcknowledge_outcome') }
    $uncertain = (Test-W3Text $Reload 'uncertainTrade_outcome' @('Uncertain')) -or (Test-W3Text $Reload 'uncertainTrade_refusal' @('StationUncertain'))
    if (-not $uncertain -or -not (Test-W3Bool $Reload 'uncertainTrade_nativeInvoked' $true)) { $f.Add('verificationFailureNotUncertain') }
    if (-not (Test-W3Text $Reload 'uncertainTrade_modeAfter' @('Quarantined'))) { $f.Add('notQuarantined') }
    # Both layers: the panel's Preview gives no confirmation while quarantined, and the probe's own order is then
    # refused by the host's gate with no native call.
    if (-not (Test-W3Refused $Reload 'buyWhileQuarantined') -or -not (Test-W3Text $Reload 'buyWhileQuarantined_refusal' @('Quarantined')) -or
        -not (Test-W3Bool $Reload 'buyWhileQuarantined_nativeInvoked' $false)) { $f.Add('tradeWhileQuarantinedNotRefused') }
    if ([string]::IsNullOrEmpty([string](Get-W3 $Reload 'buyWhileQuarantined_previewRefusal'))) { $f.Add('previewNotRefusedWhileQuarantined') }
    elseif (-not (Test-W3Text $Reload 'buyWhileQuarantined_previewRefusal' @($script:SE2ExchangeQuarantinedMessage))) { $f.Add('previewNotQuarantinedReason') }
    if (-not (Test-W3Text $Reload 'uncertainReplay_refusal' @('StationUncertain')) -or -not (Test-W3Bool $Reload 'uncertainReplay_nativeInvoked' $false)) { $f.Add('uncertainReplayNotUncertain') }
    if (-not (Test-W3Text $Reload 'acknowledge_outcome' @('accepted'))) { $f.Add('acknowledgeNotAccepted') }
    if (-not (Test-W3Text $Reload 'buyAfterAcknowledge_outcome' @('Applied'))) { $f.Add('tradeAfterAcknowledgeNotApplied') }
    Add-W3Case 'Uncertain' $f $n $(if ($null -eq $Reload) { 'reload gave no summary' } else { $null })

    # Fixture lookups stop at 512 grids: a truncated lookup may miss a fixture, so every case built on that launch is void.
    foreach ($pair in @(@('survey', $Survey), @('reload', $Reload))) {
        if ($null -ne $pair[1] -and -not (Test-W3Bool $pair[1] 'fixtureScanTruncated' $false)) {
            foreach ($name in @($results.Keys)) {
                if ($results[$name].status -ne 'not-run') {
                    $results[$name].status = 'failed'
                    $results[$name].failures = @($results[$name].failures) + @($pair[0] + 'FixtureScanTruncatedOrUnknown')
                }
            }
        }
    }
    return $results
}

# R01 W4 refusal texts: the Core settlement's DomainRejected error for each refusal the W4 survey provokes (the probe records
# the text the host returns). LedgerW4GuardTests pins these copies to Core (FrontierMarket.Quote and StationExchange.Settle).
$script:SE2W4CreditsMessage = 'Project account has insufficient credits.'
$script:SE2W4StockMessage = 'Station has insufficient stock.'
$script:SE2W4StationRoomMessage = 'Station cargo is full.'
# The W4 market facts the verdicts use: FrontierState.Fixture's default stocks and the foundry's consumption a tick, the haul
# size, the receipt ring size (StationExchange.MaxReceipts) and the minimum separation. LedgerW4GuardTests pins them.
$script:SE2W4QuarryDefaultStock = 300
$script:SE2W4FoundryDefaultStock = 40
$script:SE2W4FoundryConsumption = 5
$script:SE2W4HaulUnits = 60
$script:SE2W4RingSize = 1024
$script:SE2W4MinSeparationMeters = 2000

# R01 W4 two-station loop (docs/releases/R01-WRAPUP.md item A1): one verdict per W4 case from the short w4Summary fields of
# the survey and the copy launch ($null when that launch did not run or gave no summary). Like Get-SE2W3CaseResults, a
# case passes only on concrete outcomes: a missing field fails it, never passes it. Returns an ordered map:
# case -> @{ status; failures; numbers }.
function Get-SE2W4CaseResults {
    param([System.Collections.IDictionary]$Survey, [System.Collections.IDictionary]$Copy)
    $results = [ordered]@{}
    function Get-W4([System.Collections.IDictionary]$From, [string]$Name) { if ($null -eq $From) { return $null } return $From[$Name] }
    function Test-W4Text([System.Collections.IDictionary]$From, [string]$Name, [string[]]$Expected) {
        if ($null -eq $From) { return $false }
        $v = $From[$Name]; return $v -is [string] -and $Expected -ccontains $v
    }
    function Test-W4Bool([System.Collections.IDictionary]$From, [string]$Name, [bool]$Expected) {
        if ($null -eq $From) { return $false }
        $v = $From[$Name]; return $v -is [bool] -and $v -eq $Expected
    }
    function Test-W4Number([System.Collections.IDictionary]$From, [string]$Name) {
        if ($null -eq $From -or $null -eq $From[$Name]) { return $false }
        $v = $From[$Name]
        $type = [Type]::GetTypeCode($v.GetType())
        if ($type -notin @([TypeCode]::Int32, [TypeCode]::Int64, [TypeCode]::Decimal, [TypeCode]::Double, [TypeCode]::Single)) {
            return $false
        }
        return -not ([double]::IsNaN($v) -or [double]::IsInfinity($v))
    }
    function Convert-W4Decimal($Value) {
        # JSON deserializes fractional numbers as floating point. Recover the printed decimal before comparing cents or ore.
        if ($Value -is [double] -or $Value -is [single]) {
            $culture = [Globalization.CultureInfo]::InvariantCulture
            return [decimal]::Parse($Value.ToString('R', $culture), [Globalization.NumberStyles]::Float, $culture)
        }
        return [decimal]$Value
    }
    function Test-W4Count([System.Collections.IDictionary]$From, [string]$Name, [long]$Minimum = 0) {
        if (-not (Test-W4Number $From $Name)) { return $false }
        $v = $From[$Name]
        if ($v -lt $Minimum -or $v -gt [long]::MaxValue) { return $false }
        $decimal = Convert-W4Decimal $v
        return ($decimal -ne 0 -or $v -eq 0) -and [decimal]::Truncate($decimal) -eq $decimal
    }
    function Test-W4Money([System.Collections.IDictionary]$From, [string]$Name) {
        if (-not (Test-W4Number $From $Name)) { return $false }
        $v = $From[$Name]
        if ($v -lt 0 -or $v -gt 1000000000000) { return $false }
        $decimal = Convert-W4Decimal $v
        return ($decimal -ne 0 -or $v -eq 0) -and [decimal]::Round($decimal, 2) -eq $decimal
    }
    function Test-W4Timing([System.Collections.IDictionary]$From, [string]$Name) {
        return (Test-W4Number $From $Name) -and $From[$Name] -ge 0
    }
    function Test-W4Equal([System.Collections.IDictionary]$From, [string]$Name, $Expected) {
        return (Test-W4Number $From $Name) -and (Get-W4 $From $Name) -eq $Expected }
    function Test-W4Applied([System.Collections.IDictionary]$From, [string]$Label, [long]$OreDelta) {
        if (-not (Test-W4Text $From ($Label + '_outcome') @('Applied')) -or
            -not (Test-W4Bool $From ($Label + '_nativeInvoked') $true) -or
            -not (Test-W4Bool $From ($Label + '_replayed') $false) -or
            -not (Test-W4Equal $From ($Label + '_oreDelta') $OreDelta)) { return $false }
        foreach ($fact in @('oreBefore', 'oreAfter')) {
            $key = $Label + '_' + $fact
            if (-not (Test-W4Number $From $key) -or $From[$key] -lt 0 -or $From[$key] -gt [long]::MaxValue) { return $false }
        }
        $before = Convert-W4Decimal $From[$Label + '_oreBefore']
        $after = Convert-W4Decimal $From[$Label + '_oreAfter']
        if ($after - $before -ne $OreDelta) { return $false }
        foreach ($fact in @('creditsBefore', 'creditsAfter', 'receiptTotal')) {
            if (-not (Test-W4Money $From ($Label + '_' + $fact))) { return $false }
        }
        $total = Convert-W4Decimal $From[$Label + '_receiptTotal']
        $accountDelta = (Convert-W4Decimal $From[$Label + '_creditsAfter']) - (Convert-W4Decimal $From[$Label + '_creditsBefore'])
        return $total -gt 0 -and $accountDelta -eq (-[Math]::Sign($OreDelta) * $total)
    }
    # Refused with the named refusal and text, no native call, no item moved and the account unchanged; the revision
    # changes only for economy ticks between submit and completion, each publishing exactly one revision.
    function Get-W4RefusalFailures([System.Collections.IDictionary]$From, [string]$Label, [string]$Refusal, [string[]]$Text) {
        $out = @()
        if (-not (Test-W4Text $From ($Label + '_outcome') @('refused'))) { $out += $Label + ':notRefused' }
        if (-not (Test-W4Text $From ($Label + '_refusal') @($Refusal))) { $out += $Label + ':refusal' }
        if (-not (Test-W4Text $From ($Label + '_error') $Text)) { $out += $Label + ':text' }
        if (-not (Test-W4Bool $From ($Label + '_nativeInvoked') $false)) { $out += $Label + ':nativeInvoked' }
        if (-not (Test-W4Equal $From ($Label + '_oreDelta') 0)) { $out += $Label + ':itemsMoved' }
        $cb = Get-W4 $From ($Label + '_creditsBefore'); $ca = Get-W4 $From ($Label + '_creditsAfter')
        if (-not (Test-W4Money $From ($Label + '_creditsBefore')) -or -not (Test-W4Money $From ($Label + '_creditsAfter')) -or
            (Convert-W4Decimal $cb) -ne (Convert-W4Decimal $ca)) { $out += $Label + ':creditsChanged' }
        $tb = Get-W4 $From ($Label + '_tickBefore'); $ta = Get-W4 $From ($Label + '_tickAfter')
        $rb = Get-W4 $From ($Label + '_revisionBefore'); $ra = Get-W4 $From ($Label + '_revisionAfter')
        $invalid = @('tickBefore', 'tickAfter', 'revisionBefore', 'revisionAfter' |
            Where-Object { -not (Test-W4Count $From ($Label + '_' + $_)) })
        if ($invalid.Count) { $out += $Label + ':invalidTickOrRevision' }
        elseif ($ta -lt $tb -or $ra -lt $rb -or
            (Convert-W4Decimal $ra) - (Convert-W4Decimal $rb) -ne
            (Convert-W4Decimal $ta) - (Convert-W4Decimal $tb)) { $out += $Label + ':revisionChanged' }
        return $out
    }
    function Add-W4Case([string]$Name, [System.Collections.Generic.List[string]]$Failures, [System.Collections.IDictionary]$Numbers, [string]$NotRun) {
        $status = $(if ($NotRun) { 'not-run' } elseif ($Failures.Count) { 'failed' } else { 'passed' })
        $results[$Name] = [ordered]@{ status = $status; failures = @($(if ($NotRun) { $NotRun } else { $Failures.ToArray() })); numbers = $Numbers }
    }
    $noSurvey = $(if ($null -eq $Survey) { 'survey gave no summary' } else { $null })

    # Bind: both ports bound by the real host bind (the W4 probe has no forced bind), each candidate static; the two ports
    # at least 2 km apart (the host's own bound-port distance and the probe's block-to-block distance); the far port cannot
    # be bound from the quarry (not a candidate).
    $f = [System.Collections.Generic.List[string]]::new()
    $n = [ordered]@{ quarry = (Get-W4 $Survey 'bindQuarry_outcome'); foundry = (Get-W4 $Survey 'bindFoundry_outcome')
        separationMeters = (Get-W4 $Survey 'bindFoundry_separationMeters'); portSeparationMeters = (Get-W4 $Survey 'atFoundry_portSeparationMeters')
        farBind = ('' + (Get-W4 $Survey 'bindFoundryFar_outcome') + '/' + (Get-W4 $Survey 'bindFoundryFar_bindRefusal'))
        foundryCandidateDistance = (Get-W4 $Survey 'bindFoundry_candidateDistance') }
    foreach ($label in @('bindQuarry', 'bindFoundry')) {
        if (-not (Test-W4Text $Survey ($label + '_outcome') @('accepted'))) { $f.Add($label + 'NotAccepted') }
        if (-not (Test-W4Bool $Survey ($label + '_candidateStatic') $true)) { $f.Add($label + 'NotStatic') }
    }
    foreach ($k in @('bindFoundry_separationMeters', 'atFoundry_portSeparationMeters')) {
        if (-not (Test-W4Number $Survey $k) -or (Get-W4 $Survey $k) -lt $script:SE2W4MinSeparationMeters) { $f.Add('under2km:' + $k) }
    }
    if (-not (Test-W4Text $Survey 'bindFoundryFar_outcome' @('refused')) -or -not (Test-W4Text $Survey 'bindFoundryFar_bindRefusal' @('CandidateMissing'))) { $f.Add('farBindNotRefused') }
    Add-W4Case 'Bind' $f $n $noSurvey

    # Two-station loop: buy 60 at the quarry, the Dev haul stand-in moves the same 60 (labelled), sell 60 at the foundry.
    $f = [System.Collections.Generic.List[string]]::new()
    $n = [ordered]@{ buy = (Get-W4 $Survey 'buyQuarry_outcome'); buyTotal = (Get-W4 $Survey 'buyQuarry_receiptTotal'); haul = (Get-W4 $Survey 'haulLabel')
        withdrawn = (Get-W4 $Survey 'haulWithdrawn'); deposited = (Get-W4 $Survey 'haulDeposited'); sell = (Get-W4 $Survey 'sellFoundry_outcome')
        sellTotal = (Get-W4 $Survey 'sellFoundry_receiptTotal')
        credits = ('' + (Get-W4 $Survey 'buyQuarry_creditsBefore') + '->' + (Get-W4 $Survey 'sellFoundry_creditsAfter')) }
    if (-not (Test-W4Applied $Survey 'buyQuarry' $script:SE2W4HaulUnits)) { $f.Add('quarryBuyNotApplied') }
    if (-not (Test-W4Text $Survey 'haulLabel' @('devHaulStandIn'))) { $f.Add('haulNotLabelled') }
    if (-not (Test-W4Equal $Survey 'haulWithdrawn' $script:SE2W4HaulUnits) -or -not (Test-W4Equal $Survey 'haulDeposited' $script:SE2W4HaulUnits)) { $f.Add('haulIncomplete') }
    if (-not (Test-W4Equal $Survey 'haulQuarryDelta' (-$script:SE2W4HaulUnits)) -or
        -not (Test-W4Equal $Survey 'haulFoundryDelta' $script:SE2W4HaulUnits)) { $f.Add('haulOreDelta') }
    if (-not (Test-W4Applied $Survey 'sellFoundry' (-$script:SE2W4HaulUnits))) { $f.Add('foundrySellNotApplied') }
    Add-W4Case 'TwoStationLoop' $f $n $noSurvey

    # Price response (MKT-003): the delivery raises the foundry's stock by 60 and lowers its bid; two or more economy ticks
    # later consumption has taken 5 a tick and the bid is up again.
    $f = [System.Collections.Generic.List[string]]::new()
    $sb = Get-W4 $Survey 'sellFoundry_stationStockBefore'; $sa = Get-W4 $Survey 'sellFoundry_stationStockAfter'
    $tb = Get-W4 $Survey 'sellFoundry_tickBefore'; $ta = Get-W4 $Survey 'sellFoundry_tickAfter'
    $bb = Get-W4 $Survey 'sellFoundry_bidBefore'; $ba = Get-W4 $Survey 'sellFoundry_bidAfter'
    $tt = Get-W4 $Survey 'afterTicks_tick'; $st = Get-W4 $Survey 'afterTicks_foundryStock'; $bt = Get-W4 $Survey 'afterTicks_foundryBid'
    $n = [ordered]@{ stock = ('' + $sb + '->' + $sa + '->' + $st); bid = ('' + $bb + '->' + $ba + '->' + $bt); tick = ('' + $tb + '->' + $ta + '->' + $tt) }
    $invalidStocks = @('sellFoundry_stationStockBefore', 'sellFoundry_stationStockAfter', 'afterTicks_foundryStock' |
        Where-Object { -not (Test-W4Count $Survey $_) })
    $invalidBids = @('sellFoundry_bidBefore', 'sellFoundry_bidAfter', 'afterTicks_foundryBid' |
        Where-Object { -not (Test-W4Money $Survey $_) })
    $invalidTicks = @('sellFoundry_tickBefore', 'sellFoundry_tickAfter', 'afterTicks_tick' |
        Where-Object { -not (Test-W4Count $Survey $_) })
    if ($invalidTicks.Count -or $ta -lt $tb) { $f.Add('invalidDeliveryTick') }
    elseif ($invalidStocks.Count -or $invalidBids.Count) { $f.Add('invalidStockOrBid') }
    else {
        $duringDelivery = (Convert-W4Decimal $ta) - (Convert-W4Decimal $tb)
        $ticksAfter = (Convert-W4Decimal $tt) - (Convert-W4Decimal $ta)
        $n['ticksAfterDelivery'] = $ticksAfter
        if ($sa -ne [decimal]$sb + $script:SE2W4HaulUnits - $script:SE2W4FoundryConsumption * $duringDelivery) { $f.Add('deliveryStockWrong') }
        if (-not ($ba -lt $bb)) { $f.Add('bidDidNotFall') }
        if ($ticksAfter -lt 2) { $f.Add('fewerThan2Ticks') }
        if ($st -ne [decimal]$sa - $script:SE2W4FoundryConsumption * $ticksAfter) { $f.Add('consumptionWrong') }
        if (-not ($bt -gt $ba)) { $f.Add('bidDidNotRise') }
    }
    if (-not (Test-W4Equal $Survey 'setUp_foundryConsumption' $script:SE2W4FoundryConsumption)) { $f.Add('consumptionNotFixture') }
    Add-W4Case 'PriceResponse' $f $n $noSurvey

    # Amendment 7 (ADR-010): stock at the defaults right after set-up, Tick anchored to the clock (no catch-up), then one
    # tick a period: never ahead of the clock or more than one period behind, exactly one tick per forward step, and every
    # Advanced result applied exactly one tick and skipped none.
    $f = [System.Collections.Generic.List[string]]::new()
    $n = [ordered]@{ setUpFrameSeconds = (Get-W4 $Survey 'setUp_frameSeconds'); setUpTick = (Get-W4 $Survey 'setUp_tick'); setUpTarget = (Get-W4 $Survey 'setUp_target')
        stocks = ('' + (Get-W4 $Survey 'setUp_quarryStock') + '/' + (Get-W4 $Survey 'setUp_foundryStock')); consumed = (Get-W4 $Survey 'setUp_consumed')
        periodMs = (Get-W4 $Survey 'setUp_periodMs'); samples = (Get-W4 $Survey 'economySamples'); steps = (Get-W4 $Survey 'tickSteps')
        maxStep = (Get-W4 $Survey 'tickMaxStep'); ahead = (Get-W4 $Survey 'tickAheadSamples'); lag = (Get-W4 $Survey 'tickLagSamples')
        advancedSeen = (Get-W4 $Survey 'advancedSeen'); advancedNotSingle = (Get-W4 $Survey 'advancedNotSingle')
        driverAdvanced = (Get-W4 $Survey 'driverAdvanced') }
    if (-not (Test-W4Text $Survey 'setUp_outcome' @('accepted'))) { $f.Add('setUpNotAccepted') }
    if (-not (Test-W4Count $Survey 'setUp_tick') -or -not (Test-W4Count $Survey 'setUp_target') -or
        (Get-W4 $Survey 'setUp_tick') -ne (Get-W4 $Survey 'setUp_target')) { $f.Add('tickNotAnchored') }
    if (-not (Test-W4Count $Survey 'setUp_tick' 1)) { $f.Add('setUpBeforeFirstPeriod') }
    if (-not (Test-W4Equal $Survey 'setUp_quarryStock' $script:SE2W4QuarryDefaultStock) -or
        -not (Test-W4Equal $Survey 'setUp_foundryStock' $script:SE2W4FoundryDefaultStock) -or
        -not (Test-W4Equal $Survey 'setUp_consumed' 0)) { $f.Add('stockNotDefaultAfterSetUp') }
    $sampleCount = Get-W4 $Survey 'economySamples'
    $steps = Get-W4 $Survey 'tickSteps'
    $advanced = Get-W4 $Survey 'advancedSeen'
    if (-not (Test-W4Count $Survey 'tickSteps' 2)) { $f.Add('fewerThan2TickSteps') }
    if (-not (Test-W4Count $Survey 'economySamples' 2) -or
        -not (Test-W4Count $Survey 'tickSteps' 2) -or $sampleCount -lt $steps) { $f.Add('inconsistentEconomySamples') }
    if (-not (Test-W4Equal $Survey 'tickMaxStep' 1)) { $f.Add('catchUpStep') }
    if (-not (Test-W4Equal $Survey 'tickBackwardsSamples' 0)) { $f.Add('tickWentBackward') }
    if (-not (Test-W4Equal $Survey 'tickAheadSamples' 0)) { $f.Add('tickAheadOfClock') }
    if (-not (Test-W4Equal $Survey 'tickLagSamples' 0)) { $f.Add('tickBehindClock') }
    if (-not (Test-W4Count $Survey 'advancedSeen' 1)) { $f.Add('noAdvancedTickSeen') }
    # The final timed tick may run after the final observation of the ledger's Tick.
    if ((Test-W4Count $Survey 'advancedSeen' 1) -and (Test-W4Count $Survey 'tickSteps' 2) -and
        [decimal]$advanced -gt [decimal]$steps + 1) { $f.Add('inconsistentAdvancedCount') }
    if (-not (Test-W4Equal $Survey 'advancedNotSingle' 0)) { $f.Add('advancedNotOneTick') }
    # With consumption zeroed a catch-up would not show in the stock: the world must consume like the fixture.
    if (-not (Test-W4Equal $Survey 'setUp_foundryConsumption' $script:SE2W4FoundryConsumption)) { $f.Add('consumptionNotFixture') }
    # The probe also calls the scheduler (timed); the shipped driver must have ticked on its own at least once.
    if (-not (Test-W4Count $Survey 'driverAdvanced' 1)) { $f.Add('driverNeverTicked') }
    elseif ((Test-W4Count $Survey 'advancedSeen' 1) -and
        (Get-W4 $Survey 'driverAdvanced') -gt $advanced) { $f.Add('inconsistentDriverCount') }
    Add-W4Case 'Amendment7' $f $n $noSurvey

    # Refusals (MKT-002): funds, units in the port, station stock, station room and port room, each refused with its own
    # refusal and text, before any native effect.
    $f = [System.Collections.Generic.List[string]]::new()
    $n = [ordered]@{ credits = ('' + (Get-W4 $Survey 'refuseCredits_refusal') + '/' + (Get-W4 $Survey 'refuseCredits_error'))
        creditsQuoteTotal = (Get-W4 $Survey 'refuseCredits_quoteTotal')
        units = ('' + (Get-W4 $Survey 'refuseUnits_refusal') + '/' + (Get-W4 $Survey 'refuseUnits_portRefusal'))
        stock = ('' + (Get-W4 $Survey 'refuseStock_refusal') + '/' + (Get-W4 $Survey 'refuseStock_error'))
        stationRoom = ('' + (Get-W4 $Survey 'refuseStationRoom_refusal') + '/' + (Get-W4 $Survey 'refuseStationRoom_error'))
        stationRoomUnits = (Get-W4 $Survey 'stationRoomUnits')
        portRoom = ('' + (Get-W4 $Survey 'refusePortRoom_refusal') + '/' + (Get-W4 $Survey 'refusePortRoom_portRefusal'))
        portFillDeposited = (Get-W4 $Survey 'portFillDeposited') }
    foreach ($x in @(Get-W4RefusalFailures $Survey 'refuseCredits' 'DomainRejected' @($script:SE2W4CreditsMessage))) { $f.Add($x) }
    foreach ($x in @(Get-W4RefusalFailures $Survey 'refuseUnits' 'PortRejected' @('InsufficientUnits'))) { $f.Add($x) }
    foreach ($x in @(Get-W4RefusalFailures $Survey 'refuseStock' 'DomainRejected' @($script:SE2W4StockMessage))) { $f.Add($x) }
    foreach ($x in @(Get-W4RefusalFailures $Survey 'refuseStationRoom' 'DomainRejected' @($script:SE2W4StationRoomMessage))) { $f.Add($x) }
    foreach ($x in @(Get-W4RefusalFailures $Survey 'refusePortRoom' 'PortRejected' @('InsufficientMass', 'InsufficientVolume'))) { $f.Add($x) }
    if (-not (Test-W4Text $Survey 'refuseUnits_portRefusal' @('InsufficientUnits'))) { $f.Add('refuseUnits:portRefusal') }
    if (-not (Test-W4Text $Survey 'refusePortRoom_portRefusal' @('InsufficientMass', 'InsufficientVolume'))) { $f.Add('refusePortRoom:portRefusal') }
    if (-not (Test-W4Number $Survey 'refuseCredits_quoteTotal') -or -not (Test-W4Number $Survey 'refuseCredits_creditsBefore') -or
        (Get-W4 $Survey 'refuseCredits_quoteTotal') -le (Get-W4 $Survey 'refuseCredits_creditsBefore')) { $f.Add('refuseCredits:quoteNotAboveCredits') }
    Add-W4Case 'Refusals' $f $n $noSurvey

    # Round trip at one station: two half buys cost at least the whole order's quote (splitting does not dodge the edge
    # pricing), and selling the units straight back returns less than they cost: the spread is lost.
    $f = [System.Collections.Generic.List[string]]::new()
    $t1 = Get-W4 $Survey 'splitBuy1_receiptTotal'; $t2 = Get-W4 $Survey 'splitBuy2_receiptTotal'; $ts = Get-W4 $Survey 'roundTripSell_receiptTotal'
    $q = Get-W4 $Survey 'quote10'
    $n = [ordered]@{ splitBuy1 = $t1; splitBuy2 = $t2; sellBack = $ts; quote10 = $q }
    foreach ($label in @('splitBuy1', 'splitBuy2')) { if (-not (Test-W4Applied $Survey $label 5)) { $f.Add($label + 'NotApplied') } }
    if (-not (Test-W4Applied $Survey 'roundTripSell' (-10))) { $f.Add('sellBackNotApplied') }
    if (-not ((Test-W4Money $Survey 'splitBuy1_receiptTotal') -and (Test-W4Money $Survey 'splitBuy2_receiptTotal') -and
        (Test-W4Money $Survey 'roundTripSell_receiptTotal'))) {
        $f.Add('totalsMissing')
    } else {
        $cost = (Convert-W4Decimal $t1) + (Convert-W4Decimal $t2)
        $n['loss'] = $cost - (Convert-W4Decimal $ts)
        if ($n['loss'] -le 0) { $f.Add('spreadNotLost') }
        if (-not (Test-W4Money $Survey 'quote10') -or $q -le 0 -or $cost -lt (Convert-W4Decimal $q)) { $f.Add('splitCheaperThanQuote') }
    }
    Add-W4Case 'RoundTrip' $f $n $noSurvey

    # PERF-002 additions: the economy tick, a host trade and the panel's port read with the receipt ring full (1,024), the
    # ring filled by real trades, and the copy loading and trading with the full ring.
    $f = [System.Collections.Generic.List[string]]::new()
    $n = [ordered]@{ receipts = (Get-W4 $Survey 'end_receipts'); payloadBytes = (Get-W4 $Survey 'end_payloadBytes'); fillTrades = (Get-W4 $Survey 'ringFillTrades')
        fillFirstMedianMs = (Get-W4 $Survey 'fillMs_firstMedian'); fillNearFullMedianMs = (Get-W4 $Survey 'fillMs_nearFullMedian'); fillNearFullP95Ms = (Get-W4 $Survey 'fillMs_nearFullP95')
        fillMaxMs = (Get-W4 $Survey 'fillMs_max'); buyFullRingHostMs = (Get-W4 $Survey 'buyFullRing_hostMs'); sellFullRingHostMs = (Get-W4 $Survey 'sellFullRing_hostMs')
        tickAdvancedFullMedianMs = (Get-W4 $Survey 'tickAdvancedFull_medianMs'); tickAdvancedFullCount = (Get-W4 $Survey 'tickAdvancedFull_count')
        tickAdvancedSmallMedianMs = (Get-W4 $Survey 'tickAdvancedSmall_medianMs'); tickNotDueFullMedianMs = (Get-W4 $Survey 'tickNotDueFull_medianMs')
        captureFullMedianMs = (Get-W4 $Survey 'captureFull_medianMs'); captureSmallMedianMs = (Get-W4 $Survey 'captureSmall_medianMs')
        copyReceipts = (Get-W4 $Copy 'first_receipts'); copyPayloadBytes = (Get-W4 $Copy 'first_payloadBytes'); copySellHostMs = (Get-W4 $Copy 'copySell_hostMs') }
    if (-not (Test-W4Bool $Survey 'ringFillDone' $true) -or $null -ne (Get-W4 $Survey 'ringFillError') -or
        -not (Test-W4Equal $Survey 'ringFillFailures' 0) -or -not (Test-W4Count $Survey 'ringFillTrades' 1)) { $f.Add('ringFillFailed') }
    if (-not (Test-W4Equal $Survey 'end_receipts' $script:SE2W4RingSize)) { $f.Add('ringNotFull') }
    if (-not (Test-W4Count $Survey 'end_payloadBytes' 1) -or -not (Test-W4Count $Copy 'first_payloadBytes' 1)) { $f.Add('missingPayload') }
    foreach ($k in @('fillMs_count', 'fillMs_nearFullCount', 'tickAdvancedFull_count', 'tickNotDueFull_count', 'captureFull_count')) {
        if (-not (Test-W4Count $Survey $k 1)) { $f.Add('noTimingSamples:' + $k) }
    }
    foreach ($k in @('fillMs_firstMedian', 'fillMs_nearFullMedian', 'fillMs_nearFullP95', 'fillMs_max',
        'tickAdvancedFull_medianMs', 'tickNotDueFull_medianMs', 'captureFull_medianMs')) {
        if (-not (Test-W4Timing $Survey $k)) { $f.Add('notTimed:' + $k) }
    }
    foreach ($trade in @(@($Survey, 'buyFullRing', 1), @($Survey, 'sellFullRing', -1), @($Copy, 'copySell', -1))) {
        $from = $trade[0]; $label = $trade[1]
        if (-not (Test-W4Applied $from $label $trade[2]) -or -not (Test-W4Timing $from ($label + '_hostMs')) -or
            -not (Test-W4Equal $from ($label + '_receiptsBefore') $script:SE2W4RingSize) -or
            -not (Test-W4Equal $from ($label + '_receiptsAfter') $script:SE2W4RingSize)) { $f.Add($label + 'NotAppliedWithFullRing') }
    }
    if (-not (Test-W4Equal $Copy 'first_receipts' $script:SE2W4RingSize)) { $f.Add('copyRingNotFull') }
    Add-W4Case 'PERF-002' $f $n $noSurvey

    # Copied save: a copy of the survey save under a new run name holds both bindings (same keys), the full ring (same last
    # order) and the same account; both ports resolve there and read Isolated; the quarry port still trades.
    $f = [System.Collections.Generic.List[string]]::new()
    $n = [ordered]@{ bindings = (Get-W4 $Copy 'first_bindings')
        receipts = ('' + (Get-W4 $Survey 'end_receipts') + '->' + (Get-W4 $Copy 'first_receipts'))
        credits = ('' + (Get-W4 $Survey 'end_credits') + '->' + (Get-W4 $Copy 'first_credits'))
        quarryWriters = (Get-W4 $Copy 'copyPorts_quarryWriters'); foundryWriters = (Get-W4 $Copy 'copyPorts_foundryWriters')
        copySell = (Get-W4 $Copy 'copySell_outcome') }
    foreach ($k in @('quarryKey', 'foundryKey', 'lastReceiptOrderId')) {
        $a = Get-W4 $Survey ('end_' + $k)
        $same = $a -is [string] -and -not [string]::IsNullOrWhiteSpace($a) -and
            (Test-W4Text $Survey ('end_' + $k) @($a)) -and (Test-W4Text $Copy ('first_' + $k) @($a))
        $n[$k + 'Same'] = $same
        if (-not $same) { $f.Add('changedAcrossCopy:' + $k) }
    }
    if ((Get-W4 $Copy 'first_quarryKey') -ceq (Get-W4 $Copy 'first_foundryKey')) { $f.Add('copyPortKeysNotDistinct') }
    foreach ($k in @('receipts', 'credits')) {
        if (-not (Test-W4Number $Survey ('end_' + $k)) -or -not (Test-W4Number $Copy ('first_' + $k)) -or
            (Get-W4 $Survey ('end_' + $k)) -ne (Get-W4 $Copy ('first_' + $k))) { $f.Add('changedAcrossCopy:' + $k) }
    }
    if (-not (Test-W4Text $Copy 'first_mode' @('Active')) -or -not (Test-W4Count $Copy 'first_tick')) { $f.Add('copyLedgerNotActive') }
    if (-not (Test-W4Equal $Copy 'first_bindings' 2)) { $f.Add('copyBindingsNot2') }
    foreach ($station in @('quarry', 'foundry')) {
        if (-not (Test-W4Bool $Copy ('first_' + $station + 'KeyMatchesPort') $true)) { $f.Add($station + 'KeyNotThePort') }
        if (-not (Test-W4Bool $Copy ('copyPorts_' + $station + 'Resolved') $true)) { $f.Add($station + 'NotResolvedInCopy') }
        if (-not (Test-W4Text $Copy ('copyPorts_' + $station + 'Writers') @('Isolated'))) { $f.Add($station + 'NotIsolatedInCopy') }
    }
    if (-not (Test-W4Applied $Copy 'copySell' (-1))) { $f.Add('copySellNotApplied') }
    Add-W4Case 'CopiedSave' $f $n $(if ($null -eq $Survey) { 'survey gave no summary' } elseif ($null -eq $Copy) { 'copy gave no summary' } else { $null })

    # Fixture lookups stop at 512 grids or 40,000 blocks: a truncated lookup may miss a fixture, so every case is void.
    foreach ($pair in @(@('survey', $Survey), @('copy', $Copy))) {
        if ($null -ne $pair[1] -and -not (Test-W4Bool $pair[1] 'fixtureScanTruncated' $false)) {
            foreach ($name in @($results.Keys)) {
                if ($results[$name].status -ne 'not-run') {
                    $results[$name].status = 'failed'
                    $results[$name].failures = @($results[$name].failures) + @($pair[0] + 'FixtureScanTruncatedOrUnknown')
                }
            }
        }
    }
    return $results
}
