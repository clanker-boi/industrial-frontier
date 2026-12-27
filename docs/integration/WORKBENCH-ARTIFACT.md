# Try the downloadable workbench

This is a standalone headless workbench. All cargo, travel, mining, ownership and
credits in these modes are SIMULATED. It is not an SE2 plugin: do not copy it or
contract-test binaries into the game. No retail install or game DLLs are required.

## Choose a verified build

On the repository Actions page choose a successful Build and test run. Download
workbench-windows-latest or workbench-ubuntu-latest for your OS. Both build and
Verify downloaded workbench jobs must pass: artifacts can exist on failed runs.
Artifacts expire after 14 days. A new PR is not a verified build until its checks pass.

Extract the entire ZIP to a new directory. With .NET 10 runtime or SDK installed,
keep the DLLs, .deps.json and .runtimeconfig.json together.

## Play First Claim

```sh
dotnet IndustrialFrontier.Workbench.dll --claims-demo
dotnet IndustrialFrontier.Workbench.dll --claims
```

Survey a richer finite deposit and choose early ownership, paid access after a
funded rival wins, or the slower safe alternative. Mine, haul and sell through the
two markets. Every successful action advances the common simulation clock; queries,
rejected commands and identical replay do not. There is no offline progression.

```text
buy 10
travel ridge
survey
claim
wait 5
mine 20
travel foundry
sell 20
receipts
save my first claim.json
quit
```

A late peaceful path uses `wait 13`, `travel ridge`, `survey`, `access`, `mine 20`,
`travel foundry`, `sell 20`. Safe Field remains public: `travel safe`, `mine 20`.
Use `sites` for progress, costs, rates and travel times; `markets` for current prices.
All gameplay commands accept an optional GUID; `replay <guid>` reuses a receipt
without spending or advancing time. Save/load retains the rival and access state.
Full mechanic: docs/mechanics/TERR-001-PREVIEW.md in the source repository.

## Station exchange (headless model of R01)

```sh
dotnet IndustrialFrontier.Workbench.dll --exchange-demo
dotnet IndustrialFrontier.Workbench.dll --exchange
```

Runs R01's engine-free station exchange end to end against FAKE port
containers: `StationExchange` orders, the `MarketBoard` read model, `ReceiptText`
lines and the `EconomyClock`. Credits are simulated. Each order follows the
ADR-008 shape on fakes, admitted in ADR-010 order: replay or conflict from the
journal first, then the revision check for a new order, port read, settle, trial
encode of the Applied and Uncertain outcomes, one port effect, a second read, an
exact-delta check, then publish into the receipt ring (the newest 1,024, as in
ledger schema v3). `deposit` and `withdraw` stand in for vanilla moves
between your ship hold and a port. `wait <seconds>` advances simulation time;
one economy tick is due per 60 s, at most 10 per call.

```text
board
buy quarry 20
withdraw quarry 20
wait 240
deposit foundry 20
quote sell foundry 20
sell foundry 20
receipts
save my exchange.json
quit
```

Orders take `limit=<cr>` (defaults to the current quote) and
`expect=<port units>` (defaults to the port's current count). Order IDs follow
ADR-010: each is bound to the ledger revision the order is made against, as 16
hex digits of the revision followed by a non-zero nonce. `rev=<revision>`
(default: the current one) makes the order against another revision, which is
refused as Stale, or, for an old revision, as BeyondJournal once its receipts may
have left the ring. `nonce=<hex>` (exactly 16 hex digits, default random) fixes
the ID for scripts. `id=<guid>` resends an exact ID instead of minting one, and is refused
unless it is bound to `rev=`. There is no free-form order GUID any more.
`replay <guid>` (or a unique prefix of the nonce, 4 to 16 hex digits, such as
the 8-digit short ID a receipt shows) resubmits a retained order unchanged at any
later revision and changes nothing. `fault conveyor <units>` or
`fault drop` races the next port effect: the order becomes Uncertain and the
exchange quarantines, as ADR-008 requires. The save kind is separate (version
2; version 1 saves from before ADR-010 are refused); it is not a world ledger and
not an SE2 save. See docs/releases/R01.md, task E7.

## Existing modes

```sh
dotnet IndustrialFrontier.Workbench.dll --demo
dotnet IndustrialFrontier.Workbench.dll
dotnet IndustrialFrontier.Workbench.dll --frontier-demo
dotnet IndustrialFrontier.Workbench.dll --frontier
```

Without a mode, legacy commands are status, sell, advance, save, load and quit.
The --frontier mode is the earlier two-market buy/haul/sell preview, with marginal
bid/ask prices, finite stock/budgets and recurring consumption. Its simple route is
`buy 20`, `travel foundry`, `sell 20`. It does not include claim-mode mining.
The modes have separate save kinds; no implicit schema migration is performed.

The recovery lab uses a NEW disposable directory, simulated inventory files and
an interrupted transaction. It deliberately stops rather than repeating an unknown
effect when durable fake evidence is absent.

```sh
dotnet IndustrialFrontier.Workbench.dll --recovery init "new recovery lab" buy
dotnet IndustrialFrontier.Workbench.dll --recovery run "new recovery lab" --crash-at AfterSourceEffect
dotnet IndustrialFrontier.Workbench.dll --recovery status "new recovery lab"
dotnet IndustrialFrontier.Workbench.dll --recovery run "new recovery lab"
```

The deliberate crash-at command exits with code 75. See docs/mechanics/RECOVERY-WORKBENCH.md
and docs/development/RECOVERY-PUBLICATION.md for all cuts and filesystem limits.
The simulated adapter's atomic inventory+witness operation is not a retail capability.

Inside interactive modes paths with spaces are the entire argument; do not add
quote characters. Save replaces the selected file. Use new practice paths. None
of the workbench modes loads or changes a native SE2 save.

## Verify the downloaded bytes

With PowerShell 7 and .NET 10:

```powershell
pwsh -NoProfile -File ./Verify-Workbench.ps1 -ArtifactDir .
pwsh -NoProfile -File ./Verify-FrontierWorkbench.ps1 -ArtifactDir .
pwsh -NoProfile -File ./Verify-RecoveryWorkbench.ps1 -ArtifactDir .
pwsh -NoProfile -File ./Verify-ClaimWorkbench.ps1 -ArtifactDir .
pwsh -NoProfile -File ./Verify-ExchangeWorkbench.ps1 -ArtifactDir .
```

These five verifiers cover legacy regressions, two-market routes, sixteen abrupt
buy/sell exits with fresh-process recovery, all three claim routes with rival
progress, finite extraction, disk/process replay and rejected loads, and the
station exchange: port buy, haul and sell with exact deltas and conservation,
replay, refusals, an Uncertain quarantine, clock catch-up and rollback. Private temp
files and bounded subprocess waits are used; no existing saves or game are touched.

build-info.json records the run/platform/checkout SHA (possibly the PR merge SHA).
Verify-Workbench accepts -ExpectedCommit <full-sha>. Metadata is not a signature.
Download only from a trusted run. Hosted consumers use fresh SDK-equipped Windows/
Linux runners without source checkout/rebuild, not bare runtime-only machines.
These checks do not certify retail ABI, physical transfers, authority or native R02.

For source testing, scripts/Test-Headless.ps1 -Publish runs the legacy, market,
claim and exchange demos. Tests/scripts suites remain listed in AGENTS.md. Start resumption at
AGENTS.md -> docs/STATUS.md; native tests and metadata reports are separate.
