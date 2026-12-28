# Generic test scenarios

Dev-only test tooling. Nothing in this folder is in the solution, the Player package or the release gate. The Scenario
ledger case needs the Dev build of the test driver, and it runs only with the hidden launch rules below.

## Purpose

A new test is a scenario file: one JSON document in this folder (schema `if-scenario/1`) that describes a disposable test
world. It names the stations and their ports, ships built from templates, dock pads, the character, the ledger and
Exchange state, inventory seeds, and the gates that decide pass or fail. No new driver or probe code is needed for that.

A scenario that needs a hands-on check with the visible driver also gets a step file under `steps/`. See "Using a seed with the visible driver".

## How it works

1. A scenario file is validated and compiled by `scripts/SE2.Scenario.ps1`. Validation refuses the whole file on the first
   problem, before anything launches. The compiled result is `scenario-plan.json` (schema `if-scenario-plan/1`), written to
   the case's run folder.
2. The **Scenario** spike builds the plan in a fresh, disposable, hidden world (`EmptyWorld` or `SurvivalNOFTUE`). It places
   every entity, seeds inventory, sets up the Exchange and binds ports when the plan asks for them, moves the character, and
   saves. The save is the build save.
3. The **ScenarioCheck** spike loads a COPY of that save under a new run name, with the same plan and the same settings. It
   reads the loaded world and records the same facts. The check copy is never saved.
4. The generic gates (`Get-SE2ScenarioGates`) run over the check's `scenarioVerify` record, together with the build phase
   facts (`Get-SE2ScenarioBuildFacts`).
5. The build save is copied to `saves/<name>-seed`. `<name>-scenario-report.json` is written beside it, in the same `saves` folder.
   Both are kept even when a gate fails, so the failure can be read. The case still fails.

All of it lands under the case's own run folder in `artifacts/se2-playtests/<runId>/`. The seed is at
`saves/<name>-seed` and the report at `saves/<name>-scenario-report.json`.

## The scenario format

Top level (`probes/scenarios/scenario.schema.json`). Unknown keys are refused at every level.

| Member | Required | Default | Notes |
|---|---|---|---|
| `schema` | yes | | Must be `if-scenario/1`. |
| `$schema` | no | | Editor hint only. |
| `name` | yes | | `^[a-z][a-z0-9-]{0,47}$`. Also the seed folder name (`saves/<name>-seed`). |
| `description` | no | | Up to 2000 characters. |
| `world` | yes | | `SurvivalNOFTUE` (a planet: surface placement, gravity) or `EmptyWorld` (empty space). |
| `prefix` | no | `IF-SC-` | `IF-SC-` or `IF-VR-`. Grid and block debug-name prefix. `IF-VR-` keeps the visible check's names. |
| `settleSeconds` | no | 20 | 0 to 300. Wait beside each port before its bind, and before the check reads isolated ports. Use 65 or more when there are bindings. |
| `ledger` | no | see below | `active`, `exchange`, `trading`, `bindings`. |
| `stations` | yes | | 1 to 8 items. |
| `ships` | no | | At most 4. |
| `pads` | no | | At most 8. Stations, ships and pads together: at most 16. |
| `character` | no | | `anchor`, `offset`, `seat`. |
| `inventory` | no | | At most 16 seeds. Disposable fixture worlds only. |
| `gates` | no | | `distances`, `characterMaxMeters`, `maxDriftMeters`. |

`ledger` members: `active` (default true; initializes the ledger from the real fixture market), `exchange` (default false;
sets the Exchange up through the product ExchangeHost; needs `active`), `trading` (default false; writes
`IFExchangeTrading` into the run's own `settings.json`), `bindings` (at most 8; each `{ "station", "port" }`; needs
`exchange`, `settleSeconds` 65 or more, and each port used at most once; a station listed again is rebound to the later port). `station` is a ledger station id
(lowercase, `^[a-z][a-z0-9-]{0,31}$`). The fixture market has `quarry` and `foundry`.

Station members (`stations[]`):

| Member | Default | Notes |
|---|---|---|
| `name` | required | Grid name. |
| `port` | station name + `P` | The port block's name. |
| `block` | `Cargo150` | Port block. Must be a `blocks.json` name with an inventory. |
| `anchor` | none | An earlier station, ship or pad. None means the character's spot at load. |
| `offset` | 0 | `right`, `up`, `forward` in metres (see the frame below). |
| `surface` | true on `SurvivalNOFTUE` | Drop to the planet surface. Ignored on `EmptyWorld`. |
| `lift` | 0 | -10 to 100. Off-planet offset above the site. |
| `facing` | `forward` | `forward`, `right`, `back`, `left`. |
| `isolated` | false | The check requires the port to read Isolated after the settle window. |
| `parts` | none | Up to 8 extra blocks on the port's grid: `name`, `block`, `cell` (the port is at 0,0,0). Not with `isolated`. A connector part can take a docked ship (`dockTo`). |

Ship members (`ships[]`): `name` and `template` are required. `template` is a file name under `templates/` (`atmo-hauler`,
`ion-hauler`). Also `anchor`, `offset`, `surface` (same default as stations), `lift` (off-planet only; on a planet the
ship drops from `dropMargin` above the ground), `facing`, `dampeners` (default true), `owned` (default true; owned by the
local identity), `dropMargin` (0 to 5, default 0.5).

A ship with `dockTo` is built docked. `dockTo` names a connector part of a station (one ship per connector, same connector
type). That connector places the ship, so `anchor`, `offset`, `surface`, `lift`, `facing` and `dropMargin` are refused. The
builder spawns the ship nose to nose with the connector and locks the two in the same step.

Pad members (`pads[]`): `name` is required. `connector` (default pad name + `K`), `block` (default `Connector150`),
`anchor`, `offset`, `surface`, `lift`, `facing`, and `levelWith`. `levelWith` names a ship; the pad sits level with that
ship's resting origin (its connector).

Character members: `anchor` (a grid name), `offset` (`right`, `up`, `forward`), and `seat` (a ship's cockpit block, for
example `SP` for ship `S`). A seated character is checked against the seat, not the offset.

Inventory seeds (`inventory[]`): `block` (a block name, not a grid), `item` (a `blocks.json` items name; `IronOre` is
the only one), and `units` (above 0, up to 100000).

Gates members: `distances[]` (at most 16; `from`, `to`, and at least one of `min` and `max` in metres; `from` and `to`
name an entity, a block, or `character`); `characterMaxMeters` (default 3); `maxDriftMeters` (default 0.25, how far a
ship may move between the two late samples).

### The frame

Offsets are metres along a scenario frame: `right`, `up`, `forward`. The frame is taken from the character at load. An
entity with no `anchor` is placed from the character's spot at load. An entity with an `anchor` is placed from that
anchor's site. Anchors must name an earlier entity, so the order in the file matters.

On a `SurvivalNOFTUE` world, `surface` drops the site to the planet. The probe takes the first of four forward directions
whose downward ray at the first surface entity hits a voxel. A dynamic grid (a ship) is then dropped from `dropMargin`
above the highest ground under its footprint.

`levelWith` copies the resting height of an earlier ship's origin, so a dock pad lines up with that ship's connector.

Build order is stations, then ships, then pads. Each grid's blocks are laid out by `DevShipLayout`, so every block mounts.

### Names

Grid names and block names share one namespace. A station, ship or pad name cannot equal a port, connector or part name,
and a duplicate is refused. Names are `^[A-Za-z0-9]{1,24}$`.

A ship's part names are the ship name plus the template suffix. Ship `S` with the `atmo-hauler` template has `SC`, `SK`,
`SP`, `SB1`, `SB2`, `SG`, `STU`, and so on. Those names are what `character.seat` and gates refer to.

## Block library and templates

`blocks.json` (schema `if-scenario-blocks/1`) maps a block name to the game's prefab id, and an item name to its item
definition id. A scenario or template may only name blocks that are listed there. To add a block, add its prefab id under
`blocks`, using the same id the Dev probes already use. To add an item, add it under `items`.

A template is a file in `templates/` (schema `if-scenario-template/1`). Its `name` must equal its file name. Each part has
a `suffix`, a `block`, a `role` (`cargo`, `connector`, `cockpit`, `battery`, `gyroscope`, `thruster`, `block`), and placement:
`anchor` (an earlier suffix), `side` (`Forward`, `Backward`, `Left`, `Right`, `Up`, `Down`), `thrust` (thrusters only),
or `cell` (a 3-integer cell, each -64 to 64). Thrusters must give a `thrust` direction, and other roles must not.

The templates are placed by `DevShipLayout`, the mount-point-aware planner. It uses each block's own definition to work
out where it mounts, so the layout does not depend on hand-tuned coordinates.

- `atmo-hauler` is known good. It is the B1 FlightSeed ship: a cargo container with a connector on its conveyor network,
  a cockpit, two batteries, a gyroscope, and atmospheric thrusters on all six axes. Use it on `SurvivalNOFTUE`.
- `cargo-barge` is a cargo container with a connector and nothing else (the W3 probe's docked ship). It cannot fly, so it is
  accepted only with `dockTo`.
- `ion-hauler` is the same layout with ion thrusters, for `EmptyWorld`. It is laid out by the same planner. It is proven
  only by the scenario case's gates, not by a flight.

To add a template, write a new file that follows the two above. Check that the suffixes are unique, anchors come earlier,
and every block name is in `blocks.json`. The compiler checks all of this before anything launches.

## Gates

The gate list is built by `Get-SE2ScenarioGates` and `Get-SE2ScenarioBuildFacts` in `scripts/SE2.Scenario.ps1`. A gate
has an `id`, a `pass` flag, and a `detail`. Ids are built from the entity kind (`port`, `pad`, `ship`, `grid`), the entity
name, and the block name.

Build-phase gates (from the build launch's phase facts; each passes when the phase's error type is clean):

- `build:spawn`: the spawn phase has a record and no error type.
- `build:layout`: the spawn phase's layout facts are clean. Layout failures, missing prefabs, grids not in the scene and
  grids off the surface fail here, and the detail names them.
- `build:dock:<ship>`: a `dockTo` ship was locked, and both connectors said so on a later tick (`DockTimeout` otherwise).
- `build:deposits`: every inventory seed was deposited without error.
- `build:setUp`: the Exchange set-up phase is clean (only when `ledger.exchange`).
- `build:bind:<station>`: each declared binding (and rebind) was made without error.
- `build:teleport`: the character moves were clean.
- `build:seat`: the seat phase is clean (only when the character has a `seat`).

Check-launch gates from the loaded save (the `scenarioVerify` record):

- `verifyRecord`: the check wrote a `scenarioVerify` record with no error type.
- `scanNotTruncated`: the scan of the world was not cut short.
- `<kind>:<name>:found`: the grid was found in the loaded world.
- `<kind>:<name>:blocks`: every declared block is present, and the planned block count matches the declared count.
- `connector:<block>:unconnected`: a declared connector reads as not connected in the loaded world.
- `connector:<block>:connected`: instead, for both connectors of a `dockTo` ship.
- `port:<block>:keyed`: a declared port has an Exchange key.
- `port:<block>:isolated`: an `isolated` station's port reads Isolated after the settle window.
- `inventory:<block>`: the seeded IronOre count reads back exactly.
- `cargo:<block>:empty`: a cargo block with no seed has no stacks.
- `ship:<name>:roles`: a ship has every role it needs (cockpit, battery, gyroscope, connector, cargo) and six thrust directions. A ship
  without thrusters needs only the connector and cargo, and has no `powered` gate.
- `ship:<name>:cargoReachesConnector`: cargo can reach the connector on the conveyor network.
- `ship:<name>:powered`: every powerable block of the ship has power.
- `ship:<name>:owned`: an `owned` ship is owned by the local identity.
- `ship:<name>:settled`: the ship moved no more than `maxDriftMeters` between the two late samples.
- `distance:<from>-<to>`: a declared distance is within `min` and `max`.
- `character:found`: the character was found.
- `character:seated:<seat>`: the character is seated in the named cockpit (only with `seat`).
- `character:atSpot`: the character is within `characterMaxMeters` of its declared spot (only with `anchor`, and it is
  measured from the anchor's origin, so the tolerance covers the small gap between origin and site).
- `ledger:active`, `ledger:exchange`, `ledger:trading`: the ledger's mode, Exchange and trading opt-in match the file.
- `ledger:bindings`: the bound stations and keys match the declared bindings exactly (a rebound station: its last port).

The case passes only when the build has no failures and every gate passes. The failed gate ids are listed in the case's
`failure` field and in `<name>-scenario-report.json`.

## Running

From a clean checkout of the revision to run, in PowerShell 7:

```powershell
# 1. The Dev build (compile-only, hash-pinned manifest). It prints the manifest path and the source SHA.
pwsh scripts/Build-SE2Ledger.ps1 -Game2Dir <Game2 folder>
# 2. The scenario (hidden; a few minutes, longer with bindings).
pwsh scripts/Test-SE2Lifecycle.ps1 -Game2Dir <Game2 folder> -Mode Ledger -LedgerCase Scenario `
    -ScenarioFile probes/scenarios/flight-seed.json `
    -MarkerBuildInfo <artifacts\se2-ledger-builds\<id>\ledger-build-info.json> -MarkerSource <revision> -Run
```

`-Game2Dir` may be left out when `SE2_GAME2_DIR` is set or Steam's library list finds the game. `-ScenarioFile` is
compiled before anything launches; a refused file never starts a game. Use it only with `-LedgerCase Scenario`.

The shared launch rules apply to every case here:

- Hidden only. The game window is not shown, and the case never drives the desktop.
- Isolated `-appData`. Each run gets its own appData folder, and its own `settings.json` when trading is on.
- One game at a time. Runs do not overlap.
- Refusal when `SpaceEngineers2` is already running. The script stops rather than attach to a game it did not start.

The script prints `Ledger case Scenario (<name>): seed save <folder>` and the report path on success.

## Using a seed with the visible driver

A seed from this folder can be handed to the visible check. The visible check is documented in
`probes/visible-check/README.md`, including its modes and the commands for them. Its step files live in `steps/` (for
example `r01.steps.json`). A new scenario that needs a visible step adds a step file there, and it does not add driver code.

## Limits and gaps

- Ships come from templates only. Stock ships and blueprint ships are not supported.
- Only `IronOre` inventory seeds are allowed for now: the gates count only IronOre, so a scenario with any other seed item is refused.
- Trading is per run. `trading: true` writes `IFExchangeTrading` into that run's `settings.json` in the isolated appData.
  Nothing is carried over between runs.
- A bind needs `settleSeconds` of 65 or more, because the host has a 60 second settle window.
- Bindings and isolated stations need a planet (`SurvivalNOFTUE`). The game turns a static grid that finds no voxel to
  anchor to into a dynamic one (on by default), and the Exchange binds and reads only ports on static grids. `EmptyWorld`
  has no voxels, so the compiler refuses both there; `space-depot` keeps its ports unbound and `bound-depot` shows a bind.
- A crate with conveyor links binds as a paused port (ADR-010 amendment 9). `crate-linked-tube-bind` binds one, and its
  step file removes the linked block (`remove-block`); `rebind-paused-port` rebinds away from one. Neither has been run.
- `crate-docked-ship-bind` binds a crate with a docked ship; `undock-then-trade` reads the isolation verdict every tick
  while a ship undocks and while a sorter is removed (`server.isolationWatch`). Neither has been run in the game. Not yet
  proven there: that the save keeps the ship docked, that the `connect-ship` and `disconnect-ship` requests work, that the
  connector mounts on top of the crate, and how many ticks the conveyor network lags behind an undock.
- A connector on the crate's conveyors is itself a linked block. Undocking a ship from it leaves the port paused; only
  removing the connector turns it Ready. `crate-docked-ship-bind` checks both. A port that turns Ready on the undock itself
  needs the connector on the same grid but off the crate's conveyors, which is what `undock-then-trade` builds.
- `disconnect-ship` and `remove-block` always start the watch when the grid has a port crate. It fails on one tick that would
  allow a trade while a link is left, on a missed tick, and on a link it could not read.
- `connect-ship` moves nothing: the game docks only connectors already in lock range, and an undocked barge falls out of it.
  No step file uses the request yet.
- The step files here make no trade, because the driver has no server-side trade request. Still to do, with the hidden panel
  requests (`panel-open`, `panel-tab`, `panel-set`, `panel-click`): while docked, a buy and a sell are refused with the crate,
  credits, stock and receipts unchanged; straight after the port turns Ready, one buy moves exactly its units.
- `ion-hauler` is unproven in flight. The scenario case's gates cover its build (space-depot).
- `bound-depot` binds: its hidden run is accepted (v0.2.2 work). It was once refused `ConveyorUnknown` (a refusal
  that no longer exists, ADR-010 amendment 9) because the host's
  settle clock started at the first survey, not at load. The Dev port-facts dump (`server.portFacts`, schema
  `if-port-facts/1`, `dump-port-facts` request, `steps/bound-depot-bind.steps.json`) shows the container's conveyor
  facts for any hidden run. `visible-seed`, `flight-seed` and the ships' gates are proven.
- The ledger is initialized from the fixture market only. Stations are limited to 8 and the fixture market has `quarry`
  and `foundry`.
