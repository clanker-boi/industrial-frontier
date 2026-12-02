# Last-mile packet LM-001 - finish installed SE2 acceptance evidence

ChatGPT owns implementation, analysis, CI and review. Local agents only execute
or observe the licensed-game boundary and return sanitized evidence to issue #1.
This packet supersedes earlier requests for a broad local harness or CI fixes.

## Update from the local run already completed

At dev branch 4c8b236, the local report records a successful unattended EmptyWorld
load/unload/reload/unload with normal process exit 0 and plugin/driver disposal
on clean native revision 7e254e8. No other SE2 process was running. Preserve that
report and do not rerun it merely to satisfy a stale handoff. It is archived at
../history/LOCAL-LIFECYCLE-4c8b236.md. This is a local-agent report, not a retail
run performed by ChatGPT. Menu/UI behavior and ordinary launch without the
plugin remain unverified; authority/inventory are later gates.

## Inputs and bounded local task

Use the current reviewed integrated PR #12/#13 revision for evidence tools;
record exact SHA and dirty state. Inspect the working tree before changing
branches and do not reset active work. ChatGPT resolves integration/CI overlap.

1. Reprocess the existing successful run's matching plugin/game PID logs with
   the updated collector/checker, retaining raw logs locally. Return sanitized
   JSON plus its original build/controller/driver metadata. Distinguish the
   native binary's source revision from the later evidence-tool revision.
2. Confirm the remaining normal-launch-without-plugin behavior and menu/world
   transition observations only when an authorized idle-machine session permits
   this without interfering with the user. Otherwise report not-run and the
   precise missing observation. Do not create broad new UI automation or ask
   repeatedly to stop the user's game.

No new design, CI repair, packaging implementation or inventory code is assigned.
Return precise API facts/mismatches for ChatGPT to implement when necessary.

## Evidence commands (no game launch)

```powershell
.\scripts\Collect-SE2Diagnostics.ps1 -PluginLog '<original engine PID log>' -GameLog '<original matching game log>' -OutputPath '.\artifacts\dev001-reviewed.json'
.\scripts\Test-SE2LifecycleReport.ps1 -ReportPath '.\artifacts\dev001-reviewed.json' -RequireComplete
```

Use a new output filename for each report. Normal retail shutdown was observed
to emit its final engine-disposal marker WITHOUT a Terminating-with-exit-code
line. The collector preserves that distinction; the checker accepts consistent
log evidence but does not infer actual process exit from it. Return the separately
observed controller exit code and ownership result, not a fabricated log marker.
Diagnostic-report restarts and Steam relaunches are failures even after a full
attach/detach cycle. Counts alone are not sufficient; ordered events are checked.

The checker never sets gameGateComplete or authorityVerified. It cannot attest
the truth of edited JSON. Keep all failed and unrun checks explicitly recorded.

## Safety and permitted effects

Do not close, focus, inject into, automate or change the user's existing game,
settings or saves. The successful run used an idle machine; do not pass
-AllowExistingInstances as a default workaround. A repeat native test, only if
needed for a changed native binary or missing evidence, uses the existing guarded
Test-SE2Lifecycle.ps1 with a fresh disposable directory and no pre-existing game.
No persistent launch changes, no public self-hosted runner, no proprietary uploads.

## Return format

Native source SHA/dirty flag, evidence-tool SHA, runtime/build identities,
compile result, sanitized collector/checker JSON, observed process exit and
isolation, and normal-launch/menu results. Mark not-run checks plainly. No raw
logs, decompiled bodies, credentials or personal paths. ChatGPT reviews the
result and decides whether DEV-001 is satisfied before DEV-002a begins.
