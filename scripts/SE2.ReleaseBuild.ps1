# R00.5 player release build and packaging, shared by the two release routes so they produce the same zip:
#   - scripts/Build-IFRelease.ps1   (hosted, .github/workflows/release.yml, against the private reference stubs);
#   - scripts/Publish-IFRelease.ps1 (owner-run local fallback, against the real local install, phase 7).
# Dot-source it. PowerShell 5.1 and 7. Writes only our own files; never copies, lists or prints a game folder.
# See docs/releases/R00.5-INSTALLABLE.md ("Package", "Release flow", "build-info.json").
. (Join-Path $PSScriptRoot 'SE2.PlayerPackage.ps1')

function Invoke-IFNative([string]$What, [scriptblock]$Command) {
    $output = @(& $Command | ForEach-Object { "$_" })
    if ($LASTEXITCODE -ne 0) { throw "$What failed (exit $LASTEXITCODE): $($output -join [Environment]::NewLine)" }
    return $output
}

# The commit a remote tag points to, from `git ls-remote <remote> refs/tags/<tag> refs/tags/<tag>^{}` output lines.
# An annotated tag lists its peeled commit as "<tag>^{}", which wins; a lightweight tag lists the commit directly.
# Returns $null when the remote has no such tag. Matches the exact ref names only (v1.0.0 is not v1.0.0-rc).
function Resolve-IFRemoteTagCommit([string[]]$Lines, [string]$Tag) {
    $direct = $null; $peeled = $null
    foreach ($line in @($Lines)) {
        if ($line -cnotmatch '^(?<sha>[0-9a-f]{40})\t(?<ref>\S+)\z') { continue }
        if ($Matches['ref'] -ceq "refs/tags/$Tag^{}") { $peeled = $Matches['sha'] }
        elseif ($Matches['ref'] -ceq "refs/tags/$Tag") { $direct = $Matches['sha'] }
    }
    if ($peeled) { return $peeled }
    return $direct
}

# The CI gate shared by .github/workflows/release.yml and Publish-IFRelease.ps1. $Runs are `gh run list --commit
# <sha> --workflow ci.yml --json status,conclusion,databaseId,event,headBranch` objects. Only push runs on main or on
# the release tag count: a pull_request run (its head can be this commit while it merges into another base), a
# workflow_dispatch run or a run on another branch proves nothing about main. Every counted run must have finished
# and succeeded, so a newer run that is still going (and may fail) blocks the release. Returns problem messages.
function Get-IFCiGateProblems($Runs, [string]$Tag, [string]$Commit) {
    $counted = @(@($Runs) | Where-Object { $null -ne $_ -and [string]$_.event -ceq 'push' -and ([string]$_.headBranch -ceq 'main' -or [string]$_.headBranch -ceq $Tag) })
    if ($counted.Count -eq 0) { return @("no ci.yml push run on main or $Tag exists for $Commit (pull_request, workflow_dispatch and other-branch runs do not count).") }
    $problems = @()
    $running = @($counted | Where-Object { [string]$_.status -cne 'completed' })
    if ($running.Count -gt 0) { $problems += "ci.yml push run(s) $(@($running | ForEach-Object { "$($_.databaseId) ($($_.headBranch), $($_.status))" }) -join ', ') for $Commit have not finished; wait for them and rerun." }
    $failed = @($counted | Where-Object { [string]$_.status -ceq 'completed' -and [string]$_.conclusion -cne 'success' })
    if ($failed.Count -gt 0) { $problems += "ci.yml push run(s) $(@($failed | ForEach-Object { "$($_.databaseId) ($($_.headBranch), $($_.conclusion))" }) -join ', ') for $Commit did not succeed; every push run on main or $Tag must." }
    return @($problems)
}

# Environment variables MSBuild would read as properties that can inject code or symbols into the release build.
# A release refuses to build while any is set (the IF* properties are passed explicitly instead).
$script:IFRiskyBuildEnvironment = @('DefineConstants', 'CustomBeforeMicrosoftCommonProps', 'CustomAfterMicrosoftCommonProps',
    'CustomBeforeMicrosoftCommonTargets', 'CustomAfterMicrosoftCommonTargets', 'CustomBeforeMicrosoftCSharpTargets',
    'CustomAfterMicrosoftCSharpTargets', 'DirectoryBuildPropsPath', 'DirectoryBuildTargetsPath', 'DirectoryPackagesPropsPath')

# WorldLedgerCodec.Version from the source tree: the ledger schema the build and build-info.json record.
function Get-IFLedgerSchemaVersion([string]$RepositoryRoot) {
    $codec = Join-Path $RepositoryRoot 'src/IndustrialFrontier.Core/WorldLedgerCodec.cs'
    if ((Get-Content -LiteralPath $codec -Raw) -match 'public\s+const\s+int\s+Version\s*=\s*(\d+)') { return [int]$Matches[1] }
    throw 'Cannot read WorldLedgerCodec.Version from the source tree.'
}

# Builds the Player plugin, deterministic, into $OutputDir. -ReferenceStubs builds against metadata-only stubs
# (IFReferenceStubs=true); otherwise $Game2Dir is the real local Game2 folder. Every IF* property that reaches the
# plugin's metadata is passed on the command line (global properties beat environment variables and project
# defaults), so the release metadata comes from the caller, never from the environment. The repo has a root
# Directory.Build.props but no Directory.Build.targets or Directory.Packages.props, so MSBuild would search the
# parent folders of the source tree (for a fresh worktree, the temp folder) for those two: the build turns both
# imports off. Risky MSBuild environment variables ($script:IFRiskyBuildEnvironment) refuse the build.
function Invoke-IFPlayerReleaseBuild {
    param(
        [Parameter(Mandatory = $true)][string]$RepositoryRoot,
        [Parameter(Mandatory = $true)][string]$Game2Dir,
        [Parameter(Mandatory = $true)][string]$SteamBuildId,
        [Parameter(Mandatory = $true)][string]$GameVersion,
        [Parameter(Mandatory = $true)][string]$ModVersion,
        [Parameter(Mandatory = $true)][string]$OutputDir,
        [string]$DotNet = 'dotnet',
        [switch]$ReferenceStubs
    )
    $risky = @($script:IFRiskyBuildEnvironment | Where-Object { -not [string]::IsNullOrEmpty([Environment]::GetEnvironmentVariable($_)) })
    if ($risky.Count -gt 0) { throw "Refusing the release build: the environment sets $($risky -join ', '), which MSBuild would read into the build. Clear it and rerun." }
    $project = Join-Path $RepositoryRoot 'src/IndustrialFrontier.SE2.Plugin/IndustrialFrontier.SE2.Plugin.csproj'
    # The tag names the version; the source must already say the same (the global property must not rename a build).
    $versionProps = Get-Content -LiteralPath (Join-Path $RepositoryRoot 'src/IndustrialFrontier.SE2.Plugin/PluginVersion.props') -Raw
    if ($versionProps -notmatch '<IFModVersion>([^<]*)</IFModVersion>' -or $Matches[1] -cne $ModVersion) { throw "PluginVersion.props IFModVersion is not $ModVersion; bump it in the source before tagging." }
    $arguments = @('build', $project, '-c', 'Player')
    if ($ReferenceStubs) { $arguments += '-p:IFReferenceStubs=true' } else { $arguments += '-p:IFReferenceStubs=false' }
    $arguments += @("-p:Game2Dir=$Game2Dir", "-p:IFSteamBuild=$SteamBuildId", "-p:IFBuiltAgainstGame=$GameVersion", "-p:IFTestedOnGame=$GameVersion",
        "-p:IFModVersion=$ModVersion", "-p:IFLedgerSchema=$(Get-IFLedgerSchemaVersion $RepositoryRoot)",
        '-p:ImportDirectoryBuildTargets=false', '-p:ImportDirectoryPackagesProps=false',
        '-p:ContinuousIntegrationBuild=true', '-noAutoResponse', '-o', $OutputDir, '--no-incremental', '-nologo', '-v', 'q')
    $what = if ($ReferenceStubs) { 'Player build against the reference stubs' } else { 'Player build against the local install' }
    Push-Location $RepositoryRoot
    try { Invoke-IFNative $what { & $DotNet @arguments } | Out-Null } finally { Pop-Location }
    return (Join-Path $OutputDir 'IndustrialFrontier.SE2.Plugin.dll')
}

# Release metadata of a built plugin (a tests/IndustrialFrontier.AssemblyPolicy dump): IF.Flavor=player,
# configuration Player, no InternalsVisibleTo, and the phase 6 game identity equal to the build's game. The
# phase 4 release-readiness marker is separate: Get-IFReleaseReadinessViolations in SE2.PlayerPackage.ps1.
function Get-IFPluginReleaseMetadataProblems($Dump, [string]$GameVersion, [string]$SteamBuildId, [string]$GameLabel = 'the pin') {
    $problems = @()
    $flavor = @(Get-IFAssemblyMetadataValues $Dump 'IF.Flavor')
    if (($flavor -join ',') -cne 'player') { $problems += "IF.Flavor is '$($flavor -join ',')', not 'player'." }
    $configuration = @($Dump.assemblyAttributes | Where-Object { $_.type -ceq 'System.Reflection.AssemblyConfigurationAttribute' } | ForEach-Object { [string]$_.arguments[0] })
    if (($configuration -join ',') -cne 'Player') { $problems += "Configuration is '$($configuration -join ',')', not Player." }
    if (@($Dump.assemblyAttributes | Where-Object { $_.type -ceq 'System.Runtime.CompilerServices.InternalsVisibleToAttribute' }).Count -gt 0) { $problems += 'The plugin carries InternalsVisibleTo.' }
    $builtAgainst = @(Get-IFAssemblyMetadataValues $Dump 'IF.BuiltAgainstGame')
    if (($builtAgainst -join ',') -cne $GameVersion) { $problems += "IF.BuiltAgainstGame is '$($builtAgainst -join ',')', $GameLabel is '$GameVersion'." }
    $steamMeta = @(Get-IFAssemblyMetadataValues $Dump 'IF.SteamBuild')
    if (($steamMeta -join ',') -cne $SteamBuildId) { $problems += "IF.SteamBuild is '$($steamMeta -join ',')', $GameLabel is '$SteamBuildId'." }
    return @($problems)
}

# The files of the player package that come from the source tree (packaging/player), in package order.
$script:IFPlayerTemplateRequired = @('launch.cmd', 'README.txt')
$script:IFPlayerTemplateOptional = @('Launch-IndustrialFrontier.ps1', 'NOTICE.txt')

# ---- Reproducible packaging -------------------------------------------------------------------------------------
# The same staged files must give the same zip bytes on PowerShell 5.1 and 7, on Windows and Linux, at any clock time,
# so the hosted and the local release of one commit differ only in the build-info fields that say how they were built
# (docs/releases/R00.5-INSTALLABLE.md, "Reproducible zip"). [IO.Compression.ZipFile]::CreateFromDirectory cannot
# promise that: it stamps each entry with the file's last-write time, takes the file system's enumeration order, records
# the host OS and (on Linux) Unix permissions, and its Deflate output depends on the runtime's zlib (.NET Framework's
# zlib under 5.1 and zlib-ng under 7 compress the same DLL to different bytes at every level but NoCompression). So the
# package zip is written here, field by field:
#   - entries: the files of one flat folder, sorted ordinally (byte order of the ASCII names), no folder entries;
#   - method 0 (stored, i.e. CompressionLevel NoCompression): no compressor, so no runtime-specific bytes;
#   - every entry's DOS time is $SourceDateEpoch (the source commit's committer time), read as UTC;
#   - version made by 20 (host 0, MS-DOS), version needed 10, flags 0 (ASCII names only), internal and external
#     attributes 0, no extra fields, no comments, no data descriptors, no Zip64.
$script:IFCrc32Table = $null
function Get-IFCrc32([byte[]]$Bytes) {
    if ($null -eq $script:IFCrc32Table) {
        $table = New-Object 'long[]' 256
        for ($n = 0; $n -lt 256; $n++) {
            [long]$c = $n
            for ($k = 0; $k -lt 8; $k++) { if (($c -band 1L) -ne 0) { $c = 0xEDB88320L -bxor ($c -shr 1) } else { $c = $c -shr 1 } }
            $table[$n] = $c
        }
        $script:IFCrc32Table = $table
    }
    $table = $script:IFCrc32Table
    [long]$crc = 0xFFFFFFFFL
    foreach ($b in $Bytes) { $crc = $table[[int](($crc -bxor $b) -band 0xFFL)] -bxor ($crc -shr 8) }
    return [uint32]($crc -bxor 0xFFFFFFFFL)
}

# The committer time of $Commit as Unix seconds: the package's entry time (the SOURCE_DATE_EPOCH convention).
function Get-IFSourceDateEpoch([string]$RepositoryRoot, [string]$Commit) {
    $line = @(Invoke-IFNative 'git log (committer time)' { git -C $RepositoryRoot -c log.showSignature=false show -s --format=%ct $Commit }) | Select-Object -First 1
    if ("$line" -cnotmatch '^\d{1,12}\z') { throw "Cannot read the committer time of $Commit (got '$line')." }
    return [long]$line
}

# Unix seconds to the zip's MS-DOS (date, time) pair, in UTC, clamped to the range DOS time can hold (1980-2107).
function ConvertTo-IFDosDateTime([long]$UnixSeconds) {
    $t = [DateTimeOffset]::FromUnixTimeSeconds($UnixSeconds).UtcDateTime
    $min = New-Object DateTime(1980, 1, 1, 0, 0, 0, ([DateTimeKind]::Utc))
    $max = New-Object DateTime(2107, 12, 31, 23, 59, 58, ([DateTimeKind]::Utc))
    if ($t -lt $min) { $t = $min } elseif ($t -gt $max) { $t = $max }
    $date = (($t.Year - 1980) -shl 9) -bor ($t.Month -shl 5) -bor $t.Day
    $time = ($t.Hour -shl 11) -bor ($t.Minute -shl 5) -bor [int][Math]::Floor($t.Second / 2)
    return [pscustomobject]@{ Date = [uint16]$date; Time = [uint16]$time }
}

# Writes the files of the flat folder $SourceDir to the new zip $Path, reproducibly (see above). Refuses subfolders,
# non-ASCII or path-like names, an existing $Path and anything that would need Zip64.
function Write-IFReproducibleZip {
    param(
        [Parameter(Mandatory = $true)][string]$SourceDir,
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][long]$SourceDateEpoch
    )
    # .NET file APIs resolve relative paths against the process folder, PowerShell against its location: resolve here.
    $SourceDir = (Resolve-Path -LiteralPath $SourceDir).ProviderPath
    $Path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    $items = @(Get-ChildItem -LiteralPath $SourceDir -Force)
    $folders = @($items | Where-Object { $_.PSIsContainer })
    if ($folders.Count -gt 0) { throw "The package folder must be flat; it holds the folder(s) $(@($folders | ForEach-Object { $_.Name }) -join ', ')." }
    [string[]]$names = @($items | ForEach-Object { $_.Name })
    if ($names.Count -eq 0) { throw "The package folder $SourceDir is empty." }
    if ($names.Count -ge 65535) { throw 'Too many files for a zip without Zip64.' }
    [Array]::Sort($names, [StringComparer]::Ordinal)
    foreach ($name in $names) {
        if ($name -cnotmatch '^[\x21-\x7E]([\x20-\x7E]*[\x21-\x7E])?\z' -or $name -match '[\\/:]') { throw "The package file name '$name' is not a plain printable-ASCII file name." }
    }
    if (Test-Path -LiteralPath $Path) { throw "The zip already exists: $Path" }
    $dos = ConvertTo-IFDosDateTime $SourceDateEpoch
    $ascii = [Text.Encoding]::ASCII
    $central = New-Object IO.MemoryStream
    $cw = New-Object IO.BinaryWriter($central)
    $stream = [IO.File]::Open($Path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    $complete = $false
    try {
        $w = New-Object IO.BinaryWriter($stream)
        foreach ($name in $names) {
            $bytes = [IO.File]::ReadAllBytes((Join-Path $SourceDir $name))
            $offset = $stream.Position
            if ($bytes.Length -ge 0xFFFFFFFFL -or $offset -ge 0xFFFFFFFFL) { throw 'The package is too large for a zip without Zip64.' }
            $crc = Get-IFCrc32 $bytes
            $nameBytes = $ascii.GetBytes($name)
            # Local file header: signature, version needed 1.0, flags 0, method 0 (stored), time, date, CRC-32,
            # compressed and uncompressed size, name length, extra length 0, name.
            $w.Write([uint32]0x04034b50); $w.Write([uint16]10); $w.Write([uint16]0); $w.Write([uint16]0)
            $w.Write($dos.Time); $w.Write($dos.Date); $w.Write([uint32]$crc)
            $w.Write([uint32]$bytes.Length); $w.Write([uint32]$bytes.Length)
            $w.Write([uint16]$nameBytes.Length); $w.Write([uint16]0); $w.Write($nameBytes)
            $w.Write($bytes)
            # Central directory header: as above after version made by 2.0 (host 0), then comment length 0, disk 0,
            # internal attributes 0, external attributes 0 and the local header offset.
            $cw.Write([uint32]0x02014b50); $cw.Write([uint16]20); $cw.Write([uint16]10); $cw.Write([uint16]0); $cw.Write([uint16]0)
            $cw.Write($dos.Time); $cw.Write($dos.Date); $cw.Write([uint32]$crc)
            $cw.Write([uint32]$bytes.Length); $cw.Write([uint32]$bytes.Length)
            $cw.Write([uint16]$nameBytes.Length); $cw.Write([uint16]0); $cw.Write([uint16]0)
            $cw.Write([uint16]0); $cw.Write([uint16]0); $cw.Write([uint32]0); $cw.Write([uint32]$offset)
            $cw.Write($nameBytes)
        }
        $cw.Flush()
        $centralOffset = $stream.Position
        if ($centralOffset + $central.Length -ge 0xFFFFFFFFL) { throw 'The package is too large for a zip without Zip64.' }
        $w.Write($central.ToArray())
        # End of central directory: signature, disk 0, central directory disk 0, entry counts, its size and offset,
        # comment length 0.
        $w.Write([uint32]0x06054b50); $w.Write([uint16]0); $w.Write([uint16]0)
        $w.Write([uint16]$names.Count); $w.Write([uint16]$names.Count)
        $w.Write([uint32]$central.Length); $w.Write([uint32]$centralOffset); $w.Write([uint16]0)
        $w.Flush()
        $complete = $true
    } finally {
        $stream.Dispose(); $central.Dispose()
        if (-not $complete) { Remove-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue }
    }
}

# JSON for build-info.json, the same bytes on PowerShell 5.1 and 7 and on every OS (ConvertTo-Json is not: 5.1 pads
# with wide indents, 7 uses two spaces and the platform newline). Two-space indent, CRLF (as 7 wrote it on Windows),
# no trailing newline, keys in insertion order (so a dictionary must be ordered), non-ASCII escaped. Writes strings,
# integers, booleans, null, ordered dictionaries and arrays only.
function ConvertTo-IFCanonicalJson($Value, [int]$Depth = 0) {
    $nl = "`r`n"
    if ($null -eq $Value) { return 'null' }
    if ($Value -is [bool]) { if ($Value) { return 'true' } else { return 'false' } }
    if ($Value -is [string]) {
        $sb = New-Object Text.StringBuilder
        [void]$sb.Append('"')
        foreach ($ch in $Value.ToCharArray()) {
            $code = [int]$ch
            if ($code -eq 0x22) { [void]$sb.Append('\"') }
            elseif ($code -eq 0x5C) { [void]$sb.Append('\\') }
            elseif ($code -eq 0x0A) { [void]$sb.Append('\n') }
            elseif ($code -eq 0x0D) { [void]$sb.Append('\r') }
            elseif ($code -eq 0x09) { [void]$sb.Append('\t') }
            elseif ($code -lt 0x20 -or $code -gt 0x7E) { [void]$sb.Append('\u').Append($code.ToString('x4')) }
            else { [void]$sb.Append($ch) }
        }
        [void]$sb.Append('"')
        return $sb.ToString()
    }
    if ($Value -is [byte] -or $Value -is [int16] -or $Value -is [uint16] -or $Value -is [int] -or $Value -is [uint32] -or $Value -is [long]) {
        return ([long]$Value).ToString([Globalization.CultureInfo]::InvariantCulture)
    }
    $pad = '  ' * ($Depth + 1)
    $close = '  ' * $Depth
    if ($Value -is [Collections.IDictionary]) {
        if ($Value -isnot [Collections.Specialized.IOrderedDictionary]) { throw 'ConvertTo-IFCanonicalJson needs an ordered dictionary ([ordered]@{}), so the key order is fixed.' }
        if ($Value.Count -eq 0) { return '{}' }
        $members = @(foreach ($key in $Value.Keys) { $pad + (ConvertTo-IFCanonicalJson ([string]$key) 0) + ': ' + (ConvertTo-IFCanonicalJson $Value[$key] ($Depth + 1)) })
        return '{' + $nl + ($members -join (',' + $nl)) + $nl + $close + '}'
    }
    if ($Value -is [Collections.IEnumerable]) {
        $items = @(foreach ($item in $Value) { $pad + (ConvertTo-IFCanonicalJson $item ($Depth + 1)) })
        if ($items.Count -eq 0) { return '[]' }
        return '[' + $nl + ($items -join (',' + $nl)) + $nl + $close + ']'
    }
    throw "ConvertTo-IFCanonicalJson does not write a $($Value.GetType().FullName)."
}

# The file names of a flat folder, sorted ordinally (culture-free: the same order on every OS and PowerShell).
function Get-IFOrdinalFileNames([string]$Directory) {
    [string[]]$names = @(Get-ChildItem -LiteralPath $Directory -File -Force | ForEach-Object { $_.Name })
    [Array]::Sort($names, [StringComparer]::Ordinal)
    return $names
}

# Stages, zips and checksums the player package. $Checks is the build-info "checks" object (ordered). Returns the
# zip path, its .sha256 path and the zip name. $OutDir must exist; the zip is IndustrialFrontier-<mod>-se2-<game>.zip.
# $SourceDateEpoch (Get-IFSourceDateEpoch of $SourceCommit) is every entry's time. The zip is reproducible
# (Write-IFReproducibleZip, ConvertTo-IFCanonicalJson, ordinal file order): the same inputs give the same bytes
# whatever the clock, the file times, the OS or the PowerShell edition.
function New-IFPlayerReleasePackage {
    param(
        [Parameter(Mandatory = $true)][string]$RepositoryRoot,
        [Parameter(Mandatory = $true)][string]$BuildDir,
        [Parameter(Mandatory = $true)][string]$TemplateDir,
        [Parameter(Mandatory = $true)][string]$StageDir,
        [Parameter(Mandatory = $true)][string]$OutDir,
        [Parameter(Mandatory = $true)][string]$ModVersion,
        [Parameter(Mandatory = $true)][string]$Tag,
        [Parameter(Mandatory = $true)][string]$SourceCommit,
        [Parameter(Mandatory = $true)][string]$SteamBuildId,
        [Parameter(Mandatory = $true)][string]$GameVersion,
        [Parameter(Mandatory = $true)]$Checks,
        [Parameter(Mandatory = $true)][long]$SourceDateEpoch,
        # Publish-IFRelease.ps1 -WhatIf: records "dryRun": true, which Test-PlayerPackage.ps1 -Release refuses.
        [switch]$DryRun
    )
    foreach ($required in $script:IFPlayerTemplateRequired) {
        if (-not (Test-Path -LiteralPath (Join-Path $TemplateDir $required) -PathType Leaf)) {
            throw "The player package needs $required from $TemplateDir (R00.5 phase 7, release tooling). It is not in this source tree yet."
        }
    }
    if (Test-Path -LiteralPath $StageDir) { throw "Stage folder already exists: $StageDir" }
    New-Item -ItemType Directory -Path $StageDir | Out-Null
    foreach ($dll in @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll')) { Copy-Item -LiteralPath (Join-Path $BuildDir $dll) -Destination $StageDir }
    foreach ($name in @($script:IFPlayerTemplateRequired + $script:IFPlayerTemplateOptional)) {
        $path = Join-Path $TemplateDir $name
        if (Test-Path -LiteralPath $path -PathType Leaf) { Copy-Item -LiteralPath $path -Destination $StageDir }
    }
    Copy-Item -LiteralPath (Join-Path $RepositoryRoot 'LICENSE') -Destination (Join-Path $StageDir 'LICENSE.txt')
    $schema = Get-IFLedgerSchemaVersion $RepositoryRoot
    $packageFiles = @(Get-IFOrdinalFileNames $StageDir)
    $info = [ordered]@{
        schemaVersion = 2
        kind = 'se2-plugin'
        flavor = 'player'
        modVersion = $ModVersion
        sourceCommit = $SourceCommit
        sourceTag = $Tag
        game = [ordered]@{ appId = 1133870; steamBuildId = $SteamBuildId; builtAgainst = $GameVersion; minimum = $GameVersion; testedOn = @($GameVersion) }
        runtime = [ordered]@{ tfm = 'net9.0' }
        ledgerSchema = $schema
        files = @($packageFiles | ForEach-Object { [ordered]@{ name = $_; sha256 = (Get-IFSha256 (Join-Path $StageDir $_)) } })
        checks = $Checks
    }
    if ($DryRun) { $info['dryRun'] = $true }
    $utf8 = New-Object Text.UTF8Encoding($false)
    [IO.File]::WriteAllText((Join-Path $StageDir 'build-info.json'), (ConvertTo-IFCanonicalJson $info), $utf8)
    $sums = @(Get-IFOrdinalFileNames $StageDir | ForEach-Object { "$(Get-IFSha256 (Join-Path $StageDir $_))  $_" })
    [IO.File]::WriteAllText((Join-Path $StageDir 'SHA256SUMS.txt'), (($sums -join "`n") + "`n"), $utf8)
    $zipName = "IndustrialFrontier-$ModVersion-se2-$GameVersion.zip"
    $zip = Join-Path $OutDir $zipName
    Write-IFReproducibleZip -SourceDir $StageDir -Path $zip -SourceDateEpoch $SourceDateEpoch
    $checksum = "$zip.sha256"
    [IO.File]::WriteAllText($checksum, "$(Get-IFSha256 $zip)  $zipName`n", $utf8)
    return [pscustomobject]@{ Zip = $zip; Checksum = $checksum; ZipName = $zipName }
}
