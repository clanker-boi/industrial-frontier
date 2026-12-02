# Industrial Frontier - First Claim and reviewed bridge evidence

December 2, 2026. This checkpoint is authored on PR #26 / chatgpt/bridge-transfer-preflight;
use main after merge. Refresh current heads, PRs, issues and exact-SHA CI. Start with
AGENTS.md. Temporary chat is not project memory. The PR #26 closeout comment records
the final merge SHA and documentation/post-merge checks; do not assume those results.

## Verified combined implementation

**Executable 364202ac4389b321c3703226e32499834c681b8b passed all four jobs in
46982640889.** The inspected Windows TRX reports **162 core + 119 contract tests,
281 passed, zero failed or skipped**. This includes 27 campaign tests, 21 transfer
policy cases and four exact-arithmetic regressions. Windows/Linux builds and fresh
same-run package consumers passed; all four downloadable workbench modes were
verified without checkout/rebuild. Eight script suites retain PS7 Windows/Linux and
Windows PowerShell 5.1 coverage. This is hosted evidence, not a new retail game run.

PR #25 is already merged as b96ac3fe849a78fb361dc5c090f3fcf5aa71a959; its post-merge
push run 46981769920 passed. Complete campaign code 43add3d passed 46980161644,
and Markdown head 301507d passed 46981192317. PR #26 preserves that entire tree
and its history. Standalone preflight e2386c9 passed 46980579503 before integration;
that older run is not the basis for the combined 281-test result.

## Playable cloud-only progress

--claims / --claims-demo provides an authored simulated First Claim loop: survey a
richer finite ridge, fund a claim early, negotiate extraction access from a funded
rival, or use a slower public field; mine/haul/sell through the existing markets.
Meridian spends finite inputs, advances on the shared simulation clock and does not
replenish or scale pressure with player wealth. Deposits and budgets are finite;
construction and consumption are tracked sinks. Discovery, ownership, progress,
access and full-intent replay survive a separate bounded campaign save format.

Read mechanics/TERR-001-PREVIEW.md. Downloaded-package scenarios cover all three
routes, mid-race process restart, claim/access/sale replay, exhaustion, invalid
commands and rejected loads preserving live state. Core also checks a 500-command
seeded mixed/reload run. This is playable headless gameplay, not physical mining,
beacons, ownership or general faction AI. Existing modes and save formats remain.

## Accepted edge evidence

EDGE-003's seven native cases remain tied to clean 8a2f0de, game 4.0.0.3169 and
Steam 26536832. Read integration/EDGE-003-RESULT.md. PRs #18/#20/#22/#23/#24 are
already integrated; #16/#17/#19/#21 are superseded history, not work to merge again.
The original PC disk failure's exact cause remains unconfirmed; #24 tested modeled
publication failures rather than claiming to reproduce that machine's symptom.

[BRIDGE-FACTS-004](https://github.com/clanker-boi/industrial-frontier/issues/2#issuecomment-7359924195)
was posted at 2026-12-02T21:53:16Z. It reports twelve-type cached inspection and
matching installed hashes for all nine EDGE-003 references. **No runtime execution
was performed for that report.** Read integration/BRIDGE-FACTS-004-RESULT.md for
provenance, useful signatures and exact stopping points. The original packet is
archived; development/BRIDGE-FACTS-004.md and EDGE-HANDOFF.md mark it complete.
Do not re-request that packet or repeat successful EDGE-003 cases for cloud changes.

Important correction: allowPartial=false is not an atomicity guarantee. Omitted
amounts can move only what fits; slot/non-stackable refusal can follow source removal
and return zero without visible rollback. Several thread/permission assertions are
not enforcement. Synchronous capture/call bodies do not exclude unrelated jobs.

LocalIdentity is a single-player host lead, not remote/dedicated authentication.
Session composition and snapshot discovery shapes are useful, but plugin OB wire
registration, metadata-indexer discovery, NetworkStory scanning/caller provenance
and save/DCS exclusion from parallel writers remain unproven. No registration or
serializer implementation is invented from those gaps.

## Implemented bridge policy, not an executor

TransferPreflight reviews detached paired observations: explicit exact amount,
quantity quantum/unit mass, matching current read stamps, separate source and
destination permissions, item filter, source stock, destination mass and a spare
stack slot. Unknown facts and non-stackables refuse. NativeExecutionEnabled stays
false. No Execute/Apply method or native reference was added.

Post-call diagnostics quarantine debit-with-zero, partial/inconsistent/unknown
outcomes and stale readback. Even exact deltas never authorize payment or retry.
Source review found a second numerical trap: multiplying and dividing back can
both round, and tiny quantities can disappear when subtracted from a larger balance.
ExactTransferArithmetic now compares integer decimal coefficients/scales for mass
products and all balance deltas. Four regressions verify those failures, a valid
fractional transfer and destination quantity bounds. No silent rounding is accepted.
Read development/TRANSFER-PREFLIGHT.md and the corrected ADR-005.

## Next concrete task and boundaries

Cloud owns the next marker/denial proof: resolve the remaining registration and
snapshot contracts from primary toolkit material and the returned scoped evidence,
then implement only supported signatures with hosted regressions. Do not fabricate
wire serializers/hop tables or re-ask completed questions. Freeze one grouped native
candidate only when ready. No executable EDGE-004 or additional PC assignment has
been dispatched. Pure campaign tuning can proceed independently of native writes.

DEV-001 is complete; DEV-002a read/fixed-save subchecks have reported evidence.
DEV-002 authority/mutation, DEV-003 checkpoint-coupled project state, R00 and native
R01/R02 remain open. DTOs/structural saves are not authentication, matching quantities
are not operation witnesses, and preflight is not an atomic transfer guarantee.

Cloud publisher and attribution: **2clanker2furious**, never SensorOps. Preserve
local worktrees, pins, histories and the user's game. No reset/force-push, personal
save changes, new tools/settings or self-hosted PC runner. Keep game DLLs, raw
bodies/logs/indexes/saves and private paths out of public sources/artifacts. This
sandbox has no dotnet/pwsh; results above were inspected in Actions/TRX, not built
locally. Update actual evidence and the next task before ending a session.
