# ADR-008 - physical fixture inventory mutation

December 4, 2026. Status: accepted for disposable fixtures only. Builds on
ADR-005 (checkpoint coupling) and ADR-007 (the ledger lives in the world save).
It closes the DEV-002 mutation gap for one test container. It is not a player
feature and it does not touch real saves.

## Decision

- Scope. A physical operation moves whole units of one item into or out of the
  one selected fixture container, and moves simulated project-ledger credits the
  other way. A deposit charges `Units * UnitPrice`; a withdrawal pays the same.
  The game is single-player, there is no Steam, store or marketplace API, and
  the money is ledger credits only.
- Default off. Writes need a `FixtureWriteGrant`. A grant names one exact
  positional fixture key (the EDGE-003 key shape, for example
  `grid[1052@...]/x,y,z/<block guid>/<slot>`) and is bound to the ONE ledger
  session generation it was issued for, so it cannot outlive that world (a
  reload is a new generation). Grant creation, `ApplyFixture`,
  `LedgerRuntime.TryEnable` and `LedgerCaller.AuthenticatedServer` are
  internal; the production plugin opens internals only to the test-only ledger
  driver, and the shared SE2 assembly only to the contract tests. Only
  `LedgerRuntime` mints a grant (`FixtureGrantFor`, for the first ledger session
  that asks), and only while the ledger is enabled. Only the test-only ledger
  driver requests writes, and only when its private-run `ledger-probe.json` sets
  `Fixture.AllowWrites`. The production plugin never asks. A contract source scan
  fails if any other production file mints a grant or calls `ApplyFixture`.
- The operation (`LedgerSessionState.ApplyFixture`). It runs under the ledger
  writer lock, inside one synchronous server-scene (DCS) continuation, in this
  order:
  1. Authority gate: Active mode, single-player, current session generation,
     expected revision, and a LocalHost or Server caller.
  2. The grant must exist, match the intent's key and match this session
     generation.
  3. Replay check by operation ID. The same intent makes no native call and
     publishes nothing: an accepted no-op if its receipt is `Applied`, and
     `FixtureUncertain` (never acceptance) if its receipt is `Uncertain`. A
     different intent under a known ID is refused `OperationConflict`.
  4. Native read of the container (`IFixtureInventory.Observe`).
  5. Exact preflight (`FixturePreflight`). There must be exactly one existing
     stack of a stackable item, whole units, no metadata, and the item must pass
     the container filter. The live quantity must equal `ExpectedBeforeUnits`.
     A withdrawal must fit in the stack. A deposit must fit by mass:
     `UnitMass * Units <= Max - Current`.
  6. Ledger settlement (`FixtureExchange.Settle`): credits, credit cap,
     journal capacity.
  7. Trial-encode both possible next snapshots: the applied one, and a
     quarantined one with an `Uncertain` receipt. If either does not fit the
     payload cap, the operation is refused before any native effect.
  8. The one native effect (`Apply`), a second native read, then exact-delta
     verification (`FixtureVerification`):
     - the engine-reported amount moved equals Units;
     - the target went to before plus or minus Units;
     - the stack count is 0 or 1, and the stack has no metadata;
     - every other stack is identical;
     - mass changed by exactly `Units * UnitMass`;
     - the capacity is unchanged.
  9. If verification passes, the applied snapshot is published: revision + 1,
     credits moved, and an `Applied` receipt. If the engine reported zero moved
     AND the second read is identical to the first (every stack, mass and
     capacity), nothing happened natively: the operation is a clean
     `FixtureRejected`/`NothingMoved` refusal and neither snapshot is published.
     Anything else, including an exception, publishes the quarantined snapshot.
     That operation is never retried, compensated or refunded automatically.
- Native API. The adapter `FixtureInventoryAdapter` lives in the test-only
  driver, in `LedgerFixtureProbe.cs`. It is the only source file that names
  inventory mutation, and a contract test enforces that. It uses the engine's
  own supported paths, the ones `EntityAdmin.SpawnItemIntoInventory` and
  `TraderComponent` use:
  - `InventoryComponent.AddItemByDef(def, null, units, allowPartial: false)`,
    which adds all of the units or none of them;
  - `RemoveItemByDef(def, units)`.

  The adapter takes the container from the read-only `StorageInspector` exact
  key selection on the same continuation. No Harmony, no patching, no
  reflection. The engine assemblies are compile-only references.
- Ledger coupling (ADR-005). The receipt journal is
  `WorldLedger.FixtureReceipts`, inside the same session-component payload as the
  account. The mutation and the snapshot publish happen in one synchronous
  server-scene continuation, under the writer lock. The serializer reads the
  published snapshot with one volatile read and takes no writer lock.
  The coupling claim is CONDITIONAL. ADR-005 records that the native capture
  thread and its exclusion against parallel work were not established
  statically. Goods, payment and receipt are saved together, or together not
  at all, only if the native save captures the ledger component on the server
  scene thread, so that it cannot run between the native effect and the publish.
  `LedgerSessionComponent.Serialize` records the managed thread and the
  engine's `Scene.IsCurrentThreadDCS()` answer on every capture. The DEV-002
  driver emits `captureThreadFailed`, and the harness fails the launch, if any
  capture of a fixture run is off the server scene thread. The measured result
  is in `docs/integration/DEV-002-RESULT.md`. The fact is measured for this
  build, single player and the disposable fixture only; it is not a general
  guarantee about every save path (for example autosave timing or other game
  modes). A writer lock in the serializer was rejected: it would not order the
  engine's own inventory capture, and on a foreign save thread it could
  deadlock against engine locks held during the native effect.
- Idempotency and interruption. An operation ID names one intent forever.
  After a save and reload, a replay is a no-op. If the process is stopped before
  a save, both the goods and the receipt are absent after reload, so a replay
  applies exactly once.

## Schema

`WorldLedger` stays Version 1. `FixtureReceipts` is optional and is omitted when
null, so a ledger with no fixture activity encodes byte for byte as before. The
frozen v1 golden and the FutureVersion plant still hold. When `FixtureReceipts`
is present it must hold 1 to 4096 receipts with these properties:

- unique IDs;
- revisions that increase strictly and never exceed the ledger revision;
- `Total == Units * UnitPrice`;
- `BeforeUnits == ExpectedBeforeUnits`;
- for an `Applied` receipt, `AfterUnits == Before + signed Units` and at least 0;
- for an `Uncertain` receipt, `AfterUnits` is null.

A violation decodes as Corrupt, which means Rejected and read-only.

Trade-off: an older build has no `FixtureReceipts` member, so it would treat a
payload that carries receipts as Corrupt (Rejected, read-only passthrough). That
is safe: nothing is lost or overwritten. A full journal refuses writes; it never
drops replay protection.

## Not decided here

- Player-facing trading, or any container other than the explicitly selected
  fixture.
- Divisible items, metadata items, more than one stack, and partial transfers.
- Multiplayer and dedicated-server authority.
- Automatic recovery from an `Uncertain` receipt. Today that receipt
  quarantines the ledger for the owner to deal with.
