#!/bin/sh
# Private Flatpak transport fixture: verify that app and summary signatures fail independently.
# This uses a tiny probe app and disposable keys. It does not qualify a FileCat package or publication.
set -eu

if [ "$(uname -s)" != Linux ] || [ "$(uname -m)" != x86_64 ]; then
  echo 'Run this fixture in a disposable Linux x64 VM.' >&2
  exit 2
fi
for tool in flatpak gpg awk sha256sum mktemp; do command -v "$tool" >/dev/null; done
if ! flatpak info --system org.freedesktop.Platform/x86_64/25.08 >/dev/null 2>&1; then
  echo 'Install org.freedesktop.Platform/x86_64/25.08 in the VM first.' >&2
  exit 2
fi
if flatpak --user info org.filecat.SigningProbe//dev >/dev/null 2>&1; then
  echo 'The signing probe app already exists in this user installation.' >&2
  exit 2
fi

qa=$(mktemp -d /tmp/filecat-flatpak-signing.XXXXXXXX)
suffix=${qa##*.}
remote_good="filecat-sign-good-$suffix"
remote_bad_summary="filecat-sign-bad-summary-$suffix"
remote_bad_app="filecat-sign-bad-app-$suffix"
for remote in "$remote_good" "$remote_bad_summary" "$remote_bad_app"; do
  if flatpak --user remotes --columns=name | grep -Fxq "$remote"; then
    echo "Refusing to reuse an existing fixture remote: $remote" >&2
    rmdir -- "$qa"
    exit 2
  fi
done
installed=0
cleanup() {
  if [ "$installed" -eq 1 ]; then flatpak --user uninstall -y org.filecat.SigningProbe//dev >/dev/null 2>&1 || true; fi
  for remote in "$remote_good" "$remote_bad_summary" "$remote_bad_app"; do
    flatpak --user remote-delete "$remote" >/dev/null 2>&1 || true
  done
  rm -rf -- "$qa"
}
trap cleanup EXIT HUP INT TERM

install -d -m 0700 "$qa/gnupg"
flatpak build-init "$qa/build" org.filecat.SigningProbe org.freedesktop.Platform org.freedesktop.Platform 25.08
install -d -m 0755 "$qa/build/files/bin"
cat > "$qa/build/files/bin/filecat-signing-probe" <<'EOF'
#!/bin/sh
printf 'FileCat Flatpak signing transport fixture\n'
EOF
chmod 0755 "$qa/build/files/bin/filecat-signing-probe"
flatpak build-finish "$qa/build" --command=filecat-signing-probe

gpg --homedir "$qa/gnupg" --batch --pinentry-mode loopback --passphrase '' \
  --quick-generate-key 'FileCat Flatpak QA A <qa-a@filecat.invalid>' ed25519 sign 1d
gpg --homedir "$qa/gnupg" --batch --pinentry-mode loopback --passphrase '' \
  --quick-generate-key 'FileCat Flatpak QA B <qa-b@filecat.invalid>' ed25519 sign 1d
key_a=$(gpg --homedir "$qa/gnupg" --with-colons --list-secret-keys 'qa-a@filecat.invalid' | awk -F: '$1=="fpr" {print $10; exit}')
key_b=$(gpg --homedir "$qa/gnupg" --with-colons --list-secret-keys 'qa-b@filecat.invalid' | awk -F: '$1=="fpr" {print $10; exit}')
test "${#key_a}" -eq 40
test "${#key_b}" -eq 40
gpg --homedir "$qa/gnupg" --export "$key_a" > "$qa/trusted-key.gpg"

for name in good bad-summary bad-app; do
  if [ "$name" = bad-app ]; then commit_key=$key_b; else commit_key=$key_a; fi
  if [ "$name" = bad-summary ]; then summary_key=$key_b; else summary_key=$key_a; fi
  flatpak build-export --gpg-sign="$commit_key" --gpg-homedir="$qa/gnupg" \
    "$qa/repo-$name" "$qa/build" dev >/dev/null
  flatpak build-update-repo --gpg-sign="$summary_key" --gpg-homedir="$qa/gnupg" \
    "$qa/repo-$name" >/dev/null
done

flatpak --user remote-add --gpg-import="$qa/trusted-key.gpg" "$remote_good" "file://$qa/repo-good"
flatpak --user install -y --no-deps "$remote_good" org.filecat.SigningProbe//dev > "$qa/positive.log" 2>&1
installed=1
commit=$(flatpak --user info --show-commit org.filecat.SigningProbe//dev)
test "${#commit}" -eq 64
flatpak --user uninstall -y org.filecat.SigningProbe//dev > "$qa/uninstall.log" 2>&1
installed=0

if flatpak --user remote-add --gpg-import="$qa/trusted-key.gpg" "$remote_bad_summary" \
    "file://$qa/repo-bad-summary" > "$qa/bad-summary.log" 2>&1; then
  echo 'Wrong-key repository summary was accepted.' >&2
  exit 1
fi
grep -q 'public key not found' "$qa/bad-summary.log"

flatpak --user remote-add --gpg-import="$qa/trusted-key.gpg" "$remote_bad_app" "file://$qa/repo-bad-app"
if flatpak --user install -y --no-deps "$remote_bad_app" org.filecat.SigningProbe//dev \
    > "$qa/bad-app.log" 2>&1; then
  installed=1
  echo 'Wrong-key app commit was accepted.' >&2
  exit 1
fi
grep -q 'public key not found' "$qa/bad-app.log"
if flatpak --user info org.filecat.SigningProbe//dev >/dev/null 2>&1; then
  installed=1
  echo 'An app remained installed after the wrong-key refusal.' >&2
  exit 1
fi

printf 'host=%s\nflatpak=%s\nruntime=%s\ntrusted_key=%s\nwrong_key=%s\napp_commit=%s\n' \
  "$(uname -r) $(uname -m)" "$(flatpak --version)" \
  "$(flatpak info --system --show-commit org.freedesktop.Platform/x86_64/25.08)" \
  "$key_a" "$key_b" "$commit"
sha256sum "$qa"/repo-*/summary "$qa"/repo-*/summary.sig
printf 'positive=installed and removed\nbad_summary=rejected before remote add\nbad_app=rejected before installation\n'
