# Industrial Frontier - current checkpoint

Checkpoint: December 2, 2026 UTC (December 1 America/New_York).
Refresh refs and CI before acting. This checkpoint is on PR #12 until integrated.

## Ownership and restart

Read AGENTS.md and docs/development/WORKFLOW.md. ChatGPT owns design, source,
tests, CI, review and integration. PC agents do only bounded installed-game
probes, retail builds and isolated execution/observations. Do not send broad
subsystem implementation or merge/CI work back to the PC.
ChatGPT writes use 2clanker2furious, never a SensorOps/work identity. Do not reset
or overwrite concurrent work. No game binaries, raw decompilation, personal saves,
raw logs or credentials in GitHub; use sanitized evidence only.

## Verified milestones

DEV-001 is complete on issue #1. The latest accepted local evidence at clean
63b5143 covers load -> main menu -> reload -> main menu -> clean exit, a plugin-free
launch and project-plugin-only launch, using isolated direct-executable fixtures.
Steam build 26536832, assemblies 4.0.0.3169, runtime .NET 9.0.22. This is reported
local evidence, not a game run performed by ChatGPT. Steam -applaunch, visual UI
approval, persistent world identity and inventory authority are not established.
See docs/integration/VALIDATION.md and docs/history/DEV001-COMPLETE-0540ac5.md.

R00 is NOT complete. Physical mutation, ownership, world persistence, debug
interaction and trade reconciliation remain separate gates. The workbench is
still a headless developer tool, not an in-game market release.

## Branches and current work

- main was last observed at 2c39d56; refresh before integrating.
- PR #10 / dev/r00-environment-validation: 0540ac5; DEV-001 fixture and evidence.
- PR #12 / chatgpt/r00-cloud-first: this reconciliation preserves 0540ac5's
  menu/plain/plugin-only source and docs plus cloud runtime packaging and ordered
  lifecycle evidence checks. Its merge parents retain both histories.
- PR #13 / chatgpt/r00-save-validation: d28422e before this reconciliation;
  15 added save-validation cases and complete schema-1 compatibility. Merge the
  reconciled #12 into #13 before integrating. Do not discard the save fixes.
- New local branch dev/r00-dev002a-storage-inspection at 8781f78 contains a
  read-only inventory probe and retail findings. Cloud review is in progress;
  it has not been incorporated by this checkpoint. Do not duplicate it.

## Test evidence (exact revisions only)

- #10 head 0540ac5: run 46801684399 passed all four hosted jobs.
- Prior #12 head 59efc222: run 46799646748 passed all four jobs.
- #13 final previous checkpoint d28422e: run 46800054023 passed.
- This reconciliation's CI is pending; inspect the new run, not the old head.

Hosted checks are Windows/Linux build/tests, scripts (PowerShell 5.1 also on
Windows) and downloaded-artifact execution without rebuilding. Real native
plugin/playtest compilation requires the installed game. This chat currently
has no dotnet/pwsh executable and direct GitHub network access was unsuccessful;
use hosted checks instead of offloading ordinary implementation to PC agents.

## Current review findings / next concrete task

Reconcile #12/#13 and review/integrate the existing DEV-002a probe. The probe
currently auto-scans and selects candidates with enumeration-dependent collision
suffixes. Cloud work will make inspection explicitly opt-in, reject ambiguous
exact selectors and bound collection work with regression tests. No claim of
persistent entity identity is justified by equal coordinates after content load.
Use only already inspected retail APIs; ask local agents for narrow missing
signatures or to compile/run the prepared revision, not to design the solution.

Before stopping, record the actual final heads, PR states, CI runs, failures,
not-run checks and one concrete next task here. History documents are snapshots,
not instructions to repeat completed work. The temporary chat is not memory.
