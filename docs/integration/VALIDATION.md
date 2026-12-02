# R00 validation and manual playtest

Status: DEV-001 and R00 remain incomplete. DEV-002a is gated on DEV-001.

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

## Exact next manual playtest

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
