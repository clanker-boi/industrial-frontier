# Industrial Frontier development

## Cloud-first ownership - user decision

Read [docs/development/WORKFLOW.md](docs/development/WORKFLOW.md). ChatGPT owns
design, implementation, original plugin source where signatures are known,
automated tests, build/diagnostic scripts, hosted CI fixes, review and release
preparation. Local agents are for the last mile requiring the installed SE2
copy or hardware: targeted API probes, native compilation, isolated execution,
playtests and sanitized evidence. Do not delegate ordinary code, CI failures,
broad research or entire mechanics to the gaming PC. Missing tools in a chat
sandbox are addressed through hosted CI, not a broad local assignment.

Provide local agents an exact revision, one question, commands/fixture, allowed
effects, stop conditions and required evidence. Return implementation blockers
to ChatGPT; allow only narrow compatibility fixes needed for the probe. Preserve
local work already in flight. Read docs/STATUS.md for the active task and exact
revision; it links the current packet (LM-002R at this checkpoint), not the old
completed DEV-001 task. Do not repeat a failed packet without a reviewed source
change. This supersedes broader assignments in the original handoff/older notes.

## Resume and account safety

Start with [docs/STATUS.md](docs/STATUS.md): active branches/PRs, observed results,
blockers, ownership of ongoing work and the next concrete task. Refresh GitHub
state and inspect the local working tree; a chat handoff is only a snapshot.
Do not overwrite, reset or force-push another agent's work. Use a separate branch
and a focused PR when local agents are working concurrently.

ChatGPT writes for this project must use the authorized collaborator
`2clanker2furious`, not `pgardner-sensorops` or another SensorOps/work identity.
Recheck the authenticated publisher and commit attribution before writes.
Local Codex may use the explicitly authorized project-owner identity. The local
checkpoint records the user's authorization for local Claude Code to publish as
`PrestonGardner5081` using repo-local git config; that does not change ChatGPT's
account. Never request or commit tokens, passwords or SSH private keys.

Before ending a session or exhausting context, update docs/STATUS.md with actual
changes, PR/commit/run links, tests passed/failed/not run, remaining blockers and
one immediate next task. Keep durable decisions in repository docs, not only
chat. Record observed evidence, not intended outcomes or expected log messages.

Read DESIGN.md, ARCHITECTURE.md, CONTRIBUTING.md, docs/releases/R00.md,
docs/integration/SE2.md and docs/integration/HOSTED-CI.md before editing.
Preserve the design and release gates. R00 is incomplete until its actual
game acceptance evidence exists.

## Build and test

Use the stable .NET 10 SDK selected by global.json. Core, adapter and native
plugin target net9.0; workbench and tests target net10.0.

Run scripts/Test-Headless.ps1 -Publish. It restores, builds, runs both test
projects, runs the demo, publishes the workbench and executes the published DLL.
Pass -DotNet with an isolated SDK executable if needed; do not change PATH.
Run tests/scripts/Test-DevelopmentScripts.ps1, Test-WorkbenchPackage.ps1,
Test-LifecycleEvidence.ps1, Test-CleanShutdownEvidence.ps1 and Test-PlaytestPolicy.ps1.
CI runs these on Windows/Linux PowerShell 7 and Windows PowerShell 5.1.
No retail game is needed. Keep hosted Windows/Linux; no self-hosted runner.

Run scripts/Verify-Workbench.ps1 -ArtifactDir artifacts/workbench with PowerShell
7 to exercise the published package's interactive commands and disk persistence.
CI also downloads the uploaded package on fresh Windows/Linux runners, with no
source checkout/rebuild, and checks its source revision. Both build-test and
verify-artifact jobs must pass. See docs/integration/WORKBENCH-ARTIFACT.md.
Distribute only the allowlisted runtime package, not raw publish output or PDBs.
These checks do not replace any retail integration or playable-release gate.

## Local game investigation

Use scripts/Find-SE2.ps1 for Steam discovery and scripts/Get-SE2Environment.ps1
for path-free build/runtime/assembly identities. Use scripts/Build-SE2.ps1 for
compilation and fresh staging. Stage only project-owned DLLs, outside the game.
Game and stage paths must be physical paths without links/junctions.
-Launch is explicit. Never kill a running game or change persistent Steam launch
options without authorization. Use disposable single-player saves. Do not focus,
control or modify the user's existing game or saves.

The separately compiled IndustrialFrontier.SE2.Playtest and Test-SE2Lifecycle.ps1
are opt-in retail test tools, not normal plugin distribution. Preserve their
existing guards. The local agent's successful report used NO pre-existing game
process; do not pass -AllowExistingInstances as a routine workaround. Hidden
mode alone is not isolation. Stop safely when a user's game is running.

Obtain Keen's official PrototypeEngineers toolkit separately, outside this repo.
Read its setup, API cookbook and compatibility guidance. Respect installation
confirmations unless already authorized. Do not alter the toolkit or install
new agent registrations as a side effect. Confirm signatures against installed
assemblies; examples and test doubles are not retail ABI evidence.

## Boundaries and evidence

Core must not reference VRAGE, game entities, UI, networking or wall-clock time.
Keep game-specific code in the native plugin/playtest projects and integration
scripts. Contract-test binaries contain fake types and must never be deployed.
An engine update-queue callback does not establish server-scene DCS access.
Verify the installed synchronization API/hook before reading physical inventories.
DEV-002a starts after DEV-001 passes. Mutations remain gated on authority and
inventory semantics.

Record source revision, SDK, Steam build, assembly identities, compile outcome,
PID-specific ordered lifecycle events, loader evidence and observed shutdown.
Review raw matching logs locally. Run Collect-SE2Diagnostics.ps1 then
Test-SE2LifecycleReport.ps1 on sanitized JSON; -RequireComplete makes missing or
contradictory evidence fail. Normal disposal may have NO Terminate/exit-code log
line; retain final engine-disposal markers plus separately observed process exit.
A complete log sequence never proves same-world persistence, menu/UI behavior,
isolation, ordinary launch without plugins, or authority. Do not close game
issues from synthetic tests. Refresh STATUS for the latest actual report.

No proprietary game DLLs, raw decompiled source, credentials, personal paths,
saves or raw game logs in commits, issue comments, Actions caches or artifacts.
Keep tools, downloads and investigation output under ignored .local/ or
artifacts/. Publish only reviewed, sanitized summaries. Keep launch options
temporary. Never mark R00 complete prematurely.
