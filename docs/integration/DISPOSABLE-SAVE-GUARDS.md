# Disposable save acceptance and reuse

Cloud follow-up to PR #16, implemented in PR #21 and consolidated into PR #22.
This is developer test tooling, not permission to write personal saves or enable
gameplay inventory mutations. Follow the pinned EDGE-003 packet, not older PR heads.

## Why the older driver flag was insufficient

A successful in-process comparison does not prove clean process exit, preserved
isolation, an accepted outer controller result or unchanged save files. A source
run is now eligible for LoadSave only after the normal launcher acceptance passes
AND Write-SE2SaveAcceptance validates the source reports and writes accepted-save.json.

The acceptance record binds the run ID, exact clean source revision, report hashes
and save-file manifest. Reuse revalidates build, driver, controller and cycle
fields, requires the same game build/assembly hashes, and checks the actual save
bytes. A crash reporter, forced stop, timeout, foreign/protected process, logged
error, missing comparison, unknown positional data or changed file is a refusal.
Booleans must be actual booleans; strings such as "true" are not accepted as proof.

Old successful runs without a seal remain historical observations. They are not
automatically relabeled as reusable fixtures for a newer revision. Do not fabricate
a seal for old output. When a later grouped test candidate is approved, its Save
case creates fresh accepted evidence for its dependent LoadSave case.

## File-copy boundary

The source is a specific IF-R00-<runId> directory within a prior disposable run.
Both ancestors and every tree entry are checked for links/reparse points before
traversal/copy. The scanner does not recursively follow an unchecked subtree.
The current developer-fixture ceilings are 8192 tree entries, 4096 files and 4 GiB;
these are bounds, not observations of retail save sizes or a performance guarantee.
Excess data is refused rather than partially reused.

The destination must be new. Concrete validated files are copied individually,
then their hashes and both complete manifests are checked again. A partial copy
that fails validation is never launched. Raw manifests and native saves stay
under ignored artifacts; publish only reviewed path-free summaries.

The acceptance record is a consistency seal, not a signature. A malicious local
account can replace evidence, and ancestor checks are not an operating-system
sandbox or a defense against hostile path/hard-link races. No such security claim
is made. The tool is intended for cooperating local developer processes and
private disposable appData, never valuable worlds.

## Asynchronous save completion

DisposableSave now contains exceptions in queue registration, GetAwaiter,
IsCompleted, continuation registration, GetResult, the next callback and the
post-save existence query. A terminal outcome/observer is delivered at most once;
observer failures do not propagate back into the engine continuation queue.
Only IF-R00-<32-lowercase-hex> names are accepted, in addition to the caller's
private-directory and run-identity checks. The underlying native API calls have
not changed; the new control-flow behavior still needs exact retail compilation.

The actual DisposableSave source is compiled into the contract suite against
original synthetic save/task doubles. This tests control flow, not the native
Task ABI or the game's disk semantics. Those binaries must never be deployed.

## Positional evidence is not durable identity

Equal "unplaced", null, empty, malformed or non-finite coordinates cannot prove
saved-world correspondence. Comparison also rejects missing definition GUIDs,
negative inventory slots and invalid/null contents. Runtime handles remain
observations and never decide persistence. Missing handles produce unknown,
not an invented match. The earlier local inspection found no persistent ID in
the surfaces it examined; it did not prove that no such API can exist anywhere.

Even matching valid coordinates, definitions and contents demonstrate only the
tested stationary fixture's correspondence. Movement, replacement at the same
position, player ownership and multiplayer authority remain separate concerns.

## Checks and integration

Run tests/scripts/Test-SaveGuard.ps1 in hosted PowerShell 7 Windows/Linux and
Windows PowerShell 5.1. It uses synthetic reports and files only, exercises valid
copying and rejected evidence, changed source/game/save bytes, and nested links.
The ordinary headless suite includes actual-source continuation and positional
comparison tests. Never infer passing execution from the presence of the tests.

PR #22 reconciles this work with #17/#19's targeted reads, production-completion
gate and scheduler, retaining their histories. Its seven-case profile includes
a fresh accepted Save and dependent process B. Do not merge stale component
branches over the combined source. Exact retail results remain pending.
