# Static policy for .github/workflows/release.yml, the release-only build against reference stubs. Hosted-safe:
# reads text only. PowerShell 5.1 and 7. The rules are Get-IFReleaseWorkflowViolations in scripts/SE2.RefStubs.ps1:
#   - triggers: push of v* tags and workflow_dispatch only; never pull_request, pull_request_target, workflow_run,
#     schedule or comments; the job is limited to v* tag refs and runs in the protected "release" environment;
#   - one job, so the stub deploy key cannot reach a job outside that environment; top-level contents: read;
#   - every action pinned by a full commit SHA; no actions/cache, upload-artifact or download-artifact; no cache input;
#   - both checkouts persist-credentials: false; the private stub checkout uses ssh-key from SE2_REF_STUBS_DEPLOY_KEY
#     (a read-only deploy key) and path .se2-ref; no checkout passes a token;
#   - nothing copies, lists or prints .se2-ref, and an if: always() step removes it;
#   - exactly one "gh release create", a --draft with --verify-tag, attaching only the zip and its checksum;
#   - the offline compatibility check (scripts/Test-GameCompat.ps1 -Package, every DLL of the packaged zip) against the
#     .se2-ref stubs runs after Build-IFRelease.ps1 and before the draft release, and a break fails the run.
#   - a gate before the stub checkout: the tag commit is on main and has a successful ci.yml run.
# Each rule has a negative self-test: a mutated copy of the real workflow must fail with the expected message.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts/SE2.RefStubs.ps1')
function AssertTrue([bool]$ok, [string]$why) { if (-not $ok) { throw "FAIL: $why" } }

$workflow = Get-Content -LiteralPath (Join-Path $repo '.github/workflows/release.yml') -Raw
$violations = @(Get-IFReleaseWorkflowViolations $workflow)
AssertTrue ($violations.Count -eq 0) "release.yml violates the release policy: $($violations -join '; ')"

function Assert-Rejected([string]$label, [string]$text, [string]$expected) {
    $found = @(Get-IFReleaseWorkflowViolations $text)
    AssertTrue ($found.Count -gt 0) "Mutation '$label' was not rejected."
    AssertTrue (@($found | Where-Object { $_.Contains($expected) }).Count -gt 0) "Mutation '$label' was rejected for the wrong reason: $($found -join '; ')"
}
function Replace-Once([string]$text, [string]$old, [string]$new) {
    $i = $text.IndexOf($old)
    AssertTrue ($i -ge 0) "Self-test anchor missing in release.yml: $old"
    return $text.Substring(0, $i) + $new + $text.Substring($i + $old.Length)
}
$nl = if ($workflow.Contains("`r`n")) { "`r`n" } else { "`n" }

Assert-Rejected 'pull_request trigger' (Replace-Once $workflow "  workflow_dispatch:$nl" "  workflow_dispatch:$nl  pull_request:$nl") 'only push (v* tags) and workflow_dispatch'
Assert-Rejected 'pull_request_target trigger' (Replace-Once $workflow "  workflow_dispatch:$nl" "  workflow_dispatch:$nl  pull_request_target:$nl") 'only push (v* tags) and workflow_dispatch'
Assert-Rejected 'branch push' (Replace-Once $workflow "    tags: ['v*']" "    branches: [main]$nl    tags: ['v*']") 'lists branches'
Assert-Rejected 'any tag' (Replace-Once $workflow "    tags: ['v*']" "    tags: ['*']") "tags: ['v*']"
Assert-Rejected 'no environment' (Replace-Once $workflow "    environment: release$nl" '') "protected 'release' environment"
Assert-Rejected 'other environment' (Replace-Once $workflow '    environment: release' '    environment: staging') "protected 'release' environment"
Assert-Rejected 'no tag guard' (Replace-Once $workflow "    if: startsWith(github.ref, 'refs/tags/v')$nl" '') 'limited to v* tag refs'
Assert-Rejected 'write-all top level' (Replace-Once $workflow "permissions:$nl  contents: read" "permissions: write-all") 'contents: read'
Assert-Rejected 'actions/cache' (Replace-Once $workflow "      - name: Read the pinned game build" "      - uses: actions/cache@0400d5f644dc74513175e3cd8d07132dd4860809$nl        with:$nl          path: .se2-ref$nl          key: ref$nl      - name: Read the pinned game build") 'caches'
Assert-Rejected 'upload-artifact' (Replace-Once $workflow "      - name: Remove the reference stubs" "      - uses: actions/upload-artifact@ea165f8d65b6e75b540449e92b4886f43607fa02$nl        with:$nl          name: ref$nl          path: .se2-ref$nl      - name: Remove the reference stubs") 'artifacts'
Assert-Rejected 'setup-dotnet cache' (Replace-Once $workflow "          dotnet-version: '10.0.x'" "          dotnet-version: '10.0.x'$nl          cache: true") 'enables a cache'
Assert-Rejected 'unpinned action' (Replace-Once $workflow 'actions/setup-dotnet@67a3573c9a986a3f9c594539f4ab511d57bb3ce9' 'actions/setup-dotnet@v4') 'not pinned'
Assert-Rejected 'persisted credentials' (Replace-Once $workflow "          fetch-depth: 1$nl          persist-credentials: false" "          fetch-depth: 1") 'persist-credentials'
Assert-Rejected 'second job' ($workflow.TrimEnd() + "$nl  leak:$nl    runs-on: ubuntu-latest$nl    steps:$nl      - run: echo hi$nl") 'exactly one job'
Assert-Rejected 'extra secret' (Replace-Once $workflow '          GH_TOKEN: ${{ github.token }}' '          GH_TOKEN: ${{ secrets.OTHER_TOKEN }}') "only SE2_REF_STUBS_DEPLOY_KEY"
Assert-Rejected 'token instead of deploy key' (Replace-Once $workflow '          ssh-key: ${{ secrets.SE2_REF_STUBS_DEPLOY_KEY }}' '          token: ${{ secrets.SE2_REF_STUBS_TOKEN }}') 'never a token'
Assert-Rejected 'token beside deploy key' (Replace-Once $workflow '          ssh-key: ${{ secrets.SE2_REF_STUBS_DEPLOY_KEY }}' "          ssh-key: `${{ secrets.SE2_REF_STUBS_DEPLOY_KEY }}$nl          token: `${{ github.token }}") 'never a token'
Assert-Rejected 'deploy key from another secret' (Replace-Once $workflow 'secrets.SE2_REF_STUBS_DEPLOY_KEY' 'secrets.OTHER_KEY') 'ssh-key from SE2_REF_STUBS_DEPLOY_KEY'
Assert-Rejected 'no credential on the stub checkout' (Replace-Once $workflow "          ssh-key: `${{ secrets.SE2_REF_STUBS_DEPLOY_KEY }}$nl" '') 'ssh-key from SE2_REF_STUBS_DEPLOY_KEY'
Assert-Rejected 'no cleanup' (Replace-Once $workflow "          Remove-Item -LiteralPath .se2-ref -Recurse" "          Write-Host skip -Recurse") 'remove the .se2-ref'
Assert-Rejected 'cleanup not always' (Replace-Once $workflow "      - name: Remove the reference stubs and build outputs$nl        if: always()$nl" "      - name: Remove the reference stubs and build outputs$nl") 'remove the .se2-ref'
Assert-Rejected 'not a draft' (Replace-Once $workflow ' --draft' '') 'draft'
Assert-Rejected 'extra asset' (Replace-Once $workflow '"$env:IF_CHECKSUM" --repo' '"$env:IF_CHECKSUM" "$env:IF_STUBS" --repo') 'only the zip and its checksum'
Assert-Rejected 'release upload' ($workflow.TrimEnd() + "$nl          gh release upload v1 x$nl") 'gh release upload'
Assert-Rejected 'no compat check' (Replace-Once $workflow '          ./scripts/Test-GameCompat.ps1 -GameDir' '          Write-Host skip -GameDir') 'offline compatibility check'
Assert-Rejected 'compat check after release' ((Replace-Once $workflow '          ./scripts/Test-GameCompat.ps1 -GameDir' '          Write-Host skip -GameDir').TrimEnd() + "$nl          ./scripts/Test-GameCompat.ps1 -GameDir `".se2-ref/builds/`$env:IF_STEAM_BUILD`" -Plugin x$nl          if (`$LASTEXITCODE -ne 0) { throw 'x' }$nl") 'offline compatibility check'
Assert-Rejected 'compat check of chosen DLLs only' (Replace-Once $workflow '-Package "$env:IF_ZIP"' '-Plugin x.dll') 'whole packaged zip'
Assert-Rejected 'compat break ignored' (Replace-Once $workflow "          if (`$LASTEXITCODE -ne 0) { throw 'Offline compatibility check failed" "          if (`$false) { throw 'Offline compatibility check failed") 'must fail the release run'
Assert-Rejected 'stub listing' (Replace-Once $workflow '          Remove-Item -LiteralPath .se2-ref -Recurse' "          Get-ChildItem .se2-ref -Recurse$nl          Remove-Item -LiteralPath .se2-ref -Recurse") 'copy, list or print'

# The gate (PR #58 review M3): on main and a green ci.yml run, checked before the stub checkout.
Assert-Rejected 'no main check' (Replace-Once $workflow '          git merge-base --is-ancestor $sha origin/main' '          Write-Host skip') 'is on main'
Assert-Rejected 'GITHUB_SHA instead of HEAD' (Replace-Once $workflow '$sha = (git rev-parse HEAD).Trim()' '$sha = $env:GITHUB_SHA') 'is on main'
Assert-Rejected 'no CI check' (Replace-Once $workflow '--workflow ci.yml' '--workflow other.yml') 'Get-IFCiGateProblems'
Assert-Rejected 'runs without event' (Replace-Once $workflow '--json status,conclusion,databaseId,event,headBranch' '--json status,conclusion,databaseId') 'Get-IFCiGateProblems'
Assert-Rejected 'CI problems ignored' (Replace-Once $workflow 'if ($problems.Count -gt 0) { throw ' 'if ($problems.Count -gt 0) { Write-Warning ') 'Get-IFCiGateProblems'
$gateStart = $workflow.IndexOf('      - name: Require a commit on main with a green ci.yml run')
$gateEnd = $workflow.IndexOf('      - name: Read the pinned game build')
AssertTrue ($gateStart -ge 0 -and $gateEnd -gt $gateStart) 'Self-test anchor missing in release.yml: the gate step.'
$gate = $workflow.Substring($gateStart, $gateEnd - $gateStart)
$withoutGate = $workflow.Remove($gateStart, $gate.Length)
Assert-Rejected 'gate after the stub checkout' ($withoutGate.Replace('      - name: Remove the reference stubs and build outputs', $gate + '      - name: Remove the reference stubs and build outputs')) 'is on main'
AssertTrue ($workflow -match '(?m)^      actions: read\s*$' -and $workflow -match '(?m)^          fetch-depth: 0\s*$') 'The release job reads ci.yml runs (actions: read) and checks out full history for origin/main.'

# The gate's run filter (Get-IFCiGateProblems, shared with Publish-IFRelease.ps1), on synthetic gh run list data.
. (Join-Path $repo 'scripts/SE2.ReleaseBuild.ps1')
$sha = 'a' * 40
function New-Run([string]$event, [string]$branch, [string]$status, [string]$conclusion, [int]$id) { [pscustomobject]@{ event = $event; headBranch = $branch; status = $status; conclusion = $conclusion; databaseId = $id } }
function Get-Gate($runs) { @(Get-IFCiGateProblems $runs 'v1.2.3' $sha) }
AssertTrue (@(Get-Gate @((New-Run 'push' 'main' 'completed' 'success' 1))).Count -eq 0) 'A green push run on main passes the gate.'
AssertTrue (@(Get-Gate @((New-Run 'push' 'main' 'completed' 'success' 1), (New-Run 'push' 'v1.2.3' 'completed' 'success' 2))).Count -eq 0) 'Green push runs on main and on the tag pass the gate.'
$rejectedRuns = [ordered]@{
    'a pull_request run only' = @((New-Run 'pull_request' 'local/feature' 'completed' 'success' 3))
    'a workflow_dispatch run only' = @((New-Run 'workflow_dispatch' 'main' 'completed' 'success' 4))
    'a push run on another branch only' = @((New-Run 'push' 'local/feature' 'completed' 'success' 5))
    'no runs' = @()
    'a newer main run still in progress' = @((New-Run 'push' 'main' 'in_progress' '' 7), (New-Run 'push' 'main' 'completed' 'success' 6))
    'a queued tag run' = @((New-Run 'push' 'v1.2.3' 'queued' '' 9), (New-Run 'push' 'main' 'completed' 'success' 8))
    'an older failed main run beside a green one' = @((New-Run 'push' 'main' 'completed' 'success' 11), (New-Run 'push' 'main' 'completed' 'failure' 10))
    'a cancelled tag run' = @((New-Run 'push' 'v1.2.3' 'completed' 'cancelled' 13), (New-Run 'push' 'main' 'completed' 'success' 12))
}
foreach ($case in $rejectedRuns.GetEnumerator()) { AssertTrue (@(Get-Gate $case.Value).Count -gt 0) "The CI gate must refuse $($case.Key)." }
AssertTrue (@(Get-Gate @((New-Run 'pull_request' 'x' 'completed' 'failure' 14), (New-Run 'push' 'main' 'completed' 'success' 15))).Count -eq 0) 'A failed pull_request run does not count either way.'

# The release build script and the stub repo's checkout folder are kept out of git.
AssertTrue ((Get-Content -LiteralPath (Join-Path $repo '.gitignore') -Raw) -match '(?m)^\.se2-ref/\s*$') '.gitignore must ignore .se2-ref/.'
# ci.yml (pull requests) never touches the stubs or their secret.
$ci = Get-Content -LiteralPath (Join-Path $repo '.github/workflows/ci.yml') -Raw
AssertTrue ($ci -notmatch 'SE2_REF_STUBS|se2-ref|IFReferenceStubs') 'ci.yml must not reference the stub repo, its secret or stub builds.'
foreach ($other in @(Get-ChildItem -LiteralPath (Join-Path $repo '.github/workflows') -File | Where-Object { $_.Name -ne 'release.yml' })) {
    AssertTrue ((Get-Content -LiteralPath $other.FullName -Raw) -notmatch 'SE2_REF_STUBS|se2-ref') "$($other.Name) must not reference the stub repo or its secret."
}
Write-Host 'PASS: release workflow policy (tag/dispatch only, release environment, pinned actions, no caches or artifacts, stubs removed, draft with zip and checksum only, deploy key not token, on-main gate and push-only, all-finished green-CI gate, offline compatibility check of the whole zip before the draft; 35 negative self-tests and 8 refused run sets).'
