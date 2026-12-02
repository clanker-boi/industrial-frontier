# Conservative transfer review and outcome diagnostics

Implemented in src/IndustrialFrontier.SE2/TransferPreflight.cs and
ExactTransferArithmetic.cs. Combined executable 364202ac4389b321c3703226e32499834c681b8b
passed all four hosted jobs in 46982640889, including the integrated First Claim
preview. Inspected Windows TRX: 162 core and 119 contract tests, zero failures;
25 contract cases cover preflight/outcomes and exact arithmetic. This is detached
adapter policy, not a native executor or real-game validation.

## Why this exists

BRIDGE-FACTS-004 reports source debit before destination stack rejection even with
allowPartial=false, and partial movement when amount is omitted. Native return zero
therefore cannot imply an unchanged source. Provenance and unresolved registration,
thread and snapshot contracts are in ../integration/BRIDGE-FACTS-004-RESULT.md.

## Preflight contract

Review consumes detached reads and returns either a typed refusal or a candidate
for further laboratory review. It does not mutate inputs or call game code.

A candidate needs an explicit positive bounded quantity and a known exact quantity
quantum/unit mass. Source review caught a reverse-division trap: multiplication
and division can both round back to the same value. Tiny representable quantities
can also round away when applied to a larger existing balance. The implementation
compares integer decimal coefficients/scales for multiplication and for each source/
destination quantity and mass delta. Overflow, underflow, any rounded delta, and
an over-limit destination quantity refuse; there is no epsilon or rounding fallback.
These are decimal-model checks, not a verified FixedPoint conversion implementation.

Both observations must be complete and match the expected read stamp (session,
generation, batch), selected definition and distinct inventory keys. Source access,
destination access and item filter results are separate; unknown or denied facts
refuse. Source units, destination mass and a spare destination slot must suffice.
Unbounded slots are distinct from an unknown slot limit. Require a spare slot even
if merging looks possible: the static report does not prove the full-slot path safe.
Non-stackable transfers remain refused pending a separate exact native contract.

These objects are trusted-adapter inputs, not authenticated client claims. Read
stamps/keys are diagnostic correlations, not native versions, durable world/entity
identity, reservations or concurrency tokens. The conversion layer is not implemented;
do not guess the FixedPoint scale. NativeExecutionEnabled remains false even for a
candidate. No Execute/Apply method exists.

## Post-call diagnostics

InspectReturn requires a newer complete paired observation in the same session/
generation, with matching keys and definition. Exceptions, absent returns, partial/
unexpected returns, mismatched or rounded deltas and stale observations quarantine.
The reported source-debited/zero-return case produces ZeroReturnWithInventoryChange.

A zero result with unchanged selected quantities/masses/stacks is only NoDeltaObserved.
An exact result with matching selected deltas is only ExactDeltaObserved. Neither
is a payment receipt or durable operation witness; unrelated writers may produce
matching numbers. CanCommitPayment and CanRetryTransfer are always false. These
diagnostics do not authorize compensation, refund or automatic restoration either.

## Still required before physical trading

The plugin must establish trusted caller identity, explicit access, real station/
world binding, current entity resolution, write/job and save exclusion, and a
checkpoint-coupled project record. Preflight arithmetic solves none of those.
ADR-005 remains in force. This policy has no retail DLL references or generated
registration guesses and is not connected to the default plugin.

Tests use original arithmetic fixtures, including a modeled debit-then-slot-refusal
example. They are not engine bodies or ABI substitutes. No PC test or repeat of
completed EDGE-003/BRIDGE-FACTS-004 is requested for this cloud-only work.
