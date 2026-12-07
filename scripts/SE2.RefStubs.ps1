# Reference-stub rules for the release-only CI route (docs/integration/HOSTED-CI.md, "Release builds against
# reference stubs"). Dot-source it. PowerShell 5.1 and 7.
#
# A reference stub is a metadata-only copy of one game assembly the plugin compiles against: the public API
# surface, with no IL method bodies, no resources and no field initial data. The owner generates them on their PC
# with scripts/Publish-RefStubs.ps1 and pushes them to the private stub repo; the release workflow
# (.github/workflows/release.yml) checks them out and builds the Player plugin against them. Raw game DLLs never
# leave the owner's PC.
#
# Used by scripts/Publish-RefStubs.ps1 (owner), scripts/Build-IFRelease.ps1 (release workflow) and
# tests/scripts/Test-RefStubs.ps1 (hosted CI). The stub reader is the test-only tests/IndustrialFrontier.RefStubCheck,
# which reads metadata tables without loading the assembly or resolving any reference.

$script:IFRefStubManifestName = 'ref-stubs.json'
$script:IFRefStubKind = 'se2-reference-stubs'
$script:IFRefStubGenerator = 'JetBrains.Refasmer.CliTool'
# -r: make a reference assembly (bodies removed, [ReferenceAssembly] added); -p: public types only, even when the
# game assembly grants InternalsVisibleTo. Refasmer 2.0.x aborts on five SE2 4.0 assemblies in public mode
# ("Unknown type in signature"), so .config/dotnet-tools.json pins 1.0.33, which handles all of them.
$script:IFRefStubArguments = @('-r', '-p')
$script:IFRefStubAllowedHiddenTypes = '^(<Module>|Microsoft\.CodeAnalysis\.EmbeddedAttribute|System\.(Runtime\.CompilerServices|Diagnostics\.CodeAnalysis)\.[A-Za-z]+Attribute)$'
$script:IFRefStubManifestKeys = @('schemaVersion', 'kind', 'appId', 'steamBuildId', 'gameVersion', 'generator', 'sourceCommit', 'verification', 'files')
$script:IFRefStubFileKeys = @('name', 'assemblyName', 'version', 'publicKeyToken', 'sha256', 'sourceSha256')

# The game assemblies the plugin compiles against: every GameAssembly item in the plugin project and the props
# files it imports (PluginSources.props, and PluginVersion.props once R00.5 phase 6 lands). The same items feed the
# plugin's <Reference HintPath="$(Game2Dir)/..."> list, so this is exactly what the compiler receives from the game.
# Returns sorted simple names (no ".dll").
function Get-IFGameReferenceList([string]$RepositoryRoot) {
    $project = Join-Path $RepositoryRoot 'src/IndustrialFrontier.SE2.Plugin/IndustrialFrontier.SE2.Plugin.csproj'
    $pending = New-Object System.Collections.Generic.Queue[string]
    $pending.Enqueue([IO.Path]::GetFullPath($project))
    $seen = @{}
    $names = @()
    while ($pending.Count -gt 0) {
        $path = $pending.Dequeue()
        if ($seen.ContainsKey($path)) { continue }
        $seen[$path] = $true
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Imported project file missing: $path" }
        $xml = [xml](Get-Content -LiteralPath $path -Raw)
        foreach ($import in @($xml.SelectNodes('//*[local-name()="Import"]'))) {
            $target = $import.GetAttribute('Project')
            # Only the plugin's own relative imports; SDK imports carry an MSBuild property or Sdk attribute.
            if ($target -and $target -notmatch '\$\(' -and -not $import.GetAttribute('Sdk')) {
                $pending.Enqueue([IO.Path]::GetFullPath((Join-Path (Split-Path $path -Parent) $target)))
            }
        }
        foreach ($item in @($xml.SelectNodes('//*[local-name()="GameAssembly"]'))) {
            if ($item.GetAttribute('Remove')) { throw "GameAssembly Remove is not supported by the reference-stub list: $path" }
            $names += @($item.GetAttribute('Include') -split ';' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
        }
    }
    foreach ($name in $names) {
        if ($name -notmatch '^[A-Za-z0-9_.]+$') { throw "Unexpected GameAssembly name '$name'." }
    }
    $unique = @($names | Sort-Object -Unique)
    if ($unique.Count -eq 0) { throw 'The plugin project lists no GameAssembly items.' }
    return $unique
}

# The game build a release compiles against: release/se2-reference.json in the public repo.
function Get-IFReleaseGamePin([string]$RepositoryRoot) {
    $path = Join-Path $RepositoryRoot 'release/se2-reference.json'
    $pin = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
    if ([string]$pin.steamBuildId -notmatch '^\d{1,12}$') { throw 'release/se2-reference.json steamBuildId must be a string of digits.' }
    if ([string]$pin.gameVersion -notmatch '^\d+\.\d+\.\d+\.\d+$') { throw 'release/se2-reference.json gameVersion must be a four-part game version.' }
    # refStubTag (optional): the immutable stub repo tag the release builds from. Absent means steam-<steamBuildId> (every
    # pin before v0.2.0, so older releases rebuild from their original tag); a stub revision for the same build is
    # steam-<steamBuildId>-r<N>, N >= 2. Tags are never moved (scripts/Publish-RefStubs.ps1).
    $tag = if ($pin.PSObject.Properties['refStubTag']) { [string]$pin.refStubTag } else { "steam-$($pin.steamBuildId)" }
    if ($tag -cnotmatch ('^steam-' + [string]$pin.steamBuildId + '(-r([2-9]|[1-9][0-9]+))?\z')) {
        throw "release/se2-reference.json refStubTag must be steam-$($pin.steamBuildId) or steam-$($pin.steamBuildId)-r<N> (N >= 2)."
    }
    $pin | Add-Member -NotePropertyName refStubTag -NotePropertyValue $tag -Force
    return $pin
}

# The stub repo tag for -SteamBuildId: the pin's refStubTag when the pin names that build, else steam-<build> (a new
# Steam build, before its pin PR).
function Get-IFRefStubTag($Pin, [string]$SteamBuildId) {
    if ([string]$Pin.steamBuildId -ceq $SteamBuildId) { return [string]$Pin.refStubTag }
    return "steam-$SteamBuildId"
}

function Build-IFRefStubTool([string]$DotNet, [string]$RepositoryRoot, [string]$OutputDir) {
    $project = Join-Path $RepositoryRoot 'tests/IndustrialFrontier.RefStubCheck/IndustrialFrontier.RefStubCheck.csproj'
    $output = @(& $DotNet build $project -c Release -nologo -v q -o $OutputDir | ForEach-Object { "$_" })
    if ($LASTEXITCODE -ne 0) { throw "Building the reference-stub reader failed (exit $LASTEXITCODE): $($output -join [Environment]::NewLine)" }
    return (Join-Path $OutputDir 'IndustrialFrontier.RefStubCheck.dll')
}

# Returns the stub reader's JSON, or $null when the file is not a managed assembly.
function Get-IFRefStubDump([string]$DotNet, [string]$Tool, [string]$Path) {
    $output = @(& $DotNet $Tool $Path 2>$null | ForEach-Object { "$_" })
    if ($LASTEXITCODE -eq 2) { return $null }
    if ($LASTEXITCODE -ne 0) { throw "The reference-stub reader failed on $([IO.Path]::GetFileName($Path)) (exit $LASTEXITCODE)." }
    return (($output -join "`n") | ConvertFrom-Json)
}

function Get-IFSha256Lower([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }

# What makes a file a metadata-only reference stub. Returns violation messages for one dump.
function Get-IFRefStubViolations([string]$Label, $Dump) {
    if ($null -eq $Dump) { return @("$Label is not a managed assembly.") }
    $found = @()
    if ([int]$Dump.methodsWithBody -ne 0) { $found += "$Label has $($Dump.methodsWithBody) method(s) with an IL body; a stub has none." }
    if ([int]$Dump.resources -ne 0) { $found += "$Label has $($Dump.resources) manifest resource(s); a stub has none." }
    if ([int]$Dump.fieldsWithData -ne 0) { $found += "$Label has $($Dump.fieldsWithData) field(s) with initial data; a stub has none." }
    if (-not [bool]$Dump.referenceAssembly) { $found += "$Label is not marked [ReferenceAssembly]." }
    # Public API only: every type is public, or nested public or protected, except <Module> and the compiler's own
    # embedded attribute types (Nullable, IsUnmanaged, RefSafetyRules and so on) that public signatures point at.
    $extra = @($Dump.nonPublicTypes | Where-Object { $_ -cnotmatch $script:IFRefStubAllowedHiddenTypes })
    if ($extra.Count -gt 0) { $found += "$Label has non-public type(s) $($extra -join ', '); a stub carries the public API only." }
    return $found
}

# Checks a reference-stub folder (the owner's staging folder, or the release workflow's checkout of one build).
# Returns violation messages; an empty result means the folder holds exactly the expected stubs and manifest.
function Get-IFRefStubFolderViolations {
    param(
        [string]$Directory,
        [string[]]$ExpectedNames,
        [string]$SteamBuildId,
        [string]$GameVersion,
        [string]$DotNet,
        [string]$Tool
    )
    $found = @()
    $entries = @(Get-ChildItem -LiteralPath $Directory -Force)
    foreach ($dir in @($entries | Where-Object { $_.PSIsContainer })) { $found += "The stub folder contains a folder '$($dir.Name)'." }
    $files = @($entries | Where-Object { -not $_.PSIsContainer } | ForEach-Object { $_.Name })
    $expectedFiles = @($ExpectedNames | ForEach-Object { "$_.dll" }) + $script:IFRefStubManifestName
    foreach ($name in $files) { if ($expectedFiles -cnotcontains $name) { $found += "'$name' is not an expected stub file (expected: $($expectedFiles -join ', '))." } }
    foreach ($name in $expectedFiles) { if ($files -cnotcontains $name) { $found += "The stub folder is missing '$name'." } }
    if ($files -cnotcontains $script:IFRefStubManifestName) { return $found }

    $manifestPath = Join-Path $Directory $script:IFRefStubManifestName
    $raw = [IO.File]::ReadAllText($manifestPath)
    try { $manifest = $raw | ConvertFrom-Json } catch { return @($found + "ref-stubs.json is not valid JSON: $($_.Exception.Message)") }
    $keys = @($manifest.PSObject.Properties | ForEach-Object { $_.Name })
    foreach ($key in $script:IFRefStubManifestKeys) { if ($keys -cnotcontains $key) { $found += "ref-stubs.json is missing '$key'." } }
    foreach ($key in $keys) { if ($script:IFRefStubManifestKeys -cnotcontains $key) { $found += "ref-stubs.json has an unexpected field '$key'." } }
    if ($manifest.schemaVersion -ne 1) { $found += 'ref-stubs.json schemaVersion must be 1.' }
    if ($manifest.kind -cne $script:IFRefStubKind) { $found += "ref-stubs.json kind must be '$($script:IFRefStubKind)'." }
    if ($manifest.appId -ne 1133870) { $found += 'ref-stubs.json appId must be 1133870.' }
    if ([string]$manifest.steamBuildId -cne $SteamBuildId) { $found += "ref-stubs.json is for Steam build '$($manifest.steamBuildId)', expected '$SteamBuildId'." }
    if ([string]$manifest.gameVersion -cne $GameVersion) { $found += "ref-stubs.json is for game version '$($manifest.gameVersion)', expected '$GameVersion'." }
    if ($null -eq $manifest.generator -or [string]$manifest.generator.tool -cne $script:IFRefStubGenerator) { $found += "ref-stubs.json generator must be $($script:IFRefStubGenerator)." }
    if ($null -eq $manifest.verification -or $manifest.verification.identical -ne $true) { $found += 'ref-stubs.json does not record a passed verification (Player built against the real install and the stubs must be identical).' }
    foreach ($match in [regex]::Matches($raw, '(?<![A-Za-z0-9])[A-Za-z]:(\\\\|/)|"(/|~/)[^"]*"|\\\\\\\\')) { $found += "ref-stubs.json contains a local path: '$($match.Value)'" }

    $listed = @()
    foreach ($entry in @($manifest.files)) {
        $entryKeys = @($entry.PSObject.Properties | ForEach-Object { $_.Name } | Sort-Object)
        if (($entryKeys -join ',') -cne (($script:IFRefStubFileKeys | Sort-Object) -join ',')) { $found += "ref-stubs.json file entries must be exactly { $($script:IFRefStubFileKeys -join ', ') }."; continue }
        $name = [string]$entry.name
        if ($name -ne [IO.Path]::GetFileName($name) -or $name -match '[\\/:]') { $found += "ref-stubs.json lists '$name', which is a path."; continue }
        if ($listed -ccontains $name) { $found += "ref-stubs.json lists '$name' twice." }
        $listed += $name
        $path = Join-Path $Directory $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { $found += "ref-stubs.json lists '$name', which is not in the folder."; continue }
        if ([string]$entry.sha256 -cne (Get-IFSha256Lower $path)) { $found += "ref-stubs.json hash mismatch for '$name'." }
        if ([string]$entry.sourceSha256 -cnotmatch '^[0-9a-f]{64}$') { $found += "ref-stubs.json sourceSha256 for '$name' is not lower-case SHA-256 hex." }
        $dump = Get-IFRefStubDump $DotNet $Tool $path
        $found += @(Get-IFRefStubViolations $name $dump)
        if ($null -ne $dump) {
            if ([string]$dump.identity.name -cne [string]$entry.assemblyName -or "$($dump.identity.name).dll" -cne $name) { $found += "$name has assembly name '$($dump.identity.name)', expected '$($entry.assemblyName)'." }
            if ([string]$dump.identity.version -cne [string]$entry.version) { $found += "$name has version '$($dump.identity.version)', expected '$($entry.version)'." }
            if ([string]$dump.identity.publicKeyToken -cne [string]$entry.publicKeyToken) { $found += "$name has public key token '$($dump.identity.publicKeyToken)', expected '$($entry.publicKeyToken)' (strong-name identity must match the game's)." }
        }
    }
    foreach ($name in @($files | Where-Object { $_ -cne $script:IFRefStubManifestName })) {
        if ($listed -cnotcontains $name) { $found += "ref-stubs.json does not list '$name'." }
    }
    return @($found | Select-Object -Unique)
}

# Static policy for .github/workflows/release.yml. Returns violation messages for the workflow text.
function Get-IFReleaseWorkflowViolations([string]$Text) {
    $found = @()
    $lines = @($Text -split "`r?`n")
    $onStart = [Array]::FindIndex([string[]]$lines, [Predicate[string]] { param($l) $l -match '^on:\s*$' })
    if ($onStart -lt 0) { return @("The workflow has no block-style 'on:' section.") }
    $onLines = @()
    for ($i = $onStart + 1; $i -lt $lines.Count -and ($lines[$i] -match '^\s' -or $lines[$i] -eq ''); $i++) { $onLines += $lines[$i] }
    $events = @($onLines | Where-Object { $_ -match '^  [a-z_]+:' } | ForEach-Object { ($_ -replace '^  ([a-z_]+):.*$', '$1') })
    if ((($events | Sort-Object) -join ',') -cne 'push,workflow_dispatch') { $found += "The workflow triggers on '$($events -join ', ')'; only push (v* tags) and workflow_dispatch are allowed." }
    $onText = $onLines -join "`n"
    if ($onText -match 'branches') { $found += 'The push trigger lists branches; only v* tags may trigger a release build.' }
    if ($onText -notmatch "tags:\s*\[\s*'v\*'\s*\]") { $found += "The push trigger must be tags: ['v*']." }
    if ($Text -match '(?m)^\s*-?\s*(pull_request|pull_request_target|workflow_run|schedule|issue_comment|repository_dispatch)\s*:') { $found += 'The workflow names a PR, comment, schedule or cross-workflow trigger.' }
    if ($Text -notmatch '(?m)^permissions:\s*\r?\n\s+contents:\s*read\s*$') { $found += 'Top-level permissions must be contents: read.' }
    if ($Text -notmatch '(?m)^\s+environment:\s*release\s*$') { $found += "The release job must run in the protected 'release' environment." }
    if ($Text -notmatch "(?m)^\s+if:\s*startsWith\(github\.ref, 'refs/tags/v'\)\s*$") { $found += "The release job must be limited to v* tag refs (if: startsWith(github.ref, 'refs/tags/v'))." }
    $jobsStart = [Array]::FindIndex([string[]]$lines, [Predicate[string]] { param($l) $l -match '^jobs:\s*$' })
    $jobNames = @()
    if ($jobsStart -ge 0) { for ($i = $jobsStart + 1; $i -lt $lines.Count; $i++) { if ($lines[$i] -match '^  ([A-Za-z0-9_-]+):\s*$') { $jobNames += $Matches[1] } } }
    if ($jobNames.Count -ne 1) { $found += "The workflow must have exactly one job (found: $($jobNames -join ', ')), so the stub secret cannot reach a job outside the release environment." }
    foreach ($m in [regex]::Matches($Text, '(?m)^\s*-?\s*uses:\s*(\S+)')) {
        $ref = $m.Groups[1].Value
        if ($ref -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_./-]+@[0-9a-f]{40}$') { $found += "Action '$ref' is not pinned by a full commit SHA." }
        if ($ref -match '^actions/(cache|upload-artifact|download-artifact)@' -or $ref -match '(?i)cache') { $found += "Action '$ref' stores or moves artifacts or caches; the release workflow uses none." }
    }
    if ($Text -match '(?m)^\s+cache(-dependency-path)?:\s*(true|\S)') { $found += 'A step enables a cache.' }
    $secretUses = [regex]::Matches($Text, 'secrets\.([A-Za-z0-9_]+)')
    foreach ($m in $secretUses) { if ($m.Groups[1].Value -cne 'SE2_REF_STUBS_DEPLOY_KEY') { $found += "The workflow reads secret '$($m.Groups[1].Value)'; only SE2_REF_STUBS_DEPLOY_KEY is expected." } }
    if ($secretUses.Count -ne 1) { $found += "SE2_REF_STUBS_DEPLOY_KEY must be read exactly once, as the stub checkout's ssh-key (found $($secretUses.Count))." }
    $checkouts = [regex]::Matches($Text, '(?m)uses:[ ]*actions/checkout@[0-9a-f]{40}[ ]*\r?\n[ ]+with:[ ]*\r?\n((?:[ ]{10,}\S[^\r\n]*(?:\r?\n|$))+)')
    if ($checkouts.Count -ne 2) { $found += "Expected exactly two checkouts (public source and the private stub repo), found $($checkouts.Count)." }
    foreach ($c in $checkouts) { if ($c.Groups[1].Value -notmatch 'persist-credentials:\s*false') { $found += 'Every checkout must set persist-credentials: false.' } }
    $stubCheckout = @($checkouts | Where-Object { $_.Groups[1].Value -match 'repository:' })
    if ($stubCheckout.Count -ne 1 -or
        $stubCheckout[0].Groups[1].Value -notmatch '(?m)^\s*ssh-key:\s*\$\{\{\s*secrets\.SE2_REF_STUBS_DEPLOY_KEY\s*\}\}\s*$' -or
        $stubCheckout[0].Groups[1].Value -notmatch '(?m)path:\s*\.se2-ref\s*$') {
        $found += 'The private stub checkout must use ssh-key from SE2_REF_STUBS_DEPLOY_KEY (a read-only deploy key) and path .se2-ref.'
    }
    # The deploy key is the only credential for the stub repo: never a token (PAT or otherwise) on any checkout.
    foreach ($c in $checkouts) { if ($c.Groups[1].Value -match '(?m)^\s*token:') { $found += 'A checkout passes a token; the stub repo is read only with the SSH deploy key (ssh-key), never a token.' } }
    # The stub folder may be read only by the release build script and must be removed at the end, always.
    if ($Text -notmatch '(?m)^[ ]+-[ ]*name:[^\r\n]*\r?\n[ ]+if:[ ]*always\(\)[ ]*\r?\n(?:[ ]+[^\r\n]*\r?\n)*?[ ]+Remove-Item -LiteralPath \.se2-ref ') { $found += 'A final if: always() step must remove the .se2-ref stub folder.' }
    # Release assets: a draft, and only the zip and its checksum.
    $creates = [regex]::Matches($Text, '(?m)^[ ]+gh release create[^\r\n]*')
    if ($creates.Count -ne 1) { $found += "Expected exactly one 'gh release create' (found $($creates.Count))." }
    foreach ($c in $creates) {
        $line = $c.Value
        if ($line -notmatch '--draft') { $found += 'The release must be created as a draft.' }
        if ($line -notmatch '--verify-tag') { $found += 'The release must use --verify-tag.' }
        $assets = @([regex]::Matches($line, '"\$env:[A-Z_]+"') | ForEach-Object { $_.Value })
        if ((($assets | Sort-Object) -join ',') -cne '"$env:IF_CHECKSUM","$env:IF_ZIP"') { $found += "The release must attach only the zip and its checksum (IF_ZIP, IF_CHECKSUM); found $($assets -join ', ')." }
    }
    if ($Text -match 'gh release upload') { $found += "The workflow must not use 'gh release upload'." }
    # The offline compatibility check (scripts/Test-GameCompat.ps1) reads the whole packaged zip (-Package, so any DLL
    # that is not allow-listed fails) against the same stubs after the build and before the draft release, and a break
    # fails the run.
    $buildAt = $Text.IndexOf('./scripts/Build-IFRelease.ps1')
    $compat = [regex]::Match($Text, '(?m)^[ ]+\./scripts/Test-GameCompat\.ps1 -GameDir "\.se2-ref/builds/\$env:IF_STEAM_BUILD" ([^\r\n]*)\r?\n([^\r\n]*)')
    $createAt = $Text.IndexOf('gh release create')
    if (-not $compat.Success -or $buildAt -lt 0 -or $compat.Index -lt $buildAt -or $createAt -lt $compat.Index) {
        $found += 'The offline compatibility check (scripts/Test-GameCompat.ps1 against the .se2-ref stubs) must run after Build-IFRelease.ps1 and before gh release create.'
    } elseif ($compat.Groups[1].Value -cnotmatch '^-Package "\$env:IF_ZIP"\s*$') {
        $found += 'The offline compatibility check must read the whole packaged zip (-Package "$env:IF_ZIP"), so every DLL in it is allow-listed and checked.'
    } elseif ($compat.Groups[2].Value -notmatch '^[ ]+if \(\$LASTEXITCODE -ne 0\) \{ throw ') {
        $found += 'A failed offline compatibility check must fail the release run (if ($LASTEXITCODE -ne 0) { throw ... }).'
    }
    # Gate, before the stub checkout: the tag commit must be on main and have a green ci.yml run (PR #58 review, M3).
    $stubAt = [regex]::Match($Text, '(?m)^\s+repository:')
    $beforeStubs = if ($stubAt.Success) { $Text.Substring(0, $stubAt.Index) } else { $Text }
    if ($beforeStubs -notmatch '(?m)^\s+\$sha = \(git rev-parse HEAD\)\.Trim\(\)\s*\r?\n\s+git merge-base --is-ancestor \$sha origin/main\s*\r?\n\s+if \(\$LASTEXITCODE -ne 0\) \{ throw ') { $found += 'Before the stub checkout, a gate must check that the tag commit is on main ($sha = git rev-parse HEAD; git merge-base --is-ancestor $sha origin/main, then throw).' }
    if ($beforeStubs -notmatch '(?m)^\s+\$runs = gh run list [^\r\n]*--commit \$sha [^\r\n]*--workflow ci\.yml [^\r\n]*--json status,conclusion,databaseId,event,headBranch\s*$' -or
        $beforeStubs -notmatch '(?m)^\s+\. \./scripts/SE2\.ReleaseBuild\.ps1\s*$' -or
        $beforeStubs -notmatch '(?m)^\s+\$problems = @\(Get-IFCiGateProblems [^\r\n]*\$sha\)\s*\r?\n\s+if \(\$problems\.Count -gt 0\) \{ throw ') { $found += 'Before the stub checkout, a gate must pass the ci.yml runs for the tag commit (gh run list --commit $sha --workflow ci.yml with event and headBranch) through Get-IFCiGateProblems and throw on a problem.' }
    $listing = '\b(Compress-Archive|Copy-Item|Move-Item|Get-Content|Get-ChildItem|gci|cat|type|ls|dir|tree|tar|zip|7z)\b'
    if ($Text -cmatch "(?m)^[^\r\n]*$listing[^\r\n]*\.se2-ref|\.se2-ref[^\r\n]*$listing") { $found += 'The workflow must not copy, list or print the stub folder.' }
    return @($found | Select-Object -Unique)
}
