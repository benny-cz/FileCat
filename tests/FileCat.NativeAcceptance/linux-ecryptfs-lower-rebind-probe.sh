#!/usr/bin/env bash
# Run only as root in a disposable Linux VM with ecryptfs-utils installed.
# Shows whether the mounted ecryptfs view follows a renamed/rebound lower path.
set -euo pipefail

if [[ $(id -u) -ne 0 ]]; then
    echo 'Run as root in a disposable VM.' >&2
    exit 2
fi

base=/var/lib/filecat-ecryptfs-rebind-qa
lower=$base/lower
pinned=$base/lower-renamed
upper=/mnt/filecat-ecryptfs-rebind-qa
if [[ -e $base || -e $upper ]]; then
    echo 'The disposable fixture paths already exist.' >&2
    exit 2
fi

install -d -m 0755 "$base"
install -d -m 0700 -o fcqa -g fcqa "$lower" "$upper"
passphrase=$(openssl rand -hex 24)
mapfile -t signatures < <(printf '%s\n' "$passphrase" | ecryptfs-add-passphrase --fnek - | sed -n 's/.*\[\([0-9a-f]\{16\}\)\].*/\1/p')
unset passphrase
if [[ ${#signatures[@]} -ne 2 ]]; then
    echo 'Failed to register both ecryptfs keys.' >&2
    exit 3
fi
keyctl link @u @s
mount -i -t ecryptfs -o "ecryptfs_sig=${signatures[0]},ecryptfs_fnek_sig=${signatures[1]},ecryptfs_cipher=aes,ecryptfs_key_bytes=16" "$lower" "$upper"

echo "guest=$(hostname) arch=$(uname -m) kernel=$(uname -r)"
echo "before_upper=$(findmnt -T "$upper" -n -o ID,FSTYPE,TARGET)"
echo "before_lower=$(findmnt -T "$lower" -n -o ID,FSTYPE,TARGET)"
echo "before_upper_inode=$(stat -c '%d:%i' "$upper")"
echo "before_lower_inode=$(stat -c '%d:%i' "$lower")"
echo "before_upper_statfs=$(stat -f -c '%t:%i' "$upper")"
echo "before_lower_statfs=$(stat -f -c '%t:%i' "$lower")"
runuser -u fcqa -- sh -c 'printf %s first-encrypted-qa-sentinel > "$1"' sh "$upper/first.state"
sync

mv "$lower" "$pinned"
install -d -m 0700 -o fcqa -g fcqa "$lower"
echo "recreated_source_path=$(findmnt -T "$lower" -n -o ID,FSTYPE,TARGET)"
echo "recreated_source_path_inode=$(stat -c '%d:%i' "$lower")"
echo "upper_inode_after_recreate=$(stat -c '%d:%i' "$upper")"
echo "recreated_source_path_statfs=$(stat -f -c '%t:%i' "$lower")"
echo "upper_statfs_after_recreate=$(stat -f -c '%t:%i' "$upper")"
mount -t tmpfs -o size=8m,mode=0700,uid=$(id -u fcqa),gid=$(id -g fcqa) tmpfs "$lower"
echo "after_upper=$(findmnt -T "$upper" -n -o ID,FSTYPE,TARGET)"
echo "after_upper_inode=$(stat -c '%d:%i' "$upper")"
echo "after_upper_statfs=$(stat -f -c '%t:%i' "$upper")"
echo "after_source_path=$(findmnt -T "$lower" -n -o ID,FSTYPE,TARGET)"
echo "after_pinned_lower=$(findmnt -T "$pinned" -n -o ID,FSTYPE,TARGET)"
echo "after_pinned_inode=$(stat -c '%d:%i' "$pinned")"
echo "after_source_path_inode=$(stat -c '%d:%i' "$lower")"
echo "after_pinned_statfs=$(stat -f -c '%t:%i' "$pinned")"
echo "after_source_path_statfs=$(stat -f -c '%t:%i' "$lower")"

runuser -u fcqa -- sh -c 'printf %s second-encrypted-qa-sentinel > "$1"' sh "$upper/second.state"
sync
test "$(cat "$upper/second.state")" = second-encrypted-qa-sentinel
test "$(find "$pinned" -type f | wc -l)" -eq 2
test "$(find "$lower" -type f | wc -l)" -eq 0
if grep -R -a -F -q -e first-encrypted-qa-sentinel -e second-encrypted-qa-sentinel "$pinned"; then
    echo 'Plaintext appeared in the lower store.' >&2
    exit 4
else
    scan_status=$?
    if [[ $scan_status -ne 1 ]]; then
        echo "Lower-store scan failed with status $scan_status." >&2
        exit 4
    fi
fi
echo 'pinned_lower_encrypted_file_count=2'
echo 'rebound_source_path_file_count=0'
echo 'plaintext_lower_match=false'
echo 'readback_after_rebind=ok'
echo "finished_utc=$(date -u +%FT%TZ)"
