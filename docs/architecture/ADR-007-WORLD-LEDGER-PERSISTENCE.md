# ADR-007 - the world ledger lives in the world save

December 3, 2026. Status: accepted. Builds on ADR-006 (the supported
session-component route) and on the EDGE-012 save/reload proof.

## Decision

- The world ledger is stored inside the world save. A server-only
  `LedgerSessionComponent` serializes one string payload,
  `IndustrialFrontierLedgerObjectBuilder.Payload`, into the native
  session-components snapshot. That payload is the whole canonical WorldLedger
  v1 snapshot, pre-encoded, so the serializer does no encoding work and takes no
  locks. `WorldLedgerCodec.MaxPayloadBytes` sets a hard cap of 4 MiB
  (4,194,304 bytes).
- How each decode status sets the session mode:

  | Decode status | Mode | What the session does |
  | --- | --- | --- |
  | Valid | Active | Applies commands and saves the new snapshot. |
  | Missing | Uninitialized | Nothing changes until an explicit "Initialize for this world" step. The warning says that data from a save made without the mod is lost and cannot be recovered. |
  | Corrupt, FutureVersion, WrongKind, WorldMismatch | Rejected | Read-only passthrough: commands are refused and every save writes the original bytes back unchanged. |
  | Oversize | Quarantined | Same read-only passthrough, with its own message. Nothing is deleted. |

- Authority is server-only. The indexer adds the component only to the server
  session builder. Clients never decode, write or arbitrate ledger state.

## Rejected alternative

A mod-owned file as the primary store. A world rollback, a copy or a restore of
the save folder would leave that file out of step with the world, and replaying
an older world against a newer ledger (or the reverse) risks duplication. The
supported route also gives no save-completed signal without runtime patching,
so the file could not be written atomically with the save.

## Backup identity and restore

- A local save container binds the mod-owned `industrial-frontier-ledger.backup.json`
  at its root. A copied save carries its own sidecar. The backup's world GUID
  identifies the ledger lineage. A Missing world payload supplies no independent
  GUID to authenticate the sidecar. The server opens only the fixed file in the
  current local container reached through the engine's public save APIs.
- `IWorldLoadedListener` resolves the container after transition and before
  commands become ready. Unknown, external and unreadable containers leave
  Missing in Uninitialized. A valid sidecar in that container offers Restore and
  shows its revision, UTC time, world ID, and the warning that the backup may
  differ from current cargo. Restore adopts that world ID and advances its
  revision. Initialize retains the offered file with a `.superseded` suffix and
  starts a new ledger. Rejected and Quarantined world data retain their existing
  mode. A different sidecar GUID alongside a valid world ledger is informational.
- Backup writes follow ledger publication in order after binding. A new save
  container receives the latest publication once it binds. This file is a
  best-effort recovery copy. Runtime patching stays deferred (ADR-006).

## Evidence

EDGE-013 runs the save/reload, transfer, planted FutureVersion, planted Oversize
and mod-absent cases in game (`scripts/Test-SE2Lifecycle.ps1 -Mode Ledger`). The
Oversize fixture is cap + 64 KiB, because a 2 MB payload is under the cap and
therefore not Oversize. Raw evidence stays local; `docs/STATUS.md` holds the
summary.
