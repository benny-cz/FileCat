#!/usr/bin/env bash
set -euo pipefail
export LC_ALL=C
umask 077

repo=${1:?pass the filecat-apt checkout}
tag=${RELEASE_TAG:-}
fingerprint=72007348715FBBAC82476A5A74DC017E83E60E41
source_repo=benny-cz/FileCat
pool="$repo/pool/main/f/filecat"
public_key="$repo/filecat-archive-keyring.gpg"
stable_pattern='^v[0-9]+\.[0-9]+\.[0-9]+$'
if [[ -z "$tag" ]]; then
    tag=$(gh api --paginate "repos/$source_repo/releases?per_page=100" |
        jq -r --arg pattern "$stable_pattern" '
            .[] | select((.draft or .prerelease) | not) | select(.tag_name | test($pattern))
            | (.tag_name[1:] | "filecat_\(.)_amd64.deb") as $deb
            | select(any(.assets[]; .name == $deb and .state == "uploaded"))
            | .tag_name' | sort -V | tail -n 1)
fi
if [[ -z "$tag" ]]; then
    echo 'No published stable FileCat release has a Debian amd64 asset.'
    exit 0
fi
[[ "$tag" =~ $stable_pattern ]] || { echo "Unsupported APT release tag: $tag" >&2; exit 64; }

version=${tag#v}
name="filecat_${version}_amd64.deb"
manifest="FileCat-$version-linux-assets.json"
release=$(gh api "repos/$source_repo/releases/tags/$tag")
jq -e --arg tag "$tag" \
    '.tag_name == $tag and ((.draft or .prerelease) | not)' <<<"$release" >/dev/null
if ! jq -e --arg name "$name" 'any(.assets[]; .name == $name and .state == "uploaded")' <<<"$release" >/dev/null; then
    echo "$tag has no uploaded Debian amd64 package."
    exit 0
fi

asset_info() {
    jq -ce --arg name "$1" --arg url "https://github.com/$source_repo/releases/download/$tag/$1" '
        [.assets[] | select(.name == $name and .state == "uploaded")] | if length == 1 then .[0] else error("Expected one uploaded asset") end
        | select(.browser_download_url == $url and .size > 0 and (.digest | test("^sha256:[0-9a-f]{64}$")))' <<<"$release"
}
asset=$(asset_info "$name")
manifest_asset=$(asset_info "$manifest")
hash=$(jq -r '.digest[7:]' <<<"$asset")
size=$(jq -r '.size' <<<"$asset")

latest=0
shopt -s nullglob
for deb in "$pool"/filecat_*_amd64.deb; do
    current=$(dpkg-deb --field "$deb" Version)
    if dpkg --compare-versions "$current" gt "$latest"; then latest=$current; fi
done
if dpkg --compare-versions "$version" lt "$latest"; then
    echo "$tag is older than the published APT version $latest."
    exit 0
fi
if [[ -e "$pool/$name" ]]; then
    printf '%s  %s\n' "$hash" "$pool/$name" | sha256sum --check
    if [[ "${DRY_RUN:-false}" != true ]]; then
        if curl --fail --silent --show-error --proto '=https' --retry 2 --max-time 10 \
            https://benny-cz.github.io/filecat-apt/dists/trixie/InRelease |
            cmp -s "$repo/dists/trixie/InRelease" -; then
            echo "$tag is already published with these exact bytes."
            exit 0
        fi
        echo 'The live Pages snapshot is behind the publication branch. Regenerating the signed indexes.'
    fi
fi

temp=$(mktemp -d)
trap 'rm -rf -- "$temp"' EXIT
export GNUPGHOME="$temp/gnupg"
mkdir -m 700 "$GNUPGHOME"

download() {
    local descriptor=$1
    local target=$2
    curl --fail --silent --show-error --location --retry 3 --proto '=https' --proto-redir '=https' \
        --output "$target" "$(jq -r .browser_download_url <<<"$descriptor")"
    printf '%s  %s\n' "$(jq -r '.digest[7:]' <<<"$descriptor")" "$target" | sha256sum --check
    test "$(stat -c %s "$target")" = "$(jq -r .size <<<"$descriptor")"
}
download "$manifest_asset" "$temp/$manifest"
jq -e --arg name "$name" --arg version "$version" --arg sha "$hash" --argjson size "$size" '
    .Version == $version and .Platform == "linux"
    and ([.Files[] | select(.Name == $name) | {Name, Bytes, SHA256}] == [{"Name": $name, "Bytes": $size, "SHA256": $sha}])' "$temp/$manifest" >/dev/null
download "$asset" "$temp/$name"
test "$(dpkg-deb --field "$temp/$name" Package)" = filecat
test "$(dpkg-deb --field "$temp/$name" Version)" = "$version"
test "$(dpkg-deb --field "$temp/$name" Architecture)" = amd64

jq -n --arg root "$temp/aptly" '{rootDir: $root, architectures: ["amd64"]}' >"$temp/aptly.conf"
aptly_stage=(aptly -config="$temp/aptly.conf")
"${aptly_stage[@]}" repo create -distribution=trixie -component=main filecat
if [[ -e "$pool/$name" ]]; then
    "${aptly_stage[@]}" repo add filecat "$pool"
else
    "${aptly_stage[@]}" repo add filecat "$pool" "$temp/$name"
fi
"${aptly_stage[@]}" snapshot create "filecat-$version" from repo filecat
"${aptly_stage[@]}" publish snapshot -distribution=trixie -component=main -architectures=amd64 \
    -origin=FileCat -label=FileCat -acquire-by-hash -skip-contents -skip-signing "filecat-$version"
generated="$temp/aptly/public"
release_dir="$generated/dists/trixie"
printf '%s  %s\n' "$hash" "$generated/pool/main/f/filecat/$name" | sha256sum --check
grep -Fx 'Acquire-By-Hash: yes' "$release_dir/Release"
grep -Fx "SHA256: $hash" "$release_dir/main/binary-amd64/Packages"

printf '%s\n' "${APT_ARCHIVE_PRIVATE_KEY:?Missing archive signing key}" | gpg --batch --import
unset APT_ARCHIVE_PRIVATE_KEY
sign() {
    printf '%s\n' "${APT_ARCHIVE_PASSPHRASE:?Missing archive key passphrase}" |
        gpg --batch --pinentry-mode loopback --passphrase-fd 0 --local-user "$fingerprint" --digest-algo SHA256 "$@"
}
sign --clearsign --output "$release_dir/InRelease" "$release_dir/Release"
sign --armor --detach-sign --output "$release_dir/Release.gpg" "$release_dir/Release"
unset APT_ARCHIVE_PASSPHRASE
gpgv --status-fd 1 --keyring "$public_key" "$release_dir/InRelease" |
    grep -F "[GNUPG:] VALIDSIG $fingerprint "
gpgv --keyring "$public_key" "$release_dir/Release.gpg" "$release_dir/Release"

# Keep old by-hash indexes and pool files available to clients during the Pages CDN switch.
# Aptly can hard-link pool files it imported from the checkout.
cp -aL -- "$generated/dists/." "$repo/dists/"
if [[ ! -e "$pool/$name" ]]; then
    install -m 0644 "$generated/pool/main/f/filecat/$name" "$pool/$name"
fi
sed -Ei "s/(FileCat )[0-9]+[.][0-9]+[.][0-9]+( for Debian 13)/\1$version\2/" "$repo/index.html"
grep -F "FileCat $version for Debian 13" "$repo/index.html"
printf 'ready=true\nversion=%s\n' "$version" >>"${GITHUB_OUTPUT:?Missing workflow output file}"
