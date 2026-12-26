#!/usr/bin/env bash
# Builds FileCat's desktop app as a Flatpak for x86_64: a file that holds one commit, and its SBOM.
#   eng/flatpak/build.sh VERSION ARTIFACTS_DIR
#   FileCat-VERSION-x86_64.flatpak, sbom-VERSION-linux-x64-flatpak.spdx.json
# VERSION is that of the packages it is released with: X.Y.Z for a release or candidate, X.Y.Z-<pre> for a preview or
# development build. The file is unsigned: stage-signed-repo.sh puts its commit into the signed repository, from which
# users install FileCat and get its updates.
# It uses Flatpak's own build commands and not flatpak-builder. FileCat is compiled outside either way, and flatpak-builder
# would need the GNOME SDK, gigabytes of it, only to copy files. No Flatpak runtime has to be installed here.
# Ubuntu's packages: appstream, appstream-compose, desktop-file-utils, flatpak, imagemagick, ostree; and the .NET SDK.
set -euo pipefail
export LC_ALL=C DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
umask 022
if (( $# != 2 )); then echo "Usage (x86_64 Linux): $0 VERSION ARTIFACTS_DIR" >&2; exit 2; fi
version=$1
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z]+(\.[0-9A-Za-z]+)*)?$ ]] || { echo "Unsupported version: $version" >&2; exit 2; }
[[ "$(uname -sm)" == "Linux x86_64" ]] || { echo "The Flatpak is built on x86_64 Linux." >&2; exit 2; }
artifacts="$(realpath -e -- "$2")"
here="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)"
root="$(cd -- "$here/../.." && pwd -P)"
for tool in appstreamcli convert desktop-file-validate dotnet flatpak ostree; do
  command -v "$tool" >/dev/null || { echo "Building the Flatpak needs $tool; $(basename "$0") lists the packages." >&2; exit 2; }
done

id=eu.filecat.FileCat
branch=stable
ref="app/$id/x86_64/$branch"
# GNOME's runtime has GTK 3, WebKitGTK for GTK 3 (webkit2gtk-4.1), libsecret and the screen reader's libraries. Each of its
# branches is supported for about a year: README.md says how to move to the next one.
runtime_branch=51
permissions=(
  --command=FileCat
  # FileCat draws through X11; Avalonia has no Wayland window.
  --socket=x11 --share=ipc
  # Servers, and the update check.
  --share=network
  # The launch service (eng/flatpak-bridge). Without this file FileCat does not start, and says what to install.
  --filesystem=/run/filecat/bridge-v1.sock
  # All files, except /usr, /etc and the other folders that every Flatpak has of its own; and the desktop's open shares.
  --filesystem=host --filesystem=xdg-run/gvfs
  # SFTP with the keys of a running SSH agent.
  --socket=ssh-auth
  # Screen readers: Avalonia registers on the accessibility bus (ADR-12).
  --talk-name=org.a11y.Bus --filesystem=xdg-run/at-spi:create
)

bundle="$artifacts/FileCat-$version-x86_64.flatpak"
sbom="$artifacts/sbom-$version-linux-x64-flatpak.spdx.json"
for output in "$bundle" "$sbom"; do
  [ ! -e "$output" ] || { echo "Refusing to overwrite $output" >&2; exit 2; }
done

commit="$(git -C "$root" rev-parse HEAD)"
created="$(git -C "$root" show -s --format=%cI "$commit")"
# The SBOM names its source as the other packages' do: uncommitted inputs are refused in CI, and named by a hash elsewhere.
inputs=(src eng lang licenses Directory.Build.props Directory.Build.targets Directory.Packages.props global.json LICENSE THIRD-PARTY-NOTICES.md FileCat.slnx)
source_identity="$commit"
if [ -n "$(git -C "$root" status --porcelain=v1 --untracked-files=all -- "${inputs[@]}")" ]; then
  if [ "${GITHUB_ACTIONS:-}" = true ]; then echo "Release packaging needs a clean checkout of every build input." >&2; exit 1; fi
  state="$( { git -C "$root" diff HEAD --binary -- "${inputs[@]}"
              git -C "$root" ls-files --others --exclude-standard -- "${inputs[@]}" | sort | while IFS= read -r file; do printf '%s\n' "$file"; cat "$root/$file"; done
            } | sha256sum | cut -d' ' -f1)"
  source_identity="$commit+dirty.$state"
  echo "warning: packaging uncommitted changes; the SBOM records source $source_identity" >&2
fi

work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT
app="$work/build/files"
bin="$app/bin"
mkdir -p "$bin"

# 1. The program, published as the other Linux packages publish it, with the Flatpak's route built in.
dotnet publish "$root/src/FileCat.App/FileCat.App.csproj" -c Release -r linux-x64 --self-contained true -p:FileCatFlatpak=true \
  -p:PublishReadyToRun=true -p:StartupHookSupport=false -p:DebugType=embedded -p:FileCatEcryptfsStateQualification=false \
  -p:FileCatTestLanguages=false \
  -p:Version="$version" -p:VersionPrefix="${version%%-*}" -p:SourceRevisionId="$commit" -nodeReuse:false -o "$bin"
rm -f -- "$bin"/FileCat.ShellHost*  # the Windows Shell helper
published="$("$bin/FileCat" --version)"
[[ "$published" == "FileCat $version" ]] || { echo "The published program names its version '$published', not $version." >&2; exit 2; }

# 2. Licenses and notices, checked against their pinned hashes.
install -m 0644 "$root/LICENSE" "$root/THIRD-PARTY-NOTICES.md" "$bin/"
dotnet run --project "$root/eng/DependencyNotices" -c Release -- \
  "$root/licenses/dependencies" "$root/src/FileCat.App/packages.lock.json" "$bin" "$bin/licenses/dependencies"
mkdir -p "$bin/licenses/xadmaster" "$bin/licenses/sshnet"
install -m 0644 "$root/licenses/xadmaster/LICENSE" "$root/licenses/xadmaster/README.md" "$bin/licenses/xadmaster/"
echo "9b872a8a070b8ad329c4bd380fb1bf0000f564c75023ec8e1e6803f15364b9e9  $bin/licenses/xadmaster/LICENSE" | sha256sum --check --status \
  || { echo "licenses/xadmaster/LICENSE differs from XADMaster's LGPL text." >&2; exit 2; }
install -m 0644 "$root/licenses/sshnet/LICENSE" "$root/licenses/sshnet/LICENSE-bcrypt" "$bin/licenses/sshnet/"
# FileCat.Core.dll holds plural rules compiled from Unicode CLDR data: the data's license ships with it.
mkdir -p "$bin/licenses/cldr"
install -m 0644 "$root/licenses/cldr/LICENSE" "$root/licenses/cldr/README.md" "$bin/licenses/cldr/"
cp -R "$root/licenses/sharpcompress" "$bin/licenses/"
( cd "$bin/licenses/sharpcompress"
  echo "b036603dac3e8d14a520defdb0545da9db8f384808f97cfbdf877e70cb05807c  SHA256SUMS" | sha256sum --check --status
  sha256sum --check --quiet --strict SHA256SUMS
  [ "$(find . -type f ! -name SHA256SUMS | sed 's|^\./||' | sort)" = "$(cut -c67- SHA256SUMS | sort)" ]
) || { echo "licenses/sharpcompress differs from its pinned notice set." >&2; exit 2; }
# Every language that people can choose is in the program, and no test language.
dotnet build "$root/eng/localization/tool" -c Release -nodeReuse:false -v:q -clp:NoSummary
dotnet "$root/eng/localization/tool/bin/Release/net10.0/filecat-l10n.dll" payload "$bin" --root "$root"
# The texts that the desktop shows come from the catalogs.
texts="$work/texts"
for kind in desktop-entry appstream-flatpak; do
  dotnet "$root/eng/localization/tool/bin/Release/net10.0/filecat-l10n.dll" system --kind "$kind" --out "$texts" --root "$root"
done

# 3. The desktop's files. Flatpak exports those that carry the app's ID.
mkdir -p "$app/share/applications"
sed -e "/^@TEXTS@\$/{r $texts/desktop-entry.lines" -e 'd;}' "$here/$id.desktop" > "$app/share/applications/$id.desktop"
desktop-file-validate "$app/share/applications/$id.desktop"
mkdir -p "$app/share/metainfo"
sed -e "s/@VERSION@/${version/-/\~}/" -e "s/@DATE@/${created%%T*}/" "$texts/$id.metainfo.xml" > "$app/share/metainfo/$id.metainfo.xml"
appstreamcli validate --no-net "$app/share/metainfo/$id.metainfo.xml"
for size in 16 24 32 48 64 128 256; do
  mkdir -p "$app/share/icons/hicolor/${size}x$size/apps"
  convert "$root/src/FileCat.App/Assets/filecat.png" -resize "${size}x$size" -strip -define png:exclude-chunks=date,time \
    "$app/share/icons/hicolor/${size}x$size/apps/$id.png"
done
# What software centers show, in the form in which Flatpak puts it into the repository's catalog.
mkdir -p "$app/share/app-info/xmls" "$app/share/app-info/icons/flatpak"
appstreamcli compose --no-net --print-report=full --prefix=/ --origin="$id" --result-root="$app" --data-dir="$app/share/app-info/xmls" \
  --icons-dir="$app/share/app-info/icons/flatpak" --components="$id,$id.desktop" "$app"
if ! zcat "$app/share/app-info/xmls/$id.xml.gz" | grep -q "<id>$id</id>" || [ ! -f "$app/share/app-info/icons/flatpak/128x128/$id.png" ]; then
  echo "appstreamcli compose left FileCat out of the software catalog." >&2; exit 2
fi

find "$app" -type d -exec chmod 0755 {} +
find "$app" -type f -exec chmod 0644 {} +
find "$bin" -maxdepth 1 -type f \( -name FileCat -o -name createdump -o -name '*.so' \) -exec chmod 0755 {} +

# 4. The Flatpak. `flatpak build-init` would write this file, but it wants the SDK installed.
cat > "$work/build/metadata" <<EOF
[Application]
name=$id
runtime=org.gnome.Platform/x86_64/$runtime_branch
sdk=org.gnome.Sdk/x86_64/$runtime_branch
EOF
flatpak build-finish "${permissions[@]}" "$work/build"
flatpak build-export --arch=x86_64 --timestamp="$created" --subject="FileCat $version" --body="Built from commit $commit" \
  --no-update-summary "$work/repo" "$work/build" "$branch"
flatpak build-bundle --arch=x86_64 --runtime-repo=https://dl.flathub.org/repo/flathub.flatpakrepo \
  "$work/repo" "$work/FileCat.flatpak" "$id" "$branch"

# 5. What an installation would get from the file is what was built.
ostree init --repo="$work/check" --mode=archive
flatpak build-import-bundle --no-update-summary "$work/check" "$work/FileCat.flatpak"
flatpak_commit="$(ostree --repo="$work/repo" rev-parse "$ref")"
if [[ "$(ostree --repo="$work/check" rev-parse "$ref")" != "$flatpak_commit" ]]; then
  echo "The file holds another commit than the build." >&2; exit 2
fi
ostree --repo="$work/check" checkout -U "$ref" "$work/installed"
diff -r "$app" "$work/installed/files"
[[ "$("$work/installed/files/bin/FileCat" --version)" == "$published" ]]
for exported in "applications/$id.desktop" "icons/hicolor/128x128/apps/$id.png" "metainfo/$id.metainfo.xml"; do
  [ -f "$work/installed/export/share/$exported" ] || { echo "Flatpak did not export $exported." >&2; exit 2; }
done
cat "$work/installed/metadata"

dotnet run --project "$root/eng/ArtifactSbom" -c Release -- \
  "$app" "$root/licenses/dependencies/index.json" "$version" linux-x64 flatpak "$source_identity" "$created" "$sbom"
mv -- "$work/FileCat.flatpak" "$bundle"
echo "FileCat $version as a Flatpak: commit $flatpak_commit"
(cd "$artifacts" && sha256sum "$(basename "$bundle")" "$(basename "$sbom")")
