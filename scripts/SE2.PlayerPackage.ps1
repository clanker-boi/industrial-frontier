# R00.5 player-package policy, shared by tests/scripts/Test-PlayerBuild.ps1 (phase 1, the doubles-compiled
# Player DLL) and tests/scripts/Test-PlayerPackage.ps1 (phase 2, a whole package: a release zip or a folder).
# Dot-source it. PowerShell 5.1 and 7. Needs the .NET SDK only to build and run the test-only metadata reader
# tests/IndustrialFrontier.AssemblyPolicy, which reads assembly tables without loading them or resolving any
# reference, so no game DLL is ever needed. See docs/releases/R00.5-INSTALLABLE.md ("CI check that test hooks
# never reach the player package").

# ---- Dev-only metadata: exact names, so the domain "Fixture*" types in Core are not false positives ----------
$script:IFHarmonyName = 'Har' + 'mony'
$script:IFForbiddenTypes = '^(ILedgerSessionObserver|ILedgerLateDeclareObserver|ILedgerFixturePlanter|LedgerCaptureThread|IFixtureInventory|Fixture(WriteGrant|Observation|Read|Stack|ItemTraits|Preflight|Verification|CommandResult|Refusal)|LedgerDebug(Menu|Entry)|DevCharacterPlacement|LedgerW2Probes?|LedgerW3Probes?|LedgerW4Probes?|LedgerVisible(Probes?|Ui)|LedgerScenario(Probes?|Plan)|LedgerPortFacts|LedgerIsolation(Watch|Sampler)|IsolationSample|Scenario(Plan|Entity|Block|Character|Binding|Deposit)|DevShipLayout|Storage\w+)$'
$script:IFForbiddenMembers = '^(TryGrantFixtureWrites|FixtureGrantFor|ApplyFixture|PlantForMissingLedger|TryToggleLedgerPanel|DevExchangeProvider|GetCompletedStorageInspection|Notify|NotifyConfigureFailed|get_Observer|Observer|observer|fixtureKey|fixtureGrant|activePanel|Completions|CompletionGate|storageFilter|storageCompletion|ledgerDebug|DevStorageFilterFromEnvironment|DevLedgerDebugFromEnvironment|OverrideLogFolder|ProbeStorage|ProbeLedgerDebug|ServerChanged|InspectionSettleProbes|TryArmDeclareOnSavedEntry|TryWithholdDeclareOnSavedEntry|TryObserve|observeSavedEntry|withholdSavedEntry|LedgerSavedEntryRead)$'
$script:IFForbiddenStrings = 'IF_R00_STORAGE_BLOCK|IF_R00_LEDGER_DEBUG|IF_R00_LEDGER_PANEL|IF_R00_LOG_DIR|IF_R00_LEDGER_CONFIG|IF_R00_LEDGER_VISIBLE|visible-state\.json|if-port-facts|dump-port-facts|connect-ship|isolationWatch|visible-request\.json|if-visible-state|scenario-plan\.json|scenario-report\.json|if-scenario-plan|if-scenario/|IF-SC-|IF_VCHECK_DIR|IF_R00_PLAYTEST_CONFIG|IF_R00_MARKER_CONFIG|IF_R00_SAVE_PROBE_CONFIG|IF_DEV|-hiddenWindow|disposable\.marker'
$script:IFForbiddenRefs = "^(IndustrialFrontier\.SE2|IndustrialFrontier\.SE2\.(LedgerDriver|Playtest|SessionMarker|SaveProbe)|0$($script:IFHarmonyName)|$($script:IFHarmonyName)|MonoMod.*|xunit.*)$"

# ---- Package layout ------------------------------------------------------------------------------------------
$script:IFPackageRequired = @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll', 'launch.cmd',
    'build-info.json', 'SHA256SUMS.txt', 'README.txt', 'LICENSE.txt')
# The owner chose MIT (Q1): the repo-root LICENSE ships as LICENSE.txt and is required. The launcher script
# arrives with phase 7; NOTICE is allowed but never required.
$script:IFPackageOptional = @('Launch-IndustrialFrontier.ps1', 'NOTICE.txt')
# Our assemblies: file name -> assembly simple name. Allowed public key tokens: none (ours are not strong-named).
$script:IFPackageAssemblies = @{ 'IndustrialFrontier.SE2.Plugin.dll' = 'IndustrialFrontier.SE2.Plugin'; 'IndustrialFrontier.Core.dll' = 'IndustrialFrontier.Core' }
$script:IFAllowedPublicKeyTokens = @('')
$script:IFGameNames = "^(VRage|Game2|SpaceEngineers2|Avalonia|Keen|Havok|Steamworks|steam_api|0?$($script:IFHarmonyName)|MonoMod)([.\-_]|$)"
$script:IFDevNames = '^IndustrialFrontier\.(SE2|SE2\.(LedgerDriver|Playtest|SessionMarker|SaveProbe|ContractTests|PluginDoubles)|Workbench|AssemblyPolicy|.*Tests?)$'
$script:IFTextExtensions = @('.txt', '.cmd', '.ps1', '.json')
$script:IFBuildInfoKeys = @('schemaVersion', 'kind', 'flavor', 'modVersion', 'sourceCommit', 'sourceTag', 'game', 'runtime', 'ledgerSchema', 'files', 'checks')
# Optional: a Publish-IFRelease.ps1 -WhatIf package records "dryRun": true. Test-PlayerPackage.ps1 -Release (and so
# release-verify.yml) refuses it, so a dry-run zip can never pass as a release.
$script:IFBuildInfoOptionalKeys = @('dryRun')
$script:IFBuildInfoGameKeys = @('appId', 'steamBuildId', 'builtAgainst', 'minimum', 'testedOn')
$script:IFBuildInfoCheckKeys = @('packagePolicy', 'retailCompile', 'playerSmoke')
# Optional: a release built against the private reference stubs records stubCompile, not retailCompile.
$script:IFBuildInfoOptionalCheckKeys = @('stubCompile')
# Release guard (set since R00.5 phase 4): a Player build without declare-on-saved-entry would silently drop an
# existing world's ledger on its next save (docs/integration/OPTIN-SPIKE-RESULT.md, case b). PluginSources.props sets
# this assembly metadata for the build that has the path; a release package must carry exactly this value.
$script:IFReleaseLedgerDeclareKey = 'IF.PlayerLedgerDeclare'
$script:IFReleaseLedgerDeclareValue = 'on-saved-entry'
$script:IFZipName = '^IndustrialFrontier-(?<mod>\d+\.\d+\.\d+)-se2-(?<game>\d+\.\d+\.\d+\.\d+)\.zip$'

function Build-IFAssemblyPolicyTool([string]$DotNet, [string]$RepositoryRoot, [string]$OutputDir) {
    $project = Join-Path $RepositoryRoot 'tests/IndustrialFrontier.AssemblyPolicy/IndustrialFrontier.AssemblyPolicy.csproj'
    $output = @(& $DotNet build $project -c Release -nologo -v q -o $OutputDir | ForEach-Object { "$_" })
    if ($LASTEXITCODE -ne 0) { throw "Building the metadata reader failed (exit $LASTEXITCODE): $($output -join [Environment]::NewLine)" }
    return (Join-Path $OutputDir 'IndustrialFrontier.AssemblyPolicy.dll')
}

# Returns the metadata dump, or $null when the file is not a managed assembly.
function Get-IFAssemblyDump([string]$DotNet, [string]$Tool, [string]$Path) {
    # Windows PowerShell 5.1 turns redirected native stderr into errors; this call expects stderr on bad input.
    $ErrorActionPreference = 'Continue'
    $output = @(& $DotNet $Tool $Path 2>$null | ForEach-Object { "$_" })
    if ($LASTEXITCODE -eq 2) { return $null }
    if ($LASTEXITCODE -ne 0) { throw "Metadata reader failed on $([IO.Path]::GetFileName($Path)) (exit $LASTEXITCODE)." }
    $text = $output -join "`n"
    $start = $text.IndexOf('{')
    if ($start -lt 0) { throw "No JSON from the metadata reader: $text" }
    return ($text.Substring($start) | ConvertFrom-Json)
}

function Get-IFAssemblyMetadataValues($Dump, [string]$Key) {
    @($Dump.assemblyAttributes | Where-Object { $_.type -ceq 'System.Reflection.AssemblyMetadataAttribute' -and $null -ne $_.arguments -and $_.arguments[0] -ceq $Key } |
        ForEach-Object { [string]$_.arguments[1] })
}

function Get-IFAssemblyFlavor($Dump) {
    @($Dump.assemblyAttributes | Where-Object { $_.type -ceq 'System.Reflection.AssemblyMetadataAttribute' -and $null -ne $_.arguments -and $_.arguments[0] -ceq 'IF.Flavor' } |
        ForEach-Object { [string]$_.arguments[1] })
}

# Dev-only content in one assembly: types, members, user strings, references, friend assemblies and an
# unoptimized (Debug) build. The flavor marker is checked by the callers, because Core carries none.
function Get-IFDevContentViolations($Dump) {
    $found = @()
    $found += @($Dump.types | Where-Object { $_.name -cmatch $script:IFForbiddenTypes } | ForEach-Object { "type $($_.fullName)" })
    foreach ($type in @($Dump.types)) {
        $members = @($type.methods) + @($type.fields) + @($type.properties) + @($type.events)
        $found += @($members | Where-Object { $_ -cmatch $script:IFForbiddenMembers } | ForEach-Object { "member $($type.fullName)::$_" })
    }
    $found += @($Dump.userStrings | Where-Object { $_ -match $script:IFForbiddenStrings } | ForEach-Object { "string $_" })
    $found += @($Dump.assemblyReferences | Where-Object { $_ -match $script:IFForbiddenRefs } | ForEach-Object { "reference $_" })
    $found += @($Dump.assemblyAttributes | Where-Object { $_.type -ceq 'System.Runtime.CompilerServices.InternalsVisibleToAttribute' } |
        ForEach-Object { "InternalsVisibleTo $($_.arguments -join ',')" })
    $debuggable = @($Dump.assemblyAttributes | Where-Object { $_.type -ceq 'System.Diagnostics.DebuggableAttribute' })
    if (@($debuggable | Where-Object { $null -eq $_.arguments -or (([int]$_.arguments[0]) -band 256) -ne 0 }).Count -gt 0) { $found += 'unoptimized (JIT optimizer disabled)' }
    return $found
}

# ---- Text hygiene: absolute local paths, machine and user names, SteamIDs, obvious secrets ---------------------
function Get-IFMachineNames {
    # Generic words are not identifying. 'windows' is also a stock computer name, and player text names the OS.
    $generic = @('user', 'users', 'admin', 'administrator', 'runner', 'test', 'owner', 'player', 'guest', 'root', 'default', 'public', 'system', 'windows')
    @($env:USERNAME, $env:USER, $env:COMPUTERNAME, $env:HOSTNAME) |
        Where-Object { $_ -and $_.Length -ge 4 -and $generic -notcontains $_.ToLowerInvariant() } | Sort-Object -Unique
}

function Get-IFTextViolations([string]$Label, [string]$Text) {
    $found = @()
    $patterns = [ordered]@{
        # A user-profile path, unless the user segment is a placeholder such as <you> or %USERNAME%.
        'an absolute local path' = '(?i)(?<![A-Za-z0-9])[A-Za-z]:[\\/]+(Users|Documents and Settings|home)[\\/]+(?![<%$])[^\\/\s"''<>|]+|(?<![A-Za-z0-9.~])/(home|Users)/(?![<%$])[A-Za-z0-9._-]+|\\\\[A-Za-z0-9._-]+\\[A-Za-z0-9$._-]+'
        'a SteamID' = '(?<!\d)7656119\d{10}(?!\d)|STEAM_[0-5]:[01]:\d+|\[U:1:\d+\]'
        'a secret' = '(?i)gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{20,}|AKIA[0-9A-Z]{16}|xox[abprs]-[A-Za-z0-9-]{10,}|-----BEGIN [A-Z ]*PRIVATE KEY-----|\b(password|passwd|pwd|secret|api[_-]?key|access[_-]?token|auth[_-]?token)\b\s*[:=]\s*["'']?[^\s"''<>%$]{6,}'
    }
    foreach ($entry in $patterns.GetEnumerator()) {
        foreach ($match in [regex]::Matches($Text, $entry.Value)) { $found += "$Label contains $($entry.Key): '$($match.Value)'" }
    }
    foreach ($literal in @($env:USERPROFILE, $env:HOME) | Where-Object { $_ -and $_.Length -ge 4 }) {
        if ($Text.IndexOf($literal, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $found += "$Label contains this machine's profile path." }
    }
    foreach ($name in Get-IFMachineNames) {
        if ($Text -match ('(?i)(?<![A-Za-z0-9])' + [regex]::Escape($name) + '(?![A-Za-z0-9])')) { $found += "$Label contains this machine's user or computer name." }
    }
    return @($found | Select-Object -Unique)
}

function Get-IFSha256([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }

function Test-IFJsonInteger($Value) { $Value -is [int] -or $Value -is [long] }

function Get-IFBuildInfoViolations([string]$Path, [string[]]$PackageFiles, [string]$PackageDir) {
    $found = @()
    try { $info = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json } catch { return @("build-info.json is not valid JSON: $($_.Exception.Message)") }
    if ($null -eq $info -or $info -isnot [PSCustomObject]) { return @('build-info.json is not a JSON object.') }
    $keys = @($info.PSObject.Properties | ForEach-Object { $_.Name })
    foreach ($key in $script:IFBuildInfoKeys) { if ($keys -cnotcontains $key) { $found += "build-info.json is missing the field '$key'." } }
    foreach ($key in $keys) { if ($script:IFBuildInfoKeys -cnotcontains $key -and $script:IFBuildInfoOptionalKeys -cnotcontains $key) { $found += "build-info.json has an unexpected field '$key' (allowed: $(($script:IFBuildInfoKeys + $script:IFBuildInfoOptionalKeys) -join ', '))." } }
    function Field($object, [string]$name) { $p = $object.PSObject.Properties[$name]; if ($null -eq $p) { return $null }; return $p.Value }
    if ($keys -ccontains 'dryRun' -and (Field $info 'dryRun') -isnot [bool]) { $found += 'build-info.json dryRun must be true when present.' }
    elseif ($keys -ccontains 'dryRun' -and -not (Field $info 'dryRun')) { $found += 'build-info.json dryRun must be true when present.' }

    if ((Field $info 'schemaVersion') -ne 2 -or -not (Test-IFJsonInteger (Field $info 'schemaVersion'))) { $found += 'build-info.json schemaVersion must be 2.' }
    if ((Field $info 'kind') -cne 'se2-plugin') { $found += "build-info.json kind must be 'se2-plugin'." }
    $flavor = Field $info 'flavor'
    if ($flavor -cne 'player') { $found += "build-info.json flavor is '$flavor': a Dev-flavor or unknown build is never a player package." }
    $mod = Field $info 'modVersion'
    if ($mod -isnot [string] -or $mod -notmatch '^\d+\.\d+\.\d+$') { $found += "build-info.json modVersion '$mod' is not MAJOR.MINOR.PATCH." }
    $commit = Field $info 'sourceCommit'
    if ($commit -isnot [string] -or $commit -cnotmatch '^[0-9a-f]{40}$') { $found += 'build-info.json sourceCommit is not a 40-character lower-case commit SHA.' }
    $tag = Field $info 'sourceTag'
    if ($null -ne $tag -and $tag -cne "v$mod") { $found += "build-info.json sourceTag '$tag' must be null or 'v$mod'." }

    $game = Field $info 'game'
    if ($game -isnot [PSCustomObject]) { $found += 'build-info.json game must be an object.' } else {
        $gameKeys = @($game.PSObject.Properties | ForEach-Object { $_.Name })
        foreach ($key in $script:IFBuildInfoGameKeys) { if ($gameKeys -cnotcontains $key) { $found += "build-info.json is missing the field 'game.$key'." } }
        foreach ($key in $gameKeys) { if ($script:IFBuildInfoGameKeys -cnotcontains $key) { $found += "build-info.json has an unexpected field 'game.$key'." } }
        if ((Field $game 'appId') -ne 1133870 -or -not (Test-IFJsonInteger (Field $game 'appId'))) { $found += 'build-info.json game.appId must be 1133870.' }
        $buildId = Field $game 'steamBuildId'
        if ($buildId -isnot [string] -or $buildId -notmatch '^\d{1,12}$') { $found += 'build-info.json game.steamBuildId must be a string of digits.' }
        $versions = @{}
        foreach ($key in @('builtAgainst', 'minimum')) {
            $value = Field $game $key
            if ($value -is [string] -and $value -match '^\d+\.\d+\.\d+\.\d+$') { $versions[$key] = [version]$value } else { $found += "build-info.json game.$key '$value' is not a four-part game version." }
        }
        if ($versions.Count -eq 2 -and $versions['minimum'] -gt $versions['builtAgainst']) { $found += 'build-info.json game.minimum is newer than game.builtAgainst.' }
        $tested = @(Field $game 'testedOn')
        if ($tested.Count -eq 0 -or @($tested | Where-Object { $_ -isnot [string] -or $_ -notmatch '^\d+\.\d+\.\d+\.\d+$' }).Count -gt 0) { $found += 'build-info.json game.testedOn must list four-part game versions.' }
    }
    $runtime = Field $info 'runtime'
    if ($runtime -isnot [PSCustomObject] -or @($runtime.PSObject.Properties).Count -ne 1 -or (Field $runtime 'tfm') -notmatch '^net\d+\.\d+$') { $found += "build-info.json runtime must be exactly { `"tfm`": `"netX.Y`" }." }
    $schema = Field $info 'ledgerSchema'
    if (-not (Test-IFJsonInteger $schema) -or $schema -lt 1) { $found += 'build-info.json ledgerSchema must be a positive integer.' }
    $checks = Field $info 'checks'
    if ($checks -isnot [PSCustomObject]) { $found += 'build-info.json checks must be an object.' } else {
        $checkKeys = @($checks.PSObject.Properties | ForEach-Object { $_.Name })
        foreach ($key in $script:IFBuildInfoCheckKeys) { if ($checkKeys -cnotcontains $key) { $found += "build-info.json is missing the field 'checks.$key'." } }
        foreach ($property in $checks.PSObject.Properties) {
            if ($script:IFBuildInfoCheckKeys -cnotcontains $property.Name -and $script:IFBuildInfoOptionalCheckKeys -cnotcontains $property.Name) { $found += "build-info.json has an unexpected field 'checks.$($property.Name)'." }
            elseif (@('passed', 'not-run') -cnotcontains $property.Value) { $found += "build-info.json checks.$($property.Name) is '$($property.Value)', not 'passed' or 'not-run'." }
        }
    }

    # files: every package file except build-info.json itself and SHA256SUMS.txt (which hashes build-info.json).
    $files = Field $info 'files'
    $expected = @($PackageFiles | Where-Object { $_ -cne 'build-info.json' -and $_ -cne 'SHA256SUMS.txt' })
    if ($null -eq $files -or $files -isnot [array]) { $found += 'build-info.json files must be an array.' } else {
        $listed = @()
        foreach ($entry in $files) {
            $entryKeys = if ($entry -is [PSCustomObject]) { @($entry.PSObject.Properties | ForEach-Object { $_.Name } | Sort-Object) } else { @() }
            if (($entryKeys -join ',') -cne 'name,sha256') { $found += 'build-info.json files entries must be exactly { name, sha256 }.'; continue }
            $name = [string]$entry.name
            if ($name -match '[\\/:]' -or $name -ne [IO.Path]::GetFileName($name)) { $found += "build-info.json files lists '$name', which is a path, not a bare package file name."; continue }
            if ($listed -contains $name) { $found += "build-info.json lists '$name' twice." }
            $listed += $name
            if ($expected -cnotcontains $name) { $found += "build-info.json lists '$name', which is not in the package."; continue }
            if ([string]$entry.sha256 -cnotmatch '^[0-9a-f]{64}$') { $found += "build-info.json hash for '$name' is not lower-case SHA-256 hex." }
            elseif ($entry.sha256 -cne (Get-IFSha256 (Join-Path $PackageDir $name))) { $found += "build-info.json hash mismatch for '$name': the file does not match its recorded SHA-256." }
        }
        foreach ($name in $expected) { if ($listed -cnotcontains $name) { $found += "build-info.json does not list the package file '$name'." } }
    }

    # No local paths, machine or user names anywhere in build-info (stricter than general text: no paths at all).
    $raw = [IO.File]::ReadAllText($Path)
    foreach ($match in [regex]::Matches($raw, '(?<![A-Za-z0-9])[A-Za-z]:(\\\\|/)[^"]*|"(/|~/)[^"]*"|\\\\\\\\[^"]+')) { $found += "build-info.json contains an absolute local path: '$($match.Value)'" }
    return @($found + @(Get-IFTextViolations 'build-info.json' $raw) | Select-Object -Unique)
}

function Get-IFChecksumViolations([string]$Path, [string[]]$PackageFiles, [string]$PackageDir) {
    $found = @()
    $listed = @()
    $lines = @([IO.File]::ReadAllLines($Path) | Where-Object { $_ -ne '' })
    if ($lines.Count -eq 0) { return @('SHA256SUMS.txt is empty.') }
    foreach ($line in $lines) {
        if ($line -cnotmatch '^(?<hash>[0-9a-f]{64}) [ *](?<name>[^\\/]+)$') { $found += "SHA256SUMS.txt line is not '<sha256>  <file name>': '$line'"; continue }
        $name = $Matches['name']; $hash = $Matches['hash']
        if ($listed -contains $name) { $found += "SHA256SUMS.txt lists '$name' twice." }
        $listed += $name
        if ($name -ceq 'SHA256SUMS.txt' -or $PackageFiles -cnotcontains $name) { $found += "SHA256SUMS.txt lists '$name', which is not a hashable package file."; continue }
        if ($hash -cne (Get-IFSha256 (Join-Path $PackageDir $name))) { $found += "SHA256SUMS.txt hash mismatch for '$name'." }
    }
    foreach ($name in @($PackageFiles | Where-Object { $_ -cne 'SHA256SUMS.txt' })) {
        if ($listed -cnotcontains $name) { $found += "SHA256SUMS.txt does not list the package file '$name'." }
    }
    return $found
}

function Get-IFAssemblyFileViolations([string]$DotNet, [string]$Tool, [string]$Path) {
    $file = [IO.Path]::GetFileName($Path)
    $found = @()
    $dump = Get-IFAssemblyDump $DotNet $Tool $Path
    if ($null -eq $dump) { return @("$file is not a managed .NET assembly.") }
    $name = [string]$dump.assembly.name
    if ($name -match $script:IFGameNames) { $found += "$file is a game or third-party assembly ('$name'); the package ships no game files." }
    elseif ($name -match $script:IFDevNames) { $found += "$file is a dev/test assembly ('$name'): the LedgerDriver, Playtest, SessionMarker, SaveProbe, contract and test assemblies never ship." }
    elseif (@($script:IFPackageAssemblies.Values) -cnotcontains $name) { $found += "$file is not one of our assemblies ('$name'; allowed: $(@($script:IFPackageAssemblies.Values) -join ', '))." }
    if ($script:IFPackageAssemblies.ContainsKey($file) -and $script:IFPackageAssemblies[$file] -cne $name) {
        $found += "$file has the wrong assembly identity: it is '$name', expected '$($script:IFPackageAssemblies[$file])'."
    }
    $token = [string]$dump.assembly.publicKeyToken
    if ($script:IFAllowedPublicKeyTokens -cnotcontains $token) { $found += "$file carries public key token '$token', which is not on the allowlist (ours are not strong-named)." }
    $pdb = @($dump.debugDirectory | Where-Object { @('CodeView', 'EmbeddedPortablePdb', 'PdbChecksum') -ccontains $_ })
    if ($pdb.Count -gt 0) { $found += "$file references or embeds a PDB (debug directory: $($pdb -join ', '))." }
    $found += @(Get-IFDevContentViolations $dump | ForEach-Object { "$file has dev-only content: $_" })
    $configuration = @($dump.assemblyAttributes | Where-Object { $_.type -ceq 'System.Reflection.AssemblyConfigurationAttribute' } | ForEach-Object { [string]$_.arguments[0] })
    if (($configuration -join ',') -cne 'Player') { $found += "$file was built in configuration '$($configuration -join ',')', not Player (a Dev or Debug build marker)." }
    $flavor = @(Get-IFAssemblyFlavor $dump)
    if ($file -ceq 'IndustrialFrontier.SE2.Plugin.dll' -and ($flavor -join ',') -cne 'player') { $found += "$file carries IF.Flavor '$($flavor -join ',')', not 'player' (a Dev-flavor marker)." }
    elseif ($file -cne 'IndustrialFrontier.SE2.Plugin.dll' -and @($flavor | Where-Object { $_ -cne 'player' }).Count -gt 0) { $found += "$file carries IF.Flavor '$($flavor -join ',')' (a Dev-flavor marker)." }
    $found += @(Get-IFTextViolations "$file (user strings)" (@($dump.userStrings) -join "`n"))
    # Raw bytes, for paths outside the metadata (for example a CodeView PDB path): Latin-1 and UTF-16LE views.
    $bytes = [IO.File]::ReadAllBytes($Path)
    foreach ($view in @([Text.Encoding]::GetEncoding(28591).GetString($bytes), [Text.Encoding]::Unicode.GetString($bytes))) {
        $found += @(Get-IFTextViolations "$file (raw bytes)" $view | Where-Object { $_ -match 'local path|profile path' })
    }
    return @($found | Select-Object -Unique)
}

# R00.5 phase 6 metadata in the plugin DLL against build-info.json: a release must name the game build it was
# compiled against (never "unknown", which is a build without a game), and the DLL and build-info.json must agree
# on that build, the Steam build ID, the ledger schema and the mod version.
function Get-IFVersionMetadataViolations([string]$DotNet, [string]$Tool, [string]$PluginPath, [string]$InfoPath) {
    $file = [IO.Path]::GetFileName($PluginPath)
    $dump = Get-IFAssemblyDump $DotNet $Tool $PluginPath
    if ($null -eq $dump) { return @() }    # already reported as not a managed assembly
    try { $info = Get-Content -LiteralPath $InfoPath -Raw -Encoding UTF8 | ConvertFrom-Json } catch { return @() }    # reported by the build-info check
    if ($null -eq $info -or $info -isnot [PSCustomObject]) { return @() }
    function InfoField($object, [string]$name) { if ($null -eq $object -or $object -isnot [PSCustomObject]) { return $null }; $p = $object.PSObject.Properties[$name]; if ($null -eq $p) { return $null }; return $p.Value }
    $game = InfoField $info 'game'
    $found = @()
    $pairs = @(
        @{ Key = 'IF.BuiltAgainstGame'; Field = 'game.builtAgainst'; Expected = (InfoField $game 'builtAgainst'); Shape = '^\d+\.\d+\.\d+\.\d+$' },
        @{ Key = 'IF.SteamBuild'; Field = 'game.steamBuildId'; Expected = (InfoField $game 'steamBuildId'); Shape = '^\d{1,12}$' },
        @{ Key = 'IF.LedgerSchema'; Field = 'ledgerSchema'; Expected = (InfoField $info 'ledgerSchema'); Shape = '^[1-9]\d*$' }
    )
    foreach ($pair in $pairs) {
        $values = @(Get-IFAssemblyMetadataValues $dump $pair.Key)
        $value = $values -join ','
        if ($values.Count -ne 1) { $found += "$file carries $($values.Count) $($pair.Key) values; a release plugin carries exactly one."; continue }
        if ($value -ceq 'unknown') { $found += "$file carries $($pair.Key) 'unknown': it was built without a game, so it is not a release build."; continue }
        if ($value -cnotmatch $pair.Shape) { $found += "$file carries $($pair.Key) '$value', which is not a valid value."; continue }
        if ($null -ne $pair.Expected -and $value -cne [string]$pair.Expected) { $found += "$file carries $($pair.Key) '$value', which does not match build-info.json $($pair.Field) '$($pair.Expected)'." }
    }
    $informational = @($dump.assemblyAttributes | Where-Object { $_.type -ceq 'System.Reflection.AssemblyInformationalVersionAttribute' } | ForEach-Object { [string]$_.arguments[0] })
    $mod = InfoField $info 'modVersion'
    if ($informational.Count -ne 1) { $found += "$file carries no single AssemblyInformationalVersion, so its mod version cannot be compared with build-info.json." }
    elseif ($null -ne $mod -and ($informational[0] -split '\+', 2)[0] -cne [string]$mod) { $found += "$file mod version '$($informational[0])' does not match build-info.json modVersion '$mod'." }
    return $found
}

# Release readiness of the plugin DLL (fail closed): the phase 4 marker must be present with exactly the expected
# value. Returns violation messages; empty means the plugin may ship.
# Release-only build-info rules (Test-PlayerPackage.ps1 -Release): a dry-run package is never a release.
function Get-IFReleaseBuildInfoViolations([string]$Text) {
    try { $info = $Text | ConvertFrom-Json } catch { return @('Release check: build-info.json is not valid JSON.') }
    if ($null -ne $info -and $info -is [PSCustomObject] -and $null -ne $info.PSObject.Properties['dryRun']) {
        return @('Release check: build-info.json marks a dry-run package (dryRun). Publish-IFRelease.ps1 -WhatIf built it for inspection only; it is never a release.')
    }
    return @()
}

function Get-IFReleaseReadinessViolations($Dump, [string]$File = 'IndustrialFrontier.SE2.Plugin.dll') {
    $values = @(Get-IFAssemblyMetadataValues $Dump $script:IFReleaseLedgerDeclareKey)
    if (($values -join ',') -ceq $script:IFReleaseLedgerDeclareValue) { return @() }
    $shown = if ($values.Count -eq 0) { 'no marker' } else { "'$($values -join ',')'" }
    return @("$File is not release-ready: it carries $shown for $($script:IFReleaseLedgerDeclareKey), not '$($script:IFReleaseLedgerDeclareValue)'. " +
        'Release guard (R00.5 phase 4): without declare-on-saved-entry, a world that already has a ledger would lose it on its next save (OPTIN-SPIKE-RESULT case b).')
}

# Checks an unpacked package folder. Returns violation messages; an empty result means the package passed.
function Get-IFPackageFolderViolations([string]$Directory, [string]$DotNet, [string]$Tool) {
    $found = @()
    $entries = @(Get-ChildItem -LiteralPath $Directory -Force)
    foreach ($dir in @($entries | Where-Object { $_.PSIsContainer })) { $found += "The package contains a folder '$($dir.Name)'; all files sit at the root." }
    $files = @($entries | Where-Object { -not $_.PSIsContainer } | ForEach-Object { $_.Name } | Sort-Object)
    $allowed = $script:IFPackageRequired + $script:IFPackageOptional
    foreach ($name in $files) {
        if ($allowed -ccontains $name) { continue }
        $reason = if ($name -match '(?i)\.pdb$') { 'a PDB (debug symbols never ship)' }
            elseif ($name -match '(?i)\.deps\.json$|\.runtimeconfig\.json$') { 'a build manifest that can name test assemblies' }
            elseif ($name -match $script:IFGameNames) { 'a game or third-party file name' }
            else { 'an unexpected file' }
        $found += "'$name' is not in the player package allowlist: $reason."
    }
    foreach ($name in $script:IFPackageRequired) { if ($files -cnotcontains $name) { $found += "The package is missing the required file '$name'." } }
    $lower = @($files | ForEach-Object { $_.ToLowerInvariant() })
    if (@($lower | Sort-Object -Unique).Count -ne $lower.Count) { $found += 'The package has file names that differ only by case.' }

    foreach ($name in @($files | Where-Object { $_ -match '(?i)\.(dll|exe)$' })) {
        $found += @(Get-IFAssemblyFileViolations $DotNet $Tool (Join-Path $Directory $name))
    }
    foreach ($name in @($files | Where-Object { $script:IFTextExtensions -contains [IO.Path]::GetExtension($_).ToLowerInvariant() -and $_ -cne 'build-info.json' })) {
        $path = Join-Path $Directory $name
        try { $text = (New-Object Text.UTF8Encoding($false, $true)).GetString([IO.File]::ReadAllBytes($path)) } catch { $found += "$name is not valid UTF-8 text."; continue }
        if ($text.IndexOf([char]0) -ge 0) { $found += "$name contains NUL bytes; text files must be plain text." }
        $found += @(Get-IFTextViolations $name $text)
    }
    if ($files -ccontains 'build-info.json') { $found += @(Get-IFBuildInfoViolations (Join-Path $Directory 'build-info.json') $files $Directory) }
    if ($files -ccontains 'SHA256SUMS.txt') { $found += @(Get-IFChecksumViolations (Join-Path $Directory 'SHA256SUMS.txt') $files $Directory) }
    if ($files -ccontains 'IndustrialFrontier.SE2.Plugin.dll' -and $files -ccontains 'build-info.json') {
        $found += @(Get-IFVersionMetadataViolations $DotNet $Tool (Join-Path $Directory 'IndustrialFrontier.SE2.Plugin.dll') (Join-Path $Directory 'build-info.json'))
    }
    return @($found | Select-Object -Unique)
}

# Checks a player package: a release zip or an unpacked folder. Returns violation messages (empty = passed).
function Get-IFPlayerPackageViolations([string]$Package, [string]$DotNet, [string]$Tool) {
    $item = Get-Item -LiteralPath $Package -Force -ErrorAction Stop
    if ($item.PSIsContainer) { return @(Get-IFPackageFolderViolations $item.FullName $DotNet $Tool) }
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $found = @()
    $zipName = $item.Name
    $nameMatch = [regex]::Match($zipName, $script:IFZipName)
    if ($zipName -match '(?i)-dev\b') { $found += "The zip name '$zipName' marks a Dev package; a player package never carries -dev." }
    elseif (-not $nameMatch.Success) { $found += "The zip name '$zipName' is not IndustrialFrontier-<mod version>-se2-<game build>.zip." }
    $work = Join-Path ([IO.Path]::GetTempPath()) ('if-player-package-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $work | Out-Null
    try {
        $zip = [IO.Compression.ZipFile]::OpenRead($item.FullName)
        try {
            $seen = @{}
            foreach ($entry in $zip.Entries) {
                $name = $entry.FullName
                if ($name -match '[\\/]') {
                    $found += "The zip entry '$name' is a folder or nested path; all files sit at the root."
                    continue
                }
                if ($name -eq '' -or $name -eq '.' -or $name -eq '..' -or $name -match ':') { $found += "The zip entry '$name' is not a plain file name."; continue }
                if ($seen.ContainsKey($name.ToLowerInvariant())) { $found += "The zip has a duplicate entry '$name'."; continue }
                $seen[$name.ToLowerInvariant()] = $true
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $work $name))
            }
        } finally { $zip.Dispose() }
        $found += @(Get-IFPackageFolderViolations $work $DotNet $Tool)
        $infoPath = Join-Path $work 'build-info.json'
        if ($nameMatch.Success -and (Test-Path -LiteralPath $infoPath)) {
            try {
                $info = Get-Content -LiteralPath $infoPath -Raw -Encoding UTF8 | ConvertFrom-Json
                if ([string]$info.modVersion -cne $nameMatch.Groups['mod'].Value -or [string]$info.game.builtAgainst -cne $nameMatch.Groups['game'].Value) {
                    $found += "The zip name '$zipName' does not match build-info.json (modVersion '$($info.modVersion)', game.builtAgainst '$($info.game.builtAgainst)')."
                }
            } catch { }
        }
    } finally {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
    return @($found | Select-Object -Unique)
}
