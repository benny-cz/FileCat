#!/usr/bin/env bash
# Package lifecycle of the terminal frontend on a DISPOSABLE Debian/Ubuntu machine (it installs and removes packages):
# the Breaks/Conflicts relation to an older desktop package, a clean install, command discoverability, the guard the package
# provisions, no-TTY refusal, the PTY workflow and coexistence checks (test-installed-terminal.py), the native
# libraries the process maps against the declared Depends, removal and purge, and the server tarball. With an older
# package it first installs that, uses it, and upgrades to the tested one with the same account state.
#   FILECAT_DISPOSABLE_MACHINE=1 test-terminal-deb.sh <filecat-tui.deb> <filecat-tui.tar.gz> <expected version> \
#     [<older filecat-tui.deb> <older version>]
# Needs sudo without a password, python3 and pyte (FILECAT_PYTE_PATH or installed).
# Set FILECAT_LEGACY_DESKTOP_DEB to an actual old desktop deb to test that it cannot unpack after terminal install.
# The stand-in below checks the reverse install order; it has no executable.
set -uo pipefail
export FILECAT_UI_LANGUAGE=en # The checks look for English texts.
if [ "${FILECAT_DISPOSABLE_MACHINE:-}" != 1 ]; then
  echo "This test installs and removes packages; set FILECAT_DISPOSABLE_MACHINE=1 on a disposable machine." >&2; exit 2
fi
deb=$(readlink -f "$1"); tarball=$(readlink -f "$2"); version=$3
older=${4:+$(readlink -f "$4")}; older_version=${5:-}
here=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d /tmp/filecat-deb-test-XXXXXX)
failures=0
pass() { echo "PASS $*"; }
fail() { echo "FAIL $*"; failures=$((failures + 1)); }
check() { local name=$1; shift; if "$@" >/dev/null 2>&1; then pass "$name"; else fail "$name"; fi; }

if dpkg -s filecat-tui >/dev/null 2>&1 || dpkg -s filecat >/dev/null 2>&1; then
  echo "A FileCat package is already installed; start from a clean image." >&2; exit 2
fi
check "clean image has no guard rule" test ! -e /usr/lib/tmpfiles.d/filecat-tui-launch-guard.conf

# 1. The package refuses to unpack beside a desktop package from before the machine guard.
check "package declares pre-unpack desktop conflict" test "$(dpkg-deb -f "$deb" Conflicts)" = "filecat (<< ${version%%-*}~)"
mkdir -p "$work/old-desktop/DEBIAN"
cat > "$work/old-desktop/DEBIAN/control" <<'EOF'
Package: filecat
Version: 1.0.0
Architecture: all
Maintainer: FileCat test <test@invalid>
Description: Stand-in for the FileCat 1.0.0 desktop package (no files)
EOF
dpkg-deb --root-owner-group --build "$work/old-desktop" "$work/filecat_1.0.0_all.deb" >/dev/null
sudo dpkg -i "$work/filecat_1.0.0_all.deb" >/dev/null
if sudo dpkg -i "$deb" >"$work/conflicts.txt" 2>&1; then fail "install refused next to desktop 1.0.0"
else grep -Eq "breaks filecat|conflicts with filecat" "$work/conflicts.txt" \
  && pass "install refused next to desktop 1.0.0 before unpack" || fail "desktop relation message"; fi
status=$(dpkg-query -W -f '${db:Status-Status}' filecat-tui 2>/dev/null || true)
case "$status" in
  ''|not-installed) pass "filecat-tui not unpacked next to desktop 1.0.0";;
  *) fail "filecat-tui package state after conflict: $status";;
esac
check "terminal payload was not unpacked beside desktop" test ! -e /opt/filecat-tui
sudo dpkg --purge filecat-tui >/dev/null 2>&1 || true
sudo dpkg --purge filecat >/dev/null

# 2. A clean install with apt (dependency resolution), or an upgrade from the older package with the same account state.
pty_home="$work/upgrade-home"
if [ -n "$older" ]; then
  sudo DEBIAN_FRONTEND=noninteractive apt-get install -y -q "$older" >"$work/install-older.txt" 2>&1 \
    && pass "apt installs the older package $older_version" || { fail "apt install older"; tail -20 "$work/install-older.txt"; }
  v=$(filecat-tui --version 2>&1); case "$v" in *"$older_version"*) pass "older --version names $older_version";; *) fail "older --version: $v";; esac
  python3 "$here/test-installed-terminal.py" /usr/bin/filecat-tui --state default --home "$pty_home" | grep -E '^(FAIL|RESULT)|TIMEOUT' \
    | tee "$work/pty-older.txt"
  grep -q '^RESULT PASS' "$work/pty-older.txt" && pass "older package PTY workflow" || fail "older package PTY workflow"
  inodes_before=$(stat -c '%i' /run/lock/filecat-launch-v1.admission /run/lock/filecat-launch-v1.active | tr '\n' ' ')
fi
sudo DEBIAN_FRONTEND=noninteractive apt-get install -y -q "$deb" >"$work/install.txt" 2>&1 \
  && pass "apt installs the package${older:+ over $older_version}" || { fail "apt install"; tail -20 "$work/install.txt"; }
if [ -n "$older" ]; then
  inodes_after=$(stat -c '%i' /run/lock/filecat-launch-v1.admission /run/lock/filecat-launch-v1.active | tr '\n' ' ')
  [ "$inodes_before" = "$inodes_after" ] && pass "upgrade kept the guard inodes ($inodes_after)" || fail "upgrade replaced the guard inodes"
  python3 "$here/test-installed-terminal.py" /usr/bin/filecat-tui --state default --home "$pty_home" | grep -E '^(FAIL|RESULT)|TIMEOUT' \
    | tee "$work/pty-upgraded.txt"
  grep -q '^RESULT PASS' "$work/pty-upgraded.txt" && pass "upgraded package PTY workflow with the older state" || fail "upgraded PTY workflow"
  journals=$(find "$pty_home" -name 'job-*.fcj' | wc -l)
  [ "$journals" -ge 2 ] && pass "account state kept across the upgrade ($journals job journals)" || fail "account state across the upgrade ($journals)"
fi
check "dpkg status installed" test "$(dpkg-query -W -f '${db:Status-Status}' filecat-tui)" = installed
check "filecat-tui on PATH" test "$(command -v filecat-tui)" = /usr/bin/filecat-tui
check "command links to the payload" test "$(readlink /usr/bin/filecat-tui)" = /opt/filecat-tui/filecat-tui
check "administrator command links to the native launcher" test "$(readlink /usr/bin/filecat-tui-admin)" = /opt/filecat-tui/filecat-tui-admin
check "manual page" test "$(man -w filecat-tui 2>/dev/null)" = /usr/share/man/man1/filecat-tui.1.gz
check "guard rule installed" test -f /usr/lib/tmpfiles.d/filecat-tui-launch-guard.conf
for endpoint in /run/lock/filecat-launch-v1.admission /run/lock/filecat-launch-v1.active; do
  check "guard endpoint $(basename "$endpoint") is root:root 0644" test "$(stat -c '%U:%G %a %F' "$endpoint")" = "root:root 644 regular empty file"
done
check "no group- or other-writable payload file" test -z "$(find /opt/filecat-tui -perm /022 ! -type l -print -quit)"
v=$(filecat-tui --version 2>&1); case "$v" in *"$version"*) pass "--version names $version";; *) fail "--version: $v";; esac
filecat-tui --help 2>&1 | grep -q "man filecat-tui" && pass "--help points at the manual" || fail "--help"
filecat-tui </dev/null >"$work/notty.out" 2>"$work/notty.err"; code=$?
[ $code = 2 ] && grep -q "requires an interactive terminal" "$work/notty.err" && pass "no TTY refuses with exit 2" || fail "no TTY: exit $code"

# 3. The PTY workflow and coexistence, with state in the disposable HOME's usual folders, then in a --data folder.
python3 "$here/test-installed-terminal.py" /usr/bin/filecat-tui --state default --modules "$work/modules.txt" | grep -E '^(PASS|FAIL|RESULT)|TIMEOUT|native libraries' \
  | tee "$work/pty-default.txt"
grep -q '^RESULT PASS' "$work/pty-default.txt" && pass "installed PTY workflow (default state)" || fail "installed PTY workflow (default state)"
python3 "$here/test-installed-terminal.py" /usr/bin/filecat-tui --state data | grep -E '^(FAIL|RESULT)|TIMEOUT' | tee "$work/pty-data.txt"
grep -q '^RESULT PASS' "$work/pty-data.txt" && pass "installed PTY workflow (--data state)" || fail "installed PTY workflow (--data state)"
python3 "$here/test-installed-workflows.py" /usr/bin/filecat-tui | grep -E '^(PASS|FAIL|RESULT)|TIMEOUT' | tee "$work/pty-workflows.txt"
grep -q '^RESULT PASS' "$work/pty-workflows.txt" && pass "installed inspection and archive workflows (real key sequences)" \
  || fail "installed inspection and archive workflows (real key sequences)"

# 4. Each native library mapped from outside the payload belongs to a declared dependency (or to libc6 itself).
depends=$(dpkg-query -W -f '${Depends}' filecat-tui)
while IFS= read -r library; do
  [ -n "$library" ] || continue
  owner=$(dpkg -S "$library" 2>/dev/null | head -1 | cut -d: -f1)
  [ -z "$owner" ] && owner=$(dpkg -S "$(readlink -f "$library")" 2>/dev/null | head -1 | cut -d: -f1)
  case " ${depends//,/ } " in
    *" $owner "*) pass "mapped $library comes from declared $owner";;
    *) fail "mapped $library comes from undeclared ${owner:-unknown package}";;
  esac
done < "$work/modules.txt"

# An actual pre-guard desktop package must also be refused before its executable appears after terminal installation.
if [ -n "${FILECAT_LEGACY_DESKTOP_DEB:-}" ]; then
  legacy_deb=$(readlink -f "$FILECAT_LEGACY_DESKTOP_DEB")
  check "legacy fixture is the desktop package" test "$(dpkg-deb -f "$legacy_deb" Package)" = filecat
  check "legacy payload is absent before conflict test" test ! -e /opt/filecat
  if sudo dpkg -i "$legacy_deb" >"$work/legacy-conflict.txt" 2>&1; then
    fail "installed terminal refused actual legacy desktop deb"
  else
    grep -q "conflicts with filecat" "$work/legacy-conflict.txt" \
      && pass "installed terminal refused actual legacy desktop deb before unpack" || fail "actual legacy conflict message"
  fi
  check "actual legacy executable was not unpacked" test ! -e /opt/filecat
  check "actual legacy package remains absent" test "$(dpkg-query -W -f '${db:Status-Status}' filecat 2>/dev/null || true)" = not-installed
  check "terminal package still verifies after refusal" test -z "$(sudo dpkg -V filecat-tui)"
  sudo dpkg --purge filecat >/dev/null 2>&1 || true
fi

# 5. Removal leaves no package files; the guard inodes stay (a running FileCat may hold them) until reboot.
sudo DEBIAN_FRONTEND=noninteractive apt-get remove -y -q filecat-tui >/dev/null 2>&1 && pass "apt removes the package" || fail "apt remove"
check "payload removed" test ! -e /opt/filecat-tui
check "command removed" test ! -e /usr/bin/filecat-tui
check "administrator command removed" test ! -e /usr/bin/filecat-tui-admin
check "guard rule removed" test ! -e /usr/lib/tmpfiles.d/filecat-tui-launch-guard.conf
check "guard endpoints kept" test -f /run/lock/filecat-launch-v1.active
sudo DEBIAN_FRONTEND=noninteractive apt-get purge -y -q filecat-tui >/dev/null 2>&1
check "purged" test -z "$(dpkg-query -W -f '${db:Status-Status}' filecat-tui 2>/dev/null)"

# 6. The server tarball: unpack anywhere, provision the guard with its script, run, and remove the rule again.
mkdir "$work/tar" && tar -xzf "$tarball" -C "$work/tar"
top=$(find "$work/tar" -mindepth 1 -maxdepth 1 -type d)
check "tarball unpacks to filecat-tui-$version" test "$(basename "$top")" = "filecat-tui-$version"
check "tarball apphost is executable" test -x "$top/filecat-tui"
sudo "$top/install-launch-guard.sh" >/dev/null && pass "install-launch-guard.sh provisions the guard" || fail "install-launch-guard.sh"
check "tarball guard rule in /etc" test -f /etc/tmpfiles.d/filecat-launch-guard.conf
python3 "$here/test-installed-terminal.py" "$top/filecat-tui" --state data | grep -E '^(FAIL|RESULT)|TIMEOUT' | tee "$work/pty-tar.txt"
grep -q '^RESULT PASS' "$work/pty-tar.txt" && pass "tarball PTY workflow" || fail "tarball PTY workflow"
sudo "$top/install-launch-guard.sh" --remove >/dev/null && pass "install-launch-guard.sh --remove" || fail "--remove"
check "tarball rule removed" test ! -e /etc/tmpfiles.d/filecat-launch-guard.conf

rm -rf "$work"
echo "RESULT $([ $failures = 0 ] && echo PASS || echo "FAIL ($failures)")"
[ $failures = 0 ]
