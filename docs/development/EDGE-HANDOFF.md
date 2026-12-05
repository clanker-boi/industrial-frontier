# Edge handoff — EDGE-007 compile-only next (NO game window)

> **Retired (R00 landing, 2026-12-04).** The Harmony-based `IndustrialFrontier.SE2.MarkerPlaytest`
> project, `scripts/Build-SE2Marker.ps1` and the lifecycle `-Mode Marker` were removed. SE2 4.0.0.3169
> flags `0Harmony.dll` in its module blacklist (it loads and patches, but the game then exits
> through the crash-report path; see docs/integration/HARMONY-PROBE.md). By policy, pending Keen's
> answer, the project uses the Harmony-free session-component route instead
> (EDGE-012, `IndustrialFrontier.SE2.SessionMarker`). This page is kept as history only.

Current branch `chatgpt/dev003-retail-marker-listener` / PR #29.
Read AGENTS.md, docs/STATUS.md and
docs/development/MARKER-RETAIL-PLAYTEST.md before any action.
The executable handoff is
[EDGE-007-COMPILE.md](EDGE-007-COMPILE.md). This note is not an
independent permission to run it before cloud's exact-SHA dispatch.

## Completed edge work

- EDGE-003 seven retail read/save/copy cases accepted at clean
  8a2f0de. No repeat. Game 4.0.0.3169, Steam 26536832.
- BRIDGE-FACTS-004, 005 and 006 all RETURNED as static observations,
  not runtime acceptance; evidence is preserved in docs/integration
  and issue #3. No broad index/full decompile redo.
- The local edge relayed the user's narrow approval for Harmony only
  for an isolated server-only marker listener hook, with pinned
  dependency. This is NOT blanket permission to patch a normal game.

## What the agent does next

After the issue #3 exact-SHA dispatch, a clean **separate** detached
worktree and the existing isolated .NET SDK perform one compile-only
run via `scripts/Build-SE2Marker.ps1`. The script validates its
local package restore hash and stages exactly four project/Harmony
DLLs under ignored disposable artifacts; it does NOT launch SE2
or touch the user's save files. Read the entire EDGE-007 packet
for source pin, hard stops and the aggregate sanitized report.

**DO NOT** run `Test-SE2Lifecycle.ps1`, `Test-DeviceWindow.ps1`
or launch a game; do not edit C# or retry with different packages,
make local commits, remove an in-flight process, reset branches,
alter Steam or global PATH, or inspect personal saves. If game/
source fingerprints have changed, stop and report UNKNOWN.

A later consolidated, hosted-tested private-fixture marker
save/load/process-B packet will be separate and explicit.
Normal inventory mutation, credit change, payments and multiplayer
remain prohibited. Cloud handles all code/CI/debugging.
