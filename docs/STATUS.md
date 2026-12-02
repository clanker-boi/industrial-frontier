# Industrial Frontier - current delivery checkpoint

December 2, 2026. This is PR #19 / chatgpt/device-window-batch, stacked on #17.
Refresh exact branch heads, PRs and CI before acting. Main was last observed at
20c0e0e24d1799bb83ec50d5b30789eadb00e38e; no source was merged this session.

## Current user constraint

There is NO device-testing window. Continue cloud implementation, review and tests.
Do not ask the PC agent to cover a hosted outage or execute a new local packet.
Use larger coherent implementation bundles and one frozen multi-case candidate
when the user has a window. The five bridge-fact topics and existing profile are
in docs/development/DEVICE-WINDOWS.md. An interrupted batch now follows
[BATCH-RECOVERY.md](development/BATCH-RECOVERY.md), superseding older resume notes.

ChatGPT owns implementation, CI, review, coordination and integration. PC agents
only provide installed-game facts and prepared execution evidence. Publisher and
commit attribution: 2clanker2furious, NEVER SensorOps. Preserve active work; no
force push/reset, personal-PC Actions runner, game DLLs, raw logs/decompilation,
private paths or personal saves in GitHub. Do not disturb an existing game.

## Current source and outstanding verification

| PR | Current meaningful revision / scope | Verification boundary |
| --- | --- | --- |
| #16 | 0ce3125: saved-world probe | Reported local evidence preserved; copy/evidence/continuation guard fixes still cloud-owned |
| #17 | 416b354 code / 82d44f5 docs: targeted inspection repair | Historical hosted runs passed; exact retail result pending |
| #18 | 76b44fcc8e0403655ce4f21bf5021fb32b8d8d81: two-market preview | Implemented, no visible hosted run at this session's entry |
| #19 | **742b797067fbbb676ddd66c47c99d2acbdeb0876**: in-flight checkpoint and resume repair | Synthetic tests updated, NOT executed here |
| #20 | **61cd55a122f5b1922e5a19255e53a4dcb9af28e4**: transaction recovery model, stacked on #18 | Model + serializer + fake-host restart tests; NOT a native bridge or verified test pass |

## Source completed here

#19 review found that a case could run without a prior InProgress record, and an
early checkpoint during resume could discard later completed outcomes. The new
scheduler records intent before execution, propagates checkpoint-write failures,
blocks automatic retries of interrupted cases, retains the full evidence set,
and validates passed dependencies and safety flags. Original ordinary-failure
continuation and source/game fingerprint checks remain. Cases still compile and
launch separately; no compile-once or shared-game-session optimization is claimed.

#20 models a complete buy/sell transfer using #18's real market proposal: debit
source, credit destination, then commit payment/receipt. Pending phases require
write-ahead persistence by a future host. Recovery uses exact durable operation
records, never numeric quantity comparisons. Unknown outcomes quarantine, known
unchanged source rejection cancels, and a destination rejection after debit does
not invent a refund. Final commit rejects ledger drift and replay does not pay
again. Its strict journal codec and tests cover eight restart boundaries for each
trade side, missing/contradictory evidence, changed revisions and saved-state errors.
Read #20's docs/mechanics/TRADE-RECOVERY-MODEL.md and STATUS.md for details.

No native authorization, durable host journal, exclusive reservation service,
real inventory adapter or world/save hook was added. The fake port's CAS revisions
and durable witnesses are explicit assumptions, not known SE2 APIs. Existing
workbench/native behavior is unchanged by the recovery model.

## CI and real-game status

The sandbox was rechecked: no dotnet/pwsh executable and direct GitHub DNS does
not resolve. No C# or PowerShell execution was performed here. #18/#19 still had
zero visible Actions runs on entry; the retrieved official GitHub feed continued
to report the December 2 Actions/Webhooks incident (latest feed update 16:34 UTC).
Do not relabel old #17 green checks as coverage of new #18/#19/#20 code. Keep the
new work draft until exact-head CI and both downloaded-workbench verifiers pass.

DEV-001 is complete from earlier local evidence. LM-002 at 7ce4fcd passed compile
and default-off but failed the known-target reload with InspectionLimitExceeded
and no production schedule before transition. #17 is the source repair, not a
retail pass. #16 reports saved-fixture correspondence, not durable native identity,
ownership or authority. DEV-002/R00 and physical R01 remain incomplete.

## Next cloud tasks

Recheck exact-head hosted execution and fix failures here. Validate #18 gameplay,
#19 PowerShell policies and #20 recovery tests. Then finish #16 guard review and
combine #16/#17/#19 into one candidate. Develop host-owned durable storage and a
simulated interruption workbench after #20 tests pass. No device window is needed
for these tasks; unknown native writes remain disabled.

Prior combined checkpoint: docs/history/STATUS-before-inflight-guard.md. Keep
actual tested SHAs/results separate from intended outcomes. New source invalidates
old batch identity; never reset/alter a prior report to manufacture a resume.
Update this file and PRs before stopping. No background work after a response.
