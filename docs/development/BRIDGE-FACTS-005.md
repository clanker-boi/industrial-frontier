# BRIDGE-FACTS-005 - supported native save listener registration

Status: active local metadata-only task. Full user-authorized
dispatch is [issue #3 comment 7361404670](https://github.com/clanker-boi/industrial-frontier/issues/3#issuecomment-7361404670).
Cloud owns all coding, tests, CI and integration. User authorized a
larger edge token allowance, not general uncontrolled game testing.

Read AGENTS.md, docs/STATUS.md and
docs/development/MARKER-NATIVE-LISTENER.md. Prior EDGE-003,
BRIDGE-FACTS-004 and the new seven-type listener report on issue #3
are accepted. Do not redo their answered questions.

## Required return: four traces

1. **Listener attachment:** game-server core entity composition,
   GameWorldBuilder.CreateBaseGame/BuildGameServer,
   GameAppComponent.BuildAndRunLocalGame, EntityBuilder.WithComponent<T>
   and possible runtime attachment. Exact signature/phase, server-only
   filtering, component indexing of a PluginHost-loaded assembly,
   IndexMetadata, MetadataDependencies and ModuleIndexedAttributes.
   Explain whether a default-off opt-in registration is feasible.
   Treat third-party examples as leads, not automatically compatible.

2. **Container file API:** exact namespaces, assemblies, visibility
   and generic constraints for IWorldSessionSaveGameListener,
   EntityContainerSerializer<T>, Container/GetWritableFileHandleAsync,
   file stream Open and entityContainerDeserializer.TryOpenReadStream.
   Find a small bounded plugin-JSON file route *inside* the native
   committed container without a plugin object-builder wire type.
   Identify failures, missing-file semantics and which task exceptions
   prevent or escape commit.

3. **Save/load scheduling:** which continuation/thread invokes
   OnGameSaving's synchronous prefix after native snapshots; whether
   other jobs may still modify inventories; when native listener tasks
   are awaited and target.CommitAsync occurs; loading callbacks
   before entity/session restoration, and exact safe completion signal.
   Return UNKNOWN if global exclusion cannot be established.

4. **Isolated marker-only proof seam:** signature/timing-only design
   for existing private disposable fixture and test driver to check
   listener attachment, synchronous marker capture, a native save
   containing a named project file, same-world reload, copied process B,
   and explicit invalid/missing/wrong-world refusal. No native cargo,
   money, multiplayer or user-facing commands.

Use the already installed game/cache/tools. Up to **24 focused named
types TOTAL** across the traces, targeted new read-only decompilation
permitted. NO game launch, save, feature code, commits, setup changes
or raw proprietary uploads. Return ONE sanitized issue #3 comment
headed BRIDGE-FACTS-005 with version/hash context, four KNOWN/PARTIAL/
UNKNOWN rows, original signatures, evidence confidence, the remaining
proof gaps and the minimum feasible next runtime candidate.
