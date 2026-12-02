# Industrial Frontier — project checkpoint (PR #27)

December 2, 2026. **This is a temporary-chat handoff.** Start at AGENTS.md,
refresh live branch heads, open PRs, issue comments and exact-SHA CI. This file
is authored on chatgpt/r00-marker-denial-model; if PR #27 merges, use main.

## Integrated baseline

main was 09f1972994a70da5b07300ec39be7ff0c089c926 when this work began.
PRs #25 and #26 are merged. The four-job combined source run
[46982640889](https://github.com/clanker-boi/industrial-frontier/actions/runs/46982640889)
passed: 162 core plus 119 adapter/source contract tests, 281 total, no failures
or skips. The final documentation-only PR #26 run 46983670904 and post-merge
main push run 46984094690 also passed. This is hosted testing, not a new game run.

--claims / --claims-demo now supports an **engine-independent** first-claim
decision: survey and secure a scarce site before Meridian, negotiate access
after losing, or mine the slower safe field. Each path mines/hauls/sells through
finite markets; progress and full-intent replay survive strict simulation
saves. See docs/mechanics/TERR-001-PREVIEW.md. Native mining, beacons, accounts
and physical trades remain unimplemented.

PR #26 integrated static EDGE-004 predecessor facts as a transfer preflight
and outcome-report policy with exact decimal arithmetic. In the inspected
SE2 retail build allowPartial=false could debit a source before failing on
destination slots. Explicit mass/stack/filter/access checks, quarantine of
unknown outcomes and exact quantities are modeled; **no native executor,
payment or automatic retry is enabled**. Read docs/development/TRANSFER-PREFLIGHT.md.

## Accepted device evidence — do not rerun

EDGE-003 reported all seven installed-game cases passed at clean 8a2f0de
(game 4.0.0.3169 / Steam build 26536832), including lifecycle, default-off,
targeted read, empty-world, disposable save/reload and process-B copied save.
See docs/integration/EDGE-003-RESULT.md. That proves neither physical write
authority nor a project marker survived a game checkpoint.

BRIDGE-FACTS-004 arrived on issue #2 at comment 7359924195: 12 cached
types with all nine referenced assembly hashes matching the earlier context;
no game launch or compile, so **static evidence only**. Serializer indexing
and type-table registration, actual save capture thread/job exclusion and
trusted command transport remain unknown. The reported native transfer is
not atomic. docs/integration/BRIDGE-FACTS-004-RESULT.md has details. The
packet is COMPLETE and archived. No repeat or extra PC assignment was sent.

## Current cloud branch / PR #27

Branch: chatgpt/r00-marker-denial-model, based on main 09f1972.
Implementation: src/IndustrialFrontier.SE2/ProjectMarker.cs
Tests: tests/IndustrialFrontier.SE2.ContractTests/ProjectMarkerTests.cs
Contract: docs/development/MARKER-CHECKPOINT.md

The new **detached** project marker records world/marker IDs, version, revision,
bounded command receipts and absolute marker values. A model command refuses
stale sessions, unrelated worlds, unknown host identity, denied/unknown access,
unverified save exclusion, conflicting/replayed IDs and malformed snapshots.
Exact replay after reload/new session is inert, and copied older snapshots are
treated as independent forks, not proof of rollback detection. Its JSON codec
rejects unknown, duplicate, missing, malformed and cross-world fields. All
native mutation and physical-payment flags stay FALSE. No native plugin,
launcher or actual save-wire changes were introduced.

Executable code head: fa00c28a7927762406d4d706dab4185ac2552a98.
The initial code-head run 46988343011 was cancelled by the subsequent
documentation push; it is NOT a failed test run. Full branch source/docs head
c15b14eba04efa2b89a058231482cd563b332d37 passed ALL FOUR jobs in
[46988484369](https://github.com/clanker-boi/industrial-frontier/actions/runs/46988484369).
Inspected Windows and Linux job logs: 162 core +130 adapter contract tests =
**292 passed, zero failed/skipped** on each platform. Both downloaded-artifact
consumers passed. No game binaries were used. A later Markdown-only change has
separate CI; verify its exact result. The chat sandbox has no dotnet/pwsh.
These are hosted proofs of detached behavior, NOT actual game persistence.

## Exact next actions

1. Cloud: inspect the four PR #27 hosted jobs, read failing logs if any,
   fix test/code errors and run exact-tree checks. Keep branch unmerged while
   verification is incomplete.
2. Cloud: review the official public PrototypeEngineers template and
   BRIDGE-FACTS-004 for a *supported* plugin component/indexer/serializer
   registration and snapshot ordering contract. Do not invent generated
   type-table entries or assume a session queue excludes other writers.
3. Only when a marker-only source candidate has real supported signatures:
   freeze one bundled, default-off retail test packet for the PC agent.
   No executable EDGE-004 has been dispatched yet. No native inventory
   writes, personal saves, user game interaction or multiplayer tests.
4. Continue pure game mechanics as a separate lane; do not serially block
   simulation progress on the unknown native registrations.

Cloud publishing and commit attribution: **2clanker2furious** only,
never pgardner-sensorops or any SensorOps identity. Preserve dirty local
worktrees, in-flight pins and historical results; no force-push/reset.
Game DLLs, proprietary decompilation, raw logs, saves, personal paths
and credentials do not enter this public repo or Actions artifacts.
DEV-002 authority/mutation, DEV-003 native save coupling, R00 and native
R01/R02 remain OPEN. No work continues automatically after this response.

### Research update — public save-listener precedent

Keen's public PrototypeEngineers template documents a plugin bootstrap and
client/server session discovery but no custom snapshot serializer. A separate
[SE2Online public source example](https://github.com/yellow5111/SE2Online/blob/master/Y51_SE2Online/Y51_SE2Online/SyncEngine/WorldSocial.cs)
uses a component implementing IWorldSessionSaveGameListener with OnGameSaving
and OnGameLoading to store an additional file *inside* the world-save container;
its assembly also supplies ModuleIndexedAttributes for the component. This is
an independently authored precedent, **not a verified signature or automatic
atomicity guarantee for our installed SE2 build**. A container file and the
inventory snapshot can still represent different moments. Next cloud work:
review the listener registration and timing under the exact retail contract,
then prepare a default-off marker-only device candidate without inventory writes.
No new edge run has been dispatched.
