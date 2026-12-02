# Industrial Frontier

A modular industrial, economic and strategic gameplay expansion for Space Engineers 2. Explore, engineer, manufacture and compete in a persistent universe.

**Status:** R00 integration workbench, not a released gameplay mod. DEV-001 lifecycle and EDGE-003 read-only inventory plus disposable save/reload subchecks have reported retail evidence. Physical mutation, authorized command routing and world-bound project accounts are still unverified. Headless markets and recovery tests simulate cargo; they are not native trading.

**Resuming development?** Read [AGENTS.md](AGENTS.md) and [docs/STATUS.md](docs/STATUS.md), then refresh current PRs and CI. Cloud owns design, implementation, tests and integration; PC agents provide bounded installed-game facts and prepared observations.

[![Build and test](https://github.com/clanker-boi/industrial-frontier/actions/workflows/ci.yml/badge.svg)](https://github.com/clanker-boi/industrial-frontier/actions/workflows/ci.yml)

## Latest integration

PRs #23/#22 integrated the launcher corrections and combined native read/save/batch source on main. [EDGE-003 results](docs/integration/EDGE-003-RESULT.md) report all seven cases passing at clean 8a2f0de on game 4.0.0.3169 / Steam 26536832. The earlier 07c0602 preflight was blocked; do not rerun its archived packet or assemble old component branches.

The headless two-market preview and disk-backed recovery lab are also on main. PR #24 handles separate file-publication failures without changing native source. [ADR-005](docs/architecture/ADR-005-CHECKPOINT-COUPLING.md) explains the next checkpoint/permission proof. It is a design direction, not an implemented game persistence hook. [The only new local packet](docs/development/BRIDGE-FACTS-004.md) is cached metadata inspection, not a game run or feature assignment.

## Getting started

Use the .NET 10 SDK. No game installation or proprietary binaries are required for the headless tools.

```sh
dotnet restore IndustrialFrontier.slnx
dotnet build IndustrialFrontier.slnx -c Release --no-restore
dotnet test IndustrialFrontier.slnx -c Release --no-build --no-restore
dotnet run --project src/IndustrialFrontier.Workbench -- --demo
dotnet run --project src/IndustrialFrontier.Workbench -- --frontier-demo
dotnet run --project src/IndustrialFrontier.Workbench -- --frontier
```

Without a mode argument, the original workbench supports `status`, `sell <units>`, `advance <ticks>`, `save <path>`, `load <path>` and `quit`. Complete legacy schema-1 saves remain supported; invalid loads do not replace the live session.

The `--frontier` mode adds two finite markets, buying, simulated hauling, demand and receipts. See [market preview](docs/mechanics/MKT-PREVIEW.md). The file-backed `--recovery` lab exercises interrupted transactions across processes; see [commands and limits](docs/mechanics/RECOVERY-WORKBENCH.md) and [file-publication behavior](docs/development/RECOVERY-PUBLICATION.md).

## Downloaded builds and tests

Download the full workbench artifact for your OS from a successful Actions run. With the .NET 10 runtime installed, run `dotnet IndustrialFrontier.Workbench.dll` in the extracted directory. Keep all runtime files together. [Package instructions](docs/integration/WORKBENCH-ARTIFACT.md) describe the three verifiers and revision metadata.

CI builds/tests on Windows and Linux, then verifies the actual downloaded package on fresh runners without source checkout or rebuilding. Both build and artifact jobs must pass. Source-contract tests compile actual plugin/playtest code against original doubles, not game DLLs; those test binaries must never be deployed.

Developers can run `scripts/Test-Headless.ps1 -Publish` and the eight `tests/scripts/` suites listed in AGENTS.md. PowerShell 7 is checked on Windows/Linux and PowerShell 5.1 on Windows. These are hosted checks, not certification of retail ABI or write authority.

## Experimental retail integration

[SE2 integration](docs/integration/SE2.md) describes the separate .NET 9 plugin built against the owner's installed game. `scripts/Build-SE2.ps1` stages only project DLLs. Storage inspection is **off by default**; explicit `IF_R00_STORAGE_BLOCK` opts in. The playtest driver is not a normal plugin distribution.

The compile-once device runner and isolated Save/reload tools remain available for future approved exact revisions. Do not interrupt an existing game, use valued saves, pass AllowExistingInstances as a workaround or publish game files. [The handoff entry point](docs/development/EDGE-HANDOFF.md) now records completed EDGE-003 work rather than dispatching another run.

## Documentation and layout

- [Design](DESIGN.md), [architecture](ARCHITECTURE.md), [checkpoint-coupling direction](docs/architecture/ADR-005-CHECKPOINT-COUPLING.md).
- [R00 gates](docs/releases/R00.md), [historical validation](docs/integration/VALIDATION.md), [reviewed EDGE-003 evidence](docs/integration/EDGE-003-RESULT.md).
- [Contribution guide](CONTRIBUTING.md), [cloud/PC workflow](docs/development/WORKFLOW.md), [current checkpoint](docs/STATUS.md).

`Core` owns deterministic simulation; `SE2` is the adapter-contract boundary; `SE2.Plugin` owns experimental native probes; `SE2.Playtest` is test-only retail tooling; `Workbench` hosts simulated gameplay and file recovery. Core.Tests and SE2.ContractTests cover their respective invariants. No game binaries are distributed.
