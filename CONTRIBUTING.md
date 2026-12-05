# Development workflow

Use .NET 10 SDK for headless development. Run restore, Release build, tests and the workbench demo before opening a pull request. CI executes these on Windows and Linux.

Each mechanic gets a stable ID and a short spec under docs/mechanics. State what the player does, what makes the decision interesting, failure/recovery, invariants, dependencies, debug fixture and acceptance criteria. Link the issue and release. Prefer a thin complete mechanic to an invisible framework.

Keep changes narrow. Add regression tests for bugs and state transitions. Do not claim game compatibility from headless tests. Document the exact game build, loader and reproduction steps for manual integration checks.

Avoid committing proprietary game binaries, local configuration, credentials or personal saves. The project is licensed under the [MIT License](LICENSE). The licence covers the mod's own code only: Space Engineers 2, its assemblies and assets remain Keen Software House's, under the game's EULA, and nothing in this repository grants permission to redistribute them or any other third-party asset.

Before merging: green CI, reviewed changes, updated spec, save compatibility considered, and any game-specific limitations recorded.
