# Releasing Blast

This guide describes how Blast is released to NuGet and GitHub Releases, and the one-time repository and external setup required before the first release runs.

## Overview

Releases follow the shared [`chinmina/.github`](https://github.com/chinmina/.github) release pipeline pattern, adapted for .NET / NuGet where `goreleaser-release.yml` does not apply:

1. **Conventional Commits on `main`** drive version selection. Pull request titles are checked by `.github/workflows/pr-title.yml` (calling `chinmina/.github/.github/workflows/conventional-pr-title.yml@verified-actions`) and merged via squash merge only.
2. **Release PR and draft release** are managed by `.github/workflows/release-please.yml`, which calls `chinmina/.github/.github/workflows/release-please.yml@verified-actions` using the keyless `octo-sts` token source in the `automation` environment.
   - Merging commits to `main` opens or updates a Release PR.
   - Merging the Release PR creates a **draft** GitHub Release and pushes its `v*` tag using the minted `octo-sts` installation token (so the tag push triggers downstream workflows).
3. **Build, attest, and publish** run in `.github/workflows/release.yml` on `v*` tag pushes, in the `release` environment:
   - Mints a scoped `contents: write` GitHub token via `octo-sts` (`release-Blast`).
   - Runs `just test` and `just pack <version>` with `--locked-mode` restore, verifying `lib/netstandard2.0/Blast.dll`, `lib/net8.0/Blast.dll`, `lib/net10.0/Blast.dll`, `README.md`, and the `.snupkg` symbol package.
   - Generates `checksums.txt` and records keyless SLSA build provenance attestations (`actions/attest`) for the `.nupkg` and `.snupkg`.
   - Uploads `.nupkg`, `.snupkg`, and `checksums.txt` to the draft GitHub Release (`--clobber`).
   - Authenticates to nuget.org via **NuGet Trusted Publishing (OIDC)** (`NuGet/login`) and pushes the package (plus paired `.snupkg`) with `--skip-duplicate`.
   - Flips the draft GitHub Release to published last, so nothing is downloadable before provenance exists and the release stays compatible with [immutable releases](https://docs.github.com/en/code-security/supply-chain-security/understanding-your-software-supply-chain/immutable-releases).

## Environments

Blast uses the same two standard GitHub Environments as `chinmina/.github`, with no stored secrets:

| Environment | Used by | Deployment policy | Variables / Secrets |
| ----------- | ------- | ----------------- | ------------------- |
| `automation` | `.github/workflows/release-please.yml` (via `chinmina/.github`) | Branch `main` (`type=branch`) | None (keyless `octo-sts`) |
| `release` | `.github/workflows/release.yml` | Tags `v*` (`type=tag`) | Variable `NUGET_USER` (nuget.org account username); no secrets |

## One-time setup

Perform these steps once before merging the first Release PR.

### 1. Repository merge settings

Configure `jamestelfer/Blast` to allow squash merges only, using the PR title as the commit title:

```sh
gh api --method PATCH repos/jamestelfer/Blast \
  -F allow_merge_commit=false \
  -F allow_rebase_merge=false \
  -F allow_squash_merge=true \
  -f squash_merge_commit_title=PR_TITLE \
  -f squash_merge_commit_message=COMMIT_MESSAGES
```

### 2. GitHub Environments

Create the `automation` and `release` environments with their deployment policies before the first run (GitHub creates missing environments without protection rules):

```sh
# automation: restricted to main
gh api --method PUT repos/jamestelfer/Blast/environments/automation \
  -F 'deployment_branch_policy[protected_branches]=false' \
  -F 'deployment_branch_policy[custom_branch_policies]=true'
gh api --method POST repos/jamestelfer/Blast/environments/automation/deployment-branch-policies \
  -f name=main -f type=branch

# release: restricted to v* tags
gh api --method PUT repos/jamestelfer/Blast/environments/release \
  -F 'deployment_branch_policy[protected_branches]=false' \
  -F 'deployment_branch_policy[custom_branch_policies]=true'
gh api --method POST repos/jamestelfer/Blast/environments/release/deployment-branch-policies \
  -f name='v*' -f type=tag
```

Set the `NUGET_USER` environment variable in `release` to the nuget.org profile username (exact case):

```sh
gh variable set NUGET_USER --repo jamestelfer/Blast --env release --body "<NUGET_USERNAME>"
```

Confirm both policies:

```sh
for env in automation release; do
  gh api "repos/jamestelfer/Blast/environments/${env}/deployment-branch-policies" \
    --jq ".branch_policies[] | \"${env}: \(.type) \(.name)\""
done
```

### 3. Centralised `octo-sts` trust policies

Add two trust policies to `jamestelfer/.github` under `.github/chainguard/` and confirm the `octo-sts` GitHub App is installed on `jamestelfer/Blast` (repository ID `3970775`, owner ID `792299`).

`.github/chainguard/release-please-Blast.sts.yaml`:

```yaml
issuer: https://token.actions.githubusercontent.com
subject: repo:jamestelfer@792299/Blast@3970775:environment:automation
claim_pattern:
  ref: 'refs/heads/main'

permissions:
  contents: write
  pull_requests: write

repositories:
  - Blast
```

`.github/chainguard/release-Blast.sts.yaml`:

```yaml
issuer: https://token.actions.githubusercontent.com
subject: repo:jamestelfer@792299/Blast@3970775:environment:release
claim_pattern:
  ref: '^refs/tags/v.*$'

permissions:
  contents: write

repositories:
  - Blast
```

Note the exact casing (`Blast`, `refs/heads/main`), because `octo-sts` resolves `format('release-please-{0}', github.event.repository.name)` and `format('release-{0}', github.event.repository.name)` against the repository name and compares OIDC claims case-sensitively.

If a tag ruleset restricting `v*` creation is added later, grant the `octo-sts` GitHub App an `always` bypass on that ruleset.

### 4. NuGet Trusted Publishing (OIDC)

Configure a Trusted Publishing policy on [nuget.org](https://www.nuget.org/) (Account → Trusted Publishing → Create):

| Field | Value |
| ----- | ----- |
| Policy Name | `Blast GitHub Actions` |
| Repository Owner | `jamestelfer` |
| Repository | `Blast` |
| Workflow File | `release.yml` |
| Environment | `release` |

No long-lived NuGet API key is stored in GitHub. At publish time, `NuGet/login` exchanges the GitHub Actions OIDC JWT for a short-lived NuGet API key scoped to this policy.

### 5. Immutable releases

Immutable releases are enabled on `jamestelfer/Blast`. Confirm with:

```sh
gh api repos/jamestelfer/Blast/immutable-releases
```

## Workflow security checks

All third-party GitHub Actions are pinned to full 40-character commit SHAs, and shared workflows in `chinmina/.github` track `@verified-actions` per `.github/zizmor.yml`.

Audit workflows locally with the pinned `zizmor` Docker container:

```sh
just lint-workflows
```

CI runs the same `just lint-workflows` check on every pull request and push to `main`.

## Performing a release

1. Merge PRs to `main` with Conventional Commit titles.
2. Wait for the `release-please` workflow to open or update the Release PR (`autorelease: pending`).
3. Review and merge the Release PR. `release-please` creates the draft GitHub Release and pushes the `vX.Y.Z` tag.
4. Wait for the `release` workflow triggered by the tag push to complete.
5. Verify the published release and package:

```sh
# Confirm GitHub Release is published, immutable, and contains assets
gh release view v1.0.0 --repo jamestelfer/Blast --json isDraft,isImmutable,assets \
  --jq '"draft: \(.isDraft)", "immutable: \(.isImmutable)", (.assets[].name)'

# Verify SLSA build provenance for the package
gh release download v1.0.0 --repo jamestelfer/Blast --pattern 'Blast.1.0.0.nupkg'
gh attestation verify Blast.1.0.0.nupkg --repo jamestelfer/Blast
gh release verify-asset v1.0.0 Blast.1.0.0.nupkg --repo jamestelfer/Blast
```

## Release plan (v1.0.0 and v2.0.0)

- **v1.0.0 (`initial-version` in `release-please-config.json`):** ships the compatible, multi-targeted (`netstandard2.0` + `net10.0`) baseline from Stack 1 (`#30` → `#36` → this release PR).
- **v2.0.0:** once Stack 1 merges and `v1.0.0` is published, Stack 2 (`#37`–`#40`) rebases onto `main` and ships the resumable core, modern `net10.0` APIs, DATASUS `.dbc` support, and clean-room implode encoder. Remove `initial-version` or include a breaking-change footer / `Release-As: 2.0.0` trailer as appropriate to cut `v2.0.0`.
