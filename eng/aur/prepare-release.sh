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

archive="FileCat-$version-linux-x64.tar.gz"
manifest="FileCat-$version-linux-assets.json"
release="https://www.filecat.eu/releases/$version"
temp=$(mktemp -d)
trap 'rm -rf -- "$temp"' EXIT

download() {
    curl --fail --silent --show-error --retry 3 --proto '=https' --output "$temp/$1" "$release/$1"
}

checksum() {
    local digest
    digest=$(awk -v name="$1" '$2 == name { print $1 }' "$temp/SHA256SUMS")
    if [[ ! "$digest" =~ ^[0-9a-f]{64}$ ]]; then
        printf 'Expected one SHA-256 for %s in %s/SHA256SUMS.\n' "$1" "$release" >&2
        return 1
    fi
    printf '%s\n' "$digest"
}

download SHA256SUMS
download "$manifest"
manifest_hash=$(checksum "$manifest")
hash=$(checksum "$archive")
printf '%s  %s\n' "$manifest_hash" "$temp/$manifest" | sha256sum --check
jq -e --arg name "$archive" --arg version "$version" --arg sha "$hash" '
    .Version == $version and .Platform == "linux"
    and ([.Files[] | select(.Name == $name)] | length == 1 and (.[0].Bytes > 0 and .[0].SHA256 == $sha))' \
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
