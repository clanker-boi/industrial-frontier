# Owner setup: release builds against reference stubs

One-time setup for `.github/workflows/release.yml`. The lead does the GitHub
setup as `clanker-boi` (the repo owner account), at the owner's request; the
owner remains the required reviewer of every release run. Other agents never
create or change the repo, the deploy key, the environment, the secret or the
ruleset. They push to the stub repo only through `Publish-RefStubs.ps1`, with the
owner's go-ahead for each game update, as clanker-boi. Background and legal reasoning are in
[HOSTED-CI](../integration/HOSTED-CI.md), under "Release builds against
reference stubs".

## Short version

1. Create a private repo, `clanker-boi/se2-ref-stubs`.
2. Add a **read-only SSH deploy key** to that repo. A personal-account repo
   cannot create fine-grained tokens by API, and a deploy key is scoped to the
   one repo anyway.
3. Create the environment `release` in industrial-frontier, with the owner as
   required reviewer and only `v*` tags allowed.
4. Store the deploy key's private half only as the environment secret
   `SE2_REF_STUBS_DEPLOY_KEY`.
5. Add the REQUIRED `v*` tag ruleset: tag create, update and delete restricted
   to repo admins.
6. On the owner's PC: `scripts/Publish-RefStubs.ps1 -WhatIf`, then run it
   without `-WhatIf`. An agent may do this with the owner's go-ahead for each game
   update, as clanker-boi.
7. Push a `v*` tag, then the owner approves the run.
8. Review the draft release and publish it.

## Steps in detail

### 1. Create the private stub repo

- GitHub, New repository. Owner `clanker-boi`, name `se2-ref-stubs`,
  **Private**.
- Leave it empty, or add a README. Do not add collaborators.
- If you choose another name, change `SE2_REF_STUBS_REPO` in
  `.github/workflows/release.yml` and pass `-RepoUrl` to the script.

### 2. Create the read-only deploy key

- Generate a new key pair used for nothing else, for example
  `ssh-keygen -t ed25519 -N "" -C "industrial-frontier release stubs (read)"`,
  in a temporary folder.
- `clanker-boi/se2-ref-stubs`: Settings, Deploy keys, Add deploy key. Paste
  the **public** half. Leave **Allow write access off**.
- Keep the private half only until step 4, then delete the local copy. Do not
  paste it anywhere else: not in mail, chat, a file in a repo or a log.

### 3. Create the `release` environment

In `clanker-boi/industrial-frontier`: Settings, Environments, New environment,
name `release`. Then:

- **Required reviewers:** the owner. Leave "Prevent self-review" off, because
  the owner pushes the tags.
- **Deployment branches and tags:** Selected branches and tags, then add a
  **tag** rule `v*`. A run from any other ref cannot use the environment.

### 4. Add the secret

In the same environment: Environment secrets, Add secret.

- Name `SE2_REF_STUBS_DEPLOY_KEY`.
- Value: the deploy key's **private** half from step 2.

Use an **environment** secret, not a repository secret. Then only the approved
release job can read it. The workflow passes it to the stub checkout as
`ssh-key` with `persist-credentials: false`; `Test-ReleaseWorkflow.ps1` fails
any change that uses a token instead.

### 5. Add the `v*` tag ruleset (required)

Settings, Rules, Rulesets, New tag ruleset, targeting `v*`: restrict creation,
update and deletion, with only repository admins allowed to bypass. Without it
anyone with write access could push a `v*` tag and request a release run; the
environment reviewer would be the only gate. A personal-account repo cannot
grant collaborators admin, so collaborators stay at write and cannot create
release tags. Do not push the first `v*` tag until this ruleset is active.

### 6. Push the reference stubs from the owner's PC

Close Space Engineers 2 first; the script refuses while it runs. In a
checkout of industrial-frontier:

```powershell
pwsh ./scripts/Publish-RefStubs.ps1 -WhatIf
```

- This generates the stubs into the git-ignored `.local/ref-stubs/<build>/`.
- It checks them, builds Player against the real game and against the stubs,
  and requires identical DLLs.
- It then lists the 14 stubs it would push. It pushes nothing.

If that passes:

```powershell
pwsh ./scripts/Publish-RefStubs.ps1
```

- It clones the stub repo into
  `%LOCALAPPDATA%\IndustrialFrontier\se2-ref-stubs` on first use.
- It adds `builds/<steam build>/` and tags it `steam-<steam build>`, or the
  revision tag that `release/se2-reference.json` pins as `refStubTag` (for
  example `steam-26536832-r2`, which replaces the folder in a new commit).
  It refuses a tag that already exists: stub tags are never moved, so older
  releases stay reproducible. The release workflow checks out the pinned tag.
- It pushes with your own git credentials. GitHub may ask you to sign in once.

If the script warns that `release/se2-reference.json` pins another build,
update that file in a PR first (step 8).

### 7. Release

For `v0.1.0`, follow the full checklist in docs/releases/R00.5-INSTALLABLE.md
(phase 7 status). It adds a hidden smoke of the zip built at the commit to be
tagged, before the tag.

1. Merge to main and wait for green CI.
2. Tag that main commit and push: `git tag v0.1.0` then `git push origin v0.1.0`.
3. Actions, "Release build (reference stubs)": the run waits for the owner.
   Select Review deployments, then `release`, then Approve. The run first
   checks that the tag commit is on main and that every `ci.yml` push run for
   it (on main, and the run the tag push itself starts) has finished green.
   Pull request and manual runs do not count. Approve only after the tag's
   `ci.yml` run is green; if the gate refused because a run was still going,
   rerun the workflow.
4. The run builds, checks and creates a **draft** release. The draft holds only
   `IndustrialFrontier-<version>-se2-<game>.zip` and its `.sha256`.
5. Actions, "Release verify", Run workflow with the tag. It must be
   green on the draft.
6. Review the draft and publish it.

To rerun by hand: Actions, the release workflow, Run workflow, and pick the
**tag** (not a branch) under "Use workflow from".

### 8. After a game update

1. Let Steam update SE2 and close the game.
2. Run `Publish-RefStubs.ps1 -WhatIf`, then without `-WhatIf`. It pushes a new
   `builds/<new build>/`. An agent may run these steps with the owner's go-ahead
   for each game update, as clanker-boi.
3. In a PR, set `steamBuildId` and `gameVersion` in
   `release/se2-reference.json`. The script prints the values.
4. Tag the patch release.

## If Keen objects

1. Delete the `se2-ref-stubs` repo.
2. Delete the `SE2_REF_STUBS_DEPLOY_KEY` secret (the deploy key goes with the
   repo).
3. Disable or delete `release.yml`.
4. Release with the local script instead (`Publish-IFRelease.ps1`, R00.5
   phase 7). It builds on your PC against the installed game and needs no stubs.
