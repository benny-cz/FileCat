#!/bin/sh
set -eu
T=/target
test -d "$T/etc"
exec > "$T/var/log/filecat-qa-late.log" 2>&1
echo 'FileCat QA: configuring installed Mint'
for d in dev dev/pts proc sys run; do mount --bind "/$d" "$T/$d"; done
mv "$T/etc/resolv.conf" "$T/etc/resolv.conf.filecat-qa" 2>/dev/null || true
cp -L /etc/resolv.conf "$T/etc/resolv.conf"
cat > "$T/tmp/filecat-qa-target.sh" <<'TARGET'
#!/bin/sh
set -eu
export DEBIAN_FRONTEND=noninteractive
apt-get update
apt-get install -y openssh-server xvfb
install -d /etc/ssh/sshd_config.d /etc/sudoers.d
printf 'PasswordAuthentication yes\nKbdInteractiveAuthentication yes\n' > /etc/ssh/sshd_config.d/60-filecat-qa.conf
printf 'fcqa ALL=(ALL) NOPASSWD: ALL\n' > /etc/sudoers.d/filecat-qa
chmod 440 /etc/sudoers.d/filecat-qa
systemctl enable ssh.service
systemctl set-default graphical.target
test -d /home/fcqa/.ecryptfs || test -d /home/.ecryptfs/fcqa
touch /etc/filecat-qa-setup-complete
TARGET
chroot "$T" /bin/sh /tmp/filecat-qa-target.sh
rm -f "$T/tmp/filecat-qa-target.sh" "$T/etc/resolv.conf"
mv "$T/etc/resolv.conf.filecat-qa" "$T/etc/resolv.conf" 2>/dev/null || true
for d in run sys proc dev/pts dev; do umount "$T/$d" 2>/dev/null || umount -l "$T/$d" 2>/dev/null || true; done
sync
umount -R "$T" 2>/dev/null || umount -l "$T" 2>/dev/null || true
sync
echo 'FileCat QA: installed Mint configured'
poweroff -f
