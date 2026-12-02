# Industrial Frontier - First Claim and bridge preflight checkpoint

December 2, 2026. Authored on PR #26 / chatgpt/bridge-transfer-preflight; use main
after merge. Refresh live heads/PRs and exact-SHA CI. Start with AGENTS.md.
Temporary chat is not memory; the PR #26 session-closeout comment records final
integration and its exact CI run. Do not infer a new-head pass from component runs.

## Integrated baseline and gameplay

PR #24 was on main at167bc4b, post-merge run46975335466 passed. PRs #18/#20/#22/#23
are already integrated. #16/#17/#19/#21 remain superseded historical branches.
EDGE-003 all seven cases stay tied to clean8a2f0de/game4.0.0.3169/Steam26536832;
read integration/EDGE-003-RESULT.md. Do not rerun successful native cases for these
cloud-only changes. The original PC disk symptom remains unconfirmed; #24 tests
modeled known failures without claiming its exact cause reproduced.

**PR #25 is merged as b96ac3fe849a78fb361dc5c090f3fcf5aa71a959.** Complete source
43add3d passed all four jobs46980161644; Windows TRX162 core (27 new claim cases)
plus94 contracts, zero failed. Markdown head301507d separately passed46981192317.
Post-merge main CI is separate; check its live result rather than assuming it.

--claims / --claims-demo now provides an authored simulated R02 loop: survey a
richer finite ridge, fund a claim early, negotiate extraction access from a funded
rival, or use a slower public field; mine/haul/sell through the existing markets.
Meridian spends finite inputs, advances on the shared simulation clock and never
replenishes/escalates with player wealth. Finite deposits, construction/consumption
sinks, conserved credits, explicit costs/progress and full-intent command replay
survive strict separate-format saves. Existing modes/formats remain intact.

Read mechanics/TERR-001-PREVIEW.md. Four fresh-runner downloaded-package verifiers
cover old modes plus three claim routes, cross-process rival progress and claim/
access/sale replay, exhaustion, invalid commands and rejected loads preserving live
state. Core also checks a500-command seeded mixed/reload run. This is playable
headless gameplay, not native mining/beacons/ownership or full faction AI.

## New edge evidence accepted, not re-dispatched

[BRIDGE-FACTS-004](https://github.com/clanker-boi/industrial-frontier/issues/2#issuecomment-7359924195)
returned twelve-type cached metadata inspection, with all nine installed reference
hashes reportedly matching EDGE-003. It was not runtime-tested. Read
**integration/BRIDGE-FACTS-004-RESULT.md** for the provenance and exact limitations.
The original packet is archived; development/BRIDGE-FACTS-004.md and EDGE-HANDOFF.md
now mark the assignment complete. No new PC execution or metadata task is added.

Key correction: allowPartial=false is NOT atomic. amount=null can move only what
fits; slot/non-stackable rejection can follow source removal with return0 and no
visible rollback. FixedPoint conversion must be exact. Several thread/permission
assertions are not enforcement. Synchronous capture/call bodies do not rule out
other jobs or establish a common checkpoint boundary.

LocalIdentity is a single-player host lead, not remote/dedicated authentication.
Composition/snapshot/type discovery shapes are useful but plugin OB wire type,
metadata-indexer discovery, NetworkStory scanning/caller provenance and actual
save/DCS job exclusion remain unproven. No invented registration is committed.

## PR #26 cloud implementation and verification

Standalone executable **e2386c96c5ad2b2186e07a5364a6c8215d829b3e** passed all four
jobs **46980579503**. Downloaded Windows TRX:135 core +115 contract tests (21 new
TransferPreflight cases), zero failed. This standalone run predates the integrated
First Claim tree; check the current combined run and PR #26 closeout for final totals.

TransferPreflight is pure adapter policy: explicit representable amount; complete
current paired reads; source/destination access and filter; mass and a spare stack
slot; unknown/non-stackable refusal. Its result never enables native execution.
Post-call diagnostics quarantine zero-with-debit, partial/inconsistent/unknown
outcomes and stale readback. Even exact deltas never commit payment or permit retry.
The regression fixtures model the reported ordering without copying engine bodies.
Read development/TRANSFER-PREFLIGHT.md and the corrected ADR-005.

The combined branch preserves #25's gameplay/CI and #26's contracts/docs, including
the full actual native-source test coverage. No native Plugin/Playtest code or
launcher has changed. Both feature histories and local branches are preserved.

## Next concrete task

Cloud: resolve the remaining plugin marker-registration/snapshot contracts from
available primary toolkit material and the scoped returned evidence, then implement
one known-contract marker/denial proof with hosted regressions. Avoid fabricating
serializers/hop tables or re-asking completed questions. Prepare a single frozen
device candidate only after it is ready. No executable EDGE-004 has been dispatched.
Pure campaign tuning can proceed independently; do not block it on unknown writes.

DEV-001 is complete. DEV-002a read/fixed-save subchecks have reported evidence;
DEV-002 authority/mutation, DEV-003 project-state checkpoint coupling, R00 and native
R01/R02 remain open. DTOs and save invariants are not authentication, exact quantities
are not operation witnesses, and safe preflight is not an atomic transfer guarantee.

All cloud publishing/attribution uses **2clanker2furious**, never SensorOps. Preserve
dirty worktrees/in-flight pins/history; no reset/force-push, game interruption,
personal saves, new tool/settings changes or self-hosted PC runner. Keep game DLLs,
raw bodies/logs/indexes/saves and private paths out of repo/artifacts. The sandbox
has no dotnet/pwsh; results cited above are inspected Actions/TRX, not local builds.
Update actual evidence and next task before stopping; no background work follows.
