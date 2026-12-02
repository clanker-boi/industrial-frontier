# Device windows, not one-question round trips

User decision: December 2, 2026. PC testing windows are scarce. Replace serial
micro-handoffs with coherent implementation bundles and prepared validation
sessions. Keep commits reviewable; increase what is implemented and evaluated
between human/device interruptions. Cloud remains the primary implementer.

## Two lanes that do not block one another

**Cloud gameplay lane:** implement the complete next meaningful loop, its read
models, commands, failure handling, simulation fixtures and hosted tests. A native
inventory probe does not block two-market buying/selling, demand, conservation,
receipts, format validation or recovery modeling. PR #18 is the first such bundle.
A headless preview does not certify the physical bridge or close R01 acceptance.

**Native integration lane:** combine compatible source changes into one exact
candidate, compile against the installed game, run several guarded cases and
return one evidence report. Implementation/review/CI stay here. Do not send the
PC agent back to solve ordinary code or merge conflicts. PR #19 supplies the
initial scheduler around the existing isolated harness and PR #17's repair.

## Implemented initial profile

| Case | Dependency | What this case establishes |
| --- | --- | --- |
| API type catalog | None | Versioned presence of specific bridge-related types; NOT member signatures or permission semantics |
| Retail compilation | None | Compatibility of the exact candidate with installed references |
| Default-off | Compile | Production plugin does not inspect inventories without opt-in |
| Known-target cycle | Compile + default-off | Read-only target and production-completion observations across the menu/reload cycle |
| Opt-in empty-world cycle | Compile + default-off | An independent no-inventory result and lifecycle cycle |

A failed known-target assertion does not skip the independent empty-world case
when the controller confirms clean process isolation/cleanup. Failed compile
blocks runtime descendants. Missing controller provenance, foreign/protected
processes, timeout, crash reporters, forced cleanup or unknown execution errors
abort remaining execution. There is NO generic catch-and-keep-launching policy.
An existing user game blocks runtime cases; metadata and compilation may proceed
without interacting with that process. No AllowExistingInstances workaround.

Every completed case is checkpointed. Resume is bound to exact source, plan and
game/environment fingerprints. It does not rerun Passed or Failed cases; it can
reconsider Blocked/Deferred cases in another window. A safety-aborted batch stays
aborted. New code requires new evidence, not relabeling an old success.

## Invocation after hosted checks and candidate approval

```powershell
# Safe plan display: no game discovery/build/launch.
.\scripts\Test-DeviceWindow.ps1

# Use the literal approved SHA from the batch dispatch, not a floating branch.
.\scripts\Test-DeviceWindow.ps1 -Run -ExpectedCommit <approved-40-character-sha> `
    -DotNet <existing-isolated-dotnet.exe> -MaxMinutes 20

# Only for the same exact source/game/plan; retains earlier outcomes.
.\scripts\Test-DeviceWindow.ps1 -Run -ExpectedCommit <same-sha> `
    -DotNet <existing-isolated-dotnet.exe> -ResumeBatch <batch-id> -MaxMinutes 20
```

MaxMinutes is an admission budget, not a promise of elapsed time or a forced
kill deadline for compilation/indexing. Native cases retain their own guarded
watchdogs. The existing harness still builds before each native case: compile-once
reuse is a follow-up requiring validated binary hashes and staging provenance,
not an implemented optimization. Do not claim startup/build overhead is eliminated.
The current profile requests three separate isolated game processes, not one
persistent game session and not a continuously running service.

Results live under ignored artifacts/device-windows/<batch-id>/summary.json.
Raw per-attempt logs stay local. Review the path-free JSON before posting on issue
#2; never upload the whole artifacts tree. No automatic issue posting or credentials.
The scheduler's synthetic CI tests do not prove native runner isolation by themselves.

## Bundle the remaining bridge facts in the same access window

After the automated profile, use the existing local metadata/decompilation cache
for these five bounded questions. Do not implement a feature or mutate a world.
Return a compact signature/semantics table, with assembly hash/build and UNKNOWN
where the installed surface does not answer a question. Raw bodies remain local.

1. BlockPermissionsComponent: actual read members and the game's normal access
   check; how the caller/player identity reaches that check. Presence is not ownership.
2. InventoryComponent: exact quantity/capacity representation, and the native
   transfer/add/remove entry points used by the game. Record required thread,
   authority checks, return semantics and whether failure can partially apply.
   Inspect only; do not exercise mutation yet.
3. SaveSessionComponent / WorldSessionComponent: save-completion and world/slot
   binding facts sufficient to scope a project ledger. Per-save reference integers
   and runtime handles must not be promoted to persistent identity.
4. Existing terminal/debug interaction: identify the smallest established host-side
   command entry point and read-model update hook. TerminalScreenViewModel is a
   research lead, not an assumed API or authorization guarantee.
5. Restoration: identify the exact isolated save/reload route and its completion
   signal for a disposable fixture. PR #16's reported result is useful evidence,
   but its guard-review items must be fixed by cloud before reuse.

These are independent fact-gathering items, not five separate future PC requests.
Reading one unavailable API must not prevent reporting the other facts. Do not
extend into multiplayer, blueprint spawning, AI, or a broad whole-engine survey.

## Next coherent candidate target (not implemented by this runner)

Finish cloud review/reconciliation of #16 and #17, then add save -> reload -> second
process restoration to the same profile with explicit dependency edges. Implement
world-bound transaction intent/reconciliation and denial/duplicate/capacity tests
against a fake physical port here while native signatures are gathered. Only after
those signatures and access/restore preconditions are verified should a separate,
explicitly opt-in disposable-mutation case enter the batch. The first physical
buy/haul/sell test should validate the whole market bridge, not just one inventory
method. Do not substitute an unreviewed save-writing flow to make a batch look larger.

## Release policy

Small commits and focused reviews; larger grouped feature and device acceptance.
A capability can be implemented with a disabled native adapter while another probe
is unresolved. Supported release gates remain evidence-based. Unknown write
permissions disable physical trading; they do not stop pure simulation work.
