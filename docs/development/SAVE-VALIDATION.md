# R00 save-loading validation fix

Cloud-owned follow-up to PR #12. No installed-game task is needed for this change.

## Failure and change

Previously a valid JSON envelope containing State with only Receipts=[] could
load as zero cargo, zero credits and zero consumption. The scalar constructor
parameters were silently defaulted. A single omitted balance could similarly
zero that balance. Domain range validation cannot distinguish missing fields
from intentionally recorded zeroes after deserialization.

SaveCodec first reads the explicit schema header, rejecting unsupported versions
before attempting to interpret their state. For supported schema 1 it opts into
System.Text.Json's net9.0 RespectRequiredConstructorParameters behavior. Every
non-optional envelope, state and receipt constructor field must be present.
Missing fields fail with JsonException before a state is returned. The workbench
already catches that exception, so its state is not replaced by the rejected load.

Source reference: Microsoft's required-properties documentation,
https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/required-properties

## Compatibility and limits

Schema remains 1. Complete existing version-1 saves, explicit zeroes and receipt
replay remain supported. Incomplete hand-authored saves are now rejected, not
silently repaired; recovering absent data needs a known-good backup. Unknown
extra fields retain existing behavior. Receipt Total remains derived from Units
and UnitPrice, not trusted from a JSON field.

This is structural validation, not tamper detection, world binding, a migration,
a cross-system transaction journal or evidence of physical inventory persistence.
It does not close DEV-003 or R00.

## Tests

Fifteen added core cases cover omissions of seven state fields, two envelope
fields, three receipt fields, explicit zeroes, a literal historic v1 receipt
round-trip/idempotent replay and computed Total. Downloaded-package checks also
attempt partially populated and missing-balance saves and assert that a completed
sale remains unchanged. Run the ordinary hosted Windows/Linux workflow; inspect
its exact SHA and results before reporting success.

The first PR run exposed an existing contract: {Version:999} must report an
unsupported schema even without State. Required-field checking initially ran
before version selection and changed that exception. The fix performs explicit
version selection first; the original regression test is preserved, not weakened.
