#!/usr/bin/env bash
set -euo pipefail

# Capture the FileCat Xwayland window inside the logged-in Ubuntu QA guest.
# Usage: record_ubuntu_app.sh WINDOW_ID OUTPUT.webm [SECONDS]
window_id=${1:?Window XID required}
output=${2:?Output WebM path required}
seconds=${3:-180}
export DISPLAY=${DISPLAY:-:0}
if [[ -z ${XAUTHORITY:-} ]]; then
  for candidate in "/run/user/$(id -u)"/.mutter-Xwaylandauth.*; do
    if [[ -f $candidate ]]; then
      export XAUTHORITY=$candidate
      break
    fi
  done
fi
: "${XAUTHORITY:?Set XAUTHORITY to the logged-in Xwayland authorization file}"

timeout --signal=INT --kill-after=10s "${seconds}s" \
  gst-launch-1.0 -e \
    ximagesrc xid="$window_id" use-damage=false show-pointer=true \
    ! video/x-raw,framerate=30/1 \
    ! videoconvert \
    ! vp8enc deadline=1 cpu-used=4 target-bitrate=4000000 \
    ! webmmux \
    ! filesink location="$output" \
  >"$output.log" 2>&1 || test $? -eq 124
