# DEV-002 physical fixture mutation and round trip

December 4, 2026. Local hidden retail run on the PC, approved by the owner for
disposable fixture worlds only. The design is
[ADR-008](../architecture/ADR-008-FIXTURE-INVENTORY-MUTATION.md). This page is a
sanitized summary. Raw logs, saves and run folders stay on the device.

## Revision, build and environment

- Executed clean source **7521522d2cbe48f4e5866ede6b78936b38cf2567**, suite run
  **121d0798940245188f306348bcc65a81**.
- The branch was then rebased onto `fa1bd67`, which only adds PERF-001 docs.
  Outside `docs/`, the rebased tree is identical to the executed one.
- Steam build **26536832**, game assembly **4.0.0.3169**. The retail package
  built against the installed game with zero warnings or errors.
- SHA-256 of the three project DLLs:

  | DLL | SHA-256 |
  | --- | --- |
  | Plugin | `126316E6E1B1A03A3AC02100AB38D19927306BF2CF5F0ADC2119D1B278EDD059` |
  | Core | `7BE64546F9BE5770E1F78521CF96616F9803F90D50DB81167B6A555BB0602951` |
  | LedgerDriver | `E9FF7F7AA493EFEDAE82B5160022F4D32092226291FF306AF2EF8CA6F3329FCF` |

- Every launch used a fresh private `-appData` folder under its own run
  directory, with hidden windows.
- Each launch checked first that no SpaceEngineers2 process was running, and
  ran one game instance at a time.
- No owner save or game data folder was read or written.

The fixture is the EDGE-003 Crate100:

- Key: `grid[1052@8309,-10000,-276972]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0`.
- It exists only in a fresh SurvivalNOFTUE world; EmptyWorld has no grids.
- Contents: one stack of RocketLauncherAmmo
  (`248b2687-a9c6-4806-8c55-d0fe4ba65784`), which is stackable and indivisible,
  88 mass per unit, in a container with mass capacity 1050.
- Unit price: 12.50 simulated project-ledger credits.
- Seed: 1000 credits on Initialize.

## Results

Both cases passed. In the table, "exit 0, clean" means the normal window close
and engine disposal, with zero logged warnings or errors. Every launch had zero
owned foreground samples (about 350 samples per window-closed launch, 134 for
the killed one, every 250 ms).

### Mutation (run `d5f8f3a1`)

| Launch | Process | Fixture units | Revision | Credits | Receipts |
| --- | --- | --- | --- | --- | --- |
| writes-off (no opt-in) | exit 0, clean | 1 to 1 | 0 to 0 | 1000 to 1000 | 0 |
| mutate (opt-in, then save) | exit 0, clean | 1 to 4 | 0 to 2 | 1000 to 962.50 | 0 to 2 |
| verify-reload | exit 0, clean | 4 to 4 | 2 to 2 | 962.50 | 2 |

- **writes-off.** No grant was issued. Deposit 5 was refused with
  `FixtureWritesDisabled`, and no native call was made.
- **mutate.** The eight scripted operations gave these results, in order:
  1. Deposit 5 (op A): Applied. Native moved 5, units went from 1 to 6, mass
     from 88 to 528, revision became 1, credits went from 1000 to 937.50
     (charge 62.50).
  2. Op A again: Replayed. No native call, no publish.
  3. Op A's ID with 4 units: refused `OperationConflict`.
  4. Withdraw 1 with expected-before 1, while the live count was 6: refused
     `StaleInventory`.
  5. Withdraw 1 with a stale expected revision: refused `StaleRevision`.
  6. Withdraw 7 from 6: refused `InsufficientUnits`.
  7. Deposit 6. 528 + 6 × 88 = 1056, which is over 1050: refused
     `InsufficientCapacity`.
  8. Withdraw 2 (op W): Applied. Units went from 6 to 4, mass from 528 to 352,
     revision became 2, credits went from 937.50 to 962.50 (payment 25).

  No refusal changed units, mass, revision or credits. The other stacks
  (none) and the capacity did not change. All reads and writes ran on the
  In-Process Server Thread.
- **save.** The native save holds ledger revision 2, 1392 bytes, SHA-256
  `68237E29425599A491E9B903E6335BF6AECAC03C0AF39D140758A11E4D206768`.
- **verify-reload.** The game loaded that payload as `Valid`, `Active`,
  revision 2, with the same SHA and world ID. The crate held 4 units at mass
  352. Ops A and W both replayed as no-ops.

### PhysicalRoundtrip (run `4782eb94`)

This case starts from a copy of Mutation's save, 478 files, in a new run folder.

| Launch | Process | Fixture units | Revision | Credits | Receipts |
| --- | --- | --- | --- | --- | --- |
| interrupt | forced stop, exit -1 | 4 to 7 (unsaved) | 2 to 3 (unsaved) | 962.50 to 925.00 (unsaved) | 2 to 3 (unsaved) |
| recover | exit 0, clean | 4 to 7 | 2 to 3 | 962.50 to 925.00 | 2 to 3 |
| verify | exit 0, clean | 7 to 7 | 3 to 3 | 925.00 | 3 |

- **interrupt.** The launch loaded revision 2 (`68237E294255`). Op W
  replayed. Deposit 3 (op D) applied: units went from 4 to 7, mass from 352 to
  616, revision became 3, credits went to 925.00 (charge 37.50). Then the
  harness force-stopped both owned processes.
  - There was no window close, no save phase, and no ledger capture after the
    applied operation.
  - The disposable save directory was compared file by file against the copy:
    0 changed, 0 added, 0 removed.
- **recover.** The same save loaded at revision 2 again, so the goods and the
  receipt of the interrupted D were both absent.
  - D applied exactly once: units went from 4 to 7, revision became 3, credits
    went to 925.00.
  - A second D replayed with no native call.
  - The save holds revision 3, 1761 bytes, SHA-256
    `D7E27DAC9AC7B004CBCCFB07FC7B14C172B0DFBFB6B112384EEDFE57C7F337C6`.
- **verify.** The game loaded that payload as `Valid`, `Active`, revision 3,
  with the same world ID. The crate held 7 units at mass 616 and the ledger
  held 3 receipts. Ops D, A and W all replayed as no-ops.

The reconciliation over the whole chain:

- Goods: 1 + 5 − 2 + 3 = 7 units, and mass 7 × 88 = 616.
- Payment: 1000 − 62.50 + 25 − 37.50 = 925.00 credits.
- Receipts: three receipts at revisions 1, 2 and 3.
- No unit or credit was duplicated or lost across the save, the reload, or
  the forced stop.

## Attempts before the passing run

Three earlier invocations did not pass. None of them changed anything outside
its own run folder.

| Invocation | What happened | Fix |
| --- | --- | --- |
| Source `f3c2979`, run `01760b39` | The fixture probe timed out with `FixtureNotFound`, because the cases started EmptyWorld, which has no grids. | `511b59e`: the fixture cases start SurvivalNOFTUE. The driver admits that content only for a fixture script. |
| Source `6f56606`, run `9003e7e2` | writes-off and mutate passed, and both receipts replayed after the reload. The reload launch was then closed 14 s after load and exited through the vanilla EntitySector "should be materializing" assertion, exit -1. | `048d1dc`: fixture launches stay in the world at least 60 s before the normal close. |
| Source `1c2d914`, run `96599a73` | Mutation passed. The interrupt gate refused the ledger's world-load capture (revision 2, taken before any operation) as if it were a save. | `571ada9`: the gate fails on any save phase, or on a capture after the first applied operation. |

## Limits

- The evidence covers one fixture container, one item type, whole units, and
  a single stack, in single-player only. It is not player-facing trading and
  does not cover multiplayer or dedicated-server authority.
- The interruption is a forced stop after an applied but unsaved operation.
  A stop inside the native call is covered only by the contract fault tests,
  where an exception or a failed check leaves an `Uncertain` receipt and
  quarantines the ledger. It is not proven on retail.
- The 60 s settle avoids a vanilla shutdown assertion that we saw once on
  SurvivalNOFTUE. It does not fix that assertion.
- An older build reads a ledger that carries receipts as Corrupt, so it opens
  read-only (see ADR-008).

## Tests

- 207 Core tests and 345 contract tests pass.
- All script checks pass in PowerShell 7.7.0 and Windows PowerShell 5.1.
