# Runtime-only packaging. Keep local symbols; never ship raw publish directories.
Set-StrictMode -Version Latest

function Assert-WorkbenchPhysicalPath {
    param([Parameter(Mandatory)][string]$Path)
    $current = [IO.Path]::GetFullPath($Path)
    while ($current) {
        if (Test-Path -LiteralPath $current) {
            if ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Package paths cannot traverse links or junctions.'
            }
        }
        $parent = Split-Path $current -Parent
        if ($parent -eq $current) { break }
        $current = $parent
    }
}

function Export-WorkbenchPackage {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$PublishDir,
        [Parameter(Mandatory)][string]$OutputDir,
        [Parameter(Mandatory)][string]$RepositoryRoot
    )
    $ErrorActionPreference = 'Stop'
    $source = [IO.Path]::GetFullPath($PublishDir).TrimEnd([IO.Path]::DirectorySeparatorChar)
    $output = [IO.Path]::GetFullPath($OutputDir).TrimEnd([IO.Path]::DirectorySeparatorChar)
    Assert-WorkbenchPhysicalPath $source
    Assert-WorkbenchPhysicalPath $output
    if (-not (Test-Path -LiteralPath $source -PathType Container)) { throw 'Publish directory is missing.' }
    $separator = [IO.Path]::DirectorySeparatorChar
    if ($source -eq $output -or $source.StartsWith($output + $separator, [StringComparison]::OrdinalIgnoreCase) -or
        $output.StartsWith($source + $separator, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Publish and package directories must be separate, non-nested paths.'
    }
    $required = @('IndustrialFrontier.Core.dll', 'IndustrialFrontier.Workbench.dll',
        'IndustrialFrontier.Workbench.deps.json', 'IndustrialFrontier.Workbench.runtimeconfig.json')
    $launchers = @('IndustrialFrontier.Workbench', 'IndustrialFrontier.Workbench.exe')
    $symbols = @('IndustrialFrontier.Core.pdb', 'IndustrialFrontier.Workbench.pdb')
    $runtimeNames = $required + $launchers
    foreach ($name in $required) {
        if (-not (Test-Path -LiteralPath (Join-Path $source $name) -PathType Leaf)) {
            throw "Required runtime file is missing: $name"
        }
    }
    # Fail closed on unexpected content, including game/test DLLs and directories.
    foreach ($item in Get-ChildItem -LiteralPath $source -Force) {
        if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $item.Name -cnotin ($runtimeNames + $symbols)) {
            throw 'Publish directory contains an unexpected entry; no package was replaced.'
        }
    }
    if (Test-Path -LiteralPath $output) {
        if (-not (Test-Path -LiteralPath $output -PathType Container)) { throw 'Package destination is not a directory.' }
        $oldNames = $runtimeNames + $symbols + @('README.md', 'Verify-Workbench.ps1', 'build-info.json')
        foreach ($item in Get-ChildItem -LiteralPath $output -Force) {
            if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.Name -cnotin $oldNames) {
                throw 'Existing package has unknown content; refusing to remove it.'
            }
        }
    }
    $root = [IO.Path]::GetFullPath($RepositoryRoot).TrimEnd([char[]]@('\', '/'))
    if ($root.Length -lt 4) { throw 'RepositoryRoot is not a usable privacy-check root.' }
    $needles = @($root, $root.Replace('\', '/'), $root.Replace('/', '\')) | Select-Object -Unique
    foreach ($name in $runtimeNames) {
        $file = Join-Path $source $name
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { continue }
        $bytes = [IO.File]::ReadAllBytes($file)
        foreach ($encoding in @([Text.Encoding]::UTF8, [Text.Encoding]::Unicode, [Text.Encoding]::BigEndianUnicode)) {
            $text = $encoding.GetString($bytes)
            foreach ($needle in $needles) {
                if ($text.IndexOf($needle, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                    throw "Runtime file embeds the checkout path: $name"
                }
            }
        }
    }
    $parent = Split-Path $output -Parent
    if (-not (Test-Path -LiteralPath $parent -PathType Container)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    $stage = Join-Path $parent ('.workbench-stage-' + [Guid]::NewGuid().ToString('N'))
    $backup = Join-Path $parent ('.workbench-backup-' + [Guid]::NewGuid().ToString('N'))
    $replaced = $false
    try {
        New-Item -ItemType Directory -Path $stage | Out-Null
        foreach ($name in $runtimeNames) {
            $file = Join-Path $source $name
            if (Test-Path -LiteralPath $file -PathType Leaf) { Copy-Item -LiteralPath $file -Destination (Join-Path $stage $name) }
        }
        if (Test-Path -LiteralPath $output) { Move-Item -LiteralPath $output -Destination $backup }
        try { Move-Item -LiteralPath $stage -Destination $output; $replaced = $true }
        catch {
            if ((Test-Path -LiteralPath $backup) -and -not (Test-Path -LiteralPath $output)) {
                Move-Item -LiteralPath $backup -Destination $output
            }
            throw
        }
    } finally {
        if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
        # If promotion fails, preserve any backup not restored, rather than delete it.
        if ($replaced -and (Test-Path -LiteralPath $backup)) { Remove-Item -LiteralPath $backup -Recurse -Force }
    }
}
