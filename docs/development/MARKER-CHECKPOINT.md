# DEV-003 — world-scoped project marker: detached checkpoint/admission proof

Status: **cloud implementation only**, PR #27; NOT a native SE2 session
component, object builder, registered serializer, UI, save extension or effect.
Game-facing entry points are intentionally absent. See
[ADR-005](../architecture/ADR-005-CHECKPOINT-COUPLING.md) for the still-open native
proof obligations and [BRIDGE-FACTS-004](../integration/BRIDGE-FACTS-004-RESULT.md)
for the exact version-stamped static trace.

## What the code implements

- src/IndustrialFrontier.SE2/ProjectMarker.cs contains a small project-owned
  marker value, a world and marker binding, a monotonically increasing revision
  and a bounded full-intent receipt history. Pure commands set an absolute
  marker value; they never alter game inventories or accounts.
- In the detached model, a new command requires a matching world, marker,
  expected revision, current session ID and generation, local single-player
  authoritative server context, explicit identity/access facts, and a
  writer/save-exclusion flag. Missing/unknown/denied facts refuse. An active
  save refuses. These host facts are **test inputs**, not a trusted runtime source.
- Duplicate command IDs with identical durable intent return the prior receipt
  without changing the model. Reuse with different value/revision refuses;
  stale new commands refuse. Reauthentication/current-session checks precede
  even a duplicate replay; session GUIDs are not durable receipt intent.
- The history cap is 512. A full journal refuses further updates rather than
  evicting old IDs and permitting duplicate effects.
- The synthetic JSON payload is strictly versioned and bounded at 131,072
  characters; missing, unknown, duplicate or ill-typed fields, inconsistent
  history, invalid totals, and world/marker mismatches refuse. Deserialize
  returns a detached copy. No missing field may silently zero gameplay state.
- Every decision has NativeMutationEnabled=false and
  CanCommitPhysicalPayment=false, including model-accepted decisions and replays.

No code grants itself authorization. In particular, the public
ProjectMarkerHostFacts record could be constructed by any caller; a native
adapter must establish each fact from verified server-side game facilities,
not an incoming command, a diagnostic string or a client-supplied identity.

## Persistence and edge limits

This format demonstrates state invariants, not an SE2 wire type. It is NOT an
engine-registered object builder and is not written to any game save by this
project. WorldId/MarkerId are supplied by an external trusted binding which
has NOT been established for this plugin. Neither path names, coordinates,
runtime handles nor GUIDs in a synthetic JSON payload prove native world ID.

An older copy of a complete valid snapshot is a **legitimate fork** from this
codec's perspective. It cannot be detected as a rollback using only its own
fields. A hash or a sidecar does not prove a shared native checkpoint. No
statement here implies that a copied SE2 save contains the marker.

A future opt-in marker-only test would need, all together: a verified plugin
component/indexer and ISerializable object-builder registration path; proof
that restore actually applies a matching builder; an established native
world/session binding; a save capture boundary coherent with the marker;
and proof that no parallel job/writer can race its capture. Build and run a
single disposable-game candidate only after these are established. Its
acceptance packet should test default-off, first load, marker set/save/reload,
copied-save in another process, older-save fork, cross-world mismatch and
explicit identity/access/ordering refusals. Keep inventory mutation disabled.

## Public toolkit information and unknowns

Keen's [PrototypeEngineers toolkit](https://github.com/KeenSoftwareHouse/Se2PrototypeHubandSkill)
provides a retail plugin template and a client/server session discovery helper:
[template](https://github.com/KeenSoftwareHouse/Se2PrototypeHubandSkill/blob/main/prototype-engineers/templates/Plugin.cs),
[sessions helper](https://github.com/KeenSoftwareHouse/Se2PrototypeHubandSkill/blob/main/prototype-engineers/core/Sessions.cs).
These demonstrate plugin lifecycle/session discovery, not custom serializer
registration or a shared save/write barrier. No assumed generated metadata
table, story hop, or runtime reflection patch was added.

The device agent's [BRIDGE-FACTS-004 report](https://github.com/clanker-boi/industrial-frontier/issues/2#issuecomment-7359924195)
identified registration shapes, but not the plugin type-model indexing
implementation, save thread/job exclusion or trusted network story source.
This gap remains open despite the passing detached checks. Prefer a supported
source/verified signature over speculative game hooks.

## Verification contract

tests/IndustrialFrontier.SE2.ContractTests/ProjectMarkerTests.cs exercises
model-only acceptance and denial, save/load, new-session replay, duplicate
conflicts, stale revisions, bounded history, malformed/missing/unknown/duplicate
JSON, copied old forks and no-native-write guarantees. CI must still run
against the exact PR tree on Windows and Linux; a prior green main build is not
proof for this change. Game DLLs, proprietary source, raw decompilation and
personal game saves are not used or published by these tests.

The next cloud action is to use verifiable public toolkit/contracts and the
already returned edge trace to prepare a *marker-only, default-off*
retail-registration investigation. If an engine-registered type cannot be
implemented without guessing ABI or metadata, keep the model and document
the exact missing signature rather than dispatching speculative runtime work.


## Additional public plugin precedent (not native acceptance)

A [public SE2Online implementation](https://github.com/yellow5111/SE2Online/blob/main/Y51_SE2Online/Y51_SE2Online/SyncEngine/WorldSocial.cs)
defines a component implementing
`IWorldSessionSaveGameListener` with
`OnGameSaving(EntityContainerSerializer<WorldSessionSaveGameMetaData>)` and
`OnGameLoading(EntityContainerDeserializer<WorldSessionSaveGameMetaData>)`. It writes a
separate file inside the game's save container and reads it at load. Its
assembly [lists the component in a ModuleIndexedAttributes index](https://github.com/yellow5111/SE2Online/blob/main/Y51_SE2Online/Properties/AssemblyInfo.cs),
and its world builder hook attaches the component at creation.

This is a concrete lead for a **marker-only saved-file proof** that may not
require inventing a plugin ISerializable object-builder type. However, it is
another project's independently versioned code, not an official guarantee
about our exact retail assemblies or a source to copy blindly. More
importantly, using the same save container does not by itself prove that the
listener captures marker state at the same instant as native inventories or
excludes other writers. The required timing/barrier test in ADR-005 remains.

Do not integrate this hook into ordinary gameplay, change the default-off
plugin or request an edge game window merely on the basis of this static
example. Cloud should prepare a separately compiled marker-only candidate
and original doubles against supported signatures first. Native inventory
mutation, payment and automatic compensation remain prohibited.

## PR #28 continuation

The follow-on `MarkerSaveBoundary` / `MarkerLoadStager` has its own
[detached contract](MARKER-NATIVE-LISTENER.md). Issue #3 accepted
the edge's save-listener signature/order report; the remaining
plugin attachment, exact I/O and writer exclusion questions have
a new read-only [BRIDGE-FACTS-005](BRIDGE-FACTS-005.md) packet.
No new game runtime test or physical write is requested.
