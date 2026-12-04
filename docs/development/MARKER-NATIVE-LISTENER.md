# DEV-003: same-container save listener boundary (PR #28)

December 2, 2026. This is a **detached testable port**, not a
game-registered listener or a claim of native save atomicity.
Source: `src/IndustrialFrontier.SE2/MarkerSaveBoundary.cs`.
Tests: `tests/IndustrialFrontier.SE2.ContractTests/MarkerSaveBoundaryTests.cs`.
Model/codec: `ProjectMarker.cs`. Read ADR-005 first.

## Why this route

The edge's [static seven-type report](https://github.com/clanker-boi/industrial-frontier/issues/3#issuecomment-7361302328)
at game 4.0.0.3169 confirms
`IWorldSessionSaveGameListener.OnGameSaving` starts on the
game-server core entity *after* native entity/offloading/session
snapshots, before async file work. Listener task completions are
awaited before the native container's CommitAsync. An additional
file can join the native container commit without putting a new
plugin-owned object-builder type in the existing sessioncomponents
binary table. However no plugin attachment path or global writer
barrier is verified. **Same native save container** supports atomic
publication of its files; it does not prove that every file
represents the same instant, nor prove no parallel writer escaped
the synchronous capture pass. The static source cannot certify
filesystem power-loss behavior.

## Phase 1 — synchronous capture

`MarkerSaveBoundary.CaptureBeforeAwait` takes a detached marker
and evidence asserted by the future host adapter. It fails closed
for missing/invalid state, absent or mismatched trusted native
world+marker binding, stale/absent session, unsupported host,
non-capture invocation or unknown concurrent-writer exclusion.
When the caller can PROVE these facts, it clones the receipt array
and serializes a bounded strict JSON checkpoint NOW, before any
native listener await. The immutable string is what the async
writer receives, never a live mutable inventory or receipt array.

**None of these host-fact booleans is an authentication mechanism.**
The future native adapter must establish them from the actual game
session/queue/snapshot barrier. Until proven, pass false and
produce a refusal. No normal plugin hook calls this class yet.

## Phase 2 — named native-container write

`WriteCapturedAsync` takes only validated captured JSON and an
injected `IMarkerSaveContainerPort`. It writes the fixed file
`industrial-frontier.marker.v1.json` through the port. A returned
write is labeled **FileWriteReturned, NOT NativeCommitVerified**.
It never authorizes a purchase, payment, inventory retry or
native mutation. Forged public capture DTOs are revalidated at the
port boundary, and exceptions are contained with type-only
diagnostics; no unknown failure is silently converted to success.

Future retail implementation must translate to the verified
Keen task/container API. The known public SE2Online example uses
`IWorldSessionSaveGameListener` and
`GetWritableFileHandleAsync` inside the save container; it is
only an independently-authored source lead, not a signature
guarantee for our installed game. The edge has a scoped task to
verify the exact version and error propagation.

## Phase 3 — asynchronous load and deferred restore

OnGameLoading may run before native entities/session components
are restored, with its asynchronous continuation overlapping
their restoration. `MarkerLoadStager.Begin` mints a unique
ticket tied to an observed core-entity instance and generation.
`ReadIntoStageAsync` only stages a bounded JSON string, missing
file, or error. Delayed completions from a replaced/unloaded
world are ignored; duplicate completions cannot overwrite the
first. Missing/corrupt/oversized data never becomes a plausible
default balance/identity.

`Inspect` can propose decoded state only after external
proof of CURRENT game-server instance, local-host restriction,
trusted world+marker binding, native restore completion and
ordering. It refuses otherwise. Proposals always expose
`CanInstallInNativeSession == false`; actual game attachment
and mutation are not implemented by this port. Caller must
invalidate tickets on menu/unload/process shutdown.

Older copied snapshots are forks: a self-contained project
world GUID does not distinguish a copied world from its source.
The source-save and copied process must preserve identity, but
a path or slot display name cannot be an authenticated world ID.
Unknown binding refuses.

## Tests and integration gate

Original fake ports exercise delayed I/O, snapshot mutation
after synchronous capture, invalid/forged payloads, async errors,
stale load completion, duplicate read, missing/bad/oversize
files, cross-world/cross-marker refusal, restore-order denial,
second-process-style copied snapshot proposals and never-native
effect flags. Windows/Linux hosted builds/tests and original
downloaded-workbench verifiers validate only this detached code.

The remaining **native** gate is a correct server-only listener
attachment, exact container port API and game thread/exclusion
proof, independently verified by BRIDGE-FACTS-005. Only AFTER
that can cloud code the opt-in marker-only listener and freeze
a private-fixture, source-pinned native test packet. No
physical inventory writes, player credits, compensation,
personal save use or multiplayer is permitted.

## Follow-on opt-in native proof (PR #29)

The detached port remains separate. PR #29 adds a private
`IndustrialFrontier.SE2.MarkerPlaytest` assembly with a builder-time
server-only Harmony hook, strict 4 KiB fixture record, native named-file
IWorldSessionSaveGameListener and compile-only build script. It is not
enabled by the normal plugin. See [the retail proof contract](MARKER-RETAIL-PLAYTEST.md)
and the [EDGE-007 packet](EDGE-007-COMPILE.md). The listener captures
only test-owned data, not native inventory; it never authorizes payment.
Edge findings 005/006 narrow registration and readiness but do not
prove global capture/write exclusion.
