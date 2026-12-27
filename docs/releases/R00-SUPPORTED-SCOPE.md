# R00 supported scope

*Scope of R00 only, as of December 4. The physical proof described as "next"
below was done (DEV-002). For current scope see the
[R01 completion note](R01.md#r01-complete).*

R00 is an integration workbench. Retail observations apply to the exact
source and game builds recorded in the [status log](../STATUS.md). The
latest panel and save evidence used Steam build 26536832, retail 4.0.0.3169.

## Supported developer workflows

| Workflow | Evidence and limits |
| --- | --- |
| Headless simulation | The workbenches model station balances, trades, travel, receipts and recovery. They run independently of the installed game. The reported workbench, package and contract checks use original fixtures and test doubles. |
| Retail inventory inspection | EDGE-003 inspected explicitly selected, stationary fixture inventory on the server scene and verified default-off inspection. Its positional selection applies to that fixture only. Moving or replaced grids need a durable binding mechanism. [EDGE-003 result](../integration/EDGE-003-RESULT.md) |
| Local ledger panel | Case (j) at `b5516bc` exercised the opt-in panel on a disposable single-player EmptyWorld. The default-off launch created no screen. The active launch showed the station and simulated balances, refused premature Advance, initialized at revision 0, advanced to revision 1, and closed and disposed the screen. The stock Debug Menu stayed closed and the save recorded `UsedDebugMenu=false`. [Panel documentation](../development/DEBUG-INTERACTION.md) |
| Ledger command authority | PR #39 gates simulated writes on the current server scene, trusted local-host identity or guarded fixture server context, the live session generation, and the observed revision. Tests cover stale and unauthorized refusal. Case (j) verifies the local host path in retail. Listen, multiplayer, dedicated, unknown and remote command contexts cannot write. Unsupported graphical environments disable the command buttons. The server scene revalidates identity for each local-host command. A headless server has no panel. [Authority](../development/AUTHORITY.md) |
| Ledger save, reload and rollback | Case (a) at `b5516bc` advanced through revisions 128, 144, 160 and 176 with matching save/reload hashes. EDGE-016 (g) verified an exact restored revision 8 after the original reached 16, then saved and reloaded revision 11. This establishes persistence of the simulated ledger in the native save. [Ledger persistence](../architecture/ADR-007-WORLD-LEDGER-PERSISTENCE.md) |

## Operating limits

- The ledger panel needs the existing ledger opt-in and
  `IF_R00_LEDGER_PANEL=1`. The optional physical F3 mapping starts off and
  changes the engine's live global action mapping if enabled. The hidden
  retail fixture exercised the in-process toggle and automation peers with
  F3 off. A physical key press belongs to a separate interactive check.
  [Panel documentation](../development/DEBUG-INTERACTION.md)
- Saves contain one canonical, world-bound ledger payload. The codec cap
  is 4 MiB. A missing ledger requires explicit Initialize. Future, corrupt
  or mismatched data is rejected, and oversized data is quarantined. The
  rejected or quarantined payload is preserved on save. In EDGE-015, the
  engine refused to load a ledger-touched save with the plugin absent and
  loaded the unchanged save with the plugin restored. Keep the matching
  plugin available to reopen a touched save. Clean uninstall needs a
  separate export or removal workflow.
  [Ledger persistence](../architecture/ADR-007-WORLD-LEDGER-PERSISTENCE.md)
- PERF-001 measured codec cost through the 4 MiB cap and retail EmptyWorld
  load, initial save, idle and panel-open frames at revision 0. It sets no
  frame-rate guarantee for populated worlds.
  [PERF-001](../integration/PERF-001-RESULT.md)
- Native inventory mutation, physical payments, and reconciliation of a
  physical effect with a receipt across interruption remain open. A
  server-scene callback establishes execution context. Other native jobs
  and save capture still need a proven exclusion boundary. Simulation
  receipts and read-back deltas cannot supply a durable native operation
  witness. [Checkpoint coupling](../architecture/ADR-005-CHECKPOINT-COUPLING.md)
- Engine, UI and input assemblies are compile-only references from the
  installed game. Runtime archives admit project binaries through package
  allowlists. The project distributes no proprietary binaries. Device runs
  require clean pinned source, an isolated `-appData`
  folder, and a hidden owned process. Stop on any foreign SE2 process present
  before launch or any owned foreground detection. Keep screenshots, saves,
  game binaries and raw logs local. [Device workflow](../development/DEVICE-WINDOWS.md)

## Next physical proof

DEV-002 needs a separately authorized single-player fixture with fixed,
disposable source and destination inventories. Start with one stackable
definition, an explicit exactly representable quantity, and spare destination
capacity and slots. Establish live host authority, access on both inventories,
current entity binding, and exclusion of competing inventory jobs and save
capture before issuing any effect. Keep the existing refusal in place when
those facts are unavailable.

One accepted operation must reconcile exact source and destination quantity,
mass and stack deltas. Pair it with no-effect refusal cases for stale or
unauthorized requests and denied capacity. Save and reload an accepted
checkpoint and verify the same physical and project state. Any partial or
uncertain effect ends the run and preserves evidence. Recovery uses only an
explicitly approved whole disposable checkpoint. Keep payments outside this
proof until checkpoint-coupled project records and interruption tests can
establish the physical round trip.
[Transfer preflight](../development/TRANSFER-PREFLIGHT.md)
