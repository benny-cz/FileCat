#!/usr/bin/env bash
# Root-only disposable qualification of the native elevated launcher in a development tarball.
# Extract under /run tmpfs, keep the payload root-owned, and remove it even if the PTY probe fails.
set -euo pipefail
if [[ $# -ne 1 || $(id -u) -ne 0 ]]; then
  echo 'usage (as root): run-elevated-read-only-linux.sh FILECAT_TUI_TARBALL' >&2
  exit 2
fi
here="$(cd "$(dirname "$0")" && pwd -P)"
root="$(mktemp -d /run/filecat-elevated-qa.XXXXXXXX)"
case "$root" in /run/filecat-elevated-qa.*) ;; *) echo 'Unsafe QA path.' >&2; exit 2 ;; esac
trap 'rm -rf -- "$root"' EXIT
chmod 0700 "$root"
tar -xzf "$1" -C "$root"
shopt -s nullglob
payloads=("$root"/filecat-tui-*)
if [[ ${#payloads[@]} -ne 1 || ! -x ${payloads[0]}/filecat-tui-admin ]]; then
  echo 'Expected one tarball payload with its native administrator launcher.' >&2
  exit 2
fi
payload="${payloads[0]}"
chown -R root:root "$root"
systemd-tmpfiles --create "$here/filecat-launch-guard.tmpfiles.conf"
sha256sum "$1" "$payload/filecat-tui" "$payload/filecat-tui-admin"
python3 "$here/test-elevated-read-only.py" "$payload/filecat-tui-admin" --apphost "$payload/filecat-tui"
