#!/usr/bin/env bash
set -euo pipefail

# Run inside the disposable FileCat Ubuntu QA guest after preparing fixtures.
demo_root="${1:-$HOME/FileCat-video}"
take="${2:-take-01}"
source_dir="$demo_root/$take/sftp-demo/Release"
demo_user=filecatdemo
alias_name=files.filecat.test
key_path="$demo_root/sftp-demo-key"

test -d "$source_dir"
mkdir -p "$demo_root"
if ! id "$demo_user" >/dev/null 2>&1; then
  sudo useradd --create-home --shell /bin/bash "$demo_user"
fi
if test ! -f "$key_path"; then
  ssh-keygen -q -t ed25519 -N '' -f "$key_path"
fi
chmod 600 "$key_path"
sudo install -d -m 700 -o "$demo_user" -g "$demo_user" "/home/$demo_user/.ssh"
sudo install -m 600 -o "$demo_user" -g "$demo_user" "$key_path.pub" "/home/$demo_user/.ssh/authorized_keys"
sudo cp -a "$source_dir" "/home/$demo_user/"
sudo chown -R "$demo_user:$demo_user" "/home/$demo_user/Release"
if ! grep -Eq "^127[.]0[.]0[.]1[[:space:]]+.*(^|[[:space:]])$alias_name([[:space:]]|$)" /etc/hosts; then
  printf '127.0.0.1 %s\n' "$alias_name" | sudo tee -a /etc/hosts >/dev/null
fi

ssh -o StrictHostKeyChecking=accept-new -i "$key_path" "$demo_user@$alias_name" 'test -f Release/build-notes.md && echo SFTP-demo-ready'
ssh-keyscan -t ed25519 -p 22 "$alias_name" 2>/dev/null | ssh-keygen -lf -
