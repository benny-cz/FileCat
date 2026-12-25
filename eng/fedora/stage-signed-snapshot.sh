#!/usr/bin/env bash
# Assemble an immutable metadata snapshot backed by a stable content-addressed RPM pool.
# This stages local files only. Candidate selection, signing and publication are separate gates.
set -euo pipefail
umask 022

if [ "$#" -ne 5 ]; then
  echo "Usage: $0 SNAPSHOT_ID OUTPUT_ROOT SIGNED_RPM_DIR SIGNING_FINGERPRINT PACKAGE_POOL_BASE_URL" >&2
  exit 2
fi
snapshot_id="$1"
[[ "$snapshot_id" =~ ^[A-Za-z0-9][A-Za-z0-9._-]*$ ]] || {
  echo "Invalid snapshot ID." >&2; exit 2;
}
output_root="$(realpath -e -- "$2")"
rpm_dir="$(realpath -e -- "$3")"
[ -d "$output_root" ] && [ -d "$rpm_dir" ] || {
  echo "Output root and RPM input must be existing directories." >&2; exit 2;
}
fingerprint="${4^^}"
[[ "$fingerprint" =~ ^[0-9A-F]{40}$ ]] || {
  echo "An exact 40-hex OpenPGP fingerprint is required." >&2; exit 2;
}
base_url="$5"
if [[ ! "$base_url" =~ ^https://[^[:space:]]+/$ ]]; then
  if [[ "${FILECAT_RPM_LOCAL_QA:-0}" != 1 ||
        "${CI:-}" == true || "${GITHUB_ACTIONS:-}" == true ||
        ! "$base_url" =~ ^file:///.+/$ ]]; then
    echo "The package pool needs an HTTPS base URL (file:// only for explicit local QA)." >&2
    exit 2
  fi
fi
if [[ "$base_url" == file://* &&
      "${base_url#file://}" != "$output_root/pool/" ]]; then
  echo "The local QA package base URL must name this output root's pool/." >&2
  exit 2
fi
command -v rpm >/dev/null
command -v createrepo_c >/dev/null
command -v gpg >/dev/null
command -v sha256sum >/dev/null

shopt -s nullglob
rpms=("$rpm_dir"/*.rpm)
[ "${#rpms[@]}" -gt 0 ] || { echo "No RPMs in $rpm_dir." >&2; exit 2; }
# The packages of a release and their architectures. After 1.2.0 the launch service of FileCat's Flatpak is one of them.
declare -A expected=([filecat]=x86_64 [filecat-tui]=x86_64 [filecat-launch-guard]=x86_64)
release="$(rpm -qp --qf '%{VERSION}' "${rpms[0]}")"
release="${release%%[~^]*}"
if [ "$release" != 1.2.0 ] && [ "$(printf '%s\n' 1.2.0 "$release" | sort -V | tail -n 1)" = "$release" ]; then
  expected[filecat-flatpak-bridge]=noarch
fi
[ "${#rpms[@]}" -eq "${#expected[@]}" ] || {
  echo "Exactly the RPMs of FileCat $release are required: ${!expected[*]}" >&2; exit 2;
}
declare -A seen=()
package_evr=""
for source in "${rpms[@]}"; do
  [ -f "$source" ] && [ ! -L "$source" ] || {
    echo "RPM input must be a regular file, not a symlink: $source" >&2; exit 2;
  }
  read -r name evr arch < <(rpm -qp --qf '%{NAME} %{VERSION}-%{RELEASE} %{ARCH}\n' "$source")
  [ -n "${expected[$name]:-}" ] || { echo "Unexpected package: $name" >&2; exit 2; }
  [ "$arch" = "${expected[$name]}" ] && [ -z "${seen[$name]:-}" ] || {
    echo "Duplicate or wrong-architecture RPM: $source" >&2; exit 2;
  }
  seen[$name]=1
  if [ -n "$package_evr" ] && [ "$evr" != "$package_evr" ]; then
    echo "The RPMs do not share one version-release." >&2; exit 2
  fi
  package_evr="$evr"
  if ! check="$(rpm -Kv "$source" 2>&1)"; then
    echo "RPM signature or digest verification failed: $source" >&2; exit 2
  fi
  grep -Eiq "key fingerprint: ${fingerprint}: OK" <<< "$check" || {
    echo "RPM signature does not match the requested fingerprint: $source" >&2; exit 2;
  }
  grep -Fq 'Header SHA256 digest: OK' <<< "$check" &&
    grep -Fq 'Payload SHA256 digest: OK' <<< "$check" || {
    echo "RPM digest verification failed: $source" >&2; exit 2;
  }
done
[ "${#seen[@]}" -eq "${#expected[@]}" ] || exit 2

snapshots="$output_root/snapshots"
pool="$output_root/pool"
snapshot="$snapshots/$snapshot_id"
[ ! -e "$snapshot" ] && [ ! -L "$snapshot" ] || {
  echo "Snapshot already exists: $snapshot" >&2; exit 2;
}
mkdir -p "$snapshots" "$pool"
work="$snapshots/.building-$snapshot_id-$$"
mkdir "$work"
{
  printf 'snapshot=%s\nversion_release=%s\nfingerprint=%s\npackage_base_url=%s\n' \
    "$snapshot_id" "$package_evr" "$fingerprint" "$base_url"
  for source in "${rpms[@]}"; do
    digest="$(sha256sum "$source" | cut -d ' ' -f1)"
    relative="sha256/${digest:0:2}/$digest/$(basename "$source")"
    target="$pool/$relative"
    mkdir -p "$(dirname "$target")" "$work/$(dirname "$relative")"
    if [ -e "$target" ]; then
      cmp -s "$source" "$target" || {
        echo "Existing pool path has different bytes: $target" >&2; exit 2;
      }
    else
      temporary="$target.building-$$"
      cp --reflink=auto -- "$source" "$temporary"
      [ "$(sha256sum "$temporary" | cut -d ' ' -f1)" = "$digest" ] || {
        echo "Pool copy changed bytes: $source" >&2; exit 2;
      }
      chmod 0444 "$temporary"
      ln "$temporary" "$target" || {
        cmp -s "$source" "$target" || exit 2;
      }
      rm -f -- "$temporary"
    fi
    if ! check="$(rpm -Kv "$target" 2>&1)" ||
       ! grep -Eiq "key fingerprint: ${fingerprint}: OK" <<< "$check" ||
       ! grep -Fq 'Header SHA256 digest: OK' <<< "$check" ||
       ! grep -Fq 'Payload SHA256 digest: OK' <<< "$check"; then
      echo "Staged pool RPM failed signature or digest verification: $target" >&2
      exit 2
    fi
    ln "$target" "$work/$relative"
    printf '%s  %s\n' "$digest" "$relative"
  done
} > "$work/FILECAT-SNAPSHOT-MANIFEST.txt"

createrepo_c --baseurl="$base_url" "$work"
repomd="$work/repodata/repomd.xml"
gpg --batch --armor --local-user "$fingerprint" --detach-sign \
  --output "$repomd.asc" "$repomd"
gpg --verify "$repomd.asc" "$repomd" >/dev/null 2>&1
sha256sum "$repomd" "$repomd.asc" >> "$work/FILECAT-SNAPSHOT-MANIFEST.txt"
# Keep only signed metadata at the snapshot URL. Package links in this work
# directory were inputs to createrepo_c; DNF follows xml:base to the stable pool.
for source in "${rpms[@]}"; do
  digest="$(sha256sum "$source" | cut -d ' ' -f1)"
  relative="sha256/${digest:0:2}/$digest/$(basename "$source")"
  rm -- "$work/$relative"
done
find "$work/sha256" -depth -type d -empty -delete
chmod -R a-w "$work"
mv -- "$work" "$snapshot"
printf 'Staged signed metadata: %s\nStable package pool: %s\n' "$snapshot" "$pool"
