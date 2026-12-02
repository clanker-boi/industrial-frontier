# Industrial Frontier development

## Resume and current evidence

Start with docs/STATUS.md; refresh live branches/PRs/issues and exact-SHA Actions.
Read DESIGN.md and ARCHITECTURE.md for product/boundaries. Repository evidence,
not an old temporary chat, is the source of truth. Record actual commits, tests,
failures, not-run checks and one concrete next task before ending each session.

EDGE-003 is completed/reviewed: seven cases at clean8a2f0de, preserved through
PRs #23/#22. Read docs/integration/EDGE-003-RESULT.md, not the archived blocked
07c0602 packet. BRIDGE-FACTS-004 has also returned: read
**docs/integration/BRIDGE-FACTS-004-RESULT.md**. It is STATIC cache evidence, not
runtime verification. Do not repeat either completed assignment or its earlier
five fact rows. No executable EDGE-004 packet has been dispatched.

PRs #25/#26/#27 are merged into main. The First Claim simulation is not
native gameplay. PR #27 adds detached world-scoped marker admission and strict
save codec with hosted tests, but no native save attachment or authorisation.

**Current cloud PR #28:** `chatgpt/dev003-save-listener-boundary` implements
synchronous, immutable project-only save capture; asynchronous named-file
port handling; and staged load with stale callback/session fencing and
fail-closed identity/restore barriers. It is a detached adapter/test seam:
no game listener is registered, no real game save is modified and
`CanCommitPayment`/`CanInstallInNativeSession` remain false. See
`docs/development/MARKER-NATIVE-LISTENER.md`.

The edge's new `IWorldSessionSaveGameListener` findings on issue #3
(comment 7361302328) establish static save/load callback ordering:
`OnGameSaving` starts AFTER entity/session capture and before its first
await; listener tasks are awaited before the container commit. Loading
starts BEFORE native session-component restoration, so async completion
is not an application barrier. Same native container is not proof of
writer exclusion. The edge is now assigned **BRIDGE-FACTS-005** on
issue #3 (comment 7361404670), with up to 24 targeted named types,
metadata research ONLY. No retail launch, build, source edits or native
inventory write is requested. Do not repeat accepted prior packets.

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
Local Codex/Claude can use their separately user-authorized project identity
(recorded Claude: PrestonGardner5081). That does not change cloud account policy.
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
runner. Preserve FOUR fresh-runner verifiers: legacy, frontier, recovery, claim.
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
