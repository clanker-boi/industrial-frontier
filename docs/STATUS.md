# Industrial Frontier - current checkpoint

Checkpoint: December 2, 2026 UTC / December 1 America/New_York.
Refresh current main, PRs and exact-head CI before acting. This checkpoint ships
with PR #15. Read it on main once #15 is merged; otherwise use its source branch.

## Ownership and resumption

Start with AGENTS.md and docs/development/WORKFLOW.md. ChatGPT owns design,
implementation, regression tests, CI failures, review and integration. PC agents
only perform bounded installed-game probes/builds and execute prepared fixtures.
Do not delegate subsystem implementation or merge/CI cleanup to the gaming PC.

Cloud GitHub publisher is 2clanker2furious, NEVER SensorOps/work accounts.
Local agents have separate user-authorized project identities; that does not
change the cloud publisher. Preserve dirty checkouts and branches; no reset,
force-push or credentials in the repository. Do not disturb active games or
attach the personal PC as a public Actions runner. No game DLLs, raw decompiled
source, personal saves/paths or raw game logs in commits or artifacts.

## Integration performed this session

| PR | Result / exact integration |
| --- | --- |
| #10 | Merged into main as f5841fceeea8fe91023c234764638137d2b7a6e4; completed DEV-001 baseline |
| #12 | Reconciled latest 0540ac5 lifecycle work and merged as 87da629d1a1eb31e3d3517ec96f4040e1e0f6658 |
| #13 | Reconciled strict-save fixes and merged as 6c75ac1035df6edfb6edf4c9849de2c1dbb46c51 |
| #14 | Local storage baseline at 8781f78 incorporated with its history into #15; do not separately merge it over the cloud changes |
| #15 | Integration vehicle for local probe plus cloud safety implementation; check its live merged state/merge SHA |

All local branches were retained without overwriting or force-pushing them.
PR #15 / chatgpt/r00-storage-safety includes the main ancestry and the complete
8781f78 local probe history. If it is open, review its recorded CI and remaining
retail-validation boundary before integrating. A merge is source integration,
not certification of a gameplay release or completion of DEV-002/R00.

## New cloud implementation

The real plugin source now:
- Defaults storage inspection OFF unless IF_R00_STORAGE_BLOCK explicitly opts in.
- Invalidates queued storage reads before entity queries after disposal or an
  observed server replacement/detach/reattachment, including reuse of the same object.
- Refuses colliding exact diagnostic keys rather than assigning order-dependent
  suffixes. Name/default selection is discovery only, not durable identity.
- Caps captured grids, blocks, inventories and item stacks, returning no partial
  selection on limit failure. Snapshot quantities stay exact; log summaries cap
  their item list. Non-finite positions fail and distant positions do not narrow
  to Int32. Item-list results are read-only.

The actual native block visitor has no verified early-stop overload. These caps
bound retained data/downstream work, NOT worst-case traversal or frame time.
The engine API calls remain those inspected locally; this exact changed source
still requires its own retail compile/run evidence. No mutation/save writes.
See docs/mechanics/DEV-002a.md for contract, tests and limitations.

Cloud review also caught two harness issues before dispatch: a blank selector
could inherit IF_R00 settings from the parent, and PluginOnly still demanded an
automatic inspection after inspection was made opt-in. SE2.PlaytestPolicy.ps1
now sets only the child environment and checks default-off versus explicitly
enabled activity. Tests cover all three modes, stale overrides, invalid counters
and wiring into the real launcher. The parent environment is not changed.

## Verified CI evidence

| Exact source / scope | Actions run | Observed result |
| --- | --- | --- |
| #12 reconciled head 43010d8 | 46806496401 | All four hosted jobs passed |
| #13 reconciled head 4aaecf2 | 46806634323 | Completed successfully |
| main 6c75ac10 after the three merges | 46807219144 | Push workflow completed successfully |
| Initial storage-safety bdf6436 | 46807457814 | All four jobs passed; inspected Linux log shows 25 core and 43 contract tests, 0 compiler warnings/errors |
| Complete executable source 7ce4fcd3bdd3098e588c96e0fc12b3a3bf441f1e | [46808006493](https://github.com/clanker-boi/industrial-frontier/actions/runs/46808006493) | All four jobs passed, including new child-environment/count-policy tests on Windows/Linux and Windows PowerShell 5.1 |

Both downloaded-workbench jobs execute the artifact without source checkout or
rebuild. The initial safety run tested PR merge revision e566e0d34890025edb80bd17324504dc810bf899;
artifact metadata records the tested checkout, not necessarily the literal head.
The checkpoint/README/packet follow-up changes documentation only; its run and
the main merge's push run must be inspected separately. Do not attach older CI
evidence to an untested SHA. No unresolved hosted failure was observed at 7ce4fcd.
Older pinned Actions still emit Node deprecation warnings (not compiler failures).

This chat had no dotnet or pwsh executable; direct container GitHub DNS failed.
Executable proof here comes from inspected Actions results, not invented local
execution. Hosted contract tests compile real plugin sources against original
read-only test doubles; they do not prove retail ABI, authority or gameplay.

## Real-game evidence and remaining gates

DEV-001 is complete on issue #1. Local clean 63b5143 demonstrated isolated
load -> menu -> reload -> menu -> clean exit, plugin-free launch and plugin-only
launch. Steam build 26536832, assemblies 4.0.0.3169, runtime .NET 9.0.22.
These are reported local observations, not tests run by this chat. Steam
-applaunch and a visual UI playtest were not established.

Local storage baseline 8781f78 reports clean 475d053 reading a fixed non-loot
station crate in SurvivalNOFTUE on the server scene thread, with exact units
and matching diagnostic coordinates across content loads. Its issue #2 report
contains the complete fixture key/definition IDs. The report is archived in
docs/history/DEV002A-LOCAL-8781f78.md; earlier failures are preserved. This is
NOT retail evidence for the newer safety/harness revision.

Saved-world identifier persistence, ownership, multiplayer/dedicated authority,
reversible mutation, world-bound state and physical trade remain unverified.
DEV-002 as a whole and R00 are incomplete. Content reload is not a save/reload
persistence test; rounded coordinates are not durable entity identifiers.

## Local evidence - saved-world identity (draft PR, pending cloud review)

Local agent (PrestonGardner5081), branch dev/r00-dev002a-save-identity: main
20c0e0e plus the PR #14 branch's later save/load work, merged as 9dd55ba. It
is offered as a draft PR for the cloud owner to review and integrate. It does
not execute the LM-002 packet; that remains pending for 7ce4fcd.

- Retail 4.0.0.3169 has no persistent grid/block identifier: object builders
  carry none, save references are fresh per-save integers, `Entity.DEntity` is
  a runtime `index:version` handle (changed on every load) and mission IDs
  exist only on mission-tagged entities. The selected crate's components
  (recorded per inspection) include no identifier component. The positional
  key therefore stays the identity; runtime handles are observations only.
- Test-only `DisposableSave` (Playtest assembly) calls
  `SaveSessionComponent.ISaveShortcut.SaveGameImplementation("IF-R00-<runId>")`
  on the server scene thread, the game's own server-side save entry, then
  `DoesSaveExistImplementation`. The controller also requires the container in
  the private appData and the game's "Finished save ...: Success" log line.
- Clean 9dd55ba, isolated hidden runs, exit 0, 0 warnings:
  Save a9415d4e (`@loot`; encounter-loot Crate100 on `grid[189@7182,-14671,-274692]`,
  7 stacks, mass 32; save `Success` in 4.6 s) -> process B LoadSave 78af5014
  started with `-start:` on a copy of that save: key, definitions, millimetre
  position `7182.114,-14670.906,-274692.179`, orientation, mass and every stack
  matched in all snapshots; handles 411:1 -> 853:1 -> 3008:1. A fresh content
  reload (4c5edda0, `@loot`) re-placed grids and re-rolled loot, so it matched
  nothing, as expected. The same results were seen earlier on the pre-merge branch
  (329b05e, 94e1304), including the fixed station crate.
- Still unverified: ownership/authority (the block carries a
  `BlockPermissionsComponent`, not yet read), dedicated/multiplayer servers,
  identity for grids that move (the key embeds world position), restore
  strategy and the server-side mutation API. DEV-002b stays blocked on those.

## Exact next task

Local packet: docs/development/LAST-MILE-DEV002A.md, prepared executable revision
**7ce4fcd3bdd3098e588c96e0fc12b3a3bf441f1e**. Issue #2 carries the dispatch.
Only compile, test the default-off PluginOnly case, and run one explicit known-key
Cycle. The full known key and prior comparison values are in the packet; no
rediscovery or broad API-indexing assignment. Stop/report if a game is active,
compilation fails, a limit or ambiguity is reported, or runtime isolation fails.
No routine AllowExistingInstances, mutations, personal saves or repeated costly
runs to conceal failure. Return sanitized observations for the exact SHA.
A posted packet is not evidence it has been read or executed.

ChatGPT next: review LM-002's returned evidence and fix any observed failure;
then design the narrow ownership/persistent-reference probe needed before any
inventory mutation, using actual installed signatures rather than assumptions.
Do not repeat completed DEV-001 testing or ask local agents to implement a
subsystem. Keep small, independently demonstrable increments.

Before ending the next session, refresh this checkpoint with actual heads,
PR/run results, failures/not-run tests and the next concrete task. The temporary
chat and sandbox are not persistent project memory; work does not continue
automatically after a response.
