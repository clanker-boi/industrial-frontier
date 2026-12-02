# Industrial Frontier - current checkpoint

Checkpoint: December 1, 2026 America/New_York (December 2 UTC).
Refresh GitHub before acting. This is the PR #13 handoff, not a claim about main.

## Start here / ownership

Read AGENTS.md and [the workflow](development/WORKFLOW.md). **ChatGPT does the
heavy lifting; local agents do only the installed-game last mile.** ChatGPT owns
design, implementation, tests, build/diagnostic scripts, CI fixes, review and
integration. Missing tools in a chat sandbox are not a reason to transfer
ordinary implementation or CI debugging to the gaming PC; use hosted Actions.

Local assignment: [LM-001](development/LAST-MILE-DEV001.md). Each last-mile task
must name its revision, single question, commands/fixture, permitted effects,
stop conditions and sanitized return format. Do not disturb active games,
settings or saves; no public-repository self-hosted runner. ChatGPT writes use
2clanker2furious, never SensorOps/work identities. The local report's separate
account authorization does not change ChatGPT's publisher.

Until integrated, the freshest combined code and notes are on
`chatgpt/r00-save-validation` / PR #13. Recheck the local working tree before
switching branches. No reset, force-push or overwriting another agent's work.

## Branches and integration state

| PR / branch | Last inspected head | State at checkpoint |
| --- | --- | --- |
| main | 2c39d56ce115eefe45d85fa6ac337b4fcc472727 | Not changed by this session |
| #10 / dev/r00-environment-validation | 4c8b236428a5e76373697d5ea17ab80e9d6c9797 | Draft local-runtime PR into main |
| #12 / chatgpt/r00-cloud-first | 59efc222550be246500d083880a65e350a54e10d | Cloud packaging/evidence/ownership; incorporates #10's latest inspected work; targets #10 branch |
| #13 / chatgpt/r00-save-validation | Tested code: 94c3fe605455b2c981dcf90a6e89f712ec2adb68; following commit changes this checkpoint only | Strict saves, incorporates #12; targets #12 branch |

PR #11 was already incorporated into #10, not main. PRs #12/#13 remain open;
this session merged upstream history only into its own branches, not into main
or the active local branch. Reconcile later local changes before integrating.
Scope and reconciliation comments are on #10; a comment is not proof that a
local agent has read it. Do not ask the local agent to resolve these PRs' CI or
merge conflicts; ChatGPT owns that work.

## Implemented by ChatGPT

- Runtime-only workbench packaging: fresh staging, explicit runtime allowlist,
  no game/test DLLs or symbols, rejection of links/unknown entries, safe repeated
  packaging and UTF-8/UTF-16 checkout-path checks on shipped files.
- Hosted packaging regressions, source and downloaded-package tests, including
  PowerShell 5.1 on Windows and PowerShell 7 on both OSes.
- Ordered lifecycle evidence validation: startup, two paired attach/detach
  cycles, disposal, counts, PID/runtime/loader consistency, and rejection of
  Steam or diagnostic-report restarts. Log consistency never certifies authority
  or the complete game gate.
- Correct handling of observed normal engine disposal without a Terminate/exit
  code line. The collector records a final disposal marker; external process-exit
  observation is still required. Added positive/negative collector/checker tests.
- Explicit ownership instructions, bounded local packet, current handoff and
  archived historical reports instead of erasing concurrent work.
- Strict schema-1 save loading: incomplete JSON cannot silently zero cargo,
  balances or consumption. Version selection precedes field validation. Complete
  old saves, explicit zeroes and receipt replay remain compatible. Added 15 core
  cases plus real downloaded-workbench rejected-load/state-preservation checks.

The local branch advanced during implementation. ChatGPT retained its retail
playtest driver, native log override, Release no-PDB setting and local account
note. Cloud fresh staging replaces overlapping in-place PDB cleanup. Debug
configuration can still produce local symbols; Release intentionally does not.
The retail driver is not compiled against real game assemblies on hosted CI.

## Verified executable evidence

| Scope / exact code head | Actions run | Observed result |
| --- | --- | --- |
| Initial packaging b4d06cd | 46797963666 | All four jobs passed |
| First evidence checker def0e41 | 46798347249 | All four jobs passed |
| Checkpoint-only 84299b8 | 46798648840 | Completed successfully |
| First save fix 93c2dcd | 46798788657 | One original version-error test failed; 24/25 core cases passed |
| Corrected save fix 82a0dee | 46799083838 | Completed successfully |
| Reconciled #12: 59efc222550be246500d083880a65e350a54e10d | [46799646748](https://github.com/clanker-boi/industrial-frontier/actions/runs/46799646748) | All four hosted jobs passed |
| Combined #13: 94c3fe605455b2c981dcf90a6e89f712ec2adb68 | [46799708474](https://github.com/clanker-boi/industrial-frontier/actions/runs/46799708474) | All four hosted jobs passed |

The combined Linux build log was inspected: zero compiler warnings/errors,
25 core tests and 6 source-contract tests passed, plus development, packaging,
lifecycle-order and normal-shutdown evidence checks. Windows build/test and
PowerShell 5.1 steps passed. Both fresh-runner downloaded-package jobs passed.
The combined run checked out PR merge revision
6addd865ca385d92320095569d805ad3e6ea6cec, not the literal PR head; artifact metadata
records that tested checkout. This final checkpoint is documentation-only; its
new run must be checked separately rather than assigning older results to it.

Resolved failures: the prior #10 Linux PDB leak is avoided by the explicit
runtime package and retained Release symbol policy. The first save change
altered an established error for {"Version":999}; version-first parsing restored
it without weakening the old test. The normal-disposal checker correction was
based on local evidence, not fabricated exit markers. No unresolved source/test
failure remains at the two integrated code heads above.

These are inspected GitHub-hosted results. This chat did not run .NET/PowerShell
or the licensed game locally. Hosted source-contract tests use original test
doubles; they are not retail compatibility tests. Pinned older Actions still
emit Node deprecation warnings; major upgrades and dependency locking remain
separate maintenance, not a claimed completed change.

## Actual retail report - supersedes older startup-only snapshots

The local report at #10 head 4c8b236 records clean native revision 7e254e8,
Steam build 26536832, references 4.0.0.3169 and runtime .NET 9.0.22. Run 25ce3f1a
completed two paired attach/detach cycles, plugin/driver disposal, and observed
process exit 0, with no foreign process or Steam/report restart. It ran with
NO pre-existing game process. This is reported local evidence, not a cloud run.

Its complete report, earlier failures, timestamps and hash prefixes are in
[LOCAL-LIFECYCLE-4c8b236.md](history/LOCAL-LIFECYCLE-4c8b236.md). Older project
history is in [STATUS-before-cloud-first.md](history/STATUS-before-cloud-first.md).
Normal Steam launch without the plugin and menu/UI observations remain unverified.
Reloading the EmptyWorld content fixture is not proof of player-save persistence.
Authority, physical inventory, world-bound persistence and physical trade remain
unverified. **DEV-001 is still open for its remaining checks; R00 is incomplete.**

## Next concrete task and division

ChatGPT: own review/integration of #12/#13, then review LM-001's returned evidence
against issue #1. Do not wait idly or assign broad work to the PC; implement the
next narrow engine-independent or known-API slice with hosted regressions. Before
native inventory access, verify the server-scene synchronization/authority facts.
Do not invent hooks or close game gates from headless success.

Local: only reprocess the existing successful run's logs with the updated tools,
return sanitized controller/build/driver evidence, and obtain the remaining
safely authorized ordinary-launch/menu observations. No repeated successful
runtime run merely because an old note says it failed. No routine
-AllowExistingInstances and no interference with a user's active game.

Before ending any later session, update this file with actual changes, exact
SHAs/runs, failures, not-run checks and the next task. Work does not continue
automatically after a chat response. The temporary chat is not project memory.
