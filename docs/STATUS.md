# Industrial Frontier - current checkpoint

Checkpoint: December 2, 2026 (UTC and America/New_York).
Read this on PR #17 / `chatgpt/r00-lm002-targeted-read` until integrated, then on
main. Refresh branches, PRs and exact-SHA checks before acting. A checkpoint is
not a substitute for current evidence.

## Ownership and start here

ChatGPT owns design, implementation, source review, tests, CI fixes and integration.
PC agents only perform bounded installed-game compilation, probes and prepared
runtime tests. Read AGENTS.md and docs/development/WORKFLOW.md. Preserve active
checkouts; no resets, force pushes or work-account writes. Cloud publisher and
commit attribution are `2clanker2furious`, NEVER SensorOps. Local agents have
separately authorized project identities.

No game DLLs, raw decompilation, raw game logs, private paths or personal saves
in GitHub. No self-hosted gaming-PC runner. Do not interrupt an existing game.
No inventory mutation is enabled. DEV-001 is complete; DEV-002/R00 are not.

## Latest PC handoff - a failure, not a pending task

The [LM-002 result posted December 2 at 13:07 UTC](https://github.com/clanker-boi/industrial-frontier/issues/2#issuecomment-7346377168)
is for clean code **7ce4fcd3bdd3098e588c96e0fc12b3a3bf441f1e**, retail 4.0.0.3169,
Steam build 26536832 and runtime 9.0.22. It supersedes old pending-LM-002 notes.

| Check / local run | Reported observation |
| --- | --- |
| Compile / 6dc089bc | Passed, zero warnings/errors |
| Default-off PluginOnly / d02854f6 | Passed; all production storage counts zero, clean exit 0, no isolation failures |
| Explicit-key Cycle / 450dceda | FAILED on second load: InspectionLimitExceeded. First load found the known crate and exact expected contents; second load returned no partial selection |

The failed run did not identify which budget was exceeded. Production inspection
also scheduled zero times before the driver moved on (about 16 and 11 seconds
in the sessions); five engine probes are not five wall-clock seconds during
streaming. Process exit 0 is not a successful two-load test. The PC agent stopped
without retrying, changing caps or changing the fixture. ChatGPT acknowledged
and owns both corrections; do not send broad debugging back to the PC.

## Implemented in PR #17

- Exact-key requests skip block capture on unrelated grid positions and only
  describe the requested block/inventory slot. The full bounded grid scan still
  checks for later collisions; finding one match never bypasses the grid cap.
- All limits stay 128 grids, 20,000 captured blocks, 4,096 inventories and 16,384
  stacks. Discovery remains globally bounded. Exact-target counts are scoped
  reads, not a census of world inventories.
- Refusals retain no partial selection. They now report `limitViolation` with
  budget/limit/first rejected count, plus work `statistics` and a useful log line.
  The first rejected count is a lower bound, not a total count of the world.
- The production plugin publishes its actual completion through a process-local,
  weak-session-keyed diagnostic accessor. Results are invalidated on observed
  detach/replacement/reattachment/disposal; driver-only reads cannot satisfy it.
- The Cycle driver waits for that production completion before leaving each
  opted-in session, bounded by 60 seconds from attachment and the existing
  watchdog. Failures/missing required selections fail, not silently pass. Both
  production observations are recorded separately in driver-result.json.
- Added 19 source-contract regression cases; the shared fake engine tests are
  serialized to avoid races on their global singleton. Existing tests preserved.

These are capture/downstream-work bounds, not a guaranteed native traversal or
frame-time bound. The original exhausted budget is still unknown. Targeting
removes avoidable work but a future MaxGrids refusal is still possible and must
be reported, not hidden. No new retail API or write authority is assumed.

## Exact code / CI evidence

| Revision | Workflow | Observed result |
| --- | --- | --- |
| main 20c0e0e24d1799bb83ec50d5b30789eadb00e38e | 46808566914, push | Completed successfully; #10/#12/#13/#15 are integrated |
| PR #16 head 0ce3125f4094caa00bd72659e42a5381fed5cf8b | 46811098730 | Completed successfully; separate draft save harness |
| Targeted-read slice a298317554373d1e24aa4fa81f6f2e3d3f402d48 | 46914795023 | Completed successfully |
| Full repair **416b35430ac76a8ba2597e585b991d01a413e5b4** | [46915234983](https://github.com/clanker-boi/industrial-frontier/actions/runs/46915234983) | All four jobs passed; Windows/Linux build/tests and downloaded-package verification |

The full-repair Linux log was inspected: zero compiler warnings/errors,
**25 core + 62 contract tests passed**, all five script suites passed. Windows
PowerShell 5.1 passed too. The PR workflow checked out merge revision
`daa1afba0fcb00a48dc53b0b02f2c3be94a2b67a`; artifact metadata records that checkout.
Subsequent checkpoint edits are documentation only; check their runs separately.

This chat has no .NET/PowerShell executable and direct GitHub DNS failed here.
Executable evidence above comes from inspected hosted Actions, not a local run.
Hosted contracts compile actual production plugin sources against read-only
original doubles. The retail-only Playtest project is not compiled by those
jobs; the completion accessor is behavior-tested, while driver wiring is checked
in source. Exact-revision retail compilation and runtime testing remain necessary.

## Separate save/reload handoff - preserved, not silently integrated

Draft [PR #16](https://github.com/clanker-boi/industrial-frontier/pull/16), branch
`dev/r00-dev002a-save-identity`, head 0ce3125, reports real saved-world observations
at clean 9dd55ba: loot-crate position/definitions/mass/stacks matched after save,
reload and a second process, while runtime handles changed. This is reported
local evidence, not an LM-002 pass or durable world identity/ownership proof.

Cloud review comment on #16 records work still owned here: require source-run
controller/summary acceptance before a LoadSave copy, reject source-tree links,
reject unknown/unplaced positional evidence, and contain the complete asynchronous
save continuation. Narrow the identity claims to the inspected surfaces and
fixed fixture. No changes were pushed to that branch. Its save-writing test
flows are NOT part of #17 or the next PC packet.

## Immediate next task

PC: execute only **LM-002R** in docs/development/LAST-MILE-DEV002A.md against clean
**416b35430ac76a8ba2597e585b991d01a413e5b4**. Compile, confirm default-off, then one
same-key read-only Cycle. Return the new budget/statistics and production completion
evidence. Stop on any refusal, missing production result, timeout or isolation
failure. No cap changes, target substitutions, save flow or repeated runs.

ChatGPT: inspect that returned evidence, fix an observed failure here, and finish
PR #16's source/guard review and reconciliation separately. Only then define the
narrow ownership/permission probe before any reversible mutation. Do not infer
write permission from scene synchronization or positional correspondence.

PR #17 is source work pending the exact retail check; see live PR state before
merging. No local branch was overwritten. Prior checkpoint and original packet
are archived in docs/history/STATUS-before-LM002-repair.md and
LM002-original-packet.md. Historical test results must remain tied to their SHAs.
Update this file at session closeout. Temporary chat is not project memory;
no work runs automatically after a response.
