# Release PsuCtl

## One-time setup

1. In [Actions settings](https://github.com/thoemmi/PsuCtl/settings/actions), allow
   `NuGet/login@8d196754b4036150537f80ac539e15c2f1028841` alongside GitHub-owned actions.
   Update this entry when the workflow's login action changes.
2. Set the [Actions secret](https://github.com/thoemmi/PsuCtl/settings/secrets/actions)
   `NUGET_USER` to the NuGet.org profile name of the publishing user.
3. On NuGet.org, create a [Trusted Publishing policy](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing)
   for the package owner. Use GitHub owner `thoemmi`, repository `PsuCtl`,
   workflow file `release.yml` and leave the environment empty.
   Restrict the policy to `ThomasFreudenberg.PsuCtl`. For private previews,
   select only **Stage packages**. Direct publication requires **Push new
   packages and package versions**. Check that the policy is active before
   the first release. NuGet may require reactivation after seven days.
4. Before the first public preview or stable release, create a [fine-grained token](https://github.com/settings/personal-access-tokens/new)
   for `thoemmi/homebrew-tap` only. Grant **Contents** read and write access
   and store it as the `HOMEBREW_TAP_TOKEN` Actions secret in **PsuCtl**.
5. After the first upload of each package (`tap/psuctl-preview` and
   `tap/psuctl`), open its settings under
   [GitHub Packages](https://github.com/thoemmi?tab=packages) and
   [set its visibility to public](https://docs.github.com/en/packages/learn-github-packages/configuring-a-packages-access-control-and-visibility).
   New packages default to private, even for public repositories.
   Rerun `update-homebrew` once the required packages are public.

## Stable releases

Push a new `vMAJOR.MINOR` tag on a commit from `main`. For example, pushing
`v0.1` automatically publishes `0.1.0`. Ordinary pushes and preview tags
do not publish packages.

## Manual previews

In GitHub Actions, open **Publish release**, select **Run workflow**, choose
`main` and run the workflow. No tag or version input is required. GitVersion
derives the preview number from the commit history, so the third commit after
`v0.1` produces `0.2.0-preview.3` even if you skipped the first two previews.
If `main` is still at a stable release, wait for the next commit.

While the repository is private, manual runs [stage the package](https://devblogs.microsoft.com/dotnet/nuget-staged-publishing/)
and create a draft GitHub pre-release. Staged packages cannot be searched,
downloaded or restored. Leave the package staged and the release in draft
to keep both private. Once the repository is public, manual runs publish
previews directly. Stable tags always request direct publication.

## GitHub releases

The [workflow](workflows/release.yml) tests the selected commit and builds
six CLI archives (Windows, macOS and Linux, each for x64 and ARM64) and
four Homebrew bottles per formula for macOS and Linux before uploading
`ThomasFreudenberg.PsuCtl` to NuGet.org. Only the six CLI archives are
attached to the GitHub release.
Each release includes generated notes and a link to the exact package version.
The link only works after public NuGet publication.

- A stable release uses the existing tag and becomes **Latest**. Its notes
  cover changes since the previous stable release, including changes shipped
  in previews.
- A published preview creates a tag such as `v0.2-preview.3` on the tested commit.
  GitHub marks it as a **Pre-release** and keeps the stable release as **Latest**.

If only the GitHub release fails, rerun the `release` job in
GitHub Actions. NuGet.org does not allow overwriting a published version.

## WinGet

Submit the first stable release manually with
[`wingetcreate new`](https://github.com/microsoft/winget-create/blob/main/doc/new.md)
once the Windows ZIP files are public. Pass both download URLs (x64 and ARM64).
Use `ThomasFreudenberg.PsuCtl` as the package ID and the tag without `v` as
the version. For each ZIP, select `psuctl.exe` as a portable executable
with the command alias `psuctl`.

Once [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs) accepts
the first submission, set the Actions secret `WINGET_CREATE_GITHUB_TOKEN`
to a [classic GitHub token](https://github.com/microsoft/winget-create/blob/main/doc/token.md)
with the `public_repo` scope before tagging the next stable release.

For each subsequent stable release in the public `thoemmi/PsuCtl` repository,
`submit-winget` runs `wingetcreate update --submit` after the GitHub release
is live. It opens a pull request for both architectures. Previews and
private releases skip this step.

If submission fails, check for an existing pull request for that version
before rerunning only `submit-winget`. The GitHub release is already live.

## Homebrew

| Trigger | Bottles built | Tap updates |
| --- | ---: | --- |
| Stable tag | 8 | `psuctl` and `psuctl-preview` |
| Public preview | 4 | `psuctl-preview` only |
| Private preview | 4 | None |
| Packaging pull request | 8 | None |

Both formulae use the same CLI archives. Each installs its own copy of
`psuctl` under `libexec` and exposes a command named after the formula.
For example, publishing `v0.1` advances both commands to `0.1`. Publishing
`v0.2-preview.1` then advances only `psuctl-preview`.

The [CLI workflow](workflows/package-cli.yml) passes the tested macOS and Linux
archives to the [Homebrew workflow](workflows/package-homebrew.yml). Each runner
builds the bottles from its archive, installs them in a local tap and checks that
both native files match the originals byte for byte. The tests open a missing
port to exercise the serial library and ICU on Linux.

Homebrew prepares one OCI image per formula with all four bottles using
`brew pr-upload --dry-run --no-commit`. The workflow verifies the platform
list, the index digest and the four bottle checksums. Pull requests and
private previews keep the images in GitHub Actions only.

After a stable release or public preview, `publish-bottles` copies each tested
image to `ghcr.io/thoemmi/tap/<formula>:<version>` (without the leading `v`).
Only this job has `packages: write`. It uses the built-in `GITHUB_TOKEN`.
If the upload fails, rerun this job. An identical image is a no-op and
the job refuses to replace a different image at the same tag.

The generated [formula](homebrew/psuctl.rb) pins the version and checksums for
all four archives and bottles. If no bottle matches, Homebrew installs the
corresponding CLI archive. Only `brew install --HEAD` compiles from source.

The `update-homebrew` job checks that all required GHCR indexes are
accessible anonymously before updating `Formula/<formula>.rb` on `main` in
[thoemmi/homebrew-tap](https://github.com/thoemmi/homebrew-tap).
Edit the template here for future releases.

If publication to the tap fails, the release is already live. Rerun only
`update-homebrew` after fixing the issue. An identical formula is a no-op.
The workflow refuses to replace a different formula for the same or a newer version.
