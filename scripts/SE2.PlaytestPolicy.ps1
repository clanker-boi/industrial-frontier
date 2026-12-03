# Pure child-environment and result policy. Safe to test without any game installation.
Set-StrictMode -Version Latest

function Set-SE2PlaytestEnvironment {
    param(
        [Parameter(Mandatory)][Diagnostics.ProcessStartInfo]$StartInfo,
        [Parameter(Mandatory)][ValidateSet('Cycle', 'Plain', 'PluginOnly')][string]$Mode,
        [string]$ConfigPath,
        [string]$PluginLogDirectory,
        [string]$StorageBlock
    )
    if ($Mode -eq 'Cycle' -and [string]::IsNullOrWhiteSpace($ConfigPath)) {
        throw 'Cycle requires an explicit private configuration path.'
    }
    if ($Mode -ne 'Plain' -and [string]::IsNullOrWhiteSpace($PluginLogDirectory)) {
        throw 'Plugin modes require an explicit private log directory.'
    }
    # ProcessStartInfo copies the parent's environment. Clear inherited test overrides only
    # in the child copy: a blank selector must really mean OFF, not an ambient old selection.
    foreach ($name in @('IF_R00_PLAYTEST_CONFIG', 'IF_R00_LOG_DIR', 'IF_R00_STORAGE_BLOCK', 'IF_R00_MARKER_CONFIG', 'IF_R00_LEDGER_CONFIG')) {
        $StartInfo.EnvironmentVariables.Remove($name)
    }
    $StartInfo.EnvironmentVariables['SteamAppId'] = '1133870'
    $StartInfo.EnvironmentVariables['SteamGameId'] = '1133870'
    if ($Mode -eq 'Cycle') { $StartInfo.EnvironmentVariables['IF_R00_PLAYTEST_CONFIG'] = $ConfigPath }
    if ($Mode -ne 'Plain') { $StartInfo.EnvironmentVariables['IF_R00_LOG_DIR'] = $PluginLogDirectory }
    if ($Mode -ne 'Plain' -and -not [string]::IsNullOrWhiteSpace($StorageBlock)) {
        $StartInfo.EnvironmentVariables['IF_R00_STORAGE_BLOCK'] = $StorageBlock.Trim()
    }
}

function Test-SE2PluginInspectionCounts {
    param(
        [Parameter(Mandatory)][ValidateSet('Cycle', 'Plain', 'PluginOnly')][string]$Mode,
        [string]$StorageBlock,
        [int]$Scheduled,
        [int]$Completed,
        [int]$Skipped,
        [int]$Failed,
        [int]$Selected
    )
    if ($Scheduled -lt 0 -or $Completed -lt 0 -or $Skipped -lt 0 -or $Failed -lt 0 -or $Selected -lt 0) {
        return $false
    }
    $enabled = $Mode -ne 'Plain' -and -not [string]::IsNullOrWhiteSpace($StorageBlock)
    if (-not $enabled) {
        return $Scheduled -eq 0 -and $Completed -eq 0 -and $Skipped -eq 0 -and $Failed -eq 0 -and $Selected -eq 0
    }
    if ($Failed -ne 0 -or ([long]$Completed + $Skipped) -ne $Scheduled -or $Selected -gt $Completed) {
        return $false
    }
    if ($Mode -eq 'PluginOnly') { return $Scheduled -eq 1 -and $Completed -eq 1 -and $Skipped -eq 0 }
    # A cycle has two server sessions. The test driver separately enforces its two observations.
    # A production inspection may be skipped if the scene begins unloading before execution.
    return $Scheduled -ge 1 -and $Scheduled -le 2
}
