#!/bin/sh
# Provision FileCat's machine launch guard for an unpacked tarball: the desktop's FileCat-<ver>-linux-x64.tar.gz or the
# terminal's filecat-tui server tarball, which both ship it. Run once per machine as root:
#   sudo ./install-launch-guard.sh            install the tmpfiles rule and create the two lock files now
#   sudo ./install-launch-guard.sh --remove   remove the rule; the lock files stay until the next reboot
# The filecat-tui and filecat packages provision the same guard themselves; this is only for the tarballs.
set -eu
rule=/etc/tmpfiles.d/filecat-launch-guard.conf
here=$(dirname "$(readlink -f "$0")")
if [ "$(id -u)" != 0 ]; then
  echo "install-launch-guard.sh: run it as root, for example: sudo $0" >&2
  exit 1
fi
case "${1:-}" in
  --remove)
    # Never unlink the lock files themselves: a running FileCat may hold them. /run is cleared at reboot.
    rm -f "$rule"
    echo "Removed $rule. The guard's lock files in /run/lock stay until the next reboot."
    exit 0 ;;
  '') ;;
  *) echo "usage: $0 [--remove]" >&2; exit 2 ;;
esac
if ! command -v systemd-tmpfiles >/dev/null 2>&1; then
  echo "install-launch-guard.sh: systemd-tmpfiles is required to provision the guard." >&2
  exit 1
fi
install -D -m 0644 -o root -g root "$here/filecat-launch-guard.conf" "$rule"
systemd-tmpfiles --create "$rule"
echo "Installed $rule and provisioned /run/lock/filecat-launch-v1.admission and .active."
