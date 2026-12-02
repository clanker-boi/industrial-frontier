# File-backed recovery workbench

This is an engine-independent, disposable simulation of a host ledger and a
separately persisted inventory system. It does not open SE2, use a native save,
authenticate a player or authorize a physical inventory write. The protocol
contract is in TRADE-RECOVERY-MODEL.md. The model's host assumptions remain explicit.

## Try the prepared loop

Use the workbench package from a successful run of the branch containing this
file. Keep every runtime file together. Use a NEW directory; initialization
refuses an existing directory instead of overwriting it.

```sh
dotnet IndustrialFrontier.Workbench.dll --recovery init "recovery experiment" buy
dotnet IndustrialFrontier.Workbench.dll --recovery run "recovery experiment" --crash-at AfterSourceEffect
dotnet IndustrialFrontier.Workbench.dll --recovery status "recovery experiment"
dotnet IndustrialFrontier.Workbench.dll --recovery run "recovery experiment"
dotnet IndustrialFrontier.Workbench.dll --recovery status "recovery experiment"
```

The intentionally interrupted command exits 75. A subsequent process reconciles
the saved operation witness rather than removing inventory again. A completed
trade has one receipt and two witnesses; repeated runs do not pay or transfer
again. `sell` initializes the corresponding selling fixture.

The eight interruption points are AfterPrepare, AfterSourcePending,
AfterSourceEffect, AfterSourceAck, AfterDestinationPending,
AfterDestinationEffect, AfterDestinationAck and AfterCommit. Each is tested for
both buy and sell. They are named boundaries, not randomized machine power cuts.

AfterSourcePending and AfterDestinationPending have NO witness for the next
operation. Recovery deliberately stops as Quarantined and exits 2, even when the
quantities appear unchanged. It does not infer non-execution, issue a speculative
retry or invent a refund. This is the correct conservative result, not a failed
requirement that every interrupted trade must eventually complete automatically.

## Files and integrity checks

The directory contains marker.json, host.json, inventory.json and writer.lock.
The host file stores the encoded ledger and recovery journal in one envelope,
with a revision and matching world/save-epoch identities. Every read validates
both documents and their relationship before continuing. A terminal receipt with
a rolled-back fake inventory is refused; corrupted files are never reset.

A cooperating writer holds the exclusive lock for the operation. A stale host
revision cannot overwrite a newer one. Writes use a fresh sibling temporary
file, Flush(true), then replacement of the host file. Unknown orphan temporary
files are not chosen as authoritative state. Initialization publishes its marker
last, so incomplete setup is not treated as a valid lab.

The fake inventory atomically persists its quantities and operation witness in
its OWN file. This is a simulated capability, not a statement about SE2's API.
Core still contains no filesystem, wall-clock or engine dependency; this host
implementation lives in IndustrialFrontier.Workbench.

## Verification

Core.Tests compiles this actual host source and exercises disk restart, both
sides of host-file promotion, missing witnesses, conflicting state, competing
writers, stale revisions, corruption and inventory rollback. The downloaded
package verifier `Verify-RecoveryWorkbench.ps1` launches the actual DLL in new
processes, forces exit 75 at all 16 side/boundary combinations, checks the next
process's outcome and repeats terminal replay. It runs beside both existing
legacy and two-market verifiers. No source checkout/rebuild occurs in the
artifact-consumer jobs.

## Limits

This is not a production journal store, multi-trade scheduler, reservation service,
native authority layer or crash-atomic game-save integration. Exclusive locking
covers cooperating processes. Flush/replacement is not a certification of parent
directory durability, hardware power-loss behavior, hostile local races or
network filesystem semantics. Position-based diagnostic inventory keys are not
substitutes for the model's explicit world/save/inventory binding requirements.
No native testing window is needed to improve or verify this workbench.
