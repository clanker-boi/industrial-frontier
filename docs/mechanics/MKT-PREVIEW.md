# Frontier Exchange - two-market headless preview

Scope: implement the engine-independent portions of MKT-001 through MKT-004 together.
This is NOT completion of R01 in Space Engineers 2. Cargo, travel, money, world IDs
and consumption here are simulated. No SE2 adapter or physical mutation is enabled.
The existing R00 Exchange, CLI and save schema remain unchanged.

## Play the loop

From source:

```sh
dotnet run --project src/IndustrialFrontier.Workbench -- --frontier
dotnet run --project src/IndustrialFrontier.Workbench -- --frontier-demo
```

From a complete published workbench package:

```sh
dotnet IndustrialFrontier.Workbench.dll --frontier
```

Try these commands (paths may contain spaces; do not add shell quotes inside the CLI):

```text
markets
quote buy 20
buy 20
travel foundry
quote sell 20
sell 20
receipts
save frontier route.json
advance 5
markets
load frontier route.json
quit
```

Quarry starts with 300 units, Foundry with 40, each with 10,000 credits. The player
starts with 1,000 credits and room for 100 units. Travel consumes four explicit
simulation ticks, during which the quarry consumes one unit/tick and the foundry
five. The finite demand creates a profitable quarry-to-foundry route. This is a
small balancing fixture, not a closed production economy: there is no replenishing
supply, mining, revenue faucet or offline catch-up. Exhaustion is observable.

## Domain rules

Trades require the trader to be at the station. Receiving cargo capacity, seller
stock, buyer funds and receiving credit capacity are checked before any change.
One command ID denotes one world/station/side/quantity intent. Replay returns the
original receipt without changing state, including after travel and disk reload.
Reusing an ID for a different station, side or quantity is rejected.

Use `buy 20 <guid>` or `sell 20 <guid>` to supply a repeatable command ID. `quote`
is informational, not a price reservation. The displayed bid/ask is the next-unit
price; larger trades use marginal prices. Each inventory edge is priced once:
withdrawal uses stock before removal, deposit uses stock after addition. Ask is
rounded up to cents, bid down. A bid/ask spread makes an immediate same-station
round trip lose money; splitting the same order does not evade the price curve.

All material transfers conserve cargo + station stock. Consumption is recorded
in `Consumed`, so cargo + stock + consumed remains constant in the fixture.
Credits transfer between accounts; consumption never silently creates revenue.
Ticks never use wall-clock time. Overflow, unsupported inputs and failed requests
return the original state. The receipt journal stops new trading at 4,096 entries
instead of evicting replay protection; this limit is explicit prototype scope.

## Persistence and recovery boundary

`FrontierSaveCodec` has its own kind/version envelope and required fields. It
rejects wrong-world, incomplete, malformed, unknown-version, duplicate-property,
invalid-state and invalid-enum input. Loading completes validation before replacing
live state. The workbench writes a temporary sibling then replaces the target.
Old R00 saves are neither silently converted nor reinterpreted.

This proves only single-process domain transitions and workbench disk recovery.
It is NOT a cross-system write-ahead journal, a native world binding, authentication,
or crash-safe coordination with a game inventory. Matching a fixture world GUID
is not proof of retail save identity. Save files are not signed/trusted input.
A physical bridge still needs ownership checks, a durable intent/reservation
record, before/after native observations and fail-closed reconciliation.

## Automation

Core tests cover the complete profitable route, conservation, finite budgets,
capacity/stock/fund refusal, immediate-round-trip loss, split/batch price equality,
explicit demand, overflow, replay after reload, intent conflicts, journal capacity,
format isolation and malformed/cross-world saves. A seeded 600-step scenario
repeatedly trades, travels, consumes, saves and reloads while checking invariants.

`Test-Headless.ps1 -Publish` runs both legacy and frontier demos. Hosted fresh
Windows/Linux runners execute both `Verify-Workbench.ps1` and
`Verify-FrontierWorkbench.ps1` against downloaded bytes without source checkout.
The latter checks actual CLI routes, disk reload in a second process, duplicate
replay and invalid loads preserving live balances. Inspect exact-head CI before
calling any of those tests passed; source presence is not execution evidence.

## Delivery model

This feature does not wait for the native inspection repair in PR #17. The user
has scarce PC windows. Cloud implementation and hosted testing advance the full
coherent loop; prepared native candidate bundles validate the narrow game bridge.
PR #19 introduces resumable device-window orchestration. Keep reviewable commits,
but group installed-game observations into a single requested session. Do not
ask the PC agent to build this simulation or troubleshoot its hosted tests.
