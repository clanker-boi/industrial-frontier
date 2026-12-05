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

## Update, December 5, 2026

Harmony is not blocked from loading. The one-off probe ([HARMONY-PROBE](../integration/HARMONY-PROBE.md))
found that Lib.Harmony 2.3.6 (Keen's template version) and 2.4.3 both load and patch on 4.0.0.3169.
The render-init module scan then flags `0Harmony.dll` by file name, whatever its version, and Release
builds turn that warning into a `FirstLogMessageException` at shutdown: the crash-report path and
exit -1. The project stays no-Harmony by policy until Keen answers whether this is intended for Hub and
template plugins (see [the Keen message draft](../releases/KEEN-MESSAGE-DRAFT.md)). The policy check
`tests/scripts/Test-MarkerBuildPolicy.ps1` is unchanged.
