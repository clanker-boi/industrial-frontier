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
