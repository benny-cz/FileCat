#!/usr/bin/env bash
# Builds the FileCat terminal frontend's macOS console archive (plan Package 3) under artifacts/terminal/:
#   filecat-tui-<ver>-osx-arm64.tar.gz   self-contained filecat-tui with its notices and licenses, install-launch-guard.sh
#                                        (the machine launch guard), the manual page and a README
#   sbom-<ver>-osx-arm64-terminal-tar.spdx.json, SHA256SUMS-terminal-<ver>-osx-arm64
# Signed ad hoc only: there is no Developer ID signature and no notarization yet, so macOS holds back the first run of a
# copy downloaded with a web browser. The desktop's .app stays with eng/package-macos.sh; both take the same guard.
# Usage: eng/package-terminal-macos.sh [version] [product-version candidate-ref]
#   (needs macOS: codesign, shasum, bsdtar; the .NET SDK and python3). A release candidate passes its X.Y.Z-rc.N version,
#   product version X.Y.Z and refs/tags/vX.Y.Z-rc.N, and is built and named as X.Y.Z (I634).
set -euo pipefail
# Files the script creates get 644 and folders 755 whatever the caller's umask.
umask 022
writable_by_others() { [ -n "$(find "$1" -perm +022 ! -type l -print -quit)" ]; }

if [ "$(uname -s)" != Darwin ]; then echo "The macOS console archive is built on macOS (codesign)." >&2; exit 2; fi
VERSION="${1:-1.1.0-dev}"
PRODUCT_VERSION="${2:-$VERSION}"
CANDIDATE_REF="${3:-}"
RID=osx-arm64
# Resolve /tmp -> /private/tmp (and other directory aliases) before MSBuild sees the project graph.
# Mixed logical and physical paths make project references look like loose assemblies in FileCat.deps.json.
ROOT="$(cd "$(dirname "$0")/.." && pwd -P)"
OUT="$ROOT/artifacts/terminal"
PUB="$OUT/publish/$RID"
SOURCE_COMMIT="$(git -C "$ROOT" rev-parse HEAD)"
CREATED_UTC="$(git -C "$ROOT" show -s --format=%cI "$SOURCE_COMMIT")"
if [[ ! "$SOURCE_COMMIT" =~ ^[0-9a-f]{40}$ || -z "$CREATED_UTC" ]]; then
  echo "Cannot establish exact source identity for artifact SBOMs." >&2; exit 2
fi
if [[ -n "$CANDIDATE_REF" ]]; then
  # A release candidate X.Y.Z-rc.N is built as product version X.Y.Z and named so throughout (I634).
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
# The SBOM names its source. Uncommitted build inputs are refused in CI and named by a state hash elsewhere.
BUILD_INPUTS=(src eng lang licenses Directory.Build.props Directory.Build.targets Directory.Packages.props global.json LICENSE FileCat.slnx)
SOURCE_IDENTITY="$SOURCE_COMMIT"
if [ -n "$(git -C "$ROOT" status --porcelain=v1 --untracked-files=all -- "${BUILD_INPUTS[@]}")" ]; then
  if [ "${GITHUB_ACTIONS:-}" = "true" ]; then echo "Release packaging needs a clean checkout of every build input." >&2; exit 1; fi
  STATE_HASH="$( { git -C "$ROOT" diff HEAD --binary -- "${BUILD_INPUTS[@]}"; git -C "$ROOT" ls-files --others --exclude-standard -- "${BUILD_INPUTS[@]}" | LC_ALL=C sort | while IFS= read -r p; do printf '%s\n' "$p"; cat "$ROOT/$p"; done; } | shasum -a 256 | cut -d" " -f1)"
  SOURCE_IDENTITY="$SOURCE_COMMIT+dirty.$STATE_HASH"
  echo "warning: packaging uncommitted changes; the SBOM records source $SOURCE_IDENTITY" >&2
fi

rm -rf "$PUB"
mkdir -p "$OUT"
# A self-contained, ReadyToRun build without startup hooks; the compatibility host renames its apphost to filecat-tui,
# and the SDK signs it ad hoc.
dotnet publish "$ROOT/src/FileCat.Terminal.CompatHost/FileCat.Terminal.CompatHost.csproj" -c Release -r "$RID" \
  --self-contained true -p:PublishReadyToRun=true -p:FileCatTestLanguages=false -p:StartupHookSupport=false -p:DebugType=embedded \
  "${VERSION_ARGS[@]}" -p:SourceRevisionId="$SOURCE_COMMIT" -nodeReuse:false -o "$PUB"
if [ ! -f "$PUB/filecat-tui" ] || [ -e "$PUB/FileCat" ]; then echo "The filecat-tui apphost was not published." >&2; exit 2; fi
# The launcher's texts, written by the tool that the publish above built.
dotnet "$ROOT/eng/localization/tool/bin/Release/net10.0/filecat-l10n.dll" native --program TerminalAdminUnix \
  --out "$OUT/terminal-admin-launcher/$RID" --root "$ROOT"
xcrun clang -std=c11 -O2 -Wall -Wextra -Werror -fPIE -isysroot "$(xcrun --sdk macosx --show-sdk-path)" -I "$OUT/terminal-admin-launcher/$RID" \
  "$ROOT/src/FileCat.Terminal.UnixHost/TerminalAdministratorLauncher.c" -o "$PUB/filecat-tui-admin"
codesign --force --sign - "$PUB/filecat-tui-admin"
if [ ! -x "$PUB/FileCatArchiveWorker" ]; then echo "The confined macOS archive worker launcher was not published." >&2; exit 2; fi
PUBLISHED_VERSION="$("$PUB/filecat-tui" --version)"
if [[ "$PUBLISHED_VERSION" != *"$VERSION+$SOURCE_COMMIT"* ]]; then
  echo "The published executable does not identify its source commit: $PUBLISHED_VERSION" >&2; exit 2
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
# The archive readers FileCat builds from source ship their texts, verified as eng/package-terminal-linux.sh verifies them.
if [ -f "$PUB/FileCat.Archives.Rar15.dll" ]; then
  install -d "$PUB/licenses/xadmaster" "$PUB/licenses/rardecode"
  install -m 0644 "$ROOT/licenses/xadmaster/LICENSE" "$ROOT/licenses/xadmaster/README.md" "$PUB/licenses/xadmaster/"
  echo "9b872a8a070b8ad329c4bd380fb1bf0000f564c75023ec8e1e6803f15364b9e9  $PUB/licenses/xadmaster/LICENSE" | shasum -a 256 -c - >/dev/null \
    || { echo "licenses/xadmaster/LICENSE differs from XADMaster's LGPL text." >&2; exit 2; }
  install -m 0644 "$ROOT/licenses/rardecode/LICENSE" "$PUB/licenses/rardecode/LICENSE"
fi
if [ -f "$PUB/FileCat.SharpCompress.dll" ]; then
  cp -R "$ROOT/licenses/sharpcompress" "$PUB/licenses/"
  ( cd "$PUB/licenses/sharpcompress" \
    && echo "b036603dac3e8d14a520defdb0545da9db8f384808f97cfbdf877e70cb05807c  SHA256SUMS" | shasum -a 256 -c - >/dev/null \
    && shasum -a 256 -c SHA256SUMS >/dev/null \
    && [ "$(find . -type f ! -name SHA256SUMS | sed 's|^\./||' | LC_ALL=C sort)" = "$(cut -c67- SHA256SUMS | LC_ALL=C sort)" ] ) \
    || { echo "licenses/sharpcompress differs from its pinned notice set." >&2; exit 2; }
fi
chmod -R u=rwX,go=rX "$PUB"
chmod 0755 "$PUB/filecat-tui"
chmod 0755 "$PUB/filecat-tui-admin"
# Every language that people can choose is in the payload, and no test language.
dotnet "$ROOT/eng/localization/tool/bin/Release/net10.0/filecat-l10n.dll" payload "$PUB" --root "$ROOT"
# An Apple silicon Mac runs no unsigned code. The SDK signs the apphost ad hoc and the runtime and package libraries come
# signed: every Mach-O file must verify as it is, none is re-signed here.
MACHO=0
while IFS= read -r -d '' file; do
  case "$(head -c 4 "$file" | od -An -tx1 | tr -d ' \n')" in
    cffaedfe|cafebabe)
      MACHO=$((MACHO + 1))
      codesign --verify --strict "$file" 2>/dev/null || { echo "$file has no valid code signature." >&2; exit 2; } ;;
  esac
done < <(find "$PUB" -type f -print0)
if [ "$MACHO" -lt 2 ]; then echo "Expected the apphost and the runtime's libraries among the Mach-O files." >&2; exit 2; fi

# The console archive: runs from wherever it is unpacked once an administrator has provisioned the guard.
STAGE="$OUT/tar-$RID"
TOP="filecat-tui-$VERSION"
rm -rf "$STAGE"
mkdir -p "$STAGE/$TOP"
cp -R "$PUB/." "$STAGE/$TOP/"
install -m 0755 "$ROOT/eng/macos/filecat-tui-install-launch-guard.sh" "$STAGE/$TOP/install-launch-guard.sh"
install -m 0644 "$ROOT/eng/macos/filecat-tui.1" "$STAGE/$TOP/filecat-tui.1"
cat > "$STAGE/$TOP/README.txt" <<EOF
FileCat terminal frontend $VERSION ($RID, Apple silicon), self-contained.

1. Provision FileCat's machine launch guard once per Mac (an administrator; it creates two empty
   root-owned files in /Library/Application Support/FileCat/launch-v1):
     sudo ./install-launch-guard.sh
2. Run it in Terminal, iTerm2 or another terminal (over SSH, allocate a PTY with ssh -t):
     ./filecat-tui --left DIR --right DIR
   F1 lists every key; F10 quits. The manual page: man ./filecat-tui.1
   In Terminal, turn on "Use Option as Meta key" (Settings > Profiles > Keyboard) for the Alt shortcuts.

For root-only read-only inspection, put the extracted payload under a root-owned path whose ancestors cannot be
replaced by another user, then run sudo ./filecat-tui-admin. The launcher verifies that payload and clears the
runtime environment before starting .NET. It cannot change files, launch a program, use a worker or load a profile.

This build is signed ad hoc and not notarized. If macOS refuses to run filecat-tui from a copy downloaded with a
web browser, allow it once in System Settings > Privacy & Security.
filecat-tui refuses to start if the guard is missing, if a FileCat scan holds it, or if it finds another FileCat
process that does not take the guard (an older FileCat, for example). Root starts only through filecat-tui-admin.
Licenses: LICENSE, THIRD-PARTY-NOTICES.md and licenses/.
EOF
TARBALL="$OUT/filecat-tui-$VERSION-$RID.tar.gz"
SBOM_TAR="$OUT/sbom-$VERSION-$RID-terminal-tar.spdx.json"
rm -f "$TARBALL" "$SBOM_TAR"
dotnet run --project "$ROOT/eng/ArtifactSbom" -c Release -- \
  "$STAGE/$TOP" "$ROOT/licenses/terminal-dependencies/index.json" "$VERSION" "$RID" terminal-tar "$SOURCE_IDENTITY" "$CREATED_UTC" "$SBOM_TAR"
if writable_by_others "$STAGE"; then echo "The archive payload is group- or other-writable." >&2; exit 2; fi
# Names in byte order, root:wheel owners, and no AppleDouble files, extended attributes, ACLs or file flags.
( cd "$STAGE" && find "$TOP" -print | LC_ALL=C sort \
  | COPYFILE_DISABLE=1 tar -c -n --no-mac-metadata --no-xattrs --no-acls --no-fflags \
      --uid 0 --gid 0 --uname root --gname wheel -f - -T - ) | gzip -9n > "$TARBALL"
rm -rf "$STAGE"
( cd "$OUT" && shasum -a 256 "$(basename "$TARBALL")" "$(basename "$SBOM_TAR")" > "SHA256SUMS-terminal-$VERSION-$RID" )
echo "Done:"
ls -la "$TARBALL" "$SBOM_TAR" "$OUT/SHA256SUMS-terminal-$VERSION-$RID"
