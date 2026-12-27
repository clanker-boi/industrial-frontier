# R01 "Frontier Exchange": wrap-up plan

*Closed: see the [R01 completion note](R01.md#r01-complete). This is the plan
as written; its "draft", "stale" and "not met" statements describe 7 Dec.*

Draft for the owner, 7 Dec 2026. Based on `main` at `1336f95`, tags `v0.2.0` and `v0.2.1`
(both published 7 Dec), installed Steam build 26536832. Read-only review: nothing was committed,
pushed, launched or deleted.

**Bottom line.** The single-station trade path is proven in game, and most of it is solid:
bind, buy, sell, replay, isolation, forced stop, Uncertain, safe worlds and PERF-002. What R01's
design is *about* is less proven. No run in the repo shows **two stations bound 2 km apart with
goods hauled between them**. No run shows **prices moving in game from ticks and deliveries**.
The **owner playtest** has not been recorded either. The second station (Foundry) was only ever
force-bound, through a Dev lever, to ports that were meant to be refused. Consumption and price
response are wired (#84) and were seen during the v0.2.0 hands-on check (#101), but no harness
case asserts them. One hidden run plus the owner playtest closes this.

---

**Owner decisions (7 Dec, signed lan-mail REF 20261207-2203-r01-wrap-up-accept-my-3-recommendations/0002-user.windows-tui):**
- A2, S7/S8: accepted as recommended. Binding stays for R01. S8 is an R02 candidate, and S7 credits are deferred.
- A3, pause: no pause control; it is a known limit.
- B2, finite market: accepted for R01.

The playtest needs to be done by someone, not by the owner specifically. The lead covers it with W4 plus a visible real-input run, done with the owner's permission for that test. Flying a ship by hand and docking by connector stays an optional owner check, and it does not block closing R01.

## 1. Acceptance scorecard

Legend: **Met** = retail evidence. **Partly** = Core or contract tests only, or retail covers only
part of it. **Not met** = no evidence.

### R01.md acceptance checklist

| # | Criterion | Status | Evidence / gap |
| --- | --- | --- | --- |
| 1 | **Bind** both stations; survives save, reload and a copied save; refuses non-static or out-of-range | **Partly** | The real host bind of the Quarry to `Iso` was accepted, and it survived a reload (W2 item 1, #98). Non-static was refused with `NotStatic` (W2 item 2). The key is stable across copy (W1b K). **Gaps:** the Foundry was never really bound (W2/W3 use `ForcedBind` on Link, Dyn, Dock and Base ports). The 2 km separation was never passed in game. A binding in the ledger after a *copied* save was not run. Out of range (over 50 m) is contract-tested only. |
| 2 | **Sell** at the quoted bid; port −N, account +quote, stock +N | **Met** | W2: sell 2, Applied, port 5→3, +6.07 cr (#98). Only at the Quarry. |
| 3 | **Buy**: port +N, account −quote, stock −N | **Met** | W2: buy 5, Applied, 0→5, −18.48 cr. W3: buys at 6→11 and 12→13 (#102). |
| 4 | **Price response**: ticks raise the consumer's bid as stock falls, a delivery lowers it; shown in panel and receipts | **Partly** | Tick wired into the Player build (`EconomyScheduler`, N2a #84; S3 pass). The hands-on check saw ticks drain the Foundry (#101, findings 1, 4, 5). That led to ADR-010 amendment 7 (set-up anchors the clock). **No harness case asserts a bid change after ticks or after a delivery.** Amendment 7 itself has not been re-checked in game. |
| 5 | **No trivial exploit**: a round trip loses the spread; splitting does not beat the curve; "R01 repeats them on retail" | **Partly** | Core-tested (`StationExchangeTests`, E1 #56). #101 closed a real exploit: the Player "Advance one tick" button let a player farm price moves, and it is now Dev only. **The retail repeat was not done.** |
| 6 | **Reconcile** through save, reload and a forced stop after an applied, unsaved trade | **Met** | W3 "Forced stop": the killed trade is gone, and the same order id applied once (#102). W2 reload. R00 PhysicalRoundtrip. |
| 7 | **Retries**: replay returns the original receipt with no port I/O; an evicted id is refused | **Met** (replay) / contract (eviction) | W2 and W3 replay with `NativeInvoked` false. Ring eviction and `BeyondJournal` are contract-tested only (E2/E3). |
| 8 | **Port isolation**; a masked transfer is never Applied | **Met** | W2 items 2, 5, 8 and 9 (linked, sorter unbuilt/damaged/unpowered). W3: switched-off conveyor, docked ship (#102). ADR-010 amendment 6. |
| 9 | **Refusals change nothing** | **Partly** | Retail: NotIsolated, WritersUnknown, PresenceUnknown, limit trip, Quarantined, NotStatic, ConveyorConnected. Contract only: insufficient units, stock, room or credits; stale revision; untested build. **`ExchangePaused` cannot be reached in Player**: no host command or button pauses the Exchange. |
| 10 | **Uncertain** quarantines; the player sees why; Acknowledge resumes | **Met** | W3 "Uncertain quarantine" through a lying port wrapper; Acknowledge resumed the session (#102). The panel side is through Preview, not clicks. |
| 11 | **Worlds stay safe**: never-enabled world untouched; a v2 world keeps its bytes; a v2 build shows "update the mod" for v3 | **Met** (with a note) | W3 NeverEnabled and V2Load (identical SHA). The FutureVersion message is retail-proven in general (R00.5 phase 6 plant case). A v0.1.x build opening a real v3 world was not run. Low risk: same code path. |
| 12 | **Performance**: PERF-002 records tick, trade and capture cost **with a full journal** in a populated world | **Partly** | W3 PERF-002: bound-port reads cost 0.5 to 2 ms per refresh next to more than 300 grids, with no frame impact (±0.03 ms). **Not measured:** the economy-tick cost, the trade cost, and a full 1,024-receipt ring (the runs held about 5 receipts). Not re-measured after the W2 survey throttle (#99). |
| 13 | **Owner playtest**: a real mine-or-buy, haul, connector and sell loop in a normal window | **Not met** | Owner-only. The v0.2.0 hands-on check (#101) found UI and economy issues, but it is not written up as this loop, and it predates amendment 7 and v0.2.1. |

### DESIGN.md §7, R01 row

| Gate | Status | Note |
| --- | --- | --- |
| Mechanic increments: one finite order, physical sell, receipt | Met | W2/W3 |
| **Two markets** | **Partly** | Both profiles ship (Quarry and Foundry, `FrontierMarket.Fixture`), and the bind flow allows two ports. No in-game run trades at both. |
| **Periodic consumption; stock-based pricing** | **Partly** | Built and wired (#73, #84, #76). Asserted only in Core and contract tests. Seen informally in #101. |
| "Prices move" | **Partly** | As row 4 above |
| "Books balance" | **Met** | Rows 6, 7 and 10 |
| "No easy exploit" | **Partly** | Row 5. The design is sound and the known exploit was closed, but there is no retail repeat. |

### DESIGN.md §7.1 tickets

| Ticket | Status | Evidence / gap |
| --- | --- | --- |
| MKT-001 Sell against one fixed order (10 units; verify both sides and receipt) | **Met** | W2 sell (2 units, not 10; exact either way). Issue #4 is still open. |
| MKT-002 Purchase from a **second station**; enforce funds, stock, capacity | **Partly** | Buys work, but only at the same station as the sells. The funds, stock and capacity refusals are contract-tested only. Issue #5 is still open. |
| MKT-003 Consumption and price response | **Partly** | As row 4 |
| MKT-004 Recovery: insufficient funds, full cargo, repeat request, save/reload, interruption | **Mostly met** | Repeat, reload, interruption and Uncertain are retail (W3). Insufficient funds and full port are contract only. |

### W3 row (task table)

| Part | Status | Evidence |
| --- | --- | --- |
| Hidden acceptance window: PERF-002, forced stop, replay, limit trip, Uncertain, v2 load, never-enabled | **Met** | R01-SPIKES "W3 results", Run 4 at `beeb710`, 10 of 10 cases (#102). PERF-002 is partly met, as row 12 above. |
| **Owner check**: a real haul through a connector in a normal window | **Not met** | Owner-only. W3 docked a spawned ship by `TryConnect`, not by flying. |

### Spike decisions still open

S7 (native `TraderComponent` and credits) and S8 (spawned port, follow-up 2: both variants pass)
both await the owner decision that ADR-010 decision 1 requires. ADR-010 "Not decided here" still
lists it.

---

## 2. Remaining items to close R01

### (a) Must do before calling R01 done

| # | Item | Size | Game run? |
| --- | --- | --- | --- |
| A1 | **W4 "two-station loop" hidden case**, one frozen candidate. Use the real host bind for both Quarry and Foundry at least 2 km apart (teleport between them). Buy at the Quarry. Move the goods to the Foundry port (a Dev write stands in for the haul). Sell at the Foundry. Assert the following: the Foundry bid falls after the delivery; it rises again after 2 or more ticks of consumption; amendment 7 (stock at defaults right after set-up, one tick per period); refusals for insufficient credits, stock and room; a round trip at one station loses the spread; the binding survives a *copied* save. Add the economy-tick and trade timing, and a pre-filled 1,024-receipt ring, to PERF-002. This closes rows 1, 4, 5, 9 and 12, and MKT-002 and MKT-003. | M | Yes, hidden (one batch) |
| A2 | Decide **S7/S8 for R01**. Recommendation: no change to R01. Binding stays. Record "S8 (surface spawn or station attach) is the candidate for R02 named sites; S7 credits are deferred" as ADR-010 amendment 8. | S | No |
| A3 | Decide **`ExchangePaused`**. Either add no pause control and list it as a known limit (recommended), or add a host command. If a toggle is added, it must wake the tick on unpause (R01.md N1d). | S | No |
| A4 | Write the **R01 completion note** in `docs/releases/R01.md`, in R00's shape (see §5). | S | No |
| A5 | **Docs truth pass**: see §4.3. | S | No |

### (b) Owner-only

| # | Item | Size | Game run? |
| --- | --- | --- | --- |
| B1 | **Owner playtest** on v0.2.1 in a fresh world, in a normal window: set up the Exchange, bind two ports at least 2 km apart, mine or buy ore, fly a ship, dock by connector, unload into the port (detach the connector first, or the port reads Shared), sell, and watch the Foundry bid move over a few minutes. Also covers: the panel's own buttons, seated presence, and whether the S5 GPS marker is drawn (if tried). A short written result (pass, or what broke) is the evidence. | M (about 30–45 min) | Yes, visible, owner |
| B2 | Answer the #101 **design question**. Neither station restocks: the Quarry drains in about 5 game hours and the Foundry is a sink with finite credits, so the loop winds down by design. Accept this for R01 (recommended), or ask for a declared supply or subsidy (DESIGN §8.1). | S | No |
| B3 | Approve A2 and A3, and the decision to **close R01** with the limits in §3. | S | No |
| B4 | Say whether `KEEN-MESSAGE-DRAFT.md` was ever sent. That message is about permission, not about game updates. | S | No |

### (c) Defer as known limits

| # | Item | Goes to | Size |
| --- | --- | --- | --- |
| C1 | Re-check the W1b, W2 and W3 facts when the tested build changes (re-checks, not blockers; currently still 26536832) | Each build bump | M, hidden |
| C2 | A Player-side harness driver for trades (W2/W3 drove the Dev pair; the Player smoke only reads) | R02 harness | M |
| C3 | Retail cross-grid link recovery after a load (W1b timing only) | R05 Freight | S |
| C4 | Rule (b): an attributable native count, to allow conveyor-fed ports | R05 Freight | L |
| C5 | Multiplayer and dedicated servers (ADR-009 seams in place) | R14 or a dedicated MP release | L |
| C6 | More commodities, more than two stations, native credits (S7), restock and production demand | R04, R06, R07 | L |
| C7 | Not reproduced: Run 1's settle window never closed (W3 Bugs). Watch `w3SettleSample` if it recurs | Watch | S |

---

## 3. Known limits to carry forward

From the v0.2.0 notes (still valid), plus what came later:

- Experimental and off by default. Per world, opt-in plus `IFExchangeTrading`. Single player only.
  Credits are simulated, never SE2 credits or real money.
- One commodity (iron ore), two authored stations, one port per station. Whole units only. A fraction left in the
  port blocks a rebind (`PortNotEmpty`).
- A port must be a cargo-family container on a static grid with **no** physical link, within 50 m, and
  at least 2 km from the other port. **Hauling therefore means unloading by hand or through a temporary
  dock that is detached before the trade**: a docked ship makes the port Shared (W3).
- About 60 s settle after a load before a port reads Isolated.
- More than 512 grids stops port lookups (fails safe).
- A dynamic grid that never moves stays Unknown: no trade and no rebind.
- Untested game build: trading stays off even with "Allow on untested build".
- The economy tick keeps running while trading is off. Each tick publishes a revision, so the revision rises
  with no trades (#101, by design).
- **New:** no in-game pause control, so `ExchangePaused` cannot be reached in Player (if A3 keeps it that way).
- **New:** the market is finite. Neither station restocks, the Quarry drains in about 5 game hours, and
  Foundry credits are finite (B2).
- **New:** presence skips a dead character; an unreadable life state still counts (v0.2.1, #102).
  Seated presence is not proven.
- **New:** S5 markers are proven at list level only. Not drawn; not shipped.
- All retail facts were measured on build 26536832 (C1).

---

## 4. Housekeeping

### 4.1 Worktrees and branches (nothing deleted)

- **98 worktrees** (95 beside the main clone, 2 under `.claude/worktrees/`, 1 in the temp folder).
  32 are detached, 6 have an upstream that is gone, 0 are marked prunable. **2 are dirty:**
  - the main clone (untracked `.claude/`);
  - the `if-rel01-wt` worktree (untracked
    `tests/IndustrialFrontier.SE2.ContractTests/StationTradeTests.cs`). Check whether this is lost work before
    touching it.
- **84 local branches**; only 8 are ancestors of `origin/main`, because most PRs were squash-merged.
- Safe approach (a script that prints a plan first, then a confirmed run):
  1. `git fetch --prune`, then list each worktree: path, branch, dirty or clean, upstream state, and its PR state
     (`gh pr list --state all --head <branch>`).
  2. Remove only **clean** worktrees whose PR is merged or closed, or that are detached at a commit
     reachable from `origin/main`: `git worktree remove <path>` (never `--force`). Then `git worktree prune`.
  3. Branches: `git branch -d` for real ancestors. Use `-D` only after `gh` confirms the PR was squash-merged
     **and** `git cherry origin/main <branch>` shows nothing unique.
  4. Keep the dirty worktrees, `local/visible-check-v020`, `local/r00-backup-wiring` and
     `local/r00-ledger-backup` (open draft PRs #37 and #34), and anything with unpushed commits.

### 4.2 `local/visible-check-v020` (unpushed)

- 5 commits on `6c8c440` (#100), 4 behind main, by clanker-boi on 6 Dec. It adds test-only
  tooling: `probes/visible-check/` (a capture-only companion plugin and `Invoke-VisibleCheck.ps1`, which sends
  guarded SendInput to the owned window), a `VisibleSeed` harness case, and policy test edits.
- **Conflicts with main** in 5 files: `SE2.LedgerSmoke.ps1`, `Test-SE2Lifecycle.ps1` and three policy tests
  (from #102 and #104).
- Its README hard-codes a local evidence folder path. Make that a parameter before it lands.
- Recommendation: push it to `origin` as-is now as a backup (owner OK needed). Then rebase it and open a
  test-only PR, kept out of the package, CI and the release gate. It is the natural tool for B1 prep and
  for the S5 "is the marker drawn" check. Size M.

### 4.3 Docs that are stale, say "draft", or wait on Keen

| File | Stale text | Fix |
| --- | --- | --- |
| `docs/releases/R01.md` (header) | "Status: plan… Nothing here runs in the game yet."; all 13 boxes unchecked; task table rows W1–W3, N1, N2 and REL not marked done | Status line; tick the boxes as in §1, with evidence links; completion note (A4) |
| `docs/releases/v0.2.0-NOTES.md` | Title "(draft)"; "Not a tag and not a release"; "Fill in the zip SHA-256…"; "Owner steps before the tag" | Mark it released 7 Dec; add the SHA and commit; drop or relabel the owner steps; point to v0.2.1 |
| `docs/integration/R01-SPIKES.md` | Lines 8–9, 448, 748–749, 821 and the W3 intro: "before Keen's 7 Dec update", "must be re-checked after Keen's next update" | "Measured on 26536832. Re-check when the tested build changes; Keen updates are re-checks, not blockers." |
| `docs/STATUS.md` | Title "DEV-003 native marker compile checkpoint"; newest entry is 5 Dec (E5); nothing on W1b–W3 or v0.2.x; "Exact next actions" still says "PR #29 DRAFT" | Add an R01 / v0.2.x checkpoint at the top; retitle; refresh next actions to R02 |
| `docs/releases/README.md` | R01 "(in-game plan)" | "(complete, v0.2.1)" |
| `docs/architecture/ADR-010…` | "Not decided here: S7/S8" | Amendment 8 (A2) |
| `HARMONY-PROBE.md`, `HOSTED-CI.md`, `KEEN-MESSAGE-DRAFT.md` | "pending Keen's answer" | Different subject (permission, not updates). Leave until B4 |
| GitHub issues #4 and #5 (R01); #2, #3 and #9 (R00, still open after R00 closed) | Open | Close with links to the completion notes |

---

## 5. Proposed closing steps, in order

1. **Owner decisions B2, B3 and A2/A3** (one lan-mail round). Unblocks everything below.
2. **A1: W4 hidden two-station case.** Write the probe and runner assertions, pe-reviewer, green CI, one
   frozen candidate, one batch. Results go in R01-SPIKES "W4 results". A failed case is rerun only after
   new reviewed source.
3. **Push `local/visible-check-v020` as a backup**, rebase it, and open a test-only PR (optional for close,
   useful for B1).
4. **B1: owner playtest** on v0.2.1, with a short written result. If it finds a product bug, fix it and cut
   v0.2.2 before closing.
5. **Docs PR** (A5, §4.3) and **ADR-010 amendment 8** (A2/A3).
6. **R01 completion note PR**, modeled on #46. Add an "## R01 complete" section at the top of `R01.md`:
   date; the PR range (#56 to #104); the tags v0.2.0 and v0.2.1; the evidence runs (W1 `1e881d3`, W1b
   `c74239e`, W2 `648f1318`, W3 Run 4 `beeb710`, W4, owner playtest); every acceptance box ticked with a
   link; and the known limits from §3. Close issues #4 and #5 (and the R00 leftovers #2, #3 and #9).
7. **Update the roadmap artifact** (runbook) and STATUS.md. Lan-mail the owner the summary, with any
   remaining ask sent as a separate message.
8. **Worktree cleanup** (§4.1): plan output first, then a confirmed run.

---

## 6. Next release: R02 "First Claim"

The PR #25 preview (`--claims`, `ClaimCampaign`, all simulated) already settles the rules: survey, a funded
finite rival (Meridian), claim or access agreement, and the slower public alternative. First steps:

1. Write the `docs/releases/R02.md` plan and ADR-011 in R01's shape. Map each simulated piece to an
   in-game anchor, with owner questions.
2. Run a static and hidden spike window. Use S8 (a surface-spawned or station-attached grid) for named sites
   and the claim beacon. Use S5 (is the marker drawn; visible check) for survey markers. Use
   NPC-HOOKS-RESEARCH (#57) for a persistent rival identity.
3. Do the engine-free groundwork first (schema v4 for sites and claims, built on the R01 ledger and the tick),
   then wire it in game behind the same per-world opt-in. Issue #6 tracks it.
