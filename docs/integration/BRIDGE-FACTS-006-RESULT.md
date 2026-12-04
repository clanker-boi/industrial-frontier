# BRIDGE-FACTS-006 — reviewed static save scheduling and load-readiness evidence

Source: [edge comment 7363035462](https://github.com/clanker-boi/industrial-frontier/issues/3#issuecomment-7363035462),
Dec 2 2026. Steam build 26536832, game 4.0.0.3169,
hash-matched assemblies (including VRage.Multiplayer).
Fourteen focused types in the local decompilation/cache,
no runtime game, save, project code, patch, compile, or
mutation. STATIC only.

## Save capture vs other native writers — NOT established

In-process `IGameServer.TrySaveGame(string?)` passes through
a network story, `MoveTo.Server(null)`, then
`InProcessGameServerSessionComponent.SaveGameImplementation`
and `WorldSessionComponent.TrySaveWorldSession`.
The concrete in-process narrator/queue that resumes after
`MoveTo.Server` is UNKNOWN. Native save performs multiple
ordinary awaits before the synchronous snapshot/callback
pass and **does not visibly acquire a DCS/job write barrier**.

The per-scene DCS continuation queue is sequential and runs
after that tick's job groups. IF the save callback runs on
the correct server scene queue, this gives ordering relative
to that scene's jobs, NOT proof against other scenes, other
writer threads or replication workers. Even observing a
matching managed thread alone is inadequate proof of
GLOBAL writer exclusion. No physical cargo or account writes
may use this assumption.

Potential read-only runtime observation (for a later
private test) can record current queue/debug name,
server Scene.IsCurrentThreadDCS(), worker-pool status
and managed thread ID during save, compared with a
server scene read tick; this narrows evidence but does
not globally prove that all writer paths are excluded.

## Listener construction and readiness

Core `EntityAllocator.BuildOne` creates and attaches all
component instances BEFORE invoking [Init] passes, so
`Entity.ForEach(IWorldSessionSaveGameListener)` can see a
component whose [Init] has not run. The project should
attach via the builder prefix and avoid dependence on
a listener's own [Init] or async instance lifetime.

`GameCoreSerializer.RegisterDynamicComposite` does not
add a custom plugin object-builder type table in this path;
the raw named-file listener does not need a custom
ISerializable object builder. `Component` has an inherited
EntityLifetimeAdapter, but exact per-type lifetime metadata
indexing is unproven. Cloud's PR#29 now keeps the listener
`this` entirely out of asynchronous continuations using
static helpers; no new lifetime claim is made.

`WorldSessionComponent.LoadWorldSession` awaits listener
tasks before returning. Then `SessionMarshal.MarkReadyForSimulation`
invokes session-component OnSessionLoaded hooks. The
earliest native completed-restore signal is after
listener completion. A test controller may require
`WorldSessionComponent.OwnedSession` and
`OnSessionLoaded` evidence before acceptance; a
stale listener file-status alone is not valid.

## Still open

Retail compile; plugin type indexing and runtime attachment,
actual Save/load/copy-processB observations; authentic
world identity and global writer exclusion. No native
inventory transfers, physical payment or multiplayer.
