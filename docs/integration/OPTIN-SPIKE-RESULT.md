# R00.5 phase 3 - per-world opt-in spike

*Historical spike. Per-world opt-in was chosen and implemented in R00.5 phase
4; see [R00.5](../releases/R00.5-INSTALLABLE.md).*

December 4, 2026. A local hidden retail run on the PC, using disposable worlds
only. It answers questions (a) to (d) of phase 3 in
[R00.5-INSTALLABLE](../releases/R00.5-INSTALLABLE.md). This is research only:
the opt-in design is **not** implemented, and the owner has not yet chosen
between per-world opt-in and a global off-by-default setting. This page is a
sanitized summary. Raw logs, saves and run folders stay on the device. No
Harmony and no patching were used.

## Short answers

| Question | Answer | Evidence |
| --- | --- | --- |
| (a) World or save identity at `ConfigureSession`? | **No.** | Static: signatures below |
| (b) Saved entry, plugin loaded, component not declared | **Silently dropped** on the next save. No load error. | Retail case Withheld |
| (c) Never-initialized save (empty payload), mod absent | **Refused**, the same as an initialized save | Retail case NeverInitialized |
| (d) An alternative with no Harmony | **Declare on saved entry** works on retail. The component is added only when the save holds a ledger entry. | Retail case LateDeclare |

Two further retail facts:

- A world saved with the plugin loaded but the component never declared
  loads without the mod. Its save metadata does list the project bundle, but
  that does not block a plugin-free load (case Untouched).
- Fact (b) means a global off switch on its own **silently destroys** the
  ledger of a world that has one. Any design needs (d).

## Revision, build and environment

- The Dev seams are on branch `local/r01-optin-spike`. The run used clean
  source **f2ed5ed850ef3208ce369f12d06faf6acb94c462**. The commit that records
  this page changes only `docs/`.
- Steam build **26536832**, game assembly **4.0.0.3169**. The retail compile
  had zero warnings and zero errors.
- SHA-256 of the three project DLLs:

  | DLL | SHA-256 (prefix) |
  | --- | --- |
  | Plugin | `C71124BE1F56` |
  | Core | `F14E9203A435` |
  | LedgerDriver | `622F5247FBA1` |

- Every launch used a fresh private `-appData` folder under its own run
  directory, with hidden windows. One game ran at a time.
- Each launch first checked that no SpaceEngineers2 process was running, and
  refused to start if one was.
- Every launch had **0** owned foreground samples, taken every 250 ms.
- No owner save or game data folder was read or written.

## (a) No identity at configure time

These are static facts from the compile-only references and the local API
index. They are signatures and order only, with no code.

- `ISessionConfigurator.ConfigureSession(SessionBuilder)` is the only call our
  `LedgerSessionIndexer` receives.
- `SessionBuilder`'s public surface is: `bool IsServer`,
  `EntityBuilder SessionComponents`, `ServiceLocatorContext.Builder
  ExternalServices`, `SceneBuilder SceneBuilder { get; set; }`,
  `HashSetReader<string> Features` and `WithFeature(string)`. None of these
  names a world, a save, a path or a container.
- Order in `WorldSessionComponent.InitAsync`:
  1. It creates the `SessionBuilder`.
  2. It calls every configurator synchronously: scene, entity, and the
     metadata indexers, which include ours.
  3. Only then, in its async section, does it resolve the world container to
     load and call `LoadWorldSession(container, ..., sessionBuilder, ...)`.
- Order in `LoadWorldSession`:
  1. It logs "Loading save".
  2. It calls `IWorldSessionSaveGameListener.OnGameLoading` on the core
     game-server entity. Attaching a listener there needs a Harmony prefix on
     `CreateBaseGame`
     ([BRIDGE-FACTS-005](BRIDGE-FACTS-005-RESULT.md)), so that route is
     excluded.
  3. It deserializes the entity bundle.
  4. It reads the `sessioncomponents` snapshot, lets the engine add its own
     mission components, and then calls
     `SessionComponentsSnapshot.Apply(ref builder.SessionComponents)`.
  5. It creates the session.
  6. It sets `SaveContainerId` after the load.

So at configure time the save is not yet known, and nothing on the builder
identifies it.

## (b) Withheld: the entry is dropped, with no error

Static view:

- `Apply` walks the **declared** components and replaces each builder with the
  snapshot entry of the matching object-builder type. Entries with no declared
  component are skipped without a message.
- Capture writes only live components.

Retail case **Withheld** (seed run `54b07d7f`, withheld run `bf3449b0`):

| Launch | Plugins | Result |
| --- | --- | --- |
| seed | ledger enabled, Initialize, 8 steps, save | revision 8, payload SHA `820E606ACB8D`, 1360 B |
| withheld | loaded, ledger **not** enabled, component not declared; the driver saves in place | loaded; exit 0, clean, 0 warnings; `sessioncomponents` 22832 B -> 22210 B |
| reload-with-plugin | ledger enabled, on the withheld save | **Missing -> Uninitialized**, with the "saved without the mod" message |
| original-reload | ledger enabled, on the untouched seed copy | Valid/Active, revision 8, same SHA |

The withheld load reached the world and logged nothing. Its in-place save
completed. That save holds no ledger, so the data was lost without any
message. The seed copy that was never loaded withheld kept its ledger intact.

A loaded save did not autosave within 420 s (the first attempt, run
`170fbcc5`, was blocked as LoadedNoSave). So the Dev driver saves the loaded
world itself. It finds the server session through the core scene's GameServer
entity, as the EDGE-003 Cycle driver does.

## (c) Never-initialized saves are refused as well

Static view: the snapshot deserializer throws on an unresolvable component type
in `ComponentInfo.Type`, whatever the payload is. An Uninitialized ledger still
publishes `""`, and the serializer still writes its entry.

Retail case **NeverInitialized** (run `7057e72e`):

- The seed was saved with the ledger enabled and never initialized. Its payload
  is 0 bytes (SHA `E3B0C44298FC`, the empty string), and its metadata lists the
  project bundle.
- The plugin-free load did **not** reach the world. Its engine log shows
  `BinarySerializationException ... sessioncomponents.vrb ... Could not
  deserialize type 'SessionComponentsSnapshot'`, wrapped in "Failed to allocate
  ... (Game Server)". The process exited -1. It left no save, and the loaded
  copy was unchanged.
- With the plugins present, the original copy reloaded as Missing ->
  Uninitialized.

Outcome: **Refused**. Merely saving any world while the component is declared
binds that world to the mod. This is the phase 3 blocker, confirmed for the
current Dev behaviour.

## (d) Alternatives with no Harmony

### Declare on saved entry (tested: works)

Mechanism, as Dev-only seams in this spike:

1. `ConfigureSession` declares nothing, and remembers the server
   `SessionBuilder`.
2. Our custom object-builder serializer runs while the engine deserializes the
   `sessioncomponents` snapshot. That is after configure and before `Apply`, on
   the same builder. When it reads a saved ledger entry, it declares the
   component on the remembered builder.
3. `Apply` then restores the saved builder into the newly declared component.

Retail cases:

- **LateDeclare** (seed `0106c7e4`, late run `b30d3b3c`):
  - The seed holds revision 8.
  - The late launch, with the ledger disabled and declaration armed, showed
    exactly one `savedEntryRead` = `Declared`, before `ledgerInit`.
  - It loaded **Valid/Active at revision 8 with the seed SHA**, ran 2 more
    steps and saved revision 10.
  - The next armed reload read the entry again and loaded Valid with the saved
    SHA.
  - All launches had exit 0, a clean exit and 0 warnings.
- **Untouched** (run `b78dd3aa`):
  - A fresh EmptyWorld with declaration armed showed only `pluginLoaded`: no
    read, no component and no ledger activity.
  - Its autosave (`22113` B of session components) loaded with **no
    plugins**, reaching the world with no load error.
  - That save's metadata still lists the project bundle. Bundle listing comes
    from the plugin being loaded, not from the component, and it does not block
    the plugin-free load.

Risks:

- It depends on an internal order: the snapshot is deserialized before `Apply`,
  on the builder that configure saw. An engine update could change this. A
  retail check per game build would catch it, and a declaration that never
  fires reads as Missing, not as a crash.
- The remembered builder must be cleared once the session starts. Otherwise a
  later deserialization in the same process (another load, or any other
  snapshot read) could declare onto a stale builder. The spike reports
  AlreadyDeclared or NoBuilder for those reads.
- It runs inside the serializer on the engine's load thread. It must stay
  cheap, and it must never throw.
- It cannot **add** the ledger to a world that has no entry yet. That needs an
  Enable flow (below).

### Enable for a new world: one-shot arm, then reload (not tested)

- The session's composition is fixed once it is built. So "Enable" cannot add
  the component to a running session.
- Proposed flow: the player clicks Enable in the panel. That arms a one-shot
  "declare at the next server configure" flag, and the game saves and reloads
  the same world. The first configure consumes the flag. The world then saves
  with an entry, and declare-on-saved-entry keeps it from then on.
- Risk: the arm cannot be bound to a world at configure time, because of (a).
  If the reload does not happen, or the player loads a different world, that
  world gets the component and is bound once saved. Mitigations:
  - Clear the arm on session unload unless our own reload is in flight.
  - After load, compare `SaveContainerId` with the world that armed it, and
    tell the player if they differ.

  Phase 4 needs a retail check of the reload route.

### Global setting, default off (not tested on its own)

- Simple, but every world saved while it is on is bound to the mod.
- Because of (b), turning it **off** silently drops the ledger of every world
  that has one. The next save erases it with no message. Without
  declare-on-saved-entry, that is real data loss.

### Marker file in the save, or a per-world sidecar written on Enable (rejected)

- `ConfigureSession` cannot read either one, because the container is not yet
  resolved (a).
- The only load-time hook that sees the save before the composition is fixed
  is `IWorldSessionSaveGameListener.OnGameLoading` on the core entity, which
  needs Harmony.
- A sidecar read after load is too late to declare the component.
- Writing into the save folder also touches the player's data, for no benefit.

## Recommendation

Use **per-world opt-in**, built on declare-on-saved-entry:

1. **Never** declare the component at configure by default. Remember the server
   builder only.
2. Declare it from the serializer when, and only when, a saved ledger entry is
   read. This meets "always adds it to a world whose save holds it", and
   retail shows it.
3. Enable for a new world is a one-shot arm consumed by an immediate same-world
   save and reload, with the mitigations above. This meets "never adds it to a
   world the player did not enable". The remaining risk is a reload that does
   not land on the same world.
4. Clear the remembered builder and any arm at session start and unload.

If the owner prefers a global setting instead, it must still include step 2.
Otherwise turning it off loses data, per (b). The README warning from Q2 would
then apply only while the setting is on.

Phase 4 should add contract tests for both properties: a fresh world gets
nothing, and a world with a saved entry always gets the component. It also
needs a retail run of the real Enable reload.

## Retail runs

| Case | Suite run | Outcome |
| --- | --- | --- |
| Untouched | `1e17008a` | passed |
| NeverInitialized | `1e17008a` | passed (Refused) |
| LateDeclare | `1e17008a` | passed |
| Withheld | `c80c7b6b` | passed (Dropped) |

All four ran on the build above. The earlier attempts on an intermediate build
(source `c0535bde`) agreed:

- Untouched failed only on a too-strict bundle gate, which is now recorded
  instead of gated. Its plugin-free load succeeded.
- NeverInitialized was Refused.
- LateDeclare passed.
- Withheld was blocked waiting for an autosave, which led to the driver-side
  save.

## Phase 4 follow-up (December 5)

Phase 4 built the product on this result. The Player build declares on a
saved entry (`IF.PlayerLedgerDeclare=on-saved-entry`), and the panel's Enable
flow saves, reloads with a one-shot declare, initializes and saves. Hidden
retail runs: `PlayerFresh` (`7eda05bf`, the Player DLL on a fresh world, with
nothing declared), `LateDeclare` (`31d3d556`) and `EnableFlow` (`4a4ac251`) all
passed. See docs/releases/R00.5-INSTALLABLE.md, "Phase status".

## How to rerun

Dev and retail only, and never part of the default set:

```
scripts/Build-SE2Ledger.ps1
scripts/Test-SE2Lifecycle.ps1 -Mode Ledger -LedgerCase <Untouched|NeverInitialized|Withheld|LateDeclare|EnableFlow> `
    -MarkerBuildInfo <manifest> -MarkerSource <sha> -Run
# PlayerFresh also needs a Build-SE2.ps1 stage of the same clean revision:
scripts/Test-SE2Lifecycle.ps1 -Mode Ledger -LedgerCase PlayerFresh -PlayerBuildDir <stage> `
    -MarkerBuildInfo <manifest> -MarkerSource <sha> -Run
```

Synthetic checks: `tests/scripts/Test-OptInSpikePolicy.ps1`, plus three
contract tests in `LedgerPluginSourceTests`. The Dev seams (`Declare` =
`Withhold` or `OnSavedEntry`) compile away in Player
(`tests/scripts/Test-PlayerBuild.ps1`).
