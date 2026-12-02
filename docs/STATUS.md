# Industrial Frontier - current checkpoint

Checkpoint: December 1, 2026 America/New_York (December 2 UTC).
This is a snapshot; refresh GitHub before acting. Pending changes are not main.

## Start here / ownership

Read AGENTS.md and [the workflow](development/WORKFLOW.md). **ChatGPT does the
heavy lifting; local agents do only the installed-game last mile.** ChatGPT owns
design, implementation, tests, build/diagnostic scripts, CI fixes and integration.
The local assignment is [LM-001](development/LAST-MILE-DEV001.md), not broad code
or CI work. Do not disturb a user's active game/settings/saves or register a
public-repository self-hosted runner. Writes here use 2clanker2furious only.

## Branches and concurrent work

- main last inspected: 2c39d56ce115eefe45d85fa6ac337b4fcc472727.
- PR #10 / dev/r00-environment-validation advanced from 4134cd7 to
  4c8b236428a5e76373697d5ea17ab80e9d6c9797 while cloud work was in progress.
- PR #11 was incorporated into #10, not main; its old branch is not the newest handoff.
- PR #12 / chatgpt/r00-cloud-first contains packaging, evidence checks and ownership
  docs, and now reconciles the new local work without writing to the local branch.
- PR #13 / chatgpt/r00-save-validation adds strict save validation, stacked on #12.
  Its tested save head is 82a0dee04395923b67f48bf4c36dbeea1b1d3aac. Refresh both
  heads and CI before integration; do not overwrite uncommitted local work.

ChatGPT retained the local Release no-PDB setting, new opt-in retail test driver,
log-directory override and the local account note. The cloud staging/allowlist
supersedes the overlapping in-place package cleanup: it also removes stale files
without deleting unknown destination content. Debug builds can still use local
symbols; Release intentionally does not emit them. Local runtime source remains
excluded from hosted retail compilation. Only simulation/source contracts run in CI.

## Implemented by ChatGPT in this session

- Strict runtime-only packaging with fresh staging, allowlisted runtime files,
  path-leak checks, link/unknown-file rejection and safe package replacement.
- Cross-platform and PowerShell 5.1 packaging/evidence tests; fresh downloaded
  package verification retained.
- Ordered lifecycle report validation, not just marker counts. It rejects
  incomplete cycles, inconsistent runtime/PID evidence, failed dispatch/probes,
  Steam relaunch and diagnostic-report restart evidence.
- Correction based on the new local observation: normal shutdown may have no
  Terminate/exit-code line. The collector records final engine disposal; the
  checker accepts it only as log evidence, never as observed process-exit proof.
- Ownership contract, narrow local task packet and durable notes, with historical
  reports archived instead of erased.
- PR #13: reject incomplete schema-1 saves instead of defaulting balances/cargo
  to zero; preserve complete old saves and explicit zero values; add 15 core
  cases and actual downloaded-workbench failure/recovery checks.

## Verified cloud evidence before this integration

| Head | Run | Observed result |
| --- | --- | --- |
| b4d06cd (packaging) | 46797963666 | All four hosted jobs passed |
| def0e41 (packaging/evidence) | 46798347249 | All four jobs passed, including PS5.1 and package consumers |
| 84299b8 (checkpoint only) | 46798648840 | Completed successfully |
| 93c2dcd (first save fix) | 46798788657 | Failed one original version-error regression; 24/25 core cases passed |
| 82a0dee (save correction) | 46799083838 | Completed successfully |

The save failure was fixed by selecting/rejecting the schema before interpreting
its state; the original test was preserved, not weakened. Newly reconciled native
source and normal-shutdown evidence handling need their own fresh CI. Inspect
#12/#13 latest runs; do not attach older results to a new SHA.

Executable evidence comes from hosted Actions; this chat did not run .NET or
PowerShell locally. No retail build or runtime test was performed in this chat.

## New actual retail report - do not repeat stale blockers

The local report at #10 head 4c8b236 records clean native revision 7e254e8,
Steam build 26536832, references 4.0.0.3169 and runtime .NET 9.0.22. Run 25ce3f1a
completed two paired attach/detach cycles, plugin and driver disposal, and an
observed process exit 0 with no foreign process or Steam/report restart. It ran
with NO pre-existing game process. This supersedes the earlier Steam-relaunch
blocker for that exact test. It is reported local evidence, not a cloud observation.

The full report, earlier failures, timestamps and hashes are preserved in
[LOCAL-LIFECYCLE-4c8b236.md](history/LOCAL-LIFECYCLE-4c8b236.md). Earlier project
history is in [STATUS-before-cloud-first.md](history/STATUS-before-cloud-first.md).
Normal Steam launch without the plugin and menu/UI transitions remain unverified.
The empty content-world reload is not proof of player-save persistence. Authority,
inventory mutation, world-bound persistence and physical trade are not validated.
**DEV-001 remains open pending its remaining checks; R00 is not complete.**

## Immediate next actions

ChatGPT: complete reconciliation CI, review the evidence and preserve exact
results here. Continue owning subsequent implementation and CI; do not hand
merge conflicts or ordinary code work back to the PC. Local: only LM-001's
remaining observations and sanitized report return. Reprocess existing logs
before requesting another expensive runtime run. Never bypass isolation guards.

Before ending a session, record current branches, tested SHAs/runs, failures,
not-run checks and the next task. The temporary chat is not the project memory.
