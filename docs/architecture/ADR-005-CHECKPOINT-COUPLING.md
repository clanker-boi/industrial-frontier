# ADR-005 - checkpoint-coupled native ledger before physical trading

Date: December 2, 2026. Status: **accepted investigation direction; native mechanism
not implemented or verified**. This refines ARCHITECTURE.md's persistence plan,
not DESIGN.md's conservation, authority or release gates. Cloud owns implementation.

## Evidence that changes the implementation path

The [reviewed EDGE-003 report](../integration/EDGE-003-RESULT.md) establishes
read-only inspection and guarded save/reload of a fixed fixture. It does not
establish durable native operation witnesses. The inspected ItemChanges and
notifications are transient; save names/runtime handles are not durable project
identity. Plugin serializer/composition and NetworkStory registration remain
unknown. Several nominal validators were empty and terminal transfer did not
perform the needed block-permission check in the inspected path.

Those are reported observations, not a claim of exhaustive engine knowledge.
The design conclusions below are our response to them, not additional PC findings.

## Decision

Do not wire FrontierRecovery's fake durable-witness port directly to native
Add/Remove/Transfer. A project sidecar journal cannot make two independently
saved systems atomic. Identical inventory counts cannot distinguish our operation
from unrelated gameplay, and a copied/older world can diverge from a newer sidecar.
A receipt written outside the game checkpoint is not enough to safely resume it.

Prefer proving a **project-owned session record captured in the same native save
snapshot as the inventories**, with a serialized command/save boundary. That
record would hold the project world identity, checkpoint generation, finite
accounts/station bindings and full-intent receipts. It must reload or roll back
with the corresponding native snapshot. Its registration, serialization and
ordering are all proof obligations, not existing capabilities.

A safe implementation needs both live-command correctness and snapshot correctness:

- Resolve the actual caller from a trusted host context, then explicitly check
  block/grid access and a project station binding. Unknown identity, permission,
  binding, unsupported multiplayer or scene generation must reject before writes.
- Resolve current native quantities/capacity and reserve the affected inputs.
  Pure preview values and client balances are never authoritative. FixedPoint
  conversion must be exact for the selected commodity, with no silent rounding.
- Execute a supported all-or-nothing transfer under verified native synchronization;
  prevent other writers and saves from seeing an intermediate state. Only then
  update the account/receipt, while still inside the same proven serialization
  boundary. If those guarantees cannot be established, keep mutation disabled.
- Capture inventory, ledger, bindings and receipts together. On reload reject
  missing/unknown project schema or incompatible binding; do not silently reset
  a live world's account. A copied save must bring its matching project state.
- Interrupted live outcomes without reliable evidence quarantine further trading.
  Do not infer success, reissue a debit or manufacture a compensating refund.
  Any restoration must explicitly restore the whole disposable checkpoint and
  verify the result, not copy a sidecar onto an unrelated world.

A same-thread callback or a C# lock proves none of the save-barrier, engine-writer,
network authorization or persistence obligations by itself. File flush/replacement
and the existing accepted-save hash manifest also do not prove checkpoint coupling.

## Initial scope and alternatives

Target a single-player, authored stationary fixture first. Exclude unsupported
network/dedicated contexts, moving/replaced grids and arbitrary player saves.
This narrows testing; it does not exempt the fixture from caller checks, coherent
state persistence or exact quantity reconciliation. A coordinate-derived diagnostic
key must not become the permanent identity of an arbitrary player asset.

If plugin-owned state cannot join the native checkpoint, investigate another
verified engine persistence extension or keep a read-only quotation preview.
A full disposable checkpoint restore may be a laboratory recovery mechanism;
it is not permission to roll back a real user's world. Independently persisted
witnesses remain useful for model fault injection but are not a retail guarantee.

The existing --frontier and --recovery tools remain useful independent gameplay
and failure tests. This ADR does not replace them, enable a native adapter, bump
their save schemas or add a new database/event framework.

## Next coherent proof, prepared by cloud

Do not rerun EDGE-003 or ask for the same five fact rows. Reuse their build-stamped
cache and prepare one targeted capability package for the remaining interfaces:

| Boundary | Minimum evidence needed before implementing native writes |
| --- | --- |
| Project session record | A minimal project-owned marker registers, saves, reloads and survives copied-save process B; older/cross-world snapshots restore matching state or refuse. No inventory mutation is needed for this proof. |
| Snapshot ordering | Identify and verify how saves are excluded during the command boundary and how project/native state enters the same snapshot. Marker persistence alone is insufficient. |
| Trusted command entry | Demonstrate installed plugin registration, host-derived caller identity and explicit allow/deny results with no mutations. Identityless debug menus are not an authenticated substitute. |
| Transfer contract | Confirm exact signatures, units, return semantics and write-thread context from the installed cache; prepare failure/capacity/concurrency tests before a separately authorized reversible mutation fixture. |

Cloud first implements marker/denial probes and original doubles only for known
signatures; unknown registration must be resolved rather than guessed into source.
Group any remaining installed-signature questions in one metadata request. Then
freeze a single source revision with hosted checks and a narrow disposable test.
No executable EDGE-004 packet is dispatched by this ADR.

Acceptance for the eventual physical exchange includes unauthorized/stale caller,
wrong world, duplicate/conflicting request, insufficient cargo/funds, full receiver,
save before/after a command, rollback/copy/reload and interruption. The player must
receive a visible receipt or explicit refusal, not just a log claim. R00/R01 gates
stay open until the actual integrated behavior is observed.
