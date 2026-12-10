#!/bin/sh
# Provision the shared macOS machine launch guard for FileCat.app and filecat-tui. Run once per Mac as root:
#   sudo ./install-launch-guard.sh            create the guard folder and its two empty files
#   sudo ./install-launch-guard.sh --remove   remove them (a running FileCat then refuses further file changes)
# FileCat only ever opens these files for reading and locks them; it never writes to them, so they stay empty. A
# FileCat refuses to start until they exist, owned by root and writable by no one else.
set -eu
parent="/Library/Application Support/FileCat"
root="$parent/launch-v1"
if [ "$(id -u)" != 0 ]; then
  echo "install-launch-guard.sh: run it as root, for example: sudo $0" >&2
  exit 1
fi
case "${1:-}" in
  --remove)
    rm -f "$root/filecat-launch-v1.admission" "$root/filecat-launch-v1.peers"
    rmdir "$root" 2>/dev/null || true
    rmdir "$parent" 2>/dev/null || true
    echo "Removed the FileCat launch guard from $root."
    exit 0 ;;
  '') ;;
  *) echo "usage: $0 [--remove]" >&2; exit 2 ;;
esac
umask 022
for dir in "$parent" "$root"; do
  if [ -L "$dir" ]; then echo "install-launch-guard.sh: $dir is a link; remove it first." >&2; exit 1; fi
  if [ ! -d "$dir" ]; then mkdir "$dir"; fi
  chown root:wheel "$dir"
  chmod 0755 "$dir"
done
for leaf in filecat-launch-v1.admission filecat-launch-v1.peers; do
  file="$root/$leaf"
  if [ -L "$file" ]; then echo "install-launch-guard.sh: $file is a link; remove it first." >&2; exit 1; fi
  if [ ! -f "$file" ]; then : > "$file"; fi
  chown root:wheel "$file"
  chmod 0644 "$file"
done
echo "Provisioned the FileCat launch guard in $root."
