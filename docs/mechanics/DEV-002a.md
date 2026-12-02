# DEV-002a - opt-in read-only storage inspection

Status: LM-002 compiled and default-off passed; its explicit-key second load
FAILED. PR #17 repairs targeted capture and production/test coordination;
exact-revision retail validation remains pending. Tracks issue #2 / R00.

## Experience and evidence

A developer selects a physical storage block in a disposable SE2 fixture and
receives definition IDs, grid/block coordinates, slot, exact decimal amounts,
mass and loot status. No cargo or credits change. This is a diagnostic slice,
not a trading UI. Earlier local findings are archived in
../history/DEV002A-LOCAL-8781f78.md; the latest report is issue #2 comment7346377168.

At clean 7ce4fcd, the PC agent verified compilation, default-off and the first
known-key read. Reload returned InspectionLimitExceeded with no partial result;
which cap fired was unknown. Production also scheduled zero times before the
driver transitioned. A process exit0 did not turn this into a successful cycle.

## Production and lifecycle contract

- Normal construction defaults OFF. IF_R00_STORAGE_BLOCK explicitly opts in:
  '*' is discovery, a name substring is discovery, a full candidate key repeats
  an exact diagnostic selection. The harness clears inherited child overrides.
- Only the actual GameCoreScene.GameServer schedules production reads. The
  server scene rechecks DCS synchronization and IsUnloading. Fallback candidates
  are never trusted for inspection. This is not write authority.
- Observed detach/replacement/same-object reattachment/disposal invalidate the
  generation before queued entity reads. Old results are not published.
- Five stable production probes remain required. A test driver does not trigger
  or fast-forward them. A weak-session-keyed process-local accessor publishes
  the actual production completion after its log is written; a direct driver
  inspection cannot satisfy it. A missing result is pending, never success.
- For opted-in Cycle runs the driver requires a successful production observation
  before each menu transition, with a 60-second attachment-age bound and the
  existing watchdog. Required targets must be selected. Production observations
  and events are recorded separately. Default-off requires no completion.

## Read scope, budgets and identity

Every request still visits at most 128 grid headers. Exact-key requests first
compare rounded grid position; unrelated grids do not run the block visitor.
Within matching positions the actual block count must match the full grid key.
Only the exact block definition/coordinate and inventory slot have items/mass
captured. The rest of the bounded grid list is still scanned: a first match
cannot bypass later collision detection or the grid cap.

Discovery/name requests capture the global bounded snapshot. Exact requests
capture only potentially matching grids and matching inventories. In either
mode the remaining limits are unchanged: 20,000 captured blocks, 4,096 captured
inventories and 16,384 captured stacks. GridCount/CandidateCount are results
within that scope, not a total-world census. `Statistics` independently reports
Scope, GridsVisited, GridsMatched, BlocksCaptured, InventoriesCaptured and
ItemStacksCaptured. Unknown key shapes retain conservative bounded processing;
full-key comparison still decides selection.

A limit refusal has no Selected or candidate snapshot. `LimitViolation` names
the budget, limit and first rejected count (ObservedAtLeast), which is a lower
bound, not a claim to have counted the remaining world. Logs include that detail.
Current caps may still reject a large world; do not raise them to manufacture a
pass. MaxGrids remains global even when an exact target was already found.

Keys remain rounded diagnostic positions/block counts/definitions, NOT durable
entity/world IDs. No enumeration-derived suffixes conceal collisions. Multiple
matches refuse selection. No ownership or multiplayer authority is inferred.
There are no inventory, credit or save writes in this implementation.

## Performance and tests

The verified native block visitor has no established early-stop overload. It
still finishes on candidate-position grids even when capture is full. Capture
limits do NOT guarantee frame time. No exceptions are thrown into it just to
interrupt traversal. Exact targeting reduces unnecessary work without claiming
an indexed native lookup or measured latency improvement.

Hosted tests compile actual production sources against original read-only
doubles: thread/lifecycle safety, global cap boundaries, targeted scope, every
budget diagnostic, later collisions, exact values, default-off, and invalidated
production completions. Driver wiring has source checks; its native project is
not compiled by hosted CI. Run only the pinned LM-002R packet in
../development/LAST-MILE-DEV002A.md for the retail boundary.
