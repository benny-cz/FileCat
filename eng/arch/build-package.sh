#!/usr/bin/env bash
# Builds one package of the pacman repository from a published release, on Arch Linux, as an ordinary user:
#   eng/arch/build-package.sh VERSION filecat-bin|filecat-flatpak-bridge OUTPUT.pkg.tar.zst
set -euo pipefail

version=${1:?pass the stable release version}
package=${2:?pass filecat-bin or filecat-flatpak-bridge}
output=${3:?pass a package output path}
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]
test "$(id -u)" != 0

here=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
build=$(mktemp -d)
trap 'rm -rf -- "$build"' EXIT
case "$package" in
    filecat-bin)
        arch=x86_64
        bash "$here/../aur/prepare-release.sh" "v$version" "$build/recipe"
        ;;
    filecat-flatpak-bridge)
        arch=any
        archive="filecat-flatpak-bridge_${version}_all.deb"
        hash=$(curl --fail --silent --show-error --retry 3 --proto '=https' \
            "https://www.filecat.eu/releases/$version/SHA256SUMS" | awk -v name="$archive" '$2 == name { print $1 }')
        [[ "$hash" =~ ^[0-9a-f]{64}$ ]] || { echo "Release $version lists no single $archive." >&2; exit 1; }
        mkdir -- "$build/recipe"
        cp -- "$here/$package/$package.install" "$build/recipe/"
        sed -e "s/@VERSION@/$version/" -e "s/@SHA256@/$hash/" "$here/$package/PKGBUILD" > "$build/recipe/PKGBUILD"
        ;;
    *) echo "Unknown package: $package" >&2; exit 64 ;;
esac
cd "$build/recipe"
makepkg --clean --noconfirm
packages=(*.pkg.tar.zst)
[[ "${#packages[@]}" == 1 && "${packages[0]}" == "$package-$version-1-$arch.pkg.tar.zst" ]]
cp -- "${packages[0]}" "$output"
