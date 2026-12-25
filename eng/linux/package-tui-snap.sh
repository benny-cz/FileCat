#!/usr/bin/env bash
# Pack a FileCat Linux x64 terminal bundle and Ubuntu Noble's libicu74 for the core24 base.
# Sign the resulting file with the publisher key after validation.
set -euo pipefail
umask 022

if (( $# != 4 )); then
    echo "Usage: $0 SNAP_VERSION TERMINAL_TAR_GZ LIBICU74_DEB OUTPUT_DIRECTORY" >&2
    exit 2
fi
version=$1
if [[ ! $version =~ ^[0-9]+\.[0-9]+\.[0-9]+-snap-preview\.[0-9]+$ ]]; then
    echo "Invalid Snap preview version: $version" >&2
    exit 2
fi
if [[ $(dpkg-deb -f "$3" Package) != libicu74 || $(dpkg-deb -f "$3" Architecture) != amd64 ]]; then
    echo 'The core24 preview requires the Ubuntu libicu74 amd64 package.' >&2
    exit 2
fi
out=$4
name="filecat-tui_${version}_amd64.snap"
mkdir -p -- "$out"
if [[ -e $out/$name ]]; then
    echo "Refusing to overwrite $out/$name" >&2
    exit 1
fi

stage=$(mktemp -d)
trap 'rm -rf -- "$stage"' EXIT
chmod 755 "$stage"
install -d "$stage/meta" "$stage/bin" "$stage/app"
tar -xzf "$2" -C "$stage/app" --strip-components=1
test -x "$stage/app/filecat-tui"
test -f "$stage/app/filecat-launch-guard.conf"
dpkg-deb -x "$3" "$stage"

cat > "$stage/meta/snap.yaml" <<EOF
name: filecat-tui
version: '$version'
summary: Dual-pane file manager for terminals
description: |
  FileCat's keyboard-driven terminal edition for Linux amd64.
  This preview takes FileCat's machine launch lock exclusively for the session.
base: core24
confinement: strict
grade: devel
architectures: [amd64]
license: MIT
plugs:
  filecat-launch-guard:
    interface: system-files
    read:
      - /proc/locks
    write:
      - /run/lock/filecat-launch-v1.admission
      - /run/lock/filecat-launch-v1.active
apps:
  filecat-tui:
    command: bin/launch
    plugs: [home, filecat-launch-guard]
EOF

cat > "$stage/bin/launch" <<'EOF'
#!/bin/sh
set -eu
export FILECAT_TUI_SINGLE_HOST=1
export XDG_CONFIG_HOME="$SNAP_USER_COMMON/config"
export XDG_DATA_HOME="$SNAP_USER_COMMON/share"
export LD_LIBRARY_PATH="$SNAP/usr/lib/x86_64-linux-gnu"
# HOME is the snap's private folder (~/snap/filecat-tui/<revision>), so a session would open its right panel there.
# A plain session start opens the real home instead: no options, or only --left, --profile and --data and the options
# filecat-tui takes off before it reads the others (--ui-language, --theme, --colors, --charset, --choosedir, with a value
# or "="). HOME stays private, so nothing reads the dotfiles the home interface denies. Any other option is passed on unchanged.
plain=1
value=0
for arg in "$@"; do
  if [ "$value" = 1 ]; then value=0; continue; fi
  case "$arg" in
    --left|--profile|--data|--ui-language|--theme|--colors|--charset|--choosedir) value=1 ;;
    --ui-language=?*|--theme=?*|--colors=?*|--charset=?*|--choosedir=?*) ;;
    *) plain=0 ;;
  esac
done
if [ "$plain" = 1 ] && [ "$value" = 0 ] && [ -n "${SNAP_REAL_HOME:-}" ]; then
  set -- "$@" --right "$SNAP_REAL_HOME"
fi
exec "$SNAP/app/filecat-tui" "$@"
EOF
chmod 755 "$stage/bin/launch"
snap pack --filename="$name" "$stage" "$out"
