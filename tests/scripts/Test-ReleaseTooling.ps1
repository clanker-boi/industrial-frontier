# R00.5 phase 7: release tooling checks. Hosted-safe on PowerShell 5.1 and 7, Windows and Linux; needs the .NET SDK
# (for the doubles-compiled Player DLL and the metadata reader), never a game file, Steam or the network.
#
#   1. Player docs and launcher files in packaging/player: present, ASCII, CRLF, the README sections the plan
#      requires (install, Steam Launch Options, per-world opt-in warning, uninstall and the mod-removal caveat,
#      privacy "never included" list, bug reports), NOTICE (MIT, Keen's toolkit attribution, "SE2 is Keen's"),
#      and no local path, user name, SteamID or secret.
#   2. Launcher gate wiring: Launch-IndustrialFrontier.ps1 carries scripts/SE2.LauncherVersion.ps1 verbatim, and,
#      run with -WhatIf against a synthetic Steam layout, gives TooOld (exit 2, nothing started), Tested, Untested
#      (asks first) and Unknown, with the Steam command steam.exe -applaunch 1133870 "-plugins:<dll>". It starts
#      only steam.exe and writes nothing.
#   3. Zip layout: the shared packaging (scripts/SE2.ReleaseBuild.ps1) used by Build-IFRelease.ps1 and
#      Publish-IFRelease.ps1, on the doubles-compiled Player DLL, gives exactly the plan's package and passes
#      Test-PlayerPackage.ps1; -Release follows the plugin's phase 4 readiness marker (refused without it).
#   4. Release scripts: both routes share the packaging and the readiness guard; Publish-IFRelease.ps1 only ever
#      creates a --draft --verify-tag release, and never in -WhatIf.
#   5. release-verify.yml and ci.yml: triggers, pinned actions, no secrets or release writes, the -Release package
#      check and the sourceCommit check, with negative self-tests; ci.yml runs on v* tags.
#   6. Reproducible zip: the package zip is byte-identical across builds of the same inputs at different simulated
#      clock times (file times re-stamped, files created in another order), entries in ordinal order, stored, at the
#      source commit's time, no attributes; the zip writer and the build-info JSON writer give golden bytes, so
#      PowerShell 5.1 and 7 on Windows and Linux all agree; LICENSE is pinned to CRLF.
param([string]$DotNet = 'dotnet')
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
# The fixtures use the source's own mod version, so a version bump needs no test edit.
$fixtureModVersion = ([xml](Get-Content -LiteralPath (Join-Path $repo 'src/IndustrialFrontier.SE2.Plugin/PluginVersion.props') -Raw)).Project.PropertyGroup.IFModVersion
. (Join-Path $repo 'scripts/SE2.ReleaseBuild.ps1')
function AssertTrue([bool]$ok, [string]$why) { if (-not $ok) { throw "FAIL: $why" } }
function Read-Text([string]$Path) { return [IO.File]::ReadAllText($Path) }
function Set-FileTimes([string]$Path, [DateTime]$Utc) {
    [IO.File]::SetCreationTimeUtc($Path, $Utc); [IO.File]::SetLastWriteTimeUtc($Path, $Utc); [IO.File]::SetLastAccessTimeUtc($Path, $Utc)
}
# The central directory records of a zip, read from its bytes (end of central directory without a comment).
function Read-ZipCentralDirectory([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $end = $bytes.Length - 22
    AssertTrue ($end -ge 0 -and [BitConverter]::ToUInt32($bytes, $end) -eq 0x06054b50) "$Path must end with an end-of-central-directory record and no comment."
    $count = [BitConverter]::ToUInt16($bytes, $end + 10)
    $at = [int][BitConverter]::ToUInt32($bytes, $end + 16)
    $records = @()
    for ($i = 0; $i -lt $count; $i++) {
        AssertTrue ([BitConverter]::ToUInt32($bytes, $at) -eq 0x02014b50) "$Path central directory record $i has a bad signature."
        $nameLength = [BitConverter]::ToUInt16($bytes, $at + 28); $extraLength = [BitConverter]::ToUInt16($bytes, $at + 30); $commentLength = [BitConverter]::ToUInt16($bytes, $at + 32)
        $records += [pscustomobject]@{
            Name = [Text.Encoding]::ASCII.GetString($bytes, $at + 46, $nameLength)
            MadeBy = [BitConverter]::ToUInt16($bytes, $at + 4); Needed = [BitConverter]::ToUInt16($bytes, $at + 6)
            Flags = [BitConverter]::ToUInt16($bytes, $at + 8); Method = [BitConverter]::ToUInt16($bytes, $at + 10)
            Time = [BitConverter]::ToUInt16($bytes, $at + 12); Date = [BitConverter]::ToUInt16($bytes, $at + 14)
            CompressedSize = [BitConverter]::ToUInt32($bytes, $at + 20); Size = [BitConverter]::ToUInt32($bytes, $at + 24)
            ExtraLength = $extraLength; CommentLength = $commentLength
            InternalAttributes = [BitConverter]::ToUInt16($bytes, $at + 36); ExternalAttributes = [BitConverter]::ToUInt32($bytes, $at + 38)
        }
        $at += 46 + $nameLength + $extraLength + $commentLength
    }
    return $records
}
function Assert-ReproducibleRecord($Record, $Dos) {
    $n = $Record.Name
    AssertTrue ($Record.MadeBy -eq 20 -and $Record.Needed -eq 10 -and $Record.Flags -eq 0) "Zip entry $n must record version made by 20, needed 10 and flags 0; got $($Record.MadeBy), $($Record.Needed), $($Record.Flags)."
    AssertTrue ($Record.Method -eq 0 -and $Record.CompressedSize -eq $Record.Size) "Zip entry $n must be stored (method 0, no compression); got method $($Record.Method)."
    AssertTrue ($Record.Time -eq $Dos.Time -and $Record.Date -eq $Dos.Date) "Zip entry $n must carry the source commit time (DOS $($Dos.Date)/$($Dos.Time)); got $($Record.Date)/$($Record.Time)."
    AssertTrue ($Record.InternalAttributes -eq 0 -and $Record.ExternalAttributes -eq 0) "Zip entry $n must have no attributes; got internal $($Record.InternalAttributes), external $($Record.ExternalAttributes)."
    AssertTrue ($Record.ExtraLength -eq 0 -and $Record.CommentLength -eq 0) "Zip entry $n must have no extra field and no comment."
}
$player = Join-Path $repo 'packaging/player'

# ---- 1. Player docs and launcher files ---------------------------------------------------------------------------
$expected = @('Launch-IndustrialFrontier.ps1', 'NOTICE.txt', 'README.txt', 'launch.cmd')
$present = @(Get-ChildItem -LiteralPath $player -File | ForEach-Object { $_.Name } | Sort-Object)
AssertTrue ((($present | Sort-Object) -join ',') -ceq (($expected | Sort-Object) -join ',')) "packaging/player must hold exactly $($expected -join ', '); found $($present -join ', ')."
AssertTrue ((Read-Text (Join-Path $repo '.gitattributes')) -match '(?m)^packaging/player/\* text eol=crlf\s*$') '.gitattributes must pin packaging/player to CRLF, so every checkout builds the same zip.'
foreach ($name in $expected) {
    $bytes = [IO.File]::ReadAllBytes((Join-Path $player $name))
    AssertTrue (@($bytes | Where-Object { $_ -gt 127 }).Count -eq 0) "$name must be ASCII (PowerShell 5.1 reads BOM-less files as ANSI)."
    $text = [Text.Encoding]::ASCII.GetString($bytes)
    AssertTrue (($text -replace "`r`n", '') -notmatch "`n") "$name must use CRLF line endings."
    $violations = @(Get-IFTextViolations $name $text)
    AssertTrue ($violations.Count -eq 0) "$name has text violations: $($violations -join '; ')"
}
$readme = Read-Text (Join-Path $player 'README.txt')
$readmeNeeds = [ordered]@{
    'install section' = 'INSTALL'
    'launch.cmd route' = 'double-click launch.cmd'
    'Steam Launch Options alternative' = 'Launch Options'
    'quoted placeholder plugin path' = '"-plugins:C:\Users\<you>\Documents\IndustrialFrontier\0.2.0\IndustrialFrontier.SE2.Plugin.dll"'
    'per-world opt-in section' = 'PER-WORLD OPT-IN'
    'opt-in lock-in warning' = 'NEEDS the mod to load'
    'backup advice' = 'Save As'
    'uninstall section' = 'UNINSTALL'
    'mod data folder' = '%APPDATA%\SpaceEngineers2\IndustrialFrontier\'
    'mod-removal caveat' = 'Mod-removal caveat'
    'load failure wording' = 'Loading Failed'
    'privacy section' = 'PRIVACY'
    'never-included list' = 'Never included: saves, screenshots, full game logs, Steam IDs, other plugins'
    'no upload' = 'uploads nothing'
    'bug reports section' = 'BUG REPORTS'
    'issues link' = 'https://github.com/clanker-boi/industrial-frontier/issues'
    'troubleshooting' = 'Plugin NOT loaded'
    'no game files' = 'contains no game files'
    'Frontier Exchange section (v0.2.0)' = 'FRONTIER EXCHANGE (EXPERIMENTAL)'
    'simulated credits warning' = 'simulated credits'
    'exchange off by default' = 'Off by default'
}
foreach ($entry in $readmeNeeds.GetEnumerator()) { AssertTrue ($readme.Contains($entry.Value)) "README.txt lacks the $($entry.Key): '$($entry.Value)'." }
# The README quotes the panel's own button labels, so a rename in the plugin (as in PR #62) must reach it.
$panelView = Read-Text (Join-Path $repo 'src/IndustrialFrontier.SE2.Plugin/LedgerPanelView.cs')
foreach ($label in @('EnableLabel', 'EnableConfirmLabel', 'ExchangeTradingOption')) {
    AssertTrue ($panelView -match "public const string $label = ""([^""]+)"";") "LedgerPanelView.cs must define $label."
    $text = $Matches[1]
    AssertTrue (($readme -replace '\r?\n', ' ').Contains('"' + $text + '"')) "README.txt must quote the panel's $label '$text'."
}
$notice = Read-Text (Join-Path $player 'NOTICE.txt')
foreach ($text in @('MIT licence', 'LICENSE.txt', 'Space Engineers 2 is Keen''s', 'Keen Software House s.r.o.', 'contains NO game files',
        'https://github.com/KeenSoftwareHouse/Se2PrototypeHubandSkill', 'Copyright (c) 2026 Keen Software House s.r.o.', 'Permission is hereby granted')) {
    AssertTrue ($notice.Contains($text)) "NOTICE.txt lacks '$text'."
}
$cmd = Read-Text (Join-Path $player 'launch.cmd')
AssertTrue ($cmd -match '(?m)^powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Launch-IndustrialFrontier\.ps1" %\*\r?$') 'launch.cmd must run Launch-IndustrialFrontier.ps1 next to itself with -NoProfile -ExecutionPolicy Bypass and pass its arguments.'
AssertTrue ($cmd -match 'if not "%IF_EXIT%"=="0" pause' -and $cmd -match 'exit /b %IF_EXIT%') 'launch.cmd must pause on failure and return the launcher exit code.'
Write-Host 'PASS: player docs (README sections, NOTICE attribution, launch.cmd wiring; ASCII, CRLF, no local paths or names).'

# ---- 2. Launcher gate wiring -------------------------------------------------------------------------------------
$launcherPath = Join-Path $player 'Launch-IndustrialFrontier.ps1'
$launcher = Read-Text $launcherPath
$begin = '# ---- BEGIN copy of scripts/SE2.LauncherVersion.ps1 (kept identical by tests/scripts/Test-ReleaseTooling.ps1) ----'
$end = '# ---- END copy of scripts/SE2.LauncherVersion.ps1 ----'
$b = $launcher.IndexOf($begin); $e = $launcher.IndexOf($end)
AssertTrue ($b -ge 0 -and $e -gt $b) 'Launch-IndustrialFrontier.ps1 must carry the SE2.LauncherVersion.ps1 block between its markers.'
$embedded = $launcher.Substring($b + $begin.Length, $e - $b - $begin.Length).Replace("`r`n", "`n").Trim()
$gate = (Read-Text (Join-Path $repo 'scripts/SE2.LauncherVersion.ps1')).Replace("`r`n", "`n").Trim()
AssertTrue ($embedded -ceq $gate) 'The launcher''s copy of scripts/SE2.LauncherVersion.ps1 differs from the script. Paste the current script between the markers.'
$tokens = $null; $parseErrors = $null
$ast = [Management.Automation.Language.Parser]::ParseInput($launcher, [ref]$tokens, [ref]$parseErrors)
AssertTrue ($parseErrors.Count -eq 0) "Launch-IndustrialFrontier.ps1 does not parse: $($parseErrors | ForEach-Object { $_.Message })"
$commands = @($ast.FindAll({ param($n) $n -is [Management.Automation.Language.CommandAst] }, $true) | ForEach-Object { $_.GetCommandName() } | Where-Object { $_ })
$starts = @($ast.FindAll({ param($n) $n -is [Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'Start-Process' }, $true))
AssertTrue ($starts.Count -eq 1 -and $starts[0].Extent.Text -match '^Start-Process -FilePath \$steamExe ') 'The launcher must start exactly one process: steam.exe.'
$writers = @($commands | Where-Object { $_ -match '^(Set-Content|Add-Content|Out-File|New-Item|Remove-Item|Copy-Item|Move-Item|Set-ItemProperty|New-ItemProperty|Remove-ItemProperty|Unblock-File|reg|setx)$' })
AssertTrue ($writers.Count -eq 0) "The launcher must write nothing; it calls $($writers -join ', ')."
AssertTrue ($launcher -notmatch 'SpaceEngineers2\.exe"?\s*-' -and $launcher -match "'-applaunch', \`$script:IFAppId") 'The launcher must start the game through steam.exe -applaunch, not the game EXE.'

$fixture = Join-Path $repo ('artifacts/script-fixtures/' + [Guid]::NewGuid().ToString('N'))
try {
    $steam = Join-Path $fixture 'Steam'
    $library = Join-Path $fixture 'Second library with spaces'
    $game2 = Join-Path $library 'steamapps/common/SE2 fixture/Game2'
    $package = Join-Path $fixture 'IF package with spaces'
    New-Item -ItemType Directory -Path (Join-Path $steam 'steamapps'), $game2, $package -Force | Out-Null
    'Synthetic placeholder, never an executable.' | Set-Content -LiteralPath (Join-Path $steam 'steam.exe')
    ('"libraryfolders" { "0" { "path" "' + $library.Replace('\', '\\') + '" } }') | Set-Content -LiteralPath (Join-Path $steam 'steamapps/libraryfolders.vdf')
    '"AppState" { "appid" "1133870" "installdir" "SE2 fixture" "buildid" "123456" }' | Set-Content -LiteralPath (Join-Path $library 'steamapps/appmanifest_1133870.acf')
    'Synthetic placeholder, never an executable.' | Set-Content -LiteralPath (Join-Path $game2 'SpaceEngineers2.exe')
    'Synthetic placeholder' | Set-Content -LiteralPath (Join-Path $game2 'Game2.Simulation.dll')
    Copy-Item -LiteralPath $launcherPath -Destination $package
    foreach ($dll in @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll')) { 'Synthetic placeholder' | Set-Content -LiteralPath (Join-Path $package $dll) }
    [ordered]@{
        schemaVersion = 2; kind = 'se2-plugin'; flavor = 'player'; modVersion = $fixtureModVersion; sourceCommit = ('0' * 40); sourceTag = "v$fixtureModVersion"
        game = [ordered]@{ appId = 1133870; steamBuildId = '26536832'; builtAgainst = '4.0.0.3169'; minimum = '4.0.0.3169'; testedOn = @('4.0.0.3169') }
        runtime = @{ tfm = 'net9.0' }; ledgerSchema = 2
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $package 'build-info.json') -Encoding utf8
    $versions = Join-Path $fixture 'versions'
    New-Item -ItemType Directory -Path $versions | Out-Null
    function Set-GameVersion([string]$Version) {
        $target = Join-Path $game2 'VRage.Core.dll'
        if (-not $Version) { Remove-Item -LiteralPath $target -Force -ErrorAction SilentlyContinue; return }
        $path = Join-Path $versions ($Version + '.dll')
        if (-not (Test-Path -LiteralPath $path)) {
            Add-Type -OutputAssembly $path -OutputType Library -TypeDefinition (
                "[assembly: System.Reflection.AssemblyVersion(""$Version"")] namespace IFReleaseToolingFixture$($Version.Replace('.', '_')) { public static class Marker { } }")
        }
        Copy-Item -LiteralPath $path -Destination $target -Force
    }
    $launch = Join-Path $package 'Launch-IndustrialFrontier.ps1'
    function Invoke-Launcher([string[]]$Extra) {
        $global:LASTEXITCODE = $null
        $splat = @{ SteamDir = $steam; WhatIf = $true; PassThru = $true }
        $out = @(& $launch @splat 6>$null 3>$null)
        $result = @($out | Where-Object { $_ -is [pscustomobject] -and $_.PSObject.Properties['Status'] }) | Select-Object -Last 1
        AssertTrue ($null -ne $result) 'The launcher must return its decision with -PassThru.'
        return [pscustomobject]@{ Result = $result; Code = $LASTEXITCODE }
    }
    $plugin = [IO.Path]::GetFullPath((Join-Path $package 'IndustrialFrontier.SE2.Plugin.dll'))
    $steamExe = [IO.Path]::GetFullPath((Join-Path $steam 'steam.exe'))

    Set-GameVersion '4.0.0.3169'
    $run = Invoke-Launcher
    AssertTrue ($run.Code -eq 0 -and $run.Result.Status -ceq 'Tested' -and -not $run.Result.Started) "Tested: launch without a prompt (WhatIf starts nothing). Got $($run.Result.Status), exit $($run.Code)."
    AssertTrue ($run.Result.SteamExe -ceq $steamExe) "The launcher must use steam.exe from the Steam folder; got $($run.Result.SteamExe)."
    AssertTrue ((@($run.Result.Arguments) -join '|') -ceq ('-applaunch|1133870|"-plugins:' + $plugin + '"')) "Steam arguments must be -applaunch 1133870 `"-plugins:<dll>`"; got $(@($run.Result.Arguments) -join ' ')."

    Set-GameVersion '4.0.0.3000'
    $run = Invoke-Launcher
    AssertTrue ($run.Code -eq 2 -and $run.Result.Status -ceq 'TooOld' -and -not $run.Result.Started) "TooOld: stop with exit 2. Got $($run.Result.Status), exit $($run.Code)."
    AssertTrue ($run.Result.Message.StartsWith('Update Space Engineers 2 in Steam.')) "TooOld message: $($run.Result.Message)"

    Set-GameVersion '4.1.0.3300'
    $run = Invoke-Launcher
    AssertTrue ($run.Code -eq 0 -and $run.Result.Status -ceq 'Untested' -and -not $run.Result.Confirmed -and -not $run.Result.Started) "Untested: ask first (WhatIf: no prompt, nothing started). Got $($run.Result.Status), exit $($run.Code)."
    AssertTrue ($run.Result.Message.Contains('"Allow on untested build"') -and $run.Result.Message.Contains('/releases')) "Untested message: $($run.Result.Message)"
    AssertTrue ($launcher -match "if \(\`$decision\.RequiresConfirmation\) \{[\s\S]*?Read-Host") 'Untested and Unknown must ask before starting (Read-Host).'

    Set-GameVersion ''
    $run = Invoke-Launcher
    AssertTrue ($run.Code -eq 0 -and $run.Result.Status -ceq 'Unknown' -and $null -eq $run.Result.GameVersion) "Unknown: an unreadable game version asks first. Got $($run.Result.Status), exit $($run.Code)."

    Set-GameVersion '4.0.0.3169'
    Remove-Item -LiteralPath (Join-Path $steam 'steam.exe')
    $run = Invoke-Launcher
    AssertTrue ($run.Code -eq 1 -and $run.Result.Status -ceq 'Error' -and $run.Result.Message.Contains('steam.exe')) "No steam.exe: error exit 1. Got $($run.Result.Status), exit $($run.Code): $($run.Result.Message)"
    'Synthetic placeholder, never an executable.' | Set-Content -LiteralPath (Join-Path $steam 'steam.exe')
    Remove-Item -LiteralPath $plugin
    $run = Invoke-Launcher
    AssertTrue ($run.Code -eq 1 -and $run.Result.Message.Contains('IndustrialFrontier.SE2.Plugin.dll is not next to this script')) "No plugin: error exit 1. Got: $($run.Result.Message)"
} finally {
    if (Test-Path -LiteralPath $fixture) { Remove-Item -LiteralPath $fixture -Recurse -Force }
}
Write-Host 'PASS: launcher gate wiring (verbatim SE2.LauncherVersion.ps1; Tested, TooOld exit 2, Untested and Unknown ask first; steam.exe -applaunch 1133870 "-plugins:<dll>"; starts only Steam, writes nothing).'

# ---- 3. Zip layout -----------------------------------------------------------------------------------------------
$work = Join-Path ([IO.Path]::GetTempPath()) ('if-release-tooling-' + [Guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Path $work | Out-Null
    $tool = Build-IFAssemblyPolicyTool $DotNet $repo (Join-Path $work 'tool')
    $doubles = Join-Path $repo 'tests/IndustrialFrontier.SE2.PluginDoubles/IndustrialFrontier.SE2.PluginDoubles.csproj'
    $build = Join-Path $work 'Player'
    Invoke-IFNative 'Player doubles build' { & $DotNet build $doubles -c Player '-p:IFBuiltAgainstGame=4.0.0.3169' '-p:IFSteamBuild=26536832' -nologo -v q -o $build } | Out-Null
    $out = Join-Path $work 'out'
    New-Item -ItemType Directory -Path $out | Out-Null
    $checks = [ordered]@{ packagePolicy = 'passed'; retailCompile = 'passed'; playerSmoke = 'not-run' }
    $epoch = Get-IFSourceDateEpoch $repo 'HEAD'
    $result = New-IFPlayerReleasePackage -RepositoryRoot $repo -BuildDir $build -TemplateDir $player -StageDir (Join-Path $work 'stage') -OutDir $out `
        -ModVersion $fixtureModVersion -Tag "v$fixtureModVersion" -SourceCommit ('a' * 40) -SteamBuildId '26536832' -GameVersion '4.0.0.3169' -Checks $checks -SourceDateEpoch $epoch
    AssertTrue ($result.ZipName -ceq "IndustrialFrontier-$fixtureModVersion-se2-4.0.0.3169.zip") "Zip name: $($result.ZipName)"
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($result.Zip)
    try { $entries = @($zip.Entries | ForEach-Object { $_.FullName } | Sort-Object) } finally { $zip.Dispose() }
    $layout = @('IndustrialFrontier.Core.dll', 'IndustrialFrontier.SE2.Plugin.dll', 'LICENSE.txt', 'Launch-IndustrialFrontier.ps1', 'NOTICE.txt', 'README.txt', 'SHA256SUMS.txt', 'build-info.json', 'launch.cmd') | Sort-Object
    AssertTrue (($entries -join ',') -ceq ($layout -join ',')) "The zip must hold exactly the plan's package: $($layout -join ', '); got $($entries -join ', ')."
    AssertTrue ((Read-Text $result.Checksum).Trim() -ceq "$(Get-IFSha256 $result.Zip)  $($result.ZipName)") 'The .sha256 file must name the zip and its hash.'

    # Reproducible zip (section 6 has the writer's golden bytes): the fixed layout, read back field by field.
    $ordinal = [string[]]@($layout)
    [Array]::Sort($ordinal, [StringComparer]::Ordinal)
    $records = @(Read-ZipCentralDirectory $result.Zip)
    AssertTrue ((@($records | ForEach-Object { $_.Name }) -join ',') -ceq ($ordinal -join ',')) "Zip entries must be in ordinal order: $($ordinal -join ', '); got $(@($records | ForEach-Object { $_.Name }) -join ', ')."
    $dos = ConvertTo-IFDosDateTime $epoch
    foreach ($record in $records) { Assert-ReproducibleRecord $record $dos }
    $stageInfo = [IO.File]::ReadAllText((Join-Path $work 'stage/build-info.json')) | ConvertFrom-Json
    $listed = @($stageInfo.files | ForEach-Object { $_.name })
    $sorted = [string[]]@($listed); [Array]::Sort($sorted, [StringComparer]::Ordinal)
    AssertTrue (($listed -join ',') -ceq ($sorted -join ',')) "build-info.json files must be in ordinal order; got $($listed -join ', ')."
    $sumNames = @([IO.File]::ReadAllLines((Join-Path $work 'stage/SHA256SUMS.txt')) | Where-Object { $_ } | ForEach-Object { $_.Substring(66) })
    $sorted = [string[]]@($sumNames); [Array]::Sort($sorted, [StringComparer]::Ordinal)
    AssertTrue (($sumNames -join ',') -ceq ($sorted -join ',')) "SHA256SUMS.txt must be in ordinal order; got $($sumNames -join ', ')."

    # The same inputs at another simulated clock time: copies of the build output and the template re-stamped years
    # apart (Copy-Item keeps file times, so they reach the stage), a fresh stage and out folder. Same bytes.
    $build2 = Join-Path $work 'Player-2'
    $template2 = Join-Path $work 'template-2'
    New-Item -ItemType Directory -Path $build2, $template2 | Out-Null
    foreach ($dll in @('IndustrialFrontier.SE2.Plugin.dll', 'IndustrialFrontier.Core.dll')) { Copy-Item -LiteralPath (Join-Path $build $dll) -Destination $build2 }
    foreach ($file in @(Get-ChildItem -LiteralPath $player -File | Sort-Object Name -Descending)) { Copy-Item -LiteralPath $file.FullName -Destination $template2 }
    $later = New-Object DateTime(2038, 6, 15, 13, 47, 31, ([DateTimeKind]::Utc))
    foreach ($file in @(Get-ChildItem -LiteralPath $build2, $template2 -File)) { Set-FileTimes $file.FullName $later }
    $out2 = Join-Path $work 'out-2'
    New-Item -ItemType Directory -Path $out2 | Out-Null
    $again = New-IFPlayerReleasePackage -RepositoryRoot $repo -BuildDir $build2 -TemplateDir $template2 -StageDir (Join-Path $work 'stage-2') -OutDir $out2 `
        -ModVersion $fixtureModVersion -Tag "v$fixtureModVersion" -SourceCommit ('a' * 40) -SteamBuildId '26536832' -GameVersion '4.0.0.3169' -Checks $checks -SourceDateEpoch $epoch
    AssertTrue ((Get-IFSha256 $again.Zip) -ceq (Get-IFSha256 $result.Zip)) 'Packaging the same inputs at another clock time must give a byte-identical zip.'
    AssertTrue ((Read-Text $again.Checksum) -ceq (Read-Text $result.Checksum)) 'Packaging the same inputs at another clock time must give the same .sha256 file.'
    # The writer itself on the stage, every file re-stamped to 1999 and created in reverse order: still the same bytes.
    $restaged = Join-Path $work 'restaged'
    New-Item -ItemType Directory -Path $restaged | Out-Null
    $earlier = New-Object DateTime(1999, 12, 31, 23, 59, 59, ([DateTimeKind]::Utc))
    foreach ($file in @(Get-ChildItem -LiteralPath (Join-Path $work 'stage') -File | Sort-Object Name -Descending)) {
        Copy-Item -LiteralPath $file.FullName -Destination $restaged
        Set-FileTimes (Join-Path $restaged $file.Name) $earlier
    }
    $rezip = Join-Path $work 'restaged.zip'
    Write-IFReproducibleZip -SourceDir $restaged -Path $rezip -SourceDateEpoch $epoch
    AssertTrue ((Get-IFSha256 $rezip) -ceq (Get-IFSha256 $result.Zip)) 'Re-zipping the stage with other file times and creation order must give a byte-identical zip.'
    $shifted = Join-Path $work 'shifted.zip'
    Write-IFReproducibleZip -SourceDir $restaged -Path $shifted -SourceDateEpoch ($epoch + 3600)
    AssertTrue ((Get-IFSha256 $shifted) -cne (Get-IFSha256 $result.Zip)) 'The entry time must come from -SourceDateEpoch (another epoch must change the zip).'
    $packageTest = Join-Path $repo 'tests/scripts/Test-PlayerPackage.ps1'
    & $packageTest -Package $result.Zip -DotNet $DotNet -Tool $tool
    $ready = @(Get-IFReleaseReadinessViolations (Get-IFAssemblyDump $DotNet $tool (Join-Path $build 'IndustrialFrontier.SE2.Plugin.dll'))).Count -eq 0
    $failure = $null
    try { & $packageTest -Package $result.Zip -Release -DotNet $DotNet -Tool $tool } catch { $failure = $_.Exception.Message }
    if ($ready) { AssertTrue ($null -eq $failure) "-Release must pass a package whose plugin carries the readiness marker. Got: $failure" }
    else { AssertTrue ($null -ne $failure -and $failure -match 'not release-ready') "-Release must refuse a package without the phase 4 readiness marker. Got: $failure" }

    # A -WhatIf package says dryRun in build-info.json: the plain check passes it, -Release never does.
    $dryOut = Join-Path $work 'dry-out'
    New-Item -ItemType Directory -Path $dryOut | Out-Null
    $dry = New-IFPlayerReleasePackage -RepositoryRoot $repo -BuildDir $build -TemplateDir $player -StageDir (Join-Path $work 'dry-stage') -OutDir $dryOut `
        -ModVersion $fixtureModVersion -Tag "v$fixtureModVersion" -SourceCommit ('a' * 40) -SteamBuildId '26536832' -GameVersion '4.0.0.3169' -Checks $checks -SourceDateEpoch $epoch -DryRun
    AssertTrue ((Read-Text (Join-Path $work 'dry-stage/build-info.json')) -match '"dryRun":\s*true') 'A dry-run package must record dryRun: true in build-info.json.'
    AssertTrue ((Read-Text (Join-Path $work 'stage/build-info.json')) -notmatch 'dryRun') 'A release package must not mention dryRun.'
    & $packageTest -Package $dry.Zip -DotNet $DotNet -Tool $tool
    $failure = $null
    try { & $packageTest -Package $dry.Zip -Release -DotNet $DotNet -Tool $tool } catch { $failure = $_.Exception.Message }
    AssertTrue ($null -ne $failure -and $failure -match 'dry-run package') "-Release must refuse a dry-run package. Got: $failure"

    $partial = Join-Path $work 'partial-template'
    New-Item -ItemType Directory -Path $partial | Out-Null
    Copy-Item -LiteralPath (Join-Path $player 'launch.cmd') -Destination $partial
    $failure = $null
    try { New-IFPlayerReleasePackage -RepositoryRoot $repo -BuildDir $build -TemplateDir $partial -StageDir (Join-Path $work 'stage2') -OutDir $out -ModVersion $fixtureModVersion -Tag "v$fixtureModVersion" -SourceCommit ('a' * 40) -SteamBuildId '26536832' -GameVersion '4.0.0.3169' -Checks $checks -SourceDateEpoch $epoch | Out-Null }
    catch { $failure = $_.Exception.Message }
    AssertTrue ($null -ne $failure -and $failure.Contains('needs README.txt')) "Packaging without README.txt must fail. Got: $failure"
    $state = if ($ready) { 'passes (marker present)' } else { 'refused: no phase 4 readiness marker' }
    Write-Host "PASS: zip layout (exactly the plan's 9 files, checksum, Test-PlayerPackage passes; -Release $state; a dry-run zip never passes -Release; a missing README fails) and reproducibility (ordinal, stored, commit time, no attributes; byte-identical at another simulated clock time)."
} finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
}

# ---- 4. Release scripts ------------------------------------------------------------------------------------------
$buildScript = Read-Text (Join-Path $repo 'scripts/Build-IFRelease.ps1')
$publishPath = Join-Path $repo 'scripts/Publish-IFRelease.ps1'
$publish = Read-Text $publishPath
foreach ($pair in @(@('Build-IFRelease.ps1', $buildScript), @('Publish-IFRelease.ps1', $publish))) {
    foreach ($needle in @("'SE2.ReleaseBuild.ps1'", 'Invoke-IFPlayerReleaseBuild ', 'Get-IFPluginReleaseMetadataProblems ', 'Get-IFReleaseReadinessViolations ', 'New-IFPlayerReleasePackage ', 'Test-PlayerPackage.ps1', '-SourceDateEpoch (Get-IFSourceDateEpoch ')) {
        AssertTrue ($pair[1].Contains($needle)) "$($pair[0]) must use the shared release step '$needle'."
    }
}
AssertTrue ($buildScript -match '-ReferenceStubs' -and $publish -cnotmatch '-ReferenceStubs|IFReferenceStubs|\.se2-ref|SE2_REF_STUBS') 'Only Build-IFRelease.ps1 builds against the reference stubs; the local route builds against the install.'
AssertTrue ($publish -match '(?m)^\s*\[switch\]\$WhatIf') 'Publish-IFRelease.ps1 must support -WhatIf.'
AssertTrue ($publish -notmatch "(?i)--draft=false|release', '(edit|upload|delete)'|gh release (edit|upload|delete)|--prerelease=false") 'Publish-IFRelease.ps1 must never edit, upload to, delete or publish a release.'
AssertTrue (([regex]::Matches($publish, "@\('release', 'create'")).Count -eq 1 -and $publish -match "'--draft', '--verify-tag'") 'Publish-IFRelease.ps1 must create exactly one release, a --draft with --verify-tag.'
$tokens = $null; $parseErrors = $null
$publishAst = [Management.Automation.Language.Parser]::ParseFile($publishPath, [ref]$tokens, [ref]$parseErrors)
AssertTrue ($parseErrors.Count -eq 0) 'Publish-IFRelease.ps1 must parse.'
$ghCalls = @($publishAst.FindAll({ param($n) $n -is [Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'gh' -and $n.Extent.Text -match '@ghArgs' }, $true))
AssertTrue ($ghCalls.Count -eq 1) 'Publish-IFRelease.ps1 must run gh with the release arguments exactly once.'
$node = $ghCalls[0]; $guarded = $false
while ($null -ne $node.Parent) {
    $parent = $node.Parent
    if ($parent -is [Management.Automation.Language.IfStatementAst] -and $parent.ElseClause -eq $node -and $parent.Clauses.Count -eq 1 -and $parent.Clauses[0].Item1.Extent.Text -ceq '$WhatIf') { $guarded = $true; break }
    $node = $parent
}
AssertTrue $guarded 'The gh release call must sit in the else branch of if ($WhatIf), so a dry run never uploads.'
$failure = $null
try { & $publishPath -Tag 'v1' -WhatIf 6>$null } catch { $failure = $_.Exception.Message }
AssertTrue ($null -ne $failure -and $failure.Contains('is not vMAJOR.MINOR.PATCH')) "Publish-IFRelease.ps1 must refuse a malformed tag. Got: $failure"
# Tag patterns are ASCII digits anchored with \z: a trailing newline or a non-ASCII digit is not a release tag.
foreach ($badTag in @("v1.2.3`n", ('v1.2.' + [char]0x0663))) {
    $failure = $null
    try { & $publishPath -Tag $badTag -WhatIf 6>$null } catch { $failure = $_.Exception.Message }
    AssertTrue ($null -ne $failure -and $failure.Contains('is not vMAJOR.MINOR.PATCH')) "Publish-IFRelease.ps1 must refuse the tag '$($badTag.Trim())' (newline or non-ASCII digit). Got: $failure"
}
$tagPattern = "'^v(?<mod>[0-9]+\.[0-9]+\.[0-9]+)\z'"
AssertTrue ($publish.Contains($tagPattern) -and $buildScript.Contains($tagPattern)) 'Both release scripts must use the ASCII-digit, \z-anchored tag pattern.'

# Review fixes (PR #58): GitHub's tag must name HEAD (M1); the commit must be on main (M3); the build comes from a
# fresh detached worktree with every IF* property explicit (M2); a game that differs from the pin blocks (L2).
AssertTrue ($publish.Contains('git -C $repo ls-remote $Remote "refs/tags/$Tag" "refs/tags/$Tag^{}"') -and $publish.Contains('Resolve-IFRemoteTagCommit ') -and $publish.Contains('$remoteCommit -cne $sourceCommit) { Add-Blocker ')) 'Publish-IFRelease.ps1 must compare HEAD with the tag on GitHub (ls-remote, peeled).'
$sha1 = '1' * 40; $sha2 = '2' * 40; $sha3 = '3' * 40
AssertTrue ((Resolve-IFRemoteTagCommit @("$sha1`trefs/tags/v1.0.0", "$sha2`trefs/tags/v1.0.0^{}") 'v1.0.0') -ceq $sha2) 'An annotated remote tag resolves to its peeled commit.'
AssertTrue ((Resolve-IFRemoteTagCommit @("$sha1`trefs/tags/v1.0.0") 'v1.0.0') -ceq $sha1) 'A lightweight remote tag resolves to its commit.'
AssertTrue ($null -eq (Resolve-IFRemoteTagCommit @("$sha3`trefs/tags/v1.0.0-rc", "$sha3`trefs/tags/v1.0.0-rc^{}") 'v1.0.0')) 'Another tag that starts with the same name is not the tag.'
AssertTrue ($null -eq (Resolve-IFRemoteTagCommit @() 'v1.0.0')) 'A missing remote tag resolves to nothing.'
AssertTrue ($publish.Contains('merge-base --is-ancestor $sourceCommit "refs/remotes/$Remote/main"') -and $publish.Contains('$onMain.Code -eq 1) { Add-Blocker ')) 'Publish-IFRelease.ps1 must refuse a commit that is not on main.'
AssertTrue ($publish.Contains('worktree add --detach --quiet $src $sourceCommit') -and $publish.Contains('Invoke-IFPlayerReleaseBuild -RepositoryRoot $src ') -and $publish.Contains('New-IFPlayerReleasePackage -RepositoryRoot $src ') -and $publish.Contains("Join-Path `$src 'tests/scripts/Test-PlayerPackage.ps1'")) 'Publish-IFRelease.ps1 must build, package and check from a fresh detached worktree of the commit.'
AssertTrue ($publish.Contains('status --porcelain --ignored --untracked-files=all') -and $publish.Contains('worktree remove --force $src')) 'The fresh worktree must be checked pristine (ignored files too) and removed afterwards.'
AssertTrue ($publish -match '(?m)^\s*\[switch\]\$AllowGameMismatch' -and $publish.Contains('else { Add-Blocker "$mismatch; ')) 'Publish-IFRelease.ps1 must refuse a game that differs from the pin unless -AllowGameMismatch.'
AssertTrue ($publish.Contains('-DryRun:$WhatIf')) 'Publish-IFRelease.ps1 must mark a -WhatIf package as dryRun.'
$releaseBuild = Read-Text (Join-Path $repo 'scripts/SE2.ReleaseBuild.ps1')
$propertyText = (@('src/IndustrialFrontier.SE2.Plugin/IndustrialFrontier.SE2.Plugin.csproj', 'src/IndustrialFrontier.SE2.Plugin/PluginSources.props', 'src/IndustrialFrontier.SE2.Plugin/PluginVersion.props', 'Directory.Build.props') |
    ForEach-Object { Read-Text (Join-Path $repo $_) }) -join "`n"
$ifProperties = @([regex]::Matches($propertyText, '\$\((IF[A-Za-z0-9_]+)\)') | ForEach-Object { $_.Groups[1].Value } | Where-Object { @('IFPluginDir', 'IFSharedDir') -cnotcontains $_ } | Sort-Object -Unique)
AssertTrue ($ifProperties.Count -ge 6) "Expected the plugin's IF* build properties, found: $($ifProperties -join ', ')"
foreach ($property in $ifProperties) { AssertTrue ($releaseBuild.Contains("-p:$property=")) "Invoke-IFPlayerReleaseBuild must pass -p:$property explicitly, so the environment cannot set it." }
AssertTrue ($releaseBuild.Contains("'-noAutoResponse'")) 'The release build must ignore Directory.Build.rsp and MSBuild.rsp response files.'
# No Directory.Build.targets / Directory.Packages.props of our own, so the build turns off the parent-folder search
# for them (a fresh worktree lives under the temp folder).
$ownImports = @(& git -C $repo ls-files | Where-Object { $_ -match '(^|/)(Directory\.Build\.targets|Directory\.Packages\.props)$' })
AssertTrue ($ownImports.Count -eq 0) "The repo now has $($ownImports -join ', '); the release build's ImportDirectoryBuildTargets=false / ImportDirectoryPackagesProps=false would drop it."
AssertTrue ($releaseBuild.Contains("'-p:ImportDirectoryBuildTargets=false'") -and $releaseBuild.Contains("'-p:ImportDirectoryPackagesProps=false'")) 'The release build must not import a Directory.Build.targets or Directory.Packages.props from a parent folder.'
foreach ($name in @('DefineConstants', 'CustomAfterMicrosoftCommonTargets', 'CustomBeforeMicrosoftCommonTargets')) {
    $before = [Environment]::GetEnvironmentVariable($name)
    [Environment]::SetEnvironmentVariable($name, 'injected')
    $failure = $null
    try { Invoke-IFPlayerReleaseBuild -RepositoryRoot $repo -Game2Dir $repo -SteamBuildId '1' -GameVersion '1.0.0.0' -ModVersion '0.1.0' -OutputDir (Join-Path ([IO.Path]::GetTempPath()) 'if-never-built') | Out-Null }
    catch { $failure = $_.Exception.Message }
    finally { [Environment]::SetEnvironmentVariable($name, $before) }
    AssertTrue ($null -ne $failure -and $failure.Contains("environment sets $name")) "The release build must refuse while $name is set in the environment. Got: $failure"
}
AssertTrue ($publish.Contains('--json status,conclusion,databaseId,event,headBranch') -and $publish.Contains('Get-IFCiGateProblems ')) 'Publish-IFRelease.ps1 must use the shared CI gate (push runs on main or the tag, all finished and green).'
Write-Host "PASS: release scripts (shared build, metadata, readiness guard and packaging; local route never uses stubs; one --draft --verify-tag create, never in -WhatIf, never a publish; GitHub tag = HEAD, on main, fresh worktree, explicit $($ifProperties -join '/'), pin match, dry-run marked; strict tag pattern)."

# ---- 5. release-verify.yml and ci.yml ----------------------------------------------------------------------------
function Get-ReleaseVerifyViolations([string]$Text) {
    $found = @()
    $on = [regex]::Match($Text, '(?ms)^on:\s*$(.*?)^(?=\S)')
    if (-not $on.Success) { $found += 'release-verify.yml has no on: block.' }
    else {
        $triggers = @([regex]::Matches($on.Groups[1].Value, '(?m)^  ([A-Za-z_]+):') | ForEach-Object { $_.Groups[1].Value } | Sort-Object)
        if (($triggers -join ',') -cne 'release,workflow_dispatch') { $found += "release-verify.yml must trigger on release and workflow_dispatch only; has $($triggers -join ', ')." }
        if ($on.Groups[1].Value -notmatch 'types: \[published, edited\]') { $found += 'release-verify.yml must run on release types [published, edited].' }
    }
    if ($Text -notmatch '(?m)^permissions:\s*\r?\n  contents: read\s*$') { $found += 'release-verify.yml needs top-level permissions contents: read.' }
    foreach ($use in [regex]::Matches($Text, '(?m)^\s*-?\s*uses:\s*(\S+)')) {
        if ($use.Groups[1].Value -notmatch '^[\w.-]+/[\w.-]+@[0-9a-f]{40}$') { $found += "Action '$($use.Groups[1].Value)' is not pinned by a full commit SHA." }
        if ($use.Groups[1].Value -match '^actions/(cache|upload-artifact|download-artifact)@') { $found += "release-verify.yml must not use $($use.Groups[1].Value)." }
    }
    if ($Text -notmatch 'persist-credentials: false') { $found += 'The checkout must set persist-credentials: false.' }
    if ($Text -match 'secrets\.') { $found += 'release-verify.yml must use no secrets (only github.token).' }
    if ($Text -match '(?i)gh release (create|edit|upload|delete)|gh api') { $found += 'release-verify.yml must never create, edit, upload to or delete a release.' }
    if ($Text -notmatch 'gh release download') { $found += 'release-verify.yml must download the release assets.' }
    if ($Text -notmatch '\./tests/scripts/Test-PlayerPackage\.ps1 -Package \$zip\.FullName -Release') { $found += 'release-verify.yml must run Test-PlayerPackage.ps1 -Package <zip> -Release.' }
    if ($Text -notmatch 'sourceCommit' -or $Text -notmatch 'git rev-parse HEAD') { $found += 'release-verify.yml must check build-info.json sourceCommit against the tag commit.' }
    if ($Text -notmatch '\.sha256') { $found += 'release-verify.yml must check the zip against its .sha256.' }
    foreach ($line in ($Text -split "`n")) {
        if ($line.Contains('${{') -and $line -notmatch '^\s*(group|IF_TAG|ref|GH_TOKEN):') { $found += "An expression is used outside env/with (script injection risk): $($line.Trim())" }
    }
    # Two jobs with identical steps: the release-event job reads; only the manual (draft) job may write.
    $jobsAt = [regex]::Match($Text, '(?m)^jobs:\s*$')
    $jobs = [ordered]@{}
    if ($jobsAt.Success) {
        $jobText = $Text.Substring($jobsAt.Index + $jobsAt.Length) -replace '\r\n', "`n"
        $heads = @([regex]::Matches($jobText, '(?m)^  ([A-Za-z0-9_-]+):\s*$'))
        for ($i = 0; $i -lt $heads.Count; $i++) {
            $end = if ($i + 1 -lt $heads.Count) { $heads[$i + 1].Index } else { $jobText.Length }
            $jobs[$heads[$i].Groups[1].Value] = $jobText.Substring($heads[$i].Index, $end - $heads[$i].Index)
        }
    }
    if ((@($jobs.Keys) -join ',') -cne 'verify,verify-dispatch') { $found += "release-verify.yml must have exactly the jobs verify and verify-dispatch; has $(@($jobs.Keys) -join ', ')." }
    else {
        function Get-JobPart([string]$job, [string]$pattern) { $m = [regex]::Match($job, $pattern); if ($m.Success) { return $m.Groups[1].Value.Trim() } else { return $null } }
        $permsPattern = '(?ms)^    permissions:\s*\n(.*?)^    (?=\S)'
        $verifyPerms = Get-JobPart $jobs['verify'] $permsPattern
        $dispatchPerms = Get-JobPart $jobs['verify-dispatch'] $permsPattern
        if ($jobs['verify'] -notmatch "(?m)^    if: github\.event_name == 'release'\s*$" -or $verifyPerms -cne 'contents: read') { $found += "The verify job must run only for release events, with permissions contents: read." }
        if ($jobs['verify-dispatch'] -notmatch "(?m)^    if: github\.event_name == 'workflow_dispatch'\s*$" -or $dispatchPerms -cne 'contents: write') { $found += "The verify-dispatch job must run only for workflow_dispatch (contents: write, for drafts)." }
        # Job-level comments (two-space indent) between the jobs are not steps.
        $verifySteps = Get-JobPart $jobs['verify'] '(?s)(\n    env:\n.*)$'
        $dispatchSteps = Get-JobPart $jobs['verify-dispatch'] '(?s)(\n    env:\n.*)$'
        if ($null -ne $verifySteps) { $verifySteps = ($verifySteps -replace '(?m)^  #[^\n]*(\n|$)', '').TrimEnd() }
        if ($null -ne $dispatchSteps) { $dispatchSteps = ($dispatchSteps -replace '(?m)^  #[^\n]*(\n|$)', '').TrimEnd() }
        if ($null -eq $verifySteps -or $verifySteps -cne $dispatchSteps) { $found += 'The verify and verify-dispatch jobs must have identical env and steps.' }
    }
    return @($found)
}
$verify = Read-Text (Join-Path $repo '.github/workflows/release-verify.yml')
$found = @(Get-ReleaseVerifyViolations $verify)
AssertTrue ($found.Count -eq 0) "release-verify.yml violates its policy: $($found -join '; ')"
$nl = if ($verify.Contains("`r`n")) { "`r`n" } else { "`n" }
function Replace-Once([string]$text, [string]$old, [string]$new) {
    $i = $text.IndexOf($old); AssertTrue ($i -ge 0) "Self-test anchor missing in release-verify.yml: $old"
    return $text.Substring(0, $i) + $new + $text.Substring($i + $old.Length)
}
# Step mutations apply to both jobs, whose steps must stay identical.
function Replace-All([string]$text, [string]$old, [string]$new) {
    AssertTrue ($text.IndexOf($old) -ge 0) "Self-test anchor missing in release-verify.yml: $old"
    return $text.Replace($old, $new)
}
function Assert-Rejected([string]$label, [string]$text, [string]$expect) {
    $hits = @(Get-ReleaseVerifyViolations $text)
    AssertTrue (@($hits | Where-Object { $_.Contains($expect) }).Count -gt 0) "Mutation '$label' was not rejected for '$expect': $($hits -join '; ')"
}
Assert-Rejected 'pull_request trigger' (Replace-Once $verify "  workflow_dispatch:$nl" "  pull_request:$nl  workflow_dispatch:$nl") 'release and workflow_dispatch only'
Assert-Rejected 'unpinned action' (Replace-All $verify 'actions/setup-dotnet@67a3573c9a986a3f9c594539f4ab511d57bb3ce9' 'actions/setup-dotnet@v4') 'not pinned'
Assert-Rejected 'release edit' ($verify.TrimEnd() + "$nl          gh release edit `$env:IF_TAG --draft$nl") 'never create, edit'
Assert-Rejected 'secret' (Replace-All $verify '${{ github.token }}' '${{ secrets.OTHER }}') 'no secrets'
Assert-Rejected 'no -Release' (Replace-All $verify '-Package $zip.FullName -Release' '-Package $zip.FullName') '-Release'
Assert-Rejected 'expression in run' (Replace-All $verify "if (`$env:IF_TAG -cnotmatch" "if ('`${{ inputs.tag }}' -cnotmatch") 'script injection'
Assert-Rejected 'write-all' (Replace-Once $verify "permissions:$nl  contents: read" 'permissions: write-all') 'contents: read'
Assert-Rejected 'release job writes' (Replace-Once $verify "    permissions:$nl      contents: read$nl" "    permissions:$nl      contents: write$nl") 'only for release events'
Assert-Rejected 'dispatch job on every event' (Replace-Once $verify "    if: github.event_name == 'workflow_dispatch'$nl" '') 'only for workflow_dispatch'
Assert-Rejected 'steps differ' ($verify.TrimEnd() + "$nl      - name: Extra$nl        run: echo hi$nl") 'identical env and steps'
Assert-Rejected 'single write job' ([regex]::Replace($verify, '(?s)\r?\n  # Manual check.*$', '')) 'exactly the jobs verify and verify-dispatch'
$ci = Read-Text (Join-Path $repo '.github/workflows/ci.yml')
AssertTrue ($ci -match "(?m)^  push:\s*\r?\n    branches: \[[^\]]*\]\s*\r?\n(\s*#.*\r?\n)*    tags: \['v\*'\]") "ci.yml must also run on push of v* tags."
AssertTrue (([regex]::Matches($ci, '(?m)^\s*\./tests/scripts/Test-ReleaseTooling\.ps1\s*$')).Count -eq 2) 'ci.yml must run Test-ReleaseTooling.ps1 on PowerShell 7 and 5.1.'
Write-Host 'PASS: release-verify.yml (release/dispatch only, pinned, no secrets or release writes, checksum, -Release package check, sourceCommit; read-only release job, write only for the manual draft job, identical steps; 11 negative self-tests) and the ci.yml v* tag trigger.'

# ---- 6. Reproducible zip ------------------------------------------------------------------------------------------
# Golden bytes: fixed synthetic files and a fixed epoch must give exactly this zip on PowerShell 5.1 and 7, on Windows
# and Linux (ci.yml runs this script in all three). Each copy is written at different file times and in another
# creation order, as builds on two machines at two clock times would be.
$work = Join-Path ([IO.Path]::GetTempPath()) ('if-repro-zip-' + [Guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Path $work | Out-Null
    $utf8 = New-Object Text.UTF8Encoding($false)
    $blob = New-Object byte[] 70000
    for ($i = 0; $i -lt $blob.Length; $i++) { $blob[$i] = [byte](($i * 31 + ($i -shr 8)) -band 0xFF) }
    $golden = [ordered]@{ 'b.txt' = "beta`r`nline two`r`n"; 'B.dll' = $blob; 'a.json' = '{ "k": 1 }'; '_under.txt' = ''; 'Z~.cmd' = "@echo off`r`n" }
    $epochFixed = [long]1796524687  # v0.1.0's committer time, 2026-12-06T02:38:07Z.
    $times = @((New-Object DateTime(2001, 2, 3, 4, 5, 6, ([DateTimeKind]::Utc))), (New-Object DateTime(2044, 7, 8, 9, 10, 11, ([DateTimeKind]::Utc))))
    $zips = @()
    for ($copy = 0; $copy -lt 2; $copy++) {
        $dir = Join-Path $work "in-$copy"
        New-Item -ItemType Directory -Path $dir | Out-Null
        $keys = @($golden.Keys)
        if ($copy -eq 1) { [Array]::Reverse($keys) }
        foreach ($name in $keys) {
            $path = Join-Path $dir $name
            if ($golden[$name] -is [byte[]]) { [IO.File]::WriteAllBytes($path, $golden[$name]) } else { [IO.File]::WriteAllText($path, $golden[$name], $utf8) }
            Set-FileTimes $path $times[$copy]
        }
        $zip = Join-Path $work "golden-$copy.zip"
        Write-IFReproducibleZip -SourceDir $dir -Path $zip -SourceDateEpoch $epochFixed
        $zips += $zip
    }
    # Cross-checked: Python's zipfile writes the same bytes for these entries (stored, DOS time 2026-12-06 02:38:06,
    # create_system 0, create_version 20, extract_version 10, external_attr 0).
    $goldenSha = 'f2515a097f0d186f67246e146a514659bf8430ea9443e561fcf5802a9c5a2b42'
    AssertTrue ((Get-IFSha256 $zips[0]) -ceq $goldenSha) "The reproducible zip writer must give the golden bytes (sha256 $goldenSha) on every OS and PowerShell; got $(Get-IFSha256 $zips[0])."
    AssertTrue ((Get-IFSha256 $zips[1]) -ceq $goldenSha) 'Two copies of the same files at other file times and creation order must zip to the same bytes.'
    $records = @(Read-ZipCentralDirectory $zips[0])
    AssertTrue ((@($records | ForEach-Object { $_.Name }) -join ',') -ceq 'B.dll,Z~.cmd,_under.txt,a.json,b.txt') "The writer must order entries ordinally; got $(@($records | ForEach-Object { $_.Name }) -join ', ')."
    $dosFixed = ConvertTo-IFDosDateTime $epochFixed
    AssertTrue ($dosFixed.Date -eq 0x5D86 -and $dosFixed.Time -eq 0x14C3) "DOS time of 2026-12-06T02:38:07Z must be date 0x5D86, time 0x14C3; got $('0x{0:X4}' -f $dosFixed.Date), $('0x{0:X4}' -f $dosFixed.Time)."
    foreach ($record in $records) { Assert-ReproducibleRecord $record $dosFixed }
    $floor = ConvertTo-IFDosDateTime 0
    AssertTrue ($floor.Date -eq 0x21 -and $floor.Time -eq 0) 'Times before 1980 must clamp to 1980-01-01 00:00:00 (DOS date 0x0021).'
    # The .NET reader opens it and gets the same bytes back.
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($zips[0])
    try {
        foreach ($entry in $archive.Entries) {
            $reader = $entry.Open(); $buffer = New-Object IO.MemoryStream
            try { $reader.CopyTo($buffer) } finally { $reader.Dispose() }
            $expected = $golden[$entry.FullName]
            if ($expected -isnot [byte[]]) { $expected = $utf8.GetBytes($expected) }
            AssertTrue ([Convert]::ToBase64String($buffer.ToArray()) -ceq [Convert]::ToBase64String($expected)) "Zip entry $($entry.FullName) must read back unchanged."
        }
    } finally { $archive.Dispose() }
    # Refusals: a subfolder, an existing zip, a non-ASCII name; none leaves a partial zip behind.
    $nested = Join-Path $work 'nested'
    New-Item -ItemType Directory -Path (Join-Path $nested 'sub') -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $nested 'x.txt'), 'x', $utf8)
    $failure = $null
    try { Write-IFReproducibleZip -SourceDir $nested -Path (Join-Path $work 'nested.zip') -SourceDateEpoch $epochFixed } catch { $failure = $_.Exception.Message }
    AssertTrue ($null -ne $failure -and $failure.Contains('must be flat') -and -not (Test-Path -LiteralPath (Join-Path $work 'nested.zip'))) "A folder with a subfolder must be refused. Got: $failure"
    $failure = $null
    try { Write-IFReproducibleZip -SourceDir (Join-Path $work 'in-0') -Path $zips[0] -SourceDateEpoch $epochFixed } catch { $failure = $_.Exception.Message }
    AssertTrue ($null -ne $failure -and $failure.Contains('already exists') -and (Get-IFSha256 $zips[0]) -ceq $goldenSha) "An existing zip must be refused and kept. Got: $failure"
    $wide = Join-Path $work 'wide'
    New-Item -ItemType Directory -Path $wide | Out-Null
    [IO.File]::WriteAllText((Join-Path $wide ("caf" + [char]0xE9 + '.txt')), 'x', $utf8)
    $failure = $null
    try { Write-IFReproducibleZip -SourceDir $wide -Path (Join-Path $work 'wide.zip') -SourceDateEpoch $epochFixed } catch { $failure = $_.Exception.Message }
    AssertTrue ($null -ne $failure -and $failure.Contains('printable-ASCII') -and -not (Test-Path -LiteralPath (Join-Path $work 'wide.zip'))) "A non-ASCII file name must be refused without a partial zip. Got: $failure"
} finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
}

# build-info.json bytes: the same canonical JSON on 5.1 and 7 (ConvertTo-Json differs), CRLF, ordered keys.
$sample = [ordered]@{ s = "q`"b\c`te"; n = 1133870; big = [long]4294967296; t = $true; f = $false; z = $null; one = @('4.0.0.3169'); none = @(); o = [ordered]@{ k = 'v' }; e = [ordered]@{}; u = ('caf' + [char]0xE9) }
$expectedJson = '{|  "s": "q\"b\\c\te",|  "n": 1133870,|  "big": 4294967296,|  "t": true,|  "f": false,|  "z": null,|  "one": [|    "4.0.0.3169"|  ],|  "none": [],|  "o": {|    "k": "v"|  },|  "e": {},|  "u": "caf\u00e9"|}' -replace '\|', "`r`n"
AssertTrue ((ConvertTo-IFCanonicalJson $sample) -ceq $expectedJson) "ConvertTo-IFCanonicalJson must give the canonical bytes; got:`n$(ConvertTo-IFCanonicalJson $sample)"
$failure = $null
try { ConvertTo-IFCanonicalJson @{ a = 1 } | Out-Null } catch { $failure = $_.Exception.Message }
AssertTrue ($null -ne $failure -and $failure.Contains('ordered dictionary')) "An unordered hashtable must be refused (its key order is not fixed). Got: $failure"
$failure = $null
try { ConvertTo-IFCanonicalJson ([ordered]@{ d = 1.5 }) | Out-Null } catch { $failure = $_.Exception.Message }
AssertTrue ($null -ne $failure -and $failure.Contains('does not write')) "A floating-point value must be refused (its text is culture- and runtime-dependent). Got: $failure"

# The packaging code: the reproducible writer, not CreateFromDirectory or ConvertTo-Json; LICENSE pinned to CRLF.
$releaseBuild = Read-Text (Join-Path $repo 'scripts/SE2.ReleaseBuild.ps1')
$packageFunction = [regex]::Match($releaseBuild, '(?s)function New-IFPlayerReleasePackage.*?(?=\r?\nfunction |\z)').Value
AssertTrue ($packageFunction.Contains('Write-IFReproducibleZip -SourceDir $StageDir') -and $packageFunction.Contains('ConvertTo-IFCanonicalJson $info') -and $packageFunction -notmatch 'CreateFromDirectory|ConvertTo-Json|Sort-Object') 'New-IFPlayerReleasePackage must write the zip with Write-IFReproducibleZip, build-info.json with ConvertTo-IFCanonicalJson and order files ordinally (no CreateFromDirectory, ConvertTo-Json or Sort-Object).'
AssertTrue ((Read-Text (Join-Path $repo '.gitattributes')) -match '(?m)^LICENSE text eol=crlf\s*$') '.gitattributes must pin LICENSE to CRLF: it ships as LICENSE.txt, and Linux and Windows checkouts must zip the same bytes.'
$ciText = Read-Text (Join-Path $repo '.github/workflows/ci.yml')
AssertTrue ($ciText -match 'os: \[[^\]]*ubuntu-latest[^\]]*\]' -and $ciText -match 'os: \[[^\]]*windows-latest[^\]]*\]') 'ci.yml must run the PowerShell 7 script checks (this script included) on ubuntu-latest and windows-latest, so the golden bytes are checked on Linux and Windows.'
Write-Host 'PASS: reproducible zip (golden zip bytes from two copies at other file times and creation order; ordinal, stored, commit time, no attributes; DOS time and 1980 clamp; .NET reads it back; refuses folders, existing zips and non-ASCII names; canonical build-info JSON golden; packaging uses both; LICENSE pinned to CRLF).'
