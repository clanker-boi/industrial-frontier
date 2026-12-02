# Industrial Frontier development

## Resume, ownership and delivery size

Start with [docs/STATUS.md](docs/STATUS.md), then refresh GitHub branches, PRs,
issues and exact-SHA CI. Read DESIGN.md and ARCHITECTURE.md for the product and
technical contract; the repository, not an old chat, is the source of truth.

**Cloud does the heavy lifting. PC agents do the installed-game last mile.**
ChatGPT owns design, implementation, known-API native source, automated tests,
build/diagnostic scripts, CI fixes, review and integration. Local agents provide
bounded installed-signature/semantics facts, retail compiles, prepared executions
and sanitized observations. Do not assign ordinary implementation or CI failures
to the gaming PC because a cloud sandbox lacks tools.

**December 2 user update: bigger coherent swings; device windows are scarce.**
Read [WORKFLOW](docs/development/WORKFLOW.md) and
[DEVICE-WINDOWS](docs/development/DEVICE-WINDOWS.md). Keep reviewable commits but
build whole useful feature slices between device sessions. Batch independent
native questions into one version-pinned candidate and one report. Pure gameplay,
state validation and recovery tests must not wait for unrelated native acceptance.
A release gate is not a ban on implementing later engine-independent mechanics.

**EDGE-003 is completed and reviewed**, with all seven cases reported passing at
clean 8a2f0de after user-authorized launcher fixes. PRs #23/#22 are integrated on
main. Read [the result](docs/integration/EDGE-003-RESULT.md), not the archived
07c0602 packet, for actual evidence. Do not rerun completed cases or rediscover the
five returned API fact rows just because source was merged or notes changed.
PR #24 follows up on headless file-publication failures; native source is untouched.
The next native direction is [ADR-005](docs/architecture/ADR-005-CHECKPOINT-COUPLING.md).
No executable EDGE-004 packet is dispatched yet. Check STATUS and live PR state.

## Account and concurrency safety

Cloud GitHub publisher and commit attribution MUST be `2clanker2furious`, NEVER
`pgardner-sensorops` or another SensorOps/work identity. Recheck before writes.
Local Codex/Claude may use their separately user-authorized project identities
(the recorded Claude identity is PrestonGardner5081); this does not change ours.
Never request or commit tokens, passwords or private keys.

Inspect dirty worktrees before switching/pulling; do not reset, force-push or
overwrite concurrent agents. Use focused branches/PRs. At session end checkpoint
actual commits, test results, not-run checks, failures and next task in STATUS.
Preserve historical evidence rather than rewriting it as success for a new SHA.

## Build and test

Use the .NET 10 SDK selected by global.json. Core/adapter/native plugin target
net9.0; workbench/tests target net10.0. Read CONTRIBUTING.md, docs/releases/R00.md,
docs/integration/SE2.md and HOSTED-CI.md before integration changes.

Run scripts/Test-Headless.ps1 -Publish (optionally -DotNet <isolated executable>).
Run the tests/scripts suites: Test-DevelopmentScripts, Test-WorkbenchPackage,
Test-LifecycleEvidence, Test-CleanShutdownEvidence, Test-PlaytestPolicy,
Test-DeviceBatch, Test-SaveGuard and Test-PreparedBuild. Hosted CI covers
PowerShell 7 on Windows/Linux and PowerShell 5.1 on Windows. No retail game or
self-hosted runner is needed.

Fresh hosted consumers execute the downloaded workbench without source checkout
or rebuilding. Preserve all three verifiers (legacy, two-market and recovery),
the explicit runtime allowlist, and exact revision metadata. Never ship proprietary
references, PDBs or contract-test binaries. The --frontier/--recovery modes are
simulated gameplay/failure tools, not physical-game acceptance. File-publication
retries must not become retries of unknown inventory or domain operations.

## Device execution

Test-DeviceWindow.ps1 is opt-in. Default invocation prints a plan, not a launch.
A run requires an approved exact SHA and clean worktree; resume is tied to source,
plan and game/environment fingerprints. Passed/Failed cases are not repeated.
Blocked/Deferred cases can resume. Failures skip only their descendants when the
controller proves safe cleanup; isolation/ownership/unknown failures abort globally.
Compile once and reuse only hash-verified project DLLs. The v2 profile includes
disposable Save/reload and a second-process copied-save load; no inventory writes.
Admission budgeting is not a hard process kill timer or an execution-time promise.

Use existing Find-SE2/Get-SE2Environment/Build-SE2 helpers and physical paths
without links/junctions. Native Playtest is separate from normal distribution.
Do not close, focus, drive, inject into or alter the user's running game or saves.
No routine AllowExistingInstances. No persistent Steam/PATH changes, new tool
installs or self-hosted runner unless explicitly authorized for that purpose.
The user-authorized portable PS7.7.0 installation used by EDGE-003 is existing
local tooling, not permission to install further tools in future sessions.

Use the existing official toolkit/indexer as a lead; confirm actual signatures
against installed assemblies. Do not modify toolkit registrations or source as
a side effect. Raw decompilation remains local. Group remaining registration/
snapshot/caller questions instead of asking for one PC visit per unknown API.

## Boundaries and claims

Core has no VRAGE, reflection hooks, native UI/networking, game-thread access or
wall-clock dependency. Game-specific code stays in the native adapter/playtest.
Engine-queue dispatch is not server-scene synchronization; synchronization is not
ownership or write authority. Coordinate/native handles and save slot names are
not persistent world/asset IDs. Unknown permissions disable physical mutation,
not pure simulation development.

The inspected native inventory surface has no demonstrated durable operation
witness matching the fake recovery port. Do not wire that port to retail mutation
without a verified replacement contract. A sidecar journal or equal quantities
cannot prove which physical operation ran. Project checkpoint coupling and trusted
command admission remain unimplemented proof obligations in ADR-005.

Record real source/build/runtime identities and observed process/lifecycle data.
Normal disposal can lack a Terminate log line; use actual process exit plus final
disposal evidence. Synthetic tests do not certify retail ABI, gameplay or authority.
A failed refusal is not a pass because process exit was zero. R00 remains incomplete.

No game DLLs, raw decompiled bodies, credentials, personal paths, personal saves
or raw logs in GitHub, CI artifacts or caches. Keep them in ignored .local/ or
artifacts/ and publish reviewed path-free summaries only. Temporary chat is not
project memory, and work does not continue automatically after a response.
