# LM-002 - compile and observe the prepared storage-safety revision

Owner: local execution agent. Implementation, tests, CI and integration: ChatGPT.
The dispatch comment on issue #2 supplies the exact source commit. Use that SHA
in a separate clean worktree; stop if it differs or requires uncommitted fixes.
Do not reset or switch a dirty existing checkout. Do not implement the next system.

## One question

Does the prepared read-only probe compile against the installed retail build,
remain disabled without configuration, and still capture the previously observed
station inventory when explicitly selected on the server scene?

## Preconditions and allowed effects

Verify the requested SHA and record clean/dirty state and game build identities.
Use the existing isolated .NET SDK and the repo scripts. No new tool installs or
persistent PATH/Steam settings. Use a fresh artifacts/se2-playtests directory.
No existing SE2 process may be running: stop/report that blocker, do not close
it or pass AllowExistingInstances. Only the script-owned disposable processes,
logs and temporary data may be created/closed. No inventory or save writes,
no changes to game files, no authority experiments and no personal saves.

## Prepared checks

1. Build the updated plugin/driver through scripts/Test-SE2Lifecycle.ps1 without
   -Run. On compile failure return the sanitized diagnostics and stop; ChatGPT
   fixes source/CI. Do not improvise another API or rewrite the harness.
2. Run PluginOnly with EmptyWorld and an empty StorageBlock. Verify lifecycle
   attachment and clean exit, and that no production storage inspection was
   scheduled. This is the new default-off regression, not a repeat of all DEV-001.
3. Reuse the FULL exact station key from the previously successful local
   SurvivalNOFTUE driver report (not just a name or a partial coordinate).
   Run one Cycle with that key, RequireStorage, SurvivalNOFTUE and a 300-second
   timeout. The existing driver retries streaming for up to 60 seconds per load.
   Verify selected key, inventory definition, exact amounts, mass, non-loot flag,
   OnServerSceneThread and the two observation results. Existing engine APIs
   are unchanged; no wholesale API indexing is requested.

~~~powershell
.\scripts\Test-SE2Lifecycle.ps1 -DotNet .\.local\dotnet\dotnet.exe
.\scripts\Test-SE2Lifecycle.ps1 -DotNet .\.local\dotnet\dotnet.exe -Mode PluginOnly -Content EmptyWorld -StorageBlock '' -Run -TimeoutSeconds 300
# $knownKey is the full exact key from the existing successful LOCAL report.
.\scripts\Test-SE2Lifecycle.ps1 -DotNet .\.local\dotnet\dotnet.exe -Mode Cycle -Content SurvivalNOFTUE -StorageBlock $knownKey -RequireStorage -Run -TimeoutSeconds 300
~~~

If the previous full key is unavailable, report that specific blocker; do not
invent it. AmbiguousSelection or InspectionLimitExceeded must be reported as a
refusal, not worked around by choosing another inventory or removing caps.
A streaming warning, timeout, foreign process, report sender, nonzero exit,
missing selection or native assertion is a failed/blocked test. Preserve raw
logs locally and stop rather than repeatedly launching expensive experiments.

## Return only sanitized evidence

Post to issue #2: exact source SHA, dirty flag, retail version/runtime, compile
outcome, default-off scheduled/read counts, run IDs, explicit-key result and
exact quantities, thread evidence, process exit/isolation observations and
PASS/FAIL/BLOCKED for each check. No raw logs, local paths, game assemblies,
personal world data or decompiled bodies. Keep logs and full build fingerprints
local for follow-up; reviewed game definition IDs and fixture keys are sufficient.

Nothing in this packet proves persistent identity or ownership. No mutation is
authorized. After returning these observations, ChatGPT chooses and implements
the next slice. A posted comment does not mean this agent runs asynchronously.
