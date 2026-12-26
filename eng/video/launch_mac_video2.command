#!/bin/zsh
printf '\033]0;FileCat video control\007'
printf '\033[8;10;30t\033[3;1100;100t'
mkdir -p /Users/benny/FileCat-video/state-video2-take07
/Users/benny/fc-release-1.1.0/owner-verified-app/FileCat.app/Contents/MacOS/FileCat \
  --data /Users/benny/FileCat-video/state-video2-take07 \
  --left /Users/benny/FileCat-video/take-03/video2/macos/Project \
  --right /Users/benny/FileCat-video/take-03/video2/macos/Backup \
  >/Users/benny/FileCat-video/video2-macos-app.log 2>&1
print $? > /Users/benny/FileCat-video/video2-macos-app-status.txt
