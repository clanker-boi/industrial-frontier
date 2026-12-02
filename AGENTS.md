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
local work already in flight. Current task: docs/development/LAST-MILE-DEV001.md.
This supersedes broader assignments in the original handoff and older notes.

## Resume and account safety

Start with [docs/STATUS.md](docs/STATUS.md): active branches/PRs, observed results,
blockers, ownership of ongoing work and the next concrete task. Refresh GitHub
state and inspect the local working tree; a chat handoff is only a snapshot.
Do not overwrite, reset or force-push another agent's work. Use a separate branch
and a focused PR when local Codex is working concurrently.

ChatGPT writes for this project must use the authorized collaborator
`2clanker2furious`, not `pgardner-sensorops` or another SensorOps/work identity.
Recheck the authenticated publisher and commit attribution before writes.
Local Codex may use the explicitly authorized project-owner identity. Never
request or commit tokens, passwords or SSH private keys to work around access.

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
Then run tests/scripts/Test-DevelopmentScripts.ps1,
tests/scripts/Test-WorkbenchPackage.ps1 and tests/scripts/Test-LifecycleEvidence.ps1.
On Windows check both PowerShell 5.1 and PowerShell 7 when available. CI checks
both shells on Windows and PowerShell 7 on Linux. No retail game is needed.
Keep GitHub-hosted Windows and Linux working; no self-hosted runner is required.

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
control or modify the user's existing game or saves. Hidden is not proof of
isolation; an unproven second-process guard is a blocker, not launch permission.

Obtain Keen's official PrototypeEngineers toolkit separately, outside this repo.
Read SETUP.md, setup/codex.md, prototype-engineers/SKILL.md, the API cookbook,
templates and compatibility guidance. Do not install Claude registrations.
Respect its installation confirmations unless the session already authorizes
the installation. Confirm signatures against installed assemblies with its
api-search.ps1 and ilspycmd. Cookbook examples and test doubles are leads, not
retail ABI evidence. The toolkit compatibility checker provides only rebuild
evidence here: this project does not vendor its SE2Core feature declarations.
Do not edit the toolkit clone.

## Boundaries and evidence

Core must not reference VRAGE, game entities, UI, networking or wall-clock time.
Keep game-specific code in IndustrialFrontier.SE2.Plugin and integration scripts.
Contract-test binaries contain fake game types and must never be deployed.
An engine update-queue callback does not establish server-scene DCS access.
Verify the installed synchronization API/hook before reading physical inventories.
DEV-002a starts after DEV-001 passes. Mutations remain gated on authority and
inventory semantics.

Record source revision, SDK, Steam build, assembly identities, compile outcome,
PID-specific ordered lifecycle events, loader evidence and observed shutdown.
Collect-SE2Diagnostics.ps1 accepts one explicit real-engine PID log. Review the
matching raw logs locally. Run Test-SE2LifecycleReport.ps1 on its sanitized JSON;
-RequireComplete makes missing/contradictory evidence fail. Even a complete log
sequence does not prove clean process exit, same-world reload, isolation, normal
launch without the plugin, or authority. Synthetic tests never close game issues.

No proprietary game DLLs, raw decompiled source, credentials, personal paths,
saves or raw game logs in commits, issue comments, Actions caches or artifacts.
Keep tools, downloads and investigation output under ignored .local/ or
artifacts/. Publish only reviewed, sanitized summaries. Keep launch options
temporary. Never mark R00 complete prematurely.
