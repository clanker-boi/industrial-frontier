# Visible hands-on checks (test-only)

Real game, visible, real panel, real keyboard and mouse. This folder holds the tooling for the R01 real-input check. None
of it is in the solution, the Player package or the release gate; CI runs only its policy test. No Harmony, no
reflection. It runs only with the owner's explicit permission for a visible run, and never drives a game it did not start.
The earlier v0.2.0 one-action-per-call tooling (coordinate clicks, keys, text, and the render-target still and GIF capture
plugin) was removed: nothing here takes or reads a picture.

## B1 owner playtest

[OWNER-PLAYTEST.md](OWNER-PLAYTEST.md): the owner flies by hand on the RELEASED v0.2.1 player package. The hidden
`FlightSeed` case (`Test-SE2Lifecycle.ps1 -LedgerCase FlightSeed`) builds the seed: the VisibleSeed placement, plus one
small player-owned ship parked about 40 m from the Quarry port and a lone-connector dock pad beside each port. Its
`flightSeed` record gates:

- the ship's blocks and thrust on all six axes;
- the empty cargo on the connector's conveyor network;
- the unconnected connector;
- the owner and the distance.

`Invoke-VisibleCheck.ps1 -Action OwnerPlay -SeedSave <folder>` verifies the package against its published SHA-256. It
launches it visibly in an isolated `-appData`, with the same refusals and watchdog as R01. It sends no input and never
moves or focuses the window. It writes a summary from the player plugin's own log. Its run folders are
`artifacts\owner-play\<run>\` under `-WorkDir`.

## R01 real-input check

What it proves, with the shipped panel and real input only: trading is turned on in Settings, the Frontier Exchange is set
up, both stations get a port with the panel's bind flow (the two seeded ports are 2.3 km apart, so the 2 km rule holds),
the player buys at the Quarry and sells at the Foundry with Preview/Confirm, the Foundry bid falls after the delivery and
rises again after an economy tick, the mouse wheel scrolls the panel, and trading is turned off again. Two steps are Dev
stand-ins the panel has no button for: carrying the ore from the quarry port to the foundry port (`haul`) and the 2.3 km
trip (`teleport-foundry`); they are requests to the test probe, not input.

Every step's verdict comes from in-game state that the test probe publishes once a second to the run folder's
`visible-state.json` (ledger mode, credits, station stock, bid and ask, bindings, receipts, port contents and keys, the
character's distance to each port, and the panel's own controls: names, boxes, checked/selected/text). No screenshots.

### Pieces

- `src/IndustrialFrontier.SE2.LedgerDriver/LedgerVisibleProbe.Dev.cs` and `LedgerVisibleUi.Dev.cs` (Dev build only, guarded
  by `LedgerVisibleGuardTests` and the Player package policy): the `VisibleSeed` spike builds the seed (W4's placement); the
  `Visible` spike publishes `visible-state.json` and handles the three Dev requests in `visible-request.json`.
- `Invoke-VisibleCheck.ps1 -Action R01`: the whole check in one call. `VisibleCheck.Verdicts.ps1`: its pure verdicts, the
  click allowlist and the pins the contract test keeps equal to the probe's constants.
- `tests/scripts/Test-VisibleCheckPolicy.ps1`: no personal paths, no capture APIs, the safety checks present, the verdicts
  on synthetic states (PowerShell 7 and 5.1).

### Running it

From a clean checkout of the revision to check (PowerShell 7):

```powershell
# 1. The Dev build (compile-only, hash-pinned manifest).
pwsh scripts/Build-SE2Ledger.ps1 -Game2Dir <Game2 folder>
# 2. The seed (hidden, about 5 minutes). It prints "Ledger case VisibleSeed: seed save <folder>": the VisibleSeed case's
#    OWN run folder, artifacts\se2-playtests\<case run id>\saves\visible-seed (not the suite's run folder).
pwsh scripts/Test-SE2Lifecycle.ps1 -Game2Dir <Game2 folder> -Mode Ledger -LedgerCase VisibleSeed `
    -MarkerBuildInfo <artifacts\se2-ledger-builds\<id>\ledger-build-info.json> -MarkerSource <revision> -Run
# 3. Checks only, then the visible check (about 10-15 minutes).
pwsh probes/visible-check/Invoke-VisibleCheck.ps1 -Action R01Preflight -Game2Dir <Game2 folder> `
    -LedgerBuildManifest <ledger-build-info.json> -LedgerSource <revision> -SeedSave <the printed seed folder>
pwsh probes/visible-check/Invoke-VisibleCheck.ps1 -Action R01 -Game2Dir <Game2 folder> `
    -LedgerBuildManifest <ledger-build-info.json> -LedgerSource <revision> -SeedSave <the printed seed folder>
```

`-Game2Dir` may be left out when `SE2_GAME2_DIR` is set or Steam's library list finds the game. Exit code 0: every step
passed; 1: a step failed; 2: refused or aborted.

### Steps and verdicts

| Step | Input | Verdict (from visible-state.json) |
|---|---|---|
| load | none | Active ledger, no Exchange, trading off, both seeded ports keyed, >= 2000 m apart, character <= 10 m from the quarry port |
| open-panel | Ctrl+Shift+I | `ui.panel` is Open |
| allow-untested (only if commands are paused on this game build) | Settings tab, Allow on untested build | `commandsPaused` false |
| trading-on | Settings tab, Frontier Exchange trading checkbox | checkbox checked, session setting true, `settings.json` IFExchangeTrading true |
| setup | Exchange tab, Set up Exchange, Apply | Exchange exists, no bindings, not paused |
| bind-quarry | bind station Quarry, the candidate row at the probe-measured distance (eligible), Bind port, Apply | quarry binding = the seeded quarry port's key |
| buy-quarry | order Quarry / Buy / 30, Preview, Confirm | one new Applied Buy receipt for 30, credits minus its total, quarry port ore +30, quarry stock -30 |
| haul (Dev) | request | quarry port ore -30, foundry port ore +30 |
| teleport-foundry (Dev) | request | character <= 10 m from the foundry port |
| bind-foundry | Refresh list, bind station Foundry, candidate, Bind port, Apply | both bindings = the seeded keys, distinct, >= 2000 m apart |
| sell-foundry | order Foundry / Sell / 30, Preview, Confirm | one new Applied Sell receipt for 30, credits plus its total, foundry port ore -30, foundry stock +30, foundry bid lower |
| bid-recovers | none (waits up to two economy periods) | tick advanced, foundry bid above its post-sale value |
| wheel | wheel over the tab's scroll area, 3 down then 3 up | scroll offset rises, then falls |
| trading-off | Settings tab, trading checkbox | checkbox, session setting and `settings.json` all false |
| untested-off (only after allow-untested) | Settings tab, Allow on untested build | the checkbox reads unchecked |
| close-panel | the panel's Close button | `ui.panel` is Closed and the screen disposed |
| game-exit | WM_CLOSE | the launcher and engine exit within 120 s |

Combo boxes are opened with a click; the item is clicked when the popup reports its box, else picked with Down/Up and
Enter. Controls below the fold are scrolled into view with the wheel first.

### Safety

- Refuses to start when a SpaceEngineers2 process is already running, the pause file (`-PauseFile`, default `~\IF-PAUSE`)
  exists, a `cod` process is running, free RAM is under 6 GB (`-MinFreeRamGB`), or `<WorkDir>\STOP` exists.
- R01 (and R01Preflight) also refuses while input keeps arriving: it samples the age of the newest input for 5 s, and
  if it never reached 3 s, something is sending input (hands on the keyboard, an input relay, a jiggler). The refusal and
  the preflight's `InputTools` line name running relay and jiggler tools by process name (Deskflow, Synergy, Barrier,
  Input Leap, mouse jigglers). A relay that is only running is not refused; one that keeps sending input is.
- Never takes the foreground: no focus call, foreground lock, thread-input attach or synthetic Alt key. After the world
  loads (the load itself has no input checks, so the PC may be used meanwhile), and after every resume, the run waits
  for the game in front and 5 s without any input before it takes its input baseline. If the game is not in front it
  writes "click the SE2 title bar once" into `<run>\PAUSED` and `actions.log`; that PAUSED goes away by itself once the
  game is in front and input has been quiet. Do not delete it.
- Owns only what it started: the launcher, by pid and start time written to `run.json` right at launch, and the launcher's
  SpaceEngineers2 children (the engine, by pid and start time once its window appears). Every exit after the launch (a
  failed step, an abort, a refusal, no window within 300 s, STOP during the load, Ctrl+C) closes them: WM_CLOSE, then a kill.
- A hidden watchdog, started right at launch, closes them too when STOP or the pause file appears, a `cod` process starts,
  the deadline (`-MaxMinutes`, default 50, plus 3 minutes) passes, or the driver itself dies.
- Every SendInput call and cursor move passes one guard first: STOP, pause file, `cod`, deadline, the owned window (and its
  process) in the foreground and not minimized, no input since the driver's own last one (the GetLastInputInfo tick, and the
  cursor while the panel is open), and for a click or wheel notch the root window under the cursor must be the game. A
  failed guard sends nothing more; a held key or button gets its up event only while the game is still the foreground.
- Then the run pauses: it writes `<run>\PAUSED` and waits. Delete PAUSED once to resume. If the game is not in front
  after that, a second PAUSED appears asking for one click on the SE2 title bar: click it and do NOT delete that one
  (it goes away by itself after 5 s without input). Every human-input pause first logs its
  diagnostics to `actions.log` and `<run>\pauses.jsonl`: which test fired (the input tick or the cursor), the
  GetLastInputInfo tick against the driver's own last-send tick and what it sent, the time since, the cursor against
  where the driver left it, whether the game was in front and the running input tools. A tick a few ms after a driver
  send points at the driver's own stamp; ticks with no driver send near them point at a person or a relay. A step is redone from fresh state only
  if nothing committing was clicked yet; after Confirm, Apply or a settings checkbox went down the step instead waits on
  that click's result, and a receipt that landed during the pause fails the trade step. Nothing is ever clicked twice.
- Clicks only allowlisted panel controls (never Advance, Initialize, Enable, Acknowledge or the bug-report button), the tab
  headers and list items, at the boxes the panel reports. Keys: Ctrl+Shift+I, Ctrl+A, Enter, Up, Down and digits.
- If the game loses the foreground between a key or button going down and its release, the release is deliberately NOT
  sent (it would land in whatever window is in front). So after a PAUSED, Ctrl, Shift or the left mouse button may still
  read as held: tap them once to clear before resuming.
- If every click pauses with "another window is under the click point" on the first run, the likely cause is that the
  game's render window is not the root (GetAncestor GA_ROOT) of the window under the cursor, not a real overlap. Report it
  with the run's `actions.log`; do not work around the check.
- Reads no pixels: no screenshots, no frame capture, no desktop or window reads. The owner's `%APPDATA%\SpaceEngineers2`
  is never used; the result records whether its newest write changed.
- `-Action State`, `Close` and `Kill` (with `-RunDir`) show, close or kill a run's owned processes and nothing else.
- `-NotifyCommand` (R01 and OwnerPlay; default none) runs on every pause, at the end, and (OwnerPlay) 5 minutes before
  the cap. A script block, or text in braces, runs in its own runspace with the arguments event, message and run folder.
  Any other text is a command line for `cmd.exe`, started in a hidden window so it never takes the foreground. Both see
  `IF_VC_EVENT` (`pause`, `warning` or `end`), `IF_VC_MESSAGE` and `IF_VC_RUNDIR`. Treat these as untrusted text: the
  event and message are reduced to letters, digits, space and `.,:()_-` and cut at 200 characters, and `-WorkDir`
  refuses shell metacharacters, but quote them anyway. Either form is waited on for 30 s at most (a script block still
  running then is abandoned), and a failure is only logged. Example: `-NotifyCommand '{ param($e, $m) [console]::Beep() }'`.

### Where files go

Everything goes under `-WorkDir` (default `%LOCALAPPDATA%\IndustrialFrontier\visible-check`; no spaces, never inside the
repo): `STOP`, and one `artifacts\se2-playtests\<run>\` per R01 check with `appdata\`, `deploy\`, `ledger-probe.json`,
`visible-state.json`, `ledger-observations.jsonl`, `evidence\` (a state snapshot per step), `verdicts.json`,
`r01-result.json`, `actions.log`, `pauses.jsonl` (only after a human-input pause), `watchdog.log` and `run.json`.

