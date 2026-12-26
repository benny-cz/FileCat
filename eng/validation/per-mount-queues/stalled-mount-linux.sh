#!/usr/bin/env bash
# A real mount that stops answering, for PerMountQueueTests.A_stalled_mount_holds_only_its_own_listings on Linux: an NTFS
# image mounted with ntfs-3g, a FUSE server (run as root through passwordless sudo), is stopped with SIGSTOP. The test
# lists a folder on that mount and a folder on the root file system, then lets the server go on with SIGCONT. Leaves no
# mount, image or folder behind.
#
# Needs: ntfs-3g (ntfs-3g and mkntfs), passwordless sudo.
# Usage: stalled-mount-linux.sh <FileCat.Core.Tests runner> [runner arguments...]
#   for example: stalled-mount-linux.sh ./FileCat.Core.Tests     (a self-contained publish)
# FILECAT_TEST_STALLED_KEYING=root runs the same test with every local path keyed "/", as before 1.1.0.
set -euo pipefail
[ $# -gt 0 ] || { echo "usage: $0 <FileCat.Core.Tests runner> [arguments...]" >&2; exit 2; }
PATH=$PATH:/usr/sbin:/sbin
command -v ntfs-3g >/dev/null && command -v mkntfs >/dev/null || { echo "ntfs-3g and mkntfs are needed (package ntfs-3g)" >&2; exit 2; }
sudo -n true || { echo "passwordless sudo is needed to mount and stop the FUSE server" >&2; exit 2; }
work=$(mktemp -d /var/tmp/filecat-stalled-mount.XXXXXX)
mnt=$work/mnt
image=$work/ntfs.img
server=
cleanup() {
    if [ -n "$server" ]; then sudo -n kill -CONT "$server" 2>/dev/null || true; fi
    if mountpoint -q "$mnt"; then sudo -n umount "$mnt" 2>/dev/null || sudo -n umount -l "$mnt" || true; fi
    if mountpoint -q "$mnt"; then echo "WARNING: $mnt is still mounted" >&2; else rm -rf "$work"; fi
}
trap cleanup EXIT
mkdir -p "$mnt" "$work/other"
for i in $(seq 1 50); do echo "$i" > "$work/other/file$i.txt"; done
truncate -s 64M "$image"
mkntfs -F -Q -q "$image" 2> "$work/mkntfs.log" || { cat "$work/mkntfs.log" >&2; exit 1; }
sudo -n ntfs-3g -o "allow_other,uid=$(id -u),gid=$(id -g)" "$image" "$mnt"
for p in $(pgrep -x ntfs-3g); do
    if tr '\0' ' ' < "/proc/$p/cmdline" | grep -qF -- "$image"; then server=$p; fi
done
[ -n "$server" ] || { echo "the ntfs-3g server was not found" >&2; exit 1; }
grep -F " $mnt " /proc/self/mountinfo
mkdir "$mnt/stalled"
for i in 1 2 3; do echo "$i" > "$mnt/stalled/f$i.txt"; done
sync
# Past the kernel's cached names and attributes (one second for ntfs-3g); a folder's listing always asks the server.
sleep 2
sudo -n kill -STOP "$server"
echo "stopped the ntfs-3g FUSE server, process $server"

export FILECAT_TEST_STALLED_FOLDER="$mnt/stalled" FILECAT_TEST_LOCAL_FOLDER="$work/other"
export FILECAT_TEST_STALLED_RESUME="sudo -n kill -CONT $server"
set +e
timeout --kill-after=10s 300s "$@" -method FileCat.Core.Tests.PerMountQueueTests.A_stalled_mount_holds_only_its_own_listings -showLiveOutput
status=$?
set -e
echo "test runner exited $status"
exit $status
