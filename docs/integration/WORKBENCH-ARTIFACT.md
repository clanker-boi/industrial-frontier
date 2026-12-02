# Try the downloadable workbench

This is a standalone **headless developer workbench with simulated cargo and credits**.
It is not an SE2 plugin. Do not copy it or the contract-test DLL into the game.
No retail game installation is needed. No game assemblies are included.

## Download and run

Open the repository's Actions page, choose a successful **Build and test** run,
and download `workbench-windows-latest` or `workbench-ubuntu-latest` for your OS.
Check both the build and the **Verify downloaded workbench** jobs. Artifacts can
exist on a failed run; their existence is not proof that verification passed.
Artifacts currently expire after 14 days.

Extract the entire ZIP to a new folder. Install the .NET 10 runtime (or SDK),
open a terminal in that folder, and run:

```sh
dotnet IndustrialFrontier.Workbench.dll --demo
dotnet IndustrialFrontier.Workbench.dll
```

Keep the DLLs, `.deps.json` and `.runtimeconfig.json` together. The interactive
commands are `status`, `sell <units>`, `advance <ticks>`, `save <path>`,
`load <path>` and `quit`. A useful initial exercise is:

```text
sell 10
advance 10
status
save practice session.json
load practice session.json
quit
```

The resulting state is tick 10, cargo 90, player credits 100, station stock 60,
station credits 9,900 and a quote of 16.67 credits/unit. Paths containing spaces
are accepted as the entire argument; do not wrap them in quote characters in
the workbench itself. Use a new practice filename: `save` replaces an existing
file. This tool does not load or modify native SE2 saves.

## Automated package verification

With PowerShell 7 and the .NET 10 runtime installed, run:

```powershell
pwsh -NoProfile -File ./Verify-Workbench.ps1 -ArtifactDir .
```

The verifier starts the packaged DLL in private temporary directories, including
paths containing spaces. It runs the demo, real file save/load across processes,
invalid command/cargo checks, a finite-budget rejection and recovery, malformed
and unsupported save rejection, tick overflow and clean end-of-input exit. Its
temporary saves are deleted afterward; existing files are not test inputs.
Every subprocess has a timeout; a missing runtime or failed check fails the run.

`build-info.json` records the workflow run, platform and checked-out revision.
For PR runs that revision can be GitHub's temporary merge commit rather than the
branch head. `-ExpectedCommit <full-sha>` additionally checks this metadata against
an expected revision. This is provenance information, not a signed authenticity
or tamper-resistance guarantee. Download packages only from a trusted run.

Hosted CI uses fresh Windows/Linux jobs to download the package from the same
workflow run. Those jobs do not check out source or restore/build/publish it.
They install the SDK to provide the runtime; this is not a clean runtime-only
machine test. Passing these checks proves the tested headless package works,
not that any retail game hook, physical inventory, authority or gameplay works.

For developers: after `scripts/Test-Headless.ps1 -Publish`, the source verifier
can also be run with `pwsh -NoProfile -File scripts/Verify-Workbench.ps1
-ArtifactDir artifacts/workbench` (keep the command on one line). An
`-ExpectedCommit` check requires the CI-generated `build-info.json`.

To resume project development, read repository `AGENTS.md` and `docs/STATUS.md`.
The native-game playtest is documented separately in `docs/integration/VALIDATION.md`.
