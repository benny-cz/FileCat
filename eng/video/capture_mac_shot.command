#!/bin/zsh
set -eu
printf '\033]0;FileCat video capture\007'
printf '\033[8;10;30t\033[3;1100;100t'
root=/Users/benny/FileCat-video
id=$($root/mac_app_bounds | awk 'NR == 1 {print $1}')
name=$(cat "$root/mac-shot-name.txt")
seconds=$(cat "$root/mac-shot-seconds.txt")
case "$name" in
  *[!A-Za-z0-9._-]*|''|.*) print -u2 'Use a safe output basename'; exit 2 ;;
esac
[[ -n "$id" && ! -e "$root/$name.mov" ]]
print "$id $name $seconds" > "$root/mac-shot-active.txt"
screencapture -v -V"$seconds" -A -l"$id" -x "$root/$name.mov"
print $? > "$root/mac-shot-status.txt"
