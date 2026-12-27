Industrial Frontier for Space Engineers 2
=========================================

An unofficial, free plugin for Space Engineers 2 (single player). It is not
made or supported by Keen Software House. This package contains no game files.
Releases, release notes and bug reports:
https://github.com/clanker-boi/industrial-frontier

build-info.json in this folder names the mod version and the Space Engineers 2
build it was built and tested on. The release notes say the same.


BEFORE YOU RUN IT
-----------------
- A plugin is unsigned code that runs with your user rights. Only run it if
  you trust where you downloaded it. Check the zip's SHA-256 against the
  release notes with:  Get-FileHash <zip>   (in PowerShell)
- Single player only. The plugin refuses multiplayer, listen servers and
  dedicated servers.
- Read "Per-world opt-in" below before you select Enable in a world you care
  about.


INSTALL
-------
1. Unzip the whole zip into a folder you own, for example
   C:\Users\<you>\Documents\IndustrialFrontier\0.2.0
   Not Program Files. Keep this folder (or the zip): you need the same or a
   newer version to reopen worlds where you enabled the mod.
2. Start the game in ONE of two ways.

   a) Simplest: double-click launch.cmd.
      It finds Space Engineers 2 through Steam and checks the game build:
      - game older than the build in build-info.json: it stops and asks you to
        update Space Engineers 2 in Steam;
      - a build it was not tested on: it explains, then asks before starting;
      - otherwise it starts the game through Steam with the plugin.
      If Steam is not found, open a command prompt in this folder and run
        launch.cmd -SteamDir "<folder that contains steam.exe>"
      launch.cmd changes nothing on your PC: not Steam, not the game, not your
      saves.

   b) Steam Launch Options (instead of launch.cmd):
      Steam > Library > right-click Space Engineers 2 > Properties > General >
      Launch Options, and paste the full path to the plugin DLL in this folder,
      with the quotes, for example:
        "-plugins:C:\Users\<you>\Documents\IndustrialFrontier\0.2.0\IndustrialFrontier.SE2.Plugin.dll"
      Quote the whole argument. Then start the game from Steam as usual. When
      you update the mod to a new folder, update this path too.

3. Load or create a single-player world. A notification says
   "Loaded. Press Ctrl+Shift+I for the panel." Ctrl+Shift+I opens and closes
   the Industrial Frontier panel. It does nothing while you type in chat or
   another text box. To use another key, change "hotkey" > "togglePanel" in
   %APPDATA%\SpaceEngineers2\IndustrialFrontier\settings.json
   (for example "Ctrl+Alt+P"). If a game control already uses the key, the
   panel uses Ctrl+Shift+Home and the log says why.


PER-WORLD OPT-IN (READ THIS)
----------------------------
The mod does nothing to a world until you turn it on there. A world where you
never select "Turn on" stays a normal world and loads without the mod.

To use it in a world: open the panel, select "Turn on", read the warning, then
select "Reload now". The plugin saves the world, reloads it, sets up the mod's
data and reopens the panel on the Exchange tab.

WARNING: once a world is enabled and saved, that world NEEDS the mod to load.
Without the mod, Space Engineers 2 shows "Loading Failed" for it (the save file
itself is left unchanged). Before you enable a world you care about, make a
copy first (Save As), and keep this zip or a newer version.


FRONTIER EXCHANGE (EXPERIMENTAL)
--------------------------------
New in 0.2.0. Off by default in worlds you enabled with an earlier version,
on in worlds you turn on with this one, until you change the setting. Once you
tick or untick it, your choice applies to every world. In an enabled world you can sell and buy iron
ore at the Frontier Exchange through one cargo container you bind as its
port. The items in the port really move; the prices and credits are
simulated credits that belong to Industrial Frontier only (they are not
Space Engineers credits and nothing is bought with real money).

To try it:
1. Copy a world first (Save As), or start a new single-player world.
2. Enable the world (see above).
3. In a world enabled earlier, or if you turned trading off before: Panel >
   Settings, scroll down to Frontier Exchange and tick
   "Turn on Frontier Exchange trading (experimental)".
4. Panel > Exchange: "Set up Exchange". Stand within 50 m of a cargo
   container on a static grid with no conveyor connected, select it and
   bind it as the port.
5. Put iron ore in the port and sell some; buying needs credits and free
   space in the port. Preview an order, then confirm it. Receipts are
   listed on the Exchange tab.

Untick the setting to stop item moves and port reads at once; receipts and
balances stay. On an Exchange that is already set up, the economy tick still
advances prices while trading is off.
The first write by this version (any ledger command or trade) upgrades the
world to ledger schema 3; a v0.1.x copy of the mod then opens it read-only.
Update every copy of the mod first.

Known limits:
- single player only; one commodity (iron ore);
- the port must be a container on a static grid with no conveyors or
  connectors attached, and you must be within 50 m of it;
- after a world loads, trades wait about 60 s while links settle (the port
  reads as unknown until then);
- in a world with more than 512 grids, port lookups stop and nothing trades;
- on an untested game build trading stays off, even with "Allow on untested
  build" on;
- not yet tested in game: docked ships, switched-off conveyors, and presence
  after a respawn.


IF NOTHING HAPPENS
------------------
Look in %APPDATA%\SpaceEngineers2\Temp\Logs\ (the newest log) for
"Plugin NOT loaded". The usual causes:
- the -plugins: path in Launch Options is not quoted, or has a typo;
- the game is older than the build in build-info.json: update it in Steam;
- Windows blocked the download: right-click the zip, Properties, tick
  "Unblock", then unzip it again.
After a Space Engineers 2 update, the plugin may report an untested game
build. Reading still works, but ledger commands pause until a compatible
Industrial Frontier is installed, unless you turn on "Allow on untested build"
in the panel's Settings tab (Frontier Exchange trading stays off even then).
Your world data is preserved.


UNINSTALL
---------
1. Remove the -plugins: text from Steam Launch Options, or stop using
   launch.cmd.
2. Delete this folder.
3. For a full removal, also delete
   %APPDATA%\SpaceEngineers2\IndustrialFrontier\
   (settings, logs and saved bug reports).

Mod-removal caveat: worlds where you never selected Enable are unaffected.
Worlds where you DID enable the mod will not load without it ("Loading
Failed"; the save stays byte-for-byte unchanged). Reinstalling the mod restores
such a world and its data. There is no "remove the mod from this world" command
yet. Keep the zip, or the copy you made before enabling.


PRIVACY
-------
The plugin has no network code: it uploads nothing and sends no telemetry.
It writes only under %APPDATA%\SpaceEngineers2\IndustrialFrontier\ and, for an
enabled world, the mod's own data inside that world's save.

The panel's Diagnostics tab has "Save bug report". It writes one zip to
%APPDATA%\SpaceEngineers2\IndustrialFrontier\bug-reports\ and shows its path.
Nothing is sent anywhere; you choose whether to share it. It contains the mod
and game versions, the mod's ledger data for the world, the plugin's own logs
(paths and names replaced with placeholders) and a short excerpt of matching
game-log lines. MANIFEST.txt inside lists everything in it.

Never included: saves, screenshots, full game logs, Steam IDs, other plugins'
files, environment variables, or any file outside the mod's own folder apart
from the game-log excerpt.

The sanitizer cannot recognise display names typed in free text. Check your
note and the excerpt before you send a report.


BUG REPORTS
-----------
1. Open the panel (Ctrl+Shift+I) > Diagnostics. Optionally turn on Verbose
   logging and reproduce the problem.
2. Select "Save bug report" and add a short note.
3. Open an issue at
   https://github.com/clanker-boi/industrial-frontier/issues
   and attach the zip. Say what you did, what you expected and what happened.


LICENCE
-------
Industrial Frontier's code is MIT licensed (LICENSE.txt). Space Engineers 2 is
Keen's: see NOTICE.txt.
