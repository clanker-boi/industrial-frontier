# Industrial Frontier - resume here

Last checkpoint: December 1, 2026 America/New_York (December 2 UTC).
This is a working checkpoint, not a substitute for current GitHub evidence.
The changes below are committed on PR #10/#11 and the DEV-002a branch, **not merged into main**.

## Local checkpoint - December 2 UTC: DEV-002a read-only storage inspection observed

Branch dev/r00-dev002a-storage-inspection (stacked on PR #10). No inventory
mutation, no Harmony, no save writes.

Verified in retail 4.0.0.3169 by decompiling (local only):
`Scene.MoveToDCS()` returns an awaiter whose `OnCompleted(Action)` enqueues on
that scene's own continuation queue. `Scene.DoSync` pumps the queue (via
`Scene.Tick`) on the thread the scene marks DCS-synchronized.
`Session.GetEntitiesOfType<T>` asserts that synchronization and matches the
exact registered type. `GameCoreScene.GameServer` is set from the server
builder in `TransitionToGame`.

`StorageInspector` uses that path on the GameServer session only. It
re-checks `IsCurrentThreadDCS()` and `IsUnloading`. It walks grids and blocks,
and finds each block's `InventoryComponent` by scanning components (`TryGet`
asserts for it). It reports:

- definition GUIDs
- grid world position, block grid coordinates and inventory slot
- exact `FixedPoint` amounts and mass
- `IsLootGenerated`

Commits:

- 0921901: inspector, snapshot model and plugin wiring.
- 442da1c, 55b3946, 7157acb, 475d053: harness options and checks.

The plugin runs the inspector once per GameServer session, after five stable
probes. 20 contract tests pass, including deferral, refusal off-thread,
unloading, exact quantities, order independence and a source denylist.

Isolated hidden runs at clean 475d053, all exit 0 with 0 warnings:

- **SurvivalNOFTUE cycle with exact key.** Both loads inspected on
  "In-Process Server Thread" and selected the same Crate100 at
  `grid[1052@8309,-10000,-276972]/-26,16,31`: RocketLauncherAmmo 1 (not loot),
  mass 88/1050. Identity and contents matched. That grid had streamed in only
  by the second attempt each load. The plugin's own inspection was skipped by
  the transition (logged as skipped, not as a failure).
- **PluginOnly (EmptyWorld).** The plugin's inspection completed: 0 grids.
- **Plain.** Clean.

Findings:

- EmptyWorld has no grids.
- SurvivalNOFTUE streams grids in for many seconds after load.
- Most content grids are re-placed on every fresh load, at different world
  positions, and encounter loot is re-rolled. So a name selector does not
  reproduce identity; only that fixed station crate did, across 5 loads in 3
  processes.
- One earlier SurvivalNOFTUE run hit vanilla render "material not assigned"
  errors and streaming asserts on exit, giving exit -1. That world is not
  always warning-free.

Not verified:

- Save/reload persistence of identifiers (candidate API:
  `SaveSessionComponent.ISaveShortcut.SaveGameImplementation`).
- Ownership.
- Multiplayer/dedicated authority.
- The Steam `-applaunch` route.

## Local checkpoint - December 2 UTC: DEV-001 complete (menu cycle + plugin-free launch)

Commit 63b5143 added the main-menu transition cycle (IGameApp.Disconnect with a
verified completion signal) and `-Mode Plain|PluginOnly` launches. At that
clean revision, all three isolated hidden runs passed with exit 0, zero
logged warnings and clean engine disposal:

- Cycle: load -> menu -> reload -> menu -> exit; 2/2 menu transitions
  completed; plugin attach/detach 2/2; plugin disposed.
- Plain: no plugins; EmptyWorld loaded; ordinary window close.
- PluginOnly: plugin attached and disposed.

Reproduction steps and the unsupported retail paths found are in
docs/integration/VALIDATION.md. The R00 DEV-001 box is checked, and the
evidence is on issue #1. Next: DEV-002a read-only storage inspection on a
branch stacked on #10.

## Local checkpoint - December 2 UTC: unattended lifecycle passed

Local Claude Code publishes as `PrestonGardner5081` per the user's explicit
instruction (collaborator with push access; repo-local git config only).
Never `pgardner-sensorops`.

Commits on dev/r00-environment-validation (PR #10):

- f463be2: Release builds emit no PDBs; Test-Headless.ps1 removes stale
  project PDBs. Fixes hosted run 46795714959, where the Linux-published Core
  PDB embedded the checkout path. Verify-Workbench.ps1/CI need no PDBs.
- 7e254e8: guarded unattended EmptyWorld lifecycle driver
  (src/IndustrialFrontier.SE2.Playtest, excluded from solution/CI) and
  scripts/Test-SE2Lifecycle.ps1. Codex's reported "build exit 1" was not a
  build failure (a trailing Get-Process for an absent PID set the exit code).

Local tests (Windows PowerShell 5.1; PowerShell 7 not installed): clean
Test-Headless.ps1 -Publish passed (10 core, 6 contract tests, demo, published
DLL; no PDB or checkout path in artifacts/workbench); Test-DevelopmentScripts
passed; retail driver compile 0 warnings/errors (Steam build 26536832,
assemblies 4.0.0.3169).

Unattended runs (hidden, isolated -appData, no other SE2 process running,
user authorized autonomous runs):

| Run | Result | Observed cause |
| --- | --- | --- |
| 1 (coordinator, 227d2744) | FAIL: full cycle completed, exit -1, plugin not disposed | Driver reload passed `PlayMission = false`, switching the content world to mission editing; vanilla logged a missing-localization warning ("Mode: Editing"). The Release DiagnosticReporter throws on any logged warning inside VRageCore.Dispose, which runs before GameApp disposes plugins, then restarted the game as a crash-report sender (`-forceEnableCrashReporting`, no -appData; it found no report and exited -1). Not a Steam relaunch. |
| 2 (d7c9e42f) | Script FAIL, game clean | After leaving PlayMission unset and adding `-forceDisableCrashReporting`: exit 0, plugin disposed, no warnings. The script wrongly required a "Terminating with exit code" line, which only the Terminate path logs. |
| 3 (06484743), dirty tree | PASS | Same as run 4. |
| 4 (25ce3f1a), clean 7e254e8 | **PASS** | Owned PID only; exit 0; runtime .NET 9.0.22; no Steam init failure/relaunch, report sender or foreign process; plugin and driver disposed. |

Run 4 ordered events (UTC 2026-12-02): plugin constructed 02:57:08.388,
engine callback/simulation 02:57:11.08, client+server attached 02:57:22.486,
detached 02:57:28.381, reattached 02:57:33.436, detached 02:57:39.379, driver
exit request 02:57:43.563, driver disposed 02:57:44.427, plugin disposed
02:57:44.428; engine logged its final disposal line. Counts: attach/detach
2/2 each for client and server, disposed 1, dispatch/probe failures 0.
Project DLL SHA-256 prefixes: Plugin 73CA92EB5741, Core 3300331657BA,
Playtest 00CA3377DC14.

Still not verified: menu/UI state between loads, an ordinary launch without
the plugin, authority and inventory. DEV-001's lifecycle portion now has
real-engine evidence; review issue #1's remaining criteria before closing.
Vanilla note: the user's own ordinary session also ended through the
FirstLogMessageException report path, so warning-triggered exit reports are
not caused by this project.

Next task: confirm PR #10 CI for these commits, then verify an ordinary
launch without the plugin and decide whether DEV-001 can close. Rerun with
`scripts/Test-SE2Lifecycle.ps1 -DotNet .local/dotnet/dotnet.exe -Run -TimeoutSeconds 300`.

## Local Codex checkpoint - retail investigation

This section supersedes the older local-machine snapshot below. The user asked
local Codex to pull/check the other instance's handoff work. The active local
branch dev/r00-environment-validation was fast-forwarded to PR #11 revision
8562619f0ce541020cf59f4ccb3ca12a2eb71e5c without conflicts or loss of uncommitted
SE2 work. Main was not changed. Check PR #10's latest head for this checkpoint;
do not assume the old 05e2296 revision contains the follow-ups described here.

**Current user constraint:** the user is playing the existing uninstrumented
SE2 instance. Do not close, inject into, focus, drive its UI, change its settings,
or touch its world/saves. The user wants autonomous testing without their manual
participation. Use a separately guarded disposable test process if isolation
is established; do not repeat requests to stop their game.

Verified locally:

- Installed isolated .NET SDK 10.0.404 and ilspycmd 11.2.0.10050 under ignored
  .local, with the user's explicit authorization and no persistent PATH change.
  SDK archive SHA-512 matched Microsoft's release metadata.
- Cloned/registered official PrototypeEngineers toolkit, revision
  9e4e2e6eb0d201af6005e3082f12616e8042ac13; no Claude registrations.
- Retail SE2 installed: Steam build 26536832, executable and all eight native
  references version 4.0.0.3169, runtime configuration net9.0.
- Native plugin compiled against those actual retail assemblies: zero warnings
  and errors. Staging contains only the project plugin and Core DLL.
- Actual ILSpy API index and lifecycle signatures verified, including loader
  construction/dependency/disposal behavior, engine queue, core scene entity
  list, default-tag lookup and OwnedSession. No proprietary source was published.
- Headless restore/build, 10 simulation tests, 6 source-contract tests, demo,
  published DLL execution and synthetic script checks passed locally.
  First PR #10 hosted run 46792234822 also passed Windows/Linux.
- Downloaded the baseline Windows workbench package and ran its actual DLL.
  PR #11's stronger downloaded-package checks and four-job CI were pulled intact.

Observed runtime limitation:

- Instrumented engine PID 17012 constructed the plugin at UTC 02:13:02 and
  reached its engine callback/shared simulation at 02:13:04 under .NET 9.0.7.
- Steam initialization then failed ("No appID found"); SE2 restarted through
  Steam, dropping the plugin arguments. The visible game is uninstrumented.
  Steam-launched engine PID 28596 reports .NET 9.0.22.
- No instrumented world attachment, detachment, reload or clean disposal has
  been observed. Exit code 0 on the Steam restart is NOT a passing lifecycle
  test. DEV-001 remains open; DEV-002a has not started; R00 remains incomplete.

Follow-up implementation in this checkpoint:

- Fixed native-DLL filtering in API indexing; retail VRage.KytheraV2.Native.dll
  has no managed metadata. Added a synthetic regression.
- Added explicit isolated ILSpy support, Steam client discovery and Steam-based
  normal launch. Direct EXE launch is known to lose plugin arguments here.
- Fixed game/stage junction containment checks and missing USERPROFILE handling.
- Added source revision/dirty status and path mapping: Core.dll previously
  embedded the checkout path. Published artifact privacy checks now pass.
- Strengthened diagnostics: pair the exact plugin/game PID and timestamp
  interval, retain Steam-relaunch evidence, and export no raw logs or paths.

**Current next task:** finish researching/implementing an opt-in unattended
EmptyWorld lifecycle driver. Verified CLI leads are -allowMultiple, -appData,
-hiddenWindow, -nosplash and -startContent:EmptyWorld. Verified IGameApp APIs
provide LoadGameAsync, Unload and ExitGame. Hidden mode avoids identified focus
paths and custom appData redirects normal user/Temp roots, but native Steam
relaunch behavior and complete multi-process isolation remain unproven.
Do not launch a second process until the guard and failure behavior are checked.
Keep runtime-only controller/source output in ignored .local or artifacts.

Installed tools, assembly indexes/decompilation, build reports and local backup
snapshots are in ignored .local/ and artifacts/. Do not upload their raw contents.
No self-hosted runner or inventory mutations were introduced. Recheck the
authorized GitHub publisher before writes; local Codex last verified the
explicitly authorized project-owner login clanker-boi.

## Start here in a new chat or agent session

1. Read AGENTS.md and this file on `chatgpt/r00-artifact-verification` / [PR #11](https://github.com/clanker-boi/industrial-frontier/pull/11) until that work is merged. Do not assume main already contains these notes.
2. Refresh branches, PRs #10/#11, recent commits, issues #1-#3/#9 and Actions for the exact relevant SHA. Inspect the local working tree before pulling or switching branches.
3. Read DESIGN.md and ARCHITECTURE.md for the product/technical contract; docs/releases/R00.md for the current acceptance gates.
4. Read docs/integration/VALIDATION.md for local Codex's investigation and exact next manual playtest; SE2.md and HOSTED-CI.md in the same directory explain the integration/CI boundaries.
5. Coordinate overlapping work through PRs. Never reset, force-push or overwrite another agent's uncommitted work.

## Working agreements

- Target game is **Space Engineers 2**, not SE1. Develop small demonstrable increments. Current release is R00 integration workbench; R01 is not playable in-game.
- Use GitHub-hosted Windows/Linux automation. Local Codex on the owner's Windows PC handles installed-game investigation and on-demand playtests. Do not attach that PC as an unrestricted public-repository self-hosted runner.
- This conversation is temporary. Preserve decisions, active branches, actual test evidence, blockers and next actions in the repository, not only in chat.
- ChatGPT's authorized GitHub publisher is `2clanker2furious`, a collaborator on `clanker-boi/industrial-frontier`. Never use `pgardner-sensorops` or another SensorOps/work identity. Check both authenticated publisher and commit attribution before writes. Local Codex may use the explicitly authorized project-owner account. Local Claude Code publishes as `PrestonGardner5081` per the user's instruction.
- No game assemblies, raw decompilation, credentials, private paths, personal saves or raw game logs in GitHub. Publish reviewed, sanitized evidence only.

## Branches and division of work

| Branch / PR | Last inspected revision | Scope |
| --- | --- | --- |
| main | 2c39d56ce115eefe45d85fa6ac337b4fcc472727 | Original headless core/workbench and experimental lifecycle source |
| dev/r00-environment-validation / [#10](https://github.com/clanker-boi/industrial-frontier/pull/10) | 05e2296eaaf0ae242a6f3da981bcf9e3dcffa683 | Local Codex: discovery, staging, diagnostics, script checks and retail investigation; draft PR |
| chatgpt/r00-artifact-verification / [#11](https://github.com/clanker-boi/industrial-frontier/pull/11) | Tested implementation: 21bdc76840e74b8ca324871de98e125bd3b2bfd2; subsequent checkpoint edits are documentation-only | ChatGPT: durable handoff and downloaded-package regression verification |

PR #11 is stacked on #10 and currently targets `dev/r00-environment-validation`,
not main. Neither PR was merged in this session. A coordination comment was
posted on #10; no writes were made to Codex's branch or main. After #10 merges,
reassess/retarget #11 onto main, preserve any intervening changes, and rerun CI.
Do not merge into an active local working branch without coordinating.

## Implemented in this session

- Added this living checkpoint and linked it prominently from README and AGENTS. AGENTS now records account isolation, concurrency safety and mandatory session closeout notes.
- Added `scripts/Verify-Workbench.ps1`, a PowerShell 7 black-box verifier for a published workbench. It uses private temporary saves, subprocess timeouts and an explicit executable path; it never touches SE2.
- Added `docs/integration/WORKBENCH-ARTIFACT.md`; packages now include those instructions, the verifier and source/run metadata in `build-info.json`.
- Extended CI with fresh Windows/Linux jobs that download the package from the same workflow run and execute it **without source checkout or restore/build/publish**. Preserved #10's headless and synthetic script checks, including Windows PowerShell 5.1.
- Pinned the existing baseline-tested action revisions plus download-artifact, and disabled persisted checkout credentials. No self-hosted runner, security-setting changes or game references were introduced.

Implementation commit: [f86f27a](https://github.com/clanker-boi/industrial-frontier/commit/f86f27ac99e07120ead6e923adb6f0b50f97d58b).
Linux correction: [21bdc76](https://github.com/clanker-boi/industrial-frontier/commit/21bdc76840e74b8ca324871de98e125bd3b2bfd2).
Both author and committer were verified as `2clanker2furious`.

## Verified evidence and one resolved failure

| Evidence | Observed result |
| --- | --- |
| [Baseline run 46783483780](https://github.com/clanker-boi/industrial-frontier/actions/runs/46783483780), main 2c39d56 | Windows/Linux builds, 10 core tests, 6 lifecycle source-contract tests, demo and artifact uploads passed |
| [PR #10 run 46792234822](https://github.com/clanker-boi/industrial-frontier/actions/runs/46792234822), head 05e2296 | Completed successfully; #10 remains draft and game validation incomplete |
| [Initial #11 run 46793604220](https://github.com/clanker-boi/industrial-frontier/actions/runs/46793604220), head f86f27a | Both builds and Windows package verification passed; Linux verifier failed before launching the workbench |
| [Corrected #11 run 46793851428](https://github.com/clanker-boi/industrial-frontier/actions/runs/46793851428), head 21bdc76 | **All four jobs passed:** Windows/Linux build-test and Windows/Linux downloaded-workbench verification |

The Linux failure was in the new test harness, not the game or simulation:
`Get-Command -CommandType Application` returned several dotnet paths, which were
accidentally joined into one executable filename. The correction selects the
first result in PATH order. The corrected Linux log was inspected and shows
all seven scenario groups passing. Keep this regression history; do not report
the failed initial run as green or silently revert the executable-selection fix.

Verified package scenarios: demo including duplicate-sale replay; real disk
save/load across processes and paths with spaces; invalid quantities/commands
and insufficient cargo; finite-budget rejection followed by an affordable sale;
malformed/unsupported/invalid/missing save rejection without current-state loss;
tick overflow without partial mutation; and clean EOF exit without `quit`.
Existing headless and development-script checks also passed on both platforms.

The corrected run checked out PR merge revision
a2e50db4db771a5f7ed87eb7cfd27fedd7d97d4c. Package metadata intentionally records
the checked-out revision, which can differ from the PR head. Metadata is not a
signed authenticity guarantee. Consumers use SDK-equipped runners, not clean
runtime-only machines. Check #11's latest checks for documentation-only
follow-ups; the code evidence above remains tied to the specified revision.

## Not verified / remaining limitations

- This ChatGPT sandbox had neither PowerShell nor .NET and could not directly clone GitHub. Local checks here were static YAML/structure/text checks; executable evidence comes from the inspected hosted runs, not an invented local run.
- Contract tests compile lifecycle source against test doubles. They do not prove retail ABI, loader behavior, engine synchronization, authority or gameplay.
- At Codex revision 05e2296, the local report said SE2 was not yet found and the retail game was downloading. That is a timestamped report, not a claim about the PC now. Refresh local evidence.
- No verified retail build/load/reload/clean-exit result was found for DEV-001, and issue #1 had no evidence comments when checked. Native inventory access/mutation, world-bound persistence and physical trading remain unverified. R00 is **not complete**.
- Main branch protection/required checks and NuGet dependency locking were not configured by this work. Existing pinned Actions still emit Node deprecation warnings; review major-version upgrades separately rather than conflating warnings with test failure.
- #9 stays open pending review/merge and any remaining repository-policy work. The R00 build/download acceptance criterion is proven on #11, not a claim that main already includes it.

## Next concrete task

**Finish DEV-001 on the local PC, following docs/integration/VALIDATION.md.**
Refresh the Steam installation and exact game/runtime signatures, build the
read-only plugin, run a disposable single-player load -> menu -> reload -> menu
-> normal exit cycle, and verify a normal launch without the plugin. Attach only
sanitized build identities, ordered lifecycle evidence and observed exit results
to issue #1. Do not substitute expected messages or source-contract tests.

Before that work overlaps repository files, inspect #10/#11 and preserve the
active local checkout. Review the CI follow-up independently; do not duplicate
its verifier or recreate its handoff files. This chat does not control the local
Codex process or the user's PC.

After DEV-001 passes, implement DEV-002a read-only inspection of one selected
physical storage block using verified server-scene synchronization. Authority,
reversible mutation, stable world identity and transaction recovery remain
separate gates before the first physical market sale.

## Useful repeatable checks

From a checkout with the .NET 10 SDK, run `scripts/Test-Headless.ps1 -Publish`
and `tests/scripts/Test-DevelopmentScripts.ps1`. With PowerShell 7, run
`pwsh -NoProfile -File scripts/Verify-Workbench.ps1 -ArtifactDir artifacts/workbench`.
The source verifier does not need provenance metadata unless `-ExpectedCommit`
is supplied. The downloadable artifact includes its own copy and instructions.

## Session closeout rule

Before stopping, update this file with what actually changed, PR/commit/run
references, tests passed/failed/not run, unresolved failures and one concrete
next task. Notes are durable; the conversation and sandbox are not. Work does
not continue automatically after a chat response.
