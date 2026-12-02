#requires -Version 7.0
# Published DLL only. Abrupt process exits, new processes and real temporary files; NO SE2.
param([string]$ArtifactDir=$PSScriptRoot,[string]$DotNet='dotnet')
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$artifact=(Resolve-Path -LiteralPath $ArtifactDir).Path
$dll=Join-Path $artifact 'IndustrialFrontier.Workbench.dll'
$runtime=(Get-Command $DotNet -CommandType Application | Select-Object -First 1).Source
$root=Join-Path ([IO.Path]::GetTempPath()) ('IF recovery verification '+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
function Check([bool]$condition,[string]$reason) { if (-not $condition) { throw $reason } }
function Run-Lab([string[]]$Arguments,[int]$Expected=0) {
    $start=[Diagnostics.ProcessStartInfo]::new(); $start.FileName=$runtime; $start.UseShellExecute=$false
    $start.RedirectStandardOutput=$true; $start.RedirectStandardError=$true
    $start.ArgumentList.Add($dll); $start.ArgumentList.Add('--recovery')
    foreach($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process=[Diagnostics.Process]::new(); $process.StartInfo=$start
    try {
        $null=$process.Start(); $output=$process.StandardOutput.ReadToEndAsync(); $errorText=$process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(30000)) { $process.Kill($true); $process.WaitForExit(); throw 'Recovery subprocess timed out.' }
        $text=$output.GetAwaiter().GetResult(); $errors=$errorText.GetAwaiter().GetResult()
        Check ($process.ExitCode -eq $Expected) "Expected $Expected, got $($process.ExitCode): $text $errors"
        if ($Expected -in @(0,75)) { Check ([string]::IsNullOrWhiteSpace($errors)) "Unexpected stderr: $errors" }
        return $text
    } finally { $process.Dispose() }
}
try {
    $cuts=@('AfterPrepare','AfterSourcePending','AfterSourceEffect','AfterSourceAck','AfterDestinationPending','AfterDestinationEffect','AfterDestinationAck','AfterCommit')
    foreach($side in @('buy','sell')) {
        foreach($cut in $cuts) {
            $directory=Join-Path $root ($side+' '+$cut)
            $null=Run-Lab @('init',$directory,$side)
            $null=Run-Lab @('run',$directory,'--crash-at',$cut) 75
            $unknown=$cut -in @('AfterSourcePending','AfterDestinationPending')
            $expected=$(if($unknown){2}else{0})
            $null=Run-Lab @('run',$directory) $expected
            $state=(Run-Lab @('status',$directory)) | ConvertFrom-Json
            Check ($state.phase -ceq $(if($unknown){'Quarantined'}else{'Committed'})) 'Unexpected restart outcome.'
            Check ($state.receipts -eq $(if($unknown){0}else{1})) 'Receipt duplicated or missing.'
            if (-not $unknown) {
                Check ($state.playerUnits -eq 10 -and $state.stationUnits -eq $(if($side -eq 'buy'){290}else{50})) 'Material reconciliation failed.'
                Check ($state.witnesses -eq 2) 'Operation witness count differs.'
            } else { Check ($state.reason -ceq 'NoDurableOperationEvidence') 'Unknown outcome was guessed.' }
            $before=Get-Content -LiteralPath (Join-Path $directory 'host.json') -Raw
            $null=Run-Lab @('run',$directory) $expected
            Check ($before -ceq (Get-Content -LiteralPath (Join-Path $directory 'host.json') -Raw)) 'Terminal replay rewrote the checkpoint.'
            Write-Host "PASS: $side / $cut -> $($state.phase), new-process recovery and replay."
        }
    }
    $bad=Join-Path $root 'corrupt'
    $null=Run-Lab @('init',$bad,'buy')
    '{not json' | Set-Content -LiteralPath (Join-Path $bad 'host.json') -Encoding utf8
    $null=Run-Lab @('run',$bad) 2
    Check ((Get-Content -LiteralPath (Join-Path $bad 'host.json') -Raw).Contains('{not json')) 'Corruption was reset instead of refused.'
    Write-Host 'PASS: 16 abrupt-exit scenarios, conservative unknown outcomes, replay and corruption refusal. Simulated inventory only.'
} finally { Remove-Item -LiteralPath $root -Recurse -Force }
