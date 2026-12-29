# Shared helpers for PowerShell 5.1 and 7. Never execute a game assembly.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Windows refuses a replace or move for a moment while an antivirus scanner or indexer has a file open, or
# (1175, both names kept) has just seen it. Nothing changed, so the same call is tried again for about 0.6 s,
# then the last error is thrown. Never used to delete or copy over a destination.
function Invoke-SE2SharingRetry {
    param([Parameter(Mandatory)][scriptblock]$Action,
        [scriptblock]$Wait = { param($milliseconds) Start-Sleep -Milliseconds $milliseconds })
    $delays = @(10, 20, 40, 80, 160, 320)
    for ($attempt = 0; ; $attempt++) {
        try { & $Action; return }
        catch {
            $cause = $_.Exception
            while ($cause.InnerException) { $cause = $cause.InnerException }
            # Win32 5, 32, 33 and 1175 as HRESULTs.
            if ($attempt -ge $delays.Count -or
                -not ($cause -is [IO.IOException] -or $cause -is [UnauthorizedAccessException]) -or
                @(-2147024891, -2147024864, -2147024863, -2147023721) -notcontains $cause.HResult) { throw }
            & $Wait $delays[$attempt]
        }
    }
}

# Atomically puts a fully written file in place of $Destination, which may not exist yet.
function Publish-SE2File {
    param([Parameter(Mandatory)][string]$Source, [Parameter(Mandatory)][string]$Destination,
        [scriptblock]$Wait = { param($milliseconds) Start-Sleep -Milliseconds $milliseconds })
    Invoke-SE2SharingRetry -Wait $Wait -Action {
        # PowerShell passes $null to a .NET string parameter as '', which File.Replace rejects.
        if (Test-Path -LiteralPath $Destination) { [IO.File]::Replace($Source, $Destination, [NullString]::Value) }
        else { [IO.File]::Move($Source, $Destination) }
    }
}

function Get-SE2SteamRoots {
    param([string]$SteamDir)
    if ($SteamDir) { return $SteamDir }
    $roots = @()
    if ($env:OS -eq 'Windows_NT') {
        foreach ($key in @('HKCU:\Software\Valve\Steam', 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam')) {
            $entry = Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue
            if ($entry) {
                foreach ($property in @('SteamPath', 'InstallPath')) {
                    if ($entry.PSObject.Properties[$property]) { $roots += $entry.$property }
                }
            }
        }
        foreach ($root in @([Environment]::GetEnvironmentVariable('ProgramFiles(x86)'), $env:ProgramFiles)) {
            if ($root) { $roots += Join-Path $root 'Steam' }
        }
    }
    $roots | Select-Object -Unique
}

function Get-SE2SteamExecutable {
    param([string]$SteamDir)
    foreach ($root in @(Get-SE2SteamRoots -SteamDir $SteamDir)) {
        $exe = Join-Path $root 'steam.exe'
        if (Test-Path -LiteralPath $exe -PathType Leaf) { return [IO.Path]::GetFullPath($exe) }
    }
    throw 'Steam client not found. Pass -SteamDir for the directory containing steam.exe.'
}

function Resolve-SE2Installation {
    param([string]$Game2Dir = $env:SE2_GAME2_DIR, [string]$SteamDir)
    $libraries = [Collections.Generic.List[string]]::new()
    if ($Game2Dir) {
        $candidate = [IO.Path]::GetFullPath($Game2Dir).TrimEnd('\', '/')
        if (Test-Path -LiteralPath (Join-Path $candidate 'Game2') -PathType Container) {
            $candidate = Join-Path $candidate 'Game2'
        }
        $gameRoot = if ((Split-Path $candidate -Leaf) -eq 'Game2') { Split-Path $candidate -Parent } else { $candidate }
        $common = Split-Path $gameRoot -Parent
        if ((Split-Path $common -Leaf) -ne 'common') {
            throw 'Game2Dir must refer to the retail Steam installation under steamapps/common.'
        }
        $libraries.Add((Split-Path (Split-Path $common -Parent) -Parent))
    } else {
        $steamRoots = @(Get-SE2SteamRoots -SteamDir $SteamDir)
        foreach ($steamRoot in @($steamRoots | Select-Object -Unique)) {
            $libraries.Add($steamRoot)
            foreach ($vdfName in @('steamapps/libraryfolders.vdf', 'config/libraryfolders.vdf')) {
                $vdf = Join-Path $steamRoot $vdfName
                if (Test-Path -LiteralPath $vdf -PathType Leaf) {
                    foreach ($match in [regex]::Matches((Get-Content -LiteralPath $vdf -Raw), '"path"\s+"([^"]+)"')) {
                        $libraries.Add($match.Groups[1].Value.Replace('\\', '\'))
                    }
                }
            }
        }
    }
    foreach ($library in @($libraries | Select-Object -Unique)) {
        $manifest = Join-Path $library 'steamapps/appmanifest_1133870.acf'
        if (-not (Test-Path -LiteralPath $manifest -PathType Leaf)) { continue }
        $text = Get-Content -LiteralPath $manifest -Raw
        if ($text -notmatch '"appid"\s+"1133870"' -or $text -notmatch '"installdir"\s+"([^"]+)"') { continue }
        $installName = $Matches[1]
        if ([IO.Path]::IsPathRooted($installName) -or $installName -match '(^|[\\/])\.\.([\\/]|$)') {
            throw 'Invalid installdir in Steam app manifest.'
        }
        $game = [IO.Path]::GetFullPath((Join-Path (Join-Path $library 'steamapps/common') $installName))
        foreach ($directory in @((Join-Path $game 'Game2'), $game)) {
            if ($Game2Dir -and $directory -ne $candidate) { continue }
            if (-not (Test-Path -LiteralPath (Join-Path $directory 'SpaceEngineers2.exe') -PathType Leaf) -or
                -not (Test-Path -LiteralPath (Join-Path $directory 'Game2.Simulation.dll') -PathType Leaf)) { continue }
            $buildId = $null
            if ($text -match '"buildid"\s+"([^"]+)"') { $buildId = $Matches[1] }
            return [pscustomobject]@{ Game2Dir = $directory; GameRoot = $game; SteamBuildId = $buildId; AppId = '1133870' }
        }
    }
    throw 'Retail SE2 not found. Install Steam app 1133870, or pass -SteamDir / -Game2Dir for its Steam library.'
}

function Get-SE2AssemblyNames {
    return @('VRage.Library', 'VRage.Core', 'VRage.DCS', 'VRage.Core.Game',
        'VRage.Game', 'VRage.Multiplayer', 'Game2.Simulation', 'Game2.Game', 'Game2.Client',
        'VRage.UI', 'VRage.UI.Shared', 'VRage.Input', 'Avalonia.Base', 'Avalonia.Controls')
}

function Get-SE2ManagedAssemblies {
    param([Parameter(Mandatory)][string]$Game2Dir)
    Get-ChildItem -LiteralPath $Game2Dir -Filter '*.dll' -File |
        Where-Object { $_.Name -match '^(VRage|Game2|SpaceEngineers2|Keen)' } |
        Where-Object {
            try {
                [Reflection.AssemblyName]::GetAssemblyName($_.FullName) | Out-Null
                $true
            } catch [BadImageFormatException] { $false }
        }
}

function Get-SE2BuildInfo {
    param([Parameter(Mandatory)]$Installation)
    $directory = $Installation.Game2Dir
    $runtimePath = Join-Path $directory 'SpaceEngineers2.runtimeconfig.json'
    if (-not (Test-Path -LiteralPath $runtimePath -PathType Leaf)) {
        throw 'Game runtimeconfig missing. Inspect the layout before selecting a target framework.'
    }
    $runtime = (Get-Content -LiteralPath $runtimePath -Raw | ConvertFrom-Json).runtimeOptions
    $assemblies = foreach ($name in Get-SE2AssemblyNames) {
        $file = Join-Path $directory ($name + '.dll')
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required assembly missing: $name.dll" }
        $identity = [Reflection.AssemblyName]::GetAssemblyName($file)
        [ordered]@{
            file = $name + '.dll'
            identityName = $identity.Name
            assemblyVersion = $identity.Version.ToString()
            fileVersion = (Get-Item -LiteralPath $file).VersionInfo.FileVersion
            sha256 = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
        }
    }
    return [ordered]@{
        schemaVersion = 1

        capturedUtc = [DateTimeOffset]::UtcNow.ToString('O')
        appId = $Installation.AppId
        steamBuildId = $Installation.SteamBuildId
        runtime = [ordered]@{
            tfm = $runtime.tfm
            frameworks = @($runtime.PSObject.Properties | Where-Object {
                $_.Name -in @('framework', 'frameworks', 'includedFrameworks')
            } | ForEach-Object { $_.Value })
        }
        assemblies = @($assemblies)
        retailCompile = 'not-run'
        inGameValidation = 'not-run'
    }
}

function Assert-SE2NoReparseAncestor {
    param([Parameter(Mandatory)][string]$Path)
    $ancestor = $Path
    while ($ancestor) {
        if (Test-Path -LiteralPath $ancestor) {
            if ((Get-Item -LiteralPath $ancestor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Game and stage paths cannot pass through a link or junction; use physical paths.'
            }
        }
        $parent = Split-Path $ancestor -Parent
        if ($parent -eq $ancestor) { break }
        $ancestor = $parent
    }
}

function Get-SE2StagePath {
    param([Parameter(Mandatory)][string]$StageDir, [Parameter(Mandatory)][string]$GameRoot)
    $stage = [IO.Path]::GetFullPath($StageDir).TrimEnd('\', '/')
    $game = [IO.Path]::GetFullPath($GameRoot).TrimEnd('\', '/')
    Assert-SE2NoReparseAncestor -Path $game
    Assert-SE2NoReparseAncestor -Path $stage
    if ($stage -eq $game -or $stage.StartsWith($game + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Staging inside the game installation is forbidden.'
    }
    if (Test-Path -LiteralPath $stage) { throw 'Stage directory must be new.' }
    return $stage
}
