# EDGE-003 - reviewed local observations

*Historical result. DEV-002, R00 and R01 were completed later; see
[R00](../releases/R00.md) and [R01](../releases/R01.md#r01-complete).*

Reported December 2, 2026 by the PC agent. This is a sanitized review of its report,
not game execution by the cloud agent. Full report:
[issue #2 comment 7357809277](https://github.com/clanker-boi/industrial-frontier/issues/2#issuecomment-7357809277).
Source/launcher review: [PR #23](https://github.com/clanker-boi/industrial-frontier/pull/23).

## Revision and failed attempts

Executed clean **8a2f0deb910fb2b77b5d0fdac723580b0ec5f767**, batch
**21164a3409bb42a99d08b0f64c6070b1**. Game assembly version **4.0.0.3169**, Steam
build **26536832**, SDK **10.0.404**, batch runner portable **PowerShell 7.7.0**.
The runtime configuration targets net9.0 and specifies 9.0.0; that configuration
value is not a new measurement of the process's loaded runtime patch version.

The original 07c0602 candidate was blocked before execution under PS5.1 and PS7:
[attempt one](https://github.com/clanker-boi/industrial-frontier/issues/2#issuecomment-7357071352),
[attempt two](https://github.com/clanker-boi/industrial-frontier/issues/2#issuecomment-7357226623).
The user explicitly authorized the local fix. PR #23 captures all native git
output before exit-code checks, sorts live dictionary/JSON assembly metadata
consistently, and passes NullString rather than an empty backup name to the
PowerShell File.Replace call. The intermediate blocked batch c32f3100 remains
local evidence, not a successful or discarded attempt. No C# changed in #23.

Cloud reviewed the six-file patch and all four passing jobs in run
[46961865738](https://github.com/clanker-boi/industrial-frontier/actions/runs/46961865738).
Merge ea491c7a552e885a177956a048f51fafcbeb3d46 has the same tree as executed 8a2f0de;
its four-job integration run
[46971973459](https://github.com/clanker-boi/industrial-frontier/actions/runs/46971973459)
also passed. PR #22 then merged into main as db0c72250d63893d3b0a49dcc4d3009440e78fa3.

## Reported runtime results

| Case | Short local run ID | Reported outcome |
| --- | --- | --- |
| API catalog | not a game run | Passed; eight types, presence only |
| Retail compile | 0648fdb1 | Passed; three project DLLs reused by every game case |
| Default-off | da920e94 | Passed; all production storage counters zero |
| Known-target cycle | c6c41ca7 | Passed; two driver and two production completions |
| Empty-world read | c02c1c88 | Passed; completed driver/production reads, no grids or selection |
| Save/reload | 9dde4351 | Passed; three matching driver snapshots, two production completions |
| Copied save in process B | 58c68e5b | Passed; accepted copy and one production completion |

All five game runs report exit 0, clean engine shutdown, zero logged warnings or
errors, no timeout, and zero foreign, reporter, stopped or protected processes.
Each reported two owned processes. The prepared-build run and DLL hashes matched
across all five cases. This is evidence for these guarded runs, not every possible
Steam launch or concurrent-user-process configuration.

The known stationary target was
`grid[1052@8309,-10000,-276972]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0`.
Inventory 81a5c2bd-48ee-4085-867a-2607edd05da7 contained one unit of item
248b2687-a9c6-4806-8c55-d0fe4ba65784, mass 88/1050, not encounter loot. The reported
precise position was 8309.283,-9999.888,-276972.397. Reads ran on the In-Process
Server Thread. Exact-target reads visited 80/71 grids, matched one, captured 1052
blocks, one inventory and one stack, with no budget refusal. Runtime handles
changed; they are not persistent IDs.

The Save case reported Success in 0.98 seconds on its first attempt, an accepted
seal covering five evidence files and 478 save files, and matching observations
before/after save and after reload. Process B used new private app data and an
accepted copied save. This demonstrates fixed-fixture correspondence, not a
world-scoped project account, moving-grid identity or crash-atomic market trade.

## Five API fact rows: inspected surfaces, not runtime write tests

These findings come from the local agent's cached metadata/decompilation review.
They do not prove that an API is absent everywhere in SE2. Raw bodies stay local.

| Topic | Reported finding | Remaining proof |
| --- | --- | --- |
| Permissions/caller | PermissionsSessionComponent exposes CanUseBlockAction(Entity, Entity, IdentityId, StringId), IsOwner, IsFriendly and CanTransferOwnership. Owner is found through parent OwnershipComponent; client identity mapping uses GetIdentityFromClient(ClientId). Several named CommonValidators bodies were empty. | Trusted caller acquisition, correct action type and denial behavior for our entry point; do not trust a client-supplied identity or validator name. |
| Inventory semantics | FixedPoint quantities, mass and optional stack count. Add/Transfer return moved amount; allowPartial=false was inspected as zero-on-failure. Remove-by-definition can remove available quantity; a transaction variant was identified. Terminal transfer did not check block permission; partial paths may remove before credit. | Exact supported write-thread contract and runtime atomicity/capacity/rejection tests. Inspection is not permission to invoke mutations. |
| World/save binding | SaveContainerId is name-based; backups have identifiers. Serializer-marked session components participate in snapshots. No immutable world GUID found in inspected surfaces. | Plugin component/serializer registration and an ordering barrier covering project state plus inventories. A slot name is not world identity. |
| Minimal command/UI | NetworkStory/MoveTo.Server carries ClientId; identity mapping and MoveTo.Client are leads. Debug menus are identityless. | Plugin hop-table registration and an authenticated host command path, or a narrowly verified single-player development path. |
| Restoration/operation evidence | No native inventory transaction ID, persistent revision or durable operation witness found. ItemChanges is per-tick, not persisted; notifications are not receipts. Native trader partial failure may leave moved items. | Project-owned state coupled to the native checkpoint, or another demonstrated reconciliation primitive. Equal quantities do not identify an operation. |

## Separate local disk failure

The PC also reported two of 118 headless core tests failing in
RecoveryLabTests.DiskRestartMatrixConservativelyResolvesEveryCut for
Sell/AfterDestinationEffect and Sell/AfterCommit. File.Replace threw IOException,
"Unable to remove the file to be replaced". No numeric HResult was supplied.
This does not invalidate the seven native results, nor do hosted successes erase
it. A transient lock is a hypothesis, not a diagnosed antivirus/filesystem cause.
PR #24 handles documented file-publication refusal states and improves diagnostics;
its hosted tests are not proof that the original PC failure has been reproduced.

DEV-001 remains complete. DEV-002a read-only and the disposable saved-fixture
subchecks now have accepted reported evidence. DEV-002 mutation/authority,
DEV-003 project state/world binding, R00 and physical R01 remain incomplete.
