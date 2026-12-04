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

## Planned next

- A backup sidecar in the save folder, tagged with the world ID and the ledger
  revision. When the ledger is Missing, Rejected or Quarantined and a matching
  backup exists, offer "Restore from backup". The backup is never applied
  silently.
- Runtime patching stays deferred (ADR-006).

## Evidence

EDGE-013 runs the save/reload, transfer, planted FutureVersion, planted Oversize
and mod-absent cases in game (`scripts/Test-SE2Lifecycle.ps1 -Mode Ledger`). The
Oversize fixture is cap + 64 KiB, because a 2 MB payload is under the cap and
therefore not Oversize. Raw evidence stays local; `docs/STATUS.md` holds the
summary.

EDGE-015, case (f) UninstalledLoad: SE2 4.0.0.3169 refuses to load a save
that holds the ledger component when the plugin is absent. The
session-components snapshot fails on the missing
`IndustrialFrontierLedgerObjectBuilder` type, the "Loading Failed" dialog
appears, and nothing is written. The save stays byte-identical and reloads
Active with the plugin. So the Missing row above covers only worlds the mod
never touched. A touched world cannot be saved without the mod, so its ledger
is not lost that way. The cost is that uninstalling the mod locks the player
out of the world until it is reinstalled. Any future "remove the mod cleanly"
story needs an explicit export or strip step; the engine does not provide one.
