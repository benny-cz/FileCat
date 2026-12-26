#!/usr/bin/env bash
# Puts a release's Flatpak into FileCat's signed repository, from which stage_site.py makes the website's /flatpak/.
#   eng/flatpak/stage-signed-repo.sh STAGE_ROOT VERSION BUNDLE SHA256SUMS FINGERPRINT
# STAGE_ROOT keeps the repository of all releases: use the same folder every time, so that each release follows the one
# before it, and `flatpak remote-info --log` lists them. An empty or new folder starts a repository.
# BUNDLE is the release's FileCat-VERSION-x86_64.flatpak, and SHA256SUMS the release's list. FINGERPRINT names the signing
# key in the GnuPG folder of the caller (GNUPGHOME). Nothing is ever pruned, so `flatpak update --commit` can go back.
# Ubuntu's packages: flatpak, gnupg, ostree.
set -euo pipefail
export LC_ALL=C
umask 022
if (( $# != 5 )); then echo "Usage: $0 STAGE_ROOT VERSION BUNDLE SHA256SUMS FINGERPRINT" >&2; exit 2; fi
version=$2 fingerprint=${5^^}
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z]+(\.[0-9A-Za-z]+)*)?$ ]] || { echo "Unsupported version: $version" >&2; exit 2; }
[[ "$fingerprint" =~ ^[0-9A-F]{40}$ ]] || { echo "FINGERPRINT is the signing key's full fingerprint, 40 hexadecimal digits." >&2; exit 2; }
for tool in flatpak gpg ostree sha256sum; do
  command -v "$tool" >/dev/null || { echo "Staging the repository needs $tool." >&2; exit 2; }
done
mkdir -p -- "$1"
stage="$(realpath -e -- "$1")" bundle="$(realpath -e -- "$3")" sums="$(realpath -e -- "$4")"
repo="$stage/repo"
id=eu.filecat.FileCat
branch=stable
ref="app/$id/x86_64/$branch"
name="FileCat-$version-x86_64.flatpak"
[[ "$(basename "$bundle")" == "$name" ]] || { echo "The bundle of FileCat $version is called $name." >&2; exit 2; }
(cd "$(dirname "$bundle")" && awk -v name="$name" '$2 == name || $2 == "*" name' "$sums" | sha256sum --check --strict --status) \
  || { echo "$name is not the file that $sums lists." >&2; exit 2; }

work="$(mktemp -d -- "$stage/.staging-XXXXXX")"
trap 'rm -rf -- "$work"' EXIT
# The public key: users get it with the repository, and the checks below use only it.
key="$work/filecat-archive-keyring.gpg"
gpg --batch --export "$fingerprint" > "$key"
[ -s "$key" ] || { echo "The GnuPG folder has no key $fingerprint." >&2; exit 2; }

ostree init --repo="$work/release" --mode=archive
flatpak build-import-bundle --no-update-summary "$work/release" "$bundle"
built="$(ostree --repo="$work/release" rev-parse "$ref")"
ostree --repo="$work/release" checkout -U "$ref" "$work/built"
grep -qF "<release version=\"${version/-/\~}\"" "$work/built/files/share/metainfo/$id.metainfo.xml" \
  || { echo "$name holds another version than $version." >&2; exit 2; }

# The release's content as a commit that follows the previous release's, signed. It names the bundle's commit.
[ -d "$repo" ] || ostree init --repo="$repo" --mode=archive
before="$(ostree --repo="$repo" rev-parse "$ref" 2>/dev/null || true)"
flatpak build-commit-from --src-repo="$work/release" --gpg-sign="$fingerprint" --no-update-summary "$repo" "$ref"
commit="$(ostree --repo="$repo" rev-parse "$ref")"
if [[ "$commit" == "$before" ]]; then echo "The repository's newest version is FileCat $version already: signing its summary again."; fi
ostree --repo="$repo" checkout -U "$ref" "$work/staged"
diff -r "$work/built" "$work/staged"

# The catalog for software centers, one download per release for new users and one from the release before, and the signed
# summary. --gpg-import hands the key to clients that have the repository already, so that they learn a renewed one in time.
flatpak build-update-repo --gpg-sign="$fingerprint" --gpg-import="$key" --generate-static-deltas --default-branch="$branch" \
  --title=FileCat --comment="FileCat's own Flatpak repository" --description="Signed releases of the FileCat file manager" \
  --homepage=https://www.filecat.eu/ --icon=https://www.filecat.eu/flatpak/filecat.png "$repo"
ostree --repo="$repo" fsck --quiet

# A client that trusts only this key gets the new commit.
ostree init --repo="$work/client" --mode=archive
ostree --repo="$work/client" remote add --set=gpg-verify=true --set=gpg-verify-summary=true --gpg-import="$key" filecat "file://$repo"
ostree --repo="$work/client" pull --mirror filecat "$ref"
[[ "$(ostree --repo="$work/client" rev-parse "$ref")" == "$commit" ]] || { echo "A client gets another commit." >&2; exit 2; }

# What stage_site.py publishes. Branch files (refs/), locks and temporary files stay here: clients read the summary.
manifest="$work/FILECAT-REPOSITORY-MANIFEST.txt"
{
  printf 'version=%s\ncommit=%s\nbundle_commit=%s\nbundle_sha256=%s\nfingerprint=%s\n' \
    "$version" "$commit" "$built" "$(sha256sum "$bundle" | cut -d' ' -f1)" "$fingerprint"
  cd "$repo"
  for part in config objects deltas delta-indexes summaries summary summary.sig summary.idx summary.idx.sig; do
    [ ! -e "$part" ] || find "$part" -type f -print0
  done | sort -z | xargs -0 sha256sum
} > "$manifest"
mv -f -- "$key" "$manifest" "$stage/"
echo "FileCat $version is in $repo: commit $commit, $(grep -c '^[0-9a-f]\{64\}  ' "$stage/FILECAT-REPOSITORY-MANIFEST.txt") files"
