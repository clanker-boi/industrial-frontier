# Reuse only this project's three DLLs from a clean exact-source retail compile.
# Requires Common and SaveGuard. No game launch. Hashes are consistency, not authentication.
Set-StrictMode -Version Latest
function Get-SE2PreparedIdentity($Build) {
    # Get-SE2BuildInfo yields ordered dictionaries; JSON round trips yield objects. Sort-Object
    # by property name does not sort dictionaries, so sort by an expression valid for both.
    $assemblies=@($Build.assemblies | Sort-Object -Property @{ Expression = { [string]$_.file } } | ForEach-Object {
        [ordered]@{ file=$_.file; sha256=$_.sha256 }
    })
    return ([ordered]@{ appId=$Build.appId; steamBuildId=$Build.steamBuildId; runtime=$Build.runtime
        assemblies=$assemblies } | ConvertTo-Json -Depth 12 -Compress)
}
function Read-SE2PreparedBuild {
    param([string]$RepositoryRoot,[string]$RunId,[string]$ExpectedRevision,$CurrentBuild)
    Assert-SE2SaveCondition ($RunId -cmatch '^[0-9a-f]{32}$' -and $ExpectedRevision -cmatch '^[0-9a-f]{40}$') 'invalid prepared-build identity'
    $root=Join-Path $RepositoryRoot ('artifacts/se2-playtests/'+$RunId)
    Assert-SE2NoReparseAncestor $root
    $marker=Join-Path $root 'disposable.marker'; Assert-SE2NoReparseAncestor $marker
    Assert-SE2SaveCondition ((Get-Content -LiteralPath $marker -Raw).Trim() -ceq $RunId) 'prepared-build marker'
    $path=Join-Path $root 'build-info.json'
    $info=Read-SE2GuardJson $path
    Assert-SE2SaveCondition ($info.sourceRevision -ceq $ExpectedRevision -and (Test-SE2False $info.sourceDirty) -and
        $info.retailCompile -ceq 'passed') 'prepared-build provenance'
    Assert-SE2SaveCondition (@($CurrentBuild.assemblies).Count -gt 0 -and
        (Get-SE2PreparedIdentity $info) -ceq (Get-SE2PreparedIdentity $CurrentBuild)) 'prepared-build game/runtime changed'
    $directory=Join-Path $root 'deploy'; Assert-SE2NoReparseAncestor $directory
    $names=@('IndustrialFrontier.Core.dll','IndustrialFrontier.SE2.Plugin.dll','IndustrialFrontier.SE2.Playtest.dll')
    $entries=@(Get-ChildItem -LiteralPath $directory -Force)
    Assert-SE2SaveCondition ($entries.Count -eq $names.Count -and @($info.files).Count -eq $names.Count) 'prepared-build file count'
    $files=foreach($name in $names) {
        $entry=@($entries | Where-Object { $_.Name -ceq $name })
        $record=@($info.files | Where-Object { $_.name -ceq $name })
        Assert-SE2SaveCondition ($entry.Count -eq 1 -and -not $entry[0].PSIsContainer -and $record.Count -eq 1) 'prepared-build file allowlist'
        Assert-SE2NoReparseAncestor $entry[0].FullName
        Assert-SE2SaveCondition ($entry[0].Length -gt 0 -and $entry[0].Length -le 67108864 -and
            $record[0].sha256 -cmatch '^[A-Fa-f0-9]{64}$' -and
            (Get-FileHash -LiteralPath $entry[0].FullName -Algorithm SHA256).Hash -ceq $record[0].sha256) 'prepared-build file hash'
        [pscustomobject]@{ name=$name; sha256=$record[0].sha256 }
    }
    return [pscustomobject]@{ Directory=$directory; Files=@($files); RunId=$RunId; Identity=(Get-SE2PreparedIdentity $info) }
}
function Copy-SE2PreparedBuild {
    param($Source,[string]$Destination)
    Assert-SE2NoReparseAncestor $Destination
    Assert-SE2SaveCondition (Test-Path -LiteralPath $Destination -PathType Container) 'prepared-build destination missing'
    Assert-SE2SaveCondition (@(Get-ChildItem -LiteralPath $Destination -Force).Count -eq 0) 'prepared-build destination not empty'
    foreach($entry in $Source.Files) {
        $sourceFile=Join-Path $Source.Directory $entry.name; $targetFile=Join-Path $Destination $entry.name
        Assert-SE2NoReparseAncestor $sourceFile; Assert-SE2NoReparseAncestor $targetFile
        Assert-SE2SaveCondition ((Get-FileHash -LiteralPath $sourceFile -Algorithm SHA256).Hash -ceq $entry.sha256) 'prepared-build changed before copy'
        Copy-Item -LiteralPath $sourceFile -Destination $targetFile -ErrorAction Stop
        Assert-SE2SaveCondition ((Get-FileHash -LiteralPath $targetFile -Algorithm SHA256).Hash -ceq $entry.sha256 -and
            (Get-FileHash -LiteralPath $sourceFile -Algorithm SHA256).Hash -ceq $entry.sha256) 'prepared-build changed during copy'
    }
}
