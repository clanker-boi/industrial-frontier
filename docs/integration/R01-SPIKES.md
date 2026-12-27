# R01 W1 spike window: S1 to S5, S7 and S8

*Close-out note (December 27): R01 is complete. The W1 to W4 numbers below
were measured on build 26536832. After the game moved to 4.1.1.84, W3 (nine of
ten; the v2 world load was not run) and W4 (eight of eight) were rerun; see the
[v0.2.3 notes](../releases/v0.2.3-NOTES.md). "Next" and "re-check" lines below
describe the day they were written.*

Status: **done.** The static part, the probes and one hidden batch (three
launches, all clean) are complete. Verdicts are under "Results". Spike S6 (PERF-002) is
not in W1. It runs in W3 with the full journal.

The W1b follow-up window (the facts the Player port adapter still needs) ran
on 2026-12-06 on Steam build 26536832, before Keen's 7 Dec update. See
"W1b results" at the end; re-check them after the update.

Rules for this note: signatures only, no method bodies, no game paths and no
raw logs. "Static" means read from the local API index of retail Steam build
26536832 and compiled against the retail assemblies. It does not mean
observed in game.

## How the probes run

| Item | Value |
| --- | --- |
| Harness | `scripts/Test-SE2Lifecycle.ps1 -Mode Ledger -LedgerCase Spikes` (opt-in, never in the default set) |
| Launches | Three hidden, owned launches: **survey** (fresh SurvivalNOFTUE, the only launch that writes, then saves its own run), **reload** (the same save, read only, no save) and **copy** (a copy of that save in a new run folder, read only) |
| Driver | `LedgerDriverConfig.Spike` = `Survey` or `Verify`. It runs alone: no steps, no Fill, no Initialize, no other probe, no multiplayer. Survey needs `-startContent:SurvivalNOFTUE`; Verify needs `-start:IF-R00-<run>` (`IsValidSpike`) |
| Code | `LedgerSpikeProbe.Dev.cs` reads. `LedgerSpikeNative.Dev.cs` is the only spike file that names a native write (`AddItemByDef`, `RemoveItemByDef`, `ModifyCredits`, `GridBuilder.BuildOne`). The contract test pins that call set |
| Thread | One continuation every 2 s: engine `UpdateQueue`, then `server.Scene.MoveToDCS()`, checked with `IsCurrentThreadDCS()`. The marker step runs on the client scene the same way |
| Output | `spikeStart`, `spikeReady`, `spikeS1`, `spikeS2`, `spikeS2Signals`, `spikeS3`, `spikeS4`, `spikeS5`, `spikeS7`, `spikeS8`, `spikeS8Inspect`, `spikeS8Verify`, `spikeDone` in `ledger-observations-<label>.jsonl`. A single failed read is a field (`ok`, `error`), not a `*Failed` phase |
| Evidence | Kept local only, outside the repository. Never committed |

The probe waits for the EDGE-003 crate and the player character to stream in
(at most 90 s), then runs every read once, then samples time for about 30 s
(Verify) or 50 s (Survey).

## S1: durable port binding

**Static finding: there is no persisted, public per-block instance identity.**

| API | Signature (short) | What it is |
| --- | --- | --- |
| `CubeBlockComponent.Definition` | `CubeBlockDefinition Definition` | The GUID in the EDGE-003 key is `Definition.Guid`: the **block type**, shared by every block of that type |
| `Entity.DEntity` | runtime index plus version | A runtime handle, never saved |
| `EntityId` / `ISecureEntityIds` (VRage.Multiplayer) | `new EntityId()` | Runtime client handles, never saved |
| `EntityObjectBuilder` | `Definition`, `KeyedList<Guid, object?> ObjectBuilders`, `DebugName` | The saved entity has no instance GUID |
| `GameEntityExtensions` (Game2.Simulation.Utils) | `TryGetLocalizedDisplayName(this Entity, Func<string,string?>? filter = null)`, `GetDisplayName`, `TryGetOwner(this Entity) : IdentityId?` | Display name and owner |
| `GridPhysicsComponent` | `GridMotionType` (`BodyArgs.Motion`, `Static` and others) | Static grid check |
| `CubeGridComponent` | `GetWorldTransform(Vector3I)`, `VisitAllBlocksWithComponent<T>(Action<T>, bool includeSubgrids)`, `CELL_SIZE = 0.25f` | Discovery and positions |
| `CubeBlockComponent.AABB` | `BoundingBoxI` in cells | Block position inside its grid |

Probe: list every container within 200 m of the character (at most 64),
recording the EDGE-003-style key, grid and block display names, static flag,
distance and runtime handles. The reload and copy launches list them again.

Pass signal: the same key tuple (grid fingerprint, block cell, definition GUID,
slot) and names after reload and after copy, with the runtime handle free to
change. At least one container within 25 m.

Expected verdict: **fallback**. The GUID is stable only because it is a type
GUID, so it cannot be the binding. Bind by grid plus block cell on static
grids, re-verified on load (the R01 S1 fallback).

## S2: port preflight

| API | Signature (short) |
| --- | --- |
| `InventoryComponent` (Game2.Simulation.WorldObjects.Items) | `FixedPoint AddItemByDef(ItemDefinition, int? itemIdx, FixedPoint amount, bool allowPartial = true)` |
| | `ItemStack RemoveItemByDef(ItemDefinition, FixedPoint? amount)` |
| | `FixedPoint CountItem(ItemDefinition)`, `ReadOnlySpan<ItemStack> Items`, `(FixedPoint Max, FixedPoint Current) Mass` |
| | `ConveyorSystemComponent? ConveyorSystem` |
| `InventoryComponent.ItemsChangedSignal` | `Subscribe(Entity, ExternalApi)`, `Unsubscribe(...)`; `ExternalApi(Entity, ItemChange[])`. Dispatched once per tick; handlers must not change inventories |
| `ConveyorSystemComponent` | `HasConnectedSystems`, `IsInventoryRegistered(InventoryComponent)` |
| `InventorySystemComponent` | static `PushAsync`, `PullAsync`, `TransferByDefAsync` returning `Task` (thread not settled statically) |
| `FixedPoint` | `PLACES = 6`, `DIVIDER = 1000000`; explicit to and from `decimal`, implicit from `int` |
| `DefinitionManager` | `TryGetDefinition<T>(Guid, out T)`, `GetDefinitionsOfType<T>()` |

Static facts: capacity is **mass only** (no volume) plus `MaxStacks` slots.
An empty inventory takes a new stack on deposit. Amounts are floored only for
indivisible or non-stackable items. Iron ore is stackable and divisible (mass
1); steel plate is stackable, indivisible (mass 35).

Probe (survey only, on the EDGE-003 crate, mass limit 1050):

1. 2 steel plates into a crate with no steel stack (zero-stack deposit).
2. Withdraw 1.
3. 100 steel plates, all or nothing (over the mass limit).
4. Withdraw 5 when 1 is left (over-withdraw).
5. 1.5 iron ore.
6. Withdraw 0.000001 ore (one quantum).
7. Deposit 0.0000001 ore (below the quantum).
8. 3 steel plates into the empty container of the S8 port.

Each records the reported amount, the count before and after, stacks and mass.
The crate's conveyor state is recorded, and the change signal logs its thread
and any change we did not make.

Pass signal: every observed count delta equals the reported amount; steps 3
and 4 change nothing or report exactly what they did; the quantum step is
exact; no unexplained change signal.

## S3: game time and a periodic server-scene callback

| API | Signature (short) |
| --- | --- |
| `IGameTime` (VRage.Core.Game.GameSystems.GameTimes) | `CurrentGameTime`, `DeltaTime`, `FrameTime` |
| `GameTimeSessionComponent` | implements `IGameTime`; saves `ElapsedTime = FrameTime` in its object builder |
| `Session.TryGet<IGameTime>()` | extension in VRage.Core.Game.Components |
| `WorldTickComponent.Tick` | advances elapsed time only while not paused (static reading) |
| `WorldSessionComponent` (Game2.Game.SessionComponents) | `Pause.IsPaused`, `OwnedSession` |

There is no public per-frame update hook on a session component. The callback
is the timer plus `MoveToDCS` continuation already used by the ledger driver.

Probe: every 2 s, record `FrameTime`, `CurrentGameTime`, wall time, the pause
flag, the queue-to-scene latency and the thread. Reload compares the first
`FrameTime` with the last one saved.

Pass signal: every sample on the server scene thread; `FrameTime` advances
with wall time while not paused; after reload it starts at or above the saved
value. A hidden run cannot pause the game, so "pauses with the game" stays a
static reading.

## S4: presence

| API | Signature (short) |
| --- | --- |
| `PerceivableSessionComponent` (Game2.Simulation.GameSystems.AI.Perception) | `FindNearestPlayerCharacter(Vector3D position, out Vector3D characterPosition)` |
| `Session.GetEntitiesOfType<CharacterComponent>()` | plus `WorldTransformComponent.WorldTransform.Position` |
| `MechanicalBlockComponent` | `IsConnected`, `ConnectedEntity`, `GetConnectedRoot()` (connector fallback) |

Probe: the character position from the entity and from perception; the crate
position from `GetWorldTransform(cell)` and from the block entity's transform.

Pass signal: the two character positions within 1 m, the two block positions
within 1 m, and a plausible crate distance.

## S5: markers

| API | Signature (short) |
| --- | --- |
| `GPSMarker` (Game2.Simulation.GameSystems.GPS) | public constructor; `Name`, `Position`, `AlwaysShow`, `Hidden`, `GPSMarkerType` (`GPSMarkerTypeDefinition`) |
| `IGPSMarkersProvider` | `ObservableList<GPSMarker> Markers` |
| `BlockMarkersClientSessionComponent` (Game2.Client.GameSystems.GPS) | public `Markers` |
| Client session | `GameCoreScene.GameClient?.TryGet<WorldSessionComponent>()?.OwnedSession` |
| Toast | `HudNotification.CreateTextNotification`, `InGameUI.ShowNotification` (client) |

Probe: on the client scene, add one marker at the S8 port to the block-marker
provider's list, check it is still there about 10 s later, then remove it.

Pass signal: added, present, removed, no exception and no logged error. A
hidden window has no screenshot here, so "appears on screen" is not proven by
this run.

## S7: native trader and currency (lead only)

| API | Signature (short) |
| --- | --- |
| `TraderComponent` (Game2.Simulation.GameSystems.Economy, server only) | public `StationDefinition`; static network-story methods `StartInteraction`, `EndInteraction`, `GetItemPrice`, `TryTradeItem(InventoryItemModel, InventoryModel, InteractionInfo, float, TradeTransferDirection, int?)`. Its own credit change is private |
| `PlayerCreditsData : PerIdentityData` | `FixedPoint Credits`; public `ModifyCredits(float | FixedPoint | int)` |
| `IPerPlayerData` (Game2.Simulation.GameSystems.Player) | `GetPerPlayerData<T>(IdentityId)`, `GetIdentityIds()` |
| `TradingServerSessionComponent` | `OnTradeCompletedSignal` |

Probe: count trader components and their station definitions in the world;
read the player identity's credits, add 7 in the survey, read again; reload
and copy read the balance.

Pass signal: an exact +7 that survives reload and copy. That would make the
native balance a candidate display or payout target. The trade path itself is
a client network story and is not used.

## S8: spawn a station grid without patching

| API | Signature (short) |
| --- | --- |
| `GridBuilder` (Game2.Simulation.Utils) | `GridBuilder(Session?, EntityObjectBuilder? grid = null)`, `SetPosition(Vector3D)`, `SetMotionType(BodyArgs.Motion)`, `SetDebugName(string)`, `SetName(LocalizableText)`, `SetOwner(IdentityId)`, `AddBlock(Vector3I, IntegerOrientation, PrefabDefinition)`, `BuildOne()` |
| `IGridPrefabProvider` (Game2.Simulation.GameSystems.GridPrefabs) | `PrefabDefinition GridPrefab` |
| `IEntitySpawner` | `SpawnEntity(...)`, used by `BuildOne()` |

The game's own debug pillar spawn uses the same public path.

Probe (survey only): one static grid named `IF-W1-Port` with one Cargo150
container block, 60 m from the character. Two ticks later: grid component,
static motion, one block, an inventory; then deposit 3 steel plates (S2 step
8). Reload and copy look it up by its debug name.

Pass signal: spawned, static, one block with an inventory, the deposit exact,
and the grid and its 3 plates still there after reload and after copy.

## Results

One hidden batch on 2026-12-06, retail Steam build 26536832, source
`1e881d3`: `-Mode Ledger -LedgerCase Spikes`. The three launches (survey,
reload, copy) each exited 0 with a clean engine shutdown, 0 logged warnings or
errors, 0 focus samples on an owned process, no forced stop and no step error.
The foreground lock was refused (error 5) on every launch, as expected when the
terminal is not in front; the focus monitor stayed on. Raw logs, observations
and saves stay local.

| Spike | Verdict | Evidence (survey, then reload and copy) | R01 fallback now applies |
| --- | --- | --- | --- |
| S1 | **Fallback** (its parts proven) | 34 containers within 200 m. After reload and after copy, all 34 key tuples and their block and grid names are identical, while all 34 runtime block handles change. The GUID in the key is the block definition: three different 1 m crates share it. Discovery on the server scene works, but nothing is within 25 m of the spawn: the nearest container is 62.5 m away, and the EDGE-003 crate is 6.9 km away (FTUE Mining Outpost A). 50 of the 76 grids are static | **Yes**: bind by grid plus block cell, on static grids only, re-verified on load. Discovery radius is a design input (25 m finds nothing at the SurvivalNOFTUE spawn) |
| S2 | **Pass** for every case run; conveyor case not exercised | Exact delta in all 8 operations: zero-stack deposit (new stack), several stacks, over-mass 100 plates (reported 0, nothing changed), over-withdraw 5 of 1 (removed and reported exactly 1), 1.5 ore, a 0.000001 ore withdraw (exact), a 0.0000001 ore deposit (reported 0, nothing changed), and 3 plates into the empty S8 port (new stack). Capacity is mass only. The crate is registered in a conveyor system with no connected systems. One change signal, 118 ms after the operations, on the server scene thread; no change we did not make | **Partly**: widen `FixturePreflight` to zero and several stacks, the mass limit and the 1e-6 ore quantum (so ore is allowed for Q2). Over-withdraw is clamped, not refused, so preflight must check the count first. **Require an isolated port** (`HasConnectedSystems` false): a connected container was not tested |
| S3 | **Pass** (pause from code only) | `FrameTime` advanced 2,000 ms per 2,000 ms of wall time once the world ran; every sample was on the server scene thread; the 2 s continuation stayed regular (15 ms queue latency). Reload and copy start at 688,814,122 ms, above the last survey sample of 688,809,106 ms (the save was about 5 s later). `IsPaused` was false throughout. A hidden run cannot pause, so "pauses with the game" is the code reading. During world streaming `FrameTime` barely moved (about 34 ms in 10 s) | No |
| S4 | **Pass**, with one caveat | The character position is read on the server scene, and perception agrees to 0 m. The spawned grid's position equals the requested one (0 m). It is the same after reload and copy. Caveat: block entities carry no world transform, so the block position has one source only, `CubeGridComponent.GetWorldTransform(cell)`, and the two character sources read the same entity | No. The connector fallback stays in reserve |
| S5 | **Pass** at list level | A marker built from `GPSMarkersConfiguration` (player-made type, icon, colour) was added to `BlockMarkersClientSessionComponent.Markers` on the client scene, was still there 10 s later, and was removed cleanly; no warning or error logged. Not proven: that it is drawn on screen (hidden window) | No. Confirm it is drawn in the first visible playtest; the panel distance and bearing stays the fallback |
| S7 | **Lead: usable native balance** | One `TraderComponent` (Verdure trading station definition). The player identity's `PlayerCreditsData` went from 0 to exactly 7 through public `ModifyCredits`, and read 7 after reload and after copy. The trader's own trade path is a client network story and was not used | Not "ignore": the native balance is a candidate payout or display target. That is a design choice for R01, not a W1 result |
| S8 | **Partial** | `GridBuilder` plus `IEntitySpawner` spawned a one-block Cargo150 grid without patching: static, exactly where requested, inventory mass limit 16,800, and the 3-plate deposit was exact. The grid and its 3 plates survived reload and copy. **But** after reload it was dynamic and 18 m from where it was spawned. The game's `ConvertGridToDynamicWhenNotAnchoredComponent` converts a small static grid that has no voxel anchor, and this one floated 60 m out from the character | Spawning works; a floating port does not stay static. Next: spawn it touching terrain so it anchors, a one-launch follow-up probe with new reviewed source. Until then, use existing static station containers found by S1 |

Fixed after the run (no rerun): the S8 inspect and verify events wrote their
step name into the `phase` field, so they were logged as `inspect` and
`verify`. They now use a `step` field. The data was complete either way.

## S8 follow-up: an anchored port (AnchoredPort case)

Static reading, signatures only:

| Fact | Where |
| --- | --- |
| No per-grid station, anchor or "convert to station" call is public. The motion type at spawn (`GridBuilder.SetMotionType(BodyArgs.Motion.Static)`) is the only switch | `GridBuilder`, `BodyArgs.Motion` |
| `ConvertGridToDynamicWhenNotAnchoredComponent` tests static grids only while `_overrides?.GridsNeedSupport ?? true` | Game2 simulation |
| `StaticGridsOverridesComponent : Component`, `public bool GridsNeedSupport { get; set; } = true`, marked for removal (SE2-19420). It is a **world-wide** session component, so the probe only reads and reports it and never sets it | Game2 simulation |
| The anchor test is a collider query against voxels (`AnchorLayers` Voxels), up to `MaxBlocksToTest` 100000 blocks | content definition |
| `GridBuilder.SetRotation(Vector3 forward, Vector3 up)` orients the grid at spawn; static `GridBuilder.AddBlockToGrid(Entity, Vector3I, IntegerOrientation, EntityObjectBuilder)` grafts a block onto an existing grid with no overlap check. That makes it a lead for building onto an existing static station grid, and it is not used here | `GridBuilder` |

So the only patch-free way to a static port is to spawn the grid so that its
block intersects voxels. The probe (Dev-only `LedgerAnchorProbe`, spikes
`AnchorSurvey` and `AnchorVerify`) spawns four one-block Cargo150 static grids
named `IF-S8-*`, each 8 m from the character horizontally, oriented to the
character's up:

| Variant | Offset along up | Direction | Role |
| --- | --- | --- | --- |
| `Sink025` | -0.25 m | forward | barely touching |
| `Sink100` | -1.0 m | back | half buried |
| `Sink200` | -2.0 m | right | buried |
| `Float30` | +30 m | left | control: must turn dynamic, as in W1 |

The survey spawns only once the character has held still (under 5 cm per 2 s
tick for 3 ticks, and at least 10 s in), so nearby voxels have streamed in, or
at the 90 s timeout (`spikeReady` reports which). Depths are measured from the
character's origin, not from the ground 8 m away, so on a slope a label can be
off; the sampled block world bounds give the real position afterwards.

It samples motion, position, distance from spawn and from its first sample,
block cells and world bounds, and inventory, every 2 s tick from tick 10 to
the window end (60 s in the survey, 44 s after reload and after copy), since
the engine's anchor test first runs 5 to 34 s after a grid appears and then
every 5 s (`spikeAnchorSpawn`, `spikeAnchorSample`, `spikeDone`). It changes no inventory and no world setting. Launches: survey on
`SurvivalNOFTUE` with a save, reload, copy (`-LedgerCase AnchoredPort`).

Pass signal: at least one sunk variant is static and within 0.1 m of its spawn
point in every sample, after reload and after copy, while the control turns
dynamic (proving the converter ran). If the control stays static, the result
is inconclusive, not a pass.

### AnchoredPort result

One hidden batch on 2026-12-06, retail Steam build 26536832, source `20df6ef`:
`-Mode Ledger -LedgerCase AnchoredPort`. The three launches (survey, reload,
copy) each exited 0 with a clean engine shutdown, 0 logged warnings or errors,
0 focus samples on an owned process, no forced stop and no step error; the
foreground lock was refused (error 5) on every launch, as expected. Raw
logs, observations and saves stay local.

**Read this before the harness output:** the harness line
`Ledger case AnchoredPort: passed` (and `status: passed` in its summary)
means only that the probe ran: three clean launches, `spikeDone` reached,
the save written, no focus violation. It says nothing about anchoring. The
spike verdict is the table below, and it is a **Fail**.

The character settled after 16 s (3 still ticks). `GridsNeedSupport` read
`true` (override present, untouched). All four grids spawned static, exactly
where requested, one block with an inventory. Block extents along the
character's up, measured from its origin: `Sink025` -0.75 to +0.5 m,
`Sink100` -1.5 to -0.25 m, `Sink200` -2.5 to -1.25 m, `Float30` +29.5 to
+30.75 m.

| Grid | Survey | Reload and copy |
| --- | --- | --- |
| `Sink025` (partly above ground) | Static until 8 to 16 s after spawn, then **Dynamic**; dropped 0.3 m and came to rest on the terrain (0.357 m from spawn) | Present, Dynamic, at rest |
| `Sink100` (buried) | Static until 16 to 20 s, then **Dynamic**; fell through the voxels along -up, about 10 km in 40 s | Present, Dynamic, still falling at about 600 m/s |
| `Sink200` (buried) | Same as `Sink100`, converted between 16 and 20 s | Same as `Sink100` |
| `Float30` (control) | Still Static at 20 s, then **gone from the scene** between 20 and 24 s | Absent |

| Spike | Verdict | R01 fallback now applies |
| --- | --- | --- |
| S8 anchored | **Fail**. Intersecting voxels does not anchor a one-block Cargo150 static grid: every sunk variant was converted to dynamic within 20 s, and once dynamic the buried ones fell through the terrain. The floating control was removed rather than converted, so the converter's exact criterion is still unknown (it is not plain voxel overlap of this block) | **Yes**: no spawned ports. Bind to existing static station containers found by S1. Next lead, needs new reviewed source and a new window: `GridBuilder.AddBlockToGrid` onto an existing static station grid, and a static read of which block or grid property the anchor test accepts |

**Default plan for R01 (unchanged by this spike): bind ports to existing
static station containers found by S1** (grid plus block cell, static grids
only, re-verified on load). Spawned ports stay out of the plan unless a later,
separately reviewed probe passes.

### Why it failed (static read after the run)

Signatures and behaviour only; no game code is copied here.

- The converter is part of the server grid composite, so every grid built
  from the grid prefab carries it, world station grids included.
- It tests a grid only when the grid is added to the scene, and again only
  when its anchoring voxel is removed or edited, or a removed block lies near
  the anchor point. It is **not periodic**: one test per grid, about
  5 + (hash % 5) s after it appears (hash % 30 under sync loading), plus a 5 s
  wait for the voxel physics near it to be generated. The local log shows
  exactly four "no supporting voxel" results 16, 18, 20 and 22 s after spawn.
- The test applies only while the grid is static and the world-wide
  `GridsNeedSupport` is true (default), and only to grids with 1 to
  `MaxBlocksToTest` (100000) blocks. There is **no exemption** for being a
  station, being connected to a station, or a minimum block count; above
  100000 blocks a grid is simply not tested.
- The criterion is a collider overlap query of the grid's own collider, at its
  world transform, against the voxel layer. Any voxel hit anchors it; none
  turns it dynamic (`SetGridMotion(isStatic: false)`). Other grids it is
  connected to do not count.
- Voxel physics is a triangle surface per chunk; a chunk that is completely
  full or empty gets no collider. A block **fully below the surface overlaps
  nothing**, which is why the buried ports failed the test and, once dynamic,
  fell through the inside of the terrain. `Sink025` was hovering about 0.37 m
  above the ground at its spot (the terrain sloped away from the character),
  so it touched nothing either; it dropped onto the surface once dynamic.
- `Float30` also failed its test (the fourth result, 22 s) and turned dynamic
  after the 20 s sample. It then fell 30 m. It most likely broke up on impact,
  which removes the one-block grid from the scene (the session log has
  metal-block destruction sounds). Not proven, because no sample caught it
  dynamic.

### Follow-up 2 probe: surface spawn (A) and station attach (B)

Same `AnchoredPort` case and spikes, new probe source; one batch of three
launches (survey, reload, copy) in the disposable SurvivalNOFTUE fixture.

- **A, Surface.** After the character settles, a downward ray (public
  `IPhysics.CastRay`, from 10 m above, 30 m long, run in the engine's physics
  DCS as the converter's own query is, then the spawn on a later tick) at 8 m
  from the character
  finds the voxel surface (the first of four directions whose closest hit is a
  voxel). A one-block Cargo150 static grid is spawned centred on that point,
  so its collider crosses the surface. Control `Buried`: the same block 2 m
  fully below that point (top 1.375 m under the surface).
- **B, StationPort.** One Cargo150 block is attached with
  `GridBuilder.AddBlockToGrid` to the nearest static grid with at least two
  blocks within 300 m (never a probe grid), at a free cell face to face beyond
  its +X extent. The converter does not re-test on a block add, so the block
  should share the station's anchor. The station is sampled before the add,
  after it, and after reload and copy: motion, position, its own block count
  and cell bounds (the attached block excluded), and the attached block's
  cells, definition and inventory. The station is followed as the same
  grid whatever its motion, and the attached block is found by name in any
  grid, so a station turning dynamic or the block splitting off into its own
  grid both show. The add is committed at the engine's next block commit, so
  the first after-sample is `since` 1, not the spawn tick. The anchor itself
  is private; static motion and an unchanged position are what can be
  observed.
- **Timing check.** The engine's one-shot test after a grid enters the scene
  takes at most 5 + 29 s (sync loading, which the first batch's 16-22 s timing
  shows applies) plus the 5 s collider wait: 39 s. Every launch samples for
  72 s from the spawn (survey) or from the probe becoming ready after load
  (reload, copy; the grids entered earlier, so this is a lower bound). That is
  the 39 s plus the 15 s margin, with 18 s more for wall-clock versus
  game-time drift. `spikeDone` reports
  `anchorWindowSeconds` and `coversAnchorTest`, and the harness fails the
  launch (`anchorWindowShort`) if the window was short.

Pass signals, each across survey, reload and copy:

| Variant | Pass | Not a pass |
| --- | --- | --- |
| A `Surface` | Static and within 0.1 m of its spawn in every sample, while `Buried` turns dynamic | `Buried` stays static (the test did not run in the window): inconclusive |
| B `StationPort` | The attached Cargo150 block is in the station grid with an inventory; the station stays static, within 0.1 m of its position, and its own block count and cell bounds equal those before the add | The block is missing, lands in a separate grid (a split), or the station changes |

Only the two spawns and the one attach write to the world; no inventory and
no world setting change.

#### Follow-up 2 batch 1: aborted by a focus violation (no data)

Source `802823c`, after two pe-reviewer rounds and green local checks, no
foreign SE2 running. The survey launch failed the focus monitor: an owned
SpaceEngineers2 window was in the foreground for 1 of 46 samples, 11 s
after start, while the game was still starting up (only `pluginLoaded` had
been written; the world never loaded). The harness stopped its own two
processes, and the reload and copy launches never ran. Nothing was spawned,
attached or saved, and there is no A or B result. Per the rules there was no
rerun; a retry needs a new game slot.

#### Follow-up 2 batch 2: survey crashed on the B attach (no result)

Source `5836939` (rebased onto the #81 foreground guard), no foreign SE2
running. The focus guard and monitor saw no owned foreground in 11161
samples (25 ms apart), and the foreground stayed in one non-owned app the
whole run.

The world loaded. The rays found the surface (a voxel, 1.2 m below the
character). Both A variants spawned static, and the B attach went in at
cell `113,-1,-79` on a 324-block static station 67 m away. Then the server
thread logged a block overlap: the cargo block covered cells `111..116` on X,
and the station's own front block sits at X 111. In the same tick it threw a
NullReferenceException in the block octree's neighbour connection update.
The game's crash handler waited on its message box until the harness closed
the game at 300 s. Only the first sample (time 0) was written. The reload and
copy launches never ran, so there is no A or B result. Per the rules there
was no rerun.

Cause: a probe bug. The cell math assumed the block starts at its placement
cell, but a Cargo150 spans cells -2..+3 around it (the same
`-2,-2,-2..3,3,3` the A ports report). `GridBuilder.AddBlockToGrid` does not
check overlap, so an overlapping add can crash the server thread. The fix
has three parts:
- The block's extent is the union of -2..+3 and the box measured on an A
  port, which has one block at cell 0 with the same orientation. A bad or
  empty measurement can only widen the box.
- The block's lowest X cell is placed at the station's highest X cell + 1,
  so it touches the station's +X face.
- Before the add, a read-only check of every station block skips B with
  "B skipped: overlap" if any block shares a cell with the box the new block
  would fill. B is also skipped if a probe block is already on the station.
  A math mistake can now skip B but cannot crash the server thread.
pe-reviewer reviews the fix before the next launch, which needs a new game
slot.

Incidental: A's surface ray and both spawns worked on this run, so the
surface spawn path is unblocked.

#### Follow-up 2 batch 3: A and B both pass

Source `f37c89b`, after pe-reviewer, green CI and no foreign SE2 running. One
hidden batch of three launches: survey (`d8193164`), reload, and copy
(`a0dd80a5`). Each launch exited 0 with a clean engine shutdown, 0 logged
warnings or errors, no forced stop and no step error. The anchor window was
72, 75.9 and 75.2 s (`coversAnchorTest` true each time). Focus: 0 owned
samples and 0 guard detections across all three launches (25 ms sampling).

| Variant | Survey | Reload | Copy |
| --- | --- | --- | --- |
| A `Surface` (centred on the voxel surface hit, 1.2 m below the character) | Static, 0 m from spawn in all 19 samples | Static, 0 m in all 19 | Static, 0 m in all 19 |
| A `Buried` (control, 2 m below the surface) | Static at 10 s after spawn, **Dynamic** by 16 s, then falling | Dynamic, falling | Dynamic, falling |
| B `StationPort` (Cargo150 on the 324-block static station 67 m away) | Attached at cell `114,-1,-79`, box `112,-3,-81..117,2,-76`, face to face with the station's +X face. The overlap check passed (extent measured on an A port: `-2..3`, the same as the default). The block is in the station grid with an inventory | Same block, same cells, inventory | Same |
| Station itself | Static, 0 m from its position, 324 own blocks, own cells `-6,-11,-111..111,32,59`, identical before and after the add | Identical | Identical |

The control turned dynamic inside the window, so the converter ran during
this batch and `Surface` passed it. A reload or copy adds every grid to the
scene again, which re-runs the one-shot test: `Surface` and the station with
the attached block passed it again on both. The batch 2 crash did not recur,
and no "B skipped" was logged.

| Spike | Verdict | R01 fallback now applies |
| --- | --- | --- |
| S8 follow-up 2 | **Pass, both variants.** (A) A one-block Cargo150 static grid spawned at the voxel surface hit stays static through the anchor test, reload and copy, while a fully buried control is converted. (B) A Cargo150 attached with `AddBlockToGrid` to an existing static station grid keeps its cells and inventory, and the station's own blocks, cells, position and static motion are unchanged after the add, after reload and after copy | **Not decided here.** Both spawned-port routes now have evidence: surface spawn (A) and attach to a station (B). The S1 fallback (bind to existing station containers) stays the default until the lead chooses. Caveats: one world and one spawn point; A needs a surface ray hit near the character; B writes into a world station grid and relies on the probe's overlap check, because `AddBlockToGrid` has none |

## W1b plan: follow-up facts for the Player port adapter (W1b case)

Status: **run** (2026-12-06, Steam build 26536832, game 4.0.0.3169). The
owner chose not to wait for Keen's 7 Dec update, so the window ran on the
current build. Results are under "W1b results" at the end. This plan is kept
as written. The "static" notes come from the local API index of the same
build (signatures only). Re-check both the static notes and the results after
the update.

Each case answers one fact the Player port adapter (N1c) needs and the W1
batch did not prove. A case's verdict is a fact, not a game pass or fail:
**answered** means the probe recorded the fact, **inconclusive** means it
could not, with the reason. The harness fails a launch only when the probe
did not finish.

### How the W1b case runs

| Item | Value |
| --- | --- |
| Harness | `scripts/Test-SE2Lifecycle.ps1 -Mode Ledger -LedgerCase W1b` (opt-in, never in the default set) |
| Launches | Three hidden, owned launches, as in Spikes: **survey** (fresh SurvivalNOFTUE, the only launch that writes, then saves its own run), **reload** (the same save, read only) and **copy** (a copy of that save in a new run folder, read only) |
| Driver | `LedgerDriverConfig.Spike` = `W1bSurvey` or `W1bVerify`, with the same rules as Survey and Verify (`IsValidSpike`): alone, single-player, survey on `-startContent:SurvivalNOFTUE` only, verify on `-start:IF-R00-<run>` only |
| Code | `LedgerW1bProbe.Dev.cs` reads. Its writes are all in one SURVEY WRITES region, each method there starts with `if (!Survey)`, and they go through `LedgerSpikeNative.Dev.cs` (spawns, `AttachPort`, `RemoveBlock`, `Deposit`, `Withdraw`) or `DevCharacterPlacement.Dev.cs` (the teleport). `LedgerSpikeGuardTests` pins the region, the call sets and the overlap guard |
| Thread | One continuation every 2 s: engine `UpdateQueue`, then `server.Scene.MoveToDCS()`, checked with `IsCurrentThreadDCS()`. Surface rays run once in the physics DCS, as in the S8 follow-up |
| Output | `w1bReady`, `w1bR1`, `w1bR2`, `w1bSpawn`, `w1bKBaseline`, `w1bKEdit`, `w1bK`, `w1bL`, `w1bLOps`, `w1bI`, `w1bWorld`, `w1bS`, `w1bP`, `w1bT`, `w1bSummary`, `spikeDone` in `ledger-observations-<label>.jsonl` |
| Launch gate | The shared launch gate (engine warnings recorded, not fatal), plus: `spikeDone`, a `w1bSummary`, the survey save on disk, and `coversSplitWatch` true (`w1bSplitWatchShort` otherwise) |
| Recorded | Each launch's `w1bSummary` verdicts, the list of inconclusive cases, and `w1bKeyAcrossSave` (the survey's final key against the key the reload and the copy compute) |
| Evidence | Kept local only, outside the repository. Never committed |

Survey timeline (one tick = 2 s; "since" counts ticks after ready). Ready
waits for the EDGE-003 crate and a settled character (at least 10 s and
3 still ticks, at most 90 s), then for the surface rays.

| Since | Survey step |
| --- | --- |
| 0 | R1, P, world survey (start), R2 on the crate, spawn the isolated port `IF-W1b-Iso` and the K grid `IF-W1b-K` |
| 2 | K baseline (key0, 7 steel marker into P), L operations, I (a) and (b), S start |
| 3 to 6 | K read, then one edit per tick: add N, remove L, remove O (the origin block), remove X (the split) |
| 7 to 39 | K read every 2 ticks (the split watch), I again at 8, teleport at 9, teleport samples at 10, 12, 16, 24 and 32 |
| 40 | Final K, I, L and P reads, world survey (end), summary, `spikeDone`, save |

The verify launches read R1, P, the world survey, the K port's key, L and
I (a) and (b) once, then sample time for 30 s.

### R1 to R3: re-check S1 to S3 first

A game update that breaks a W1 fact shows here before the new cases.

| Case | Question | Method | Answered | Inconclusive |
| --- | --- | --- | --- | --- |
| R1 | Does the EDGE-003 crate still resolve by its S1 key? | `StorageInspector.Inspect` with the fixture key; count static grids and static containers within 200 m | `R1crateResolves` true | The crate did not resolve (record `crateFailure`) |
| R2 | Are S2's exact deltas unchanged? | On the crate: 2 steel in, 1 out, 1.5 ore in, 1e-6 ore out, 1e-7 ore in (survey only) | The first four operations are exact (`R2exact`); the 1e-7 deposit is recorded, not judged | The crate or an item definition is missing |
| R3 | Does FrameTime still advance on the server scene? | Sample `IGameTime.FrameTime` every tick | At least 3 samples, strictly increasing, all on the server scene thread | Fewer samples, or a sample off the scene thread |

### W1b-K: key stability

**Question.** After blocks are added to or removed from a station grid
(including the grid's origin block), and after a grid split, does the
PortKey still resolve to the same container? Do the grid position or the
cell indexing shift? Does the key survive save, reload and copy?

**Method.** The survey casts two downward rays 8 m either side of the
character along the K grid's +X axis (the first of four headings where both
hit a voxel). It spawns:

- `IF-W1b-Iso`, a one-block Cargo150 at the -X hit (the passing S8 follow-up
  A placement);
- `IF-W1b-K`, one static grid built in one `GridBuilder` pass. Cargo150 blocks
  sit at placement cells O `0,0,0`, P `6,0,0`, X `12,0,0`, T1 to T3 `18..30,0,0`,
  and the leaf L at `6,0,6`. P sits on the +X hit. Blocks are 6 cells apart,
  which is the block's extent measured on Iso. If the measured extent is
  larger, the K grid is skipped. The grid position is nudged along up by at
  most 0.3 m, so no coordinate lands within 0.05 m of a half metre (PortKey
  refuses those).

At since 2, the probe finds P by its block name, records key0 (`PortKey.TryFormat`
with the grid position, P's `AABB.Min`, its definition and slot 0) and
deposits 7 steel into P. No other container in the probe holds 7 steel, so
the marker identifies P whatever its key or name. Then it makes one edit per
tick, reading on the next tick:

1. Add N at `6,0,-6` through `AttachPort`. The S8 overlap guard runs first: a
   read-only check of every K block skips the add on any shared cell.
2. Remove L (a leaf).
3. Remove O (the origin block, cell 0).
4. Remove X. This disconnects {P, N} from {T1, T2, T3}. The engine keeps the
   larger part in the original grid, so P moves to a new grid.

Each read resolves key0 against every container slot within 300 m. It
records the number of matches, whether the match is P (the marker holder),
whether it is static and holds 7 steel, the grid holding P, its position and
debug name, P's cell and world position, and the K grid's position, block
count and cells. The split watch keeps reading for at least 54 s after the
split: the new grid's one-shot anchor test can come up to 39 s after it
enters the scene, plus a 15 s margin. The verify launches find P by name or
by marker and compute its key. The harness compares that key with the
survey's final key.

| Verdict | Rule |
| --- | --- |
| Answered | Key0 exists and the split edit was made. The facts are `KstableAfterAdd`, `KstableAfterRemoveLeaf`, `KstableAfterRemoveOrigin` and `KstableAfterSplit`. Each is true when every read after that edit had exactly one key0 match, it was P, static, with 7 steel. Also `KsplitMovedPort`, `KsplitGrid` and `w1bKeyAcrossSave.sameAfterReload` / `sameAfterCopy` |
| Inconclusive | P not found, key0 null (half-metre edge or no position), the K grid skipped (no surface, extent too large) or the split edit not made |

A false `Kstable*` is a finding for N1c (the key breaks on that edit; the
port reads as missing and trades refuse), not a probe failure.

Static, for the reader:

- `CubeGridComponent.RemoveBlock(CubeBlockComponent block)` is the call the
  game's own server delete path makes. For a grid's last block, the game
  removes the whole grid instead, so the probe never removes a last block.
- `CubeGridComponent.GetWorldTransform(Vector3I blockPosition)` = grid position
  + orientation * (cell * 0.25).
- A split serializes each disconnected group and spawns it as a new grid with
  `_Split` appended to the debug name. The largest group stays in the
  original grid.
- Whether a split respawn keeps the cells and the grid position is the open
  fact this case measures.

### W1b-L: stack limits

**Question.** What do the per-definition maximum stack amount and the
container's maximum stacks or slots say for iron ore and steel plate in a
Cargo container, and can public API read them?

**Method.** Read `InventoryComponent.Definition.MaxStacks` (`int?`),
`InventoryDefinition.MaxMass` (`FixedPoint`) and `Mass`, plus each item's
`Flags`, `IsStackable`, `IsDivisible` and `MassPerUnit`. On Iso (survey only):
deposit ore up to half the free mass (at most 1,000,000 units), then 3 steel,
then one more ore unit. Record each delta (exact or not) and the stack count
after.

| Verdict | Rule |
| --- | --- |
| Answered | The container was read: `LmaxStacks`, `LmaxMass`, the item traits, and the stack count after the bulk deposit (one ore stack means no per-stack cap below the mass limit) |
| Inconclusive | Iso missing or an item definition missing |

Static: `ItemDefinition` has no per-definition maximum stack member, only
`Flags` (Stackable, Divisible), `MassPerUnit`, `Type` and `IsRareLoot`
(`LperDefinitionMaxStackMember` is always false). A stackable deposit merges
into the first stack of the same definition. Only mass limits it.
`MaxStacks` refuses a NEW stack once the container holds that many. A
non-stackable item takes one stack per unit, so `MaxStacks` binds it first.

### W1b-I: isolation facts

**Question.** What do `ConveyorSystem`, `HasConnectedSystems`,
`IsInventoryRegistered` and `IsLootGenerated` say for (a) an unconnected
cargo container, (b) one conveyor-linked to another container on the same
grid, (c) one docked through a connector to another grid, and (d) a
world-generated loot container? Does loot refill in a running session?

**Method.** For a container: the four fields, plus public reachability in
both directions:
`ConveyorSystemComponent.IterateReachableInventories(InventoryComponent invStart, ItemDefinition? filterItem, bool followEdgeDirection = true, bool mustContainTheItem = false)`.
The probe counts reachable inventories (capped at 64), split into the same
grid and other grids.

- (a) Iso.
- (b) P on the K grid, whose Cargo150 blocks touch face to face. Read at
  since 2 (before the edits), 8 (after the split) and at the end.
- (c) The world survey looks at every grid (at most 512 grids and 40,000
  blocks) for a grid whose conveyor system links to another grid's, and for
  connected connectors. If it finds one, it reads the first container on
  that grid.
- (d) The world survey records every container with `IsLootGenerated`, with
  the nearest 16 rows (key, block, distance, item total and the conveyor
  fields). It reads the same containers at the end of the window.

| Verdict | Rule |
| --- | --- |
| Answered (a), (b) | The container was present and read, and its inventory was registered in its conveyor graph. An unregistered inventory, for example right after the split, records `reachable` = `unregistered` and leaves the case inconclusive: the engine reads its graph by registered inventory, and the check is a debug-only assertion |
| Answered (c) | The world survey found a docked grid and read its registered container |
| Answered (d) | At least one loot container was found; `lootTotalsChanged` lists those whose item total changed during the window, and `lootLeftScene` those the end survey no longer finds. The end survey walks the scene again and matches containers by key; the probe holds no engine reference across ticks |
| Inconclusive | (c) when the fixture world has no docked grid in range (expected: say so, it is a static fact then); (d) when no loot container is found |

Static, for the reader:

- `ConveyorSystemComponent` is per grid.
- `HasConnectedSystems` is true only when the grid's system links to ANOTHER
  grid's (connectors, rotors and the like call `LinkToConveyorSystem`). So
  false does not prove that a container has no same-grid link; the
  reachability count does.
- `IsLootGenerated` has a private setter. It is set from the object builder
  when an encounter's loot is generated and is never cleared.
- An encounter spawner spawns its bundle once. No in-session refill path was
  found. Whether re-entering a sector generates new encounters was not traced.

### W1b-S: single writer (best effort)

**Question.** Can anything change a port's inventory between the adapter's
read and its write in one scene continuation?

**Method.**

- Static: `Scene.MoveToDCS()` continuations run in `Scene.DoSync()`, which calls
  `PumpAsyncQueue()`. The scene's Tick calls DoSync before and after the job
  pipeline, on the scene thread, one continuation at a time. So no scene job runs between two reads in
  one continuation.
- Probe: two back-to-back snapshots of Iso in one continuation. Then a
  subscription to Iso's `ItemsChangedSignal` for the rest of the window. A
  signal more than 1 s after every one of the probe's own writes counts as
  foreign.

| Verdict | Rule |
| --- | --- |
| Answered | The double read ran: `SdoubleReadEqual`, `SforeignSignals`, `SsignalsOnSceneThread` |
| Inconclusive | Iso missing |

Not provable hidden: that no off-thread writer exists (code using
`MoveToParallel` or the like). Equal reads and zero foreign signals are
consistent with a single writer. They are not a proof. ADR-010's isolation
rule stays the guard.

### W1b-P: presence

**Question.** Which character belongs to `IdentitiesSessionComponent.LocalIdentity`,
and where is it while seated in a cockpit?

**Method.** Read `IdentitiesSessionComponent.LocalIdentity`, `IsPlayerIdentity`
and `GetPlayerIdentityIds()`. The character is the `CharacterComponent` entity
whose `TryGetOwner()` equals LocalIdentity. Record its position, its
`SeatableComponent.CurrentSeat` (seat entity, parent, position) and its
distance to Iso and P, at ready and at the end of each launch.

| Verdict | Rule |
| --- | --- |
| Answered | The character was matched by LocalIdentity (`characterMatch` = `localIdentity`); `Pseated` says whether it sat |
| Inconclusive | No character owned by LocalIdentity |

Static only: the seated position. A hidden run cannot seat the character
without `TrySetPilotAsync`, a network-story path this window does not
exercise. When seated, the pilot gets `EntityParentData { ParentEntity = grid, Offset }`,
so its world transform follows the grid. A seated character's position is
the cockpit's, not a stale walking position. LocalIdentity stays a
single-player lead (AGENTS.md).

### W1b-T: test placement

**Question.** Can a Dev-only test place the character next to a port hidden,
without changing the presence or separation rules?

**Method.** `DevCharacterPlacement.Teleport(Entity character, Vector3D position, Quaternion orientation)`
calls `EntityTransformFunctions.Teleport(this DEntityContext entity, in WorldTransform transform)`,
the call the game's admin teleport story makes on the server. The placement:

- lives in the Dev-only ledger driver (`*.Dev.cs`), and its type name is in
  `scripts/SE2.PlayerPackage.ps1`'s forbidden types;
- runs at since 9 (survey only), moving the character 3 m beyond Iso (away
  from K) and 1.5 m up, keeping its orientation;
- logs the real distances to Iso before and after;
- is followed by samples at since 10, 12, 16, 24 and 32 of the distance from
  the target. A client correction would pull the character back.

| Verdict | Rule |
| --- | --- |
| Answered | The teleport ran and was sampled; `Tstays` is true when every sample is within 3 m of the target (it falls up to 1.5 m) |
| Inconclusive | No character, no surface hit, or no sample |

No presence or separation override exists: tests that rely on the placement
still see the distances the product measures.

### Facts for the N1 binding seam (ExchangeBindHost)

Main now has `IExchangeBindHost` (#90). Its survey lists each container as a
`PortBindCandidate` with the facts below, and `SubmitSetUp` needs the live
iron-ore definition id (D5). This maps each one to the W1b reads that answer
it. "Added" marks a read added for this seam; all of them are Dev-only reads
outside the SURVEY WRITES region. The reference point for every block
distance is the block's `AABB.Min` cell through
`CubeGridComponent.GetWorldTransform` (the cell PortKey uses; W1 S4: block
entities carry no world transform). N1c must use the same point.

| Seam fact | W1b read | Status |
| --- | --- | --- |
| `IsStatic` | `w1bK.key0Static`, `w1bWorld.loot[].static`, S1 static grids (R1); added: `w1bI.gridStatic` | Gathered |
| `IsCargoBlock` | `w1bI.block`; added: `w1bI.blockDefinitionId`, `w1bWorld.containerDefinitions` (every inventory-bearing block definition in the survey with its count, how many are on static grids or are loot blocks, and the nearest grid distance; `containerDefinitionsDropped` if the 48-row cap dropped any) and `w1bWorld.loot[].blockDefinitionId` | Input only: no cargo-container component exists, so the whitelist itself is a design choice for N1c built from this list |
| `ConveyorConnected` | `w1bI` (a), (b), (c): `hasConnectedSystems`, `isInventoryRegistered`, `reachable` and `reachableAnyDirection` (same-grid and other-grid counts); `w1bWorld.loot[]` conveyor fields | Gathered. An unregistered inventory (`reachable` = `unregistered`) must map to null (unknown), not false. Whether the reachable count includes the start inventory is read from (a), the unconnected Iso |
| `IsLootContainer` | `w1bI.isLootGenerated`, `w1bWorld.loot[]`, `lootContainers` | Gathered |
| `DistanceMeters` (player to block) | `w1bP.toIsoMeters`, `w1bP.toPortMeters`, `w1bT`; added: `w1bWorld.loot[].blockMeters` | Gathered. Seated (the "grid they control") is static only, see P |
| `BoundPortDistances` (block to block) | Added: `w1bI.toIsoBlockMeters` (for b, P to Iso; for c, the docked container to Iso) | Gathered for one pair; the rule is plain geometry once the reference point is fixed |
| Iron-ore definition id (D5) | `w1bL.ore.id` (the W1 GUID resolved through `DefinitionManager`); added: `w1bL.oreResolves`, `w1bL.oreCandidates` (item definitions whose name, letters only, contains "ironore"), `w1bSummary.LoreId` and `LoreResolves` | Gathered. If the update changes the GUID, `LoreResolves` is false and the candidates show the new one |

Gaps (not small Dev-only additions here): which block definitions count as
cargo (a design call, above); a seated character's distance (needs
`TrySetPilotAsync`, a network story); `Contents` is read for Iso and P
(`items`, `snapshot`) but not for other candidates beyond loot totals.

### Only visible or static

| Fact | Why |
| --- | --- |
| Seated cockpit position (P) | Seating needs `TrySetPilotAsync`; static read above |
| A docked connector container (I c) | Only if the fixture world has a docked grid in range; otherwise static |
| Loot refill over a long session or a sector re-entry (I d) | The window is about 80 s in one session; static read above |
| No off-thread writer (S) | Cannot be shown by sampling; static read above |
| "Cargo block only" | No dedicated cargo-container component type exists; N1c needs a block-definition whitelist |

## W1b results

One hidden batch on 2026-12-06, retail Steam build **26536832** (game
4.0.0.3169), source `c74239e` (this branch merged with main `dba024f`):
`-Mode Ledger -LedgerCase W1b`, isolated `-appData`, the harness defaults. The
owner chose to run now instead of waiting for Keen's 7 Dec update, so **every
fact below must be re-checked after that update.** Three launches: survey
(`4dc88d47`), reload and copy (`b2010701`). Each exited 0 with a clean engine
shutdown, 0 logged warnings or errors, no forced stop, no step error and 0
focus samples on an owned process (25 ms sampling). No foreign SE2 was
running before any launch. The harness verdict was **passed**. Raw logs,
observations and saves stay local.

Fixed after the run (no relaunch): the runner's `w1bInconclusive` list
compared every summary value with `-ceq 'inconclusive'`. PowerShell turns
the right-hand string into a bool when the left value is a bool, so every
true fact was listed as inconclusive. It now matches string verdicts only.
The real list for this batch is `reload:Ic` and `copy:Ic` (see I c).

### Per case

| Case | Verdict | What was observed |
| --- | --- | --- |
| R1 | **Holds** | The EDGE-003 crate resolved by its S1 key in all three launches. Survey: 79 grids, 55 static, 25 static containers within 200 m |
| R2 | **Holds** | 2 steel in, 1 out, 1.5 ore in, 1e-6 ore out: all exact. The 1e-7 ore deposit reported 0 and changed nothing, as in S2. The crate's mass limit is 1,050 |
| R3 | **Holds** | `FrameTime` increased strictly on the server scene thread in all three launches |
| K | **Stable in every case** | Key0 `port1/<grid pos>/4,-2,-2/<Cargo150>/0`. After adding N, removing the leaf L, removing the origin block O, and the split, every read found exactly one match: P, static, holding the 7-steel marker. Removing the origin block did not move the grid position or renumber cells. The split left T1-T3 (3 blocks) in the original grid and moved {P, N} to a new grid `IF-W1b-K_Split`, which got **the same grid position and the same cell indices**, so the key did not change. It stayed static and resolved for 68 s after the split (past the anchor test). The key was identical after reload and after copy (`sameAfterReload`, `sameAfterCopy` true) |
| L | **Answered** | Cargo150: `MaxStacks` null (no stack-count limit), `MaxMass` 16,800. Iron ore: stackable and divisible, 1 kg a unit. Steel plate: stackable, not divisible, 35 kg a unit. 8,400 ore went into one stack, 3 steel made a second, 1 more ore merged into the first: still 2 stacks, all exact. No per-definition maximum stack member. The iron-ore id `cb651320-…` resolves, and it is the only item whose name contains "ironore" |
| I a | **Answered** | Iso (lone Cargo150): conveyor system present, `HasConnectedSystems` false, registered, not loot, **0 reachable** in both directions. So the reachable count does not include the start inventory. Same after reload and copy |
| I b | **Answered** | P on the K grid: `HasConnectedSystems` false throughout, but **6 same-grid inventories reachable** before the edits (its face-to-face Cargo150 neighbours) and 1 (N) after the split. It was registered again 4 s after the split. P to Iso: 16.0 m |
| I c | **Answered in the survey; late after load** | Survey: 16 grids with cross-grid conveyor links, 6 connected connectors, the nearest about 930 m away. The first container on a docked grid (a static Crate100) had `HasConnectedSystems` true and was registered, but **reached 0 inventories** in both directions. Reload and copy: at ready (6 s after load) **0 grids** reported `HasConnectedSystems`, though the 6 connectors read as connected. About 34 s later all 16 linked grids were back and the docked container was found. The verify verdict is taken at start, so it is inconclusive there |
| I d | **Answered** | 63 loot containers (`IsLootGenerated`), on world station grids (all 16 nearest rows), the nearest about 374 m from the player. Their blocks were Crate100, Barrel125, Locker200, CargoContainer250 and CargoContainer150. No item total changed and none left the scene during the window (about 80 s survey, 30 s verify). Still 63 after reload and copy. No refill seen |
| S | **Consistent with one writer** | The two back-to-back reads in one continuation were equal. 1 change signal, our own, on the server scene thread; 0 foreign signals |
| P | **Answered** | `LocalIdentity` is a player identity and the only one. The character owned by it was found in all three launches. Not seated (a hidden run cannot seat). Its position after the teleport was saved: 3.0 m from Iso after reload and copy |
| T | **Stays** | The teleport placed the character exactly on target (0 m). It then dropped 1.36 m to the ground and stayed there for all samples (about 34 s), 3.0 m from Iso. No pull-back |

### What it means for N1c (the in-game IExchangePortProvider)

| Seam | Consequence |
| --- | --- |
| `PortFor` (resolve a bound key) | The PortKey shape (grid position, the block's `AABB.Min` cell, block definition, slot) holds through block adds, block removes (including the origin block), a split, save, reload and copy. It names no grid entity, and that is what makes it survive a split: after a split two grids share the same position, so resolution must scan the containers in range, match the cell and definition as well as the position, and require exactly one match. Never cache the grid or the block handle across ticks |
| `IPortInventory.Observe` | Reads are stable within one continuation, and the only change signal was our own. Observe and Apply in the same server scene continuation, as planned. Signals arrive on the scene thread |
| `IPortInventory.Apply` | Capacity is mass only for cargo containers (`MaxStacks` null): check `MaxMass - Mass` against units x `MassPerUnit`. Keep a stack check for any definition where `MaxStacks` is not null. Steel is indivisible, so steel quantities should be whole numbers; ore keeps the 1e-6 quantum (R2). Withdrawals are clamped, not refused, so check the count first (S2, unchanged) |
| Isolation check (`ConveyorConnected`) | Use per-container reachability (`IterateReachableInventories`, both directions; 0 means isolated). `HasConnectedSystems` misses same-grid links (I b), and a grid-level true does not mean this container is linked (I c). **New:** right after a world load, cross-grid links come back only after some seconds (none at 6 s, all by about 40 s). A "not connected" read soon after load is therefore not proof. Treat it as unknown until links settle, and re-check reachability at Apply time |
| `MeasurePresence` | Match the character by `LocalIdentity` (single player only, AGENTS.md). Measure to the block's `AABB.Min` cell through `GetWorldTransform`. The seated case is still static only |
| `SurveyBindCandidates` | 20 inventory-bearing block definitions exist in this world, including batteries, connectors, cockpits, weapons, drills, trash bins, generators and the trade and contract terminals. "Has an inventory" is far too broad. The cargo family is the five `*_CargoContainersFunctionalBlockDefinition` blocks seen here: CargoContainer150, CargoContainer250, Crate100, Barrel125 and Locker200. That whitelist is the design call. Loot containers are common (63) and can be told apart by `IsLootGenerated`. Static-grid filtering works (55 of 79 grids) |
| Tests | Dev-only `DevCharacterPlacement.Teleport` is good enough to put the character next to a port in a hidden test |

Limits: one world, one spawn and one split shape (the moved part touched the
ground). The docked container was about 930 m away and had nothing
reachable, so a docked container that does reach another grid was not seen.
Seating, loot refill over a long session and off-thread writers stay
static-only (see "Only visible or static").

## W2 results

These are the results for the R01 W2 integration window: the ten items of
"W2 must verify in game" in `docs/releases/R01.md` (N1c).

| Item | Value |
| --- | --- |
| Date | 2026-12-06, two hidden batches |
| Game build | Retail Steam build **26536832** (game 4.0.0.3169) |
| Command | `-Mode Ledger -LedgerCase W2`, isolated `-appData`, the harness defaults |
| Run 1 | `9814a256`, source `63e68d9`, two launches |
| Run 2 | `648f1318`, source `0a3f818`, two launches |

Run 2 was added after review. Its runner fails a launch unless the key
outcomes are there (`Get-SE2W2OutcomeFailures`): set-up and bind accepted,
buy and sell Applied, the retry replayed, the linked sell refused without a
native write, the dynamic sell refused, and in verify the settle-window
refusal, the replay and no save. A fixture lookup truncated at 512 grids also
fails the launch, and a truncated large-base search is marked inconclusive.
Run 1's evidence passes those outcome checks when re-evaluated, but it
predates the truncation flags, so Run 2 supplies them. Every verdict below
held in both runs; where the numbers differ, both are given.

The owner chose to run on the current build, so **every fact below must be
re-checked after Keen's next update.**

The two launches of each run:

- **Survey:** a fresh `SurvivalNOFTUE` world. It is the only launch that
  writes, and it saves its own run.
- **Verify:** loads that save and trades through the product host only. It
  never saves.

All four launches:

- exited 0 with a clean engine shutdown;
- logged 0 warnings or errors;
- had no forced stop and no step error;
- recorded 0 focus samples on an owned process (25 ms sampling).

No foreign SE2 was running before any launch. The harness verdict was
**passed** in both runs, with no truncation and nothing inconclusive. Raw logs, observations and saves stay local.

### How the W2 case runs

| Item | Value |
| --- | --- |
| Harness | `scripts/Test-SE2Lifecycle.ps1 -Mode Ledger -LedgerCase W2` (opt-in, never in the default set) |
| Opt-in | The run's own `settings.json` in its private `-appData` holds `{"IFExchangeTrading":true}`. Nothing else is set |
| Driver | `LedgerDriverConfig.Spike` is `W2Survey` or `W2Verify`. `W2Survey` runs with `Initialize` on `-startContent:SurvivalNOFTUE` and saves `IF-R00-<run>`. `W2Verify` runs without initializing on `-start:IF-R00-<run>` and never saves (`IsValidSpikeSave`) |
| Code | `LedgerW2Probe.Dev.cs` drives the **product** `ExchangeHost` over the Dev panel's retail provider, the way the panel does (details below) |
| Dev lever | `ForcedBind` (details below) |
| Fixtures | Seven unpowered grids, 8 m apart around the spawn (listed below) |
| Evidence | Kept local only, outside the repository. Never committed |

How the probe drives the host:

- Every 2 s it calls `CapturePorts` and `CaptureBindCandidates` on the engine
  queue.
- It then calls `SubmitSetUp`, `SubmitBind` and `Submit`, with a confirmation
  from `ExchangePanelView.Preview`.
- Its own world writes are the fixture spawns (through
  `LedgerSpikeNative.SpawnBlocks`), two ore seeds and the teleports. They all
  sit in one SURVEY WRITES region behind `if (!Survey)`.
- Every fixture lookup and the large-base search record whether they stopped
  at 512 grids (`truncated` in `w2Survey` and `w2Teleport`, and three
  summary fields).
- `LedgerW2GuardTests` pins that region, the call sets and the Dev-only
  provider accessor. The Player package forbids the new types.

The Dev lever measures the **trade-time** refusals of a linked port and a
dynamic port:

1. The probe first tries the real host bind, which must refuse.
2. It then binds the port through the ledger's `BindPort` with stated facts.
   This is `ForcedBind`, used twice, and no port I/O happens there.

`ForcedBind` writes forged bindings into the disposable survey save and
bypasses the host's gates. It runs in the survey launch only.

The fixtures:

| Grid | Blocks |
| --- | --- |
| `Iso` | A lone Cargo150 |
| `Link` | Two Cargo150, face to face |
| `SortB` | Cargo150, built Sorter150, Cargo150 in a row |
| `SortU` | The same row, with the sorter at 5 % build |
| `SortD` | The same row, with the sorter at 30 % health |
| `Dmg` | Two Cargo150, the second at 30 % health |
| `Dyn` | A Cargo150 on a dynamic grid |

### Per item

| # | Verdict | Short result |
| --- | --- | --- |
| 1 | **Pass** | Buy and sell Applied, retry replayed, same after reload |
| 2 | **Pass** (dynamic port: refused at presence) | All three refused before any write |
| 3 | **Pass** | All 12 containers listed, with the right bound-port states |
| 4 | **Not covered** | A hidden run cannot die and respawn |
| 5 | **Partly** | Unpowered sorter reads Shared; switched-off conveyor and docked ship not covered |
| 6 | **Pass** (same-grid links) | Links back at the first sample; the settle window still held |
| 7 | **Pass** | Every display name resolved |
| 8 | **Pass** | Lone Cargo150: physical test false, read Isolated after settle |
| 9 | **Pass** | Damaged or unbuilt sorter and damaged container all read Shared |
| 10 | **Measured** | Median 0.46 to 0.55 ms at the fixtures; 5.4 to 8.6 ms next to a 4,150-block base |

**1. Buy and sell.**

- Set-up was accepted.
- The real host bind of `Iso` was accepted once the settle window had passed
  (64 s).
- Buy 5 iron ore: **Applied**. The port went from 0 to 5, cost 18.48 credits,
  the native write ran once, and verification found no failure.
- Sell 2: **Applied**. The port went from 5 to 3, for +6.07 credits.
- Retrying the buy confirmation was answered as a **Replay**. `NativeInvoked`
  was false and the ore did not change.
- After save and reload, the binding and both receipts were back. Replaying
  the saved sell receipt gave a Replay. A buy of 1 after the settle window was
  **Applied** (3 to 4).
- No native exception: 0 logged warnings or errors and 0 step errors in both
  launches.

**2. Refusals before any write.**

- **Linked port.** The real bind refused with `ConveyorConnected`. The
  force-bound trade refused with `PortRejected` / **NotIsolated**.
  `NativeInvoked` was false and the 10 ore were untouched.
- **Settle window.** The first trade after the reload, 0 s into the
  provider's session, refused with `PortRejected` / **WritersUnknown**.
  `NativeInvoked` was false. In the survey launch, the bind inside the window
  also refused, with `ConveyorUnknown`.
- **Dynamic grid.** The real bind refused with `NotStatic`. The force-bound
  trade refused with **`PresenceUnknown`**, before the port read, and
  `NativeInvoked` was false.

The dynamic refusal does not match R01's "port unavailable" wording. The
presence step runs first. It resolves the port by key, and keys only match
static grids, so presence cannot be measured. It is still a refusal before
any write. The force-bound dynamic port also reads **Unknown** as its
bound-port state.

**3. Survey listing.**

- All 12 fixture containers were listed, each with the right static flag and
  display name.
- There were 0 foreign containers: the spawn has no other container within
  50 m.
- Bound-port states: `Iso` read **Empty** after the bind and **Occupied**
  after the buy. The force-bound dynamic port read **Unknown**.
- For the cost, see item 10.

**4. Presence after death and respawn: not covered.** A hidden run cannot die
and respawn without driving the character, and the probe has no damage path.
Presence read right everywhere else, always matching the bound key:

| When | Distance |
| --- | --- |
| After the teleport | 3.24 m |
| Before and after the trades | 2.62 m |
| At the large base | 123.9 m |
| After reload (the saved position) | 2.62 m |

The character was never seated: a hidden run cannot seat.

**5. Docked ship and switched-off conveyor: partly.**

- **Unpowered sorter** (built, no power on the grid): items still flow
  through it, with 2 inventories reachable, so the port reads
  conveyor-connected (Shared).
- **Switched-off conveyor: not covered.** This build exposes no on/off field
  on the functional block's object builder, and the probe has no toggle API.
  By construction, the provider's physical test counts built conveyor edges
  and ignores enabled flags, so a switched-off link should still read linked.
- **Docked ship: not covered.** Docking needs a connector lock, which the
  probe must not request. W1b (case I c) found a docked container with
  `HasConnectedSystems` true and 0 reachable inventories. N1c reads exactly
  that case as Unknown.

**6. Settle window after a load: pass for same-grid links.**

The settle seconds below and in item 1 are approximations derived from the
probe's 2 s ticks, not wall-clock readings.

- After the reload, every same-grid link was readable at the first sample,
  11 s after the probe started.
- The settle window still held `Iso` at Unknown until the provider's session
  was 60 s old.
- `Iso` read Isolated at 68 s (Run 1) and 66 s (Run 2) in the verify
  launch: the next 2 s refresh plus the panel's refresh delay. In the survey
  launches it was 60 s.
- No cross-grid link exists near the spawn, so cross-grid recovery was not
  re-measured. W1b measured it at about 34 to 40 s, inside the 60 s window.

**7. Display names: pass.** Every container resolved its display name,
`Cargo Container 1.5 m`, from both the provider and the raw reader. The space
before "m" is a no-break space (U+00A0).

**8. Lone Cargo150: pass.** For `Iso`, the physical test was **false** and 0
inventories were reachable, at every sample in both launches. It read
**Isolated** once the settle window had passed.

**9. Damaged or unbuilt sorter, damaged container: pass.**

| Port | Reachable inventories | Physical test | Reads |
| --- | --- | --- | --- |
| Behind the unbuilt sorter (5 % build) | 0 | true | Shared |
| Behind the damaged sorter (30 % health) | 0 | true | Shared |
| Next to a damaged container (30 % health) | 0 | true | Shared |
| The damaged container itself | — | — | Shared |

Reachability alone would have called the first three isolated. The physical
test is what keeps them out.

**10. Survey cost per refresh.** Each sample is one full
`SurveyBindCandidates` call on the server scene: the nearby scan, including
`GetCubeBlocks`.

| Where | Run 1 | Run 2 |
| --- | --- | --- |
| At the fixtures (47 samples) | median **0.46 ms** (0.36 to 1.87) | median **0.55 ms** (0.36 to 1.09) |
| Next to a **4,150-block** static base | **5.41, 5.67, 5.71 ms** | **8.26, 8.37, 8.64 ms** |

The base was the largest static grid within 3 km of the grids scanned. Run 2
proves the scan saw them all: it covered 90 grids, below the 512 cap, and
was not truncated. The base was 124.5 m from `Iso`, and the character stood
3 m above it. The two runs differ by about 50 % on the same base, so treat
one refresh as 5 to 9 ms on this machine.

The panel composes once a second (`LedgerPanel.Update`). With the opt-in on,
that means about one 5 to 9 ms server-scene hitch a second near such a base. The
source suggests this happens whenever a world is loaded, whether or not the
screen is open. It needs a throttle, or a rule to survey only while the
Exchange screen is open, before Player.

**Follow-up (done after W2).** The host now surveys only while the panel is
open on its Exchange tab: once when the tab opens or the player presses
Refresh list, otherwise at most once every 5 s, and never while the panel
is closed. In between, the panel shows the last list with its age. See
`docs/releases/R01.md`, "W2 follow-ups". Not re-measured in game.

**Capture thread (R01 gate).** Every native capture of the ledger component
ran on the server scene. That includes the capture for the save after the
host trades (revision 9, a 0.75 s save). This was the Dev build driving the
product host, not the Player build.

### Bugs

No bug was found in the N1c provider or the host.

The harness needed fixes during the window, all made before the first game
start. The pe-reviewer findings:

- seed the ports one tick after the spawn;
- wait for the falling dynamic grid's key to settle;
- keep large-base samples out of the fixture timing;
- complete with the summary when set-up is refused;
- move early-refusal completions to the server scene;
- never go ready while the rays are still writing;
- reject a save name on any Verify spike.

Separately, the survey launch cap was lowered because the launch timeout
limit is 600 s.

After review, two more fixes, which Run 2 tested:

- the runner asserts the key outcomes, not just a finished probe;
- fixture lookups and the large-base search record 512-grid truncation.

### Still uncovered

- Presence after death and respawn (item 4).
- A real switched-off conveyor and a docked ship (item 5).
- Cross-grid link recovery after a load (item 6): W1b timing only.
- Seated presence.
- The panel's own buttons. The probe calls the same host methods and
  `Preview` that the panel calls, but not through the UI.
- The Player build: W2 ran the Dev pair.
- The large-base survey cost comes from one base in one world, and varied
  by about 50 % between the two runs.

## W3 results

These are the results for the R01 W3 acceptance window. The window runs
Dev-only probe cases in the hidden harness, and every case asserts concrete
outcomes. A truncated or unknown fixture scan fails every case.

**Verdict: all ten W3 cases passed in Run 4** (source `beeb710`, all seven
launches in one batch). Runs 1 to 3 found one product bug (fixed) and five
harness faults (fixed). Each failed case was rerun only after a source
change.

| Item | Value |
| --- | --- |
| Date | 2026-12-07, four hidden batches |
| Command | `-Mode Ledger -LedgerCase W3`, isolated `-appData`, with `-ImportLedger*` set to the phase 6 v2 save (revision 177) for V2Load |
| Run 1 | `c3f1786`. Survey, perf and kill ran, then the runner threw (harness, fixed). The survey's Iso bind refused `ConveyorUnknown` (see Bugs) |
| Run 2 | `f1998b8`. Survey and perf completed. Claude Code stopped the runner during the kill launch because the machine was low on memory (another program was using 7.3 GB) |
| Run 3 | `93f4380`. All seven launches ran. Eight cases passed; Uncertain and NeverEnabled failed on harness verdicts (see Bugs) |
| Run 4 | `beeb710`. All seven launches ran and **all ten cases passed** |
| Evidence | Kept local only, outside the repository. Never committed |

Before every batch there was no foreign SE2, no `IF-PAUSE` file and no other
heavy program. A watcher checked for the last two during runs 3 and 4.
In Run 4 every launch logged 0 warnings or errors and recorded 0 focus
samples on an owned process. Every launch exited 0 with a clean shutdown,
except the kill launch, which was force-stopped by design. The owner ran on
the current game build, so **every fact below must be re-checked after Keen's
next update.**

### How the W3 case runs

| Launch | What it does |
| --- | --- |
| `W3Survey` | A fresh `SurvivalNOFTUE` world. It spawns the fixtures and runs these checks: the switched-off conveyor, the docked ships (connector), the Iso trades, and bound-port read timing next to the fixtures and next to a large world (a lattice of 300 extra grids and a 2048-block base). It then measures presence before death, while dead and after respawn, and saves its run |
| `W3Perf` | Loads that save. It calls the panel-rate `CapturePorts` every second and times the reads. It then runs six 10 s ABA windows (trading on/off ×3, an in-memory setting only) and records the frame stats and the capture counts. It never saves; the save manifest is compared |
| `W3Kill` | Loads the save, applies one buy with a fixed nonce, and is force-stopped as soon as the result is in, before any save. The save manifest is compared around it |
| `W3Reload` | Loads the killed save. It runs the killed order again (same order id) and retries it. Then a limit trip, then an Uncertain verification through a lying port wrapper (the session quarantines). Then a buy while quarantined (both the panel's Preview and the host must refuse), the Uncertain replay, Acknowledge, and a trade after it |
| NeverEnabled | The Untouched flow (fresh world, ledger never enabled, start autosave loaded with no plugins), with trading on |
| V2Load | The phase 6 v2 save loaded with trading on; the save must stay byte-identical |

`LedgerW3GuardTests` pins these:

- the probe's write surface;
- the one `port.Apply` pass-through;
- the single in-memory settings write;
- the Dev-only accessors.

The Player package forbids the new types.

### Per case (Run 4)

| Case | Verdict | Key numbers |
| --- | --- | --- |
| PERF-002 | **Pass** | See below. Also passed in Runs 2 and 3 |
| Switched-off conveyor | **Pass** | Sorter disabled, port read **Shared** (reach 2, physically linked). Bind refused `ConveyorConnected`. Same in Runs 1 to 3 |
| Docked ship | **Pass** | Before docking, Isolated. Connector connected: **Shared** (reach 6). The bound sell refused `PortRejected/NotIsolated`, with port ore 10→10 and ship ore 10→10. Second ship docked: Shared (reach 6), and the rebind refused `ConveyorConnected`. Same in Runs 2 and 3 |
| Presence after death | **Pass** | Dead (no live character): no reading, and the buy refused `PresenceUnknown`. The game respawned on its own within 2 s. Every reading after that is the live character's own distance, never the corpse's (`presenceNotLiveCharacter` 0). After the respawn, presence was re-measured at 2.578 m and the buy Applied. Needed the product fix below |
| Forced stop after an applied, unsaved trade | **Pass** | Kill launch: buy Applied (order `…9000057334b494c4c`, ore 6→11, credits 977.79→958.92), then force-stopped. No save request, and the save manifest is unchanged. Reload reads revision 8, the survey's own end, so the killed trade is gone. The same order id applied **once** (ore 6→11, not 16) |
| Op id replay | **Pass** | Survey: the retry replayed with no native call (ore change 0). After the reload: the retry of the killed order id replayed with no native call (ore change 0) |
| Limit trip | **Pass** | Buy limit 0.01 below the quote: refused `DomainRejected` ("Price rose above your limit."), no native call, ore change 0, mode Active |
| Uncertain quarantine | **Pass** | The lying port made verification fail (`targetDelta`), so the trade came out Uncertain/`StationUncertain`. The native write ran (ore 11→12), credits stayed 958.92, and the mode went to Quarantined. While quarantined, Preview refused ("The Exchange is quarantined…"), and the probe's own order was refused by the host (`Quarantined`, no native call, ore 12→12). The replay stayed Uncertain and never re-ran. Acknowledge was accepted and resumed the session; the next buy Applied (ore 12→13, credits 955.11, receipts 5, revision 13) |
| NeverEnabled | **Pass** | Trading on (the host notice said so, exactly once), and 0 other Exchange log lines. The Untouched verdict held: the world was never enabled or declared, and the plugin-free load was observed |
| V2Load | **Pass** | Revision 177. The loaded and saved SHA are both `002CCE9D…F6C51B`, so the save is unchanged |

Reuse: R00 PhysicalRoundtrip covers a forced stop with an unsaved ledger
change, W2 covers replay after a reload, and R00 Untouched and V1Load cover
the load mechanics without trading on. W3 reran each of those points with
trading on and an op id, rather than relying on the older runs.

### PERF-002

The three bound-port reads (`PortFor`, `Observe`, `MeasurePresence`) are timed
on the server scene. Times are medians in ms, per read, for the Quarry port.
A refresh is all three reads for every binding.

| Run | Where | Grids / blocks | PortFor | Observe | Presence | Per refresh |
| --- | --- | --- | --- | --- | --- | --- |
| 4 | Fixtures | 65 / 14734 | 0.072 | 0.075 | 0.106 | 0.51 ms |
| 4 | Large world | 329 / 17045 | 0.147 | 0.149 | 0.190 | 1.01 ms |
| 4 | Perf load | 76 / 16792 | | | | 0.43 ms |
| 3 | Large world | 340 / 25104 | 0.178 | 0.178 | 0.236 | 1.16 ms |
| 2 | Large world | 369 / 21497 | 0.236 | 0.252 | 0.326 | 2.05 ms |

At about 1 refresh per second while the panel is open, the cost is 1 to 2 ms
per second, even next to more than 300 grids. The worst p95 for one port's
refresh was 1.6 ms (Run 2, the base binding).

Frames: three ABA pairs of 10 s windows, at 60 FPS. With trading on, every
capture read ports; with trading off, none did. On − off differences:

| Run | Update p50 | Update p95 | Present p50 | Present p95 |
| --- | --- | --- | --- | --- |
| 4 | +0.009 ms | +0.004 ms | 0.000 ms | +0.001 ms |
| 3 | +0.007 ms | +0.006 ms | −0.001 ms | +0.002 ms |
| 2 | −0.006 ms | −0.020 ms | +0.001 ms | −0.021 ms |

No measurable frame impact. In Run 4 every difference is within ±0.01 ms,
and across Runs 2 to 4 within ±0.03 ms, of a 16.67 ms frame.

The harness now fails the PERF case unless it has exactly 3 trading-on and
3 trading-off windows. It also fails when the on − off p95 difference
(update or present) is missing or above 1.0 ms. That is about 30 times the
largest difference seen and about 6% of a frame. There is no absolute
frame-time limit, because the absolute p95 follows vsync and the machine.

Limits:

- The 300 lattice grids were not in the reloaded world (76 to 97 grids). So
  the frame windows ran next to the 2048-block base, not next to 300+ grids.
  The 300+ grid numbers are the survey's read timing.
- In Run 2's perf load the forced base binding (a Dev lever) did not resolve
  after the reload ("1 of 2 bound").

### Bugs

Product:

- **Presence read the corpse, then nothing.** This was in
  `src/IndustrialFrontier.SE2.Plugin/ExchangePortNative.cs`,
  `LocalPlayerPosition` (lines 182-198 before the fix).
  - In Run 1, straight after the death, the owned corpse alone measured
    presence at 2.624 m, with alive 0. That is a stale reading while dead.
  - After the game's respawn the corpse stayed owned. Two owned characters
    left presence unknown until the body despawns.
  - **Fixed** (`f1998b8`): a character whose `CharacterLifeComponent` reads
    `IsAlive` false is skipped. An unreadable life state still counts.
  - A source guard is in `ExchangePortAdapterTests`. Runs 2 to 4 showed the
    fixed behaviour.
- **Unexplained, seen once: the settle window never closed in Run 1's
  survey.**
  - The Iso port read Unknown for over 100 s after the provider's first read,
    with reach 0 and no physical link.
  - So the real bind refused `ConveyorUnknown`, and the kill had no Quarry
    binding.
  - From Run 2 on, the probe records per-sample clock evidence
    (`w3SettleSample`). In Runs 2 to 4, Iso read Isolated at about 62-64 s,
    with wall and game time in step.
  - Not reproduced. If it comes back, the samples say which clock held it.

Harness, all fixed before the next run:

- `Test-SE2Lifecycle.ps1` threw on an empty `w3KillReady` lookup (Run 1).
- The presence verdict counted the game's auto-respawned live character as a
  reading while dead (Run 2). Dead now means no live owned character, and a
  separate count fails any reading that is not the live character's distance.
- Uncertain (Run 3): while quarantined the panel's Preview refused, so the
  host was never asked. The probe now builds the order itself after the
  Preview refusal, and the case requires both refusals.
- NeverEnabled (Run 3): the one Exchange log line was the plugin-load host
  notice ("Exchange host: retail port reader; trading on in settings."),
  which touches no world. It is excluded from the activity count and required
  exactly once.
- The Dev respawn request reports `NoRespawnComponent` (a no-op): the game
  respawns by itself. The case does not depend on the request.

### Still uncovered

- **The owner check:** a real haul through a connector in a normal window.
  The hidden run docks a spawned ship by `TryConnect`, not by flying.
- Seated presence, the panel's own buttons and the Player build, as in W2.
- The frame windows next to many grids (see the PERF-002 limits).
- Run 1's settle-window stall, if it recurs.

## W4 results

These are the results for R01-WRAPUP item A1, the W4 "two-station loop"
hidden case. The case uses the Dev-only probe `LedgerW4Probe.Dev.cs` with the
`-Mode Ledger -LedgerCase W4` harness, and every case asserts concrete
outcomes. A truncated or unknown fixture scan fails every case.

**Verdict: all eight W4 cases passed the strengthened verifier in Batch 3**
(source `cf1ca2e`, one batch of two launches). The strengthened verifier
requires evidence the first two batches did not collect, including exact
full-ring timings and observed haul deltas. Earlier, all eight passed the
original verifier in Batch 2 (`fdbcb75`). Batch 1 found a harness fault, and
Batch 2 changed the economy seed and reran after that source change.

| Item | Value |
| --- | --- |
| Date | 2026-12-07 (Batches 1 and 2) and 2026-12-08 (Batch 3) |
| Command | `-Mode Ledger -LedgerCase W4`, isolated `-appData`, pinned `Build-SE2Ledger.ps1` manifest of the clean candidate |
| Batch 1 | `ee03450`. Both launches ran, and seven cases passed. PriceResponse failed because the foundry stock never fell (a harness fault; see Bugs) |
| Batch 2 | `fdbcb75`. Both launches ran and all eight cases passed the original verifier |
| Batch 3 | `cf1ca2e` (strengthened verifier and probe fields). Both launches ran and **all eight cases passed** |
| Evidence | Kept local only, outside the repository. Never committed |

Before every batch there was no foreign SE2, no `IF-PAUSE` file, no `cod`
process, and more than 12 GB of memory was free. A watcher checked for
`IF-PAUSE` and `cod` throughout each run, and neither appeared. Every launch
exited 0 with a clean engine shutdown and no forced stop. Every launch also
recorded 0 focus samples on an owned process. The owner ran on the current
game build, so **every fact below must be re-checked after Keen's next
update.**

pe-reviewer reviewed the probe twice before the first launch. The first
round found that the floating foundry site (250 m up, beside a pad) would be
converted to dynamic by the one-shot anchor test, as S8's `Float30` was. It
also found the economy race described below. Both were fixed before
`ee03450`.

### How the W4 case runs

| Launch | What it does |
| --- | --- |
| `W4Survey` | A fresh `SurvivalNOFTUE` world, initialized from the real fixture market (foundry consumption 5 a tick, quarry 1). The quarry port is a lone Cargo150 on its own static grid at the surface ray hit. The foundry port is the same, 2.4 km away. It is centred on the planet's sampled surface (`VoxelPlanetComponent.QuerySurfacePosition`, an analytic shape sample, because no voxel physics exists that far away). The character teleports between them |
| `W4Copy` | Loads a **copy** of the survey save under a new run name and issues no driver save request. It waits for both ports, reads the bindings, ring and account, checks both ports, and sells one unit at the quarry |

The survey runs in this order:

1. It sets the Exchange up once the clock is past one period.
2. It binds the quarry through the host. Binding the foundry from the quarry
   must refuse.
3. It buys 60 at the quarry. It buys 10 in two halves and sells them back.
4. It provokes the credits and port-units refusals.
5. The Dev haul stand-in (`devHaulStandIn`, a labelled withdraw and deposit)
   moves the 60 units. The character teleports to the foundry, where the probe
   binds it through the host and sells the 60.
6. It provokes the station-stock and station-room refusals.
7. Back at the quarry, it fills the receipt ring to 1,024 with real one-unit
   host trades. It times a host trade, an economy tick and the panel's port
   read with the full ring.
8. It fills the quarry port to its mass limit (the port-room refusal). It
   waits for two or more ticks after the delivery, then saves.

Every probe trade, the ring fill included, goes through the product
`ExchangeHost`, which is still the only `ApplyStationTrade` caller. There is
no forced bind. The probe also calls the product scheduler's `TryTick`
(timed), but only in periods whose next tick is odd. The even ticks are left
to the shipped driver alone, so the case can show that the driver ticks.

`LedgerW4GuardTests` pins these:

- the probe's write surface (survey-only writes through the two Dev adapters
  and the product host, one `TryTick`, no voxel write);
- the real-fixture seed;
- the Dev-only accessors;
- the harness pins, derived from the core's refusal texts and fixture market.

The Player package forbids the new types. `Test-LedgerSmokePolicy` holds a
good verdict set and a single-failure bad value for each assertion.

### Batch 3 (strengthened verifier)

The first Batch 3 attempt never launched the game. Claude Code's memory guard
stopped the batch script while the runner was still preparing, so no case
ran. The retry on the unchanged `cf1ca2e` started with 16.5 GB free and a
commit charge of 23.8 of 37.6 GB. The watcher logged memory once a minute.
Each SE2 launch held about 14 GB private, and the commit charge peaked at 39.1
of a grown 39.6 GB limit. **Leave about 16 GB of commit headroom before a W4
batch.**

| Case | Verdict | Key numbers |
| --- | --- | --- |
| Bind | **Pass** | Both bound by the real host bind, 2416.1 m apart. The far bind refused `CandidateMissing` |
| Two-station loop | **Pass** | Buy 60 Applied (245.28, credits 1000 → 754.72). The haul stand-in observed the quarry ore drop by 60 and the foundry ore rise by 60. Sell 60 Applied (817.70, credits 746.09 → 1563.79). Every applied trade moved the account by exactly its receipt total, with no replay |
| Price response (MKT-003) | **Pass** | Stock 40 → 100 → 85, bid 21.95 → 8.91 → 10.46, at ticks 11480 → 11480 → 11483 |
| Amendment 7 | **Pass** | Set-up tick 11480 equals the target. Over 77 samples there were 3 single steps, with none backwards, ahead or lagging. Of 3 Advanced results, all were single ticks and 1 was the driver's own |
| Refusals (MKT-002) | **Pass** | The same five refusals as Batch 2. Each moved no ore and no credits, and its revision changed by exactly the number of economy ticks between submit and completion (0 in every case) |
| Round trip | **Pass** | 23.15 + 23.65 against a quote of 46.80, sold back for 38.17, a loss of 8.63 |
| PERF-002 additions | **Pass** | Every timing below was taken at exactly 1,024 receipts, except the fill timings |
| Copied save | **Pass** | 2 bindings with distinct keys, the same last order and 1,024 receipts. Credits 1129.44 on both sides. The copy's ledger was Active at tick 11483, both ports were Isolated, and the copy's sell Applied |

| Measure (Batch 3) | Value |
| --- | --- |
| Ring fill | 1,020 host trades, 0 failures, 0 stale retries. Payload 436,674 bytes, the same in the copy |
| Fill host trade | Median 16.42 ms for the first 64. With 960 or more receipts: median 16.44 ms and p95 17.25 ms over 65 trades. Maximum 51.0 ms |
| Trades at 1,024 receipts before and after | Buy 20.5 ms, sell 20.8 ms. The copy's sell took 45.9 ms (its first trade after load) |
| Economy tick, Advanced | 2.09 ms at 1,024 receipts, 0.74 ms on a small ring (one sample each) |
| Economy tick, NotDue | 0.0066 ms median at 1,024 receipts (30 samples) |
| The panel's port read (`CapturePorts`) | 0.0074 ms median at 1,024 receipts (47 samples). 0.0145 ms on a small ring |

Both launches exited 0 with a clean shutdown and no forced stop. There were 0
focus samples on an owned process and 0 logged warnings. The watcher never
triggered.

### Per case (Batch 2)

| Case | Verdict | Key numbers |
| --- | --- | --- |
| Bind | **Pass** | Both bound by the real host bind. Both candidates were static at bind time, including the foundry, which stood static more than 2 minutes after its spawn. The bound-port distance and the block distance are both 2416.1 m. The far bind from the quarry refused `CandidateMissing` |
| Two-station loop | **Pass** | Buy 60 at the quarry Applied (245.28). The haul stand-in withdrew 60 and deposited 60. The sell of 60 at the foundry Applied (817.70). Credits 1000 → 1563.79 |
| Price response (MKT-003) | **Pass** | Foundry stock 40 → 100 at the delivery (same tick) → 85 three ticks later (5 a tick). The bid fell 21.95 → 8.91 and rose again to 10.46 |
| Amendment 7 | **Pass** | Set-up at clock tick 11480 (the world clock was 688,827 s). The ledger Tick was anchored to it with no catch-up. Stock was at the defaults (300/40), with consumption live and no goods consumed yet. Over 77 samples there were 3 single steps. The probe found no tick ahead of the clock or more than one period behind it. All 3 Advanced results applied exactly one tick and skipped none, and 1 of them was the shipped driver's own |
| Refusals (MKT-002) | **Pass** | Credits: `DomainRejected` "Project account has insufficient credits." (quote 3754.52). Port units: `PortRejected/InsufficientUnits`. Station stock: "Station has insufficient stock." Station room: "Station cargo is full." (955 units). Port room: `PortRejected/InsufficientMass` (port filled to 16,800 kg). Each had no native call, nothing moved, and the account and revision were unchanged |
| Round trip | **Pass** | Two half buys 23.15 + 23.65, at least the whole-order quote of 46.80. Sold back for 38.17: the spread is lost (8.63) |
| PERF-002 additions | **Pass** | See below |
| Copied save | **Pass** | The copy holds 2 bindings with the same keys, 1,024 receipts with the same last order, and the same account (1129.44). Both ports resolve and read Isolated, and the copy's sell Applied |

Both batches started fresh SurvivalNOFTUE worlds. Batch 1 used the Dev
driver's zero-consumption seed. Batch 2 used the fixture market with
consumption enabled.

### PERF-002 additions (Batch 2)

| Measure | Value |
| --- | --- |
| Ring fill | 1,020 real host trades. 0 failures, 0 stale retries |
| Payload with the full ring | 436,674 bytes (the copy loads the same) |
| Host trade, Submit to completion (queue hops included) | Median 16.46 ms early in the fill, 16.42 ms at 960 or more receipts, p95 17.42 ms. Maximum 117.8 ms (one outlier) |
| Single trades after filling the ring | Buy 20.4 ms, sell 20.2 ms. The copy's sell took 50.8 ms (its first trade after load) |
| Economy tick, Advanced | 0.72 ms below 960 receipts, 1.83 ms at 960 or more receipts (one sample each) |
| Economy tick, NotDue | 0.007 ms median |
| The panel's port read (`CapturePorts`) | 0.013 ms median below 960 receipts, 0.008 ms at 960 or more receipts |

These numbers are from a near-empty world (two port grids). The cost of the
read next to many grids is W3's measurement.

### Bugs

No product bug was found.

- Harness fault (Batch 1): the Dev driver initializes every ledger through
  `LedgerDriverScript.Seed`, which zeroes every station's consumption. The
  foundry stock therefore stayed at 100 across three ticks, and PriceResponse
  failed. Amendment 7's "stock at defaults" could not have shown a catch-up
  either. W4 now seeds from `FrontierState.Fixture`. Both cases require the
  world's foundry consumption to be the fixture's 5, and the guard test pins
  the seed.
- Harness fault (found by review, before launch): the shipped driver runs on
  a 2 s timer, so the probe's 50 ms boundary poller would have won nearly
  every boundary. The probe now leaves every other period to the driver.
- Batch 0 (`ee03450`, no launch): the first runner call lacked `-Run`, so it
  only prepared the stage. No game started and no case ran.

### Still uncovered

- **The owner check:** a real haul by the player in a normal window. The haul
  here is a labelled Dev withdraw and deposit, and the trip is a teleport.
- A populated large world. The W4 world holds the two port grids only.
- The foundry site comes from the analytic surface sample, which lay 830 m
  below the quarry's tangent plane at 2.3 km. Its static state was read at
  bind time, about 2 minutes after the spawn, not sampled over the whole run.
- One world and one spawn point. The Advanced tick timings are one sample
  each in both batches.
- Seated presence, the panel's own buttons and the Player build, as in W2
  and W3.
