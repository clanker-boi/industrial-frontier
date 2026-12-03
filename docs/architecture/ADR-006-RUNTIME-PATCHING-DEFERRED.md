# ADR-006 - runtime patching deferred; supported session-component route

December 3, 2026. Status: accepted. Recorded at the user's request
(signed LAN-mail thread 20261203-0425-industrial-frontier-lead-plan-dropping-h, 0008-user.phone).

## Decision

- Harmony is dropped from the production path. On SE2 4.0.0.3169, the game
  flags `0Harmony.dll` as a blacklisted module, and shutdown then fails via
  `FirstLogMessageException` (EDGE-008).
- The plan of record is the supported session-component ("sidecar") route: an
  `ISessionConfigurator` indexer, a `SessionComponent`, and a serialized object
  builder. The SessionMarker probe tests this route.
- An opt-in, dev-only runtime patcher (Harmony or home-grown) is DEFERRED as an
  option. Revisit it only if the supported route cannot meet a specific, concrete need.
  It would never ship enabled by default, and it would not be built to evade the
  game's module blacklist.
