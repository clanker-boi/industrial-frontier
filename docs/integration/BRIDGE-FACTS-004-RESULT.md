# BRIDGE-FACTS-004 - reviewed static findings

Source: [PC agent report7359924195](https://github.com/clanker-boi/industrial-frontier/issues/2#issuecomment-7359924195),
December 2, 2026. Context clean8a2f0deb910fb2b77b5d0fdac723580b0ec5f767,
game4.0.0.3169, Steam26536832. The agent reports the installed hashes of all nine
references matching EDGE-003; cloud has not accessed those proprietary binaries.
The cache reports assembly/file version4.0.0.3169. VRage.Multiplayer and VRage.Game
are not cached. No launch, compile, new decompilation, source change or mutation
was performed for this assignment. These are STATIC observations, not runtime proof.

## What was inspected

Twelve focused types: WorldSessionComponent, SessionComponent,
SessionComponentsSnapshot, RuntimeComponentInfo, ComponentInfoIndexer, PluginHost,
IdentitiesSessionComponent, InventoryComponent, InventoryDataExtensions,
DEntityContext, selected Scene sections and RequestItemTransfer on
StreamedInventorySessionComponent. A few additional names appeared only in grep
excerpts. This is not an exhaustive engine audit or proof of global absence.

## A. Project state and snapshots

SessionComponent lives in Keen.VRage.Core.Game.Components (VRage.Core.Game), derives
from Component and allows multiple instances. Init/Serializer annotated methods
use the object-builder parameter type; captured builders must implement ISerializable.
WorldSessionComponent constructs its composition with WithComponent and invokes
ISessionConfigurator instances found via core/world components and metadata indexers.

SessionComponentsSnapshot.Apply only restores a matching builder into a component
already in the composition with a serializer. Absent components are silently omitted.
A successful save alone is therefore not evidence that an unregistered project
marker survived, and adding an attribute is not sufficient proof of registration.

PluginHost reportedly pushes an assembly metadata context before plugin construction.
IndexMetadata plus generated ModuleIndexedAttributes participates in discovery;
RuntimeComponentInfo scans Init/Serializer/Service. The trace does NOT establish
plugin object-builder type-table registration through ITypeModelIndexingSource or
MetadataContext discovery of plugin indexers. Do not invent generated wire code.

Save capture was observed in one synchronous sequence: entity bundle, offloading
snapshot, session-components snapshot; the asynchronous file-writing transition
comes afterwards. There is no await within that capture sequence. This does NOT
prove its thread or exclusion against parallel writers: the earlier Keen-task and
MoveTo.Server continuations, plus job scheduling, remain unverified.

## B. Caller and registration

Generated per-assembly NetworkStoryHopTable shapes were found, but the consuming
scanner is in uncached VRage.Multiplayer. Plugin-story discovery and transport
construction of ReplicationEventContext.ClientId remain UNKNOWN. Reported server
identity mappings are filled by connected-client bind/rebind paths, not payload.
A client-supplied identity or an identityless debug menu is not a substitute.

IdentitiesSessionComponent.LocalIdentity is a server-side single-player/local-host
lead, set during initialization and local connection handling. Dedicated-server
behavior is explicitly unsupported for that route. It still needs a correctly
scoped local-only entry point, current session, explicit block access and binding;
it does not justify adding an unauthenticated remote endpoint.

## C. Correction: non-partial is not atomic

The inspected InventoryComponent.TransferByIdx/TransferByDef methods return
FixedPoint and take an optional amount plus allowPartial. They delegate to
InventoryDataExtensions. The report identifies these failure paths:

- With allowPartial=false and amount=null, free-mass capping can still move only
  what fits. A required exact transfer must supply an explicit amount.
- Preflight tests mass, but destination StackMax can be checked only AFTER source
  removal. At the stack limit the return can be zero despite a source debit, with
  no rollback visible in that path. TransferByDef has a related non-stackable gap.
- The terminal path awaits between resolving an index and transferring. A cached
  item index can therefore become stale before the effect.

These are static reported counterexamples, not a performed destructive test.
They supersede the earlier summary that allowPartial=false guarantees all-or-nothing.
Cloud added original detached regressions for this ordering; no engine body was copied.

Writes reach DCS data pointers; the inspected retail assertion method is empty.
Thread-dependent command-buffer handling exists, but no write-token enforcement
was established. Debit/credit share one synchronous call, yet other threads/jobs
may still interleave. MoveToDCS alone is not proven to exclude them or align with
save capture. ItemChanges/notifications are not demonstrated durable witnesses.

## Consequences and next proof

[TransferPreflight](../development/TRANSFER-PREFLIGHT.md) is now a conservative
calculation/diagnostic contract. It requires an explicit exactly representable
amount, complete current read batches, access/filter checks, mass and a spare slot;
non-stackables stay unsupported. Its result never enables native execution. A
zero result plus changed source is quarantined, not treated as unchanged failure.
Even exact post-read quantities do not authorize payment, replay or restoration.

The remaining native proof obligations are: plugin indexer/object-builder type
registration; actual save-capture thread and job exclusion; trusted plugin command
entry (local host first or proven transport); then controlled physical effects with
checkpoint-coupled project state. Shape/type presence is not completion.

Cloud first prepares source and hosted tests against established contracts, then
freezes one bounded runtime candidate. No new runtime or metadata packet is created
by this result. Preserve accepted EDGE-003 fixtures and do not repeat old work.
Raw game binaries, bodies, indexes, logs, saves and paths remain local.
