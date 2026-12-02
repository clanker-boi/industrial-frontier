# Industrial Frontier - current checkpoint

Checkpoint: December 1, 2026 America/New_York (December 2 UTC).
Refresh GitHub before acting. These changes are on PR #12, not main.
Older detailed evidence is preserved in [the previous checkpoint](history/STATUS-before-cloud-first.md).

## Start here

Read AGENTS.md, [the ownership workflow](development/WORKFLOW.md), this file,
then DESIGN.md, ARCHITECTURE.md and the R00 release/integration docs. The new
user direction supersedes older broad local-agent assignments: **ChatGPT does
the heavy lifting; local agents do only the installed-game last mile.**

ChatGPT owns implementation, design, scripts, tests, CI failures and review.
Do not send those jobs back to the gaming PC because the chat sandbox lacks
PowerShell/.NET. Execute portable checks through hosted GitHub Actions.
Local probes receive a precise source revision, one question, fixture, effects,
stop conditions and sanitized return format. See [LM-001](development/LAST-MILE-DEV001.md).
Do not disturb the user's playing instance, settings or saves.

## Branches / coordination

- main last inspected: 2c39d56ce115eefe45d85fa6ac337b4fcc472727.
- PR #10 / dev/r00-environment-validation: 4134cd7eec0e0b2e3d8674c4b6f59a27137fb0e1. Native investigation and local scripts; still draft.
- PR #11 was incorporated into the development branch, not main. Its old branch is no longer the freshest restart point.
- PR #12 / chatgpt/r00-cloud-first: based on #10's 4134cd7. Cloud-owned runtime packaging, lifecycle evidence checking and the workflow change. Tested code head: def0e41d4bc05345eb6517e93695cff18cecc506.
- A scope-coordination comment was posted on #10. This records the request but does not prove the local agent has read it. Do not overwrite active local work or assume its working tree is clean.
- All this session's writes use 2clanker2furious; author/committer checked. Never use pgardner-sensorops or another work identity. No writes to main or the local agent's branch.

## Implemented on PR #12

1. Runtime-only workbench packaging with a strict allowlist; PDBs stay local.
   Fresh staging, rejection of unknown/game/test files and links, stale-package
   replacement with rollback on ordinary promotion errors, and UTF-8/UTF-16
   checkout-path scanning of shipped runtime files. Debug-symbol path mapping
   itself is not claimed fixed. No user-game files are touched.
2. Synthetic packaging regressions in hosted Windows/Linux and PowerShell 5.1.
3. Test-SE2LifecycleReport.ps1 checks sanitized schema-2 diagnostics for ordered,
   paired load/unload/reload, counts, loader/runtime, exit markers and Steam
   relaunch failures. It never certifies game authority or the complete gate.
4. Synthetic lifecycle evidence regressions, including the actual collector's
   output, plus a bounded local execution packet and updated AGENTS guidance.

## Verified executable evidence

- Prior #10 run 46795714959 failed Linux after successful compilation, 10 core
  tests, 6 contract tests and demo: Core.pdb embedded the checkout path.
- Packaging implementation b4d06cd30e5b08dded9aa49cebf6272c91f9742c passed all four
  jobs in [run 46797963666](https://github.com/clanker-boi/industrial-frontier/actions/runs/46797963666).
- Complete implementation def0e41d4bc05345eb6517e93695cff18cecc506 passed all four
  jobs in [run 46798347249](https://github.com/clanker-boi/industrial-frontier/actions/runs/46798347249):
  Windows/Linux build/test, packaging and lifecycle-evidence script regressions,
  Windows PowerShell 5.1 checks, and downloaded-package verification on fresh
  Windows/Linux runners. All jobs and step results were inspected.
- This checkpoint-only commit changes documentation, not tested code; check its
  latest run separately rather than attaching earlier results to another SHA.
- The chat sandbox has no PowerShell/.NET and direct GitHub clone failed DNS.
  Its checks were structural only. Executable results above are hosted Actions.

## Actual retail evidence retained from local Codex

At #10 revision 4134cd7: installed Steam build 26536832, game references
4.0.0.3169, net9.0; native compilation succeeded with zero warnings/errors.
An instrumented engine reached the callback/shared simulation, but Steam
initialization failed and restarted without plugin arguments. No successful
world attach/detach/reload/disposal sequence was observed. See
[VALIDATION.md](integration/VALIDATION.md) for the detailed report. This chat did
not run the retail game. Server candidates are not proven write authority.

**DEV-001 and R00 remain incomplete.** Physical inventory inspection/mutation,
world-bound persistence and physical market transactions are not validated.
Main is not assumed to include any pending PR changes. Old successful CI is not
proof of newer revisions. No self-hosted runner is configured or requested.

## Next work

ChatGPT: review/integrate the cloud PR without overwriting local changes; keep
owning implementation. A separate narrow save-loading fix is being prepared:
currently missing constructor fields can silently default to zero. Add strict
required-field deserialization and tests, preserving complete schema-1 saves.
That work is not yet part of this checkpoint. Continue independent work rather
than using an unverified game hook as a blanket reason to stop.

Local: execute only [LM-001](development/LAST-MILE-DEV001.md); when isolation is
unproved, return the narrowly requested metadata/blocker rather than broad code
or further attempts that could interfere with play. No inventory mutation yet.

Before stopping, persist what changed, exact PR/commit/run evidence, failures,
not-run checks and the next concrete task. No work continues automatically after
a chat response. Keep the repository, not this temporary conversation, authoritative.
