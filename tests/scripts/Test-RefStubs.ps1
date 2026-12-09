# Reference-stub route checks. Hosted-safe: no game DLL, SE2 installation or private repo needed. PowerShell 5.1
# and 7; needs the .NET 10 SDK and nuget.org (for the pinned Refasmer in .config/dotnet-tools.json).
#   1. The stub list (Get-IFGameReferenceList, read from the project XML) is exactly the plugin's evaluated
#      GameAssembly items, and exactly the game references MSBuild resolves from Game2Dir, for Player and Dev.
#   2. release/se2-reference.json is a valid pin, the csproj stub mode needs ref-stubs.json and skips the dependency
#      walk, and the normal mode still needs the retail SpaceEngineers2.exe.
#   3. On an original synthetic assembly (IL bodies, an embedded resource, field data, internal and private types,
#      InternalsVisibleTo), the pinned Refasmer with the script's arguments produces a stub that passes every stub
#      rule, and the original fails each one.
#   4. The stub-folder check passes a correct folder and rejects: an extra file, a missing stub, a hash mismatch, the
#      wrong Steam build or game version, a raw assembly in place of a stub, an identity mismatch, a local path and a
#      missing verification.
#   5. Static rules for scripts/Publish-RefStubs.ps1 and scripts/Build-IFRelease.ps1.
param([string]$DotNet = 'dotnet')
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.RefStubs.ps1')
function AssertTrue([bool]$ok, [string]$why) { if (-not $ok) { throw "FAIL: $why" } }
function Invoke-DotNetText([string[]]$Arguments) {
    $output = @(& $DotNet @Arguments | ForEach-Object { "$_" })
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) failed (exit $LASTEXITCODE): $($output -join [Environment]::NewLine)" }
    return ($output -join "`n")
}
function Same([object[]]$a, [object[]]$b) { (@($a | Sort-Object) -join '|') -ceq (@($b | Sort-Object) -join '|') }
$utf8 = New-Object Text.UTF8Encoding($false)

# ---- 1. The stub list is the project's game references ---------------------------------------------------------
$names = @(Get-IFGameReferenceList $repo)
AssertTrue ($names.Count -ge 10) 'The plugin references the game assemblies.'
# R01 N1c (v0.2.0): the Player port reader reads the static-grid fact from VRage.Physics, so the stubs carry it.
AssertTrue ($names -contains 'VRage.Physics') 'The stub list carries VRage.Physics (the Player port reader).'
$project = Join-Path $repo 'src/IndustrialFrontier.SE2.Plugin/IndustrialFrontier.SE2.Plugin.csproj'
$fakeGame = 'Z:/if-no-game/Game2'
foreach ($configuration in @('Player', 'Dev')) {
    $text = Invoke-DotNetText @('msbuild', $project, '-nologo', "-p:Configuration=$configuration", "-p:Game2Dir=$fakeGame", '-getItem:GameAssembly', '-getItem:DevGameAssembly', '-getItem:Reference')
    $evaluation = $text.Substring($text.IndexOf('{')) | ConvertFrom-Json
    $gameItems = @($evaluation.Items.GameAssembly | ForEach-Object { $_.Identity })
    AssertTrue (Same $gameItems $names) "$configuration GameAssembly items ($($gameItems -join ', ')) differ from the stub list ($($names -join ', '))."
    # Neither configuration may add game references outside the stub list (a Dev-only item type would hide one).
    $devExtra = @($evaluation.Items.DevGameAssembly | Where-Object { $_ } | ForEach-Object { $_.Identity })
    AssertTrue ($devExtra.Count -eq 0) "$configuration has game references outside the stub list: $($devExtra -join ', ')"
    $fromGame = @($evaluation.Items.Reference | Where-Object { ([string]$_.HintPath).Replace('\', '/') -like "$fakeGame/*" })
    AssertTrue (Same @($fromGame | ForEach-Object { $_.Identity }) @($names)) "$configuration resolves game references outside the stub list: $(@($fromGame | ForEach-Object { $_.Identity }) -join ', ')"
    foreach ($ref in $fromGame) {
        AssertTrue (([string]$ref.HintPath).Replace('\', '/') -ceq "$fakeGame/$($ref.Identity).dll") "Reference $($ref.Identity) must resolve as Game2Dir/<name>.dll."
        AssertTrue ([string]$ref.Private -ceq 'false') "Game reference $($ref.Identity) must be Private=false (never copied to the output)."
    }
}

# ---- 2. Pin and csproj stub mode -----------------------------------------------------------------------------------
$pin = Get-IFReleaseGamePin $repo
AssertTrue ([int]$pin.appId -eq 1133870) 'release/se2-reference.json appId is 1133870.'
$csproj = Get-Content -LiteralPath $project -Raw
AssertTrue ($csproj -match "(?s)<PropertyGroup Condition=""'\`$\(IFReferenceStubs\)' == 'true'"">\s*<_FindDependencies>false</_FindDependencies>\s*</PropertyGroup>") 'Stub mode passes only the GameAssembly stubs to the compiler.'
AssertTrue ($csproj -match "'\`$\(IFReferenceStubs\)' != 'true' And \('\`$\(Game2Dir\)' == '' Or !Exists\('\`$\(Game2Dir\)/SpaceEngineers2.exe'\)") 'Normal mode still requires the retail game folder.'
AssertTrue ($csproj -match "'\`$\(IFReferenceStubs\)' == 'true' And \('\`$\(Game2Dir\)' == '' Or !Exists\('\`$\(Game2Dir\)/ref-stubs.json'\)\)") 'Stub mode requires a ref-stubs.json folder.'
$tools = Get-Content -LiteralPath (Join-Path $repo '.config/dotnet-tools.json') -Raw | ConvertFrom-Json
$refasmer = $tools.tools.'jetbrains.refasmer.clitool'
AssertTrue ($null -ne $refasmer -and [string]$refasmer.version -match '^\d+\.\d+\.\d+$') 'The stub generator is pinned to an exact version.'

# ---- 3 and 4. Synthetic assembly, stub rules and folder rules --------------------------------------------------
$work = Join-Path ([IO.Path]::GetTempPath()) ('if-ref-stubs-test-' + [Guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Path $work | Out-Null
    $src = Join-Path $work 'src'
    New-Item -ItemType Directory -Path $src | Out-Null
    [IO.File]::WriteAllText((Join-Path $src 'Synthetic.Lib.csproj'), @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <AssemblyName>Synthetic.Lib</AssemblyName>
    <Version>3.2.1.0</Version>
    <Nullable>enable</Nullable>
    <DebugType>none</DebugType>
  </PropertyGroup>
  <ItemGroup><EmbeddedResource Include="payload.txt" /></ItemGroup>
</Project>
'@, $utf8)
    [IO.File]::WriteAllText((Join-Path $src 'payload.txt'), 'original synthetic resource', $utf8)
    [IO.File]::WriteAllText((Join-Path $src 'Lib.cs'), @'
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Synthetic.Friend")]
namespace Synthetic;
public class Widget
{
    private static System.ReadOnlySpan<byte> Table => new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 };
    public int Sum() { var s = 0; foreach (var b in Table) s += b; return s + new Hidden().Value + Secret.Get(); }
    protected virtual string Name => "widget";
    private sealed class Secret { public static int Get() => 42; }
}
internal sealed class Hidden { public int Value => 7; }
'@, $utf8)
    $libOut = Join-Path $work 'lib'
    Invoke-DotNetText @('build', (Join-Path $src 'Synthetic.Lib.csproj'), '-c', 'Release', '-nologo', '-v', 'q', '-o', $libOut) | Out-Null
    $original = Join-Path $libOut 'Synthetic.Lib.dll'

    Push-Location $repo
    try {
        Invoke-DotNetText @('tool', 'restore') | Out-Null
        $stubDir = Join-Path $work 'stubs'
        New-Item -ItemType Directory -Path $stubDir | Out-Null
        $stub = Join-Path $stubDir 'Synthetic.Lib.dll'
        Invoke-DotNetText (@('tool', 'run', 'refasmer') + $script:IFRefStubArguments + @('-o', $stub, $original)) | Out-Null
    } finally { Pop-Location }

    $tool = Build-IFRefStubTool $DotNet $repo (Join-Path $work 'tool')
    $origDump = Get-IFRefStubDump $DotNet $tool $original
    $stubDump = Get-IFRefStubDump $DotNet $tool $stub
    $origProblems = @(Get-IFRefStubViolations 'original' $origDump)
    foreach ($expected in @('with an IL body', 'manifest resource', 'initial data', 'not marked [ReferenceAssembly]', 'non-public type')) {
        AssertTrue (@($origProblems | Where-Object { $_.Contains($expected) }).Count -gt 0) "The stub rules miss '$expected' on a real assembly: $($origProblems -join '; ')"
    }
    $stubProblems = @(Get-IFRefStubViolations 'stub' $stubDump)
    AssertTrue ($stubProblems.Count -eq 0) "The pinned generator's stub fails the stub rules: $($stubProblems -join '; ')"
    foreach ($field in @('name', 'version', 'culture', 'publicKeyToken')) {
        AssertTrue ([string]$stubDump.identity.$field -ceq [string]$origDump.identity.$field) "The stub changes the assembly identity field '$field'."
    }
    AssertTrue (@($stubDump.nonPublicTypes | Where-Object { $_ -match 'Hidden|Secret' }).Count -eq 0) 'Internal and private types are not in the stub.'

    # A correct folder, then one mutation at a time.
    function New-Manifest([string]$dir, [hashtable]$overrides) {
        $s = Get-IFRefStubDump $DotNet $tool (Join-Path $dir 'Synthetic.Lib.dll')
        $m = [ordered]@{
            schemaVersion = 1; kind = 'se2-reference-stubs'; appId = 1133870; steamBuildId = '123'; gameVersion = '9.9.9.9'
            generator = [ordered]@{ tool = 'JetBrains.Refasmer.CliTool'; version = [string]$refasmer.version; arguments = ($script:IFRefStubArguments -join ' ') }
            sourceCommit = ('0' * 40); verification = [ordered]@{ identical = $true; playerSha256 = ('1' * 64); coreSha256 = ('2' * 64) }
            files = @([ordered]@{ name = 'Synthetic.Lib.dll'; assemblyName = [string]$s.identity.name; version = [string]$s.identity.version
                    publicKeyToken = [string]$s.identity.publicKeyToken; sha256 = (Get-IFSha256Lower (Join-Path $dir 'Synthetic.Lib.dll')); sourceSha256 = ('3' * 64) })
        }
        foreach ($key in $overrides.Keys) { $m[$key] = $overrides[$key] }
        [IO.File]::WriteAllText((Join-Path $dir 'ref-stubs.json'), ($m | ConvertTo-Json -Depth 6), $utf8)
    }
    function Check([string]$dir, [string]$build = '123', [string]$version = '9.9.9.9') {
        @(Get-IFRefStubFolderViolations -Directory $dir -ExpectedNames @('Synthetic.Lib') -SteamBuildId $build -GameVersion $version -DotNet $DotNet -Tool $tool)
    }
    function Reset-Folder([string]$name) {
        $dir = Join-Path $work $name
        New-Item -ItemType Directory -Path $dir | Out-Null
        Copy-Item -LiteralPath $stub -Destination (Join-Path $dir 'Synthetic.Lib.dll')
        New-Manifest $dir @{}
        return $dir
    }
    function Assert-Folder-Rejected([string]$label, [string[]]$found, [string]$expected) {
        AssertTrue (@($found | Where-Object { $_.Contains($expected) }).Count -gt 0) "Folder mutation '$label' was not rejected for '$expected': $($found -join '; ')"
    }
    $good = Reset-Folder 'good'
    $goodProblems = @(Check $good)
    AssertTrue ($goodProblems.Count -eq 0) "A correct stub folder is rejected: $($goodProblems -join '; ')"

    $d = Reset-Folder 'extra'; [IO.File]::WriteAllText((Join-Path $d 'VRage.Extra.dll'), 'x', $utf8)
    Assert-Folder-Rejected 'extra file' (Check $d) "'VRage.Extra.dll' is not an expected stub file"
    $d = Reset-Folder 'missing'; Remove-Item -LiteralPath (Join-Path $d 'Synthetic.Lib.dll')
    Assert-Folder-Rejected 'missing stub' (Check $d) "missing 'Synthetic.Lib.dll'"
    $d = Reset-Folder 'hash'; New-Manifest $d @{}; $m = Get-Content -LiteralPath (Join-Path $d 'ref-stubs.json') -Raw | ConvertFrom-Json
    $m.files[0].sha256 = ('f' * 64); [IO.File]::WriteAllText((Join-Path $d 'ref-stubs.json'), ($m | ConvertTo-Json -Depth 6), $utf8)
    Assert-Folder-Rejected 'hash mismatch' (Check $d) 'hash mismatch'
    Assert-Folder-Rejected 'wrong build' (Check $good '456') "expected '456'"
    Assert-Folder-Rejected 'wrong game version' (Check $good '123' '1.2.3.4') "expected '1.2.3.4'"
    $d = Reset-Folder 'raw'; Copy-Item -LiteralPath $original -Destination (Join-Path $d 'Synthetic.Lib.dll') -Force; New-Manifest $d @{}
    Assert-Folder-Rejected 'raw assembly instead of a stub' (Check $d) 'with an IL body'
    $d = Reset-Folder 'identity'; $m = Get-Content -LiteralPath (Join-Path $d 'ref-stubs.json') -Raw | ConvertFrom-Json
    $m.files[0].version = '0.0.0.1'; [IO.File]::WriteAllText((Join-Path $d 'ref-stubs.json'), ($m | ConvertTo-Json -Depth 6), $utf8)
    Assert-Folder-Rejected 'identity mismatch' (Check $d) "expected '0.0.0.1'"
    $d = Reset-Folder 'token'; $m = Get-Content -LiteralPath (Join-Path $d 'ref-stubs.json') -Raw | ConvertFrom-Json
    $m.files[0].publicKeyToken = 'c8d484a7012f9a8b'; [IO.File]::WriteAllText((Join-Path $d 'ref-stubs.json'), ($m | ConvertTo-Json -Depth 6), $utf8)
    Assert-Folder-Rejected 'strong-name mismatch' (Check $d) 'strong-name identity'
    $d = Reset-Folder 'path'; New-Manifest $d @{ sourceCommit = 'C:\Users\someone\src' }
    Assert-Folder-Rejected 'local path' (Check $d) 'local path'
    $d = Reset-Folder 'unverified'; New-Manifest $d @{ verification = [ordered]@{ identical = $false } }
    Assert-Folder-Rejected 'no verification' (Check $d) 'passed verification'
} finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
}

# ---- 5. Static rules for the owner and release scripts ---------------------------------------------------------
$publish = Get-Content -LiteralPath (Join-Path $repo 'scripts/Publish-RefStubs.ps1') -Raw
AssertTrue ($publish -match '\[CmdletBinding\(SupportsShouldProcess = \$true\)\]') 'Publish-RefStubs.ps1 supports -WhatIf.'
$refuse = $publish.IndexOf("Get-Process -Name 'SpaceEngineers2*'")
$generate = $publish.IndexOf('tool run refasmer @script:IFRefStubArguments')
$compare = $publish.IndexOf("'-p:IFReferenceStubs=true'")
$verifyStop = $publish.IndexOf("if (`$Verify) {")
$should = $publish.IndexOf('$PSCmdlet.ShouldProcess(')
$push = $publish.IndexOf('git -C $RepoDir push')
AssertTrue ($refuse -ge 0 -and $refuse -lt $generate) 'Publish-RefStubs.ps1 refuses while SE2 runs, before generating anything.'
AssertTrue ($generate -ge 0 -and $generate -lt $compare -and $compare -lt $verifyStop -and $verifyStop -lt $should -and $should -lt $push) 'Publish-RefStubs.ps1 generates, verifies against the real install, honours -Verify and -WhatIf, and only then pushes.'
$copies = @([regex]::Matches($publish, 'Copy-Item[^\r\n]*') | ForEach-Object { $_.Value })
AssertTrue ($copies.Count -eq 1 -and $copies[0] -match '-LiteralPath \(Join-Path \$stage \$name\) -Destination \(Join-Path \$dest \$name\)') 'Publish-RefStubs.ps1 copies only checked stubs from the staging folder into the stub repo.'
AssertTrue ($publish -match '(?s)Copy-Item.*Get-IFRefStubFolderViolations -Directory \$dest.*git -C \$RepoDir add') 'Publish-RefStubs.ps1 re-checks the stub repo folder before committing.'
AssertTrue ($publish -match "\.local/ref-stubs/") 'Publish-RefStubs.ps1 stages into the git-ignored .local folder.'
# Stub tags are immutable (v0.1.0 must stay reproducible from steam-26536832): an existing remote tag always refuses,
# an existing builds/ folder is replaced only for a pinned stub revision (steam-<build>-r<N>), and nothing is forced.
AssertTrue ($publish -notmatch '\$Replace') 'Publish-RefStubs.ps1 has no -Replace path.'
AssertTrue ($publish -match '\$tag = Get-IFRefStubTag \$pin \$steamBuildId' -and $publish.IndexOf('$tag = Get-IFRefStubTag') -lt $should) 'Publish-RefStubs.ps1 takes the tag from the pin before anything is pushed.'
AssertTrue ($publish -match '(?s)ls-remote --tags origin "refs/tags/\$tag" \}\)\.Count -gt 0\) \{\s*throw "Tag \$tag already exists in the stub repo\. Stub tags are never moved') 'Publish-RefStubs.ps1 refuses any tag that already exists, unconditionally.'
AssertTrue ($publish -match 'if \(-not \$revision\) \{ throw "builds/\$steamBuildId already exists') 'Publish-RefStubs.ps1 replaces an existing builds/ folder only for a stub revision tag.'
$pushes = @([regex]::Matches($publish, 'git -C \$RepoDir push[^\r\n]*') | ForEach-Object { $_.Value })
# A '+' refspec is a force push too, as are --force, --force-with-lease, --mirror and -f.
AssertTrue ($pushes.Count -eq 2 -and @($pushes | Where-Object { $_ -match '--force|--mirror|\s-f\b|["\s]\+' }).Count -eq 0) 'Publish-RefStubs.ps1 pushes the branch and the tag, never forced (no --force, -f or +refspec).'
AssertTrue ($publish -match 'push origin "refs/tags/\$\{tag\}:refs/tags/\$tag"' -and $publish -notmatch 'git -C \$RepoDir tag [^\r\n]*-f\b') 'The stub tag is created and pushed without -f.'
AssertTrue ($publish.IndexOf('git -C $RepoDir rm -r') -gt $should -and $publish.IndexOf('git -C $RepoDir rm -r') -lt $publish.IndexOf('Copy-Item')) 'Publish-RefStubs.ps1 removes the old folder only after -Verify/-WhatIf and before copying the checked stubs.'
# The pin names the stub tag: absent means steam-<build> (v0.1.0's pin); a revision must be -r2 or later.
$pinWork = Join-Path ([IO.Path]::GetTempPath()) ('if-pin-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path (Join-Path $pinWork 'release') | Out-Null
try {
    $pinFile = Join-Path $pinWork 'release/se2-reference.json'
    function Read-TestPin([string]$Json) { Set-Content -LiteralPath $pinFile -Value $Json -Encoding UTF8; Get-IFReleaseGamePin $pinWork }
    AssertTrue ((Read-TestPin '{"appId":1133870,"steamBuildId":"26536832","gameVersion":"4.0.0.3169"}').refStubTag -ceq 'steam-26536832') 'A pin without refStubTag builds from steam-<build> (older releases keep their tag).'
    AssertTrue ((Read-TestPin '{"appId":1133870,"steamBuildId":"26536832","gameVersion":"4.0.0.3169","refStubTag":"steam-26536832-r2"}').refStubTag -ceq 'steam-26536832-r2') 'A stub revision tag is read from the pin.'
    foreach ($bad in @('steam-26536833', 'steam-26536832-r1', 'steam-26536832-r0', 'steam-26536832-r02', 'steam-26536832-r2 ', 'v0.2.0', 'steam-26536832-rx')) {
        $threw = $false
        try { Read-TestPin ('{"appId":1133870,"steamBuildId":"26536832","gameVersion":"4.0.0.3169","refStubTag":"' + $bad + '"}') | Out-Null } catch { $threw = $true }
        AssertTrue $threw "Pin refStubTag '$bad' must be rejected."
    }
    $p2 = Read-TestPin '{"appId":1133870,"steamBuildId":"26536832","gameVersion":"4.0.0.3169","refStubTag":"steam-26536832-r2"}'
    AssertTrue ((Get-IFRefStubTag $p2 '26536832') -ceq 'steam-26536832-r2' -and (Get-IFRefStubTag $p2 '27000000') -ceq 'steam-27000000') 'A new Steam build (not yet pinned) gets steam-<build>; the pinned build gets the pinned tag.'
} finally { Remove-Item -LiteralPath $pinWork -Recurse -Force }
AssertTrue ($pin.steamBuildId -ceq '27207783' -and $pin.gameVersion -ceq '4.1.1.84') 'This release pins Steam build 27207783 (game 4.1.1.84).'
AssertTrue ((Get-IFRefStubTag $pin $pin.steamBuildId) -ceq 'steam-27207783') 'The 27207783 pin has no refStubTag, so the release builds from the steam-27207783 stub tag.'
$releaseWorkflow = Get-Content -LiteralPath (Join-Path $repo '.github/workflows/release.yml') -Raw
AssertTrue ($releaseWorkflow.Contains('"stub_tag=$($pin.refStubTag)" >> $env:GITHUB_OUTPUT') -and $releaseWorkflow.Contains('ref: ${{ steps.pin.outputs.stub_tag }}') -and
    -not $releaseWorkflow.Contains('ref: steam-${{')) 'The release workflow checks out the pinned stub tag.'
$release = Get-Content -LiteralPath (Join-Path $repo 'scripts/Build-IFRelease.ps1') -Raw
# The build step is shared with Publish-IFRelease.ps1 (scripts/SE2.ReleaseBuild.ps1); -ReferenceStubs selects the stubs.
$releaseBuild = Get-Content -LiteralPath (Join-Path $repo 'scripts/SE2.ReleaseBuild.ps1') -Raw
$stubBuild = 'Invoke-IFPlayerReleaseBuild -RepositoryRoot $repo -Game2Dir $RefStubDir '
AssertTrue ($release.Contains($stubBuild) -and $release -match '(?m)^\s*\$pluginDll = Invoke-IFPlayerReleaseBuild [^\r\n]*-ReferenceStubs\s*$' -and $releaseBuild -match "if \(\`$ReferenceStubs\) \{ \`$arguments \+= '-p:IFReferenceStubs=true' \}") 'Build-IFRelease.ps1 builds against the stubs.'
AssertTrue ($release -match 'Get-IFRefStubFolderViolations' -and $release.IndexOf('Get-IFRefStubFolderViolations') -lt $release.IndexOf($stubBuild)) 'Build-IFRelease.ps1 checks the stub folder before building.'
AssertTrue ($release -match 'Test-PlayerBuild\.ps1' -and $release -match 'Test-PlayerPackage\.ps1') 'Build-IFRelease.ps1 runs the existing player checks.'
AssertTrue (@([regex]::Matches($release, 'Copy-Item[^\r\n]*\$RefStubDir')).Count -eq 0) 'Build-IFRelease.ps1 never copies from the stub folder.'
Write-Host "PASS: reference stubs ($($names.Count) game references = the project's evaluated references; stub and folder rules with negative self-tests; owner and release script order)."
