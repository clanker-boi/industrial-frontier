# Checks scripts/Test-GameCompat.ps1 (the offline game-compatibility check, docs/integration/GAME-COMPAT.md) end to
# end. PowerShell 5.1 and 7, hosted-safe:
#   1. Synthetic: compiles an original stand-in game assembly in two builds (v1 with Widget.X, v2 without) and a
#      stand-in plugin against v1, all with the SDK's C# compiler into the git-ignored artifacts/ folder, lays both builds out as
#      reference-stub folders (with ref-stubs.json), and requires PASS (exit 0) against v1 and a reported
#      MissingMember (exit 1, JSON report) against v2. No game DLL or real stub is used.
#   2. -SkipIfNoGame prints SKIP and exits 0 when there is no game build, and the check fails without it.
#   3. Game-dependent: only when an SE2 installation is found (never on hosted runners), builds the Player and Dev
#      plugins and the Dev LedgerDriver against it and requires PASS. Otherwise prints SKIP.
param([string]$DotNet = 'dotnet')
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.Common.ps1')
function AssertTrue([bool]$ok, [string]$why) { if (-not $ok) { throw "FAIL: $why" } }
$shell = (Get-Process -Id $PID).Path
$script = Join-Path $repo 'scripts/Test-GameCompat.ps1'

function Invoke-Check([string[]]$Arguments) {
    # Windows PowerShell 5.1 turns redirected native stderr into a terminating error under Stop; the exit code decides.
    $ErrorActionPreference = 'Continue'
    $output = @(& $shell -NoProfile -ExecutionPolicy Bypass -File $script @Arguments -DotNet $DotNet 2>&1 | ForEach-Object { "$_" })
    return [pscustomobject]@{ Code = $LASTEXITCODE; Text = ($output -join "`n") }
}

# The synthetic assemblies are compiled with the SDK's own C# compiler (csc.dll), which names each assembly after its
# output file, as the game's assemblies are. (PowerShell 7's Add-Type gives the assembly a random name.)
$sdkVersion = (@(& $DotNet --version) | Select-Object -First 1).Trim()
$sdkLine = @(& $DotNet --list-sdks | Where-Object { $_ -like "$sdkVersion *" }) | Select-Object -First 1
AssertTrue ($null -ne $sdkLine) "Cannot find SDK $sdkVersion in dotnet --list-sdks."
$csc = Join-Path ($sdkLine -replace '^\S+\s+\[(.*)\]\s*$', '$1') "$sdkVersion/Roslyn/bincore/csc.dll"
$runtimeLine = @(& $DotNet --list-runtimes | Where-Object { $_ -like 'Microsoft.NETCore.App *' }) | Select-Object -Last 1
AssertTrue ((Test-Path -LiteralPath $csc) -and $null -ne $runtimeLine) 'Cannot find the C# compiler or the .NET runtime.'
$runtimeDir = Join-Path ($runtimeLine -replace '^\S+\s+\S+\s+\[(.*)\]\s*$', '$1') (($runtimeLine -split '\s+')[1])
function New-SyntheticAssembly([string]$Source, [string]$Output, [string]$Reference) {
    # Windows PowerShell 5.1 turns redirected native stderr into a terminating error under Stop; the exit code decides.
    $ErrorActionPreference = 'Continue'
    $arguments = @('exec', $csc, '/noconfig', '/nostdlib+', '/nologo', '/target:library', "/out:$Output",
        "/reference:$(Join-Path $runtimeDir 'System.Private.CoreLib.dll')", "/reference:$(Join-Path $runtimeDir 'System.Runtime.dll')")
    if ($Reference) { $arguments += "/reference:$Reference" }
    $command = @(& $DotNet @arguments $Source 2>&1 | ForEach-Object { "$_" })
    AssertTrue ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $Output)) "Could not compile $([IO.Path]::GetFileName($Output)): $($command -join ' ')"
}

$fixture = Join-Path $repo ('artifacts/script-fixtures/compat-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixture | Out-Null
try {
    $v1 = Join-Path $fixture 'game-v1'
    $v2 = Join-Path $fixture 'game-v2'
    $pluginDir = Join-Path $fixture 'plugin'
    New-Item -ItemType Directory -Path $v1, $v2, $pluginDir | Out-Null
    'namespace Game2.Fixture { public class Widget { public int Count; public void X() { } } }' | Set-Content -LiteralPath (Join-Path $fixture 'v1.cs')
    'namespace Game2.Fixture { public class Widget { public int Count; } }' | Set-Content -LiteralPath (Join-Path $fixture 'v2.cs')
    'namespace Fixture.Plugin { public static class User { public static int Use() { var w = new Game2.Fixture.Widget(); w.X(); return w.Count; } } }' |
        Set-Content -LiteralPath (Join-Path $fixture 'plugin.cs')
    New-SyntheticAssembly (Join-Path $fixture 'v1.cs') (Join-Path $v1 'Game2.Fixture.dll') ''
    New-SyntheticAssembly (Join-Path $fixture 'v2.cs') (Join-Path $v2 'Game2.Fixture.dll') ''
    $plugin = Join-Path $pluginDir 'Fixture.Plugin.dll'
    New-SyntheticAssembly (Join-Path $fixture 'plugin.cs') $plugin (Join-Path $v1 'Game2.Fixture.dll')
    foreach ($dir in @($v1, $v2)) {
        '{"schemaVersion":1,"kind":"se2-reference-stubs","steamBuildId":"1","gameVersion":"0.0.0.1"}' | Set-Content -LiteralPath (Join-Path $dir 'ref-stubs.json')
    }

    # ---- 1. Synthetic pass and break -----------------------------------------------------------------------------
    $pass = Invoke-Check @('-GameDir', $v1, '-Plugin', $plugin)
    AssertTrue ($pass.Code -eq 0) "Expected PASS (exit 0) against v1, got exit $($pass.Code): $($pass.Text)"
    AssertTrue ($pass.Text.Contains('RESULT: PASS')) "The v1 run did not report PASS: $($pass.Text)"
    AssertTrue ($pass.Text.Contains('Game2.Fixture (0.0.0.0): 1 types, 3 members, ok')) "The v1 run did not count the referenced type and members: $($pass.Text)"

    $json = Join-Path $fixture 'report.json'
    $fail = Invoke-Check @('-GameDir', $v2, '-Plugin', $plugin, '-JsonReport', $json)
    AssertTrue ($fail.Code -eq 1) "Expected FAIL (exit 1) against v2, got exit $($fail.Code): $($fail.Text)"
    AssertTrue ($fail.Text.Contains('RESULT: FAIL')) "The v2 run did not report FAIL: $($fail.Text)"
    AssertTrue ($fail.Text -match 'MissingMember\s+Game2\.Fixture\.Widget::X') "The v2 run did not name the removed member: $($fail.Text)"
    AssertTrue ($fail.Text.Contains('used by Fixture.Plugin.User::Use')) "The v2 run did not name the plugin method that uses it: $($fail.Text)"
    $report = Get-Content -LiteralPath $json -Raw | ConvertFrom-Json
    AssertTrue ($report.passed -eq $false -and @($report.plugins).Count -eq 1) 'The JSON report does not record the failure.'
    $problems = @($report.plugins[0].problems)
    AssertTrue ($problems.Count -eq 1 -and $problems[0].kind -eq 'MissingMember' -and $problems[0].target -eq 'Game2.Fixture.Widget::X') "Unexpected JSON problems: $(@($problems | ConvertTo-Json -Depth 4))"
    $raw = Get-Content -LiteralPath $json -Raw
    AssertTrue (-not $raw.Contains($fixture) -and -not $raw.Contains($fixture.Replace('\', '\\'))) 'The JSON report leaked a local path.'

    # ---- 1b. -Package: exactly the allow-listed DLLs, all of them checked ----------------------------------------
    # Synthetic stand-ins named like the shipped DLLs (csc names each assembly after its output file).
    $packed = Join-Path $fixture 'packed'
    New-Item -ItemType Directory -Path $packed | Out-Null
    'namespace IndustrialFrontier.Core { public static class Stand { public static int In() { return 1; } } }' | Set-Content -LiteralPath (Join-Path $fixture 'core.cs')
    New-SyntheticAssembly (Join-Path $fixture 'plugin.cs') (Join-Path $packed 'IndustrialFrontier.SE2.Plugin.dll') (Join-Path $v1 'Game2.Fixture.dll')
    New-SyntheticAssembly (Join-Path $fixture 'core.cs') (Join-Path $packed 'IndustrialFrontier.Core.dll') ''
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    # Entries: a hashtable of entry name -> file, or an array of @(name, file) pairs (which may repeat a name).
    function New-Package([string]$Name, $Entries) {
        $zipPath = Join-Path $fixture $Name
        $pairs = New-Object System.Collections.ArrayList
        if ($Entries -is [hashtable]) { foreach ($key in $Entries.Keys) { [void]$pairs.Add(@($key, $Entries[$key])) } }
        else { foreach ($pair in $Entries) { [void]$pairs.Add($pair) } }
        $zip = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
        try { foreach ($pair in $pairs) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $pair[1], $pair[0]) } } finally { $zip.Dispose() }
        return $zipPath
    }
    $pluginFile = Join-Path $packed 'IndustrialFrontier.SE2.Plugin.dll'
    $coreFile = Join-Path $packed 'IndustrialFrontier.Core.dll'
    $readme = Join-Path $fixture 'README.txt'
    'readme' | Set-Content -LiteralPath $readme
    $good = New-Package 'good.zip' @{ 'IndustrialFrontier.SE2.Plugin.dll' = $pluginFile; 'IndustrialFrontier.Core.dll' = $coreFile; 'README.txt' = $readme }
    $packagePass = Invoke-Check @('-GameDir', $v1, '-Package', $good)
    AssertTrue ($packagePass.Code -eq 0 -and $packagePass.Text.Contains('RESULT: PASS (2 plugin DLL(s)')) "A package of exactly the allow-listed DLLs must pass against v1: exit $($packagePass.Code) $($packagePass.Text)"
    $packageBreak = Invoke-Check @('-GameDir', $v2, '-Package', $good)
    AssertTrue ($packageBreak.Code -eq 1 -and $packageBreak.Text -match 'MissingMember\s+Game2\.Fixture\.Widget::X') "The packaged plugin's break against v2 must be reported: exit $($packageBreak.Code) $($packageBreak.Text)"
    $refusedCases = @(
        @{ Label = 'an extra DLL'; Expect = 'contains Extra.dll'; Entries = @{ 'IndustrialFrontier.SE2.Plugin.dll' = $pluginFile; 'IndustrialFrontier.Core.dll' = $coreFile; 'Extra.dll' = $coreFile } },
        @{ Label = 'a DLL in a subfolder'; Expect = 'contains lib/IndustrialFrontier.Core.dll'; Entries = @{ 'IndustrialFrontier.SE2.Plugin.dll' = $pluginFile; 'IndustrialFrontier.Core.dll' = $coreFile; 'lib/IndustrialFrontier.Core.dll' = $coreFile } },
        @{ Label = 'a PE file without a DLL name'; Expect = 'contains notes.bin'; Entries = @{ 'IndustrialFrontier.SE2.Plugin.dll' = $pluginFile; 'IndustrialFrontier.Core.dll' = $coreFile; 'notes.bin' = $coreFile } },
        @{ Label = 'a missing allow-listed DLL'; Expect = 'has no IndustrialFrontier.Core.dll'; Entries = @{ 'IndustrialFrontier.SE2.Plugin.dll' = $pluginFile } },
        @{ Label = 'a duplicate entry'; Expect = 'more than one entry named IndustrialFrontier.Core.dll'; Entries = @(
                @('IndustrialFrontier.SE2.Plugin.dll', $pluginFile), @('IndustrialFrontier.Core.dll', $coreFile), @('IndustrialFrontier.Core.dll', $pluginFile)) },
        @{ Label = 'a duplicate entry differing in case'; Expect = 'more than one entry named industrialfrontier.core.dll'; Entries = @(
                @('IndustrialFrontier.SE2.Plugin.dll', $pluginFile), @('IndustrialFrontier.Core.dll', $coreFile), @('industrialfrontier.core.dll', $pluginFile)) }
    )
    $index = 0
    foreach ($case in $refusedCases) {
        $zipPath = New-Package ("refused-$index.zip") $case.Entries
        $index++
        $refused = Invoke-Check @('-GameDir', $v1, '-Package', $zipPath)
        AssertTrue ($refused.Code -eq 1 -and $refused.Text.Contains($case.Expect) -and $refused.Text.Contains('RESULT: FAIL')) "A package with $($case.Label) must fail (exit 1, '$($case.Expect)'): exit $($refused.Code) $($refused.Text)"
    }
    # The checker build fails after the package was extracted: the extracted folder must still be removed (below).
    $brokenCode = & {
        $ErrorActionPreference = 'Continue'
        $null = @(& $shell -NoProfile -ExecutionPolicy Bypass -File $script -GameDir $v1 -Package $good -DotNet (Join-Path $fixture 'no-such-dotnet.exe') 2>&1)
        $LASTEXITCODE
    }
    AssertTrue ($brokenCode -ne 0) "A failing checker build must fail the check: exit $brokenCode"
    $both = Invoke-Check @('-GameDir', $v1, '-Package', $good, '-Plugin', $plugin)
    AssertTrue ($both.Code -ne 0 -and $both.Text.Contains('cannot be combined')) "-Package with -Plugin must be refused: exit $($both.Code) $($both.Text)"
    AssertTrue (@(Get-ChildItem -LiteralPath (Join-Path $repo '.local/compat-check') -Directory -Filter 'package-*' -ErrorAction SilentlyContinue).Count -eq 0) 'The extracted package folder must be removed.'

    # ---- 2. No game build ----------------------------------------------------------------------------------------
    $nowhere = Join-Path $fixture 'not-a-game'
    New-Item -ItemType Directory -Path $nowhere | Out-Null
    $skip = Invoke-Check @('-GameDir', $nowhere, '-Plugin', $plugin, '-SkipIfNoGame')
    AssertTrue ($skip.Code -eq 0 -and $skip.Text.Contains('SKIP:')) "-SkipIfNoGame must print SKIP and exit 0: exit $($skip.Code) $($skip.Text)"
    $noSkip = Invoke-Check @('-GameDir', $nowhere, '-Plugin', $plugin)
    AssertTrue ($noSkip.Code -ne 0) 'Without -SkipIfNoGame a missing game build must fail.'
    $missingPlugin = Invoke-Check @('-GameDir', $v1, '-Plugin', (Join-Path $fixture 'absent.dll'))
    AssertTrue ($missingPlugin.Code -ne 0 -and $missingPlugin.Text.Contains('Plugin DLL not found')) 'A missing plugin DLL must fail.'
} finally {
    Remove-Item -LiteralPath $fixture -Recurse -Force -ErrorAction SilentlyContinue
}

# ---- 3. The real installation, when there is one ---------------------------------------------------------------
$installed = $null
try { $installed = Resolve-SE2Installation } catch { $installed = $null }
if ($null -eq $installed) {
    Write-Host 'SKIP: no SE2 installation on this machine; the Player/Dev check against the installed game did not run.'
} else {
    $real = Invoke-Check @('-GameDir', $installed.Game2Dir)
    AssertTrue ($real.Code -eq 0) "The Player and Dev plugins and the Dev LedgerDriver do not match the installed game (exit $($real.Code)):`n$($real.Text)"
    AssertTrue ($real.Text.Contains('Plugin Dev/IndustrialFrontier.SE2.LedgerDriver.dll') -and $real.Text.Contains('IndustrialFrontier.SE2.Plugin (first-party, beside the DLL)')) "The Dev LedgerDriver must be checked, with the plugin beside it as first-party:`n$($real.Text)"
    Write-Host "Installed game (Steam build $($installed.SteamBuildId)): Player and Dev plugins and the Dev LedgerDriver PASS."
}

# ---- Documentation and wiring ----------------------------------------------------------------------------------
$doc = Get-Content -LiteralPath (Join-Path $repo 'docs/integration/GAME-COMPAT.md') -Raw
AssertTrue ($doc.Contains('scripts/Test-GameCompat.ps1') -and $doc.Contains('-CompatPlugin')) 'docs/integration/GAME-COMPAT.md must document the script and the update-day flow.'
Write-Host 'PASS: offline compatibility check (synthetic v1 pass, v2 missing member reported with exit 1 and JSON, -Package allow-list, skip without a game).'
# The expected-failure runs above leave a non-zero $LASTEXITCODE; CI runs these scripts in one shell that exits with it.
$global:LASTEXITCODE = 0
