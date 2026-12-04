# PERF-001 ledger performance

## Machine and method

The device was a Windows 11 Pro laptop, build 26200, with an Intel Core
i9-13900HX, 32 logical processors, 31.8 GiB RAM and an NVIDIA GeForce RTX
4070 Laptop GPU. The game and fixture staging were on separate NVMe volumes.
The machine was on AC power with the Balanced power plan. The measurements
describe this device and the disposable EmptyWorld fixture. They do not
establish a frame-rate guarantee for populated worlds.

## Codec

Run `scripts/Measure-LedgerCodec.ps1` with the repository's .NET 10 SDK.
This run used SDK 10.0.404, x64 runtime 10.0.15, Release configuration and
workstation GC, with tiered compilation disabled. The benchmark verifies
the canonical byte roundtrip and the rejection modes before measurement.
Fixture construction and result checks are outside the timed intervals.

Each operation has 12 warmups and 41 measured samples on one thread.
`Stopwatch` measures elapsed time and `GC.GetAllocatedBytesForCurrentThread`
measures allocated bytes. The p95 uses nearest rank. The cap-plus-one
measurements use 256 calls per sample and report the amortized per-call
value. Encode includes validation. Decode includes deserialization,
validation and the canonical byte comparison.

| Fixture | UTF-8 bytes | Operation | Latency median / p95 (ms) | Allocation median / p95 (bytes) |
| --- | ---: | --- | ---: | ---: |
| Tiny | 632 | Encode | 0.002600 / 0.005400 | 1,272 / 1,272 |
| Tiny | 632 | Decode | 0.037600 / 0.043100 | 7,920 / 7,920 |
| Tiny | 632 | Validate | 0.000300 / 0.000400 | 304 / 304 |
| Medium | 157,303 | Encode | 0.387700 / 0.460500 | 208,296 / 208,296 |
| Medium | 157,303 | Decode | 2.150200 / 2.717900 | 1,107,120 / 1,107,120 |
| Medium | 157,303 | Validate | 0.042600 / 0.044400 | 50,656 / 50,656 |
| Wide state | 1,092,743 | Encode | 2.591500 / 3.959000 | 1,547,064 / 1,554,952 |
| Wide state | 1,092,743 | Decode | 14.787100 / 18.287100 | 8,295,528 / 8,302,936 |
| Wide state | 1,092,743 | Validate | 0.278500 / 0.414700 | 453,984 / 454,224 |
| Wide state and recovery journal | 2,185,463 | Encode | 6.101300 / 7.009600 | 4,036,568 / 4,043,336 |
| Wide state and recovery journal | 2,185,463 | Decode | 35.508600 / 64.342800 | 17,533,560 / 17,539,872 |
| Wide state and recovery journal | 2,185,463 | Validate | 1.117200 / 2.383200 | 1,849,928 / 1,850,432 |
| Exact cap, noncanonical | 4,194,304 | Decode and reject | 41.410400 / 63.206000 | 17,533,560 / 17,539,096 |
| Cap plus one | 4,194,305 | Decode and report Oversize | 0.000010 / 0.000011 | 32 / 32 |
| Cap plus one | 4,194,305 | Session initialization and Quarantined capture | 0.000177 / 0.000195 | 224 / 224 |

The widest generated canonical ledger uses 32 stations with 80 escaped
Unicode code units per name, 40-character identifiers and 4,096 receipts.
Its recovery journal holds the preceding 4,095-receipt state. For the exact
cap case, the benchmark pads that ledger's JSON with spaces. It parses but
fails canonical byte equality. A one-byte oversize payload is refused
before parsing. Neither boundary fixture is a valid ledger object for
Encode or Validate. The allocations cover these calls, not construction
of the pre-existing payload input.

Decode has the highest measured allocation cost. At 2.19 MB it allocated
about 16.7 MiB per call and took 35.51 ms at the median. The exact cap still
allows the canonical comparison and its allocation cost. The oversize
guard returns before that work.

## Retail experiment

Steam build 26536832, retail 4.0.0.3169. Build from a clean checkout with
`Build-SE2Ledger.ps1`, then run `Test-SE2Lifecycle.ps1 -Mode Ledger
-LedgerCase Performance` with its pinned manifest. The launcher alternates
the order across three matched pairs. Each run starts the same built-in
EmptyWorld template in a fresh private appData folder. It checks for foreign
game processes before each launch, runs one owned hidden game at a time, and
stops on an owned foreground hit.

The off condition loads zero plugins. The enabled condition loads Industrial
Frontier and the guarded measurement driver. Both use the engine's
`WorldTransitionToGame` duration and the first successful native autosave
start-to-finish interval. These measure fixture load and initial save.
The initial ledger is Missing in the enabled run. The later fixture
initialization runs after that save. An active ledger cannot be compared
against a plugin-free load because the engine refuses a ledger-touched save
without the plugin. [R00 supported scope](../releases/R00-SUPPORTED-SCOPE.md)

After the initial save, the driver initializes the simulated ledger and
collects two ten-second windows in each enabled process. It settles for
three seconds before sampling the closed panel and again after opening
it. Revision stays at 0 across both windows. Native stats callbacks record
engine update intervals, present intervals and render-thread work. The
launcher samples the engine process across all three conditions, including
the plugin-free run. CPU is elapsed process CPU time per wall second,
expressed as a percentage of one logical core. Memory is the peak sampled
working set. The CPU and memory measures cover the whole engine process.
Native frame samples require the installed driver and compare the idle
and open panel in the same process.

## Retail results

Suite run `5efd840e76ac48b5a45cef1c78495e46` passed at clean source
`1c34bcdff60dc1296170caec6309c66b36a46dcb` on Steam build 26536832, retail
4.0.0.3169, on the laptop described above. SHA-256 prefixes for Plugin,
Core and LedgerDriver were `E0B7D9603020`, `1D67C29D4295` and
`04ECD37DC857`. The pair order was off then enabled, enabled then off, and
off then enabled.

All six launches loaded the world once, exited 0 through a clean engine
shutdown and logged zero warnings or errors. Focus sampling recorded zero
owned foreground samples. The off launches added no plugin arguments and
saved without the mod. Each enabled launch loaded the plugin once, reported
a Missing initial ledger, captured zero ledger bytes at the initial save and
recorded both windows at Active revision 0.

### Load and initial save

| Pair | Off transition (ms) | Enabled transition (ms) | Off save (ms) | Enabled save (ms) |
| --- | ---: | ---: | ---: | ---: |
| 1 | 1,475.2 | 1,662.4 | 353 | 334 |
| 2 | 1,827.1 | 1,620.5 | 336 | 317 |
| 3 | 1,817.0 | 1,457.6 | 335 | 318 |
| Median | 1,817.0 | 1,620.5 | 336 | 318 |

Off transitions spread over 352 ms and enabled transitions over 205 ms. The
196 ms median gap sits inside that spread. The 18 ms save gap equals the
spread of the off saves. With three pairs, neither difference is
distinguishable from run-to-run variation. The run shows no measurable load
or initial save cost from the plugin and does not show a speedup. The
enabled save carried no ledger payload. Active-ledger encode cost is in the
codec table.

### Process CPU and memory

The off window covers seconds 3 to 13 after the initial save finished. The
enabled windows are the driver's idle and open windows.

| Launch | Window | Samples | CPU (% of one core) | Peak working set (MiB) |
| --- | --- | ---: | ---: | ---: |
| perf-1-off | Off | 13 | 87.1 | 4,877 |
| perf-2-off | Off | 13 | 129.2 | 4,838 |
| perf-3-off | Off | 14 | 117.4 | 4,842 |
| perf-1-enabled | Idle | 14 | 111.5 | 4,732 |
| perf-2-enabled | Idle | 14 | 119.2 | 4,868 |
| perf-3-enabled | Idle | 15 | 107.7 | 4,903 |
| perf-1-enabled | Open | 14 | 59.6 | 4,735 |
| perf-2-enabled | Open | 14 | 59.5 | 4,872 |
| perf-3-enabled | Open | 15 | 58.7 | 4,905 |

| Window | Median CPU (% of one core) | Median peak working set (MiB) |
| --- | ---: | ---: |
| Off | 117.4 | 4,842 |
| Idle | 111.5 | 4,868 |
| Open | 59.5 | 4,872 |

Idle CPU fell inside the off range. Peak working set stayed between 4.6 and
4.8 GiB in every window. Process CPU was about half of idle with the panel
open in all three enabled launches. This run does not isolate the cause.

### Native frame statistics

Values are update interval, present interval and render-thread work, in
milliseconds, as p50 / p95 / max.

| Launch | Window | Seconds | Frames | Update | Present | Render work |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| perf-1-enabled | Idle | 10.25 | 615 | 16.655 / 17.024 / 20.089 | 16.666 / 16.773 / 16.928 | 3.299 / 5.682 / 8.711 |
| perf-1-enabled | Open | 10.25 | 615 | 16.662 / 16.974 / 17.462 | 16.665 / 16.780 / 17.090 | 2.924 / 3.456 / 4.327 |
| perf-2-enabled | Idle | 10.25 | 615 | 16.655 / 17.005 / 20.663 | 16.665 / 16.804 / 16.971 | 3.821 / 6.407 / 8.661 |
| perf-2-enabled | Open | 10.00 | 600 | 16.663 / 17.004 / 18.540 | 16.667 / 16.837 / 17.202 | 2.777 / 3.327 / 4.064 |
| perf-3-enabled | Idle | 10.25 | 615 | 16.658 / 16.999 / 20.068 | 16.663 / 16.803 / 17.159 | 3.127 / 5.210 / 7.738 |
| perf-3-enabled | Open | 10.25 | 615 | 16.655 / 16.983 / 17.974 | 16.662 / 16.827 / 16.998 | 2.691 / 3.167 / 3.874 |

| Window | Update median | Present median | Render work median |
| --- | ---: | ---: | ---: |
| Idle | 16.655 / 17.005 / 20.089 | 16.665 / 16.803 / 16.971 | 3.299 / 5.682 / 8.661 |
| Open | 16.662 / 16.983 / 17.974 | 16.665 / 16.827 / 17.090 | 2.777 / 3.327 / 4.064 |

Every window ran at 60.0 update frames per second with zero dropped
samples. Update and present p50 held the 60 Hz interval in both states.
Opening the panel did not raise update or present p95. Idle update maxima
were 20.1 to 20.7 ms and open maxima 17.5 to 18.5 ms. Render-thread work
was lower with the panel open. Because frames ran at the 60 Hz rate, these
windows show no headroom above it.

### Conclusions

- With a Missing ledger, the plugin had no measurable effect on EmptyWorld
  load or initial save across three pairs.
- With the panel open at revision 0, update and present stayed at 60 Hz
  with p95 at or below 17.01 ms. Render work and process CPU were lower
  than idle.
- Peak working set was 4.6 to 4.8 GiB in all conditions.
- The results cover this laptop, the EmptyWorld fixture, a revision 0
  simulated ledger and ten-second windows. They do not cover populated
  worlds, saving an active ledger in retail or multiplayer.
