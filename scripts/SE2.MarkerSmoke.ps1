# Validate the compile-only marker package before admitting it to a private run.
function Copy-SE2MarkerSmokeBuild {
    param([string]$ManifestPath, [string]$ExpectedSource, [string]$GameIdentity, [string]$Destination)
    Assert-SE2NoReparseAncestor $ManifestPath
    $manifest = Read-SE2GuardJson $ManifestPath
    $names = @('IndustrialFrontier.SE2.MarkerPlaytest.dll', 'IndustrialFrontier.SE2.dll',
        'IndustrialFrontier.Core.dll', '0Harmony.dll')
    Assert-SE2SaveCondition ($manifest.schema -eq 1 -and $manifest.kind -ceq 'compile-only-private-marker' -and
        $manifest.sourceRevision -ceq $ExpectedSource -and (Test-SE2False $manifest.sourceDirty) -and
        (Test-SE2True $manifest.noLaunch) -and $manifest.package -ceq 'Lib.Harmony/2.4.3' -and
        (Get-SE2PreparedIdentity $manifest.game) -ceq $GameIdentity) 'marker build provenance'
    $directory = Join-Path (Split-Path -Parent (Resolve-Path -LiteralPath $ManifestPath).Path) 'deploy'
    Assert-SE2NoReparseAncestor $directory
    Assert-SE2NoReparseAncestor $Destination
    $entries = @(Get-ChildItem -LiteralPath $directory -Force)
    Assert-SE2SaveCondition ($entries.Count -eq $names.Count -and @($manifest.files).Count -eq $names.Count) 'marker file count'
    foreach ($name in $names) {
        $entry = @($entries | Where-Object { $_.Name -ceq $name })
        $record = @($manifest.files | Where-Object { $_.name -ceq $name })
        Assert-SE2SaveCondition ($entry.Count -eq 1 -and -not $entry[0].PSIsContainer -and $record.Count -eq 1) 'marker file allowlist'
        Assert-SE2NoReparseAncestor $entry[0].FullName
        Assert-SE2SaveCondition ((Get-FileHash -LiteralPath $entry[0].FullName).Hash -ceq $record[0].sha256) 'marker source bytes changed'
    }
    foreach ($name in $names) {
        $target = Join-Path $Destination $name
        Copy-Item -LiteralPath (Join-Path $directory $name) -Destination $target -ErrorAction Stop
        $record = $manifest.files | Where-Object { $_.name -ceq $name }
        Assert-SE2SaveCondition ((Get-FileHash -LiteralPath $target).Hash -ceq $record.sha256) 'marker staged bytes changed'
    }
    return $names
}
