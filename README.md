# Industrial Frontier

A modular industrial, economic and strategic gameplay expansion for Space Engineers 2. Explore, engineer, manufacture and compete in a persistent universe.

**Status:** R00 integration workbench. DEV-001 has reported retail lifecycle, menu-cycle and plugin-free-launch evidence. The read-only storage baseline has observed retail quantities; the latest opt-in/bounded safety revision still requires its pinned last-mile checks. Ownership, saved-world identity, physical mutation and trading remain unverified. This is not a released gameplay mod.

**Resuming development?** Start with [AGENTS.md](AGENTS.md) and [the living progress checkpoint](docs/STATUS.md), then refresh the linked PRs and CI results. [The workflow](docs/development/WORKFLOW.md) assigns implementation, CI and integration to ChatGPT; PC agents perform bounded installed-game checks only.

[![Build and test](https://github.com/clanker-boi/industrial-frontier/actions/workflows/ci.yml/badge.svg)](https://github.com/clanker-boi/industrial-frontier/actions/workflows/ci.yml)

## Current development candidate

The verified headless two-market preview and disk-backed recovery lab are on main
(PRs #18/#20). They simulate inventories; neither is physical SE2 trading.
The integrated native candidate is **PR #22 / chatgpt/r00-device-candidate**.
Use [the pinned edge handoff](docs/development/EDGE-HANDOFF.md) on that branch for
one compile-once, seven-case validation window; do not mix the old native PR heads.
Exact retail compilation/runtime and permission gates remain separate from CI.

## Getting started

Install the .NET 10 SDK. No game installation or proprietary binaries are required for the headless workbench.

```sh
dotnet restore IndustrialFrontier.slnx
dotnet build IndustrialFrontier.slnx -c Release --no-restore
dotnet test IndustrialFrontier.slnx -c Release --no-build --no-restore
dotnet run --project src/IndustrialFrontier.Workbench -- --demo
dotnet run --project src/IndustrialFrontier.Workbench -- --frontier-demo
dotnet run --project src/IndustrialFrontier.Workbench -- --frontier
dotnet run --project src/IndustrialFrontier.Workbench
```

The interactive workbench supports `status`, `sell <units>`, `advance <ticks>`, `save <path>`, `load <path>`, and `quit`. All cargo and credits in this tool are simulated. Complete schema-1 saves remain supported; incomplete saves are rejected without replacing the live session.

The two-market `--frontier` mode adds buying, simulated hauling, demand and receipts.
The file-backed `--recovery` lab exercises interruption and conservative replay;
see [its commands and limitations](docs/mechanics/RECOVERY-WORKBENCH.md).

## Try a downloaded build

Download the workbench artifact for your OS from a successful Actions run and extract the complete ZIP. With the .NET 10 runtime installed, run `dotnet IndustrialFrontier.Workbench.dll` from that directory. The package includes instructions, source-provenance metadata and a PowerShell 7 regression verifier. See [download and verification instructions](docs/integration/WORKBENCH-ARTIFACT.md).

CI verifies the actual uploaded/downloaded package on fresh Windows/Linux runners without checking out or rebuilding source. Both the build and artifact-verification jobs must pass. This is still a headless developer tool, not an installable game mod.

## Retail SE2 integration (experimental)

See [the Windows build and playtest guide](docs/integration/SE2.md). The separate .NET 9 plugin project builds only against your local retail Steam installation; use `scripts/Build-SE2.ps1`. Hosted CI remains game-independent and tests the real plugin source against test doubles. See [hosted-only CI](docs/integration/HOSTED-CI.md) for limitations and routes to a retail build.

Storage inspection is **off by default** in the production plugin. Explicit `IF_R00_STORAGE_BLOCK` configuration opts in; the test-only Cycle driver separately requests diagnostic snapshots. Rounded coordinate keys are not persistent IDs. Read [the storage-inspection contract](docs/mechanics/DEV-002a.md) and [the grouped edge packet](docs/development/EDGE-HANDOFF.md) before testing. Do not interrupt an existing game or use a valued save.

## Documentation

Repeat the headless workflow with `scripts/Test-Headless.ps1 -Publish`; pass `-DotNet` for an isolated SDK executable. The workflow also runs development-script, package, lifecycle-evidence, clean-shutdown and child-environment policy fixtures from `tests/scripts/`. They use synthetic data, not an installed game.

See [recorded retail evidence and limitations](docs/integration/VALIDATION.md). Historical observations validate their named revisions, not later source changes.

- [Top-level design](DESIGN.md) and [technical architecture](ARCHITECTURE.md)
- [Storage-inspection contract](docs/mechanics/DEV-002a.md) and [first market mechanic](docs/mechanics/MKT-001.md)
- [Release roadmap](docs/releases/README.md) and [R00 acceptance gates](docs/releases/R00.md)
- [Development workflow](CONTRIBUTING.md), [division of work](docs/development/WORKFLOW.md), and [current checkpoint](docs/STATUS.md)

## Repository layout

- `src/IndustrialFrontier.Core`: deterministic, engine-independent simulation.
- `src/IndustrialFrontier.SE2`: game adapter contracts.
- `src/IndustrialFrontier.SE2.Plugin`: experimental lifecycle and opt-in read-only storage probe; excluded from the headless solution.
- `src/IndustrialFrontier.SE2.Playtest`: isolated retail-only test driver, never a normal plugin deployment.
- `src/IndustrialFrontier.Workbench`: interactive headless playtest host.
- `tests/IndustrialFrontier.Core.Tests`: automated invariants and persistence tests.
- `tests/IndustrialFrontier.SE2.ContractTests`: actual plugin source compiled against test-only doubles; not deployable.

GitHub Actions builds and tests on Windows and Linux, and publishes the headless workbench and test results. No game binaries are distributed.
