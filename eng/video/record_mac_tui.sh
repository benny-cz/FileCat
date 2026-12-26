#!/bin/zsh
# Replay the Mac terminal take against a fresh prepare_demo_fixtures.py root.
# Usage: record_mac_tui.sh <take-root> <private-state-dir> <event-log>
set -eu

root=$1
state=$2
events=$3
tmux=/opt/homebrew/bin/tmux
socket=${FILECAT_TMUX_SOCKET:-filecat-video}
session=${FILECAT_TMUX_SESSION:-tui}
binary=${FILECAT_TUI_BINARY:-/Users/benny/fc-release-1.1.0/producer-macos/check-tui-rc1/filecat-tui-1.1.0/filecat-tui}

mkdir -p "$state"
chmod 700 "$state"
left="$root/video3/macos/Projects"
right="$root/video3/macos/Backup"
reference="$root/video3/macos/Reference"

log() { print -r -- "$(date -u +%FT%TZ) $*" >> "$events"; }
key() { "$tmux" -L "$socket" send-keys -t "$session" "$@"; }
type() { "$tmux" -L "$socket" send-keys -l -t "$session" "$1"; }
pause() { sleep "$1"; }
theme() {
  log "theme $1"
  key C
  pause 0.6
  type Theme
  key Enter
  pause 0.6
  key Home
  for ((n=0; n<$2; n++)); do key Down; done
  key Enter
  pause 1.2
}
search() {
  key S
  pause 0.5
  type "$1"
  key Enter
  pause 0.6
}

log "starting $root"
"$tmux" -L "$socket" set-option -g status off
"$tmux" -L "$socket" respawn-pane -k -t "$session" "env COLORTERM=truecolor FILECAT_UI_LANGUAGE=en '$binary' --colors truecolor --left '$left' --right '$right' --data '$state'"
pause 2
theme ANSI 0
log "opening"
pause 9

theme Classic 1
key C-t
pause 0.8
key C-l
pause 0.5
key C-u
type "$reference"
key Enter
pause 1.5
key ,
pause 0.8
key Home Down Space
log "second tab and brief marked"
pause 5

theme 'Classic Dark' 2
search report
key Space
log "report marked"
pause 7

theme 'High Contrast' 3
key Home Down F3
pause 2
key Tab
log "brief viewer"
pause 4
key Escape
pause 1

theme Cyberpunk 4
key F5
log "copy review"
pause 6
key Enter
pause 3
key F12
pause 1
key Escape
pause 1

theme Psychedelic 5
key F12
pause 1
log "operations"
pause 7
key Escape
pause 1

theme Steampunk 6
key U
pause 1
key Tab
pause 0.5
key F7
pause 0.6
type Sorted
key Enter
pause 1.5
key Home Down Enter
pause 1
key Tab
pause 0.6
search report
key F6
log "move review"
pause 6
key Enter
pause 2
key F12
pause 1.5
key Escape
pause 1
search notes
key F2
pause 1
key C-u
type "$left/session-notes.txt"
log "rename review"
pause 4
key Enter
pause 2

theme 'DOS Commander' 7
search reference
key Enter
pause 1
key Down Enter
pause 1
key Down Down F3
log "archive viewer"
pause 5
key Escape
pause 0.7
key BSpace
pause 0.7
key BSpace
pause 1

theme Terminal 8
search scratch
key F8
log "trash review"
pause 5
key Enter
pause 2
key C-z
log "undo review"
pause 5
key Enter
pause 2
key C-o
pause 1
type pwd
key Enter
log "shell handoff"
pause 4
type exit
key Enter
pause 2
log "finished"
