# DEV-002a - opt-in read-only storage inspection

Status: local baseline observed; cloud safety revision awaits exact-head retail validation.
Target: R00. Tracks issue #2; does not close mutation/authority or saved-world identity gates.

## Experience

A developer selects a physical storage block in a disposable SE2 fixture and
receives definition IDs, grid/block coordinates, inventory slot, exact decimal
quantities, mass and encounter-loot status. No cargo or credits are changed.
This is a diagnostic slice toward the first market, not an in-game trading UI.

## Source and evidence

The local branch 8781f78 reports retail inspection on the server scene thread
against build 26536832 / assemblies 4.0.0.3169, using the inspected
Scene.MoveToDCS().OnCompleted path and a synchronized-thread check before entity
queries. A known non-loot station crate matched across content-world reloads.
The original findings are archived in docs/history/DEV002A-LOCAL-8781f78.md.
They validate that earlier source, not every subsequent cloud change.

## Contract in this revision

- Normal LifecyclePlugin construction has storage inspection OFF. Explicit
  IF_R00_STORAGE_BLOCK opts in: a block-definition-name substring for discovery,
  an exact candidate key for repeat selection, or '*' for diagnostic discovery.
  The local harness sets this variable from -StorageBlock; a blank value is off.
  Its separate Cycle driver explicitly requests observations and remains a
  test-only caller, even when the production plugin's automatic probe is off.
- Only the actual GameCoreScene.GameServer session schedules the plugin probe;
  fallback server candidates are never inspected. The server scene verifies DCS
  synchronization and IsUnloading again at execution.
- Host lifecycle generations invalidate queued reads after observed detach,
  replacement, same-object reattachment, or disposal. Expired requests return
  RequestExpired before querying entities. The completion is also suppressed
  after expiration. This is not a claim of cross-system transactional atomicity.
- Grid keys are rounded diagnostic positions plus block count. NO enumeration
  suffixes manufacture distinct identities. An exact key with multiple matches
  returns AmbiguousSelection with no Selected candidate; default/name discovery
  also refuses a collision on its chosen key. Unrelated collisions do not block
  a unique exact target. Name filters are discovery, not identity bindings.
- Default limits: 128 visited grids, 20,000 captured blocks, 4,096 inventories,
  16,384 item stacks globally per request. Exceeding any limit returns
  InspectionLimitExceeded with no partial selection or candidate snapshot.
  Up to 48 candidates are listed and 16 item stacks summarized in log text.
  Complete captured quantities remain in the result. Non-finite positions fail;
  distant positions are formatted without an Int32 narrowing conversion.
- No inventory mutation API, save write, credit operation, ownership inference,
  global network listener or raw game-object reference is exposed in the result.

## Performance qualification

The inspected native VisitAllBlocksWithComponent callback has no verified
short-circuit overload. Its traversal still runs to completion, but excess
blocks are not retained or subsequently described. These are bounded capture
and downstream processing limits, NOT a guaranteed frame-time limit. Do not
throw into the native visitor to force early exit. A native traversal-budget or
indexed-target lookup would need a narrowly scoped API probe and measured cost.

## Regression fixture

Hosted contract tests compile the actual three plugin sources against original
read-only doubles. They cover thread deferral/rejection, unloading, exact units,
source mutation denylist, default-off behavior, disposal and replaced/reused
sessions, global caps/boundaries, cancellation, colliding exact keys, large and
non-finite positions and summary truncation without truncating captured data.
These tests do not establish native ABI or authority.

## Next acceptance

Run only the revision-specific packet in docs/development/LAST-MILE-DEV002A.md.
A successful native read is not evidence that rounded keys survive an actual
saved-world reload, that an owner is authenticated, or that mutation is safe.
Do not advance DEV-002b until ownership, quantity semantics and recovery are
specified and separately evidenced. No save-schema change is introduced here.
