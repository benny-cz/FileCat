#!/bin/sh
# Adds FileCat to this user's menu, using Desktop Entry escaping (not shell quoting).
#   ./install-desktop-entry.sh            add the menu entry for this copy, or point it here
#   ./install-desktop-entry.sh --remove   remove the menu entry if it starts this copy
set -eu
case "$0" in
  */*) script_dir=${0%/*} ;;
  *) script_dir=. ;;
esac
case "$script_dir" in /*) ;; *) script_dir=./$script_dir ;; esac
# Preserve newlines in directory names; remove only pwd's terminating newline.
HERE=$(cd "$script_dir" && pwd -P && printf '.')
HERE=${HERE%.}
HERE=${HERE%?}
if [ "${1-}" = --launch ]; then
  shift
  exec "$HERE/FileCat" "$@"
fi
case "$#:${1-}" in
  0: | 1:--remove) ;;
  *) printf 'usage: %s [--remove]\n' "$0" >&2; exit 2 ;;
esac
APPS="${XDG_DATA_HOME:-$HOME/.local/share}/applications"

escape_entry() {
  # Exec is parsed twice: Desktop Entry string escapes, then argument quoting.
  # Icon uses only the string layer. Read the path on stdin so awk -v cannot
  # reinterpret literal backslashes. UTF-8 bytes pass through unchanged.
  LC_ALL=C awk -v mode="$1" '
    BEGIN { ORS = "" }
    NR > 1 { printf "%s", "\\n" }
    {
      for (i = 1; i <= length($0); i++) {
        c = substr($0, i, 1)
        if (c == "\\") printf "%s", mode == "exec" ? "\\\\\\\\" : "\\\\"
        else if (c == "\t") printf "%s", "\\t"
        else if (c == "\r") printf "%s", "\\r"
        else if (mode == "exec" && c == "%") printf "%s", "%%"
        else if (mode == "exec" && (c == "\"" || c == "$" || c == "`")) printf "%s", "\\\\" c
        else printf "%s", c
      }
    }'
}
# GLib checks the executable before expanding %%: a literal percent in its
# pathname otherwise makes a valid entry fail to load. A fixed /bin/sh command
# invokes this script by a quoted argument, then --launch execs FileCat directly.
launcher=$(printf '%s' "$HERE/install-desktop-entry.sh" | escape_entry exec)
icon=$(printf '%s' "$HERE/filecat.png" | escape_entry icon)
entry="$APPS/filecat.desktop"
exec_line=$(printf 'Exec=/bin/sh "%s" --launch %%F' "$launcher")
if [ "${1-}" = --remove ]; then
  # Deleting the folder left a menu entry that started nothing (RC test, 18 December 2026). Remove only the entry
  # this copy wrote: another unpacked copy may have pointed the menu's FileCat entry at itself since.
  if [ ! -e "$entry" ] && [ ! -L "$entry" ]; then
    printf 'No FileCat menu entry in %s\n' "$APPS"
  elif LC_ALL=C grep -Fqx -e "$exec_line" "$entry"; then
    rm -f "$entry"
    printf 'Removed %s\n' "$entry"
  else
    printf '%s starts FileCat from another folder; it was left in place. Delete it yourself if that copy is gone.\n' \
      "$entry" >&2
    exit 1
  fi
  exit 0
fi
mkdir -p "$APPS"
# Write values as data, without embedding them in sed replacement expressions.
while IFS= read -r line || [ -n "$line" ]; do
  case "$line" in
    Exec=*) printf '%s\n' "$exec_line" ;;
    Icon=*) printf 'Icon=%s\n' "$icon" ;;
    *) printf '%s\n' "$line" ;;
  esac
done < "$HERE/filecat.desktop" > "$entry"
printf 'Added %s\n' "$entry"
