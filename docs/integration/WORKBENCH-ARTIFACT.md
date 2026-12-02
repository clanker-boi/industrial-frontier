# Try the downloadable workbench

This is a standalone **headless workbench with simulated cargo, travel and credits**.
It is not an SE2 plugin. Do not copy it or contract-test binaries into the game.
No retail installation is needed and no game assemblies are included.

## Choose a verified build

Open the repository's Actions page and choose a successful **Build and test** run.
Download `workbench-windows-latest` or `workbench-ubuntu-latest` for your OS. Both
build and **Verify downloaded workbench** jobs must pass: an artifact can exist
on a failed run. Artifacts currently expire after 14 days. A newly opened feature
PR is not a verified download until its own checks finish.

Extract the complete ZIP to a new folder. With the .NET 10 runtime or SDK installed,
keep the DLLs, .deps.json and .runtimeconfig.json together.

## Two-market Frontier Exchange preview

```sh
dotnet IndustrialFrontier.Workbench.dll --frontier-demo
dotnet IndustrialFrontier.Workbench.dll --frontier
```

The preview adds two finite markets, buy/sell orders, marginal bid/ask prices,
cargo capacity, station budgets, four-tick simulated travel and recurring demand.
Try this complete route:

```text
markets
quote buy 20
buy 20
travel foundry
quote sell 20
sell 20
receipts
save frontier route.json
load frontier route.json
quit
```

The player starts with 1,000 credits and space for 100 units. Quarry has surplus;
Foundry has greater demand. Money/materials transfer rather than appearing from
nothing; consumption is an explicit sink. Supply and budgets can run out. There
is no mining/replenishment or native trading bridge yet. See the source repository's
docs/mechanics/MKT-PREVIEW.md for exact rules and limitations.

`buy <units> [command-guid]` and `sell <units> [command-guid]` support replaying a
specific intent after save/reload without repeating its transfer. The same ID
cannot be reused for a different side/station/quantity. The preview has a separate
versioned format and does not silently migrate or reinterpret legacy R00 saves.
Its world GUID is a simulation fixture, not a verified retail world identity.

## Legacy R00 workbench remains available

```sh
dotnet IndustrialFrontier.Workbench.dll --demo
dotnet IndustrialFrontier.Workbench.dll
```

Legacy commands remain `status`, `sell <units>`, `advance <ticks>`, `save <path>`,
`load <path>` and `quit`. Selling 10 and advancing 10 produces tick 10, cargo 90,
player credits 100, station stock 60, station credits 9,900 and quote 16.67.

In either mode, paths containing spaces are the entire argument; do not put quote
characters around them inside the CLI. Use new practice filenames: save replaces
an existing file. Neither mode loads or modifies a native SE2 save.

## Automated verification of downloaded bytes

With PowerShell 7 and .NET 10:

```powershell
pwsh -NoProfile -File ./Verify-Workbench.ps1 -ArtifactDir .
pwsh -NoProfile -File ./Verify-FrontierWorkbench.ps1 -ArtifactDir .
```

The first verifier preserves the legacy regression suite. The second executes the
profitable route, finite-money conservation, same-station round-trip loss, invalid
orders, real disk replay in another process, malformed/partial/future/cross-world
load rejection without live-state loss, and clean EOF. Both use private temporary
files and subprocess timeouts; they do not touch existing saves or the game.

build-info.json records the run, platform and checked-out SHA, which can be the
PR's temporary merge revision rather than its branch head. Pass -ExpectedCommit
<full-sha> to Verify-Workbench.ps1 to check that metadata. Provenance is not a
signature or authenticity guarantee. Download only from a trusted run.

Hosted consumers download the same-run artifact on fresh Windows/Linux runners
without source checkout, restore or rebuild. They use SDK-equipped runners, not
clean runtime-only machines. These checks do not establish native permissions,
retail ABI, physical cargo reconciliation or an in-game R01 release.

For local source testing, scripts/Test-Headless.ps1 -Publish runs both demos.
The source verifiers accept -ArtifactDir artifacts/workbench; ExpectedCommit needs
the CI-generated metadata. Start project resumption at AGENTS.md and docs/STATUS.md,
then refresh the active PRs; native validation is documented separately.
