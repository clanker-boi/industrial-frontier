# Industrial Frontier - parallel gameplay checkpoint

December 2, 2026. This is PR #18 / chatgpt/r01-two-market-preview, not main.
Refresh current heads and exact-SHA CI. Main last observed at
20c0e0e24d1799bb83ec50d5b30789eadb00e38e; no new PR was merged this session.

## Updated user direction

PC testing windows are scarce: do larger coherent implementation bundles and
batch installed-game questions instead of one small handoff per change. Keep
focused commits, but let cloud gameplay implementation and tests advance without
waiting on each native probe. Cloud owns implementation/review/CI; PC agents only
supply bounded installed facts, retail compilation and prepared runtime results.
Cloud publisher remains 2clanker2furious, NEVER SensorOps. Preserve local work.

The full cross-lane policy, updated AGENTS/WORKFLOW, device runner and combined
checkpoint are in [PR #19](https://github.com/clanker-boi/industrial-frontier/pull/19)
on chatgpt/device-window-batch, including docs/development/DEVICE-WINDOWS.md.
That branch is stacked on #17. Do not assume those files have merged into main.
This supersedes the older single-question handoff wording in this branch's base.

## Implemented in this gameplay lane

Complete executable source: 1c4d75fe91de0e1bb591fa48d9749db573cae49d.
Later commits add mechanic/package instructions and this checkpoint only.

- FrontierMarket: two finite stations, buying and selling, cargo/credit capacity,
  four-tick simulated travel, stock-dependent marginal bid/ask pricing, explicit
  consumption sink, authoritative-domain validation and immutable transitions
  in the sense that methods do not mutate their input state.
- Command receipts bind world/station/side/quantity; replay after travel/reload
  returns the original receipt, not another transfer. Conflicting command IDs,
  wrong worlds, stock/fund/capacity failures and overflow reject before changes.
  A full receipt journal refuses new trades rather than evicting replay protection.
- FrontierSaveCodec: separate kind/version envelope, required fields, duplicate
  JSON/unknown fields/enum/invalid state/cross-world refusal. Legacy R00 codec
  and CLI remain. Preview files are not native saves or signed/trusted data.
- --frontier and --frontier-demo: interactive buy -> haul -> sell -> inspect
  demand -> save/reload loop. Read docs/mechanics/MKT-PREVIEW.md for commands.
- Domain regression cases, seeded 600-step simulation and a new downloaded-package
  verifier for actual CLI routes, disk/process replay and invalid-load preservation.
  Both demos and both verifiers are wired into the Windows/Linux Actions pipeline.

Everything above is SIMULATED. There is no physical trade, native world binding,
permission implementation, write-ahead journal or cross-system atomic recovery.
Station supply/budgets can exhaust; no mining or infinite replenishment is hidden.
Arrays are public model data, not an untrusted-client security boundary.

## Existing native work continues separately

| PR | State at this checkpoint |
| --- | --- |
| #16 | Saved-world probe at 0ce3125, draft. Reports correspondence after real save/reload/second process at 9dd55ba. Cloud review must harden copy/evidence/continuation guards before integration. |
| #17 | Targeted-read repair, code 416b354 and docs 82d44f5. All four jobs passed at both recorded heads; code run 46915234983 passed 25 core + 62 contract tests. Exact retail repair result remains pending. |
| #18 | This independent market preview; not gated on native acceptance for implementation, but must pass its own hosted tests before merging. |
| #19 | Batch orchestration, code aa04ae10c041f151d866bf0af0245c79edc54b2e; docs checkpoint a2d8426c99ad83124e871f0525cd3a5af450dc42. Synthetic tests written; hosted/native execution not yet observed. |

Prior source checkpoints and actual historical evidence remain in Git history
and docs/history on the integration branches. Never assign old green runs to new
code. DEV-001 is complete from prior local evidence. LM-002 at 7ce4fcd passed
retail compile/default-off but failed the second known-target inspection with a
budget refusal; see issue #2 comment 7346377168. #17 addresses that report, not a
newly observed success. DEV-002/R00 and physical R01 remain incomplete.

## Current verification blocker - no new pass claimed

No Actions runs/checks were observed for this new lane at the checked heads.
PR #18 was closed/reopened once to retry an event and remains open. GitHub's
[official status feed](https://www.githubstatus.com/api/v2/summary.json) reported
an Actions/Webhooks incident on December 2 at 16:26 UTC, Actions partial outage
at 16:34 UTC, and delayed workflow processing. This is consistent with the missing
runs, not proof of a particular repository-specific failure.

The sandbox has no dotnet/pwsh, and DNS resolution for GitHub/Microsoft SDK hosts
failed. New tests were implemented but NOT executed here. #18 and #19 remain draft;
no verified artifact or native batch is claimed. Do not ask the PC agent to run
ordinary simulation tests or debug CI in compensation for a hosted outage.

## Next cloud task / grouped device target

Check exact-head CI, fix any failures here, then verify the actual downloaded
frontier mode. Finish #16 review and reconcile #17 into one native candidate.
Prepare physical transaction intent/reconciliation and failure-injection tests
against a fake adapter in parallel. Use a deliberately scoped verified single-
player host profile first; unsupported contexts must remain disabled rather than
assuming multiplayer authority or blocking unrelated simulation work.

The next device request should gather compatibility, opt-in/read behavior,
save/restoration (after cloud guard fixes), and the five bounded bridge-signature
questions together. Physical mutation stays off until permission/quantity/restore
requirements are supported. Do not launch the new batch before its own hosted
checks and candidate review. An existing LM-002R run in flight should be preserved,
not restarted merely because the delivery plan changed.

Keep notes and PRs updated before stopping. The temporary chat is not persistent
project memory, and work does not continue automatically after a response.
