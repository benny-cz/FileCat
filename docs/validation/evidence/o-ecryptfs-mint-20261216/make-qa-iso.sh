#!/bin/bash
set -euo pipefail
cd /mnt/e/FileCat/.tmp/worktrees/post-1-1-implementation/.tmp/post-1-1-tests/mint-o-qa-20261216
export LD_LIBRARY_PATH="$PWD/toolroot/usr/lib/x86_64-linux-gnu"
tool="$PWD/toolroot/usr/bin/xorriso"
original="$PWD/linuxmint-22.3-cinnamon-64bit.iso"
partial="$PWD/filecat-mint-ecryptfs-qa.iso.part"
output="$PWD/filecat-mint-ecryptfs-qa.iso"
test ! -e "$partial"
test ! -e "$output"
cp --reflink=auto "$original" "$partial"
"$tool" -boot_image any keep -dev "$partial" \
    -map "$PWD/filecat.seed" /preseed/filecat.seed \
    -map "$PWD/filecat-late.sh" /preseed/filecat-late.sh \
    -map "$PWD/grub-auto.cfg" /boot/grub/grub.cfg \
    > iso-write.log 2>&1
mv "$partial" "$output"
sha256sum "$original" "$output" > iso-hashes.txt
"$tool" -indev "$output" -report_el_torito as_mkisofs \
    -report_system_area as_mkisofs > qa-iso-layout.txt 2> qa-iso-inspect-stderr.txt
mkdir -p verify
"$tool" -osirrox on -indev "$output" \
    -extract /preseed/filecat.seed verify/filecat.seed \
    -extract /preseed/filecat-late.sh verify/filecat-late.sh \
    -extract /boot/grub/grub.cfg verify/grub.cfg \
    > qa-iso-extract.txt 2>> qa-iso-inspect-stderr.txt
cmp filecat.seed verify/filecat.seed
cmp filecat-late.sh verify/filecat-late.sh
cmp grub-auto.cfg verify/grub.cfg
echo 'QA ISO boot layout and three inputs verified'
