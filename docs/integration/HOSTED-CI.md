# Hosted-only CI

Status: configured source-level contract tests on every PR (not a retail plugin build or in-game validation), plus a release-only build against reference stubs (below).

## Normal workflow

GitHub-hosted Windows and Linux runners build the headless solution and compile the actual lifecycle plugin source into a **test-only** assembly against minimal original test doubles based on Keen's publicly documented prototype API. The tests exercise bootstrap handling, dispatch, attach/detach, single-player session discovery, duplicate queue prevention, error recovery and disposal.

Test doubles intentionally do not reproduce actual assembly identities, ABI, engine timing, native dependencies or game behavior. The contract test DLL is not a plugin. Never deploy it. The only downloadable CI build is the standalone workbench. Retail plugin and integration evidence remain separate from hosted CI.

CI invokes scripts/Test-Headless.ps1 -Publish and executes the actual published workbench DLL. It checks Steam discovery, assembly metadata, stage-path safety and diagnostic summaries against an original synthetic Steam layout using project-owned DLLs. Windows checks PowerShell 5.1 as well as PowerShell 7; Linux checks PowerShell 7. Fixtures never launch a retail executable and are not uploaded.

## Release builds against reference stubs (release-only route)

Status: in use (`.github/workflows/release.yml`); it built releases v0.1.0 to
v0.2.3. The one-time setup is recorded in
[OWNER-SETUP-RELEASE-CI](../releases/OWNER-SETUP-RELEASE-CI.md). Pull requests
still use only the original doubles above.

**What it is.** The real Player plugin is built on a hosted runner against
**reference stubs (metadata only)** of the 14 game assemblies it compiles
against. A stub has the public API surface of one game assembly: type and
member signatures, with no IL method bodies, no resources and no field data.
The game DLLs themselves never leave the owner's PC.

**How it works.**

1. On the owner's PC, `scripts/Publish-RefStubs.ps1` reads the
   `GameAssembly` list from the plugin project. It generates one stub per
   assembly with the pinned JetBrains Refasmer (`.config/dotnet-tools.json`,
   `-r -p`: reference assembly, public types only).
   - It checks each stub: no bodies, no resources, no field data, public types
     only, and the game's own name, version and public key token. Avalonia is
     strong-named (`c8d484a7012f9a8b`), and the token is kept.
   - It builds Player twice, deterministically: once against the real install
     and once against only the stubs. The two DLLs must be byte-identical.
   - Only then does it push the stubs and `ref-stubs.json` to the private repo,
     in `builds/<steam build>/` with tag `steam-<steam build>`. It uses the
     git credentials of the account running it: the owner's, or clanker-boi
     when an agent runs it with the owner's go-ahead for each game update.
2. A `v*` tag, or a manual run from a `v*` tag, starts `release.yml`. The job
   waits in the protected `release` environment until the owner approves it.
3. After approval, the job checks out the private repo at the tag for the Steam
   build pinned in `release/se2-reference.json`. It uses a read-only SSH deploy
   key of that one repo (`ssh-key`, never a token). The private half exists only
   as the `release` environment secret `SE2_REF_STUBS_DEPLOY_KEY`. The lead set
   this up as `clanker-boi`: the deploy key on `clanker-boi/se2-ref-stubs`, the
   environment with the owner as required reviewer, and a `v*` tag ruleset that
   restricts tag create, update and delete to repo admins. A personal-account
   repo cannot grant collaborators admin, so collaborators stay at write and
   cannot create release tags.
4. `scripts/Build-IFRelease.ps1` re-checks the stub folder and builds Player
   with `IFReferenceStubs=true`. In that mode the project passes only the stubs
   to the compiler and needs no `SpaceEngineers2.exe`. The script checks the
   plugin metadata, packages the zip and runs `Test-PlayerBuild.ps1` and
   `Test-PlayerPackage.ps1`.
5. The job creates a **draft** release that holds only our zip and its
   `.sha256`. It then deletes the stub folder, in a step that always runs.

**What never happens.**

- The workflow never runs for `pull_request` or `pull_request_target`.
- No `actions/cache` and no `upload-artifact`. Artifacts on this public repo can
  be downloaded by anyone signed in to GitHub.
- The stubs never go into a log, the release or this repo.
- Only `Publish-RefStubs.ps1` pushes to the private repo, run by the owner or by an
  agent with the owner's go-ahead for each game update, as clanker-boi. Nothing
  prints the deploy key.

`tests/scripts/Test-ReleaseWorkflow.ps1` and `tests/scripts/Test-RefStubs.ps1`
enforce this on every PR.

**Verified on December 5, 2026** with Steam build 26536832 (4.0.0.3169), using
`-Verify` only: nothing was pushed. All 14 stubs passed the checks. Player
built against the stubs was byte-identical to Player built against the
install, with and without the phase 6 version metadata.
- No game assembly grants `InternalsVisibleTo` to an IndustrialFrontier
  assembly, so the plugin needs no internals.
- Refasmer 2.0.3 aborts on five of these assemblies in public mode ("Unknown
  type in signature"). Its `--all` mode works, but it keeps private
  declarations and field data. So the pin is 1.0.33, which handles all 14 in
  public mode.

**Legal reasoning.** EULA 9A.1 says references to game assemblies "must
resolve against a lawful local installation". The owner reads "local" as local
to the build, lawfully owned. The owner approved this route in signed lan-mail
REF 20261204-2331-industrial-frontier-the-install-plan-is, messages 0012 and
0014. The safeguards:

- Only metadata-only stubs are stored, not the game's assemblies. Stubs are
  generated from the owner's own lawful install.
- They are kept in a private repo that only the owner and this one workflow
  can read. They are never distributed, published or shipped.
- The release zip still ships no game files. 9A.3 is unchanged.

Keen will be told through the owner's message
([KEEN-MESSAGE-DRAFT](../releases/KEEN-MESSAGE-DRAFT.md)). If Keen objects:

1. delete the private stub repo, its deploy key and the
   `SE2_REF_STUBS_DEPLOY_KEY` secret;
2. delete or disable `release.yml`;
3. go back to the owner-run local release script, `Publish-IFRelease.ps1`
   (phase 7 of R00.5-INSTALLABLE). That route stays documented and working, and
   it needs no stubs.

**Fallback.** The local release script remains the fallback at all times. It
builds against the installed game on the owner's PC and uploads a draft with
`gh`.

The release run also checks the DLLs from the packaged zip against the same stubs with the offline compatibility
check before it creates the draft. A break fails the release. See [GAME-COMPAT.md](GAME-COMPAT.md).

## Other hosted routes (not used)

Do not put game files in this repository, public or private packages, caches,
Actions artifacts, mail or chat. The reference-stub route above is the only
exception, and it is limited to metadata-only stubs in the owner's private
repo.

A Steam download on an ephemeral runner under a licensed account was also
considered. Do not bypass ownership or Steam Guard. A full Windows install is
about 55 GiB, and a standard runner has 14 GB of SSD. Selective depot downloads
would need an entitled account and a personal credential in a public-repo
workflow. No such workflow is enabled.

A successful retail compile does not prove a GPU game will launch on an ephemeral runner. Runtime tests remain separate; the existing local build script is a one-time on-demand fallback, not a self-hosted runner requirement.

References:
- [Keen Prototype Hub](https://2.spaceengineersgame.com/prototypes/)
- [GitHub-hosted runner specifications](https://docs.github.com/en/actions/reference/runners/github-hosted-runners)
- [Steam depot sizes](https://steamdb.info/app/1133870/depots/)
- [DepotDownloader filelist support](https://github.com/SteamRE/DepotDownloader)
