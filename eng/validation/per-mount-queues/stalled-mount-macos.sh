#!/bin/bash
# A real mount that stops answering, for PerMountQueueTests.A_stalled_mount_holds_only_its_own_listings on macOS, with no
# administrator rights: a read-only WebDAV server on 127.0.0.1 (readonly_webdav.py) is mounted with mount_webdav in a
# folder of the account's own, then stopped with SIGSTOP. The test lists a folder on that mount and a folder on the
# startup disk, then lets the server go on with SIGCONT. -S keeps the system's dialogs away (sign-in and "server
# connections interrupted"). Leaves no mount, server or folder behind.
#
# Usage: stalled-mount-macos.sh <FileCat.Core.Tests runner> [runner arguments...]
#   for example: stalled-mount-macos.sh dotnet tests/FileCat.Core.Tests/bin/Release/net10.0/FileCat.Core.Tests.dll
# FILECAT_TEST_STALLED_KEYING=root runs the same test with every local path keyed "/", as before 1.1.0.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
[ $# -gt 0 ] || { echo "usage: $0 <FileCat.Core.Tests runner> [arguments...]" >&2; exit 2; }
command -v mount_webdav >/dev/null && command -v python3 >/dev/null || { echo "mount_webdav and python3 are needed" >&2; exit 2; }
work=$(mktemp -d "$HOME/filecat-stalled-mount.XXXXXX")
mnt=$work/mnt
server=
runner=
cleanup() {
    if [ -n "$server" ]; then kill -CONT "$server" 2>/dev/null || true; fi
    if [ -n "$runner" ]; then kill "$runner" 2>/dev/null || true; fi
    if mount | grep -qF " on $mnt ("; then umount "$mnt" 2>/dev/null || diskutil unmount force "$mnt" >/dev/null 2>&1 || true; fi
    if [ -n "$server" ]; then kill "$server" 2>/dev/null || true; wait "$server" 2>/dev/null || true; fi
    if mount | grep -qF " on $mnt ("; then echo "WARNING: $mnt is still mounted" >&2; else rm -rf "$work"; fi
}
trap cleanup EXIT
mkdir -p "$work/served/stalled" "$mnt" "$work/other"
for i in 1 2 3; do echo "$i" > "$work/served/stalled/f$i.txt"; done
for i in $(seq 1 50); do echo "$i" > "$work/other/file$i.txt"; done

python3 "$here/readonly_webdav.py" "$work/served" "$work/port" 2> "$work/webdav.log" &
server=$!
for _ in $(seq 1 300); do [ -s "$work/port" ] && break; sleep 0.1; done
port=$(cat "$work/port")
# Seen on the test Mac: the server stays mounted and every listing there waits for at least 40 s while it is stopped.
mount_webdav -S -o nobrowse "http://127.0.0.1:$port/" "$mnt"
mount | grep -F " on $mnt ("
# The mount's root is read; the folder the test lists is not, so its listing needs the server.
ls "$mnt" > /dev/null
sleep 2
kill -STOP "$server"
echo "stopped the WebDAV server, process $server (port $port)"

export FILECAT_TEST_STALLED_FOLDER="$mnt/stalled" FILECAT_TEST_LOCAL_FOLDER="$work/other"
export FILECAT_TEST_STALLED_RESUME="kill -CONT $server"
"$@" -method FileCat.Core.Tests.PerMountQueueTests.A_stalled_mount_holds_only_its_own_listings -showLiveOutput &
runner=$!
# At most five minutes: the trap lets the server go on and unmounts, whatever the test did.
for _ in $(seq 1 300); do kill -0 "$runner" 2>/dev/null || break; sleep 1; done
if kill -0 "$runner" 2>/dev/null; then echo "the test runner did not finish in 5 minutes" >&2; exit 124; fi
set +e
wait "$runner"
status=$?
set -e
runner=
echo "test runner exited $status"
echo "WebDAV requests seen by the server:"
grep -c '"' "$work/webdav.log" || true
exit $status
