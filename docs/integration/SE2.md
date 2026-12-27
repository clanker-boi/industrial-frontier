# SE2 integration — R00 prototype

*Historical R00 prototype page. For the released mod and its current game
build, see the [R01 completion note](../releases/R01.md#r01-complete) and
[GAME-COMPAT](GAME-COMPAT.md).*

Status: compiled against retail 4.0.0.3169 (Steam 26536832). An isolated hidden test went load -> main menu -> reload -> main menu -> exit with the plugin attached and then disposed, exiting with code 0. A plugin-free launch also loaded and exited cleanly. Authority is not verified. See [evidence, reproduction and unsupported paths](VALIDATION.md). DEV-002a: read-only storage inspection on the server scene thread observed in an isolated SurvivalNOFTUE cycle; positional identity, position and contents matched across a disposable save, its reload and a second process (retail has no persistent entity ID); ownership and authority unverified.

## Evidence and choices

Keen's [PrototypeEngineers toolkit](https://github.com/KeenSoftwareHouse/Se2PrototypeHubandSkill) and [announcement of 2026-11-30](https://2.spaceengineersgame.com/space-engineers-2-prototypes-make-the-game-your-own/) document a native plugin loader and experimental C# access. The toolkit starter targets net9.0; our Core and adapter contracts now match that target, while the workbench/tests still use .NET 10. The separate retail plugin project is deliberately excluded from the headless solution. See upstream templates/Plugin.cs, templates/project.csproj and references/api-cookbook.md for provenance and version-specific leads. The lifecycle implementation uses those documented signatures; it is original project code, not a vendored copy of the toolkit.

- Entry: Keen.VRage.Core.Plugins.IPlugin, constructor receiving PluginHost.
- Schedule read-only inspection through VRageCore's update queue once per second, avoiding bootstrapper and overlapping jobs.
- Discover client/server session candidates through GameCoreScene and WorldSessionComponent. Detection alone does not establish multiplayer authority.
- No Harmony needed for the initial read-only probe. For later hooks, validate installed signatures, guard by version, and isolate game-dependent code.
- Upcoming official ModAPI may replace parts of the adapter. Do not bind the simulation to undocumented engine entities.

## Build and playtest (Windows)

Requirements: retail SE2 installed via Steam, .NET 10 SDK, PowerShell, git. Use a disposable world or copy of a save. Close the game before testing. Discovery does not require the toolkit.

```powershell
git clone https://github.com/clanker-boi/industrial-frontier.git
cd industrial-frontier
.\scripts\Find-SE2.ps1
.\scripts\Get-SE2Environment.ps1
.\scripts\Build-SE2.ps1
# After inspecting installed signatures and a successful retail build:
.\scripts\Build-SE2.ps1 -Launch
```

Discovery reads Steam registry/default roots, both libraryfolders.vdf locations and appmanifest_1133870.acf. Pass -SteamDir for another Steam root or -Game2Dir for its retail directory; SE2_GAME2_DIR is also supported. Explicit paths must match a Steam manifest. Stage in a new directory outside the game, using physical paths without links/junctions. No game files are modified.

Clone the official toolkit separately and follow SETUP.md plus setup/codex.md. By default -IndexApi calls the project's Inspect-SE2Api.ps1 wrapper; -IlspyPath supports an isolated tool without PATH changes. Explicit -ToolkitDir selects Keen's indexer. Decompile concrete types to confirm signatures, overloads and thread rules. The toolkit's compat-check provides a rebuild here, not a feature verdict, because this project does not vendor SE2Core.

The deploy directory contains only this project's plugin and Core DLL. build-info.json beside it records Steam build, runtime, assembly identities and project DLL hashes without local paths. A runtime target mismatch stops compilation. Pass -DotNet for an isolated SDK executable. Compilation alone does not prove dependency loading or runtime compatibility.

Normal -Launch uses steam.exe -applaunch 1133870 with temporary plugin arguments.
Direct EXE launch on the tested build initialized a .NET 9.0.7 engine, then
restarted through Steam without the arguments; the Steam engine used .NET
9.0.22. Do not treat those two processes' logs as one successful run.

In a disposable single-player world, load, return to menu, and exit. Look under %APPDATA%\SpaceEngineers2\IndustrialFrontier for lifecycle-<pid>.log (bootstrap and real game can have separate files). Expect:

1. Plugin constructed, .NET runtime and process ID.
2. Engine callback reached; assembly version; shared simulation reference quote.
3. Client session attached and server candidate attached.
4. Session detach on returning to menu, disposal if the loader calls Dispose on exit.

These are expected messages, not observed results. Record the game build printed by the script, compiler outcome, log excerpt and whether normal launch without the plugin works. Remove the launch argument (if manually set) to disable. Do not use with unofficial multiplayer yet. If compile fails, stop and inspect installed type signatures instead of guessing.

## Integration sequence

| Gate | Implementation | Evidence required |
| --- | --- | --- |
| DEV-001 | LifecyclePlugin.cs | Successful retail build, engine callback, attach/detach and normal exit |
| DEV-002a | Read-only inventory inspection | One selected storage block, item definition ID, quantity and world/session context |
| DEV-002b | Reversible test mutation | Server ownership confirmed; exact before/after; full capacity/invalid request rejected; restore test stock |
| DEV-003 | World-bound state | Stable world and station identifiers; no cross-save leakage; reload |
| MKT-001 | Transaction bridge | Journal physical movement and payment, idempotent reconciliation |

The cookbook identifies useful leads for later implementation: server-side session enumeration and block components, conveyor reachable inventories, existing player-credit data and trading-station prices, and the Avalonia terminal view-model. It also warns that engine UpdateQueue callbacks may lack server-scene DCS synchronization. Confirm the installed synchronization API before any physical inventory enumeration. Validate overloads, units and identifier stability against the retail installation. No raw decompiled game source or assemblies belong in this repository.

## CI split

Hosted GitHub Actions runs the headless solution on Windows/Linux and publishes the workbench. A retail plugin cannot be compiled on those runners without a licensed install and the correct local reference assemblies. Use the local script for this gate. If a dedicated private integration runner is introduced later, restrict it to trusted commits and keep game files out of artifacts; do not register a personal gaming PC as an unrestricted runner for public pull requests.

Do not label R00 complete until actual game evidence is attached to issue #1. The game integration is read-only until the inventory and authority gates have passed.
