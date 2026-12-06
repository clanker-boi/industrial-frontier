# Industrial Frontier player launcher. Started by launch.cmd (double-click); PowerShell 5.1 and 7.
#
# Finds Space Engineers 2 through Steam, checks the installed game build against build-info.json, then starts the
# game through Steam with this folder's plugin:
#     steam.exe -applaunch 1133870 "-plugins:<this folder>\IndustrialFrontier.SE2.Plugin.dll"
# It starts the game through Steam, not the game EXE directly, because a direct EXE start can restart through Steam
# without the -plugins: argument (docs/integration/SE2.md).
#
# It never changes Steam, the game, your saves, PATH or the registry, and it writes no files. It remembers nothing
# between runs.
#
#   -SteamDir <folder>   The folder that contains steam.exe, if Steam is not found automatically.
#   -WhatIf              Check everything and print the Steam command, but do not start anything.
#   -PassThru            Also output the decision as an object (for scripts and tests).
#
# Exit codes: 0 started (or -WhatIf passed), 1 error, 2 game too old, 3 cancelled.
#
# The Steam and library discovery is adapted from Keen Software House's PrototypeEngineers toolkit
# (https://github.com/KeenSoftwareHouse/Se2PrototypeHubandSkill, prototype-engineers/scripts/find-game.ps1 and
# templates/launch.ps1), MIT licence, Copyright (c) 2026 Keen Software House s.r.o. See NOTICE.txt.
param(
    [string]$SteamDir,
    [switch]$WhatIf,
    [switch]$PassThru
)
$ErrorActionPreference = 'Stop'

# ---- BEGIN copy of scripts/SE2.LauncherVersion.ps1 (kept identical by tests/scripts/Test-ReleaseTooling.ps1) ----
# R00.5 phase 6: the player launcher's game-version gate. PowerShell 5.1 and 7. Self-contained (no other repo
# script), so phase 7 can ship it beside Launch-IndustrialFrontier.ps1 in the player zip.
#
# Reads the package's build-info.json (schemaVersion 2, see docs/releases/R00.5-INSTALLABLE.md) and the installed
# game's VRage.Core.dll assembly VERSION from its metadata. Never loads or executes a game assembly, never writes
# anything and never starts the game: the launcher acts on the returned decision.
#
#   TooOld    game older than game.minimum   -> do not launch: "Update Space Engineers 2 in Steam".
#   Tested    game listed in game.testedOn    -> launch.
#   Untested  any other readable game build   -> warn, link the releases page, launch after a keypress.
#   Unknown   VRage.Core version unreadable   -> warn and launch after a keypress.
# On Untested or Unknown the plugin itself pauses ledger commands in game (owner decision Q3) until the player turns
# on "Allow on untested build"; the launcher only explains that.
Set-StrictMode -Version Latest

$script:IFReleasesUrl = 'https://github.com/clanker-boi/industrial-frontier/releases'

function ConvertTo-IFGameVersion {
    param([AllowNull()][object]$Text)
    if ($null -eq $Text -or $Text -isnot [string]) { return $null }
    if ($Text -notmatch '^\d{1,9}\.\d{1,9}\.\d{1,9}\.\d{1,9}$') { return $null }
    return [version]$Text
}

function Get-IFInstalledGameVersion {
    param([Parameter(Mandatory)][string]$Game2Dir)
    $file = Join-Path $Game2Dir 'VRage.Core.dll'
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { return $null }
    try { return [Reflection.AssemblyName]::GetAssemblyName($file).Version }
    catch { return $null } # not a managed assembly or unreadable: Unknown, never a guess
}

function Read-IFBuildInfo {
    param([Parameter(Mandatory)][string]$Path)
    $invalid = 'build-info.json is missing or invalid. Download the release zip again.'
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw $invalid }
    try { $info = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json } catch { throw $invalid }
    if ($null -eq $info) { throw $invalid }
    $names = @($info.PSObject.Properties | ForEach-Object { $_.Name })
    foreach ($required in @('schemaVersion', 'kind', 'modVersion', 'game')) { if ($names -notcontains $required) { throw $invalid } }
    if ($info.schemaVersion -ne 2 -or $info.kind -ne 'se2-plugin' -or $info.modVersion -isnot [string] -or $info.modVersion -notmatch '^0\.\d+\.\d+$') {
        throw $invalid
    }
    $gameNames = @($info.game.PSObject.Properties | ForEach-Object { $_.Name })
    foreach ($required in @('builtAgainst', 'minimum', 'testedOn')) { if ($gameNames -notcontains $required) { throw $invalid } }
    $built = ConvertTo-IFGameVersion $info.game.builtAgainst
    $minimum = ConvertTo-IFGameVersion $info.game.minimum
    $tested = @(@($info.game.testedOn) | ForEach-Object { ConvertTo-IFGameVersion $_ })
    if ($null -eq $built -or $null -eq $minimum -or $tested.Count -eq 0 -or @($tested | Where-Object { $null -eq $_ }).Count -gt 0) {
        throw $invalid
    }
    if ($minimum -gt $built -or @($tested | Where-Object { $_ -lt $minimum }).Count -gt 0) { throw $invalid }
    return [pscustomobject]@{
        ModVersion = [string]$info.modVersion
        BuiltAgainst = $built
        Minimum = $minimum
        TestedOn = @($tested | Sort-Object -Unique)
    }
}

function Test-IFGameCompatibility {
    param([Parameter(Mandatory)]$BuildInfo, [AllowNull()][version]$GameVersion)
    $mod = $BuildInfo.ModVersion
    $tested = ($BuildInfo.TestedOn | ForEach-Object { $_.ToString() }) -join ', '
    $paused = 'Ledger commands stay paused in game until a compatible version is installed, unless you turn on "Allow on untested build" in the panel''s Settings. Your world data is preserved.'
    $releases = "Check for a newer Industrial Frontier at $script:IFReleasesUrl"
    if ($null -eq $GameVersion -or $GameVersion.Revision -lt 0) {
        $status = 'Unknown'
        $message = "Could not read the Space Engineers 2 version. Industrial Frontier $mod was tested on $tested. $paused"
    } elseif ($GameVersion -lt $BuildInfo.Minimum) {
        $status = 'TooOld'
        $message = "Update Space Engineers 2 in Steam. Industrial Frontier $mod needs game build $($BuildInfo.Minimum) or newer; this PC has $GameVersion."
    } elseif (@($BuildInfo.TestedOn | Where-Object { $_ -eq $GameVersion }).Count -gt 0) {
        $status = 'Tested'
        $message = "Space Engineers 2 $GameVersion is a tested build for Industrial Frontier $mod."
    } else {
        $status = 'Untested'
        $what = $(if ($GameVersion -gt ($BuildInfo.TestedOn | Measure-Object -Maximum).Maximum) { "Space Engineers 2 was updated ($GameVersion)." }
            else { "Space Engineers 2 $GameVersion is not a tested build." })
        $message = "$what Industrial Frontier $mod was tested on $tested. $paused $releases"
    }
    return [pscustomobject]@{
        Status = $status
        CanLaunch = $status -ne 'TooOld'
        RequiresConfirmation = $status -in @('Untested', 'Unknown')
        GameVersion = $(if ($null -eq $GameVersion) { $null } else { $GameVersion.ToString() })
        Minimum = $BuildInfo.Minimum.ToString()
        TestedOn = @($BuildInfo.TestedOn | ForEach-Object { $_.ToString() })
        Message = $message
    }
}

function Get-IFLaunchDecision {
    param([Parameter(Mandatory)][string]$BuildInfoPath, [Parameter(Mandatory)][string]$Game2Dir)
    $info = Read-IFBuildInfo -Path $BuildInfoPath
    return Test-IFGameCompatibility -BuildInfo $info -GameVersion (Get-IFInstalledGameVersion -Game2Dir $Game2Dir)
}
# ---- END copy of scripts/SE2.LauncherVersion.ps1 ----

# ---- Steam and game discovery ----------------------------------------------------------------------------------
$script:IFAppId = '1133870'

function Test-IFSteamRoot([string]$Dir) {
    return [bool]($Dir -and (Test-Path -LiteralPath (Join-Path $Dir 'steamapps') -PathType Container))
}

function Find-IFSteamRoot([string]$SteamDir) {
    if ($SteamDir) {
        $SteamDir = $SteamDir.Trim().Trim('"').TrimEnd('\', '/')
        if (-not (Test-IFSteamRoot $SteamDir)) { throw "Steam not found: '$SteamDir' has no steamapps folder. Pass the folder that contains steam.exe." }
        return [IO.Path]::GetFullPath($SteamDir)
    }
    $candidates = @()
    if ($env:OS -eq 'Windows_NT') {
        foreach ($key in @('HKCU:\Software\Valve\Steam', 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam')) {
            $entry = Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue
            if (-not $entry) { continue }
            foreach ($property in @('SteamPath', 'InstallPath')) {
                if ($entry.PSObject.Properties[$property] -and $entry.$property) { $candidates += ([string]$entry.$property).Replace('/', '\') }
            }
        }
        foreach ($root in @([Environment]::GetEnvironmentVariable('ProgramFiles(x86)'), $env:ProgramFiles)) {
            if ($root) { $candidates += (Join-Path $root 'Steam') }
        }
    }
    $found = @($candidates | Where-Object { Test-IFSteamRoot $_ } | Select-Object -First 1)
    if ($found.Count -eq 0) {
        throw 'Steam not found in the registry or its default folders. Run launch.cmd from a command prompt with -SteamDir "<folder that contains steam.exe>".'
    }
    return [IO.Path]::GetFullPath($found[0])
}

# Returns the Game2 folder of Space Engineers 2 in any Steam library, from the app manifest's installdir.
function Find-IFGame2Dir([string]$SteamRoot) {
    $libraries = @($SteamRoot)
    foreach ($vdfName in @('steamapps/libraryfolders.vdf', 'config/libraryfolders.vdf')) {
        $vdf = Join-Path $SteamRoot $vdfName
        if (-not (Test-Path -LiteralPath $vdf -PathType Leaf)) { continue }
        foreach ($match in [regex]::Matches((Get-Content -LiteralPath $vdf -Raw), '"path"\s+"([^"]+)"')) {
            $libraries += $match.Groups[1].Value.Replace('\\', '\')
        }
    }
    foreach ($library in @($libraries | Select-Object -Unique)) {
        $manifest = Join-Path $library "steamapps/appmanifest_$($script:IFAppId).acf"
        if (-not (Test-Path -LiteralPath $manifest -PathType Leaf)) { continue }
        $text = Get-Content -LiteralPath $manifest -Raw
        $installDir = 'SpaceEngineers2'
        $match = [regex]::Match($text, '"installdir"\s+"([^"]+)"')
        if ($match.Success) { $installDir = $match.Groups[1].Value }
        if ([IO.Path]::IsPathRooted($installDir) -or $installDir -match '(^|[\\/])\.\.([\\/]|$)') { continue }
        $root = Join-Path (Join-Path $library 'steamapps/common') $installDir
        foreach ($dir in @((Join-Path $root 'Game2'), $root)) {
            if ((Test-Path -LiteralPath (Join-Path $dir 'SpaceEngineers2.exe') -PathType Leaf) -and
                (Test-Path -LiteralPath (Join-Path $dir 'Game2.Simulation.dll') -PathType Leaf)) {
                return [IO.Path]::GetFullPath($dir)
            }
        }
    }
    throw "Space Engineers 2 is not installed in any library of the Steam at $SteamRoot. Install it in Steam (app $($script:IFAppId)), or pass -SteamDir for the right Steam."
}

# ---- Launcher ----------------------------------------------------------------------------------------------------
function Write-IFResult([string]$Status, [int]$Code, [hashtable]$Extra) {
    if ($PassThru) {
        $result = [ordered]@{ Status = $Status; ExitCode = $Code; WhatIf = [bool]$WhatIf }
        foreach ($key in $Extra.Keys) { $result[$key] = $Extra[$key] }
        [pscustomobject]$result
    }
}

$here = $PSScriptRoot
$plugin = Join-Path $here 'IndustrialFrontier.SE2.Plugin.dll'
try {
    Write-Host 'Industrial Frontier launcher'
    foreach ($needed in @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll', 'build-info.json')) {
        if (-not (Test-Path -LiteralPath (Join-Path $here $needed) -PathType Leaf)) {
            throw "$needed is not next to this script. Unzip the whole release zip into one folder and run launch.cmd from there."
        }
    }
    if ($env:OS -eq 'Windows_NT' -and (Get-Item -LiteralPath $plugin -Stream 'Zone.Identifier' -ErrorAction SilentlyContinue)) {
        Write-Warning 'Windows marked these files as downloaded from the internet. If the game log says "Plugin NOT loaded", right-click the zip, choose Properties, tick Unblock, and unzip it again.'
    }
    $steamRoot = Find-IFSteamRoot $SteamDir
    $steamExe = Join-Path $steamRoot 'steam.exe'
    if (-not (Test-Path -LiteralPath $steamExe -PathType Leaf)) { throw "steam.exe is not in $steamRoot. Pass -SteamDir for the folder that contains steam.exe." }
    $game2 = Find-IFGame2Dir $steamRoot
    $decision = Get-IFLaunchDecision -BuildInfoPath (Join-Path $here 'build-info.json') -Game2Dir $game2
    $arguments = @('-applaunch', $script:IFAppId, ('"-plugins:' + $plugin + '"'))
    $details = @{ GameVersion = $decision.GameVersion; Minimum = $decision.Minimum; TestedOn = $decision.TestedOn; Message = $decision.Message
        SteamExe = $steamExe; Arguments = $arguments; Plugin = $plugin; Confirmed = $false; Started = $false }

    Write-Host "Game:   $game2 ($(if ($decision.GameVersion) { $decision.GameVersion } else { 'version unknown' }))"
    Write-Host "Plugin: $plugin"
    if (-not $decision.CanLaunch) {
        Write-Host ''
        Write-Host $decision.Message -ForegroundColor Red
        Write-IFResult $decision.Status 2 $details
        exit 2
    }
    if ($decision.RequiresConfirmation) {
        Write-Host ''
        Write-Host $decision.Message -ForegroundColor Yellow
        if ($WhatIf) {
            Write-Host 'What if: would ask before starting the game.'
        } else {
            $answer = Read-Host 'Press Enter to start the game anyway, or type N and press Enter to cancel'
            if ($answer -match '^\s*[Nn]') {
                Write-Host 'Cancelled. Nothing was started.'
                Write-IFResult $decision.Status 3 $details
                exit 3
            }
            $details.Confirmed = $true
        }
    } else {
        Write-Host $decision.Message
    }
    Write-Host 'Logs:   %APPDATA%\SpaceEngineers2\Temp\Logs\ (look for "Plugin NOT loaded" if nothing happens)'
    if ($WhatIf) {
        Write-Host "What if: `"$steamExe`" $($arguments -join ' ')"
        Write-IFResult $decision.Status 0 $details
        exit 0
    }
    Start-Process -FilePath $steamExe -ArgumentList ($arguments -join ' ')
    $details.Started = $true
    Write-Host 'Starting Space Engineers 2 through Steam with Industrial Frontier.'
    Write-IFResult $decision.Status 0 $details
    exit 0
} catch {
    Write-Host ''
    Write-Host "Industrial Frontier could not start the game: $($_.Exception.Message)" -ForegroundColor Red
    Write-IFResult 'Error' 1 @{ Message = $_.Exception.Message; Started = $false }
    exit 1
}
