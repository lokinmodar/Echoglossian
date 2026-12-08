# Release Workflow

This guide publishes one exact Echoglossian commit through the project release
and the official Dalamud plugin repository.

## Release States

- **Submitted**: the Echoglossian GitHub release exists and the
  `DalamudPluginsD17` pull request is open.
- **Published**: the official pull request has merged and its manifest is live
  in the Dalamud feed.

Do not close user-facing issues as published until the official pull request
has merged.

## Prerequisites

- The release content is integrated into `v4-series`.
- `gh auth status` succeeds for the maintainer account.
- The local official-repository clone exists at
  `C:\Dante\_dalamud\DalamudPluginsD17` with `origin` pointing to the fork and
  `upstream` pointing to `goatcorp/DalamudPluginsD17`.
- The worktree is clean before switching branches or preparing manifests.

## 1. Prepare The Integration Pull Request

1. Update the version in `Echoglossian.csproj`. The release format is
   `4.yy01.mmdd.HHmm`.
2. Add a concise submitted-release entry to `CHANGELOG.md`.
3. Run the complete validation set from the Echoglossian repository:

   ```powershell
   dotnet build .\Echoglossian.slnx -c Debug --no-restore
   dotnet test .\Echoglossian.Tests\Echoglossian.Tests.csproj -c Debug --no-build
   dotnet build .\Echoglossian.csproj -c Release --no-restore
   ```

4. Commit and push the release preparation on the issue branch.
5. Open a ready pull request against `v4-series` with a high-level change
   summary, validation results, related issues, and the required AI disclosure.
   This does not mean every release PR requires disclosure. When disclosure is
   required by policy, do not overstate autonomy solely because an agent
   executed many intermediate steps under human direction and review.
6. Wait for required checks and merge the pull request. GitHub does not permit
   authors to approve their own pull requests; use the repository's permitted
   merge path after checks pass rather than representing self-review as an
   approval.

## 2. Verify The Release Commit

After integration, fetch `v4-series` and resolve its exact remote hash. Never
type or infer a release hash manually.

```powershell
git fetch origin v4-series
$releaseCommit = git rev-parse origin/v4-series
$remoteBranch = git ls-remote origin refs/heads/v4-series
if (-not $remoteBranch.StartsWith($releaseCommit)) {
    throw "origin/v4-series does not match the resolved release commit."
}
```

Check out the integrated branch and rerun all three validation commands from
the exact commit. Commit generated `Echoglossian.xml` changes when they are a
real part of the validated release.

## 3. Create The Echoglossian GitHub Release

Create the tag and GitHub release with the exact version and `$releaseCommit`.
Use the submitted changelog entry as release notes. Confirm that the resulting
tag targets the expected commit before continuing.

## 4. Update DalamudPluginsD17

In `C:\Dante\_dalamud\DalamudPluginsD17`:

1. Fetch `origin` and `upstream`.
2. Rebase local `main` onto `upstream/main`. A previously merged fork commit
   may be skipped as already applied; do not reapply it.
3. Push the synchronized `main` to the fork. Use `--force-with-lease` only when
   the rebase intentionally replaced the fork's equivalent history.
4. Update only `stable\Echoglossian\manifest.toml` on `main` with the exact
   version, `$releaseCommit`, and a compact TOML-safe changelog.
5. Verify that the release commit is reachable from the Echoglossian remote
   before committing the manifest.
6. Commit and push the manifest change to `lokinmodar:main`.
7. Open the official pull request from `lokinmodar:main` to
   `goatcorp/DalamudPluginsD17:main`.

The official pull request must include the disclosure defined in
`docs/official-plugin-repo-ai-usage-disclosure.md` and must follow
`docs/discord-webhook-safe-pr-format.md`. Runtime-generated text textures are
not AI-generated repository assets.

For the official D17 PR body:

- use the repo-approved Discord-safe subset, not generic GitHub-only Markdown
- prefer `.\scripts\new-d17-pr-body.ps1` to generate the body from structured
  inputs instead of hand-writing Markdown
- use bold section labels instead of Markdown heading syntax
- use flat lists and fenced `text` blocks only when they add clarity
- use full raw URLs for the Echoglossian PR, release tag, and issue links
- do not use task lists, tables, HTML, `<details>`, masked links, or nested
  formatting that depends on GitHub rendering

When choosing the official disclosure level:

- first determine whether disclosure is required at all under the official
  policy
- if disclosure is required, choose the lowest accurate level instead of
  overstating autonomy
- do not use `Auto` unless the agent truly acted with minimal human direction
  and minimal human review before submission

## 5. Finish Publication

While the official pull request is open, keep the changelog entry marked as
submitted. After it merges:

1. Change the entry to published and link the official pull request and date.
2. Refresh `docs/github-issue-backlog.md`.
3. Close resolved issues with a comment naming the published version.
4. Commit and push the publication bookkeeping separately.

## Failure Rules

- Stop if build or tests fail for a product-code reason.
- Retry a known transient Release-build file lock once, then investigate.
- Stop if the local and remote release hashes differ.
- Do not use a separate manifest branch; confirm the official pull request head
  is `lokinmodar:main` and contains no unrelated plugin updates.
- Do not claim publication while the official pull request remains open.
