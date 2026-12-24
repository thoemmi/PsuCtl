#!/usr/bin/env bash
set -euo pipefail

mode=$1
tap=thoemmi/tap
if [[ $(uname) == Linux ]]; then
  eval "$(/home/linuxbrew/.linuxbrew/bin/brew shellenv)"
fi

# Use the version from the CLI archives, including GitVersion's pull request labels.
archives=(archives/psuctl-v*.tar.gz)
[[ ${#archives[@]} == 4 ]]
version=${archives[0]#archives/psuctl-v}
version=${version%-*-*.tar.gz}
[[ $version =~ ^[0-9]+\.[0-9]+(-[A-Za-z0-9.-]+)?$ ]]

# Stable releases advance both channels. Exercise both on pull requests, too.
names=(psuctl psuctl-preview)
if [[ $version == *-preview.* ]]; then
  names=(psuctl-preview)
fi
root_url=https://ghcr.io/v2/thoemmi/tap
case $mode in
  build) archive_url="file://$PWD/archives" ;;
  merge) archive_url="https://github.com/thoemmi/PsuCtl/releases/download/v$version" ;;
  *) exit 2 ;;
esac

# The same formula can install the local archives before the release exists.
brew tap "$tap" "$PWD"
recipes="$(brew --repo "$tap")/Formula"
mkdir -p artifacts "$recipes"
substitutions=(-e "s|@VERSION@|$version|g" -e "s|@URL@|$archive_url|g")
for rid in osx-arm64 osx-x64 linux-arm64 linux-x64; do
  sha=$(shasum -a 256 "archives/psuctl-v$version-$rid.tar.gz" | cut -d' ' -f1)
  substitutions+=(-e "s|@$rid@|$sha|g")
done
for name in "${names[@]}"; do
  class=Psuctl
  if [[ $name == psuctl-preview ]]; then class=PsuctlPreview; fi
  sed "${substitutions[@]}" -e "s/^class Psuctl /class $class /" .github/homebrew/psuctl.rb > "$recipes/$name.rb"
done
cd artifacts

build_bottle() {
  local name=$1 formula="$tap/$1"
  local metadata filename prefix archive file
  brew install --build-bottle "$formula"
  brew bottle --json --no-rebuild --root-url="$root_url" "$formula"

  # Keep the original local_filename for pr-upload. The file URL uses one dash.
  metadata=( "$name"--*.bottle.json )
  filename=$(jq -er '.[].bottle.tags[].filename' "${metadata[0]}")
  cp "$name"--*.bottle.tar.gz "$RUNNER_TEMP/$filename"

  # Exercise the actual bottle installation without publishing a release.
  jq --arg url "file://$RUNNER_TEMP" '.[].bottle.root_url = $url' "${metadata[0]}" > "$RUNNER_TEMP/local.json"
  brew bottle --merge --write --no-commit "$RUNNER_TEMP/local.json"
  HOMEBREW_NO_AUTOREMOVE=1 brew uninstall "$formula"
  brew install "$formula"
  prefix=$(brew --prefix "$formula")
  jq -e '.poured_from_bottle' "$prefix/INSTALL_RECEIPT.json"
  brew test "$formula"

  # Compare the installed binaries with the exact archive Homebrew selected.
  archive=$(brew info --json=v2 "$formula" | jq -er '.formulae[0].urls.stable.url')
  for file in "$prefix"/libexec/*; do
    tar -xOf "${archive#file://}" "${file##*/}" | cmp - "$file"
  done
}

if [[ $mode == build ]]; then
  for name in "${names[@]}"; do
    build_bottle "$name"
  done
  # With all selected bottles installed, each command must still resolve to its own formula.
  for name in "${names[@]}"; do
    [[ $(command -v "$name") -ef "$(brew --prefix "$tap/$name")/bin/$name" ]]
    [[ $("$name" --version) == "$version" ]]
  done
  exit 0
fi

for name in "${names[@]}"; do
  brew trust --formula "$tap/$name"
done
# The build tap is a local clone of PsuCtl. Its commit does not exist in homebrew-tap.
for file in *.bottle.json; do
  jq 'del(.[].formula.tap_git_revision)' "$file" > "$RUNNER_TEMP/metadata.json"
  mv "$RUNNER_TEMP/metadata.json" "$file"
done

# Homebrew builds the OCI index and pins it in the formula even in dry-run mode.
# It requires nonempty credentials but never contacts the registry in this mode.
HOMEBREW_GITHUB_PACKAGES_USER=dry-run HOMEBREW_GITHUB_PACKAGES_TOKEN=dry-run \
  brew pr-upload --dry-run --no-commit
mkdir -p oci
for name in "${names[@]}"; do
  formula="$tap/$name"
  mv "$formula--$version" "oci/$name"
  skopeo inspect --raw "oci:oci/$name:$version" > "$RUNNER_TEMP/index.json"
  jq -e '[.manifests[].platform | .os + "/" + .architecture] | sort ==
    ["darwin/amd64", "darwin/arm64", "linux/amd64", "linux/arm64"]' "$RUNNER_TEMP/index.json"
  digest=$(shasum -a 256 "$RUNNER_TEMP/index.json" | cut -d' ' -f1)
  brew info --json=v2 "$formula" > "$RUNNER_TEMP/formula.json"
  jq -e --arg version "$version" --arg url "$root_url/$name" --arg digest "$digest" '
    .formulae[0] | .versions.stable == $version and
    .bottle.stable.manifest_sha256 == $digest and
    (.bottle.stable.files | length == 4 and all(.[]; .url == $url + "/blobs/sha256:" + .sha256))' "$RUNNER_TEMP/formula.json"
  jq -r --arg name "$name" '.formulae[0].bottle.stable.files[] | .sha256 + "  oci/" + $name + "/blobs/sha256/" + .sha256' \
    "$RUNNER_TEMP/formula.json" | shasum -a 256 -c
  cp "$recipes/$name.rb" .
done
