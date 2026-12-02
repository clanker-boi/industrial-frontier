# Edge handoff - completed runtime and metadata work

Read AGENTS.md and docs/STATUS.md and refresh the live GitHub state. There is no
new executable EDGE-004 packet in this checkpoint. Do NOT rerun the old seven-case
batch or the completed metadata assignment to validate cloud-only changes.

## Accepted evidence

EDGE-003: all seven cases reported passing at clean8a2f0de, batch
21164a3409bb42a99d08b0f64c6070b1, game4.0.0.3169/Steam26536832. Source/launcher
fixes and integration are on main; details in ../integration/EDGE-003-RESULT.md.
Preserve the two blocked preflights and intermediate failed batch as history.

BRIDGE-FACTS-004: returned in issue#2 comment7359924195, twelve cached types,
no launch/compile/new decompilation/mutation. Details in
../integration/BRIDGE-FACTS-004-RESULT.md. The original packet is archived in
../history/BRIDGE-FACTS-004-original-packet.md; it is not an active request.

The allowPartial=false atomicity assumption is withdrawn. Native slot rejection
can follow debit; amount=null can permit partial transfer. Cloud PR#26 adds
conservative detached policy/tests. It does not permit native writes. PR#25's
First Claim mode is a separate simulated gameplay preview, requiring no game.

## Next task ownership

Cloud owns implementation, CI, integration and preparation of a single marker/
denial candidate once real registration/snapshot contracts are established.
The outstanding contracts are plugin object-builder/indexer discovery, capture
thread and exclusion against jobs, and trusted command entry. Do not invent
these in a local feature branch or expand to a general engine audit without an
explicit scoped assignment. No new launch, compile, source patch, installation,
permission change or mutation is requested by this note.

Keep local toolkit/cache, raw logs, binaries, saves and paths local; publish only
reviewed sanitized results. Preserve running games, dirty worktrees and in-flight
pins. Future runtime checks remain opt-in and private/disposable. Normal source/
test/CI failures stay cloud-owned; follow the user's explicit exceptions when given.
