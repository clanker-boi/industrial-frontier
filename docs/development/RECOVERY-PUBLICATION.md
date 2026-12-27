# Recovery lab: bounded file publication

PR #24 follows the local EDGE-003 report's two File.Replace failures. The exact
HResult was not returned; a lock/antivirus cause is not established. This changes
only the headless workbench's disk-publication layer, not native game writes.
See [the lab](../mechanics/RECOVERY-WORKBENCH.md) for its commands and model limits.

LabFilePromotion retries only Windows HRESULT_FROM_WIN32 codes 32, 33 and 1175,
at most seven publication attempts with waits of 25 to 150 milliseconds (525 in
all; four attempts before the parallel-test failures of 2026-12). The first
publication of a file (no destination yet) uses the same codes and budget. Both
old and staged files must still have their original length/SHA256 before each
attempt. Missing, changed, unreadable or linked files refuse. This does not retry
a sale, inventory operation, initialization, or an arbitrary failed workflow.

[Microsoft's ReplaceFile contract](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-replacefilew)
distinguishes 1175 (both names retained) from 1176/1177 (possible partial name
changes). The latter and unclassified errors are never retried. A thrown call
is not called successful merely because the destination resembles the new state.
The writer lease stays held; no delete-and-copy-over fallback is used.

LabDisk now preserves any remaining staged file after a publication failure.
An unknown orphan is evidence, not authoritative state and not an automatic
restore source. The exception reports reason, attempt count and numeric HResult;
private paths are not added to its publication message. Exhaustion is a refusal.

Seventeen added core test cases cover transient/permanent refusals, error-facility
classification, changed/missing files, partial publication, staged-byte preservation
and an actual Windows no-delete sharing handle that is released before retry.
The Windows job executes that OS-specific test; the non-Windows body returns.
All existing process-exit and restart scenarios remain. Code 4b1cc6f passed all
four jobs in run 46973108823 (135 core + 94 contracts in the inspected Windows log).
This is not a reproduction or confirmed cure of the original PC failure.

Fingerprint checks and cooperative locking do not defend against hostile local
races, certify directory fsync/power-loss behavior or guarantee network-filesystem
semantics. Generic SDK/IO exceptions outside this publication helper retain their
existing behavior. Preserve raw diagnostics locally if a later failure occurs;
no new game-testing window is required for this workbench change.
