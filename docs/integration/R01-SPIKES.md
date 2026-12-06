# R01 W1 spike window: S1 to S5, S7 and S8

Status: **done.** The static part, the probes and one hidden batch (three
launches, all clean) are complete. Verdicts are under "Results". Spike S6 (PERF-002) is
not in W1. It runs in W3 with the full journal.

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
| A `Buried` (control, 2 m below the surface) | Static until 5 to 8 s of the window (16 to 19 s after spawn), then **Dynamic** and falling | Dynamic, falling | Dynamic, falling |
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
