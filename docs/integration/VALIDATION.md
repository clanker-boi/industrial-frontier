# R00 validation and manual playtest

*Historical R00 log. R00 and R01 have since completed; see
[R00](../releases/R00.md) and [R01](../releases/R01.md#r01-complete).*

Status: DEV-001 lifecycle acceptance observed (see "Unattended isolated validation").
DEV-002a read-only storage inspection observed; the selected block's positional identity,
position and contents verified across a disposable save, its reload and a second process.
Ownership and authority are not verified. R00 remains incomplete.

## Recorded baseline

Repository baseline: 2c39d56ce115eefe45d85fa6ac337b4fcc472727.
[Hosted run 46783483780](https://github.com/clanker-boi/industrial-frontier/actions/runs/46783483780)
passed on ubuntu-latest and windows-latest: restore, headless build, 10
simulation tests, 6 lifecycle source contract tests, demo and workbench publish.
The demo moves simulated cargo 100 -> 90 and player credits 0 -> 100; its exit
code also checks duplicate-sale replay.

Baseline success does not validate changes in this branch.
[PR #10 run 46792234822](https://github.com/clanker-boi/industrial-frontier/actions/runs/46792234822)
passed the new Windows/Linux workflow at head 05e2296, including script fixtures
and Windows PowerShell 5.1. PR #11 adds separately verified fresh-runner package
checks; see [the durable checkpoint](../STATUS.md) for its exact revisions/runs.

## Local environment investigation

Git 2.52.0.windows.1, GitHub CLI 2.89.0 and Windows PowerShell 5.1 were found.
Initially the active dotnet installation had runtimes, including .NET 9.0.7 and
10.0.12, but no SDK. SDK and ilspycmd installation in the checkout's ignored
.local directory was explicitly authorized. SDK 10.0.404 and ilspycmd
11.2.0.10050 now run there. The SDK archive's SHA-512 matched Microsoft's
official release metadata. Do not assume a global SDK installation.

The official toolkit was cloned and checked current at
9e4e2e6eb0d201af6005e3082f12616e8042ac13. Its Codex registration reported
"prototype-engineers: linked"; no Claude agents were installed.

The user installed retail SE2 through Steam. Both finders now locate it.
Steam build is 26536832; executable and all eight referenced managed assemblies
are version 4.0.0.3169. The installed runtime configuration targets net9.0.
The plugin compiled against the installed assemblies with zero warnings/errors.
Local headless build/tests, published demo and script fixtures also passed.

## Verified retail APIs and partial runtime evidence

| Assembly | Verified surface |
| --- | --- |
| VRage.Core | IPlugin marker; PluginHost constructor dispatch, adjacent dependency resolution and IDisposable shutdown |
| VRage.Library | inherited HasValue; Singleton.Instance; ContinuationQueue.Enqueue(Action) |
| VRage.Core | VRageCore.Engine and UpdateQueue |
| VRage.DCS | Entity.Scene; Scene.UserObject; Entity.TryGet with omitted default tag |
| Game2.Simulation | GameCoreScene.GameClient, GameServer and core Entities list |
| Game2.Game | WorldSessionComponent.OwnedSession |
| VRage.Core.Game | Session and its Scene |

Installed code confirms the queue is processed by the engine update job.
Session-content enumeration separately asserts DCS synchronization; this probe
does not establish server synchronization or authority.

The first instrumented engine process (PID 17012) loaded the plugin, reached
the engine callback, and executed Core's reference quote at UTC 02:13:04 on
December 2. Its runtime was .NET 9.0.7. It then failed Steam initialization
("No appID found") and restarted through Steam without plugin arguments.
The subsequent uninstrumented Steam engine reports .NET 9.0.22.
This is partial execution evidence, not a passing session lifecycle test.
No session attach/detach or disposal is claimed, and exit code 0 during that
restart does not establish successful shutdown.

Normal -Launch now starts through steam.exe -applaunch 1133870. Its corrected
runtime behavior is still pending; the user wants to keep playing the current
game. Do not stop or interact with that instance. A guarded unattended test
with separate appData/hidden window is being investigated; see STATUS.md.

## Commands

Run from this checkout in PowerShell. With a global SDK omit -DotNet; with the
authorized isolated SDK use its executable explicitly:

~~~powershell
.\scripts\Test-Headless.ps1 -Publish -DotNet .\.local\dotnet\dotnet.exe
.\tests\scripts\Test-DevelopmentScripts.ps1
$installation = .\scripts\Find-SE2.ps1
.\scripts\Get-SE2Environment.ps1 -DotNet .\.local\dotnet\dotnet.exe
.\scripts\Build-SE2.ps1 -DotNet .\.local\dotnet\dotnet.exe
~~~

Discovery reads registry/default Steam roots, both libraryfolders.vdf locations
and appmanifest_1133870.acf. Pass -SteamDir for another Steam installation or
-Game2Dir for its retail game directory; SE2_GAME2_DIR is supported. Explicit
paths still need a matching Steam manifest. No game files are modified.
Use physical paths: game/stage links or junctions are rejected.

Get-SE2Environment records Steam build, game runtime configuration, assembly
versions and SHA-256 identities without local paths. Build-SE2 compares the
installed target framework with net9.0 and compiles the native project against
those assemblies. It writes build-info.json beside a fresh deploy directory.
Only IndustrialFrontier.SE2.Plugin.dll and IndustrialFrontier.Core.dll enter
deploy/. Test doubles, proprietary references and debug symbols are excluded.

By default -IndexApi uses Inspect-SE2Api.ps1, which accepts -IlspyPath and
recognizes the isolated Windows tool shim without changing PATH. Explicit
-ToolkitDir selects Keen's indexer instead. Native DLLs are excluded by managed
metadata inspection. The cache is keyed by actual assembly hash. Read/decompile the
actual IPlugin, PluginHost, VRageCore, GameCoreScene, WorldSessionComponent,
Session, Entity and queue types before relying on overloads or access rules.
Keep all decompiled output local. The upstream compatibility checker only
provides a rebuild for projects without SE2Core; it cannot give this project's
runtime feature verdict. A retail compile still does not prove loader behavior.

## Unattended isolated validation (DEV-001 evidence)

`scripts/Test-SE2Lifecycle.ps1` reproduces DEV-001 without UI interaction or the
user's profile. It builds the plugin against the installed game, then launches
one hidden SpaceEngineers2 process directly (absolute path), from a disposable
`artifacts/se2-playtests/<guid>` directory containing `steam_appid.txt`, with
`-allowMultiple -hiddenWindow -nosplash -windowed -forceDisableCrashReporting
-startContent:EmptyWorld -appData:<disposable>`. It refuses to launch while any
other SpaceEngineers2 process runs, and stops only processes it launched (on
timeout or interruption).

~~~powershell
# load -> main menu -> reload -> main menu -> exit, with the test driver plugin
.\scripts\Test-SE2Lifecycle.ps1 -DotNet .\.local\dotnet\dotnet.exe -Run -Mode Cycle
# the same isolated launch with no -plugins: load EmptyWorld, ordinary window close
.\scripts\Test-SE2Lifecycle.ps1 -DotNet .\.local\dotnet\dotnet.exe -Run -Mode Plain
# only the project plugin (no driver): load, ordinary window close
.\scripts\Test-SE2Lifecycle.ps1 -DotNet .\.local\dotnet\dotnet.exe -Run -Mode PluginOnly
~~~

Each mode requires exit code 0, the engine's final disposal line, zero logged
warnings/errors, no Steam relaunch and no crash-report restart. The menu
transition (IGameApp.Disconnect) counts as complete only when both sessions are
gone, a new main-menu entity exists and the game's transition flag is clear.
The script cross-checks that against the game's Disconnect BEGIN/END lines.
Driverless modes close the owned engine's own game window (WM_CLOSE, the same
path as its close button) 10 s after the world loads.

Observed at clean revision 63b5143 (Steam build 26536832, .NET 9.0.22), each in
one owned engine process:

| Mode | Observed |
| --- | --- |
| Cycle (menu) | Plugin: constructed, engine callback, simulation, client+server attached, detached at the first menu, reattached after reload, detached at the second menu, disposed. Two menu transitions, both completed. Driver completed, exit requested, driver disposed. Exit 0. |
| Plain (no plugin) | EmptyWorld loaded; no PluginLoaded tag; no project log; exit 0 after window close. |
| PluginOnly | Attached once, plugin disposed, exit 0 after window close. |

The earlier unload-only cycle (7e254e8) also passed. The issue #1 comments
have the timestamps.

Retail behavior and unsupported paths found:

- Release builds turn any logged warning or error into a FirstLogMessageException
  inside VRageCore.Dispose. GameApp disposes plugins after that, so a single
  warning means the plugin is never disposed and the process exits with -1.
  Without `-forceDisableCrashReporting` the game also restarts itself as a
  report sender (`-forceEnableCrashReporting`, without `-appData`, so in the
  user's normal profile). Ordinary sessions do this too; the plugin doesn't
  cause it.
- `WorldLoadArgs.PlayMission = false` switches a content world into mission
  editing and logs a missing-localization warning. Leave it unset.
- Leaving the main menu cancels an unfinished banner download, which logs
  warnings. Cycle mode uses `-automated`, which only suppresses the banner
  fetch and the battery, hardware and render-preset dialogs.
- Exiting directly from a world stops the update loop around session teardown.
  Whether the queue-polling plugin logs a detach before disposal is
  timing-dependent (seen both ways), so treat disposal as the final signal.
- IGameApp.Disconnect is `async void` and throws if another transition is
  running. Callers must wait for the transition flag to clear.
- SpaceEngineers2.exe hands off to a child engine process. The engine PID
  differs from the launched PID; the launcher reports the engine's exit code.
- Engine UpdateQueue callbacks are not server-authority evidence. The
  plugin's "server candidate" remains an unverified authority claim.
- The isolated launch is not a Steam `-applaunch`. The Plain check shows the
  plugin is not needed to load and exit, using the same direct launch.

## DEV-002a read-only storage inspection

`StorageInspector` (src/IndustrialFrontier.SE2.Plugin) reads storage only on
the retail GameServer session's own scene thread:

1. `server.Scene.MoveToDCS().OnCompleted(callback)` queues the callback on that
   scene's continuation queue. `Scene.DoSync` pumps the queue on the thread
   the scene treats as DCS-synchronized.
2. The callback refuses to run if `IsUnloading` is set or if
   `IsCurrentThreadDCS()` is false.
3. It enumerates `GetEntitiesOfType<CubeGridComponent>()`, visits each grid's
   blocks, and finds every `InventoryComponent` on a block by scanning its
   components.

Each candidate records:

- grid key: block count and the grid's world position in whole metres
- block grid coordinates, block definition GUID and inventory slot
- inventory definition GUID, mass, and whether the contents are encounter loot
- per-item definition GUIDs and exact `FixedPoint` amounts

Saved (non-loot) inventories sort first. A selector picks one candidate by
block-name substring or by exact key. No mutation API is referenced, and the
contract doubles expose read members only.

~~~powershell
# both loads must select this exact block, with identical saved contents
.\scripts\Test-SE2Lifecycle.ps1 -DotNet .\.local\dotnet\dotnet.exe -Run -Mode Cycle -Content SurvivalNOFTUE `
  -TimeoutSeconds 400 -RequireStorage `
  -StorageBlock 'grid[1052@8309,-10000,-276972]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0'
~~~

The driver repeats the inspection every 2 s, for up to 60 s, until the
selector matches. Observed at clean 475d053, exit 0 and 0 warnings:

- Both inspections ran on "In-Process Server Thread", and each needed two
  attempts.
- Both selected the Crate100 above. Its inventory definition is
  `81a5c2bd-48ee-4085-867a-2607edd05da7`.
- It held RocketLauncherAmmo (`248b2687-a9c6-4806-8c55-d0fe4ba65784`) amount 1,
  not loot, with mass 88/1050.
- Identity and contents matched after the menu-and-reload transition.

In PluginOnly EmptyWorld the plugin's own inspection completed: 0 grids, no
selection.

Findings and limits:

- EmptyWorld has no grids. SurvivalNOFTUE streams grids in for many seconds,
  so the candidate count differs between inspections.
- A fresh content load re-places most grids at different world positions and
  re-rolls encounter loot. Name-selected blocks therefore differ across a
  content reload. The fixed station crate above was the reproducible
  exception (5 loads, 3 processes).
- Identifiers are positional, not entity IDs; retail has no persistent
  grid/block ID. Persistence across a real save and a second process is
  verified below. Ownership and multiplayer authority are unverified.
- The plugin inspects once per GameServer session, after five stable probes.
  A cycle transition can overtake it; that is logged as skipped and is
  accepted.
- One SurvivalNOFTUE run logged vanilla render "material not assigned" errors
  and streaming assertions on exit, giving exit -1. Retry before treating such
  a failure as a regression.

## DEV-002a identity across save and load

`StorageIdentity.Compare` (contract-tested) requires the key, block and
inventory definitions and loot flag, the millimetre grid position and block
orientation, and mass plus every item amount to match. Runtime `DEntity`
handles are recorded but never decide identity. Each inspection lists the
component type names of the selected grid and block.

The Save flow loads content, inspects, saves to `IF-R00-<runId>` in the run's
private appData (`DisposableSave`, Playtest assembly only), inspects, returns
to the menu, loads that save by `ContainerId`, and inspects again. Acceptance
requires `SaveResults.Success` on the server scene thread,
`DoesSaveExistImplementation` true, the container on disk and exactly one
"[Saving] Finished save ...: Success" log line. LoadSave copies a passing Save
run's container into a new private appData and starts process B with
`-start:<save>`.

~~~powershell
.\scripts\Test-SE2Lifecycle.ps1 -DotNet .\.local\dotnet\dotnet.exe -Run -Content SurvivalNOFTUE -TimeoutSeconds 480 `
  -Flow Save -RequireStorage -StorageBlock '@loot'
.\scripts\Test-SE2Lifecycle.ps1 -DotNet .\.local\dotnet\dotnet.exe -Run -Content SurvivalNOFTUE -TimeoutSeconds 360 `
  -Flow LoadSave -SaveFrom <Save runId>
~~~

`@loot` selects the first non-empty encounter-loot inventory, state a fresh
content load re-rolls, so a match after loading the save shows the save, not
content determinism, restored it. Observed at clean 9dd55ba (exit 0, 0
warnings): Save a9415d4e and process B 78af5014 matched in every comparison
(Crate100, 7 stacks, position `7182.114,-14670.906,-274692.179`); a content
reload 4c5edda0 matched nothing. Runtime handles differed after every load.
Limits: grids that move change key; ownership, authority, dedicated and
multiplayer servers are unverified.

## Manual playtest (optional cross-check)

After installing SE2 through Steam and verifying the signatures and retail
build, close the game normally and run:

~~~powershell
.\scripts\Build-SE2.ps1 -DotNet .\.local\dotnet\dotnet.exe -Launch
~~~

1. Create a disposable single-player world named IF-R00-Disposable. Wait for
   loading to settle. Return to the main menu, reload that same world, return
   to the menu again, then exit normally. Never experiment in a valued save.
2. Select the plugin's real engine PID log under
   %APPDATA%\SpaceEngineers2\IndustrialFrontier\lifecycle-<pid>.log. Startup
   can create a separate bootstrapper log. Expect construction, the engine
   callback, shared simulation load, client/server-candidate attach, detach,
   reattach and detach, in that order. These are expectations, not observations.
   Record the callback's actual execution context with debugger/thread evidence
   if needed; the update queue is not a server authority guarantee.
3. Inspect the matching game log under
   %APPDATA%\SpaceEngineers2\Temp\Logs\SpaceEngineers2_*.log for loader acceptance,
   missing dependencies, exceptions and shutdown hangs. Check disposal if the
   loader calls it; record actual process exit separately.
4. Summarize that single run using actual filenames:

   ~~~powershell
   .\scripts\Collect-SE2Diagnostics.ps1 -PluginLog '<engine PID log>' -GameLog '<matching game log>'
   ~~~

   The result contains marker counts and ordered timestamps, without raw log
   or exception text. It always requires manual review and cannot certify
   clean shutdown. Keep raw logs local.
5. Launch normally from Steam with no plugin argument. Load and exit the same
   disposable world. Confirm clean process exit, no plugin load and no new
   Industrial Frontier log. No persistent Steam launch option is needed.
6. Attach the sanitized build report, ordered lifecycle summary, observed
   clean-exit and ordinary-launch results to issue #1. Only then assess DEV-001.

After DEV-001 passes, implement DEV-002a against verified server-scene APIs.
The cookbook warns that engine UpdateQueue callbacks can lack server DCS
synchronization. Identify one developer-selected storage block, its grid/entity
identifier and tested persistence scope, inventory identifier, item definition
IDs, exact native quantities, session role and ownership context. Verify
identifiers across reload before calling them stable. Prefer an existing
terminal/debug interface. No mutations are enabled by this work.

## Automation limits

Discovery, metadata capture, retail compilation, fresh staging, optional launch
and sanitized log extraction can run without game interaction. Hosted CI also
executes the published workbench and synthetic development-script checks.
World selection/reload, ownership interpretation, visual errors, shutdown and
ordinary game launch still need runtime observations. No GUI automation tool
was available during this investigation. Do not substitute synthetic fixtures
for retail validation.
