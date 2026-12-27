# R02 spike: can the mod place the trade crate for you?

Question (R02 design, section 3, option D): instead of asking the player to
build a crate that nothing touches, can the mod put one down itself when the
player presses a "Place Exchange port" button?

**In-game run: NOT RUN.** On December 27, 2026 hidden runs on game build
4.1.1.97 took window focus, so all game launches are on hold. The `SpawnedPort`
test is written and compiles against 4.1.1.97, but has never been launched.

**Recommendation: no decision yet.** Nothing found so far rules the idea out.
Until the run passes, keep the player-built crate (rule B in the design) as the
only route. The go/no-go is the owner's decision.

## Where each question stands

| Question | Answer so far | Basis |
| --- | --- | --- |
| Can the mod place a crate without patching the game? | Yes | Run in R01, older game builds |
| Does it stay put after save, reload and copy? | Yes, if it is centred on the ground surface | Run in R01, one world and one spot. NOT RUN on 4.1.1.97 |
| Does it work in space, with no ground? | No, not as a separate crate: the game lets it drift | Earlier test worlds |
| Does it read as Isolated after the 60-second wait? | Expected: crates placed this way traded in R01 | NOT RUN as its own check |
| What if someone grinds it down? | Anyone can, whoever owns it. The crate goes, and its contents appear to be lost | Game code; NOT RUN |
| What if a conveyor is attached? | It should read as Shared, which stops trading, and as Isolated again once removed | Our own code; NOT RUN |
| Who owns it? | Whoever the mod names. If nobody, the game picks its default player | Game code; NOT RUN |
| Can it overlap terrain? | Yes, and it must: touching the ground is what holds it | Run in R01 |
| Can it overlap another structure? | The game does not check when placing, so the mod must. What happens afterwards is unknown | Game code; NOT RUN |
| What if the mod is removed? | The world already refuses to load without the mod, and loads again once it is back. A crate should not change that | Run earlier without a crate; NOT RUN with one |

"Game code" means read, not seen happening. Grinding, ownership and clean-up
were read in 4.1.1.97; the missing overlap check in an older build (4.0.0.3169).

## Evidence from R01

From [R01-SPIKES.md](R01-SPIKES.md):

- The game checks each new unmoving structure once, within about 40 seconds, and
  lets go of any that is not touching terrain. A crate centred on the ground
  surface passed and did not move, also after a reload and in a copied save.
- Crates hovering above the ground, or buried completely, were let go. The buried
  ones fell through the planet.
- Adding a block into an occupied spot of an existing structure crashed the game.
- The two-station test (W4) traded through crates placed this way, and through a
  copy of that save.

## Trade-offs for the decision

For:

- One button replaces the building instructions, and the crate starts out isolated.
- It uses only the game's own parts, so it should add no new dependency on the mod.

Against:

- **Goods can be lost.** Grinding a crate away does not drop its contents, unlike
  destroying it by damage. A player-built crate has the same weakness, but
  players may expect more of one the mod provides.
- **Clean-up can take it.** When a world grows past the game's size limit, the game
  removes the smallest structures first, and a single crate is about as small as
  they get. This also applies to a player-built stand-alone crate, but not to one
  that is part of a larger base. The game has an exemption list; whether the mod
  could use it has not been looked at.
- **It needs ground nearby**, so space stations still need the player-built crate.
- **The mod must find a free spot itself** and refuse when there is none.
- The Shared check has to stay, because anyone can still attach a conveyor.

If it goes ahead, name the player as owner: that is clearer than the default, and
the game counts player and non-player structures against separate limits.

## What would settle it

- **Go** needs all of: the untouched crate stays still and reads as Isolated in
  the first run, the reload and the copy; the buried one falls, which proves the
  ground check ran; and the conveyor turns the crate Shared and back.
- **No-go** if the untouched crate moves, disappears or does not read as Isolated.
- Grinding, overlap and mod removal do not decide it alone. They set what the
  button has to warn about or check.

## How to run it, once launches are allowed again

The test is opt-in and writes only to its own disposable world:

```powershell
scripts/Build-SE2Ledger.ps1
scripts/Test-SE2Lifecycle.ps1 -Mode Ledger -LedgerCase SpawnedPort `
  -MarkerBuildInfo <ledger-build-info.json> -MarkerSource <commit> -Run
```

It makes four launches: place the crates and save, reload, load a copy, and load
a copy without the mod. It places six crates near the character: one left alone;
one buried; one that gets a conveyor and then a second crate attached and
removed; one that is ground down with ore inside; and two that overlap. The code
is `LedgerSpawnProbe.Dev.cs` in the test-only driver. None of it is in the Player
package.
