# ADR-009 - multiplayer through a ledger session adapter seam

December 4, 2026. Status: Proposed. Docs only; no code, schema or release
gate changes. Production multiplayer stays an R00 non-goal. Requested by the
user (signed lan-mail thread
20261204-2055-industrial-frontier-performance-write-up, 0009-user.windows-tui):
build with multiplayer in mind, in a way that admits any multiplayer
implementation, first-class included. Builds on [Authority](../development/AUTHORITY.md),
ADR-005, ADR-006 and ADR-007.

## What exists

- One write gate. `LedgerCommandAuthority.Check` takes a `LedgerCommandContext`
  (`LedgerCaller`, `SessionGeneration`, `ExpectedRevision`), the
  `LedgerAuthorityEnvironment` and the live generation and revision.
  `LedgerSessionState` runs it under the writer lock and publishes one
  immutable snapshot. A refusal leaves snapshot and revision unchanged.
- Caller evidence comes from a trusted in-process resolver, never from a
  request. Today the only resolver is `LedgerHostCommands.ResolveCaller`
  (in-process client ID, `IdentitiesSessionComponent.LocalIdentity`, exactly
  one connected client). The guarded fixture supplies `AuthenticatedServer`.
- `LedgerSessionComponent.ClassifyAuthority` maps the session to
  SinglePlayer, ListenServer, Multiplayer, DedicatedServer or Unknown. Every
  value except SinglePlayer refuses (`MultiplayerUnsupported`,
  `DedicatedServerUnsupported`, `UnknownAuthorityEnvironment`). Any
  `RemoteClient` caller refuses (`RemoteCallerUnsupported`,
  `DedicatedRemoteUnsupported`). Clients run in `Client` mode: never decode,
  write or arbitrate (ADR-007).
- Idempotency is partial. `FrontierTrade.CommandId` dedups through the receipt
  journal in the saved ledger: a replay returns the original receipt, a reused
  ID with a different intent is rejected, and a full journal refuses rather
  than drop replay protection. Initialize and Advance carry no operation ID.

## Decision

Keep one write gate and one writer. Put everything that differs between
multiplayer implementations behind an adapter seam in the engine-free
`IndustrialFrontier.SE2` assembly. The core and the ledger never reference a
multiplayer implementation. Names below are proposals.

| Seam | Supplies | Today's equivalent |
| --- | --- | --- |
| `ILedgerHostRole` | Whether this process is the authoritative server, the `LedgerAuthorityEnvironment` it attests, and whether its session is still live | `ClassifyAuthority` + `FindHost` gates |
| `ILedgerPlayerIdentity` | A stable, namespaced `LedgerPlayerId` (for example `steam:<id>`) for the sender of a received message, rebound after reconnect; never read from the payload | `ResolveCaller` |
| `ILedgerPermissionFacts` | Ownership, faction and admin facts for a player against a project binding (station, account) | none; ADR-005 access checks |
| `ILedgerIntentTransport` | Client to server intent delivery with a transport-authenticated sender; server to client receipts, revision notices and a join snapshot | none |

An adapter implements all four and declares an ID, version and capabilities.
At most one adapter is active per session. Two candidates, or an adapter
whose claimed environment disagrees with `ClassifyAuthority`, gives Unknown.

### Write path

1. A client builds a `LedgerIntent`: operation ID (GUID), action and
   arguments, observed `SessionGeneration` and `ExpectedRevision`. It holds no
   identity field the server trusts.
2. The transport delivers it on the server with the sender it authenticated.
   `ILedgerPlayerIdentity` maps sender to `LedgerPlayerId` or refuses.
3. The server builds a `LedgerCommandContext` with a new caller source
   (proposed `AdapterPlayer`, carrying player ID and adapter ID) and calls the
   same `LedgerSessionState` command under the writer lock.
4. Order under the lock: lifecycle, generation, caller and environment (as
   today), then operation-ID lookup, then permission, then revision, then domain.
   A known operation ID with an identical intent returns its stored receipt and
   does not apply again, even if the revision has moved. A known ID with a
   different intent or player refuses.
5. The server publishes the snapshot and broadcasts the receipt or refusal
   to the sender and a revision notice to everyone. Clients render it read-only.

The host's own player goes through the same path through a loopback transport.
Tick advance becomes server-owned scheduling, not a client intent.

### Refusal mapping

| Condition | Refusal |
| --- | --- |
| No adapter, or adapter not active for this session | Unchanged: `MultiplayerUnsupported`, `DedicatedServerUnsupported`, `UnknownAuthorityEnvironment`, `RemoteCallerUnsupported` |
| Process is not the attested server | `NotServer` |
| Intent from a previous generation (reload, rejoin) | `StaleSessionGeneration`; the client resyncs and resends with the SAME operation ID |
| Sender unbound, reconnect not yet rebound, or adapter cannot attest | `UnknownCaller` / `UnauthenticatedCaller` |
| Player lacks ownership or permission | new `PermissionDenied` |
| Operation ID reused for a different intent | new `ConflictingOperation` |
| Replay of an applied operation | Not a refusal: the original receipt |
| Operation journal full | new `OperationJournalFull`; writes stop, nothing is evicted |
| Observed revision differs | `StaleRevision` |

Unsupported stays the default. The null adapter is today's behavior byte for
byte. An adapter can only widen admission for the environment it attests, and
only after its own evidence round (as AUTHORITY.md did for single player).

## Targets, in order

1. **Keen official co-op**, first-class. VS4 "Coop Multiplayer & NPCs":
   4-player, player hosting only, dedicated servers later, target
   November/December 2026
   ([dev diary, June 11 2026](https://2.spaceengineersgame.com/mareks-dev-diary-june-11-2026/)).
   Candidate surfaces are those already listed in AUTHORITY.md: network context
   `IsFromClient`/`Session`, `ReplicationEventContext.ClientId`,
   `IdentitiesSessionComponent.GetIdentityFromClient`. No supported plugin
   message registration or authenticated dispatch is verified. This adapter
   ships inside the plugin, because it uses only game references.
2. **Community plugins**, as separate adapter assemblies that reference
   `IndustrialFrontier.SE2` and the community plugin. The main plugin never
   references them.
   - SE2 Online by yellow51 ([source](https://github.com/malatsch/SE2Online),
     [site](https://se2.online/)): open source, free and non-commercial. Its site
     lists Steam Networking P2P hosting, IP or Steam-ID join and a headless
     dedicated server, and requires a Steam account. Its repository has client,
     server and peer transport classes, and its project file references
     Lib.Harmony and Krafs.Publicizer. Neither the site nor the source tree
     shows a public extension API. If it reuses the engine's client and identity
     components, the Keen adapter may cover it. Otherwise it needs a published
     hook from that project.
   - Tether (`github.com/Blean69/SE2-Tether`): the repository returned 404 on
     December 4, 2026. Revisit when it is public.
3. **SE2MP** (closed source, licensed hosting): compatible if it exposes the
   engine's identity and session surfaces or a documented API. Never a
   dependency, and no reverse engineering.

Repositories were skimmed for structure and public statements only. No
third-party or decompiled game code informs this ADR.

## Constraints carried forward

- No Harmony or runtime patching (ADR-006). An adapter that needs patching
  to obtain identity or transport is out. The target stays unsupported.
- The ledger stays in the save, server-only (ADR-007). Player IDs, ownership
  and the operation journal live in the core WorldLedger payload as plain
  values. Adding them is a codec version bump, which older builds read as
  FutureVersion (Rejected, preserved).
- Adapters add no serialized session component or object-builder type.
  EDGE-015 showed that a missing builder type blocks the load. Removing an
  adapter mod must leave the world loadable. Without an adapter the session
  classifies as Multiplayer or Unknown and is read-only. A save reopened in
  single player works as today. Namespaced player IDs keep ownership
  portable between adapters that share an ID namespace (Steam).
- Dedicated servers: the server has no local player. Every player is an
  adapter player, and the host caller is `Server`. VS4 has no dedicated server.
  Its arrival reopens `DedicatedServerUnsupported` separately.
- Save and load: a reload creates a new generation. Persisted operation IDs
  catch retries across reload. Save capture stays lock-free on the published
  snapshot.
- Join in progress: on join the server sends the current snapshot view
  (bounded by the 4 MiB cap, chunked if the transport needs it), then ordered
  revision notices. A gap or a generation change triggers a full resync.
  Clients never adopt a replicated payload as authority.
- ADR-005 gates stay. Multiplayer does not relax native writer exclusion or
  checkpoint coupling for physical effects. The seam governs the simulated
  ledger first.

## Test strategy

- Contract tests (`IndustrialFrontier.SE2.ContractTests`): a
  `FakeLedgerSessionAdapter` with one host and two simulated clients over an
  in-memory transport that can duplicate, drop, delay and reorder. Cases:
  null adapter equals today's refusals; forged identity in the payload ignored;
  unbound and post-reconnect unbound sender refused; permission denied;
  stale generation then resend with the same ID applies once; stale revision;
  replay after revision moved returns the original receipt; conflicting reuse
  refused; concurrent intents from both clients serialize with no
  duplication; journal full stops writes; save, reload and replay still dedup;
  adapter removed gives read-only; two adapters give Unknown.
- Retail: once VS4 (or another implementation) is installed, a separate
  AUTHORITY-style static findings note, then one guarded device case with
  host and joined client on disposable worlds. Device workflow rules apply.

## Open questions

- Can a plugin register its own messages on Keen's co-op transport, or bind
  to native replication of a server-only component's view? Unknown until VS4
  ships.
- Two retail instances need two licensed accounts and isolated `-appData`.
  How do we run the client side of the device case?
- Operation journal bound and retention, given the 4 MiB cap and the existing
  `MaxReceipts` rule.
- Permission model: per-station owner, faction or host-admin only for R01?
- Whether a published community API is likely. If not, SE2 Online rides on
  the Keen adapter or stays unsupported.

## Phased plan

1. This ADR (Proposed). No behavior change.
2. Engine-free seam types, null adapter, fake adapter and contract tests. R00
   behavior is unchanged and pinned by tests. Landed as R01 task E8:
   `src/IndustrialFrontier.SE2/LedgerSessionAdapter.cs` (the four seams,
   `LedgerPlayerId`, `LedgerIntent`, the null adapter, adapter selection and
   intent admission) and `LedgerSessionAdapterTests`. Nothing is wired into
   the plugin. An admitted intent still carries a `RemoteClient` caller, so
   today's gate refuses it in every environment. No refusal values were
   added: `PermissionDenied`, `ConflictingOperation` and
   `OperationJournalFull` arrive with phase 3, and so do the test-strategy
   cases that need operation IDs (resend after stale generation, replay
   after the revision moved, conflicting reuse, journal full).
3. Operation IDs for every ledger action and a persisted journal (codec version bump).
4. After VS4 ships: static findings, then the Keen co-op adapter behind an
   opt-in flag, then a retail case.
5. Community adapters where they expose identity and transport without patching.
6. Dedicated servers once Keen or an adapter provides them.
