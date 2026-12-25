#!/usr/bin/env bash
set -euo pipefail
stage=${1:?initial, restart, control, control_restart, dev, dev_restart, dev_fixed, dev_fixed_restart, or dev_off}
case "$stage" in initial|restart|control|control_restart|dev|dev_restart|dev_fixed|dev_fixed_restart|dev_off) ;; *) exit 2 ;; esac
[[ $(id -u) -eq 1000 && $(findmnt -T "$HOME" -n -o FSTYPE) == ecryptfs ]]
out=/tmp/filecat-mint-qa-results
mkdir -p "$out"
chmod 700 "$out"
config="$HOME/.config"
data="$HOME/.local/share"
binary=/opt/filecat/FileCat
qualify=0
app_args=()
if [[ $stage == control* ]]; then
    config="$out/ext4-config"
    data="$out/ext4-data"
    mkdir -p "$config" "$data"
    chmod 700 "$config" "$data"
fi
if [[ $stage == dev* ]]; then
    suffix=dev
    [[ $stage == dev_fixed* ]] && suffix=dev-fixed
    [[ $stage == dev_off ]] && suffix=dev-off
    config="$HOME/.config-filecat-$suffix"
    data="$HOME/.local/share-filecat-$suffix"
    binary=/tmp/filecat-dev-mint/FileCat
    [[ $stage == dev_fixed* ]] && binary=/tmp/filecat-dev-mint-fixed/FileCat
    [[ $stage == dev_off ]] && binary=/tmp/filecat-dev-mint-off/FileCat
    qualify=1
    mkdir -p "$config" "$data"
    chmod 700 "$config" "$data"
    if [[ $stage == dev || $stage == dev_fixed ]]; then
        mkdir -p /tmp/FileCatMintEcryptfsSentinel20261216
        app_args=(--left /tmp/FileCatMintEcryptfsSentinel20261216)
    fi
fi
[[ ! -e /tmp/.X11-unix/X88 ]]
[[ -z $(pgrep -u "$(id -u)" -x FileCat || true) ]]
cleanup() {
    set +e
    [[ -n ${app_pid:-} ]] && kill "$app_pid" 2>/dev/null
    pkill -TERM -u "$(id -u)" -x FileCat 2>/dev/null
    [[ -n ${xvfb_pid:-} ]] && kill "$xvfb_pid" 2>/dev/null
    [[ -n ${app_pid:-} ]] && wait "$app_pid" 2>/dev/null
    [[ -n ${xvfb_pid:-} ]] && wait "$xvfb_pid" 2>/dev/null
}
trap cleanup EXIT
Xvfb :88 -screen 0 1280x800x24 -ac -nolisten tcp > "$out/$stage.xvfb.log" 2>&1 &
xvfb_pid=$!
deadline=$((SECONDS+15))
while [[ ! -e /tmp/.X11-unix/X88 && $SECONDS -lt $deadline ]]; do sleep 0.1; done
[[ -e /tmp/.X11-unix/X88 ]]
start=$(date -u '+%Y-%m-%dT%H:%M:%SZ')
env XDG_CONFIG_HOME="$config" XDG_DATA_HOME="$data" \
    FILECAT_QUALIFY_LINUX_ECRYPTFS_STATE="$qualify" DISPLAY=:88 \
    dbus-run-session -- "$binary" "${app_args[@]}" > "$out/$stage.app.log" 2>&1 &
app_pid=$!
deadline=$((SECONDS+30))
window=
while [[ -z $window && $SECONDS -lt $deadline ]]; do
    window=$(DISPLAY=:88 xdotool search --onlyvisible --name FileCat 2>/dev/null | head -1 || true)
    [[ -n $window ]] || sleep 0.2
done
[[ -n $window ]] || { echo 'FileCat window did not appear' >&2; tail -50 "$out/$stage.app.log"; exit 3; }
DISPLAY=:88 xdotool windowfocus "$window"
settings="$config/FileCat/settings.json"
log="$data/FileCat/diagnostics/filecat.log"
before=$(test -f "$settings" && sha256sum "$settings" | cut -d' ' -f1 || echo absent)
sleep 2
if [[ $stage != control_restart && $stage != dev_restart && $stage != dev_fixed_restart ]]; then
    DISPLAY=:88 xdotool key --clearmodifiers ctrl+shift+p
    sleep 0.3
    DISPLAY=:88 xdotool type --clearmodifiers --delay 1 'Next theme'
    sleep 0.3
    DISPLAY=:88 xdotool key Return
fi
sleep 2
if [[ $stage == dev || $stage == dev_fixed ]]; then sleep 70;
elif [[ $stage == initial || $stage == control ]]; then sleep 40;
else sleep 12; fi
{
    echo "stage=$stage"
    echo "start_utc=$start"
    date -u '+end_utc=%Y-%m-%dT%H:%M:%SZ'
    echo "host=$(hostname) kernel=$(uname -r) arch=$(uname -m) user=$(id)"
    echo "package=$(dpkg-query -W filecat)"
    echo "binary=$binary"
    echo "qualification_switch=$qualify"
    echo "home_fs=$(findmnt -T "$HOME" -n -o ID,FSTYPE,SOURCE,TARGET)"
    echo "lower_fs=$(findmnt -T /home/.ecryptfs/fcqa/.Private -n -o ID,FSTYPE,SOURCE,TARGET)"
    echo "config_fs=$(findmnt -T "$config" -n -o ID,FSTYPE,SOURCE,TARGET)"
    echo "data_fs=$(findmnt -T "$data" -n -o ID,FSTYPE,SOURCE,TARGET)"
    echo "window_id=$window"
    echo "window_name=$(DISPLAY=:88 xdotool getwindowname "$window")"
    echo "settings_sha256_before=$before"
    echo "settings_exists=$(test -f "$settings" && echo yes || echo no)"
    echo "settings_sha256=$(test -f "$settings" && sha256sum "$settings" | cut -d' ' -f1 || echo absent)"
    echo "workspace_files=$(find "$config/FileCat" -maxdepth 3 -type f -iname '*workspace*.json' 2>/dev/null | wc -l)"
    echo "log_exists=$(test -f "$log" && echo yes || echo no)"
    echo "settings_errors=$(if [[ -f $log ]]; then grep -c 'Saving settings failed' "$log" || true; else echo 0; fi)"
    echo "workspace_pauses=$(if [[ -f $log ]]; then grep -c 'Workspace autosave is paused' "$log" || true; else echo 0; fi)"
} > "$out/$stage.summary"
[[ -f $log ]] && cp -- "$log" "$out/$stage.diagnostics.log"
cat "$out/$stage.summary"
