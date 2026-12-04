# DEV-002 physical fixture mutation and round trip

December 4, 2026. Local hidden retail run on the PC, approved by the owner for
disposable fixture worlds only. The design is
[ADR-008](../architecture/ADR-008-FIXTURE-INVENTORY-MUTATION.md). This page is a
sanitized summary. Raw logs, saves and run folders stay on the device.

## Revision, build and environment

- Executed clean source **b86cea5cfda4cea4704dea30ffbd418b18069660**, suite run
  **9a0cc59100c649e399d0cf53656311dd**. This is the rerun after the R00 review
  fixes (see [Review fixes and the capture thread](#review-fixes-and-the-capture-thread)).
  The commit that records this page changes only `docs/`.
- Steam build **26536832**, game assembly **4.0.0.3169**. The retail package
  built against the installed game with zero warnings or errors.
- SHA-256 of the three project DLLs:

  | DLL | SHA-256 |
  | --- | --- |
  | Plugin | `DBD5EFF39308530144B555D7DA081534C1A835B91805067F7FEC50EE33AF631D` |
  | Core | `9D31FB59E4A6A7590E0CCB7314200AA3F96D18AFBDFC856354993115E34ED64D` |
  | LedgerDriver | `4275554B7916EF823A5684A41FE3C2D3DD8F46E8DB74283C934E3145844551AF` |

- Every launch used a fresh private `-appData` folder under its own run
  directory, with hidden windows.
- Each launch checked first that no SpaceEngineers2 process was running, and
  refused to start if one was. It ran one game instance at a time.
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
owned foreground samples (356 to 365 samples per window-closed launch, 138 for
the killed one, every 250 ms).

### Mutation (run `9afccc24`)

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
  `911F8EAF0F4BC2FCD788B79EFA391F83423E9B9B3BBF6FE23F1AC0774AA83CFF`. Both
  save-time captures ran on the same managed thread as the fixture
  operations.
- **verify-reload.** The game loaded that payload as `Valid`, `Active`,
  revision 2, with the same SHA and world ID. The crate held 4 units at mass
  352. Ops A and W both replayed as no-ops.

### PhysicalRoundtrip (run `127eb3ab`)

This case starts from a copy of Mutation's save, 480 files, in a new run folder.

| Launch | Process | Fixture units | Revision | Credits | Receipts |
| --- | --- | --- | --- | --- | --- |
| interrupt | forced stop, exit -1 | 4 to 7 (unsaved) | 2 to 3 (unsaved) | 962.50 to 925.00 (unsaved) | 2 to 3 (unsaved) |
| recover | exit 0, clean | 4 to 7 | 2 to 3 | 962.50 to 925.00 | 2 to 3 |
| verify | exit 0, clean | 7 to 7 | 3 to 3 | 925.00 | 3 |

- **interrupt.** The launch loaded revision 2 (`911F8EAF0F4B`). Op W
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
    `DE702466225952067A1A29D660ADCF770D9A0601ADC03BD73B1409597CB1624F`.
- **verify.** The game loaded that payload as `Valid`, `Active`, revision 3,
  with the same world ID. The crate held 7 units at mass 616 and the ledger
  held 3 receipts. Ops D, A and W all replayed as no-ops.

The reconciliation over the whole chain:

- Goods: 1 + 5 − 2 + 3 = 7 units, and mass 7 × 88 = 616.
- Payment: 1000 − 62.50 + 25 − 37.50 = 925.00 credits.
- Receipts: three receipts at revisions 1, 2 and 3.
- No unit or credit was duplicated or lost across the save, the reload, or
  the forced stop.

## Review fixes and the capture thread

The R00 review (finding 3) asked whether the native save can capture the
ledger while a fixture operation is half done. `ApplyFixture` publishes under
the writer lock, inside one synchronous scene continuation. `Capture()` reads
the volatile immutable snapshot without that lock. That is safe only if the
engine also captures on the server scene thread, so this rerun measured it.

- Every capture records its managed thread ID, its thread name and
  `Scene.IsCurrentThreadDCS()`. The driver and the harness now fail a fixture
  run if any capture is off the server scene thread, or if one is not
  recorded.
- In this run, all 10 captures across the 6 launches reported
  `onServerSceneThread = true`.
  - The 6 world-load captures ran on `Main Thread` (managed ID 2), before any
    fixture operation.
  - The 4 later captures ran on `In-Process Server Thread`, with the same
    managed ID as that launch's fixture operations: the closing capture in
    writes-off, the two save-time captures in mutate, and the save-time
    capture in recover.
- So, on this build, a save capture and a fixture operation cannot
  interleave. ADR-008 states this as a measured fact for this game build,
  not as a guarantee.

The same commit also contains the other review fixes, all covered by
contract tests:

- Finding 4.
  - `FixtureWriteGrant.TryCreate`, `ApplyFixture`, `LedgerRuntime.TryEnable`
    and `LedgerCaller.AuthenticatedServer` are internal.
  - The production plugin opens its internals only to the test ledger
    driver, and the shared SE2 assembly only to the contract tests.
  - A grant is bound to the session generation it was issued for, so a
    reload or another world never accepts it.
  - The source scan allows `FixtureWriteGrant.TryCreate(` only in the
    runtime, and `.ApplyFixture(` only in the driver's fixture script.
- Finding 5. Replaying an operation whose receipt is `Uncertain` returns
  `FixtureUncertain` and never reaches the native call.
- Finding 6, in part. If the engine reports 0 moved and the container is
  unchanged, the result is a clean `NothingMoved` refusal: no receipt, no
  publish, no quarantine. If the engine reports 0 but the container did
  change, the ledger still quarantines.
- The retired Harmony marker probe is removed from the repository. A
  negative policy test keeps a patching library out of every project.

## Attempts before the passing run

The pre-review run at source `7521522` (suite `121d0798`) passed both cases
with the same unit, revision and credit numbers. It is superseded because it
did not record the capture thread.

Three invocations before that did not pass. None of them changed anything outside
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
  read-only (see ADR-008). Review finding 7 is a follow-up: bump the schema
  to v2 so that build says "update the mod" instead.
- Preflight checks mass but not volume or maximum stack size. A deposit the
  engine splits into a second stack still quarantines the ledger. That is
  the safe direction, and the rest of finding 6 is a follow-up.
- The scene-thread capture is measured on Steam build 26536832 only.

## Tests

- 207 Core tests and 341 contract tests pass. The count dropped from 345
  because the retired marker probe's source tests were removed with it.
- All 19 script checks pass in PowerShell 7.7.0 and Windows PowerShell 5.1.
