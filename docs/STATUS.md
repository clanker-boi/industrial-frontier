# Industrial Frontier - First Claim and returned bridge facts

December 2, 2026. This checkpoint is on PR #25 / chatgpt/r02-first-claim-preview.
Use main after merge; refresh live PR/CI before assuming a head is integrated.
Start with AGENTS.md. Temporary chat is not project memory.

## Baseline and accepted native evidence

Main at session entry was **167bc4b3f271187f3ff54d37d47feca95892b9ec**, PR #24 merged.
Its post-merge run **46975335466 passed**. PRs #18/#20/#22/#23/#24 are integrated;
old component PRs #16/#17/#19/#21 were superseded, not lost. Never merge them again.

EDGE-003 all-seven-case results remain tied to clean8a2f0de, game4.0.0.3169 /
Steam26536832. Read docs/integration/EDGE-003-RESULT.md. No successful cases are
requested again for cloud implementation or Markdown updates. The separate original
PC file-replacement symptom was not reproduced; classified bounded retry regressions
passed in #24, not a claim that its exact root cause was discovered.

## Playable cloud work: PR #25

Executable **43add3d5181ab08425f37dbcb4398c1cdf387b05** passed all four jobs in
**46980161644**. Downloaded Windows test-results TRX contains **162 core tests
(27 new claim cases), 94 source-contract tests; zero failures**. Both package
consumers now run four modes without checkout or rebuild. Earlier domain source
bcc0cf6 also passed four jobs in46979273165; that older pass did not cover the CLI.

Implemented a separate **--claims / --claims-demo** authored preview: two existing
markets, finite Safe Field/Iron Ridge deposits, discovery, funded rival progress,
player beacon investment, permanent paid access to a finite rival deposit, and
mining/haul/sell paths. Clock, failed-command immutability, conserved credits/materials,
strict world-bound saves and full-intent replay cover all actions. Existing modes
and formats remain unchanged. Read docs/mechanics/TERR-001-PREVIEW.md.

Fresh-process package checks cover early secure/negotiated/safe routes, saved
in-progress rival claims, duplicate claim/access/sale, finite depletion, rejected
commands and invalid loads preserving current state. A 500-command seeded test
checks accounting and replay with reloads. The source/package demo checks all
three profitable deliveries. No native mining/ownership, faction AI or R02 pass.

## New edge report received during this work

[BRIDGE-FACTS-004](https://github.com/clanker-boi/industrial-frontier/issues/2#issuecomment-7359924195)
returned twelve-type cached metadata inspection. Installed nine-assembly hashes
reportedly match EDGE-003; it is static evidence, not runtime verification. Do not
ask the agent to repeat the original five rows or these three traces.

Important correction: allowPartial=false is NOT atomic. An explicit amount is
needed to avoid the amount=null partial path; mass-only preflight can miss stack
limits/non-stackable cases, allowing source debit followed by zero return. No
rollback or durable operation witness was established. LocalIdentity offers a
single-player host lead, not a dedicated-server/network authentication proof.
Serializer/type-model/indexer registration, trusted network-story discovery and
save/DCS ordering relative to jobs remain unresolved. Do not invent those hooks.

Cloud **PR #26 / chatgpt/bridge-transfer-preflight**, initial e2386c9, implements
pure exact-amount/mass/spare-slot and permission/filter review plus conservative
post-call diagnostics. No native executor, retry or payment commit is exposed.
Its separate exact-head tests/docs are in progress; refresh live results. This
lane is deliberately separate from the playable campaign. No PC task is added.

## Next work and standing limits

Finish/check #25's documentation-only head and merge after green; review #26 CI,
record the returned metadata/corrections and integrate without losing either lane.
Ordinary coding/review/CI remain cloud-owned. No executable EDGE-004 packet has
been prepared. Next native proof is minimal marker/denial behavior only after
registration and synchronization contracts are known; preserve ADR-005's gates.

R00, DEV-002 authority/mutation, DEV-003 project checkpoint binding and native
R01/R02 remain incomplete. Public record/JSON validation is not authentication;
post-read quantities are not durable operation evidence. Current native Plugin and
Playtest source/launchers were not changed by the campaign or contract-only work.

All cloud writes use **2clanker2furious**, never SensorOps. Preserve local branches,
failed reports and in-flight pins. No game DLLs/raw decompilation/logs/saves/private
paths in repo or artifacts. No self-hosted PC runner, game interruption or unapproved
settings/tools. The sandbox has no dotnet/pwsh: passes above are inspected hosted
runs, not local execution. Update actual commits/tests/next task before stopping.
