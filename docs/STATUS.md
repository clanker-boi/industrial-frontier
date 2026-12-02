# Industrial Frontier - cloud progress checkpoint

December 2, 2026. Read current PR heads and exact-SHA Actions results before acting.
This checkpoint is on PR #20 / chatgpt/r01-recovery-model until merged. The user
has NO device-testing window; no new PC execution request was issued.

## Start here and ownership

Read AGENTS.md, DESIGN.md and ARCHITECTURE.md. The later user decision recorded
in PR #19's AGENTS/WORKFLOW/DEVICE-WINDOWS supersedes old single-question task
wording: cloud implementation proceeds in coherent bundles, native validation
is grouped. ChatGPT owns code, tests, review, integration and CI diagnosis. PC
agents only supply installed-game facts and execute reviewed native candidates.

All cloud writes use 2clanker2furious, NEVER SensorOps. Preserve concurrent local
branches and dirty worktrees; do not reset, force-push or disturb a running game.
No licensed binaries, raw decompilation, private paths/saves or raw logs in GitHub.
No self-hosted gaming-PC runner. No native inventory mutation is enabled.

## Changes in this session

- Verified the delayed hosted checks rather than repeating old pending claims.
- Merged #18's two-market headless preview into main at
  **c61ae21bde71abc69a586292c00309b4883c093b**, after all four jobs passed for its
  exact head 76b44fcc in run **46929049978**. Its independent post-merge run is
  separate evidence; check live status. Main now has --frontier gameplay.
- Verified #19's interrupted-batch code/docs head 2816be90 push run
  **46932160650** completed successfully. Native batch execution remains unrun.
- Verified #20's original protocol-model head 61cd55a run **46933906034**:
  all four jobs passed (Windows/Linux builds and downloaded legacy/frontier
  execution). That old pass is NOT evidence for the new I/O implementation.
- Extended #20 at executable source **9492d134c99a904ff34e2a841287f0770ea1b849**
  with a disk-backed recovery lab, strict single-file ledger/journal checkpoints,
  cooperative writer lease and revision guard, fake separately persisted inventory
  witnesses, actual-source disk tests, and a downloaded-DLL 16-case abrupt-process-
  exit matrix. This checkpoint adds two further guard tests plus documentation;
  inspect its own run. New source execution is pending at this checkpoint.
- Created separate cloud branch **chatgpt/r00-save-guards / PR #21** on #16,
  initial source eba1440 and current source **1a81dc468e4737253a6a5883c0e0fd7dbf4f4b85**.
  It implements source-run acceptance sealing, source/game/report/save hashes,
  bounded link-rejecting file copies, unknown-position refusal and fully contained
  asynchronous save completion. Tests compile actual DisposableSave against
  original doubles and exercise synthetic evidence/copy fixtures in PS7/PS5.1.
  Exact-head CI is pending; no new retail build/test claimed. #16 was NOT overwritten.

## Where work lives

| PR | Purpose and boundary |
| --- | --- |
| #16 / dev/r00-dev002a-save-identity | Local save/reload evidence at 9dd55ba; head 0ce3125 retained. Historical fixed-fixture correspondence, not durable identity/ownership. |
| #17 / chatgpt/r00-lm002-targeted-read | Targeted-read repair and observed production-completion gate; hosted passed at 416b354 / 82d44f5, exact retail result still pending. |
| #18 | Merged two-market SIMULATED buy/haul/sell loop; native market acceptance not closed. |
| #19 / chatgpt/device-window-batch | Resumable prepared device windows, including InProgress-before-execution and interruption refusal; 2816be90 push check now passed. Not merged or dispatched anew. |
| #20 / chatgpt/r01-recovery-model | This protocol model plus new file-backed recovery workbench, retargeted to main after #18. New I/O checks must pass before merge. |
| #21 / chatgpt/r00-save-guards | Cloud guard fixes stacked on #16; not yet combined with #17/#19. Do not merge separately over those repairs. |

## Recovery lab details

See docs/mechanics/RECOVERY-WORKBENCH.md for commands and failure semantics.
--recovery init/run/status uses a fresh disposable directory, real files and
separate workbench processes, but inventories remain fake. Two Pending-without-
witness interruptions MUST quarantine without payment/retry; other scripted
boundaries reconcile using persisted fake witnesses. The host checkpoint keeps
the ledger and Committed journal together. Old state, malformed documents and
wrong world/epoch are not silently repaired. Ledger consistency and a committed
fake-inventory rollback check prevent treating a receipt as proof of inventory.

The fake adapter's atomic mutation+witness capability is an assumption, NOT an
SE2 capability. File replacement/flush/lease is not power-loss, directory-fsync,
network-filesystem or hostile-local-user certification. No native permission or
write path is inferred. Core remains free of I/O and engine dependencies.

## Native save guard details

#21 fixes the source acceptance gap: driver success alone is insufficient. Only
a completely accepted, clean, isolated run can produce accepted-save.json. It
binds source/build, controller/cycle/driver reports and actual save file hashes.
LoadSave rechecks all of them and copies only the validated physical file tree.
Old unsealed runs remain historical evidence, not reusable fixtures. Hashes are
consistency checks, not authentication against a malicious local user.

Save continuation tests include delayed failures in the existence query, queue/
awaiter boundary exceptions and duplicate delivery. Equal unknown/unplaced
positions cannot count as persistence. These fixes change source and still need
exact retail compilation when the larger candidate is eventually frozen.

## Immediate next cloud task

Inspect the current #20 and #21 runs, fix failures here, then finish their reviews.
After green cloud checks, integrate the headless lane independently. Reconcile
#16+#21 with #17+#19 on a separate candidate branch, preserve both histories, and
add guarded save/reload cases to the batch only after hosted regressions. This
reconciliation is NOT completed by the existence of #21. No small PC follow-up
is needed; leave native mutation off and retain the next grouped device packet.

The prior LM-002 refusal remains a failure, not a pending run or a success:
7ce4fcd compiled/default-off passed but the second read hit a budget and the
production probe had not scheduled. DEV-001 is complete from prior local evidence;
DEV-002/R00 and physical R01 remain incomplete. New runtime claims require new
observations. The chat sandbox has no dotnet/pwsh; executable evidence comes
from inspected Actions, not invented local execution.

Before ending a session, refresh this checkpoint and the PRs with exact tested
heads, any failures, unrun checks and one next task. Git history preserves the
older checkpoint. No work continues automatically after a chat response.
