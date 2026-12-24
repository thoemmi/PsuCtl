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
root_url="https://github.com/thoemmi/PsuCtl/releases/download/v$version"
case $mode in
  build) archive_url="file://$PWD/archives" ;;
  merge) archive_url=$root_url ;;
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

  # Homebrew uses two dashes locally and one in the release filename.
  metadata=( *.bottle.json )
  filename=$(jq -er '.[].bottle.tags[].filename' "${metadata[0]}")
  mv ./*.bottle.tar.gz "$filename"

  # Exercise the actual bottle installation without publishing a release.
  jq --arg url "file://$PWD" '.[].bottle.root_url = $url' "${metadata[0]}" > "$RUNNER_TEMP/local.json"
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
  brew bottle --merge --write --no-commit artifacts/*.bottle.json
  brew info --json=v2 "$formula" > "$RUNNER_TEMP/formula.json"
  jq -e --arg version "$version" --arg url "$root_url" '
    .formulae[0] | .versions.stable == $version and
    (.bottle.stable.files | length == 4 and all(.[]; .url | startswith($url + "/")))' "$RUNNER_TEMP/formula.json"
  jq -r '.formulae[0].bottle.stable.files[] | .sha256 + "  artifacts/" + (.url | split("/") | last)' \
    "$RUNNER_TEMP/formula.json" | shasum -a 256 -c
  cp "$recipe" artifacts/psuctl.rb
fi
