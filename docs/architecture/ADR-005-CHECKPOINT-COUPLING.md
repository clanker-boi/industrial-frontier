# ADR-005 - checkpoint-coupled native ledger before physical trading

December 2, 2026. Status: accepted investigation direction; native registration,
checkpoint coupling and physical effects NOT implemented or verified. Refines
ARCHITECTURE.md, not DESIGN.md's conservation/authority/release gates.

## Evidence

[EDGE-003](../integration/EDGE-003-RESULT.md) reports read-only inventory and guarded
save/reload of a stationary fixture. The subsequent [BRIDGE-FACTS-004 report](../integration/BRIDGE-FACTS-004-RESULT.md)
is static cache inspection on game4.0.0.3169/Steam26536832, not new runtime testing.
The inspected surfaces have no demonstrated durable inventory operation witness.
Transient changes, save names and runtime handles are not persistent project identity.

The follow-up CORRECTS the initial non-partial-transfer summary: allowPartial=false
is not atomic. An omitted amount can still cap movement; stack-slot rejection can
occur after debit, returning zero without rollback. The related non-stackable path
is also unsafe to assume. A method name, flag or return code is not sufficient proof.
Several validators and retail thread assertions were reported empty; the inspected
terminal transfer route does not enforce all required block-permission checks.
These are inspected-surface observations, not exhaustive engine claims.

## Decision

Do not connect FrontierRecovery's fake durable-witness port directly to native
Add/Remove/Transfer. A sidecar journal cannot make independently saved systems
atomic. Equal quantities cannot identify a specific operation, and copied/older
worlds can diverge from newer sidecars. File hashes do not repair that boundary.

Prefer project-owned identity/accounts/bindings/full-intent receipts captured in
the SAME native snapshot as inventories, under proven serialized command/save
ordering. Both persistence and live-command correctness are required:

1. Resolve the actual caller from trusted host context, explicitly check source/
   destination access and project binding. Unknown identity, permission, session,
   binding or unsupported multiplayer refuses before effects. LocalIdentity is a
   single-player lead, not proof of a remote authenticated entry point.
2. Resolve current entities/items and exact FixedPoint representation with explicit
   amount, mass, filter and stack-slot prechecks. Do not retain a stale index across
   awaits. Non-stackables remain blocked pending a supported exact path.
3. Establish exclusive native effect ordering against OTHER writers/jobs AND save
   capture. Prevalidation does not turn the reported transfer into an atomic method.
   Native source, destination, account and receipt must stay within the proven
   boundary. When those guarantees cannot be established, keep mutation disabled.
4. Capture project and inventory state together. Reload, older snapshots and copied
   saves must bring matching state. Missing/unknown schema or binding refuses;
   never silently reset a live world's accounts or use coordinate keys as IDs.
5. An uncertain outcome quarantines further trading. No speculative repeat debit,
   compensation or refund. Restore only an explicitly authorized whole disposable
   checkpoint and verify it, never a sidecar over an unrelated user's world.

A C# lock, same-thread callback, diagnostic read stamp or successful file replace
proves none of native writer exclusion, save barriers, authentication or coupling.

## What the returned static trace establishes and does not

Session composition uses SessionComponent and ISessionConfigurator; snapshots
restore only into an already-composed component with the matching serialized OB.
PluginHost pushes a metadata context. IndexMetadata/generated attributes are
involved, but plugin MetadataContext indexer discovery and ITypeModelIndexingSource
wire registration remain unproven. Do not generate fictional serializers from names.

Entity, offloading and session-component capture occur consecutively without an
await, before asynchronous disk work. Actual capture thread/continuation context
and exclusion against parallel jobs are still unknown. A sequential method body
is not a global synchronization guarantee.

NetworkStory hop-table shapes are known; its scanner and trusted ClientId transport
construction are in uncached VRage.Multiplayer. Single-player LocalIdentity is a
possible narrower route, explicitly excluding dedicated/remote contexts until proven.

## Implemented cloud policy versus native capability

[TransferPreflight](../development/TRANSFER-PREFLIGHT.md) implements detached exact-
quantity/mass/spare-slot/access/filter review and conservative outcome diagnostics.
It never enables native execution, payment commit or automatic retry. This is tested
policy, not registration, binding, synchronization, recovery evidence or authority.
The --frontier, --claims and --recovery tools remain useful independent simulations.
Their fake persistent witnesses must not be advertised as retail capabilities.

## Initial scope and next coherent proof

Use one authored stationary single-player fixture. Exclude moving/replaced grids,
arbitrary personal saves, dedicated servers and unsupported network contexts.
That narrow scope still requires correct caller/binding/persistence.

Next cloud work is to resolve actual component/type registration and save ordering,
then prepare one marker/denial candidate with original doubles and hosted checks.
Its eventual device packet must test registration, marker mutation/save/reload/
copied process, cross-world/older checkpoints, and explicit command denial without
inventory writes. Marker persistence alone does not close the save-ordering gate.
The bounded metadata assignment is COMPLETE; do not reissue its answered questions.
No executable EDGE-004 packet is dispatched by this ADR.

If project state cannot join the snapshot, investigate another verified persistence
extension or keep a read-only quotation preview. A disposable full-checkpoint rollback
is a laboratory tool, not permission to roll back the user's world. The physical
exchange still needs unauthorized/stale caller, duplicate/conflicting command,
capacity/budget, before/after save and interruption tests with a visible receipt or
explicit refusal. R00/DEV-002/DEV-003 and native R01/R02 gates remain open.


## Save listener follow-up (new static edge result)

[Issue #3 report 7361302328](https://github.com/clanker-boi/industrial-frontier/issues/3#issuecomment-7361302328)
reports that a game-server-core-entity IWorldSessionSaveGameListener
is called after native entity/session capture and that its tasks
finish before the shared native-container CommitAsync. Loading
starts the listener before native entity and session restore and may
await it afterward. This establishes a promising **container
publication** path, not native writer exclusion or exact shared
capture-time equivalence. The listener type must be attached to
the correct core entity: indexing a type is not instance registration.

PR #28 adds `MarkerSaveBoundary` and `MarkerLoadStager`, pure,
test-only capture/write/load/denial contracts. All native write,
payment and installation permissions remain false, including
after successful fake-container I/O. Missing, corrupt and
cross-world payloads do not silently reset a live world. The
registration and save barrier are still unknown and are
targeted by metadata-only BRIDGE-FACTS-005 (issue #3).


## Update — BRIDGE-FACTS-005/006 and PR #29

The edge's [metadata results 005](../integration/BRIDGE-FACTS-005-RESULT.md)
and [006](../integration/BRIDGE-FACTS-006-RESULT.md)
verify in the installed build that a listener must be attached
to the **game-server core EntityBuilder** before construction;
its type must be indexed via PluginHost assembly metadata.
Raw OpenWriteStream writes `if-marker.vrb` into the same native
save transaction without a custom object-builder serializer.
Its synchronous prefix is after the native entity and
session-component captures. No listener-file acceptance is
proof of a capture barrier against OTHER writers, and an
AggregateException corner can report Success without commit.

PR #29 implements a **separate opt-in test-only** native listener
and a strict <=4KiB fixture, with user-approved narrowly scoped
Lib.Harmony/2.4.3 dependency and exact SHA512 pin. It includes
compile-only stage and source-contract tests, but is NOT retail
compiled or executed yet. Production plugin, ownership, trading,
credits and inventory writes remain unchanged. The listener's
async helpers are static (no component instance retained) and
load evidence is generation-fenced, preventing old completions
from masquerading as current. This addresses test reliability,
not native global writer exclusion. The next edge step is
a clean SHA **retail compilation only**, then one cohesive
private-file Save/reload/copied-save batch after cloud review.
