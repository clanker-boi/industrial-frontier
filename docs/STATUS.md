# Industrial Frontier - current checkpoint

Checkpoint: December 2, 2026 UTC / December 1 America/New_York.
Refresh current branches, PRs and exact-head CI before acting.

## Ownership / resume

Read AGENTS.md and docs/development/WORKFLOW.md. ChatGPT owns design, source,
tests, CI fixes, review and integration. PC agents only compile or execute
prepared revisions against the installed game and return narrow sanitized
observations. The active packet is docs/development/LAST-MILE-DEV002A.md;
its issue #2 dispatch pins an exact SHA. No broad local implementation.
Cloud GitHub writes use 2clanker2furious, NEVER SensorOps/work accounts.
Preserve dirty local work and branches; no reset, force-push or credentials in
GitHub. Do not disturb a running game or attach a public self-hosted runner.

## Integration completed this session

- #10 merged into main at f5841fce: completed DEV-001 baseline.
- #12 reconciled with 0540ac5, retargeted and merged at 87da629d. Exact cloud
  head 43010d8 passed all four jobs in run 46806496401.
- #13 reconciled with #12, retargeted and merged at 6c75ac10. Exact head
  4aaecf2 passed run 46806634323. All strict-save fixes and 15 new core cases
  remain intact. No local development branch was overwritten or deleted.
- Working branch chatgpt/r00-storage-safety incorporates local 8781f78 and the
  integrated cloud fixes. It is NOT merged at this checkpoint. Inspect its PR
  and latest head before continuing. Its own new CI is pending.

## New cloud implementation on the working branch

Read docs/mechanics/DEV-002a.md. The production probe now defaults OFF unless
IF_R00_STORAGE_BLOCK is explicitly configured. It invalidates queued storage
reads on disposal and observed session replacement/detach/reattachment; rejects
ambiguous diagnostic keys instead of assigning enumeration-dependent suffixes;
bounds captured grids/blocks/inventories/item stacks; rejects incomplete snapshots
on limit failure; and truncates log summaries without truncating captured amounts.
Large coordinates no longer narrow to Int32. The native engine API surface is
unchanged. Added real-source contract regressions for those behaviors.

The native block visitor is not interruptible through a verified API. Bounded
capture is NOT a hard frame-time guarantee. No ownership, persistence or write
authority is inferred; no inventory or save mutation is added.

## Accepted versus reported versus pending

DEV-001 is complete on issue #1. Local clean 63b5143 demonstrated isolated
load/menu/reload/menu/exit, plugin-free launch and plugin-only launch with clean
exit. The reported retail build is Steam 26536832 / assemblies 4.0.0.3169 /
.NET 9.0.22. Steam -applaunch and visual UI approval were not established.

Local storage baseline 8781f78 reports clean 475d053 observing a non-loot station
crate in SurvivalNOFTUE on the server scene thread, with exact quantities and
matching diagnostic key across content loads. See docs/integration/VALIDATION.md
and docs/history/DEV002A-LOCAL-8781f78.md. This is reported local evidence for the
older source, NOT retail validation of the cloud safety changes. The archived
checkpoint retains earlier failures and limitations; it is not a task list.

Actual saved-world identifier persistence, ownership, multiplayer/dedicated
safety, reversible mutation, world-bound state and physical trade remain
unverified. DEV-002 as a whole and R00 remain incomplete. Headless workbench
success does not certify an installable gameplay release.

## Validation and next task

Execute the new branch's hosted Windows/Linux source/script/package checks and
inspect exact-head results. Source-contract doubles expose read-only inventory
members; they do not reproduce retail ABI. This chat has no dotnet/pwsh and
container GitHub DNS failed, so executable validation uses Actions, not an
invented local run. Do not transfer ordinary CI debugging to the gaming PC.

ChatGPT: finish review/CI and publish the exact LM-002 revision; integrate only
with truthful validation boundaries. Local: run only the packet's compile,
default-off and explicit existing-key checks when no game is active; return
specific blockers instead of changing APIs or broadening scope. No mutations.

Before ending the session update this file with actual PR/commit/run results,
failures/not-run checks and the next concrete task. Temporary chat is not memory.
