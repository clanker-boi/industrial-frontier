# R00.5 phase 6: the launcher's game-version gate (scripts/SE2.LauncherVersion.ps1) against the synthetic Steam layout
# that Test-DevelopmentScripts.ps1 uses: a Steam root, a second library with spaces found through libraryfolders.vdf,
# an appmanifest and a Game2 folder of placeholders. Only VRage.Core.dll is a real (tiny, original) assembly here,
# compiled per case with the game version under test; it is read as metadata and never loaded or run.
# Hosted-safe on PowerShell 5.1 and 7, Windows and Linux. No game, Steam or network needed.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.Common.ps1')
. (Join-Path $repo 'scripts/SE2.LauncherVersion.ps1')
function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw "FAIL: $Message" } }
function Assert-Throws([scriptblock]$Action, [string]$Expected) {
    $failure = $null
    try { & $Action | Out-Null } catch { $failure = $_.Exception.Message }
    Assert-True ($null -ne $failure -and $failure.Contains($Expected)) "Expected failure containing: $Expected; got: $failure"
}

$fixture = Join-Path $repo ('artifacts/script-fixtures/' + [Guid]::NewGuid().ToString('N'))
try {
    # ---- the synthetic Steam layout (same shape as Test-DevelopmentScripts.ps1) ----
    $steam = Join-Path $fixture 'Steam'
    $library = Join-Path $fixture 'Second library with spaces'
    $game = Join-Path $library 'steamapps/common/SE2 fixture'
    $game2 = Join-Path $game 'Game2'
    New-Item -ItemType Directory -Path (Join-Path $steam 'steamapps'), $game2 -Force | Out-Null
    ('"libraryfolders" { "0" { "path" "' + $library.Replace('\', '\\') + '" } }') |
        Set-Content -LiteralPath (Join-Path $steam 'steamapps/libraryfolders.vdf')
    '"AppState" { "appid" "1133870" "installdir" "SE2 fixture" "buildid" "123456" }' |
        Set-Content -LiteralPath (Join-Path $library 'steamapps/appmanifest_1133870.acf')
    'This is a test placeholder, never an executable.' | Set-Content -LiteralPath (Join-Path $game2 'SpaceEngineers2.exe')
    'Synthetic placeholder' | Set-Content -LiteralPath (Join-Path $game2 'Game2.Simulation.dll')
    $installation = Resolve-SE2Installation -Game2Dir '' -SteamDir $steam
    Assert-True ($installation.Game2Dir -eq $game2) 'The synthetic layout must resolve through the secondary library.'

    # Tiny original assemblies whose only content is the version under test.
    $assemblies = Join-Path $fixture 'versions'
    New-Item -ItemType Directory -Path $assemblies | Out-Null
    function New-VersionAssembly([string]$Version) {
        $path = Join-Path $assemblies ($Version + '.dll')
        if (-not (Test-Path -LiteralPath $path)) {
            $name = 'IFLauncherFixture' + $Version.Replace('.', '_')
            Add-Type -OutputAssembly $path -OutputType Library -TypeDefinition (
                "[assembly: System.Reflection.AssemblyVersion(""$Version"")] namespace $name { public static class Marker { } }")
        }
        return $path
    }
    function Set-GameVersion([string]$Version) {
        Copy-Item -LiteralPath (New-VersionAssembly $Version) -Destination (Join-Path $game2 'VRage.Core.dll') -Force
    }

    # ---- build-info.json (the player package's, schema 2) ----
    $info = Join-Path $fixture 'build-info.json'
    function Write-Info([hashtable]$Game, [string]$ModVersion = '0.1.0', [int]$Schema = 2) {
        [ordered]@{
            schemaVersion = $Schema; kind = 'se2-plugin'; flavor = 'player'; modVersion = $ModVersion
            sourceCommit = ('0' * 40); game = $Game; runtime = @{ tfm = 'net9.0' }; ledgerSchema = 2
        } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $info -Encoding utf8
    }
    $released = @{ appId = 1133870; steamBuildId = '26536832'; builtAgainst = '4.0.0.3169'; minimum = '4.0.0.3169'; testedOn = @('4.0.0.3169') }
    Write-Info $released

    # Same build: launch, no prompt.
    Set-GameVersion '4.0.0.3169'
    Assert-True ((Get-IFInstalledGameVersion -Game2Dir $installation.Game2Dir) -eq [version]'4.0.0.3169') 'VRage.Core version read from metadata.'
    $same = Get-IFLaunchDecision -BuildInfoPath $info -Game2Dir $installation.Game2Dir
    Assert-True ($same.Status -ceq 'Tested' -and $same.CanLaunch -and -not $same.RequiresConfirmation) 'Same build launches without a prompt.'

    # Older than the minimum: refuse with the Steam update message.
    Set-GameVersion '4.0.0.3000'
    $old = Get-IFLaunchDecision -BuildInfoPath $info -Game2Dir $installation.Game2Dir
    Assert-True ($old.Status -ceq 'TooOld' -and -not $old.CanLaunch) 'An older game must not launch.'
    Assert-True ($old.Message.StartsWith('Update Space Engineers 2 in Steam.') -and $old.Message.Contains('4.0.0.3169') -and $old.Message.Contains('4.0.0.3000')) "TooOld message: $($old.Message)"

    # Newer, untested: warn, link releases, continue after a keypress; explains the in-game pause and the opt-in.
    Set-GameVersion '4.1.0.3300'
    $new = Get-IFLaunchDecision -BuildInfoPath $info -Game2Dir $installation.Game2Dir
    Assert-True ($new.Status -ceq 'Untested' -and $new.CanLaunch -and $new.RequiresConfirmation) 'A newer game launches after confirmation.'
    foreach ($text in @('Space Engineers 2 was updated (4.1.0.3300).', 'tested on 4.0.0.3169', 'Ledger commands stay paused',
            '"Allow on untested build"', 'world data is preserved', 'https://github.com/clanker-boi/industrial-frontier/releases')) {
        Assert-True ($new.Message.Contains($text)) "Untested message lacks '$text': $($new.Message)"
    }

    # A build listed in testedOn but newer than builtAgainst is tested; one between tested builds is not.
    Write-Info @{ builtAgainst = '4.0.0.3169'; minimum = '4.0.0.3169'; testedOn = @('4.0.0.3169', '4.0.1.3200') } -ModVersion '0.1.1'
    Set-GameVersion '4.0.1.3200'
    Assert-True ((Get-IFLaunchDecision -BuildInfoPath $info -Game2Dir $game2).Status -ceq 'Tested') 'A listed tested build is Tested.'
    Set-GameVersion '4.0.0.3180'
    $between = Get-IFLaunchDecision -BuildInfoPath $info -Game2Dir $game2
    Assert-True ($between.Status -ceq 'Untested' -and $between.Message.StartsWith('Space Engineers 2 4.0.0.3180 is not a tested build.')) "Between tested builds: $($between.Message)"
    Write-Info $released

    # Unreadable or missing VRage.Core: Unknown, launch only after confirmation; never a guessed version.
    'Synthetic unmanaged placeholder' | Set-Content -LiteralPath (Join-Path $game2 'VRage.Core.dll')
    $unknown = Get-IFLaunchDecision -BuildInfoPath $info -Game2Dir $game2
    Assert-True ($unknown.Status -ceq 'Unknown' -and $unknown.CanLaunch -and $unknown.RequiresConfirmation -and $null -eq $unknown.GameVersion) 'Unreadable VRage.Core is Unknown.'
    Remove-Item -LiteralPath (Join-Path $game2 'VRage.Core.dll')
    Assert-True ((Get-IFLaunchDecision -BuildInfoPath $info -Game2Dir $game2).Status -ceq 'Unknown') 'Missing VRage.Core is Unknown.'

    # Invalid package descriptions are refused before any version decision.
    $bad = 'build-info.json is missing or invalid'
    Assert-Throws { Read-IFBuildInfo -Path (Join-Path $fixture 'absent.json') } $bad
    'not json' | Set-Content -LiteralPath $info
    Assert-Throws { Read-IFBuildInfo -Path $info } $bad
    Write-Info $released -Schema 1
    Assert-Throws { Read-IFBuildInfo -Path $info } $bad
    Write-Info $released -ModVersion '1.0'
    Assert-Throws { Read-IFBuildInfo -Path $info } $bad
    foreach ($broken in @(
            @{ builtAgainst = '4.0.0.3169'; testedOn = @('4.0.0.3169') },
            @{ builtAgainst = '4.0'; minimum = '4.0.0.3169'; testedOn = @('4.0.0.3169') },
            @{ builtAgainst = '4.0.0.3169'; minimum = '4.0.0.3169'; testedOn = @() },
            @{ builtAgainst = '4.0.0.3169'; minimum = '4.0.0.3169'; testedOn = @('latest') },
            @{ builtAgainst = '4.0.0.3169'; minimum = '4.0.0.3200'; testedOn = @('4.0.0.3169') },
            @{ builtAgainst = '4.0.0.3169'; minimum = '4.0.0.3169'; testedOn = @('4.0.0.3000') })) {
        Write-Info $broken
        Assert-Throws { Read-IFBuildInfo -Path $info } $bad
    }

    # The gate only reads: no file in the layout changed, and nothing was written next to the game.
    Write-Info $released
    Set-GameVersion '4.0.0.3169'
    $before = @(Get-ChildItem -LiteralPath $game -Recurse -File | ForEach-Object { $_.FullName + '|' + $_.Length + '|' + $_.LastWriteTimeUtc.Ticks }) -join ';'
    Get-IFLaunchDecision -BuildInfoPath $info -Game2Dir $game2 | Out-Null
    $after = @(Get-ChildItem -LiteralPath $game -Recurse -File | ForEach-Object { $_.FullName + '|' + $_.Length + '|' + $_.LastWriteTimeUtc.Ticks }) -join ';'
    Assert-True ($before -ceq $after) 'The version gate must not write into the game folder.'

    # The module stays self-contained for the player zip: no dot-sourcing, no game launch, no network call.
    $text = Get-Content -LiteralPath (Join-Path $repo 'scripts/SE2.LauncherVersion.ps1') -Raw
    Assert-True ($text -notmatch '(?m)^\s*\.\s' -and $text -notmatch 'Start-Process|applaunch|Invoke-WebRequest|Invoke-RestMethod|LoadFrom|LoadFile|Assembly\]::Load') 'SE2.LauncherVersion.ps1 must only read.'
} finally {
    if (Test-Path -LiteralPath $fixture) { Remove-Item -LiteralPath $fixture -Recurse -Force }
}
Write-Host 'PASS: launcher version gate (Tested, TooOld, Untested, Unknown, invalid build-info) on the synthetic Steam layout.'
