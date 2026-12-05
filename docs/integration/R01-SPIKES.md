# R01 W1 spike window: S1 to S5, S7 and S8

Status: **static part done, probes written, hidden run pending.** The run
results are recorded under "Results" after the batch. Spike S6 (PERF-002) is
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

Pending: SE2 launches are paused until the harness focus fix lands.

| Spike | Verdict | Evidence | R01 fallback |
| --- | --- | --- | --- |
| S1 | pending | | |
| S2 | pending | | |
| S3 | pending | | |
| S4 | pending | | |
| S5 | pending | | |
| S7 | pending | | |
| S8 | pending | | |
