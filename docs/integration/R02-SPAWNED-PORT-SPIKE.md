# R02 spike: can the mod place the trade crate for you?

Question (R02 design, section 3, option D): instead of asking the player to
build a crate that nothing touches, can the mod put one down itself when the
player presses a "Place Exchange port" button?

**In-game run: NOT RUN YET.** The `SpawnedPort` case is written and compiles
against the installed game (4.1.1.84), but it has not been launched. Until it
has, there is no go/no-go recommendation here. What follows is what R01 already
proved, what reading the game's code suggests, and what the run will check.

## What we already know from R01

From [R01-SPIKES.md](R01-SPIKES.md), measured in game:

- **It can be placed without patching the game.** The mod can create a crate
  through the game's own public building calls.
- **It must touch the ground.** The game checks each new unmoving structure once,
  within about 40 seconds, and lets go of any that is not touching terrain. A
  crate centred on the ground surface passed that check and did not move, also
  after a reload and in a copied save. Crates hovering above the ground, or
  buried completely, were let go; the buried ones fell through the planet.
- **It trades.** The two-station test (W4) traded through crates placed this way,
  and through a copy of that save.

## What reading the game's code suggests

Read in an index of an older build (4.0.0.3169), so these are expectations, not
results. The run checks the ones marked with a star.

- **Grinding (\*).** Anyone can grind it down; the game's grinder check only looks at
  safe zones, not at who owns the crate. When the last of it is ground away the
  crate is gone, and so is whatever was inside: the grinder path does not drop
  the contents, unlike destruction by damage.
- **Owner (\*).** The mod chooses the owner. If it names nobody, the game fills in a
  default owner.
- **Overlap (\*).** The calls used to place it check nothing, so the mod must check
  for itself that the spot is free. (Adding a block into an occupied spot of an
  existing structure crashed the game in R01.)
- **Clean-up.** The game removes structures when a world grows past its size
  limit. A placed crate gets no exemption from that.

## Removing the mod

A world that uses the mod does not load without it: the game shows "Loading
Failed" and leaves the save as it was, and it loads again once the mod is back
(EDGE-015 in [STATUS](../STATUS.md)). A placed crate should not change that,
because it is made only of the game's own parts. The run ends with such a load (\*).

## How to run it

The case is opt-in and hidden, and it writes only to its own disposable world:

```powershell
scripts/Build-SE2Ledger.ps1
scripts/Test-SE2Lifecycle.ps1 -Mode Ledger -LedgerCase SpawnedPort `
  -MarkerBuildInfo <ledger-build-info.json> -MarkerSource <commit> -Run
```

It places six crates near the character: one left alone; one buried, which must
fall (this shows the ground check ran); one that gets a conveyor and then a
second crate attached and removed; one that is ground down with ore inside; and
two that overlap each other. It saves, reloads, loads a copy, and finally loads
a copy without the mod. The code is `LedgerSpawnProbe.Dev.cs` in the test-only
driver. Nothing in it is part of the Player package.
