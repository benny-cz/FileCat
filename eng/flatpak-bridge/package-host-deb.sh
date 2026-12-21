#!/usr/bin/env bash
# Build a development-only host bridge .deb. This does not publish or select a FileCat candidate.
set -euo pipefail
umask 022

if [[ $# < 1 || $# > 2 || $1 != --development-host-only ]]; then
  echo 'Usage: package-host-deb.sh --development-host-only [0.0.0~dev.N]' >&2
  exit 2
fi
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
ARCH="$(dpkg --print-architecture)"
case "$ARCH" in
  amd64|arm64) ;;
  *) echo "The development bridge has not been checked on $ARCH." >&2; exit 2 ;;
esac
VERSION="${2:-0.0.0~dev.1}"
if [[ ! "$VERSION" =~ ^0\.0\.0~dev\.[1-9][0-9]*$ ]]; then
  echo 'Only a 0.0.0~dev.N package can be built by this recipe.' >&2
  exit 2
fi
OUT="$ROOT/.tmp/post-1-1-tests/flatpak-bridge-package"
mkdir -p "$OUT"
# DrvFs presents Windows worktree directories as mode 0777 to dpkg-deb. Stage
# the tiny package on this VM's private tmpfs; its source and output stay in the worktree.
STAGE="$(mktemp -d /run/filecat-bridge-package.XXXXXXXX)"
cleanup() { rm -rf -- "$STAGE"; }
trap cleanup EXIT
PKG="$STAGE/package"
mkdir -p "$PKG/DEBIAN"

install -Dm 0755 "$ROOT/eng/flatpak-bridge/filecat-account-bridge.py" \
  "$PKG/usr/libexec/filecat/filecat-account-bridge.py"
install -Dm 0644 "$ROOT/eng/flatpak-bridge/filecat-account-bridge.socket" \
  "$PKG/usr/lib/systemd/system/filecat-account-bridge.socket"
install -Dm 0644 "$ROOT/eng/flatpak-bridge/filecat-account-bridge.service" \
  "$PKG/usr/lib/systemd/system/filecat-account-bridge.service"
install -Dm 0644 "$ROOT/eng/flatpak-bridge/filecat-launch-guard.conf" \
  "$PKG/usr/share/filecat-flatpak-bridge/filecat-launch-guard.conf"
install -Dm 0644 "$ROOT/eng/flatpak-bridge/README.md" \
  "$PKG/usr/share/doc/filecat-flatpak-bridge/README.md"
install -Dm 0644 "$ROOT/LICENSE" "$PKG/usr/share/doc/filecat-flatpak-bridge/copyright"

if ! source_commit="$(git -C "$ROOT" rev-parse HEAD 2>/dev/null)"; then
  # WSL sees a Windows-created worktree's .git pointer as E:/..., which its
  # Git cannot resolve. Use that pointer only to read this worktree's HEAD.
  git_pointer="$(sed -n 's/^gitdir: //p' "$ROOT/.git")"
  if [[ ! "$git_pointer" =~ ^([A-Za-z]):/(.+)$ ]]; then
    echo 'Cannot identify this worktree source commit.' >&2
    exit 2
  fi
  drive="${BASH_REMATCH[1],,}"
  git_directory="/mnt/$drive/${BASH_REMATCH[2]}"
  source_commit="$(git --git-dir="$git_directory" --work-tree="$ROOT" rev-parse HEAD)"
fi
source_hash="$(sha256sum \
  "$ROOT/eng/flatpak-bridge/filecat-account-bridge.py" \
  "$ROOT/eng/flatpak-bridge/filecat-account-bridge.service" \
  "$ROOT/eng/flatpak-bridge/filecat-account-bridge.socket" \
  "$ROOT/eng/flatpak-bridge/filecat-launch-guard.conf" \
  "$ROOT/eng/flatpak-bridge/package-host-deb.sh" \
  "$ROOT/eng/flatpak-bridge/README.md" "$ROOT/LICENSE" | sha256sum | cut -d' ' -f1)"
printf 'source commit: %s\nsource inputs SHA-256: %s\n' "$source_commit" "$source_hash" \
  > "$PKG/usr/share/doc/filecat-flatpak-bridge/source.txt"

cat > "$PKG/DEBIAN/control" <<EOF
Package: filecat-flatpak-bridge
Version: $VERSION
Section: utils
Priority: optional
Architecture: $ARCH
Maintainer: FileCat contributors <filecat@users.noreply.github.com>
Depends: python3 (>= 3.10), systemd (>= 252)
Description: Development-only FileCat account guard bridge
 Fixed-path host guard descriptor broker for private Flatpak qualification.
 It does not authenticate a Flatpak app or enable a release capability.
EOF
cat > "$PKG/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e
if [ "$1" = configure ]; then
  # f rules retain live native/Flatpak lock inodes on an upgrade.
  systemd-tmpfiles --create /usr/share/filecat-flatpak-bridge/filecat-launch-guard.conf
  systemctl --system enable filecat-account-bridge.socket
  if [ -d /run/systemd/system ]; then
    systemctl --system daemon-reload
    systemctl --system start filecat-account-bridge.socket
  fi
fi
EOF
cat > "$PKG/DEBIAN/prerm" <<'EOF'
#!/bin/sh
set -e
case "$1" in
  upgrade|remove|deconfigure)
    if [ -d /run/systemd/system ]; then
      systemctl --system stop filecat-account-bridge.socket filecat-account-bridge.service
    fi
    if [ "$1" != upgrade ]; then
      systemctl --system disable filecat-account-bridge.socket
    fi
    ;;
esac
# Never unlink the shared machine or account lock inodes: a live client may hold them.
EOF
cat > "$PKG/DEBIAN/postrm" <<'EOF'
#!/bin/sh
set -e
if [ -d /run/systemd/system ]; then
  systemctl --system daemon-reload
fi
EOF
chmod 0755 "$PKG/DEBIAN/postinst" "$PKG/DEBIAN/prerm" "$PKG/DEBIAN/postrm"

artifact="$OUT/filecat-flatpak-bridge_${VERSION}_${ARCH}.deb"
if [[ -e "$artifact" ]]; then
  echo "Refusing to overwrite an existing development artifact: $artifact" >&2
  exit 2
fi
dpkg-deb --root-owner-group --build "$PKG" "$artifact"
sha256sum "$artifact"
