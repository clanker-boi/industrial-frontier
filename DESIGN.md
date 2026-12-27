# Industrial Frontier — Top-Level Game Design

> Working title · Space Engineers 2 gameplay expansion platform
>
> Status: design specification, version 0.1; R01 released

## Current state (December 27, 2026)

The text below is the original design and is still the long-term plan.

- **Released:** R00 (integration workbench), an installable mod (R00.5) and R01
  (Frontier Exchange), latest v0.2.3 for game 4.1.1.84. R01 is experimental, off
  by default and single player: two player-bound port containers, iron ore,
  simulated credits and stock-based prices. See the
  [completion note](docs/releases/R01.md#r01-complete).
- **Of the immediate next steps in section 12:** 1 to 3 are done. For 4, the two
  markets and the consuming buyer exist, but the owner's own flying trade loop
  is still pending. 5 and 6 are not started in game.
- **Next:** R02 (First Claim), which so far exists only as a
  [headless preview](docs/mechanics/TERR-001-PREVIEW.md).

## 1. Executive summary

Industrial Frontier is a modular gameplay expansion for Space Engineers 2 (SE2) that turns its physical engineering sandbox into a living industrial, economic and strategic universe. Players explore, build factories, operate transport networks, establish settlements, trade with independent factions, design fleets and participate in territorial conflicts. The world changes whether or not the player personally initiates those changes.

The intended experience combines the production and logistics of Factorio, the economic interdependence of X4, the exploration and environmental appeal of No Man's Sky, and the faction competition of a strategy game. SE2 provides the embodied first-person experience: ships and stations are built from real blocks, machinery occupies physical space, travel has consequences, and damage affects actual equipment.

The central design problem is not a lack of things to build. It is a lack of persistent reasons to build them. A factory should exist to satisfy demand; a freighter should connect locations that need each other; a warship should protect or contest something valuable. Industrial progress should change the player's strategic options rather than merely increase a numerical score.

The project will be developed as a succession of small, playable releases. Each release must give the player a new action, decision, or consequence they can experience in a real SE2 world. The long-term vision is deliberately ambitious; the first playable version is not.

## 2. Product intent and scope

### 2.1 Design pillars

| Pillar | Player fantasy | Required design property |
| --- | --- | --- |
| Exploration | Discover valuable places and opportunities | Geography changes what is possible and profitable. |
| Industry | Design and operate efficient production infrastructure | Production is constrained by meaningful inputs, capacity and logistics. |
| Economy | Build a business within a living market | Demand comes from actors and activities, not an unlimited sell button. |
| Factions and civilization | Shape the development of a shared world | NPCs have persistent assets, needs, goals and relationships. |
| Warfare and strategy | Protect investments, command fleets and compete for territory | Military outcomes change the world and depend on industrial capacity. |
| Engineering | Personally design and operate the machinery behind all of this | Physical SE2 construction remains central, even at strategic scale. |

Engineering is the substrate for the other pillars, not a separate replacement for vanilla SE2. Logistics connects them all.

### 2.2 Intended audiences and playstyles

The primary target is a single-player or small cooperative survival world with meaningful long-term progression. Players should be able to specialize without being forced to participate in every system:

- A prospector discovers deposits, sites and valuable survey information.
- An industrial engineer designs efficient factories and sells their output.
- A merchant or hauler moves goods between markets and maintains supply routes.
- A shipwright develops and manufactures standardized vessel designs.
- A commander protects territory, escorts shipments and directs fleets.
- A colony developer builds settlements and creates durable local economic activity.
- A faction leader sets policies, establishes relationships and directs expansion.

A player may combine any of these roles. A late-game merchant should still be able to personally fly a freighter; a faction leader should still be able to build a machine by hand. Automation expands agency rather than replacing the physical game.

### 2.3 What this project is not

- Not a rewrite of VRAGE3, a replacement for SE2's construction system, or an attempt to build a new game engine.
- Not an infinite procedural galaxy at launch. Start with a curated region of the existing world. New planets and systems are a later extension: generated offline, curated, and shipped identically to every player, not generated per player at runtime (see [WORLDGEN](docs/design/WORLDGEN.md)).
- Not a combat-only survival mod, an endless raid generator, or a mandatory scripted campaign.
- Not a fully simulated MMO in which every NPC, factory and ship is physically loaded at all times.
- Not a commitment to a release calendar or to every eventual feature. Releases are gated by feasibility and playtest results.

## 3. Design principles

1. **Purpose before complexity.** Add a reason to produce, travel or fight before adding more machinery, recipes or weapons.
2. **Pressure without busywork.** Scarcity, competition, deadlines and conflict create decisions. Arbitrary maintenance timers and constant harassment do not.
3. **Independent actors.** NPC factions pursue goals that are not solely reactions to player progress. Their successes and failures have persistent consequences.
4. **Physical first, abstract where necessary.** Player-built ships and factories matter physically; distant economic and military activity can be simulated cheaply and consistently.
5. **Meaningful scale transitions.** Players can delegate routine work as their operations grow, while strategic challenges replace manual chores.
6. **Optional complexity.** Mechanics are individually playable, configurable and composable. A peaceful industrial world remains a valid experience.
7. **Playable increments.** No large subsystem is considered complete until a player can interact with a small but representative version of it.
8. **Continuity.** Preserve saves across supported updates whenever feasible. Enable new content without silently destroying existing assets or balance.
9. **Fair and legible causality.** Show why prices changed, why a faction expanded, or why a shipment was lost. Avoid invisible rubber-banding and unexplained losses.
10. **Multiplayer-aware from day one.** Design authoritative state and ownership up front; do not promise network compatibility before it is tested.

## 4. Gameplay model

### 4.1 Nested loops

| Scale | Actions | Feedback |
| --- | --- | --- |
| Immediate | Scan, mine, weld, pilot, load, trade, defend | Physical results, inventory changes, payments, damage |
| Session | Fulfill an order, build a production line, claim a site, recover a ship | Profit, capacity, reputation, territorial security |
| Campaign | Establish supply networks, develop settlements, compete with factions | Changing markets, expanding territory, new relationships and conflicts |
| Long-term | Specialize, delegate, invest, negotiate, influence the balance of power | A materially different world shaped by accumulated decisions |

```mermaid
flowchart LR
    E[Explore and survey] --> R[Access scarce resources]
    R --> I[Extract and manufacture]
    I --> L[Transport and trade]
    L --> C[Supply settlements and factions]
    C --> D[Demand, investment and growth]
    D --> I
    D --> T[Territorial competition]
    T --> W[Diplomacy, defense or conflict]
    W --> R
    W --> L
    W --> D
```

The feedback loop must not be purely positive. Larger operations create new dependencies and exposure: more distant supply routes, concentrated production risks, greater competition and more expensive commitments. Successful growth unlocks strategic choices rather than automatically making the player invulnerable.

### 4.2 Pressure and recovery

| Pressure source | Interesting decision | Avoid |
| --- | --- | --- |
| Geographical scarcity | Establish a distant mine, buy imports or substitute materials | Grinding the same deposit indefinitely |
| Finite market demand | Diversify, specialize or find another buyer | Infinite profit from repetitive sales |
| Production bottlenecks | Expand a process, redesign a factory or outsource | Arbitrary crafting delays alone |
| Shipment interruptions | Reroute, stockpile, escort or negotiate | Unavoidable random loss |
| Rival expansion | Contest, trade, cooperate or relocate | Enemies spawning solely because the player got richer |
| Military losses | Repair, retreat, replace or make peace | Irrecoverable early-game wipes |
| Colony shortages | Prioritize supply, reduce expansion or seek assistance | Punishing the player for every missed maintenance tick |

Pressure should have warning, a source, a duration and a recovery path. Early scenarios should provide a safe or defensible starting location. Optional time limits and aggression profiles allow different campaign styles. Active attacks on unattended player assets should be governed by explicit world rules, especially on co-op servers.

### 4.3 Example first campaign

A small mining outpost sells iron to a nearby manufacturing station. The station's stock is declining, so its purchase price rises. A rival faction begins claiming the region containing the richest deposit. The player can exploit a less productive safe mine, deliver materials to the friendly faction, negotiate access, or help remove a limited hostile outpost. A successful delivery funds a replacement vehicle or settlement project. When the rival outpost is defeated, its local patrols stop and the region becomes accessible again.

This scenario is the project in miniature. It does not require a galaxy, advanced fleet AI, hundreds of resources, a large population simulation or an RTS interface.

## 5. Modular mechanic catalog

A **module** is a coherent subsystem with an owned state and public interface. A **mechanic** is a small, testable player interaction inside a module. A **release** packages one or more mechanics into a playable vertical slice. Do not equate one module with one large release.

The catalog below is a backlog, not a mandate to implement all features. Each semicolon-separated entry is a candidate mechanic. Split further whenever an entry cannot be independently demonstrated. Core mechanics are prioritized in the release plan; advanced entries are optional extensions.

| Module / ID prefix | Mechanic candidates | Standalone interaction |
| --- | --- | --- |
| World & intelligence (`WORLD`) | Region registry; discovery; fog of war; survey scanner; resource concentration; survey precision; points of interest; environmental constraints; intelligence reports; survey data sales | Find a valuable site and record or sell its location. |
| Territory (`TERR`) | Claim beacon; ownership map; claim eligibility; overlapping claims; influence; access permissions; contested sites; capture; abandonment | Claim a surveyed site and defend or relinquish ownership. |
| Industry (`IND`) | Specialized refining; intermediate products; multi-input recipes; multi-output recipes; throughput; queues; output blocking; byproducts; energy; process telemetry; stock targets; maintenance and heat if justified | Build one production line and optimize its output. |
| Market (`MKT`) | Market terminal; physical inventory exchange; stock tracking; price response; buy/sell orders; local price differences; transaction history; market data; reputation; procurement orders | Transport goods between markets and earn a profit. |
| Economic actors (`ECON`) | Actor budgets; resource consumption; bounded NPC supply; production schedules; purchasing decisions; sales decisions; operating costs; investment; insolvency and recovery | Supply a station that has a real shortage and finite budget. |
| Logistics (`LOG`) | Dock registration; cargo manifests; load/unload rules; route templates; resource requests; manual freight jobs; scheduled routes; automatic docking; routing AI; shipment tracking; abstract freight; loss and rerouting | Register a cargo ship and run a recurring delivery route. |
| Factions (`FAC`) | Persistent identities; asset ownership; treasury; membership; objectives; policies; reputation; decision history; asset procurement; expansion decisions; faction collapse | Trade with or support a named organization that remembers its assets and relationships. |
| Settlements (`COL`) | Colony hub; supply stock; abstract population; basic needs; growth; workforce or operating capacity; development projects; specialization; migration; decline; governance | Found and supply an outpost that grows into a useful settlement. |
| Shipyards (`YARD`) | Ship registration; role tags; blueprint catalog; blueprint material costs; construction queue; material reservations; build capacity; repair; replacement orders; licensing | Supply components and commission a standardized vessel. |
| Fleets (`FLT`) | Fleet groups; role assignments; readiness; move orders; patrol orders; escort orders; transport orders; fallback behavior; fleet status; strategic map orders | Assign an existing ship a useful job and monitor its progress. |
| Warfare (`WAR`) | Threat reports; hostile outposts; finite raid budgets; patrols; defense objectives; damage persistence; salvage; site capture; blockades; reinforcement production; abstract battles; war exhaustion | Defeat a local threat and see its pressure stop until it can genuinely rebuild. |
| Diplomacy (`DIP`) | Standing; access rights; trade agreements; non-aggression; alliances; sanctions; ceasefires; negotiated concessions | Resolve a disputed claim through trade or diplomacy instead of combat. |
| Research (`RES`) | Research project; laboratory; material investment; prerequisites; recovered data; unlocks; licenses; prototype machinery | Unlock a machine that enables a genuinely new production process. |
| Presentation (`UX`) | Terminal shell; event feed; map; market view; production dashboard; faction dossier; fleet view; notifications; filters; onboarding; accessibility | Understand what is happening and take action without reading logs. |
| World generation (`GEN`) | Offline system generator; star types and orbits as generator inputs; planet terrain, biome and material maps; skyboxes; deposit and site seeding; system manifest for the region registry; validation tools; versioned content packs; abstract off-map systems; travel between systems | Land on a curated generated moon whose terrain and deposits change where you build. |
| Administration (`DEV`) | Test scenarios; spawn fixtures; clock stepping; inspection; configuration; telemetry; consistency checks; migration diagnostics | Reproduce a mechanic in minutes without a full survival playthrough. |

### 5.1 Faction AI is a capability ladder, not a separate endgame module

Factions initially need only identities, budgets, assets and a few explicit rules. Add decisions when the corresponding player-facing mechanic exists:

1. Recognize low inventory and publish a procurement order.
2. Choose among available suppliers according to price, distance and risk.
3. Schedule production or purchase missing inputs.
4. Fund a facility or claim when expected benefits justify its cost.
5. Allocate finite assets to patrols, trade or expansion.
6. Repair, retreat or replace losses using available resources.
7. Evaluate rivals, treaties and strategic goals.

Start with inspectable heuristics, not opaque general-purpose AI. Every decision should have a recorded reason, required resources and a cooldown. Distinct faction behavior can initially emerge from data-driven priorities rather than unique code.

### 5.2 Suggested module dependencies

```mermaid
flowchart TD
    CORE[Core and SE2 adapter] --> WORLD[World / regions]
    CORE --> MKT[Markets]
    CORE --> IND[Industry]
    CORE --> FAC[Faction identity]
    WORLD --> TERR[Territory]
    FAC --> TERR
    MKT --> ECON[Economic actors]
    FAC --> ECON
    MKT --> LOG[Logistics]
    WORLD --> LOG
    IND --> COL[Settlements]
    ECON --> COL
    IND --> YARD[Shipyards]
    FAC --> FLT[Fleets]
    YARD -. optional procurement .-> FLT
    TERR --> WAR[Warfare]
    FAC --> WAR
    FLT -. advanced operations .-> WAR
    FAC --> DIP[Diplomacy]
    IND --> RES[Research]
```

Arrows indicate likely prerequisites for the integrated experience, not hard requirements for every standalone edition. Early fixtures and fallback providers should permit, for example, testing territory with one local owner, a market with a static supplier, and warfare without fleets. Optional integration adapters connect advanced modules; avoid cyclic compile-time dependencies.

## 6. Technical design and integration boundaries

This section defines intended architecture, not a verified description of SE2's current modding API. The project must establish available hooks, threading rules, and network authority experimentally before depending on them. Prefer supported APIs where available; isolate experimental runtime plugins behind adapters. Track tested game builds and plugin versions explicitly.

### 6.1 Architecture

Use a modular C# monolith with a portable simulation library and thin game-specific integration layer. A separate server process or database is not necessary for the first prototype. Individual mechanics can be independently enabled, but initially ship one curated distribution to minimize compatibility overhead.

```mermaid
flowchart TB
    UI[In-game UI / terminals / map / dev tools] --> CMD[Commands and read models]
    CMD --> SIM[Authoritative simulation modules]
    SIM --> K[Core: time, IDs, registry, transactions, events, persistence]
    SIM --> PORT[Game integration interfaces]
    PORT --> ADAPTER[SE2 adapter / version-specific hooks]
    ADAPTER --> GAME[SE2 world: grids, inventories, entities, physics]
    K --> SAVE[Versioned save data]
    SIM --> FEED[Read models and event feed]
    FEED --> UI
```

Recommended logical structure (not a finalized repository layout):

```text
src/
  Frontier.Core/           IDs, scheduling, commands, transactions, events
  Frontier.Simulation/     domain models and module implementations
  Frontier.GamePorts/      interfaces for world, inventory and grid integration
  Frontier.SE2/            runtime hooks, adapters, networking and UI bridge
  Frontier.DevTools/       fixtures, inspectors and scenario controls
content/
  commodities/             stable definitions mapped to game items
  factions/                priorities, starting assets and relationships
  regions/                 authored locations and resource distributions
  scenarios/               starting conditions and progression fixtures
  blueprints/              approved NPC and player vessel templates
 tests/                    unit, integration, scenario and migration tests
 docs/                     mechanic specs, ADRs and playtest reports
```

The simulation should run against fake game adapters for automated testing. Avoid pretending that the abstraction makes migration to SE1 or other engines free: physical interactions, UI, persistence and networking will still require substantial integration work.

### 6.2 Minimum foundational components

| ID | Component | Minimum implementation | Acceptance test |
| --- | --- | --- | --- |
| CORE-01 | Host lifecycle and scheduler | Start/stop a world session, advance an explicit simulation clock | Multiple test ticks execute in order; no duplicate sessions after reload. |
| CORE-02 | Entity identity | Stable IDs for actors, sites, ships and other records | References survive save/load and renaming. |
| CORE-03 | Content registry | Stable commodity IDs and validation of definitions | Invalid or missing definitions are reported without corrupting saves. |
| CORE-04 | Persistence | Versioned snapshot and module data | Save, reload and compare authoritative state. |
| CORE-05 | Commands and transactions | Validate ownership, balances and stock before committing a mutation | Invalid actions fail without partial changes or duplicated goods. |
| CORE-06 | Domain events and queries | Typed notifications of committed changes and read-only state views | UI and dependent modules observe the same completed transaction. |
| CORE-07 | Game adapter | Read/write supported inventories and associate records with game entities | A physical test inventory can exchange items with one simulated market. |
| CORE-08 | Authority boundary | Host-only writes; client requests and replicated views when supported | Unauthorized or repeated requests cannot perform duplicate trades. |
| CORE-09 | Development tools | Fixture loading, time stepping, inspection and controlled resource injection | Reproduce a shortage, reload, and obtain consistent results quickly. |
| CORE-10 | Profiling and diagnostics | Tick duration, queue depth, active entity counts, ledger checks | Report expensive operations and invalid state in a test world. |

Implement the minimum viable versions alongside the first market slice. Do not spend a separate lengthy phase constructing a general-purpose engine, plugin marketplace, universal scripting language or distributed simulation framework.

### 6.3 State ownership and persistence

Use stable identifiers independent of SE2 runtime entity handles. The simulation stores strategic records and references to physical entities; the game remains authoritative for loaded physical blocks, inventories, and damage. Define which side owns each field rather than attempting to mirror all game state.

| Record | Minimal authoritative state |
| --- | --- |
| Actor | ID, owner/faction, account, assets, objectives |
| Region | ID, bounds or anchor, known deposits, discovery and ownership |
| Facility | ID, actor, location, capacity, linked physical grid or abstract stock |
| Market | Facility, commodity stock/stock reference, orders, price rules, budget reference |
| Shipment | Cargo reservation, origin, destination, carrier, departure/arrival, status |
| Vessel | Stable ID, owner, blueprint, location, role, operational state, representation |
| Conflict | Parties, objective, allocated assets, status, territorial outcome |

Initial saves can use versioned snapshots with a limited transaction/recovery journal. A full event-sourced architecture is not required. Save data should be deterministic enough for regression tests, with explicit simulation time, seeded randomness where useful, schema versions and content IDs. Snapshot writing and recovery must account for SE2's own save lifecycle; cross-save atomicity is an integration risk, not a solved property.

Module toggles must distinguish **disable for new actions** from **remove data**. Turning off an optional module should preserve its state unless the player explicitly requests a destructive migration. Back up worlds before upgrades, report missing definitions and support documented migrations for released schemas. Do not silently erase active shipments or factions.

### 6.4 Commands, events and invariants

Expose explicit commands such as `SellCommodity`, `CreateClaim`, `AssignRoute`, `FundProject` and `OrderShip`. Each command has a caller, target, validation rules and result. Authorize and apply state changes in a serialized host-controlled transaction boundary. Use events for completed actions, not as an uncontrolled chain of requests that mutate multiple modules without clear ownership.

Example interaction:

```text
Player requests SellCommodity(orderId, quantity, requestId)
  -> Resolve the physical source inventory and market order
  -> Validate caller, access, actual stock, capacity, price and buyer budget
  -> Reserve required stock/funds; perform the exchange through the adapter
  -> Commit the ledger, order fulfillment and resulting inventory state
  -> Publish TradeCompleted and update read models
  -> Return an authoritative receipt to the player
```

The exact ordering of game inventory operations versus simulation commits depends on available hooks. If the game cannot participate atomically, use idempotent operation IDs, explicit pending states, compensation/reconciliation and crash-recovery tests. Never claim atomicity merely because the domain library uses a lock.

Hard invariants:

- A physical or abstract quantity of cargo cannot be sold, transferred or consumed twice.
- A ship has exactly one active representation and one owner at any instant.
- A transaction has one durable outcome; replay or reconnect does not double-apply it.
- Material creation, destruction and transformation have explicit causes. Currency faucets and sinks are documented and configurable.
- NPC budgets cannot silently become infinite. Losses and production costs matter, even when simplified.
- A player cannot issue orders for assets they do not own or have permission to control.
- Strategic progression cannot invalidate a loaded player-built asset without an explicit, player-visible rule.

### 6.5 Simulation time and performance

Separate strategic time from frame updates. Use a configurable coarse tick for demand, pricing, production and movement; faction planning can run less frequently. For an initial test, consider a one-second scheduler and economic updates every 30–60 seconds of unpaused simulation time, then measure and tune. These are provisional test settings, not required gameplay timings. Interact with game objects on the thread and lifecycle allowed by the engine.

| Level | Representation | Example |
| --- | --- | --- |
| Strategic | Records and scheduled events | Distant factories, colony needs, ownership and economic orders |
| Operational | Individual assets with simplified state | A shipment with cargo, route, departure time and ETA; a fleet with readiness and orders |
| Tactical | Physical SE2 entities | A nearby freighter, shipyard, patrol or battle the player can enter |

Do not initially virtualize player-built grids. Keep them native until serialization, ownership and damage persistence have been demonstrated. Begin abstract operations with authored NPC fixtures only. Use explicit promotion/demotion states, proximity hysteresis, a server-wide entity budget and per-player visibility checks. Do not despawn an NPC ship while players are aboard, interacting with it or tracking it in active combat. Persist relevant damage, inventories, position and orders before demotion; do not instantiate a fresh undamaged blueprint on every visit.

A fleet engagement far away can resolve probabilistically or deterministically using simplified readiness, ship types and operational constraints. A nearby engagement uses actual game combat when feasible. Calibrate abstract outcomes against repeated physical battles; do not assume a formula based on block count produces reasonable results. If consistent transitions are not yet possible, keep the two modes explicitly separate in early scenarios.

### 6.6 Multiplayer strategy

The target is a host-authoritative simulation with clients submitting validated commands and receiving scoped read models. Do not rely on every client independently computing identical strategic decisions. Server state must persist across reconnects. Shared faction treasuries and shipyards require explicit permissions, transaction receipts and conflict handling for simultaneous orders.

Development starts with single-player fixtures and host-style authority. As soon as a viable multiplayer integration exists, exercise at least two clients on every mutation-heavy feature, particularly trading, cargo loading, asset ownership and construction. Where unofficial multiplayer cannot expose the necessary hooks, release single-player builds honestly and track co-op as blocked. Do not design a custom network transport unless necessary; prefer a replaceable bridge to supported or demonstrably compatible multiplayer infrastructure.

Default small-co-op scenario: strategic time pauses when no authorized players are connected, if host integration permits. Persistent offline progression is opt-in with warning, bounded catch-up and configurable protections. No mandatory always-online world or paid live-service infrastructure is assumed.

## 7. Playable release roadmap

The roadmap is ordered to validate the central game hypothesis early: **does independent demand and competition create compelling reasons to engineer things?** Version labels are planning identifiers, not dates, and may be subdivided into patches. Every gameplay release should be independently demonstrable in a small fixture world. Existing systems can be extended rather than completely replaced by later releases.

| Release | Mechanic increments | Player experience | Exit / playtest gate |
| --- | --- | --- | --- |
| **R00 — Integration workbench** | Lifecycle hook; state persistence; inspectable test terminal or fallback UI; one inventory read/write; authority probe; fixtures | Create a test station, alter its stock, advance time, reload the world. | A repeatable round trip from game inventory to simulation and back; no duplication on reload; record tested build and API blockers. |
| **R01 — Frontier Exchange** | One finite market order; sell physical cargo; receipt; two markets; periodic consumption; stock-based pricing | Mine or buy a commodity, haul it, sell it where demand is greater. | Price responds to shortages and deliveries; money and goods reconcile; no trivial buy/sell exploit. |
| **R02 — First Claim** | Named sites; survey marker; claim beacon; one rival faction; visible claim progress; contested access | Discover a better deposit and choose to secure it, trade for access or use a safer alternative. | Rival claims progress independently; discovery matters to location choices; consequences persist. |
| **R03 — Frontier Threat** | Finite hostile outpost; warning; bounded local patrol/raid or authored encounter; permanent defeat state; salvage | Protect a valuable site or remove the source of local pressure. | Threat stops when its allocated assets are exhausted; no repeated free enemy spawns; at least one recovery route. |
| **R04 — Industrial Chain** | One new intermediate; specialized process; capacity and power constraints; output buffering; stock/production view; manufacturing order | Build a real production line to supply a station or defense project. | Two viable factory layouts; measurable bottleneck; final product has a genuine consumer. |
| **R05 — Freight Network** | Registered docks; manifest; recurring route; cargo reservation; load/unload rules; manual piloting | Operate a repeatable supply route and design a purpose-built cargo vessel. | Ship capacity affects results; interruption is recoverable; cargo cannot duplicate across stops. |
| **R06 — Living Corporations** | Persistent faction budgets; inventories; buy decisions; production; competing suppliers; decision history | Supply one of several companies, exploit shortages, compete for orders. | NPCs can trade and run production without player intervention; no unlimited purchasing power. |
| **R07 — Settlers** | Colony hub; recurring needs; growth stages; facility capacity; funded development project | Found or supply a settlement and watch its changing demand create new opportunities. | Growth consumes actual inputs; shortages slow development; viable recovery path. |
| **R08 — Shipwright** | Ship registration; blueprint cost; queue; component reservation; construction/repair prototype | Commission a player-designed ship or repair a damaged vessel. | Exactly one vessel results from an order; costs and cancellation are correct; supported physical construction route proven. |
| **R09 — Fleet Operations** | Ship roles; group orders; one reliable autonomous route; patrol/escort; readiness; fallback | Delegate a transport or defensive task and monitor it while building elsewhere. | A delegated task completes or reports a meaningful failure; manual fallback remains available. |
| **R10 — Expansion** | NPC claim decisions; funded new outposts; constrained production expansion; faction objectives; territory map | Compete with factions that establish infrastructure and occupy valuable sites. | A world changes without player intervention; expansion has observable costs and limits. |
| **R11 — Strategic Conflict** | Abstract fleets; battle resolution; reinforcement costs; territorial outcomes; carefully bounded physical encounters | Command, supply or personally intervene in a persistent conflict. | Losses affect budgets and territory; no duplicate assets across representations; distant battles remain cheap. |
| **R12 — Diplomacy** | Standing; access agreement; trade pact; alliance/ceasefire; negotiated claims | Achieve an objective through economic or political decisions instead of combat. | At least one meaningful nonviolent path to contested resources or peace. |
| **R13 — Discovery and Research** | Survey precision; exploration rewards; research inputs; one new capability; licensing | Seek valuable new locations and unlock industrial or strategic options. | Exploration stays useful after basic industrialization; no mandatory arbitrary grind. |
| **R14 — Integrated campaign** | Scenario generation; onboarding; tuning; supported mod profiles; multiplayer/save hardening | Start a fresh world or continue a supported save into a coherent campaign. | Multiple playstyles remain useful; extended simulation, migration and co-op tests pass for the supported configuration. |

The key ordering change from a conventional economy-first roadmap is R02–R03: rivals and a finite threat appear before building a large industrial system. This tests whether competition actually improves the physical game. It also reveals early whether combat, spawning and territory control are realistic integration targets. If SE2 combat hooks are blocked, use an explicitly authored encounter or a temporary abstract rival-pressure scenario instead of falsely presenting unimplemented tactical AI as complete.

World generation (`GEN`) is a parallel content track, not a numbered release. Cheap feasibility spikes may run any time after R01 without blocking R01–R03. The first generated body (one moon in the existing system) ships as a content pack alongside R10, when factions need new places to expand into, provided SE2's official planet modding (not yet supported) has arrived. A second, generated system, with its own skybox and a first inter-system travel model, arrives with R13, where it is the main exploration payoff. R14 integrates it into scenario setup. Until a body has physical assets, it exists only as an abstract off-map region. See [WORLDGEN](docs/design/WORLDGEN.md).

### 7.1 First playable milestone in detail (R00–R03)

Use one region, two market locations, one player starting outpost, one rival and one useful commodity. The stations may use existing grids and UI where supported. A small deterministic test scenario is more useful than a large procedural map at this stage.

| Ticket | Deliverable | Concrete acceptance check |
| --- | --- | --- |
| DEV-001 | Build and load minimal plugin | Enable, open world, observe one lifecycle log and disable cleanly. |
| DEV-002 | Inspect one physical inventory | Identify owner, item ID and actual quantity; test safe addition/removal in a disposable save. |
| DEV-003 | Save one station record | Reload and recover its ID, inventory reference and account. |
| MKT-001 | Sell against one fixed order | Transfer 10 physical units for an agreed price; verify both sides and receipt. |
| MKT-002 | Purchase from a second station | Buy physical goods; enforce buyer funds, seller stock and receiving capacity. |
| MKT-003 | Consumption and price response | Advance time; station inventory falls and a new price or order appears. |
| MKT-004 | Transaction recovery and validation | Test insufficient funds, full cargo, repeat request, save/reload and interruption. |
| WORLD-001 | Register and discover a site | Find it through a marker or scanner and retain discovery after reload. |
| FAC-001 | Persistent rival identity | Display ownership, budget or claim objective; record its actions. |
| TERR-001 | Competing claim | Advance time; rival moves toward claiming a site; player can respond. |
| WAR-001 | Finite encounter | Consume allocated hostile assets; defeating the source ends its pressure. |
| UX-001 | Event feed | Display reasons for stock, ownership and threat changes. |
| QA-001 | End-to-end campaign fixture | Play a complete mine/haul/sell/claim/defend loop and reload successfully. |

Each ticket should be mergeable and locally testable; publish grouped releases when a coherent player loop exists. Avoid adding a feature just because its framework would be elegant. For example, a bespoke strategic map can wait until region information cannot be understood through existing markers and a simple list.

### 7.2 Release profiles

The default integrated campaign should be curated and tested. Optional configurations can be supported incrementally:

- **Merchant:** markets, economic actors, freight, minimal territory restrictions; no hostile expansion.
- **Industrial:** production, markets, logistics and settlement demand; optional research.
- **Frontier:** discovery, territory, industry and bounded hostile pressure.
- **Living Universe:** all supported economic, faction, fleet and diplomatic systems.

A profile is a tested configuration, not a promise that every arbitrary module combination will work. Publish dependency requirements and disable incompatible integrations explicitly.

## 8. System design notes and balancing hypotheses

### 8.1 Economy: demand before simulation fidelity

The first market can use a target stock and a bounded inventory-sensitive price curve. A buyer posts demand when its stock falls below a threshold; payments cannot exceed available cash. Use separate bid/ask prices or explicit order prices to prevent immediate round-trip arbitrage. Keep prices readable and avoid instant extreme swings from small deliveries. Later, demand should arise from production, construction, settlement consumption and replacement of losses rather than scripted stock depletion alone.

A station with only expenses eventually runs out of money. Early test fixtures may use a declared budget subsidy or external export revenue; do not confuse this with a closed economy. Replace those fixtures incrementally with identifiable revenue and spending sources. The goal is a believable economy with transparent accounting, not necessarily a macroeconomic simulation of every citizen.

### 8.2 Industry: deepen one chain at a time

Start with an illustrative chain using a native commodity and a small number of new definitions, if supported. For example, refined metal becomes a machined intermediate, which becomes an industrial assembly used by a station development project. The player should be able to inspect input rates, output rates, backlog and power availability. A full recipe overhaul, fluids, heat and maintenance are deferred until the base chain produces interesting choices.

Do not require a custom factory for every material. Preserve vanilla construction and make specialized production useful through demand, efficiency, scale and technology. Disable vanilla bypasses selectively only after an alternate path is demonstrated and migration implications are understood.

### 8.3 Factions: pressure must be bounded and intelligible

Give each starting faction a small set of owned sites, finite assets, resources and priorities. Example archetypes: a trade consortium that seeks profitable exchanges; a frontier settlement that prioritizes growth and security; an expansionist rival that competes for strategic sites; and later an alien faction with different resource requirements and expansion patterns. Avoid adding arbitrary asymmetry until the common rules work.

A first claim can be resolved through a visible progress value driven by a functioning site and a commitment of resources. A later claim requires supply and protection. Rival influence should not instantly invalidate a player base. Contested ownership can change access, market relations or mission availability before physical control changes. A hostile outpost's finite patrol allocation is an appropriate first approximation; its destruction removes that local pressure rather than triggering a larger punishment wave.

Do not make wealth or block count the only determinant of hostile behavior. Let rival objectives, proximity, intelligence, territorial interests and readiness determine pressure. Include quiet periods, warning and the ability to disengage. Military play should compete with commercial and political alternatives, not make them obsolete.

### 8.4 Fleet operations: utility before spectacle

Validate one autonomous shipment before an autonomous battle fleet. Ship classification begins with explicit roles chosen by the player. Later, derive capabilities from verified blueprint or grid characteristics. Use physical battles to calibrate abstract outcomes; avoid a single opaque combat-power score as the final model. A fleet must report what it is doing, why it failed and how to recover.

A shipyard needs actual material costs, queue capacity, completion rules and cancellation behavior. Decide whether construction physically occurs through native projection/welding, a supported automated building mechanism or a constrained abstract service only after feasibility tests. No arbitrary free blueprint spawning in the survival loop. Repair and replacement should be industrial activities rather than instant respawns.

### 8.5 Exploration: a useful map is more important than a large map

Use the existing SE2 world as the initial geography. Curated regional deposits, authored points of interest and faction locations can create strong differences between places without new planet generation. Discoveries should provide information or capabilities that change decisions: better ores, alternative routes, rare industrial inputs, commercial data or contested sites. Keep procedural generation as an explicit later research track rather than a prerequisite for the rest of the game.

## 9. Development and playtesting workflow

### 9.1 Mechanic specification template

Create a short specification for each mechanic before implementation. The design document remains the top-level contract; detailed formulas, UI layouts and API choices belong in mechanic specs or architecture decision records (ADRs).

```markdown
# [MODULE-ID] Mechanic name

Status: Proposed | Spike | In development | Playable | Released
Target release:

## Player experience
- Objective / fantasy:
- Player actions and interface:
- Meaningful decision:
- Reward and feedback:
- Failure, warning and recovery:

## System contract
- Rules and initial balancing parameters:
- Owned persistent state and invariants:
- Commands, events and public read models:
- Required dependencies / standalone fallback:
- SE2 integration assumptions and known blockers:
- Multiplayer authority and permission rules:
- Performance and save/migration considerations:

## Validation
- Minimal reproducible fixture:
- Functional acceptance checks:
- Playtest question / observable success:
- Regression and edge cases:
- Deferred scope:
```

### 9.2 Definition of a playable increment

A mechanic is not considered released simply because its code runs. It must satisfy the following:

- The player can discover, activate and interact with it through a usable interface.
- It introduces at least one consequential choice or enables an intentionally useful capability.
- Rules and outcomes are communicated; common failures have feedback and a recovery path.
- A minimal scenario demonstrates it without requiring hours of prerequisite progression.
- State persists across save/load; errors and repeated actions do not corrupt ownership or duplicate assets.
- The supported game version and configuration are documented. Multiplayer is either tested for that release or explicitly marked unsupported/experimental.
- Performance is measured in the relevant fixture, and new costs are recorded.
- An update note explains what changed, how to try it and any migration or compatibility caveats.

### 9.3 Iteration cadence

For each increment: specify the hypothesis → build a fixture → implement the smallest complete loop → run functional checks → play the loop yourself → identify friction or emergent exploits → adjust or remove the mechanic → publish the supported slice.

Keep a fast development world with resources and known starting states, a normal survival world for organic progression, and a long-running simulation fixture for autonomous behavior. Add a two-client world as soon as integration is viable. These environments answer different questions; a feature that works in a debug terminal may still be tedious in survival.

After each substantial release, run a cumulative campaign test using earlier systems. The purpose of modules is to create interactions, not isolated minigames. If a new feature makes an earlier playstyle redundant, revise the relationship between them before adding more content.

### 9.4 Evaluation signals

Avoid treating total playtime or exponential growth as success on their own. Record qualitative observations and simple telemetry with debug tools; no remote analytics collection is required.

| Question | Useful evidence |
| --- | --- |
| Is there purpose? | Player can explain why they built the last ship, factory or outpost beyond wanting more output. |
| Is there a real decision? | More than one viable response to a shortage, threat or opportunity. |
| Is the economy coherent? | Ledger reconciliation, stock history, order fulfillment, price changes with visible causes. |
| Is exploration meaningful? | Discoveries change chosen routes, production locations or investments. |
| Is faction behavior independent? | Observable changes in a no-player-intervention simulation, including failure and recovery. |
| Is pressure enjoyable? | Threats alter priorities without making building or exploration impossible. |
| Is automation rewarding? | Delegating a task frees time for other interesting activity rather than merely increasing idle income. |
| Is the game healthy over time? | No unbounded asset growth, stalled economy, dominant trivial exploit or permanent runaway faction in supported scenarios. |
| Is the implementation reliable? | Save/reload tests, duplicate-command tests, tick timing and entity counts remain within measured budgets. |

Initial playtest windows are a short mechanic test (roughly 10–20 minutes), a survival session (roughly 1–2 hours), and accelerated multi-cycle simulation. These are suggested test scopes, not promised player progression times. Longer co-op and migration tests become mandatory as those modes are supported.

## 10. Technical feasibility gates and major risks

SE2 is an evolving game. A design that assumes stable access to every engine subsystem will be fragile. Before committing to advanced features, run narrow experiments and document what actually works. The table below distinguishes integration questions from design decisions.

| Risk / question | Early experiment | Fallback or mitigation |
| --- | --- | --- |
| Runtime hooks change with game updates | Load a minimal plugin on the target build and inspect lifecycle, supported APIs and version compatibility | Isolate hooks, pin tested versions where feasible, disable unsupported integration cleanly. |
| Physical inventory access and transactions | Read, add and remove a test commodity; verify permissions, capacity and save interruption | Use a controlled terminal and supported operations; keep a simulated prototype separate until physical exchange is safe. |
| Custom UI and map integration | Display one station state and submit one validated command | Existing game UI, markers, a minimal debug panel or external local test harness; do not require a bespoke map for R01. |
| Save and migration integrity | Reload paired game/mod state after an interrupted transaction | Versioned snapshots, recovery journal, validation and backups. |
| NPC entity spawning and behavior | Spawn or author one encounter; check persistence, ownership and AI controls | Fixed scenario fixtures or abstract local pressure until dynamic spawning is proven. |
| Combat and block-level damage | Observe a small physical engagement and surviving grid state | Separate tactical and abstract modes initially; avoid unsupported fleet virtualization. |
| Shipyard construction | Build one vessel from a known blueprint using a constrained paid workflow | Manual construction with orders, material reservation and registration until automation is supported. |
| Autonomous navigation | Run one repeated freight journey with obstruction/failure tests | Manual flight, route suggestions and automated loading first. |
| Multiplayer compatibility | Two clients concurrently trade, reconnect and save | Host-authoritative design; mark single-player-only releases honestly; replace network bridge as supported APIs mature. |
| Server performance | Measure scheduler cost, entity counts and grid-heavy fixtures | Fixed budgets, coarse ticks, abstract distant actors, configurable simulation scale. |
| Conflicts with vanilla progression and other mods | Test a minimal world and a deliberately curated configuration | Additive changes first, scoped overrides, explicit compatibility profiles, no untested combinations promised. |
| Overly broad development scope | Review each release against the player-action and acceptance gate | Cut or postpone speculative architecture, excess recipes, infinite generation and advanced AI. |

Record experiments as short ADRs with game build, mod loader, methods used, observed results, limitations, and the next decision. Existing SE1 mods are useful design precedents, not evidence that their APIs or implementation techniques port to SE2.

## 11. Open design decisions

The following choices remain deliberately open until practical tests or playtesting justify a commitment:

| Decision | Working default | Revisit when |
| --- | --- | --- |
| Distribution format | One curated mod/plugin package with internal modules | Supported loader and dependencies are established. |
| World mode | A supported survival configuration with minimal vanilla progression interference | Integration tests establish how much vanilla systems can be disabled safely. |
| Currency | Reuse native credits if reliable; otherwise use an explicit mod ledger | First transactional market spike. |
| Territory geometry | Named regions or site-centered zones rather than continuous planetary borders | Claims become geographically complex enough to justify a richer map. |
| Economy fidelity | Abstract NPC production and consumption; physical player interactions | R06 proves bounded, useful commercial behavior. |
| Conflict pacing | Slow, visible, finite pressure; protected starting conditions | R03 playtests determine desired intensity. |
| Alien content | Initially authored rival assets or existing NPC capabilities, later distinct mechanics and visuals | Common faction behavior and encounter integration work. |
| Offline simulation | Pause by default in small co-op; configurable persistence later | Host lifecycle and reconnect behavior are proven. |
| Win condition | Open sandbox with optional campaign objectives | A sustained faction campaign demonstrates whether a victory state improves replayability. |
| Procedural planets | Offline-generated, curated content packs on the `GEN` track; no runtime per-player generation | The GEN spikes show that a content mod can add and spawn a planet, and saves survive a pack update. |

## 12. Immediate next steps

1. Establish a disposable SE2 development world and document the game build, loader and available modding path.
2. Build a minimal loadable C# component and verify lifecycle, inventory access, persistence, UI and authority boundaries.
3. Implement the R01 market transaction against a single physical inventory with a standalone simulation test harness.
4. Expand the fixture to two markets and one consumptive buyer, then personally complete a trading loop.
5. Add a valuable claim site, a persistent competing faction and a finite local threat as R02–R03.
6. Play that scenario in ordinary survival, not just the debug world. Decide whether it creates a compelling reason to engineer and manufacture before expanding the production system.

**First meaningful success:** A player can discover a useful location, sell goods to a station with an actual need, encounter a competing claim, and resolve the pressure through a finite action whose consequences persist after save/load. If that small experience is compelling, the project has a reason to grow.

---

## Appendix A — Design references

Use these as inspirations for mechanics, not as a feature checklist or a guarantee of SE2 compatibility.

| Reference | Lesson |
| --- | --- |
| Factorio | Throughput, supply networks, meaningful bottlenecks and industrial defense. |
| X4: Foundations | Production-driven commerce, fleet construction, independent actors and economic warfare. |
| No Man's Sky | Environmental variety, discovery and the feeling of embodied planetary exploration. |
| Starsector / Nexerelin | Faction objectives, territorial change, colonies and player participation in a larger conflict. |
| From the Depths | Custom-engineered vehicles as the units of a strategic campaign. |
| Mount & Blade | Switching between personal action and campaign-scale agency. |
| SE1 Industrial Overhaul | Interdependent manufacturing chains within the engineering sandbox. |
| SE1 Ares at War | Geography, curated strategic locations and faction-driven survival. |
| SE1 NPC Provider, SEDivers and other faction experiments | Persistent faction ownership, encounter frameworks and territorial pressure. |
| SE1 inventory, mining and fleet scripts | Incremental automation, delegation and practical player interfaces. |

This proposal is derived from the project discussion. It does not assert that specific current SE2 APIs, unofficial multiplayer frameworks or SE1 mod combinations have been tested. Validate all implementation dependencies against the actual game build before choosing a production architecture.
