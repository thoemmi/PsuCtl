#!/usr/bin/env bash
set -euo pipefail

# Run in a fresh CI runner. Use the checked-out commit even for private previews
# and pull requests, which have no downloadable release tag.
mode=$1
tag=$2
version=${tag#v}
tap=thoemmi/psuctl
formula=$tap/psuctl
root_url="https://github.com/thoemmi/PsuCtl/releases/download/$tag"
if [[ $(uname) == Linux ]]; then
  eval "$(/home/linuxbrew/.linuxbrew/bin/brew shellenv)"
fi

brew tap "$tap" "$PWD"
recipe="$(brew --repo "$tap")/HomebrewFormula/psuctl.rb"
mkdir -p artifacts
checksum=
if [[ $mode == build ]]; then
  git archive --format=tar.gz -o "$RUNNER_TEMP/psuctl-$version.tar.gz" HEAD
  source_url="  url \"file://$RUNNER_TEMP/psuctl-$version.tar.gz\""
  checksum=$(shasum -a 256 "$RUNNER_TEMP/psuctl-$version.tar.gz" | cut -d' ' -f1)
elif [[ $mode == merge ]]; then
  source_url="  url \"https://github.com/thoemmi/PsuCtl.git\", tag: \"$tag\", revision: \"$(git rev-parse HEAD)\""
else
  exit 2
fi

# Keep the hand-written install and test blocks. Only stable releases commit
# the generated URL and the bottle block written by Homebrew.
awk -v url="$source_url" -v version="$version" -v sha="$checksum" '
  /^  (url|version|sha256) / { next }
  /^  bottle do$/,/^  end$/ { next }
  /^  homepage / {
    print; print url
    if (sha || version ~ /-preview/) print "  version \"" version "\""
    if (sha) print "  sha256 \"" sha "\""
    next
  }
  /^$/ && blank { next }
  { blank = /^$/ }
  { print }
' HomebrewFormula/psuctl.rb > "$recipe"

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
  jq -e '.poured_from_bottle' "$(brew --prefix "$formula")/INSTALL_RECEIPT.json"
  brew test "$formula"
  [[ $(psuctl --version) == "$version" ]]
else
  brew trust --formula "$formula"
  brew bottle --merge --write --no-commit artifacts/*.bottle.json
  brew info --json=v2 "$formula" > "$RUNNER_TEMP/formula.json"
  jq -e --arg version "$version" --arg url "$root_url" '
    .formulae[0] | .versions.stable == $version and
    (.bottle.stable.files | length == 4 and all(.[]; .url | startswith($url + "/")))' "$RUNNER_TEMP/formula.json"
  jq -r '.formulae[0].bottle.stable.files[] | .sha256 + "  artifacts/" + (.url | split("/") | last)' \
    "$RUNNER_TEMP/formula.json" | sha256sum --check
  cp "$recipe" artifacts/psuctl.rb
fi
