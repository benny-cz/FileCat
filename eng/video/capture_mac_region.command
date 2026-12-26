#!/bin/zsh
# Run inside the logged-in Mac Terminal session. Set basename and seconds in
# mac-region-output.txt and mac-region-seconds.txt before opening this command.
set -eu
printf '\033]0;FileCat video capture\007'
printf '\033[8;10;30t\033[3;1100;100t'
root=/Users/benny/FileCat-video
basename=$(cat "$root/mac-region-output.txt")
seconds=$(cat "$root/mac-region-seconds.txt")
case "$basename" in
  *[!A-Za-z0-9._-]*|''|.*) print -u2 'Use a safe output basename'; exit 2 ;;
esac
output="$root/$basename"
if [[ -e "$output" ]]; then
  print -u2 "Refusing to overwrite $output"
  exit 2
fi
# The rectangle contains only the dedicated 120-column FileCat QA Terminal.
screencapture -v -V"$seconds" -A -R50,100,860,497 -x "$output"
print $? > "$root/mac-region-capture-status.txt"
