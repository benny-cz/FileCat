#!/usr/bin/env bash
# Assemble a local, unsigned FileCat Flatpak for the account-only bridge qualification route.
# This is not a release recipe: it does not sign, install, upload or enable a capability.
set -euo pipefail

if [[ $# != 2 || "$(uname -s)" != Linux || "$(uname -m)" != x86_64 ]]; then
  echo 'Usage (Linux x64): package-app-dev.sh PUBLISHED_FILECAT_DIRECTORY NEW_OUTPUT_DIRECTORY' >&2
  exit 2
fi

publish=$(realpath -e -- "$1")
output=$(realpath -m -- "$2")
if [[ "$output/" == "$publish/"* || "$publish/" == "$output/"* ]]; then
  echo 'The output directory must be separate from the published payload tree.' >&2
  exit 2
fi
if [[ ! -x "$publish/FileCat" || ! -f "$publish/FileCat.dll" ||
      ! -f "$publish/FileCat.Core.dll" || ! -f "$publish/FileCat.deps.json" ||
      -e "$output" ]]; then
  echo 'A self-contained FileCat publish and a new output directory are required.' >&2
  exit 2
fi
if ! flatpak info --system org.freedesktop.Platform/x86_64/25.08 >/dev/null 2>&1; then
  echo 'Install org.freedesktop.Platform/x86_64/25.08 in this disposable VM first.' >&2
  exit 2
fi

mkdir -p -- "$output"
flatpak build-init "$output/build" org.filecat.BridgeAppDev \
  org.freedesktop.Platform org.freedesktop.Platform 25.08
install -d "$output/build/files/bin"
cp -a -- "$publish/." "$output/build/files/bin/"
chmod -R u=rwX,go=rX "$output/build/files/bin"
chmod 0755 "$output/build/files/bin/FileCat"
flatpak build-finish "$output/build" --command=FileCat \
  --filesystem=/run/filecat/bridge-v1.sock --socket=x11 --socket=wayland --share=ipc
flatpak build-export "$output/repo" "$output/build" dev
flatpak info --system --show-commit org.freedesktop.Platform/x86_64/25.08
printf 'Development app repository: %s/repo\n' "$output"
