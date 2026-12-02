# Industrial Frontier - post-EDGE-003 checkpoint

December 2, 2026. Refresh live branches/PRs and exact-SHA CI before acting. This
checkpoint is authored in PR #24 / chatgpt/post-edge-recovery; use main after it
merges. Temporary chat is not project memory. Start with AGENTS.md and this file.

## Accepted edge handoff and integration

The [aggregate report](https://github.com/clanker-boi/industrial-frontier/issues/2#issuecomment-7357809277)
reports **all seven EDGE-003 cases passed at clean 8a2f0deb910fb2b77b5d0fdac723580b0ec5f767**,
batch 21164a3409bb42a99d08b0f64c6070b1, game 4.0.0.3169 / Steam 26536832.
One compile and five isolated game cases validated default-off, targeted and
empty-world reads, disposable save/reload and copied-save process B. Full scoped
findings and the five API fact rows: [EDGE-003-RESULT.md](integration/EDGE-003-RESULT.md).

Two earlier 07c0602 preflights were blocked. The user authorized local corrections
in PR #23: full native-command output before checking exit, consistent live/JSON
assembly sorting and NullString for PowerShell File.Replace. These were reviewed;
**all four jobs passed at 8a2f0de in 46961865738**. PR #23 merged into #22 as
**ea491c7a552e885a177956a048f51fafcbeb3d46**, with no tree differences from the
executed source. Its four-job run **46971973459** also passed. PR #22 then merged
into main as **db0c72250d63893d3b0a49dcc4d3009440e78fa3**; its separate post-merge
push run **46972657359** completed successfully.

PRs #18/#20 headless gameplay/recovery were already integrated. Old #16/#17/#19/#21
are superseded component histories, not branches to merge again. Local branches
and all failed/successful evidence were preserved. **Do not repeat EDGE-003 or
its five answered fact rows merely for integration or Markdown updates.**

## New cloud work: PR #24

The edge agent separately reported two RecoveryLab File.Replace failures on its
PC. No HResult was supplied; antivirus/lock attribution is unproven. The new
workbench-only code **4b1cc6f948d33d9ef3e6ace311b113ffd5440152** adds bounded,
classified Windows file-publication retries with unchanged-byte checks. Unknown
or partial publication stops, staged evidence is retained, and no trade or native
inventory effect is retried. Read [publication policy](development/RECOVERY-PUBLICATION.md).

**All four jobs passed in 46973108823**: Windows/Linux build/test and all three
black-box workbench verifiers on fresh downloaded packages. The inspected Windows
log reports **135 core tests + 94 source-contract tests**, zero compiler warnings
or errors, all eight script suites on PS7 and PS5.1. Seventeen new cases include
an actual Windows sharing-handle test. PR merge checkout was
068292311aeb3b56f608caf9d2e28f4424c45a30. Following documentation has separate CI.

That is verified handling of the modeled/documented disk failures, not proof the
original PC issue has been reproduced or cured. Native source was not changed by
#24, so its headless fix does not invalidate the reported EDGE-003 game observations.
No new native run is requested. Check live PR state before saying #24 is merged.

## Important architecture consequence

The inspected native inventory surfaces did not provide a durable operation
witness or persistent revision matching our fake recovery port. Several nominal
validators were empty; the inspected transfer route did not enforce block access.
Plugin serializer/composition and command registration remain unknown. Do NOT
connect the simulated witness port directly to native Add/Remove/Transfer or
infer permission from the server scene thread.

[ADR-005](architecture/ADR-005-CHECKPOINT-COUPLING.md) selects the next investigation:
project-owned identity/accounts/receipts in the same native checkpoint as the
inventories, with verified command/save ordering and a trusted explicit permission
check. This is a design direction, NOT an implemented persistence hook or authority
layer. Save names/coordinate keys are not world/asset IDs. No native mutation enabled.

## Exact next tasks

Cloud: prepare the minimal project session-record and command-admission proof in
ADR-005. Reuse the returned API facts; implement marker/denial probes and original
doubles only against supported signatures, then freeze one grouped candidate.
Marker persistence and authorization checks need no inventory mutation. Unknown
registration must be established, not invented. Ordinary implementation/CI stays here.

Local metadata only: [BRIDGE-FACTS-004](development/BRIDGE-FACTS-004.md) requests
three remaining cache traces (serializer/snapshot registration, trusted command
entry, transfer/write synchronization), at most twelve focused types total. No game
launch, compile, new tools, source edit or mutation; no runtime window is needed.
Return one sanitized three-row report to issue #2, with UNKNOWN where appropriate.
This is not another request for the five answered rows or the seven runtime cases.

No executable EDGE-004 playtest is prepared or dispatched. The old EDGE-003 packet
is archived; development/EDGE-HANDOFF.md records completion and the metadata-only
follow-up. Pure mechanics/recovery work can continue independently. Preserve all
existing edge evidence and do not move an in-flight source pin.

## Standing rules and remaining gates

Cloud publisher/commit identity: **2clanker2furious**, never SensorOps. Preserve
checkouts; no reset/force-push, game interruption, persistent settings change or
personal-PC hosted runner. Never publish game DLLs, raw source/logs, personal paths
or saves. Local runtime work stays opt-in, private and disposable.

DEV-001 is complete; DEV-002a and fixed-fixture save subchecks have reported evidence.
DEV-002 safe mutation/authority, DEV-003 project/world persistence, R00 and native
R01 remain open. All earlier observations stay tied to their actual revisions.
The cloud sandbox has no dotnet/pwsh; executable results above are inspected
Actions, not claimed local compilation. Update this checkpoint and PRs before
ending a session. Work does not continue automatically after a response.
