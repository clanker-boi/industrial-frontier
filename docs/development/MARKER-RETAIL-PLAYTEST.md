# DEV-003 — private retail marker-listener candidate (PR #29)

> **Retired (R00 landing, 2026-12-04).** The Harmony-based `IndustrialFrontier.SE2.MarkerPlaytest`
> project, `scripts/Build-SE2Marker.ps1` and the lifecycle `-Mode Marker` were removed. SE2 4.0.0.3169
> flags `0Harmony.dll` in its module blacklist (it loads and patches, but the game then exits
> through the crash-report path; see docs/integration/HARMONY-PROBE.md). By policy, pending Keen's
> answer, the project uses the Harmony-free session-component route instead
> (EDGE-012, `IndustrialFrontier.SE2.SessionMarker`). This page is kept as history only.

**Scope: compiled test-only candidate; no native runtime acceptance yet.**
Authorised owner use of Harmony is limited to a server-only builder
hook under an isolated private testing profile. It does not
authorize modifying or installing the normal production plugin,
inventory mutation, credit changes, trading or multiplayer.
Read [BRIDGE-FACTS-005](../integration/BRIDGE-FACTS-005-RESULT.md)
and [BRIDGE-FACTS-006](../integration/BRIDGE-FACTS-006-RESULT.md).

## What is implemented

New project `src/IndustrialFrontier.SE2.MarkerPlaytest`
is **not** referenced by `IndustrialFrontier.SE2.Plugin`,
and the normal plugin stays Harmony-free. The new IPlugin is
dormant without `IF_R00_MARKER_CONFIG`. Opt-in requires a
physical `artifacts/se2-playtests/<32-lowerhex-runid>`
directory with `disposable.marker`, strict `marker-probe.json`,
a real private `appdata` directory, hidden isolated launch flags,
and exactly one supported private world start. Config, marker,
appData and diagnostics paths refuse symlinks/junctions.
No launch or game save is performed by simply compiling.

The plugin uses a 4.0.0.3169 signature-shaped Harmony prefix
on `GameWorldBuilder.CreateBaseGame(ref EntityBuilder,bool...)`,
gate `isServer == true`, and one
`builder.WithComponent<MarkerProofListener>()`.
The assembly declares hand-written `IndexMetadata`,
`MetadataDependencies`, and `ModuleIndexedAttributes`.
These are still only source constructs; runtime type-index
success must be observed.

`MarkerProofListener` implements `IWorldSessionSaveGameListener`
on the SERVER CORE entity. The saving entrypoint freezes a
fixed schema-1 `MarkerFixtureRecord` (random fixtureId,
nonce, sequence) synchronously BEFORE any await. The helper
is static and retains NO component `this` across await.
Its stream writer calls
`serializer.Container.OpenWriteStream("if-marker")`,
the installed adapter mapping to `if-marker.vrb`
inside the same native save container. It logs only an
uncommitted-file-write status; actual native commit/clean
shutdown/save provenance must be independently proven.

On loading, the listener **only reads** a <=4096-byte,
strict UTF8/schema fixture via `TryOpenReadStream`; it
reports `Matched`, `Missing`, `WrongFixture`,
`Corrupt` or `Rejected`, and NEVER applies gameplay
state. It catches plugin-file load errors rather than
bricking an unrelated native world. A ticket generation
refuses late completions from previous worlds or disposal.
A listener read status before the server
`OwnedSession` is ready is NOT accepted restoration evidence.

## Exact build/CI and packaging

`scripts/Build-SE2Marker.ps1` does **not** launch SE2.
It refuses dirty source, linked staging and NuGet paths,
changes to installed game fingerprints, unknown dependencies,
missing DLLs or altered bytes. The only four staged files:
`IndustrialFrontier.SE2.MarkerPlaytest.dll`,
`IndustrialFrontier.SE2.dll`,
`IndustrialFrontier.Core.dll` and `0Harmony.dll`.
No game DLLs, raw logs or PDBs are shipped.

Pinned `Lib.Harmony/2.4.3` NuGet content SHA512:
`L2tOzbr2fiCEkI1vZRDi10zOT7AWCkoOIGqOC/SLsTVwPSYTjgroNge90aiZSaQBfqrc/nvqNX0e9VZpM1adaw==`.
The builder restores into ignored repo-local
`.local/nuget-packages`, checks the exact receipt, and
then builds with `--no-restore`; it does not alter system
PATH or install to the game folder. It stages a manifest
with source/game identity and file hashes.

The hosted contract project compiles the ACTUAL marker listener
and hook code against original fake game ABI and the real
pinned Harmony API. Initial executable head ebf78481
passed all four jobs, 162 core+154 contracts/OS, zero
compiler warnings/errors; latest generation-fencing and
private-path hardening must pass its OWN exact-head jobs.
**Fake ABI is not retail ABI**. The edge must compile once
against the existing Steam game before running any listener.

## Later consolidated device window (NOT YET DISPATCHED)

After accepted exact-source compile, cloud will extend the
already validated private playtest controller/SaveGuard
to run one opt-in fixture cycle and copied save in another
fresh process. Require evidence of: default-off, server
builder indexed/listener attached before world creation,
a specific load's `ReadPending` then final status only
after `OwnedSession` readiness, bounded fixture captured
before first await, save succeeded with clean shutdown AND
on-disk committed `if-marker.vrb` matching nonce/hash,
same-source reload and copied process B matched, negative
wrong nonce/missing/corrupt cases refused without
inventory/player account mutation. Older copied saves are
forks, not proof of anti-rollback.

NO game window is requested by this document. Execution
needs a separate hosted-verified SOURCE pin and a guarded
run packet on issue #3. Never use normal player saves.

## Deliberate unsolved properties

The save's continuation after `MoveTo.Server` and true
exclusion of concurrent native writers remain UNKNOWN.
Even a read-only probe showing the scene queue and no worker
cannot prove that all other writer paths are excluded.
Project-owned world ID/binding, trusted caller identity,
atomic physical item debit-credit+receipt and cross-world
rollback prevention remain unimplemented. This tiny native
file persistence experiment proves only the named-file
extension path if/when retail tested, not physical trading.
