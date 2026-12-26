#!/usr/bin/env bash
# Builds the FileCat terminal frontend's Linux payloads (plan Package 3) under artifacts/terminal/:
#   filecat-tui-<ver>-<rid>.tar.gz      self-contained server tarball: filecat-tui with its notices and licenses, the
#                                       launch-guard tmpfiles rule, install-launch-guard.sh and the manual page
#   filecat-tui_<ver>_<arch>.deb        /opt/filecat-tui, /usr/bin/filecat-tui, the manual page and the guard rule
#   sbom-<ver>-<rid>-terminal-tar.spdx.json, sbom-<ver>-<rid>-terminal-deb.spdx.json
# The desktop payloads stay with eng/package-linux.sh; both packages provision the same machine launch guard.
# Usage: eng/package-terminal-linux.sh [version] [rid] [product-version candidate-ref]   (rid: linux-x64 or linux-arm64)
#   A release candidate passes its X.Y.Z-rc.N version, product version X.Y.Z and refs/tags/vX.Y.Z-rc.N, and is built and
#   named as X.Y.Z (I634).
# An explicit --private-fedora-payload fifth argument builds only the TUI tarball and SBOM in a local private output.
set -euo pipefail
# Files the script creates get 644 and folders 755 whatever the caller's umask.
umask 022
writable_by_others() { [ -n "$(find "$1" -perm /022 ! -type l -print -quit)" ]; }

VERSION="${1:-1.1.0-dev}"
RID="${2:-linux-x64}"
PRODUCT_VERSION="${3:-$VERSION}"
CANDIDATE_REF="${4:-}"
PACKAGE_MODE="${5:-}"
# Use one physical path for every project so aliases cannot turn project references into loose assemblies.
ROOT="$(cd "$(dirname "$0")/.." && pwd -P)"
OUT="$ROOT/artifacts/terminal"
if [[ -n "${FILECAT_PRIVATE_PACKAGE_OUTPUT:-}" ]]; then
  if [[ -n "$CANDIDATE_REF" || "${GITHUB_ACTIONS:-}" == true ]]; then
    echo "Private package output is for local development, not a release candidate or CI." >&2; exit 2
  fi
  PRIVATE_OUT="$(realpath -e -- "$FILECAT_PRIVATE_PACKAGE_OUTPUT")"
  case "$PRIVATE_OUT" in
    "$ROOT"/.tmp/*) OUT="$PRIVATE_OUT/terminal" ;;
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
  *) echo "Unknown Linux terminal package mode: $PACKAGE_MODE." >&2; exit 2 ;;
esac
PUB="$OUT/publish/$RID"
SOURCE_COMMIT="$(git -C "$ROOT" rev-parse HEAD)"
CREATED_UTC="$(git -C "$ROOT" show -s --format=%cI "$SOURCE_COMMIT")"
if [[ ! "$SOURCE_COMMIT" =~ ^[0-9a-f]{40}$ || -z "$CREATED_UTC" ]]; then
  echo "Cannot establish exact source identity for artifact SBOMs." >&2; exit 2
fi
if [[ -n "$CANDIDATE_REF" ]]; then
  # A release candidate X.Y.Z-rc.N is built as product version X.Y.Z, the numeric part of its own version, and named so
  # throughout (I634), as eng/package-linux.sh builds the desktop packages.
  RELEASE_VERSION=""
  CANDIDATE_RX='^((0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*))-rc\.[1-9][0-9]*$'
  if [[ "$VERSION" =~ $CANDIDATE_RX ]]; then RELEASE_VERSION="${BASH_REMATCH[1]}"; fi
  if [[ -z "$RELEASE_VERSION" || "$CANDIDATE_REF" != "refs/tags/v$VERSION" || "$PRODUCT_VERSION" != "$RELEASE_VERSION" ]]; then
    echo "An RC package requires its exact candidate ref and explicit product version (the numeric part of the RC version)." >&2; exit 2
  fi
  if [[ "${GITHUB_ACTIONS:-}" == true && ( "${GITHUB_REF:-}" != "$CANDIDATE_REF" || "${GITHUB_SHA:-}" != "$SOURCE_COMMIT" ) ]]; then
    echo "The RC ref and source must match the checked-out GitHub event." >&2; exit 2
  fi
  VERSION="$PRODUCT_VERSION"
elif [[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+-rc\. || "$PRODUCT_VERSION" != "$VERSION" ]]; then
  echo "An RC package requires an explicit candidate ref and product version; other packages cannot override their version." >&2; exit 2
fi
if [[ ! "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.]+)?$ ]]; then
  echo "Unsupported version: $VERSION" >&2; exit 2
fi
PREFIX="${VERSION%%-*}"
VERSION_ARGS=(-p:Version="$VERSION" -p:VersionPrefix="$PREFIX")
# The SBOMs name their source. Uncommitted build inputs are refused in CI and named by a state hash elsewhere.
BUILD_INPUTS=(src eng lang licenses Directory.Build.props Directory.Build.targets Directory.Packages.props global.json LICENSE FileCat.slnx)
SOURCE_IDENTITY="$SOURCE_COMMIT"
if [ -n "$(git -C "$ROOT" status --porcelain=v1 --untracked-files=all -- "${BUILD_INPUTS[@]}")" ]; then
  if [ "${GITHUB_ACTIONS:-}" = "true" ]; then echo "Release packaging needs a clean checkout of every build input." >&2; exit 1; fi
  STATE_HASH="$( { git -C "$ROOT" diff HEAD --binary -- "${BUILD_INPUTS[@]}"; git -C "$ROOT" ls-files --others --exclude-standard -- "${BUILD_INPUTS[@]}" | LC_ALL=C sort | while IFS= read -r p; do printf '%s\n' "$p"; cat "$ROOT/$p"; done; } | sha256sum | cut -d" " -f1)"
  SOURCE_IDENTITY="$SOURCE_COMMIT+dirty.$STATE_HASH"
  echo "warning: packaging uncommitted changes; the SBOMs record source $SOURCE_IDENTITY" >&2
fi
# SourceLink cannot reliably resolve a Windows worktree's E:/... gitdir from WSL.
# Pin the assembly revision to the same commit the artifact SBOM records.
VERSION_ARGS+=(-p:SourceRevisionId="$SOURCE_COMMIT")
case "$RID" in
  linux-x64) DEB_ARCH=amd64; ELF_MACHINE="Advanced Micro Devices X86-64"; HOST_ARCH=x86_64; CROSS_CC=x86_64-linux-gnu-gcc
    CROSS_RUN=(qemu-x86_64-static -L /usr/x86_64-linux-gnu) ;;
  linux-arm64) DEB_ARCH=arm64; ELF_MACHINE=AArch64; HOST_ARCH=aarch64; CROSS_CC=aarch64-linux-gnu-gcc
    CROSS_RUN=(qemu-aarch64-static -L /usr/aarch64-linux-gnu) ;;
  *) echo "Unsupported runtime: $RID" >&2; exit 2 ;;
esac
# Built on another processor (linux-arm64 on an x64 CI runner), the native helper needs the target's cross compiler
# (Ubuntu: gcc-aarch64-linux-gnu) and the published apphost runs under qemu-user (qemu-user-static) for its version check.
RUN_TARGET=()
if [ "$(uname -m)" = "$HOST_ARCH" ]; then
  TARGET_CC="${CC:-cc}"
else
  TARGET_CC="${CC:-$CROSS_CC}"
  # The emulated apphost has no ICU of its processor to load; its version text does not depend on culture.
  RUN_TARGET=(env DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 "${CROSS_RUN[@]}")
  for tool in "$TARGET_CC" "${CROSS_RUN[0]}"; do
    command -v "$tool" >/dev/null || { echo "Building $RID on $(uname -m) needs $tool." >&2; exit 2; }
  done
fi
# The terminal's state writers share Core. Keep O's development-only ecryptfs binder out of terminal packages too.
if [[ "${FileCatEcryptfsStateQualification:-false}" != false ||
      "${FILECAT_ECRYPTFS_STATE_QUALIFICATION:-0}" != 0 ]]; then
  echo "Linux terminal packages cannot select development ecryptfs state qualification while O's installed-route gates are open." >&2
  exit 2
fi
# Desktop packages older than this release line run without the machine launch guard. Conflicts prevents dpkg from
# unpacking one beside the terminal payload; Breaks also makes the upgrade relationship explicit. The relation does
# not exclude manually copied old images or other package formats, so live-device work remains separately gated.
LEGACY_DESKTOP_RELATION="filecat (<< ${PREFIX}~)"
GUARD_RULE="$ROOT/eng/TerminalHostComparison/filecat-launch-guard.tmpfiles.conf"

rm -rf "$PUB"
mkdir -p "$OUT"
# A self-contained, ReadyToRun build without startup hooks; the compatibility host renames its apphost to filecat-tui.
dotnet publish "$ROOT/src/FileCat.Terminal.CompatHost/FileCat.Terminal.CompatHost.csproj" -c Release -r "$RID" \
  --self-contained true -p:PublishReadyToRun=true -p:FileCatEcryptfsStateQualification=false \
  -p:FileCatTestLanguages=false -p:StartupHookSupport=false -p:DebugType=embedded \
  "${VERSION_ARGS[@]}" -nodeReuse:false -o "$PUB"
if [ ! -f "$PUB/filecat-tui" ] || [ -e "$PUB/FileCat" ]; then echo "The filecat-tui apphost was not published." >&2; exit 2; fi
# The launcher's texts, written by the tool that the publish above built.
dotnet "$ROOT/eng/localization/tool/bin/Release/net10.0/filecat-l10n.dll" native --program TerminalAdminUnix \
  --out "$OUT/terminal-admin-launcher/$RID" --root "$ROOT"
"$TARGET_CC" -std=c11 -O2 -Wall -Wextra -Werror -fPIE -pie -Wl,-z,relro,-z,now -I "$OUT/terminal-admin-launcher/$RID" \
  "$ROOT/src/FileCat.Terminal.UnixHost/TerminalAdministratorLauncher.c" -o "$PUB/filecat-tui-admin"
# The helper is the package's processor's: a host compiler would put an x86-64 helper into an arm64 package.
if ! LC_ALL=C readelf -h "$PUB/filecat-tui-admin" | grep -Eq "^ +Machine: +$ELF_MACHINE\$"; then
  echo "filecat-tui-admin was not built for $RID." >&2; exit 2
fi
PUBLISHED_VERSION="$("${RUN_TARGET[@]}" "$PUB/filecat-tui" --version)"
if [[ "$PUBLISHED_VERSION" != *"$VERSION+$SOURCE_COMMIT"* ]]; then
  echo "Published version does not name source commit $SOURCE_COMMIT: $PUBLISHED_VERSION" >&2; exit 2
fi
# The notice snapshot must match the lock and the archives restored for this build before its texts are copied.
python3 "$ROOT/eng/TerminalNotices/make-terminal-notice-snapshot.py" --check
install -m 0644 "$ROOT/LICENSE" "$PUB/LICENSE"
install -m 0644 "$ROOT/eng/TerminalNotices/THIRD-PARTY-NOTICES.md" "$PUB/THIRD-PARTY-NOTICES.md"
dotnet run --project "$ROOT/eng/DependencyNotices" -c Release -- \
  "$ROOT/licenses/terminal-dependencies" "$ROOT/src/FileCat.Terminal.CompatHost/packages.lock.json" "$PUB" "$PUB/licenses/dependencies"
# FileCat.Core.dll holds plural rules compiled from Unicode CLDR data: the data's license ships with it.
install -d "$PUB/licenses/cldr"
install -m 0644 "$ROOT/licenses/cldr/LICENSE" "$ROOT/licenses/cldr/README.md" "$PUB/licenses/cldr/"
# The archive readers FileCat builds from source ship their texts, verified as eng/package-linux.sh verifies them:
# XADMaster's LGPL text (FileCat.Archives.Rar15.dll), rardecode's license and SharpCompress's pinned notice set.
if [ -f "$PUB/FileCat.Archives.Rar15.dll" ]; then
  install -d "$PUB/licenses/xadmaster" "$PUB/licenses/rardecode"
  install -m 0644 "$ROOT/licenses/xadmaster/LICENSE" "$ROOT/licenses/xadmaster/README.md" "$PUB/licenses/xadmaster/"
  echo "9b872a8a070b8ad329c4bd380fb1bf0000f564c75023ec8e1e6803f15364b9e9  $PUB/licenses/xadmaster/LICENSE" | sha256sum -c - >/dev/null \
    || { echo "licenses/xadmaster/LICENSE differs from XADMaster's LGPL text." >&2; exit 2; }
  install -m 0644 "$ROOT/licenses/rardecode/LICENSE" "$PUB/licenses/rardecode/LICENSE"
fi
if [ -f "$PUB/FileCat.SharpCompress.dll" ]; then
  cp -R "$ROOT/licenses/sharpcompress" "$PUB/licenses/"
  ( cd "$PUB/licenses/sharpcompress" \
    && echo "b036603dac3e8d14a520defdb0545da9db8f384808f97cfbdf877e70cb05807c  SHA256SUMS" | sha256sum -c - >/dev/null \
    && sha256sum -c SHA256SUMS >/dev/null \
    && [ "$(find . -type f ! -name SHA256SUMS | sed 's|^\./||' | LC_ALL=C sort)" = "$(cut -c67- SHA256SUMS | LC_ALL=C sort)" ] ) \
    || { echo "licenses/sharpcompress differs from its pinned notice set." >&2; exit 2; }
fi
# DrvFS can report every newly published file as executable. Normalize the
# payload explicitly so notices and managed assemblies do not inherit that bit.
find "$PUB" -type d -exec chmod 0755 {} +
find "$PUB" -type f -exec chmod 0644 {} +
find "$PUB" -maxdepth 1 -type f \( -name 'filecat-tui' -o -name 'filecat-tui-admin' -o -name 'createdump' -o -name '*.so' \) -exec chmod 0755 {} +
# Every language that people can choose is in the payload, and no test language.
dotnet "$ROOT/eng/localization/tool/bin/Release/net10.0/filecat-l10n.dll" payload "$PUB" --root "$ROOT"

# 1) Server tarball: runs from wherever it is unpacked once an administrator has provisioned the guard.
STAGE="$OUT/tar-$RID"
TOP="filecat-tui-$VERSION"
rm -rf "$STAGE"
mkdir -p "$STAGE/$TOP"
cp -a "$PUB/." "$STAGE/$TOP/"
install -m 0644 "$GUARD_RULE" "$STAGE/$TOP/filecat-launch-guard.conf"
install -m 0755 "$ROOT/eng/linux/filecat-tui-install-launch-guard.sh" "$STAGE/$TOP/install-launch-guard.sh"
install -m 0644 "$ROOT/eng/linux/filecat-tui.1" "$STAGE/$TOP/filecat-tui.1"
cat > "$STAGE/$TOP/README.txt" <<EOF
FileCat terminal frontend $VERSION ($RID), self-contained.

1. Provision FileCat's machine launch guard once per machine (needs root and systemd-tmpfiles):
     sudo ./install-launch-guard.sh
2. Run it in an interactive terminal (over SSH, allocate a PTY with ssh -t):
     ./filecat-tui --left DIR --right DIR
   F1 lists every key; F10 quits. The manual page: man ./filecat-tui.1

For root-only read-only inspection, first install this tarball in a root-owned folder whose ancestors cannot be
replaced by another user, then run sudo ./filecat-tui-admin. The launcher checks the installed payload and clears
the runtime environment before starting the managed terminal. The Debian package installs the trusted command.
It cannot change files, launch a program, use a worker or load an ordinary profile.

filecat-tui refuses to start if the guard is missing, if a FileCat scan holds it, or if it finds another
FileCat process that does not take the guard (an older FileCat, for example).
Licenses: LICENSE, THIRD-PARTY-NOTICES.md and licenses/.
EOF
TARBALL="$OUT/filecat-tui-$VERSION-$RID.tar.gz"
SBOM_TAR="$OUT/sbom-$VERSION-$RID-terminal-tar.spdx.json"
rm -f "$TARBALL" "$SBOM_TAR"
dotnet run --project "$ROOT/eng/ArtifactSbom" -c Release -- \
  "$STAGE/$TOP" "$ROOT/licenses/terminal-dependencies/index.json" "$VERSION" "$RID" terminal-tar "$SOURCE_IDENTITY" "$CREATED_UTC" "$SBOM_TAR"
if [[ "$PACKAGE_MODE" == --private-fedora-payload ]]; then
  # Normalize development archive headers on Windows-backed DrvFS, which can report 0777 after chmod.
  tar -C "$STAGE" --sort=name --owner=0 --group=0 --numeric-owner \
    --mode='u=rwX,go=rX' -czf "$TARBALL" "$TOP"
  python3 - "$TARBALL" <<'PY'
import sys
import tarfile

with tarfile.open(sys.argv[1]) as archive:
    if any(item.mode & 0o022 for item in archive.getmembers()):
        raise SystemExit("The private terminal tarball has group- or other-writable entries.")
PY
  sha256sum "$TARBALL" "$SBOM_TAR"
  exit 0
fi
if writable_by_others "$STAGE"; then echo "The tarball payload is group- or other-writable." >&2; exit 2; fi
tar -C "$STAGE" --sort=name --owner=0 --group=0 --numeric-owner -czf "$TARBALL" "$TOP"

# 2) Debian package (Ubuntu, Debian): a separate payload in /opt/filecat-tui next to the desktop's /opt/filecat.
DEB_VERSION="${VERSION/-/\~}"
DEB="$OUT/deb-$RID"
rm -rf "$DEB"
mkdir -p "$DEB/DEBIAN" "$DEB/opt/filecat-tui" "$DEB/usr/bin"
cp -a "$PUB/." "$DEB/opt/filecat-tui/"
ln -s /opt/filecat-tui/filecat-tui "$DEB/usr/bin/filecat-tui"
ln -s /opt/filecat-tui/filecat-tui-admin "$DEB/usr/bin/filecat-tui-admin"
# The desktop package ships the same rule as filecat-launch-guard.conf; identical lines for one path are compatible
# tmpfiles entries, and each package provisions the guard whether or not the other is installed.
install -Dm 0644 "$GUARD_RULE" "$DEB/usr/lib/tmpfiles.d/filecat-tui-launch-guard.conf"
install -d -m 0755 "$DEB/usr/share/man/man1" "$DEB/usr/share/doc/filecat-tui"
gzip -9n < "$ROOT/eng/linux/filecat-tui.1" > "$DEB/usr/share/man/man1/filecat-tui.1.gz"
chmod 0644 "$DEB/usr/share/man/man1/filecat-tui.1.gz"
cat > "$DEB/usr/share/doc/filecat-tui/copyright" <<'EOF'
FileCat terminal frontend (filecat-tui)
Source: https://www.filecat.eu/releases/
License: MIT (/opt/filecat-tui/LICENSE)
Third-party components and their license texts: /opt/filecat-tui/THIRD-PARTY-NOTICES.md
and /opt/filecat-tui/licenses/.
EOF
chmod 0644 "$DEB/usr/share/doc/filecat-tui/copyright"
cat > "$DEB/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e
guard_config=/usr/lib/tmpfiles.d/filecat-tui-launch-guard.conf
if [ "$1" = configure ]; then
  if ! command -v systemd-tmpfiles >/dev/null 2>&1; then
    echo "filecat-tui: systemd-tmpfiles is required to provision the machine launch guard." >&2
    exit 1
  fi
  if ! systemd-tmpfiles --create "$guard_config"; then
    echo "filecat-tui: machine launch guard provisioning failed; filecat-tui stays unavailable." >&2
    exit 1
  fi
fi
exit 0
EOF
chmod 0755 "$DEB/DEBIAN/postinst"
SIZE_KB="$(du -sk "$DEB/opt" | cut -f1)"
cat > "$DEB/DEBIAN/control" <<EOF
Package: filecat-tui
Version: $DEB_VERSION
Section: utils
Priority: optional
Architecture: $DEB_ARCH
Installed-Size: $SIZE_KB
Maintainer: FileCat contributors <filecat@users.noreply.github.com>
Homepage: https://www.filecat.eu/
Depends: libc6, libgcc-s1, libstdc++6, libicu78 | libicu76 | libicu74 | libicu72 | libicu71 | libicu70 | libicu67, systemd | systemd-standalone-tmpfiles
Breaks: $LEGACY_DESKTOP_RELATION
Conflicts: $LEGACY_DESKTOP_RELATION
Description: FileCat two-panel file manager for the terminal
 filecat-tui is the terminal frontend of FileCat. It shows two local panels
 and runs over SSH and inside tmux without a graphical session. Copies, moves,
 renames, Trash and permanent deletion are reviewed before they run, and each
 becomes a job in Operations with a recovery journal and, where supported,
 Undo. It shares the machine launch guard of the FileCat desktop app.
EOF
DEB_FILE="$OUT/filecat-tui_${VERSION}_${DEB_ARCH}.deb"
SBOM_DEB="$OUT/sbom-$VERSION-$RID-terminal-deb.spdx.json"
rm -f "$DEB_FILE" "$SBOM_DEB"
dotnet run --project "$ROOT/eng/ArtifactSbom" -c Release -- \
  "$DEB" "$ROOT/licenses/terminal-dependencies/index.json" "$VERSION" "$RID" terminal-deb "$SOURCE_IDENTITY" "$CREATED_UTC" "$SBOM_DEB"
if writable_by_others "$DEB"; then echo "The .deb payload is group- or other-writable." >&2; exit 2; fi
dpkg-deb --root-owner-group --build "$DEB" "$DEB_FILE"
rm -rf "$STAGE" "$DEB"
( cd "$OUT" && sha256sum "$(basename "$TARBALL")" "$(basename "$DEB_FILE")" "$(basename "$SBOM_TAR")" "$(basename "$SBOM_DEB")" > "SHA256SUMS-terminal-$VERSION-$RID" )
echo "Done:"
ls -la "$TARBALL" "$DEB_FILE" "$SBOM_TAR" "$SBOM_DEB" "$OUT/SHA256SUMS-terminal-$VERSION-$RID"
