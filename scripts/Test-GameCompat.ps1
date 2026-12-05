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
.local/compat-check/<Configuration>/ folder and checks those. On update day, check the DLLs built BEFORE the update
instead (pass them with -Plugin), because DLLs freshly built against the new build trivially match it.

Exit code: 0 every reference resolves; 1 at least one break. Bad input (no game build, missing DLL) throws.

.PARAMETER SkipIfNoGame
When no SE2 installation is found and -GameDir is not a reference-stub folder, print SKIP and exit 0 (for checks
that also run on hosted runners, which have no game).

.EXAMPLE
pwsh ./scripts/Test-GameCompat.ps1
pwsh ./scripts/Test-GameCompat.ps1 -GameDir '<Steam library>/steamapps/common/SpaceEngineers2/Game2' -Plugin .local/compat-check/Player/IndustrialFrontier.SE2.Plugin.dll
pwsh ./scripts/Test-GameCompat.ps1 -GameDir .local/ref-stubs/26536832 -Plugin old/IndustrialFrontier.SE2.Plugin.dll
#>
param(
    [string]$GameDir = $env:SE2_GAME2_DIR,
    [string[]]$Plugin,
    [string]$SteamDir,
    [string]$DotNet = 'dotnet',
    # Optional machine-readable report (file names only, no local paths).
    [string]$JsonReport,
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
}
foreach ($dll in $plugins) {
    if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) { throw "Plugin DLL not found: $dll" }
}

# ---- Run ------------------------------------------------------------------------------------------------------
$arguments = @($tool, '--game', $folder)
if ($JsonReport) { $arguments += @('--json', [IO.Path]::GetFullPath($JsonReport)) }
$arguments += $plugins
& $DotNet @arguments
$code = $LASTEXITCODE
if ($code -ne 0 -and $code -ne 1) { throw "The compatibility checker could not run (exit $code)." }
exit $code
