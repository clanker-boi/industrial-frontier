# Industrial Frontier - cloud DEV-003 save-listener checkpoint

December 2, 2026. Temporary-chat handoff. This file is on
`chatgpt/dev003-save-listener-boundary` / draft PR #28. Refresh live
PRs, issue #3 comments and exact-SHA Actions before reporting results.
Start with `AGENTS.md`.

## Merged baseline and accepted evidence

`main` was **fc217c763a23e485b8b24e8086941b6d08560370**
when PR #28 branched. PRs #25, #26 and #27 are merged. PR #27
introduced `ProjectMarkerModel`/`ProjectMarkerCodec`, a pure world/marker/
session scoped revision and receipt model plus strict, bounded JSON.
PR #27 final source/docs head 96fc2446 passed all four hosted jobs
[46988916946](https://github.com/clanker-boi/industrial-frontier/actions/runs/46988916946)
(162 core +130 contract =292 tests on each OS, no failures/skips).
Its separate `main` push run
[46989333514](https://github.com/clanker-boi/industrial-frontier/actions/runs/46989333514)
also passed. No retail marker persistence has been tested.

Earlier cloud gameplay: `--frontier`, `--claims` and `--recovery`
offer the fully simulated two-market loop, contested finite ridge,
independently funded rival, three claim choices and crash/restart lab.
Windows/Linux downloaded workbench verification remains intact.
These modes cannot exchange real SE2 cargo or claim native terrain.

The accepted EDGE-003 report at clean 8a2f0de (game 4.0.0.3169 /
Steam build 26536832) passed all seven lifecycle, read, save/reload
and copied-save checks for a stationary fixture. It did NOT establish
project marker saving, physical mutation or authority. The cached
BRIDGE-FACTS-004 trace on issue #2 corrected the false assumption
that `allowPartial: false` means atomic native transfer: debit may
precede stack-limit rejection. PR #26 implemented conservative
detached transfer preflight, exact arithmetic and outcome quarantine.
No native transfer or payment is enabled.

## New edge static evidence — issue #3

The edge posted [its seven-type save listener report](https://github.com/clanker-boi/industrial-frontier/issues/3#issuecomment-7361302328),
using existing game 4.0.0.3169 decompilation and hash-matched
references. Nothing was executed, compiled, saved or mutated.

Key findings: `IWorldSessionSaveGameListener` resides in
`Keen.Game2.Simulation.RuntimeSystems.Saves` with
`OnGameSaving(EntityContainerSerializer<WorldSessionSaveGameMetaData>)`
and the analogous `OnGameLoading`; return type is Keen's Task.
`WorldSessionComponent` invokes listeners on its OWN game-server
core entity. Indexing a component type does not attach an instance.
Save takes native entity/offloading/session snapshots first,
then invokes listeners synchronously before the first async
suspension. Listener tasks complete before native `CommitAsync`,
and named files are written in the SAME save container. On load,
listeners are invoked before native entities and components restore,
and their asynchronous bodies may overlap restoration.

**Unknowns remain:** opt-in plugin listener attachment/indexer,
exact accessible file API, native capture thread/exclusion against
parallel writers, and a reliable load barrier/world binding.
Same container transaction != same-instant inventory snapshot;
there is no proven durable inventory-operation witness.

The edge now has [BRIDGE-FACTS-005](https://github.com/clanker-boi/industrial-frontier/issues/3#issuecomment-7361404670):
up to 24 targeted types for registration, file API, callback ordering,
and a marker-only test seam. Read `docs/development/BRIDGE-FACTS-005.md`.
It is **metadata-only**. No game window, build or code changes requested.
Do not resend previously answered questions or the seven EDGE-003 cases.

## Current cloud PR #28

Source: `src/IndustrialFrontier.SE2/MarkerSaveBoundary.cs`.
Tests: `tests/IndustrialFrontier.SE2.ContractTests/MarkerSaveBoundaryTests.cs`.
Contract: `docs/development/MARKER-NATIVE-LISTENER.md`.

- `CaptureBeforeAwait` freezes and validates a cloned immutable JSON
  payload before any container-port await. Unknown native binding,
  server/session identity, active capture phase or writer exclusion
  refuses. All proof flags are only **test-controlled host facts**;
  this class cannot authenticate the game.
- `WriteCapturedAsync` revalidates the payload and writes through a
  fixed-name injected async container port. Returning successfully
  means FILE WRITE RETURNED, NOT native commit or payment evidence.
- `MarkerLoadStager` fences async callback tokens by core entity/
  generation, rejects stale and duplicate completions, missing/
  corrupt/oversized files, and requires verified restore completion
  and matching external world/marker binding before proposing state.
  No proposed state is installed in native memory.
- All writes, payment and native installation flags stay false. No
  game DLL, Harmony hook, reflection patch, listener component, raw
  game code, personal save or game launch is involved.

Executable head **f420852631909af8c6f8dfa4f01647d445734844**
passed Windows/Linux BUILD and xUnit jobs in initial run
[46990493899](https://github.com/clanker-boi/industrial-frontier/actions/runs/46990493899):
162 core +142 adapter contracts = **304 passed per OS**, zero
warnings/errors in the inspected logs. The full workflow's
downloaded-package verification status must be checked separately.
A following defensive-copy/doc revision has new CI and must not
inherit the old result.

## Next work allocation

**Cloud:** inspect exact-head CI, fix regressions, review native
registration/file API answers as they arrive, and implement/test
the opt-in marker-only native listener only on verified signatures.
A listener must be on the server core entity BEFORE save enumeration.
It should snapshot project data synchronously, then write one named
native-container file; after load it must stage until the game
finishes restoration and the world binding is independently known.
Never infer save barrier safety from a synchronous callback alone.

**Edge:** follow only `BRIDGE-FACTS-005` from issue #3 using existing
local tooling, up to 24 focused types. Return one sanitized report.
No game launch/compile/edit or installed-game test is dispatched now.
Future test should be one frozen private-fixture, default-off,
marker-only batch with copied-save process B and refusal cases.
No physical inventory mutation, payments, personal save changes,
dedicated servers or unsupported network command routing.

No automatic background execution. Cloud account AND Git author:
**2clanker2furious**, not SensorOps. Preserve branches, worktrees,
earlier pins, raw-test results and engine process isolation. No
force-push/reset. Keep game DLLs, raw decompilation, caches, logs,
saves, private paths and secrets off public GitHub.

DEV-002 physical authority/mutation, DEV-003 actual in-save marker
acceptance, R00 and native R01/R02 remain OPEN.
