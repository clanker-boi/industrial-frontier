# EDGE-007 — isolated retail marker-plugin COMPILE ONLY

> **Retired (R00 landing, 2026-12-04).** The Harmony-based `IndustrialFrontier.SE2.MarkerPlaytest`
> project, `scripts/Build-SE2Marker.ps1` and the lifecycle `-Mode Marker` were removed. SE2 4.0.0.3169
> flags `0Harmony.dll` in its module blacklist (it loads and patches, but the game then exits
> through the crash-report path; see docs/integration/HARMONY-PROBE.md). By policy, pending Keen's
> answer, the project uses the Harmony-free session-component route instead
> (EDGE-012, `IndustrialFrontier.SE2.SessionMarker`). This page is kept as history only.

Status: prepared for dispatch after cloud verifies the exact source
SHA and posts a matching issue #3 comment. This is NOT a game
launch or runtime acceptance packet.

## Why

BRIDGE-FACTS-005/006 identified a plausible server-core EntityBuilder
listener hook and native save-container file API in retail
4.0.0.3169, but source compiled on hosted GitHub Actions against
original test doubles is not proof of installed ABI or metadata.
The next efficient step consumes NO game window: compile the
separate, default-off marker fixture plugin once against the
installed exact game, and return the compiler evidence. Cloud
will fix signature/build problems and write the larger private
save/reload+copied-process test packet later.

**Code SHA awaiting exact hosted verification:** `41a662513ba296ccb0fbce982ffaf49ab078fbeb`
on branch `chatgpt/dev003-retail-marker-listener` (PR #29).
Doc revision: read at the branch documentation head before
entering the code-pinned detached worktree. If the source
revision or game references differ, abort rather than silently
switching code. Cloud will post the frozen source pin in issue
#3 once all hosted jobs pass.

## Commands (Windows, existing tools only)

Do not disturb a running SE2 game. Prefer to do this while no
game process is running; if any are open, defer if inspection
might contend for game files. Use your already installed
isolated .NET SDK; the local private NuGet restore to ignored
`.local/nuget-packages` is explicitly scoped/approved.

```powershell
git fetch origin chatgpt/dev003-retail-marker-listener
git show origin/chatgpt/dev003-retail-marker-listener:docs/development/EDGE-007-COMPILE.md
$source = '41a662513ba296ccb0fbce982ffaf49ab078fbeb'
git worktree add --detach ../industrial-frontier-marker-edge007 $source
Set-Location ../industrial-frontier-marker-edge007
git status --porcelain
git rev-parse HEAD
.\scripts\Build-SE2Marker.ps1 -Game2Dir '<existing-retail-Game2-folder>' -DotNet '<existing-isolated-dotnet.exe>'
```

The builder itself enforces a clean checkout, game fingerprint,
no reparse-point stage, explicit game references, source hash
provenance, fixed allowlisted DLLs and exact
`Lib.Harmony/2.4.3` SHA512:
`L2tOzbr2fiCEkI1vZRDi10zOT7AWCkoOIGqOC/SLsTVwPSYTjgroNge90aiZSaQBfqrc/nvqNX0e9VZpM1adaw==`.
If the package or game changed, stop, do not alter the pin.

## Return ONE sanitized issue #3 report

Include clean SHA/branch and whether the game was running;
installed Steam build, assembly version and selected hash
prefixes (no local paths), OS PowerShell/.NET versions, package
restore identity/hash match; success or exact compiler
CS/NU error codes/member or assembly names; explicit four DLL
allowlist and SHA256 prefixes (if staged), proof no game launch
or save change; and any missing API registration/type-list
compiler mismatch. UNKNOWN is acceptable.

**Do not share** binaries, local game DLLs, raw decompiled code,
full log dumps, private paths, credentials, saves or unfiltered
environment variables. No source edits, package substitutions,
game launch, gameplay events, native transactions or retries.
A failure is a handoff, not permission to broaden scope.
Cloud owns diagnosis and subsequent patches.
