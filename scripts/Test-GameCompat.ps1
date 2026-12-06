<#
.SYNOPSIS
Offline compatibility check: does every game type and member our plugin DLLs reference still resolve, with the same
signature, in a given SE2 build? Never launches or loads the game. See docs/integration/GAME-COMPAT.md.

.DESCRIPTION
Builds tools/IndustrialFrontier.CompatCheck and runs it. The tool reads the plugin DLLs and the game build's
assemblies as metadata only (System.Reflection.Metadata) and reports, per referenced game assembly, missing types,
missing members, signature mismatches, members or types that are no longer accessible, and inheritance breaks (a
sealed base type, new abstract or interface members, overrides of removed or sealed virtuals).

-GameDir is either the retail Game2 folder (or the SE2 install root) or a metadata-only reference-stub folder, the
layout scripts/Publish-RefStubs.ps1 writes (one stub per GameAssembly plus ref-stubs.json).

Without -Plugin, the script first builds the Player and Dev plugins against -GameDir into the git-ignored
.local/compat-check/<Configuration>/ folder and checks those. Against an installed game it also builds and checks the
test-only Dev LedgerDriver (it builds only against an installed game, never reference stubs).

Our own assemblies beside a checked DLL (IndustrialFrontier.SE2.Plugin and IndustrialFrontier.Core, plus any
-FirstParty names) are first-party: a reference to one resolves there, so the game types its types derive from are
still followed and checked, but its own members are not game members. A referenced first-party DLL that is not beside
the checked DLL fails the check. On update day, check the DLLs built BEFORE the update
instead (pass them with -Plugin), because DLLs freshly built against the new build trivially match it.

Exit code: 0 every reference resolves; 1 at least one break. Bad input (no game build, missing DLL) throws.

.PARAMETER Package
A player package zip (the release zip). Every DLL in it is checked. The package may contain exactly the allow-listed
assemblies, IndustrialFrontier.SE2.Plugin.dll and IndustrialFrontier.Core.dll, at the zip root. Any other DLL or EXE
(by extension or by an MZ header), two entries with the same name, or a missing allow-listed DLL, fails the check
(exit 1) before anything runs: an unchecked assembly in the package would be a false pass. Cannot be combined with
-Plugin.

.PARAMETER SkipIfNoGame
When no SE2 installation is found and -GameDir is not a reference-stub folder, print SKIP and exit 0 (for checks
that also run on hosted runners, which have no game).

.EXAMPLE
pwsh ./scripts/Test-GameCompat.ps1
pwsh ./scripts/Test-GameCompat.ps1 -GameDir '<Steam library>/steamapps/common/SpaceEngineers2/Game2' -Plugin .local/compat-check/Player/IndustrialFrontier.SE2.Plugin.dll
pwsh ./scripts/Test-GameCompat.ps1 -GameDir .local/ref-stubs/26536832 -Plugin old/IndustrialFrontier.SE2.Plugin.dll
pwsh ./scripts/Test-GameCompat.ps1 -GameDir .local/ref-stubs/26536832 -Package IndustrialFrontier-0.1.0-se2-4.0.0.3169.zip
#>
param(
    [string]$GameDir = $env:SE2_GAME2_DIR,
    [string[]]$Plugin,
    [string]$Package,
    [string]$SteamDir,
    [string]$DotNet = 'dotnet',
    # Optional machine-readable report (file names only, no local paths).
    [string]$JsonReport,
    # More first-party assembly names (simple names) besides IndustrialFrontier.SE2.Plugin and IndustrialFrontier.Core.
    [string[]]$FirstParty,
    [switch]$SkipIfNoGame
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'SE2.Common.ps1')
function Invoke-CompatNative([string]$What, [scriptblock]$Command) {
    $output = @(& $Command | ForEach-Object { "$_" })
    if ($LASTEXITCODE -ne 0) { throw "$What failed (exit $LASTEXITCODE): $($output -join [Environment]::NewLine)" }
}

# ---- The game build -------------------------------------------------------------------------------------------
$stubs = $false
if ($GameDir -and (Test-Path -LiteralPath (Join-Path $GameDir 'ref-stubs.json') -PathType Leaf)) {
    $stubs = $true
    $folder = [IO.Path]::GetFullPath($GameDir)
    Write-Host 'Checking against a reference-stub folder.'
} else {
    try {
        $installation = Resolve-SE2Installation -Game2Dir $GameDir -SteamDir $SteamDir
    } catch {
        if ($SkipIfNoGame) {
            Write-Host "SKIP: offline compatibility check (no SE2 installation or reference-stub folder here: $($_.Exception.Message))"
            exit 0
        }
        throw
    }
    $folder = $installation.Game2Dir
    Write-Host "Checking against the SE2 installation, Steam build $($installation.SteamBuildId)."
}

# ---- A packaged zip: only allow-listed assemblies, all of them checked --------------------------------------------
# Runs before the checker is built: an unexpected file fails fast and nothing is extracted to disk.
$packageDir = $null
if ($Package) {
    if (@(@($Plugin) | Where-Object { $_ }).Count -gt 0) { throw '-Package and -Plugin cannot be combined.' }
    if (-not (Test-Path -LiteralPath $Package -PathType Leaf)) { throw "Package not found: $Package" }
    $allowed = @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll')
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $refused = @()
    $found = @()
    $duplicates = @()
    # Two entries with one name: only one of them would be extracted and checked, and the other might be the one loaded.
    $names = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $zip = [IO.Compression.ZipFile]::OpenRead([IO.Path]::GetFullPath($Package))
    try {
        foreach ($entry in $zip.Entries) {
            if (-not $names.Add($entry.FullName.Replace('\', '/'))) { $duplicates += $entry.FullName }
            if ($entry.FullName.EndsWith('/') -and $entry.Length -eq 0) { continue } # a folder entry
            $header = New-Object byte[] 2
            $read = 0
            if ($entry.Length -ge 2) {
                $stream = $entry.Open()
                try { while ($read -lt 2) { $n = $stream.Read($header, $read, 2 - $read); if ($n -le 0) { break }; $read += $n } } finally { $stream.Dispose() }
            }
            $isPe = ($read -eq 2 -and $header[0] -eq 0x4D -and $header[1] -eq 0x5A)
            $isAssemblyName = $entry.FullName -match '\.(dll|exe|winmd|netmodule)$'
            if (-not ($isPe -or $isAssemblyName)) { continue }
            if ($allowed -ccontains $entry.FullName) { $found += $entry.FullName }
            else { $refused += $entry.FullName }
        }
    } finally { $zip.Dispose() }
    $missing = @($allowed | Where-Object { $found -cnotcontains $_ })
    if ($refused.Count -gt 0 -or $missing.Count -gt 0 -or $duplicates.Count -gt 0) {
        foreach ($name in @($duplicates | Select-Object -Unique)) { Write-Host "FAIL: the package contains more than one entry named $name." }
        foreach ($name in $refused) { Write-Host "FAIL: the package contains $name, which is not an allow-listed assembly ($($allowed -join ', ')). It would not be checked." }
        foreach ($name in $missing) { Write-Host "FAIL: the package has no $name at its root." }
        Write-Host 'RESULT: FAIL (the package does not hold exactly the allow-listed assemblies)'
        exit 1
    }
    $packageDir = Join-Path $repo ('.local/compat-check/package-' + [Guid]::NewGuid().ToString('N'))
}

# From here on the extracted package is removed whatever happens (the checker build may fail too).
$code = $null
try {
if ($packageDir) {
    New-Item -ItemType Directory -Path $packageDir -Force | Out-Null
    $zip = [IO.Compression.ZipFile]::OpenRead([IO.Path]::GetFullPath($Package))
    try {
        foreach ($name in $allowed) {
            $entry = $zip.GetEntry($name)
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $packageDir $name))
        }
    } finally { $zip.Dispose() }
    $Plugin = @($allowed | ForEach-Object { Join-Path $packageDir $_ })
}

# ---- The checker ----------------------------------------------------------------------------------------------
$work = Join-Path $repo '.local/compat-check'
$toolDir = Join-Path $work 'tool'
Invoke-CompatNative 'Building the compatibility checker' {
    & $DotNet build (Join-Path $repo 'tools/IndustrialFrontier.CompatCheck/IndustrialFrontier.CompatCheck.csproj') -c Release -nologo -v q -o $toolDir
}
$tool = Join-Path $toolDir 'IndustrialFrontier.CompatCheck.dll'

# ---- The plugin DLLs ------------------------------------------------------------------------------------------
# -File callers pass "a.dll,b.dll" as one string; split it.
$plugins = @(@($Plugin) | Where-Object { $_ } | ForEach-Object { $_ -split ',' } | Where-Object { $_.Trim() } | ForEach-Object { [IO.Path]::GetFullPath($_.Trim()) })
if ($plugins.Count -eq 0) {
    $project = Join-Path $repo 'src/IndustrialFrontier.SE2.Plugin/IndustrialFrontier.SE2.Plugin.csproj'
    foreach ($configuration in @('Player', 'Dev')) {
        $out = Join-Path $work $configuration
        $properties = @("-p:Game2Dir=$folder")
        if ($stubs) { $properties += '-p:IFReferenceStubs=true' }
        Write-Host "Building the $configuration plugin against this game build."
        Invoke-CompatNative "$configuration plugin build" { & $DotNet build $project -c $configuration @properties -o $out --no-incremental -nologo -v q }
        $plugins += (Join-Path $out 'IndustrialFrontier.SE2.Plugin.dll')
    }
    if ($stubs) {
        Write-Host 'Not checking the Dev LedgerDriver: it builds only against an installed game, not reference stubs.'
    } else {
        # Test-only, Dev only. Built next to the Dev plugin, so the plugin and Core it references are beside it. Its
        # project reference rebuilds the Dev plugin into the same folder with the same settings, before the check runs.
        $driver = Join-Path $repo 'src/IndustrialFrontier.SE2.LedgerDriver/IndustrialFrontier.SE2.LedgerDriver.csproj'
        $out = Join-Path $work 'Dev'
        Write-Host 'Building the Dev LedgerDriver against this game build.'
        Invoke-CompatNative 'Dev LedgerDriver build' { & $DotNet build $driver -c Dev "-p:Game2Dir=$folder" -o $out --no-incremental -nologo -v q }
        $plugins += (Join-Path $out 'IndustrialFrontier.SE2.LedgerDriver.dll')
    }
}
foreach ($dll in $plugins) {
    if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) { throw "Plugin DLL not found: $dll" }
}

# ---- Run ------------------------------------------------------------------------------------------------------
$arguments = @($tool, '--game', $folder)
if ($JsonReport) { $arguments += @('--json', [IO.Path]::GetFullPath($JsonReport)) }
foreach ($name in @(@($FirstParty) | Where-Object { $_ } | ForEach-Object { $_ -split ',' } | Where-Object { $_.Trim() })) {
    $arguments += @('--first-party', $name.Trim())
}
$arguments += $plugins
& $DotNet @arguments
$code = $LASTEXITCODE
} finally {
    if ($packageDir) { Remove-Item -LiteralPath $packageDir -Recurse -Force -ErrorAction SilentlyContinue }
}
if ($code -ne 0 -and $code -ne 1) { throw "The compatibility checker could not run (exit $code)." }
exit $code
