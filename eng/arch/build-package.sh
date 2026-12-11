#!/usr/bin/env bash
set -euo pipefail

version=${1:?pass the stable release version}
output=${2:?pass a package output path}
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]
test "$(id -u)" != 0

here=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
build=$(mktemp -d)
trap 'rm -rf -- "$build"' EXIT
bash "$here/../aur/prepare-release.sh" "v$version" "$build/recipe"
cd "$build/recipe"
makepkg --clean --noconfirm
packages=(*.pkg.tar.zst)
[[ "${#packages[@]}" == 1 && "${packages[0]}" == "filecat-bin-$version-1-x86_64.pkg.tar.zst" ]]
cp -- "${packages[0]}" "$output"
