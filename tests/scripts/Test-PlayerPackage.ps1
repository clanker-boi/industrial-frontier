# R00.5 phase 2: the player-package check. PowerShell 5.1 and 7; needs the .NET SDK, never a game DLL.
#
#   Test-PlayerPackage.ps1 -Package <zip or folder>   Checks one player package and throws on any violation.
#                                                     The release script (phase 7) and release-verify run this.
#   ... -Package <zip or folder> -Release              Also requires the plugin's release-readiness marker
#                                                     (IF.PlayerLedgerDeclare=on-saved-entry, set by phase 4).
#                                                     A plugin without it fails here.
#   Test-PlayerPackage.ps1                            Self-test (CI): builds a clean package from the
#                                                     doubles-compiled Player DLL, asserts it passes, then plants
#                                                     each violation in turn and asserts each one fails.
#
# The rules live in scripts/SE2.PlayerPackage.ps1: the file allowlist, assembly identity and public keys, PDBs,
# Dev-flavor markers, dev-only types, members and strings, friend assemblies, driver and playtest assemblies,
# build-info.json fields and hashes, SHA256SUMS.txt, and local paths, user names, SteamIDs and secrets in text.
# The doubles DLLs and the planted assemblies are throwaway test outputs in a temp folder: never shipped.
param(
    [string]$Package,
    # Release mode: also fail closed unless the plugin carries the phase 4 release-readiness marker.
    [switch]$Release,
    [string]$DotNet = 'dotnet',
    # A prebuilt tests/IndustrialFrontier.AssemblyPolicy DLL; built on demand when omitted.
    [string]$Tool
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
# The fixtures use the source's own mod version, so a version bump needs no test edit.
$fixtureModVersion = ([xml](Get-Content -LiteralPath (Join-Path $repo 'src/IndustrialFrontier.SE2.Plugin/PluginVersion.props') -Raw)).Project.PropertyGroup.IFModVersion
. (Join-Path $repo 'scripts/SE2.PlayerPackage.ps1')

function Get-ReleaseViolations([string]$Path, [string]$ToolPath) {
    $item = Get-Item -LiteralPath $Path -Force
    $plugin = $null; $temp = $null; $infoText = $null
    try {
        if ($item.PSIsContainer) {
            $plugin = Join-Path $item.FullName 'IndustrialFrontier.SE2.Plugin.dll'
            $infoPath = Join-Path $item.FullName 'build-info.json'
            if (Test-Path -LiteralPath $infoPath -PathType Leaf) { $infoText = Get-Content -LiteralPath $infoPath -Raw -Encoding UTF8 }
        } else {
            Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
            $zip = [IO.Compression.ZipFile]::OpenRead($item.FullName)
            try {
                $infoEntry = @($zip.Entries | Where-Object { $_.FullName -ceq 'build-info.json' }) | Select-Object -First 1
                if ($null -ne $infoEntry) {
                    $reader = New-Object IO.StreamReader($infoEntry.Open(), [Text.Encoding]::UTF8)
                    try { $infoText = $reader.ReadToEnd() } finally { $reader.Dispose() }
                }
                $entry = @($zip.Entries | Where-Object { $_.FullName -ceq 'IndustrialFrontier.SE2.Plugin.dll' }) | Select-Object -First 1
                if ($null -ne $entry) {
                    $temp = Join-Path ([IO.Path]::GetTempPath()) ('if-release-check-' + [Guid]::NewGuid().ToString('N') + '.dll')
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $temp)
                    $plugin = $temp
                }
            } finally { $zip.Dispose() }
        }
        $found = @()
        if ($null -eq $infoText) { $found += 'Release check: the package has no build-info.json.' } else { $found += @(Get-IFReleaseBuildInfoViolations $infoText) }
        if (-not $plugin -or -not (Test-Path -LiteralPath $plugin)) { return @($found + 'Release check: the package has no IndustrialFrontier.SE2.Plugin.dll.') }
        $dump = Get-IFAssemblyDump $DotNet $ToolPath $plugin
        if ($null -eq $dump) { return @($found + 'Release check: IndustrialFrontier.SE2.Plugin.dll is not a managed assembly.') }
        return @($found + @(Get-IFReleaseReadinessViolations $dump))
    } finally {
        if ($temp -and (Test-Path -LiteralPath $temp)) { Remove-Item -LiteralPath $temp -Force }
    }
}

function Invoke-Check([string]$Path, [string]$ToolPath) {
    $violations = @(Get-IFPlayerPackageViolations $Path $DotNet $ToolPath)
    if ($Release) { $violations += @(Get-ReleaseViolations $Path $ToolPath) }
    $name = Split-Path $Path -Leaf
    if ($violations.Count -gt 0) {
        throw ("FAIL: player package '$name' has $($violations.Count) violation(s):" + [Environment]::NewLine +
            (($violations | ForEach-Object { "  - $_" }) -join [Environment]::NewLine))
    }
    Write-Host "PASS: player package '$name' (allowlist, assembly identity, no dev content, build-info and checksums, clean text)."
}

if ($Package) {
    $toolDir = $null
    try {
        if (-not $Tool) {
            $toolDir = Join-Path ([IO.Path]::GetTempPath()) ('if-package-tool-' + [Guid]::NewGuid().ToString('N'))
            $Tool = Build-IFAssemblyPolicyTool $DotNet $repo $toolDir
        }
        Invoke-Check ([IO.Path]::GetFullPath($Package)) $Tool
    } finally {
        if ($toolDir -and (Test-Path -LiteralPath $toolDir)) { Remove-Item -LiteralPath $toolDir -Recurse -Force }
    }
    return
}

# ---------------------------------------------------------------------------------------------------------------
# Self-test
# ---------------------------------------------------------------------------------------------------------------
function AssertTrue([bool]$ok, [string]$why) { if (-not $ok) { throw "FAIL: $why" } }
$utf8 = New-Object Text.UTF8Encoding($false)
function Write-Text([string]$Path, [string]$Text) { [IO.File]::WriteAllText($Path, $Text, $utf8) }
function Invoke-DotNetBuild([string[]]$Arguments) {
    $output = @(& $DotNet @Arguments | ForEach-Object { "$_" })
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) failed (exit $LASTEXITCODE): $($output -join [Environment]::NewLine)" }
}
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$work = Join-Path ([IO.Path]::GetTempPath()) ('if-player-package-test-' + [Guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Path $work | Out-Null
    $Tool = Build-IFAssemblyPolicyTool $DotNet $repo (Join-Path $work 'tool')
    $doubles = Join-Path $repo 'tests/IndustrialFrontier.SE2.PluginDoubles/IndustrialFrontier.SE2.PluginDoubles.csproj'
    # The clean Player DLL claims the synthetic game build its build-info.json names (the phase 6 override path);
    # "PlayerNoGame" is the same Player source built without a game, so its IF.* metadata is "unknown".
    Invoke-DotNetBuild @('build', $doubles, '-c', 'Player', '-p:IFBuiltAgainstGame=4.0.0.3169', '-p:IFSteamBuild=26536832', '-nologo', '-v', 'q', '-o', (Join-Path $work 'Player'))
    Invoke-DotNetBuild @('build', $doubles, '-c', 'Player', '-nologo', '-v', 'q', '-o', (Join-Path $work 'PlayerNoGame'))
    Invoke-DotNetBuild @('build', $doubles, '-c', 'Dev', '-nologo', '-v', 'q', '-o', (Join-Path $work 'Dev'))
    $playerDll = Join-Path $work 'Player/IndustrialFrontier.SE2.Plugin.dll'
    $noGameDll = Join-Path $work 'PlayerNoGame/IndustrialFrontier.SE2.Plugin.dll'
    $coreDll = Join-Path $work 'Player/IndustrialFrontier.Core.dll'
    $devDll = Join-Path $work 'Dev/IndustrialFrontier.SE2.Plugin.dll'

    # Two tiny ORIGINAL assemblies to plant: a stand-in "LedgerDriver" (a forbidden type, a dev user string and
    # a friend-assembly attribute), and an impostor that borrows a game assembly's simple name and is
    # public-signed with the published ECMA neutral key (no private key exists or is needed).
    $plant = Join-Path $work 'plant'
    New-Item -ItemType Directory -Path $plant | Out-Null
    Write-Text (Join-Path $plant 'Directory.Build.props') '<Project />'
    Write-Text (Join-Path $plant 'Directory.Build.targets') '<Project />'
    $driverDir = Join-Path $plant 'driver'; $gameDir = Join-Path $plant 'game'; $probeDir = Join-Path $plant 'probe'
    New-Item -ItemType Directory -Path $driverDir, $gameDir, $probeDir | Out-Null
    # A stand-in for the test-only save probe (PlayerLateDeclare): its own assembly name and config variable.
    Write-Text (Join-Path $probeDir 'Probe.csproj') '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net9.0</TargetFramework><AssemblyName>IndustrialFrontier.SE2.SaveProbe</AssemblyName><DebugType>none</DebugType></PropertyGroup></Project>'
    Write-Text (Join-Path $probeDir 'Probe.cs') 'namespace IndustrialFrontier.SE2.SaveProbe { public static class Planted { public static string Variable() => "IF_R00_SAVE_PROBE_CONFIG"; } }'
    Write-Text (Join-Path $driverDir 'Driver.csproj') '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net9.0</TargetFramework><AssemblyName>IndustrialFrontier.SE2.LedgerDriver</AssemblyName><DebugType>none</DebugType></PropertyGroup></Project>'
    Write-Text (Join-Path $driverDir 'Driver.cs') ('[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("IndustrialFrontier.SE2.LedgerDriver.Tests")]' + "`n" +
        'namespace IndustrialFrontier.SE2.LedgerDriver { public interface ILedgerFixturePlanter { } public static class Planted { public static string Flag() => "-hiddenWindow"; } }')
    [IO.File]::WriteAllBytes((Join-Path $gameDir 'ecma.snk'), [byte[]](0, 0, 0, 0, 0, 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0))
    Write-Text (Join-Path $gameDir 'Game.csproj') '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net9.0</TargetFramework><AssemblyName>VRage.Core</AssemblyName><SignAssembly>true</SignAssembly><PublicSign>true</PublicSign><AssemblyOriginatorKeyFile>ecma.snk</AssemblyOriginatorKeyFile></PropertyGroup></Project>'
    Write-Text (Join-Path $gameDir 'Game.cs') 'namespace Planted.Game { public static class Marker { public static int Value() => 1; } }'
    Invoke-DotNetBuild @('build', (Join-Path $driverDir 'Driver.csproj'), '-c', 'Player', '-nologo', '-v', 'q', '-o', (Join-Path $plant 'out-driver'))
    Invoke-DotNetBuild @('build', (Join-Path $gameDir 'Game.csproj'), '-nologo', '-v', 'q', '-o', (Join-Path $plant 'out-game'))
    Invoke-DotNetBuild @('build', (Join-Path $probeDir 'Probe.csproj'), '-c', 'Player', '-nologo', '-v', 'q', '-o', (Join-Path $plant 'out-probe'))
    $driverDll = Join-Path $plant 'out-driver/IndustrialFrontier.SE2.LedgerDriver.dll'
    $probeDll = Join-Path $plant 'out-probe/IndustrialFrontier.SE2.SaveProbe.dll'
    $gameDll = Join-Path $plant 'out-game/VRage.Core.dll'
    # Issue #96: a content-free driver stand-in (its assembly name and one benign type, nothing on the dev-content
    # lists), so a rejection proves the policy refuses the whole LedgerDriver assembly by identity, not by its content;
    # and a Core-named assembly that only references it.
    $bareDir = Join-Path $plant 'bare'; $userDir = Join-Path $plant 'user'
    New-Item -ItemType Directory -Path $bareDir, $userDir | Out-Null
    Write-Text (Join-Path $bareDir 'Bare.csproj') '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net9.0</TargetFramework><AssemblyName>IndustrialFrontier.SE2.LedgerDriver</AssemblyName><DebugType>none</DebugType></PropertyGroup></Project>'
    Write-Text (Join-Path $bareDir 'Bare.cs') 'namespace Planted.Bare { public static class Benign { public static int Value() => 1; } }'
    Write-Text (Join-Path $userDir 'User.csproj') ('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net9.0</TargetFramework><AssemblyName>IndustrialFrontier.Core</AssemblyName><DebugType>none</DebugType></PropertyGroup>' +
        '<ItemGroup><ProjectReference Include="../bare/Bare.csproj" /></ItemGroup></Project>')
    Write-Text (Join-Path $userDir 'User.cs') 'namespace Planted.User { public static class Uses { public static int Value() => Planted.Bare.Benign.Value(); } }'
    Invoke-DotNetBuild @('build', (Join-Path $bareDir 'Bare.csproj'), '-c', 'Player', '-nologo', '-v', 'q', '-o', (Join-Path $plant 'out-bare'))
    Invoke-DotNetBuild @('build', (Join-Path $userDir 'User.csproj'), '-c', 'Player', '-nologo', '-v', 'q', '-o', (Join-Path $plant 'out-user'))
    $bareDriverDll = Join-Path $plant 'out-bare/IndustrialFrontier.SE2.LedgerDriver.dll'
    $driverUserDll = Join-Path $plant 'out-user/IndustrialFrontier.Core.dll'

    $zipName = "IndustrialFrontier-$fixtureModVersion-se2-4.0.0.3169.zip"
    $userPath = 'C:\Users\' + 'example-user\Documents\IndustrialFrontier'    # synthetic, not this machine
    $steamId = '7656119' + '8000000001'                                       # synthetic SteamID64 shape
    $token = 'ghp_' + ('x' * 36)                                               # synthetic token shape

    function New-CleanFiles([string]$Dir) {
        New-Item -ItemType Directory -Path $Dir | Out-Null
        Copy-Item -LiteralPath $playerDll -Destination (Join-Path $Dir 'IndustrialFrontier.SE2.Plugin.dll')
        Copy-Item -LiteralPath $coreDll -Destination (Join-Path $Dir 'IndustrialFrontier.Core.dll')
        Write-Text (Join-Path $Dir 'launch.cmd') ("@echo off`r`npowershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0Launch-IndustrialFrontier.ps1`" %*`r`n")
        Write-Text (Join-Path $Dir 'README.txt') ("Industrial Frontier (self-test fixture)`r`n" +
            "Steam Launch Options: `"-plugins:C:\Users\<you>\Documents\IndustrialFrontier\0.2.0\IndustrialFrontier.SE2.Plugin.dll`"`r`n" +
            "Logs: %APPDATA%\SpaceEngineers2\Temp\Logs\  Settings: %APPDATA%\SpaceEngineers2\IndustrialFrontier\`r`n" +
            "This package contains no game files.`r`n")
        Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination (Join-Path $Dir 'LICENSE.txt')
    }
    function New-BuildInfo([string]$Dir) {
        $files = @(Get-ChildItem -LiteralPath $Dir -File -Force | Where-Object { $_.Name -cne 'build-info.json' -and $_.Name -cne 'SHA256SUMS.txt' } |
            Sort-Object Name | ForEach-Object { [ordered]@{ name = $_.Name; sha256 = (Get-IFSha256 $_.FullName) } })
        [ordered]@{
            schemaVersion = 2; kind = 'se2-plugin'; flavor = 'player'; modVersion = $fixtureModVersion
            sourceCommit = ('0123456789abcdef' * 3).Substring(0, 40); sourceTag = "v$fixtureModVersion"
            game = [ordered]@{ appId = 1133870; steamBuildId = '26536832'; builtAgainst = '4.0.0.3169'; minimum = '4.0.0.3169'; testedOn = @('4.0.0.3169') }
            runtime = [ordered]@{ tfm = 'net9.0' }; ledgerSchema = 3; files = $files
            checks = [ordered]@{ packagePolicy = 'passed'; retailCompile = 'not-run'; playerSmoke = 'not-run' }
        }
    }
    function Write-Manifests([string]$Dir, [scriptblock]$EditInfo) {
        $info = New-BuildInfo $Dir
        if ($EditInfo) { & $EditInfo $info }
        Write-Text (Join-Path $Dir 'build-info.json') ($info | ConvertTo-Json -Depth 6)
        $sums = @(Get-ChildItem -LiteralPath $Dir -File -Force | Where-Object { $_.Name -cne 'SHA256SUMS.txt' } | Sort-Object Name |
            ForEach-Object { "$(Get-IFSha256 $_.FullName)  $($_.Name)" })
        Write-Text (Join-Path $Dir 'SHA256SUMS.txt') (($sums -join "`n") + "`n")
    }
    $script:caseIndex = 0
    $script:rejected = 0
    # Builds a package (planting with $Before before the manifests, $EditInfo inside build-info, $After once
    # the manifests are written), checks it and asserts the result. $Expect lists patterns that must each match
    # a violation; no patterns means the package must pass.
    function Invoke-Case([string]$Label, [string[]]$Expect = @(), [scriptblock]$Before, [scriptblock]$EditInfo, [scriptblock]$After, [string]$Zip) {
        $script:caseIndex++
        $dir = Join-Path $work ("case{0:D2}" -f $script:caseIndex)
        New-CleanFiles $dir
        if ($Before) { & $Before $dir }
        Write-Manifests $dir $EditInfo
        if ($After) { & $After $dir }
        $target = $dir
        if ($Zip) {
            $target = Join-Path (Join-Path $work ("zip{0:D2}" -f $script:caseIndex)) $Zip
            New-Item -ItemType Directory -Path (Split-Path $target -Parent) | Out-Null
            [IO.Compression.ZipFile]::CreateFromDirectory($dir, $target)
        }
        $violations = @(Get-IFPlayerPackageViolations $target $DotNet $Tool)
        if ($Expect.Count -eq 0) {
            AssertTrue ($violations.Count -eq 0) "$Label must pass, but failed with: $($violations -join ' | ')"
            Write-Host "PASS: $Label passes."
            return $target
        }
        AssertTrue ($violations.Count -gt 0) "$Label must fail, but passed."
        foreach ($pattern in $Expect) {
            $hit = @($violations | Where-Object { $_ -match $pattern })
            AssertTrue ($hit.Count -gt 0) "$Label failed, but without a message matching '$pattern'. Got: $($violations -join ' | ')"
        }
        $script:rejected++
        Write-Host "PASS: $Label is rejected: $(@($violations | Where-Object { $_ -match $Expect[0] })[0])"
    }
    function Set-ListedHash($info, [string]$name, [string]$hash) { foreach ($f in $info.files) { if ($f.name -ceq $name) { $f.sha256 = $hash } } }

    # ---- Clean packages pass --------------------------------------------------------------------------------
    Invoke-Case 'The clean Player package (folder)' | Out-Null
    $cleanZip = Invoke-Case 'The clean Player package (zip)' -Zip $zipName
    Invoke-Case 'The clean Player package with the optional launcher and NOTICE' -Before {
        param($d)
        Write-Text (Join-Path $d 'Launch-IndustrialFrontier.ps1') "param()`nWrite-Host 'self-test launcher placeholder'`n"
        Write-Text (Join-Path $d 'NOTICE.txt') "No game files are included.`n"
    } | Out-Null

    # ---- The planted violations the phase requires ------------------------------------------------------------
    Invoke-Case 'An extra file' @("'notes\.txt' is not in the player package allowlist: an unexpected file") -Before { param($d) Write-Text (Join-Path $d 'notes.txt') "extra`n" }
    Invoke-Case 'A game DLL name' @("'VRage\.Core\.dll' is not in the player package allowlist: a game or third-party file name", 'VRage\.Core\.dll is a game or third-party assembly') -Before {
        param($d) Copy-Item -LiteralPath $gameDll -Destination (Join-Path $d 'VRage.Core.dll') }
    Invoke-Case 'A game assembly under our file name' @("IndustrialFrontier\.Core\.dll is a game or third-party assembly \('VRage\.Core'\)", 'wrong assembly identity', "public key token 'b77a5c561934e089'", 'references or embeds a PDB') -Before {
        param($d) Copy-Item -LiteralPath $gameDll -Destination (Join-Path $d 'IndustrialFrontier.Core.dll') -Force }
    Invoke-Case 'A patching library' @("'0$($script:IFHarmonyName)\.dll' is not in the player package allowlist: a game or third-party file name") -Before {
        param($d) Write-Text (Join-Path $d "0$($script:IFHarmonyName).dll") 'synthetic, not a real library' }
    Invoke-Case 'A PDB' @("'IndustrialFrontier\.SE2\.Plugin\.pdb' is not in the player package allowlist: a PDB") -Before {
        param($d) Write-Text (Join-Path $d 'IndustrialFrontier.SE2.Plugin.pdb') 'synthetic symbols' }
    Invoke-Case 'The Dev DLL' @("IF\.Flavor 'dev'", 'dev-only content: InternalsVisibleTo IndustrialFrontier\.SE2\.LedgerDriver',
        'dev-only content: member IndustrialFrontier\.SE2\.Plugin\.LedgerRuntime::TryGrantFixtureWrites', "configuration 'Dev'") -Before {
        param($d) Copy-Item -LiteralPath $devDll -Destination (Join-Path $d 'IndustrialFrontier.SE2.Plugin.dll') -Force }
    Invoke-Case 'A whole Dev package (Dev DLL, dev flavor, -dev zip)' @('marks a Dev package', "flavor is 'dev'", "IF\.Flavor 'dev'") -Before {
        param($d) Copy-Item -LiteralPath $devDll -Destination (Join-Path $d 'IndustrialFrontier.SE2.Plugin.dll') -Force } -EditInfo { param($i) $i.flavor = 'dev' } -Zip "IndustrialFrontier-$fixtureModVersion-se2-4.0.0.3169-dev.zip"
    Invoke-Case 'A bad hash in build-info.json' @("build-info\.json hash mismatch for 'IndustrialFrontier\.Core\.dll'") -EditInfo { param($i) Set-ListedHash $i 'IndustrialFrontier.Core.dll' ('0' * 64) }
    Invoke-Case 'A bad hash in SHA256SUMS.txt' @("SHA256SUMS\.txt hash mismatch for 'IndustrialFrontier\.SE2\.Plugin\.dll'") -After {
        param($d)
        $path = Join-Path $d 'SHA256SUMS.txt'
        Write-Text $path ((Get-Content -LiteralPath $path -Raw) -replace '(?m)^[0-9a-f]{64}(?=  IndustrialFrontier\.SE2\.Plugin\.dll)', ('f' * 64))
    }
    Invoke-Case 'A file changed after hashing' @("build-info\.json hash mismatch for 'README\.txt'", "SHA256SUMS\.txt hash mismatch for 'README\.txt'") -After {
        param($d) Add-Content -LiteralPath (Join-Path $d 'README.txt') -Value 'tampered' }
    Invoke-Case 'A local path in build-info.json (file entry)' @('absolute local path') -EditInfo { param($i) $i.files[0].name = "$userPath\IndustrialFrontier.Core.dll" }
    Invoke-Case 'A local path in build-info.json (extra field)' @('absolute local path', "unexpected field 'sourceRoot'") -EditInfo { param($i) $i['sourceRoot'] = '/home/example-user/src/industrial-frontier' }
    Invoke-Case 'A driver DLL' @("'IndustrialFrontier\.SE2\.LedgerDriver\.dll' is not in the player package allowlist", 'is a dev/test assembly') -Before {
        param($d) Copy-Item -LiteralPath $driverDll -Destination (Join-Path $d 'IndustrialFrontier.SE2.LedgerDriver.dll') }
    Invoke-Case 'A save probe DLL' @("'IndustrialFrontier\.SE2\.SaveProbe\.dll' is not in the player package allowlist", 'is a dev/test assembly') -Before {
        param($d) Copy-Item -LiteralPath $probeDll -Destination (Join-Path $d 'IndustrialFrontier.SE2.SaveProbe.dll') }
    Invoke-Case 'A save probe assembly under the plugin file name' @('wrong assembly identity', 'is a dev/test assembly', 'IF_R00_SAVE_PROBE_CONFIG') -Before {
        param($d) Copy-Item -LiteralPath $probeDll -Destination (Join-Path $d 'IndustrialFrontier.SE2.Plugin.dll') -Force }
    Invoke-Case 'A driver assembly under the plugin file name' @('wrong assembly identity', 'dev-only content: type IndustrialFrontier\.SE2\.LedgerDriver\.ILedgerFixturePlanter',
        'dev-only content: string -hiddenWindow', 'dev-only content: InternalsVisibleTo', "IF\.Flavor ''") -Before {
        param($d) Copy-Item -LiteralPath $driverDll -Destination (Join-Path $d 'IndustrialFrontier.SE2.Plugin.dll') -Force }
    Invoke-Case 'A content-free driver DLL' @("'IndustrialFrontier\.SE2\.LedgerDriver\.dll' is not in the player package allowlist", 'is a dev/test assembly') -Before {
        param($d) Copy-Item -LiteralPath $bareDriverDll -Destination (Join-Path $d 'IndustrialFrontier.SE2.LedgerDriver.dll') }
    Invoke-Case 'A content-free driver assembly under the plugin file name' @('wrong assembly identity', 'IndustrialFrontier\.SE2\.Plugin\.dll is a dev/test assembly') -Before {
        param($d) Copy-Item -LiteralPath $bareDriverDll -Destination (Join-Path $d 'IndustrialFrontier.SE2.Plugin.dll') -Force }
    Invoke-Case 'A content-free driver assembly under the Core file name' @('wrong assembly identity', 'IndustrialFrontier\.Core\.dll is a dev/test assembly') -Before {
        param($d) Copy-Item -LiteralPath $bareDriverDll -Destination (Join-Path $d 'IndustrialFrontier.Core.dll') -Force }
    Invoke-Case 'A Core assembly that references the driver' @('reference IndustrialFrontier\.SE2\.LedgerDriver') -Before {
        param($d) Copy-Item -LiteralPath $driverUserDll -Destination (Join-Path $d 'IndustrialFrontier.Core.dll') -Force }

    # ---- Phase 6 metadata in the plugin DLL agrees with build-info.json ------------------------------------------
    Invoke-Case 'A plugin built without a game (IF.* metadata unknown)' @("IF\.BuiltAgainstGame 'unknown': it was built without a game", "IF\.SteamBuild 'unknown'") -Before {
        param($d) Copy-Item -LiteralPath $noGameDll -Destination (Join-Path $d 'IndustrialFrontier.SE2.Plugin.dll') -Force }
    Invoke-Case 'A builtAgainst that disagrees with IF.BuiltAgainstGame' @("IF\.BuiltAgainstGame '4\.0\.0\.3169', which does not match build-info\.json game\.builtAgainst '4\.0\.0\.3170'") -EditInfo {
        param($i) $i.game.builtAgainst = '4.0.0.3170'; $i.game.testedOn = @('4.0.0.3170') }
    Invoke-Case 'A steamBuildId that disagrees with IF.SteamBuild' @("IF\.SteamBuild '26536832', which does not match build-info\.json game\.steamBuildId '26536833'") -EditInfo {
        param($i) $i.game.steamBuildId = '26536833' }
    Invoke-Case 'A ledgerSchema that disagrees with IF.LedgerSchema' @("IF\.LedgerSchema '3', which does not match build-info\.json ledgerSchema '1'") -EditInfo {
        param($i) $i.ledgerSchema = 1 }
    Invoke-Case 'A modVersion that disagrees with the DLL version' @("mod version '$([regex]::Escape($fixtureModVersion))[^']*' does not match build-info\.json modVersion '9\.9\.9'") -EditInfo {
        param($i) $i.modVersion = '9.9.9'; $i.sourceTag = 'v9.9.9' }

    # ---- Further rules ---------------------------------------------------------------------------------------
    Invoke-Case 'A missing build-info.json field' @("missing the field 'sourceCommit'") -EditInfo { param($i) $i.Remove('sourceCommit') }
    Invoke-Case 'A missing nested build-info.json field' @("missing the field 'game\.minimum'") -EditInfo { param($i) $i.game.Remove('minimum') }
    Invoke-Case 'A missing required file' @("missing the required file 'README\.txt'") -Before { param($d) Remove-Item -LiteralPath (Join-Path $d 'README.txt') }
    Invoke-Case 'A missing LICENSE.txt' @("missing the required file 'LICENSE\.txt'") -Before { param($d) Remove-Item -LiteralPath (Join-Path $d 'LICENSE.txt') }
    Invoke-Case 'A build manifest (.deps.json)' @('a build manifest') -Before { param($d) Copy-Item -LiteralPath (Join-Path $work 'Player/IndustrialFrontier.SE2.Plugin.deps.json') -Destination $d }
    Invoke-Case 'A non-assembly under a DLL name' @('IndustrialFrontier\.Core\.dll is not a managed \.NET assembly') -Before { param($d) Write-Text (Join-Path $d 'IndustrialFrontier.Core.dll') 'not a PE image' }
    Invoke-Case 'A local path in README.txt' @("README\.txt contains an absolute local path: 'C:\\Users\\example-user") -Before { param($d) Add-Content -LiteralPath (Join-Path $d 'README.txt') -Value "Installed to $userPath" }
    Invoke-Case 'A SteamID in README.txt' @('README\.txt contains a SteamID') -Before { param($d) Add-Content -LiteralPath (Join-Path $d 'README.txt') -Value "Tested by $steamId" }
    Invoke-Case 'A secret in launch.cmd' @('launch\.cmd contains a secret') -Before { param($d) Add-Content -LiteralPath (Join-Path $d 'launch.cmd') -Value "set GH_TOKEN=$token" }
    Invoke-Case 'A folder in the package' @("contains a folder 'docs'") -Before { param($d) New-Item -ItemType Directory -Path (Join-Path $d 'docs') | Out-Null }
    Invoke-Case 'A wrong zip name' @('is not IndustrialFrontier-<mod version>-se2-<game build>\.zip') -Zip 'plugin.zip'
    Invoke-Case 'A zip name that disagrees with build-info.json' @('does not match build-info\.json') -Zip 'IndustrialFrontier-0.3.0-se2-4.0.0.3169.zip'
    Invoke-Case 'A clean Player package built against the reference stubs (stubCompile)' -EditInfo {
        param($i) $i.checks['stubCompile'] = 'passed' } | Out-Null
    Invoke-Case 'An unknown check result' @("checks\.playerSmoke is 'failed'") -EditInfo { param($i) $i.checks.playerSmoke = 'failed' }
    $names = @(Get-IFMachineNames)
    if ($names.Count -gt 0) {
        Invoke-Case "This machine's user name in build-info.json" @("build-info\.json contains this machine's user or computer name") -EditInfo { param($i) $i.sourceTag = $names[0] }
    } else { Write-Host 'SKIP: no distinctive user or computer name on this machine to plant.' }

    # A nested zip entry, written by hand (CreateFromDirectory would refuse to nest it at the root).
    $nestedZip = Join-Path (Join-Path $work 'nested') $zipName
    New-Item -ItemType Directory -Path (Split-Path $nestedZip -Parent) | Out-Null
    Copy-Item -LiteralPath $cleanZip -Destination $nestedZip
    $archive = [IO.Compression.ZipFile]::Open($nestedZip, [IO.Compression.ZipArchiveMode]::Update)
    try { [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $coreDll, 'lib/IndustrialFrontier.Core.dll') | Out-Null } finally { $archive.Dispose() }
    $nested = @(Get-IFPlayerPackageViolations $nestedZip $DotNet $Tool)
    AssertTrue (@($nested | Where-Object { $_ -match "zip entry 'lib/IndustrialFrontier\.Core\.dll' is a folder or nested path" }).Count -eq 1) "A nested zip entry must fail. Got: $($nested -join ' | ')"
    $script:rejected++
    Write-Host 'PASS: A nested zip entry is rejected.'

    # ---- The command-line mode the release script uses: passes clean, throws on a violation -------------------
    & $PSCommandPath -Package $cleanZip -DotNet $DotNet -Tool $Tool
    $failure = $null
    try { & $PSCommandPath -Package (Join-Path $work 'case04') -DotNet $DotNet -Tool $Tool } catch { $failure = $_.Exception.Message }
    AssertTrue ($null -ne $failure -and $failure -match "^FAIL: player package 'case04' has \d+ violation" -and $failure -match 'notes\.txt') "-Package must throw a clear failure. Got: $failure"
    Write-Host 'PASS: -Package mode passes the clean zip and throws a readable failure list on a planted violation.'

    # ---- Release mode: the phase 4 build carries IF.PlayerLedgerDeclare=on-saved-entry; a dump without it fails -----
    & $PSCommandPath -Package $cleanZip -Release -DotNet $DotNet -Tool $Tool
    $missing = @(Get-IFReleaseReadinessViolations ([pscustomobject]@{ assemblyAttributes = @() }))
    AssertTrue ($missing.Count -eq 1 -and $missing[0] -match 'not release-ready: it carries no marker for IF\.PlayerLedgerDeclare' -and $missing[0] -match 'phase 4') "A plugin without the phase 4 marker must not be release-ready. Got: $($missing -join ' | ')"
    function New-Dump([string[]]$Values) {
        [pscustomobject]@{ assemblyAttributes = @($Values | ForEach-Object { [pscustomobject]@{ type = 'System.Reflection.AssemblyMetadataAttribute'; arguments = @('IF.PlayerLedgerDeclare', $_) } }) }
    }
    AssertTrue (@(Get-IFReleaseReadinessViolations (New-Dump @('on-saved-entry'))).Count -eq 0) 'The phase 4 marker must make the plugin release-ready.'
    AssertTrue (@(@(Get-IFReleaseReadinessViolations (New-Dump @('always'))) | Where-Object { $_ -match "carries 'always'" }).Count -eq 1) 'A wrong marker value must be refused.'
    AssertTrue (@(Get-IFReleaseReadinessViolations (New-Dump @('on-saved-entry', 'on-saved-entry'))).Count -eq 1) 'A duplicated marker must be refused.'
    $script:rejected += 3
    # A Publish-IFRelease.ps1 -WhatIf package (build-info dryRun: true) passes the plain check but never -Release.
    AssertTrue (@(Get-IFReleaseBuildInfoViolations '{"dryRun": true}').Count -eq 1) 'A dry-run build-info must fail the release check.'
    AssertTrue (@(Get-IFReleaseBuildInfoViolations '{"modVersion": "0.1.0"}').Count -eq 0) 'A build-info without dryRun must pass the release check.'
    $script:rejected += 1
    Write-Host 'PASS: -Release passes the clean phase 4 package (IF.PlayerLedgerDeclare=on-saved-entry); a missing, wrong or duplicated marker fails.'
    # ---- The generic scenario builder (probes/scenarios): its Dev types, plan and report files and name prefix ------
    function New-ScenarioDump([object[]]$Types = @(), [string[]]$Strings = @()) {
        [pscustomobject]@{ types = @($Types); userStrings = @($Strings); assemblyReferences = @(); assemblyAttributes = @() }
    }
    function New-ScenarioType([string]$Name) {
        [pscustomobject]@{ name = $Name; fullName = "IndustrialFrontier.SE2.LedgerDriver.$Name"; methods = @(); fields = @(); properties = @(); events = @() }
    }
    AssertTrue (@(Get-IFDevContentViolations (New-ScenarioDump @(New-ScenarioType 'ScenarioPlanner') @('scenario'))).Count -eq 0) 'A near-miss type and string must pass.'
    foreach ($type in @('LedgerScenarioProbe', 'LedgerScenarioProbes', 'LedgerScenarioPlan', 'ScenarioPlan', 'ScenarioEntity', 'ScenarioBlock',
            'ScenarioCharacter', 'ScenarioBinding', 'ScenarioDeposit', 'DevShipLayout', 'LedgerPortFacts',
            'LedgerIsolationWatch', 'LedgerIsolationSampler', 'IsolationSample')) {
        AssertTrue (@(Get-IFDevContentViolations (New-ScenarioDump @(New-ScenarioType $type))) -ccontains "type IndustrialFrontier.SE2.LedgerDriver.$type") "The policy must refuse the Dev type $type."
        $script:rejected += 1
    }
    foreach ($text in @('scenario-plan.json', 'scenario-report.json', 'if-scenario-plan/1', 'if-scenario/1', 'IF-SC-', 'if-port-facts/1', 'dump-port-facts', 'connect-ship', 'disconnect-ship', 'isolationWatch')) {
        AssertTrue (@(Get-IFDevContentViolations (New-ScenarioDump @() @($text))) -ccontains "string $text") "The policy must refuse the string '$text'."
        $script:rejected += 1
    }
    Write-Host 'PASS: the policy refuses the scenario builder''s and the isolation watch''s Dev types, request names, plan and report file names, schemas and name prefix.'
    Write-Host "PASS: player package check (clean Player package passes; $($script:rejected) planted violations rejected)."
} finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
