# BRIDGE-FACTS-004 - cached metadata only; no game window required

Purpose: resolve the three remaining native contracts from EDGE-003 so cloud can
implement a project-state/permission proof. This is NOT an executable EDGE-004
playtest and does not authorize a game launch, compile, patch or inventory write.
Owner: local installed-API observation agent. Design/source/tests/CI remain cloud-owned.

## Inputs and constraints

Reuse the existing EDGE-003 cache and sanitized report at clean
8a2f0deb910fb2b77b5d0fdac723580b0ec5f767, game 4.0.0.3169 / Steam 26536832.
No checkout reset, feature branch, code commit, new tools, full-engine reindex,
registration mutation, persistent setting change or running-game interaction.
Keep the existing successful batch intact. No need to repeat its five fact rows,
seven runtime cases, retail compile or headless test suite.

Confirm that the relevant cached assembly hashes match the installed references;
if the game changed, report the mismatch rather than silently applying old facts.
Use existing cached indexes and isolated ILSpy tooling. Read at most twelve
focused types total across the following three traces. A missing/generated-only
registration or unclear behavior should be UNKNOWN with the exact boundary where
the trace stops. Do not widen this into a whole-engine survey to force an answer.
Raw bodies, full indexes, game files and private paths remain local.

## One return table: three traces

### A. Project session record and save boundary

Starting from the already inspected serializer-marked session components and
SaveSessionComponent, identify the minimum base type/interfaces and exact namespace
for a project-owned session record. Trace how that component is created and its
serializer discovered at load. Can the plugin register a serializer/component
through an exposed entry point, or is a generated table fixed to game assemblies?
Record an existing minimal native component as a structural reference, not its body.

Report separately how inventory and session-component snapshots are scheduled:
which thread/barrier excludes live writers, and whether there is a demonstrated
single snapshot boundary. Serializer availability does not prove ordering. Do not
attempt registration or infer that attributes alone are sufficient.

### B. Trusted command entry and caller identity

Starting from the already reported NetworkStory/MoveTo.Server route, identify
how its hop table is registered and whether plugin-defined stories have a usable
entry point. Record exact signatures/namespaces and how a trusted ClientId reaches
GetIdentityFromClient, distinguishing client-supplied payload fields.

If registration is not exposed, report whether an existing single-player local
host API supplies the authenticated controlling identity without inventing a
network transport or accepting a caller-supplied IdentityId. Identityless debug
menus are not an answer. Do not implement a command/UI or invoke a validator.

### C. Inventory write synchronization and atomic transfer

Reuse the previously identified non-partial transfer path. Return its exact
signature, declaring type/assembly, FixedPoint type and all-or-nothing return
contract. Trace the immediate game-owned caller/dispatcher to the required write
context. Is MoveToDCS sufficient, or is a more specific write token/story/context
required? What prevents another writer or save snapshot between debit and credit?

Distinguish static control-flow observations from experimentally verified behavior.
Do not exercise Add/Remove/Transfer, refund, ownership changes or save calls. A
method name or a bool named allowPartial is not a complete atomicity proof.

## Return and stop rules

Post ONE sanitized comment on issue #2 headed BRIDGE-FACTS-004. Include the source
context/build, relevant assembly names/hashes, three rows (KNOWN/UNKNOWN), exact
signatures/registration entry names, observed call relationships, confidence and
unresolved runtime proof. Short original explanations only; no raw decompilation.
If an item exceeds the type budget or needs runtime probing, stop that trace and
return the remaining rows. No source changes are requested. Cloud will implement
and test the next marker/denial candidate before any new runtime packet.
