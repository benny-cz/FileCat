#!/usr/bin/env bash
# Builds filecat-flatpak-bridge, the host service of FileCat's Flatpak, as a .deb for every architecture, and its SBOM.
#   eng/flatpak-bridge/package-host.sh VERSION ARTIFACTS_DIR
# VERSION is that of the FileCat packages it is released with: X.Y.Z for a release or candidate, X.Y.Z-<pre> for a preview
# or development build. eng/fedora/build-rpms.sh builds the RPM; the pacman package (eng/arch) unpacks this .deb.
set -euo pipefail
export LC_ALL=C
umask 022
if (( $# != 2 )); then echo "Usage: $0 VERSION ARTIFACTS_DIR" >&2; exit 2; fi
version=$1
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z]+(\.[0-9A-Za-z]+)*)?$ ]] || { echo "Unsupported version: $version" >&2; exit 2; }
artifacts="$(realpath -e -- "$2")"
here="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)"
root="$(cd -- "$here/../.." && pwd -P)"
name=filecat-flatpak-bridge
deb="$artifacts/${name}_${version}_all.deb"
sbom="$artifacts/sbom-$version-linux-x64-flatpak-bridge-deb.spdx.json"
for output in "$deb" "$sbom"; do
  [ ! -e "$output" ] || { echo "Refusing to overwrite $output" >&2; exit 2; }
done

commit="$(git -C "$root" rev-parse HEAD)"
created="$(git -C "$root" show -s --format=%cI "$commit")"
# The files' times are the commit's, so a rebuild gives the same package.
SOURCE_DATE_EPOCH="${SOURCE_DATE_EPOCH:-$(git -C "$root" show -s --format=%ct "$commit")}"
export SOURCE_DATE_EPOCH
# The SBOM names its source as the other packages' do: uncommitted inputs are refused in CI, and named by a hash elsewhere.
inputs=(eng/flatpak-bridge eng/linux/own_files_sbom.py LICENSE)
source_identity="$commit"
if [ -n "$(git -C "$root" status --porcelain=v1 --untracked-files=all -- "${inputs[@]}")" ]; then
  if [ "${GITHUB_ACTIONS:-}" = true ]; then echo "Release packaging needs a clean checkout of every build input." >&2; exit 1; fi
  source_identity="$commit+dirty.$(cd "$root" && find "${inputs[@]}" -type f | sort | xargs sha256sum | sha256sum | cut -d' ' -f1)"
  echo "warning: packaging uncommitted changes; the SBOM records source $source_identity" >&2
fi

stage="$(mktemp -d)"
trap 'rm -rf -- "$stage"' EXIT
package="$stage/package"
install -Dm 0755 "$here/filecat-account-bridge.py" "$package/usr/libexec/filecat/filecat-account-bridge.py"
install -Dm 0644 "$here/filecat-account-bridge.socket" "$package/usr/lib/systemd/system/filecat-account-bridge.socket"
install -Dm 0644 "$here/filecat-account-bridge.service" "$package/usr/lib/systemd/system/filecat-account-bridge.service"
install -Dm 0644 "$here/filecat-launch-guard.conf" "$package/usr/share/$name/filecat-launch-guard.conf"
install -Dm 0644 "$here/host-readme.txt" "$package/usr/share/doc/$name/README"
install -Dm 0644 "$root/LICENSE" "$package/usr/share/doc/$name/copyright"
python3 "$root/eng/linux/own_files_sbom.py" --tree "$package" --package "$name" --format deb --version "$version" \
  --source "$source_identity" --created "$created" --tool eng/flatpak-bridge/package-host.sh --output "$sbom" \
  usr/libexec/filecat/filecat-account-bridge.py usr/lib/systemd/system/filecat-account-bridge.socket \
  usr/lib/systemd/system/filecat-account-bridge.service "usr/share/$name/filecat-launch-guard.conf" \
  "usr/share/doc/$name/README" "usr/share/doc/$name/copyright"

mkdir "$package/DEBIAN"
cat > "$package/DEBIAN/control" <<EOF
Package: $name
Version: ${version/-/\~}
Section: utils
Priority: optional
Architecture: all
Installed-Size: $(du -sk --apparent-size --exclude=DEBIAN "$package" | cut -f1)
Maintainer: FileCat contributors <filecat@users.noreply.github.com>
Homepage: https://www.filecat.eu/
Depends: python3 (>= 3.10), systemd (>= 252)
Description: Launch locks for FileCat's Flatpak
 FileCat starts only while it holds a lock of the computer and one of the
 account. They keep two FileCats from changing the same files at once, and a
 scan of a disk apart from running FileCats. FileCat's Flatpak cannot reach
 them from its sandbox. This small service, which systemd starts with the
 first FileCat, hands them out. FileCat's other packages do not need it.
EOF
# The scripts follow debhelper's: a first installation turns the socket on, and an administrator who turns it off keeps
# it off through updates. No script removes a lock file, because a running FileCat may hold it.
cat > "$package/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e
socket=filecat-account-bridge.socket
case "$1" in
  configure|abort-upgrade|abort-deconfigure|abort-remove)
    deb-systemd-helper unmask "$socket" >/dev/null || true
    if deb-systemd-helper --quiet was-enabled "$socket"; then
      deb-systemd-helper enable "$socket" >/dev/null || true
    else
      deb-systemd-helper update-state "$socket" >/dev/null || true
    fi
    if [ -d /run/systemd/system ]; then
      systemctl --system daemon-reload >/dev/null || true
      # Restarting the socket ends a service that runs the previous version; the next FileCat starts this one.
      deb-systemd-invoke restart "$socket" >/dev/null || true
    fi
    ;;
esac
EOF
cat > "$package/DEBIAN/prerm" <<'EOF'
#!/bin/sh
set -e
if [ "$1" = remove ] && [ -d /run/systemd/system ]; then
  deb-systemd-invoke stop filecat-account-bridge.socket filecat-account-bridge.service >/dev/null || true
fi
EOF
cat > "$package/DEBIAN/postrm" <<'EOF'
#!/bin/sh
set -e
if [ "$1" = remove ] && [ -d /run/systemd/system ]; then
  systemctl --system daemon-reload >/dev/null || true
fi
if [ "$1" = purge ] && [ -x /usr/bin/deb-systemd-helper ]; then
  deb-systemd-helper purge filecat-account-bridge.socket >/dev/null || true
fi
EOF
chmod 0755 "$package/DEBIAN/postinst" "$package/DEBIAN/prerm" "$package/DEBIAN/postrm"
if [ -n "$(find "$package" -perm /022 ! -type l -print -quit)" ]; then
  echo "The package would hold group- or other-writable files." >&2; exit 2
fi
find "$package" -exec touch --no-dereference --date="@$SOURCE_DATE_EPOCH" {} +
dpkg-deb --root-owner-group --build "$package" "$deb"
(cd "$artifacts" && sha256sum "$(basename "$deb")" "$(basename "$sbom")")
