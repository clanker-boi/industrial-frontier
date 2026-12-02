# LM-002R - execute the repaired targeted read, not more development

Owner: PC execution agent. Source, tests, CI and integration: ChatGPT.
Exact executable revision: **416b35430ac76a8ba2597e585b991d01a413e5b4** (PR #17).
All four hosted jobs passed in run 46915234983. Later documentation-only changes
do not change this pinned test. The original LM-002 at 7ce4fcd already ran and
FAILED its third check; its report must not be overwritten or relabeled green.

## Question and boundaries

Does the repaired plugin compile against retail, remain disabled by default,
and complete the same explicitly selected read on both loads without leaving
before the production observation or exceeding an unchanged capture budget?

No preexisting SE2 process may be disturbed. Stop if one is running; do not
close it or use AllowExistingInstances. Only script-owned disposable processes,
private appData and diagnostics are allowed. No inventory/save mutation, personal
save, game-file modification, tool installation, persistent environment/Steam
change, source fix, budget increase or target substitution. This packet does
not include PR #16's Save/LoadSave flows or an ownership investigation.

## Checkout and existing SDK

Use a new clean detached worktree at the exact SHA. Preserve the active checkout.
Resolve the existing isolated SDK's absolute dotnet.exe path BEFORE entering the
new worktree; the new worktree does not inherit the old checkout's .local folder.
For example, from the existing development checkout:

~~~powershell
$dotnet = (Resolve-Path -LiteralPath '.\.local\dotnet\dotnet.exe').Path
$revision = '416b35430ac76a8ba2597e585b991d01a413e5b4'
git fetch origin chatgpt/r00-lm002-targeted-read
# Create a separate worktree at $revision using your existing safe local convention.
# Do not reset/switch a dirty checkout or reinstall the SDK.
~~~

After entering that worktree, verify `git rev-parse HEAD` equals $revision and
`git status --porcelain` is empty. Stop/report on mismatch or a missing existing
SDK. Do not publish local paths. Use the absolute $dotnet path for each command.

## Three checks, once each

Stop on the first failure; no repeat launch to find a favorable procedural world.

~~~powershell
# 1. Retail compile/stage only; no -Run.
.\scripts\Test-SE2Lifecycle.ps1 -DotNet $dotnet

# 2. Actual production plugin with no storage opt-in.
.\scripts\Test-SE2Lifecycle.ps1 -DotNet $dotnet -Mode PluginOnly -Content EmptyWorld -StorageBlock '' -Run -TimeoutSeconds 300

# 3. The SAME known-key Cycle as the failed run, not a new fixture.
$knownKey = 'grid[1052@8309,-10000,-276972]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0'
.\scripts\Test-SE2Lifecycle.ps1 -DotNet $dotnet -Mode Cycle -Content SurvivalNOFTUE -StorageBlock $knownKey -RequireStorage -Run -TimeoutSeconds 300
~~~

Comparison values from the prior first-load observation, not new expectations
invented here: inventory definition 81a5c2bd-48ee-4085-867a-2607edd05da7;
RocketLauncherAmmo 248b2687-a9c6-4806-8c55-d0fe4ba65784, amount 1; mass 88/1050;
not loot; block orientation [Forward:Right, Up:Up]. Report differences faithfully.

## New evidence to return on issue #2

For each check, source SHA/dirty flag, retail/runtime identities, compile outcome,
run ID, PASS/FAIL/BLOCKED, process exit, warnings and foreign/reporter/stopped
counts. Check 2 must still have zero production inspection activity.

For check 3 include both driver `inspections` and the separately recorded
`productionInspections`, plus ordered production-completion events before each
menu transition and production scheduled/completed/failed counts. Both production
results must be current, on the server scene, successful and select the required
key. A driver-only observation is insufficient. Zero exit alone is insufficient.

Every inspection now carries `statistics`: scope, gridsVisited, gridsMatched,
blocksCaptured, inventoriesCaptured and itemStacksCaptured. ExactTarget reports
scoped reads, not the number of all storage inventories in the world. A refusal
also carries `limitViolation`: budget, limit and observedAtLeast. This records
the first rejected count, not a total census. Include these structured values
on failure; do not raise the limits. A null production result or a
ProductionInspectionWaitTimedOut event is failure, not permission to weaken checks.

Keep raw logs, saves and full local build fingerprints local. Publish only the
sanitized observations above. The 60-second production wait and unchanged global
watchdog are stop conditions, not guaranteed run duration. Native traversal time
is still unbounded by the capture caps. This remains a read-only diagnostic, not
physical trading, persistent binding or authority proof. ChatGPT handles the next
source change; a posted task is not proof that it has been executed.
