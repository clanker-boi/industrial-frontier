# Industrial Frontier - resume here

Last checkpoint: 2026-12-01 America/New_York (2026-12-02 UTC).
This is a working checkpoint, not a substitute for current GitHub evidence.
Update it at meaningful milestones and before ending a development session.

## Project and working agreements

- Target: Space Engineers 2. DESIGN.md is the product contract; ARCHITECTURE.md defines boundaries.
- Build small, independently demonstrable increments. Current release is R00 integration workbench, not an in-game trading release.
- Use GitHub-hosted Windows/Linux CI. Local Codex on the owner's Windows PC handles installed-game investigation and on-demand playtests. Do not register that PC as a public-repository self-hosted runner.
- This ChatGPT conversation is temporary: preserve decisions, current branches, actual test evidence, blockers and next actions in this repository, not only in chat.
- ChatGPT's authorized GitHub identity is `2clanker2furious`, a collaborator on `clanker-boi/industrial-frontier`. Never use `pgardner-sensorops` or another SensorOps identity for this project. Recheck authentication before writes; commit attribution and authenticated publisher both matter. Local Codex may use the explicitly authorized project-owner identity, not a work account.
- Do not upload game assemblies, raw decompilation, credentials, personal saves, private paths or raw game logs. Publish reviewed, sanitized evidence only.

## Where to look first

1. Read AGENTS.md and this file.
2. Check current branches, open PRs, recent commits, issues #1-#3 and #9, and Actions jobs for the exact relevant SHA. A successful old main run does not validate a new branch.
3. Read docs/integration/VALIDATION.md for local findings and the exact next manual playtest; docs/integration/SE2.md for build/integration; docs/integration/HOSTED-CI.md for what hosted tests do and do not prove.
4. Read docs/releases/R00.md for acceptance gates. Use DESIGN.md and ARCHITECTURE.md when making design or boundary changes.
5. Inspect the working tree before pulling or switching branches. Coordinate through PRs; never reset, force-push or overwrite another agent's uncommitted work.

## Current branches and division of work

| Branch / PR | Last inspected revision | Scope / owner |
| --- | --- | --- |
| main | 2c39d56ce115eefe45d85fa6ac337b4fcc472727 | Headless core/workbench and experimental lifecycle source |
| dev/r00-environment-validation / [PR #10](https://github.com/clanker-boi/industrial-frontier/pull/10) | 05e2296eaaf0ae242a6f3da981bcf9e3dcffa683 | Local Codex: environment discovery, staging, diagnostics, script checks, retail validation |
| chatgpt/r00-artifact-verification | Based on the above Codex revision; see git log for current head | ChatGPT: durable handoff plus downloaded-artifact regression testing; separate follow-up to #10 |

The ChatGPT branch is intentionally based on the Codex branch, not a replacement for it. Its PR should target `dev/r00-environment-validation` while #10 is open. After #10 merges, re-evaluate/retarget against main and preserve intervening work. Do not assume either branch has been merged.

## Evidence established so far

- [Baseline Actions run 46783483780](https://github.com/clanker-boi/industrial-frontier/actions/runs/46783483780) completed successfully at main 2c39d56: Windows/Linux builds, 10 core tests, 6 lifecycle source-contract tests, demo, workbench publish and artifact uploads.
- Contract tests compile the actual lifecycle source against test doubles. They do not validate retail assembly signatures, loader behavior, engine synchronization, inventory authority or gameplay.
- Codex's PR #10 reports downloading/running the existing Windows workbench artifact and passing synthetic PowerShell 5.1 script fixtures locally. These are reported local results, not tests executed by this ChatGPT session.
- The latest recorded local investigation found SE2 absent from registered Steam libraries; Codex reports the retail game downloading. Refresh that evidence rather than assuming installation is now complete.
- No verified retail compile/load/reload/clean-exit evidence has been found for DEV-001. Issues #1-#3 remain incomplete. No inventory mutation is enabled. R00 remains incomplete; R01 is not playable in SE2.

## Work in progress at this checkpoint

Implemented in this session:
- Rechecked GitHub authentication as 2clanker2furious and confirmed repository push permission.
- Reviewed the handoff, canonical design/architecture, current main/CI and newly pushed Codex branch/PR.
- Created a separate follow-up branch and committed this durable checkpoint.

Next implementation (not yet implemented or verified at this checkpoint):
- Add a fresh-runner job that downloads the workbench artifact from the same workflow run and executes it without source checkout or rebuild.
- Exercise interactive commands against the published DLL: finite sales, invalid inputs/budgets, real disk save/load and rejection of malformed or unsupported saves without state loss.
- Keep existing Codex headless/script checks, Windows/Linux coverage, read-only workflow permissions and proprietary-binary exclusions.
- Record exact CI results and update this checkpoint and the PR; never label a pending check as passed.

## Immediate continuation steps

1. Inspect PR #10's latest diff/CI; do not duplicate Codex's integration scripts or AGENTS.md.
2. Extend AGENTS.md with this resume entry point and account-isolation rule.
3. Implement and test the downloaded-artifact regression slice on the ChatGPT branch. Publish a focused PR into the Codex branch; record CI and any remaining blockers here.
4. Let local Codex finish DEV-001 against the installed game and attach sanitized evidence to issue #1. Its current procedure is in docs/integration/VALIDATION.md. Do not claim this chat can control the local Codex process or the user's PC.
5. Only after DEV-001 passes, proceed to DEV-002a read-only inspection with verified server-scene synchronization. Authority, reversible mutation, world binding and recovery remain separate gates before the first physical trade.

## Session closeout rule

Before stopping, replace the in-progress section with what actually shipped, PR/commit links, exact tests run/results, what was not run, any unresolved failures, and one concrete next task. Keep enough context that a new chat or local agent can resume without this conversation. No work continues automatically after a chat response.
