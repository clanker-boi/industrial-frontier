# Cloud implementation; batched installed-game validation

User decisions: cloud-first ownership, followed on December 2, 2026 by larger
coherent implementation batches because on-device windows are limited. This
supersedes the old requirement to send one question per PC handoff. See
[DEVICE-WINDOWS.md](DEVICE-WINDOWS.md) for the concrete plan and runner boundaries.

## Ownership

The user assigned local Codex to the cloud role temporarily. Local Claude can
run ordinary unit and contract tests on a pinned revision as well as the
installed-game checks below. Use those results for quick iterations and
exercise the hosted matrix and artifact verification on integration PRs.
Record the source SHA, executed tests and remaining gates for the next owner.

ChatGPT owns gameplay design, architecture, ordinary source implementation,
known-API adapters, tests, diagnostic/build scripts, CI diagnosis, review and
integration. Alongside local unit testing, PC agents handle installed-assembly
signature checks, retail compilation, prepared runtime cases and reviewed
sanitized observations. Do not transfer CI debugging,
subsystem implementation or merge cleanup to the gaming PC.

Missing native evidence gates native use, not unrelated cloud development. Build
the complete next useful loop against an engine-free model while the thin game
bridge remains disabled. PR #18 demonstrates this with two markets, buy/haul/sell,
finite demand/cargo/budgets and replay-safe preview persistence. Physical trading
still requires native permission, quantity, recovery and persistence evidence.

## Delivery unit

Keep focused, reviewable commits and clear source ownership. Group them into a
coherent feature candidate for a scarce device window, rather than requiring a
new device round trip for each commit. Freeze the exact candidate and test plan;
subsequent documentation alone must not cause needless game reruns. Preserve old
results against their actual SHA/build rather than labeling them as new tests.

A local packet specifies an exact SHA, a bounded group of independent questions,
a dependency graph, prepared commands/fixtures, allowed effects, stop conditions,
an admission budget and one combined return report. Continue independent cases
after a classified functional failure only when cleanup/isolation is established.
Skip dependent cases. Stop the whole session for safety/ownership ambiguity,
foreign processes, missing controller evidence, forced cleanup or unknown failure.
Never repeat failed cases or change caps/targets merely to get a green result.

Batch capability facts for the upcoming bridge together: permissions/caller
identity, inventory quantity/capacity/write semantics, world/save binding,
minimal debug/terminal entry and disposable restoration. Use already indexed
installed types and local-only decompilation; do not assign a whole-engine survey.
The fact packet does not authorize calling mutation APIs or publishing raw bodies.

## Two parallel lanes

- Gameplay lane: implement and test the next coherent headless experience; finish
  conservation, invalid-input, replay, save/load and recovery checks in hosted CI.
- Integration lane: review native changes and prepare one device candidate. Only
  mapped/verified operations enter an executable retail profile. Keep independent
  capabilities available when another hook is unknown.

PR #22 now consolidates #16/#21's guarded save work and #17/#19's read/batch
repairs, preserving their histories. The v2 profile includes one retail compile,
hash-verified reuse, read-only inventory checks and disposable Save/reload/process-B
cases. Use EDGE-HANDOFF.md, not the old separate micro-packets. Native permissions
and physical inventory mutations remain unverified and disabled.

## Safety, identity and evidence

All cloud writes use 2clanker2furious, never pgardner-sensorops or another work
account. Preserve concurrent branches/dirty worktrees; no reset or force-push.
Local agents have separate user-approved identities. No credentials in GitHub.

Do not close, focus, inject into or modify the user's running game, settings or
saves. No routine AllowExistingInstances and no personal-PC public Actions runner.
Use separately guarded disposable instances. No game DLLs, raw decompilation,
raw game logs, private paths or personal saves in commits/caches/artifacts.
Review sanitized reports before posting. A posted packet is not proof of execution.

The workbench package remains an explicit runtime allowlist, staged fresh, with
path-leak regressions and downloaded-package tests. Test doubles stay out of native
deployments. Contracts and fake physical ports validate project behavior, not
retail ABI, permissions or cross-system atomicity. Recorded outcomes name source,
SDK/game hashes/runtime, test category and remaining unsupported behavior.

Before ending a session update AGENTS/STATUS and active PRs with actual changes,
exact CI evidence or lack of it, current device packet and next cloud task.
Temporary chat is not project memory. No work continues automatically after a
response; device windows begin only through explicit local invocation.
