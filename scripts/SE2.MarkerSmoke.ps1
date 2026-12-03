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

# The compile-only SessionMarker package (Build-SE2SessionMarker.ps1): exactly one project DLL,
# no package, full-hash pinned. Admits nothing else into the private run.
function Copy-SE2SessionMarkerSmokeBuild {
    param([string]$ManifestPath, [string]$ExpectedSource, [string]$GameIdentity, [string]$Destination)
    Assert-SE2NoReparseAncestor $ManifestPath
    $manifest = Read-SE2GuardJson $ManifestPath
    $name = 'IndustrialFrontier.SE2.SessionMarker.dll'
    Assert-SE2SaveCondition ($manifest.schema -eq 1 -and $manifest.kind -ceq 'compile-only-private-session-marker' -and
        $manifest.sourceRevision -ceq $ExpectedSource -and (Test-SE2False $manifest.sourceDirty) -and
        (Test-SE2True $manifest.noLaunch) -and $null -eq $manifest.package -and
        (Get-SE2PreparedIdentity $manifest.game) -ceq $GameIdentity) 'session marker build provenance'
    $directory = Join-Path (Split-Path -Parent (Resolve-Path -LiteralPath $ManifestPath).Path) 'deploy'
    Assert-SE2NoReparseAncestor $directory
    Assert-SE2NoReparseAncestor $Destination
    $entries = @(Get-ChildItem -LiteralPath $directory -Force)
    Assert-SE2SaveCondition ($entries.Count -eq 1 -and @($manifest.files).Count -eq 1) 'session marker file count'
    $entry = @($entries | Where-Object { $_.Name -ceq $name })
    $record = @($manifest.files | Where-Object { $_.name -ceq $name })
    Assert-SE2SaveCondition ($entry.Count -eq 1 -and -not $entry[0].PSIsContainer -and $record.Count -eq 1 -and
        [string]$record[0].sha256 -cmatch '^[0-9A-F]{64}$') 'session marker file allowlist'
    Assert-SE2NoReparseAncestor $entry[0].FullName
    Assert-SE2SaveCondition ((Get-FileHash -LiteralPath $entry[0].FullName -Algorithm SHA256).Hash -ceq $record[0].sha256) 'session marker source bytes changed'
    $target = Join-Path $Destination $name
    Copy-Item -LiteralPath $entry[0].FullName -Destination $target -ErrorAction Stop
    Assert-SE2SaveCondition ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ceq $record[0].sha256) 'session marker staged bytes changed'
    return @($name)
}

# ---- SessionMarker save/reload acceptance: pure, synthetic-testable, no game needed. ----
function Get-SE2EventValue($Item, [string]$Name) {
    if ($null -eq $Item) { return $null }
    $property = $Item.PSObject.Properties[$Name]
    if ($property) { return $property.Value }
    return $null
}

# Ordered subsequence: each step is a scriptblock predicate over one event.
function Test-SE2EventSequence([object[]]$Events, [scriptblock[]]$Steps) {
    $index = 0
    foreach ($step in $Steps) {
        $found = $false
        while ($index -lt $Events.Count) {
            $candidate = $Events[$index]
            $index++
            if (& $step $candidate) { $found = $true; break }
        }
        if (-not $found) { return $false }
    }
    return $true
}

function New-SE2SessionMarkerProbe {
    param([string]$RunId, [Guid]$FixtureId, [Guid]$Nonce, [string]$SaveName)
    # Explicit 'D' strings: identical JSON from Windows PowerShell 5.1 and PowerShell 7.
    $probe = [ordered]@{ RunId = [Guid]::ParseExact($RunId, 'N').ToString('D'); FixtureId = $FixtureId.ToString('D')
        Nonce = $Nonce.ToString('D'); SaveSequence = 1 }
    if ($SaveName) {
        Assert-SE2SaveCondition ($SaveName -ceq ('IF-R00-' + $RunId)) 'session marker save name'
        $probe['SaveName'] = $SaveName
    }
    return $probe
}

# Shared per-launch gate: exit 0, the engine-disposal line, zero warnings, a window-close-only
# shutdown, no forced stop, no pre-existing process, and no *Failed/*Rejected or foreign-run event.
function Get-SE2SessionMarkerLaunchFailures {
    param($Check, [object[]]$Events, [string]$RunId)
    $failures = New-Object 'Collections.Generic.List[string]'
    if ($Check.exitCode -ne 0) { $failures.Add('exitCode') }
    if (-not $Check.cleanEngineShutdown) { $failures.Add('cleanEngineShutdown') }
    if ($Check.loggedWarningsOrErrors -ne 0) { $failures.Add('loggedWarningsOrErrors') }
    if ($Check.worldLoads -lt 1) { $failures.Add('worldLoads') }
    if ($Check.closeWindowCount -lt 1) { $failures.Add('closeWindowCount') }
    if ($Check.stoppedProcessCount -ne 0) { $failures.Add('stoppedProcessCount') }
    if ($Check.protectedProcessCount -ne 0) { $failures.Add('protectedProcessCount') }
    if (@($Events).Count -eq 0) { $failures.Add('noEvents') }
    if (@($Events | Where-Object { (Get-SE2EventValue $_ 'runId') -cne $RunId }).Count) { $failures.Add('foreignRunEvent') }
    if (@($Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -match 'Failed|Rejected' }).Count) { $failures.Add('failedOrRejectedPhase') }
    return @($failures)
}

# Run A: pluginLoaded -> indexerActive(server) -> sessionConfigured -> componentInit(fresh)
# -> serializerCalled(seq 1, this nonce/fixture) -> saveCompleted. Every serializer call in A
# must have written that same record, so the save B loads holds exactly it.
function Test-SE2SessionMarkerSaveRun {
    param([object[]]$Events, [string]$RunId, [string]$FixtureId, [string]$Nonce, $Check)
    $failures = New-Object 'Collections.Generic.List[string]'
    foreach ($f in @(Get-SE2SessionMarkerLaunchFailures -Check $Check -Events $Events -RunId $RunId)) { $failures.Add($f) }
    $ordered = Test-SE2EventSequence $Events @(
        { param($e) (Get-SE2EventValue $e 'phase') -ceq 'pluginLoaded' },
        { param($e) (Get-SE2EventValue $e 'phase') -ceq 'indexerActive' -and (Get-SE2EventValue $e 'isServer') -eq $true },
        { param($e) (Get-SE2EventValue $e 'phase') -ceq 'sessionConfigured' },
        { param($e) (Get-SE2EventValue $e 'phase') -ceq 'componentInit' -and (Get-SE2EventValue $e 'loadedFromSave') -eq $false },
        { param($e) (Get-SE2EventValue $e 'phase') -ceq 'serializerCalled' -and (Get-SE2EventValue $e 'seq') -eq 1 -and
            (Get-SE2EventValue $e 'nonce') -ceq $Nonce -and (Get-SE2EventValue $e 'writtenFixtureId') -ceq $FixtureId },
        { param($e) (Get-SE2EventValue $e 'phase') -ceq 'saveCompleted' })
    if (-not $ordered) { $failures.Add('saveRunPhaseOrder') }
    $writes = @($Events | Where-Object { (Get-SE2EventValue $_ 'phase') -ceq 'serializerCalled' })
    if (@($writes | Where-Object { (Get-SE2EventValue $_ 'seq') -ne 1 -or (Get-SE2EventValue $_ 'nonce') -cne $Nonce -or
            (Get-SE2EventValue $_ 'writtenFixtureId') -cne $FixtureId }).Count) { $failures.Add('inconsistentWrittenRecord') }
    if (@($Events | Where-Object { (Get-SE2EventValue $_ 'phase') -ceq 'saveCompleted' }).Count -ne 1) { $failures.Add('saveCompletedCount') }
    if (-not $Check.saveContainerOnDisk) { $failures.Add('saveContainerOnDisk') }
    if ($Check.saveFinishedLogLines -lt 1) { $failures.Add('saveFinishedLogLines') }
    $written = $null
    if ($writes.Count) {
        $written = [ordered]@{ fixtureId = (Get-SE2EventValue $writes[-1] 'writtenFixtureId')
            nonce = (Get-SE2EventValue $writes[-1] 'nonce'); seq = (Get-SE2EventValue $writes[-1] 'seq') }
    }
    return [pscustomobject]@{ ok = ($failures.Count -eq 0); failures = @($failures); written = $written; serializerCalls = $writes.Count }
}

# Run B: the restored record equals what A wrote (nonce, seq, fixture); B never saves itself.
function Test-SE2SessionMarkerLoadRun {
    param([object[]]$Events, [string]$RunId, $Written, $Check)
    $failures = New-Object 'Collections.Generic.List[string]'
    foreach ($f in @(Get-SE2SessionMarkerLaunchFailures -Check $Check -Events $Events -RunId $RunId)) { $failures.Add($f) }
    if ($null -eq $Written) { $failures.Add('noWrittenRecord') }
    else {
        $ordered = Test-SE2EventSequence $Events @(
            { param($e) (Get-SE2EventValue $e 'phase') -ceq 'pluginLoaded' },
            { param($e) (Get-SE2EventValue $e 'phase') -ceq 'indexerActive' -and (Get-SE2EventValue $e 'isServer') -eq $true },
            { param($e) (Get-SE2EventValue $e 'phase') -ceq 'sessionConfigured' },
            { param($e) (Get-SE2EventValue $e 'phase') -ceq 'componentInit' -and (Get-SE2EventValue $e 'loadedFromSave') -eq $true -and
                (Get-SE2EventValue $e 'restoredNonce') -ceq $Written.nonce -and (Get-SE2EventValue $e 'restoredSeq') -eq $Written.seq -and
                (Get-SE2EventValue $e 'restoredFixtureId') -ceq $Written.fixtureId -and
                (Get-SE2EventValue $e 'restoredMatchesConfigFixture') -eq $true })
        if (-not $ordered) { $failures.Add('loadRunPhaseOrder') }
    }
    if (@($Events | Where-Object { [string](Get-SE2EventValue $_ 'phase') -like 'save*' }).Count) { $failures.Add('loadRunSaved') }
    if (@($Events | Where-Object { (Get-SE2EventValue $_ 'phase') -ceq 'componentInit' }).Count -ne 1) { $failures.Add('componentInitCount') }
    return [pscustomobject]@{ ok = ($failures.Count -eq 0); failures = @($failures) }
}
