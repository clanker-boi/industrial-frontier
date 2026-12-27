# Industrial Frontier — technical architecture

DESIGN.md is the product specification.

## Current state (December 27, v0.2.3)

R00 to R01 are built and released. The sections below are the original proposal;
where they differ, this section and the [ADRs](docs/architecture) apply.

- `IndustrialFrontier.Core` holds the simulation, the world ledger (schema v3)
  and the station exchange. `IndustrialFrontier.SE2` holds the engine-free
  session, command, binding and port rules. `IndustrialFrontier.SE2.Plugin` is
  the released native mod, built as Player or Dev ([R00.5](docs/releases/R00.5-INSTALLABLE.md)).
- The ledger is saved inside the world save and bound to the world
  ([ADR-007](docs/architecture/ADR-007-WORLD-LEDGER-PERSISTENCE.md)). No runtime patching.
- Stations are ledger records bound to player-chosen port containers. A trade is
  one native effect in one server-scene continuation, published with its receipt;
  an unverifiable effect quarantines the ledger. There is no separate intent
  journal ([ADR-010](docs/architecture/ADR-010-PHYSICAL-STATION-EXCHANGE.md)).
- The economy ticks on game simulation time.
- Single player only. The multiplayer adapter seam is proposed
  ([ADR-009](docs/architecture/ADR-009-MULTIPLAYER-ADAPTER.md)).
- Releases are built in CI against private reference stubs, one game build each
  ([HOSTED-CI](docs/integration/HOSTED-CI.md)).

## Boundaries

```mermaid
flowchart TD
    WB[Headless workbench] --> Core[Simulation core]
    Game[Future SE2 runtime host] --> Adapter[SE2 adapter contracts]
    Adapter --> Core
    Tests[Tests] --> Core
    Core --> State[Versioned state and commands]
```

The core must never reference VRAGE assemblies, Harmony, game entities, wall-clock time, UI or networking. The SE2 project is a boundary contract. SE2.Plugin is a separate experimental native host, targeting the documented retail .NET 9 runtime; its build requires the installed game. Core and adapter contracts target .NET 9, while the workbench and tests target .NET 10. See docs/integration/SE2.md for evidence and verification gates.

## Ownership and execution

One authority (single-player host or eventual server) owns the simulation. Commands express intent and are authenticated by the host. The core validates domain rules and emits a new state and a receipt; it does not accept trusted client balances or inventories. A single serialized command queue is planned; current workbench is single-threaded.

Use integer quantities with explicit resource units, decimal credits, stable identifiers, simulation ticks and deterministic ordering. Avoid global randomness; persist seeded streams when added. Game-thread mutations must be marshalled by the adapter. Readers see snapshots, never partially applied commands.

The initial exchange is intentionally narrow: one player, one station, one commodity, simulated inventories and finite budget. Its state transitions are pure, and repeated sale IDs with identical intent return the recorded receipt without changing balances. No production event bus or generic ECS is necessary yet.

## Persistence

Current JSON format has an explicit schema version. The workbench saves to a temporary sibling and moves it into place, but is not a crash-safe cross-system journal. Reject unknown schema versions and invalid state. Add migration tests before a version bump.

Future game integration must bind state to a stable world identity. Use a journal of transaction intent, reservations, physical application, completion and recovery. Do not treat a successful abstract command as proof that physical inventory was mutated. Test interruptions between each step. If safe reconciliation is unavailable, disable trading rather than permit duplication.

## Planned modules

| Module | Owns | Consumes |
| --- | --- | --- |
| World | Locations, discovery, claims | Clock |
| Economy | Accounts, markets, orders, receipts | Locations, inventory ports |
| Industry | Recipes, capacities, jobs | Resource registry, inventories |
| Logistics | Routes, manifests, reservations | Locations, inventories, ships |
| Factions | Identity, assets, goals, relations | Economy, territory |
| Settlements | Needs, growth, projects | Industry, economy |
| Fleet | Blueprints, ship registry, orders | Industry, logistics |
| Warfare | Conflict, losses, finite threat | Factions, territory, fleet |
| Research | Projects, knowledge, capabilities | Industry, exploration |

Add explicit interfaces when a second consumer actually exists. Modules emit domain events after a successful commit; events describe facts, not implicit instructions to mutate shared state. Persist events only when needed for auditing/recovery. Do not use an event bus for invariants that require an atomic transaction.

## Physical vs abstract assets

One stable asset ID; at most one authoritative representation at a time. Planned lifecycle: abstract -> materializing -> physical -> dematerializing -> abstract (or destroyed). Persist transition intent and reconcile on reload. Nearby physics is delegated to SE2; distant operations use deterministic bounded models. Never materialize a destroyed asset or independently simulate a physical ship's inventories.

## Integration gates

1. Record exact SE2 build, game runtime, loader and supported hooks; load/unload a minimal plugin.
2. Prove lifecycle and game-thread dispatch in a disposable world.
3. Read physical inventory and identify stable item/owner/grid IDs. Probe reversible mutations safely.
4. Verify a world-scoped persistence hook and reload.
5. Verify authority and disconnect/rejoin behavior. Treat unofficial multiplayer as unsupported until tested.
6. Implement terminal UI or a temporary debug interface. Then bridge the first market transaction with a recovery journal.

CI must remain game-independent; a separate opt-in local integration suite will require a legitimate installed copy. Never commit game DLLs, saves with personal data or credentials.

## Decisions

- ADR-001: modular monolith, pure simulation first; no external services.
- ADR-002: .NET 10 SDK and headless host; .NET 9 Core, adapter and retail plugin target based on Keen's prototype toolkit. Confirm against installed build.
- ADR-003: serialized authoritative commands; duplicate intent protection; no speculative client writes.
- ADR-004: release small playable slices; postpone reusable abstractions until their use is clear.
