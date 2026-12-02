# Industrial Frontier development

Start with docs/STATUS.md and refresh current GitHub heads, PRs, issues and
exact-SHA Actions results. DESIGN.md is the product contract; ARCHITECTURE.md
sets the boundary. Read CONTRIBUTING.md, docs/releases/R00.md and integration
docs before changing integration behavior. The repository is project memory.

## Ownership and delivery size

ChatGPT owns design, implementation, known-API plugin code, automated tests,
scripts, CI diagnosis, review and integration. PC agents supply installed-game
facts, retail compilation and execution of a prepared version-pinned candidate.
The user has limited device windows and currently none: implement larger coherent
cloud bundles and batch native questions. A physical integration gate does NOT
block independent gameplay, persistence models or failure-injection tests.
This supersedes older one-question/DEV-001 task wording in historical documents.

No PC execution is requested by this save-guard branch. Do not launch based on
an old task packet. Prepare one coherent candidate after cloud review and hosted
checks, grouping compatible scenarios and preserving failure evidence. Unverified
write contexts stay disabled. No ordinary code/CI fixes are delegated to the PC.

## Identity and concurrent work

ChatGPT publisher AND commit attribution must be 2clanker2furious, NEVER
pgardner-sensorops or another SensorOps/work identity. Verify authentication before
writes. Local agents use their separately authorized project identities; that
does not change the cloud account. Never request/commit tokens or private keys.

Preserve local checkouts/branches. Inspect working state before pulls/switches;
no resets, force pushes or overwrites of another agent. Use separate focused PRs.
Do not merge the old save probe over the newer targeted-read and batch branches.
Update STATUS and relevant PRs before ending: actual commits, tests/results,
failures, not-run checks and one concrete next task. No background-work promises.

## Testing and distribution

Use the .NET 10 SDK selected by global.json. Core/adapter/native code target
net9.0; workbench/tests net10.0. scripts/Test-Headless.ps1 -Publish runs builds,
tests and published smoke execution. CI keeps hosted Windows/Linux and fresh
artifact-consumer jobs; never attach the personal gaming PC as a public runner.

Run tests/scripts/Test-DevelopmentScripts.ps1, Test-WorkbenchPackage.ps1,
Test-LifecycleEvidence.ps1, Test-CleanShutdownEvidence.ps1, Test-PlaytestPolicy.ps1
and Test-SaveGuard.ps1 on this branch. The save guard workflow covers PS7
Windows/Linux and Windows PS5.1. Contract tests compile actual original project
source against hand-written doubles; no such binary is deployable into SE2.
Do not claim retail ABI, authority or gameplay from a hosted pass.

Runtime-only package allowlists remain enforced. No game DLLs, PDBs, raw
source decompilation, private paths/saves, raw logs or credentials in GitHub or
public artifacts. Keep investigation output in ignored .local/ or artifacts/.

## Native constraints

Use the existing Find-SE2/Get-SE2Environment/Build-SE2 helpers. Stage only project
DLLs outside the installation, using physical paths without links/junctions.
Never focus, close, inject into or alter the user's running game or saves.
No routine AllowExistingInstances, persistent Steam/PATH changes or tool installs.
Hidden mode alone is not isolation. Stop when ownership/cleanup cannot be proven.

DisposableSave is test-only. Read docs/integration/DISPOSABLE-SAVE-GUARDS.md.
Never fabricate acceptance seals, reuse an unaccepted source run, follow source
links or silently substitute another fixture. Old reports remain tied to their
exact revisions; changed source needs new evidence in the later grouped window.

Core has no engine, native UI, networking, filesystem or wall-clock dependency.
An engine update callback is not server-scene synchronization, and synchronization
is not permission. Positional keys and runtime handles are not durable IDs.
DEV-001 is complete from earlier evidence; DEV-002/R00/physical R01 are not.
