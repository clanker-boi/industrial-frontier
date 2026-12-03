# R00 ledger command authority

Static API findings for retail 4.0.0.3169 (Steam build 26536832). This
boundary covers Initialize, Advance, Trade and Travel on the simulated
server ledger. ADR-005's physical access, payment, operation evidence and
writer-exclusion gates still apply.

## Installed identity surfaces

| Context | Public identity and mode evidence | R00 decision |
| --- | --- | --- |
| Single player | `IHostedGameSessionProvider` and `IInProcessClientProvider` identify the in-process host route on the exact current server. Both server and client expose `IInProcessClientProvider.LocalClientId`. On the server, `IdentitiesSessionComponent.LocalIdentity`, `TryGetClientFromIdentity(IdentityId)` and `GetClientIds()` let the adapter check the local identity against both providers and refuse other connected clients. | The graphical Debug Menu supplies no sender field. On the server DCS scene the adapter builds LocalHost evidence only from the live in-process binding. The guarded fixture driver supplies Server evidence for its locally configured script. |
| Listen host | The same providers exist for the host, but the local ID describes only the in-process client. Native local-world creation chooses its host visibility using `Keen.Game2.Simulation.GameFeatureConfig.MultiplayerEnabled`. | Refuse listen/multiplayer ledger commands. An option change during a loaded multiplayer session cannot promote it to single player. |
| Dedicated server | `GameSessionDedicatedServerComponent` implements `IServerGameSessionProvider`, and `IGameSession.IsDedicated` identifies a dedicated game session. The installed `IInProcessClientProvider` documentation restricts it to in-process clients and excludes dedicated servers. Native network handlers can receive `ReplicationEventContext.ClientId` and query `IdentitiesSessionComponent.GetIdentityFromClient(ClientId)`. | No local graphical host binding. Dedicated server and remote ledger commands are disabled. Mapping an ID supplied in a payload, or constructing a context with `ForRemoteClient`, does not authenticate it. |

The installed network context exposes public `IsFromClient`, `IsFromServer`,
`IsLocal` and `Session` members for engine network events. No supported
plugin command registration and authenticated connection-to-ledger dispatch
were verified here. Remote caller admission would need that dispatch proof,
renewed identity binding after reconnect, and separate access checks.

## Refusal order

The state machine applies lifecycle and authority checks under the same
writer lock as the transition and publication. A refused request preserves
the current snapshot and revision. Every live ledger state gets a fresh
process-local generation. Leaving the world ends the generation and
reloading the same world and revision creates a new one.

| Condition | Refusal |
| --- | --- |
| Unloaded or client-owned | `NotLoaded` or `NotServer` |
| Session ended | `StaleSessionGeneration` |
| Session starting | `NotReady` |
| Different session generation | `StaleSessionGeneration` |
| Remote client, including an asserted remote ID | `DedicatedRemoteUnsupported` on dedicated, otherwise `RemoteCallerUnsupported` |
| Unknown caller | `UnknownCaller` |
| Listen/multiplayer, dedicated server or unclassified environment | `MultiplayerUnsupported`, `DedicatedServerUnsupported` or `UnknownAuthorityEnvironment` |
| Supported environment without trusted server evidence or a verified nonzero local identity | `UnauthenticatedCaller` |
| Observed revision differs from current revision | `StaleRevision` |
| Authenticated LocalHost or Server, current generation and revision | Apply the existing mode and domain checks |

`-1` is the revision of the Missing snapshot before Initialize. The menu
queues the revision the host saw. The fixture captures a new revision at
each step. Neither increments or refreshes the expected revision on a stale
request. In unsupported environments a loaded pending journal remains
quarantined with its original bytes.
