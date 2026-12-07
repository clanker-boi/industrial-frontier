# R00.5 phase 1: the Player/Dev build split. Hosted-safe: no game DLL, SE2 installation or device needed.
# PowerShell 5.1 and 7 compatible; needs the .NET 10 SDK.
#   1. Evaluates the REAL plugin project for Player and Dev (no build, so no game assemblies): explicit source
#      lists only, *.Dev.cs and the fixture write path only in Dev, IF_DEV_HOOKS only in Dev, InternalsVisibleTo
#      only in Dev, the same assembly name in both. The driver and playtest projects are pinned to Dev.
#   2. Compiles the same lists against the original doubles (tests/IndustrialFrontier.SE2.PluginDoubles) for
#      Player and Dev, and reads both DLLs' metadata without loading them.
#   3. The saved object-builder type identity is identical in both. The Player DLL has no dev-only type, member,
#      user string, assembly reference or friend assembly; the Dev DLL does (so the scan is not vacuous); the
#      Player DLL keeps the player-safety gates.
#   4. R00.5 phase 6: both DLLs carry the version metadata (AssemblyInformationalVersion, IF.BuiltAgainstGame,
#      IF.TestedOnGame, IF.SteamBuild, IF.LedgerSchema). IF.LedgerSchema equals WorldLedgerCodec.Version. The Player
#      doubles build passes explicit game properties (the override path); Dev records "unknown" (no game).
# The doubles DLLs are throwaway test outputs in a temp folder: never staged, packaged or uploaded.
param([string]$DotNet = 'dotnet')
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.PlayerPackage.ps1')
function AssertTrue([bool]$ok, [string]$why) { if (-not $ok) { throw "FAIL: $why" } }
function Full([string]$relative) { [IO.Path]::GetFullPath((Join-Path $repo $relative)) }
function Invoke-DotNetText([string[]]$Arguments) {
    # stdout only: in Windows PowerShell 5.1, redirecting a native command's stderr under Stop throws.
    $output = @(& $DotNet @Arguments | ForEach-Object { "$_" })
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) failed (exit $LASTEXITCODE): $($output -join [Environment]::NewLine)" }
    return ($output -join "`n")
}
function ConvertFrom-JsonText([string]$text) {
    $start = $text.IndexOf('{')
    AssertTrue ($start -ge 0) "No JSON in tool output: $text"
    return ($text.Substring($start) | ConvertFrom-Json)
}
function Get-Evaluation([string]$project, [string]$configuration) {
    $text = Invoke-DotNetText @('msbuild', $project, '-nologo', "-p:Configuration=$configuration",
        '-getProperty:AssemblyName', '-getProperty:RootNamespace', '-getProperty:DefineConstants', '-getProperty:Optimize',
        '-getProperty:DebugType', '-getProperty:EnableDefaultCompileItems',
        '-getItem:Compile', '-getItem:InternalsVisibleTo', '-getItem:AssemblyMetadata')
    return ConvertFrom-JsonText $text
}
function Items($evaluation, [string]$name) {
    $property = $evaluation.Items.PSObject.Properties[$name]
    if ($null -eq $property) { return @() }
    return @($property.Value)
}
function CompilePaths($evaluation) { @(Items $evaluation 'Compile' | ForEach-Object { [IO.Path]::GetFullPath($_.FullPath) } | Sort-Object -Unique) }
function Flavor($evaluation) { @(Items $evaluation 'AssemblyMetadata' | Where-Object { $_.Identity -ceq 'IF.Flavor' } | ForEach-Object { $_.Value }) }
function Same([object[]]$a, [object[]]$b) {
    $x = @($a | Sort-Object); $y = @($b | Sort-Object)
    if ($x.Count -ne $y.Count) { return $false }
    for ($i = 0; $i -lt $x.Count; $i++) { if ([string]$x[$i] -cne [string]$y[$i]) { return $false } }
    return $true
}

$pluginDir = Full 'src/IndustrialFrontier.SE2.Plugin'
$pluginProject = Join-Path $pluginDir 'IndustrialFrontier.SE2.Plugin.csproj'
$sourcesProps = Join-Path $pluginDir 'PluginSources.props'
$doublesProject = Full 'tests/IndustrialFrontier.SE2.PluginDoubles/IndustrialFrontier.SE2.PluginDoubles.csproj'
$writePathRelative = @('src/IndustrialFrontier.SE2/LedgerSessionState.Fixture.Dev.cs', 'src/IndustrialFrontier.SE2/FixtureInventoryCommand.Dev.cs')
$writePath = @($writePathRelative | ForEach-Object { Full $_ })

# ---- 1. Static project rules ------------------------------------------------------------------------------
$projectText = Get-Content -LiteralPath $pluginProject -Raw
$propsText = Get-Content -LiteralPath $sourcesProps -Raw
AssertTrue ($projectText -match '<Configurations>Player;Dev</Configurations>') 'The plugin declares exactly the Player and Dev configurations.'
AssertTrue ($projectText -match "Configuration\)' != 'Player' And '\`$\(Configuration\)' != 'Dev'") 'The plugin refuses any configuration other than Player or Dev.'
AssertTrue ($projectText -match '<Import Project="PluginSources.props" />') 'The plugin imports its explicit source list.'
AssertTrue ($projectText -cnotmatch '<Compile |<InternalsVisibleTo|<AssemblyName|<RootNamespace|<DefineConstants') 'Sources, friends, the name and the symbol come only from the shared lists and Directory.Build.props.'
foreach ($text in @($projectText, $propsText)) {
    AssertTrue ($text -notmatch '<Compile\s+Include="[^"]*[*?]') 'Plugin source lists are explicit: no glob may pull a dev file into Player.'
}
$props = [xml]$propsText
$devGroups = @($props.Project.ItemGroup | Where-Object { $_.GetAttribute('Condition') -ceq "'`$(Configuration)' == 'Dev'" })
$otherGroups = @($props.Project.ItemGroup | Where-Object { $_.GetAttribute('Condition') -cne "'`$(Configuration)' == 'Dev'" })
AssertTrue ($devGroups.Count -eq 1) 'Exactly one Dev-only item group.'
foreach ($group in $otherGroups) {
    foreach ($node in @($group.ChildNodes | Where-Object { $_.NodeType -eq 'Element' })) {
        AssertTrue ($node.LocalName -cne 'InternalsVisibleTo') 'InternalsVisibleTo is Dev only.'
        if ($node.LocalName -ceq 'Compile') { AssertTrue ($node.Include -notmatch '\.Dev\.cs$') "A Dev file is listed for Player: $($node.Include)" }
    }
}
foreach ($node in @($devGroups[0].ChildNodes | Where-Object { $_.NodeType -eq 'Element' -and $_.LocalName -ceq 'Compile' })) {
    AssertTrue ($node.Include -match '\.Dev\.cs$') "Every Dev-only source is named *.Dev.cs: $($node.Include)"
}
$buildProps = Get-Content -LiteralPath (Full 'Directory.Build.props') -Raw
AssertTrue ($buildProps -match "(?s)<PropertyGroup Condition=""'\`$\(Configuration\)' == 'Dev'"">\s*<DefineConstants>\`$\(DefineConstants\);IF_DEV_HOOKS</DefineConstants>\s*</PropertyGroup>") 'IF_DEV_HOOKS is defined for Dev only.'
foreach ($pinned in @('src/IndustrialFrontier.SE2.LedgerDriver/IndustrialFrontier.SE2.LedgerDriver.csproj', 'src/IndustrialFrontier.SE2.Playtest/IndustrialFrontier.SE2.Playtest.csproj')) {
    $text = Get-Content -LiteralPath (Full $pinned) -Raw
    AssertTrue ($text -match '<Configurations>Dev</Configurations>' -and
        $text -match '<ProjectReference Include="\.\./IndustrialFrontier\.SE2\.Plugin/IndustrialFrontier\.SE2\.Plugin\.csproj" SetConfiguration="Configuration=Dev" />' -and
        $text -match "<Error Condition=""'\`$\(Configuration\)' != 'Dev'""") "$pinned is pinned to Dev and fails outside it."
}
# The PlayerLateDeclare save probe is test-only too: Dev only, failing outside it, and referencing no project or package.
$saveProbe = Get-Content -LiteralPath (Full 'src/IndustrialFrontier.SE2.SaveProbe/IndustrialFrontier.SE2.SaveProbe.csproj') -Raw
AssertTrue ($saveProbe -match '<Configurations>Dev</Configurations>' -and $saveProbe -match "<Error Condition=""'\`$\(Configuration\)' != 'Dev'""" -and
    $saveProbe -notmatch '<ProjectReference|<PackageReference') 'The save probe is pinned to Dev, fails outside it and references no project or package.'

$playerBuild = Get-Content -LiteralPath (Full 'scripts/Build-SE2.ps1') -Raw
$ledgerBuild = Get-Content -LiteralPath (Full 'scripts/Build-SE2Ledger.ps1') -Raw
$lifecycle = Get-Content -LiteralPath (Full 'scripts/Test-SE2Lifecycle.ps1') -Raw
AssertTrue ($playerBuild -match '& \$DotNet build \$project -c Player ' -and $playerBuild -notmatch ' -c (Dev|Release|Debug)\b') 'Build-SE2.ps1 builds the Player plugin only.'
AssertTrue ($ledgerBuild -match '& \$DotNet build \$project -c Dev ' -and $ledgerBuild -notmatch ' -c (Player|Release|Debug)\b') 'Build-SE2Ledger.ps1 builds the driver and plugin as Dev.'
AssertTrue ($lifecycle -match '& \$DotNet build \$project -c Dev ' -and $lifecycle -notmatch ' -c (Player|Release|Debug)\b') 'Test-SE2Lifecycle.ps1 builds the playtest and plugin as Dev.'
foreach ($path in $writePathRelative) {
    AssertTrue ($ledgerBuild.Contains("'$path'")) "Build-SE2Ledger.ps1 must scan the Dev write-path source: $path"
}

# ---- 1b. Evaluate the real plugin project for both configurations --------------------------------------------
$player = Get-Evaluation $pluginProject 'Player'
$dev = Get-Evaluation $pluginProject 'Dev'
foreach ($pair in @(@('Player', $player), @('Dev', $dev))) {
    $p = $pair[1].Properties
    AssertTrue ($p.AssemblyName -ceq 'IndustrialFrontier.SE2.Plugin' -and $p.RootNamespace -ceq 'IndustrialFrontier.SE2.Plugin') "$($pair[0]) keeps the frozen assembly name and namespace."
    AssertTrue ($p.Optimize -ceq 'true' -and $p.DebugType -eq 'none' -and $p.EnableDefaultCompileItems -ceq 'false') "$($pair[0]) is an optimized, PDB-free build with explicit sources only."
}
AssertTrue (@($player.Properties.DefineConstants -split ';') -notcontains 'IF_DEV_HOOKS') 'Player must not define IF_DEV_HOOKS.'
AssertTrue (@($dev.Properties.DefineConstants -split ';') -contains 'IF_DEV_HOOKS') 'Dev defines IF_DEV_HOOKS.'
AssertTrue (@(Items $player 'InternalsVisibleTo').Count -eq 0) 'Player has no InternalsVisibleTo.'
AssertTrue (Same @(Items $dev 'InternalsVisibleTo' | ForEach-Object { $_.Identity }) @('IndustrialFrontier.SE2.LedgerDriver')) 'Dev opens internals to the LedgerDriver only.'
AssertTrue (Same (Flavor $player) @('player')) 'Player carries IF.Flavor=player.'
AssertTrue (Same (Flavor $dev) @('dev')) 'Dev carries IF.Flavor=dev.'
$playerSources = CompilePaths $player
$devSources = CompilePaths $dev
AssertTrue ($playerSources.Count -ge 10) 'Player source list evaluated.'
AssertTrue (@($playerSources | Where-Object { $_ -match '\.Dev\.cs$' }).Count -eq 0) 'No *.Dev.cs file is compiled into Player.'
foreach ($path in $writePath) { AssertTrue ($playerSources -notcontains $path -and $devSources -contains $path) "The fixture write path is Dev only: $path" }
$devOnly = @($devSources | Where-Object { $playerSources -notcontains $_ })
AssertTrue (@($playerSources | Where-Object { $devSources -notcontains $_ }).Count -eq 0) 'Dev is Player plus the seams.'
AssertTrue (@($devOnly | Where-Object { $_ -notmatch '\.Dev\.cs$' }).Count -eq 0) 'Every Dev-only source is a *.Dev.cs file.'
$onDisk = @(Get-ChildItem -LiteralPath $pluginDir -Filter '*.cs' -File -Recurse |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } | ForEach-Object { [IO.Path]::GetFullPath($_.FullName) })
foreach ($file in $onDisk) { AssertTrue ($devSources -contains $file) "Unlisted plugin source (add it to PluginSources.props): $file" }
foreach ($file in @(Get-ChildItem -LiteralPath (Full 'src/IndustrialFrontier.SE2') -Filter '*.Dev.cs' -File)) {
    AssertTrue ($playerSources -notcontains [IO.Path]::GetFullPath($file.FullName)) "Shared Dev source compiled into Player: $($file.Name)"
}

# ---- 1c. The doubles compile the same lists, minus the documented UI exceptions ----------------------------
$uiOnly = @('LedgerPanel.cs', 'LedgerPanelScreen.cs', 'LifecyclePlugin.LedgerPanel.cs') | ForEach-Object { Join-Path $pluginDir $_ }
# R01 N1c (v0.2.0): the retail port reader is in both configurations; the doubles do not model its engine APIs.
$nativeReader = Join-Path $pluginDir 'ExchangePortNative.cs'
AssertTrue ($playerSources -contains $nativeReader -and $devSources -contains $nativeReader) 'The retail port reader is compiled into Player and Dev.'
$doubles = @('FakeGame.cs', 'FakeLedgerDebugApi.cs', 'FakeMarkerNative.cs', 'FakePlaytestApi.cs', 'FakeSaveApi.cs', 'FakeSessionMarkerNative.cs') |
    ForEach-Object { Full "tests/IndustrialFrontier.SE2.ContractTests/$_" }
$doublesPlayer = Get-Evaluation $doublesProject 'Player'
$doublesDev = Get-Evaluation $doublesProject 'Dev'
$expectedPlayer = @($playerSources | Where-Object { $uiOnly -notcontains $_ -and $_ -ne $nativeReader }) + $doubles
$expectedDev = @($devSources | Where-Object { $uiOnly -notcontains $_ -and $_ -ne (Join-Path $pluginDir 'LifecyclePlugin.LedgerPanel.Dev.cs') -and $_ -ne $nativeReader }) + $doubles
AssertTrue (Same (CompilePaths $doublesPlayer) @($expectedPlayer | Sort-Object -Unique)) 'The Player doubles compile is the real Player list minus only the panel UI files and the port reader.'
AssertTrue (Same (CompilePaths $doublesDev) @($expectedDev | Sort-Object -Unique)) 'The Dev doubles compile is the real Dev list minus only the panel UI files and the port reader.'
AssertTrue (@(Items $doublesPlayer 'InternalsVisibleTo').Count -eq 0 -and (Same (Flavor $doublesPlayer) @('player'))) 'The doubles inherit the Player friend and flavor rules.'
AssertTrue ($doublesPlayer.Properties.AssemblyName -ceq $player.Properties.AssemblyName -and
    $doublesDev.Properties.AssemblyName -ceq $dev.Properties.AssemblyName) 'The doubles carry the plugin assembly name for the identity check.'

# ---- 2. Compile against the doubles and read metadata -------------------------------------------------------
$work = Join-Path ([IO.Path]::GetTempPath()) ('if-player-build-' + [Guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Path $work | Out-Null
    $toolOut = Join-Path $work 'tool'
    $tool = Build-IFAssemblyPolicyTool $DotNet $repo $toolOut
    $scan = @{}
    foreach ($configuration in @('Player', 'Dev')) {
        $out = Join-Path $work $configuration
        # Player exercises the explicit -p: path the build scripts use; Dev exercises the no-game default.
        $versionArgs = $(if ($configuration -eq 'Player') { @('-p:IFBuiltAgainstGame=4.0.0.3169', '-p:IFSteamBuild=26536832') } else { @() })
        Invoke-DotNetText (@('build', $doublesProject, '-c', $configuration, '-nologo', '-v', 'q', '-o', $out) + $versionArgs) | Out-Null
        $dll = Join-Path $out 'IndustrialFrontier.SE2.Plugin.dll'
        AssertTrue (Test-Path -LiteralPath $dll -PathType Leaf) "$configuration doubles DLL missing."
        AssertTrue (-not (Test-Path -LiteralPath (Join-Path $out 'IndustrialFrontier.SE2.Plugin.pdb'))) "$configuration emits no PDB."
        $scan[$configuration] = ConvertFrom-JsonText (Invoke-DotNetText @($tool, $dll))
    }

    # Save compatibility: the persisted object builder (and its serializer, cloner and component) keep the
    # same assembly name, namespace and type name in both configurations.
    foreach ($name in @('IndustrialFrontierLedgerObjectBuilder', 'IndustrialFrontierLedgerObjectBuilderSerializer',
            'IndustrialFrontierLedgerObjectBuilderCloner', 'LedgerSessionComponent', 'LedgerSessionIndexer')) {
        $ids = foreach ($configuration in @('Player', 'Dev')) {
            $types = @($scan[$configuration].types | Where-Object { $_.name -ceq $name })
            AssertTrue ($types.Count -eq 1) "$configuration defines exactly one $name."
            '{0}|{1}|{2}' -f $scan[$configuration].assembly.name, $types[0].namespace, $types[0].name
        }
        AssertTrue ($ids[0] -ceq $ids[1]) "Type identity differs between Player and Dev: $($ids -join ' vs ')"
        AssertTrue ($ids[0] -ceq "IndustrialFrontier.SE2.Plugin|IndustrialFrontier.SE2.Plugin|$name") "Frozen identity changed: $($ids[0])"
    }

    # The dev-only type, member, string, reference, friend and Debug-build rules are shared with the package
    # check (scripts/SE2.PlayerPackage.ps1, used by Test-PlayerPackage.ps1); the Player flavor is added here.
    function Violations($dump) {
        $found = @(Get-IFDevContentViolations $dump)
        $flavor = @(Get-IFAssemblyFlavor $dump)
        if (-not (Same $flavor @('player'))) { $found += "flavor $($flavor -join ',')" }
        return $found
    }

    $playerViolations = @(Violations $scan['Player'])
    AssertTrue ($playerViolations.Count -eq 0) "Player output contains dev-only content: $($playerViolations -join '; ')"
    # Negative control: the same scan must catch every planted category in the Dev build.
    $devViolations = @(Violations $scan['Dev'])
    foreach ($expected in @('member IndustrialFrontier.SE2.Plugin.LedgerRuntime::TryGrantFixtureWrites', 'type IndustrialFrontier.SE2.FixtureWriteGrant',
            'member IndustrialFrontier.SE2.LedgerSessionState::ApplyFixture', 'type IndustrialFrontier.SE2.Plugin.ILedgerFixturePlanter',
            'string IF_R00_STORAGE_BLOCK', 'InternalsVisibleTo IndustrialFrontier.SE2.LedgerDriver', 'flavor dev',
            'type IndustrialFrontier.SE2.Plugin.ILedgerLateDeclareObserver', 'member IndustrialFrontier.SE2.Plugin.LedgerRuntime::TryWithholdDeclareOnSavedEntry')) {
        AssertTrue ($devViolations -contains $expected) "The scan failed to detect '$expected' in the Dev build."
    }

    # Player safety stays in the player plugin: authority, generation and revision gates, passthrough modes,
    # the 4 MiB cap (Core) and server-scene commands.
    function Has($dump, [string]$type, [string]$member) {
        $t = @($dump.types | Where-Object { $_.fullName -ceq $type })
        return $t.Count -eq 1 -and ((@($t[0].methods) + @($t[0].fields) + @($t[0].properties)) -ccontains $member)
    }
    $p = $scan['Player']
    foreach ($required in @(
            @('IndustrialFrontier.SE2.LedgerCommandAuthority', 'Check'),
            @('IndustrialFrontier.SE2.LedgerCommandRefusal', 'MultiplayerUnsupported'),
            @('IndustrialFrontier.SE2.LedgerCommandRefusal', 'DedicatedServerUnsupported'),
            @('IndustrialFrontier.SE2.LedgerCommandRefusal', 'StaleSessionGeneration'),
            @('IndustrialFrontier.SE2.LedgerCommandRefusal', 'StaleRevision'),
            @('IndustrialFrontier.SE2.LedgerCommandRefusal', 'PayloadTooLarge'),
            @('IndustrialFrontier.SE2.LedgerSessionMode', 'Rejected'),
            @('IndustrialFrontier.SE2.LedgerSessionMode', 'Quarantined'),
            @('IndustrialFrontier.SE2.LedgerSessionState', 'Capture'),
            @('IndustrialFrontier.SE2.Plugin.LedgerSessionComponent', 'ClassifyAuthority'),
            @('IndustrialFrontier.SE2.Plugin.LedgerHostCommands', 'FindHost'),
            @('IndustrialFrontier.SE2.Plugin.LedgerHostCommands', 'Queue'),
            @('IndustrialFrontier.SE2.Plugin.LedgerHostCommands', 'ResolveCaller'),
            # R00.5 phase 5: read-only player diagnostics ship in Player.
            @('IndustrialFrontier.SE2.DiagnosticsSanitizer', 'Sanitize'),
            @('IndustrialFrontier.SE2.BugReportComposer', 'Compose'),
            @('IndustrialFrontier.SE2.DiagnosticsLog', 'StartSession'),
            @('IndustrialFrontier.SE2.DiagnosticsSettings', 'LoadForLaunch'),
            @('IndustrialFrontier.SE2.LedgerDiagnosticsView', 'Format'),
            @('IndustrialFrontier.SE2.Plugin.PlayerDiagnostics', 'SaveBugReportAsync'),
            # R00.5 phase 4: per-world opt-in, the Enable flow, settings.json and the panel hotkey ship in Player.
            @('IndustrialFrontier.SE2.Plugin.LedgerRuntime', 'DeclareOnSavedEntry'),
            @('IndustrialFrontier.SE2.Plugin.LedgerRuntime', 'ArmEnable'),
            @('IndustrialFrontier.SE2.Plugin.LedgerEnable', 'TryStart'),
            @('IndustrialFrontier.SE2.LedgerEnableFlow', 'WorldAttached'),
            @('IndustrialFrontier.SE2.PlayerSettings', 'LoadForLaunch'),
            @('IndustrialFrontier.SE2.SettingsFile', 'WriteAtomic'),
            @('IndustrialFrontier.SE2.PanelHotkey', 'TryParse'),
            @('IndustrialFrontier.SE2.PanelHotkey', 'Choose'),
            # R01 E3 (ADR-010 decision 4): the station-trade write path ships in Player, behind the port seam, with its
            # exact preflight, verification and refusals. The Dev fixture path stays out (checked above).
            @('IndustrialFrontier.SE2.LedgerSessionState', 'ApplyStationTrade'),
            @('IndustrialFrontier.SE2.PortPreflight', 'Check'),
            @('IndustrialFrontier.SE2.PortVerification', 'Check'),
            @('IndustrialFrontier.SE2.PortVerification', 'NothingMoved'),
            @('IndustrialFrontier.SE2.LedgerCommandAuthority', 'CheckCaller'),
            @('IndustrialFrontier.SE2.LedgerCommandRefusal', 'ExchangePaused'),
            @('IndustrialFrontier.SE2.LedgerCommandRefusal', 'StationUncertain'),
            # R01 N1a: Exchange setup, port binding and pause ship in Player, engine-free, with the bind refusals.
            @('IndustrialFrontier.SE2.LedgerSessionState', 'SetUpExchange'),
            @('IndustrialFrontier.SE2.LedgerSessionState', 'BindPort'),
            @('IndustrialFrontier.SE2.LedgerSessionState', 'SetExchangePaused'),
            @('IndustrialFrontier.SE2.LedgerCommandRefusal', 'PortNotIsolated'),
            @('IndustrialFrontier.SE2.LedgerCommandRefusal', 'PortTooClose'),
            @('IndustrialFrontier.SE2.LedgerCommandRefusal', 'PortNotEmpty'),
            # R01 N1e: "Acknowledge and resume" ships in Player, engine-free, with its distinct refusal.
            @('IndustrialFrontier.SE2.LedgerSessionState', 'AcknowledgeUncertain'),
            @('IndustrialFrontier.SE2.LedgerCommandRefusal', 'StationNotQuarantined'),
            # R01 N1b: the port key codec ships in Player.
            @('IndustrialFrontier.SE2.PortKey', 'TryFormat'),
            @('IndustrialFrontier.SE2.PortKey', 'TryParse'),
            # R01 N1d: the Exchange host ships in Player, built only for an available port provider.
            @('IndustrialFrontier.SE2.Plugin.ExchangeHost', 'ForProvider'),
            @('IndustrialFrontier.SE2.Plugin.ExchangeHost', 'Submit'),
            @('IndustrialFrontier.SE2.Plugin.UnavailableExchangePortProvider', 'get_IsAvailable'))) {
        AssertTrue (Has $p $required[0] $required[1]) "Player lost a required player member: $($required -join '::')"
    }
    AssertTrue (@($p.assemblyReferences) -contains 'IndustrialFrontier.Core') 'Player references Core (the 4 MiB codec cap lives there).'

    # ---- 4. Version and compatibility metadata (phase 6) ---------------------------------------------------
    $codec = Get-Content -LiteralPath (Full 'src/IndustrialFrontier.Core/WorldLedgerCodec.cs') -Raw
    AssertTrue ($codec -match 'public const int Version = (\d+);') 'WorldLedgerCodec.Version not found.'
    $schema = $Matches[1]
    $modVersion = ([xml](Get-Content -LiteralPath (Join-Path $pluginDir 'PluginVersion.props') -Raw)).Project.PropertyGroup.IFModVersion
    AssertTrue ($modVersion -match '^0\.\d+\.\d+$') "IFModVersion must be SemVer v0.<minor>.<patch>: $modVersion"
    function MetadataValue($dump, [string]$key) {
        @($dump.assemblyAttributes | Where-Object { $_.type -ceq 'System.Reflection.AssemblyMetadataAttribute' -and $_.arguments[0] -ceq $key } |
            ForEach-Object { $_.arguments[1] })
    }
    $expectedMetadata = @{
        Player = @{ 'IF.BuiltAgainstGame' = '4.0.0.3169'; 'IF.TestedOnGame' = '4.0.0.3169'; 'IF.SteamBuild' = '26536832'; 'IF.LedgerSchema' = $schema; 'IF.PlayerLedgerDeclare' = 'on-saved-entry' }
        Dev = @{ 'IF.BuiltAgainstGame' = 'unknown'; 'IF.TestedOnGame' = 'unknown'; 'IF.SteamBuild' = 'unknown'; 'IF.LedgerSchema' = $schema; 'IF.PlayerLedgerDeclare' = 'on-saved-entry' }
    }
    foreach ($configuration in @('Player', 'Dev')) {
        foreach ($entry in $expectedMetadata[$configuration].GetEnumerator()) {
            AssertTrue (Same (MetadataValue $scan[$configuration] $entry.Key) @($entry.Value)) "$configuration $($entry.Key) must be exactly '$($entry.Value)'; got '$(@(MetadataValue $scan[$configuration] $entry.Key) -join ',')'."
        }
        $informational = @($scan[$configuration].assemblyAttributes | Where-Object { $_.type -ceq 'System.Reflection.AssemblyInformationalVersionAttribute' } |
            ForEach-Object { $_.arguments[0] })
        AssertTrue ($informational.Count -eq 1 -and ($informational[0] -ceq $modVersion -or $informational[0] -cmatch ('^' + [regex]::Escape($modVersion) + '\+[0-9a-f]{7,40}$'))) "$configuration informational version must be $modVersion or $modVersion+<commit>; got '$($informational -join ',')'."
        AssertTrue ($scan[$configuration].assembly.version -ceq "$modVersion.0") "$configuration assembly version must be $modVersion.0."
        $allMetadata = @($scan[$configuration].assemblyAttributes | Where-Object { $_.type -ceq 'System.Reflection.AssemblyMetadataAttribute' } | ForEach-Object { [string]$_.arguments[1] })
        AssertTrue (@($allMetadata | Where-Object { $_ -match '[A-Za-z]:[\\/]|[\\/]Users[\\/]|steamapps' }).Count -eq 0) "$configuration metadata must not embed a local path."
    }
} finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
Write-Host 'PASS: Player/Dev build split (explicit lists, Dev-only seams and friends, identical saved type identity, no dev content in Player).'
