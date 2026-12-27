# Device windows - integrated candidate v2

Cloud owns implementation, review and CI. Device agents supply installed-game
facts and execute the frozen candidate in EDGE-HANDOFF.md. Keep reviewable commits,
but group native acceptance into one report instead of one question per visit.

## Seven-case profile

| Case | Dependencies | What it checks |
| --- | --- | --- |
| api-catalog | None | Cached presence of named types, not signatures or authority |
| retail-compile | None | Exact candidate builds against the installed game |
| default-off | Compile | Plugin-only EmptyWorld has zero production inspections |
| targeted-cycle | Compile + default-off | Known crate, actual production completion, menu/reload |
| empty-world-read | Compile + default-off | Independent successful empty read and lifecycle |
| save-cycle | Compile + default-off | Known crate -> disposable save -> fresh read -> load that save -> compare |
| saved-process-b | Compile + default-off + save-cycle | Copy only the accepted save into fresh appData; load and compare in a second process |

An ordinary targeted-cycle failure does not block the independent save or empty
world cases when the controller proves safe cleanup. A failed save blocks process
B. Missing process ownership/cleanup evidence, timeout, forced cleanup, a crash
reporter, changed source/game or unknown executor failure stops the entire batch.
No generic catch-and-continue launch policy is allowed.

## Compile once, retain isolated executions

The compile case produces only three project DLLs in its private deploy directory.
Subsequent cases pass PreparedBuild with that exact run ID. Before reuse the
launcher checks clean source SHA, game/runtime fingerprint, all nine referenced
assembly hashes (including VRage.Multiplayer), allowlisted project files and their
hashes. It copies only those DLLs into each NEW private deployment and rechecks
bytes and game identity. Changing a reference during preparation refuses launch.
No game DLL is staged or distributed. Hashes are consistency checks, not protection
against an actively malicious local account or all filesystem races.

This removes repeated compilation from a batch; it does not remove startup cost.
The profile uses up to FIVE separately owned game processes, not one persistent
instance. Save-cycle writes only IF-R00-<runId> inside private test appData.
The subsequent process reads a verified copy, never the original or a personal save.
Old unsealed fixture saves are not reused. No physical inventory writes are enabled.

## Invocation and resume

Test-DeviceWindow.ps1 without -Run prints a plan and does not discover/build/launch.
Use the exact approved SHA and commands in EDGE-HANDOFF.md for execution. MaxMinutes
is admission budgeting, not a hard deadline or time estimate. Each native case has
its own watchdog. A case that does not fit is Deferred; descendants are Blocked.
The operator selects the actual available budget; a default 20-minute budget does
not guarantee every case runs. Preserve the batch ID to finish deferred cases later.

The scheduler persists InProgress BEFORE execution. Failed checkpoint writes stop
execution. An interrupted/in-flight case aborts resume for review rather than
silently repeating it. Passed/Failed cases are retained; Blocked/Deferred cases
may be reconsidered only for the same source/game/plan fingerprint. All known
records are retained in each checkpoint, including later independent results.
A game case also needs the hidden-launch gate: no keyboard or mouse input for
-MinIdleMinutes (default 5) and a safe foreground. A refusal, or a stop during the
start with verified cleanup, is Blocked. A focus violation still aborts the batch.
Leave a normal window such as a browser in front, not a terminal.

| State before and during the start | Hidden launch |
|---|---|
| Browser or another normal window in front, PC idle long enough | passes |
| Keyboard or mouse input too recent, or its time unknown | refused |
| Terminal, console, VS Code, or this runner's own parent programs (Explorer) in front | refused* |
| No program in front, or it cannot be identified | refused* |
| Foreground lock timeout could end during the start | refused* |
| Full-screen program, presentation or Store app | refused |
| PC locked or screen saver running | refused, unless -AllowLockedSession |

*Passes while the runner holds the foreground lock, which rarely lasts beyond 25 ms.

-AllowLockedSession is off by default and needs the owner's permission: it has not been
shown that the game renders, or leaves the focus alone, on a locked PC. It lifts only the
lock-screen rule, and summary.json records it. After any stop the runner looks again for a
few seconds for a game process of this run and stops only that. A game process it cannot tie to
the run is never touched; if one is left, the case is a safety stop, not Blocked.
See BATCH-RECOVERY.md. Do not delete evidence or retry failures to get a green run.

Results: ignored artifacts/device-windows/<batch-id>/summary.json. Detailed guarded
runs: artifacts/se2-playtests/<run-id>. Keep raw logs/saves/assemblies local; review
path-free results before posting one report to issue #2. Inspect driver-result.json
for limitViolation/statistics and productionInspections; the summary is not all
of the raw diagnostic evidence. A reported failure is useful, not a request for
local feature development or CI repair.

## Gather the bridge facts in the same access window

Use the existing local toolkit/index cache; no broad whole-engine survey or new
installation. Return a compact assembly/build-specific table with exact signatures,
observed semantics and UNKNOWN where appropriate. Do not upload decompiled bodies.

1. BlockPermissionsComponent: normal game access check, caller/player identity and
   owner/permission read members. Scene-thread synchronization is not authority.
2. InventoryComponent: quantity/capacity types, native transfer/add/remove entry
   points, their callers, required thread, rejection/partial-application semantics.
   Inspect only; do not execute writes or create a substitute adapter.
3. WorldSessionComponent/SaveSessionComponent: world/slot identity and save-completion
   hooks; whether a project ledger can be tied to the same restored checkpoint.
   Coordinates, runtime handles and per-save reference integers are not durable IDs.
4. Smallest existing terminal/debug command and read-model update hook; how it
   carries an authenticated caller to the host. Type presence alone is insufficient.
5. Restoration and operation evidence: save/reload completion and whether any
   supported operation record/version check can distinguish an applied trade from
   a coincidental quantity. The cloud recovery lab's durable witnesses are simulated,
   not capabilities to assume or implement locally.

Unavailable answers do not prevent reporting the other facts. Native permissions,
reversible mutations and physical trading remain future gates. Cloud handles any
compatibility fixes and uses the combined observations for the next coherent bridge.
