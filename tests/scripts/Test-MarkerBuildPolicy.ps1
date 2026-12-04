# Hosted/static NEGATIVE guard. The retired native-listener marker probe used a runtime patching
# library; the project has since adopted the Harmony-free session-component route (EDGE-012).
# Nothing in the repository may build, reference, restore or stage a patching library again.
# No game DLL, SE2 installation or external device needed.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
function AssertTrue([bool]$ok, [string]$why) { if (-not $ok) { throw $why } }

# Patterns are assembled from fragments so this guard never names a package reference itself.
$lib = 'Har' + 'mony'
$forbidden = "${lib}Lib|Lib\.$lib|0$lib|MonoMod|\.Patch\(|\[${lib}Patch"
AssertTrue (-not (Test-Path -LiteralPath (Join-Path $repo 'src/IndustrialFrontier.SE2.MarkerPlaytest'))) 'The retired patching marker project must not return.'
AssertTrue (-not (Test-Path -LiteralPath (Join-Path $repo 'scripts/Build-SE2Marker.ps1'))) 'The retired patching marker build script must not return.'
# Production and test-only sources, projects and build files: no reference at all.
$code = @(Get-ChildItem -LiteralPath (Join-Path $repo 'src') -Recurse -File |
    Where-Object { $_.Extension -in @('.cs', '.csproj', '.props', '.targets') -and $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })
AssertTrue ($code.Count -gt 0) 'No sources found to scan.'
foreach ($file in $code) {
    $text = Get-Content -LiteralPath $file.FullName -Raw
    AssertTrue ($text -notmatch $forbidden) "Patching library reference found: $($file.FullName.Substring($repo.Length))"
}
# Test projects may hold negative source-scan regexes, but must never restore or import the library.
$tests = @(Get-ChildItem -LiteralPath (Join-Path $repo 'tests') -Recurse -File |
    Where-Object { $_.Extension -in @('.cs', '.csproj', '.props', '.targets') -and $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })
foreach ($file in $tests) {
    $text = Get-Content -LiteralPath $file.FullName -Raw
    if ($file.Extension -eq '.cs') {
        AssertTrue ($text -notmatch "(?m)^\s*(global\s+)?using\s+(static\s+)?${lib}Lib") "Patching library imported in test: $($file.Name)"
    } else {
        AssertTrue ($text -notmatch "$lib|MonoMod") "Patching library referenced in test project: $($file.Name)"
    }
}
foreach ($name in @('Directory.Build.props', 'Directory.Packages.props', 'IndustrialFrontier.slnx')) {
    $path = Join-Path $repo $name
    if (Test-Path -LiteralPath $path) { AssertTrue ((Get-Content -LiteralPath $path -Raw) -notmatch "$lib|MonoMod") "Patching library referenced in $name." }
}
$launcher = Get-Content -LiteralPath (Join-Path $repo 'scripts/Test-SE2Lifecycle.ps1') -Raw
AssertTrue ($launcher -notmatch ('MarkerPlaytest|0' + $lib)) 'The lifecycle launcher must not stage the retired marker probe or a patching library.'
Write-Host 'PASS: no source, project or launcher references a runtime patching library.'
