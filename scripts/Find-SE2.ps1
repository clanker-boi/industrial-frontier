# The returned object contains local paths. Do not publish it.
param([string]$Game2Dir = $env:SE2_GAME2_DIR, [string]$SteamDir)
. (Join-Path $PSScriptRoot 'SE2.Common.ps1')
Resolve-SE2Installation -Game2Dir $Game2Dir -SteamDir $SteamDir
