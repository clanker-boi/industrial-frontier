# Industrial Frontier - save guard checkpoint

December 2, 2026. This is PR #21 / chatgpt/r00-save-guards, based on PR #16.
Refresh all live heads/CI before acting. The user has NO device-testing window.
No native launch or new PC assignment is requested by this work.

## What changed here

Initial guard source eba1440a6a75cb2157198815525d6757767495e8;
current executable source **1a81dc468e4737253a6a5883c0e0fd7dbf4f4b85**.
This checkpoint changes documentation/agent guidance only.

- LoadSave no longer trusts the driver flag alone. Reuse requires complete build,
  driver, controller and cycle acceptance, a seal written after the original
  launcher acceptance predicate, exact source/game identity and unchanged hashes.
- Save-tree scanning/copying rejects links, bounds entries/files/bytes and checks
  source and destination hashes. It does not recursively traverse unchecked data.
  Old unsealed runs are historical evidence, not reusable new fixtures.
- The entire asynchronous save continuation is caught, including existence-query
  failures after deferred save completion. Exactly-once terminal delivery and
  observer exception containment are tested using actual DisposableSave source.
- Equal unknown/unplaced/malformed positions, missing definitions and invalid
  quantities cannot count as successful positional persistence evidence. Runtime
  handles never decide identity; inspected surfaces are not a whole-engine proof.
- Original save/task test doubles, continuation/invalid-evidence regressions and
  PS7 Windows/Linux + PS5.1 synthetic file/evidence/copy tests are wired to Actions.

Read docs/integration/DISPOSABLE-SAVE-GUARDS.md for the exact contract and limits.
No new retail APIs were assumed. These tests are not game compatibility evidence.
The file seal is not cryptographic authentication, and path checks do not defend
against a hostile local account racing paths/hard links. No native mutation enabled.

## Verification at this checkpoint

New #21 workflow runs were not visible at the checked head. Do not claim the
new C#/PowerShell checks passed. Branch pushes explicitly trigger the guard suite;
PR events retain the original full four-job headless/artifact workflow. Inspect
both before integrating and fix failures here, not on the gaming PC.

The chat sandbox has no dotnet or pwsh and could not resolve download hosts;
no local compilation or PowerShell execution is claimed. GitHub Actions is the
executable verification path. Earlier source passes do not validate these edits.

## Other lanes and observed progress

| Lane | Latest relevant state |
| --- | --- |
| main | **c61ae21bde71abc69a586292c00309b4883c093b**, #18 merged after all four jobs passed at 76b44fcc in **46929049978**. Post-merge push evidence is separate. |
| #16 local save probe | Head **0ce3125f4094caa00bd72659e42a5381fed5cf8b**, preserved without writes. Local fixed-fixture save/reload/second-process report at 9dd55ba remains historical, not validation of #21. |
| #17 native read repair | Code416b354/docs82d44f5, hosted checks passed previously; exact retail repair result pending. |
| #19 device runner | Head2816be90, **push run46932160650 completed successfully** this session. Interrupted-case resume guard is hosted-tested, but native execution remains unrun. |
| #20 recovery | Earlier model61cd55a passed all four jobs in **46933906034**. New disk-backed --recovery lab at9492d134; latest tests/docs head **cd130d8c64087dc6d1b5c0f7e2eaecdb8a95a009**. New exact-head execution not yet verified. |
| #21 | This cloud-owned follow-up. Not merged, and not yet reconciled with #17/#19. |

The source branches for local agents remain untouched. All cloud commits use
2clanker2furious, never SensorOps. Updated larger-batch ownership is in AGENTS.

## Next cloud task

Inspect and fix #21's exact-head hosted tests, then reconcile #16+#21 with
#17+#19 on a separate candidate preserving their histories. Add reviewed
save/reload and second-process cases to one dependency-aware device batch.
That reconciliation is NOT complete merely because the guard fixes exist.
No new small device request is needed. Independent workbench development and
#20's file/process interruption verification continue without the game.

LM-002 at7ce4fcd is still the recorded failed two-load read (compile/default-off
passed). #17's targeted read and production-completion repair is not superseded
by the older successful save report. Ownership, moving/replaced-grid identity,
multiplayer/dedicated support and reversible inventory mutation remain unverified.
DEV-002/R00 and physical R01 remain incomplete. Keep these limits visible.

Before ending future sessions, refresh this checkpoint with actual tests, exact
commits and the next task. The original local evidence remains in Git history
and PR #16. Work does not continue automatically after a chat response.
