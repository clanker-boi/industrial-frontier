# Industrial Frontier development

## Resume and current evidence

Local Codex currently fills the cloud implementation role. Coordinate quick
unit and contract runs with the local Claude test agent over LAN-mail at an
exact commit. Keep hosted Windows/Linux builds and downloaded-package checks
on integration PRs. The cloud role and handoff remain available when local
Codex tokens run out. See the latest entry in docs/STATUS.md for active work.

Start with docs/STATUS.md; refresh live branches/PRs/issues and exact-SHA Actions.
Read DESIGN.md and ARCHITECTURE.md for product/boundaries. Repository evidence,
not an old temporary chat, is the source of truth. Record actual commits, tests,
failures, not-run checks and one concrete next task before ending each session.

EDGE-003 is completed/reviewed: all seven retail read/save/copy cases at
clean 8a2f0de, preserved through merged PRs #23/#22. BRIDGE-FACTS-004,
005 and 006 are complete STATIC API investigations. See
docs/integration/EDGE-003-RESULT.md,
docs/integration/BRIDGE-FACTS-004-RESULT.md,
docs/integration/BRIDGE-FACTS-005-RESULT.md and
docs/integration/BRIDGE-FACTS-006-RESULT.md. Do not repeat those facts
or infer installed-game native marker acceptance from their signatures.

PRs #25-#28 are merged into main. Main base at start of PR #29 was
845bc4b1b495a42a195bc9ece76377f173ec07d5.
Engine-independent First Claim, markets, crash recovery, strict marker
admission, bounded same-container port and staged async load are tested.
They are NOT installed-game inventory writes, credits, ownership or
proven save-capture writer exclusion.

**Retired: cloud draft PR #29** (`chatgpt/dev003-retail-marker-listener`).
Its separate `IndustrialFrontier.SE2.MarkerPlaytest` plugin used a runtime
patching library. It was removed in R00. The library loads and patches, but
SE2's module blacklist flags it and the game then exits through the
crash-report path (EDGE-008, docs/integration/HARMONY-PROBE.md), so by policy,
pending Keen's answer, the project uses the patch-free session-component route (EDGE-012). Nothing
may build, reference or stage a patching library again; the negative guard
is `tests/scripts/Test-MarkerBuildPolicy.ps1`. See
docs/development/MARKER-RETAIL-PLAYTEST.md (history) and docs/STATUS.md.

**Active edge next step is EDGE-007: compile only, no game launch**
after exact-source hosted CI and the GitHub issue #3 dispatch. The
edge has already returned BRIDGE-FACTS-006; there is no active new
API reconnaissance packet. The earlier seven-case batch is COMPLETE.
A larger private-fixture runtime/save/copy window will be dispatched
only after compiler findings are reviewed and an integrated test runner
is ready. No personal saves, native inventory transfers, payment,
multiplayer or speculative compensation allowed.

## Ownership and delivery size

**Cloud does the heavy lifting; PC agents do the installed-game last mile.**
ChatGPT owns design, implementation, known-API native source, tests, build/diagnostic
scripts, CI debugging, review and integration. Local agents provide bounded API
facts, retail compiles and prescribed isolated observations. A missing SDK in the
chat sandbox is not a reason to delegate ordinary coding/CI to the gaming PC.
Follow explicit user-authorized exceptions without changing the default ownership.

**Device windows are scarce: build bigger coherent slices between them.** Keep
reviewable commits but freeze one integrated candidate and one aggregate return
packet. Independent pure gameplay, persistence models and recovery tests do not
wait for unrelated native acceptance. Native write gates remain gates, not a ban
on later engine-independent mechanics. Read docs/development/WORKFLOW.md and
DEVICE-WINDOWS.md. Never automatically rerun a failed case without new reviewed
source or an explicit diagnostic reason.

## Account and concurrency

Cloud publisher AND commit attribution MUST be **2clanker2furious**, NEVER
pgardner-sensorops or another SensorOps/work identity. Recheck before writes.
Local Codex/Claude can use their separately user-authorized project identity.
Local Claude now commits as the repo owner **clanker-boi**
(`340371965+clanker-boi@users.noreply.github.com`; set per worktree, recheck
before each commit). PrestonGardner5081 is historical only. That does not change
cloud account policy.
Never request/commit credentials, tokens, passwords or private keys.

Inspect dirty worktrees before switching/pulling. Never reset, force-push or
overwrite another agent. Preserve in-flight pins, branch histories and failed
reports. Use focused PRs; reconcile dependencies here rather than on the PC.
Check the exact tested tree/head before integration. Old green CI is not proof
for a changed head; new Markdown has separate CI but does not imply a game rerun.

## Builds and hosted verification

Use the .NET10 SDK in global.json. Core/adapter/native plugin target net9.0;
workbench/tests target net10.0. Read CONTRIBUTING.md, R00.md, SE2.md and HOSTED-CI.md.
Run scripts/Test-Headless.ps1 -Publish (optional -DotNet isolated executable).
Run tests/scripts Test-DevelopmentScripts, Test-WorkbenchPackage,
Test-LifecycleEvidence, Test-CleanShutdownEvidence, Test-PlaytestPolicy,
Test-DeviceBatch, Test-SaveGuard and Test-PreparedBuild.

Hosted Windows/Linux PS7 and Windows PS5.1 checks need no retail game or self-hosted
runner. Preserve FIVE fresh-runner verifiers: legacy, frontier, recovery, claim,
exchange (R01 E7).
They execute downloaded bytes without checkout/rebuild. Preserve strict runtime
allowlisting and source provenance; never ship PDBs, game DLLs or test assemblies.
Compile actual plugin/playtest sources against original doubles, but do not equate
that with ABI/engine proof. Adapter policy tests reference the actual SE2 assembly.

Claims and frontier use separate formats, not silent migrations of legacy saves.
File-publication retries must never become retries of uncertain trades/effects.
The workbench is not a retail save editor, network service or authoritative adapter.

## Native boundaries

Core has no VRAGE, reflection, wall clock, game threads, UI or networking. Native
code stays in the plugin/playtest boundary. Engine-queue dispatch is not server-
scene synchronization; a scene callback is not write authority or job exclusion.
Coordinates, save names and runtime handles are not durable world/asset IDs.

**allowPartial=false is NOT an atomicity guarantee.** The inspected path can debit
before a stack-limit rejection; amount=null can move only what fits. Use the
reviewed result and docs/development/TRANSFER-PREFLIGHT.md. Unknown exact quantum,
mass, stack rules, filter, permission or synchronization must not authorize writes.
Non-stackables remain unsupported by the new policy. Read-stamp equality is only
diagnostic correlation, not an engine revision/reservation or authentication.

Even an exact observed delta is NOT a durable operation witness. The detached
policy exposes no native execution/payment commit/automatic retry. Do not connect
fake RecoveryLab witnesses to native mutation. Project object-builder/indexer
registration, trusted command entry and snapshot/job ordering remain unproved in
ADR-005. LocalIdentity is a single-player lead, not a dedicated/remote identity
solution. Native account/receipt state must join a proven coherent checkpoint.

## Device execution and privacy

Test-DeviceWindow is opt-in; its default prints a plan. Run needs an approved exact
SHA, clean worktree and stable source/game/runtime fingerprints. Passed/Failed
cases are not repeated; Blocked/Deferred may resume. InProgress/Aborted requires
review. Safe functional failure blocks descendants only; unknown/isolation failure
aborts globally. Compile once, reuse hash-verified project DLLs only, and keep
private staging/appData/owned-process tracking. Admission budget is not a hard timer.

Use existing discovery/build/diagnostic tools and physical paths without links.
Never close/focus/drive/inject into the user's running game or alter personal saves.
No AllowExistingInstances workaround, persistent Steam/PATH changes, new installs
or public-repo self-hosted PC runner without explicit authorization. The previously
approved portable PS7.7.0 is existing tooling, not permission for future installations.
Toolkit examples are leads: verify actual contracts and avoid changing its registrations.

Publish only reviewed sanitized evidence. Game DLLs, raw decompiled bodies/indexes,
raw logs, personal paths and saves remain local/ignored; never commit or upload them.
A clean exit is not a passed assertion. Synthetic passes do not close authority,
persistence or physical gameplay gates. R00/DEV-002/DEV-003 and native R01/R02 are
still open. No work continues automatically after the chat response.

**Exception, reference stubs (owner-approved, lan-mail REF
20261204-2331-industrial-frontier-the-install-plan-is, 0012 and 0014).** Reference
stubs (metadata only: public API, no IL bodies, no resources, no field data) of
the game assemblies the plugin compiles against may exist ONLY in the owner's
PRIVATE stub repo. Agents may run scripts/Publish-RefStubs.ps1 (including the push)
with the owner's go-ahead for each game update, as the clanker-boi account; its
output stays in the git-ignored .local/. The script keeps these checks live: the
stub repo must be PRIVATE (checked), stubs are metadata-only (checked), and stub
tags are immutable. The owner removed the old rule (only the owner pushes; agents
only -WhatIf or -Verify) in signed lan-mail REF
20261209-0321-if-steam-updated-se2-to-4-1-1-84-today-b, message 0004. Only .github/workflows/release.yml fetches them, after
"release" environment approval (owner as required reviewer), with a read-only SSH
deploy key whose private half exists only as the "release" environment secret
SE2_REF_STUBS_DEPLOY_KEY (set up by the lead as clanker-boi; v* tags are limited to
repo admins by a tag ruleset; collaborators stay at write). Raw game DLLs stay forbidden everywhere off the
owner's PC. Stubs stay forbidden in this repo, artifacts, caches, logs, releases,
mail and chat. See docs/integration/HOSTED-CI.md and
docs/releases/OWNER-SETUP-RELEASE-CI.md.
