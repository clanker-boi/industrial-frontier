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
