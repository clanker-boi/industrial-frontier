# Conservative transfer review and outcome diagnostics

Implemented in src/IndustrialFrontier.SE2/TransferPreflight.cs with original
regressions in TransferPreflightTests. Source e2386c96c5ad2b2186e07a5364a6c8215d829b3e
passed four hosted jobs in46980579503. Downloaded Windows TRX:135 core tests and
115 contract tests (21 new policy cases), no failures. This is a standalone adapter
policy, not a native executor or real-game test.

## Why this exists

BRIDGE-FACTS-004 reports source debit before destination stack rejection even with
allowPartial=false, and partial movement when amount is omitted. Native return0
therefore cannot imply unchanged source. The complete provenance and unresolved
registration/thread/snapshot facts are in integration/BRIDGE-FACTS-004-RESULT.md.

## Preflight contract

Review consumes detached reads and returns either a typed refusal or a candidate
for further laboratory review. It does not mutate inputs or call game code.

A candidate needs an explicit positive bounded quantity and a verified exact
quantity quantum/unit mass. Arithmetic overflow and decimal underflow refuse.
Both inventory observations must be complete and match the expected project read
stamp (session, generation, batch), selected definition and distinct inventory keys.
Source access, destination access and item filter results are separate; unknown
or denied facts refuse. There must be enough source units, exact destination mass
capacity and a known slot limit with a spare slot. Unbounded slots are distinct
from an unknown slot limit. Require a spare slot even if a merge seems possible;
the static report does not prove the full-slot merge path safe. Non-stackable
items are refused until a separate exact native contract is demonstrated.

All these data objects are trusted-adapter inputs, NOT authenticated client claims.
Read stamps/keys are diagnostic correlations, not native inventory versions,
durable world/entity identity, reservations or concurrency tokens. The native
conversion layer is not implemented; do not hardcode a guessed FixedPoint scale.
NativeExecutionEnabled is false even for a candidate. No Execute/Apply method exists.

## Post-call diagnostics

InspectReturn checks a newer complete paired observation in the same session/
generation, with matching inventory keys and definition. Exceptions, absent returns,
partial/unexpected returns, mismatched deltas or stale observations yield Quarantine.
The reported source-debited/return-zero case yields ZeroReturnWithInventoryChange.

A zero result with unchanged selected quantities/masses/stacks is only NoDeltaObserved.
An exact result with matching selected source/destination deltas is only
ExactDeltaObserved. Neither is a payment receipt or durable operation witness;
unrelated writers can produce matching numbers. CanCommitPayment and CanRetryTransfer
are always false. Do not use these diagnostics for automatic compensation either.

## Still required before physical trading

The plugin must establish trusted caller identity, explicit access, real station/
world binding, current entity resolution, write/job and save exclusion, and an
actual checkpoint-coupled project record. Positive preflight arithmetic solves
none of those. ADR-005 remains in force. This policy has no retail DLL references,
no generated-registration guesses and is not connected to the default plugin.

Tests use original arithmetic fixtures, including a deliberately modeled debit-
then-slot-refusal example. They are not decompiled engine code or ABI substitutes.
No PC test or rerun of completed EDGE-003 is requested for this cloud-only work.
