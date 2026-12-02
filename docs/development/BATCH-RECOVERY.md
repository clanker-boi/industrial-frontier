# Interrupted device windows

Introduced at 742b797 on PR #19 and retained in the consolidated PR #22 candidate.
This supersedes earlier notes saying resume only checkpoints completed cases.
Read EDGE-HANDOFF.md for the currently approved exact source and device packet.

## New checkpoint contract

Before calling the executor, the scheduler writes an InProgress record for that
case. The checkpoint callback must finish successfully before execution begins.
A failed pre-checkpoint stops the scheduler without launching the case. A failed
post-checkpoint leaves the last stored InProgress record as uncertain evidence.

On resume, any InProgress record produces Aborted / InterruptedCaseRequiresReview
and stops all new execution. The scheduler does not infer whether the old process
finished from the absence of a running game. It never reruns the interrupted case
or silently deletes its marker. A future recovery tool may reconcile exact local
controller evidence, but no automatic reconciliation/override is implemented.

Passed, Failed and Aborted outcomes retain their evidence and reasons. Blocked or
Deferred cases can be reconsidered only in a non-aborted batch with the exact same
source/game fingerprint. A passed case without passed dependency evidence is
invalid. Every checkpoint includes the whole known result set, including completed
independent cases later in the plan; an early resumed checkpoint cannot erase them.

The existing file replacement gives process-level checkpoint behavior. We have
not demonstrated storage durability under power loss. This is not a transactional
filesystem or a guarantee against malicious editing of local evidence. Source,
run identity, ownership and process-cleanup guards remain separate requirements.

## Regression coverage

Synthetic tests in Test-DeviceBatch.ps1 cover pre-checkpoint write failure, lost
final checkpoint, InProgress resume without replay, persistent abort reason,
retention of later independent evidence, invalid dependency evidence, contradictory
safe/pass states, invalid admission clock, and the original continuation/budget/
source-fingerprint cases. CI invokes them on PS7 Windows/Linux and PS5.1 Windows.
Use the exact-head results in docs/STATUS.md; older passes do not certify new code.
