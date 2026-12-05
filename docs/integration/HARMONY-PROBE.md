# Harmony load probe (one-off), December 5, 2026

The owner approved this test in signed LAN-mail thread 20261205-2154-two-tooling-decisions-install-keen-s-cla,
0002-user.phone. Question: does a plugin that references Lib.Harmony 2.3.6 the way Keen's PrototypeEngineers
template does load and patch in retail SE2? And why did the December 3 run with 2.4.3 (EDGE-008) fail?

Source: `probes/harmony/` (a probe plugin and a runner). It sits outside `src/` and `tests/`, is not in
`IndustrialFrontier.slnx`, and is not part of the product plugin, the Player package or CI. The patching-library
policy (`tests/scripts/Test-MarkerBuildPolicy.ps1`) is unchanged and still passes.

Decision (December 5, 2026, the lead acting under the owner's standing away rule on LAN-mail
20261205-2212-harmony-works-but-every-game-exit-then-l/0001): the project stays no-Harmony by policy
pending Keen's answer; the question is in [KEEN-MESSAGE-DRAFT](../releases/KEEN-MESSAGE-DRAFT.md).

## Environment

- Steam build 26536832, game assemblies 4.0.0.3169, .NET SDK 10.0.404, base `48ab4c9`.
- The probe follows Keen's template: `PackageReference Lib.Harmony` plus `CopyLocalLockFileAssemblies`, so
  `0Harmony.dll` is deployed next to the probe DLL. Harmony is created lazily from a 2 s timer pump once
  `VRageCore.HasValue`. The probe adds one postfix on `Keen.VRage.DCS.Scenes.Scene.Tick(bool)`, logs once when
  it fires, counts calls and calls `UnpatchAll` in `Dispose`.
- Runner: `probes/harmony/Run-HarmonyProbe.ps1`. It is a minimal copy of `Test-SE2Lifecycle.ps1 -Mode PluginOnly`
  with the same safety properties. It refuses to start while any SpaceEngineers2 process is running. It uses a
  hidden window, a private `-appData` and working directory, `-forceDisableCrashReporting` and the shipped
  EmptyWorld. It closes the game with WM_CLOSE to the owned window, stops report senders, and on timeout stops
  only owned PIDs.

## Results (observed)

| | 2.3.6 | 2.4.3 |
|---|---|---|
| `0Harmony.dll` loaded | yes, 2.3.6.0 from the plugin folder, default load context | yes, 2.4.3.0, same |
| Patch applied (`Scene.Tick(bool)`) | yes | yes |
| Postfix fired | yes, on the render thread | yes, on the render thread |
| Engine warning | `Blacklisted module detected: 0Harmony.dll (injected by Harmony)` | same |
| Crash tag | `BlacklistedPlugin` | same |
| Shutdown | `FirstLogMessageException`, "Restarting To Report", exit -1 | same |
| Unpatch logged in `Dispose` | no: the report path terminates the process first | no |
| Only warning in the log | yes (1 warning) | yes (1 warning) |

Both runs reached the world, were closed with an ordinary WM_CLOSE, and left no process running. No report
sender started (crash reporting was forced off), and there were no foreign processes.

## Why EDGE-008 failed (2.4.3), and why 2.3.6 fails the same way

The failure has nothing to do with the version, a missing dependency or a load context.

1. When render init finishes, `VRage.Render12` calls `CoreSystems.CheckAndPrintAllModules` once. It lists the
   process's loaded modules and compares each file name with a hard-coded list: `owclient.dll`, `0Harmony.dll`,
   two community multiplayer plugins, and the ReShade `.addon32`/`.addon64` suffixes. It ignores the version.
   On a match it logs a warning and registers the `BlacklistedPlugin` crash tag along with the user-facing text
   "A third-party plugin ... was detected ... may be the cause of this crash or freeze".
2. In Release builds `DiagnosticReporter` is always active. On engine dispose, `ReportIfNeeded` turns the first
   logged warning into a `FirstLogMessageException`. The crash handler then takes the report path ("Restarting To
   Report") and the process exits with -1 before plugins are disposed. On a normal player install with crash
   reporting on, that path restarts the game as a report sender.
3. Timing: with Keen's lazy pattern, `0Harmony.dll` was loaded about 2.5 s after the plugin constructor and about
   5 s before the module scan. So loading Harmony lazily in the template's style does not avoid the scan.
   Presumably the same is true of any template-based plugin, including Keen's Hub plugins; we did not run those
   here.

ADR-006's reading of EDGE-008 was correct. The "blocked" shorthand was not: Harmony is not prevented from loading
or patching. Instead, every session that has `0Harmony.dll` loaded at the scan ends through the diagnostic report
path.

Inferences (not tested):

- (a) These exits were -1 with `-forceDisableCrashReporting` on. Without that flag, which is how a player
  normally runs the game, the crash-report flow would presumably start on every exit.
- (b) Keen's official Hub plugins ship `0Harmony.dll` 2.3.6 and use the same template, so they presumably hit the
  same warning and exit path. We did not run them.

Out of scope on purpose: we tested and recommend no way of hiding Harmony from the module scan. That rules out
renaming or merging `0Harmony.dll` and deliberately loading it after the render-init scan. The scan is how Keen
tags modded processes in crash reports; evading it would hide modding from their diagnostics, and ADR-006 already
rules it out.

## Recommendations for shipping Harmony in the Player package

- Recommendation (c): stay no-Harmony for now. Harmony 2.3.6 does work in retail 4.0.0.3169 (it loads, patches
  and fires), but a Player package that ships `0Harmony.dll` fails our clean-shutdown acceptance every session.
- Ask Keen whether two things are intended for Hub and template plugins, which their own skill tells people to
  build: the `0Harmony.dll` entry in the module blacklist, and the Release `DiagnosticReporter` turning that
  warning into a `FirstLogMessageException` at exit. Their `CrashTags` comment calls the blacklist "mainly made
  for hotfix", tracked as SE2-34320.
- No workaround that hides Harmony from the scan (see above).
- If Keen confirms that Harmony is supported and the lead adopts it, use Keen's conventions:
  - `0Harmony.dll` sits next to the plugin DLL, along with `0Harmony-LICENSE.txt` (MIT; Keen's `package.ps1`
    refuses to package without it).
  - Pin `Lib.Harmony` 2.3.6, the version Keen's template and Hub plugins use. All plugins share the default
    load context, so whichever `0Harmony` loads first serves every plugin in the process; matching Keen avoids
    mixed versions.
  - Patch lazily from the engine-up pump, never in the constructor (the game's bootstrapper process also
    constructs plugins). Prefer postfixes, use a unique Harmony ID, and unpatch in `Dispose`, keeping in mind
    that `Dispose` does not run on the report path.
  - Update `Test-MarkerBuildPolicy.ps1`, the player-package allowlist and ADR-006 in the same change; this PR
    deliberately leaves them alone.
- The clean-shutdown harness should keep treating the blacklist warning as a failure until Keen's position is
  known.

Raw logs, decompiled excerpts and run directories are kept locally, outside the repository.
