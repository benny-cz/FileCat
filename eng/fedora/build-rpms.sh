#!/usr/bin/env bash
# Builds FileCat's Fedora RPMs (desktop, terminal, shared launch guard, launch service of the Flatpak) from the Linux x64
# tarballs and eng/flatpak-bridge in a pinned Fedora 45 container, writes their SBOMs, and installs them in a fresh minimal
# Fedora 45 container to check that they bring what .NET and Avalonia load at run time and that both clients start.
#   eng/fedora/build-rpms.sh PAYLOAD_VERSION ARTIFACTS_DIR
# The tarballs must come from this checkout, whose commit the RPMs' SBOMs name. PAYLOAD_VERSION is the tarballs' version: X.Y.Z for a release or candidate (RPM X.Y.Z-1), X.Y.Z-<pre> for a preview or
# development build (RPM X.Y.Z-0.<pre>, below any release). Writes ARTIFACTS_DIR/rpm/: the four RPMs, unsigned (signing them and staging the signed DNF
# snapshot with stage-signed-snapshot.sh are the release's own steps), and one SBOM each.
# Needs podman (or CONTAINER_ENGINE), python3, the .NET SDK for the SBOMs, and the network for the containers' dnf.
set -euo pipefail
umask 022
if (( $# != 2 )); then echo "Usage: $0 PAYLOAD_VERSION ARTIFACTS_DIR" >&2; exit 2; fi
payload=$1
artifacts="$(realpath -e -- "$2")"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
# Fedora 45's own image for amd64, by digest (built 2026-12-18): every build and check starts from the same bytes.
IMAGE=registry.fedoraproject.org/fedora@sha256:0e5b979b63a5cd00a97a24f45dba20a926e664e4b550971788f84670ba1c7726
# CONTAINER_ENGINE may carry words: "sudo podman" where the user has no subordinate IDs for rootless containers (FileCat's
# GitLab runner). The containers use the host's network, which needs no network helper in either mode.
read -r -a ENGINE <<< "${CONTAINER_ENGINE:-podman}"
if [[ "$payload" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
  rpm_version=$payload; rpm_release=1
elif [[ "$payload" =~ ^([0-9]+\.[0-9]+\.[0-9]+)-([0-9A-Za-z]+(\.[0-9A-Za-z]+)*)$ ]]; then
  rpm_version=${BASH_REMATCH[1]}; rpm_release="0.${BASH_REMATCH[2]}"
else
  echo "Unsupported payload version: $payload" >&2; exit 2
fi
desktop="$artifacts/FileCat-$payload-linux-x64.tar.gz"
terminal="$artifacts/filecat-tui-$payload-linux-x64.tar.gz"
[ -f "$desktop" ] && [ -f "$terminal" ] || { echo "The Linux x64 desktop and terminal tarballs are required." >&2; exit 2; }
out="$artifacts/rpm"
[ ! -e "$out" ] || { echo "Refusing to overwrite $out" >&2; exit 2; }
SOURCE_COMMIT="$(git -C "$ROOT" rev-parse HEAD)"
CREATED_UTC="$(git -C "$ROOT" show -s --format=%cI "$SOURCE_COMMIT")"
# The SBOMs name their source exactly as package-linux.sh names the tarballs': uncommitted build inputs are refused in
# CI and named by a state hash elsewhere.
BUILD_INPUTS=(src eng lang licenses Directory.Build.props Directory.Build.targets Directory.Packages.props global.json THIRD-PARTY-NOTICES.md LICENSE FileCat.slnx)
SOURCE_IDENTITY="$SOURCE_COMMIT"
if [ -n "$(git -C "$ROOT" status --porcelain=v1 --untracked-files=all -- "${BUILD_INPUTS[@]}")" ]; then
  if [ "${GITHUB_ACTIONS:-}" = true ]; then echo "RPM packaging needs a clean checkout of every build input." >&2; exit 1; fi
  STATE_HASH="$( { git -C "$ROOT" diff HEAD --binary -- "${BUILD_INPUTS[@]}"; git -C "$ROOT" ls-files --others --exclude-standard -- "${BUILD_INPUTS[@]}" | LC_ALL=C sort | while IFS= read -r p; do printf '%s\n' "$p"; cat "$ROOT/$p"; done; } | sha256sum | cut -d" " -f1)"
  SOURCE_IDENTITY="$SOURCE_COMMIT+dirty.$STATE_HASH"
fi
# Every timestamp in the RPMs is the commit's, so a rebuild from the same tarballs gives the same files.
export SOURCE_DATE_EPOCH="${SOURCE_DATE_EPOCH:-$(git -C "$ROOT" show -s --format=%ct "$SOURCE_COMMIT")}"

# What the container writes must be the invoking user's: with rootless podman, that user is the container's root.
owner="$(id -u):$(id -g)"
if [ "$("${ENGINE[@]}" info --format '{{.Host.Security.Rootless}}' 2>/dev/null)" = true ]; then owner=0:0; fi
stage="$(mktemp -d)"
trap 'rm -rf -- "$stage"' EXIT
chmod 755 "$stage"
mkdir -p "$stage/SOURCES" "$stage/SPECS"
cp "$desktop" "$terminal" "$ROOT/eng/linux/io.github.benny_cz.FileCat.metainfo.xml" \
  "$ROOT/eng/TerminalHostComparison/filecat-launch-guard.tmpfiles.conf" \
  "$ROOT/eng/flatpak-bridge/filecat-account-bridge.py" "$ROOT/eng/flatpak-bridge/filecat-account-bridge.service" \
  "$ROOT/eng/flatpak-bridge/filecat-account-bridge.socket" "$ROOT/eng/flatpak-bridge/filecat-launch-guard.conf" \
  "$ROOT/eng/flatpak-bridge/host-readme.txt" "$ROOT/eng/fedora/filecat-flatpak-bridge.preset" "$ROOT/LICENSE" \
  "$stage/SOURCES/"
cp "$ROOT/eng/fedora/filecat.spec" "$stage/SPECS/"
"${ENGINE[@]}" run --rm --network=host -e "SOURCE_DATE_EPOCH=$SOURCE_DATE_EPOCH" -v "$stage:/rpm:Z" "$IMAGE" bash -euc '
  dnf -y -q install rpm-build systemd-rpm-macros cpio >/dev/null
  rpmbuild -bb --quiet --define "_topdir /rpm" --define "filecat_payload_version $1" \
    --define "filecat_rpm_version $2" --define "filecat_rpm_release $3" \
    --define "source_date_epoch_from_changelog 0" --define "use_source_date_epoch_as_buildtime 1" \
    --define "clamp_mtime_to_source_date_epoch 1" --define "_buildhost filecat-rpm-build" /rpm/SPECS/filecat.spec
  for rpm in /rpm/RPMS/*/*.rpm; do
    name="$(rpm -qp --qf "%{NAME}" "$rpm")"
    mkdir -p "/rpm/tree/$name" && (cd "/rpm/tree/$name" && rpm2cpio "$rpm" | cpio -idm --quiet)
  done
  chown -R "$4" /rpm/RPMS /rpm/tree' _ "$payload" "$rpm_version" "$rpm_release" "$owner"

mkdir -p "$out"
for package in filecat:x86_64 filecat-tui:x86_64 filecat-launch-guard:x86_64 filecat-flatpak-bridge:noarch; do
  arch="${package#*:}"
  file="${package%:*}-$rpm_version-$rpm_release.fc45.$arch.rpm"
  [ -f "$stage/RPMS/$arch/$file" ] || { echo "rpmbuild did not make $file." >&2; exit 2; }
  cp "$stage/RPMS/$arch/$file" "$out/"
done
[ "$(find "$stage/RPMS" -name '*.rpm' | wc -l)" = 4 ] || { echo "rpmbuild made other RPMs than the four." >&2; exit 2; }
# Every language that people can choose is in the two clients, and no test language.
dotnet build "$ROOT/eng/localization/tool" -c Release -v:q -clp:NoSummary
for client in filecat filecat-tui; do
  dotnet "$ROOT/eng/localization/tool/bin/Release/net10.0/filecat-l10n.dll" payload "$stage/tree/$client/opt/$client" --root "$ROOT"
done
# The desktop and terminal RPMs install the tarballs' .NET payloads under /opt: their SBOMs come from the same tool and
# notice index, run on each RPM's own files.
for kind in rpm terminal-rpm; do
  name=filecat; index="$ROOT/licenses/dependencies/index.json"
  if [ "$kind" = terminal-rpm ]; then name=filecat-tui; index="$ROOT/licenses/terminal-dependencies/index.json"; fi
  dotnet run --project "$ROOT/eng/ArtifactSbom" -c Release -- "$stage/tree/$name" "$index" \
    "$payload" linux-x64 "$kind" "$SOURCE_IDENTITY" "$CREATED_UTC" "$out/sbom-$payload-linux-x64-$kind.spdx.json"
done
# The other two hold only FileCat's own files.
own_files_sbom() {
  local name=$1 kind=$2; shift 2
  python3 "$ROOT/eng/linux/own_files_sbom.py" --tree "$stage/tree/$name" --package "$name" --format rpm --version "$payload" \
    --source "$SOURCE_IDENTITY" --created "$CREATED_UTC" --tool eng/fedora/build-rpms.sh \
    --output "$out/sbom-$payload-linux-x64-$kind.spdx.json" "$@"
}
own_files_sbom filecat-launch-guard launch-guard-rpm usr/lib/tmpfiles.d/filecat-launch-guard.conf
own_files_sbom filecat-flatpak-bridge flatpak-bridge-rpm usr/libexec/filecat/filecat-account-bridge.py \
  usr/lib/systemd/system/filecat-account-bridge.service usr/lib/systemd/system/filecat-account-bridge.socket \
  usr/lib/systemd/system-preset/85-filecat-flatpak-bridge.preset usr/share/filecat-flatpak-bridge/filecat-launch-guard.conf \
  usr/share/doc/filecat-flatpak-bridge/README usr/share/licenses/filecat-flatpak-bridge/LICENSE

# A fresh minimal Fedora 45: the RPMs bring the libraries .NET and Avalonia load at run time, verify, provision the guard,
# and both clients start. A start outside a desktop session ends at FileCat's own refusal; without ICU it ends in .NET.
"${ENGINE[@]}" run --rm --network=host --tmpfs /run/lock:rw,mode=0755 -v "$out:/out:ro,Z" "$IMAGE" bash -euc '
  version=$1
  dnf -y -q install util-linux >/dev/null
  if rpm -q libicu >/dev/null; then echo "The check image already has ICU." >&2; exit 1; fi
  # Only what the RPMs require, not what they recommend: that alone must start both clients.
  dnf -y -q --setopt=install_weak_deps=False install /out/filecat-[0-9]*.rpm /out/filecat-tui-*.rpm /out/filecat-launch-guard-*.rpm >/dev/null
  missing="$(rpm -q libicu openssl-libs libX11 libICE libSM | grep "is not installed" || true)"
  if [ -n "$missing" ]; then echo "The RPMs do not bring what .NET and Avalonia load at run time: $missing" >&2; exit 1; fi
  rpm -V filecat filecat-tui filecat-launch-guard
  test "$(stat -c "%U:%G %a" /run/lock/filecat-launch-v1.admission /run/lock/filecat-launch-v1.active | sort -u)" = "root:root 644"
  test "$(filecat --version)" = "FileCat $version"
  filecat-tui --version | grep -q "^filecat-tui $version+"
  # The read-only administrator session starts by name, as from the .deb: sudo looks the command up on its own path.
  test "$(readlink -f "$(command -v filecat-tui-admin)")" = /opt/filecat-tui/filecat-tui-admin
  useradd -m filecat-check
  for client in filecat filecat-tui; do
    command="env -u DISPLAY -u WAYLAND_DISPLAY filecat"
    # The terminal client refuses to start without a terminal: script gives it one.
    [ "$client" = filecat-tui ] && command="TERM=xterm timeout 20 script -qec filecat-tui /dev/null"
    set +e; output="$(runuser -u filecat-check -- sh -c "cd; $command" 2>&1 </dev/null)"; code=$?; set -e
    if [ "$code" = 134 ] || [ -z "$output" ] || [[ "$output" == *"Process terminated"* ]] ||
       { [ "$client" = filecat ] && [[ "$output" != FileCat* ]]; }; then
      echo "$client did not reach FileCat'\''s own start (exit $code): $output" >&2; exit 1
    fi
  done
  # The launch service of the Flatpak brings Python and systemd, so it comes after what the clients need by themselves.
  dnf -y -q --setopt=install_weak_deps=False install /out/filecat-flatpak-bridge-*.rpm >/dev/null
  rpm -V filecat-flatpak-bridge
  test "$(systemctl is-enabled filecat-account-bridge.socket)" = enabled
  python3 -I -S /usr/libexec/filecat/filecat-account-bridge.py --help >/dev/null
  dnf -y -q remove filecat-flatpak-bridge >/dev/null
  if systemctl is-enabled --quiet filecat-account-bridge.socket; then echo "Removing the service left its socket on." >&2; exit 1; fi' _ "$payload"
(cd "$out" && sha256sum *.rpm *.spdx.json)
