# Path-free game metadata; no game assemblies or raw source are copied.
param([string]$Game2Dir = $env:SE2_GAME2_DIR, [string]$SteamDir, [string]$OutputPath, [string]$DotNet = 'dotnet')
. (Join-Path $PSScriptRoot 'SE2.Common.ps1')
$installation = Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir
$report = Get-SE2BuildInfo -Installation $installation
$sdkList = @(& $DotNet --list-sdks)
if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect installed .NET SDKs.' }
$report['sdks'] = @($sdkList | ForEach-Object { ($_ -split '\s+')[0] })
$runtimes = @(& $DotNet --list-runtimes)
if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect installed .NET runtimes.' }
$report['installedRuntimes'] = @($runtimes | ForEach-Object { (($_ -split '\s+')[0..1]) -join ' ' })
$json = $report | ConvertTo-Json -Depth 12
if ($OutputPath) {
    if (Test-Path -LiteralPath $OutputPath) { throw 'OutputPath already exists; choose a new report file.' }
    $json | Set-Content -LiteralPath $OutputPath -Encoding utf8
}
$json
