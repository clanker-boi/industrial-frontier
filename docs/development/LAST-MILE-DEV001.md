# LM-001 - completed lifecycle investigation

Status: superseded by the accepted DEV-001 evidence on issue #1.
Do not repeat this packet merely because an older handoff says the game was not installed.

At clean native revision 63b5143 the local agent reported successful isolated
Cycle (load -> main menu -> reload -> main menu -> exit), Plain (no plugin), and
PluginOnly runs against Steam build 26536832 / assemblies 4.0.0.3169 / .NET 9.0.22.
The report includes ordered transitions, zero logged warnings and observed clean
exit. It is recorded in docs/integration/VALIDATION.md and issue #1, which was
closed as completed. The complete prior local checkpoint is retained in
../history/DEV001-COMPLETE-0540ac5.md (historical sections are not current tasks).

Scope: hidden isolated direct-executable launches, not visual UI approval or
verification of Steam -applaunch. Content-world reload is not player-save
persistence. Engine-queue execution is not proof of inventory authority.

Current assignment is read-only DEV-002a. ChatGPT owns implementation, integration
and CI; a new local packet must request only exact installed-game facts or
execution of a prepared revision. No inventory mutations, save writes, active-game
interference, routine AllowExistingInstances or public self-hosted runner.
