#!/usr/bin/env bash
# Builds FileCat's Linux release payloads (P9, approved 2026-09-28) under artifacts/:
#   FileCat-<ver>-<rid>.tar.gz         self-contained build + filecat.desktop + icon + install-desktop-entry.sh
#   filecat_<ver>_<arch>.deb           /opt/filecat, /usr/bin/filecat, desktop entry, icon (package version <debver>)
#   FileCat-<ver>-<appimage-arch>.AppImage                 x86_64 (linux-x64) or aarch64 (linux-arm64)
#   FileCat-<ver>-<rid>-appimage-runtime-source.tar.gz   corresponding source of the AppImage runtime (EXT-04)
# linux-arm64 builds natively on arm64. On x64 it cross-builds; the AppImage's own extraction check then runs through
# qemu-aarch64-static (Debian/Ubuntu package qemu-user-static).
# Usage: eng/package-linux.sh [version] [rid]   (rid: linux-x64 or linux-arm64)
# An explicit --private-permissions-candidate fifth argument builds only the Linux x64 qualification .deb and SBOM.
# An explicit --private-fedora-payload fifth argument builds only the desktop tarball and SBOM in a local private output.
set -euo pipefail
# Files the script creates get 644 and folders 755 whatever the caller's umask (Ubuntu's default is 002): the confined
# archive worker refuses a bundle anyone but its owner can change.
umask 022
writable_by_others() { [ -n "$(find "$1" -perm /022 ! -type l -print -quit)" ]; }

VERSION="${1:-1.1.0-dev}"
RID="${2:-linux-x64}"
PRODUCT_VERSION="${3:-$VERSION}"
CANDIDATE_REF="${4:-}"
PACKAGE_MODE="${5:-}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SOURCE_COMMIT="$(git -C "$ROOT" rev-parse HEAD)"
CREATED_UTC="$(git -C "$ROOT" show -s --format=%cI "$SOURCE_COMMIT")"
if [[ ! "$SOURCE_COMMIT" =~ ^[0-9a-f]{40}$ || -z "$CREATED_UTC" ]]; then
  echo "Cannot establish exact source identity for artifact SBOMs." >&2
  exit 2
fi
if [[ -n "$CANDIDATE_REF" ]]; then
  # A release candidate X.Y.Z-rc.N is built as product version X.Y.Z, the numeric part of its own version (I634).
  RELEASE_VERSION=""
  CANDIDATE_RX='^((0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*))-rc\.[1-9][0-9]*$'
  if [[ "$VERSION" =~ $CANDIDATE_RX ]]; then RELEASE_VERSION="${BASH_REMATCH[1]}"; fi
  if [[ -z "$RELEASE_VERSION" || "$CANDIDATE_REF" != "refs/tags/v$VERSION" || "$PRODUCT_VERSION" != "$RELEASE_VERSION" ]]; then
    echo "An RC package requires its exact candidate ref and explicit product version (the numeric part of the RC version)." >&2; exit 2
  fi
  if [[ "${GITHUB_ACTIONS:-}" == true && ( "${GITHUB_REF:-}" != "$CANDIDATE_REF" || "${GITHUB_SHA:-}" != "$SOURCE_COMMIT" ) ]]; then
    echo "The RC ref and source must match the checked-out GitHub event." >&2; exit 2
  fi
  VERSION_ARGS=(-p:Version="$PRODUCT_VERSION" -p:VersionPrefix="$PRODUCT_VERSION" \
    -p:InformationalVersion="$PRODUCT_VERSION+$SOURCE_COMMIT" -p:IncludeSourceRevisionInInformationalVersion=false)
  # A candidate is its release version built from its RC reference, and its bytes say so throughout (I634): the app's
  # informational version, the .deb version, the tarball's folder and every file name carry the release version, so the
  # qualified packages can be published unchanged. The reference stays in the producer manifest and the candidate's draft.
  VERSION="$PRODUCT_VERSION"
elif [[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+-rc\. || "$PRODUCT_VERSION" != "$VERSION" ]]; then
  echo "An RC package requires an explicit candidate ref and product version; other packages cannot override their version." >&2; exit 2
else
  PREFIX="${VERSION%%-*}"
  VERSION_ARGS=(-p:Version="$VERSION" -p:VersionPrefix="$PREFIX")
fi
# The SBOMs name their source. Uncommitted build inputs are refused in CI and named by a state hash elsewhere,
# so an SBOM never claims a clean commit it was not built from.
BUILD_INPUTS=(src eng lang licenses Directory.Build.props Directory.Build.targets Directory.Packages.props global.json THIRD-PARTY-NOTICES.md LICENSE FileCat.slnx)
SOURCE_IDENTITY="$SOURCE_COMMIT"
if [ -n "$(git -C "$ROOT" status --porcelain=v1 --untracked-files=all -- "${BUILD_INPUTS[@]}")" ]; then
  if [ "${GITHUB_ACTIONS:-}" = "true" ]; then echo "Release packaging needs a clean checkout of every build input." >&2; exit 1; fi
  STATE_HASH="$( { git -C "$ROOT" diff HEAD --binary -- "${BUILD_INPUTS[@]}"; git -C "$ROOT" ls-files --others --exclude-standard -- "${BUILD_INPUTS[@]}" | LC_ALL=C sort | while IFS= read -r p; do printf '%s\n' "$p"; cat "$ROOT/$p"; done; } | { if command -v sha256sum >/dev/null 2>&1; then sha256sum; else shasum -a 256; fi; } | cut -d" " -f1)"
  SOURCE_IDENTITY="$SOURCE_COMMIT+dirty.$STATE_HASH"
  echo "warning: packaging uncommitted changes; the SBOMs record source $SOURCE_IDENTITY" >&2
fi
case "$RID" in
  linux-x64) DEB_ARCH=amd64; APPIMAGE_ARCH=x86_64 ;;
  linux-arm64) DEB_ARCH=arm64; APPIMAGE_ARCH=aarch64 ;;
  *) echo "Unsupported runtime: $RID" >&2; exit 2 ;;
esac
QUALIFY_PERMISSIONS="${FILECAT_LINUX_PERMISSIONS_QUALIFICATION:-0}"
# O's held lower-store check has source-only qualification evidence. Keep it out of packaged clients until
# the installed Mint/Cinnamon and remount/remote-lower gates are closed for an owner-selected candidate.
if [[ "${FileCatEcryptfsStateQualification:-false}" != false ||
      "${FILECAT_ECRYPTFS_STATE_QUALIFICATION:-0}" != 0 ]]; then
  echo "Linux packages cannot select development ecryptfs state qualification while O's installed-route gates are open." >&2
  exit 2
fi
# J's account-only Flatpak bridge is a development client, not an ordinary desktop package route.
if [[ "${FileCatFlatpakBridgeQualification:-false}" != false ||
      "${FILECAT_FLATPAK_BRIDGE_QUALIFICATION:-0}" != 0 ]]; then
  echo "Linux packages cannot select development Flatpak bridge qualification while J's release gates are open." >&2
  exit 2
fi
OUT="$ROOT/artifacts"
if [[ -n "${FILECAT_PRIVATE_PACKAGE_OUTPUT:-}" ]]; then
  if [[ -n "$CANDIDATE_REF" || "${GITHUB_ACTIONS:-}" == true ]]; then
    echo "Private package output is for local development, not a release candidate or CI." >&2; exit 2
  fi
  PRIVATE_OUT="$(realpath -e -- "$FILECAT_PRIVATE_PACKAGE_OUTPUT")"
  case "$PRIVATE_OUT" in
    "$ROOT"/.tmp/*) OUT="$PRIVATE_OUT" ;;
    *) echo "Private package output must be an existing directory under this worktree's .tmp/." >&2; exit 2 ;;
  esac
fi
case "$PACKAGE_MODE" in
  "") ;;
  --private-fedora-payload)
    if [[ -z "${FILECAT_PRIVATE_PACKAGE_OUTPUT:-}" || -n "$CANDIDATE_REF" ]]; then
      echo "A Fedora development payload needs local private output and no candidate ref." >&2; exit 2
    fi
    ;;
  --private-permissions-candidate)
    if [[ -z "$CANDIDATE_REF" || "$SOURCE_IDENTITY" != "$SOURCE_COMMIT" || "$RID" != linux-x64 ||
          "$(uname -m)" != x86_64 || "$QUALIFY_PERMISSIONS" != 0 ||
          "$(git -C "$ROOT" rev-parse --verify "${CANDIDATE_REF}^{commit}" 2>/dev/null)" != "$SOURCE_COMMIT" ]]; then
      echo "A private permissions candidate needs a clean native x64 build at its exact checked-out RC tag, with local qualification unset." >&2
      exit 2
    fi
    OUT="$OUT/linux-permissions-candidates/${CANDIDATE_REF##*/}"
    ;;
  *) echo "Unknown Linux package mode: $PACKAGE_MODE." >&2; exit 2 ;;
esac
PUB="$OUT/publish/$RID"
case "$QUALIFY_PERMISSIONS" in
  0) ;;
  1)
    if [[ "$RID" != linux-x64 || "$(uname -m)" != x86_64 ||
          ! "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+-dev(\.[a-z0-9]+)+$ ||
          -n "$CANDIDATE_REF" || "${GITHUB_ACTIONS:-}" == true ]]; then
      echo "Linux permissions qualification requires a local x64 development build (for example 1.0.0-dev.permissions.1)." >&2
      exit 2
    fi
    ;;
  *) echo "FILECAT_LINUX_PERMISSIONS_QUALIFICATION must be 0 or 1." >&2; exit 2 ;;
esac

METAINFO="$ROOT/eng/linux/io.github.benny_cz.FileCat.metainfo.xml"
if ! command -v appstreamcli >/dev/null 2>&1; then
  echo "Linux packaging requires appstreamcli (Ubuntu/Debian package: appstream)." >&2
  exit 2
fi
appstreamcli validate --no-net "$METAINFO"

publish_linux_client() {
  local destination="$1"
  shift
  dotnet publish "$ROOT/src/FileCat.App/FileCat.App.csproj" -c Release -r "$RID" --self-contained true \
    -p:PublishReadyToRun=true -p:FileCatEcryptfsStateQualification=false -p:FileCatFlatpakBridgeQualification=false \
    -p:FileCatTestLanguages=false -p:StartupHookSupport=false "${VERSION_ARGS[@]}" -p:DebugType=embedded "$@" -o "$destination"
  # Windows-only helpers (Shell host, administrator broker) do not ship on Linux.
  rm -f "$destination"/FileCat.ShellHost* "$destination"/FileCat.PrivilegedHost*
  # Publishing copies build outputs with the modes they were built with, whatever this script's umask: a build left
  # group-writable (umask 002) would otherwise reach the packages built from it.
  chmod -R u=rwX,go=rX "$destination"
  # Like every Windows package and filecat-tui: DOTNET_STARTUP_HOOKS loads no code into FileCat (owner, 18 Dec 2026).
  python3 - "$destination/FileCat.runtimeconfig.json" <<'PY'
import json, sys
config = json.load(open(sys.argv[1], encoding="utf-8"))["runtimeOptions"].get("configProperties", {})
if config.get("System.StartupHookProvider.IsSupported") is not False:
    sys.exit("The Linux client must disable .NET startup hooks (StartupHookSupport=false).")
PY
}

stage_permissions_broker() {
  local source="$ROOT/src/FileCat.Permissions.Linux"
  local -a includes
  read -r -a includes <<< "${CPPFLAGS:-}"
  "${CC:-cc}" -std=c17 -O2 -g -Wall -Wextra -Werror -Wpedantic -Wformat=2 -Wconversion -Wshadow \
    -D_FORTIFY_SOURCE=3 -fstack-protector-strong -fPIE "${includes[@]}" \
    "$source"/*.c -Wl,-z,relro,-z,now -pie -pthread -l:libcrypto.so.3 -l:libsystemd.so.0 \
    -o "$DEB/opt/filecat/FileCat.Permissions.Linux"
  chmod 0755 "$DEB/opt/filecat/FileCat.Permissions.Linux"
  install -Dm 0644 "$source/org.filecat.Permissions.conf" "$DEB/usr/share/dbus-1/system.d/org.filecat.Permissions.conf"
  install -Dm 0644 "$source/org.filecat.Permissions.service" "$DEB/usr/share/dbus-1/system-services/org.filecat.Permissions.service"
  install -Dm 0644 "$SYSTEM_TEXT/org.filecat.permissions.policy" "$DEB/usr/share/polkit-1/actions/org.filecat.permissions.policy"
  install -Dm 0644 "$source/filecat-permissions.service" "$DEB/usr/lib/systemd/system/filecat-permissions.service"

  cat > "$DEB/DEBIAN/preinst" <<'EOF'
#!/bin/sh
set -e
case "$1" in
  install|upgrade)
    rm -f /var/lib/filecat-permissions/installed \
      /etc/systemd/system/filecat-permissions.service.d/50-filecat-configured.conf
    ;;
esac
EOF
  cat > "$DEB/DEBIAN/prerm" <<'EOF'
#!/bin/sh
set -e
case "$1" in
  remove|upgrade|deconfigure)
    rm -f /var/lib/filecat-permissions/installed \
      /etc/systemd/system/filecat-permissions.service.d/50-filecat-configured.conf
    if [ -d /run/systemd/system ]; then
      systemctl --system daemon-reload
      systemctl --system stop filecat-permissions.service
    fi
    ;;
esac
EOF
  chmod 0755 "$DEB/DEBIAN/preinst" "$DEB/DEBIAN/prerm"
}

rm -rf "$PUB"
mkdir -p "$OUT"
publish_linux_client "$PUB"
cp "$ROOT/LICENSE" "$ROOT/THIRD-PARTY-NOTICES.md" "$PUB/"
install -d "$PUB/licenses/sshnet"
install -m 0644 "$ROOT/licenses/sshnet/LICENSE" "$ROOT/licenses/sshnet/LICENSE-bcrypt" "$PUB/licenses/sshnet/"
# FileCat.Core.dll holds plural rules compiled from Unicode CLDR data: the data's license ships with it.
install -d "$PUB/licenses/cldr"
install -m 0644 "$ROOT/licenses/cldr/LICENSE" "$ROOT/licenses/cldr/README.md" "$PUB/licenses/cldr/"
dotnet run --project "$ROOT/eng/DependencyNotices" -c Release -- \
  "$ROOT/licenses/dependencies" "$ROOT/src/FileCat.App/packages.lock.json" "$PUB" "$PUB/licenses/dependencies"
# FileCat.Archives.Rar15.dll is LGPL-2.1-or-later (ported XADMaster code): its full license text ships with it.
mkdir -p "$PUB/licenses/xadmaster"
cp "$ROOT/licenses/xadmaster/LICENSE" "$ROOT/licenses/xadmaster/README.md" "$PUB/licenses/xadmaster/"
echo "9b872a8a070b8ad329c4bd380fb1bf0000f564c75023ec8e1e6803f15364b9e9  $PUB/licenses/xadmaster/LICENSE" | sha256sum -c - >/dev/null \
  || { echo "licenses/xadmaster/LICENSE differs from XADMaster's LGPL text." >&2; exit 2; }
# FileCat.SharpCompress.dll (FileCat's build of SharpCompress) ships its license texts, notices and component inventory
# byte for byte: SHA256SUMS has its reviewed hash and lists exactly the folder's other files.
cp -R "$ROOT/licenses/sharpcompress" "$PUB/licenses/"
( cd "$PUB/licenses/sharpcompress" \
  && echo "b036603dac3e8d14a520defdb0545da9db8f384808f97cfbdf877e70cb05807c  SHA256SUMS" | sha256sum -c - >/dev/null \
  && sha256sum -c SHA256SUMS >/dev/null \
  && [ "$(find . -type f ! -name SHA256SUMS | sed 's|^\./||' | LC_ALL=C sort)" = "$(cut -c67- SHA256SUMS | LC_ALL=C sort)" ] ) \
  || { echo "licenses/sharpcompress differs from its pinned notice set." >&2; exit 2; }
install -m 644 "$ROOT/src/FileCat.App/Assets/filecat.png" "$PUB/filecat.png"
chmod +x "$PUB/FileCat"
# No package carries group or other write: the confined archive worker refuses a bundle anyone but its owner can change,
# and the build user's umask may be 002 (Ubuntu's default). Folders and executables 755, other files 644.
chmod -R u=rwX,go=rX "$PUB"
# Every language that people can choose is in the payload, and no test language.
dotnet "$ROOT/eng/localization/tool/bin/Release/net10.0/filecat-l10n.dll" payload "$PUB" --root "$ROOT"
# The texts that the system shows come from the catalogs: the menu entry's lines, the metainfo file and the polkit policy.
SYSTEM_TEXT="$OUT/system-text-$RID"
rm -rf "$SYSTEM_TEXT"
for kind in desktop-entry appstream polkit; do
  dotnet "$ROOT/eng/localization/tool/bin/Release/net10.0/filecat-l10n.dll" system --kind "$kind" --out "$SYSTEM_TEXT" --root "$ROOT"
done
METAINFO="$SYSTEM_TEXT/$(basename "$METAINFO")"
appstreamcli validate --no-net "$METAINFO"
# The icon at every size it is drawn for (the 16- and 24-pixel frames by hand), so that menus and panels need not
# shrink the large artwork, which reads poorly small.
ICONS="$OUT/icons-$RID"
rm -rf "$ICONS"
dotnet run --project "$ROOT/eng/IconFrames" -- "$ROOT/src/FileCat.App/Assets/filecat.ico" "$ICONS" >/dev/null
ICON_SIZES="16 24 32 48 64 128 256"

desktop_entry() { # $1: Exec, $2: Icon
  cat <<EOF
[Desktop Entry]
Type=Application
Name=FileCat
$(cat "$SYSTEM_TEXT/desktop-entry.lines")
Exec=$1 %F
Icon=$2
Terminal=false
Categories=System;FileTools;FileManager;Utility;
MimeType=inode/directory;
StartupWMClass=FileCat
EOF
}

# 1) Tarball: runs from wherever it is unpacked; the script adds a menu entry for the current user. FileCat needs the
#    machine launch guard's root-owned lock files, which only the .deb provisions by itself: the tarball ships the
#    guard's rule and install-launch-guard.sh (the terminal tarball's), run once per machine with sudo.
if [[ -z "$PACKAGE_MODE" || "$PACKAGE_MODE" == --private-fedora-payload ]]; then
  desktop_entry filecat filecat > "$PUB/filecat.desktop"
  install -m 755 "$ROOT/eng/install-linux-desktop-entry.sh" "$PUB/install-desktop-entry.sh"
  install -m 644 "$ROOT/eng/TerminalHostComparison/filecat-launch-guard.tmpfiles.conf" "$PUB/filecat-launch-guard.conf"
  install -m 755 "$ROOT/eng/linux/filecat-tui-install-launch-guard.sh" "$PUB/install-launch-guard.sh"
  TARBALL="$OUT/FileCat-$VERSION-$RID.tar.gz"
  SBOM_TAR="$OUT/sbom-$VERSION-$RID-tar.spdx.json"
  rm -f "$TARBALL" "$SBOM_TAR"
  dotnet run --project "$ROOT/eng/ArtifactSbom" -c Release -- \
    "$PUB" "$ROOT/licenses/dependencies/index.json" "$VERSION" "$RID" tar "$SOURCE_IDENTITY" "$CREATED_UTC" "$SBOM_TAR"
  if [[ "$PACKAGE_MODE" == --private-fedora-payload ]]; then
    # DrvFS reports every file as 0777 without its metadata mount option. Normalize the archive
    # headers for this development-only output; native release builds still check the staged files.
    tar -C "$OUT/publish" --mode='u=rwX,go=rX' -czf "$TARBALL" \
      --transform "s,^$RID,FileCat-$VERSION," "$RID"
    python3 - "$TARBALL" <<'PY'
import sys
import tarfile

with tarfile.open(sys.argv[1]) as archive:
    if any(item.mode & 0o022 for item in archive.getmembers()):
        raise SystemExit("The private tarball has group- or other-writable entries.")
PY
  else
    if writable_by_others "$PUB"; then echo "The tarball payload is group- or other-writable." >&2; exit 2; fi
    tar -C "$OUT/publish" --owner=0 --group=0 --numeric-owner -czf "$TARBALL" --transform "s,^$RID,FileCat-$VERSION," "$RID"
  fi
fi
if [[ "$PACKAGE_MODE" == --private-fedora-payload ]]; then
  sha256sum "$TARBALL" "$SBOM_TAR"
  exit 0
fi

# 2) Debian package (Ubuntu, Debian): the runtime libraries a self-contained .NET and Avalonia app loads.
DEB_VERSION="${VERSION/-/\~}"
DEB="$OUT/deb-$RID"
rm -rf "$DEB"
mkdir -p "$DEB/DEBIAN" "$DEB/opt/filecat" "$DEB/usr/bin" "$DEB/usr/share/applications"
cp -a "$PUB/." "$DEB/opt/filecat/"
# Tarball-only files: the package installs its own menu entry and guard rule.
rm -f "$DEB/opt/filecat/install-desktop-entry.sh" "$DEB/opt/filecat/install-launch-guard.sh" "$DEB/opt/filecat/filecat-launch-guard.conf"
ln -s /opt/filecat/FileCat "$DEB/usr/bin/filecat"
desktop_entry filecat filecat > "$DEB/usr/share/applications/filecat.desktop"
install -Dm 644 "$METAINFO" "$DEB/usr/share/metainfo/$(basename "$METAINFO")"
# Both installed desktop and terminal hosts open these machine-wide inodes before
# account state or user-file writes. Keep the f rules in the package so boot and
# upgrade provision the same endpoints without unlinking an active host's lock.
install -Dm 644 "$ROOT/eng/TerminalHostComparison/filecat-launch-guard.tmpfiles.conf" \
  "$DEB/usr/lib/tmpfiles.d/filecat-launch-guard.conf"
for s in $ICON_SIZES; do
  install -Dm 644 "$ICONS/filecat-$s.png" "$DEB/usr/share/icons/hicolor/${s}x${s}/apps/filecat.png"
done
# Ubuntu 24.04+ restricts unprivileged user namespaces. Keep the AppArmor 4
# profile as package data, and activate it only on systems which expose that
# restriction; older Debian/Ubuntu parsers never see unsupported userns syntax.
install -Dm 644 "$ROOT/eng/linux/filecat.apparmor" "$DEB/usr/share/filecat/apparmor/filecat"
BROKER_DEPENDS=""
if [[ "$QUALIFY_PERMISSIONS" == 1 || "$PACKAGE_MODE" == --private-permissions-candidate ]]; then
  stage_permissions_broker
  BROKER_DEPENDS=", libc6 (>= 2.39), libssl3t64 | libssl3, libsystemd0 (>= 255), dbus, polkitd"
fi
cat > "$DEB/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e
guard_config=/usr/lib/tmpfiles.d/filecat-launch-guard.conf
if [ "$1" = configure ]; then
  if ! command -v systemd-tmpfiles >/dev/null 2>&1; then
    echo "FileCat: systemd-tmpfiles is required to provision the machine launch guard." >&2
    exit 1
  fi
  if ! systemd-tmpfiles --create "$guard_config"; then
    echo "FileCat: machine launch guard provisioning failed; the installed hosts remain unavailable." >&2
    exit 1
  fi
fi
restriction=/proc/sys/kernel/apparmor_restrict_unprivileged_userns
source_profile=/usr/share/filecat/apparmor/filecat
active_profile=/etc/apparmor.d/filecat
if [ -r "$restriction" ] && [ "$(cat "$restriction")" = 1 ]; then
  if command -v apparmor_parser >/dev/null 2>&1; then
    install -m 644 "$source_profile" "$active_profile"
    if ! apparmor_parser -r "$active_profile"; then
      rm -f "$active_profile"
      echo "FileCat: AppArmor could not load the WebKit sandbox profile; page preview will fail closed." >&2
    fi
  else
    echo "FileCat: AppArmor tools are unavailable; WebKit page preview will fail closed." >&2
  fi
fi
case "$1" in
  configure|abort-upgrade|abort-remove|abort-deconfigure)
    state=/var/lib/filecat-permissions
    overrides=/etc/systemd/system/filecat-permissions.service.d
    enable="$overrides/50-filecat-configured.conf"
    if [ -x /opt/filecat/FileCat.Permissions.Linux ] &&
       [ -f /usr/lib/systemd/system/filecat-permissions.service ]; then
      install -d -o root -g root -m 0755 "$state"
      marker="$(mktemp "$state/.installed.XXXXXXXX")"
      override=
      trap 'status=$?; rm -f -- "$marker" "$override"; if [ "$status" -ne 0 ]; then rm -f -- "$state/installed" "$enable"; fi' EXIT
      chmod 0644 "$marker"
      (umask 022; mkdir -p "$overrides")
      override="$(mktemp "$overrides/.configured.XXXXXXXX")"
      printf '%s\n' '[Unit]' 'RefuseManualStart=no' > "$override"
      chmod 0644 "$override"
      mv -fT -- "$override" "$enable"
      mv -fT -- "$marker" "$state/installed"
      if [ -d /run/systemd/system ]; then
        systemctl --system daemon-reload
      fi
    elif [ -d "$state" ] || [ -f "$enable" ]; then
      rm -f "$state/installed" "$enable"
      rmdir "$state" 2>/dev/null || true
      rmdir "$overrides" 2>/dev/null || true
      if [ -d /run/systemd/system ]; then
        systemctl --system daemon-reload
      fi
    fi
    ;;
esac
exit 0
EOF
cat > "$DEB/DEBIAN/postrm" <<'EOF'
#!/bin/sh
set -e
active_profile=/etc/apparmor.d/filecat
if [ "$1" = remove ] || [ "$1" = purge ]; then
  if [ -f "$active_profile" ] && command -v apparmor_parser >/dev/null 2>&1; then
    apparmor_parser -R "$active_profile" >/dev/null 2>&1 || true
  fi
  rm -f "$active_profile"
fi
case "$1" in
  remove|purge|abort-install)
    state=/var/lib/filecat-permissions
    overrides=/etc/systemd/system/filecat-permissions.service.d
    enable="$overrides/50-filecat-configured.conf"
    if [ -d "$state" ] || [ -d "$overrides" ]; then
      rm -f "$state/installed" "$enable"
      rmdir "$state" 2>/dev/null || true
      rmdir "$overrides" 2>/dev/null || true
      if [ -d /run/systemd/system ]; then
        systemctl --system daemon-reload
      fi
    fi
    ;;
esac
exit 0
EOF
chmod 755 "$DEB/DEBIAN/postinst" "$DEB/DEBIAN/postrm"
SIZE_KB="$(du -sk "$DEB/opt" | cut -f1)"
cat > "$DEB/DEBIAN/control" <<EOF
Package: filecat
Version: $DEB_VERSION
Section: utils
Priority: optional
Architecture: $DEB_ARCH
Installed-Size: $SIZE_KB
Maintainer: FileCat contributors <filecat@users.noreply.github.com>
Homepage: https://www.filecat.eu/
Depends: libc6, libgcc-s1, libstdc++6, libssl3 | libssl1.1, libicu78 | libicu76 | libicu74 | libicu72 | libicu71 | libicu70 | libicu67, libfontconfig1, libx11-6, libice6, libsm6, systemd | systemd-standalone-tmpfiles$BROKER_DEPENDS
Recommends: xdg-utils, libglib2.0-0t64 | libglib2.0-0, shared-mime-info, libsecret-1-0, apparmor, libwebkit2gtk-4.1-0 | libwebkit2gtk-4.0-37
Suggests: fonts-noto-cjk, fonts-noto-core
Description: Multi-panel file manager with built-in viewers and recovery
 FileCat brings local folders, archives and remote servers into a workspace
 with dockable panels and tabs. Built-in viewers open text, hex, images, PDF,
 HTML and Markdown; structured inspectors show executable and media metadata.
 It also offers file and folder comparison, checksums, duplicate search,
 batch renaming and read-only NTFS, FAT and exFAT recovery scans of disks
 and images.
EOF
# The package's Debian version keeps '~' so that a preview sorts before its release. GitHub renames release assets
# whose names contain '~', so the file is named with FileCat's own version.
DEB_FILE="$OUT/filecat_${VERSION}_${DEB_ARCH}.deb"
SBOM_DEB="$OUT/sbom-$VERSION-$RID-deb.spdx.json"
if [[ "$PACKAGE_MODE" == --private-permissions-candidate ]]; then
  DEB_FILE="$OUT/filecat-permissions-qualification_${CANDIDATE_REF##*/}_${DEB_ARCH}.deb"
  SBOM_DEB="$OUT/sbom-${CANDIDATE_REF##*/}-$RID-permissions-qualification-deb.spdx.json"
fi
rm -f "$DEB_FILE"
rm -f "$SBOM_DEB"
dotnet run --project "$ROOT/eng/ArtifactSbom" -c Release -- \
  "$DEB" "$ROOT/licenses/dependencies/index.json" "$VERSION" "$RID" deb "$SOURCE_IDENTITY" "$CREATED_UTC" "$SBOM_DEB"
if writable_by_others "$DEB"; then echo "The .deb payload is group- or other-writable." >&2; exit 2; fi
dpkg-deb --root-owner-group --build "$DEB" "$DEB_FILE"
if [[ "$PACKAGE_MODE" == --private-permissions-candidate ]]; then
  sha256sum "$DEB_FILE" "$SBOM_DEB"
  exit 0
fi
# 3) AppImage: one file that runs on most distributions (appimagetool 1.9.1, pinned by checksum; build tool only).
APPDIR="$OUT/FileCat-$RID.AppDir"
rm -rf "$APPDIR"
mkdir -p "$APPDIR/usr/lib/filecat"
cp -a "$PUB/." "$APPDIR/usr/lib/filecat/"
# Tarball-only files; the AppImage's guard steps are documented (docs/DOWNLOAD.md).
rm -f "$APPDIR/usr/lib/filecat/install-desktop-entry.sh" "$APPDIR/usr/lib/filecat/install-launch-guard.sh" "$APPDIR/usr/lib/filecat/filecat-launch-guard.conf"
desktop_entry FileCat filecat > "$APPDIR/filecat.desktop"
install -Dm 644 "$METAINFO" "$APPDIR/usr/share/metainfo/$(basename "$METAINFO")"
install -m 644 "$PUB/filecat.png" "$APPDIR/filecat.png"
for s in $ICON_SIZES; do
  install -Dm 644 "$ICONS/filecat-$s.png" "$APPDIR/usr/share/icons/hicolor/${s}x${s}/apps/filecat.png"
done
cat > "$APPDIR/AppRun" <<'EOF'
#!/bin/sh
HERE="$(dirname "$(readlink -f "$0")")"
exec "$HERE/usr/lib/filecat/FileCat" "$@"
EOF
chmod +x "$APPDIR/AppRun"
TOOL="${APPIMAGETOOL:-}"
if [ -z "$TOOL" ]; then
  TOOL="$OUT/appimagetool"
  # The tool runs on the build host; it writes an AppImage for ARCH with the runtime given below.
  case "$(uname -m)" in
    x86_64) TOOL_ARCH=x86_64; SUM=ed4ce84f0d9caff66f50bcca6ff6f35aae54ce8135408b3fa33abfc3cb384eb0 ;;
    aarch64) TOOL_ARCH=aarch64; SUM=f0837e7448a0c1e4e650a93bb3e85802546e60654ef287576f46c71c126a9158 ;;
    *) echo "Set APPIMAGETOOL to an appimagetool for $(uname -m)." >&2; exit 2 ;;
  esac
  curl -fsSL -o "$TOOL" "https://github.com/AppImage/appimagetool/releases/download/1.9.1/appimagetool-$TOOL_ARCH.AppImage"
  echo "$SUM  $TOOL" | sha256sum -c -
  chmod +x "$TOOL"
fi
# The runtime, the start-up part every AppImage carries, is vendored in eng/linux/appimage-runtime with its manifest,
# both built from type2-runtime commit fedfad51 (2026-10-19), the previously reviewed 0700-extraction source plus one
# reproducibility-only file-prefix-map change. x86_64: the reviewed upstream build, GitHub asset 657374641 of the mutable
# "continuous" release, which a later upstream build deletes. aarch64: FileCat's own build of the corresponding-source
# bundle (2026-12-18, owner's decision; its log is in the bundle), as upstream's aarch64 build log is not public.
# Packaging reads no runtime from the network. APPIMAGE_RUNTIME may name another copy, but every runtime must have the
# reviewed bytes. Update the vendored runtime, checksum, digest offset, source bundle, build or signature review and
# reviewed notice snapshot together.
VENDOR="$ROOT/eng/linux/appimage-runtime"
# appimagetool writes the AppImage's MD5 into the runtime's 16-byte .digest_md5 section, at this offset of these bytes.
case "$APPIMAGE_ARCH" in
  x86_64)
    RUNTIME_SUM=617aa77314d57c8b8e4fae9c3f0b35af7b30d5529cb69e98f64f92510ed98a46
    RUNTIME_DIGEST_OFFSET=932096
    RUNTIME_NOTICES="$ROOT/licenses/appimage-runtime" ;;
  aarch64)
    RUNTIME_SUM=4d2792fd802176804998cb54ad789ab96e3a367713bb292577b3fee976d64c48
    RUNTIME_DIGEST_OFFSET=858384
    RUNTIME_NOTICES="$ROOT/licenses/appimage-runtime-aarch64" ;;
esac
RUNTIME="${APPIMAGE_RUNTIME:-$VENDOR/runtime-$APPIMAGE_ARCH}"
echo "$RUNTIME_SUM  $RUNTIME" | sha256sum -c - || { echo "The selected type2-runtime differs from the reviewed bytes." >&2; exit 2; }
dotnet run --project "$ROOT/eng/DependencyNotices" -c Release -- --appimage-runtime \
  "$RUNTIME_NOTICES" "$RUNTIME" "$APPDIR/usr/lib/filecat/licenses/appimage-runtime"
APPIMAGE="$OUT/FileCat-$VERSION-$APPIMAGE_ARCH.AppImage"
SBOM_APPIMAGE="$OUT/sbom-$VERSION-$RID-appimage.spdx.json"
# A cross-built AppImage is checked through qemu-user; without it nothing is written under the release name.
if [ "$(uname -m)" != "$APPIMAGE_ARCH" ] && ! command -v "qemu-$APPIMAGE_ARCH-static" > /dev/null; then
  echo "Checking a cross-built $APPIMAGE_ARCH AppImage needs qemu-$APPIMAGE_ARCH-static (qemu-user-static)." >&2
  exit 2
fi
rm -f "$APPIMAGE" "$APPIMAGE.rejected"
rm -f "$SBOM_APPIMAGE"
# Runs without FUSE (CI containers).
if writable_by_others "$APPDIR"; then echo "The AppImage payload is group- or other-writable." >&2; exit 2; fi
# appimagetool 1.9.1 only looks for filecat.appdata.xml and may validate online.
# The canonical metainfo file is validated explicitly, offline, above.
APPIMAGE_EXTRACT_AND_RUN=1 ARCH="$APPIMAGE_ARCH" "$TOOL" --no-appstream --runtime-file "$RUNTIME" "$APPDIR" "$APPIMAGE"
rm -rf "$APPDIR" "$DEB"
# The AppImage must start with the reviewed runtime, which its source bundle describes: apart from the digest section,
# every runtime byte is unchanged. A refused AppImage does not keep its release name.
PREFIX="$OUT/runtime-prefix-$RID"
head -c "$(wc -c < "$RUNTIME")" "$APPIMAGE" > "$PREFIX"
dd if=/dev/zero of="$PREFIX" bs=1 seek="$RUNTIME_DIGEST_OFFSET" count=16 conv=notrunc status=none
if ! echo "$RUNTIME_SUM  $PREFIX" | sha256sum -c --quiet -; then
  mv -f "$APPIMAGE" "$APPIMAGE.rejected"
  echo "The AppImage does not start with the reviewed runtime; kept as $APPIMAGE.rejected." >&2
  exit 2
fi
rm -f "$PREFIX"
# Its SBOM describes the AppImage as built: the file system appimagetool packed (with the .DirIcon it adds) and the runtime
# bytes the AppImage starts with (the reviewed runtime plus the digest appimagetool wrote), which the SBOM files under the
# runtime's own package and licenses. An AppImage whose SBOM cannot be written does not keep its release name.
SHIPPED="$OUT/appimage-shipped-$RID"
rm -rf "$SHIPPED"
mkdir -p "$SHIPPED"
head -c "$(wc -c < "$RUNTIME")" "$APPIMAGE" > "$SHIPPED/runtime"
# The AppImage extracts itself with its own runtime: natively, or through qemu-user when cross-built (checked above).
EXTRACT=("$APPIMAGE")
[ "$(uname -m)" = "$APPIMAGE_ARCH" ] || EXTRACT=("qemu-$APPIMAGE_ARCH-static" "$APPIMAGE")
if ! (cd "$SHIPPED" && "${EXTRACT[@]}" --appimage-extract > /dev/null) \
  || ! dotnet run --project "$ROOT/eng/ArtifactSbom" -c Release -- \
    "$SHIPPED/squashfs-root" "$ROOT/licenses/dependencies/index.json" "$VERSION" "$RID" appimage "$SOURCE_IDENTITY" "$CREATED_UTC" \
    "$SBOM_APPIMAGE" ".appimage/runtime=$SHIPPED/runtime"; then
  mv -f "$APPIMAGE" "$APPIMAGE.rejected"
  echo "The AppImage's SBOM could not be written from the AppImage as built; kept as $APPIMAGE.rejected." >&2
  exit 2
fi
rm -rf "$SHIPPED"

# 4) The runtime's corresponding source (EXT-04: LGPL-2.1 section 6 for its static libfuse), attached beside the
# AppImage: the libfuse, squashfuse and type2-runtime sources exactly as published, the package lists of the builds of
# both runtimes, the aarch64 build's log, a README and rebuild.sh; both RIDs attach the same bytes. The archive depends
# only on those vendored files, so its bytes are pinned as well: sorted entries, fixed time and owner, normalized modes
# and gzip -n. Update the pin with any of those files.
SOURCE_BUNDLE="$OUT/FileCat-$VERSION-$RID-appimage-runtime-source.tar.gz"
SOURCE_BUNDLE_SUM=0846b4a5f1615e30afdda0f604b48e4a3a0eb0936ee7d7abb48055a395abf2f9
SOURCE_EPOCH=1792442122 # 2026-10-19T20:35:22Z, the time of type2-runtime commit fedfad51
STAGE="$OUT/appimage-runtime-source-$RID"
rm -rf "$STAGE" "$SOURCE_BUNDLE" "$SOURCE_BUNDLE.unreviewed"
install -d -m 755 "$STAGE/appimage-runtime-source/sources"
for f in README SHA256SUMS build-aarch64.log producer-packages-aarch64.txt producer-packages.txt \
  sources/fuse-3.15.0.tar.xz sources/squashfuse-0.5.2.tar.gz sources/type2-runtime-fedfad51acc2860b2916a1eef32ba4a500ff31ef.tar.gz; do
  install -m 644 "$VENDOR/source-bundle/$f" "$STAGE/appimage-runtime-source/$f"
done
install -m 755 "$VENDOR/source-bundle/rebuild.sh" "$STAGE/appimage-runtime-source/rebuild.sh"
(cd "$STAGE/appimage-runtime-source" && sha256sum -c --strict --quiet SHA256SUMS) \
  || { echo "The AppImage runtime sources differ from their reviewed checksums." >&2; exit 2; }
tar -C "$STAGE" --sort=name --format=gnu --mtime="@$SOURCE_EPOCH" --owner=0 --group=0 --numeric-owner \
  --mode='u=rwX,go=rX' -cf - appimage-runtime-source | gzip -9n > "$SOURCE_BUNDLE.unreviewed"
SOURCE_BUNDLE_ACTUAL="$(sha256sum "$SOURCE_BUNDLE.unreviewed" | cut -d ' ' -f 1)"
if [ "$SOURCE_BUNDLE_ACTUAL" != "$SOURCE_BUNDLE_SUM" ]; then
  echo "The runtime source bundle is $SOURCE_BUNDLE_ACTUAL, not the reviewed reproducible $SOURCE_BUNDLE_SUM;" \
    "kept as $SOURCE_BUNDLE.unreviewed." >&2
  exit 2
fi
mv -f "$SOURCE_BUNDLE.unreviewed" "$SOURCE_BUNDLE"
rm -rf "$STAGE"

echo "Done:"
ls -la "$TARBALL" "$DEB_FILE" "$APPIMAGE" "$SOURCE_BUNDLE" "$SBOM_TAR" "$SBOM_DEB" "$SBOM_APPIMAGE"
