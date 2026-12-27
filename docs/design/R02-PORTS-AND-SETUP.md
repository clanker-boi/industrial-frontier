# R02 ports and setup (PORT) - isolation rule and a shorter bind flow

December 27, 2026. Status: design accepted by the owner (section 6). Nothing
here is built yet. No code,
game launch or decompiled game code was used. Every fact about today's
behaviour comes from this repository at `01b3cd9` (v0.2.3). This document
covers the Exchange port and setup track of R02. The claim work ("First
Claim", `docs/releases/README.md`) is planned separately.

Owner input, from playtesting v0.2.x:
- Binding is opaque to players.
- Exchange setup has too many steps and feels like a text menu.
- They could not bind and did not know why. The likely root cause was that
  crates which could not be bound appeared in the list. PR #109 hid them
  behind "N nearby containers can't be ports. Why?".

The goal is fewer steps, written from the player's point of view.

**Out of scope:** the owner's polish list (feel, animations, prompt ranges,
docking smoothness) stays at the end of the roadmap, as directed. Nothing
below designs it. The 50 m presence range and the 2 km spacing are kept
as they are.

Evidence labels: **code** means read in this repository, with the file named.
**inferred** means a reasoned guess that a hidden scenario run must confirm.

## 1. Summary

- **Isolation rule:** keep today's strict test for trading. Stop using it to
  refuse a bind: a linked crate can be bound and shows *Trading paused* until
  its links are removed. Trades still need `Isolated` both before and after
  the move. Every integrity guarantee in section 2.4 stays.
- **Flow:**
  - Today a first buy takes **15 player actions** and binding alone takes 8.
  - The proposal takes **6** to a first buy, and binding takes **1 click**
    when one crate is a clear choice.
- **Fix-it messages:** every "can't be a port" reason becomes a plain
  sentence naming what to do. Where the plugin can read the blocks a crate is
  linked to, the sentence names them.
- **Slices:** six PR-sized slices, each with hidden-run scenario acceptance
  cases using the PR #108 tooling.
- **Dedicated port block:** the plugin would spawn an isolated port. It is
  attractive, but it is a spike in R02 and not a commitment (section 3.3).

## 2. The isolation rule today (code)

### 2.1 Verdicts

Isolation has three verdicts, `PortWriters { Unknown, Isolated, Shared }`
(`src/IndustrialFrontier.SE2/StationPort.cs`). The verdict comes from
`ExchangePorts.Isolation` (`ExchangePortAdapter.cs`), using reads in
`src/IndustrialFrontier.SE2.Plugin/ExchangePortNative.cs`.

The checks run in this order. The first that matches decides.

| # | Condition | Verdict |
|---|---|---|
| 1 | The crate's conveyor reach cannot be read: no conveyor system, inventory not registered, or the read throws | Unknown |
| 2 | No other inventory is reachable, but the conveyor system reports connected systems (a link to another grid) | Unknown |
| 3 | Any other inventory is reachable, in either direction (reach cap 1) | **Shared** |
| 4 | The physical link test cannot be read, or the crate's grid has more than 256 conveyor nodes to walk | Unknown |
| 5 | Any built edge from the crate's conveyor nodes reaches a node another block owns, or any cross-grid link touches them | **Shared** |
| 6 | Nothing above, but the session is younger than the settle window | Unknown |
| 7 | Nothing above, and the session has settled | **Isolated** |

Points to note:
- The test uses the conveyor graph only. It never checks block type, so a
  connector, a conveyor tube, a sorter and a docked ship's connector are all
  just "a link".
- ADR-010 amendment 6 makes the test physical. A disabled, unbuilt or damaged
  link still reads Shared, because the reachable-inventory walk skips such
  parts and on its own could pass a linked crate.
- A ship docked directly on the crate's conveyor nodes reads Shared. A ship
  docked somewhere else on the station's conveyor network, with nothing
  reachable, reads Unknown (rule 2). Either way, a station with a docked ship
  cannot bind.

### 2.2 Settle window

- **Length:** `SettleWindow` is 60 s (`ExchangePortAdapter.cs`). Session age
  is the smaller of wall-clock time and game time.
- **Start:** when the ledger loads. It is retried on the economy tick, and
  started lazily on the first read. v0.2.2 fixed the case where it started
  at the first survey, which caused the first-bind `ConveyorUnknown`.
- **Reset:** only by a new session, which means a world load. Docking and
  building do not reset it.
- **What it gates:** only the `Isolated` and `Missing` verdicts. `Shared` is
  reported at once. While it runs, the bind panel hides the refused list and
  shows "Checking conveyor connections… (about a minute after loading)."
- **Why it exists:** right after a load, the conveyor and grid state may not
  be fully built yet, so "nothing linked" cannot be trusted. "Something
  linked" can be.

### 2.3 Where isolation is checked

| Point | What happens |
|---|---|
| Panel survey | Cargo blocks within 50 m of the character are surveyed: nearest first, at most 64, refreshed at most every 5 s. A truncated scan gives no list at all. |
| Bind submit | A fresh survey runs on the server. `Shared` refuses with `ConveyorConnected`, and `Unknown` with `ConveyorUnknown` (`ExchangeBinding.cs`). |
| Panel refresh | The bound port is observed read-only. |
| Trade (`LedgerSessionState.Station.cs`) | The steps are: observe and preflight, then re-resolve, re-observe (which must match exactly) and preflight again, then one native add or remove, then observe again and verify. Verification needs `Writers == Isolated`, exact item, mass and volume deltas, and every other stack unchanged. |

There is no continuous monitoring. A trade is one synchronous continuation on
the server. Anything unexpected after the move quarantines the ledger with an
`Uncertain` receipt. There is no refund or retry.

Other bind refusals, for completeness:
- `NotStatic` / `StaticUnknown`, `NotCargoBlock` / `CargoBlockUnknown`, and
  `LootContainer` / `LootUnknown`.
- `TooFar` (more than 50 m) and `TooClose` (less than 2 km from another
  station's port).
- `AlreadyBound`, `StationAlreadyBound`, and `CurrentPortNotEmpty` /
  `CurrentPortUnknown` for a rebind (amendment 1).

### 2.4 Why isolation exists: the integrity guarantees

ADR-010 decision 4 allows a trade only when the port has no other writer, or
when a native count can attribute every change. It explicitly rejects
trusting the net change alone.

A trade is checked by comparing the port before and after the move. If a
conveyor, sorter or docked ship can write to the port during the trade:
- A correct trade can fail verification and quarantine the ledger. That is
  safe, but it is a bad experience.
- A wrong trade can pass, because another writer's change cancels it out in
  the net figure. That is unsafe: items or credits could be duplicated or
  lost.

Whether conveyor work can actually land inside one continuation is
**inferred** both ways. The design must not depend on it.

These are the guarantees every R02 option must keep. Today's code provides
all of them.

| ID | Guarantee |
|---|---|
| G1 | A trade moves items only if the port reads `Isolated` at observe, and again at verify. |
| G2 | Any difference from the exact expected change quarantines the ledger (`Uncertain`). Nothing is silently accepted. |
| G3 | `Unknown` never trades. Unreadable means no. |
| G4 | Binding never moves items, and a rebind needs the old port empty or missing (amendment 1). |
| G5 | Every check is repeated on the server with fresh reads. The client's list is advisory only. |

## 3. The R02 rule: options

### 3.1 Options

**A. Status quo, better words.** Keep strict isolation at bind and at trade,
and change only the messages and the flow.
- For: no ADR change and no new risk.
- Against: the player must make a crate isolated *before* the game will let
  them bind it. That is the exact wall the owner hit. A station built around
  conveyors usually has no isolated crate. Every docked ship blocks the bind
  as well.

**B. Lenient bind, strict trade (recommended).**
- A crate that fails isolation can still be bound if it passes the permanent
  checks: cargo block, static grid, not loot, within 50 m, at least 2 km from
  other ports, not already bound, and the old port empty.
- The panel then shows its live status: **Ready**, **Trading paused: linked
  to ...**, or **Checking connections (n s)**.
- Trading is unchanged and needs `Isolated` (G1 to G3).
- The usual docking loop becomes: dock, unload through conveyors, undock, and
  the port turns Ready at once. No rebind and no menu are needed. Undocking
  removes the link, and the settle window does not restart.
- For: it removes the opaque refusal and turns it into a visible state with a
  fix. Bind is a commitment of one click.
- Against:
  - It amends ADR-010 amendments 4 and 6. Amendment 6's "a station with a
    docked ship cannot bind" would become "cannot *trade*".
  - A player can bind a crate wired into the whole base and then find that
    trading is paused. The status line must say so plainly and name the
    links.
  - Rebinding still needs an empty port. An empty-port rebind is cheap.

**C. Docked-ship trade window.** Allow trades while one connector is linked,
for example "only a docked ship's connector, for the length of the trade".
- For: the player would not need to undock.
- Against:
  - It is exactly ADR-010 rule (b), the attributable native count, which is
    deferred to R05 Freight (R01-WRAPUP C4).
  - Without a native count, G1 would rest on the inferred belief that conveyor
    work cannot land inside one continuation.
  - "Only a ship connector" is not a graph fact today. The test is
    deliberately type-blind (amendment 6), and a docked ship can bring its
    own sorters and drills onto the network.
- Rejected for R02. It stays R05.

**D. Dedicated port block.** The plugin spawns the port: a small static grid
holding one cargo container, placed next to the player and owned by them.
Spawning was spike S8, which passed both variants and is already the R02
candidate for named sites (R01-WRAPUP A2).
- For:
  - It is isolated by construction, so there is never a "why can't I bind".
  - It reduces to one button: **Place Exchange port here**.
  - The plugin knows the port's identity without a survey.
- Against:
  - The plugin must manage the spawned grid's lifetime and ownership, and in
    multiplayer it must spawn on the server and own the result.
  - Placement can collide with terrain or other grids.
  - It conflicts with "the player built the port".
  - Players can still weld a conveyor onto it, so the strict trade check must
    stay in any case.
  - It is a large slice (L), and it shares risk with the claim-beacon work.

### 3.2 Comparison

| | A | B | C | D |
|---|---|---|---|---|
| Keeps G1 to G5 | yes | yes | needs a native count | yes |
| Removes the "can't bind, don't know why" wall | partly | **yes** | yes | **yes** |
| Handles the docked-ship loop | no | undock to trade | yes | undock to trade |
| ADR change | none | amend 4 and 6 | new rule (b) | new decision |
| Size | S | M | L, and R05 | L |

### 3.3 Recommendation

- **Ship B in R02.** Bind checks only the permanent facts. Trade keeps
  today's strict isolation, with unchanged verification and quarantine.
  Record this as ADR-010 amendment 9. Amendment 8 is reserved for S7/S8 by
  R01-WRAPUP A2.
- **Spike D during R02**, together with the S8 claim-beacon spike, and decide
  after the spike whether "Place Exchange port" becomes the default. B and D
  can coexist: a spawned port is just a crate that is always Ready.
- **Keep C deferred to R05**, and keep the settle window as it is.

## 4. Simplified setup and bind flow

### 4.1 UI constraints (code)

- **Panel:** a plugin-owned Avalonia screen with Ledger, Exchange,
  Diagnostics and Settings tabs (`LedgerPanelScreen.cs`). Its logic lives in
  engine-free models: `ExchangeBindModel`, `ExchangeTabModel` and
  `ExchangePanelView`.
- **Other surfaces:** HUD toasts already exist, for example "Loaded. Press
  Ctrl+Shift+I…". There is no block highlighting, no custom block naming and
  no shipped GPS marker; S5 proved a marker only at list level.
- **No Harmony,** by policy (ADR-006, HARMONY-PROBE).

So the proposal only reshapes the panel and models, and adds HUD toasts. In
the world, the only help is naming blocks in text. A GPS marker on the port is
an optional extra that depends on S5 (slice 6).

### 4.2 Today: 15 actions to a first buy (code)

1. Press Ctrl+Shift+I.
2. On the Ledger tab, choose **Enable for this world**.
3. Choose **Enable and reload**.
4. Reopen the panel.
5. Open the Settings tab.
6. Tick Exchange trading, which is off by default.
7. Open the Exchange tab.
8. Choose **Set up Exchange**.
9. Choose **Apply**.
10. Pick a container from the dropdown. The station defaults to the first.
    This needs standing within 50 m and waiting out the 60 s settle.
11. Choose **Bind port**.
12. Choose **Apply**.
13. Type a quantity.
14. Choose **Preview**.
15. Choose **Confirm order**.

Binding takes steps 5 to 12, which is 8 actions. Containers appear only as
"name · N m · contents · eligible" text. Refused crates sit behind "Why?" with
reason lines.

### 4.3 Proposed: 6 actions to a first buy

| # | Player does | Game shows |
|---|---|---|
| 1 | Press Ctrl+Shift+I | The Ledger tab with one card: "Industrial Frontier is off in this world. [Turn on]". |
| 2 | Choose **Turn on** | A confirm line: "Saves and reloads the world." |
| 3 | Choose **Reload now** | After the reload, the panel reopens by itself on the **Exchange** tab, with trading already on. |
| 4 | Choose **Make this my port** | The port card names the suggested crate, its distance, contents and status, and the station it serves (section 4.4). One submit sets up the Exchange if needed and binds. |
| 5 | Choose a quantity, using **Max**, a preset or typing | The order preview updates live under the field: cost, mass and volume, and whether it fits. |
| 6 | Choose **Buy** or **Sell** | The receipt, plus a HUD toast. |

- **Before and after:** 15 actions become 6. Binding goes from 8 actions to
  1.
- **Second port:** walk to the second station, open the panel, and choose
  **Make this my port**. That is 2 actions instead of about 5.
- **What disappears:**
  - Reopening the panel after the reload.
  - The Settings checkbox. Trading defaults to on when a world is enabled,
    and the switch stays in Settings as an off switch.
  - The separate Set up and Apply step.
  - The Bind and Apply double confirm.
  - The Preview step, because the preview is live.

### 4.4 Auto-suggest and auto-bind

The port card picks one crate and offers one button. Candidates are surveyed
as today: within 50 m, nearest first, server re-checked. Under rule B, every
crate that passes the permanent checks is bindable.

**Which crate is suggested:**
1. **Ready** crates (`Isolated`) come before Paused or Checking ones, nearest
   first.
2. Among those, crates already named by the player come first, and then
   empty crates.

**What the card shows:**

| Situation | Card |
|---|---|
| Exactly one bindable crate | "**Large Cargo Container** · 12 m · empty · Ready. [Make this my port]". There is no list. |
| Several | The same card for the best crate, plus "Not this one? [Choose another (3)]". That opens a short list in the same order, each row with its status line. |
| None bindable | "No crate here can be a port." Then the nearest three refused crates, each with a reason and a fix (section 4.5). |
| Station unclear | If more than one station has no port, a station picker sits above the button. It preselects the first station without a port. |

The design suggests and does not bind silently. A bind decides where trades
deliver real items, and a rebind needs an empty port, so a wrong automatic
bind costs a trip. One click keeps that cost at zero. This is open question 3.

### 4.5 Why a crate can't be a port: plain words

Each line answers "what is wrong" and then "what to do". The wording is a
draft. Final copy is not owner polish, but it needs one owner read.

| Reason (code) | Player sees |
|---|---|
| Not static | "This crate is on a ship. Ports must be on a station grid. Build the crate on your station." |
| Loot | "This is a found loot crate. Build your own cargo crate for the port." |
| Too close | "Another station's port is 1.2 km away. Ports must be at least 2 km apart." |
| Already bound | "This crate is already the port for *Station B*." |
| Too far | "Walk closer. You must be within 50 m of the crate." |
| Old port not empty | "Empty *Station A*'s current port (Small Cargo Container) first, then switch." |

When a crate is bound but paused, the port card shows these instead. Under
rule B they are statuses, not refusals.

| Status (code) | Player sees |
|---|---|
| Shared, links readable | "**Trading paused.** This crate is hooked up to Connector 2 and Conveyor Junction. Remove or grind those links to trade. Turning them off is not enough." |
| Shared or Unknown, docked ship (rule 2 or a cross-grid link) | "**Trading paused.** A ship is docked to this station's conveyors. Undock it to trade." |
| Shared, links unreadable | "**Trading paused.** This crate is connected to other blocks by conveyor. Remove its conveyor connections to trade." |
| Unknown, other | "**Can't check this crate's connections.** Trading is paused to keep your goods safe. Try a crate with nothing attached." |
| Settling | "**Checking connections…** Ready in 34 s." This is a countdown from the settle window, and the card updates by itself. |
| Missing | "**Port not found.** The crate was removed or moved. [Make another crate the port]" |

- **Naming linked blocks** means the native reader would report which other
  blocks own the nodes it already walks in rule 5. It returns at most three
  names plus "and N more". This is a new read, so slice 1 starts with a
  hidden API check. Without it, the generic Shared line above is the
  fallback.
- **Off the panel,** a HUD toast fires when the bound port's status changes
  while the player is within 50 m: "Exchange port ready" or "Exchange port
  paused: ship docked". The undock-and-trade loop then needs no panel visit to
  learn that the port is ready.

### 4.6 What moves out of text menus

| Today | Proposed |
|---|---|
| Station, container and side dropdowns | One port card and one primary button. The list appears only on "Choose another". |
| "eligible" text, and refused crates behind "Why?" | Status words (Ready, Paused, Checking) and a fix sentence per crate. Refused crates are listed only when none is bindable. |
| Typed quantity, then Preview | Max, presets and a typed field, with a live preview. |
| Settings checkbox for trading | On by default once the world is enabled. |
| Silent wait during the settle | A countdown that advances by itself. |
| No signal outside the panel | HUD toasts on port status changes, and optionally a GPS marker (slice 6, depends on S5). |

## 5. Implementation slices

Each slice is one PR. Every slice keeps the engine-free models unit-tested.
Its in-game acceptance is a hidden-run scenario from the PR #108 tooling:
- a scenario in `probes/scenarios/*.json` (`if-scenario/1`);
- steps in `probes/scenarios/steps/*.steps.json` (`if-steps/1`), with
  path/op/value asserts;
- run through `scripts/Test-SE2Lifecycle.ps1 -LedgerCase Scenario` and
  `Invoke-VisibleCheck.ps1`.

Every trade case also asserts the integrity checks: no `Uncertain` receipt,
the ledger unchanged on refusal, and the exact deltas on success.

### Slice 1: port status and plain-words fixes (M)

- **Change:**
  - Add an engine-free `PortStatus` (Ready, Paused(links), Checking(seconds
    left), Unknown, Missing) derived from today's facts.
  - Add the section 4.5 wording.
  - Add an optional `linkedBlocks` fact: up to 3 names plus a count, read
    from the rule-5 walk.
  - Bind rules do not change.
- **Accept:**
  - Unit tests cover every refusal and status mapping to exactly one message.
  - `crate-linked-tube`: a bound-depot variant with a conveyor tube on the
    crate. Assert `server.portFacts.linkedBlocks` contains the tube's name and
    the status is Paused.
  - `crate-docked-ship`: Assert the docked-ship wording.
  - `bound-depot`: Assert Ready after the settle and Checking with the
    seconds left before it.
- **Risks:** reading owner-block names is new native surface, so run a
  hidden API check first and fall back to the generic text. There is a
  string-length budget in the panel.

### Slice 2: port card, suggestion and one-click bind (M)

- **Change:**
  - Order candidates as in section 4.4, with one card and "Choose another".
  - One submit does set up (if needed) and bind. It runs on the server as
    today: fresh survey and the same checks.
  - Remove the second Apply.
- **Accept:**
  - `single-crate`: one isolated crate. After the settle the card names it.
    One Driven step makes `ledger:bindings` equal 1 and sets up the Exchange.
  - `two-crates-one-linked`: the isolated crate is suggested, even though it
    is farther away.
  - `no-eligible`: only a loot crate. The card shows "No crate here…" with the
    loot line, and binding stays at 0.
- **Risks:**
  - Merging set-up into bind moves amendment 7's economy-clock anchor to the
    first bind. That needs an ADR note and a test that the clock anchors once.
  - Server and client survey drift: the server re-check stays authoritative
    (G5).

### Slice 3: lenient bind, strict trade (rule B) (M)

- **Change:**
  - `ConveyorConnected` and `ConveyorUnknown` stop refusing a bind and
    become Paused status.
  - Trade verification is unchanged.
  - Add ADR-010 amendment 9.
- **Accept:**
  - `crate-linked-tube-bind`: the bind succeeds and the status is Paused. A
    buy is refused `NotIsolated` with the fix text. Ledger, receipts and the
    crate are unchanged. A step removes the tube. Status turns Ready with no
    new settle, and the buy applies with exact deltas.
  - `crate-docked-ship-bind`: the bind succeeds. The trade is refused while
    the ship is docked. An undock step follows, then the trade applies.
  - `rebind-paused-port`: rebinding away from a paused port that is empty
    works. If the port is not empty it is refused (G4).
- **Risks:**
  - The player is surprised that a bound port cannot trade. The Paused card
    and toast are the mitigation.
  - The amendment needs owner sign-off (question 1).
  - Under amendment 6, a dynamic grid that never moves reads Unknown for ever.
    That stays safe: paused, never trading.

### Slice 4: shorter enable flow (S to M)

- **Change:**
  - The enable card replaces the old buttons.
  - Exchange trading defaults to on for a newly enabled world.
  - After the enable reload, the panel opens on the Exchange tab once.
- **Accept:**
  - `fresh-enable`: after the enable reload, assert the panel is open on the
    Exchange tab, `trading` is true and there is no binding.
  - `existing-world`: a world enabled before R02 keeps its saved trading
    setting, so there is no silent opt-in for existing saves.
- **Risks:**
  - The timing of opening the screen during load. The fallback is the
    existing HUD toast.
  - The default for existing saves (question 4).

### Slice 5: trade form (S)

- **Change:** add Max, presets and a typed quantity with a live preview.
  Confirm is a single Buy or Sell button. The preflight is unchanged.
- **Accept:**
  - `bound-depot-buy`: set the quantity and assert the preview fields
    without a Preview action. One confirm applies with exact deltas.
  - `bound-depot-overfill`: Max is clamped to the port's free volume. Asking
    for more shows "won't fit" and cannot be confirmed.
- **Risks:** a preview going stale while a ship unloads. The fresh
  observation at apply time is still authoritative.

### Slice 6: port signals off the panel (S, and optional)

- **Change:**
  - HUD toasts on status changes within 50 m.
  - Optionally a GPS marker on the bound port, but only if S5's draw check
    passes. That needs a visible check, so it is outside hidden runs.
- **Accept:** `crate-docked-ship-bind`, extended: the undock step logs one
  "Exchange port ready" toast and rate-limits repeats.
- **Risks:** noise near the port. Rate-limit it as the diagnostics already
  do.

### Spike: spawned port (option D, runs in parallel)

- **Change:** none. This is a hidden spike reusing S8: spawn a static
  one-crate grid near the character, persist it across save and load, and
  read it as Isolated after the settle.
- **Output:** a doc-only result and a go or no-go for "Place Exchange port".
  It produces no product code in R02 unless the owner accepts it.

**Order:** 1 → 2 → 3 → 4 → 5 → 6.
- Slices 1 and 2 are worth shipping even if question 1 is answered no.
- Slice 4 does not depend on the others and can go any time after 2.

## 6. Owner decisions

**Decided December 27, 2026:** the owner accepted all four recommendations below
(signed lan-mail REF 20261227-1846-if-r02-design-for-ports-and-setup-pr-114,
message 0002).

1. **Should a linked crate be bindable, with trading paused until it is
   isolated (rule B, ADR-010 amendment 9)?** *Recommended: yes.* Trading
   integrity is unchanged, and it removes the wall you hit.
2. **Should "Place Exchange port" (a plugin-spawned, always-isolated crate)
   be pursued?** *Recommended: spike it in R02 alongside the S8 claim beacon,
   and decide after.* Do not promise it for R02.
3. **Should the game bind automatically when there is exactly one crate, or
   suggest it and wait for one click?** *Recommended: one click.* A wrong
   automatic bind costs an emptied port and a rebind. One click costs a
   second.
4. **Should trading default to on, for new enables only?** *Recommended:
   yes, for worlds enabled from R02 onward.* Existing worlds keep their saved
   setting, and the Settings switch remains as an off switch.

## 7. Risks across the track

- **ADR drift:** slices 2 and 3 change amendments 4, 6 and 7. Each slice
  carries its own amendment text, so no behaviour ships unrecorded.
- **Hidden-run coverage:** removing a tube and undocking need Driven steps.
  If the step tooling cannot remove a block, the case falls back to two
  scenarios (linked and clean) plus a visible check.
- **Multiplayer:** binding and trading stay server-validated (G5). The
  status and the toasts are client views of server facts.
- **Scope creep into polish:** feel, animation, prompt ranges and docking
  smoothness stay on the owner's end-of-roadmap polish list. Section 4.5's
  wording is the only copy work in this track.
