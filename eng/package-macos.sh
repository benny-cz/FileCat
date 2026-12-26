#!/usr/bin/env bash
# Builds FileCat for macOS on Apple silicon (P9, approved 2026-09-28) under artifacts/:
#   FileCat-<ver>-osx-arm64.zip   FileCat.app, ad-hoc signed only (not notarized: macOS blocks the first launch of a
#                                 downloaded copy; Open Anyway in System Settings → Privacy & Security runs it)
# Usage: eng/package-macos.sh [version]      (needs macOS: iconutil, codesign, ditto; and the .NET SDK)
set -euo pipefail
# Files the script creates get 644 and folders 755 whatever the caller's umask (see the bundle's chmod below).
umask 022

VERSION="${1:-1.1.0-dev}"
PRODUCT_VERSION="${2:-$VERSION}"
CANDIDATE_REF="${3:-}"
RID="osx-arm64"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="$ROOT/artifacts"
PUB="$OUT/publish/$RID"
SOURCE_COMMIT="$(git -C "$ROOT" rev-parse HEAD)"
CREATED_UTC="$(git -C "$ROOT" show -s --format=%cI "$SOURCE_COMMIT")"
if [[ ! "$SOURCE_COMMIT" =~ ^[0-9a-f]{40}$ || -z "$CREATED_UTC" ]]; then
  echo "Cannot establish exact source identity for artifact SBOM." >&2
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
  # informational version and every file name carry the release version, so the qualified ZIP can be published
  # unchanged. The reference stays in the producer manifest and the candidate's draft.
  VERSION="$PRODUCT_VERSION"
elif [[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+-rc\. || "$PRODUCT_VERSION" != "$VERSION" ]]; then
  echo "An RC package requires an explicit candidate ref and product version; other packages cannot override their version." >&2; exit 2
else
  VERSION_ARGS=(-p:Version="$VERSION" -p:VersionPrefix="${VERSION%%-*}")
fi
PREFIX="${PRODUCT_VERSION%%-*}"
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

# J's account-only Flatpak bridge is not a macOS package route; prevent inherited development properties.
if [[ "${FileCatFlatpakBridgeQualification:-false}" != false ||
      "${FILECAT_FLATPAK_BRIDGE_QUALIFICATION:-0}" != 0 ]]; then
  echo "macOS packages cannot select development Flatpak bridge qualification." >&2
  exit 2
fi

rm -rf "$PUB"
mkdir -p "$OUT"
dotnet publish "$ROOT/src/FileCat.App/FileCat.App.csproj" -c Release -r "$RID" --self-contained true \
  -p:PublishReadyToRun=true -p:FileCatFlatpakBridgeQualification=false -p:FileCatTestLanguages=false \
  "${VERSION_ARGS[@]}" -p:DebugType=embedded -o "$PUB"
rm -f "$PUB"/FileCat.ShellHost* "$PUB"/FileCat.PrivilegedHost*

APP="$OUT/FileCat.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -a "$PUB/." "$APP/Contents/MacOS/"
# No group or other write in the bundle, whatever the build user's umask: the sandboxed archive worker refuses an
# executable or launcher anyone but its owner can change. Folders and executables 755, other files 644 (before signing).
chmod -R u=rwX,go=rX "$APP"
cp "$ROOT/LICENSE" "$ROOT/THIRD-PARTY-NOTICES.md" "$APP/Contents/Resources/"
# Both hosts use the same pre-provisioned machine guard. Keep the provisioning script inside the signed bundle so a
# clean extracted desktop app carries the exact installer that matches its startup admission contract.
cp "$ROOT/eng/macos/filecat-tui-install-launch-guard.sh" "$APP/Contents/Resources/install-launch-guard.sh"
chmod 755 "$APP/Contents/Resources/install-launch-guard.sh"
cp "$ROOT/eng/macos/desktop-launch-guard.txt" "$APP/Contents/Resources/LAUNCH-GUARD.txt"
mkdir -p "$APP/Contents/Resources/licenses/sshnet"
cp "$ROOT/licenses/sshnet/LICENSE" "$ROOT/licenses/sshnet/LICENSE-bcrypt" "$APP/Contents/Resources/licenses/sshnet/"
# FileCat.Core.dll holds plural rules compiled from Unicode CLDR data: the data's license ships with it.
mkdir -p "$APP/Contents/Resources/licenses/cldr"
cp "$ROOT/licenses/cldr/LICENSE" "$ROOT/licenses/cldr/README.md" "$APP/Contents/Resources/licenses/cldr/"
dotnet run --project "$ROOT/eng/DependencyNotices" -c Release -- \
  "$ROOT/licenses/dependencies" "$ROOT/src/FileCat.App/packages.lock.json" "$PUB" "$APP/Contents/Resources/licenses/dependencies"
# FileCat.Archives.Rar15.dll is LGPL-2.1-or-later (ported XADMaster code): its full license text ships with it.
mkdir -p "$APP/Contents/Resources/licenses/xadmaster"
cp "$ROOT/licenses/xadmaster/LICENSE" "$ROOT/licenses/xadmaster/README.md" "$APP/Contents/Resources/licenses/xadmaster/"
echo "9b872a8a070b8ad329c4bd380fb1bf0000f564c75023ec8e1e6803f15364b9e9  $APP/Contents/Resources/licenses/xadmaster/LICENSE" \
  | shasum -a 256 -c - >/dev/null || { echo "licenses/xadmaster/LICENSE differs from XADMaster's LGPL text." >&2; exit 2; }
# FileCat.SharpCompress.dll (FileCat's build of SharpCompress) ships its license texts, notices and component inventory
# byte for byte: SHA256SUMS has its reviewed hash and lists exactly the folder's other files.
cp -R "$ROOT/licenses/sharpcompress" "$APP/Contents/Resources/licenses/"
( cd "$APP/Contents/Resources/licenses/sharpcompress" \
  && echo "b036603dac3e8d14a520defdb0545da9db8f384808f97cfbdf877e70cb05807c  SHA256SUMS" | shasum -a 256 -c - >/dev/null \
  && shasum -a 256 -c SHA256SUMS >/dev/null \
  && [ "$(find . -type f ! -name SHA256SUMS | sed 's|^\./||' | LC_ALL=C sort)" = "$(cut -c67- SHA256SUMS | LC_ALL=C sort)" ] ) \
  || { echo "licenses/sharpcompress differs from its pinned notice set." >&2; exit 2; }
# Every language that people can choose is in the bundle, and no test language.
dotnet "$ROOT/eng/localization/tool/bin/Release/net10.0/filecat-l10n.dll" payload "$APP/Contents/MacOS" --root "$ROOT"

# Icon: every size macOS asks for, from the frames drawn for each size (the 16-pixel one by hand) rather than the
# 256-pixel artwork shrunk, which reads poorly small. 512 and up are left out: macOS scales the 256 for them.
FRAMES="$OUT/icon-frames"
rm -rf "$FRAMES"
dotnet run --project "$ROOT/eng/IconFrames" -- "$ROOT/src/FileCat.App/Assets/filecat.ico" "$FRAMES" >/dev/null
ICONSET="$OUT/FileCat.iconset"
rm -rf "$ICONSET"
mkdir -p "$ICONSET"
cp "$FRAMES/filecat-16.png" "$ICONSET/icon_16x16.png"
cp "$FRAMES/filecat-32.png" "$ICONSET/icon_16x16@2x.png"
cp "$FRAMES/filecat-32.png" "$ICONSET/icon_32x32.png"
cp "$FRAMES/filecat-64.png" "$ICONSET/icon_32x32@2x.png"
cp "$FRAMES/filecat-128.png" "$ICONSET/icon_128x128.png"
cp "$FRAMES/filecat-256.png" "$ICONSET/icon_128x128@2x.png"
cp "$FRAMES/filecat-256.png" "$ICONSET/icon_256x256.png"
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/FileCat.icns"
rm -rf "$ICONSET" "$FRAMES"

# The minimum macOS is the support floor, macOS 26 (PSD-MAC; the owner's decision of 2026-10-29): macOS refuses to
# open the app on an older system rather than run it where it is not supported.
cat > "$APP/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>FileCat</string>
  <key>CFBundleDisplayName</key><string>FileCat</string>
  <key>CFBundleIdentifier</key><string>io.github.benny-cz.filecat</string>
  <key>CFBundleVersion</key><string>$PREFIX</string>
  <key>CFBundleShortVersionString</key><string>$PREFIX</string>
  <key>CFBundleExecutable</key><string>FileCat</string>
  <key>CFBundleIconFile</key><string>FileCat</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
  <key>LSMinimumSystemVersion</key><string>26.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.utilities</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSHumanReadableCopyright</key><string>Copyright (c) 2026 Marek Střihavka &lt;marek.strihavka@gmail.com&gt; and FileCat contributors. MIT license.</string>
</dict>
</plist>
EOF

# Apple silicon runs only signed code: an ad-hoc signature, no Developer ID and no notarization (not approved yet).
codesign --force --deep --sign - --timestamp=none "$APP"
# The archive worker launcher keeps its own identifier and its only entitlement, the App Sandbox (route decision of
# 12 November 2026): the deep signature above re-signed it without them, so sign it again, then seal the bundle over it.
LAUNCHER="$APP/Contents/MacOS/FileCatArchiveWorker"
[ -x "$LAUNCHER" ] || { echo "The archive worker launcher is missing from the published application." >&2; exit 2; }
codesign --force --sign - --timestamp=none --identifier io.github.benny-cz.filecat.archive-worker \
  --entitlements "$ROOT/src/FileCat.App/MacOS/archive-worker-launcher.entitlements" "$LAUNCHER"
codesign --force --sign - --timestamp=none "$APP"
codesign --verify --deep --strict "$APP"
# Exactly that entitlement and no other: a signature that added, say, network.client or a user-folder entitlement would
# give the worker what its sandbox exists to deny (review finding of 12 November 2026).
LAUNCHER_ENTITLEMENTS="$(codesign -d --entitlements - --xml "$LAUNCHER" 2>/dev/null | plutil -convert json -o - - 2>/dev/null || true)"
[ "$LAUNCHER_ENTITLEMENTS" = '{"com.apple.security.app-sandbox":true}' ] \
  || { echo "The archive worker launcher must carry exactly the App Sandbox entitlement; it has: ${LAUNCHER_ENTITLEMENTS:-none}" >&2; exit 2; }
[ "$(codesign -d --entitlements - --xml "$APP/Contents/MacOS/FileCat" 2>/dev/null | grep -c app-sandbox)" = 0 ] \
  || { echo "Only the archive worker launcher may carry the App Sandbox entitlement." >&2; exit 2; }

ZIP="$OUT/FileCat-$VERSION-$RID.zip"
SBOM="$OUT/sbom-$VERSION-$RID-macos-app.spdx.json"
rm -f "$ZIP"
rm -f "$SBOM"
dotnet run --project "$ROOT/eng/ArtifactSbom" -c Release -- \
  "$APP" "$ROOT/licenses/dependencies/index.json" "$VERSION" "$RID" macos-app "$SOURCE_IDENTITY" "$CREATED_UTC" "$SBOM"
ditto -c -k --keepParent "$APP" "$ZIP"
rm -rf "$APP"
echo "Done:"
ls -la "$ZIP" "$SBOM"
