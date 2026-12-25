#!/usr/bin/env bash
set -euo pipefail

[[ $(id -u) -eq 0 ]]
base=/tmp/filecat-ecryptfs-retry-20261216
upper=$base/home
lower=/var/lib/filecat-ecryptfs-retry-20261216/lower
out=/tmp/filecat-ecryptfs-retry-results-20261216
[[ ! -e $base && ! -e $out && ! -e ${lower%/lower} ]] || { echo 'fixture already exists' >&2; exit 2; }
install -d -m 0755 "$base" "${lower%/lower}"
install -d -m 0700 -o fcqa -g fcqa "$upper" "$lower" "$out"
passphrase=$(openssl rand -hex 24)
mapfile -t signatures < <(printf '%s\n' "$passphrase" | ecryptfs-add-passphrase --fnek - |
    sed -n 's/.*\[\([0-9a-f]\{16\}\)\].*/\1/p')
unset passphrase
[[ ${#signatures[@]} -eq 2 ]] || { echo 'ecryptfs key setup failed' >&2; exit 3; }
keyctl link @u @s
mount -i -t ecryptfs -o "ecryptfs_sig=${signatures[0]},ecryptfs_fnek_sig=${signatures[1]},ecryptfs_cipher=aes,ecryptfs_key_bytes=16" "$lower" "$upper"
chmod 0700 "$upper"
install -d -m 0700 -o fcqa -g fcqa "$base/runtime" "$base/control-config" "$base/control-data"
{
    date -u '+start_utc=%Y-%m-%dT%H:%M:%SZ'
    printf 'os='; . /etc/os-release; echo "$PRETTY_NAME"
    echo "guest=$(hostname) kernel=$(uname -r) arch=$(uname -m) user=$(id fcqa)"
    echo "package=$(dpkg-query -W filecat)"
    echo "upper=$(findmnt -T "$upper" -n -o ID,SOURCE,FSTYPE,TARGET)"
    echo "lower=$(findmnt -T "$lower" -n -o ID,SOURCE,FSTYPE,TARGET)"
    echo "upper_statfs=$(stat -f -c %t "$upper")"
    sha256sum /tmp/filecat_1.1.1-dev.ecryptfs.1_amd64.deb /opt/filecat/FileCat /opt/filecat/FileCat.Core.dll
} > "$out/host.txt"
cat "$out/host.txt"
