#!/usr/bin/env bash
set -euo pipefail

[[ $(id -u) -eq 0 ]]
stage=${1:?control or ecryptfs required}
base=/tmp/filecat-ecryptfs-retry-20261216
out=/tmp/filecat-ecryptfs-retry-results-20261216
home=$base/home
runtime=$base/runtime
display=:88
case "$stage" in
    control) config=$base/control-config; data=$base/control-data ;;
    ecryptfs) config=$home/.config; data=$home/.local/share ;;
    *) exit 2 ;;
esac
[[ -d $out && $(findmnt -T "$home" -n -o FSTYPE) == ecryptfs ]]
[[ ! -e $out/pressure-$stage.summary && -z $(pgrep -u fcqa -x FileCat || true) ]]
[[ ! -e /tmp/.X11-unix/X88 ]]
cleanup() {
    set +e
    pkill -TERM -u fcqa -x FileCat
    sleep 2
    pkill -KILL -u fcqa -x FileCat
    [[ -n ${xvfb_pid:-} ]] && kill "$xvfb_pid"
    pkill -TERM -u fcqa -x Xvfb
    [[ -n ${app_pid:-} ]] && wait "$app_pid"
    [[ -n ${xvfb_pid:-} ]] && wait "$xvfb_pid"
}
trap cleanup EXIT
runuser -u fcqa -- Xvfb "$display" -screen 0 1280x800x24 -ac -nolisten tcp \
    > "$out/pressure-$stage.xvfb.log" 2>&1 &
xvfb_pid=$!
deadline=$((SECONDS + 15))
while [[ ! -e /tmp/.X11-unix/X88 && $SECONDS -lt $deadline ]]; do sleep 0.1; done
[[ -e /tmp/.X11-unix/X88 ]] || { echo 'Xvfb did not start' >&2; exit 3; }
start=$(date -u '+%Y-%m-%dT%H:%M:%SZ')
if [[ $stage == control ]]; then
    runuser -u fcqa -- env HOME="$home" XDG_CONFIG_HOME="$config" XDG_DATA_HOME="$data" \
        XDG_RUNTIME_DIR="$runtime" DISPLAY="$display" dbus-run-session -- /opt/filecat/FileCat \
        > "$out/pressure-$stage.app.log" 2>&1 &
else
    runuser -u fcqa -- env -u XDG_CONFIG_HOME -u XDG_DATA_HOME \
        HOME="$home" XDG_RUNTIME_DIR="$runtime" DISPLAY="$display" \
        dbus-run-session -- /opt/filecat/FileCat \
        > "$out/pressure-$stage.app.log" 2>&1 &
fi
app_pid=$!
deadline=$((SECONDS + 30))
window=
while [[ -z $window && $SECONDS -lt $deadline ]]; do
    window=$(runuser -u fcqa -- env DISPLAY="$display" xdotool search --onlyvisible --name 'FileCat' 2>/dev/null | head -1 || true)
    [[ -n $window ]] || sleep 0.2
done
[[ -n $window ]] || { echo 'FileCat window did not appear' >&2; tail -50 "$out/pressure-$stage.app.log"; exit 3; }
runuser -u fcqa -- env DISPLAY="$display" xdotool windowfocus "$window"
sleep 3
settings=$config/FileCat/settings.json
before=absent
[[ -f $settings ]] && before=$(sha256sum "$settings" | cut -d' ' -f1)
send_theme_cycle() {
    runuser -u fcqa -- env DISPLAY="$display" xdotool key --clearmodifiers ctrl+shift+p
    sleep 0.25
    runuser -u fcqa -- env DISPLAY="$display" xdotool type --clearmodifiers --delay 1 'Next theme'
    sleep 0.25
    runuser -u fcqa -- env DISPLAY="$display" xdotool key Return
    sleep 0.25
}
count=0
if [[ $stage == control ]]; then
    send_theme_cycle
    count=1
    sleep 3
else
    for i in {1..10}; do send_theme_cycle; count=$((count + 1)); done
    sleep 65
    for i in {1..10}; do send_theme_cycle; count=$((count + 1)); done
    sleep 65
    for i in {1..10}; do send_theme_cycle; count=$((count + 1)); done
fi
after=absent
[[ -f $settings ]] && after=$(sha256sum "$settings" | cut -d' ' -f1)
log=$data/FileCat/diagnostics/filecat.log
{
    echo "stage=$stage"
    echo "start_utc=$start"
    date -u '+end_utc=%Y-%m-%dT%H:%M:%SZ'
    echo "guest=$(hostname) kernel=$(uname -r) arch=$(uname -m) user=$(id fcqa)"
    echo "package=$(dpkg-query -W filecat)"
    echo "home_fs=$(findmnt -T "$home" -n -o ID,FSTYPE,SOURCE,TARGET)"
    echo "config_fs=$(findmnt -T "$config" -n -o ID,FSTYPE,SOURCE,TARGET)"
    echo "data_fs=$(findmnt -T "$data" -n -o ID,FSTYPE,SOURCE,TARGET)"
    echo "window_id=$window"
    echo "window_name=$(runuser -u fcqa -- env DISPLAY="$display" xdotool getwindowname "$window")"
    echo "theme_actions_sent=$count"
    echo "settings_sha256_before=$before"
    echo "settings_sha256_after=$after"
    if [[ -f $log ]]; then
        echo "settings_error_count=$(grep -c 'Saving settings failed' "$log" || true)"
        echo "workspace_pause_count=$(grep -c 'Workspace autosave is paused' "$log" || true)"
        cp -- "$log" "$out/pressure-$stage.diagnostic.log"
    else
        echo 'diagnostic_log=absent'
    fi
    [[ -f $settings ]] && grep -i 'theme' "$settings" | head -3 || true
} > "$out/pressure-$stage.summary"
cat "$out/pressure-$stage.summary"
if [[ $stage == control && ( $before == absent || $after == absent || $before == $after ) ]]; then
    echo 'Control action did not change persisted settings' >&2
    exit 4
fi
if [[ $stage == ecryptfs && $after != absent ]]; then
    echo 'Unqualified ecryptfs state was published' >&2
    exit 5
fi
