#!/bin/bash
# Terminal gate 1: the stand-in test disk for the launch-order traces (a loop device, before the physical USB stick).
# usage: sudo -n bash standin_media.sh create <work> <user>   -> prints the loop device
#        sudo -n bash standin_media.sh remove <work> <loop>
# create: a 256 MiB image under <work>/media with an MBR and one FAT32 partition holding two files and two deleted ones,
# attached as a loop device with partitions that <user> may read (an ACL, as CI chowns its loop device).
set -euo pipefail
action=$1 work=$2
media="$work/media"
img="$media/standin.img"
case "$action" in
create)
  user=$3
  mkdir -p "$media"
  rm -f "$img"
  truncate -s 256M "$img"
  printf 'label: dos\nstart=2048, type=c\n' | sfdisk --quiet "$img"
  loop=$(losetup --find --show --partscan "$img")
  for i in $(seq 50); do [ -b "${loop}p1" ] && break; sleep 0.1; done
  mkfs.vfat -F 32 -n GATE1 "${loop}p1" >/dev/null
  point="$media/mnt"
  mkdir -p "$point"
  mount "${loop}p1" "$point"
  printf 'FileCat gate 1 stand-in disk: this file stays.\n' > "$point/keep.txt"
  head -c 65536 /dev/zero | tr '\0' 'R' > "$point/report.txt"
  printf 'deleted on purpose: the scan should list this file\n%.0s' $(seq 200) > "$point/deleted-note.txt"
  head -c 2097152 /dev/urandom > "$point/deleted-photo.bin"
  sync
  rm "$point/deleted-note.txt" "$point/deleted-photo.bin"
  sync
  umount "$point"
  rmdir "$point"
  setfacl -m "u:$user:r" "$loop" "${loop}p1"
  echo "$loop"
  ;;
remove)
  loop=$3
  back=$(losetup --noheadings --output BACK-FILE "$loop")
  [ "$back" = "$img" ] || { echo "refusing: $loop is not the stand-in ($back)" >&2; exit 1; }
  losetup -d "$loop"
  rm -f "$img"
  ;;
esac
