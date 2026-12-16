# Publish the library to NuGet.org and GitHub

## One-time setup

1. In [Actions settings](https://github.com/thoemmi/PsuCtl/settings/actions), allow
   `NuGet/login@8d196754b4036150537f80ac539e15c2f1028841` alongside GitHub-owned actions.
   Update this entry when the workflow's login action changes.
2. Set the [Actions secret](https://github.com/thoemmi/PsuCtl/settings/secrets/actions)
   `NUGET_USER` to the NuGet.org profile name of the publishing user.
3. On NuGet.org, create a [Trusted Publishing policy](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing)
   for the package owner. Use GitHub owner `thoemmi`, repository `PsuCtl`,
   workflow file `publish-nuget.yml` and leave the environment empty.
   For a private repository, check that the policy is still active before
   the first release. NuGet may require reactivation after seven days.

## Stable releases

Push a new `vMAJOR.MINOR` tag on a commit from `main`. For example, pushing
`v0.1` automatically publishes `0.1.0`. Ordinary pushes and preview tags
do not publish packages.

## Manual previews

In GitHub Actions, open **Publish to NuGet**, select **Run workflow**, choose
`main` and run the workflow. No tag or version input is required. GitVersion
derives the preview number from the commit history, so the third commit after
`v0.1` produces `0.2.0-preview.3` even if you skipped the first two previews.
If `main` is still at a stable release, wait for the next commit.

## GitHub releases

The [workflow](workflows/publish-nuget.yml) tests the selected commit, publishes
`ThomasFreudenberg.PsuCtl` to NuGet.org and then creates a GitHub release.
Each release links to the exact package version and includes notes generated
by GitHub.

- A stable release uses the existing tag and becomes **Latest**. Its notes
  cover changes since the previous stable release, including changes shipped
  in previews.
- A manual preview creates a tag such as `v0.2-preview.3` on the tested commit.
  GitHub marks it as a **Pre-release** and keeps the stable release as **Latest**.

All NuGet versions, including previews, are public even while the repository
is private. If only the GitHub release fails, rerun the `release` job in
GitHub Actions. NuGet.org does not allow overwriting a published version.
