# Industrial Frontier - integrated candidate checkpoint

December 2, 2026. This checkpoint is on PR #22 / chatgpt/r00-device-candidate.
Refresh GitHub before acting. Start with AGENTS.md, then the pinned
[EDGE-003 packet](development/EDGE-HANDOFF.md). The repo is persistent project
memory; this temporary chat and its sandbox are not.

## Ownership and user direction

ChatGPT owns design, implementation, reviews, CI fixes, integration and handoffs.
The edge agent does installed-game facts, retail compilation and prepared native
execution only. Device windows are scarce: validate a coherent bundle, not one
question per visit. Preserve all local checkouts/branches and prior run evidence.
Cloud publisher is **2clanker2furious**, never SensorOps. No resets or force pushes.
No game DLLs, raw decompilation, raw logs, personal paths or saves leave the PC.
Do not interrupt a running game or configure a self-hosted public Actions runner.

## Integration now completed

| Work | Source / state |
| --- | --- |
| main | **12f91508dae278b7cc3382cca88bef1e6a46adc6** after merging #20; #18 preview already integrated |
| #20 disk recovery | Head cd130d8 passed all four jobs in **46947454582** before merge; actual downloaded abrupt-exit scenarios verified on Windows/Linux |
| #21 save guards | Head 0f9a5af standard run **46947726622** and guard run **46949021867** passed; no new retail execution implied |
| #22 combined source | **07c0602044ff11d1fcf90eb1e2e812dcfd9c3cfa**, CI **46956043594 (all four jobs passed)**; native runtime pending |

#22 preserves #19 head 2816be90 (including #17), #21 head 0f9a5af (including
local #16), and main history. The old native branches were not overwritten.
Those older PRs are component histories, NOT separate candidates to merge over
#22. Integration no longer needs the PC agent to reconcile branches.

## Candidate changes and cloud review

- Combined exact-key scoped reads/collision refusals/cap diagnostics with precise
  position, definition, mass, stack and component-name observations for save tests.
  Limits unchanged; capture bounds are not a guaranteed native traversal time.
- Actual production completion is required before leaving an opted-in world.
  Driver-only reads cannot satisfy it. Production and driver targets must match
  when storage is required. AfterSave uses a new driver read and the same session's
  prior production result; a new loaded session needs a fresh production result.
- Integrated accepted-save sealing, exact source/game/report/save hashes, bounded
  physical file-tree copying, unknown-position refusal and contained async saves.
- Added **compile-once** reuse: all game cases receive only the three project DLLs
  from the passed compile run, checked by source identity and file hashes before/
  after copying into new private staging. All nine retail reference hashes are
  captured, including previously omitted VRage.Multiplayer. Changes during prepare
  refuse launch. These checks are consistency, not hostile-local-user protection.
- Expanded the actual batch plan to seven cases: type catalog, compile, default-off,
  targeted content cycle, independent EmptyWorld, Save/reload, second-process load.
  Save need not wait for a separate content-cycle assertion to pass, but process B
  requires an accepted Save. Unsafe/unknown cleanup always stops all further work.
- InProgress is checkpointed before execution; resume never blindly retries it.
  Prior Passed/Failed evidence is retained. Deferred/Blocked work can resume only
  on the same source/game/plan. MaxMinutes is admission budgeting, not a deadline.
- Hosted contracts now compile the **full actual LifecyclePlaytestPlugin.cs** as
  well as production and DisposableSave source, using original doubles. Added
  cross-feature production/target/evidence tests, real seven-case plan regressions,
  and prepared-build hash/path/provenance tests. No test DLL may be deployed.

The first combined run **46954438410** at e98ad67 passed 118 core + 94 contract
cases and compiled with zero warnings/errors, then failed a script expectation:
the eight-event lifecycle fixture was accidentally changed to expect nine while
reference fingerprints were expanded to nine assemblies. Commit f98aab2 restored
the correct event count; no assertion was removed and all nine references remain.
The next run **46955582845** passed those earlier checks and exposed a real batch
helper bug: regex validation overwrote the PowerShell automatic $Matches variable
that was being used for predecessor records. Commit 07c0602 renamed that collection;
the actual seven-case dependency regression remains in place. No failures were
sent to the gaming PC to debug. The repaired exact head **07c0602** passed all four jobs in **46956043594**:
Windows/Linux builds, all eight script suites on PS7 and Windows PS5.1, and both
fresh-runner package jobs executing legacy, frontier and abrupt-exit recovery
verifiers. Inspected Windows log: **118 core + 94 source-contract tests passed**,
zero compiler warnings/errors. PR checkout was merge revision
b61b0a3055f7becd308d6e825e36cca5d4d6d94a; artifact provenance records that checkout.
This following commit is documentation-only; check its CI separately. The native
packet remains pinned to tested executable source 07c0602, not a floating head.

## What this establishes and what it does not

Hosted execution validates the simulation/recovery packages, original test-double
contracts and synthetic script guards. It does not prove retail ABI, process
isolation, same-world storage identity, owner permissions, or physical trading.
No native inventory write is enabled. Saving is allowed only inside fresh private
fixture appData through the prepared Save case. Positional correspondence is not
a durable identity scheme for moving or replaced grids.

Historical DEV-001 lifecycle evidence remains complete. LM-002 at 7ce4fcd passed
retail compile/default-off and failed second-load InspectionLimitExceeded; that
failure is preserved on issue #2, not relabeled as a pass. Local #16 at 9dd55ba
reported stationary-fixture correspondence after save/reload/process B. None of
those observations certifies this combined source. DEV-002/R00 and native R01
remain incomplete; the fake recovery port's durable operation witnesses are not
assumed to exist in SE2.

## Exact next task

Edge: execute **EDGE-003 at 07c0602044ff11d1fcf90eb1e2e812dcfd9c3cfa** in a clean separate worktree, using the
existing SDK/tool paths and the actual available admission budget. One compile,
up to five isolated game processes, and a single sanitized report to issue #2.
Collect the five bounded bridge-fact rows in DEVICE-WINDOWS.md in the same access
window, using existing caches: permissions/caller, inventory semantics, world/save
binding, minimal UI command hook, restoration/operation evidence. UNKNOWN is a
valid result. No local subsystem development or ordinary CI debugging requested.

Cloud: review the returned aggregate evidence; fix observed incompatibilities here
and prepare the next permission-checked physical bridge only from supported facts.
Do not merge/close native acceptance gates solely because the hosted candidate is
green. PR #22 remains draft pending retail review. New changes need new evidence;
never move the pinned SHA underneath a running edge window.

The public-source snapshot artifact helped offline merge review; no private/game
files were included. The chat container still has no dotnet/pwsh, so executable
claims above come from inspected hosted runs, not invented local execution.
Keep this checkpoint and issue/PR links current before ending a session.
