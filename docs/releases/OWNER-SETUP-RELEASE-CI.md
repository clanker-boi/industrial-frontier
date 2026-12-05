# Owner setup: release builds against reference stubs

One-time setup for `.github/workflows/release.yml`. Only the owner does
these steps. Agents never create the repo, the token, the environment or the
secret, and never push to the stub repo. Background and legal reasoning are in
[HOSTED-CI](../integration/HOSTED-CI.md), under "Release builds against
reference stubs".

## Short version

1. Create a private repo, `clanker-boi/se2-ref-stubs`.
2. Create a fine-grained token: that one repo, Contents read-only.
3. Create the environment `release` in industrial-frontier, with yourself as
   required reviewer and only `v*` tags allowed.
4. Add the token as the environment secret `SE2_REF_STUBS_TOKEN`.
5. On your PC: `scripts/Publish-RefStubs.ps1 -WhatIf`, then run it without
   `-WhatIf`.
6. Push a `v*` tag, then approve the run.
7. Review the draft release and publish it.

## Steps in detail

### 1. Create the private stub repo

- GitHub, New repository. Owner `clanker-boi`, name `se2-ref-stubs`,
  **Private**.
- Leave it empty, or add a README. Do not add collaborators.
- If you choose another name, change `SE2_REF_STUBS_REPO` in
  `.github/workflows/release.yml` and pass `-RepoUrl` to the script.

### 2. Create the read-only token

GitHub, Settings, Developer settings, Personal access tokens, Fine-grained
tokens, Generate new token:

- **Name:** `industrial-frontier release stubs (read)`.
- **Expiration:** your choice, for example 90 days. Renew it in step 4 when it
  expires.
- **Resource owner:** `clanker-boi`.
- **Repository access:** Only select repositories, then `clanker-boi/se2-ref-stubs`.
- **Repository permissions:** Contents **Read-only**. GitHub adds Metadata
  Read-only automatically. Leave everything else at No access.
- **Account permissions:** none.

Copy the token once, for step 4. Do not paste it anywhere else: not in mail,
chat or a file.

### 3. Create the `release` environment

In `clanker-boi/industrial-frontier`: Settings, Environments, New environment,
name `release`. Then:

- **Required reviewers:** add yourself. Leave "Prevent self-review" off,
  because you push the tags yourself.
- **Deployment branches and tags:** Selected branches and tags, then add a
  **tag** rule `v*`. A run from any other ref cannot use the environment.
- Optional: a tag ruleset (Settings, Rules) so that only you can create `v*`
  tags.

### 4. Add the secret

In the same environment: Environment secrets, Add secret.

- Name `SE2_REF_STUBS_TOKEN`.
- Value: the token from step 2.

Use an **environment** secret, not a repository secret. Then only the approved
release job can read it.

### 5. Push the reference stubs from your PC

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
- It adds `builds/<steam build>/` and tags it `steam-<steam build>`.
- It pushes with your own git credentials. GitHub may ask you to sign in once.

If the script warns that `release/se2-reference.json` pins another build,
update that file in a PR first (step 7).

### 6. Release

1. Merge to main and wait for green CI.
2. Tag and push: `git tag v0.1.0` then `git push origin v0.1.0`.
3. Actions, "Release build (reference stubs)": the run waits for you. Select
   Review deployments, then `release`, then Approve.
4. The run builds, checks and creates a **draft** release. The draft holds only
   `IndustrialFrontier-<version>-se2-<game>.zip` and its `.sha256`.
5. Review the draft and publish it.

To rerun by hand: Actions, the release workflow, Run workflow, and pick the
**tag** (not a branch) under "Use workflow from".

### 7. After a game update

1. Let Steam update SE2 and close the game.
2. Run `Publish-RefStubs.ps1 -WhatIf`, then without `-WhatIf`. It pushes a new
   `builds/<new build>/`.
3. In a PR, set `steamBuildId` and `gameVersion` in
   `release/se2-reference.json`. The script prints the values.
4. Tag the patch release.

## If Keen objects

1. Delete the `se2-ref-stubs` repo.
2. Delete the `SE2_REF_STUBS_TOKEN` secret, and revoke the token.
3. Disable or delete `release.yml`.
4. Release with the local script instead (`Publish-IFRelease.ps1`, R00.5
   phase 7). It builds on your PC against the installed game and needs no stubs.
