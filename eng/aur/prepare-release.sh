#!/usr/bin/env bash
set -euo pipefail
export LC_ALL=C

tag=${1:?pass the stable release tag}
output=${2:?pass a new output directory}
[[ "$tag" =~ ^v[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Unsupported AUR release tag: $tag" >&2; exit 64; }

recipe=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/filecat-bin" && pwd)
version=${tag#v}
current=$(sed -n 's/^pkgver=//p' "$recipe/PKGBUILD")
if [[ $(printf '%s\n' "$current" "$version" | sort -V | tail -n 1) != "$version" ]]; then
    echo "$tag is older than the current AUR recipe ($current)."
    exit 0
fi

source_repo=benny-cz/FileCat
archive="FileCat-$version-linux-x64.tar.gz"
manifest="FileCat-$version-linux-assets.json"
release=$(gh api "repos/$source_repo/releases/tags/$tag")
jq -e --arg tag "$tag" '.tag_name == $tag and (.draft or .prerelease | not)' <<<"$release" >/dev/null
if ! jq -e --arg name "$archive" 'any(.assets[]; .name == $name and .state == "uploaded")' <<<"$release" >/dev/null; then
    echo "$tag has no uploaded Linux x64 tarball."
    exit 0
fi

asset_info() {
    jq -ce --arg name "$1" --arg url "https://github.com/$source_repo/releases/download/$tag/$1" '
        [.assets[] | select(.name == $name and .state == "uploaded")]
        | if length == 1 then .[0] else error("Expected one uploaded asset") end
        | select(.browser_download_url == $url and .size > 0 and (.digest | test("^sha256:[0-9a-f]{64}$")))' <<<"$release"
}

asset=$(asset_info "$archive")
manifest_asset=$(asset_info "$manifest")
hash=$(jq -r '.digest[7:]' <<<"$asset")
size=$(jq -r '.size' <<<"$asset")
temp=$(mktemp -d)
trap 'rm -rf -- "$temp"' EXIT

curl --fail --silent --show-error --location --retry 3 --proto '=https' --proto-redir '=https' \
    --output "$temp/$manifest" "$(jq -r .browser_download_url <<<"$manifest_asset")"
printf '%s  %s\n' "$(jq -r '.digest[7:]' <<<"$manifest_asset")" "$temp/$manifest" | sha256sum --check
jq -e --arg name "$archive" --arg version "$version" --arg sha "$hash" --argjson size "$size" '
    .Version == $version and .Platform == "linux"
    and ([.Files[] | select(.Name == $name) | {Name, Bytes, SHA256}] == [{Name: $name, Bytes: $size, SHA256: $sha}])' \
    "$temp/$manifest" >/dev/null

if [[ "$version" == "$current" ]] && ! grep -Fxq "sha256sums=('$hash')" "$recipe/PKGBUILD"; then
    echo "The existing $version release checksum changed. Review the release before updating the recipe." >&2
    exit 1
fi

mkdir -- "$output"
cp -- "$recipe/LICENSE" "$output/LICENSE"
if [[ "$version" == "$current" ]]; then
    cp -- "$recipe/PKGBUILD" "$output/PKGBUILD"
else
    sed -e "s/^pkgver=.*/pkgver=$version/" -e 's/^pkgrel=.*/pkgrel=1/' \
        -e "s/^sha256sums=.*/sha256sums=('$hash')/" "$recipe/PKGBUILD" >"$output/PKGBUILD"
fi
printf 'Prepared %s for maintainer review.\n' "$tag"
