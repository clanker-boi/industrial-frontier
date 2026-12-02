# Thin ILSpy wrapper for isolated tools. Raw decompilation stays in ignored .local.
param(
    [string]$Game2Dir = $env:SE2_GAME2_DIR,
    [string]$SteamDir,
    [string]$IlspyPath,
    [string]$TypePattern = 'IPlugin$|PluginHost$|GameCoreScene$|WorldSessionComponent$',
    [string]$DecompileType,
    [string]$AssemblyName
)
. (Join-Path $PSScriptRoot 'SE2.Common.ps1')
$repo = Split-Path $PSScriptRoot -Parent
$installation = Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir
if (-not $IlspyPath) {
    $isolated = Join-Path $repo '.local/tools/ilspycmd.cmd'
    $IlspyPath = if (Test-Path -LiteralPath $isolated -PathType Leaf) { $isolated } else { 'ilspycmd' }
}
$command = Get-Command $IlspyPath -ErrorAction SilentlyContinue
if (-not $command) { throw 'ilspycmd missing. Supply -IlspyPath; tool installation requires authorization.' }
$cache = [IO.Path]::GetFullPath((Join-Path $repo '.local/se2-api'))
Assert-SE2NoReparseAncestor -Path $cache
Assert-SE2NoReparseAncestor -Path $installation.GameRoot
$gameRoot = $installation.GameRoot.TrimEnd('\', '/')
if ($cache -eq $gameRoot -or $cache.StartsWith($gameRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'API cache must be outside the game installation.'
}
$assemblies = @(Get-SE2ManagedAssemblies -Game2Dir $installation.Game2Dir)
if ($DecompileType) {
    $selected = @($assemblies | Where-Object { $_.Name -eq $AssemblyName })
    if ($selected.Count -ne 1) { throw 'Pass -AssemblyName with an exact indexed game DLL filename.' }
    $hash = (Get-FileHash -LiteralPath $selected[0].FullName -Algorithm SHA256).Hash
    $output = Join-Path $cache ($hash + '/decompiled')
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    & $command.Source $selected[0].FullName -t $DecompileType -o $output
    if ($LASTEXITCODE -ne 0) { throw 'Decompilation failed.' }
    Write-Host "Local source only: $output"
    return
}
foreach ($assembly in $assemblies) {
    $hash = (Get-FileHash -LiteralPath $assembly.FullName -Algorithm SHA256).Hash
    $directory = Join-Path $cache $hash
    $index = Join-Path $directory ($assembly.Name + '.types.txt')
    if (-not (Test-Path -LiteralPath $index -PathType Leaf)) {
        $lines = @(& $command.Source $assembly.FullName -l cisde)
        if ($LASTEXITCODE -ne 0) { throw "Type indexing failed: $($assembly.Name)" }
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
        $lines | Set-Content -LiteralPath $index -Encoding utf8
    }
    foreach ($match in @(Select-String -LiteralPath $index -Pattern $TypePattern)) {
        Write-Output ("[" + $assembly.Name + "] " + $match.Line)
    }
}
