#!/usr/bin/env bash
# Check the installed launch-guard tmpfiles contract in a disposable root.
set -euo pipefail

if [[ $(id -u) -ne 0 ]]; then
  echo 'Run as root so the fixture proves installed owner and mode.' >&2
  exit 2
fi

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd -P)"
fixture="$(mktemp -d /tmp/filecat-guard-tmpfiles.XXXXXXXX)"
cleanup() {
  if [[ "$fixture" == /tmp/filecat-guard-tmpfiles.* &&
        "$(dirname -- "$fixture")" == /tmp && -d "$fixture" && ! -L "$fixture" ]]; then
    rm -rf -- "$fixture"
  fi
}
trap cleanup EXIT

mkdir -p "$fixture/run/lock" "$fixture/usr/lib/tmpfiles.d"
chmod 1777 "$fixture/run/lock"
install -m 0644 \
  "$repo_root/eng/TerminalHostComparison/filecat-launch-guard.tmpfiles.conf" \
  "$fixture/usr/lib/tmpfiles.d/filecat-launch-guard.conf"

create_guard() {
  systemd-tmpfiles --root="$fixture" --create \
    "$fixture/usr/lib/tmpfiles.d/filecat-launch-guard.conf"
}

create_guard
for name in admission active; do
  path="$fixture/run/lock/filecat-launch-v1.$name"
  [[ -f "$path" && ! -L "$path" ]]
  [[ "$(stat -c '%u:%g:%a' -- "$path")" == 0:0:644 ]]
done

before_admission="$(stat -c '%d:%i' -- "$fixture/run/lock/filecat-launch-v1.admission")"
before_active="$(stat -c '%d:%i' -- "$fixture/run/lock/filecat-launch-v1.active")"
create_guard
[[ "$(stat -c '%d:%i' -- "$fixture/run/lock/filecat-launch-v1.admission")" == "$before_admission" ]]
[[ "$(stat -c '%d:%i' -- "$fixture/run/lock/filecat-launch-v1.active")" == "$before_active" ]]

echo 'Launch guard tmpfiles: root ownership, mode 0644 and stable inodes verified.'
