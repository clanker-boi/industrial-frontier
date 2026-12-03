# BRIDGE-FACTS-005 — reviewed static retail listener and registration evidence

Source: [edge comment 7361582438](https://github.com/clanker-boi/industrial-frontier/issues/3#issuecomment-7361582438),
Dec 2 2026. Retail game assembly version 4.0.0.3169,
Steam build 26536832; reported game assembly hashes matched the
EDGE-003 manifest. **STATIC source inspection only**: no
compile, runtime game, save, plugin or mutation executed.
Edge inspected 23 full types plus 3 signature-only types:
the latter put it two over the requested 24-type cap
if counted, acknowledged here. No extra sweep is requested.

## Listener attachment / metadata

`GameWorldBuilder.CreateBaseGame(ref EntityBuilder,bool,int,bool)`
is public. The in-process server builder calls this before
instantiating the core game-server entity; a listener added
after entity allocation misses `WorldSessionComponent`'s
load-time `Entity.ForEach(IWorldSessionSaveGameListener)` scan.
`EntityBuilder.WithComponent<T>` makes an actual component
instance available; merely indexing the type does not attach it.
An opt-in server-only Harmony **prefix** on CreateBaseGame is a
plausible path, but remains untested in game. Prefix rather than
postfix prevents reliance on listener [Init] order.

`RuntimeComponentInfo.For` uses an `IndexedComponent` metadata
index, generated module attribute entries and the
`[assembly: IndexMetadata]` context. `PluginHost` pushes
the selected plugin assembly into the metadata manager
before engine scene creation. `ModuleIndexedAttributes`
must list plugin component types: inherited class attributes
alone are insufficient. Remaining runtime proof: the
metadata index actually includes this plugin component.

## Raw native container file API

`IWorldSessionSaveGameListener.OnGameSaving` receives
`EntityContainerSerializer<WorldSessionSaveGameMetaData>`,
with `Container : IEntityContainerAdapter<T>`.
`OpenWriteStream("if-marker")` writes a raw blob
whose FileContainerAdapter path appends `.vrb`.
`TryOpenReadStream("if-marker")` returns the file
or null when missing, without requiring a custom project
`ISerializable` type-table registration. `WriteFileWithEOB`
is specifically unsuitable for raw JSON.

Save captures entity/offloading/session snapshots,
then synchronously calls listener prefix, then performs
asynchronous write; listener tasks are awaited before
container `CommitAsync`. The file shares native container
publication, but this does **not** prove simultaneous capture
against other native inventory writers. The edge found a
save-result bug: on multiple listener/native task faults
wrapped in AggregateException, the commit can be skipped
while the completion source reports success. Require actual
committed file, end-to-end save acceptance and clean shutdown.

Load listener tasks start BEFORE entity/session restore;
their async continuations may finish after restoration.
Never apply project state directly in OnGameLoading.
This is a proof-of-file route only.

### Boundaries

No runtime attachment, compiled ABI, indexed-type acceptance,
writer exclusion, trusted world GUID, authenticated transport,
native inventory mutation, credit or trading approval.
The private marker test is intentionally not gameplay.
