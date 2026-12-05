# Launch-flag probe: local dedicated pair, frame history, spike capture

December 5, 2026. Retail SE2 4.0.0.3169 (Steam build 26536832), Windows, hidden runs only.
Approved by the owner (signed lan-mail REF
20261205-2141-r01-trading-plan-accept-my-10-recommenda/0007-user.phone). Test-only: no product
code, schema, release gate or CI change. No Harmony.

Four flags are documented in the game's shipped XML doc files (`VRage.Multiplayer.xml`,
`VRage.Render.xml`, `VRage.Render12.xml`). The local decompile cache has the same exact strings:
`-localDedicatedServer`, `-localDedicatedClient`, `-enableFrameHistory`, and `-captureSpikes` or
`-captureSpikes:<args>`. No game files, decompiled code, raw logs or GIFs are in this PR. Evidence
is kept locally in `C:\Users\ptg10\src\if-flags-evidence\` (not committed).

## Summary

| Flag | Works in a retail hidden run? | Useful to us? |
| --- | --- | --- |
| `-localDedicatedServer` / `-localDedicatedClient` | **Not run.** It stopped at the network gate (below). | Not as a harness case today |
| `-enableFrameHistory` | **Yes** | **Yes**, as end-of-run visual evidence |
| `-captureSpikes` | Partly. The detector runs, but retail never writes the Optick `.opt` | Only as a spike log, or to trigger GIFs |

## 1. Local dedicated server and client

### What the code does (static analysis only)

- `Program` treats either flag as a separate app: the app name becomes
  `SpaceEngineers2.DedicatedServer` or `SpaceEngineers2.DedicatedClient`, and `-allowMultiple`
  is added.
- In the server process, `GameApp` calls `LoadDedicatedServerAsync` with the startup world
  (`-startContent`) or the default world. Steam services are built with `IsDedicatedServer = true`.
- In the client process, `GameApp` calls `LoadNetworkClientAsync` on a fixed endpoint,
  `127.0.0.1:27015` (`DedicatedServerCoreConfiguration.LOCAL_DEDICATED_SERVER_PORT`).
- The server's listen endpoint is hard-coded as `IPAddress.Any:27015`. No flag changes it.
- `SteamGameServerEngineComponent.ListenForConnections` calls `GameServer.Init(...,
  eServerModeAuthenticationAndSecure)`, then `SteamGameServer.LogOnAnonymous()`, then
  `SetAdvertiseServerActive(true)`.

So the server binds every interface, logs on to Steam's back end, and advertises itself to
Steam's server browser. The machine already has an enabled inbound Allow rule for
`SpaceEngineers2.exe` on all profiles, so there may be no firewall prompt. That rule would also
expose port 27015 to the LAN. This is network beyond localhost, which is the stop condition in
the brief. **No dedicated process was launched.** The runner refuses both flags.

### Can it give an in-game multiplayer authority test?

Not as briefed. If it ran, the plugin's gate should classify the two processes as follows (this
was not observed):

- Server process: the session's `IServerGameSessionProvider` is
  `GameSessionDedicatedServerComponent`, so `LedgerSessionComponent.ClassifyAuthority` returns
  `DedicatedServer`. `LedgerCommandAuthority.Check` then refuses with `DedicatedServerUnsupported`.
  A remote caller gets `DedicatedRemoteUnsupported`.
- Client process: there is no in-process host provider, so the result is `Multiplayer` or
  `Unknown`, and the client refuses (`MultiplayerUnsupported` or `UnknownAuthorityEnvironment`).
  The client runs in `Client` mode (ADR-007).

That would test the refusals for "dedicated" and "remote" only. A listen-server case needs Keen
co-op (ADR-009 target 1). Two more points are still open:

- whether `-plugins:` loads our plugin in the server process at all;
- whether the client needs a second Steam login. Both processes initialise Steam, and ADR-009
  already lists "two licensed accounts" as an open question.

**Recommendation:** keep ADR-009's contract-test strategy. A retail dedicated case needs a way to
contain the network that the owner approves, for example an offline VM or machine, or an outbound
block rule the owner adds. This probe does not change firewall or system configuration.

## 2. Frame history (`-enableFrameHistory`)

### Observed

| Run | Flags | Result |
| --- | --- | --- |
| R2 | `-enableFrameHistory` + probe plugin dump at 20 s in world | 60-frame GIF, 512x288, 4.4 MB, `<appData>\Temp\FrameHistory\if-probe-<pid>.gif` |
| R3 | no flag; the plugin calls `SetFrameHistoryEnabled(true)` 2 s after load, then dumps at 20 s | Same: a 60-frame GIF of 512x288 |
| R1 | `-enableFrameHistory -captureSpikes` | Three spike-triggered GIFs in `<appData>\Temp\Spikes\` (2, 60 and 60 frames, up to 5.2 MB) |

All runs were hidden. The runner found no visible window on any owned process. Every run exited
with code 0 after WM_CLOSE, and the engine shut down cleanly. The newest write time in the owner's
real `%APPDATA%\SpaceEngineers2` was the same before and after each run.

### How it works

- The recorder downsamples the final composited LDR frame. That frame is the game's own render
  target, with the HUD and UI included. Frames go into a ring of GPU readback buffers. Each GIF
  frame comes from every 10th rendered frame, and 60 are kept, so a GIF covers roughly the last
  600 rendered frames. That was about 10 s here, played back in real time (a frame delay of
  17 cs). The width is 512, and the height follows the window's aspect ratio.
- It never reads the desktop. The frames are the game's presented image. Two extracted frames
  showed the EmptyWorld HUD and nothing else.
- There are three ways to dump:
  1. The debug-menu button "Dump frame history GIF" (`SystemSettings.DumpFrameHistoryAnim`). It
     writes `Temp/FrameHistory/SE2_FrameHistory_<timestamp>.gif` and needs the debug UI. **There
     is no console command and no key binding.**
  2. The public API, which a plugin can call on the update queue:
     `EngineComponent.Get<RenderEngineComponent>().RenderContracts.GetRenderSystem().DumpFrameHistoryAnim(FileHandleWritable)`.
     Pass `TempStorageManager.Instance.GetFileHandleWritable("FrameHistory/<name>.gif")` so the file
     lands under `<-appData>\Temp`. `SetFrameHistoryEnabled(bool)` turns recording on at runtime,
     so the flag is optional.
  3. Automatically on each spike capture, when frame history is on (see section 3).
- The dump is asynchronous. The render thread snapshots the ring and the encode runs on a worker
  thread. The file is complete when `*_Render12.log` contains
  `[FrameHistory] Wrote N-frame GIF (WxH) to <path>`. If no frames have been captured yet, the log
  says `No frames captured yet` instead. If recording is off, it says `DumpFrameHistoryAnim ignored`.
- `FileHandleWritable.GetAbsolutePath()` throws until the file exists. Log `handle.Path` instead.

### Can the harness dump one at the end of a run?

Yes. Use path 2: the plugin dumps on request before the harness sends WM_CLOSE. The file stays
inside the run's `-appData`, and nothing captures the desktop.

## 3. Spike capture (`-captureSpikes`)

- Parsing (`SpikeCaptureSetup`): bare `-captureSpikes` gives these defaults:
  - a spike when any single main-thread, render or GPU frame takes over 25 ms;
  - 5 more frames recorded after the spike;
  - a 5 s cooldown;
  - a slowdown when GPU frames stay over 18 ms for 5 s;
  - a 5 s context window;
  - no periodic capture.

  `-captureSpikes:manual`, `:periodic` (a 60 s baseline) and `:disable` select presets. A positional
  form also exists, `-captureSpikes:<spikeMs>,<postFrames>,<cooldownS>,<slowdownMs>,<slowdownS>,<periodic0|1>`.
  The flag cannot be combined with `-runOptick`. Detection pauses while a session is loading
  synchronously.
- **Retail never writes the `.opt`.** The retail `Profiler` is compiled without
  `FEATURE_PROFILING` (`FeatureEnabled = false`, `IsActive()` returns false), so the capture calls
  are no-ops. In R4 (`-captureSpikes` alone), the game logged
  `[SpikeCapture] main spike -> requested save spike_<utc>_main` twice and created an empty
  `Temp\Spikes` folder. It wrote no file.
- With frame history on (R1), each capture also writes `spike_<utc>_<metric>.gif` into
  `<appData>\Temp\Spikes` (a temp container pruned after 1 day). The timing depends on when
  spikes happen, and each GIF can be about 5 MB.
- The log line names the metric (`main`, `render` or `gpu`) but not the frame time in ms.
  Spikes happened during the first 5 to 40 s in EmptyWorld.

What it produces in retail: log lines and, if frame history is on, GIFs. It produces no profiler
data.

## Recommended harness changes (not made in this PR)

1. **Optional end-of-run GIF.** Add `-FrameHistoryGif` to `Test-SE2Lifecycle.ps1`. The guarded
   driver or playtest plugin, which only that runner enables, would then:
   - call `SetFrameHistoryEnabled(true)` at world load, so no extra launch flag is needed;
   - call `DumpFrameHistoryAnim` into `Temp/FrameHistory/` when the runner asks, before WM_CLOSE.

   The runner waits for the `[FrameHistory] Wrote` line, at most about 20 s, then closes. It copies
   the GIF to local evidence, and the GIF is never committed. Keep this off by default because of
   the size (about 4 to 5 MB) and the GPU readback cost, which was not measured. For ledger-panel
   cases, dump while the panel is open so the GIF shows it.
2. **Do not use `-captureSpikes`** in lifecycle or performance runs. It produces no profiler data
   in retail, and spike GIFs arrive at unpredictable times. If we ever want a cheap stutter alarm,
   counting `[SpikeCapture]` lines is the most it offers.
3. **Do not add `-localDedicated*`** to any runner until the owner approves a contained network.
   `Run-LaunchFlagProbe.ps1` already refuses these flags.

## Files

- `probes/launch-flags/Run-LaunchFlagProbe.ps1`: a one-off runner. Like PR #66's Harmony runner,
  it:
  - refuses to start if any SpaceEngineers2 process is running;
  - launches with `-hiddenWindow`, `-allowMultiple`, `-forceDisableCrashReporting`, a private
    `-appData` and EmptyWorld;
  - stops only the processes it started, and bounds each run with a timeout.

  It adds these checks:
  - an allowlist for the extra flags, which refuses `-localDedicated*`;
  - an abort if any owned process shows a visible window;
  - an untouched-check on the owner's data folder.
- `probes/launch-flags/FrameHistoryProbe/`: a test-only plugin that stays inert unless
  `IF_FPROBE_LOG_DIR` is set. Request files trigger `SetFrameHistoryEnabled(true)` and
  `DumpFrameHistoryAnim` on the update queue. It uses only the public API, with no patching or
  reflection. It is not in the solution, the Player package or CI.

Reproduce (PowerShell 7). Build the probe, then run with the extra flags:

```
dotnet build probes/launch-flags/FrameHistoryProbe -c Release -p:Game2Dir=<Game2> -o <build>
pwsh -Command "& probes/launch-flags/Run-LaunchFlagProbe.ps1 -Game2Dir <Game2> -OutDir <evidence> -Flags @('-enableFrameHistory') -PluginDir <build>"
```

`-Flags` takes an array, so call the runner through `-Command`, not `-File`.
