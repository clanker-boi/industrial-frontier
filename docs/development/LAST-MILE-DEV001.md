# Last-mile packet LM-001 - installed SE2 lifecycle evidence

Owner of implementation/review: ChatGPT. Local agent role: execute/observe the
installed-game boundary only. Result destination: issue #1, referencing PR #10
and cloud follow-up #12. Do not take over CI, packaging or broad feature work.

## Inputs and checkout

Use the reviewed PR #12 head on `chatgpt/r00-cloud-first` for the checker, or the
new integrated descendant after coordination. Record the exact SHA and dirty
flag before testing; do not silently run an older plugin with a newer report.
Current verified native source baseline is 4134cd7eec0e0b2e3d8674c4b6f59a27137fb0e1.
PR #12 does not modify that native plugin. Inspect the existing checkout first;
use a separate worktree if necessary, without resetting current work. Existing
SDK/ILSpy paths remain local. No reinstall or persistent PATH change is requested.

## Single question

Does the plugin survive one disposable single-player world load -> unload ->
reload of the same world -> unload -> normal process exit, without a Steam
restart dropping its arguments or interfering with the user's playing instance?

## Permitted execution and stop conditions

Native compilation and read-only environment inspection are permitted. Use the
existing isolated experiment only after its guard is established. Do not invoke
the normal -Launch path while the user is playing, close/focus/control their
game, change persistent launch options, touch their settings/saves, or assume
-allowMultiple / -hiddenWindow alone provides isolation. Never kill processes by
name; any test-process cleanup requires verified ownership of that test process.

If isolation remains unproved, stop before launch and return the precise blocker.
Do not implement a large new harness locally. Return concise signature metadata
(type/member, parameters/return type, game version, required execution context)
for IGameApp.LoadGameAsync, Unload and ExitGame, and observed CLI/app-data/Steam
behavior needed by the guard. No decompiled method bodies. ChatGPT supplies the
next controller/guard implementation after those facts are available.

Once isolated execution is established, use an empty disposable fixture, reload
that same fixture, then exit normally. Preserve the raw matching PID logs locally.
The prior direct-EXE attempt reached the engine callback but Steam restarted the
game; that result is not a successful world lifecycle. Do not invent missing
attach/detach/disposal events to satisfy the checker.

## Commands for the resulting evidence

```powershell
# Build only; no launch requested by this command.
.\scripts\Build-SE2.ps1 -DotNet .\.local\dotnet\dotnet.exe

# After the guarded experiment, supply the actual matching log filenames.
.\scripts\Collect-SE2Diagnostics.ps1 -PluginLog '<engine PID log>' -GameLog '<matching game PID log>' -OutputPath '.\artifacts\dev001-evidence.json'
.\scripts\Test-SE2LifecycleReport.ps1 -ReportPath '.\artifacts\dev001-evidence.json' -RequireComplete
```

Choose a new output filename for each run. The checker needs no game binaries
and works in PowerShell 5.1/7. Without -RequireComplete it prints a structured
verdict even for incomplete evidence. Structural/schema errors always fail.

It reconstructs counts from ordered events, requires two paired attach/detach
cycles, single construction/callback/simulation/disposal, matching runtime and
paired game logs, project-loader evidence and an unambiguous zero exit marker.
It rejects failures, overlapping sessions, timestamp reversal, events after
disposal and Steam reinitialization/relaunch, even when an exit marker is zero.
This is consistency checking, not attestation: a forged or edited JSON report
cannot be authenticated. It never sets gameGateComplete or authorityVerified.

## Return only this bounded result

- Source SHA/dirty flag, build/runtime identities and native compile outcome.
- Sanitized schema-2 collector JSON plus checker JSON/failure codes.
- Observed process exit, errors/hangs, same disposable-world reload, isolation
  result, and normal-launch-without-plugin result. Mark every unrun check not-run.
- Small API compatibility patch only if essential to the exact probe; otherwise
  report the mismatch for ChatGPT to implement. Include no raw logs or paths.

An uninstrumented game already running does not validate normal launch after
this change. If that final check cannot be made without disturbing play, leave
it pending. Only evidence-backed review can close DEV-001. Do not start inventory
mutations or broaden the assignment into another mechanic.
