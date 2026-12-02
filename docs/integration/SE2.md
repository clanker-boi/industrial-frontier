# SE2 integration — R00 prototype

Status: source written; not compiled against retail assemblies or launched yet. Do not distribute as a verified mod.

## Evidence and choices

Keen's [PrototypeEngineers toolkit](https://github.com/KeenSoftwareHouse/Se2PrototypeHubandSkill) and [announcement of 2026-11-30](https://2.spaceengineersgame.com/space-engineers-2-prototypes-make-the-game-your-own/) document a native plugin loader and experimental C# access. The toolkit starter targets net9.0; our Core and adapter contracts now match that target, while the workbench/tests still use .NET 10. The separate retail plugin project is deliberately excluded from the headless solution. See upstream templates/Plugin.cs, templates/project.csproj and references/api-cookbook.md for provenance and version-specific leads. The lifecycle implementation uses those documented signatures; it is original project code, not a vendored copy of the toolkit.

- Entry: Keen.VRage.Core.Plugins.IPlugin, constructor receiving PluginHost.
- Schedule read-only inspection through VRageCore's update queue once per second, avoiding bootstrapper and overlapping jobs.
- Discover client/server session candidates through GameCoreScene and WorldSessionComponent. Detection alone does not establish multiplayer authority.
- No Harmony needed for the initial read-only probe. For later hooks, validate installed signatures, guard by version, and isolate game-dependent code.
- Upcoming official ModAPI may replace parts of the adapter. Do not bind the simulation to undocumented engine entities.

## Build and playtest (Windows)

Requirements: retail SE2 installed via Steam, .NET 10 SDK, PowerShell, git. Use a disposable world or copy of a save. Close the game before testing. Optionally clone the official toolkit to discover Steam libraries automatically.

```powershell
git clone https://github.com/clanker-boi/industrial-frontier.git
cd industrial-frontier
# Replace this example with your actual Steam Game2 directory.
.\scripts\Build-SE2.ps1 -Game2Dir 'D:\SteamLibrary\steamapps\common\SpaceEngineers2\Game2'
# Only launch after a successful build; alternatively use the printed Steam launch option.
.\scripts\Build-SE2.ps1 -Game2Dir 'D:\SteamLibrary\steamapps\common\SpaceEngineers2\Game2' -Launch
```

Alternatively, clone the official toolkit into your user-profile prototype-engineers-skill folder (follow its SETUP.md) and omit Game2Dir. The script uses the toolkit's Steam finder. It does not download or modify the game, inject a third-party loader, or upload game DLLs. The staged directory contains only this project's plugin and Core DLL.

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

The cookbook identifies useful leads for later implementation: server-side session enumeration and block components, conveyor reachable inventories, existing player-credit data and trading-station prices, and the Avalonia terminal view-model. Validate actual overloads and units using the toolkit's API index on the retail installation. No raw decompiled game source or assemblies belong in this repository.

## CI split

Hosted GitHub Actions runs the headless solution on Windows/Linux and publishes the workbench. A retail plugin cannot be compiled on those runners without a licensed install and the correct local reference assemblies. Use the local script for this gate. If a dedicated private integration runner is introduced later, restrict it to trusted commits and keep game files out of artifacts; do not register a personal gaming PC as an unrestricted runner for public pull requests.

Do not label R00 complete until actual game evidence is attached to issue #1. The game integration is read-only until the inventory and authority gates have passed.
