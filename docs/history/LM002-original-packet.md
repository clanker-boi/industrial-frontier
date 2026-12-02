# LM-002 - compile and observe the prepared storage-safety revision

Owner: local execution agent. Implementation, tests, CI and integration: ChatGPT.
Prepared executable source: **7ce4fcd3bdd3098e588c96e0fc12b3a3bf441f1e** (PR #15).
Any subsequent documentation-only checkpoint does not change this test revision.
Use a separate clean worktree at that SHA; stop if it differs or needs source fixes.
Do not reset or switch a dirty existing checkout. Do not implement the next system.
The issue #2 dispatch confirms this packet after exact-head hosted checks pass.

## One question

Does the prepared read-only probe compile against the installed retail build,
remain disabled without configuration, and still capture the previously observed
station inventory when explicitly selected on the server scene?

## Preconditions and allowed effects

Record the requested SHA, clean/dirty state and game build identities. Use the
existing isolated .NET SDK and repo scripts. No new tool installs or persistent
PATH/Steam settings. Use a fresh artifacts/se2-playtests directory. No existing
SE2 process may be running: stop/report, do not close it or pass
AllowExistingInstances. Only script-owned disposable processes, logs and
transient fixture data may be created/closed. No inventory or save writes,
no changes to game files, no authority experiments and no personal saves.

## Prepared checks

1. Build the updated plugin/driver through Test-SE2Lifecycle.ps1 without -Run.
   On compile failure, return sanitized diagnostics and stop; ChatGPT fixes it.
2. Run PluginOnly with EmptyWorld and an empty StorageBlock. Verify attachment
   and clean exit with ZERO production inspection schedules/completions. The
   child-environment policy clears inherited project overrides; parent process
   and persistent environment settings are not changed.
3. Run one SurvivalNOFTUE Cycle with the exact known key below and RequireStorage.
   The existing driver retries streaming every two seconds up to 60 seconds/load.
   Verify key, inventory definition, exact amount/mass, loot flag, thread context,
   two observations and clean process exit. No new API-indexing pass is needed.

The target is taken from the local evidence comment on issue #2, not guessed:
[baseline observation](https://github.com/clanker-boi/industrial-frontier/issues/2#issuecomment-7334327921).
It is a diagnostic content-fixture key, NOT a stable world/entity identifier.

~~~powershell
.\scripts\Test-SE2Lifecycle.ps1 -DotNet .\.local\dotnet\dotnet.exe
.\scripts\Test-SE2Lifecycle.ps1 -DotNet .\.local\dotnet\dotnet.exe -Mode PluginOnly -Content EmptyWorld -StorageBlock '' -Run -TimeoutSeconds 300
$knownKey = 'grid[1052@8309,-10000,-276972]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0'
.\scripts\Test-SE2Lifecycle.ps1 -DotNet .\.local\dotnet\dotnet.exe -Mode Cycle -Content SurvivalNOFTUE -StorageBlock $knownKey -RequireStorage -Run -TimeoutSeconds 300
~~~

Earlier observation at clean 475d053: inventory definition
81a5c2bd-48ee-4085-867a-2607edd05da7, RocketLauncherAmmo definition
248b2687-a9c6-4806-8c55-d0fe4ba65784 amount 1, mass 88/1050, not encounter loot.
These are comparison values, not results for the new revision. Report differences
rather than altering the fixture to manufacture a match.

AmbiguousSelection or InspectionLimitExceeded is a refusal, not permission to
remove caps or choose another target. A streaming warning, timeout, foreign
process, report sender, nonzero exit, missing target or native assertion is a
failed/blocked test. Preserve raw logs locally and stop rather than repeatedly
launching expensive experiments.

## Return only sanitized evidence

Post to issue #2: exact source SHA, dirty flag, retail version/runtime, compile
outcome, default-off scheduled/read counts, run IDs, explicit-key result and
exact quantities, thread evidence, process exit/isolation observations and
PASS/FAIL/BLOCKED per check. No raw logs, local paths, game assemblies, personal
world data or decompiled bodies. Keep raw logs and full build fingerprints local.

Nothing here proves persistent identity or ownership. No mutation is authorized.
After these observations ChatGPT chooses and implements the next slice. Posting
a packet is not proof the local agent has read it or that work runs in background.
