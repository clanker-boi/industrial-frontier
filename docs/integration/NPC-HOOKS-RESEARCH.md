# NPC-HOOKS-RESEARCH: SE2 NPC, encounter and combat hooks for R02 and R03

December 5, 2026. Research spike, documents only. Requested by the owner
(signed LAN-mail REF 20261205-2123-could-we-parallelize-more-of-this-work-s,
0001-user.windows-tui).

The build examined is Steam 26536832, game and assemblies 4.0.0.3169. The
local decompilation cache is hash-matched to that build; its assembly info
reports 4.0.0.3169, and the engine's own source paths name the
`Stable_VS4.1` branch.

**Method.** This was STATIC only. The game was not launched, no save was
touched, nothing was compiled against the game, and no project code changed.

**Sources.**

- Keen's public posts: Steam news for app 1133870 (50 items, fetched December
  5), the support-site changelog for "Hostile Encounters" and its hotfixes,
  and the November 30 prototypes post.
- Keen's PrototypeEngineers toolkit
  (KeenSoftwareHouse/Se2PrototypeHubandSkill), read at commit `9e4e2e6`.
- The installed `GameData/Vanilla/Content/**/*.def` files, read only.
- The decompilation cache, used only to name types and members for planning
  (EULA 9A.1).

Nothing is quoted or copied from game code or content. Raw decompiled output
stays local and ignored.

**Confidence labels**

- **High:** read directly in this build's code or content, or already used
  by this project in retail.
- **Medium:** the code path is read, but we have not run it, and it depends on
  runtime conditions.
- **Low:** inferred, or based only on public statements.

## 1. Short answer

For R03, we **can drive SE2's own combat NPCs, turrets and encounter
prefabs** from the plugin through public types, with no runtime patching. We
**must own** the budget, the warning and the permanent defeat rule ourselves.
Persistence is shared: our ledger and the native encounter state live in the
same world save.

For R02 there is **nothing native to drive**. SE2 4.0.0.3169 has no NPC
factions, no reputation and no rival behaviour. The rival in First Claim is
ours: a ledger actor, shown through markers and our UI, with native reads only
for ownership and location.

## 2. Findings

### F1. Factions are co-op player groups only (High)

`FactionsSessionComponent` keeps a list of `Faction` records. Each record is
backed by an `IdentityId` and holds member identities. In this build the world
has exactly one default faction, created on the server, and every player is
enrolled in it. The public surface covers:

- membership queries: `TryGetFactionOf`, `InSameFaction`, `IsFactionIdentity`
  and `GetFactionIdentities`;
- `DefaultFaction`;
- `AddMember` / `RemoveMember` on a `Faction`.

There is no API to create NPC factions. Engine comments say proper factions
are still to come. Keen's public posts agree: the July (VS2.3) and June posts
describe faction identity as future work.

### F2. Exactly two fixed NPC identities (High)

`IdentitiesSessionComponent` reserves one neutral NPC identity and one hostile
NPC identity. The concrete values are internal. The public reads are `IsNPC`
and `IsHostileNPC`, for an identity or an entity. Every vanilla NPC and every
NPC-owned grid is owned by one of these two identities.

`AllocateIdentity()` is public and creates a new identity. That identity is
neither a player nor an NPC (see F3).

### F3. Hostility is a binary XOR, not reputation (High)

`RelationsSessionComponent.GetRelationFromOwners` returns `Hostile` only when
exactly one of the two owners is the hostile NPC identity. Everything else is
`NonHostile`, including two hostile NPCs facing each other. Two consumers use
it:

- NPC perception, through `NPCSpawnerSessionComponent.GetRelationship`;
- turret targeting, through `TargetingGridComponent`.

There is no reputation, standing or per-faction relation anywhere: not in the
code, not in the content, and not in the 50 public posts. An identity we
allocate ourselves is non-hostile to everyone.

### F4. Combat NPCs are on-foot characters (High)

The NPC stack consists of:

- `NPCSpawnerSessionComponent`, the single server-side entry point that creates
  AI NPCs;
- `NPCSpawnerComponent`, attached to each encounter;
- `NPCSpawnPointComponent`, which marks spawn points on grids;
- `AIControllerComponent` and `AIMovementComponent`;
- behaviour trees, defined as `BehaviorTreeDefinition` in content;
- patrol paths (`PatrolPathComponent`);
- perception;
- `AISleepSessionComponent`, which suspends the AI of any NPC with no player
  nearby.

Movement is either grounded or character jetpack flight. The vanilla content
has two kinds of fighters, Renegades and Boatmen, each with colour variants in
`NPCSpawnTableDefinition`. There are also combat behaviour trees: standard
fight, static guard, patrol-and-rest, self-preservation and cover subtrees.

Keen's October 19 post places these NPCs in Verdure's atmosphere, with no
jetpacks at launch. The December 3 post announces two changes for the
December 7 update: jetpack NPCs, and a ragdoll state in which a downed NPC may
get back up.

### F5. No AI combat ships or drones (High for this build)

Cargo-ship encounters move grids along a precalculated path
(`CargoShipEncounterComponent`); they are not AI pilots. There is no AI that
pilots a grid in combat. The VS2.3 post's "patrolling NPC ships" is described
as sector content; we found no behaviour for it that a plugin could hook.
Hostile grids fight only through automated weapons (F10).

### F6. Hostile encounters are definition-built prefabs (High)

A vanilla combat encounter, such as the Verdure "Occupied Mine" or a
"Vault Raid", is put together from these pieces:

- a `PrefabDefinition` for the encounter root;
- an `EntityCompositeDefinition`, which adds an `NPCSpawnerComponent`
  (configured by an `NPCSpawnerDefinition` with `SpawnHostileNPCs` and
  `OwnGridsAsHostile`) and an `EncounterLootComponent`;
- an `EncounterSpawnerDefinition`, which picks a candidate sub-world (a
  `WorldSaveDefinition`) holding the grids, NPC spawn points and patrol paths;
- an `EncounterEnvironmentItemDefinition`, which places the encounter into a
  planet's procedural environment.

Space encounters use spawn-location definitions instead. There is also an
"NPC demo" space encounter.

### F7. The vanilla spawn lifecycle is proximity-driven (Medium)

The planet encounter module (`EncounterPlanetEnvironmentModuleComponent`)
generates encounters per terrain sector when a player enters that sector. It
deletes them when the sector unloads, unless a player has interacted with the
encounter (`IEncounter.WasInteracted`). Interacted encounters are kept. That
schedule is not on demand, not budgeted and not finite. Whether a sector
regenerates an encounter that was never interacted with, on a later visit, is
not confirmed (spike S6).

### F8. Public spawn and despawn entry points exist (Medium)

**`EncounterSessionComponent`**

- `GenerateEncounter(EncounterBuildContext)`, then
  `EncounterBuildContext.Build()`, produces a `GeneratedEncounter`.
- `SpawnEncounter(GeneratedEncounter)` returns the spawned entities.
- `DespawnEncounter(entities)` deletes them.
- An `EncounterBuildContext` is built from a prefab, with a `Random`, an
  `EncounterPostProcessor` and an anchor `WorldTransform`.

**`MissionEncounterSpawnerSessionComponent.SpawnEncounter(prefab, transform,
validateOccupancy)`**

- This is the same flow as above. It can optionally search for free space, and
  it records pending spawns in its object builder, so a spawn interrupted by a
  save resumes after load.
- It returns nothing, so the caller has to find the spawned roots afterwards.

**`NPCSpawnerSessionComponent`**

- `SpawnNPC(prefab, transform, hostile, behaviourTree, ...)` and
  `DespawnNPC(...)` handle a single NPC.
- `SpawnGroup(name, hostile)`, `IsGroupEliminated(name)`, `GetGroupNames()` and
  the `NPCDied` event cover NPCs spawned from world-scope spawn points.
- An NPC spawned directly with `SpawnNPC` is not group-tracked.

**`IEntitySpawner`** (a server session service) provides `SpawnEntity`,
`SpawnBundle` / `SpawnBundleAsync` and `DeleteEntity`. The toolkit cookbook
also documents `MarkEntityForClose`.

### F9. Native NPC death tracking is finite and saved (High)

`NPCSpawnerComponent`, attached to an encounter root:

- discovers the spawn points in that encounter and spawns them once
  (`InitialSpawnDone`);
- tracks NPCs by group through `NPCGroupTracker`;
- raises three C# events: `NPCDied`, `NPCGroupEliminated` and
  `NPCRemovedFromScene` (an NPC that left without dying);
- exposes `GetAliveCount`, `GetSpawnedCount`, `IsGroupEliminated` and
  `SpawnGroup` (used for scripted waves).

Its object builder saves the spawned NPCs, the per-group death counts and the
spawned points. A group eliminated before a save still reads as eliminated
after load. A despawn without death is explicitly not counted as a death.

### F10. Hostile-owned weapons engage players natively (High, from code)

`TargetingGridComponent` selects targets for automated grid weapons using the
F3 relation. Once an outpost grid is owned by the hostile NPC identity
(`OwnGridsAsHostile`, or `OwnershipSessionComponent.TryTransferToNPC(entity,
hostile: true)`), its turrets treat player grids as hostile. NPC perception
uses the same relation. The October changelog also adds an Interior Turret
block.

### F11. Ownership is readable and writable (High)

**`OwnershipComponent`**

- `Owner` (an `IdentityId`) is a synced property.
- `OwnerProperty.Subscribe` lets external code watch for ownership changes.

**`OwnershipSessionComponent`**

- `TryGetOwnerOf` and `GetAllOwnedEntities(identity)` read ownership.
- `TryTransferOwnership` and `TryTransferToNPC(entity, hostile)` change it.
- `SetNPC` / `ChangeOwnership` work on object builders before spawn.
- `OnOwnershipTransferredSignal` reports transfers.

A mission trigger action, `SetEntityOwnership`, does the same from content.

### F12. Death and destruction signals exist; deletion must be told apart (Medium)

Public external-subscription signals include:

- `CharacterLifeComponent.OnDeathSignal` (plus `IsAlive`, `Health`,
  `RequestDeath` and `DoDamage`);
- `CubeBlockComponent.OnDestroyedSignal`, `OnAfterTakingDamageSignal` and
  `DealDamage`;
- `CubeGridComponent.BlockDestroyedSignal` and `BlockFunctionalChangedSignal`;
- `CharacterHitReceiverComponent.OnDamageFromSourceSignal`.

The toolkit warns that block-removal signals can miss deletions, and
recommends a 1 Hz poll-and-diff as the robust method. Being removed from the
scene does not mean being destroyed (F13).

### F13. Offloading and trash removal remove entities without a defeat (Medium)

- **Managed world areas.** `GameManagedAreaControllerSessionComponent` offloads
  far-away entity groups and loads them back later. When an area unloads, it
  marks each grid `CubeGridComponent.RemovedByManagedArea`. Mission
  entity-destroyed events already ignore grids removed that way.
- **Trash removal.** `GridPCUTrashRemovalSessionComponent` deletes the smallest
  grids first, once the non-player PCU total exceeds a configured threshold.
  The `IGridPinning.Pin(grid)` service exempts a grid. The pin is a runtime
  handle that is not saved, so it must be re-applied after every load.
- **Entity handles.** Live handles do not survive offload or reload. DEV-002
  already found that retail has no persistent entity ID.

### F14. Sectors and stations: stable IDs, no ownership (Medium)

`SectorsSessionComponent` and `SectorComponent` expose:

- a `Guid Id`, a `Name` and `Contains(position)`;
- `CapitalGrid` (the station grid);
- adjacency queries.

A sector's stage (Unexplored to Colonized) measures the player's colonization
progress, which contracts drive. It is not faction ownership. Stations are
NPC-owned grids. A sector ID could anchor our named sites, if it stays stable
across save, load and copy (spike S5).

### F15. Server-thread access needs no patching (High)

The plugin already reaches the server scene's entity (DCS) thread through
`Scene.MoveToDCS()`, in `LedgerHostCommands`. It also owns a server
`SessionComponent`, through the EDGE-012 / ADR-006 / ADR-007 route. The
toolkit's suggestion of a `Scene.Tick` patch is therefore not needed. Every
call in this document is meant to run there, on the server, after
`OnSessionLoaded`.

### F16. Mission triggers are a definitions-only scripting layer (Medium)

The trigger system covers:

- **Actions:** `SpawnEncounter`, `SpawnNPC`, `SpawnNPCGroup`,
  `AssignPatrolPath`, `WriteBlackboard*`, `SetEntityOwnership`, and GPS
  markers.
- **Conditions:** `AllNPCsInGroupKilled`, `IsEntityDestroyed` and
  `IsNPCInArea`.
- **Events:** `EntityDestroyed`, `SpawnerNPCKilled`, `CharacterDied` and
  `BehaviorTreeEvent`.

These are scenario and contract tools. They run only while the mission system
is playing. We did not check whether a modded survival world could host
triggers of its own.

### F17. Content mods: same JSON format, scope not confirmed (Low)

A content mod is a VRage project of type `Mod`. Its definitions use the same
JSON `.def` format as vanilla. Vanilla content already contains an "Override
of" definition, so overrides are possible.

Keen's published Mod SDK scope covers blocks, armour, characters, tools,
animations, materials, particles, sounds and skyboxes. It says nothing about
encounters, spawn tables or behaviour trees, and the VS2.3 post says planet
modding is not fully supported. A code ModAPI is "targeted for the coming
months" (November 30 post).

Placing a world that references mod definitions without the mod would most
likely fail to load. That is the same lock-in EDGE-015 showed for the ledger.

### F18. The platform is moving fast (High, from public posts)

The December 7 "Grenades, Grids & Jetpacks" update will break most prototypes
until they are rebuilt. It also changes NPC movement (jetpacks) and death
semantics (ragdoll). The planned ModAPI may later replace parts of this
surface. Every API name in this document is pinned to 4.0.0.3169.

## 3. Capability table

Column meanings:

- **Native:** vanilla does it on its own.
- **Definitions:** content-only (Mod SDK or definition data), no code.
- **Plugin:** our code calling public types, with no runtime patching.
- **Not possible:** no route on this build.

| Capability | Native | Definitions | Plugin | Not possible |
| --- | --- | --- | --- | --- |
| **Spawn / despawn a finite hostile group** | Procedural planet encounters spawn by player proximity and despawn on unload (F7). Not on demand, not finite. | Author an encounter prefab: grids, NPC spawn points, patrol paths, `NPCSpawnerDefinition` hostile flags, spawn table, loot (F6). Mission triggers can spawn it inside scenarios (F16). The Mod SDK scope for these types is unconfirmed (F17). | **Yes (Medium).** `EncounterSessionComponent` generate, spawn and despawn, or `MissionEncounterSpawnerSessionComponent`, at a site we choose, using a vanilla or our own prefab. Single NPCs through `NPCSpawnerSessionComponent.SpawnNPC` / `DespawnNPC` (F8). | AI combat ships or drones (F5). Space NPC characters before December 7 (F4). |
| **Give it a budget or target** | None. NPCs pick targets by perception inside their area. Patrols follow authored paths (F4). | Fixed group sizes per spawn point; patrol paths; behaviour-tree choice; `AssignPatrolPath` / `WriteBlackboard` trigger actions in scenarios (F16). | **Budget: yes, ours (High).** A finite spawn allowance in the ledger, spent by our spawn calls and never refilled for free. **Target: partial (Low).** We choose the spawn site and the encounter prefab. An AI stimulus or a patrol-path assignment is untested and touches VRage.AI. | Ordering NPCs to travel and raid a distant player base. Native budget accounting. |
| **Know when it is defeated** | `NPCSpawnerComponent` tracks deaths, raises `NPCGroupEliminated`, and saves death counts (F9). | Scenario conditions `AllNPCsInGroupKilled` and `IsEntityDestroyed` (F16). | **Yes (Medium-High).** NPC group elimination and alive counts; `OnDeathSignal`; block `OnDestroyed` / `BlockDestroyed` signals plus a 1 Hz poll; `RemovedByManagedArea` to rule out offload. Our rule combines these (F12, F13). | One native "encounter defeated" verdict covering both NPCs and structures. |
| **Read faction / ownership** | Players, one co-op faction, a neutral NPC identity and a hostile NPC identity (F1, F2). | `NPCSpawnerDefinition.OwnGridsAsHostile`; `SetEntityOwnership` action. | **Yes (High).** `OwnershipComponent.Owner` and its change signal; `TryGetOwnerOf`; `GetAllOwnedEntities`; `IsNPC` / `IsHostileNPC`; `TryTransferToNPC`. Sector `Id` / `Contains` (F11, F14). | A distinct native rival-faction identity with its own hostility. Reputation (F3). |
| **Persist state in our ledger** | Encounter entities, `NPCSpawnerComponent` state and world-scope group deaths are saved in the world (F9). | Nothing beyond the entities. | **Yes (High for the ledger, Medium for the link).** ADR-007 ledger session component in the same save (EDGE-012/013). The ledger-to-entity link must use anchors we control, because retail has no persistent entity ID (F13, S5). | A native durable entity ID. A native save-completed signal (ADR-007). |

## 4. Recommendation

### R02 "First Claim": abstract rival, native reads only

- **The rival is a ledger actor** (FAC-001). It has an identity, a budget, an
  objective and a decision history, as DESIGN.md §5.1 and §8.3 describe.
- **Claim progress is ledger-driven** (TERR-001). Ledger time advances it, and
  player actions and deliveries respond to it.
- **Named sites are ledger records.** Each is anchored to a position, plus a
  sector `Id` if S5 shows it is stable.
- **Native calls stay read-only:**
  - ownership of player grids at the site (F11);
  - whether the site lies inside a given sector (F14);
  - optionally, a marker.
- **No native NPCs and no combat.** Vanilla has no rival faction to drive,
  and a hostile identity would turn the rival into a generic Renegade.
- **A later physical presence for the rival** (a claim beacon or outpost grid)
  should be owned by the neutral NPC identity, or by an allocated identity if
  S10 passes. Both are non-hostile under F3.

### R03 "Frontier Threat": our spawn logic around native encounters

This is the middle option: we author the encounter and its spawn logic, and
native AI does the fighting.

- **Strategic layer (ours).**
  - A WAR conflict record in the ledger holds the parties, the site, a finite
    allocation, warning state and status (Planned, Warned, Active, Defeated,
    Abandoned).
  - The allocation is spent only by our spawn calls.
  - Defeated is terminal unless an explicit, visible rebuild rule pays for a
    rebuild out of the rival's budget (DESIGN §6.4, §8.3).
- **Tactical layer (native).**
  - When the threat goes Active, the plugin spawns one hostile encounter
    prefab at the site, through `EncounterSessionComponent`.
  - Native NPC AI, patrol paths and turret targeting do the fighting.
  - Start with a vanilla Verdure combat encounter prefab, looked up by
    definition (no content mod needed).
  - Move to our own prefab only once a content-mod route is confirmed
    (F17, S11).
- **Defeat rule (ours).** The outpost is Defeated when:
  - every NPC group in its `NPCSpawnerComponent` is eliminated, **and**
  - its designated core blocks are destroyed, or its ownership has changed.

  Removals caused by offload or trash removal are excluded (F13). The ledger
  records the outcome once.
- **Patrols and raids beyond the site stay abstract.**
  - "Pressure" is a ledger effect, such as shipment interruption, market access
    or a warning feed.
  - Physical raiding is not possible natively (F5, the budget/target row).
  - This matches the DESIGN §7 fallback wording.
- **Where it can happen.** Use a planet (Verdure) site for character NPCs on
  this build. In space, use only turret-armed hostile grids.

**Fallback.** If S2, S3 or S5 fails, keep the same ledger model and use an
authored static fixture outpost, or abstract rival pressure. DESIGN.md §7
explicitly allows this, as long as it is labelled honestly.

## 5. Hidden retail spikes needed

All spikes follow these rules:

- private, hidden, owned launches in a disposable SurvivalNOFTUE world (on
  Verdure where NPCs are needed);
- the test driver only, in the Dev build;
- server scene thread, after `OnSessionLoaded`;
- raw logs kept local;
- run at an approved exact SHA, on the build installed at the time. If the
  December 7 update has landed, S0 comes first.

| ID | Question | Exact case | Pass |
| --- | --- | --- | --- |
| S0 | Do the names still exist after the update? | Compile-only (EDGE-007 style) against the installed build. Probe `NPCSpawnerSessionComponent`, `NPCSpawnerComponent` events, `EncounterSessionComponent` generate/spawn/despawn, `MissionEncounterSpawnerSessionComponent.SpawnEncounter`, `OwnershipSessionComponent` reads, `IGridPinning`, `SectorComponent.Id`, and the death/destroy signals. | Compiles. Any rename is recorded. |
| S1 | Are the services reachable without patching? | Read-only. From our server session component, resolve each component above, plus `IdentitiesSessionComponent`, `SectorsSessionComponent` and `IEntitySpawner`. Log presence only. | All present on the server and absent on the client, in both worlds (SurvivalNOFTUE and EmptyWorld). |
| S2 | Can we spawn and despawn a finite hostile encounter? | Generate, build and spawn one vanilla Verdure combat encounter prefab 150 m from the player. Wait 30 s. Record root count, owners (`IsHostileNPC`), the `NPCSpawnerComponent` groups and their spawned/alive counts. Then `DespawnEncounter`. | At least one hostile root and at least one group with spawned > 0. After despawn, no hostile entity is left within 500 m and nothing respawns within 120 s. |
| S3 | Is NPC defeat detected and saved? | After S2's spawn, call `RequestDeath` on every tracked NPC. Save to a disposable copy, then reload in a second process. | `NPCGroupEliminated` fires once per group and `IsGroupEliminated` is true. After reload: still eliminated, alive count 0, no respawn within 120 s. |
| S4 | Is structure destruction detected, and kept separate from deletion? | Destroy the designated blocks with `DealDamage`. Compare the `OnDestroyed` / `BlockDestroyed` signals against a 1 Hz poll-diff. Separately, delete one root with `DeleteEntity`. | The signals and the poll agree on destroyed blocks. The deletion is classified as removed, not destroyed. `RemovedByManagedArea` is false in both cases. |
| S5 | Can the ledger re-find its encounter after load? | Spawn, write a ledger record (anchor position, sector `Id`, and a grid-name tag if one can be set), save, reload, save-copy and reload. Re-find the roots by anchor ±1 m, hostile owner and tag. | Exactly one match per record in every case. The sector `Id` is identical across save, reload and copy. |
| S6 | Do offload and return lose or duplicate anything? | Move the player out of the managed-area range (harness teleport, if one exists), wait 60 s, then return. Repeat for a vanilla, never-interacted encounter. | Our encounter comes back with the same deaths and no new NPCs, and `RemovedByManagedArea` was set while it was away. Record whether the vanilla encounter regenerates. If no teleport is possible: Deferred (hands-on). |
| S7 | Does trash removal respect pinning? | Use a fixture world config with low non-player PCU limits. Spawn two copies of the encounter and pin one with `IGridPinning`. Then reload and re-pin. | The unpinned copy is removed, the pinned one is kept, and the pin is re-applied after load. |
| S8 | Do hostile turrets engage the player natively? | Place a player-owned grid within range of the spawned hostile turret. Observe the turret's target-lock state. Observation only. | The turret locks onto the player grid. No relation change is needed. |
| S9 | Does the mission encounter spawner work in a plain survival world? | Call `MissionEncounterSpawnerSessionComponent.SpawnEncounter` once, and save while the spawn is pending. | The spawn completes once, including after a reload taken mid-spawn. It does not spawn twice. |
| S10 (optional, R02) | Can an allocated identity own a rival marker grid? | `AllocateIdentity`, spawn a small marker grid owned by it, save, reload. | The relation is NonHostile. No UI or log error. The owner is unchanged after reload. |
| S11 (later) | Can a content mod add our own encounter prefab? | A Mod SDK project holding one encounter prefab and an `NPCSpawnerDefinition`. Load with the plugin, spawn it as in S2, then try loading without the mod. | It spawns like S2. Record the load result without the mod. |

## 6. Risks

- **Update churn.** December 7 breaks plugins and changes NPC movement and
  death. A knocked-down NPC is not a dead one, so our defeat rule must use
  death, not health.
  - Mitigation: one version-guarded adapter, the S0 compile check, and the
    existing untested-build pause.
- **Internal, undocumented surface.** None of this is a supported ModAPI.
  Keen's ModAPI may replace it.
  - Mitigation: keep native calls in the SE2 boundary behind narrow
    interfaces. Core stays engine-free.
- **EULA and AI middleware.** The November 30 terms forbid touching
  third-party technology inside the game.
  - Mitigation: stay at the Game2 session-component level (spawn, ownership,
    death signals). Avoid behaviour-tree blackboard or stimulus calls into
    VRage.AI internals unless that is confirmed acceptable.
- **There is only one hostile identity.**
  - Our outpost cannot be told apart natively from vanilla Renegades.
  - Vanilla procedural encounters can add uncontrolled hostile pressure near
    our site, which undercuts "the threat stops when defeated".
  - Mitigation: track our own roots, choose sites away from vanilla spawns,
    and look into suppression (safe zones are a lead only).
  - The promise in our UI must be worded honestly.
- **No durable entity ID.** Handles die on offload and reload. A wrong link
  could double-count a defeat or respawn an outpost. S5 gates this.
- **Silent removals.** Trash removal and managed-area offload can remove our
  entities. Pins are not saved. S6 and S7 gate this.
- **Save coupling.** Native NPC deaths and our ledger are both in the world
  save, which is good for rollback consistency. However, save-time writer
  exclusion is still unproven (BRIDGE-FACTS-006). Never treat one save as an
  atomic witness of a spawn and its ledger debit. Use pending states and
  reconciliation, as for inventory.
- **Content-mod lock-in.** Our own prefabs would make worlds depend on the mod,
  like the ledger (EDGE-015). Vanilla prefabs avoid that until S11.
- **AI sleep.** NPCs only act near players. This matches DESIGN's
  no-offline-punishment default, but means no real off-screen threat.
- **Multiplayer.** Every call here is server-side and untested off a single
  player host. NPC co-op is "planned for early 2027" (October 8 post).

## 7. Not done

- No launch, compile, game run or save inspection.
- No runtime verification of any API in this document.
- No check of whether the Mod SDK editor accepts encounter types.

Every row in §3 marked Medium or Low stays a planning lead until its spike
passes.
