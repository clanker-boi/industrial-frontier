# Cloud-first development; local agents handle the last mile

User decision: December 1, 2026 (America/New_York). This supersedes the broad
local-Codex implementation assignment in the original handoff and older notes.

## Ownership

ChatGPT is the primary designer and implementer: gameplay specifications,
architecture, engine-independent mechanics, original plugin source where APIs
are known, test fixtures, build/diagnostic scripts, CI fixes, code review,
release preparation and durable progress notes. Missing local tools here are
not a reason to delegate those tasks to the gaming PC: use hosted Actions for
Windows/Linux compilation and executable regression evidence.

Local agents are the installed-game execution/observation layer, not the default
feature team. Assign only narrowly bounded work that genuinely requires the
licensed installation or hardware: verify a named signature, compile a specified
revision against retail references, run a specified isolated fixture, measure
behavior and return sanitized evidence. Small compatibility fixes are allowed
when necessary to unblock that exact probe; report the patch and reason. Return
broader design, portability, CI or implementation work to ChatGPT.

Do not duplicate or discard local work already in progress. Refresh branch heads
and communicate scope on the active PR before overlapping files. ChatGPT writes
use 2clanker2furious, never a SensorOps/work identity. Keep commits focused and
reviewable; do not force-push or merge over an active checkout unannounced.

## Required last-mile task packet

Each request must identify: exact source SHA/branch, the single question to
resolve, commands or entry point, disposable fixture, allowed effects, stop
conditions, required sanitized output and the issue receiving the result.
Local reports distinguish observed results from assumptions and include the
actual source SHA, dirty-state flag, game/runtime build and failure stage.
No raw game binaries, decompilation, credentials, private paths or saves leave
the PC. Do not turn the PC into a public-repository Actions runner.

Current local constraints remain in force: do not close, focus, inject into,
automate or alter the user's existing game, settings or saves. Separate hidden
processes are not automatically isolated. Do not launch until Steam behavior,
app-data/saves and process ownership can be bounded. If the guard cannot be
established, return a precise blocker instead of asking repeatedly to stop play.

## Current split

- ChatGPT: fix Linux runtime packaging and its tests; automate checks of the
  sanitized lifecycle evidence; keep hosted CI and the handoff current.
- Local: finish only DEV-001's installed-game lifecycle observation, using the
  current guarded experiment. Do not expand into inventory implementation yet.
- Subsequent work: ChatGPT implements the next narrow slice and supplies a
  last-mile packet after the required API evidence arrives. An unverified game
  hook must not block unrelated headless implementation/tests.

## Packaging decision

The downloadable workbench is a runtime package, not a debug-symbol bundle.
Publish into a fresh private staging directory, explicitly copy the four known
runtime files and optional launcher, and keep PDBs local. Unknown files, folders,
links or game/test assemblies are rejected. Check shipped runtime bytes for the
checkout path in UTF-8 and UTF-16; this is a specific leakage regression check,
not a general secret scanner. Existing packages are retained when validation
fails. Run packaging serially for a given output directory.

This addresses the Linux Core.pdb leakage failure without weakening runtime
checks or shipping proprietary files. It does not prove every local PDB path is
sanitized. Local bin/obj debug symbols remain available. Hosted regression and
downloaded-package runs, not this document, determine whether the fix works.

## Handoff

Update AGENTS.md, docs/STATUS.md and relevant PRs when ownership, results or
next actions change. Do not rely on temporary-chat history. A GitHub comment is
a durable instruction, not proof that a local agent has read or acted on it.
