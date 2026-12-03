# Hosted/static safety tests. No game DLL, SE2 installation or external device needed.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
function ReadText([string]$path) { Get-Content -LiteralPath (Join-Path $repo $path) -Raw }
function AssertTrue([bool]$ok, [string]$why) { if (-not $ok) { throw $why } }

$normal = ReadText 'src/IndustrialFrontier.SE2.Plugin/IndustrialFrontier.SE2.Plugin.csproj'
$private = ReadText 'src/IndustrialFrontier.SE2.MarkerPlaytest/IndustrialFrontier.SE2.MarkerPlaytest.csproj'
$build = ReadText 'scripts/Build-SE2Marker.ps1'
$listener = ReadText 'src/IndustrialFrontier.SE2.MarkerPlaytest/MarkerProofListener.cs'
$hooks = ReadText 'src/IndustrialFrontier.SE2.MarkerPlaytest/MarkerProofPlugin.cs'
$metadata = ReadText 'src/IndustrialFrontier.SE2.MarkerPlaytest/AssemblyMetadata.cs'
AssertTrue ($build.Contains('(Get-SE2PreparedIdentity $currentBuild) -cne (Get-SE2PreparedIdentity $gameIdentity)')) 'Compare the stable game identity across compilation, excluding the observation timestamp.'
$copyPackages = ([xml]$private).SelectSingleNode('/Project/PropertyGroup[not(@Condition)]/CopyLocalLockFileAssemblies[not(@Condition)]')
AssertTrue ($null -ne $copyPackages -and $copyPackages.InnerText -ceq 'true') 'The marker class library must copy its runtime package dependencies for staging.'
AssertTrue ($private -match 'Lib.Harmony.*2\.4\.3') 'Private project must pin Harmony.'
AssertTrue ($normal -notmatch 'Harmony|MarkerPlaytest') 'The normal plugin must not reference marker probes or Harmony.'
AssertTrue ($private -match 'Game2Dir') 'Retail build must require explicit game reference.'
AssertTrue ($build -match 'sourceDirty|clean exact checkout') 'Compile-only staging must require a clean source.'
AssertTrue ($build -match 'Get-SE2StagePath') 'Build stage must be separate from game installation.'
AssertTrue ($build -match 'Assert-MarkerPhysicalPath \$privatePackages' -and $build -match 'Assert-MarkerPhysicalPath \$deploy') 'Private NuGet and compiled artifact paths must reject reparse points.'
AssertTrue ($build -match "0Harmony.dll") 'The pinned test-only dependency must be checked.'
AssertTrue ($build -match 'Game2Dir') 'Installed game version must be checked.'
AssertTrue ($build -notmatch 'Start-Process|Process\]::Start|Test-SE2Lifecycle|Test-DeviceWindow') 'Build script must never launch game.'
AssertTrue ($hooks -match 'IF_R00_MARKER_CONFIG') 'Probe needs explicit opt-in.'
AssertTrue ($hooks -match 'disposable.marker') 'Probe must require physical disposable marker.'
AssertTrue ($hooks -match 'RejectReparseAncestors\(appData\)' -and $hooks -match 'RejectReparseAncestors\(disposableMarker\)' -and $hooks -match 'RejectReparseAncestors\(reportFile\)') 'Linked private paths must be rejected.'
AssertTrue ($hooks -match 'starts.Length != 1') 'Exactly one allowed private world start is required.'
AssertTrue ($hooks -match 'se2-playtests') 'Only private fixture staging accepted.'
AssertTrue ($hooks -match 'WithComponent<MarkerProofListener>') 'Server core entity listener must be builder-attached.'
AssertTrue ($hooks -match 'if \(!__1\) return') 'Client worlds must remain unmodified.'
AssertTrue ($metadata -match 'IndexMetadata' -and $metadata -match 'ModuleIndexedAttributes') 'Component metadata required.'
AssertTrue ($listener -match 'OpenWriteStream' -and $listener -match 'TryOpenReadStream') 'The listener must use the native container.'
AssertTrue ($listener -match 'MarkerFixtureCodec\.ReadBounded') 'Reader must cap input bytes.'
AssertTrue ($listener -notmatch '\bInventoryComponent\b|\bPlayerCreditsData\b|\bTransferBy') 'No inventory or payment access in marker.'
# NuGet's package content hash is printed once on trusted hosted runners, so
# the local build script can subsequently be pinned to the exact package bytes.
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget/packages' }
$contentHash = Join-Path $packages 'lib.harmony/2.4.3/lib.harmony.2.4.3.nupkg.sha512'
AssertTrue (Test-Path -LiteralPath $contentHash -PathType Leaf) 'Pinned Harmony package content hash missing.'
$hash = (Get-Content -LiteralPath $contentHash -Raw).Trim()
AssertTrue ($hash.Length -eq 88 -and [Convert]::FromBase64String($hash).Length -eq 64) 'Unexpected NuGet package hash representation.'
$expectedHarmonySha512 = 'L2tOzbr2fiCEkI1vZRDi10zOT7AWCkoOIGqOC/SLsTVwPSYTjgroNge90aiZSaQBfqrc/nvqNX0e9VZpM1adaw=='
AssertTrue ($hash -ceq $expectedHarmonySha512) 'Restored NuGet Harmony package has changed.'
AssertTrue ($build.Contains($expectedHarmonySha512)) 'Local marker compile must pin the same NuGet package content.'
Write-Host "LIB_HARMONY_2_4_3_CONTENT_SHA512=$hash"
Write-Host 'PASS: isolated marker listener and compile-only safety checks.'
