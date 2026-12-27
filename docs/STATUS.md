# Industrial Frontier — living status

## Current checkpoint: R01 complete, December 27

R01 (Frontier Exchange) is closed. The latest release is
[v0.2.3](releases/v0.2.3-NOTES.md), built and tested for game 4.1.1.84 (Steam
27207783). The [R01 completion note](releases/R01.md#r01-complete) has what
shipped, the tests and the known limits.

**Open.**

- The owner's flying playtest on the released package.
- R02 planning: the port isolation rule, simpler binding and set-up, then the
  [First Claim](../DESIGN.md#7-playable-release-roadmap) slice.
- The owner's polish list, deliberately deferred to the end (see the
  completion note).

The sections below are the historical log, newest first. Their "next",
"draft" and "pending" statements were true when written.

## Hidden launches took the foreground on 4.1.1.97; launch gate, December 27

Four hidden launches held the foreground for about 0.1 to 0.3 s: W4 twice,
flight-seed and bound-depot once each, always the second launch. No game was
started for this work.

- In every launch, on every build, the hidden game activates its window
  0.5 s to 3 s after "Creating Window". That line is in clean and failed runs alike.
- What differed is whether the game could take the foreground:

  | Foreground at start | Lock | Launches | Took the foreground |
  |---|---|---|---|
  | terminal | held | 10 | 0 |
  | terminal | refused | 4 | 4 |
  | another program | held | 2 | 0 |
  | another program | refused | 42 | 0 |

  The terminal was the one the runner was started from. This counts launches with a
  foreground log. One older failure (December 5) has no log of what was in front.
- The game's window class (`GameWindow`) has no change that affects activation
  between 4.0.0.3169 and 4.1.1.97. Its 4.1.1.84 code is not available here (stubs only),
  and the renderer was not compared.
- The cause is not proven. All four failures had the terminal in front and the lock
  refused, but all four were also the second launch of their runner. So the launch
  order remains a possible cause. The build and the desktop state also changed together:
  every earlier logged run had another program in front.
- Not known: why Windows gave the lock to the first launch and refused it to the
  second in the same runner.
- Fix: `scripts/SE2.HiddenLaunchGate.ps1`, read-only, before every hidden launch
  (lifecycle runs, the visible check's Hidden mode, both probes).
  - It refuses unless the PC had no keyboard or mouse input for 5 minutes
    (`-MinIdleMinutes`, at least 1).
    The input clock is `GetTickCount`; a missing or implausible time refuses.
  - It refuses while Windows reports a full-screen program, a presentation or a Store app.
    Gamepad input does not count as input, so this covers an owner playing with a controller.
  - It refuses while the PC is locked or shows a screen saver, which hides what is in front.
    `-AllowLockedSession` lifts only this rule, is off by default, needs the owner's
    permission and is recorded in the result.
  - After a stop, the runner looks again for a few seconds for a game process of this run and
    stops only that one. Any other game process left running makes the run a failure.
  - Without a held lock it also refuses when the foreground program is an ancestor
    of the runner (Explorer included), a terminal, a console client, VS Code, missing or unknown.
  - Without a held lock it also refuses unless the Windows foreground lock timeout is longer
    than the idle time plus 15 minutes for the start. It only reads that setting.
  - "Held" is the result of the latest lock attempt. Windows refuses a repeat by the holder,
    so a lock counts as held only until the next attempt 25 ms later. In practice, a
    terminal or Explorer in front refuses or stops every launch.
  - All runners ask again until the world has loaded, about twice a second (the visible check
    can be slower), and stop the game on new input or an unsafe state. Cycle mode asks for the whole run.
  - Device windows record a refusal or a clean stop as Blocked, which can resume. A focus
    violation, a leftover process or missing evidence stays a safety stop.
  - Both probes now run the focus monitor. The monitor and its verdict are unchanged.
- Limits: the gate lowers the risk, it does not prove a launch safe. A controller game in a
  normal window is not detected. It has not run with a real game yet.
- For the first real run: read `launchGate` in the controller result. `inputTickChanged` and
  `inputChangedAfterMs` say whether and when the last-input tick moved during the start. If it
  moves right after the window is created with nobody at the PC, the game's own start causes
  it, and the new-input rule would stop every launch.
- Assessed, not tried: starting the game on its own desktop (`CreateDesktop` and
  `STARTUPINFO.lpDesktop`). It would show on the screen only after a `SwitchDesktop`
  call, and it has its own foreground. Open points: whether the renderer presents
  there, that the close and the focus monitor must work across desktops, and
  that a program Steam starts itself would still open on the normal desktop.

## Test tooling: generic scenarios and step files (PR #108), December 8

A new test is a scenario file (`probes/scenarios/*.json`, schema `if-scenario/1`,
see `probes/scenarios/README.md`) plus optionally a step file
(`probes/scenarios/steps/*.steps.json`, `if-steps/1`). No new driver or probe code.

- Hidden ledger case: `scripts/Test-SE2Lifecycle.ps1 -Mode Ledger -LedgerCase Scenario -ScenarioFile <file>`.
  It builds in a fresh disposable world (Scenario spike, saves), checks a copy
  (ScenarioCheck spike, never saved), runs the generic gates, copies the seed to
  `saves/<name>-seed` and writes `scenario-report.json`.
- Shipped scenarios: `visible-seed` and `flight-seed` (ports of the VisibleSeed and
  FlightSeed cases); `space-depot` (EmptyWorld, two stations 600 m apart, two
  ion-thruster ships, Exchange set up, an inventory seed, the character seated);
  `bound-depot` (planet, a pre-bound isolated quarry port, an atmo-hauler, a seated character).
- Hidden runs passed locally: visible-seed (20/20 gates); flight-seed (36/36 gates:
  ship roles, six thrust axes, 11/11 powered, cargo reaches the connector, connectors
  unconnected).
- space-depot's first run (then with a binding) passed every gate except the bind: both
  ion haulers (roles, six axes, 11/11 powered, cargo reaches the connector), the seat, the
  seed and the Exchange set-up. The bind was refused NotStatic: the game makes a static
  grid with no voxel to anchor to dynamic, so the compiler now refuses bindings and
  isolated stations on EmptyWorld. The run without the binding is still to do.
- bound-depot: was refused ConveyorUnknown because the settle clock started at the first survey. Fixed by starting it at
  ledger session load (needs release approval as v0.2.2); the hidden bound-depot run now binds. New diagnostics: refusal
  reason code and facts, panel "Copy diagnostics", Verbose per-port log, Dev port-facts dump.
- Visible check: `Invoke-VisibleCheck.ps1 -Action Hidden | Driven | R01 | R01Preflight | OwnerPlay`.
  R01 now runs `r01.steps.json` through the same per-step guard and no-redo-after-commit
  rule. Optional pre-launch hold hook: `~/.if-prelaunch-hold.ps1`.
- Not yet verified: Driven and OwnerPlay have not been run visibly with this tooling.
  The ion-hauler template is unproven in flight.
- Dev-only: the Player package policy refuses the new types, file names, schemas and
  the `IF-SC-` prefix.

## R01 E5 Exchange tab presentation and schema v3 review

The SE2 assembly formats board rows and receipts from one v3 ledger snapshot.
A quote checks its persisted port binding and dry-runs Core settlement before
offering confirmation. The confirmation retains the session generation and
exact revision-bound order for a retry after a lost response. The host still
validates and executes the order. After an explicit stale-revision refusal,
the UI can re-preview from fresh observations and request confirmation of a
new order. A missing response still requires retrying the exact original
order. Typed Player `PortRefusal` and all current ledger refusals have
player-facing guidance.

Local `Test-Headless.ps1 -Publish` passed with 313 Core and 989 contract
tests on the integrated branch. Next, wire the model into the Exchange tab
in N2b. Retail UI and inventory behavior are pending that integration.

## Offline game-compatibility check, December 5

`scripts/Test-GameCompat.ps1` (tool `tools/IndustrialFrontier.CompatCheck`) checks
that every game type and member our plugin DLLs reference still resolves, with
the same signature, against a game build's assemblies or its reference stubs.
It is metadata only and needs no game launch. It is meant for the 7 Dec SE2
update. The release workflow now runs it on the packaged DLLs against the stubs
before the draft release. `Publish-RefStubs.ps1` runs it against new stubs, and
`-CompatPlugin` adds the update-day check of the old DLLs. Usage:
docs/integration/GAME-COMPAT.md.

- Steam build 26536832 (4.0.0.3169): the Player and Dev builds PASS against the
  install and against the 26536832 reference stubs. No breaks, no warnings.
- 13 synthetic unit tests (v1/v2 assemblies emitted during the test) and
  tests/scripts/Test-GameCompatCheck.ps1. Test-ReleaseWorkflow has 3 new negative
  self-tests (34 in total after the merge with the phase 7 release tooling).
- Not run: `Publish-RefStubs.ps1 -Verify` with the new step. SE2 was running
  (another agent's slot), and the script refuses while SE2 runs.
- Review fixes (supersedes #67): field static/instance switches; only virtual
  methods satisfy interface slots and only real overrides satisfy abstract
  members; protected nested types need a derived user; base calls to now-abstract
  methods; generic constraint changes and unproven constrained instantiations;
  `InternalsVisibleTo` with `PublicKey=`; release zip DLL allow-list
  (`-Package`, duplicate entries refused). A second review added: explicit
  implementations matched by full signature; overrides of now-internal virtuals;
  constraints checked per owning type or method, also for plugin generics of
  game types; class/struct switches of game types. Each break has a synthetic negative test, most also run the
  synthetic plugin to show the runtime failure. Player and Dev still PASS against
  the installed build 26536832.

## Hidden-harness focus guard and focus diagnostics, December 5

The PR #71 lock is taken once, before `Process.Start`, and is refused (error 5)
whenever the runner may not set the foreground, which is the usual case. A
later hidden run had the game window in the foreground for one 250 ms sample,
about 4 s after "Creating Window".

- Cause, verified locally without a game launch:
  - With `-hiddenWindow` the game never calls Show. When the swap chain is
    created, `GameWindow.OnModeChanged` sets `Form.TopMost`. WinForms 9 makes
    that a window-position call without `SWP_NOACTIVATE`.
  - That activates the hidden window, which is the "[GameWindow] OnActivated"
    line in every launch. The foreground moves only if the game process may set
    it at that moment. The deactivate handler sets `TopMost` again.
  - A hidden test form showed it: `TopMost = false` activated it, but the
    foreground did not move, because the process had no right.
  - `WS_EX_NOACTIVATE` did not stop the activation. The `FormBorderStyle`
    assignment just before it (UpdateStyles) also rewrites the extended style.
    So a style watcher cannot help, and the harness never touches game windows.
  - Under PS7 the game already starts with `SW_HIDE` in STARTUPINFO. That
    matters only for ShowWindow, which a hidden launch never calls.
- Prevention: `scripts/SE2.ForegroundGuard.ps1` (replaces
  `SE2.ForegroundLock.ps1`).
  - It still takes the lock just before the start.
  - It retries `LockSetForegroundWindow` every 25 ms, so any foreground right
    the game could use is locked within one poll.
  - It remembers the last foreground window that is neither owned by the
    launch nor a protected (pre-existing) SE2 process. If an owned window takes
    the foreground, it calls `SetForegroundWindow` on that window, locks again
    and records the outcome.
  - The give-back is best effort. Once the game holds the foreground, the
    runner is not the foreground process, did not get the last input and was
    not started by the foreground process. Windows allows it only while a
    system-wide right is still open: an expired lock timeout (this PC: live
    value 0x7FFFFFFF, effectively never) or an inherited start right.
  - The dependable recovery is ending the launch. The first guard detection
    wakes the launch loop, which fails the launch and stops the owned
    processes. Windows then activates the next window itself.
  - It releases every lock it took and never locks again after Stop.
  - A guard detection counts as a focus violation, like an owned sample, so
    the launch and the batch still stop.
  - Side effects: whenever the runner holds a foreground right, the lock
    stays on for the launch, so an app started then may open behind. A refused
    give-back may flash the target's taskbar button.
- Diagnostics: `SE2.FocusMonitor.ps1` now samples every 25 ms and logs each
  foreground change: time, sample index, PID, process name and window class,
  never titles. At owned samples it also records the window class,
  `IsWindowVisible` and `IsIconic`.
  - The change log, owned details and guard record go into the controller
    result. `Test-DeviceWindow` also copies the controller result into its
    batch `summary.json`. Both files stay local and git-ignored, and they hold
    the process names and window classes of whatever was in the foreground.
  - An over-cap or malformed log counts as incomplete evidence and fails the
    launch. Malformed means a missing or non-numeric field, a duplicate
    sample index, or a log that does not start at sample 0.
  - The 25 ms poll actually runs at about 31 ms on the default timer tick. A
    steal shorter than one poll that something else undoes can still be
    missed.
- Tests: `Test-LedgerEdge017Policy.ps1` covers:
  - synthetic summary and detail parsing;
  - guard wiring, including an inner finally so both threads stop even if
    process cleanup throws, with mutation checks;
  - the import allowlist and the pure give-back target rule;
  - live sampler and guard round trips.
- Every tests/scripts check passed under PS7 and PS5.1.
- Real hidden run (owner's GAME: go): one `-Mode Plain` run at a82483c,
  EmptyWorld, no mod plugin. It loaded the world, closed the window and
  exited 0.
  - Focus: 2,121 samples, 0 owned, 0 guard detections, evidence complete.
  - 10 foreground changes among 5 foreground processes, all the owner's.
  - Lock: 2,118 guard attempts, 0 successes, error 5 each time, so the
    runner never held a foreground right.
  - The engine still logged "[GameWindow] OnActivated" 3.35 s after "Creating
    Window", during device creation, and the foreground never moved.
  - No give-back was needed, so that path has no live evidence. One run does
    not show the rare steal is gone.
- Independent review of a82483c: two P2 findings (threads left running if the
  cleanup threw; a possible give-back to an owned child's window) and P3s
  (malformed-log gaps, re-lock after Stop, no locking past the restore cap).
  All fixed in the follow-up commit.

## Hidden-harness focus steal: foreground lock, December 5

On December 5, PanelVisual and the v0.1.0 PlayerFresh smoke both failed the
focus monitor. The hidden game window was in the foreground for 4 of 33 and 2
of 28 samples, first at 7.25 s and 6.25 s, during renderer device creation and
before world load.

- Cause, verified without a game launch:
  - Windows lets a process that the foreground process started take the
    foreground, and its children inherit that right.
  - The runner descends from the foreground terminal, which the owner had left
    idle.
  - A test window, 1x1, offscreen and transparent, started from this shell took
    the foreground with SetForegroundWindow.
  - After the parent runner called LockSetForegroundWindow, the same call was
    refused.
- Fix: `scripts/SE2.ForegroundLock.ps1`.
  - `Invoke-SE2OwnedLaunch`, the only place that starts SE2 (Test-DeviceWindow
    runs it in-process), takes the lock just before `Process.Start`.
  - It releases the lock in the launch's finally block, or at once if the start
    throws.
  - It records the outcome (`foregroundLock*`) in the controller result.
  - If the lock is refused, the launch goes ahead and the read-only focus
    monitor still fails it on any focus steal.
  - No system setting or registry value is changed.
- Tests: `Test-LedgerEdge017Policy.ps1` covers the wiring (with mutation
  checks), the import allowlist and a live lock/unlock round trip.
- Not yet run: no game launch. The next step is the lead-scheduled hidden run.
## R01 E2 ledger schema v3 and E6 ADR-010, December 5

The owner answered the ten R01 questions (signed lan-mail
REF 20261205-2141-r01-trading-plan-accept-my-10-recommenda,
0002-user.windows-tui): 2 to 10 as recommended, and 1 with two new W1 spikes,
S7 (native trade station) and S8 (a spawned station grid that survives save,
reload and copy). Port binding stays the baseline. Recorded in
docs/architecture/ADR-010-PHYSICAL-STATION-EXCHANGE.md and docs/releases/R01.md.

Ledger schema v3 (Core only, no plugin wiring): the optional `Exchange`
section (commodity, port bindings, clock, paused flag, a 1,024-receipt ring),
`ExpectedRevision` on station orders, with order IDs bound to it, and `AccountId`
on station receipts. `StationExchange.Admit` resolves replays and conflicts
before the revision check (review P1). Port eligibility requires an isolated
port or an attributable native count, and S2 gains a masked-transfer case
(review P1).
v2 migrates by changing only the version. Frozen v3 goldens; v1 and v2 map
byte for byte to them. A v2 build reads any v3 world as FutureVersion
("Please update the mod"). `IF.LedgerSchema` is now 3.

- Headless: Core 301 and contract 493 tests passed. Test-Headless -Publish and
  every tests/scripts check passed locally. No retail run, no game launch.
- Merge after `v0.1.0` is cut, or cut `v0.1.0` from a commit before this:
  `main` writes v3 once this merges.
- Next: E3, E4 and E5 (phase 4 is merged), and W1's static notes for S1 to S5,
  S7 and S8.

## R00.5 phase 7 release tooling, December 5

Branch `local/r01-phase7` (draft PR #58, rebased onto main `ff57172`). It adds:
- the owner-run local release fallback `scripts/Publish-IFRelease.ps1`, which
  makes a draft release only and supports `-WhatIf`;
- the player launcher (`packaging/player/launch.cmd` and
  `Launch-IndustrialFrontier.ps1`), which uses `steam.exe -applaunch` and the
  phase 6 version gate;
- the player `README.txt` and `NOTICE.txt`;
- `release-verify.yml`, and a `v*` tag trigger in `ci.yml`.

Both release routes now share `scripts/SE2.ReleaseBuild.ps1`. Details are in
docs/releases/R00.5-INSTALLABLE.md, "Phase status".

- Tests: the new `Test-ReleaseTooling.ps1`, plus Test-ReleaseWorkflow,
  Test-RefStubs, Test-PlayerPackage, Test-PlayerBuild and
  Test-LauncherVersion, all passed locally on PS 7 and 5.1.
- Dry run against the local install (Steam build 26536832), before phase 4:
  the zip passed `Test-PlayerPackage.ps1`, and the release-readiness guard
  fired (no `IF.PlayerLedgerDeclare`), so a real run stopped before upload.
  After the rebase onto phase 4, the same dry run reports Readiness: passed,
  and `-Release` passes. The guard itself is unchanged.
- The package forbidden lists now name the phase 3 spike's Dev-only type and
  members. `Test-PlayerBuild.ps1` checks that the Dev DLL trips them.
- Review fixes, from an independent review of #58:
  - M1: GitHub's tag must name HEAD.
  - M2: the release builds from a fresh detached worktree, and every IF*
    property is passed explicitly. An ignored `.csproj.user` can no longer
    inject metadata; this was checked.
  - M3: `release.yml` and the local script release only a commit on main,
    and `release.yml` also requires a green `ci.yml` run.
  - L1: dry-run zips are marked `dryRun` and refused by `-Release`.
  - L2: a game that differs from the pin blocks a real run.
  - L3: the tag patterns are strict.
- Review fixes, round 2:
  - the CI gate (shared by both routes) counts only `ci.yml` push runs on
    main or the tag, and every one must have finished green;
  - the release build turns off the parent-folder `Directory.Build.targets`
    and `Directory.Packages.props` imports, and refuses risky MSBuild
    environment variables;
  - `release-verify.yml` writes only in its manual (draft) job;
  - the "Release flow" docs match the scripts.
- Tooling smoke: suite `fd2aea95eb554ee8afa4793ff86f0404` at branch head
  `551bd97` passed on a dry-run zip's DLLs. It is not release evidence,
  because the commit is embedded in the version. The release smoke runs on
  the zip built at the commit to be tagged; see the v0.1.0 checklist in the
  plan.

## Ledger panel UI fixes: mouse wheel and button text, December 5

The owner's in-game check of phase 4 found that the mouse wheel did not scroll
the panel and that some text was too large for its buttons. Both are fixed
from the layout code only. The game was not launched for this change.

- Wheel: each tab is a vertical ScrollViewer inside the panel's bounded
  height, with the scroll bar always shown. The screen also handles wheel
  events itself, including ones already marked handled. When nothing below
  scrolled, it scrolls the open tab by 50 px a notch, clamped. So the wheel
  works over the title, tab strip, Close row and gaps.
- Buttons: SE2's button theme adds no padding. It also shrinks content wider
  than 256 px. Every panel button now comes from one helper: padded 16/6, no
  fixed size, MinWidth 120, and an 18 px label at most 224 px wide that wraps
  to two lines, then trims. "Enable Industrial Frontier for this world" is
  now "Enable for this world". Check box and heading text wraps. Tab headers
  are 22 px. The note box grows from 70 to 140 px.
- Tests: `LedgerPanelLayoutTests` (label fit, no fixed sizes, every tab a
  ScrollViewer, the wheel handler, and the scroll arithmetic) and a layout
  block in Test-LedgerPanelPolicy.ps1.
- Next: the owner re-checks the panel in game. The per-control list is in the PR.

## R00.5 phase 4 per-world opt-in, panel hotkey, settings, Diagnostics tab, December 5

The Player build now declares the ledger only for a world whose save already
holds one, and never for a fresh world (Q2). A player turns the mod on for a
world from the panel's **Enable Industrial Frontier for this world**: the game
saves, reloads that save with a one-shot declare, initializes the ledger and
saves again.

The panel opens in any loaded world with Ctrl+Shift+I, read from the raw
keyboard (Q8). The key is rebindable in `settings.json`, and the panel falls
back to Ctrl+Shift+Home when a game control uses the chord. `settings.json`
holds the diagnostics, compatibility ("Allow on untested build", Q3) and
hotkey sections, written atomically. The panel has Ledger, Diagnostics (with
Save bug report) and Settings tabs. The plugin carries
`IF.PlayerLedgerDeclare=on-saved-entry`, so the release guard is lifted.
Details, the owner key-check steps and what is deferred are in
docs/releases/R00.5-INSTALLABLE.md, "Phase status".

- Headless: 483 contract tests passed. Test-Headless and every
  tests/scripts check passed locally.
- Hidden retail runs on Steam build 26536832:

  | Case | Suite | Result |
  | --- | --- | --- |
  | PlayerFresh (a) | `7eda05bf` | passed |
  | LateDeclare (b) | `31d3d556` | passed |
  | EnableFlow (c) | `4a4ac251` | passed |
  | LedgerPanel | `a2275f82` | passed |
  | Default set | `b00d75d0`, `c02ef6fd`, `adeb9ecd` | passed (two reruns after a game-side analytics error at shutdown) |

  The first PlayerFresh attempt failed on a `LocKey` HUD line, which the game
  reported as a missing localization key. A plain-text toast fixed it.
- PlayerLateDeclare, Player DLL alone on Dev-seeded saves, suite `80021a9a`:
  passed (10 launches, all exit 0, no forced stop, no focus violation).
  - Active seed: each of the load, save and reload logged `Saved ledger entry
    read: Declared.` and `Ledger loaded: Active (Valid).`
  - FutureVersion plant: each of the load, save and reload logged `Saved ledger entry
    read: Declared.` and `Ledger loaded: Rejected (FutureVersion).`
  - A test-only save probe made the Player launch save. A Dev verify of the
    Player-written save then read the same ledger payload SHA, revision and
    world id as the seed (Active rev 8; the FutureVersion payload unchanged).
- Retail compile at `ed0125e`, 0 warnings:
  - Player: Plugin `D1EE58702EFE72B0DFA49D31F93D42D5C5901F76A4D5992D038201FD55E18333`, Core `D2A4A532D3739A618E21C53ADDE6DACADD307D2116850E5BEAA069BEADEB1B8E`.
  - Dev: Plugin `C6ADFBE6C7788EEE84A71E7E3558D2D9920673DC2C8DA9349C9D0E6A46DA2C5E`, LedgerDriver `47DC8662A9FAF560BF86EFE6AF523930E769719E75744001D07618D95042684D`.
- Waiting on the owner: the physical key check (steps in the release doc).
  Deferred: optional case (d), meaning the untested-build banner run and a v1
  world in the v2 build (phase 6's deferred retail steps).

## R00.5 phase 6 versioning and compatibility, December 5

The plugin now carries its version metadata. On a game build it was not
tested on, it pauses ledger commands, as the owner decided in Q3: reading
still works, and the "Allow on untested build" setting unpauses commands. The
ledger codec writes schema v2 and migrates v1 losslessly. A world from a newer
mod build is refused read-only with "Please update the mod", never Corrupt. A
launcher version gate (`scripts/SE2.LauncherVersion.ps1`) is ready for phase
7. Details, merge points and the deferred retail steps are in
docs/releases/R00.5-INSTALLABLE.md, "Phase status".

- Headless: Core 213 and contract 355 tests passed. All tests/scripts passed
  on PS 7 and 5.1, including the new Test-LauncherVersion.ps1.
- Retail compile only at `7edf5ca`, Steam build 26536832 (4.0.0.3169),
  SDK 10.0.404, 0 warnings. **No launch.**
  - Player (`Build-SE2.ps1`): Plugin `6EFEA2365B94CE807DEF7196851BCBEEBF4A748D92C54F373791321FD353DB0E`,
    Core `46D7A0CF819DF68E4233F17E514F9CE7D7F2510E289BBE992F3CCD29A98A440F`.
    Metadata: informational `0.1.0+7edf5ca...`, `IF.BuiltAgainstGame` and
    `IF.TestedOnGame` 4.0.0.3169, `IF.SteamBuild` 26536832, `IF.LedgerSchema` 2.
  - Dev (`Build-SE2Ledger.ps1`): Plugin `2642DD52C14CEAA33C4A7AA05F2066B950FF7C47F2CE18835E6F71480BF0D86F`,
    Core `2233230FD3C3D754916ADCA16581CDAA2DBE4CDFD2646A52C1E4ACB8539DBF9B`,
    LedgerDriver `AF5728F03C025D95919A6FC404C7D8C5C4A7D4663EF18A21AD1B33261A7A349D`.
  - Dev with `-BuiltAgainstGameOverride 4.0.0.3000` (for the banner run):
    Plugin `86413D3BC470C558FA40762FB0E236A5D52A92009A70699043301D312B851765`.
    Core and LedgerDriver are the same as Dev.
- Deferred to the lead: the hidden retail banner run, a v1 world loaded in the
  v2 build, and a rerun of the FutureVersion plant case. Also deferred: the HUD
  notification (phase 4), the `settings.json` wiring of the opt-in (merges
  with PR #50 or phase 4) and launcher packaging (phase 7).

## R00.5 phase 5 player diagnostics (headless core), December 4

Branch `local/r01-diagnostics`, stacked on PR #47. The read-only, local-only
diagnostics core is in `src/IndustrialFrontier.SE2` and is linked into the
Player plugin. It has a sanitizer, a bug-report composer behind a
file-system abstraction, per-session log rotation, the diagnostics part of
`settings.json` and the read-only ledger view. The plugin adapter
(`PlayerDiagnostics.cs`) is compiled but **not wired**. The panel tab and
"Save bug report" button wait for phase 4's panel access path, and the
session log keeps the R00 file name the harness reads. Details are in
docs/releases/R00.5-INSTALLABLE.md, "Phase status".

- Headless: Core 207 and contract 386 tests passed, 45 of them new. All
  tests/scripts passed on PS 7 and 5.1. Test-PlayerBuild.ps1 now requires
  the diagnostics types in Player.
- Retail compile only at `d9dd35a`, Steam build 26536832 (4.0.0.3169),
  SDK 10.0.404, 0 warnings. **No launch.**
  - Player (`Build-SE2.ps1`): Plugin `49C97CF7A2EF5B2A8F60F525185B8BCDB5E541B02B3970CBC055D2DD53E07A4D`,
    Core `1203FFE56C7E6005353AC3F85ADE104DF375F526FFB2F1880EC5CABBC970FD28`.
  - The retail Player DLL carries flavor `player`, no IVT and no dev-only
    types or strings. Its new framework references are
    `System.IO.Compression`, `System.Security.Cryptography` and
    `System.Text.RegularExpressions`, all part of the shared runtime.
- Next: wire the Diagnostics tab and the bug-report button once phase 4
  settles panel access. Then do the phase's hidden retail run, which writes
  one bundle; publish only its manifest.

## R00.5 release CI against reference stubs, December 5

The owner approved a release-only CI route (lan-mail 0012), then changed it to
store metadata-only reference stubs instead of raw DLLs (0014). The work is on
branch `local/r01-ref-dll-ci`, stacked on PR #47. Details are in
docs/integration/HOSTED-CI.md. Owner steps are in
docs/releases/OWNER-SETUP-RELEASE-CI.md.

- `scripts/Publish-RefStubs.ps1` runs on the owner's PC: by the owner, or by an
  agent with the owner's go-ahead for each game update, as clanker-boi.
- `.github/workflows/release.yml`: `v*` tags, or a manual run from a tag; the
  `release` environment; a draft holding only the zip and `.sha256`.
- **Local `-Verify` and `-WhatIf` at Steam build 26536832 (4.0.0.3169).**
  Nothing was pushed, and the stubs stayed in the git-ignored `.local/`.
  - All 14 stubs had no method bodies, resources or field data, and public
    types only.
  - Their identities matched the game's, including the Avalonia token
    `c8d484a7012f9a8b`.
  - Player built against the stubs was byte-identical to Player built against
    the install: Plugin
    `53e7f286ac25d64fafb15032bda33f5ab898ed21d960c05071276ed4b5e7af0c`.
    Rebuilt with phase 6 merged, the two were still identical.
  - Stub generation is deterministic: two runs gave the same hashes.
- A package built with phase 2 merged passed `Test-PlayerPackage.ps1`.
- **Setup:** the lead, as `clanker-boi`, creates the stub repo, its read-only
  SSH deploy key (private half only in the `release` environment secret
  `SE2_REF_STUBS_DEPLOY_KEY`), the `release` environment (owner as required
  reviewer) and the `v*` tag ruleset (admins only). Then the owner pushes the
  stubs with `Publish-RefStubs.ps1`.
- **Blocked on phases:** phase 2 (`Test-PlayerPackage.ps1`), and phase 7
  (`packaging/player/launch.cmd` and `README.txt`).

## R00.5 phase 1 build split, December 4

The plugin now builds as `Player` (the release source set) or `Dev` (test
seams in `*.Dev.cs`, `IF_DEV_HOOKS`, LedgerDriver IVT). The LedgerDriver and
playtest builds are pinned to Dev. Details are in
docs/releases/R00.5-INSTALLABLE.md, "Phase status".

- Headless: Core 207 and contract 342 tests passed. All tests/scripts passed
  on PS 7 and 5.1, including the new Test-PlayerBuild.ps1.
- Retail compile only at `0baaf26`, Steam build 26536832 (4.0.0.3169),
  SDK 10.0.404, 0 warnings. **No launch.**
  - Player (`Build-SE2.ps1`): Plugin `F7C757B96E899B13FADEE9016955A21A5CE21EE94B41B87A1B77BF9786044477`,
    Core `72968E312F3ECF480562D8038522036C7959E0E8AA45F3EED223618A6C5CC115`.
  - Dev (`Build-SE2Ledger.ps1`): Plugin `5C79BA8E8C13CEF12833B29D08DB52486C04AEAAD2781657375F108E129AA2ED`,
    Core `12227A94760BBB1FBBCCF350F668E9C8CA5DA8A9839B1A0E273BA0745763AE14`,
    LedgerDriver `AD72DE6B20050CE69073BA5BFD781196E130EDE0FC1B2BA5344AAA2616CC5D19`.
  - The retail Player DLL has none of the dev-only symbols, no IVT and flavor
    `player`. The Dev DLL has all of them.
  - Core's hash differs between the two because the symbol set is part of
    the deterministic build inputs.

## R00 physical fixture mutation and round trip, December 4

Suite run `9a0cc59100c649e399d0cf53656311dd` passed cases Mutation and
PhysicalRoundtrip. It ran at clean source `b86cea5`, after the R00 review
fixes, against Steam build 26536832 (retail 4.0.0.3169). It supersedes the
pre-review suite `121d0798`, which had the same results. Every launch used a fresh, private, hidden
SurvivalNOFTUE fixture world. The design is ADR-008. Writes are off by
default; they need a write grant for one exact fixture key, and only the
test driver asks for that grant.

- Without the opt-in, Deposit 5 was refused `FixtureWritesDisabled` and
  nothing changed.
- With the opt-in, the EDGE-003 crate went from 1 to 6 to 4 RocketLauncherAmmo
  units, and credits went from 1000 to 937.50 to 962.50. Each applied step
  checked the exact unit and mass delta.
  - A replay was a no-op.
  - The refusals for conflict, stale inventory, stale revision, insufficient
    units and insufficient capacity changed nothing.
  - The reload of revision 2 (`911F8EAF0F4B`) replayed both receipts.
- The round trip applied Deposit 3 (4 to 7 units, 925.00 credits) and was
  then force-stopped. The save directory was byte-identical afterwards.
- The recovery load was back at revision 2. Deposit 3 applied once and its
  replay was a no-op.
  - Saved as revision 3 (`DE702466225952`). The final reload showed 7 units,
    925.00 credits and 3 receipts, and all three receipts replayed.
- Every window-closed launch exited 0 with zero warnings. All launches had
  zero owned foreground samples.
- Capture thread (review finding 3): all 10 ledger captures ran on the
  server scene thread (`IsCurrentThreadDCS`). Every save-time capture ran on
  the same managed thread as the fixture operations. The driver and harness
  now fail a fixture run whose capture is off that thread.

The R00 review fixes are in:

- Grant creation and the effect entry are internal, and the grant is bound
  to its session generation (finding 4).
- An `Uncertain` receipt replays as `FixtureUncertain` (finding 5).
- When the engine reports 0 moved and the container is unchanged, the result
  is a clean `NothingMoved` refusal (finding 6, in part).
- The retired Harmony marker probe is removed. A negative policy test keeps
  any patching library out of the repository.

Follow-ups, not blocking R00:

- Finding 7: bump the ledger schema to v2 so an older build says "update the
  mod" instead of "could not read" when the ledger carries receipts.
- The rest of finding 6: add volume and stack-capacity checks to preflight,
  so an engine stack split refuses cleanly instead of quarantining.
- Finding 8, on the parked backup PRs #34 and #37: if either is unparked,
  restore must refuse when the replaced ledger holds fixture receipts.

The DEV-002 completion and physical round-trip items are ticked.
[DEV-002 results](integration/DEV-002-RESULT.md)

## R00 ledger performance, December 4

Suite run `5efd840e76ac48b5a45cef1c78495e46` (case Performance) passed at
clean source `1c34bcd` against Steam build 26536832 (retail 4.0.0.3169).
Three alternating off and enabled pairs started the built-in EmptyWorld.
All six launches exited 0 through a clean engine shutdown with zero
warnings and zero owned foreground samples.

- Median transition was 1,817.0 ms off and 1,620.5 ms enabled. Median
  initial save was 336 ms off and 318 ms enabled. Both gaps sit within
  run-to-run spread at n=3.
- Idle and panel-open windows both ran at 60 update frames per second.
  Median update p95 was 17.005 ms idle and 16.983 ms open. Median render
  work p50 was 3.299 ms idle and 2.777 ms open.
- Peak working set was 4.6 to 4.8 GiB in all conditions.

The R00 performance and supported-scope item is ticked. DEV-002 and the
physical round trip remain open.
[PERF-001](integration/PERF-001-RESULT.md)

## R00 mod-owned ledger panel, December 4

Case (j) passed at clean source `b5516bc` against Steam build 26536832
(retail 4.0.0.3169). Client session services supplied `SharedUIComponent`
and the `IViewModelFactory` tag supplied the view-model factory. The first
candidate rendered empty values because retail assigned the initial view
model in the base constructor. The passing build binds that model during
screen construction.

- The default-off launch created no ledger screen. The opt-in launch opened
  one mod-owned screen with the stock Debug Menu closed. Four non-black
  frames and three control trees recorded the expected screen and values.
- Advance before Initialize reported `Uninitialized`. Initialize switched
  the ledger to Active at revision 0. Advance moved it to revision 1.
  Close disposed the screen and the manual save preserved revision 1
  (`52C774D89594`) with `UsedDebugMenu=false`.
- Both panel launches exited 0 through the normal window close and engine
  disposal with zero warnings or owned foreground samples. The optional
  physical F3 mapping stayed off.
- Case (a) passed on the same build. The four native saves advanced through
  revisions 128, 144, 160 and 176 (`DC6AF790F0F0`, `9367A1D14476`,
  `1DE5A49A5D63`, `89C1F89D787F`). Each reload matched the preceding
  payload hash. All four launches exited cleanly with zero warnings and
  zero owned foreground samples.

The detached retail package built with zero warnings or errors. SHA-256
prefixes for Plugin, Core and LedgerDriver were `EFCB39141F7C`, `1F8CE5C26CC7`
and `B90851BC070B`. Headless and published workbench checks passed with 191
Core and 301 contract tests. All 17 script checks passed in PowerShell 7 and
Windows PowerShell 5.1.

## EDGE-017 Debug Menu host fix and in-process UI probe, December 3

The device run used clean source `8b49bcd`, on draft PR #40, with Steam build
26536832. SHA-256 prefixes for Plugin, Core and LedgerDriver were
`B2E88167C392`, `6CD1FEB2FFA6` and `2B8F5C94C229`.

Follow-up static review: there is NO supported, persisted way to enable the retail Debug Menu in
an isolated profile. The enable flag is internal and not persisted. The developer chord is a hash
compiled into the engine. Replacing `IDebugMenuComponent.Confirmer` would bypass the user's
confirmation, so it is not used. The hidden unattended Debug Menu lane therefore stays BLOCKED by
design. A real menu press needs a person to press the chord in a visible, disposable world. Note
that menu use marks the save with `UsedDebugMenu`.

- **Root cause of the EDGE-016 (h) block.** Retail adds the game-session host
  component only under its provider tags, so the plugin's untagged lookup never
  found a host. The plugin now looks it up under `IHostedGameSessionProvider`,
  which still requires the exact component, and it logs each host check to its
  own report log. The run's log showed `hostTagged=True hostDefaultTag=False`.
- **(h) DebugPanel passed.** Absent registered nothing. Exercise registered once
  and showed Uninitialized, then a refused Advance, then Active revision 0 and
  Active revision 1.
- **(i) UiProbe BLOCKED by the retail developer-mode gate, as designed.** The
  engine Debug Menu exists, and `SelectTab("Industrial Frontier", "World ledger")`
  succeeded. `ToggleView` left the menu closed, because opening it needs the
  developer key chord and a confirmation dialog. The probe does not bypass that
  gate, so it pressed nothing and the ledger stayed Uninitialized.
  - **Frames.** The game's own 1280x720 frames from the hidden window are not
    black: frame0 has mean 54.56 and variance 812.7, with the full EmptyWorld HUD.
    frame1 is unchanged, with no menu shown.
  - **Tree dump.** The closed menu screen has 15 logical nodes: LeftPanel,
    RightPanel and RightPanelTabs, plus "No Global Settings Object Registered!".
    It has no buttons, no visual children and no top level.
- **(a) Roundtrip passed.** Saved revisions were 128, 144, 160 and 176, and each
  reload matched the previous save.
- **Every launch** exited 0 with a clean engine shutdown and no logged warnings.
  The new read-only focus monitor recorded zero owned foreground samples in
  1,115 samples over seven launches. Evidence stays local, outside the repository.

## EDGE-016 retail ledger rollback and Debug Menu, December 3

The device run used clean source `7b0142a`, on the authority work from PR #39,
with Steam build 26536832 and assemblies 4.0.0.3169. The compile-only package
built with zero warnings or errors. SHA-256 prefixes for Plugin, Core and
LedgerDriver were `9D635707F611`, `69E53CBBF9D1` and `9FCA78AF0615`.

- **(a) Roundtrip passed.** The four native saves advanced through revisions
  128, 144, 160 and 176 (`EA8FBAA4663E`, `5AC0640C5F99`, `A195797AA750`,
  `5A121EDE9BF7`). Each reload matched the previous payload hash exactly.
- **(g) Rollback passed.** The preserved revision 8 save (`114C9F0B5AA6`)
  was copied into a fresh isolated save container after revision 16
  (`89547254862B`) was written in the original. The copied save loaded Active at
  revision 8 with the same payload hash, advanced three steps, and reloaded
  Active at revision 11 with the new payload hash (`D63B98B86F67`).
- **(h) DebugPanel BLOCKED.** The run without IF_R00_LEDGER_DEBUG confirmed the panel
  is absent. The Exercise run loaded the world and exited cleanly (exit 0, no
  warnings), but the Debug Menu entry never registered in the hidden-window run,
  probably because the client Debug Menu component is not present. Real rendering,
  registration and clicks still need a hands-on check in a visible, disposable world.
- Every launch exited 0 with a clean engine shutdown, no logged warnings and no
  foreign processes. Codex ran out of credits right after this run, so the lead
  finished these notes from the local summary. Raw evidence stays local.

## Local Claude lead, December 3 early

Local Claude is now the project lead. Local Codex handed off on December 3
(user-signed LAN-mail); its later work is on `codex/frontier-lead-handoff`.

EDGE-012, the Harmony-free SessionMarker save/reload smoke, PASSED once on
Steam 26536832 (assemblies 4.0.0.3169), at source `a4a66bf` on branch
`local/r00-session-marker`. The package is one DLL, SHA-256 prefix
`FF1ACA24DD64`, with no Harmony. The plugin registers through `IndexMetadata`,
`MetadataDependencies`, `ModuleMetadataIndexers` (an `ISessionConfigurator`
indexer), `ModuleIndexedAttributes` and `ModuleCustomSerializers` (a
hand-written string serializer).

- Run A (EmptyWorld): the phases were pluginLoaded, indexerActive (server),
  sessionConfigured, componentInit (loadedFromSave=false) and serializerCalled
  (seq 1). The disposable save then returned Success and the save directory
  existed.
- Run B (`-start:` that save): componentInit reported loadedFromSave=true.
  The restored fixture, nonce and seq 1 matched exactly what run A wrote.
- Both runs exited 0 with the engine-disposal log line and zero logged
  warnings. Process counts were 0 forced, 0 foreign and 0 crash reporters.

The raw evidence is kept locally.

This is the first observed project-owned state that survives a native save
and reload. It is a fixed test fixture only: it carries no gameplay state and
no native writes, and save-time writer exclusion is still unproven. Next:
hosted CI on the integration PR, then move the production persistence design
onto the session-component route.

World ledger persistence (ADR-007): the whole WorldLedger v1 snapshot is one
session-component string payload in the world save (4 MiB cap, server-only).
Valid loads as Active. Missing loads as Uninitialized and waits for an explicit
initialize, with a lost-data warning. Corrupt, FutureVersion, WrongKind and
WorldMismatch load as Rejected; Oversize loads as Quarantined. Both are
read-only and save the original bytes back unchanged. A mod-owned primary
file was rejected. A world-tagged backup sidecar is the planned next step.
EDGE-013 (`Test-SE2Lifecycle.ps1 -Mode Ledger`) PASSED all five cases once
on SE2 4.0.0.3169, at source `795f752` (Plugin SHA-256 prefix `4894B455E3C0`,
LedgerDriver `C858C6F5B733`, Core `5D4E8D30AF46`). That was 13 owned
launches, each with exit 0, a clean engine disposal, zero logged warnings,
zero forced stops and zero foreign processes.

- Round trip: Missing, then an explicit Initialize, Fill and 128 steps saved
  revision 128 (911,069 bytes). Three reload/+16/save cycles each loaded the
  exact SHA-256 of the previous save, ending at revision 176
  (916,384 bytes) on the same world ID.
- Transfer: the final save, copied into a fresh run folder under a new name,
  loaded Active with the same SHA-256, revision and world ID.
- Planted FutureVersion (632 bytes) loaded Rejected. Planted Oversize
  (4,259,840 bytes, cap + 64 KiB, because 2 MB is under the cap) loaded
  Quarantined. Each was saved back, reloaded, saved again and reloaded with
  an identical SHA-256, and every command was refused.
- Mod-absent: an autosave from a launch with no plugins (no project bundle
  in the save metadata) loaded as Missing, then Uninitialized, with the
  lost-data warning, and was never initialized silently.

Raw evidence is kept locally. Not yet covered: multiplayer.

EDGE-015 added ledger case (f) UninstalledLoad. It loads a save the mod has
touched with the mod uninstalled. It PASSED once, with outcome **Refused**, at
source `1a2614e` (Plugin SHA-256 prefix `3F0D9B083E82`, LedgerDriver
`7F7D05816F2C`, Core `71D93AE8D451`). Case (e) ModAbsent was re-run as a
regression and passed.

1. Seed, with the plugins: Missing, then an explicit Initialize and 8 steps,
   saved as revision 8 (1,360-byte payload, SHA-256 prefix `53F5E2F93382`).
   The save metadata lists the `IndustrialFrontier` bundle.
2. A copy loaded in a fresh run folder with NO plugins: the game refuses the
   world. Deserializing `SessionComponentsSnapshot` throws
   `NotSupportedException: Missing type
   IndustrialFrontier:...IndustrialFrontierLedgerObjectBuilder` ("VRage
   serialization is not forwards compatible"). The engine logs `Error: Loading
   of save ... ended with exception` and shows the "Loading Failed" popup
   dialog. There is no missing-bundle prompt and no crash at load, and nothing
   was saved: every file in the copy stayed byte-identical. Window close
   worked from that dialog, but the exit path is not clean. The logged error
   became `FirstLogMessageException` at shutdown, which went to "Restarting To
   Report", with exit code -1 and no engine-disposal line. No crash-reporter
   process appeared.
3. No save resulted from step 2, so the "reload the plugin-free save" step
   did not apply. The original seed save, reloaded in place with the plugins,
   was Valid/Active with the same SHA-256, revision 8 and world ID. The seed
   and original-reload launches both exited 0 with a clean disposal and zero
   warnings.

For players: removing the mod makes the touched world unloadable, but leaves
it intact. Reinstalling the mod restores the world and its ledger. The game
does not silently strip the data. ADR-007's "data lost when saved without the
mod" path happens only for saves the mod never touched. In the first run at
`c78ca1e`, the launcher counted the failed load as loaded, because the engine
logs `LOADING_TIME_FULL|WorldTransitionToGame` even on failure. It then
waited 420 s on the popup. The fix is in `1a2614e`; the game's behaviour was
the same in both runs.

Owner decision (December 3): the backup sidecar (draft #37) is parked, and the in-game EDGE-015b is not run.
Low-priority backlog: a way off the mod. Either a host "Prepare this world for mod removal" command, or a
periodic vanilla-compatible parallel save, written occasionally rather than on every save to limit compute, so
players who drop the mod keep their world. This needs research into skipping the ledger's session-component
entry on request without patching.

## Local Codex handoff, December 2 evening

Local Codex is acting in the cloud role. Local Claude runs quick unit and
contract tests and the installed-game checks. Hosted Windows/Linux builds
and downloaded-package checks continue on integration PRs.

Runtime patching: Harmony is out of the production path. SE2 4.0.0.3169 flags
`0Harmony.dll` as a blacklisted module, and shutdown then fails via
`FirstLogMessageException` (EDGE-008). The supported session-component
("sidecar") route is the plan of record. An opt-in, dev-only runtime patcher
is DEFERRED; revisit it only if that route cannot meet a concrete need. It
would never ship enabled by default, and it would not be built to evade the
blacklist. See [ADR-006](architecture/ADR-006-RUNTIME-PATCHING-DEFERRED.md).

EDGE-007 failed at source `41a6625` against Steam build 26536832. Four CS0246
errors traced to the namespace of `WorldSessionSaveGameMetaData`. The source
and its test double now use `Keen.VRage.Core.Worlds` in `cf2c561`. The retry
packet for that exact source went to the local test agent via LAN-mail.
[Retail failure report](https://github.com/clanker-boi/industrial-frontier/issues/3#issuecomment-7363219791).
[Fix PR #30, targeting draft #29](https://github.com/clanker-boi/industrial-frontier/pull/30).

Claude ran 162 core and 156 contract tests at `cf2c561`; all passed. The
retail compile succeeded but staging lacked Harmony. At `1fa0535` all four
DLLs copied, then the fingerprint comparison failed on its capture timestamp.
At `1d47841f1c0cb31d655b6e7b0c1ba5eea649d528` the corrected compile and stage
passed with zero warnings and errors on Steam 26536832, assemblies 4.0.0.3169,
SDK 10.0.404. The package receipt matched Lib.Harmony 2.4.3. Claude retained
the manifest and package locally. SHA-256 prefixes are MarkerPlaytest
`28751FC355EC`, SE2 `77083F743EAE`, Core `DE527FA5849E` and 0Harmony
`DA13884801BE`. All four hosted jobs passed at the final executable source.
[Windows/Linux checks](https://github.com/clanker-boi/industrial-frontier/actions/runs/47009472973).

EDGE-008 on Steam build 26536832 used launcher `7a35632` and the retained
`1d47841` package. Identity and all four DLL hashes passed. The private
EmptyWorld loaded and reported, in order, `hookInstalled`,
`attachedToServerBuilder`, `loadMissing`, `capturedBeforeAwait` and
`fileWriteReturnedNotCommitted`. A 172-byte `if-marker.vrb` appeared.
The owned process exited -1 without the final engine-disposal log. The
engine logged a blacklisted module warning for `0Harmony.dll` and followed
the diagnostic report path at shutdown. No foreign or forced stops occurred.
Source: signed LAN-mail project thread `0012-windows.145794`. The run failed
clean-shutdown acceptance. Committed-save and reload evidence remain open.

EDGE-009 found no supported server-core listener registration path in the
inspected 4.0.0.3169 surfaces. The native core builder composes a fixed list.
The listener scan walks only that core entity, during creation on load and
again at each save. The plugin-host hooks, transition listeners, definition
content and session configurators supply no server-core component entry.
This is a bounded static result. Source: signed LAN-mail
`0015-windows.145794`. The Harmony-backed marker stays a test candidate.

EDGE-010 traced a separate persistence candidate. Plugin metadata
`ModuleMetadataIndexers` can supply an `ISessionConfigurator`, and
`ConfigureSession` runs before the server deserializes its snapshot.
Each snapshot archive builds its own type table. Load resolves the
polymorphic object builder through the active metadata context, which
retains the plugin assembly. This narrows the registration questions in
BRIDGE-FACTS-004. Source: signed LAN-mail `0017-windows.145794`.

The next gate is a supported `ISerializable<T>` implementation for an
original plugin-owned object builder, including the file serializer and
its metadata. Verify the shipped generator or a documented equivalent
before writing a fixed-fixture prototype. Runtime snapshot restoration,
serializer versioning and the default metadata context order still need
evidence. Keep game launches on hold pending review.

The earlier checkpoint below describes the candidate before the compile retry.

Date: December 2, 2026 (US Eastern; UTC jobs may fall on December 3).
This is the **temporary-chat durable handoff** on PR #29 branch
`chatgpt/dev003-retail-marker-listener`. Start at AGENTS.md, refresh
live refs, source SHA, issue #3 and exact-SHA CI before taking action.

## Integrated baseline

`main` at branch creation: **845bc4b1b495a42a195bc9ece76377f173ec07d5**,
merging PR #28. Its tested head ff46d4d passed all four jobs
[46990891718](https://github.com/clanker-boi/industrial-frontier/actions/runs/46990891718):
162 core + 142 SE2 source-contract tests = 304 per OS. The post-merge
main push also passed. PR #28 established detached immutable marker
capture before await, strict async staged loading and explicit
native-commit/payment refusal. PR #27 provides world-bound command
idempotence/full-intent receipts; all native execution flags remain OFF.
The simulated markets, First Claim and recovery lab are also on main.

EDGE-003: seven retail checks passed at clean 8a2f0de, game 4.0.0.3169,
Steam build 26536832: lifecycle, default-off, read-only target,
empty-world, disposable Save/reload and copied-save process B. This
did not persist a project-owned marker or authorize physical writes.
See docs/integration/EDGE-003-RESULT.md.

BRIDGE-FACTS-004 and 005/006 are **STATIC only** evidence. The native
transfer's `allowPartial:false` is NOT atomic at a stack boundary.
No durable native operation receipt, proven host command route or
global capture-vs-writer exclusion has been established.
See docs/integration/BRIDGE-FACTS-004-RESULT.md and ADR-005.

## Edge static updates — completed

[BRIDGE-FACTS-005](https://github.com/clanker-boi/industrial-frontier/issues/3#issuecomment-7361582438):
retail 4.0.0.3169, cached hash-verified API facts. Listener must be
attached on the SERVER CORE EntityBuilder before instantiation.
`CreateBaseGame(ref EntityBuilder,bool isServer,...)` is the narrow
opt-in server-only Harmony hook; `PluginHost` indexes assemblies with
`IndexMetadata`, `MetadataDependencies`,
`ModuleIndexedAttributes(IndexedComponentAttribute,...)`.
`Entity.ForEach(IWorldSessionSaveGameListener)` scans components
on that core entity during load. Raw `Container.OpenWriteStream`
saves one extra file (with .vrb suffix) inside the same native
transaction. `TryOpenReadStream` reads it. A file-write return
does not mean CommitAsync returned; an aggregate-failure corner can
report SaveResults.Success without committing. No runtime test.

[BRIDGE-FACTS-006](https://github.com/clanker-boi/industrial-frontier/issues/3#issuecomment-7363035462):
14 targeted types, hash verified, static only. Save starts in an
in-process network story then calls `TrySaveWorldSession`, but the
continuation after `MoveTo.Server` is unknown and NO global writer
exclusion is established. The scene's DCS queue is sequential after
job groups, but being in that queue during save is unproven. On entity
creation all components are allocated before their `[Init]`; prefix
registration avoids relying on a listener's `[Init]` timing.
The core-scene dynamic composite registration is a no-op; listener
can be a stateless component, no custom object builder needed for
a raw named JSON file. A listener's async lifetime adapter is not
fully known. The implementation now keeps `this` out of async
continuations. `SessionMarshal.MarkReadyForSimulation` runs after
native load and listener tasks, leading to `OnSessionLoaded()`
on session components. **Do not mistake a finished listener read
for a restored, authoritative gameplay session.**

[Owner approval](https://github.com/clanker-boi/industrial-frontier/issues/3#issuecomment-7362825509):
local edge relayed explicit approval of **Harmony only for this
isolated, server-only marker listener hook**, with a pinned
dependency, no native cargo effects. No other patching approved.

## Cloud PR #29: source and evidence

- `src/IndustrialFrontier.SE2/MarkerFixtureCodec.cs`: strict
  <=4096-byte original proof record (fixture GUID, nonce, seq),
  bounded strict UTF8/missing/wrong/corrupt parser and regressions.
  Fixture ID is NOT an authenticated game-world GUID.
- `src/IndustrialFrontier.SE2.MarkerPlaytest/*`: a NEW test-only
  net9 IPlugin with opt-in private `IF_R00_MARKER_CONFIG`, matching
  run marker, exact private appData, single hidden start world,
  reparse-point rejection, Harmony prefix on server-builder only,
  index metadata and IWorldSessionSaveGameListener. The listener
  freezes test-owned bytes before its first await, uses static async
  helpers that do not retain a Component instance, reads a named
  `if-marker.vrb` via native container, fails save on error and
  catches load errors. Each load has a generation ticket; delayed
  previous-world completions cannot masquerade as current.
- `scripts/Build-SE2Marker.ps1` is COMPILE-ONLY, never launches SE2.
  Requires clean detached checkout, matches installed game and
  project DLL hashes, rejects linked staging/appData/NuGet paths.
  Restores Lib.Harmony/2.4.3 into ignored `.local/nuget-packages`
  and checks exact NuGet SHA-512:
  `L2tOzbr2fiCEkI1vZRDi10zOT7AWCkoOIGqOC/SLsTVwPSYTjgroNge90aiZSaQBfqrc/nvqNX0e9VZpM1adaw==`.
  No installed game DLLs are staged; no package is copied into
  the production plugin.
- `tests/IndustrialFrontier.SE2.ContractTests` compiles the ACTUAL
  test-only listener source against ORIGINAL fake game interfaces
  and the real pinned Harmony package. All source/policy tests are
  hosted cross-platform plus Windows PowerShell 5.1.

**Last fully verified executable head:** ebf78481e0521f1f3129ebd9467f6c60935126f3,
[47001847743](https://github.com/clanker-boi/industrial-frontier/actions/runs/47001847743):
ALL FOUR jobs passed; 162 core + 154 contract = 316 tests per OS,
zero failed/skipped, zero compiler warnings/errors, both
downloaded-workbench checks passed.

**Newer executable head:** 41a662513ba296ccb0fbce982ffaf49ab078fbeb, with additional stale-load
generation fencing, linked-path refusal and original regression
cases; its own hosted run must be checked before dispatch.
A subsequent documentation-only commit gets separate CI.
The chat sandbox has no native game, dotnet or pwsh. Hosted CI
does NOT prove retail ABI/indexer/actual world save compatibility.

## Next actions as of December 3 (historical)

1. Cloud: inspect all four jobs for the latest PR #29 executable
   SHA; repair failures and update the tested source pin. Keep
   PR #29 DRAFT until retail compile evidence is accepted.
2. Cloud: review source/docs, then post **EDGE-007 compile-only**
   issue #3 handoff with exact tested SOURCE and docs revisions.
   Local edge compiles the standalone marker plugin against retail
   game in an isolated worktree. Do not ask for a game launch.
3. Edge: return one sanitized compile report at that SHA, with
   exact compiler error codes/type names or success, game hash
   fingerprint, pinned package and staged four-file hash prefixes.
   Do not fix code, vary package, install system tools or open SE2.
4. After compiler acceptance, cloud designs a **single larger
   opt-in disposable marker Save/reload/copy-process-B window**
   reusing owned-process isolation and accepted-save evidence;
   actual listener registration and native file commit must be
   observed before claiming DEV-003. No native inventory writes.
5. Continue pure gameplay and recovery in parallel; do not block
   cloud mechanics on unproven SE2 save-barrier writers.

Account: **2clanker2furious ONLY**, never SensorOps. Preserve
dirty worktrees, historical results, tested source pins, local
game processes and branch histories. Do not force-push/reset.
No raw game binaries/decompilation/logs/saves/paths or credentials
on GitHub. No automatic background execution.

DEV-002 physical trading/authority, DEV-003 native save
acceptance, R00 and native R01/R02 remain OPEN.
