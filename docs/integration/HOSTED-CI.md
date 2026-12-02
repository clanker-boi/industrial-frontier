# Hosted-only CI

Status: configured source-level contract tests; not a retail plugin build or in-game validation.

## Normal workflow

GitHub-hosted Windows and Linux runners build the headless solution and compile the actual lifecycle plugin source into a **test-only** assembly against minimal original test doubles based on Keen's publicly documented prototype API. The tests exercise bootstrap handling, dispatch, attach/detach, single-player session discovery, duplicate queue prevention, error recovery and disposal.

Test doubles intentionally do not reproduce actual assembly identities, ABI, engine timing, native dependencies or game behavior. The contract test DLL is not a plugin. Never deploy it. The only downloadable CI build is the standalone workbench. Retail plugin and integration evidence remain separate R00 gates.

CI invokes scripts/Test-Headless.ps1 -Publish and executes the actual published workbench DLL. It checks Steam discovery, assembly metadata, stage-path safety and diagnostic summaries against an original synthetic Steam layout using project-owned DLLs. Windows checks PowerShell 5.1 as well as PowerShell 7; Linux checks PowerShell 7. Fixtures never launch a retail executable and are not uploaded.

## Real retail compilation on hosted infrastructure

Keen's [EULA section 9A](https://2.spaceengineersgame.com/eula/) permits original plugins compiled against a lawful local installation, but not uploading or redistributing the game installation or assemblies. Do not put game files in this repository, private packages, caches, Actions artifacts, or the chat. A separately authorized SDK or reference package would remove this obstacle.

A possible future hosted route is direct acquisition from Steam on an ephemeral runner under a licensed account. Do not bypass ownership or Steam Guard. A full Windows install is roughly 55 GiB and the standard GitHub runner specification lists 14 GB SSD, so this is not a dependable stock-runner solution. Selective Steam depot downloads via DepotDownloader can reduce storage, but must use an entitled account and require confirmation that the resulting layout qualifies under Keen's terms. Do not put a personal Steam password or long-lived login token into a public-repo workflow; no such workflow is enabled. A larger hosted runner plus a legitimate Steam installation is another potential option if the account supports it.

A successful retail compile does not prove a GPU game will launch on an ephemeral runner. Runtime tests remain separate; the existing local build script is a one-time on-demand fallback, not a self-hosted runner requirement.

References:
- [Keen Prototype Hub](https://2.spaceengineersgame.com/prototypes/)
- [GitHub-hosted runner specifications](https://docs.github.com/en/actions/reference/runners/github-hosted-runners)
- [Steam depot sizes](https://steamdb.info/app/1133870/depots/)
- [DepotDownloader filelist support](https://github.com/SteamRE/DepotDownloader)
