#!/bin/zsh
printf '\033]0;FileCat sync recording\007'
printf '\033[8;32;120t\033[3;50;70t'
root=/Users/benny/FileCat-video
session=$(cat "$root/mac-sync-session.txt" 2>/dev/null || print sync)
exec /opt/homebrew/bin/tmux -L filecat-video attach-session -t "$session"
