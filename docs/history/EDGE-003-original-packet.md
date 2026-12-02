# EDGE-003 - one integrated native validation window

Prepared code: **07c0602044ff11d1fcf90eb1e2e812dcfd9c3cfa** on `chatgpt/r00-device-candidate` / PR #22.
Hosted verification: **46956043594 (all four jobs passed)**. This is approval to run a bounded experiment,
not a claim the candidate already works inside retail SE2. Do not test a floating
branch or merge separate #16/#17/#19/#21 heads over this candidate. Read this
packet from PR #22 before entering the pinned worktree: the final handoff commit
contains documentation updates after the executable-code revision below.

## Scope

Read AGENTS.md, docs/STATUS.md and DEVICE-WINDOWS.md. Cloud combined the save guards,
targeted reads, production-completion gate and batch runner; it now compiles the
actual full Playtest driver against original doubles in hosted CI. Retail ABI and
behavior still need this check. The edge agent should execute and report, not
implement the next subsystem, alter limits, substitute a target or fix hosted CI.

Use a separate clean worktree. Preserve the user's active work and running game.
Fetch only; never reset, clean, force-push or switch a dirty checkout. The existing
isolated SDK/toolkit may be outside the new worktree; use its real absolute path.
Do not install new tools or change PATH, Steam launch options or game files.

```powershell
git fetch origin chatgpt/r00-device-candidate
# Read the current packet before checking out its pinned executable source.
git show origin/chatgpt/r00-device-candidate:docs/development/EDGE-HANDOFF.md
$revision = '07c0602044ff11d1fcf90eb1e2e812dcfd9c3cfa'
git worktree add --detach ../industrial-frontier-edge-003 $revision
Set-Location ../industrial-frontier-edge-003
git status --short
.\scripts\Test-DeviceWindow.ps1
# Set these from the existing local SDK and the actual available device window.
$dotnet = '<existing-isolated-dotnet.exe>'
$minutes = 30
.\scripts\Test-DeviceWindow.ps1 -Run -ExpectedCommit $revision -DotNet $dotnet -MaxMinutes $minutes
```

Thirty is an example admission budget, NOT a duration promise. Set minutes to the
available window. Get-SE2Environment can run before game launches; the runner blocks
game cases while any SE2 process already exists. Never use AllowExistingInstances.
The prepared build is reused across cases, but each case has private staging,
appData, plugin logs and owned process tracking. Unknown isolation stops globally.

## What the batch does

Type catalog, one retail compile, default-off EmptyWorld, known-target content
cycle, independent opt-in EmptyWorld, guarded Save/reload, and a second process
loading an accepted copied save. Save and process B depend on their own acceptance,
not on the targeted content-cycle assertion. An ordinary failure is retained and
independent cases may proceed only after safe cleanup. No inventory mutation.

Known target (do not substitute):
`grid[1052@8309,-10000,-276972]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0`.
Historical expected inventory: 81a5c2bd-48ee-4085-867a-2607edd05da7; item
248b2687-a9c6-4806-8c55-d0fe4ba65784 amount 1; mass 88/1050; not loot.
These are old comparison values, not predicted results for this SHA.

Production must complete on the actual current server session before the driver
leaves each opted-in world. The after-save driver read is fresh; its production
snapshot is intentionally the already-completed single read for that same session.
A new loaded session must have its own completion. A cap refusal reports its budget,
limit and first rejected count; it is not permission to raise limits or return a
partial snapshot. R00/DEV-002 remain open regardless of a clean process exit.

Save writes are permitted ONLY through the prepared Save case into this run's
private appData. No personal saves, arbitrary save paths or existing unsealed runs.
The second process requires accepted-save.json, source/game/report/save hashes and
a safe copied tree. No project inventory changes, owner changes or multiplayer tests.

## Resume and one return report

Keep the emitted batch ID. For deferred/blocked work on the SAME code/game:

```powershell
.\scripts\Test-DeviceWindow.ps1 -Run -ExpectedCommit $revision -DotNet $dotnet `
  -ResumeBatch '<batch-id>' -MaxMinutes $minutes
```

Passed/Failed cases are not repeated. InProgress/Aborted requires cloud review,
not deletion or a new batch to conceal an uncertain result. Record every attempt.
After automated cases, gather the five bounded API facts in DEVICE-WINDOWS.md from
the existing metadata/decompilation cache; mark unavailable facts UNKNOWN.

Post ONE sanitized report to issue #2: exact source SHA/dirty flag, game/runtime/build,
compile outcome and prepared-build run ID/hashes, batch/case IDs and statuses,
owned-process shutdown/isolation counts, actual target units/mass/thread evidence,
production completions, any limitViolation/statistics, save/reload comparisons,
accepted-copy outcome and the five API fact rows. Preserve source and unchanged
fixtures; no code commits are required. Keep raw logs, personal paths, game DLLs,
full saves and decompiled bodies local. A compile/runtime failure returns here.
