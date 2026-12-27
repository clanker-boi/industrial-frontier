# ADR-010 - physical station exchange (R01)

December 5, 2026. Status: Accepted for R01. Records the owner's answers to
the ten questions in [R01](../releases/R01.md#owner-questions-with-recommendations)
and the ledger schema v3 that R01 phase E2 implements. Builds on ADR-007
(world ledger persistence), ADR-008 (fixture inventory mutation) and ADR-009
(multiplayer adapter seam).

Owner decision: signed lan-mail
REF 20261205-2141-r01-trading-plan-accept-my-10-recommenda,
0002-user.windows-tui. Recommendations 2 to 10 are accepted as written
("Other wise sure go ahead"). Recommendation 1 is accepted with a change:
the owner asked why we don't just test native stations and spawned grids, so
both become spikes in the first device window.

## Context

R01's gate is "mine or buy a commodity, haul it, sell it where demand is
greater", with prices that respond and money and goods that reconcile. R00
proved one exact physical mutation of one fixture container (ADR-008,
DEV-002), a world-bound ledger in the native save (ADR-007) and single-player
host authority. It did not prove a station entity, a native currency, a
simulation clock, presence, or a durable binding to an arbitrary container.

## Decisions

### 1. Stations: our own records bound to a port container, with two spikes

- **Baseline.** A station is a `FrontierStation` record from an authored
  profile. In an enabled world the player binds each one to a cargo
  container on a static grid, the station's **port**. This needs no spawning,
  no patching and no native trade entity, so it is the plan R01 builds
  against.
- **Spike S7 (upgraded from a look-only lead).** Attach to or use SE2's
  native `TraderComponent` or trade station. Pass: the plugin can read a
  native station's offers and stock, or drive a trade, without patching or
  reflection over private members.
- **Spike S8 (new).** The plugin spawns a station grid that survives save,
  reload and a copied save. Pass: same grid, blocks and ownership after each,
  with no patching.
- **What a pass changes.** Either spike passing can replace or supplement
  port binding, but only through a follow-up owner decision recorded as an
  amendment to this ADR. Until then the schema and the code stay on binding.
  `PortBinding.PortKey` is an opaque durable key, so a native station or a
  spawned grid's container can fill it without a schema change.

### 2. Commodity

Ore, if spike S2 proves an exact quantum for it. Otherwise one indivisible
stackable item, the class DEV-002 proved. `ExactTransferArithmetic` already
refuses an inexact quantum, so ore cannot slip in unproven. The choice is
stored once per world as `Exchange.ItemDefinitionId`, and every station
receipt must name it.

### 3. Credits

Simulated mod-ledger credits only: `FrontierState.Credits` and the stations'
`Credits`, labelled "cr". No native SE2 currency in R01. No real money,
ever.

### 4. A physical write path in the Player build

Allowed only for ports bound in a world where the Exchange is set up. Every
trade uses the ADR-008 sequence: authority gate, replay check, native read,
exact preflight, settlement, a trial encode of both outcomes, one native
effect, a second read, an exact-delta check, then publish, in one
server-scene continuation. An unverifiable effect is Uncertain and
quarantines the ledger. The ADR-008 fixture grant stays Dev only.

**Port eligibility (independent review of #56, P1).** A matching net delta
does not prove conservation. For example, a buy of 10 that creates only 6,
while a conveyor moves 4 in, still shows +10. So a port may trade only if:

- **(a)** no other writer of the item is active during the trade: conveyor
  access to the port is disconnected or locked and verified, checked at bind
  time and again in the trade's continuation; or
- **(b)** the native call yields an independently attributable exact count of
  what it added or removed, proven trustworthy.

Otherwise the port is refused. Accepting concurrent access and relying on the
net delta alone is rejected. Spike S2 includes a masked partial or no-op
transfer case and decides between (a) and (b). The net-delta check remains as
a second guard.

**Admission order (independent review of #56, P1).**

1. Authenticate the caller and bind the session generation.
2. `StationExchange.Admit` resolves retained replays and conflicts from the
   journal, with no port I/O and no revision check.
3. The current-revision check applies only to new orders.

The generic ledger gate's StaleRevision check must not run before replay
resolution for station orders. Otherwise an identical retry after a lost
response is refused instead of getting its receipt back. E3 implements this
in the session.

### 5. Leaving quarantine

An explicit **"Acknowledge and resume"** action. It records a resolution
receipt, refunds or replaces nothing automatically, and offers "Save bug
report" first. Its receipt type and command are later R01 work (E3 or N1)
and are not part of schema v3 as frozen here. Adding them is an optional
member or a new receipt kind, decided with that task. **Decided in
[amendment 3](#amendment-3-the-resolution-receipt-r01-n1e):** an optional
`Resolution` member on the Uncertain `StationReceipt`, with no version bump.

### 6. Presence and distance

A trade needs the player's character, or the grid they control, within
**50 m** of the port. The two ports must be at least **2 km** apart, so the
loop needs a haul. Both are host facts checked at bind and trade time; the
ledger stores neither positions nor distances.

### 7. Economy tick

One tick per **60 s of game (simulation) time**, and **no ticking while the
game is paused**. Catch-up is **at most 10 ticks total after any gap; the
excess is skipped** (owner default, R01 E4): the tick consumes at most
`MaxCatchUpTicks` and moves `Tick` past the rest without consumption
(`FrontierMarket.SkipAhead`, `EconomyClock.TicksSkipped`) in the same
publish. That covers a long pause, an untested-build pause and an
unreadable clock; nothing is drained later. Time before the Exchange was set
up is never caught up (amendment 7).
Stored as `Exchange.Clock` (`EconomyClock`, default `60000` ms and `10`). The
ledger's `Tick` stays the only clock state, so reload and rollback never
apply consumption twice. `Exchange.Paused` also stops ticks.

### 8. Receipt journal: a ring of 1,024

The station receipt journal keeps the **newest 1,024** receipts and drops
the oldest, instead of the hard cap that stops trading when full (the
simulated and fixture journals keep their caps).

Why dropping is safe:

- A `StationOrder` carries `ExpectedRevision`, the ledger revision the player
  saw. `StationExchange.Settle` applies the order only as revision
  `ExpectedRevision + 1`.
- Every publish raises the revision, so by the time an order's receipt has
  left the ring, the order is stale. An identical retry is then refused:
  `Admit` reports BeyondJournal, "may already have applied, check the
  receipts". It is never applied a second time.
- A receipt still in the ring is a replay, whatever the current revision.
- **Evicted IDs are bound to their revision.** `StationExchange.NewOrderId`
  puts `ExpectedRevision` in the ID's first 16 hex digits, followed by a
  non-zero nonce. `CheckOrder` refuses an ID that is not bound to the order's
  `ExpectedRevision`. So an evicted ID cannot be re-sent with a fresher
  revision, and no retained list of old IDs is needed. We chose this over a
  retained dedup key because it is bounded and needs no extra schema.
- Each receipt stores `Revision == Order.ExpectedRevision + 1`, and the codec
  checks it and the binding.

Exception: while the ledger is quarantined, `StationExchange.Append` refuses
to drop an Uncertain receipt. It is the quarantine's witness.

### 9. The simulated trader in Player

Once the Exchange is set up, Player hides the simulated Trade and Travel
commands. Their data (`Cargo`, `Location`, simulated `Receipts`) stays in
the save, and the workbench and Dev keep them.

### 10. Version

R01 ships as **`v0.2.0`**, after `v0.1.0`, with schema v3 and an "update
every copy first" release note.

## Schema v3

```text
WorldLedger v3 = the v2 members, then
  Exchange?: {                                  // omitted while null
    ItemDefinitionId: string,                   // the one commodity (decision 2)
    Ports:  [{ StationId, PortKey, BoundAtRevision }],  // at most one per station
    Clock:  { PeriodMilliseconds, MaxCatchUpTicks },    // decision 7
    Paused: bool,                               // "disable for new actions"
    Receipts?: StationReceipt[]                 // ring of 1,024; omitted while null, never empty
  }
StationReceipt = { Order, Outcome, BeforeUnits, AfterUnits, Total, Tick, Revision, AccountId,
                   Resolution? }               // amendment 3 (N1e); omitted while null
StationResolution = { Revision, Tick, AccountId }
StationOrder   = { OrderId, StationId, Side, Units, LimitTotal, PortKey,
                   ItemDefinitionId, ExpectedBeforeUnits, ExpectedRevision }
                 // OrderId = 16 hex of ExpectedRevision + 16 hex of a non-zero nonce
```

- **Migration.** v2 to v3 changes only the version number, like v1 to v2.
  A v2 payload keeps its stored bytes until a command publishes, and is held
  to the same canonical-bytes rule as v3. A v1 or v2 payload that carries an
  `Exchange` member is Corrupt, not silently upgraded.
- **Older builds.** Every v2 reader checks `Kind`, then `Version > 2`, before
  it reads the body, so a v2 build (`v0.1.x`) reports any v3 world as
  FutureVersion: Rejected, read-only, saved unchanged, "Please update the
  mod".
- **AccountId.** On the receipt, stamped by the host: `"host"` in single
  player. The order carries no identity (ADR-009: intent, not trusted
  identity). A multiplayer adapter can fill the field later without a schema
  bump.
- **One ID, one operation.** A station order ID may not match a simulated
  trade's `CommandId` or a fixture `OperationId`. The codec checks all three
  journals.
- **Size.** A full ring with every key at its maximum adds about 1.04 MB. On
  the largest ledger the tests build (32 maximum stations, a full simulated
  journal and a SourcePending recovery journal) the payload is 3.1 MB, under
  the 4 MiB cap.
- **Goldens.** `world-ledger-v3-{active,pending,fixture-receipts}.json` are
  the frozen v2 goldens with only the version changed;
  `world-ledger-v3-exchange.json` freezes a set-up Exchange with two ports
  and two receipts. None may be regenerated to make a format change pass.

## Consequences

- R01's Player build gains a physical write path, scoped to bound ports.
  That is a deliberate widening of R00.5's "no physical write in Player",
  guarded by everything ADR-008 requires.
- Schema v3 is a one-way door for a world: once a v0.2 build publishes, a
  v0.1 build only reads it. Release notes must say so.
- Merging schema v3 makes `main` write v3. It must not reach a `v0.1.x`
  release build.
- S7 and S8 may later move stations onto native or spawned entities. The
  ledger side (profiles, receipts, ring, clock) does not depend on how a
  port is found.

## Amendment 1: binding and rebinding (R01 N1a)

December 6, 2026. Owner decision: signed lan-mail
REF 20261206-0343-r01-trading-in-game-ok-with-my-4-recomme,
0002-user.windows-tui, accepting design calls D1 (bind from a list of static
containers within 50 m), D2 (strict isolation: no conveyor connections, not a
loot container, a cargo-container block; unknown refuses), D4 (rebind when
the port is empty or missing; a missing port refuses trades) and D5 (iron
ore, with the divisible amendment in R01 N1b). Implements the bind-time half
of decisions 1 and 6 in
`LedgerSessionState.BindPort` (`src/IndustrialFrontier.SE2/LedgerSessionState.Exchange.cs`),
with the host's measurements passed in as `PortBindFacts`. The ledger stores
none of them.

- **Rebinding is allowed when the station's current port is empty OR
  missing** (no item stacks, or the container can no longer be found).
  Otherwise the rebind is refused (`PortNotEmpty`), including when the host
  cannot tell. The host names the current port it measured, and that key
  must equal the current binding. The new binding replaces the old one and
  records the new `BoundAtRevision`.
- A bind or rebind is refused unless the port's grid is static, its
  isolation verdict is `Isolated` (`Shared` and `Unknown` refuse), the player
  is within 50 m, and the port is at least 2 km from every port bound to
  another station (the host passes one distance per bound port, by key). No
  other station bound: no separation check. Any other station's port missing:
  refused (`OtherPortMissing`), because the separation cannot be measured. A
  key that is already a binding is refused. Binding is allowed while the
  Exchange is paused.
- **Codec rule (deferred from E3).** A station receipt published at or after
  its station's `BoundAtRevision` must name that binding's `PortKey`; a receipt
  from before a rebind keeps the key it was made under, which the ledger no
  longer holds, so only its station is checked. Every station with a receipt
  must be bound. A receipt at or after its station's binding that names
  another key is Corrupt. The rule cannot catch every edit: only the current
  binding is stored, so an older receipt's key, or a binding's revision raised
  above every receipt together with a new key, is not checked. A save is not
  authenticated (ADR-007). The frozen goldens already satisfy the rule and
  are unchanged.

## Amendment 2: the commodity is iron ore (R01 N1b)

December 6, 2026. Owner decision D5 in signed lan-mail
REF 20261206-0343-r01-trading-in-game-ok-with-my-4-recomme,
0002-user.windows-tui: iron ore, with this divisible amendment. Spike S2
proved an exact 1e-6 quantum for ore, so decision 2's condition holds.

- The port preflight allows a Divisible item only when its quantum is
  exactly 1e-6. Any other or unknown quantum still refuses.
- Orders, receipts and the ledger stay in whole units. The port may hold a
  fraction; the port quantity an order is checked against is the floor of
  the exact total, and the fraction is never traded.
- S2 also found SE2 capacity is mass only, so a port may report no volume,
  but only with the adapter's positive mass-only fact: a volume it cannot
  read is unknown and refuses. Verification still requires the exact mass
  delta, and a masked or partial effect still quarantines.
- A leftover fraction makes the port non-empty, so amendment 1's rebind
  refuses until the player removes it.

## Amendment 3: the resolution receipt (R01 N1e)

December 6, 2026. Lead decision D7 (R01 N1e task): record the resolution of
an Uncertain station trade as an optional member of the existing
`StationReceipt`, so schema v3 is not bumped. Implements decision 5 in
`LedgerSessionState.AcknowledgeUncertain`
(`src/IndustrialFrontier.SE2/LedgerSessionState.Station.cs`) and
`StationExchange.Acknowledge` (`src/IndustrialFrontier.Core/StationExchange.cs`).

- **The member.** `StationReceipt.Resolution` is
  `{ Revision, Tick, AccountId }`: the ledger revision that published the
  acknowledgement, the economy tick at that revision, and the host-stamped
  account (`"host"` in single player). It is the receipt's last member and is
  omitted while null. An explicit `null` is not canonical, so it is Corrupt.
- **Codec rules.** A resolution may sit only on an `Uncertain` receipt. Its
  revision is after the receipt's and at most the ledger's, its tick is
  between the receipt's and the ledger's, and its account is a valid key. No
  two resolutions share a revision, and no retained receipt was published at
  a resolution's revision: one acknowledgement per publish.
- **The command.** `AcknowledgeUncertain(context, stationId, orderId)`.
  `orderId` names the Uncertain receipt the player was shown. A station is
  quarantined when the ledger is `Quarantined` and the journal holds an
  unacknowledged Uncertain receipt of that station. The checks run in this
  order:
  1. Lifecycle, session generation, caller, environment and the untested
     build. A quarantined, decoded ledger may continue; an Oversize one may
     not.
  2. The Exchange must be set up and the station known.
  3. A receipt that already carries its resolution is an idempotent replay
     at any revision, while the receipt is still in the ring. It publishes
     nothing and returns the receipt, so a retry after a lost response is
     answered. Once an acknowledged receipt has left a full ring, a retry is
     refused instead (`StaleRevision`, or at the current revision
     `StationNotQuarantined` or `DomainRejected`), still publishing nothing;
     the panel re-reads.
  4. A new acknowledgement then needs the current revision (`StaleRevision`).
     A station that is not quarantined is refused with the distinct
     `StationNotQuarantined`. An order that is not one of the station's
     unacknowledged witnesses is `DomainRejected`. Then come
     `RevisionExhausted` and the trial encode.
  Every refusal leaves the published snapshot unchanged. No port I/O or
  presence is needed, and it is allowed while the Exchange is paused.
- **What it changes.** Only the receipt's resolution, at revision + 1. There
  is no refund, compensation, stock or credit change. The `Outcome` stays
  `Uncertain`, so replaying the original order still returns
  `StationUncertain` and never re-runs. The ledger returns to `Active` only
  when no unacknowledged Uncertain station receipt, Uncertain fixture receipt
  or recovery journal is left. Otherwise the resolution is recorded and the
  quarantine stays.
- **The ring.** While quarantined, `StationExchange.Append` pins only an
  *unacknowledged* Uncertain receipt (decision 8's exception). An
  acknowledged one is ordinary history and may leave a full ring.
- **Older readers.** No released build reads schema v3. Every `v0.1.x`
  (schema v2) reader checks `Kind` and then `Version > 2` before the body, so
  it reports any v3 world as FutureVersion: read-only, saved unchanged,
  "Please update the mod". A payload without a resolution is byte-identical
  to before, so every frozen v3 golden is unchanged and an unreleased v3
  reader from before N1e decodes it. That reader disallows unknown members,
  as ADR-008's `FixtureReceipts` precedent records, so it reports a payload
  that carries a resolution as Corrupt. The tests check this against a model
  of that reader's receipt members and strict rules, not the old build itself. Its session holds such a world
  read-only and captures the bytes unchanged; it never drops the member
  silently. A new frozen golden, `world-ledger-v3-acknowledged.json`, pins the
  member's bytes.
- **Size.** A full ring of 1,024 acknowledged Uncertain receipts with every
  key at its maximum, on the largest test ledger, encodes to 3.45 MB, under
  the 4 MiB cap (`AFullRingOfResolvedUncertainReceiptsWithMaximumKeysEncodesUnderTheCap`).
- **The panel (N2b, not built here).** The Acknowledge button offers "Save
  bug report" first. See [R01](../releases/R01.md#acknowledge-and-resume-phase-n1e).

## Amendment 4: the bind flow (R01 N1 binding)

December 6, 2026. Implements owner design calls D1, D2 and D4 (signed lan-mail
REF 20261206-0343-r01-trading-in-game-ok-with-my-4-recomme,
0002-user.windows-tui) as the player-facing bind flow, engine-free, in
`src/IndustrialFrontier.SE2/ExchangeBinding.cs`,
`LedgerSessionState.BindStationPort` and the `IExchangeBindHost` seam
(`ExchangeBindHost.cs`).

- **D1, the list.** The host reports every container within 50 m of the
  player (`PortBindSurvey`). Per container: `PortKey`, distance, and static
  grid, cargo block, conveyor connected and loot container (each yes, no or
  unknown), its stacks (display only) and its distance to each bound port.
  It also reports each bound port's state (empty, missing, occupied, unknown).
- **D2, strict isolation at bind time.** A port must be a cargo block on a
  static grid, with no connected conveyor and not a loot container. Any
  unknown fact refuses. The trade still asks the port
  adapter for its own isolation verdict in the trade's continuation (decision
  4); passing D2 at bind time authorizes nothing at trade time.
- **D4, rebind.** The player's intent is explicit: Bind for a station with no
  port, Rebind naming the current port the player saw. A rebind needs the
  current port empty or missing; occupied or unknown refuses.
- **The command.** `BindStationPort(context, stationId, portKey,
  replacesPortKey, survey)` runs the usual ledger gate first (lifecycle,
  generation, caller, environment, untested build, revision, quarantine, the
  same checks as `SetUpExchange` and `BindPort`), then `PortBindRules.Evaluate`
  on the host's fresh survey, then amendment 1's checks again. A rules
  refusal is `PortIneligible` with a typed `PortBindRefusal`; each has a
  player message. Binding is allowed while the Exchange is paused.
- **Schema.** None. Schema v3's `Exchange.Ports` already holds the binding,
  and a rebind replaces it with a new `BoundAtRevision`. No new member, no
  golden change.
- **Economy tick.** Set-up creates the Exchange, which the tick needs, so
  `LedgerRuntime.WakeEconomy()` is called after an accepted set-up. A bind
  or rebind does not change the tick and does not wake it. R01 N1d moved the
  call from the panel into the host (`ExchangeHost`), on the server scene
  right after the command, so it fires once. The host also wakes the tick
  after an accepted acknowledgement that leaves the ledger Active.
- **Seam and gating.** The production default `UnavailableExchangeBindHost`
  lists nothing and refuses every submission, so the Player build shows no
  set-up section until N1c installs the retail adapter after the W1b probes.
  Set-up and binding are gated like trading: `IFExchangeTrading`, the
  untested-build pause and the host's availability. They create Exchange
  state that only the opted-in, in-development Exchange uses, so a player who
  has not opted in never writes it.

## Amendment 5: no stack limit (R01 N1c)

December 6, 2026. Spike W1b L measured that SE2 cargo containers report no
stack-count limit (`MaxStacks` is null) and that a stackable item has no
per-definition stack maximum. So the "free stack slots" rule of decision 4
could never pass: every buy refused `StackLimitUnknown`.

- `PortObservation` gains `NoStackLimit`, the adapter's positive fact that
  the container has no stack-slot limit and the item no per-stack maximum.
  Then `SlotLimit` and `MaxStackAmount` are both null, and only mass limits
  a buy (Cargo150: 16,800 kg).
- A null stack fact without `NoStackLimit` is still unknown and refuses. A
  known slot or stack limit next to `NoStackLimit` is an invalid read.
- Verification treats a change of `NoStackLimit` as a capacity change, and
  a clean no-op requires it unchanged.
- The retail adapter sets it only when the container reads `MaxStacks` null
  and the item is stackable. `allowPartial: false` is still not relied on
  for atomicity: the exact mass preflight and the exact delta verification
  stand.

## Amendment 6: any physical link is shared (R01 N1c)

December 6, 2026. Decision 2 (isolation) is read as physical. The
reachable-inventory walk skips disabled, unbuilt and damaged parts, so it
alone could call a linked port isolated.

- The adapter reports Shared when the container's conveyor nodes connect,
  by any built edge or any cross-grid link, to a node another block owns,
  whether or not that part is enabled. It reports Unknown when that cannot
  be read.
- Isolated still needs nothing reachable and the settle window passed.
- A truncated survey is no survey that refresh, never a partial list.
- Known limits, all safe: these refuse rather than trade.
  - A dynamic grid reads Unknown only until it moves about 0.5 m or
    merges. Then the port reads Missing and can be rebound.
  - A dynamic grid that never moves stays Unknown: no trade, no rebind.
  - Any link to another grid with nothing reachable reads Unknown, so a
    station with a docked ship cannot bind.
  - More than 512 grids truncates every resolve, so nothing trades.
- The retail reader stays in the Dev build until W2 verifies these in
  game (R01.md, the N1c W2 list).

## Amendment 7: set-up anchors the economy clock (v0.2.0 polish)

December 6, 2026. Lead decision on the v0.2.0 hands-on check. An SE2
world's simulation clock (`FrameTime`) starts far from zero: S3 sampled
about 688.8M ms, some 11,480 periods. Setting up the Exchange left `Tick` at
0, so the first economy tick caught up the full 10 ticks and emptied the
Foundry (40 at 5 a tick) before the player could act. Decision 7 had
counted "an Exchange set up in an old world" as a gap to catch up. It is
not one.

- Set-up reads the simulation clock on the server scene, with the same
  reader as the economy tick. In the same publish it moves `Tick` forward,
  without consumption (`FrontierMarket.SkipAhead`), to the tick the clock is
  in: `elapsed / period`. Nothing before set-up is consumed. Station stock
  and prices are the defaults right after set-up.
- The first tick falls on the next period boundary, so within one period
  of set-up and not exactly set-up plus 60 s. One period after set-up,
  exactly one tick applies.
- No new ledger state and no schema change: `Tick` stays the only clock
  state. Anchoring the exact phase would need a stored set-up time, and so
  a schema bump, which this does not take.
- A `Tick` already at or past the anchor is left alone. Set-up never moves
  it back.
- At the host, a clock that cannot be read (off the server scene, no game
  time, a negative `FrameTime`) refuses set-up (`NotReady`). The ledger
  command itself also refuses a reading outside 0 to
  `MaxPlausibleElapsedMilliseconds` (`DomainRejected`), the same bound the
  economy tick trusts on a session's first reading. Nothing is published
  either way.
- Catch-up after set-up is unchanged (decision 7, R01 E4). A reload, or game
  time that passed outside the mod, still catches up `min(N, 10)` ticks
  for a gap of N periods and skips the rest in the same publish.
- In the same pass, the Ledger tab's R00 "Advance one tick" is Dev only
  (`IF_DEV_HOOKS`). It runs `FrontierMarket.Advance(1)`, which consumes
  station stock and moves prices outside this clock, so a player could
  drain a station and sell into the higher bid on demand. In the Player
  build it is hidden, disabled and ignored.

## Amendment 8: R01 end state (v0.2.2 and v0.2.3)

December 9, 2026 decisions, recorded at R01 close-out. They cover PRs #108 to
#113. The ledger schema (v3) and the port rules of decision 4 and amendments
1, 4 and 6 are unchanged.

- **The bind list shows only containers that would bind now** (PR #109).
  Owner decision, signed lan-mail REF 20261209-0212, 0002-user: "if I can't
  choose them, they should not be in the list". This replaces the panel list
  of amendment 4, which showed every container with its eligibility. Refused
  containers are hidden behind "N nearby containers can't be ports." with a
  "Why?" list (container, distance, plain reason). While the settle window
  runs, the panel shows that it is checking conveyor connections. The check
  at bind time on the server scene stays the authority. A larger setup and
  bind redesign is left for later.
- **The settle clock starts when the ledger session finishes loading**
  (PR #109), not at the first survey. Before this, the first bind after a
  load saw age 0 and was refused `ConveyorUnknown` for a further full window.
  If game time cannot be read at load, the clock starts on a later economy
  tick or survey (`SettleClockStarter`). The window stays about 60 s, so a
  bind or trade in the first minute after a load still refuses.
- **Refusals carry their facts** (PR #109). Every refused bind or trade has a
  reason code and the raw port facts behind it (`PortRefusalDiagnostics`).
  The panel shows "Reason: <code>" and a "Copy diagnostics" button that
  writes to the clipboard only, with no paths and no account data. Verbose
  logging adds one rate-limited line per port check and bind decision. A full
  port-facts dump is Dev only.
- **Each release is retargeted to one game build** (PR #112).
  `release/se2-reference.json` pins the Steam build and game version, and the
  release build takes `IF.TestedOnGame` and `IF.BuiltAgainstGame` from it. A
  release lists as tested only the build its pin names, and is retested on
  that build. v0.2.3 is the v0.2.2 mod code on game 4.1.1.84 (Steam
  27207783). A build Steam no longer offers is not listed. Stub tags are never
  moved.
- **Agents may publish the reference stubs** (PR #112), including the push,
  with the owner's go-ahead for each game update. Owner decision, signed
  lan-mail REF 20261209-0321-if-steam-updated-se2-to-4-1-1-84-today-b,
  message 0004. The script's protections (private-repository check,
  metadata-only stubs, immutable tags) and the owner's approval of the
  `release` environment are unchanged.

## Amendment 9: lenient bind, strict trade (R02 slice 3)

December 27, 2026. Owner decision, signed lan-mail REF
20261227-1846-if-r02-design-for-ports-and-setup-pr-114, message 0002, on the
[R02 design](../design/R02-PORTS-AND-SETUP.md) (sections 2, 3.3 and 5, "rule
B"). It amends the isolation bullet of amendment 1 and the bind rules of
amendments 4 and 6. Being Isolated is a condition of a trade, not of a bind.

- **A bind no longer asks about conveyor links.** `ConveyorConnected` and
  `ConveyorUnknown` are gone as bind refusals. Such a crate binds, and the
  port's status says why it will not trade: Paused (something is linked),
  Checking (after a reload) or Unknown (the links cannot be read).
  Where amendment 6 says a station with a docked ship cannot bind, read
  "cannot trade".
- **Every other bind refusal stays:** static grid, listed cargo block, no
  loot, within 50 m, 2 km between ports, no duplicate key, a complete survey,
  one port per station, and a rebind only from a port that is proven empty or
  missing.
- **Trading is unchanged.** The port must read Isolated before the move, again
  at the move, and after it. Otherwise the trade is refused with nothing
  changed, or quarantined if the container may have changed. The binding
  stores no isolation verdict, so a reload starts from Checking again.
- **Every bind waits for the settle window, now by its own rule**
  (`NotSettled`). Needing Isolated used to imply it for all but a crate known
  to be linked. A static or loot reading, or "the old port is empty", in the
  first 60 s after a load is not proven, and loot is not checked again after
  the bind. The panel shows "Checking connections… Ready in N s." A linked
  crate binds once the window ends. If the session's age cannot be read, no
  bind is allowed.
- **A confirmation is for the status it shows.** If the crate's status or
  reason changes while the bind confirmation is open, the player must review
  and confirm again.
- **Ready follows the link, not a clock.** Removing the link or undocking
  makes the port Ready on the next read. The settle window runs once a
  session, from load.
- Known limits, all safe: these pause rather than trade.
  - A station grid with a rotor, piston or hinge is joined to another grid
    for as long as the part is there, so its port binds and never trades.
  - A bound port on a grid that turns dynamic keeps amendment 6's limit: no
    trade, and no rebind until it reads Missing.

## Not decided here

- Whether S7 or S8 replaces or supplements binding (decision 1). For R01 the
  owner kept binding (December 7, see the
  [wrap-up plan](../releases/R01-WRAPUP.md)): S8 is an R02 candidate and S7
  credits are deferred.
- Multiplayer attribution and permission facts beyond the `AccountId` field
  (ADR-009).
- More than one commodity, more than two stations, native currency.
