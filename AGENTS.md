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

The active combined candidate is PR #22 / chatgpt/r00-device-candidate. Read
docs/development/EDGE-HANDOFF.md for the pinned code SHA, hosted evidence and
seven-case device packet. It incorporates #16/#21 save guards and #17/#19 read/
batch work with their histories; do not merge the old branches over it. #18 and
#20 are already on main as simulated gameplay/recovery tools. Check current
STATUS/CI and retain any in-flight local results. Never repeat a failed test
without reviewed source or an explicit diagnostic reason.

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
PowerShell 7 on Windows/Linux and PowerShell 5.1 on Windows. No retail game or self-hosted runner is needed.

Fresh hosted consumers execute the downloaded workbench without source checkout
or rebuilding. Preserve those checks and the explicit runtime allowlist. Never
ship proprietary references, PDBs or contract-test binaries. PR #18 adds a
separate --frontier mode and verifier without reinterpreting legacy R00 saves.
Do not confuse a headless gameplay preview with a physical-game acceptance pass.

## Device execution

Test-DeviceWindow.ps1 is opt-in. Default invocation prints a plan, not a launch.
A run requires an approved exact SHA and clean worktree; resume is tied to source,
plan and game/environment fingerprints. Passed/Failed cases are not repeated.
Blocked/Deferred cases can resume. Failures skip only their descendants when the
controller proves safe cleanup; isolation/ownership/unknown failures abort globally.
Compile once and reuse only hash-verified project DLLs. The v2 profile includes
disposable Save/reload and a second-process copied-save load; no inventory writes.
Admission budgeting is not a hard process kill timer or an execution-time promise.

Use the existing Find-SE2/Get-SE2Environment/Build-SE2 helpers and physical paths
without links/junctions. Native Playtest is separate from normal distribution.
Do not close, focus, drive, inject into or alter the user's running game or saves.
No routine AllowExistingInstances. No persistent Steam/PATH changes, new tool
installs or self-hosted runner unless explicitly authorized for that purpose.

Use the existing official toolkit/indexer as a lead; confirm actual signatures
against installed assemblies. Do not modify toolkit registrations or source as
a side effect. Raw decompilation remains local. Batch the bounded bridge fact
questions in DEVICE-WINDOWS rather than requesting one PC visit per unknown API.

## Boundaries and claims

Core has no VRAGE, reflection hooks, native UI/networking, game-thread access or
wall-clock dependency. Game-specific code stays in the native adapter/playtest.
Engine-queue dispatch is not server-scene synchronization; synchronization is not
ownership or write authority. Coordinate/native handles are not persistent IDs.
Unknown permissions disable physical mutation, not pure simulation development.

Record real source/build/runtime identities and observed process/lifecycle data.
Normal disposal can lack a Terminate log line; use actual process exit plus final
disposal evidence. Synthetic tests do not certify retail ABI, gameplay or authority.
A failed refusal is not a pass because process exit was zero. R00 remains incomplete.

No game DLLs, raw decompiled bodies, credentials, personal paths, personal saves
or raw logs in GitHub, CI artifacts or caches. Keep them in ignored .local/ or
artifacts/ and publish reviewed path-free summaries only. Temporary chat is not
project memory, and work does not continue automatically after a response.
