"""Make disposable Mint ecryptfs QA inputs. The generated password is never printed."""

from pathlib import Path
import secrets

root = Path(__file__).resolve().parent
password_file = root / "qa-password.txt"
if not password_file.exists():
    password_file.write_text(secrets.token_hex(16) + "\n", encoding="ascii")
password = password_file.read_text(encoding="ascii").strip()
assert len(password) == 32 and all(ch in "0123456789abcdef" for ch in password)

seed = f"""# Disposable FileCat Mint 22.3 ecryptfs QA; never use on another disk.
d-i debian-installer/locale string en_US.UTF-8
d-i localechooser/languagelist select en
d-i console-setup/ask_detect boolean false
d-i keyboard-configuration/layoutcode string us
d-i keyboard-configuration/xkb-keymap select us
d-i netcfg/get_hostname string filecat-mint-qa
d-i netcfg/get_domain string local
d-i time/zone string Europe/Prague
d-i clock-setup/utc boolean true
d-i clock-setup/ntp boolean false
d-i partman-auto/disk string /dev/sda
d-i partman-auto/method string regular
d-i partman-lvm/device_remove_lvm boolean true
d-i partman-md/device_remove_md boolean true
d-i partman-auto/choose_recipe select atomic
d-i partman-partitioning/confirm_write_new_label boolean true
d-i partman/choose_partition select finish
d-i partman/confirm boolean true
d-i partman/confirm_nooverwrite boolean true
d-i passwd/user-fullname string FileCat QA
d-i passwd/username string fcqa
d-i passwd/user-password password {password}
d-i passwd/user-password-again password {password}
d-i passwd/auto-login boolean false
d-i user-setup/allow-password-weak boolean false
d-i user-setup/encrypt-home boolean true
d-i grub-installer/only_debian boolean true
d-i grub-installer/bootdev string /dev/sda
ubiquity ubiquity/summary note
ubiquity ubiquity/reboot boolean true
ubiquity ubiquity/minimal_install boolean false
ubiquity ubiquity/download_updates boolean false
ubiquity ubiquity/use_nonfree boolean false
ubiquity ubiquity/success_command string sh /cdrom/preseed/filecat-late.sh
"""
(root / "filecat.seed").write_text(seed, encoding="utf-8", newline="\n")

late = """#!/bin/sh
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
printf 'PasswordAuthentication yes\\nKbdInteractiveAuthentication yes\\n' > /etc/ssh/sshd_config.d/60-filecat-qa.conf
printf 'fcqa ALL=(ALL) NOPASSWD: ALL\\n' > /etc/sudoers.d/filecat-qa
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
"""
(root / "filecat-late.sh").write_text(late, encoding="utf-8", newline="\n")

original = (root / "grub-original.cfg").read_text(encoding="utf-8")
entry = """set default=0
set timeout=1
menuentry 'Install FileCat Mint ecryptfs QA (disposable disk only)' --class linuxmint {
    set gfxpayload=keep
    linux /casper/vmlinuz boot=casper only-ubiquity automatic-ubiquity noprompt username=mint hostname=mint file=/cdrom/preseed/filecat.seed debian-installer/locale=en_US.UTF-8 keyboard-configuration/layoutcode=us --
    initrd /casper/initrd.lz
}
"""
(root / "grub-auto.cfg").write_text(entry + original, encoding="utf-8", newline="\n")
print("Mint QA seed, late script and EFI menu prepared; password not displayed")
