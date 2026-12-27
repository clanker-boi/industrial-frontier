# Industrial Frontier

A modular industrial, economic and strategic gameplay expansion for Space Engineers 2. Explore, engineer, manufacture and compete in a persistent universe.

**Status:** R01 "Frontier Exchange" is released as an experimental mod, off by default and single player only. In a world where you enable it, you bind a cargo container as each of two station ports at least 2 km apart, then buy and sell iron ore that really moves through them, against simulated credits with stock-based prices. The latest release is [v0.2.3](https://github.com/clanker-boi/industrial-frontier/releases/tag/v0.2.3), built and tested for Space Engineers 2 4.1.1.84 (Steam build 27207783). See [what was tested and the known limits](docs/releases/R01.md#r01-complete). First Claim and recovery are still headless simulations.

**Resuming development?** Read [AGENTS.md](AGENTS.md) and [docs/STATUS.md](docs/STATUS.md), then refresh current PRs/CI. Cloud owns design, implementation, tests and integration; PC agents provide bounded installed-game facts and prepared observations.

[![Build and test](https://github.com/clanker-boi/industrial-frontier/actions/workflows/ci.yml/badge.svg)](https://github.com/clanker-boi/industrial-frontier/actions/workflows/ci.yml)

## Play the First Claim preview

The [First Claim scenario](docs/mechanics/TERR-001-PREVIEW.md) adds a finite rich deposit, a slower public fallback and a rival funded from real simulated resources. Survey and secure the ridge early, negotiate access after the rival wins, or take the safe route. Mine, haul and sell using the existing markets; save/reload retains claim progress and decisions. No game installation is needed.

```sh
dotnet run --project src/IndustrialFrontier.Workbench -- --claims-demo
dotnet run --project src/IndustrialFrontier.Workbench -- --claims
```

The demo exercises all three paths. Native survey markers, mining and claim beacons are not implemented by this preview. This tests the designed decision before spending a device window on it.

## Native progress and boundaries

R00 (integration workbench) and R01 are complete; see [R00](docs/releases/R00.md) and [R01](docs/releases/R01.md#r01-complete). The mod writes physical inventory only through station ports you bound, and never touches SE2 currency or real money. Install steps are in the README.txt inside each release zip.

## Build and existing workbench modes

Use the .NET 10 SDK; no proprietary binaries are required for headless tools.

```sh
dotnet restore IndustrialFrontier.slnx
dotnet build IndustrialFrontier.slnx -c Release --no-restore
dotnet test IndustrialFrontier.slnx -c Release --no-build --no-restore
dotnet run --project src/IndustrialFrontier.Workbench -- --demo
dotnet run --project src/IndustrialFrontier.Workbench -- --frontier-demo
dotnet run --project src/IndustrialFrontier.Workbench -- --frontier
```

Without a mode, original commands remain status, sell, advance, save, load and quit. Complete legacy schema-1 saves remain supported. [Market preview](docs/mechanics/MKT-PREVIEW.md) documents --frontier; [recovery workbench](docs/mechanics/RECOVERY-WORKBENCH.md) and [publication policy](docs/development/RECOVERY-PUBLICATION.md) document --recovery. Each mode keeps its own format; invalid loads do not replace live state.

## Downloaded builds and tests

Download the complete OS-specific workbench artifact from a passing Actions run. With .NET 10 runtime, run `dotnet IndustrialFrontier.Workbench.dll --claims` in the extracted directory. [Package instructions](docs/integration/WORKBENCH-ARTIFACT.md) describe all four verifiers and exact-revision metadata.

CI builds/tests Windows/Linux, then executes downloaded packages on fresh runners without checkout/rebuild. Both build and artifact jobs must pass. Source-contract tests compile actual native sources against original doubles; they are not retail ABI evidence or deployable plugins. The adapter-contract tests have no engine dependency.

`scripts/Test-Headless.ps1 -Publish` runs the three interactive-mode demos. The eight tests/scripts suites in AGENTS.md run on Windows/Linux PowerShell7 and Windows PowerShell5.1. Package regression tests keep unknown files, game DLLs, PDBs and test binaries out of distribution.

## Experimental retail integration

[SE2 integration](docs/integration/SE2.md) describes the separate .NET9 plugin built against the owner's installed references. Build-SE2 stages project DLLs only. Storage inspection is off by default; IF_R00_STORAGE_BLOCK explicitly opts in. Playtest is not normal distribution.

Do not interrupt a running game, use valued saves or pass AllowExistingInstances as a workaround. The [edge handoff](docs/development/EDGE-HANDOFF.md) is a historical record of early device runs; new runs need a specific reviewed packet.

## Documentation and layout

[Design](DESIGN.md), [architecture](ARCHITECTURE.md), [R00 gates](docs/releases/R00.md), [contributing](CONTRIBUTING.md), [workflow](docs/development/WORKFLOW.md), and [current checkpoint](docs/STATUS.md).

Core owns deterministic simulation; SE2 is the adapter-contract boundary; SE2.Plugin owns native probes; SE2.Playtest is test-only retail tooling; Workbench hosts simulated gameplay and file recovery. Core.Tests and SE2.ContractTests cover their invariants. No game binaries are distributed.
