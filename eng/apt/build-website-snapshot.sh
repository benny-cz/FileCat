#!/usr/bin/env bash
set -euo pipefail
export LC_ALL=C
umask 022

version=${1:?pass the published FileCat version}
output=${2:?pass a new output directory}
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]
test ! -e "$output"

here=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
temp=$(mktemp -d)
trap 'rm -rf -- "$temp"' EXIT
origin="https://www.filecat.eu/releases/$version"
package="filecat_${version}_amd64.deb"
packages=("$package")
# After 1.2.0 a release also has the launch service of FileCat's Flatpak, for every architecture.
service=
if [ "$version" != 1.2.0 ] && [ "$(printf '%s\n' 1.2.0 "$version" | sort -V | tail -n 1)" = "$version" ]; then
    service="filecat-flatpak-bridge_${version}_all.deb"
    packages+=("$service")
fi
manifest="FileCat-$version-linux-assets.json"
suites=(trixie noble resolute)

for name in SHA256SUMS "$manifest" "${packages[@]}"; do
    curl --fail --silent --show-error --proto '=https' --retry 2 --max-time 120 \
        --output "$temp/$name" "$origin/$name"
done

(
    cd "$temp"
    for name in "$manifest" "${packages[@]}"; do
        awk -v name="$name" '$2 == name { ++found; print } END { if (found != 1) exit 1 }' SHA256SUMS
    done > checked-sums
    sha256sum --strict --check checked-sums
)
hashes=()
for name in "${packages[@]}"; do
    hash=$(sha256sum "$temp/$name" | cut -d ' ' -f 1)
    size=$(stat -c %s "$temp/$name")
    jq -e --arg version "$version" --arg name "$name" --arg hash "$hash" --argjson size "$size" '
        .Version == $version and .Platform == "linux"
        and ([.Files[] | select(.Name == $name) | {Name, Bytes, SHA256}]
             == [{Name: $name, Bytes: $size, SHA256: $hash}])
        ' "$temp/$manifest" >/dev/null
    # NAME_VERSION_ARCHITECTURE.deb
    fields=$(dpkg-deb --show --showformat='${Package}_${Version}_${Architecture}.deb' "$temp/$name")
    test "$fields" = "$name"
    hashes+=("$hash")
done

jq -n --arg root "$temp/aptly" '{rootDir: $root, architectures: ["amd64"]}' > "$temp/aptly.json"
aptly_stage=(aptly -config="$temp/aptly.json")
"${aptly_stage[@]}" repo create -distribution=trixie -component=main filecat
"${aptly_stage[@]}" repo add filecat "${packages[@]/#/$temp/}"
"${aptly_stage[@]}" snapshot create "filecat-$version" from repo filecat
site="$temp/aptly/public"

for suite in "${suites[@]}"; do
    "${aptly_stage[@]}" publish snapshot -distribution="$suite" -component=main -architectures=amd64 \
        -origin=FileCat -label=FileCat -acquire-by-hash -skip-contents -skip-signing "filecat-$version"
    release_dir="$site/dists/$suite"
    grep -Fx "Codename: $suite" "$release_dir/Release"
    grep -Fx 'Acquire-By-Hash: yes' "$release_dir/Release"
    test "$(grep -c '^Package: ' "$release_dir/main/binary-amd64/Packages")" = "${#packages[@]}"
    for hash in "${hashes[@]}"; do grep -Fx "SHA256: $hash" "$release_dir/main/binary-amd64/Packages"; done
done
for index in "${!packages[@]}"; do
    name=${packages[index]}
    printf '%s  %s\n' "${hashes[index]}" "$site/pool/main/f/${name%%_*}/$name" | sha256sum --check
done

# Software centers such as GNOME Software and KDE Discover list FileCat from the repository's
# AppStream DEP-11 index, which aptly does not write. Add it before the Release files are signed.
# The remote icon under media/ serves clients that fetch no icon tarballs, like Ubuntu's default.
mkdir -- "$temp/package-root"
dpkg-deb --fsys-tarfile "$temp/$package" | tar -x -C "$temp/package-root" --wildcards \
    './usr/share/metainfo/*' './usr/share/applications/*' './usr/share/icons/*'
dep11_suites=()
for suite in "${suites[@]}"; do
    dep11_suites+=(--suite "$suite")
done
python3 "$here/dep11.py" --root "$temp/package-root" --package filecat --dists "$site/dists" \
    --media-dir "$site/media" --media-url https://www.filecat.eu/apt/media "${dep11_suites[@]}"
for suite in "${suites[@]}"; do
    for index in Components-amd64.yml Components-amd64.yml.gz; do
        test "$(awk -v path="main/dep11/$index" '$3 == path' "$site/dists/$suite/Release" | wc -l)" = 4
    done
done

updated_at=$(date -u '+%Y-%m-%dT%H:%M:%SZ')
updated_display=$(date -u -d "$updated_at" '+%d %b %Y, %H:%M:%S UTC')
page_edits=(-e "s/@VERSION@/$version/g" -e "s/@UPDATED_AT@/$updated_at/g" -e "s/@UPDATED_DISPLAY@/$updated_display/g")
if [ -z "$service" ]; then page_edits+=(-e '/filecat-flatpak-bridge/d'); fi
sed "${page_edits[@]}" "$here/index.html" > "$site/index.html"
mkdir -p -- "$(dirname -- "$output")"
mkdir -- "$output"
cp -aL -- "$site/." "$output/"
