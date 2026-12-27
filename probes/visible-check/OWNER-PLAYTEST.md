# B1 owner playtest (R01-WRAPUP B1)

You fly, by hand, in a normal window, on the released v0.2.3 player package. Nothing sends input for you. About 30-45
minutes. The result is a short note: pass, or what broke and where.

## Start it

1. The seed (an agent runs this hidden; it prints `Ledger case Scenario (flight-seed): seed save <folder>`):
   `pwsh scripts/Test-SE2Lifecycle.ps1 -Mode Ledger -LedgerCase Scenario -ScenarioFile probes/scenarios/flight-seed.json -MarkerBuildInfo <ledger-build-info.json> -MarkerSource <revision> -Run`
2. The game (PowerShell 7, with no other Space Engineers 2 running):
   `pwsh probes/visible-check/Invoke-VisibleCheck.ps1 -Action OwnerPlay -SeedSave <the printed seed folder>`
   (add `-VerifyOnly` to check the package and stop before any launch; `-Release v0.2.2` or `v0.2.1` plays an older pinned release)
   (optional: `-NotifyCommand <command>` runs when the session ends; see README.md, Safety)

Right before the launch, the pre-launch hold hook runs if `~\.if-prelaunch-hold.ps1` exists (or the file given with
`-PrelaunchHold <file>`): hidden, at most 60 s. A non-zero exit code or a timeout refuses the launch. No file, no hold.
With the meeting hold installed (`scripts/prelaunch-hold/README.md`), exit code 3 means a meeting is on or near and 4 that
the calendar could not be checked. `-HoldPollMinutes N` re-checks while you play and only warns.
OwnerPlay is the only mode where you play: the other modes (Hidden, Driven, R01, R01Preflight) are agent checks; README.md,
Modes, has their exact commands.

OwnerPlay downloads `IndustrialFrontier-0.2.3-se2-4.1.1.84.zip` from the v0.2.3 GitHub release (or takes
`-PlayerPackage <zip>`). It refuses the zip unless its SHA-256 is the published `33f8dc59...618d`, and unless every file
matches `SHA256SUMS.txt` and `build-info.json`. Then it starts the game windowed with that package's plugin only, on a copy
of the seed in its own `-appData`. Your `%APPDATA%\SpaceEngineers2` is not used; the result says whether it changed.

The seed has two empty cargo containers as ports, 2.3 km apart. The Quarry port is beside you. The Foundry port is
straight ahead, the way the ship's nose points. The Exchange is not set up. Your ship is parked about 40 m from the Quarry
port. It has a cockpit, batteries, a gyroscope, atmospheric thrusters on all six axes, and a connector at the nose on the
same conveyor network as its empty cargo container. It is a rough test build: parts sit wherever both blocks have mount
points, so the batteries trail off to one side and the thrusters are off centre. Expect it to drift and turn; the gyro
holds it. Dampeners are off, so press the dampener key once you sit in it. Each
port has a dock pad 20 m away: one connector facing the ship's side, and NOT on the port's conveyor network.

## Checklist

1. Open the panel with **Ctrl+Shift+I**. In Settings, turn on Frontier Exchange trading.
2. Exchange tab: **Set up Exchange**, then Apply.
3. Bind the Quarry port: bind station Quarry, pick the container beside you, Bind port, Apply. The list shows only
   containers that can be ports. A "N nearby containers can't be ports. Why?" line explains the hidden ones.
4. Buy at the Quarry: Quarry, Buy, a quantity (for example 30), Preview, Confirm. The ore lands in the Quarry port.
5. Move the ore into the ship's cargo container by hand (open the port container and the ship's container, then drag).
6. Fly the ship. Dock at the Quarry pad by connector (it locks), then unlock the connector and fly off.
7. Fly to the Foundry, 2.3 km ahead. Dock at the Foundry pad by connector, then **unlock the connector**.
8. Unload by hand into the Foundry port.
9. Bind the Foundry port (Refresh list, bind station Foundry, pick its container, Bind port, Apply). Both bindings show,
   2 km or more apart. If the container is not listed, open the "Why?" line and note its reason.
10. Sell at the Foundry: Foundry, Sell, the same quantity, Preview, Confirm. Note the credits and the Foundry bid.
11. Wait a few minutes (two or three economy ticks). The Foundry bid should drop after your sale, then climb back.
12. Optional: use the panel's own buttons as you normally would (scroll, tabs, Close).

**If a bind or trade is refused, press Copy diagnostics and paste it into a lan-mail.** Every refusal shows a Reason line
and a Copy diagnostics button. Note what you did just before.

Optional checks:

- **Seated presence**: sit in the cockpit within about 10 m of a port and open the panel. Note whether the bind list and
  trades still treat you as near that port.
- **S5 GPS marker**: v0.2.3 ships no marker, so there is nothing to see. Note only if a marker appears anyway.

## Gotchas

- A port reads **Shared**, and binds and trades refuse, whenever anything conveyor-linked is attached to it: a connector,
  a conveyor or a sorter built onto the port, or a ship connector locked onto something on the port's network. The dock
  pads are deliberately separate. If a port says Shared, unlock or remove what touches it and give it a few seconds.
- The panel is **Ctrl+Shift+I** (the hotkey box in Settings can change it).
- The conveyor settle window (about 60 s) now counts from world load. Until it ends the panel shows a checking message; wait.
- v0.2.3 is tested on 4.1.1.84, the current Steam build. If Steam updates the game again and commands read paused,
  Settings has "Allow on untested build"; the OwnerPlay preflight prints the game-build status.

## Stop

- Quit the game normally (menu, Exit). OwnerPlay notices, writes its result and exits.
- Or create the `STOP` file in the work folder (default `%LOCALAPPDATA%\IndustrialFrontier\visible-check\STOP`), or the
  pause file `~\IF-PAUSE`. Either closes the game within seconds (WM_CLOSE, then a kill after 60 s). So does a `cod`
  process starting, or the session cap (`-MaxMinutes`, default 75).
- The cap, STOP and `~\IF-PAUSE` all close the LIVE game, even mid-flight. Only play progress in the disposable save copy
  is lost; your own saves and `%APPDATA%\SpaceEngineers2` are never touched. Five minutes before the cap, `actions.log`
  says "closing in 5 min" and `-NotifyCommand` (if given) gets a `warning` event. For a longer session, start with a
  higher cap, for example `-MaxMinutes 90` (90 is the most).
- A hidden watchdog closes the game too if the OwnerPlay window itself is closed.
- Afterwards, `owner-play-result.json` in the run folder holds the summary from the player plugin's own log: the ledger
  load, the Exchange host and the last bound-port read. Send that and your note.
