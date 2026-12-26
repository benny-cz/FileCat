#!/bin/bash
# The whole check in GNOME Terminal, on a display and in a session of its own. $1: a new folder for pictures and records.
set -u
here="$(cd "$(dirname "$0")" && pwd)"
[ -x "$here/tui/filecat-tui" ] || { echo "Publish filecat-tui into $here/tui first (README.md)."; exit 2; }
mkdir "$1" || exit 2
out="$(cd "$1" && pwd)"
# Over SSH filecat-tui does not trust a terminal's name. The terminal of this check runs here, only the script may come over SSH.
unset SSH_CONNECTION SSH_CLIENT SSH_TTY
export DISPLAY=:77 LANG=C.UTF-8 LC_ALL=C.UTF-8 XDG_RUNTIME_DIR="$out/run" XDG_CONFIG_HOME="$out/config"
mkdir -m 700 "$XDG_RUNTIME_DIR" "$XDG_CONFIG_HOME"
Xvfb "$DISPLAY" -screen 0 1300x820x24 -nolisten tcp > "$out/xvfb.log" 2>&1 & display=$!
trap 'kill $display' EXIT
sleep 1.5
session() {
  gsettings set org.gnome.desktop.interface cursor-blink false
  gsettings set org.gnome.desktop.interface font-antialiasing grayscale
  gsettings set org.gnome.desktop.interface monospace-font-name 'DejaVu Sans Mono 11'
  python3 "$here/drive.py" "$out/mirrored" qps-plocm as-is help=F1 scrolled=Next resized@100x30 back=Escape review=Down,Down,F5 details=F3
  python3 "$here/drive.py" "$out/wide" qps-ploca as-is help=F1 scrolled=Next back=Escape
  python3 "$here/drive.py" "$out/english" en as-is review=Down,Down,F5 details=F3
  python3 "$here/drive.py" "$out/control" qps-plocm implicit help=F1
  python3 "$here/templates.py" "$out/templates" "$out/mirrored" "$out/wide" "$out/english" "$out/control"
}
export here out
export -f session
dbus-run-session -- bash -c session 2> "$out/session.log"
gnome-terminal --version 2> /dev/null
python3 "$here/judge.py" "$out/templates" "$out/mirrored" "$out/wide" "$out/english" "$out/control"
