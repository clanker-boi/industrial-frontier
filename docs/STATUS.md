# Industrial Frontier - cloud work while device testing is unavailable

Checkpoint: December 2, 2026. This file is on chatgpt/r01-recovery-model, stacked
on PR #18. Refresh current branches, PRs, issues and exact-head CI before editing.
The user has NO device-testing window. Do not dispatch another local task, require
the PC to debug CI, or present native testing as a prerequisite for pure-code work.

## Ownership and resume

ChatGPT owns design, implementation, tests, review, CI repair and integration.
Local agents supply bounded installed-game facts and execute a frozen candidate
when the user has a window. Use the larger-batch policy in PR #19's AGENTS.md,
docs/development/WORKFLOW.md and DEVICE-WINDOWS.md, not the old serial handoff.
All cloud writes use 2clanker2furious, NEVER SensorOps/work accounts. Preserve
other agents' branches and dirty checkouts. No force push or gaming-PC Actions runner.
No game binaries, raw decompilation, personal saves/paths or raw logs in GitHub.

## Actual current lanes

| Lane | State at this checkpoint |
| --- | --- |
| main | Last observed 20c0e0e24d1799bb83ec50d5b30789eadb00e38e. No merge this session. Prior #10/#12/#13/#15 integrated. |
| #16 | 0ce3125, draft save/reload probe. Native observations preserved; copy/evidence/continuation guards still need cloud fixes. |
| #17 | Code 416b354, docs 82d44f5. Hosted tests passed historically (25 core + 62 contract). Native repair check remains pending. |
| #18 | 76b44fcc8e0403655ce4f21bf5021fb32b8d8d81. Two-market preview implemented, hosted execution still unobserved. |
| #19 | New code 742b797067fbbb676ddd66c47c99d2acbdeb0876: interruption-safe batch checkpoint/resume repair. Hosted and native execution NOT claimed. |
| recovery model | This branch. Protocol, serializer, fake adapter/restart tests and mechanic contract are implemented; check PR and git log for current SHA. |

## New source this session

Batch review found two real gaps: cases had no pre-execution checkpoint, and a
prefix-only checkpoint during resume could erase later independent results.
The scheduler now persists InProgress BEFORE invoking a case, refuses to run
if that checkpoint fails, quarantines an interrupted case as Aborted instead
of silently retrying, and retains the full known result set. It also rejects
contradictory passes and passed cases lacking passed dependency evidence.
Synthetic regressions include pre/post checkpoint failures and crash/resume.
The runner still uses separate processes and recompiles per case. No compile-once
reuse or native execution claim is introduced. The source fingerprint prevents
old-policy checkpoints being resumed as new-policy evidence.

The separate FrontierRecovery model uses the actual two-market trade proposal:
Prepared -> SourcePending -> SourceDebited -> DestinationPending -> CargoTransferred
-> Committed. Pending is write-ahead intent, not proof of an inventory effect.
Recovery needs exact durable operation evidence bound to world/save checkpoint,
command, commodity, inventory, revision and quantity. Unknown outcomes stop in
Quarantined; source unchanged refusal cancels; destination refusal after debit
is NOT compensated speculatively. Money/receipt proposal requires both applied
records and an unchanged reserved ledger. Duplicate commit does not pay twice.

RecoverySaveCodec rejects missing/duplicate/unknown/inconsistent fields and
cross-world/checkpoint documents. Tests model eight interruption boundaries for
both buy and sell, missing evidence, concurrent changes, invalid evidence,
ledger rollback, duplicate completion and malformed saved journals. These are
part of Core.Tests; no new package/project/workflow is required.
Read docs/mechanics/TRADE-RECOVERY-MODEL.md for assumptions and boundaries.

## What is NOT implemented or verified

No real inventory port, durable host journal store, permission verification,
exclusive native reservation, stable world/save binding or physical transaction
has been enabled. The fake adapter's revision-CAS and durable operation witnesses
are assumptions to test the protocol, not claimed SE2 capabilities. Numeric
balance comparisons cannot prove exactly-once effects. Quarantine has no automatic
repair; a verified restoration strategy remains required for the native bridge.
The model is not wired into the existing workbench or native plugin.

The sandbox was checked again: dotnet/pwsh absent, GitHub DNS unresolved. No C#
or PowerShell execution occurred here. At session entry #18/#19 still had zero
visible Actions runs. GitHub's official status response still showed the
December 2 Actions/Webhooks partial-outage investigation (latest update in the
retrieved feed 16:34 UTC). That is consistent with missing runs, not proof of a
repository-specific cause. Never assign earlier green tests to this new source.
Keep affected PRs draft until exact-head build/tests and artifact checks pass.

## Preserved native evidence

DEV-001 was completed separately. LM-002 at 7ce4fcd passed compile and default-off,
but the known-target cycle failed at a capture budget with no production read
before transition (issue #2 comment 7346377168). #17 adds targeted capture,
explicit limit diagnostics and a production-completion gate; it is not a retail
pass. #16 reports positional/content correspondence after saved-world reload,
not ownership, durable native identifiers or permission. DEV-002/R00 and native
R01 remain incomplete. No new PC run was requested or assumed to occur.

## Next cloud tasks, not a device assignment

1. Recheck exact-head CI and fix real failures here; run both downloaded-workbench
   verifiers before merging #18. Validate #19 scheduler changes on PS5.1/PS7.
2. Validate/review the recovery model, then add a host-owned atomic journal store
   and a simulated interruption workbench; do not bind it to native writes yet.
3. Finish #16 guard corrections and reconcile with #17/#19 into one reviewed
   native candidate, retaining evidence and avoiding unnecessary retesting.
4. When the user has a window, package the already prepared compatibility/read/
   save-restoration and bridge-fact questions together. Preserve any older run
   already in progress; never launch solely because a document was posted.

Update this checkpoint and relevant PR comments before stopping. Git history
retains earlier checkpoints. Temporary chat and sandbox are not project memory;
work does not continue automatically after a response.
