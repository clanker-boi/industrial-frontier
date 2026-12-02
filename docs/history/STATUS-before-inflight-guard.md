# Industrial Frontier - batched delivery checkpoint

December 2, 2026. Read the current PR heads and CI before acting. This checkpoint
is on PR #19 / chatgpt/device-window-batch; main is still the earlier R00 baseline.
The repository is project memory; the temporary conversation is not.

## User direction - larger coherent swings

PC testing windows are scarce. Cloud should implement whole useful slices and
prepare one version-pinned device batch, not serialize all progress behind a
single probe per handoff. Focused commits remain desirable; device interruptions
should cover several independent acceptance questions. Read AGENTS.md,
docs/development/WORKFLOW.md and DEVICE-WINDOWS.md in that directory.

Cloud owns design, implementation, regression tests, CI diagnosis, review and
integration. Local agents only provide installed-API facts, retail compilation
and prepared runtime evidence. All cloud writes use 2clanker2furious, NEVER
SensorOps. Preserve local dirty trees/branches; no force-push/reset. No licensed
DLLs, raw decompilation, personal saves/paths or raw logs leave the PC. Do not
interrupt the user's game or configure a public-repository personal-PC runner.

## Active branches / exact code evidence

| Work | Last source inspected/published | State |
| --- | --- | --- |
| main | 20c0e0e24d1799bb83ec50d5b30789eadb00e38e | #10/#12/#13/#15 integrated; historical push run 46808566914 passed |
| #16 saved-world probe | 0ce3125f4094caa00bd72659e42a5381fed5cf8b | Local draft; cloud guard/reconciliation work remains; not in the new batch |
| #17 targeted-read repair | executable 416b35430ac76a8ba2597e585b991d01a413e5b4; docs head 82d44f521a1966d17bf8b1227b87d608cc7b9d6f | Draft; all four jobs passed in 46915234983 (25 core + 62 contracts); docs run 46916276879 also passed; exact retail result still pending |
| #18 two-market preview | code 1c4d75fe91de0e1bb591fa48d9749db573cae49d; following mechanic-doc commit 2021cab19e561ca2e06e637d28cfe8e42a18c5aa | Independent cloud gameplay branch chatgpt/r01-two-market-preview; source/test implementation committed, new CI execution not yet observed |
| #19 device-window runner | code/docs aa04ae10c041f151d866bf0af0245c79edc54b2e; this checkpoint follows | Stacked on #17, not main; batch code and synthetic tests committed, new CI execution not yet observed |

No new PR was merged during this work. Native #16/#17 do not gate pure gameplay
implementation in #18. #19 requires #17's production-completion accessor but does
not silently incorporate #16's save-writing harness. Refresh concurrent changes
before reconciliation; local branches were not overwritten.

## Completed source work: coherent market preview (#18)

Added a separate --frontier interactive mode and --frontier-demo. The player can
buy at Quarry Exchange, travel four simulation ticks, sell at Foundry Exchange,
inspect marginal bid/ask prices, finite funds/stock/capacity and recurring demand,
and save/reload receipts. Same-market immediate round trips lose to the spread;
split and batch order pricing use the same inventory-edge rule. Materials and
money transfer conservatively, with consumption recorded as an explicit sink.

Trade intents bind command ID, station, side, quantity and world. Replays return
the original receipt without applying again, even after travel/reload. Different
intent reuse, wrong-world requests, invalid quantities, insufficient funds/stock,
full receiving cargo and overflow reject before state changes. A bounded receipt
journal stops new trades instead of dropping replay protection.

A separate required-field JSON envelope rejects malformed/incomplete/future/
cross-world/duplicate-field/invalid-enum saves. The CLI validates before replacing
live state and writes through a temporary sibling. Legacy R00 CLI/schema remain.
This is not a native world ID, authentication or a cross-system recovery journal.

Added domain regression cases including a seeded 600-step simulation. CI scripts
now run the frontier demo and package a second black-box verifier, exercising the
actual downloaded CLI and cross-process disk replay/state preservation alongside
all legacy tests. These are implemented tests, NOT claimed passes in this session.
See docs/mechanics/MKT-PREVIEW.md on #18 for the complete mechanic contract.

## Completed source work: prepared device-window policy/runner (#19)

The default invocation of scripts/Test-DeviceWindow.ps1 is plan-only. -Run requires
Windows, an exact source SHA and a clean checkout. The current profile comprises
cached API type presence, retail compile, default-off behavior, the known-target
cycle and an independent opt-in empty-world cycle. No inventory/save writes.

A pure dependency scheduler records Passed/Failed/Blocked/Deferred/Aborted.
Classified ordinary failures skip only dependencies if safe cleanup is proven;
missing ownership/controller evidence, foreign/protected processes, forced stops,
timeouts and unknown exceptions abort globally. Existing games block runtime
cases, not offline type/build facts. Completed cases are checkpointed atomically.
Resume retains Passed/Failed results and can reconsider Blocked/Deferred work for
the same source/plan/game fingerprint. Inspect an interrupted in-flight case's
local controller evidence before resuming; completed-case checkpointing is not
an in-flight transaction journal.

Static review caught and corrected two resume defects before dispatch: volatile
capture timestamps must not enter the identity fingerprint, and an existing batch
directory must not go through a helper requiring a new staging directory. Added
synthetic tests for both, plus dependencies, continuation, safety stops, budgets,
resume, malformed plans and launcher parsing in Windows/Linux PowerShell shells.
The tests are wired into hosted CI but were not executed here.

Important limits: MaxMinutes is admission budgeting, not a strict whole-script
kill deadline; native cases keep their existing watchdogs. The current harness
still recompiles before each case and uses separate processes. Compile-once and
in-process scenario reuse are NOT implemented. Type presence is NOT an API
signature, permission check or proof of safety. DEVICE-WINDOWS also batches five
explicit signature/semantics questions for the thin native bridge.

## Verification blocker this session

New runs/checks were not observed for #18/#19 despite opening/updating PRs; #18
was closed/reopened once as an event retry and remains open. No test success is
inferred from that. The official GitHub status feed reported incident
121bhnw0ptrb, "Incident with Webhooks and Actions", starting December 2 at 16:26 UTC,
with Actions partial outage at 16:34 UTC and workflow delays under investigation.
Source: https://www.githubstatus.com/api/v2/summary.json (checked this session).
This aligns with the missing runs; it is not proof of every repository-specific cause.

The chat sandbox has no dotnet/pwsh executable and could not resolve GitHub or
Microsoft's SDK endpoint. No local compile or PowerShell execution is claimed.
DO NOT transfer this hosted-verification backlog to the PC agent or dispatch the
new runner as verified. Leave #18/#19 draft until exact-head hosted checks run
and any failures are fixed here. The previous green #17 checks do not cover them.

## Existing native evidence, not new passes

DEV-001 is complete from prior local lifecycle/menu/plain/plugin-only evidence.
LM-002 at clean 7ce4fcd: compile and default-off passed, known-key cycle failed on
second-load InspectionLimitExceeded; production had not scheduled before exit.
Issue #2 comment 7346377168 is the authoritative failed report. #17 implements
its targeted-read diagnostics and real production-completion gate; a new game
pass has not been observed here. #16 separately reports saved-world correspondence
at 9dd55ba, but source-copy/acceptance/continuation guards remain under review.
Nothing authorizes mutation or proves ownership/multiplayer/durable entity IDs.
R00 and physical R01 remain incomplete; --frontier is a headless preview only.

## Next cloud task and next device request

1. Check #18/#19 exact-head CI when available; fix all build/script/regression
   failures here. Verify the packaged frontier loop, not just source compilation.
2. Finish #16 guard review and reconcile with #17; add its safe save/reload/second-
   process cases to the batch only after review and hosted regressions.
3. Prepare world-scoped physical transaction intent/reconciliation against a fake
   port, denial/duplicate/capacity/partial-failure tests and the minimal bridge UI
   here. Do not wait for each device observation to implement unrelated parts.
4. Freeze ONE candidate for the next PC window, grouping compatible read-only,
   save/restoration and bridge capability observations. Keep unverified writes off.
   DEVICE-WINDOWS specifies the initial implemented profile and the broader target.

If an already dispatched LM-002R run is in flight, preserve its report; do not
restart it merely because a new batching plan exists. The new profile is not yet
a verified replacement. Posting a plan does not imply a local agent is running it.
Update this file and PRs at each session close. No background work after a response.
