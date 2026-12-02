# Industrial Frontier

A modular industrial, economic and strategic gameplay expansion for Space Engineers 2. Explore, engineer, manufacture and compete in a persistent universe.

**Status:** R00 headless development workbench. Not an installable SE2 mod yet.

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

## Documentation

- [Top-level design](DESIGN.md)
- [Technical architecture](ARCHITECTURE.md)
- [Mechanic specification template](docs/mechanics/TEMPLATE.md)
- [First market mechanic](docs/mechanics/MKT-001.md)
- [Release roadmap](docs/releases/README.md)
- [R00 integration workbench](docs/releases/R00.md)
- [Development workflow](CONTRIBUTING.md)

## Repository layout

- `src/IndustrialFrontier.Core`: deterministic, engine-independent simulation.
- `src/IndustrialFrontier.SE2`: game adapter contracts; no unverified runtime hooks.
- `src/IndustrialFrontier.Workbench`: interactive headless playtest host.
- `tests/IndustrialFrontier.Core.Tests`: automated invariants and persistence tests.

GitHub Actions builds and tests on Windows and Linux, and publishes the headless workbench and test results. No game binaries are distributed.
