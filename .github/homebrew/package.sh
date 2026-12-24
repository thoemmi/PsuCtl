#!/usr/bin/env bash
set -euo pipefail

mode=$1
tap=thoemmi/tap
formula=$tap/psuctl
if [[ $(uname) == Linux ]]; then
  eval "$(/home/linuxbrew/.linuxbrew/bin/brew shellenv)"
fi

# Use the version from the CLI archives, including GitVersion's pull request labels.
archives=(archives/psuctl-v*.tar.gz)
[[ ${#archives[@]} == 4 ]]
version=${archives[0]#archives/psuctl-v}
version=${version%-*-*.tar.gz}
[[ $version =~ ^[0-9]+\.[0-9]+(-[A-Za-z0-9.-]+)?$ ]]
root_url=https://ghcr.io/v2/thoemmi/tap
case $mode in
  build) archive_url="file://$PWD/archives" ;;
  merge) archive_url="https://github.com/thoemmi/PsuCtl/releases/download/v$version" ;;
  *) exit 2 ;;
esac

# The same formula can install the local archives before the release exists.
brew tap "$tap" "$PWD"
recipe="$(brew --repo "$tap")/Formula/psuctl.rb"
mkdir -p artifacts "$(dirname "$recipe")"
substitutions=(-e "s|@VERSION@|$version|g" -e "s|@URL@|$archive_url|g")
for rid in osx-arm64 osx-x64 linux-arm64 linux-x64; do
  sha=$(shasum -a 256 "archives/psuctl-v$version-$rid.tar.gz" | cut -d' ' -f1)
  substitutions+=(-e "s|@$rid@|$sha|g")
done
sed "${substitutions[@]}" .github/homebrew/psuctl.rb > "$recipe"

if [[ $mode == build ]]; then
  cd artifacts
  brew install --build-bottle "$formula"
  brew bottle --json --no-rebuild --root-url="$root_url" "$formula"

  # Keep the original local_filename for pr-upload. The file URL uses one dash.
  metadata=( *.bottle.json )
  filename=$(jq -er '.[].bottle.tags[].filename' "${metadata[0]}")
  cp ./*.bottle.tar.gz "$RUNNER_TEMP/$filename"

  # Exercise the actual bottle installation without publishing a release.
  jq --arg url "file://$RUNNER_TEMP" '.[].bottle.root_url = $url' "${metadata[0]}" > "$RUNNER_TEMP/local.json"
  brew bottle --merge --write --no-commit "$RUNNER_TEMP/local.json"
  HOMEBREW_NO_AUTOREMOVE=1 brew uninstall "$formula"
  brew install "$formula"
  prefix=$(brew --prefix "$formula")
  jq -e '.poured_from_bottle' "$prefix/INSTALL_RECEIPT.json"
  brew test "$formula"
  [[ $(psuctl --version) == "$version" ]]

  # Compare the installed binaries with the exact archive Homebrew selected.
  archive=$(brew info --json=v2 "$formula" | jq -er '.formulae[0].urls.stable.url')
  for file in "$prefix"/libexec/*; do
    tar -xOf "${archive#file://}" "${file##*/}" | cmp - "$file"
  done
else
  brew trust --formula "$formula"
  cd artifacts
  # The build tap is a local clone of PsuCtl. Its commit does not exist in homebrew-tap.
  for file in *.bottle.json; do
    jq 'del(.[].formula.tap_git_revision)' "$file" > "$RUNNER_TEMP/metadata.json"
    mv "$RUNNER_TEMP/metadata.json" "$file"
  done

  # Homebrew builds the OCI index and pins it in the formula even in dry-run mode.
  # It requires nonempty credentials but never contacts the registry in this mode.
  HOMEBREW_GITHUB_PACKAGES_USER=dry-run HOMEBREW_GITHUB_PACKAGES_TOKEN=dry-run \
    brew pr-upload --dry-run --no-commit
  mv "$formula--$version" oci
  skopeo inspect --raw "oci:oci:$version" > "$RUNNER_TEMP/index.json"
  jq -e '[.manifests[].platform | .os + "/" + .architecture] | sort ==
    ["darwin/amd64", "darwin/arm64", "linux/amd64", "linux/arm64"]' "$RUNNER_TEMP/index.json"
  digest=$(shasum -a 256 "$RUNNER_TEMP/index.json" | cut -d' ' -f1)
  brew info --json=v2 "$formula" > "$RUNNER_TEMP/formula.json"
  jq -e --arg version "$version" --arg url "$root_url" --arg digest "$digest" '
    .formulae[0] | .versions.stable == $version and
    .bottle.stable.manifest_sha256 == $digest and
    (.bottle.stable.files | length == 4 and all(.[]; .url == $url + "/psuctl/blobs/sha256:" + .sha256))' "$RUNNER_TEMP/formula.json"
  jq -r '.formulae[0].bottle.stable.files[] | .sha256 + "  oci/blobs/sha256/" + .sha256' \
    "$RUNNER_TEMP/formula.json" | shasum -a 256 -c
  cp "$recipe" psuctl.rb
fi
