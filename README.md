# Industrial Frontier

A modular industrial, economic and strategic gameplay expansion for Space Engineers 2. Explore, engineer, manufacture and compete in a persistent universe.

**Status:** R00 headless workbench and experimental retail lifecycle plugin source. Game build and launch not yet verified.

[![Build and test](https://github.com/clanker-boi/industrial-frontier/actions/workflows/ci.yml/badge.svg)](https://github.com/clanker-boi/industrial-frontier/actions/workflows/ci.yml)

## Getting started

Install the .NET 10 SDK. No game installation or proprietary binaries are required for the headless workbench.

```sh
dotnet restore IndustrialFrontier.slnx
dotnet build IndustrialFrontier.slnx -c Release --no-restore
dotnet test IndustrialFrontier.slnx -c Release --no-build --no-restore
dotnet run --project src/IndustrialFrontier.Workbench -- --demo
dotnet run --project src/IndustrialFrontier.Workbench
```

The interactive workbench supports `status`, `sell <units>`, `advance <ticks>`, `save <path>`, `load <path>`, and `quit`. All cargo and credits in this tool are simulated. The game integration remains a feasibility gate.

## Retail SE2 integration (experimental)

See [the Windows build and playtest guide](docs/integration/SE2.md). The separate .NET 9 plugin project builds only against your local retail Steam installation; use `scripts/Build-SE2.ps1`. Hosted CI remains game-independent and tests the real plugin source against test doubles. See [hosted-only CI](docs/integration/HOSTED-CI.md) for limitations and routes to a retail build.

## Documentation

Repeat the headless workflow with scripts/Test-Headless.ps1 -Publish; pass -DotNet for an isolated SDK executable. This also executes the published DLL. Run tests/scripts/Test-DevelopmentScripts.ps1 afterward for synthetic discovery, staging and diagnostic checks.

See [current evidence, blockers and the exact next playtest](docs/integration/VALIDATION.md).

- [Top-level design](DESIGN.md)
- [Technical architecture](ARCHITECTURE.md)
- [Mechanic specification template](docs/mechanics/TEMPLATE.md)
- [First market mechanic](docs/mechanics/MKT-001.md)
- [Release roadmap](docs/releases/README.md)
- [R00 integration workbench](docs/releases/R00.md)
- [Development workflow](CONTRIBUTING.md)

## Repository layout

- `src/IndustrialFrontier.Core`: deterministic, engine-independent simulation.
- `src/IndustrialFrontier.SE2`: game adapter contracts.
- `src/IndustrialFrontier.SE2.Plugin`: experimental native lifecycle probe, excluded from the headless solution.
- `src/IndustrialFrontier.Workbench`: interactive headless playtest host.
- `tests/IndustrialFrontier.Core.Tests`: automated invariants and persistence tests.
- `tests/IndustrialFrontier.SE2.ContractTests`: plugin source and lifecycle tests using test-only doubles; not deployable.

GitHub Actions builds and tests on Windows and Linux, and publishes the headless workbench and test results. No game binaries are distributed.
