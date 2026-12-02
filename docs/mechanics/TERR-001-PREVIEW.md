# First Claim - independently playable simulation preview

Implements the decision in DESIGN.md R02 and issue #6 in the headless workbench.
This is NOT native R02 acceptance: no game survey marker, mining, beacon, ownership,
UI or physical transfer is installed. Existing --frontier/--recovery/legacy modes
and their save formats remain unchanged. No device-testing window is required.

## Action, decision and consequence

Start at Quarry with 1,000 credits, empty 100-unit cargo and two existing finite
markets. Iron Ridge is a survey lead. You can fund a claim early, buy access after
Meridian Prospecting wins, or use the slower public Safe Field. Then mine, haul
and sell through FrontierMarket. This tests a resource-access decision rather than
adding a generic faction framework or an endlessly scaling opponent.

| Fixture | Rules |
| --- | --- |
| Safe Field | 80 finite units, 5 units/tick, always public in this scenario. |
| Iron Ridge | 240 finite units, 20 units/tick, survey required; extraction needs your completed claim or purchased access. |
| Your beacon | 200 credits plus 10 cargo units, six progress ticks, no refund after losing. Requires visiting and surveying the ridge. |
| Meridian | Starts with 320 credits and 10 materials. At tick 8 it can spend 200+10 to start its six-tick claim. Without inputs it cannot start. It does not replenish or steal the player's completed claim. |
| Access agreement | Once Meridian owns the ridge, pay it 150 credits once for permanent extraction access to the remaining finite deposit. Ownership stays with Meridian. |

Claim fees transfer to an explicit charter account. Beacon materials enter an
explicit construction sink. Mining moves material out of a finite deposit, not
out of nowhere. Market consumption remains an explicit sink. Total credits are
21,320; total materials including remaining deposits and sinks are 670.
These are authored test-scenario totals, not a general world economy.

All successful actions consume simulation ticks. Buy/sell, survey, funding and
access take one tick; mining takes ceiling(units/rate); wait accepts 1..4096.
Travel costs: quarry-safe 1, quarry-ridge 2, safe-ridge 3, foundry-ridge 3, all other
routes 4. No wall-clock/offline progress. Queries, rejected commands, save/load
and identical command replay consume no time. Mining/commands are synchronous
model transitions, not cancellable vehicle journeys or real-time mining jobs.

Rival funding is checked at the start of each advanced tick. Funded claims gain
one progress per tick until an owner is declared. Earliest completed claim wins;
if both complete together the earlier funded claim wins, player first on an exact
start tie. A player's claim funded at tick 7 first advances at tick 8; Meridian
can fund at tick 8, and both reach six at tick 13. Funding at tick 8 is too late.
The actual rule, deadline, travel times, costs and progress are visible in the CLI.

The rival only pursues this one claim. It does not yet mine, trade, build ships,
conduct combat or implement general faction AI. No free attacks, reinforcement
waves or player-wealth scaling are introduced. There is no win screen: the useful
outcome is access to scarce material plus a finite profitable delivery.

## Play

```sh
dotnet run --project src/IndustrialFrontier.Workbench -- --claims-demo
dotnet run --project src/IndustrialFrontier.Workbench -- --claims
# Downloaded full package, with .NET 10 runtime:
dotnet IndustrialFrontier.Workbench.dll --claims
```

Early secure route:

```text
buy 10
travel ridge
survey
claim
wait 5
mine 20
travel foundry
sell 20
receipts
save first claim.json
quit
```

Negotiation route starts with `wait 13`, `travel ridge`, `survey`, `access`, then
`mine 20`, `travel foundry`, `sell 20`. The safe alternative is `wait 13`,
`travel safe`, `mine 20`, `travel foundry`, `sell 20`. All three are exercised by
--claims-demo and the published-package verifier. They are examples, not a claim
that the final game's timing/rewards are balanced.

`status`, `sites`, `markets`, `receipts` and `help` are read-only. Every gameplay
command accepts an optional trailing GUID. `replay <guid>` repeats a recorded
intent, including its original location, without repeating effects or time. Reuse
of an ID for a different intent is refused. Command IDs survive save/reload.

## Persistence and limits

ClaimSaveCodec has its own kind/version and explicit world expectation. All fields,
nested progress, resource totals and command/market receipt relationships are
validated; duplicate/unknown/missing fields and wrong formats/worlds refuse load.
Validation is structural/invariant checking, not a signature, full historical
resimulation or anti-cheat. Public records/arrays are not client trust boundaries.
The CLI uses a fixed authored simulation world, not a retail save name or entity ID.

The bounded journal retains at most 2,048 commands, then refuses new commands
rather than forgetting replay protection. Saves are bounded to 2,097,152 characters.
Paths with spaces use the whole remaining command argument, without extra quotes.
Save replaces the named file; practice with new filenames. Cooperating writers
use a sibling .claim-lock, staged bytes are flushed, and known file replacement
failures use the workbench's bounded publication policy. Failed publication retains
staged evidence. This is not hostile-user, cross-system or power-loss certification.
A rejected load never replaces the current session. Copies/rollbacks of simulated
saves are allowed as normal practice saves; they are not game checkpoint evidence.

## Verification

Code 43add3d5181ab08425f37dbcb4398c1cdf387b05 passed all four jobs in Actions
46980161644. Windows TRX: 162 core tests (27 new claim cases), 94 source-contract
tests, zero failed. Both fresh Windows/Linux package consumers exercise four modes.
Claim checks cover all three delivery paths, persistent funded rival progress,
paid-access replay, duplicate claim/trade after process restart, finite depletion,
capacity/location/quantity refusals, invalid saves preserving current state and EOF.
The domain suite also includes a 500-command seeded mixed run with reloads.

The native integration gates remain in ADR-005 and docs/releases/R00.md. Do not
ask the PC agent to run SE2 just to validate these pure simulation changes.
